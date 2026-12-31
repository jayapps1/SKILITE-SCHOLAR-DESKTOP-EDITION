using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Sources;

/// <summary>
/// Manages workspace-scoped academic sources, managed document copies under
/// <c>Workspaces\{ResearcherId}\{WorkspaceId}\Sources\{SourceId}\</c>, offline extraction,
/// deterministic chunking, duplicate detection, revision replacement, and Phase 6 RAG preparation.
/// </summary>
public sealed class AcademicSourceService(
    IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser,
    IWorkspaceService workspaceService,
    IWorkspaceStorageService workspaceStorage,
    IDocumentTextExtractor textExtractor,
    IReferenceMetadataParser referenceParser,
    IMemoryCacheService memoryCache,
    TimeProvider timeProvider,
    ILogger<AcademicSourceService> logger,
    IBibliographicMetadataExtractor? bibliographicExtractor = null,
    SkiliteScholar.Application.Citations.ReferenceMetadataChanges? metadataChanges = null) : IAcademicSourceService, IRagPreparationService
{
    private readonly IBibliographicMetadataExtractor _bibliographicExtractor = bibliographicExtractor ?? new BibliographicMetadataExtractor();
    private const int MaxConcurrentImports = 3;
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> WorkspaceGates = new();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<AcademicSourceSummaryDto>> SearchAsync(
        Guid workspaceId,
        SourceSearchFilter? filter = null,
        CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedReadAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        filter ??= new SourceSearchFilter();

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var query = context.AcademicSources
            .AsNoTracking()
            .Include(s => s.Authors)
            .Include(s => s.Tags)
            .Include(s => s.Attachments.Where(a => a.IsCurrent))
            .Where(s => s.WorkspaceId == workspaceId);

        if (!filter.IncludeArchived)
        {
            query = query.Where(s => s.LifecycleStatus == SourceLifecycleStatus.Active);
        }

        if (filter.SourceType.HasValue)
        {
            query = query.Where(s => s.SourceType == filter.SourceType.Value);
        }

        if (filter.PublicationYear.HasValue)
        {
            query = query.Where(s => s.PublicationYear == filter.PublicationYear.Value);
        }

        if (filter.ProcessingStatus.HasValue)
        {
            query = query.Where(s => s.ProcessingStatus == filter.ProcessingStatus.Value);
        }

        if (!string.IsNullOrWhiteSpace(filter.Tag))
        {
            var normTag = SourceTag.NormalizeTag(filter.Tag);
            query = query.Where(s => s.Tags.Any(t => t.NormalizedName == normTag));
        }

        var items = await query.ToListAsync(cancellationToken).ConfigureAwait(false);

        // Apply keyword search across metadata + extracted document text (strictly workspace-scoped).
        if (!string.IsNullOrWhiteSpace(filter.Query))
        {
            var q = filter.Query.Trim();
            var matchingExtractedSourceIds = await context.ExtractedDocuments
                .AsNoTracking()
                .Where(d => d.IsCurrent && d.AcademicSourceId != Guid.Empty &&
                            context.AcademicSources.Any(s => s.Id == d.AcademicSourceId && s.WorkspaceId == workspaceId) &&
                            EF.Functions.Like(d.FullText, $"%{q}%"))
                .Select(d => d.AcademicSourceId)
                .Distinct()
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var extractedSet = matchingExtractedSourceIds.ToHashSet();

            items = items.Where(s =>
                ContainsInsensitive(s.Title, q) ||
                ContainsInsensitive(s.Doi, q) ||
                ContainsInsensitive(s.Keywords, q) ||
                ContainsInsensitive(s.Abstract, q) ||
                ContainsInsensitive(s.JournalOrConference, q) ||
                (s.PublicationYear.HasValue && s.PublicationYear.Value.ToString().Contains(q, StringComparison.Ordinal)) ||
                s.Authors.Any(a => ContainsInsensitive(a.DisplayName, q)) ||
                s.Tags.Any(t => ContainsInsensitive(t.Name, q)) ||
                extractedSet.Contains(s.Id)).ToList();
        }

        var sourceIds = items.Select(s => s.Id).ToList();
        var chunkCounts = sourceIds.Count == 0
            ? new Dictionary<Guid, int>()
            : await context.DocumentChunks
                .AsNoTracking()
                .Where(c => c.IsCurrent && sourceIds.Contains(c.AcademicSourceId))
                .GroupBy(c => c.AcademicSourceId)
                .Select(g => new { SourceId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.SourceId, x => x.Count, cancellationToken)
                .ConfigureAwait(false);

        IEnumerable<AcademicSource> ordered = filter.SortBy switch
        {
            "TitleAsc" => items.OrderBy(s => s.Title, StringComparer.OrdinalIgnoreCase),
            "YearDesc" => items.OrderByDescending(s => s.PublicationYear ?? int.MinValue).ThenBy(s => s.Title, StringComparer.OrdinalIgnoreCase),
            "YearAsc" => items.OrderBy(s => s.PublicationYear ?? int.MaxValue).ThenBy(s => s.Title, StringComparer.OrdinalIgnoreCase),
            "CreatedDesc" => items.OrderByDescending(s => s.CreatedUtc),
            _ => items.OrderByDescending(s => s.UpdatedUtc)
        };

        _ = researcherId;
        return ordered.Select(s => MapSummary(s, chunkCounts.GetValueOrDefault(s.Id))).ToList();
    }

    public async Task<AcademicSourceDetailDto?> GetByIdAsync(
        Guid workspaceId,
        Guid sourceId,
        CancellationToken cancellationToken = default)
    {
        var (researcherId, isArchived) = await EnsureAuthorizedReadWithStatusAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var source = await LoadFullSourceAsync(context, workspaceId, sourceId, asNoTracking: true, cancellationToken).ConfigureAwait(false);
        if (source is null) return null;

        var chunkCount = await context.DocumentChunks
            .AsNoTracking()
            .CountAsync(c => c.AcademicSourceId == sourceId && c.IsCurrent, cancellationToken)
            .ConfigureAwait(false);

        return MapDetail(source, researcherId, isArchived, chunkCount);
    }

    public async Task<IReadOnlyList<DocumentChunkDto>> GetCurrentChunksAsync(
        Guid workspaceId,
        Guid sourceId,
        CancellationToken cancellationToken = default)
    {
        await EnsureAuthorizedReadAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var ownsSource = await context.AcademicSources
            .AsNoTracking()
            .AnyAsync(s => s.Id == sourceId && s.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false);

        if (!ownsSource)
        {
            throw new UnauthorizedAccessException("Academic source not found or does not belong to this workspace.");
        }

        var chunks = await context.DocumentChunks
            .AsNoTracking()
            .Where(c => c.AcademicSourceId == sourceId && c.IsCurrent)
            .OrderBy(c => c.ChunkOrder)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return chunks.Select(c => new DocumentChunkDto(
            c.Id, c.AcademicSourceId, c.SourceRevisionId, c.ChunkOrder,
            c.Text, c.PageNumber, c.LocationLabel, c.RelevantHeading,
            c.ContentHash, c.EstimatedTokenCount, c.ChunkingConfigVersion)).ToList();
    }

    public async Task<AcademicSourceDetailDto> CreateManualReferenceAsync(
        Guid workspaceId,
        SaveAcademicSourceMetadataRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateMetadataRequest(request);

        var researcherId = await EnsureAuthorizedEditableAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        var source = new AcademicSource
        {
            Id = Guid.NewGuid(),
            WorkspaceId = workspaceId,
            ProcessingStatus = DocumentProcessingStatus.MetadataOnly,
            SemanticIndexingStatus = SemanticIndexingStatus.NotIndexed,
            LifecycleStatus = SourceLifecycleStatus.Active,
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow,
            ConcurrencyVersion = 1
        };

        ApplyMetadata(source, request);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        context.AcademicSources.Add(source);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        InvalidateWorkspaceCache(researcherId, workspaceId);
        return MapDetail(source, researcherId, isWorkspaceArchived: false, currentChunkCount: 0);
    }

    public async Task<AcademicSourceDetailDto> UpdateMetadataAsync(
        Guid workspaceId,
        Guid sourceId,
        SaveAcademicSourceMetadataRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidateMetadataRequest(request);

        var researcherId = await EnsureAuthorizedEditableAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var source = await LoadFullSourceAsync(context, workspaceId, sourceId, asNoTracking: false, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Academic source not found or does not belong to this workspace.");

        if (source.LifecycleStatus == SourceLifecycleStatus.Archived)
        {
            throw new InvalidOperationException("Archived academic sources are read-only. Restore the source before editing.");
        }

        if (request.ExpectedConcurrencyVersion > 0 && source.ConcurrencyVersion != request.ExpectedConcurrencyVersion)
        {
            throw new SourceConcurrencyException("This source was modified by another operation. Reload before saving.");
        }

        var before = SkiliteScholar.Infrastructure.Citations.ReferenceReconciliationService.CaptureMetadata(source);
        var preservedSystemTags = source.Tags.Where(t => ReferenceScopeMetadata.IsSystemTag(t.Name)).ToList();
        var userTagsToRemove = source.Tags.Where(t => !ReferenceScopeMetadata.IsSystemTag(t.Name)).ToList();
        context.AcademicAuthors.RemoveRange(source.Authors);
        context.SourceTags.RemoveRange(userTagsToRemove);
        source.Authors.Clear();
        foreach (var ut in userTagsToRemove) source.Tags.Remove(ut);

        ApplyMetadata(source, request);
        source.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        source.ConcurrencyVersion++;

        foreach (var author in source.Authors) context.AcademicAuthors.Add(author);
        foreach (var tag in source.Tags.Where(t => !preservedSystemTags.Contains(t))) context.SourceTags.Add(tag);

        var after = SkiliteScholar.Infrastructure.Citations.ReferenceReconciliationService.CaptureMetadata(source);
        var changed = after.Keys.Where(key => before[key] != after[key]).ToArray();
        if (changed.Length > 0)
        {
            var origin = request.MetadataProvenance switch
            {
                MetadataProvenance.Manual or MetadataProvenance.Verified => MetadataFieldOrigin.ResearcherConfirmed,
                MetadataProvenance.ImportedBibTeX => MetadataFieldOrigin.ImportedBibTex,
                MetadataProvenance.ImportedRis => MetadataFieldOrigin.ImportedRis,
                MetadataProvenance.EnrichedScholarly => MetadataFieldOrigin.ScholarlyProvider,
                _ => MetadataFieldOrigin.ExtractedFrontMatter
            };
            var origins = SkiliteScholar.Infrastructure.Citations.ReferenceReconciliationService.DeserializeOrigins(source.FieldProvenanceJson);
            foreach (var field in changed) origins[field] = origin;
            source.FieldProvenanceJson = JsonSerializer.Serialize(origins, JsonOptions);
            context.ReferenceMetadataRevisions.Add(new ReferenceMetadataRevision
            {
                Id = Guid.NewGuid(), ReferenceId = source.Id, WorkspaceId = workspaceId, ResearcherId = researcherId,
                Revision = source.ConcurrencyVersion, BeforeJson = JsonSerializer.Serialize(before, JsonOptions),
                AfterJson = JsonSerializer.Serialize(after, JsonOptions), Origin = origin.ToString(), CreatedUtc = source.UpdatedUtc
            });
        }
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        memoryCache.InvalidateReferenceMetadata(workspaceId, sourceId);
        metadataChanges?.Publish(new(researcherId, workspaceId, sourceId, source.ConcurrencyVersion, changed));
        var chunkCount = await context.DocumentChunks.CountAsync(c => c.AcademicSourceId == sourceId && c.IsCurrent, cancellationToken).ConfigureAwait(false);
        return MapDetail(source, researcherId, isWorkspaceArchived: false, chunkCount);
    }

    public async Task<IReadOnlyList<SourceImportItemResult>> ImportFilesAsync(
        Guid workspaceId,
        IReadOnlyList<string> filePaths,
        bool allowDuplicateImport = false,
        IProgress<SourceImportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        var researcherId = await EnsureAuthorizedEditableAsync(workspaceId, cancellationToken).ConfigureAwait(false);

        var total = filePaths.Count;
        var results = new SourceImportItemResult[total];
        var completed = 0;

        using var throttle = new SemaphoreSlim(MaxConcurrentImports, MaxConcurrentImports);
        var tasks = new Task[total];

        for (var i = 0; i < total; i++)
        {
            var index = i;
            var path = filePaths[i];
            tasks[i] = Task.Run(async () =>
            {
                await throttle.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var fileName = Path.GetFileName(path);
                    progress?.Report(new SourceImportProgress(Volatile.Read(ref completed), total, fileName, "Validating & extracting…"));

                    results[index] = await ImportSingleFileCoreAsync(
                        researcherId, workspaceId, path, null, allowDuplicateImport, cancellationToken).ConfigureAwait(false);

                    var done = Interlocked.Increment(ref completed);
                    progress?.Report(new SourceImportProgress(done, total, fileName, results[index].Succeeded ? "Imported" : "Finished with notice"));
                }
                finally
                {
                    throttle.Release();
                }
            }, cancellationToken);
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
        InvalidateWorkspaceCache(researcherId, workspaceId);
        return results;
    }

    public async Task<SourceImportItemResult> ImportFileWithOriginalNameAsync(
        Guid workspaceId,
        string filePath,
        string? originalFileNameOverride = null,
        bool allowDuplicateImport = false,
        CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedEditableAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var result = await ImportSingleFileCoreAsync(
            researcherId, workspaceId, filePath, originalFileNameOverride, allowDuplicateImport, cancellationToken).ConfigureAwait(false);
        InvalidateWorkspaceCache(researcherId, workspaceId);
        return result;
    }

    private async Task<SourceImportItemResult> ImportSingleFileCoreAsync(
        Guid researcherId,
        Guid workspaceId,
        string sourceFilePath,
        string? originalFileNameOverride,
        bool allowDuplicateImport,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
        {
            return new SourceImportItemResult(sourceFilePath, false, false, null, DocumentProcessingStatus.ProcessingFailed, null, "File does not exist.");
        }

        var ext = Path.GetExtension(sourceFilePath).ToLowerInvariant();
        if (!textExtractor.CanHandleExtension(ext))
        {
            return new SourceImportItemResult(sourceFilePath, false, false, null, DocumentProcessingStatus.ProcessingFailed, null,
                $"Unsupported file type \"{ext}\". Supported academic document formats: PDF, DOCX, TXT, Markdown.");
        }

        var fileInfo = new FileInfo(sourceFilePath);
        if (fileInfo.Length == 0 || fileInfo.Length > DocumentTextExtractor.MaxSupportedFileBytes)
        {
            return new SourceImportItemResult(sourceFilePath, false, false, null, DocumentProcessingStatus.ProcessingFailed, null,
                "File is empty or exceeds the 100 MB safety limit.");
        }

        string fileHash;
        await using (var fs = File.OpenRead(sourceFilePath))
        {
            var hashBytes = await SHA256.HashDataAsync(fs, cancellationToken).ConfigureAwait(false);
            fileHash = Convert.ToHexString(hashBytes).ToLowerInvariant();
        }

        // Exact file-hash duplicate check scoped to this workspace only (never leaks cross-researcher info).
        if (!allowDuplicateImport)
        {
            await using var dupCtx = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var existing = await dupCtx.SourceAttachments
                .AsNoTracking()
                .Where(a => a.ContentHash == fileHash && a.IsCurrent)
                .Join(dupCtx.AcademicSources.AsNoTracking().Where(s => s.WorkspaceId == workspaceId && s.LifecycleStatus == SourceLifecycleStatus.Active),
                    a => a.AcademicSourceId,
                    s => s.Id,
                    (a, s) => new { s.Id, s.Title, s.PublicationYear })
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

            if (existing is not null)
            {
                return new SourceImportItemResult(
                    sourceFilePath,
                    Succeeded: false,
                    SkippedAsDuplicate: true,
                    AcademicSourceId: existing.Id,
                    Status: DocumentProcessingStatus.Uploaded,
                    DuplicateMatch: new DuplicateMatchInfo(
                        DuplicateMatchKind.ExactFileHash,
                        existing.Id,
                        existing.Title,
                        existing.PublicationYear,
                        ExistingHasAttachment: true,
                        $"Identical file content is already imported as \"{existing.Title}\"."),
                    ErrorMessage: $"Exact duplicate of \"{existing.Title}\".");
            }
        }

        // Extract text & layered bibliographic metadata before persisting so we never leave broken or poorly titled records.
        var extraction = await textExtractor.ExtractAsync(sourceFilePath, cancellationToken).ConfigureAwait(false);
        ExtractedBibliographicMetadataDto? bibMeta = null;
        try
        {
            bibMeta = await _bibliographicExtractor.ExtractFromFileAsync(sourceFilePath, null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Layered bibliographic extraction fell back to basic metadata for {FileName}", fileInfo.Name);
        }

        var effectiveOriginalFileName = !string.IsNullOrWhiteSpace(originalFileNameOverride)
            ? Path.GetFileName(originalFileNameOverride.Trim())
            : fileInfo.Name;

        var sourceId = Guid.NewGuid();
        var revisionId = Guid.NewGuid();
        var storedFileName = $"rev-1-{revisionId:N}{ext}";
        string? managedPath = null;

        try
        {
            managedPath = await CopyToManagedSourceFolderAsync(
                researcherId, workspaceId, sourceId, storedFileName, sourceFilePath, cancellationToken).ConfigureAwait(false);

            // Re-verify active researcher before committing DB state (guards against logout/switch mid-import).
            await EnsureAuthorizedEditableAsync(workspaceId, cancellationToken).ConfigureAwait(false);

            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            var title = ResolveInitialTitle(bibMeta?.Title, extraction.InferredTitle, effectiveOriginalFileName);

            var eligibleFrontMatterDois = bibMeta?.DoiCandidates
                .Where(d => d.IsEligibleForAutoProposal)
                .Select(d => d.NormalizedDoi)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList() ?? [];
            var autoDoi = eligibleFrontMatterDois.Count == 1 ? eligibleFrontMatterDois[0] : null;

            var status = !extraction.Succeeded
                ? DocumentProcessingStatus.ProcessingFailed
                : !extraction.HasReadableText
                    ? DocumentProcessingStatus.TextUnavailable
                    : DocumentProcessingStatus.ReadyForEmbedding;

            var source = new AcademicSource
            {
                Id = sourceId,
                WorkspaceId = workspaceId,
                Title = Truncate(title, AcademicSource.MaxTitleLength)!,
                NormalizedTitle = AcademicSource.NormalizeTitle(title),
                PublicationYear = bibMeta?.PublicationYear ?? extraction.InferredYear,
                SourceType = bibMeta?.InferredSourceType ?? AcademicSourceType.Other,
                JournalOrConference = Truncate(bibMeta?.JournalOrConference, AcademicSource.MaxShortFieldLength),
                Publisher = Truncate(bibMeta?.Publisher, AcademicSource.MaxShortFieldLength),
                Volume = Truncate(bibMeta?.Volume, 60),
                Issue = Truncate(bibMeta?.Issue, 60),
                PageRange = Truncate(bibMeta?.PageRange, 80),
                Doi = Truncate(autoDoi, 200),
                NormalizedDoi = AcademicSource.NormalizeDoi(autoDoi),
                Isbn = Truncate(bibMeta?.Isbn, 60),
                NormalizedIsbn = AcademicSource.NormalizeIsbn(bibMeta?.Isbn),
                Issn = Truncate(bibMeta?.Issn, 60),
                Abstract = Truncate(bibMeta?.Abstract, AcademicSource.MaxAbstractLength),
                MetadataProvenance = MetadataProvenance.InferredFromDocument,
                ProcessingStatus = status,
                ProcessingError = extraction.Succeeded ? null : extraction.ErrorMessage,
                SemanticIndexingStatus = SemanticIndexingStatus.NotIndexed,
                LifecycleStatus = SourceLifecycleStatus.Active,
                CurrentRevisionId = revisionId,
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow,
                ConcurrencyVersion = 1
            };

            if (bibMeta is { Authors.Count: > 0 })
            {
                var order = 0;
                foreach (var a in bibMeta.Authors)
                {
                    if (string.IsNullOrWhiteSpace(a.DisplayName)) continue;
                    source.Authors.Add(new AcademicAuthor
                    {
                        Id = Guid.NewGuid(),
                        AcademicSourceId = sourceId,
                        DisplayName = Truncate(a.DisplayName, 200)!,
                        FamilyName = Truncate(a.FamilyName, 120),
                        GivenName = Truncate(a.GivenName, 120),
                        IsOrganization = a.IsOrganization,
                        DisplayOrder = order++
                    });
                }
            }
            else if (!string.IsNullOrWhiteSpace(extraction.InferredAuthor)
                && !_bibliographicExtractor.IsSuspiciousAuthorValue(extraction.InferredAuthor))
            {
                source.Authors.Add(new AcademicAuthor
                {
                    Id = Guid.NewGuid(),
                    AcademicSourceId = sourceId,
                    DisplayName = Truncate(extraction.InferredAuthor, 200)!,
                    DisplayOrder = 0
                });
            }

            var revision = new SourceRevision
            {
                Id = revisionId,
                AcademicSourceId = sourceId,
                RevisionNumber = 1,
                ContentHash = fileHash,
                OriginalFileName = effectiveOriginalFileName,
                StoredFileName = storedFileName,
                ChangeSummary = "Initial document import.",
                CreatedUtc = utcNow
            };
            source.Revisions.Add(revision);

            var attachment = new SourceAttachment
            {
                Id = Guid.NewGuid(),
                AcademicSourceId = sourceId,
                SourceRevisionId = revisionId,
                OriginalFileName = effectiveOriginalFileName,
                StoredFileName = storedFileName,
                FileExtension = ext,
                MimeType = GetMimeType(ext),
                SizeBytes = fileInfo.Length,
                ContentHash = fileHash,
                IsCurrent = true,
                UploadedUtc = utcNow
            };
            source.Attachments.Add(attachment);

            if (extraction.Succeeded)
            {
                AttachExtractedAndChunks(source, revisionId, extraction, utcNow);
            }

            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            context.AcademicSources.Add(source);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            return new SourceImportItemResult(
                sourceFilePath,
                Succeeded: true,
                SkippedAsDuplicate: false,
                AcademicSourceId: sourceId,
                Status: status,
                DuplicateMatch: null,
                ErrorMessage: extraction.Succeeded ? null : extraction.ErrorMessage);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Compensate filesystem copy if DB commit failed so no orphaned files remain.
            TryDeleteManagedFileQuietly(managedPath);
            logger.LogWarning(ex, "Document import failed for workspace {WorkspaceId}", workspaceId);
            return new SourceImportItemResult(sourceFilePath, false, false, null, DocumentProcessingStatus.ProcessingFailed, null, ex.Message);
        }
    }

    public async Task<AcademicSourceDetailDto> AttachOrReplaceDocumentAsync(
        Guid workspaceId,
        Guid sourceId,
        string filePath,
        string? changeSummary = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            throw new FileNotFoundException("Selected document file was not found.", filePath);
        }

        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (!textExtractor.CanHandleExtension(ext))
        {
            throw new InvalidOperationException($"Unsupported file format \"{ext}\". Use PDF, DOCX, TXT, or Markdown.");
        }

        var researcherId = await EnsureAuthorizedEditableAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var gate = WorkspaceGates.GetOrAdd(workspaceId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        string? managedPath = null;
        try
        {
            var fileInfo = new FileInfo(filePath);
            if (fileInfo.Length == 0 || fileInfo.Length > DocumentTextExtractor.MaxSupportedFileBytes)
            {
                throw new InvalidOperationException("Document file is empty or exceeds the 100 MB safety limit.");
            }

            string fileHash;
            await using (var fs = File.OpenRead(filePath))
            {
                var hashBytes = await SHA256.HashDataAsync(fs, cancellationToken).ConfigureAwait(false);
                fileHash = Convert.ToHexString(hashBytes).ToLowerInvariant();
            }

            // Perform extraction BEFORE touching existing valid DB revision so failures leave prior state intact!
            var extraction = await textExtractor.ExtractAsync(filePath, cancellationToken).ConfigureAwait(false);
            if (!extraction.Succeeded)
            {
                throw new InvalidOperationException(extraction.ErrorMessage ?? "Document extraction failed; existing source revision was preserved.");
            }

            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await using var tx = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            var source = await LoadFullSourceAsync(context, workspaceId, sourceId, asNoTracking: false, cancellationToken).ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("Academic source not found or does not belong to this workspace.");

            if (source.LifecycleStatus == SourceLifecycleStatus.Archived)
            {
                throw new InvalidOperationException("Restore this archived source before attaching or replacing its document.");
            }

            var nextRevNum = source.Revisions.Count == 0 ? 1 : source.Revisions.Max(r => r.RevisionNumber) + 1;
            var revisionId = Guid.NewGuid();
            var storedFileName = $"rev-{nextRevNum}-{revisionId:N}{ext}";

            managedPath = await CopyToManagedSourceFolderAsync(
                researcherId, workspaceId, sourceId, storedFileName, filePath, cancellationToken).ConfigureAwait(false);

            // Mark previous attachments, extracted docs, and chunks as non-current ONLY now that replacement is ready.
            foreach (var oldAtt in source.Attachments.Where(a => a.IsCurrent)) oldAtt.IsCurrent = false;
            foreach (var oldExt in source.ExtractedDocuments.Where(e => e.IsCurrent)) oldExt.IsCurrent = false;

            var oldChunks = await context.DocumentChunks
                .Where(c => c.AcademicSourceId == sourceId && c.IsCurrent)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            foreach (var oc in oldChunks) oc.IsCurrent = false;

            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            var revision = new SourceRevision
            {
                Id = revisionId,
                AcademicSourceId = sourceId,
                RevisionNumber = nextRevNum,
                ContentHash = fileHash,
                OriginalFileName = fileInfo.Name,
                StoredFileName = storedFileName,
                ChangeSummary = string.IsNullOrWhiteSpace(changeSummary)
                    ? (nextRevNum == 1 ? "Attached full-text document." : $"Replaced document (revision {nextRevNum}).")
                    : Truncate(changeSummary, 400),
                CreatedUtc = utcNow
            };
            source.Revisions.Add(revision);
            context.SourceRevisions.Add(revision);

            var attachment = new SourceAttachment
            {
                Id = Guid.NewGuid(),
                AcademicSourceId = sourceId,
                SourceRevisionId = revisionId,
                OriginalFileName = fileInfo.Name,
                StoredFileName = storedFileName,
                FileExtension = ext,
                MimeType = GetMimeType(ext),
                SizeBytes = fileInfo.Length,
                ContentHash = fileHash,
                IsCurrent = true,
                UploadedUtc = utcNow
            };
            source.Attachments.Add(attachment);
            context.SourceAttachments.Add(attachment);

            AttachExtractedAndChunks(source, revisionId, extraction, utcNow, context);

            source.CurrentRevisionId = revisionId;
            source.ProcessingStatus = extraction.HasReadableText
                ? DocumentProcessingStatus.ReadyForEmbedding
                : DocumentProcessingStatus.TextUnavailable;
            source.ProcessingError = null;
            // Flag future stale embeddings if this source was previously indexed.
            if (source.SemanticIndexingStatus == SemanticIndexingStatus.Indexed)
            {
                source.SemanticIndexingStatus = SemanticIndexingStatus.Stale;
            }
            source.UpdatedUtc = utcNow;
            source.ConcurrencyVersion++;

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            InvalidateWorkspaceCache(researcherId, workspaceId);
            var currentChunks = source.Chunks.Count(c => c.IsCurrent);
            return MapDetail(source, researcherId, isWorkspaceArchived: false, currentChunks);
        }
        catch
        {
            TryDeleteManagedFileQuietly(managedPath);
            throw;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<AcademicSourceDetailDto> ReprocessSourceAsync(
        Guid workspaceId,
        Guid sourceId,
        CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedEditableAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var source = await LoadFullSourceAsync(context, workspaceId, sourceId, asNoTracking: false, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Academic source not found or does not belong to this workspace.");

        var currentAtt = source.Attachments.FirstOrDefault(a => a.IsCurrent)
            ?? throw new InvalidOperationException("This source is metadata-only and has no attached document to reprocess.");

        var fullPath = GetManagedSourceFilePath(researcherId, workspaceId, sourceId, currentAtt.StoredFileName);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("Managed document file is missing from local workspace storage.", fullPath);
        }

        var extraction = await textExtractor.ExtractAsync(fullPath, cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        if (!extraction.Succeeded)
        {
            source.ProcessingStatus = DocumentProcessingStatus.ProcessingFailed;
            source.ProcessingError = extraction.ErrorMessage;
            source.UpdatedUtc = utcNow;
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return MapDetail(source, researcherId, false, 0);
        }

        foreach (var oldExt in source.ExtractedDocuments.Where(e => e.IsCurrent)) oldExt.IsCurrent = false;
        var oldChunks = await context.DocumentChunks.Where(c => c.AcademicSourceId == sourceId && c.IsCurrent).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var oc in oldChunks) oc.IsCurrent = false;

        AttachExtractedAndChunks(source, currentAtt.SourceRevisionId, extraction, utcNow, context);
        source.ProcessingStatus = extraction.HasReadableText
            ? DocumentProcessingStatus.ReadyForEmbedding
            : DocumentProcessingStatus.TextUnavailable;
        source.ProcessingError = null;
        if (source.SemanticIndexingStatus == SemanticIndexingStatus.Indexed)
        {
            source.SemanticIndexingStatus = SemanticIndexingStatus.Stale;
        }
        source.UpdatedUtc = utcNow;
        source.ConcurrencyVersion++;

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        InvalidateWorkspaceCache(researcherId, workspaceId);

        return MapDetail(source, researcherId, false, source.Chunks.Count(c => c.IsCurrent));
    }

    public async Task<AcademicSourceDetailDto> ReExtractMetadataAsync(
        Guid workspaceId,
        Guid sourceId,
        bool preserveManualOverrides = true,
        CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedEditableAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var source = await LoadFullSourceAsync(context, workspaceId, sourceId, asNoTracking: false, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Academic source not found or does not belong to this workspace.");

        if (source.LifecycleStatus == SourceLifecycleStatus.Archived)
        {
            throw new InvalidOperationException("Archived academic sources are read-only. Restore the source before re-extracting metadata.");
        }

        var currentAtt = source.Attachments.FirstOrDefault(a => a.IsCurrent)
            ?? throw new InvalidOperationException("This source is metadata-only and has no attached document to re-extract metadata from.");

        var fullPath = GetManagedSourceFilePath(researcherId, workspaceId, sourceId, currentAtt.StoredFileName);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("Managed document file is missing from local workspace storage.", fullPath);
        }

        var rejectedDois = SkiliteScholar.Infrastructure.Citations.ReferenceReconciliationService.DeserializeRejectedDois(source.RejectedDoisJson);
        var bibMeta = await _bibliographicExtractor.ExtractFromFileAsync(fullPath, rejectedDois, cancellationToken).ConfigureAwait(false);
        var origins = SkiliteScholar.Infrastructure.Citations.ReferenceReconciliationService.DeserializeOrigins(source.FieldProvenanceJson);
        var identitySvc = new SkiliteScholar.Infrastructure.Citations.BibliographicIdentityAndQualityService(_bibliographicExtractor);
        var isProtectedManual = preserveManualOverrides
            && source.MetadataProvenance is MetadataProvenance.Manual or MetadataProvenance.Verified;

        bool IsFieldProtected(string fieldKey, bool hasExistingValue)
        {
            if (!hasExistingValue) return false;
            var curOrig = origins.GetValueOrDefault(fieldKey, MetadataFieldOrigin.UnverifiedInference);
            // Re-extraction can propose a weaker value, but only field review may replace explicit confirmation.
            if (curOrig is MetadataFieldOrigin.ResearcherConfirmed or MetadataFieldOrigin.ResearcherApprovedVerified) return true;
            if (!preserveManualOverrides) return false;
            if (isProtectedManual) return true;
            return identitySvc.GetOriginRank(curOrig) > identitySvc.GetOriginRank(MetadataFieldOrigin.ExtractedFrontMatter);
        }

        // Title: always replace internal storage IDs or blank titles; otherwise respect manual/stronger provenance overrides.
        var titleIsInternalOrMissing = string.IsNullOrWhiteSpace(source.Title)
            || BibliographicMetadataExtractor.IsInternalStorageIdentifier(source.Title);
        var titleIsConfirmed = origins.GetValueOrDefault("title") is MetadataFieldOrigin.ResearcherConfirmed or MetadataFieldOrigin.ResearcherApprovedVerified;
        if (!titleIsConfirmed && !string.IsNullOrWhiteSpace(bibMeta.Title) && (titleIsInternalOrMissing || !IsFieldProtected("title", !string.IsNullOrWhiteSpace(source.Title))))
        {
            source.Title = Truncate(bibMeta.Title, AcademicSource.MaxTitleLength)!;
            source.NormalizedTitle = AcademicSource.NormalizeTitle(source.Title);
            origins["title"] = bibMeta.TitleOrigin;
        }

        // Authors: replace if none, or if all existing authors are suspicious/contaminated, or if not manually confirmed.
        var existingAuthorsAllSuspicious = source.Authors.Count == 0
            || source.Authors.All(a => _bibliographicExtractor.IsSuspiciousAuthorValue(a.DisplayName));
        var authorsAreConfirmed = origins.GetValueOrDefault("authors") is MetadataFieldOrigin.ResearcherConfirmed or MetadataFieldOrigin.ResearcherApprovedVerified;
        if (!authorsAreConfirmed && bibMeta.Authors.Count > 0 && (existingAuthorsAllSuspicious || !IsFieldProtected("authors", source.Authors.Count > 0)))
        {
            context.AcademicAuthors.RemoveRange(source.Authors);
            source.Authors.Clear();
            var order = 0;
            foreach (var a in bibMeta.Authors)
            {
                if (string.IsNullOrWhiteSpace(a.DisplayName)) continue;
                var author = new AcademicAuthor
                {
                    Id = Guid.NewGuid(),
                    AcademicSourceId = source.Id,
                    DisplayName = Truncate(a.DisplayName, 200)!,
                    FamilyName = Truncate(a.FamilyName, 120),
                    GivenName = Truncate(a.GivenName, 120),
                    IsOrganization = a.IsOrganization,
                    IsEditor = a.IsEditor,
                    DisplayOrder = order++
                };
                source.Authors.Add(author);
                context.AcademicAuthors.Add(author);
            }
            origins["authors"] = bibMeta.AuthorsOrigin;
        }

        if (bibMeta.PublicationYear.HasValue && (!source.PublicationYear.HasValue || !IsFieldProtected("year", true)))
        {
            source.PublicationYear = bibMeta.PublicationYear;
            origins["year"] = bibMeta.YearOrigin;
        }

        if (bibMeta.InferredSourceType != AcademicSourceType.Other && !IsFieldProtected("sourceType", true)
            && (source.SourceType == AcademicSourceType.Other || !isProtectedManual))
        {
            source.SourceType = bibMeta.InferredSourceType;
        }

        if (!string.IsNullOrWhiteSpace(bibMeta.JournalOrConference) && (string.IsNullOrWhiteSpace(source.JournalOrConference) || !IsFieldProtected("journalOrConference", true)))
        {
            source.JournalOrConference = Truncate(bibMeta.JournalOrConference, AcademicSource.MaxShortFieldLength);
            origins["journalOrConference"] = MetadataFieldOrigin.ExtractedFrontMatter;
        }

        if (!string.IsNullOrWhiteSpace(bibMeta.Publisher) && (string.IsNullOrWhiteSpace(source.Publisher) || !IsFieldProtected("publisher", true)))
        {
            source.Publisher = Truncate(bibMeta.Publisher, AcademicSource.MaxShortFieldLength);
            origins["publisher"] = MetadataFieldOrigin.ExtractedFrontMatter;
        }

        if (!string.IsNullOrWhiteSpace(bibMeta.Volume) && (string.IsNullOrWhiteSpace(source.Volume) || !IsFieldProtected("volume", true)))
        {
            source.Volume = Truncate(bibMeta.Volume, 60);
            origins["volume"] = MetadataFieldOrigin.ExtractedFrontMatter;
        }

        if (!string.IsNullOrWhiteSpace(bibMeta.Issue) && (string.IsNullOrWhiteSpace(source.Issue) || !IsFieldProtected("issue", true)))
        {
            source.Issue = Truncate(bibMeta.Issue, 60);
            origins["issue"] = MetadataFieldOrigin.ExtractedFrontMatter;
        }

        if (!string.IsNullOrWhiteSpace(bibMeta.PageRange) && (string.IsNullOrWhiteSpace(source.PageRange) || !IsFieldProtected("pageRange", true)))
        {
            source.PageRange = Truncate(bibMeta.PageRange, 80);
            origins["pageRange"] = MetadataFieldOrigin.ExtractedFrontMatter;
        }

        var eligibleDois = bibMeta.DoiCandidates
            .Where(d => d.IsEligibleForAutoProposal)
            .Select(d => d.NormalizedDoi)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (eligibleDois.Count == 1 && (string.IsNullOrWhiteSpace(source.Doi) || !IsFieldProtected("doi", true)))
        {
            source.Doi = Truncate(eligibleDois[0], 200);
            source.NormalizedDoi = AcademicSource.NormalizeDoi(eligibleDois[0]);
            origins["doi"] = MetadataFieldOrigin.ExtractedFrontMatter;
        }

        if (!string.IsNullOrWhiteSpace(bibMeta.Isbn) && (string.IsNullOrWhiteSpace(source.Isbn) || !IsFieldProtected("isbn", true)))
        {
            source.Isbn = Truncate(bibMeta.Isbn, 60);
            source.NormalizedIsbn = AcademicSource.NormalizeIsbn(bibMeta.Isbn);
            origins["isbn"] = MetadataFieldOrigin.ExtractedFrontMatter;
        }

        if (!string.IsNullOrWhiteSpace(bibMeta.Issn) && (string.IsNullOrWhiteSpace(source.Issn) || !IsFieldProtected("issn", true)))
        {
            source.Issn = Truncate(bibMeta.Issn, 60);
            origins["issn"] = MetadataFieldOrigin.ExtractedFrontMatter;
        }

        if (!string.IsNullOrWhiteSpace(bibMeta.Abstract) && (string.IsNullOrWhiteSpace(source.Abstract) || !IsFieldProtected("abstract", true)))
        {
            source.Abstract = Truncate(bibMeta.Abstract, AcademicSource.MaxAbstractLength);
            origins["abstract"] = MetadataFieldOrigin.ExtractedFrontMatter;
        }

        var authorInputs = source.Authors.OrderBy(a => a.DisplayOrder)
            .Select(a => new SkiliteScholar.Application.Citations.ReferenceAuthorInput(a.DisplayName, a.FamilyName, a.GivenName, a.IsOrganization, a.IsEditor)).ToList();
        var quality = identitySvc.AssessQuality(
            source.Title, authorInputs, source.PublicationYear, source.JournalOrConference,
            source.Publisher, source.Doi, source.Url, source.PageRange, source.SourceType, origins);
        source.CitationReadinessStatus = quality.Status;
        source.FieldProvenanceJson = System.Text.Json.JsonSerializer.Serialize(origins, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));

        source.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        source.ConcurrencyVersion++;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        InvalidateWorkspaceCache(researcherId, workspaceId);

        var chunkCount = await context.DocumentChunks.CountAsync(c => c.AcademicSourceId == sourceId && c.IsCurrent, cancellationToken).ConfigureAwait(false);
        return MapDetail(source, researcherId, false, chunkCount);
    }

    public async Task<ReferenceImportPreviewResult> PreviewReferenceFileAsync(
        Guid workspaceId,
        string filePath,
        CancellationToken cancellationToken = default)
    {
        await EnsureAuthorizedEditableAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var parsed = await referenceParser.ParseFileAsync(filePath, cancellationToken).ConfigureAwait(false);
        return await EnrichReferencePreviewWithDuplicatesAsync(workspaceId, parsed, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ReferenceImportPreviewResult> PreviewReferenceTextAsync(
        Guid workspaceId,
        string rawContent,
        string? formatHint = null,
        CancellationToken cancellationToken = default)
    {
        await EnsureAuthorizedEditableAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var parsed = await referenceParser.ParseTextAsync(rawContent, formatHint, cancellationToken).ConfigureAwait(false);
        return await EnrichReferencePreviewWithDuplicatesAsync(workspaceId, parsed, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ReferenceImportPreviewResult> EnrichReferencePreviewWithDuplicatesAsync(
        Guid workspaceId,
        ReferenceImportPreviewResult parsed,
        CancellationToken cancellationToken)
    {
        if (!parsed.Succeeded || parsed.Candidates.Count == 0)
        {
            return parsed;
        }

        // Enrich candidates with workspace-scoped duplicate detection (DOI, ISBN, normalized title + year).
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await context.AcademicSources
            .AsNoTracking()
            .Include(s => s.Attachments.Where(a => a.IsCurrent))
            .Where(s => s.WorkspaceId == workspaceId && s.LifecycleStatus == SourceLifecycleStatus.Active)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var enriched = new List<ParsedReferenceCandidate>(parsed.Candidates.Count);
        foreach (var cand in parsed.Candidates)
        {
            var dup = FindMetadataDuplicate(cand.Metadata, existing);
            enriched.Add(cand with
            {
                DuplicateMatch = dup,
                IsSelected = cand.IsValid && dup is null
            });
        }

        return parsed with { Candidates = enriched };
    }

    public async Task<IReadOnlyList<AcademicSourceSummaryDto>> CommitReferenceImportAsync(
        Guid workspaceId,
        IReadOnlyList<ParsedReferenceCandidate> selectedCandidates,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selectedCandidates);
        var researcherId = await EnsureAuthorizedEditableAsync(workspaceId, cancellationToken).ConfigureAwait(false);

        var toImport = selectedCandidates.Where(c => c.IsSelected && c.IsValid).ToList();
        if (toImport.Count == 0) return [];

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var created = new List<AcademicSource>(toImport.Count);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        foreach (var cand in toImport)
        {
            var source = new AcademicSource
            {
                Id = Guid.NewGuid(),
                WorkspaceId = workspaceId,
                ProcessingStatus = DocumentProcessingStatus.MetadataOnly,
                SemanticIndexingStatus = SemanticIndexingStatus.NotIndexed,
                LifecycleStatus = SourceLifecycleStatus.Active,
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow,
                ConcurrencyVersion = 1
            };
            ApplyMetadata(source, cand.Metadata);
            context.AcademicSources.Add(source);
            created.Add(source);
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        InvalidateWorkspaceCache(researcherId, workspaceId);

        return created.Select(s => MapSummary(s, 0)).ToList();
    }

    public async Task<AcademicSourceDetailDto> ArchiveSourceAsync(Guid workspaceId, Guid sourceId, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedEditableAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var source = await LoadFullSourceAsync(context, workspaceId, sourceId, asNoTracking: false, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Academic source not found or does not belong to this workspace.");

        source.LifecycleStatus = SourceLifecycleStatus.Archived;
        source.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        source.ConcurrencyVersion++;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        InvalidateWorkspaceCache(researcherId, workspaceId);
        var chunks = await context.DocumentChunks.CountAsync(c => c.AcademicSourceId == sourceId && c.IsCurrent, cancellationToken).ConfigureAwait(false);
        return MapDetail(source, researcherId, false, chunks);
    }

    public async Task<AcademicSourceDetailDto> RestoreSourceAsync(Guid workspaceId, Guid sourceId, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedEditableAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var source = await LoadFullSourceAsync(context, workspaceId, sourceId, asNoTracking: false, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Academic source not found or does not belong to this workspace.");

        source.LifecycleStatus = SourceLifecycleStatus.Active;
        source.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        source.ConcurrencyVersion++;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        InvalidateWorkspaceCache(researcherId, workspaceId);
        var chunks = await context.DocumentChunks.CountAsync(c => c.AcademicSourceId == sourceId && c.IsCurrent, cancellationToken).ConfigureAwait(false);
        return MapDetail(source, researcherId, false, chunks);
    }

    public async Task<string?> DeleteSourcePermanentlyAsync(Guid workspaceId, Guid sourceId, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedEditableAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var source = await context.AcademicSources
            .FirstOrDefaultAsync(s => s.Id == sourceId && s.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Academic source not found or does not belong to this workspace.");

        if (source.IsCitedInDocuments)
        {
            throw new InvalidOperationException(
                "This source is referenced by existing citations and cannot be permanently deleted. Archive it instead to preserve citation provenance.");
        }

        context.AcademicSources.Remove(source);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        InvalidateWorkspaceCache(researcherId, workspaceId);

        // Clean up managed files strictly inside Workspaces\{ResearcherId}\{WorkspaceId}\Sources\{SourceId}\
        var workspaceRoot = workspaceStorage.GetWorkspaceRootPath(researcherId, workspaceId);
        var sourceDir = DiskCachePathValidator.ValidatePathWithinRoot(
            workspaceRoot, Path.Combine(workspaceRoot, "Sources", sourceId.ToString("D")));

        if (!Directory.Exists(sourceDir) || DiskCachePathValidator.IsReparsePoint(sourceDir))
        {
            return null;
        }

        try
        {
            Directory.Delete(sourceDir, recursive: true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Partial filesystem cleanup failure deleting source folder {SourceId}", sourceId);
            return "The database record was deleted, but one or more managed files were in use and could not be removed from disk.";
        }
    }

    public async Task<WorkspaceLibraryStatsDto> GetWorkspaceStatsAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedReadAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var sources = await context.AcademicSources
            .AsNoTracking()
            .Where(s => s.WorkspaceId == workspaceId && s.LifecycleStatus == SourceLifecycleStatus.Active)
            .Select(s => new { s.Id, s.ProcessingStatus, HasAtt = s.Attachments.Any(a => a.IsCurrent) })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var totalChunks = await context.DocumentChunks
            .AsNoTracking()
            .CountAsync(c => c.IsCurrent && context.AcademicSources.Any(s => s.Id == c.AcademicSourceId && s.WorkspaceId == workspaceId && s.LifecycleStatus == SourceLifecycleStatus.Active), cancellationToken)
            .ConfigureAwait(false);

        var totalNotes = await context.ResearchNotes
            .AsNoTracking()
            .CountAsync(n => n.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false);

        var totalEvidence = await context.ProjectEvidenceItems
            .AsNoTracking()
            .CountAsync(e => e.WorkspaceId == workspaceId && e.LifecycleStatus == SourceLifecycleStatus.Active, cancellationToken)
            .ConfigureAwait(false);

        var sourcesBytes = await context.SourceAttachments
            .AsNoTracking()
            .Where(a => context.AcademicSources.Any(s => s.Id == a.AcademicSourceId && s.WorkspaceId == workspaceId))
            .SumAsync(a => (long?)a.SizeBytes, cancellationToken)
            .ConfigureAwait(false) ?? 0L;

        var evidenceBytes = await context.ProjectEvidenceItems
            .AsNoTracking()
            .Where(e => e.WorkspaceId == workspaceId)
            .SumAsync(e => (long?)e.SizeBytes, cancellationToken)
            .ConfigureAwait(false) ?? 0L;

        _ = researcherId;
        return new WorkspaceLibraryStatsDto(
            TotalSources: sources.Count,
            FullTextSources: sources.Count(s => s.HasAtt),
            MetadataOnlySources: sources.Count(s => !s.HasAtt),
            ProcessedSources: sources.Count(s => s.ProcessingStatus is DocumentProcessingStatus.ReadyForEmbedding or DocumentProcessingStatus.TextExtracted),
            FailedSources: sources.Count(s => s.ProcessingStatus == DocumentProcessingStatus.ProcessingFailed),
            TextUnavailableSources: sources.Count(s => s.ProcessingStatus == DocumentProcessingStatus.TextUnavailable),
            TotalChunks: totalChunks,
            TotalNotes: totalNotes,
            TotalEvidence: totalEvidence,
            SourcesStorageBytes: sourcesBytes,
            EvidenceStorageBytes: evidenceBytes);
    }

    // ==================== IRagPreparationService (Phase 6 Read-Only Boundary) ====================

    public async Task<IReadOnlyList<RagSourceChunkRecord>> GetReadyAcademicChunksAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default)
    {
        await EnsureAuthorizedReadAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var rows = await context.DocumentChunks
            .AsNoTracking()
            .Where(c => c.IsCurrent)
            .Join(context.AcademicSources.AsNoTracking()
                    .Include(s => s.Authors)
                    .Where(s => s.WorkspaceId == workspaceId &&
                                s.LifecycleStatus == SourceLifecycleStatus.Active &&
                                s.ProcessingStatus == DocumentProcessingStatus.ReadyForEmbedding &&
                                s.GroundsResearchDesign &&
                                !s.Tags.Any(t => t.NormalizedName == "__ref:design=0")),
                c => c.AcademicSourceId,
                s => s.Id,
                (c, s) => new { Chunk = c, Source = s })
            .OrderBy(x => x.Source.Title)
            .ThenBy(x => x.Chunk.ChunkOrder)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return rows.Select(x => new RagSourceChunkRecord(
            WorkspaceId: workspaceId,
            SourceId: x.Source.Id,
            SourceRevisionId: x.Chunk.SourceRevisionId,
            SourceTitle: x.Source.Title,
            AuthorsDisplay: FormatAuthors(x.Source.Authors),
            PublicationYear: x.Source.PublicationYear,
            Doi: x.Source.Doi,
            ChunkId: x.Chunk.Id,
            ChunkOrder: x.Chunk.ChunkOrder,
            ExtractedPassage: x.Chunk.Text,
            PageNumber: x.Chunk.PageNumber,
            LocationLabel: x.Chunk.LocationLabel,
            RelevantHeading: x.Chunk.RelevantHeading,
            ContentHash: x.Chunk.ContentHash,
            EstimatedTokenCount: x.Chunk.EstimatedTokenCount,
            ProcessingStatus: x.Source.ProcessingStatus,
            SemanticIndexingStatus: x.Source.SemanticIndexingStatus)).ToList();
    }

    public async Task<IReadOnlyList<RagProjectEvidenceRecord>> GetAiEligibleProjectEvidenceAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default)
    {
        await EnsureAuthorizedReadAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var items = await context.ProjectEvidenceItems
            .AsNoTracking()
            .Where(e => e.WorkspaceId == workspaceId &&
                        e.LifecycleStatus == SourceLifecycleStatus.Active &&
                        e.IncludeInAiContext && !e.ContainsLikelySecrets)
            .OrderBy(e => e.Title)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return items.Select(e => new RagProjectEvidenceRecord(
            WorkspaceId: workspaceId,
            EvidenceId: e.Id,
            Title: e.Title,
            Category: e.Category,
            Description: e.Description,
            OriginalFileName: e.OriginalFileName,
            ExtractedTextPreview: e.ExtractedTextPreview,
            LinkedObjectiveId: e.LinkedObjectiveId,
            LinkedTemplateSectionId: e.LinkedTemplateSectionId,
            ContainsLikelySecrets: e.ContainsLikelySecrets,
            IsVisualEvidence: e.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase),
            AssociatedDocumentSectionIds: SkiliteScholar.Infrastructure.Writer.VisualAttachmentService.ReadVisualMetadata(e.VisualMetadataJson)?.SectionIds,
            VisualContextSummary: FormatVisualContextMetadata(e.VisualMetadataJson),
            AssetRevisionHash: e.ContentHash + ":" + e.ConcurrencyVersion)).ToList();
    }

    private static string? FormatVisualContextMetadata(string? json)
    {
        var metadata = SkiliteScholar.Infrastructure.Writer.VisualAttachmentService.ReadVisualMetadata(json);
        return metadata is null ? null : $"Classification: {metadata.Classification}; Status: {metadata.EvidenceStatus}; "
            + $"Original source evidence: {metadata.OriginalSourceEvidenceId}; Declared source page: {metadata.OriginalSourcePageNumber}; Accessibility description: {metadata.AccessibilityDescription}. "
            + "Metadata only: this text does not establish that a model inspected the actual image.";
    }

    // ==================== HELPERS ====================

    private static void AttachExtractedAndChunks(
        AcademicSource source,
        Guid revisionId,
        DocumentExtractionResult extraction,
        DateTime utcNow,
        ScholarDbContext? explicitContext = null)
    {
        var estTokens = DocumentChunkingEngine.EstimateTokens(extraction.FullText);
        var extracted = new ExtractedDocument
        {
            Id = Guid.NewGuid(),
            AcademicSourceId = source.Id,
            SourceRevisionId = revisionId,
            ExtractorName = extraction.ExtractorName,
            FullText = extraction.FullText,
            PageCount = extraction.PageCount,
            CharacterCount = extraction.FullText.Length,
            EstimatedTokenCount = estTokens,
            HasReadableText = extraction.HasReadableText,
            StructureSummaryJson = JsonSerializer.Serialize(extraction.Locations, JsonOptions),
            WarningsSummary = extraction.Warnings.Count > 0 ? string.Join(" | ", extraction.Warnings) : null,
            IsCurrent = true,
            ExtractedUtc = utcNow
        };
        source.ExtractedDocuments.Add(extracted);
        explicitContext?.ExtractedDocuments.Add(extracted);

        if (!extraction.HasReadableText) return;

        var generatedChunks = DocumentChunkingEngine.ChunkSegments(extraction.Segments, DocumentChunkingOptions.Default);
        foreach (var gc in generatedChunks)
        {
            var chunk = new DocumentChunk
            {
                Id = Guid.NewGuid(),
                AcademicSourceId = source.Id,
                SourceRevisionId = revisionId,
                ChunkOrder = gc.ChunkOrder,
                Text = gc.Text,
                PageNumber = gc.PageNumber,
                LocationLabel = gc.LocationLabel,
                RelevantHeading = gc.RelevantHeading,
                ContentHash = gc.ContentHash,
                EstimatedTokenCount = gc.EstimatedTokenCount,
                ChunkingConfigVersion = gc.ChunkingConfigVersion,
                IsCurrent = true
            };
            source.Chunks.Add(chunk);
            explicitContext?.DocumentChunks.Add(chunk);
        }
    }

    private static DuplicateMatchInfo? FindMetadataDuplicate(
        SaveAcademicSourceMetadataRequest candidate,
        IReadOnlyList<AcademicSource> existing)
    {
        var normDoi = AcademicSource.NormalizeDoi(candidate.Doi);
        if (!string.IsNullOrEmpty(normDoi))
        {
            var doiMatch = existing.FirstOrDefault(e => e.NormalizedDoi == normDoi);
            if (doiMatch is not null)
            {
                return new DuplicateMatchInfo(
                    DuplicateMatchKind.ExactDoi, doiMatch.Id, doiMatch.Title, doiMatch.PublicationYear,
                    doiMatch.Attachments.Any(a => a.IsCurrent),
                    $"Matches existing source DOI ({candidate.Doi}).");
            }
        }

        var normIsbn = AcademicSource.NormalizeIsbn(candidate.Isbn);
        if (!string.IsNullOrEmpty(normIsbn))
        {
            var isbnMatch = existing.FirstOrDefault(e => e.NormalizedIsbn == normIsbn);
            if (isbnMatch is not null)
            {
                return new DuplicateMatchInfo(
                    DuplicateMatchKind.ExactIsbn, isbnMatch.Id, isbnMatch.Title, isbnMatch.PublicationYear,
                    isbnMatch.Attachments.Any(a => a.IsCurrent),
                    $"Matches existing source ISBN ({candidate.Isbn}).");
            }
        }

        var normTitle = AcademicSource.NormalizeTitle(candidate.Title);
        if (normTitle.Length >= 8)
        {
            var titleMatch = existing.FirstOrDefault(e =>
                e.NormalizedTitle == normTitle &&
                (!candidate.PublicationYear.HasValue || !e.PublicationYear.HasValue || e.PublicationYear == candidate.PublicationYear));
            if (titleMatch is not null)
            {
                return new DuplicateMatchInfo(
                    DuplicateMatchKind.ProbableMetadata, titleMatch.Id, titleMatch.Title, titleMatch.PublicationYear,
                    titleMatch.Attachments.Any(a => a.IsCurrent),
                    "Probable duplicate: matching normalized title and publication year.");
            }
        }

        return null;
    }

    private async Task<string> CopyToManagedSourceFolderAsync(
        Guid researcherId,
        Guid workspaceId,
        Guid sourceId,
        string storedFileName,
        string externalFilePath,
        CancellationToken cancellationToken)
    {
        var workspaceRoot = await workspaceStorage.EnsureWorkspaceDirectoriesAsync(researcherId, workspaceId, cancellationToken).ConfigureAwait(false);
        var sourceDir = DiskCachePathValidator.ValidatePathWithinRoot(
            workspaceRoot, Path.Combine(workspaceRoot, "Sources", sourceId.ToString("D")));
        Directory.CreateDirectory(sourceDir);

        var destPath = DiskCachePathValidator.ValidatePathWithinRoot(sourceDir, Path.Combine(sourceDir, storedFileName));
        var tempPath = destPath + ".tmp";

        await using (var src = File.OpenRead(externalFilePath))
        await using (var dst = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            await src.CopyToAsync(dst, cancellationToken).ConfigureAwait(false);
        }

        File.Move(tempPath, destPath, overwrite: true);
        return destPath;
    }

    private string GetManagedSourceFilePath(Guid researcherId, Guid workspaceId, Guid sourceId, string storedFileName)
    {
        var workspaceRoot = workspaceStorage.GetWorkspaceRootPath(researcherId, workspaceId);
        return DiskCachePathValidator.ValidatePathWithinRoot(
            workspaceRoot, Path.Combine(workspaceRoot, "Sources", sourceId.ToString("D"), storedFileName));
    }

    private static void TryDeleteManagedFileQuietly(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup of failed compensation file.
        }
    }

    private static string ResolveInitialTitle(string? bibTitle, string? extractedTitle, string effectiveOriginalFileName)
    {
        if (!string.IsNullOrWhiteSpace(bibTitle) && !BibliographicMetadataExtractor.IsInternalStorageIdentifier(bibTitle))
        {
            return bibTitle.Trim();
        }

        if (!string.IsNullOrWhiteSpace(extractedTitle) && !BibliographicMetadataExtractor.IsInternalStorageIdentifier(extractedTitle))
        {
            return extractedTitle.Trim();
        }

        var stem = Path.GetFileNameWithoutExtension(effectiveOriginalFileName).Trim();
        if (!string.IsNullOrWhiteSpace(stem) && !BibliographicMetadataExtractor.IsInternalStorageIdentifier(stem))
        {
            return stem.Replace('_', ' ').Trim();
        }

        return "Untitled Academic Document (Review Metadata)";
    }

    private static void ValidateMetadataRequest(SaveAcademicSourceMetadataRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Title))
        {
            throw new ArgumentException("Source title is required.", nameof(request));
        }

        if (request.PublicationYear.HasValue && request.PublicationYear.Value is < 1400 or > 2100)
        {
            throw new ArgumentException("Publication year must be between 1400 and 2100.", nameof(request));
        }
    }

    private static void ApplyMetadata(AcademicSource source, SaveAcademicSourceMetadataRequest r)
    {
        source.Title = Truncate(r.Title, AcademicSource.MaxTitleLength)!;
        source.NormalizedTitle = AcademicSource.NormalizeTitle(source.Title);
        source.PublicationYear = r.PublicationYear;
        source.PublicationDate = Truncate(r.PublicationDate, 60);
        source.SourceType = r.SourceType;
        source.JournalOrConference = Truncate(r.JournalOrConference, AcademicSource.MaxShortFieldLength);
        source.Publisher = Truncate(r.Publisher, AcademicSource.MaxShortFieldLength);
        source.Edition = Truncate(r.Edition, 80);
        source.Volume = Truncate(r.Volume, 60);
        source.Issue = Truncate(r.Issue, 60);
        source.PageRange = Truncate(r.PageRange, 80);
        if (r.ArticleNumber is not null) source.ArticleNumber = Truncate(r.ArticleNumber, 80);
        source.Doi = Truncate(r.Doi, 200);
        source.NormalizedDoi = AcademicSource.NormalizeDoi(r.Doi);
        source.Isbn = Truncate(r.Isbn, 60);
        source.NormalizedIsbn = AcademicSource.NormalizeIsbn(r.Isbn);
        source.Issn = Truncate(r.Issn, 60);
        source.Url = Truncate(r.Url, 1000);
        source.Abstract = Truncate(r.Abstract, AcademicSource.MaxAbstractLength);
        source.Keywords = Truncate(r.Keywords, 1000);
        source.Language = Truncate(r.Language, 80);
        source.Institution = Truncate(r.Institution, AcademicSource.MaxShortFieldLength);
        source.AccessDate = Truncate(r.AccessDate, 60);
        source.UserNotes = Truncate(r.UserNotes, AcademicSource.MaxNotesLength);
        source.MetadataProvenance = r.MetadataProvenance;

        var order = 0;
        foreach (var a in r.Authors.Where(x => !string.IsNullOrWhiteSpace(x.DisplayName)))
        {
            source.Authors.Add(new AcademicAuthor
            {
                Id = a.Id == Guid.Empty ? Guid.NewGuid() : a.Id,
                AcademicSourceId = source.Id,
                DisplayName = Truncate(a.DisplayName, 200)!,
                FamilyName = Truncate(a.FamilyName, 120),
                GivenName = Truncate(a.GivenName, 120),
                IsOrganization = a.IsOrganization,
                DisplayOrder = order++
            });
        }

        var seenTags = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rawTag in r.Tags.Where(t => !string.IsNullOrWhiteSpace(t)))
        {
            var norm = SourceTag.NormalizeTag(rawTag);
            if (seenTags.Add(norm))
            {
                source.Tags.Add(new SourceTag
                {
                    Id = Guid.NewGuid(),
                    AcademicSourceId = source.Id,
                    Name = Truncate(rawTag.Trim(), 80)!,
                    NormalizedName = Truncate(norm, 80)!
                });
            }
        }
    }

    private static Task<AcademicSource?> LoadFullSourceAsync(
        ScholarDbContext context,
        Guid workspaceId,
        Guid sourceId,
        bool asNoTracking,
        CancellationToken cancellationToken)
    {
        IQueryable<AcademicSource> q = context.AcademicSources
            .Include(s => s.Authors)
            .Include(s => s.Tags)
            .Include(s => s.Attachments)
            .Include(s => s.Revisions)
            .Include(s => s.ExtractedDocuments);

        if (asNoTracking) q = q.AsNoTracking();
        return q.FirstOrDefaultAsync(s => s.Id == sourceId && s.WorkspaceId == workspaceId, cancellationToken);
    }

    private static AcademicSourceSummaryDto MapSummary(AcademicSource s, int chunkCount)
    {
        var currentAtt = s.Attachments.FirstOrDefault(a => a.IsCurrent);
        return new AcademicSourceSummaryDto(
            s.Id,
            s.WorkspaceId,
            s.Title,
            FormatAuthors(s.Authors),
            s.PublicationYear,
            s.SourceType,
            s.JournalOrConference,
            s.Doi,
            s.MetadataProvenance,
            s.ProcessingStatus,
            s.SemanticIndexingStatus,
            s.LifecycleStatus,
            HasAttachment: currentAtt is not null,
            OriginalFileName: currentAtt?.OriginalFileName,
            ChunkCount: chunkCount,
            Tags: ReferenceScopeMetadata.FilterUserTags(s.Tags.OrderBy(t => t.Name).Select(t => t.Name)),
            CreatedUtc: s.CreatedUtc,
            UpdatedUtc: s.UpdatedUtc);
    }

    private AcademicSourceDetailDto MapDetail(AcademicSource s, Guid researcherId, bool isWorkspaceArchived, int currentChunkCount)
    {
        var currentAtt = s.Attachments.FirstOrDefault(a => a.IsCurrent);
        var managedPath = currentAtt is null
            ? null
            : GetManagedSourceFilePath(researcherId, s.WorkspaceId, s.Id, currentAtt.StoredFileName);

        var currentExt = s.ExtractedDocuments.FirstOrDefault(e => e.IsCurrent);
        ExtractedDocumentDto? extractedDto = null;
        if (currentExt is not null)
        {
            IReadOnlyList<DocumentLocationEntry> locs = [];
            if (!string.IsNullOrWhiteSpace(currentExt.StructureSummaryJson))
            {
                try
                {
                    locs = JsonSerializer.Deserialize<List<DocumentLocationEntry>>(currentExt.StructureSummaryJson, JsonOptions) ?? [];
                }
                catch
                {
                    locs = [];
                }
            }

            extractedDto = new ExtractedDocumentDto(
                currentExt.Id, currentExt.SourceRevisionId, currentExt.ExtractorName,
                currentExt.FullText, currentExt.PageCount, currentExt.CharacterCount,
                currentExt.EstimatedTokenCount, currentExt.HasReadableText, locs,
                currentExt.WarningsSummary, currentExt.ExtractedUtc);
        }

        return new AcademicSourceDetailDto(
            s.Id, s.WorkspaceId, s.Title, s.PublicationYear, s.PublicationDate, s.SourceType,
            s.JournalOrConference, s.Publisher, s.Edition, s.Volume, s.Issue, s.PageRange,
            s.Doi, s.Isbn, s.Issn, s.Url, s.Abstract, s.Keywords, s.Language, s.Institution,
            s.AccessDate, s.UserNotes, s.MetadataProvenance, s.ProcessingStatus, s.ProcessingError,
            s.SemanticIndexingStatus, s.LifecycleStatus, s.CurrentRevisionId, s.IsCitedInDocuments,
            isWorkspaceArchived, s.ConcurrencyVersion, s.CreatedUtc, s.UpdatedUtc, managedPath,
            s.Authors.OrderBy(a => a.DisplayOrder).Select(a => new AcademicAuthorDto(a.Id, a.DisplayName, a.FamilyName, a.GivenName, a.IsOrganization, a.DisplayOrder)).ToList(),
            ReferenceScopeMetadata.FilterUserTags(s.Tags.OrderBy(t => t.Name).Select(t => t.Name)),
            s.Attachments.OrderByDescending(a => a.UploadedUtc).Select(a => new SourceAttachmentDto(a.Id, a.SourceRevisionId, a.OriginalFileName, a.StoredFileName, a.FileExtension, a.MimeType, a.SizeBytes, a.ContentHash, a.IsCurrent, a.UploadedUtc)).ToList(),
            s.Revisions.OrderByDescending(r => r.RevisionNumber).Select(r => new SourceRevisionDto(r.Id, r.RevisionNumber, r.ContentHash, r.OriginalFileName, r.StoredFileName, r.ChangeSummary, r.CreatedUtc)).ToList(),
            extractedDto,
            currentChunkCount);
    }

    private async Task<Guid> EnsureAuthorizedReadAsync(Guid workspaceId, CancellationToken cancellationToken)
    {
        var (researcherId, _) = await EnsureAuthorizedReadWithStatusAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        return researcherId;
    }

    private async Task<(Guid ResearcherId, bool IsArchived)> EnsureAuthorizedReadWithStatusAsync(Guid workspaceId, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        }

        await workspaceService.EnsureAuthorizedOwnerAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var ctx = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var status = await ctx.Workspaces
            .AsNoTracking()
            .Where(w => w.Id == workspaceId)
            .Select(w => w.Status)
            .FirstAsync(cancellationToken)
            .ConfigureAwait(false);
        return (currentUser.ResearcherId.Value, status == WorkspaceStatus.Archived);
    }

    private async Task<Guid> EnsureAuthorizedEditableAsync(Guid workspaceId, CancellationToken cancellationToken)
    {
        var (researcherId, isArchived) = await EnsureAuthorizedReadWithStatusAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        if (isArchived)
        {
            throw new InvalidOperationException("This workspace is archived and read-only. Restore the workspace before modifying sources.");
        }

        return researcherId;
    }

    private void InvalidateWorkspaceCache(Guid researcherId, Guid workspaceId)
    {
        memoryCache.InvalidateWorkspace(workspaceId);
        memoryCache.Remove(CacheKeyBuilder.ForWorkspace(workspaceId, "sources", researcherId.ToString("N")));
    }

    private static string FormatAuthors(IEnumerable<AcademicAuthor> authors)
    {
        var names = authors.OrderBy(a => a.DisplayOrder).Select(a => a.DisplayName).ToList();
        return names.Count == 0 ? "Unknown author" : string.Join("; ", names);
    }

    private static bool ContainsInsensitive(string? haystack, string needle) =>
        !string.IsNullOrWhiteSpace(haystack) && haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);

    private static string? Truncate(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length <= maxLen ? trimmed : trimmed[..maxLen];
    }

    private static string GetMimeType(string ext) => ext switch
    {
        ".pdf" => "application/pdf",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".md" => "text/markdown",
        _ => "text/plain"
    };
}
