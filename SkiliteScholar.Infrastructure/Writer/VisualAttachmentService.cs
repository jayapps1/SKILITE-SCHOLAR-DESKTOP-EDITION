using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Caching;

namespace SkiliteScholar.Infrastructure.Writer;

/// <summary>
/// Phase 7A.1 visual attachment validation, workspace staging, Project Evidence deduplication,
/// and offline-capable numbered academic figure insertion service.
/// Reuses existing ProjectEvidence, DiagramArtifact, and IDocumentFigureService (zero new DB migrations).
/// </summary>
public sealed partial class VisualAttachmentService(
    IDbContextFactory<ScholarDbContext> dbFactory,
    ICurrentUserContext currentUser,
    IWorkspaceStorageService workspaceStorage,
    IDocumentFigureService figureService,
    TimeProvider timeProvider,
    ILogger<VisualAttachmentService> logger) : IVisualAttachmentService
{
    public const long MaxImageBytes = 15L * 1024 * 1024; // 15 MB safe limit for multimodal providers
    public const int MaxImageDimensionPx = 10_000;

    [GeneratedRegex(@"<script\b|javascript:|on\w+\s*=|<foreignObject\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex UnsafeSvgRegex();

    public async Task<VisualAttachmentValidationResult> ValidateAndStageFileAsync(
        Guid workspaceId,
        string sourceFilePath,
        VisualEvidenceClassification classification = VisualEvidenceClassification.OtherVisualEvidence,
        VisualEvidenceStatus status = VisualEvidenceStatus.ProposedDesign,
        VisualAttachmentUsageMode usageMode = VisualAttachmentUsageMode.AnalyzeExplainAndInsertFigure,
        CancellationToken ct = default)
    {
        var researcherId = await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
        {
            return Invalid("The selected image file could not be found.");
        }

        var ext = Path.GetExtension(sourceFilePath).ToLowerInvariant();
        VisualAssetSafety.RejectForeignManagedImport(workspaceStorage.GetWorkspaceRootPath(researcherId, workspaceId), sourceFilePath);
        if (ext is ".drawio" or ".dio")
        {
            return Invalid("Native .drawio files cannot be rendered directly. Export your diagram from Draw.io / diagrams.net as PNG or SVG and upload the exported image.");
        }

        var fi = new FileInfo(sourceFilePath);
        if (fi.Length == 0) return Invalid("The selected image file is empty.");
        if (fi.Length > MaxImageBytes) return Invalid($"Image exceeds the {MaxImageBytes / (1024 * 1024)} MB maximum size limit.");

        var session = currentUser.ActiveSessionId;
        await using var source = new FileStream(sourceFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        if (source.Length > MaxImageBytes) return Invalid("Image exceeds the maximum size limit.");
        var bytes = new byte[checked((int)source.Length)];
        await source.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
        EnsureSession(researcherId, session);
        return await ValidateAndStageBytesAsync(
            researcherId, workspaceId, bytes, Path.GetFileName(sourceFilePath), classification, status, usageMode, ct).ConfigureAwait(false);
    }

    public async Task<VisualAttachmentValidationResult> StageClipboardPngAsync(
        Guid workspaceId,
        byte[] pngBytes,
        string? suggestedFileName = null,
        VisualEvidenceClassification classification = VisualEvidenceClassification.ApplicationScreenshot,
        VisualEvidenceStatus status = VisualEvidenceStatus.ProposedDesign,
        CancellationToken ct = default)
    {
        var researcherId = await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, ct).ConfigureAwait(false);
        if (pngBytes is null || pngBytes.Length == 0) return Invalid("Clipboard image is empty.");
        if (pngBytes.Length > MaxImageBytes) return Invalid($"Clipboard image exceeds the {MaxImageBytes / (1024 * 1024)} MB maximum size limit.");

        var name = string.IsNullOrWhiteSpace(suggestedFileName)
            ? $"clipboard_capture_{timeProvider.GetUtcNow():yyyyMMdd_HHmmss}.png"
            : suggestedFileName.Trim();

        return await ValidateAndStageBytesAsync(
            researcherId, workspaceId, pngBytes, name, classification, status,
            VisualAttachmentUsageMode.AnalyzeExplainAndInsertFigure, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<VisualEvidenceLibraryItemDto>> ListImageEvidenceForWorkspaceAsync(
        Guid workspaceId,
        CancellationToken ct = default)
    {
        var researcherId = await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, ct).ConfigureAwait(false);
        var session = currentUser.ActiveSessionId;
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var rows = await db.ProjectEvidenceItems
            .AsNoTracking()
            .Where(e => e.WorkspaceId == workspaceId && e.LifecycleStatus == SourceLifecycleStatus.Active && e.MimeType.StartsWith("image/"))
            .OrderByDescending(e => e.CreatedUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var wsRoot = workspaceStorage.GetWorkspaceRootPath(researcherId, workspaceId);
        var list = new List<VisualEvidenceLibraryItemDto>();
        foreach (var r in rows)
        {
            var rel = Path.Combine("Evidence", "Visuals", Path.GetFileName(r.StoredFileName));
            var full = DiskCachePathValidator.ValidatePathWithinRoot(wsRoot, Path.Combine(wsRoot, rel));
            if (!File.Exists(full))
            {
                var altRel = Path.Combine("Evidence", r.Id.ToString("D"), Path.GetFileName(r.StoredFileName));
                var altFull = Path.Combine(wsRoot, altRel);
                if (File.Exists(altFull)) { rel = altRel; full = altFull; }
            }
            list.Add(new VisualEvidenceLibraryItemDto(
                r.Id, r.WorkspaceId, r.Title, r.OriginalFileName, r.MimeType, r.SizeBytes,
                r.ContentHash, full, rel, r.CreatedUtc, ReadVisualMetadata(r.VisualMetadataJson), r.ConcurrencyVersion));
        }
        EnsureSession(researcherId, session);
        return list;
    }

    public async Task<Guid> SaveAttachmentToProjectEvidenceAsync(
        Guid workspaceId,
        DraftVisualAttachmentDto attachment,
        Guid? sectionId = null,
        CancellationToken ct = default)
    {
        var owner = currentUser.ResearcherId; var session = currentUser.ActiveSessionId;
        using var lease = await SkiliteScholar.Infrastructure.Sources.EvidenceImportLease.AcquireAsync(workspaceId, ct).ConfigureAwait(false);
        if (owner != currentUser.ResearcherId || session != currentUser.ActiveSessionId || currentUser.IsLocked)
            throw new UnauthorizedAccessException("Researcher session changed while waiting to save visual evidence.");
        return await SaveAttachmentCoreAsync(workspaceId, attachment, sectionId, ct).ConfigureAwait(false);
    }

    private async Task<Guid> SaveAttachmentCoreAsync(Guid workspaceId, DraftVisualAttachmentDto attachment, Guid? sectionId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        if (attachment.Title.Length > 250 || attachment.Description.Length > 4000 || attachment.FigureCaption.Length > 1000
            || attachment.AccessibilityDescription?.Length > 4000 || attachment.ExternalSourceLink?.Length > 2000
            || !Enum.IsDefined(attachment.Classification) || !Enum.IsDefined(attachment.EvidenceStatus))
            throw new InvalidOperationException("Visual metadata exceeds its supported limits or classification values.");
        var owner = await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, ct).ConfigureAwait(false);
        var session = currentUser.ActiveSessionId;
        if (attachment.WorkspaceId != workspaceId)
            throw new UnauthorizedAccessException("Visual attachment does not belong to the active workspace.");

        await VisualAssetSafety.ReadVerifiedAsync(workspaceStorage.GetWorkspaceRootPath(owner, workspaceId), attachment, ct).ConfigureAwait(false);

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        if (sectionId.HasValue && !await db.ResearchDocumentSections.AnyAsync(s => s.Id == sectionId && !s.IsArchivedByTemplateSync
            && db.ResearchDocuments.Any(d => d.Id == s.ResearchDocumentId && d.WorkspaceId == workspaceId), ct).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The selected section does not belong to this workspace.");
        var existing = await db.ProjectEvidenceItems
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.WorkspaceId == workspaceId && e.ContentHash == attachment.ContentSha256, ct)
            .ConfigureAwait(false);

        if (existing is not null)
        {
            if (existing.LifecycleStatus != SourceLifecycleStatus.Active)
                throw new InvalidOperationException("This visual is archived. Restore the existing evidence before reusing it.");
            if (sectionId.HasValue) await SetSectionAssociationAsync(workspaceId, existing.Id, sectionId.Value, true, ct).ConfigureAwait(false);
            EnsureSession(owner, session);
            return existing.Id; // Deduplicate cleanly by SHA-256!
        }

        if (attachment.OriginalSourceEvidenceId.HasValue && !await db.ProjectEvidenceItems.AnyAsync(e => e.Id == attachment.OriginalSourceEvidenceId
            && e.WorkspaceId == workspaceId, ct).ConfigureAwait(false))
            throw new UnauthorizedAccessException("Original editable source does not belong to this workspace.");
        if (attachment.OriginalSourceEvidenceId.HasValue && await db.ProjectEvidenceItems.AnyAsync(e => e.Id == attachment.OriginalSourceEvidenceId
            && e.WorkspaceId == workspaceId && e.FileExtension == ".pdf", ct).ConfigureAwait(false)
            && attachment.OriginalSourcePageNumber is not (> 0 and <= 10_000))
            throw new InvalidOperationException("Specify the original PDF page number (1–10,000) for this exported visual representation.");
        if (!string.IsNullOrWhiteSpace(attachment.ExternalSourceLink) && (!Uri.TryCreate(attachment.ExternalSourceLink, UriKind.Absolute, out var sourceUri)
            || sourceUri.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException("External source links must use HTTPS; private source access is not implied.");

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var entity = new ProjectEvidence
        {
            Id = Guid.NewGuid(),
            WorkspaceId = workspaceId,
            Title = string.IsNullOrWhiteSpace(attachment.Title) ? Path.GetFileNameWithoutExtension(attachment.FileName) : attachment.Title.Trim(),
            Category = MapToEvidenceCategory(attachment.Classification),
            Description = string.IsNullOrWhiteSpace(attachment.Description) ? attachment.FigureCaption : attachment.Description.Trim(),
            TagsCsv = $"{attachment.Classification},{attachment.EvidenceStatus}",
            OriginalFileName = attachment.FileName,
            StoredFileName = Path.GetFileName(attachment.RelativeWorkspacePath),
            FileExtension = Path.GetExtension(attachment.FileName).ToLowerInvariant(),
            MimeType = attachment.MimeType,
            SizeBytes = attachment.SizeBytes,
            ContentHash = attachment.ContentSha256,
            ImageWidth = attachment.WidthPx > 0 ? attachment.WidthPx : null,
            ImageHeight = attachment.HeightPx > 0 ? attachment.HeightPx : null,
            VisualMetadataJson = JsonSerializer.Serialize(new VisualEvidenceMetadata(1, attachment.Classification,
                attachment.Classification != VisualEvidenceClassification.OtherVisualEvidence, attachment.EvidenceStatus,
                sectionId.HasValue ? [sectionId.Value] : [], attachment.OriginalSourceEvidenceId,
                attachment.ExternalSourceLink, attachment.AccessibilityDescription,
                OriginalSourcePageNumber: attachment.OriginalSourcePageNumber)),
            LinkedObjectiveId = attachment.LinkedObjectiveId,
            VerificationStatus = EvidenceVerificationStatus.Unverified, // Uploading never auto-marks verified
            IncludeInAiContext = attachment.UsageMode != VisualAttachmentUsageMode.SaveToProjectEvidence,
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        };
        db.ProjectEvidenceItems.Add(entity);
        EnsureSession(owner, session);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return entity.Id;
    }

    public async Task<DocumentFigureAnchorDto> InsertVisualAttachmentAsFigureAsync(
        Guid workspaceId,
        Guid sectionId,
        DraftVisualAttachmentDto attachment,
        string? captionOverride = null,
        string? academicExplanation = null,
        string? sourceAttributionOverride = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        var insertingOwner = await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, ct).ConfigureAwait(false);
        var insertingSession = currentUser.ActiveSessionId;
        if (attachment.WorkspaceId != workspaceId)
            throw new UnauthorizedAccessException("Visual attachment does not belong to the active workspace.");

        var evidenceId = await SaveAttachmentToProjectEvidenceAsync(workspaceId, attachment, sectionId, ct).ConfigureAwait(false);
        await using (var metadataDb = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            var canonical = await metadataDb.ProjectEvidenceItems.AsNoTracking().SingleAsync(e => e.Id == evidenceId && e.WorkspaceId == workspaceId, ct).ConfigureAwait(false);
            var approved = ReadVisualMetadata(canonical.VisualMetadataJson);
            if (approved?.ClassificationApproved == true)
                attachment = attachment with { Classification = approved.Classification, EvidenceStatus = approved.EvidenceStatus, Title = canonical.Title };
        }
        var figureAsset = attachment;
        var needsRepresentation = attachment.MimeType is not ("image/png" or "image/jpeg");
        if (attachment.MimeType == "image/png")
        {
            var owner = await AuthorizeWorkspaceAsync(workspaceId, true, ct).ConfigureAwait(false);
            var original = await VisualAssetSafety.ReadVerifiedAsync(workspaceStorage.GetWorkspaceRootPath(owner, workspaceId), attachment, ct).ConfigureAwait(false);
            needsRepresentation = !VisualRasterMetadata.IsPdfCompatiblePng(original);
        }
        if (needsRepresentation)
        {
            await using var evidenceDb = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var evidence = await evidenceDb.ProjectEvidenceItems.AsNoTracking().SingleAsync(e => e.Id == evidenceId && e.WorkspaceId == workspaceId, ct).ConfigureAwait(false);
            var metadata = ReadVisualMetadata(evidence.VisualMetadataJson);
            if (metadata?.ExportRepresentationRelativePath is null || metadata.ExportRepresentationSha256 is null)
                throw new InvalidOperationException("This original requires a compatible PNG representation for Writer/export. Preview the SVG locally to prepare its representation, or attach a researcher-exported PNG/JPEG. The original is preserved.");
            var owner = await AuthorizeWorkspaceAsync(workspaceId, true, ct).ConfigureAwait(false);
            var root = workspaceStorage.GetWorkspaceRootPath(owner, workspaceId);
            var full = DiskCachePathValidator.ValidatePathWithinRoot(root, Path.Combine(root, metadata.ExportRepresentationRelativePath));
            figureAsset = attachment with { RelativeWorkspacePath = metadata.ExportRepresentationRelativePath, FullLocalPath = full,
                ContentSha256 = metadata.ExportRepresentationSha256, SizeBytes = new FileInfo(full).Length,
                MimeType = "image/png", FileName = "derived.png", WidthPx = metadata.ExportWidthPx, HeightPx = metadata.ExportHeightPx };
            await VisualAssetSafety.ReadVerifiedAsync(root, figureAsset, ct).ConfigureAwait(false);
        }

        var caption = !string.IsNullOrWhiteSpace(captionOverride)
            ? captionOverride.Trim()
            : !string.IsNullOrWhiteSpace(attachment.FigureCaption)
                ? attachment.FigureCaption.Trim()
                : !string.IsNullOrWhiteSpace(attachment.Title)
                    ? attachment.Title.Trim()
                    : Path.GetFileNameWithoutExtension(attachment.FileName);

        var attribution = !string.IsNullOrWhiteSpace(sourceAttributionOverride)
            ? sourceAttributionOverride.Trim()
            : !string.IsNullOrWhiteSpace(attachment.SourceAttribution)
                ? attachment.SourceAttribution.Trim()
                : DefaultAttributionForStatus(attachment.EvidenceStatus);

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        Guid diagramArtifactId;

        await using (var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            // Reuse existing DiagramArtifact if this exact original image was already registered in this workspace
            var existingDiag = await db.DiagramArtifacts
                .AsNoTracking()
                .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId && d.RendererVersion == "UploadedVisualEvidence-1.0"
                    && d.DefinitionJson.Contains(evidenceId.ToString()), ct)
                .ConfigureAwait(false);

            if (existingDiag is not null)
            {
                diagramArtifactId = existingDiag.Id;
                if (existingDiag.RenderedPngRelativePath != figureAsset.RelativeWorkspacePath)
                {
                    db.DiagramArtifacts.Attach(existingDiag);
                    existingDiag.RenderedPngRelativePath = figureAsset.RelativeWorkspacePath;
                    existingDiag.CurrentRevisionNumber++; existingDiag.ConcurrencyVersion++; existingDiag.UpdatedUtc = utcNow;
                    db.DiagramRevisions.Add(new DiagramRevision { Id = Guid.NewGuid(), WorkspaceId = workspaceId,
                        DiagramArtifactId = existingDiag.Id, RevisionNumber = existingDiag.CurrentRevisionNumber,
                        Label = "Updated compatible representation (original unchanged)", DefinitionJson = existingDiag.DefinitionJson,
                        SourceSyntax = "", CreatedUtc = utcNow });
                    EnsureSession(insertingOwner, insertingSession);
                    await db.SaveChangesAsync(ct).ConfigureAwait(false);
                }
            }
            else
            {
                var diag = new DiagramArtifact
                {
                    Id = Guid.NewGuid(),
                    WorkspaceId = workspaceId,
                    Title = string.IsNullOrWhiteSpace(attachment.Title) ? caption : attachment.Title.Trim(),
                    Caption = caption,
                    Description = attachment.Description,
                    SourceAttribution = attribution,
                    DiagramType = MapToDiagramType(attachment.Classification),
                    Origin = DiagramOrigin.Imported,
                    RendererVersion = "UploadedVisualEvidence-1.0",
                    DefinitionJson = $"{{\"evidenceId\":\"{evidenceId:D}\",\"sha256\":\"{attachment.ContentSha256}\",\"classification\":\"{attachment.Classification}\"}}",
                    SourceSyntax = string.Empty,
                    RenderedPngRelativePath = figureAsset.RelativeWorkspacePath,
                    RenderedSvgRelativePath = attachment.MimeType == "image/svg+xml" ? attachment.RelativeWorkspacePath : null,
                    CurrentRevisionNumber = 1,
                    CreatedUtc = utcNow,
                    UpdatedUtc = utcNow
                };
                db.DiagramArtifacts.Add(diag);
                EnsureSession(insertingOwner, insertingSession);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                diagramArtifactId = diag.Id;
            }
        }

        // Delegate to existing IDocumentFigureService for template-aware numbering, List of Figures & DOCX embedding!
        EnsureSession(insertingOwner, insertingSession);
        var anchor = await figureService.InsertDiagramIntoSectionAsync(new InsertFigureIntoReportRequest(
            WorkspaceId: workspaceId,
            SectionId: sectionId,
            DiagramArtifactId: diagramArtifactId,
            CaptionOverride: caption,
            AcademicExplanation: academicExplanation,
            SourceAttribution: attribution,
            DisplayWidthPx: figureAsset.WidthPx > 0 ? Math.Min(540, figureAsset.WidthPx) : 540,
            DisplayHeightPx: figureAsset.WidthPx > 0 && figureAsset.HeightPx > 0
                ? Math.Min(540, figureAsset.WidthPx) * (double)figureAsset.HeightPx / figureAsset.WidthPx : 340,
            InsertAtBlockIndex: attachment.FigureInsertionBlockIndex), ct).ConfigureAwait(false);

        logger.LogInformation("Inserted visual attachment {FileName} as numbered figure {Label} in section {SectionId}.",
            attachment.FileName, anchor.FigureNumberLabel, sectionId);
        return anchor;
    }

    private async Task<VisualAttachmentValidationResult> ValidateAndStageBytesAsync(
        Guid researcherId,
        Guid workspaceId,
        byte[] bytes,
        string fileName,
        VisualEvidenceClassification classification,
        VisualEvidenceStatus status,
        VisualAttachmentUsageMode usageMode,
        CancellationToken ct)
    {
        var session = currentUser.ActiveSessionId;
        EnsureSession(researcherId, session);
        var (ok, mime, ext, wPx, hPx, err) = InspectImageHeader(bytes, fileName);
        if (!ok) return Invalid(err ?? "Unsupported or corrupted image file.");
        var originalExtension = Path.GetExtension(fileName).ToLowerInvariant();
        if (originalExtension != ext && !(ext == ".jpg" && originalExtension == ".jpeg") && !(ext == ".tiff" && originalExtension == ".tif"))
            return Invalid("The file extension does not match its actual image format. Export or rename the original to its correct supported format before import.");

        if (wPx > MaxImageDimensionPx || hPx > MaxImageDimensionPx || (long)wPx * hPx > VisualRasterMetadata.MaximumPixels)
        {
            return Invalid($"Image dimensions ({wPx}×{hPx}px) exceed the {MaxImageDimensionPx}px safety limit.");
        }

        var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await workspaceStorage.EnsureWorkspaceDirectoriesAsync(researcherId, workspaceId, ct).ConfigureAwait(false);
        var wsRoot = workspaceStorage.GetWorkspaceRootPath(researcherId, workspaceId);
        var visualsDir = Path.Combine(wsRoot, "Evidence", "Visuals");
        Directory.CreateDirectory(visualsDir);

        // Content-addressed names deduplicate identical originals even when imported under another filename.
        // Original filenames remain metadata and never determine a managed storage path.
        var storedName = $"visual_{sha256}{ext}";
        var relPath = Path.Combine("Evidence", "Visuals", storedName);
        var fullPath = DiskCachePathValidator.ValidatePathWithinRoot(wsRoot, Path.Combine(wsRoot, relPath));

        if (!File.Exists(fullPath))
        {
            var temporary = fullPath + $".{Guid.NewGuid():N}.tmp";
            try
            {
                await File.WriteAllBytesAsync(temporary, bytes, ct).ConfigureAwait(false);
                EnsureSession(researcherId, session);
                ct.ThrowIfCancellationRequested();
                try { File.Move(temporary, fullPath, overwrite: false); }
                catch (IOException) when (File.Exists(fullPath)) { /* Another import may have staged the same original. */ }
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        // Never accept a damaged or colliding managed file merely because its name exists.
        var storedHash = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(fullPath, ct).ConfigureAwait(false)));
        if (storedHash != sha256) return Invalid("Stored original differs from the imported file. No original was overwritten.");
        EnsureSession(researcherId, session);

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var existingEvidence = await db.ProjectEvidenceItems
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.WorkspaceId == workspaceId && e.ContentHash == sha256, ct)
            .ConfigureAwait(false);

        var warnings = new List<string>();
        var piiWarning = classification is VisualEvidenceClassification.ApplicationScreenshot or VisualEvidenceClassification.TestingEvidence;
        if (piiWarning)
        {
            warnings.Add("Privacy check: Screenshots may contain personal records, credentials or confidential research. Review and redact sensitive information before external AI transmission.");
        }
        if (mime == "image/svg+xml")
        {
            warnings.Add("SVG uploaded: validated against scripts. For maximum compatibility with all vision AI models and Microsoft Word, PNG export is recommended.");
        }

        var dto = new DraftVisualAttachmentDto(
            AttachmentId: $"img_{Guid.NewGuid():N}"[..12],
            WorkspaceId: workspaceId,
            FileName: fileName,
            MimeType: mime,
            SizeBytes: bytes.Length,
            WidthPx: wPx,
            HeightPx: hPx,
            ContentSha256: sha256,
            RelativeWorkspacePath: relPath,
            FullLocalPath: fullPath,
            Classification: classification,
            EvidenceStatus: status,
            UsageMode: usageMode,
            Title: AcademicFigureCaption.SuggestFromTitle(fileName),
            FigureCaption: AcademicFigureCaption.SuggestFromTitle(fileName),
            SourceAttribution: DefaultAttributionForStatus(status),
            LinkedEvidenceId: existingEvidence?.Id,
            ContainsPotentialPiiWarning: piiWarning);

        return new VisualAttachmentValidationResult(
            true, dto, existingEvidence is not null, existingEvidence?.Id, warnings);
    }

    internal static (bool Ok, string Mime, string Ext, int W, int H, string? Error) InspectImageHeader(byte[] bytes, string fileName)
    {
        if (bytes.Length < 8) return (false, "", "", 0, 0, "File is too small to be a valid image.");

        // PNG: 89 50 4E 47 0D 0A 1A 0A
        if (bytes.Length >= 45 && bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
            && bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8))
        {
            var w = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
            var h = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
            return w > 0 && h > 0 ? (true, "image/png", ".png", w, h, null)
                : (false, "", "", 0, 0, "PNG dimensions must be positive.");
        }
        // JPEG: FF D8 FF
        if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return VisualRasterMetadata.TryReadJpeg(bytes, out var width, out var height, out _)
                ? (true, "image/jpeg", ".jpg", width, height, null)
                : (false, "", "", 0, 0, "JPEG is malformed or exceeds the supported pixel/color limits.");
        }
        // WebP: RIFF....WEBP
        if (bytes.Length >= 12 && bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F'
            && bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P')
        {
            return VisualRasterMetadata.TryReadWebP(bytes, out var width, out var height)
                ? (true, "image/webp", ".webp", width, height, null) : (false, "", "", 0, 0, "WebP has unsupported or unsafe dimensions/header.");
        }
        // BMP: BM
        if (bytes.Length >= 26 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
        {
            var w = BitConverter.ToInt32(bytes, 18);
            var h = Math.Abs((long)BitConverter.ToInt32(bytes, 22));
            return w > 0 && h is > 0 and <= 10_000 ? (true, "image/bmp", ".bmp", w, (int)h, null)
                : (false, "", "", 0, 0, "BMP has invalid dimensions.");
        }
        // TIFF: II*\0 or MM\0*
        if ((bytes[0] == 0x49 && bytes[1] == 0x49 && bytes[2] == 0x2A && bytes[3] == 0x00)
            || (bytes[0] == 0x4D && bytes[1] == 0x4D && bytes[2] == 0x00 && bytes[3] == 0x2A))
        {
            return VisualRasterMetadata.TryReadTiff(bytes, out var width, out var height)
                ? (true, "image/tiff", ".tiff", width, height, null) : (false, "", "", 0, 0, "TIFF has unsupported or unsafe dimensions/header.");
        }
        // Safe SVG check
        var ext = Path.GetExtension(fileName);
        if (ext.Equals(".svg", StringComparison.OrdinalIgnoreCase))
        {
            if (VisualAssetSafety.ValidateSvg(bytes) is { } svgError)
                return (false, "", "", 0, 0, svgError);
            return (true, "image/svg+xml", ".svg", 0, 0, null);
        }

        return (false, "", "", 0, 0, "Unsupported or corrupted image format. Supported formats: PNG, JPEG, WebP, BMP, TIFF, and safe SVG.");
    }

    private static string DefaultAttributionForStatus(VisualEvidenceStatus status) => status switch
    {
        VisualEvidenceStatus.ImplementedSystem => "Source: Researcher's implementation.",
        VisualEvidenceStatus.VerifiedTestEvidence => "Source: Researcher's testing evidence.",
        VisualEvidenceStatus.FieldData => "Source: Researcher's field data.",
        VisualEvidenceStatus.InterfacePrototype => "Source: Researcher's interface prototype.",
        VisualEvidenceStatus.AiGeneratedIllustration => "Source: AI-assisted illustration (requires review).",
        _ => "Source: Researcher's design."
    };

    private static ProjectEvidenceCategory MapToEvidenceCategory(VisualEvidenceClassification c) => c switch
    {
        VisualEvidenceClassification.EntityRelationshipDiagram or VisualEvidenceClassification.DatabaseSchema => ProjectEvidenceCategory.DatabaseSchema,
        VisualEvidenceClassification.SystemArchitecture or VisualEvidenceClassification.ClassDiagram or VisualEvidenceClassification.SequenceDiagram or VisualEvidenceClassification.UseCaseDiagram or VisualEvidenceClassification.ActivityDiagram or VisualEvidenceClassification.DataFlowDiagram or VisualEvidenceClassification.Flowchart => ProjectEvidenceCategory.SystemDiagram,
        VisualEvidenceClassification.ApplicationScreenshot or VisualEvidenceClassification.InterfacePrototype => ProjectEvidenceCategory.ApplicationScreenshot,
        VisualEvidenceClassification.TestingEvidence => ProjectEvidenceCategory.TestResult,
        _ => ProjectEvidenceCategory.Other
    };

    private static DiagramType MapToDiagramType(VisualEvidenceClassification c) => c switch
    {
        VisualEvidenceClassification.EntityRelationshipDiagram => DiagramType.EntityRelationshipDiagram,
        VisualEvidenceClassification.DatabaseSchema => DiagramType.DatabaseSchema,
        VisualEvidenceClassification.UseCaseDiagram => DiagramType.UmlUseCase,
        VisualEvidenceClassification.ClassDiagram => DiagramType.UmlClass,
        VisualEvidenceClassification.SequenceDiagram => DiagramType.UmlSequence,
        VisualEvidenceClassification.ActivityDiagram => DiagramType.UmlActivity,
        VisualEvidenceClassification.DataFlowDiagram => DiagramType.DataFlowDiagram,
        VisualEvidenceClassification.Flowchart => DiagramType.Flowchart,
        VisualEvidenceClassification.ConceptualFramework => DiagramType.ConceptualFramework,
        VisualEvidenceClassification.TheoreticalFramework => DiagramType.TheoreticalFramework,
        VisualEvidenceClassification.StateMachineDiagram => DiagramType.UmlState,
        VisualEvidenceClassification.ResearchMethodologyFlowchart => DiagramType.ResearchMethodologyFlowchart,
        VisualEvidenceClassification.ResearchProcessDiagram => DiagramType.ResearchProcessDiagram,
        VisualEvidenceClassification.OrganisationalChart => DiagramType.OrganisationalChart,
        VisualEvidenceClassification.StudyAreaMap => DiagramType.StudyAreaMap,
        VisualEvidenceClassification.InterfacePrototype => DiagramType.InterfacePrototype,
        VisualEvidenceClassification.ApplicationScreenshot => DiagramType.ApplicationScreenshot,
        VisualEvidenceClassification.SystemArchitecture => DiagramType.SystemArchitecture,
        _ => DiagramType.OtherAcademicIllustration
    };

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string((name ?? "image").Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrEmpty(clean) ? "image" : clean[..Math.Min(48, clean.Length)];
    }

    private static VisualAttachmentValidationResult Invalid(string message) =>
        new(false, null, false, null, [], message);

    internal static VisualEvidenceMetadata? ReadVisualMetadata(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { var metadata = JsonSerializer.Deserialize<VisualEvidenceMetadata>(json); return metadata?.SectionIds is null ? null : metadata; }
        catch (JsonException) { return null; }
    }

    /// <summary>Explicit reversible association. Removing context association does not delete an
    /// inserted occurrence or the protected original, which have independent lifetimes.</summary>
    public async Task SetSectionAssociationAsync(Guid workspaceId, Guid evidenceId, Guid sectionId, bool attach, CancellationToken ct = default)
    {
        var owner = await AuthorizeWorkspaceAsync(workspaceId, true, ct).ConfigureAwait(false);
        var session = currentUser.ActiveSessionId;
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        if (!await db.ResearchDocumentSections.AnyAsync(s => s.Id == sectionId && !s.IsArchivedByTemplateSync
            && db.ResearchDocuments.Any(d => d.Id == s.ResearchDocumentId && d.WorkspaceId == workspaceId), ct).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The selected section is unavailable in this workspace.");
        var evidence = await db.ProjectEvidenceItems.FirstOrDefaultAsync(e => e.Id == evidenceId && e.WorkspaceId == workspaceId, ct).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Visual evidence was not found in this workspace.");
        var metadata = ReadVisualMetadata(evidence.VisualMetadataJson) ?? new VisualEvidenceMetadata(1,
            VisualEvidenceClassification.OtherVisualEvidence, false, VisualEvidenceStatus.ProposedDesign, []);
        var sections = metadata.SectionIds.ToHashSet();
        if (attach) sections.Add(sectionId); else sections.Remove(sectionId);
        evidence.VisualMetadataJson = JsonSerializer.Serialize(metadata with { SectionIds = sections.Order().ToArray() });
        evidence.ConcurrencyVersion++; evidence.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        EnsureSession(owner, session);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task UpdateVisualMetadataAsync(Guid workspaceId, Guid evidenceId, string title, string? description,
        VisualEvidenceMetadata metadata, int expectedVersion, CancellationToken ct = default)
    {
        var owner = await AuthorizeWorkspaceAsync(workspaceId, true, ct).ConfigureAwait(false);
        var session = currentUser.ActiveSessionId;
        if (string.IsNullOrWhiteSpace(title) || title.Length > 250 || description?.Length > 4000
            || metadata.AccessibilityDescription?.Length > 4000 || metadata.ExternalSourceLink?.Length > 2000)
            throw new InvalidOperationException("Use a title up to 250 characters and descriptions up to 4,000 characters.");
        if (metadata.ExternalSourceLink is { Length: > 0 } link && (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || uri.Scheme != "https"))
            throw new InvalidOperationException("Source links must use HTTPS. No private source access is implied.");
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var evidence = await db.ProjectEvidenceItems.FirstOrDefaultAsync(e => e.Id == evidenceId && e.WorkspaceId == workspaceId, ct).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Visual evidence is not available in this workspace.");
        if (evidence.ConcurrencyVersion != expectedVersion) throw new InvalidOperationException("Visual metadata changed. Reload before saving.");
        if (metadata.OriginalSourceEvidenceId.HasValue && !await db.ProjectEvidenceItems.AnyAsync(e => e.Id == metadata.OriginalSourceEvidenceId && e.WorkspaceId == workspaceId, ct).ConfigureAwait(false))
            throw new UnauthorizedAccessException("Original source must belong to this workspace.");
        if (metadata.OriginalSourceEvidenceId.HasValue && await db.ProjectEvidenceItems.AnyAsync(e => e.Id == metadata.OriginalSourceEvidenceId
            && e.WorkspaceId == workspaceId && e.FileExtension == ".pdf", ct).ConfigureAwait(false)
            && metadata.OriginalSourcePageNumber is not (> 0 and <= 10_000))
            throw new InvalidOperationException("A declared source PDF page number is required for the exported representation.");
        var prior = ReadVisualMetadata(evidence.VisualMetadataJson);
        evidence.Title = title.Trim(); evidence.Description = description;
        // Section associations are changed only through their ownership-checked operation.
        evidence.VisualMetadataJson = JsonSerializer.Serialize(metadata with { Version = 1, SectionIds = prior?.SectionIds ?? [],
            ExportRepresentationRelativePath = prior?.ExportRepresentationRelativePath,
            ExportRepresentationSha256 = prior?.ExportRepresentationSha256,
            ExportWidthPx = prior?.ExportWidthPx ?? 0, ExportHeightPx = prior?.ExportHeightPx ?? 0 });
        evidence.ConcurrencyVersion++; evidence.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        EnsureSession(owner, session);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task RegisterDerivedPngAsync(Guid workspaceId, Guid evidenceId, byte[] pngBytes, CancellationToken ct = default)
    {
        var owner = await AuthorizeWorkspaceAsync(workspaceId, true, ct).ConfigureAwait(false);
        var session = currentUser.ActiveSessionId;
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var evidence = await db.ProjectEvidenceItems.FirstOrDefaultAsync(e => e.Id == evidenceId && e.WorkspaceId == workspaceId, ct).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Original visual evidence does not belong to this workspace.");
        EnsureSession(owner, session);
        var staged = await StageClipboardPngAsync(workspaceId, pngBytes, "derived.png", ct: ct).ConfigureAwait(false);
        if (!staged.IsValid || staged.Attachment?.MimeType != "image/png")
            throw new InvalidOperationException(staged.ErrorMessage ?? "A valid bounded PNG representation is required.");
        var metadata = ReadVisualMetadata(evidence.VisualMetadataJson) ?? new VisualEvidenceMetadata(1,
            VisualEvidenceClassification.OtherVisualEvidence, false, VisualEvidenceStatus.ProposedDesign, []);
        // Derived output is metadata on the original identity, never a replacement of its file/hash.
        evidence.VisualMetadataJson = JsonSerializer.Serialize(metadata with
        {
            ExportRepresentationRelativePath = staged.Attachment.RelativeWorkspacePath,
            ExportRepresentationSha256 = staged.Attachment.ContentSha256,
            ExportWidthPx = staged.Attachment.WidthPx, ExportHeightPx = staged.Attachment.HeightPx
        });
        evidence.ConcurrencyVersion++; evidence.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        EnsureSession(owner, session);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private void EnsureSession(Guid owner, Guid? session)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || currentUser.ResearcherId != owner || currentUser.ActiveSessionId != session)
            throw new UnauthorizedAccessException("Researcher session changed. Reopen the visual in the active workspace.");
    }

    private async Task<Guid> AuthorizeWorkspaceAsync(Guid workspaceId, bool requireWritable, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || currentUser.ResearcherId is null || currentUser.IsLocked)
            throw new UnauthorizedAccessException("An active unlocked session is required.");

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ws = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == workspaceId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Workspace was not found.");

        if (ws.OwnerResearcherId != currentUser.ResearcherId.Value)
            throw new UnauthorizedAccessException("You do not have permission to access this workspace.");
        if (requireWritable && ws.Status == WorkspaceStatus.Archived)
            throw new InvalidOperationException("Archived workspaces are read-only.");

        return currentUser.ResearcherId.Value;
    }
}
