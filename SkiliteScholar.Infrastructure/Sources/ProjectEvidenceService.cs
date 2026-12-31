using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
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
/// Manages workspace-scoped project implementation evidence (source code, SQL schemas,
/// screenshots, requirements, diagrams, CSV test results, logs/configs) strictly separated
/// from academic literature. Never executes uploaded files or logs source code/secrets.
/// </summary>
public sealed class ProjectEvidenceService(
    IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser,
    IWorkspaceService workspaceService,
    IWorkspaceStorageService workspaceStorage,
    IDocumentTextExtractor textExtractor,
    IMemoryCacheService memoryCache,
    TimeProvider timeProvider,
    ILogger<ProjectEvidenceService> logger) : IProjectEvidenceService
{
    public const long MaxEvidenceFileBytes = 50L * 1024 * 1024; // 50 MB
    private const int MaxPreviewChars = 200_000;

    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".java", ".py", ".js", ".ts", ".sql", ".json", ".xml",
        ".md", ".txt", ".pdf", ".docx", ".csv", ".png", ".jpg", ".jpeg",
        ".drawio", ".dio", ".mmd", ".mermaid", ".puml", ".plantuml"
    };

    private static readonly HashSet<string> TextLikeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".java", ".py", ".js", ".ts", ".sql", ".json", ".xml", ".md", ".txt", ".csv"
    };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg"
    };

    public async Task<IReadOnlyList<ProjectEvidenceDto>> SearchAsync(
        Guid workspaceId,
        string? query = null,
        ProjectEvidenceCategory? category = null,
        bool includeArchived = false,
        CancellationToken cancellationToken = default)
    {
        var (researcherId, isArchived) = await EnsureAuthorizedAsync(workspaceId, requireEditable: false, cancellationToken).ConfigureAwait(false);
        var session = currentUser.ActiveSessionId;
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var q = context.ProjectEvidenceItems
            .AsNoTracking()
            .Where(e => e.WorkspaceId == workspaceId);

        if (!includeArchived)
        {
            q = q.Where(e => e.LifecycleStatus == SourceLifecycleStatus.Active);
        }

        if (category.HasValue)
        {
            q = q.Where(e => e.Category == category.Value);
        }

        var items = await q.OrderByDescending(e => e.UpdatedUtc).ToListAsync(cancellationToken).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim();
            items = items.Where(e =>
                e.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                e.OriginalFileName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (e.Description?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (e.TagsCsv?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (e.ExtractedTextPreview?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
        }

        EnsureEvidenceActor(researcherId, session);
        return items.Select(e => Map(e, researcherId, isArchived)).ToList();
    }

    public async Task<ProjectEvidenceDto?> GetByIdAsync(Guid workspaceId, Guid evidenceId, CancellationToken cancellationToken = default)
    {
        var (researcherId, isArchived) = await EnsureAuthorizedAsync(workspaceId, requireEditable: false, cancellationToken).ConfigureAwait(false);
        var session = currentUser.ActiveSessionId;
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await context.ProjectEvidenceItems
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == evidenceId && e.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false);

        EnsureEvidenceActor(researcherId, session);
        return entity is null ? null : Map(entity, researcherId, isArchived);
    }

    public async Task<ProjectEvidenceDto> ImportAsync(
        Guid workspaceId,
        ImportProjectEvidenceRequest request,
        CancellationToken cancellationToken = default)
    {
        var owner = currentUser.ResearcherId; var session = currentUser.ActiveSessionId;
        using var lease = await EvidenceImportLease.AcquireAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        if (owner != currentUser.ResearcherId || session != currentUser.ActiveSessionId || currentUser.IsLocked)
            throw new UnauthorizedAccessException("Researcher session changed while waiting to import evidence.");
        return await ImportCoreAsync(workspaceId, request, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ProjectEvidenceDto> ImportCoreAsync(Guid workspaceId, ImportProjectEvidenceRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.SourceFilePath) || !File.Exists(request.SourceFilePath))
        {
            throw new FileNotFoundException("Evidence file was not found on disk.", request.SourceFilePath);
        }

        var (researcherId, _) = await EnsureAuthorizedAsync(workspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        var importingSession = currentUser.ActiveSessionId;
        SkiliteScholar.Infrastructure.Writer.VisualAssetSafety.RejectForeignManagedImport(
            workspaceStorage.GetWorkspaceRootPath(researcherId, workspaceId), request.SourceFilePath);

        var fileInfo = new FileInfo(request.SourceFilePath);
        var ext = fileInfo.Extension.ToLowerInvariant();

        if (!AllowedExtensions.Contains(ext))
        {
            throw new InvalidOperationException($"Unsupported project evidence format \"{ext}\".");
        }

        if (fileInfo.Length == 0 || fileInfo.Length > MaxEvidenceFileBytes)
        {
            throw new InvalidOperationException($"Evidence file is empty or exceeds the {MaxEvidenceFileBytes / (1024 * 1024)} MB safety limit.");
        }

        int? imageWidth = null;
        int? imageHeight = null;
        if (ImageExtensions.Contains(ext))
        {
            (imageWidth, imageHeight) = ValidateAndReadImageDimensions(request.SourceFilePath, ext);
        }

        string fileHash;
        await using (var fs = File.OpenRead(request.SourceFilePath))
        {
            var hashBytes = await SHA256.HashDataAsync(fs, cancellationToken).ConfigureAwait(false);
            fileHash = Convert.ToHexString(hashBytes).ToLowerInvariant();
        }
        if (request.ExpectedContentHash is not null && !string.Equals(fileHash, request.ExpectedContentHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The source changed after validation. Reopen and review the original before importing.");
        await using (var dedup = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var existing = await dedup.ProjectEvidenceItems.AsNoTracking().FirstOrDefaultAsync(e => e.WorkspaceId == workspaceId
                && e.ContentHash == fileHash && e.LifecycleStatus == SourceLifecycleStatus.Active, cancellationToken).ConfigureAwait(false);
            if (existing is not null) return Map(existing, researcherId, false);
        }

        string? textPreview = null;
        SensitiveScanResult scan = new(false, []);

        if (TextLikeExtensions.Contains(ext))
        {
            var raw = await ReadBoundedTextAsync(request.SourceFilePath, MaxPreviewChars, cancellationToken).ConfigureAwait(false);
            textPreview = raw;
            scan = SensitiveContentScanner.Scan(raw);
        }
        else if (ext is ".pdf" or ".docx")
        {
            var extracted = await textExtractor.ExtractAsync(request.SourceFilePath, cancellationToken).ConfigureAwait(false);
            if (extracted.Succeeded && extracted.HasReadableText)
            {
                textPreview = extracted.FullText.Length > MaxPreviewChars
                    ? extracted.FullText[..MaxPreviewChars]
                    : extracted.FullText;
                scan = SensitiveContentScanner.Scan(textPreview);
            }
        }

        var evidenceId = Guid.NewGuid();
        var storedFileName = $"ev-{evidenceId:N}{ext}";
        string? managedPath = null;

        try
        {
            var workspaceRoot = await workspaceStorage.EnsureWorkspaceDirectoriesAsync(researcherId, workspaceId, cancellationToken).ConfigureAwait(false);
            var evidenceDir = DiskCachePathValidator.ValidatePathWithinRoot(
                workspaceRoot, Path.Combine(workspaceRoot, "Evidence", evidenceId.ToString("D")));
            Directory.CreateDirectory(evidenceDir);

            managedPath = DiskCachePathValidator.ValidatePathWithinRoot(evidenceDir, Path.Combine(evidenceDir, storedFileName));
            var tempPath = managedPath + ".tmp";

            await using (var src = File.OpenRead(request.SourceFilePath))
            await using (var dst = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await src.CopyToAsync(dst, cancellationToken).ConfigureAwait(false);
            }
            File.Move(tempPath, managedPath, overwrite: true);
            await using (var storedOriginal = File.OpenRead(managedPath))
            {
                if (storedOriginal.Length > MaxEvidenceFileBytes || !string.Equals(fileHash,
                    Convert.ToHexStringLower(await SHA256.HashDataAsync(storedOriginal, cancellationToken).ConfigureAwait(false)), StringComparison.Ordinal))
                    throw new InvalidOperationException("The source changed during import. No evidence metadata was committed.");
            }

            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            var title = string.IsNullOrWhiteSpace(request.Title)
                ? Path.GetFileNameWithoutExtension(fileInfo.Name)
                : request.Title.Trim();

            var entity = new ProjectEvidence
            {
                Id = evidenceId,
                WorkspaceId = workspaceId,
                Title = Truncate(title, ProjectEvidence.MaxTitleLength)!,
                Category = request.Category,
                Description = Truncate(request.Description, ProjectEvidence.MaxDescriptionLength),
                TagsCsv = FormatTags(request.Tags),
                OriginalFileName = fileInfo.Name,
                StoredFileName = storedFileName,
                FileExtension = ext,
                MimeType = GetMimeType(ext),
                SizeBytes = fileInfo.Length,
                ContentHash = fileHash,
                CaptureOrCreationDate = request.CaptureOrCreationDate,
                LinkedObjectiveId = request.LinkedObjectiveId,
                LinkedTemplateSectionId = request.LinkedTemplateSectionId,
                VerificationStatus = EvidenceVerificationStatus.Unverified,
                // If likely secrets were detected, default IncludeInAiContext to false for safety!
                IncludeInAiContext = scan.ContainsLikelySecrets ? false : request.IncludeInAiContext,
                ContainsLikelySecrets = scan.ContainsLikelySecrets,
                SecretWarningSummary = scan.Summary,
                ExtractedTextPreview = textPreview,
                ImageWidth = imageWidth,
                ImageHeight = imageHeight,
                LifecycleStatus = SourceLifecycleStatus.Active,
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow,
                ConcurrencyVersion = 1
            };

            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            context.ProjectEvidenceItems.Add(entity);
            if (!currentUser.IsAuthenticated || currentUser.IsLocked || currentUser.ResearcherId != researcherId || currentUser.ActiveSessionId != importingSession)
                throw new UnauthorizedAccessException("Researcher session changed during evidence import.");
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            memoryCache.InvalidateWorkspace(workspaceId);
            return Map(entity, researcherId, isWorkspaceArchived: false);
        }
        catch
        {
            if (!string.IsNullOrWhiteSpace(managedPath))
            {
                try { if (File.Exists(managedPath)) File.Delete(managedPath); } catch { }
                try { if (File.Exists(managedPath + ".tmp")) File.Delete(managedPath + ".tmp"); } catch { }
            }
            throw;
        }
    }

    public async Task<ProjectEvidenceDto> UpdateAsync(
        Guid workspaceId,
        Guid evidenceId,
        UpdateProjectEvidenceRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Title))
        {
            throw new ArgumentException("Evidence title is required.", nameof(request));
        }

        var (researcherId, _) = await EnsureAuthorizedAsync(workspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await context.ProjectEvidenceItems
            .FirstOrDefaultAsync(e => e.Id == evidenceId && e.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Project evidence item not found or does not belong to this workspace.");

        if (entity.LifecycleStatus == SourceLifecycleStatus.Archived)
        {
            throw new InvalidOperationException("Restore archived evidence before editing.");
        }

        if (request.ExpectedConcurrencyVersion > 0 && entity.ConcurrencyVersion != request.ExpectedConcurrencyVersion)
        {
            throw new SourceConcurrencyException("This evidence item was modified by another operation.");
        }

        entity.Title = Truncate(request.Title, ProjectEvidence.MaxTitleLength)!;
        entity.Category = request.Category;
        entity.Description = Truncate(request.Description, ProjectEvidence.MaxDescriptionLength);
        entity.TagsCsv = FormatTags(request.Tags);
        entity.CaptureOrCreationDate = request.CaptureOrCreationDate;
        entity.LinkedObjectiveId = request.LinkedObjectiveId;
        entity.LinkedTemplateSectionId = request.LinkedTemplateSectionId;
        entity.VerificationStatus = request.VerificationStatus;
        entity.VerificationNotes = Truncate(request.VerificationNotes, 1000);
        entity.IncludeInAiContext = request.IncludeInAiContext;
        entity.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        entity.ConcurrencyVersion++;

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        memoryCache.InvalidateWorkspace(workspaceId);
        return Map(entity, researcherId, isWorkspaceArchived: false);
    }

    public async Task<ProjectEvidenceDto> ArchiveAsync(Guid workspaceId, Guid evidenceId, CancellationToken cancellationToken = default)
    {
        var (researcherId, _) = await EnsureAuthorizedAsync(workspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        var session = currentUser.ActiveSessionId;
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await context.ProjectEvidenceItems
            .FirstOrDefaultAsync(e => e.Id == evidenceId && e.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Project evidence item not found.");

        entity.LifecycleStatus = SourceLifecycleStatus.Archived;
        entity.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        entity.ConcurrencyVersion++;
        EnsureEvidenceActor(researcherId, session);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        memoryCache.InvalidateWorkspace(workspaceId);
        return Map(entity, researcherId, false);
    }

    public async Task<ProjectEvidenceDto> RestoreAsync(Guid workspaceId, Guid evidenceId, CancellationToken cancellationToken = default)
    {
        var (researcherId, _) = await EnsureAuthorizedAsync(workspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await context.ProjectEvidenceItems
            .FirstOrDefaultAsync(e => e.Id == evidenceId && e.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Project evidence item not found.");

        entity.LifecycleStatus = SourceLifecycleStatus.Active;
        entity.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        entity.ConcurrencyVersion++;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        memoryCache.InvalidateWorkspace(workspaceId);
        return Map(entity, researcherId, false);
    }

    public async Task<string?> DeletePermanentlyAsync(Guid workspaceId, Guid evidenceId, CancellationToken cancellationToken = default)
    {
        var (researcherId, _) = await EnsureAuthorizedAsync(workspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        var session = currentUser.ActiveSessionId;
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await context.ProjectEvidenceItems
            .FirstOrDefaultAsync(e => e.Id == evidenceId && e.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Project evidence item not found.");

        var identity = evidenceId.ToString();
        var metadata = SkiliteScholar.Infrastructure.Writer.VisualAttachmentService.ReadVisualMetadata(entity.VisualMetadataJson);
        var linkedSections = metadata?.SectionIds.Count ?? 0;
        var referenced = linkedSections > 0
            || await context.DiagramArtifacts.AnyAsync(d => d.WorkspaceId == workspaceId && d.DefinitionJson.Contains(identity), cancellationToken).ConfigureAwait(false)
            || await context.DiagramRevisions.AnyAsync(d => d.WorkspaceId == workspaceId && d.DefinitionJson.Contains(identity), cancellationToken).ConfigureAwait(false)
            || await context.ProjectEvidenceItems.AnyAsync(e => e.WorkspaceId == workspaceId && e.Id != evidenceId
                && e.VisualMetadataJson != null && e.VisualMetadataJson.Contains(identity), cancellationToken).ConfigureAwait(false)
            || await context.ResearchDocumentSections.AnyAsync(s => s.StructuredContentJson.Contains(entity.StoredFileName)
                && context.ResearchDocuments.Any(d => d.Id == s.ResearchDocumentId && d.WorkspaceId == workspaceId), cancellationToken).ConfigureAwait(false)
            || await context.ResearchDocumentVersions.AnyAsync(v => v.WorkspaceId == workspaceId && v.ContentSnapshotJson.Contains(entity.StoredFileName), cancellationToken).ConfigureAwait(false)
            || await context.ResearchDocumentRecoverySnapshots.AnyAsync(s => s.StructuredContentJson.Contains(entity.StoredFileName)
                && context.ResearchDocuments.Any(d => d.Id == s.ResearchDocumentId && d.WorkspaceId == workspaceId), cancellationToken).ConfigureAwait(false);
        if (referenced)
            throw new InvalidOperationException($"This asset has section, figure, source, revision or recovery dependencies ({linkedSections} section association(s)). Archive it to retain recoverability; referenced originals cannot be permanently deleted.");

        context.ProjectEvidenceItems.Remove(entity);
        EnsureEvidenceActor(researcherId, session);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        memoryCache.InvalidateWorkspace(workspaceId);

        var workspaceRoot = workspaceStorage.GetWorkspaceRootPath(researcherId, workspaceId);
        var evidenceDir = DiskCachePathValidator.ValidatePathWithinRoot(
            workspaceRoot, Path.Combine(workspaceRoot, "Evidence", evidenceId.ToString("D")));

        if (!Directory.Exists(evidenceDir) || DiskCachePathValidator.IsReparsePoint(evidenceDir))
        {
            return null;
        }

        try
        {
            Directory.Delete(evidenceDir, recursive: true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Partial filesystem cleanup failure deleting evidence folder {EvidenceId}", evidenceId);
            return "The evidence record was removed, but its managed file was in use and could not be deleted from disk.";
        }
    }

    public async Task<CsvPreviewTable?> TryReadCsvPreviewAsync(
        Guid workspaceId,
        Guid evidenceId,
        int maxRows = 100,
        CancellationToken cancellationToken = default)
    {
        var (researcherId, _) = await EnsureAuthorizedAsync(workspaceId, requireEditable: false, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await context.ProjectEvidenceItems
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == evidenceId && e.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false);

        if (entity is null || !string.Equals(entity.FileExtension, ".csv", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var path = GetManagedEvidencePath(researcherId, workspaceId, evidenceId, entity.StoredFileName);
        if (!File.Exists(path)) return null;

        var bound = Math.Clamp(maxRows, 1, 500);
        var headers = new List<string>();
        var rows = new List<IReadOnlyList<string>>();
        var totalRows = 0;
        var truncated = false;

        using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var headerLine = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
        if (headerLine is null) return new CsvPreviewTable([], [], 0, false);

        headers.AddRange(ParseCsvLine(headerLine));

        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(line)) continue;

            totalRows++;
            if (rows.Count < bound)
            {
                rows.Add(ParseCsvLine(line));
            }
            else
            {
                truncated = true;
                break;
            }
        }

        return new CsvPreviewTable(headers, rows, totalRows, truncated);
    }

    private static (int Width, int Height) ValidateAndReadImageDimensions(string filePath, string ext)
    {
        using var fs = File.OpenRead(filePath);
        Span<byte> header = stackalloc byte[24];
        var read = fs.Read(header);

        if (ext == ".png")
        {
            if (read < 24 || header[0] != 0x89 || header[1] != 0x50 || header[2] != 0x4E || header[3] != 0x47)
            {
                throw new InvalidOperationException("The file does not have a valid PNG image header.");
            }

            var w = BinaryPrimitives.ReadInt32BigEndian(header[16..20]);
            var h = BinaryPrimitives.ReadInt32BigEndian(header[20..24]);
            if (w <= 0 || h <= 0 || w > 25000 || h > 25000)
            {
                throw new InvalidOperationException("PNG image dimensions are invalid or exceed safe preview limits.");
            }

            return (w, h);
        }

        // JPEG: verify SOI (FF D8 FF) and scan SOF0/SOF2 marker for dimensions.
        if (read < 4 || header[0] != 0xFF || header[1] != 0xD8 || header[2] != 0xFF)
        {
            throw new InvalidOperationException("The file does not have a valid JPEG image header.");
        }

        fs.Position = 2;
        while (fs.Position < fs.Length - 8)
        {
            var markerPrefix = fs.ReadByte();
            if (markerPrefix != 0xFF) continue;
            var marker = fs.ReadByte();
            while (marker == 0xFF) marker = fs.ReadByte();
            if (marker < 0 || marker == 0xD9) break;

            var lenHi = fs.ReadByte();
            var lenLo = fs.ReadByte();
            if (lenHi < 0 || lenLo < 0) break;
            var segLen = (lenHi << 8) | lenLo;
            if (segLen < 2) break;

            if (marker is 0xC0 or 0xC1 or 0xC2)
            {
                _ = fs.ReadByte(); // precision
                var hHi = fs.ReadByte();
                var hLo = fs.ReadByte();
                var wHi = fs.ReadByte();
                var wLo = fs.ReadByte();
                var height = (hHi << 8) | hLo;
                var width = (wHi << 8) | wLo;
                if (width > 0 && height > 0 && width <= 25000 && height <= 25000)
                {
                    return (width, height);
                }
                break;
            }

            fs.Position += segLen - 2;
        }

        return (0, 0);
    }

    private static async Task<string> ReadBoundedTextAsync(string filePath, int maxChars, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(filePath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var buffer = new char[Math.Min(maxChars, 16384)];
        var sb = new StringBuilder();
        while (sb.Length < maxChars)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var toRead = Math.Min(buffer.Length, maxChars - sb.Length);
            var count = await reader.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken).ConfigureAwait(false);
            if (count == 0) break;
            sb.Append(buffer, 0, count);
        }
        return sb.ToString();
    }

    private static List<string> ParseCsvLine(string line)
    {
        var cells = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inQuotes)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"')
                {
                    sb.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    inQuotes = false;
                }
                else
                {
                    sb.Append(c);
                }
            }
            else if (c == '"')
            {
                inQuotes = true;
            }
            else if (c == ',')
            {
                cells.Add(sb.ToString().Trim());
                sb.Clear();
            }
            else
            {
                sb.Append(c);
            }
        }

        cells.Add(sb.ToString().Trim());
        return cells;
    }

    private string GetManagedEvidencePath(Guid researcherId, Guid workspaceId, Guid evidenceId, string storedFileName)
    {
        var workspaceRoot = workspaceStorage.GetWorkspaceRootPath(researcherId, workspaceId);
        var canonical = DiskCachePathValidator.ValidatePathWithinRoot(
            workspaceRoot, Path.Combine(workspaceRoot, "Evidence", evidenceId.ToString("D"), storedFileName));
        if (File.Exists(canonical)) return canonical;
        // Writer and Studio reuse the same ProjectEvidence identity for staged visual originals.
        var visual = DiskCachePathValidator.ValidatePathWithinRoot(workspaceRoot,
            Path.Combine(workspaceRoot, "Evidence", "Visuals", storedFileName));
        return File.Exists(visual) ? visual : canonical;
    }
    private void EnsureEvidenceActor(Guid owner, Guid? session)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || currentUser.ResearcherId != owner || currentUser.ActiveSessionId != session)
            throw new UnauthorizedAccessException("Researcher session changed during evidence access.");
    }

    private ProjectEvidenceDto Map(ProjectEvidence e, Guid researcherId, bool isWorkspaceArchived)
    {
        var tags = string.IsNullOrWhiteSpace(e.TagsCsv)
            ? Array.Empty<string>()
            : e.TagsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return new ProjectEvidenceDto(
            e.Id, e.WorkspaceId, e.Title, e.Category, e.Description, tags,
            e.OriginalFileName, e.StoredFileName, e.FileExtension, e.MimeType, e.SizeBytes, e.ContentHash,
            e.CaptureOrCreationDate, e.LinkedObjectiveId, e.LinkedTemplateSectionId,
            e.VerificationStatus, e.VerificationNotes, e.IncludeInAiContext,
            e.ContainsLikelySecrets, e.SecretWarningSummary, e.ExtractedTextPreview,
            e.ImageWidth, e.ImageHeight, e.LifecycleStatus, isWorkspaceArchived,
            GetManagedEvidencePath(researcherId, e.WorkspaceId, e.Id, e.StoredFileName),
            e.ConcurrencyVersion, e.CreatedUtc, e.UpdatedUtc);
    }

    private async Task<(Guid ResearcherId, bool IsArchived)> EnsureAuthorizedAsync(
        Guid workspaceId,
        bool requireEditable,
        CancellationToken cancellationToken)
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
        var isArchived = status == WorkspaceStatus.Archived;
        if (requireEditable && isArchived)
        {
            throw new InvalidOperationException("Archived workspaces are read-only. Restore the workspace before modifying project evidence.");
        }

        return (currentUser.ResearcherId.Value, isArchived);
    }

    private static string? FormatTags(IReadOnlyList<string>? tags)
    {
        if (tags is null || tags.Count == 0) return null;
        var clean = tags.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return clean.Count == 0 ? null : string.Join(", ", clean);
    }

    private static string? Truncate(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var t = value.Trim();
        return t.Length <= maxLen ? t : t[..maxLen];
    }

    private static string GetMimeType(string ext) => ext switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".pdf" => "application/pdf",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".json" => "application/json",
        ".xml" => "application/xml",
        ".csv" => "text/csv",
        ".md" => "text/markdown",
        _ => "text/plain"
    };
}
