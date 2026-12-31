using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Sources;

namespace SkiliteScholar.Infrastructure.Citations;

/// <summary>
/// Unified workspace-scoped Reference Library service backed directly by AcademicSource.
/// Ensures zero duplication between Sources, RAG Knowledge Base, References, and Research Writer.
/// Supports BibTeX, RIS, EndNote tagged text, and structured JSON import, BibTeX &amp; RIS export,
/// duplicate detection and lossless merging, metadata completeness tracking, and safe deletion.
/// </summary>
public sealed class UnifiedReferenceLibraryService(
    IDbContextFactory<ScholarDbContext> dbFactory,
    ICurrentUserContext currentUser,
    IReferenceMetadataParser metadataParser,
    TimeProvider timeProvider,
    ILogger<UnifiedReferenceLibraryService> logger,
    IWorkspaceStorageService? workspaceStorage = null,
    IBibliographicIdentityService? identityService = null,
    IMemoryCacheService? memoryCache = null,
    ReferenceMetadataChanges? metadataChanges = null) : IUnifiedReferenceLibraryService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };

    public async Task<IReadOnlyList<WorkspaceReferenceDto>> ListForWorkspaceAsync(
        Guid workspaceId,
        string? searchQuery = null,
        AcademicSourceType? typeFilter = null,
        CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var query = db.AcademicSources
            .AsNoTracking()
            .Include(s => s.Authors)
            .Include(s => s.Attachments)
            .Include(s => s.Tags)
            .Where(s => s.WorkspaceId == workspaceId && s.LifecycleStatus == SourceLifecycleStatus.Active);

        if (typeFilter.HasValue)
        {
            query = query.Where(s => s.SourceType == typeFilter.Value);
        }

        var items = await query.OrderByDescending(s => s.UpdatedUtc).ToListAsync(cancellationToken).ConfigureAwait(false);
        var citationCounts = await BuildCurrentUsageCountsAsync(db, workspaceId, cancellationToken).ConfigureAwait(false);

        var dtos = items.Select(s => MapToDto(s, citationCounts.GetValueOrDefault(s.Id, 0))).ToList();

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            var tokens = TokenizeSearchQuery(searchQuery);
            if (tokens.Count > 0)
            {
                dtos = dtos.Where(r => MatchesAllSearchTokens(r, tokens)).ToList();
            }
        }

        return dtos;
    }

    private static async Task<IReadOnlyDictionary<Guid, int>> BuildCurrentUsageCountsAsync(
        ScholarDbContext db, Guid workspaceId, CancellationToken cancellationToken)
    {
        var anchors = await db.DocumentCitationAnchors.AsNoTracking()
            .Where(a => a.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (anchors.Count == 0) return new Dictionary<Guid, int>();
        var sectionIds = anchors.Select(a => a.ResearchDocumentSectionId).Distinct().ToList();
        var sections = await db.ResearchDocumentSections.AsNoTracking()
            .Where(s => s.ResearchDocument!.WorkspaceId == workspaceId && sectionIds.Contains(s.Id))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return CurrentCitationInventory.CountWorks(sections, anchors);
    }

    private static List<string> TokenizeSearchQuery(string query)
    {
        var norm = NormalizeForSearch(query);
        return norm.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    private static string NormalizeForSearch(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var formD = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(formD.Length);
        foreach (var ch in formD)
        {
            var cat = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
            else if (ch is '/' or '.')
            {
                // Preserve DOI/identifier punctuation in a parallel pass while also allowing space-separated word matching
                sb.Append(' ');
            }
            else
            {
                sb.Append(' ');
            }
        }
        return sb.ToString();
    }

    private static bool MatchesAllSearchTokens(WorkspaceReferenceDto r, IReadOnlyList<string> tokens)
    {
        // Build combined searchable haystack across title, full author names, individual surnames,
        // DOI, ISBN, ISSN, citation key, year, journal/conference, publisher, keywords, and attached filename.
        var rawComposite = string.Join(" ",
            r.Title,
            r.AuthorsDisplay,
            string.Join(" ", r.Authors.Select(a => $"{a.FamilyName} {a.GivenName} {a.DisplayName}")),
            r.Doi ?? string.Empty,
            r.Isbn ?? string.Empty,
            r.Issn ?? string.Empty,
            r.CitationKey,
            r.YearDisplay,
            r.JournalOrConference ?? string.Empty,
            r.Publisher ?? string.Empty,
            r.Keywords ?? string.Empty,
            r.OriginalFileName ?? string.Empty);

        var normalizedHaystack = NormalizeForSearch(rawComposite);
        var compactHaystack = normalizedHaystack.Replace(" ", string.Empty, StringComparison.Ordinal);

        foreach (var token in tokens)
        {
            if (normalizedHaystack.Contains(token, StringComparison.Ordinal)) continue;
            if (compactHaystack.Contains(token, StringComparison.Ordinal)) continue;
            return false;
        }
        return true;
    }

    public async Task<WorkspaceReferenceDto?> GetByIdAsync(Guid workspaceId, Guid referenceId, CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var src = await db.AcademicSources
            .AsNoTracking()
            .Include(s => s.Authors)
            .Include(s => s.Attachments)
            .Include(s => s.Tags)
            .FirstOrDefaultAsync(s => s.WorkspaceId == workspaceId && s.Id == referenceId, cancellationToken)
            .ConfigureAwait(false);
        if (src is null) return null;

        var counts = await BuildCurrentUsageCountsAsync(db, workspaceId, cancellationToken).ConfigureAwait(false);
        var count = counts.GetValueOrDefault(referenceId, 0);

        return MapToDto(src, count);
    }

    public async Task<WorkspaceReferenceDto> SaveReferenceAsync(SaveReferenceRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Title))
        {
            throw new InvalidOperationException("Reference title is required.");
        }

        await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        AcademicSource entity;
        Dictionary<string, string?>? previousMetadata = null;
        if (request.ReferenceId.HasValue)
        {
            entity = await db.AcademicSources
                .Include(s => s.Authors)
                .Include(s => s.Attachments)
                .Include(s => s.Tags)
                .FirstOrDefaultAsync(s => s.WorkspaceId == request.WorkspaceId && s.Id == request.ReferenceId.Value, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new InvalidOperationException("Reference record was not found.");

            if (request.ExpectedConcurrencyVersion.HasValue && entity.ConcurrencyVersion != request.ExpectedConcurrencyVersion.Value)
            {
                throw new SourceConcurrencyException(
                    $"Reference \"{entity.Title}\" was modified concurrently (expected version {request.ExpectedConcurrencyVersion.Value}, current {entity.ConcurrencyVersion}). Reload before saving.");
            }

            previousMetadata = ReferenceReconciliationService.CaptureMetadata(entity);
            // Replace author list cleanly
            db.AcademicAuthors.RemoveRange(entity.Authors);
            entity.Authors.Clear();
        }
        else
        {
            entity = new AcademicSource
            {
                Id = Guid.NewGuid(),
                WorkspaceId = request.WorkspaceId,
                MetadataProvenance = request.ProvenanceOverride ?? MetadataProvenance.Manual,
                ProcessingStatus = DocumentProcessingStatus.MetadataOnly,
                SemanticIndexingStatus = SemanticIndexingStatus.NotIndexed,
                LifecycleStatus = SourceLifecycleStatus.Active,
                CreatedUtc = utcNow
            };
            db.AcademicSources.Add(entity);
        }

        var origins = ReferenceReconciliationService.DeserializeOrigins(entity.FieldProvenanceJson);
        var saveOrigin = request.ProvenanceOverride switch
        {
            MetadataProvenance.ImportedBibTeX => MetadataFieldOrigin.ImportedBibTex,
            MetadataProvenance.ImportedRis => MetadataFieldOrigin.ImportedRis,
            MetadataProvenance.ImportedEndNote => MetadataFieldOrigin.ImportedEndNote,
            MetadataProvenance.EnrichedScholarly => MetadataFieldOrigin.ScholarlyProvider,
            MetadataProvenance.InferredFromDocument => MetadataFieldOrigin.ExtractedFrontMatter,
            _ => MetadataFieldOrigin.ResearcherConfirmed
        };

        void StampIfChangedOrPopulated(string key, string? oldVal, string? newVal)
        {
            if (string.IsNullOrWhiteSpace(newVal)) return;
            if (!request.ReferenceId.HasValue || !string.Equals(oldVal?.Trim(), newVal.Trim(), StringComparison.Ordinal))
            {
                origins[key] = saveOrigin;
            }
            else if (saveOrigin == MetadataFieldOrigin.ResearcherConfirmed && !origins.ContainsKey(key))
            {
                origins[key] = MetadataFieldOrigin.ResearcherConfirmed;
            }
        }

        var newTitle = request.Title.Trim();
        var newJournal = CleanOpt(request.JournalOrConference);
        var newPublisher = CleanOpt(request.Publisher);
        var newVolume = CleanOpt(request.Volume);
        var newIssue = CleanOpt(request.Issue);
        var newPages = CleanOpt(request.PageRange);
        var newDoi = CleanOpt(request.Doi);
        var newIsbn = CleanOpt(request.Isbn);
        var newIssn = CleanOpt(request.Issn);
        var newUrl = CleanOpt(request.Url);
        var newAbstract = CleanOpt(request.Abstract);

        StampIfChangedOrPopulated("title", entity.Title, newTitle);
        StampIfChangedOrPopulated("sourceType", entity.SourceType.ToString(), request.SourceType.ToString());
        StampIfChangedOrPopulated("edition", entity.Edition, CleanOpt(request.Edition));
        StampIfChangedOrPopulated("year", entity.PublicationYear?.ToString(), request.PublicationYear?.ToString());
        StampIfChangedOrPopulated("journalOrConference", entity.JournalOrConference, newJournal);
        StampIfChangedOrPopulated("publisher", entity.Publisher, newPublisher);
        StampIfChangedOrPopulated("volume", entity.Volume, newVolume);
        StampIfChangedOrPopulated("issue", entity.Issue, newIssue);
        StampIfChangedOrPopulated("pageRange", entity.PageRange, newPages);
        if (request.ArticleNumber is not null) StampIfChangedOrPopulated("articleNumber", entity.ArticleNumber, CleanOpt(request.ArticleNumber));
        StampIfChangedOrPopulated("doi", entity.Doi, newDoi);
        StampIfChangedOrPopulated("isbn", entity.Isbn, newIsbn);
        StampIfChangedOrPopulated("issn", entity.Issn, newIssn);
        StampIfChangedOrPopulated("url", entity.Url, newUrl);
        StampIfChangedOrPopulated("abstract", entity.Abstract, newAbstract);

        entity.Title = newTitle;
        entity.NormalizedTitle = AcademicSource.NormalizeTitle(entity.Title);
        entity.SourceType = request.SourceType;
        entity.PublicationYear = request.PublicationYear;
        entity.PublicationDate = CleanOpt(request.PublicationDate);
        entity.JournalOrConference = newJournal;
        entity.Publisher = newPublisher;
        entity.Edition = CleanOpt(request.Edition);
        entity.Volume = newVolume;
        entity.Issue = newIssue;
        entity.PageRange = newPages;
        if (request.ArticleNumber is not null) entity.ArticleNumber = CleanOpt(request.ArticleNumber);
        entity.Doi = newDoi;
        entity.NormalizedDoi = AcademicSource.NormalizeDoi(entity.Doi);
        entity.Isbn = newIsbn;
        entity.NormalizedIsbn = AcademicSource.NormalizeIsbn(entity.Isbn);
        entity.Issn = newIssn;
        entity.Url = newUrl;
        entity.AccessDate = CleanOpt(request.AccessDate);
        entity.Abstract = newAbstract;
        entity.Keywords = CleanOpt(request.Keywords);
        entity.Language = CleanOpt(request.Language);
        entity.Institution = CleanOpt(request.Institution);
        entity.VerificationStatus = request.VerificationStatus;
        if (request.ProvenanceOverride.HasValue) entity.MetadataProvenance = request.ProvenanceOverride.Value;
        entity.UpdatedUtc = utcNow;
        entity.ConcurrencyVersion++;

        var order = 0;
        var savedAuthorInputs = new List<ReferenceAuthorInput>();
        foreach (var a in request.Authors.Where(x => !string.IsNullOrWhiteSpace(x.DisplayName)))
        {
            var (family, given) = ParseAuthorNameParts(a.DisplayName, a.FamilyName, a.GivenName, a.IsOrganization);
            var author = new AcademicAuthor
            {
                Id = Guid.NewGuid(),
                AcademicSourceId = entity.Id,
                DisplayName = a.DisplayName.Trim(),
                FamilyName = family,
                GivenName = given,
                IsOrganization = a.IsOrganization,
                IsEditor = a.IsEditor,
                DisplayOrder = order++
            };
            db.AcademicAuthors.Add(author);
            entity.Authors.Add(author);
            savedAuthorInputs.Add(new ReferenceAuthorInput(author.DisplayName, author.FamilyName, author.GivenName, author.IsOrganization, author.IsEditor));
        }
        if (savedAuthorInputs.Count > 0)
        {
            origins["authors"] = saveOrigin;
        }

        // Persist scope & citation key directly into first-class indexed columns and clean legacy __ref: tags
        var currentScope = ReferenceScopeMetadata.ReadFromSource(entity);
        if (request.CitationKey is not null)
        {
            var cleanKey = ReferenceScopeMetadata.SanitizeCitationKey(request.CitationKey);
            entity.CitationKey = string.IsNullOrWhiteSpace(cleanKey) ? null : cleanKey;
        }
        else if (string.IsNullOrWhiteSpace(entity.CitationKey))
        {
            entity.CitationKey = ReferenceScopeMetadata.GenerateDefaultCitationKey(entity);
        }

        if (request.GroundsResearchDesign.HasValue) entity.GroundsResearchDesign = request.GroundsResearchDesign.Value;
        else entity.GroundsResearchDesign = currentScope.GroundsResearchDesign;

        if (request.ActiveInReportCitations.HasValue) entity.ActiveInReportCitations = request.ActiveInReportCitations.Value;
        else entity.ActiveInReportCitations = currentScope.ActiveInReportCitations;

        if (request.ProjectRelevance.HasValue) entity.RelevanceStatus = request.ProjectRelevance.Value;
        else entity.RelevanceStatus = currentScope.Relevance;

        var legacySystemTags = entity.Tags.Where(t => ReferenceScopeMetadata.IsSystemTag(t.Name)).ToList();
        if (legacySystemTags.Count > 0)
        {
            db.SourceTags.RemoveRange(legacySystemTags);
            foreach (var st in legacySystemTags) entity.Tags.Remove(st);
        }

        // Recompute authoritative citation readiness and persist field provenance
        var idSvc = identityService ?? new BibliographicIdentityAndQualityService(new BibliographicMetadataExtractor());
        var quality = idSvc.AssessQuality(
            entity.Title, savedAuthorInputs, entity.PublicationYear, entity.JournalOrConference,
            entity.Publisher, entity.Doi, entity.Url, entity.PageRange, entity.SourceType, origins);
        entity.CitationReadinessStatus = quality.Status;
        entity.FieldProvenanceJson = JsonSerializer.Serialize(origins, JsonOpts);

        var currentMetadata = ReferenceReconciliationService.CaptureMetadata(entity);
        var changedFields = previousMetadata is null ? currentMetadata.Keys.ToArray()
            : currentMetadata.Keys.Where(key => previousMetadata[key] != currentMetadata[key]).ToArray();
        if (previousMetadata is not null && changedFields.Length > 0)
            db.ReferenceMetadataRevisions.Add(new ReferenceMetadataRevision
            {
                Id = Guid.NewGuid(), ReferenceId = entity.Id, WorkspaceId = request.WorkspaceId,
                ResearcherId = currentUser.ResearcherId!.Value, Revision = entity.ConcurrencyVersion,
                BeforeJson = JsonSerializer.Serialize(previousMetadata, JsonOpts), AfterJson = JsonSerializer.Serialize(currentMetadata, JsonOpts),
                Origin = saveOrigin.ToString(), CreatedUtc = utcNow
            });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var refreshPending = false;
        try { memoryCache?.InvalidateReferenceMetadata(request.WorkspaceId, entity.Id); }
        catch (Exception ex) { refreshPending = true; logger.LogWarning(ex, "Saved reference cache refresh failed for {ReferenceId}", entity.Id); }
        if (metadataChanges?.Publish(new(currentUser.ResearcherId!.Value, request.WorkspaceId, entity.Id, entity.ConcurrencyVersion, changedFields)) == false)
            refreshPending = true;

        var count = await db.DocumentCitationAnchors.AsNoTracking()
            .CountAsync(a => a.WorkspaceId == request.WorkspaceId && a.ReferenceId == entity.Id, cancellationToken)
            .ConfigureAwait(false);
        return MapToDto(entity, count) with { MetadataRefreshPending = refreshPending };
    }

    public async Task DeleteReferenceAsync(Guid workspaceId, Guid referenceId, bool forceDeleteCited = false, CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await db.AcademicSources
            .FirstOrDefaultAsync(s => s.WorkspaceId == workspaceId && s.Id == referenceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Reference record was not found.");

        var citeCount = await db.DocumentCitationAnchors
            .CountAsync(a => a.WorkspaceId == workspaceId && a.ReferenceId == referenceId, cancellationToken)
            .ConfigureAwait(false);

        if (citeCount > 0 && !forceDeleteCited)
        {
            throw new InvalidOperationException(
                $"Cannot delete \"{entity.Title}\" because it is cited {citeCount} time(s) in the research document. Remove its citations or confirm force deletion.");
        }

        if (citeCount > 0)
        {
            // Mark affected anchors broken (ReferenceId = null) so broken citation diagnostics surface them honestly
            var anchors = await db.DocumentCitationAnchors
                .Where(a => a.WorkspaceId == workspaceId && a.ReferenceId == referenceId)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            foreach (var a in anchors) a.ReferenceId = null;
        }

        db.AcademicSources.Remove(entity);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        InvalidateWorkspaceCache(workspaceId);

        // Clean up managed source directory on disk after DB commit so files are not orphaned
        if (workspaceStorage is not null && currentUser.ResearcherId.HasValue)
        {
            try
            {
                var sourceDir = Path.Combine(workspaceStorage.GetWorkspaceRootPath(currentUser.ResearcherId.Value, workspaceId), "Sources", referenceId.ToString("D"));
                if (Directory.Exists(sourceDir))
                {
                    Directory.Delete(sourceDir, recursive: true);
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Best-effort disk cleanup skipped for deleted reference {ReferenceId}", referenceId);
            }
        }
    }

    public async Task<WorkspaceReferenceImportPreviewDto> PreviewImportFileAsync(Guid workspaceId, string filePath, CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new WorkspaceReferenceImportPreviewDto(false, "Unknown", string.Empty, 0, 0, 0, 0, 0, [], [], "Selected file was not found.");
        }

        var fileName = Path.GetFileName(filePath);
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        var rawCandidates = new List<RawImportedRecord>();
        var fileWarnings = new List<string>();
        string detectedFormat;

        if (ext == ".json")
        {
            detectedFormat = "JSON";
            var content = await File.ReadAllTextAsync(filePath, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
            rawCandidates.AddRange(ParseStructuredJson(content, fileWarnings));
        }
        else
        {
            // Consolidate BibTeX (.bib/.bibtex), RIS (.ris), EndNote XML (.xml), and EndNote Tagged (.enw/.txt) on IReferenceMetadataParser
            var parsed = await metadataParser.ParseFileAsync(filePath, cancellationToken).ConfigureAwait(false);
            if (!parsed.Succeeded)
            {
                return new WorkspaceReferenceImportPreviewDto(false, parsed.FormatName, fileName, 0, 0, 0, 0, 0, [], parsed.FileWarnings, parsed.ErrorMessage);
            }
            detectedFormat = parsed.FormatName;
            fileWarnings.AddRange(parsed.FileWarnings);
            foreach (var c in parsed.Candidates)
            {
                var m = c.Metadata;
                rawCandidates.Add(new RawImportedRecord(
                    m.Title, m.SourceType,
                    m.Authors.Select(a => new ReferenceAuthorInput(a.DisplayName, a.FamilyName, a.GivenName, a.IsOrganization, a.IsEditor)).ToList(),
                    m.PublicationYear, m.JournalOrConference, m.Publisher, m.Volume, m.Issue, m.PageRange,
                    m.Doi, m.Isbn, m.Issn, m.Url, m.Abstract, m.Keywords, m.Institution, m.Edition, m.AccessDate, c.Warnings, m.ArticleNumber));
            }
        }

        // Cross-check against existing workspace references for duplicates and already-in-workspace indicators
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await db.AcademicSources.AsNoTracking()
            .Where(s => s.WorkspaceId == workspaceId && s.LifecycleStatus == SourceLifecycleStatus.Active)
            .Select(s => new { s.Id, s.NormalizedTitle, s.NormalizedDoi, s.NormalizedIsbn, s.PublicationYear })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var previewCandidates = new List<ReferenceImportCandidatePreviewDto>();
        var seenDois = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in rawCandidates)
        {
            var isValid = !string.IsNullOrWhiteSpace(raw.Title);
            var normDoi = AcademicSource.NormalizeDoi(raw.Doi);
            var normIsbn = AcademicSource.NormalizeIsbn(raw.Isbn);
            var normTitle = AcademicSource.NormalizeTitle(raw.Title);

            var existingMatch = existing.FirstOrDefault(e =>
                (!string.IsNullOrWhiteSpace(normDoi) && e.NormalizedDoi == normDoi) ||
                (!string.IsNullOrWhiteSpace(normIsbn) && e.NormalizedIsbn == normIsbn) ||
                (!string.IsNullOrWhiteSpace(normTitle) && e.NormalizedTitle == normTitle && (e.PublicationYear == raw.PublicationYear || raw.PublicationYear is null)));

            var alreadyInWorkspace = existingMatch is not null;
            var intraFileDup = (!string.IsNullOrWhiteSpace(normDoi) && !seenDois.Add(normDoi)) ||
                               (!string.IsNullOrWhiteSpace(normTitle) && !seenTitles.Add($"{normTitle}|{raw.PublicationYear}"));

            var incomplete = raw.Authors.Count == 0 || !raw.PublicationYear.HasValue || string.IsNullOrWhiteSpace(raw.Title);
            var warnings = new List<string>(raw.Warnings);
            if (alreadyInWorkspace) warnings.Add("Already exists in this workspace.");
            else if (intraFileDup) warnings.Add("Duplicate entry detected within the import file.");
            if (incomplete) warnings.Add("Incomplete bibliographic metadata (review authors/year).");

            previewCandidates.Add(new ReferenceImportCandidatePreviewDto(
                Guid.NewGuid(), raw.Title, raw.SourceType, raw.Authors, raw.PublicationYear,
                raw.JournalOrConference, raw.Publisher, raw.Volume, raw.Issue, raw.PageRange,
                raw.Doi, raw.Isbn, raw.Issn, raw.Url, raw.Abstract, raw.Keywords, raw.Institution,
                raw.Edition, raw.AccessDate, isValid, alreadyInWorkspace || intraFileDup, alreadyInWorkspace,
                existingMatch?.Id, incomplete, warnings, raw.ArticleNumber));
        }

        return new WorkspaceReferenceImportPreviewDto(
            Succeeded: true,
            DetectedFormat: detectedFormat,
            FileName: fileName,
            TotalDetected: previewCandidates.Count,
            ValidCount: previewCandidates.Count(c => c.IsValid),
            PotentialDuplicateCount: previewCandidates.Count(c => c.IsPotentialDuplicate),
            IncompleteMetadataCount: previewCandidates.Count(c => c.HasIncompleteMetadata),
            AlreadyInWorkspaceCount: previewCandidates.Count(c => c.AlreadyInWorkspace),
            Candidates: previewCandidates,
            FileWarnings: fileWarnings);
    }

    public async Task<IReadOnlyList<WorkspaceReferenceDto>> CommitImportAsync(
        Guid workspaceId,
        IReadOnlyList<ReferenceImportCandidatePreviewDto> selectedCandidates,
        string detectedFormat,
        CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        var provenance = detectedFormat switch
        {
            "BibTeX" => MetadataProvenance.ImportedBibTeX,
            "RIS" => MetadataProvenance.ImportedRis,
            "EndNote Tagged" => MetadataProvenance.ImportedEndNote,
            "JSON" => MetadataProvenance.ImportedJson,
            _ => MetadataProvenance.Manual
        };

        var created = new List<WorkspaceReferenceDto>();
        foreach (var c in selectedCandidates.Where(x => x.IsValid))
        {
            var saved = await SaveReferenceAsync(new SaveReferenceRequest(
                WorkspaceId: workspaceId,
                ReferenceId: null,
                Title: c.Title,
                SourceType: c.SourceType,
                Authors: c.Authors,
                PublicationYear: c.PublicationYear,
                JournalOrConference: c.JournalOrConference,
                Publisher: c.Publisher,
                Edition: c.Edition,
                Volume: c.Volume,
                Issue: c.Issue,
                PageRange: c.PageRange,
                Doi: c.Doi,
                Isbn: c.Isbn,
                Issn: c.Issn,
                Url: c.Url,
                AccessDate: c.AccessDate,
                Abstract: c.Abstract,
                Keywords: c.Keywords,
                Institution: c.Institution,
                VerificationStatus: c.HasIncompleteMetadata ? EvidenceVerificationStatus.NeedsReview : EvidenceVerificationStatus.Unverified,
                ProvenanceOverride: provenance, ArticleNumber: c.ArticleNumber), cancellationToken).ConfigureAwait(false);
            created.Add(saved);
        }

        logger.LogInformation("Imported {Count} references ({Format}) into workspace {WorkspaceId}", created.Count, detectedFormat, workspaceId);
        return created;
    }

    public async Task<string> ExportBibTeXAsync(Guid workspaceId, IReadOnlyList<Guid>? referenceIds = null, CancellationToken cancellationToken = default)
    {
        var refs = await ListForWorkspaceAsync(workspaceId, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (referenceIds is { Count: > 0 })
        {
            var filter = referenceIds.ToHashSet();
            refs = refs.Where(r => filter.Contains(r.Id)).ToList();
        }

        var sb = new StringBuilder();
        var usedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var r in refs)
        {
            var bibType = r.SourceType switch
            {
                AcademicSourceType.Book => "book",
                AcademicSourceType.BookChapter => "incollection",
                AcademicSourceType.ConferencePaper => "inproceedings",
                AcademicSourceType.Thesis => "mastersthesis",
                AcademicSourceType.Dissertation => "phdthesis",
                AcademicSourceType.TechnicalReport or AcademicSourceType.GovernmentReport => "techreport",
                AcademicSourceType.Website => "online",
                AcademicSourceType.Dataset or AcademicSourceType.Standard or AcademicSourceType.SoftwareDocumentation or AcademicSourceType.Other => "misc",
                _ => "article"
            };

            string cleanKeyBase;
            if (!string.IsNullOrWhiteSpace(r.CitationKey))
            {
                cleanKeyBase = ReferenceScopeMetadata.SanitizeCitationKey(r.CitationKey);
            }
            else
            {
                var firstSurname = r.Authors.OrderBy(a => a.DisplayOrder).FirstOrDefault()?.FamilyName ?? "ref";
                cleanKeyBase = Regex.Replace($"{firstSurname}{r.PublicationYear?.ToString() ?? "nd"}", @"[^a-zA-Z0-9]", "");
            }
            if (string.IsNullOrWhiteSpace(cleanKeyBase)) cleanKeyBase = "ref";
            var citeKey = cleanKeyBase;
            var suffix = 2;
            while (!usedKeys.Add(citeKey)) citeKey = $"{cleanKeyBase}_{suffix++}";

            static string FormatBibPerson(ReferenceAuthorDto a) => a.IsOrganization
                ? $"{{{EscapeBib(a.DisplayName)}}}" : !string.IsNullOrWhiteSpace(a.FamilyName) && !string.IsNullOrWhiteSpace(a.GivenName)
                    ? $"{EscapeBib(a.FamilyName)}, {EscapeBib(a.GivenName)}" : EscapeBib(a.DisplayName);

            var primaryAuthors = r.Authors.Where(a => !a.IsEditor).OrderBy(a => a.DisplayOrder).ToList();
            var editors = r.Authors.Where(a => a.IsEditor).OrderBy(a => a.DisplayOrder).ToList();

            sb.AppendLine($"@{bibType}{{{citeKey},");
            sb.AppendLine($"  title = {{{EscapeBib(r.Title)}}},");
            if (primaryAuthors.Count > 0)
            {
                sb.AppendLine($"  author = {{{string.Join(" and ", primaryAuthors.Select(FormatBibPerson))}}},");
            }
            if (editors.Count > 0)
            {
                sb.AppendLine($"  editor = {{{string.Join(" and ", editors.Select(FormatBibPerson))}}},");
            }
            if (r.PublicationYear.HasValue) sb.AppendLine($"  year = {{{r.PublicationYear.Value}}},");
            if (!string.IsNullOrWhiteSpace(r.PublicationDate)) sb.AppendLine($"  date = {{{EscapeBib(r.PublicationDate)}}},");
            if (!string.IsNullOrWhiteSpace(r.JournalOrConference))
            {
                var field = r.SourceType is AcademicSourceType.ConferencePaper or AcademicSourceType.BookChapter ? "booktitle" : "journal";
                sb.AppendLine($"  {field} = {{{EscapeBib(r.JournalOrConference)}}},");
            }
            if (!string.IsNullOrWhiteSpace(r.Publisher)) sb.AppendLine($"  publisher = {{{EscapeBib(r.Publisher)}}},");
            if (!string.IsNullOrWhiteSpace(r.Edition)) sb.AppendLine($"  edition = {{{EscapeBib(r.Edition)}}},");
            if (!string.IsNullOrWhiteSpace(r.Volume)) sb.AppendLine($"  volume = {{{EscapeBib(r.Volume)}}},");
            if (!string.IsNullOrWhiteSpace(r.Issue)) sb.AppendLine($"  number = {{{EscapeBib(r.Issue)}}},");
            if (!string.IsNullOrWhiteSpace(r.PageRange)) sb.AppendLine($"  pages = {{{EscapeBib(r.PageRange)}}},");
            if (!string.IsNullOrWhiteSpace(r.ArticleNumber)) sb.AppendLine($"  eid = {{{EscapeBib(r.ArticleNumber)}}},");
            if (!string.IsNullOrWhiteSpace(r.Doi)) sb.AppendLine($"  doi = {{{EscapeBib(r.Doi)}}},");
            if (!string.IsNullOrWhiteSpace(r.Isbn)) sb.AppendLine($"  isbn = {{{EscapeBib(r.Isbn)}}},");
            if (!string.IsNullOrWhiteSpace(r.Issn)) sb.AppendLine($"  issn = {{{EscapeBib(r.Issn)}}},");
            if (!string.IsNullOrWhiteSpace(r.Url)) sb.AppendLine($"  url = {{{EscapeBib(r.Url)}}},");
            if (!string.IsNullOrWhiteSpace(r.AccessDate)) sb.AppendLine($"  urldate = {{{EscapeBib(r.AccessDate)}}},");
            if (!string.IsNullOrWhiteSpace(r.Institution))
            {
                var instField = r.SourceType is AcademicSourceType.Thesis or AcademicSourceType.Dissertation ? "school" : "institution";
                sb.AppendLine($"  {instField} = {{{EscapeBib(r.Institution)}}},");
            }
            if (!string.IsNullOrWhiteSpace(r.Language)) sb.AppendLine($"  language = {{{EscapeBib(r.Language)}}},");
            if (!string.IsNullOrWhiteSpace(r.Keywords)) sb.AppendLine($"  keywords = {{{EscapeBib(r.Keywords)}}},");
            if (!string.IsNullOrWhiteSpace(r.Abstract)) sb.AppendLine($"  abstract = {{{EscapeBib(r.Abstract)}}},");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd();
    }

    public async Task<string> ExportRisAsync(Guid workspaceId, IReadOnlyList<Guid>? referenceIds = null, CancellationToken cancellationToken = default)
    {
        var refs = await ListForWorkspaceAsync(workspaceId, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (referenceIds is { Count: > 0 })
        {
            var filter = referenceIds.ToHashSet();
            refs = refs.Where(r => filter.Contains(r.Id)).ToList();
        }

        var sb = new StringBuilder();
        foreach (var r in refs)
        {
            var ty = r.SourceType switch
            {
                AcademicSourceType.Book => "BOOK",
                AcademicSourceType.BookChapter => "CHAP",
                AcademicSourceType.ConferencePaper => "CONF",
                AcademicSourceType.Thesis or AcademicSourceType.Dissertation => "THES",
                AcademicSourceType.TechnicalReport => "RPRT",
                AcademicSourceType.GovernmentReport => "GOVDOC",
                AcademicSourceType.Website => "ELEC",
                AcademicSourceType.Dataset => "DATA",
                AcademicSourceType.Standard => "STAND",
                AcademicSourceType.SoftwareDocumentation => "COMP",
                AcademicSourceType.JournalArticle => "JOUR",
                _ => "GEN"
            };

            sb.AppendLine($"TY  - {ty}");
            sb.AppendLine($"TI  - {r.Title}");
            foreach (var a in r.Authors.OrderBy(x => x.DisplayOrder))
            {
                var tag = a.IsEditor ? "ED" : "AU";
                var author = a.IsOrganization ? a.DisplayName.TrimEnd(',') + "," :
                    !string.IsNullOrWhiteSpace(a.FamilyName) && !string.IsNullOrWhiteSpace(a.GivenName)
                        ? $"{a.FamilyName}, {a.GivenName}" : a.DisplayName;
                sb.AppendLine($"{tag}  - {author}");
            }
            if (r.PublicationYear.HasValue) sb.AppendLine($"PY  - {r.PublicationYear.Value}");
            if (!string.IsNullOrWhiteSpace(r.PublicationDate)) sb.AppendLine($"DA  - {r.PublicationDate}");
            if (!string.IsNullOrWhiteSpace(r.JournalOrConference))
            {
                var venueTag = r.SourceType is AcademicSourceType.BookChapter or AcademicSourceType.ConferencePaper ? "T2" : "JO";
                sb.AppendLine($"{venueTag}  - {r.JournalOrConference}");
            }
            if (!string.IsNullOrWhiteSpace(r.Publisher)) sb.AppendLine($"PB  - {r.Publisher}");
            if (!string.IsNullOrWhiteSpace(r.Edition)) sb.AppendLine($"ET  - {r.Edition}");
            if (!string.IsNullOrWhiteSpace(r.Volume)) sb.AppendLine($"VL  - {r.Volume}");
            if (!string.IsNullOrWhiteSpace(r.Issue)) sb.AppendLine($"IS  - {r.Issue}");
            if (!string.IsNullOrWhiteSpace(r.PageRange))
            {
                var pageParts = r.PageRange.Split(['-', '–'], 2, StringSplitOptions.TrimEntries);
                sb.AppendLine($"SP  - {pageParts[0]}");
                if (pageParts.Length > 1 && !string.IsNullOrWhiteSpace(pageParts[1]))
                    sb.AppendLine($"EP  - {pageParts[1]}");
            }
            if (!string.IsNullOrWhiteSpace(r.ArticleNumber)) sb.AppendLine($"C7  - {r.ArticleNumber}");
            if (!string.IsNullOrWhiteSpace(r.Doi)) sb.AppendLine($"DO  - {r.Doi}");
            if (!string.IsNullOrWhiteSpace(r.Isbn)) sb.AppendLine($"SN  - {r.Isbn}");
            if (!string.IsNullOrWhiteSpace(r.Issn)) sb.AppendLine($"SN  - {r.Issn}");
            if (!string.IsNullOrWhiteSpace(r.Url)) sb.AppendLine($"UR  - {r.Url}");
            if (!string.IsNullOrWhiteSpace(r.AccessDate)) sb.AppendLine($"Y2  - {r.AccessDate}");
            if (!string.IsNullOrWhiteSpace(r.Language)) sb.AppendLine($"LA  - {r.Language}");
            if (!string.IsNullOrWhiteSpace(r.Keywords))
            {
                foreach (var kw in r.Keywords.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    sb.AppendLine($"KW  - {kw}");
                }
            }
            if (!string.IsNullOrWhiteSpace(r.Abstract)) sb.AppendLine($"AB  - {r.Abstract}");
            sb.AppendLine("ER  - ");
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd();
    }

    public async Task<string> ExportEndNoteXmlAsync(Guid workspaceId, IReadOnlyList<Guid>? referenceIds = null, CancellationToken cancellationToken = default)
    {
        var refs = await ListForWorkspaceAsync(workspaceId, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (referenceIds is { Count: > 0 })
        {
            var filter = referenceIds.ToHashSet();
            refs = refs.Where(r => filter.Contains(r.Id)).ToList();
        }

        static string Esc(string? s) => SecurityElement.Escape(s ?? string.Empty) ?? string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.AppendLine("<xml>");
        sb.AppendLine("  <records>");
        foreach (var r in refs)
        {
            var (refTypeNum, refTypeName) = r.SourceType switch
            {
                AcademicSourceType.Book => ("6", "Book"),
                AcademicSourceType.BookChapter => ("5", "Book Section"),
                AcademicSourceType.ConferencePaper => ("10", "Conference Proceedings"),
                AcademicSourceType.Thesis or AcademicSourceType.Dissertation => ("32", "Thesis"),
                AcademicSourceType.TechnicalReport or AcademicSourceType.GovernmentReport => ("27", "Report"),
                AcademicSourceType.Website => ("12", "Web Page"),
                AcademicSourceType.Dataset => ("59", "Dataset"),
                AcademicSourceType.Standard or AcademicSourceType.SoftwareDocumentation or AcademicSourceType.Other => ("13", "Generic"),
                _ => ("17", "Journal Article")
            };

            var primaryAuthors = r.Authors.Where(x => !x.IsEditor).OrderBy(x => x.DisplayOrder).ToList();
            var secondaryAuthors = r.Authors.Where(x => x.IsEditor).OrderBy(x => x.DisplayOrder).ToList();

            sb.AppendLine("    <record>");
            sb.AppendLine($"      <ref-type name=\"{Esc(refTypeName)}\">{refTypeNum}</ref-type>");
            sb.AppendLine("      <contributors>");
            sb.AppendLine("        <authors>");
            foreach (var a in primaryAuthors)
            {
                sb.AppendLine($"          <author>{Esc(a.DisplayName)}</author>");
            }
            sb.AppendLine("        </authors>");
            if (secondaryAuthors.Count > 0)
            {
                sb.AppendLine("        <secondary-authors>");
                foreach (var ed in secondaryAuthors)
                {
                    sb.AppendLine($"          <author>{Esc(ed.DisplayName)}</author>");
                }
                sb.AppendLine("        </secondary-authors>");
            }
            sb.AppendLine("      </contributors>");
            sb.AppendLine("      <titles>");
            sb.AppendLine($"        <title>{Esc(r.Title)}</title>");
            if (!string.IsNullOrWhiteSpace(r.JournalOrConference))
                sb.AppendLine($"        <secondary-title>{Esc(r.JournalOrConference)}</secondary-title>");
            sb.AppendLine("      </titles>");
            if (r.PublicationYear.HasValue)
                sb.AppendLine($"      <dates><year>{r.PublicationYear.Value}</year></dates>");
            if (!string.IsNullOrWhiteSpace(r.Edition)) sb.AppendLine($"      <edition>{Esc(r.Edition)}</edition>");
            if (!string.IsNullOrWhiteSpace(r.Volume)) sb.AppendLine($"      <volume>{Esc(r.Volume)}</volume>");
            if (!string.IsNullOrWhiteSpace(r.Issue)) sb.AppendLine($"      <number>{Esc(r.Issue)}</number>");
            if (!string.IsNullOrWhiteSpace(r.PageRange)) sb.AppendLine($"      <pages>{Esc(r.PageRange)}</pages>");
            if (!string.IsNullOrWhiteSpace(r.Publisher)) sb.AppendLine($"      <publisher>{Esc(r.Publisher)}</publisher>");
            if (!string.IsNullOrWhiteSpace(r.Doi)) sb.AppendLine($"      <electronic-resource-num>{Esc(r.Doi)}</electronic-resource-num>");
            if (!string.IsNullOrWhiteSpace(r.Isbn)) sb.AppendLine($"      <isbn>{Esc(r.Isbn)}</isbn>");
            else if (!string.IsNullOrWhiteSpace(r.Issn)) sb.AppendLine($"      <isbn>{Esc(r.Issn)}</isbn>");
            if (!string.IsNullOrWhiteSpace(r.Language)) sb.AppendLine($"      <language>{Esc(r.Language)}</language>");
            if (!string.IsNullOrWhiteSpace(r.Abstract)) sb.AppendLine($"      <abstract>{Esc(r.Abstract)}</abstract>");
            if (!string.IsNullOrWhiteSpace(r.Keywords))
            {
                sb.AppendLine("      <keywords>");
                foreach (var kw in r.Keywords.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    sb.AppendLine($"        <keyword>{Esc(kw)}</keyword>");
                sb.AppendLine("      </keywords>");
            }
            if (!string.IsNullOrWhiteSpace(r.CitationKey)) sb.AppendLine($"      <label>{Esc(r.CitationKey)}</label>");
            if (!string.IsNullOrWhiteSpace(r.Url))
                sb.AppendLine($"      <urls><related-urls><url>{Esc(r.Url)}</url></related-urls></urls>");
            sb.AppendLine("    </record>");
        }
        sb.AppendLine("  </records>");
        sb.AppendLine("</xml>");
        return sb.ToString().TrimEnd();
    }

    public async Task<string> ExportEndNoteTaggedAsync(Guid workspaceId, IReadOnlyList<Guid>? referenceIds = null, CancellationToken cancellationToken = default)
    {
        var refs = await ListForWorkspaceAsync(workspaceId, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (referenceIds is { Count: > 0 })
        {
            var filter = referenceIds.ToHashSet();
            refs = refs.Where(r => filter.Contains(r.Id)).ToList();
        }

        var sb = new StringBuilder();
        foreach (var r in refs)
        {
            var enwType = r.SourceType switch
            {
                AcademicSourceType.Book => "Book",
                AcademicSourceType.BookChapter => "Book Section",
                AcademicSourceType.ConferencePaper => "Conference Proceedings",
                AcademicSourceType.Thesis or AcademicSourceType.Dissertation => "Thesis",
                AcademicSourceType.TechnicalReport or AcademicSourceType.GovernmentReport => "Report",
                AcademicSourceType.Website => "Web Page",
                AcademicSourceType.Dataset => "Dataset",
                AcademicSourceType.Standard or AcademicSourceType.SoftwareDocumentation or AcademicSourceType.Other => "Generic",
                _ => "Journal Article"
            };

            sb.AppendLine($"%0 {enwType}");
            sb.AppendLine($"%T {r.Title}");
            foreach (var a in r.Authors.Where(x => !x.IsEditor).OrderBy(x => x.DisplayOrder))
            {
                sb.AppendLine($"%A {a.DisplayName}");
            }
            foreach (var ed in r.Authors.Where(x => x.IsEditor).OrderBy(x => x.DisplayOrder))
            {
                sb.AppendLine($"%E {ed.DisplayName}");
            }
            if (r.PublicationYear.HasValue) sb.AppendLine($"%D {r.PublicationYear.Value}");
            if (!string.IsNullOrWhiteSpace(r.JournalOrConference))
            {
                var venueTag = r.SourceType is AcademicSourceType.BookChapter or AcademicSourceType.ConferencePaper ? "%B" : "%J";
                sb.AppendLine($"{venueTag} {r.JournalOrConference}");
            }
            if (!string.IsNullOrWhiteSpace(r.Publisher)) sb.AppendLine($"%I {r.Publisher}");
            if (!string.IsNullOrWhiteSpace(r.Edition)) sb.AppendLine($"%7 {r.Edition}");
            if (!string.IsNullOrWhiteSpace(r.Volume)) sb.AppendLine($"%V {r.Volume}");
            if (!string.IsNullOrWhiteSpace(r.Issue)) sb.AppendLine($"%N {r.Issue}");
            if (!string.IsNullOrWhiteSpace(r.PageRange)) sb.AppendLine($"%P {r.PageRange}");
            if (!string.IsNullOrWhiteSpace(r.Doi)) sb.AppendLine($"%R {r.Doi}");
            if (!string.IsNullOrWhiteSpace(r.Isbn)) sb.AppendLine($"%@ {r.Isbn}");
            if (!string.IsNullOrWhiteSpace(r.Issn)) sb.AppendLine($"%@ {r.Issn}");
            if (!string.IsNullOrWhiteSpace(r.Url)) sb.AppendLine($"%U {r.Url}");
            if (!string.IsNullOrWhiteSpace(r.Language)) sb.AppendLine($"%G {r.Language}");
            if (!string.IsNullOrWhiteSpace(r.Abstract)) sb.AppendLine($"%X {r.Abstract}");
            if (!string.IsNullOrWhiteSpace(r.Keywords))
            {
                foreach (var kw in r.Keywords.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    sb.AppendLine($"%K {kw}");
            }
            if (!string.IsNullOrWhiteSpace(r.CitationKey)) sb.AppendLine($"%F {r.CitationKey}");
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd();
    }

    public async Task<WorkspaceReferenceDto> UpdateReferenceScopesAsync(
        Guid workspaceId,
        Guid referenceId,
        bool groundsResearchDesign,
        bool activeInReportCitations,
        ReferenceRelevanceStatus relevance,
        string? citationKey = null,
        CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await db.AcademicSources
            .Include(s => s.Authors)
            .Include(s => s.Attachments)
            .Include(s => s.Tags)
            .FirstOrDefaultAsync(s => s.WorkspaceId == workspaceId && s.Id == referenceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Reference record was not found.");

        var current = ReferenceScopeMetadata.ReadFromSource(entity);
        var cleanKey = !string.IsNullOrWhiteSpace(citationKey)
            ? ReferenceScopeMetadata.SanitizeCitationKey(citationKey)
            : current.CitationKey;
        entity.CitationKey = string.IsNullOrWhiteSpace(cleanKey) ? null : cleanKey;
        entity.GroundsResearchDesign = groundsResearchDesign;
        entity.ActiveInReportCitations = activeInReportCitations;
        entity.RelevanceStatus = relevance;

        var existingSystemTags = entity.Tags.Where(t => ReferenceScopeMetadata.IsSystemTag(t.Name)).ToList();
        if (existingSystemTags.Count > 0)
        {
            db.SourceTags.RemoveRange(existingSystemTags);
            foreach (var st in existingSystemTags) entity.Tags.Remove(st);
        }

        entity.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        entity.ConcurrencyVersion++;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        InvalidateWorkspaceCache(workspaceId);

        var count = await db.DocumentCitationAnchors.AsNoTracking()
            .CountAsync(a => a.WorkspaceId == workspaceId && a.ReferenceId == referenceId, cancellationToken)
            .ConfigureAwait(false);
        return MapToDto(entity, count);
    }

    private const string NotDuplicateTagPrefix = "__ref:notdup:";

    public async Task MarkNotDuplicatePairAsync(Guid workspaceId, Guid referenceIdA, Guid referenceIdB, CancellationToken cancellationToken = default)
    {
        if (referenceIdA == referenceIdB) return;
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var pair = await db.AcademicSources
            .Include(s => s.Authors)
            .Include(s => s.Tags)
            .Where(s => s.WorkspaceId == workspaceId && (s.Id == referenceIdA || s.Id == referenceIdB))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (pair.Count < 2) return;

        var a = pair.First(s => s.Id == referenceIdA);
        var b = pair.First(s => s.Id == referenceIdB);
        var fp = ComputePairIdentityFingerprint(a, b);

        void UpsertTag(AcademicSource owner, Guid otherId)
        {
            var prefix = $"{NotDuplicateTagPrefix}{otherId:N}:";
            var existing = owner.Tags.Where(t => t.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
            if (existing.Count > 0) db.SourceTags.RemoveRange(existing);
            var tagName = $"{prefix}{fp}";
            var tag = new SourceTag { Id = Guid.NewGuid(), AcademicSourceId = owner.Id, Name = tagName, NormalizedName = tagName.ToLowerInvariant() };
            db.SourceTags.Add(tag);
        }

        UpsertTag(a, b.Id);
        UpsertTag(b, a.Id);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        memoryCache?.InvalidateWorkspace(workspaceId);
    }

    public async Task ClearNotDuplicatePairAsync(Guid workspaceId, Guid referenceIdA, Guid referenceIdB, CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var prefixA = $"{NotDuplicateTagPrefix}{referenceIdB:N}:";
        var prefixB = $"{NotDuplicateTagPrefix}{referenceIdA:N}:";
        var tags = await db.SourceTags
            .Where(t => (t.AcademicSourceId == referenceIdA && t.Name.StartsWith(prefixA)) ||
                        (t.AcademicSourceId == referenceIdB && t.Name.StartsWith(prefixB)))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (tags.Count > 0)
        {
            db.SourceTags.RemoveRange(tags);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            memoryCache?.InvalidateWorkspace(workspaceId);
        }
    }

    private static string ComputePairIdentityFingerprint(AcademicSource a, AcademicSource b)
    {
        static string Part(AcademicSource s) =>
            $"{AcademicSource.NormalizeTitle(s.Title)}|{AcademicSource.NormalizeDoi(s.Doi) ?? string.Empty}|{s.PublicationYear?.ToString() ?? "nd"}|{string.Join(",", s.Authors.OrderBy(x => x.DisplayOrder).Select(x => x.FamilyName ?? x.DisplayName))}";
        var ordered = string.CompareOrdinal(a.Id.ToString("N"), b.Id.ToString("N")) <= 0
            ? $"{Part(a)}||{Part(b)}"
            : $"{Part(b)}||{Part(a)}";
        var hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(ordered));
        return Convert.ToHexString(hash.AsSpan(0, 6)).ToLowerInvariant();
    }

    private static string ComputePairIdentityFingerprint(WorkspaceReferenceDto a, WorkspaceReferenceDto b)
    {
        static string Part(WorkspaceReferenceDto s) =>
            $"{AcademicSource.NormalizeTitle(s.Title)}|{AcademicSource.NormalizeDoi(s.Doi) ?? string.Empty}|{s.PublicationYear?.ToString() ?? "nd"}|{string.Join(",", s.Authors.OrderBy(x => x.DisplayOrder).Select(x => x.FamilyName ?? x.DisplayName))}";
        var ordered = string.CompareOrdinal(a.Id.ToString("N"), b.Id.ToString("N")) <= 0
            ? $"{Part(a)}||{Part(b)}"
            : $"{Part(b)}||{Part(a)}";
        var hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(ordered));
        return Convert.ToHexString(hash.AsSpan(0, 6)).ToLowerInvariant();
    }

    private static (DuplicateClassification Classification, List<string> Conflicts, string Reason) AssessPairDuplicateSafety(
        WorkspaceReferenceDto a,
        WorkspaceReferenceDto b,
        IBibliographicIdentityService idSvc,
        string baseReason)
    {
        var conflicts = new List<string>();
        var cmp = idSvc.Compare(
            a.Title, a.Authors.Select(x => x.DisplayName).ToList(), a.PublicationYear, a.Doi, a.JournalOrConference, a.Publisher, a.SourceType,
            b.Title, b.Authors.Select(x => x.DisplayName).ToList(), b.PublicationYear, b.Doi, b.JournalOrConference, b.Publisher, b.SourceType);

        var normDoiA = AcademicSource.NormalizeDoi(a.Doi);
        var normDoiB = AcademicSource.NormalizeDoi(b.Doi);
        var sameDoi = !string.IsNullOrWhiteSpace(normDoiA) && string.Equals(normDoiA, normDoiB, StringComparison.OrdinalIgnoreCase);

        var hasTitleConflict = cmp.TitleSimilarity < 0.80;
        if (hasTitleConflict)
        {
            conflicts.Add($"Title mismatch ({Math.Round(cmp.TitleSimilarity * 100)}% similarity)");
        }

        var hasYearConflict = a.PublicationYear.HasValue && b.PublicationYear.HasValue && Math.Abs(a.PublicationYear.Value - b.PublicationYear.Value) >= 2;
        if (hasYearConflict)
        {
            conflicts.Add($"Publication year mismatch ({a.PublicationYear!.Value} vs {b.PublicationYear!.Value})");
        }

        var surnamesA = a.Authors.Select(x => (x.FamilyName ?? x.DisplayName.Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? string.Empty).Trim().ToLowerInvariant()).Where(x => x.Length > 1).ToHashSet();
        var surnamesB = b.Authors.Select(x => (x.FamilyName ?? x.DisplayName.Split(' ', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? string.Empty).Trim().ToLowerInvariant()).Where(x => x.Length > 1).ToHashSet();
        var hasAuthorConflict = surnamesA.Count > 0 && surnamesB.Count > 0 && !surnamesA.Overlaps(surnamesB);
        if (hasAuthorConflict)
        {
            conflicts.Add($"Author mismatch ({a.AuthorsDisplay} vs {b.AuthorsDisplay})");
        }

        // Phase 7B.6A.1 (UAT-REF-01): A shared DOI alone NEVER overrides contradictory bibliographic identity!
        // Two papers in the same topic (e.g. Masalha 2014 vs Taju 2024) can share ~60% topical title words,
        // so any shared DOI with non-matching title (<0.80) AND conflicting authors or year (>=2 yrs) is an identity conflict.
        if (sameDoi && hasTitleConflict && (hasAuthorConflict || hasYearConflict))
        {
            return (
                DuplicateClassification.ConflictingDoiIdentity,
                conflicts,
                $"Conflicting DOI Identity ({normDoiA}): different publications share the same stored DOI. Correct the erroneous DOI instead of merging.");
        }

        if (!sameDoi && !string.IsNullOrWhiteSpace(normDoiA) && !string.IsNullOrWhiteSpace(normDoiB))
        {
            conflicts.Add($"Different DOIs ({normDoiA} vs {normDoiB})");
            if (cmp.TitleSimilarity < 0.70)
            {
                return (DuplicateClassification.ConflictingDoiIdentity, conflicts, "Conflicting DOIs and titles — do not merge.");
            }
        }

        if (cmp.TitleSimilarity < 0.50 && hasAuthorConflict && hasYearConflict)
        {
            return (DuplicateClassification.ConflictingDoiIdentity, conflicts, "Substantially conflicting bibliographic identities — cannot merge.");
        }

        var classification = cmp.Relationship switch
        {
            PublicationIdentityRelationship.SamePublication => DuplicateClassification.ConfirmedDuplicate,
            PublicationIdentityRelationship.ProbableMatch => DuplicateClassification.ProbableDuplicate,
            _ => sameDoi ? DuplicateClassification.PossibleDuplicate : DuplicateClassification.ProbableDuplicate
        };

        return (classification, conflicts, baseReason);
    }

    public async Task<IReadOnlyList<DuplicateReferenceGroupDto>> DetectDuplicatesAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var all = await ListForWorkspaceAsync(workspaceId, cancellationToken: cancellationToken).ConfigureAwait(false);
        var groups = new List<DuplicateReferenceGroupDto>();
        var groupedIds = new HashSet<Guid>();
        var identity = identityService ?? new BibliographicIdentityAndQualityService(new BibliographicMetadataExtractor());

        // Load persisted "Not a duplicate" decisions (automatically invalidated if pair metadata changes)
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var notDupTags = await db.SourceTags
            .AsNoTracking()
            .Where(t => all.Select(r => r.Id).Contains(t.AcademicSourceId) && t.Name.StartsWith(NotDuplicateTagPrefix))
            .Select(t => new { t.AcademicSourceId, t.Name })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        bool IsMarkedNotDuplicate(WorkspaceReferenceDto x, WorkspaceReferenceDto y)
        {
            var fp = ComputePairIdentityFingerprint(x, y);
            var expectedOnX = $"{NotDuplicateTagPrefix}{y.Id:N}:{fp}";
            return notDupTags.Any(t => t.AcademicSourceId == x.Id && string.Equals(t.Name, expectedOnX, StringComparison.OrdinalIgnoreCase));
        }

        // 1. Exact Normalized DOI groups — ALWAYS evaluated for identity conflicts (UAT-REF-01)
        foreach (var g in all.Where(r => !string.IsNullOrWhiteSpace(r.Doi))
            .GroupBy(r => AcademicSource.NormalizeDoi(r.Doi)!)
            .Where(g => g.Count() > 1))
        {
            var list = g.ToList();
            if (list.Count == 2 && IsMarkedNotDuplicate(list[0], list[1])) continue;

            var worstClass = DuplicateClassification.ConfirmedDuplicate;
            var allConflicts = new List<string>();
            var groupReason = $"Matching DOI ({g.Key})";

            for (var i = 0; i < list.Count; i++)
            {
                for (var j = i + 1; j < list.Count; j++)
                {
                    var (cls, conflicts, reason) = AssessPairDuplicateSafety(list[i], list[j], identity, groupReason);
                    if (cls == DuplicateClassification.ConflictingDoiIdentity)
                    {
                        worstClass = DuplicateClassification.ConflictingDoiIdentity;
                        groupReason = reason;
                        foreach (var c in conflicts) if (!allConflicts.Contains(c)) allConflicts.Add(c);
                    }
                    else if (worstClass != DuplicateClassification.ConflictingDoiIdentity && cls > worstClass)
                    {
                        worstClass = cls;
                    }
                }
            }

            groups.Add(new DuplicateReferenceGroupDto(groupReason, list, worstClass, allConflicts.Count > 0 ? allConflicts : null));
            foreach (var r in list) groupedIds.Add(r.Id);
        }

        // 2. Exact Normalized ISBN + Edition duplicates
        foreach (var g in all.Where(r => !groupedIds.Contains(r.Id) && !string.IsNullOrWhiteSpace(r.Isbn))
            .GroupBy(r => $"{AcademicSource.NormalizeIsbn(r.Isbn)}|{(r.Edition ?? string.Empty).Trim().ToLowerInvariant()}")
            .Where(g => g.Count() > 1))
        {
            var list = g.ToList();
            if (list.Count == 2 && IsMarkedNotDuplicate(list[0], list[1])) continue;
            groups.Add(new DuplicateReferenceGroupDto("Matching ISBN & Edition", list, DuplicateClassification.ConfirmedDuplicate));
            foreach (var r in list) groupedIds.Add(r.Id);
        }

        // 3. Normalized Title + Publication Year / First Author
        foreach (var g in all.Where(r => !groupedIds.Contains(r.Id))
            .GroupBy(r => $"{AcademicSource.NormalizeTitle(r.Title)}|{r.PublicationYear?.ToString() ?? "nd"}")
            .Where(g => g.Count() > 1))
        {
            var list = g.ToList();
            if (list.Count == 2 && IsMarkedNotDuplicate(list[0], list[1])) continue;
            groups.Add(new DuplicateReferenceGroupDto("Matching Normalized Title & Year", list, DuplicateClassification.ConfirmedDuplicate));
            foreach (var r in list) groupedIds.Add(r.Id);
        }

        // 4. Fuzzy Publication Identity Matches
        var remaining = all.Where(r => !groupedIds.Contains(r.Id)).ToList();
        for (var i = 0; i < remaining.Count; i++)
        {
            var a = remaining[i];
            if (groupedIds.Contains(a.Id)) continue;
            var cluster = new List<WorkspaceReferenceDto> { a };
            string? bestReason = null;
            var bestClass = DuplicateClassification.ProbableDuplicate;

            for (var j = i + 1; j < remaining.Count; j++)
            {
                var b = remaining[j];
                if (groupedIds.Contains(b.Id) || IsMarkedNotDuplicate(a, b)) continue;

                var cmp = identity.Compare(
                    a.Title, a.Authors.Select(x => x.DisplayName).ToList(), a.PublicationYear, a.Doi, a.JournalOrConference, a.Publisher, a.SourceType,
                    b.Title, b.Authors.Select(x => x.DisplayName).ToList(), b.PublicationYear, b.Doi, b.JournalOrConference, b.Publisher, b.SourceType);

                if (cmp.Relationship is PublicationIdentityRelationship.SamePublication or PublicationIdentityRelationship.ProbableMatch)
                {
                    cluster.Add(b);
                    bestReason ??= $"{cmp.Relationship}: {cmp.Explanation}";
                    bestClass = cmp.Relationship == PublicationIdentityRelationship.SamePublication
                        ? DuplicateClassification.ConfirmedDuplicate
                        : DuplicateClassification.ProbableDuplicate;
                }
            }

            if (cluster.Count > 1)
            {
                groups.Add(new DuplicateReferenceGroupDto(bestReason ?? "Probable Publication Match (Confirm Identity)", cluster, bestClass));
                foreach (var r in cluster) groupedIds.Add(r.Id);
            }
        }

        return groups;
    }

    public async Task<MergeReferencesPreviewDto> PreviewMergeAsync(
        Guid workspaceId,
        Guid primaryReferenceId,
        IReadOnlyList<Guid> secondaryReferenceIds,
        CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, cancellationToken).ConfigureAwait(false);
        var primary = await GetByIdAsync(workspaceId, primaryReferenceId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Primary reference was not found.");

        var secondaryIds = secondaryReferenceIds.Where(id => id != primaryReferenceId).Distinct().ToList();
        var secondaries = new List<WorkspaceReferenceDto>();
        foreach (var sid in secondaryIds)
        {
            var s = await GetByIdAsync(workspaceId, sid, cancellationToken).ConfigureAwait(false);
            if (s is not null) secondaries.Add(s);
        }

        var idSvc = identityService ?? new BibliographicIdentityAndQualityService(new BibliographicMetadataExtractor());
        var conflictReasons = new List<string>();
        foreach (var sec in secondaries)
        {
            var (cls, conflicts, reason) = AssessPairDuplicateSafety(primary, sec, idSvc, string.Empty);
            if (cls == DuplicateClassification.ConflictingDoiIdentity)
            {
                conflictReasons.Add($"{reason} [{string.Join("; ", conflicts)}]");
            }
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var preservedCitations = await db.DocumentCitationAnchors.AsNoTracking()
            .CountAsync(a => a.WorkspaceId == workspaceId && a.ReferenceId.HasValue && secondaryIds.Contains(a.ReferenceId.Value), cancellationToken)
            .ConfigureAwait(false);
        var preservedAttachments = await db.SourceAttachments.AsNoTracking()
            .CountAsync(a => secondaryIds.Contains(a.AcademicSourceId), cancellationToken)
            .ConfigureAwait(false);
        var preservedNotes = await db.ResearchNotes.AsNoTracking()
            .CountAsync(n => n.AcademicSourceId.HasValue && secondaryIds.Contains(n.AcademicSourceId.Value), cancellationToken)
            .ConfigureAwait(false);
        var preservedChunks = await db.DocumentChunks.AsNoTracking()
            .CountAsync(c => secondaryIds.Contains(c.AcademicSourceId), cancellationToken)
            .ConfigureAwait(false);

        return new MergeReferencesPreviewDto(
            primary,
            secondaries,
            preservedCitations,
            preservedAttachments,
            preservedNotes,
            preservedChunks,
            [
                "All existing document citations and citation anchors will be reassigned to the primary reference.",
                "All source attachments, RAG chunks, embeddings, and research notes will be preserved on the primary reference.",
                "Missing metadata fields on the primary reference will be filled from secondary records without overwriting existing values."
            ],
            IsBlockedByIdentityConflict: conflictReasons.Count > 0,
            IdentityConflictReasons: conflictReasons.Count > 0 ? conflictReasons : null);
    }

    public async Task<MergeReferencesResult> MergeReferencesAsync(
        Guid workspaceId,
        Guid primaryReferenceId,
        IReadOnlyList<Guid> secondaryReferenceIds,
        CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        var secIds = secondaryReferenceIds.Where(id => id != primaryReferenceId).Distinct().ToList();
        if (secIds.Count == 0)
        {
            return new MergeReferencesResult(false, primaryReferenceId, 0, 0, "Select at least one duplicate reference to merge.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var relocatedFiles = new List<(string DestPath, string OriginalSourcePath)>();

        try
        {
            var primary = await db.AcademicSources
                .Include(s => s.Authors)
                .Include(s => s.Tags)
                .FirstOrDefaultAsync(s => s.WorkspaceId == workspaceId && s.Id == primaryReferenceId, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new InvalidOperationException("Primary reference was not found.");

            var secondaries = await db.AcademicSources
                .Include(s => s.Authors)
                .Include(s => s.Tags)
                .Where(s => s.WorkspaceId == workspaceId && secIds.Contains(s.Id))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var authorValidator = new BibliographicMetadataExtractor();
            var idSvc = identityService ?? new BibliographicIdentityAndQualityService(authorValidator);

            // Phase 7B.6A.1 (UAT-REF-01): Enforce service-level bibliographic identity conflict guard BEFORE mutating any row!
            // Never allow merging contradictory publications that merely share an erroneously assigned DOI.
            var primaryDto = MapToDto(primary, 0);
            foreach (var sec in secondaries)
            {
                var secDto = MapToDto(sec, 0);
                var (cls, conflicts, reason) = AssessPairDuplicateSafety(primaryDto, secDto, idSvc, string.Empty);
                if (cls == DuplicateClassification.ConflictingDoiIdentity)
                {
                    await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    return new MergeReferencesResult(
                        Succeeded: false,
                        PrimaryReferenceId: primaryReferenceId,
                        MergedCount: 0,
                        ReassignedCitationsCount: 0,
                        ErrorMessage: $"Merge blocked due to bibliographic identity conflict between \"{primary.Title}\" and \"{sec.Title}\": {string.Join("; ", conflicts)}. Correct the erroneous DOI instead of merging.");
                }
            }
            var primaryScope = ReferenceScopeMetadata.ReadFromSource(primary);
            var mergedDesign = primaryScope.GroundsResearchDesign;
            var mergedReport = primaryScope.ActiveInReportCitations;
            var mergedRelevance = primaryScope.Relevance;
            var mergedCitationKey = string.IsNullOrWhiteSpace(primary.CitationKey) ? null : primary.CitationKey;
            var mergedOrigins = ReferenceReconciliationService.DeserializeOrigins(primary.FieldProvenanceJson);
            var mergedRejectedDois = new HashSet<string>(
                ReferenceReconciliationService.DeserializeRejectedDois(primary.RejectedDoisJson),
                StringComparer.OrdinalIgnoreCase);
            var primaryUserTagNorms = primary.Tags
                .Where(t => !ReferenceScopeMetadata.IsSystemTag(t.Name))
                .Select(t => t.NormalizedName)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            // 1. Fill missing bibliographic fields on primary from secondaries (protecting confirmed metadata & rejecting contaminated authors like "Windows")
            foreach (var sec in secondaries)
            {
                var secScope = ReferenceScopeMetadata.ReadFromSource(sec);
                // Survivor-safe OR semantics: merging an excluded duplicate must NEVER deactivate an active survivor (avoids Java DEF-17)
                mergedDesign = mergedDesign || secScope.GroundsResearchDesign;
                mergedReport = mergedReport || secScope.ActiveInReportCitations;
                if (mergedRelevance == ReferenceRelevanceStatus.Unreviewed && secScope.Relevance != ReferenceRelevanceStatus.Unreviewed)
                {
                    mergedRelevance = secScope.Relevance;
                }
                if (string.IsNullOrWhiteSpace(mergedCitationKey) && !string.IsNullOrWhiteSpace(sec.CitationKey))
                {
                    mergedCitationKey = sec.CitationKey;
                }

                // Merge field provenance (retaining higher-rank origin per field) and union rejected DOIs
                var secOrigins = ReferenceReconciliationService.DeserializeOrigins(sec.FieldProvenanceJson);
                foreach (var (field, secOrig) in secOrigins)
                {
                    if (!mergedOrigins.TryGetValue(field, out var curOrig) || idSvc.GetOriginRank(secOrig) > idSvc.GetOriginRank(curOrig))
                    {
                        mergedOrigins[field] = secOrig;
                    }
                }
                foreach (var rdoi in ReferenceReconciliationService.DeserializeRejectedDois(sec.RejectedDoisJson))
                {
                    mergedRejectedDois.Add(rdoi);
                }

                // Merge user tags cleanly without duplicates
                foreach (var secTag in sec.Tags.Where(t => !ReferenceScopeMetadata.IsSystemTag(t.Name)))
                {
                    if (primaryUserTagNorms.Add(secTag.NormalizedName))
                    {
                        var cloned = new SourceTag
                        {
                            Id = Guid.NewGuid(),
                            AcademicSourceId = primary.Id,
                            Name = secTag.Name,
                            NormalizedName = secTag.NormalizedName
                        };
                        db.SourceTags.Add(cloned);
                        primary.Tags.Add(cloned);
                    }
                }

                primary.PublicationYear ??= sec.PublicationYear;
                primary.PublicationDate ??= sec.PublicationDate;
                primary.JournalOrConference ??= sec.JournalOrConference;
                primary.Publisher ??= sec.Publisher;
                primary.Edition ??= sec.Edition;
                primary.Volume ??= sec.Volume;
                primary.Issue ??= sec.Issue;
                primary.PageRange ??= sec.PageRange;
                if (string.IsNullOrWhiteSpace(primary.Doi)
                    && !string.IsNullOrWhiteSpace(sec.Doi)
                    && !mergedRejectedDois.Contains(AcademicSource.NormalizeDoi(sec.Doi) ?? string.Empty))
                {
                    primary.Doi = sec.Doi;
                    primary.NormalizedDoi = sec.NormalizedDoi ?? AcademicSource.NormalizeDoi(sec.Doi);
                }
                primary.Isbn ??= sec.Isbn;
                primary.NormalizedIsbn ??= sec.NormalizedIsbn;
                primary.Issn ??= sec.Issn;
                primary.Url ??= sec.Url;
                primary.Abstract ??= sec.Abstract;
                primary.Keywords ??= sec.Keywords;
                primary.Institution ??= sec.Institution;

                var primaryHasOnlySuspicious = primary.Authors.Count > 0 && primary.Authors.All(a => authorValidator.IsSuspiciousAuthorValue(a.DisplayName));
                var validSecAuthors = sec.Authors.Where(a => !authorValidator.IsSuspiciousAuthorValue(a.DisplayName)).ToList();
                if ((primary.Authors.Count == 0 || primaryHasOnlySuspicious) && validSecAuthors.Count > 0)
                {
                    if (primaryHasOnlySuspicious)
                    {
                        db.AcademicAuthors.RemoveRange(primary.Authors);
                        primary.Authors.Clear();
                    }
                    foreach (var a in validSecAuthors)
                    {
                        a.AcademicSourceId = primary.Id;
                        primary.Authors.Add(a);
                    }
                }
                if (sec.ProcessingStatus > primary.ProcessingStatus) primary.ProcessingStatus = sec.ProcessingStatus;
                if (sec.SemanticIndexingStatus > primary.SemanticIndexingStatus) primary.SemanticIndexingStatus = sec.SemanticIndexingStatus;
            }

            primary.GroundsResearchDesign = mergedDesign;
            primary.ActiveInReportCitations = mergedReport;
            primary.RelevanceStatus = mergedRelevance;
            primary.CitationKey = mergedCitationKey ?? primary.CitationKey;
            primary.FieldProvenanceJson = JsonSerializer.Serialize(mergedOrigins, JsonOpts);
            primary.RejectedDoisJson = JsonSerializer.Serialize(mergedRejectedDois.ToList(), JsonOpts);

            var legacyPrimarySysTags = primary.Tags.Where(t => ReferenceScopeMetadata.IsSystemTag(t.Name)).ToList();
            if (legacyPrimarySysTags.Count > 0)
            {
                db.SourceTags.RemoveRange(legacyPrimarySysTags);
                foreach (var st in legacyPrimarySysTags) primary.Tags.Remove(st);
            }

            var mergedAuthorInputs = primary.Authors.OrderBy(a => a.DisplayOrder)
                .Select(a => new ReferenceAuthorInput(a.DisplayName, a.FamilyName, a.GivenName, a.IsOrganization, a.IsEditor)).ToList();
            var mergedQuality = idSvc.AssessQuality(
                primary.Title, mergedAuthorInputs, primary.PublicationYear, primary.JournalOrConference,
                primary.Publisher, primary.Doi, primary.Url, primary.PageRange, primary.SourceType, mergedOrigins);
            primary.CitationReadinessStatus = mergedQuality.Status;

            // 2. Relocate physical paper files on disk so Open Original Paper works after merge & restart
            var attachments = await db.SourceAttachments.Where(x => secIds.Contains(x.AcademicSourceId)).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (workspaceStorage is not null && currentUser.ResearcherId.HasValue && attachments.Count > 0)
            {
                var sourcesRoot = Path.Combine(workspaceStorage.GetWorkspaceRootPath(currentUser.ResearcherId.Value, workspaceId), "Sources");
                var primaryDir = Path.Combine(sourcesRoot, primary.Id.ToString("D"));
                Directory.CreateDirectory(primaryDir);

                foreach (var att in attachments)
                {
                    if (string.IsNullOrWhiteSpace(att.StoredFileName)) continue;
                    var oldPath = Path.Combine(sourcesRoot, att.AcademicSourceId.ToString("D"), att.StoredFileName);
                    if (!File.Exists(oldPath)) continue;

                    var targetName = att.StoredFileName;
                    var destPath = Path.Combine(primaryDir, targetName);
                    if (File.Exists(destPath))
                    {
                        var stem = Path.GetFileNameWithoutExtension(targetName);
                        var ext = Path.GetExtension(targetName);
                        targetName = $"{stem}_{Guid.NewGuid():N}"[..Math.Min(stem.Length + 9, 80)] + ext;
                        destPath = Path.Combine(primaryDir, targetName);
                    }

                    File.Copy(oldPath, destPath, overwrite: false);
                    relocatedFiles.Add((destPath, oldPath));
                    att.StoredFileName = targetName;
                }
            }

            var primaryAlreadyHasCurrentAttachment = await db.SourceAttachments
                .AnyAsync(a => a.AcademicSourceId == primary.Id && a.IsCurrent, cancellationToken)
                .ConfigureAwait(false);
            foreach (var x in attachments)
            {
                x.AcademicSourceId = primary.Id;
                if (primaryAlreadyHasCurrentAttachment) x.IsCurrent = false;
                else if (x.IsCurrent) primaryAlreadyHasCurrentAttachment = true;
            }

            // 3. Resolve SourceRevision.RevisionNumber collisions cleanly & preserve CurrentRevisionId
            var primaryMaxRev = ((await db.SourceRevisions
                .Where(r => r.AcademicSourceId == primary.Id)
                .Select(r => (int?)r.RevisionNumber)
                .MaxAsync(cancellationToken).ConfigureAwait(false)) ?? 0);
            var primaryHasCurrentRev = primary.CurrentRevisionId.HasValue;

            var revisions = await db.SourceRevisions
                .Where(x => secIds.Contains(x.AcademicSourceId))
                .OrderBy(x => x.RevisionNumber)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var rev in revisions)
            {
                rev.AcademicSourceId = primary.Id;
                rev.RevisionNumber = ++primaryMaxRev;
                if (!primaryHasCurrentRev)
                {
                    primary.CurrentRevisionId = rev.Id;
                    primaryHasCurrentRev = true;
                }
            }

            // 4. Reassign ALL connected relationships (Citations, AI Anchors, ExtractedDocs, Chunks, Embeddings, Notes, Literature Matrix, Figures, Tables)
            var docAnchors = await db.DocumentCitationAnchors
                .Where(a => a.WorkspaceId == workspaceId && a.ReferenceId.HasValue && secIds.Contains(a.ReferenceId.Value))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var a in docAnchors) a.ReferenceId = primary.Id;

            var aiAnchors = await db.CitationAnchors
                .Where(a => secIds.Contains(a.SourceId))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var a in aiAnchors) a.SourceId = primary.Id;

            var extracted = await db.ExtractedDocuments.Where(x => secIds.Contains(x.AcademicSourceId)).ToListAsync(cancellationToken).ConfigureAwait(false);
            var primaryHasCurrentExtracted = await db.ExtractedDocuments.AnyAsync(e => e.AcademicSourceId == primary.Id && e.IsCurrent, cancellationToken).ConfigureAwait(false);
            foreach (var x in extracted)
            {
                x.AcademicSourceId = primary.Id;
                if (primaryHasCurrentExtracted) x.IsCurrent = false;
                else if (x.IsCurrent) primaryHasCurrentExtracted = true;
            }

            var chunks = await db.DocumentChunks.Where(x => secIds.Contains(x.AcademicSourceId)).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var x in chunks) x.AcademicSourceId = primary.Id;

            var embeddings = await db.DocumentEmbeddings.Where(x => secIds.Contains(x.AcademicSourceId)).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var x in embeddings) x.AcademicSourceId = primary.Id;

            var notes = await db.ResearchNotes.Where(x => x.AcademicSourceId.HasValue && secIds.Contains(x.AcademicSourceId.Value)).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var x in notes) x.AcademicSourceId = primary.Id;

            var matrixRows = await db.LiteratureMatrixRows.Where(x => x.WorkspaceId == workspaceId && x.ReferenceId.HasValue && secIds.Contains(x.ReferenceId.Value)).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var r in matrixRows) r.ReferenceId = primary.Id;

            var figAnchors = await db.DocumentFigureAnchors.Where(x => x.WorkspaceId == workspaceId && x.SupportingReferenceId.HasValue && secIds.Contains(x.SupportingReferenceId.Value)).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var f in figAnchors) f.SupportingReferenceId = primary.Id;

            var tblAnchors = await db.DocumentTableAnchors.Where(x => x.WorkspaceId == workspaceId && x.SupportingReferenceId.HasValue && secIds.Contains(x.SupportingReferenceId.Value)).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var t in tblAnchors) t.SupportingReferenceId = primary.Id;

            // Keep bibliographic audit history when duplicate source rows are merged; attachment history is separate.
            var primaryHistory = await db.ReferenceMetadataRevisions.Where(r => r.ReferenceId == primary.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
            var transferredHistory = await db.ReferenceMetadataRevisions.Where(r => secIds.Contains(r.ReferenceId))
                .OrderBy(r => r.CreatedUtc).ThenBy(r => r.Revision).ToListAsync(cancellationToken).ConfigureAwait(false);
            var revisionCursor = Math.Max(primary.ConcurrencyVersion, primaryHistory.Select(r => r.Revision).DefaultIfEmpty(0).Max());
            var operationIds = primaryHistory.Where(r => r.OperationId.HasValue).Select(r => r.OperationId!.Value).ToHashSet();
            foreach (var revision in transferredHistory)
            {
                var originalReferenceId = revision.ReferenceId;
                var originalRevision = revision.Revision;
                revision.RequestJson = JsonSerializer.Serialize(new { MergedFromReferenceId = originalReferenceId,
                    OriginalRevision = originalRevision, OriginalRequestJson = revision.RequestJson }, JsonOpts);
                revision.ReferenceId = primary.Id;
                revision.Revision = ++revisionCursor;
                if (revision.OperationId is Guid operationId && !operationIds.Add(operationId)) revision.OperationId = null;
                revision.Origin += $"; merged from {originalReferenceId:N} revision {originalRevision}";
            }
            primary.ConcurrencyVersion = revisionCursor;

            primary.IsCitedInDocuments = primary.IsCitedInDocuments || docAnchors.Count > 0;
            primary.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
            primary.ConcurrencyVersion++;

            db.AcademicSources.RemoveRange(secondaries);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            // Clean up old secondary source files & empty directories ONLY after DB transaction commits safely
            foreach (var (_, oldPath) in relocatedFiles)
            {
                try { if (File.Exists(oldPath)) File.Delete(oldPath); } catch { /* best-effort cleanup */ }
            }
            if (workspaceStorage is not null && currentUser.ResearcherId.HasValue)
            {
                var sourcesRoot = Path.Combine(workspaceStorage.GetWorkspaceRootPath(currentUser.ResearcherId.Value, workspaceId), "Sources");
                foreach (var sid in secIds)
                {
                    try
                    {
                        var secDir = Path.Combine(sourcesRoot, sid.ToString("D"));
                        if (Directory.Exists(secDir) && !Directory.EnumerateFileSystemEntries(secDir).Any())
                        {
                            Directory.Delete(secDir, recursive: false);
                        }
                    }
                    catch { /* best-effort cleanup */ }
                }
            }

            InvalidateWorkspaceCache(workspaceId);
            return new MergeReferencesResult(true, primary.Id, secondaries.Count, docAnchors.Count);
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            foreach (var (destPath, _) in relocatedFiles)
            {
                try { if (File.Exists(destPath)) File.Delete(destPath); } catch { /* filesystem rollback compensation */ }
            }
            throw;
        }
    }

    public async Task<WorkspaceReferenceDto> ApplyEnrichmentCandidateAsync(
        Guid workspaceId,
        Guid referenceId,
        ScholarlyMetadataCandidateDto candidate,
        bool overwriteNonEmptyFields = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var rawEntity = await db.AcademicSources.AsNoTracking()
            .Include(s => s.Authors)
            .FirstOrDefaultAsync(s => s.WorkspaceId == workspaceId && s.Id == referenceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Reference record was not found.");

        var rejectedDois = ReferenceReconciliationService.DeserializeRejectedDois(rawEntity.RejectedDoisJson);
        var origins = ReferenceReconciliationService.DeserializeOrigins(rawEntity.FieldProvenanceJson);
        var idSvc = identityService ?? new BibliographicIdentityAndQualityService(new BibliographicMetadataExtractor());

        var existing = await GetByIdAsync(workspaceId, referenceId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Reference record was not found.");

        // Phase 7E.3: Enforce deterministic publication identity compatibility BEFORE applying enrichment
        // so unrelated scholarly candidates or exchanged DOIs can never overwrite the selected publication.
        var existingAuthorNames = existing.Authors.Select(a => a.DisplayName).ToList();
        var candidateAuthorNames = candidate.Authors.Select(a => a.DisplayName).ToList();
        var identityMatch = idSvc.Compare(
            existing.Title, existingAuthorNames, existing.PublicationYear, existing.Doi, existing.JournalOrConference, existing.Publisher, existing.SourceType,
            candidate.Title, candidateAuthorNames, candidate.PublicationYear, candidate.Doi, candidate.JournalOrConference, candidate.Publisher, candidate.SourceType);

        if (identityMatch.Relationship == PublicationIdentityRelationship.DifferentPublication)
        {
            throw new InvalidOperationException(
                $"Enrichment candidate \"{candidate.Title}\" conflicts with target publication \"{existing.Title}\" ({identityMatch.Explanation}). Enrichment was blocked to prevent cross-assigned metadata or DOIs.");
        }

        // Prevent attaching a DOI that already belongs to a different publication in the same workspace
        var candidateDoiNormCheck = AcademicSource.NormalizeDoi(candidate.Doi);
        if (!string.IsNullOrWhiteSpace(candidateDoiNormCheck))
        {
            var conflictingSibling = await db.AcademicSources.AsNoTracking()
                .Where(s => s.WorkspaceId == workspaceId && s.Id != referenceId && s.LifecycleStatus == SourceLifecycleStatus.Active && s.Doi != null)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            foreach (var sib in conflictingSibling)
            {
                if (string.Equals(AcademicSource.NormalizeDoi(sib.Doi), candidateDoiNormCheck, StringComparison.OrdinalIgnoreCase))
                {
                    var sibCmp = idSvc.Compare(
                        existing.Title, existingAuthorNames, existing.PublicationYear, existing.Doi, existing.JournalOrConference, existing.Publisher, existing.SourceType,
                        sib.Title, [], sib.PublicationYear, sib.Doi, sib.JournalOrConference, sib.Publisher, sib.SourceType);
                    if (sibCmp.TitleSimilarity < 0.65)
                    {
                        throw new InvalidOperationException(
                            $"DOI \"{candidateDoiNormCheck}\" is already assigned to a different publication in this workspace (\"{sib.Title}\"). Review and reconcile both records before applying.");
                    }
                }
            }
        }

        bool IsProtected(string fieldKey) =>
            origins.TryGetValue(fieldKey, out var orig)
            && idSvc.GetOriginRank(orig) > idSvc.GetOriginRank(MetadataFieldOrigin.ScholarlyProvider);

        string? Pick(string fieldKey, string? current, string? incoming)
        {
            if (string.IsNullOrWhiteSpace(incoming)) return current;
            if (!string.IsNullOrWhiteSpace(current) && IsProtected(fieldKey)) return current;
            return overwriteNonEmptyFields ? incoming : (string.IsNullOrWhiteSpace(current) ? incoming : current);
        }

        var candidateDoiNorm = AcademicSource.NormalizeDoi(candidate.Doi);
        var safeCandidateDoi = !string.IsNullOrWhiteSpace(candidateDoiNorm) && rejectedDois.Contains(candidateDoiNorm, StringComparer.OrdinalIgnoreCase)
            ? null
            : candidate.Doi;

        var authors = (!IsProtected("authors") && ((overwriteNonEmptyFields && candidate.Authors.Count > 0) || existing.Authors.Count == 0))
            ? candidate.Authors
            : existing.Authors.Select(a => new ReferenceAuthorInput(a.DisplayName, a.FamilyName, a.GivenName, a.IsOrganization, a.IsEditor)).ToList();

        var chosenYear = !IsProtected("year") && overwriteNonEmptyFields
            ? (candidate.PublicationYear ?? existing.PublicationYear)
            : (existing.PublicationYear ?? candidate.PublicationYear);

        return await SaveReferenceAsync(new SaveReferenceRequest(
            WorkspaceId: workspaceId,
            ReferenceId: referenceId,
            Title: Pick("title", existing.Title, candidate.Title) ?? existing.Title,
            SourceType: overwriteNonEmptyFields && !IsProtected("sourceType") ? candidate.SourceType : existing.SourceType,
            Authors: authors,
            PublicationYear: chosenYear,
            PublicationDate: existing.PublicationDate,
            JournalOrConference: Pick("journalOrConference", existing.JournalOrConference, candidate.JournalOrConference),
            Publisher: Pick("publisher", existing.Publisher, candidate.Publisher),
            Edition: existing.Edition,
            Volume: Pick("volume", existing.Volume, candidate.Volume),
            Issue: Pick("issue", existing.Issue, candidate.Issue),
            PageRange: Pick("pageRange", existing.PageRange, candidate.PageRange),
            Doi: Pick("doi", existing.Doi, safeCandidateDoi),
            Isbn: Pick("isbn", existing.Isbn, candidate.Isbn),
            Issn: Pick("issn", existing.Issn, candidate.Issn),
            Url: Pick("url", existing.Url, candidate.Url),
            AccessDate: existing.AccessDate,
            Abstract: Pick("abstract", existing.Abstract, candidate.Abstract),
            Keywords: existing.Keywords,
            Language: existing.Language,
            Institution: existing.Institution,
            VerificationStatus: EvidenceVerificationStatus.Verified,
            ProvenanceOverride: MetadataProvenance.EnrichedScholarly,
            ArticleNumber: Pick("articleNumber", existing.ArticleNumber, candidate.ArticleNumber),
            ExpectedConcurrencyVersion: rawEntity.ConcurrencyVersion), cancellationToken).ConfigureAwait(false);
    }

    public ReferenceMetadataCompletenessDto EvaluateCompleteness(AcademicSource s)
    {
        var missing = new List<string>();
        var totalChecks = 5;
        var passed = 0;

        if (!string.IsNullOrWhiteSpace(s.Title)) passed++; else missing.Add("Title");
        if (s.Authors.Count > 0) passed++; else missing.Add("Authors");
        if (s.PublicationYear.HasValue) passed++; else missing.Add("Publication Year");

        if (s.SourceType is AcademicSourceType.Book or AcademicSourceType.BookChapter)
        {
            if (!string.IsNullOrWhiteSpace(s.Publisher)) passed++; else missing.Add("Publisher");
            if (!string.IsNullOrWhiteSpace(s.Isbn) || !string.IsNullOrWhiteSpace(s.Doi)) passed++; else missing.Add("ISBN or DOI");
        }
        else if (s.SourceType == AcademicSourceType.Website)
        {
            if (!string.IsNullOrWhiteSpace(s.Url)) passed++; else missing.Add("URL");
            if (!string.IsNullOrWhiteSpace(s.AccessDate)) passed++; else missing.Add("Access Date");
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(s.JournalOrConference) || !string.IsNullOrWhiteSpace(s.Publisher) || !string.IsNullOrWhiteSpace(s.Institution))
                passed++;
            else
                missing.Add("Journal / Venue / Publisher");

            if (!string.IsNullOrWhiteSpace(s.Doi) || !string.IsNullOrWhiteSpace(s.Url) || !string.IsNullOrWhiteSpace(s.PageRange))
                passed++;
            else
                missing.Add("DOI / URL / Pages");
        }

        var score = (int)Math.Round(passed * 100.0 / totalChecks);
        return new ReferenceMetadataCompletenessDto(score, missing, missing.Count == 0);
    }

    private WorkspaceReferenceDto MapToDto(AcademicSource s, int citationUsageCount)
    {
        var currentAttachment = s.Attachments
            .OrderByDescending(a => a.IsCurrent)
            .ThenByDescending(a => a.UploadedUtc)
            .FirstOrDefault();
        var hasAttachment = currentAttachment is not null || s.ProcessingStatus is not DocumentProcessingStatus.MetadataOnly;
        var isEligibleRag = s.ProcessingStatus is DocumentProcessingStatus.TextExtracted or DocumentProcessingStatus.ReadyForEmbedding
                            || s.SemanticIndexingStatus == SemanticIndexingStatus.Indexed;
        var (citationKey, groundsResearchDesign, activeInReportCitations, relevance) = ReferenceScopeMetadata.ReadFromSource(s);
        var completeness = EvaluateCompleteness(s);
        var effectiveReadiness = completeness.IsComplete && s.CitationReadinessStatus != CitationReadinessStatus.Invalid
            ? (s.CitationReadinessStatus == CitationReadinessStatus.Verified ? CitationReadinessStatus.Verified : CitationReadinessStatus.Resolved)
            : s.CitationReadinessStatus == CitationReadinessStatus.Invalid
                ? CitationReadinessStatus.Invalid
                : CitationReadinessStatus.NeedsReview;

        return new WorkspaceReferenceDto(
            s.Id, s.WorkspaceId, s.Title, s.SourceType, s.PublicationYear, s.PublicationDate,
            s.JournalOrConference, s.Publisher, s.Edition, s.Volume, s.Issue, s.PageRange,
            s.Doi, s.Isbn, s.Issn, s.Url, s.AccessDate, s.Abstract, s.Keywords, s.Language, s.Institution,
            s.MetadataProvenance, s.VerificationStatus, s.ProcessingStatus, s.SemanticIndexingStatus,
            hasAttachment, isEligibleRag, citationUsageCount, completeness,
            s.Authors.OrderBy(a => a.DisplayOrder)
                .Select(a => new ReferenceAuthorDto(a.Id, a.DisplayName, a.FamilyName, a.GivenName, a.IsOrganization, a.IsEditor, a.DisplayOrder))
                .ToList(),
            s.CreatedUtc, s.UpdatedUtc,
            currentAttachment?.OriginalFileName,
            citationKey,
            groundsResearchDesign,
            activeInReportCitations,
            relevance,
            effectiveReadiness) { MetadataRevision = s.ConcurrencyVersion, ArticleNumber = s.ArticleNumber, FieldProvenance = ReferenceReconciliationService.DeserializeOrigins(s.FieldProvenanceJson) };
    }

    private async Task AuthorizeWorkspaceAsync(Guid workspaceId, bool requireWritable, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || currentUser.ResearcherId is null || currentUser.IsLocked)
        {
            throw new UnauthorizedAccessException("An active unlocked session is required.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ws = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == workspaceId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Workspace was not found.");

        if (ws.OwnerResearcherId != currentUser.ResearcherId.Value)
        {
            throw new UnauthorizedAccessException("You do not have permission to access this workspace.");
        }

        if (requireWritable && ws.Status == WorkspaceStatus.Archived)
        {
            throw new InvalidOperationException("Archived workspaces are read-only. Restore the workspace before modifying references.");
        }
    }

    private void InvalidateWorkspaceCache(Guid workspaceId)
    {
        memoryCache?.InvalidateWorkspace(workspaceId);
    }

    private sealed record RawImportedRecord(
        string Title, AcademicSourceType SourceType, List<ReferenceAuthorInput> Authors, int? PublicationYear,
        string? JournalOrConference, string? Publisher, string? Volume, string? Issue, string? PageRange,
        string? Doi, string? Isbn, string? Issn, string? Url, string? Abstract, string? Keywords,
        string? Institution, string? Edition, string? AccessDate, IReadOnlyList<string> Warnings, string? ArticleNumber = null);

    private static List<RawImportedRecord> ParseStructuredJson(string content, List<string> warnings)
    {
        var results = new List<RawImportedRecord>();
        try
        {
            using var doc = JsonDocument.Parse(content);
            var arr = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement
                : doc.RootElement.TryGetProperty("references", out var rProp) && rProp.ValueKind == JsonValueKind.Array
                    ? rProp
                    : default;

            if (arr.ValueKind != JsonValueKind.Array)
            {
                warnings.Add("JSON file must contain an array of reference objects or a 'references' array.");
                return results;
            }

            foreach (var item in arr.EnumerateArray())
            {
                var title = item.TryGetProperty("title", out var t) ? t.GetString() ?? string.Empty : string.Empty;
                if (string.IsNullOrWhiteSpace(title)) continue;
                int? year = item.TryGetProperty("year", out var y) && y.ValueKind == JsonValueKind.Number ? y.GetInt32()
                    : item.TryGetProperty("publicationYear", out var py) && py.ValueKind == JsonValueKind.Number ? py.GetInt32() : null;
                var authors = new List<ReferenceAuthorInput>();
                if (item.TryGetProperty("authors", out var aArr) && aArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in aArr.EnumerateArray())
                    {
                        var name = a.ValueKind == JsonValueKind.String ? a.GetString() : (a.TryGetProperty("displayName", out var dn) ? dn.GetString() : null);
                        if (!string.IsNullOrWhiteSpace(name)) authors.Add(new ReferenceAuthorInput(name));
                    }
                }
                string? Str(string prop) => item.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;
                var typeValue = Str("sourceType") ?? Str("type");
                var sourceType = Enum.TryParse<AcademicSourceType>(typeValue, true, out var parsedType) && Enum.IsDefined(parsedType)
                    ? parsedType : typeValue is "article" or "journal-article" ? AcademicSourceType.JournalArticle
                    : !string.IsNullOrWhiteSpace(Str("journal") ?? Str("journalOrConference")) ? AcademicSourceType.JournalArticle : AcademicSourceType.Other;
                results.Add(new RawImportedRecord(
                    title, sourceType, authors, year,
                    Str("journal") ?? Str("journalOrConference"), Str("publisher"), Str("volume"), Str("issue"),
                    Str("pages") ?? Str("pageRange"), Str("doi"), Str("isbn"), Str("issn"), Str("url"),
                    Str("abstract"), Str("keywords"), Str("institution"), Str("edition"), Str("accessDate"), [], Str("articleNumber")));
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"Could not parse JSON references: {ex.Message}");
        }
        return results;
    }

    private static (string? Family, string? Given) ParseAuthorNameParts(string displayName, string? family, string? given, bool isOrg)
    {
        if (isOrg) return (displayName.Trim(), null);
        if (!string.IsNullOrWhiteSpace(family)) return (family.Trim(), CleanOpt(given));
        var trimmed = displayName.Trim();
        if (trimmed.Contains(','))
        {
            var parts = trimmed.Split(',', 2);
            return (parts[0].Trim(), parts.Length > 1 ? CleanOpt(parts[1]) : null);
        }
        var words = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 1
            ? (words[0], null)
            : (words[^1], string.Join(" ", words[..^1]));
    }

    private static string? CleanOpt(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static string EscapeBib(string s) => s
        .Replace("\\", "\\textbackslash{}")
        .Replace("{", "\\{")
        .Replace("}", "\\}")
        .Replace("&", "\\&")
        .Replace("%", "\\%")
        .Replace("_", "\\_");
}
