using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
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
        if (ext is ".drawio" or ".dio")
        {
            return Invalid("Native .drawio files cannot be rendered directly. Export your diagram from Draw.io / diagrams.net as PNG or SVG and upload the exported image.");
        }

        var fi = new FileInfo(sourceFilePath);
        if (fi.Length == 0) return Invalid("The selected image file is empty.");
        if (fi.Length > MaxImageBytes) return Invalid($"Image exceeds the {MaxImageBytes / (1024 * 1024)} MB maximum size limit.");

        var bytes = await File.ReadAllBytesAsync(sourceFilePath, ct).ConfigureAwait(false);
        return await ValidateAndStageBytesAsync(
            researcherId, workspaceId, bytes, Path.GetFileName(sourceFilePath), classification, status, usageMode, ct).ConfigureAwait(false);
    }

    public async Task<VisualAttachmentValidationResult> StageClipboardPngAsync(
        Guid workspaceId,
        byte[] pngBytes,
        string? suggestedFileName = null,
        VisualEvidenceClassification classification = VisualEvidenceClassification.ApplicationScreenshot,
        VisualEvidenceStatus status = VisualEvidenceStatus.ImplementedSystem,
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
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var rows = await db.ProjectEvidenceItems
            .AsNoTracking()
            .Where(e => e.WorkspaceId == workspaceId && e.MimeType.StartsWith("image/"))
            .OrderByDescending(e => e.CreatedUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var wsRoot = workspaceStorage.GetWorkspaceRootPath(researcherId, workspaceId);
        var list = new List<VisualEvidenceLibraryItemDto>();
        foreach (var r in rows)
        {
            var rel = Path.Combine("Evidence", "Visuals", r.StoredFileName);
            var full = Path.Combine(wsRoot, rel);
            if (!File.Exists(full))
            {
                var altRel = Path.Combine("Evidence", r.StoredFileName);
                var altFull = Path.Combine(wsRoot, altRel);
                if (File.Exists(altFull)) { rel = altRel; full = altFull; }
            }
            list.Add(new VisualEvidenceLibraryItemDto(
                r.Id, r.WorkspaceId, r.Title, r.OriginalFileName, r.MimeType, r.SizeBytes,
                r.ContentHash, full, rel, r.CreatedUtc));
        }
        return list;
    }

    public async Task<Guid> SaveAttachmentToProjectEvidenceAsync(
        Guid workspaceId,
        DraftVisualAttachmentDto attachment,
        Guid? sectionId = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, ct).ConfigureAwait(false);
        if (attachment.WorkspaceId != workspaceId)
            throw new UnauthorizedAccessException("Visual attachment does not belong to the active workspace.");

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var existing = await db.ProjectEvidenceItems
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.WorkspaceId == workspaceId && e.ContentHash == attachment.ContentSha256, ct)
            .ConfigureAwait(false);

        if (existing is not null)
        {
            return existing.Id; // Deduplicate cleanly by SHA-256!
        }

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
            LinkedObjectiveId = attachment.LinkedObjectiveId,
            VerificationStatus = EvidenceVerificationStatus.Unverified, // Uploading never auto-marks verified
            IncludeInAiContext = true,
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        };
        db.ProjectEvidenceItems.Add(entity);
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
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, ct).ConfigureAwait(false);
        if (attachment.WorkspaceId != workspaceId)
            throw new UnauthorizedAccessException("Visual attachment does not belong to the active workspace.");

        var evidenceId = await SaveAttachmentToProjectEvidenceAsync(workspaceId, attachment, sectionId, ct).ConfigureAwait(false);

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
                .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId && d.RenderedPngRelativePath == attachment.RelativeWorkspacePath, ct)
                .ConfigureAwait(false);

            if (existingDiag is not null)
            {
                diagramArtifactId = existingDiag.Id;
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
                    Origin = DiagramOrigin.Manual,
                    RendererVersion = "UploadedVisualEvidence-1.0",
                    DefinitionJson = $"{{\"evidenceId\":\"{evidenceId:D}\",\"sha256\":\"{attachment.ContentSha256}\",\"classification\":\"{attachment.Classification}\"}}",
                    SourceSyntax = string.Empty,
                    RenderedPngRelativePath = attachment.RelativeWorkspacePath,
                    CurrentRevisionNumber = 1,
                    CreatedUtc = utcNow,
                    UpdatedUtc = utcNow
                };
                db.DiagramArtifacts.Add(diag);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                diagramArtifactId = diag.Id;
            }
        }

        // Delegate to existing IDocumentFigureService for template-aware numbering, List of Figures & DOCX embedding!
        var anchor = await figureService.InsertDiagramIntoSectionAsync(new InsertFigureIntoReportRequest(
            WorkspaceId: workspaceId,
            SectionId: sectionId,
            DiagramArtifactId: diagramArtifactId,
            CaptionOverride: caption,
            AcademicExplanation: academicExplanation,
            SourceAttribution: attribution), ct).ConfigureAwait(false);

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
        var (ok, mime, ext, wPx, hPx, err) = InspectImageHeader(bytes, fileName);
        if (!ok) return Invalid(err ?? "Unsupported or corrupted image file.");

        if (wPx > MaxImageDimensionPx || hPx > MaxImageDimensionPx)
        {
            return Invalid($"Image dimensions ({wPx}×{hPx}px) exceed the {MaxImageDimensionPx}px safety limit.");
        }

        var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        await workspaceStorage.EnsureWorkspaceDirectoriesAsync(researcherId, workspaceId, ct).ConfigureAwait(false);
        var wsRoot = workspaceStorage.GetWorkspaceRootPath(researcherId, workspaceId);
        var visualsDir = Path.Combine(wsRoot, "Evidence", "Visuals");
        Directory.CreateDirectory(visualsDir);

        var safeStem = SanitizeFileName(Path.GetFileNameWithoutExtension(fileName));
        var storedName = $"{sha256[..12]}_{safeStem}{ext}";
        var relPath = Path.Combine("Evidence", "Visuals", storedName);
        var fullPath = Path.Combine(wsRoot, relPath);

        if (!File.Exists(fullPath))
        {
            await File.WriteAllBytesAsync(fullPath, bytes, ct).ConfigureAwait(false);
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var existingEvidence = await db.ProjectEvidenceItems
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.WorkspaceId == workspaceId && e.ContentHash == sha256, ct)
            .ConfigureAwait(false);

        var warnings = new List<string>();
        var piiWarning = classification is VisualEvidenceClassification.ApplicationScreenshot or VisualEvidenceClassification.TestingEvidence;
        if (piiWarning)
        {
            warnings.Add("Privacy check: Application screenshots may contain student names, index numbers, attendance records, or credentials. Redact sensitive information before transmitting to an external AI provider.");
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
            Title: Path.GetFileNameWithoutExtension(fileName),
            FigureCaption: Path.GetFileNameWithoutExtension(fileName),
            SourceAttribution: DefaultAttributionForStatus(status),
            LinkedEvidenceId: existingEvidence?.Id,
            ContainsPotentialPiiWarning: piiWarning);

        return new VisualAttachmentValidationResult(
            true, dto, existingEvidence is not null, existingEvidence?.Id, warnings);
    }

    private static (bool Ok, string Mime, string Ext, int W, int H, string? Error) InspectImageHeader(byte[] bytes, string fileName)
    {
        if (bytes.Length < 8) return (false, "", "", 0, 0, "File is too small to be a valid image.");

        // PNG: 89 50 4E 47 0D 0A 1A 0A
        if (bytes.Length >= 24 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
        {
            var w = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
            var h = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
            return (true, "image/png", ".png", w, h, null);
        }
        // JPEG: FF D8 FF
        if (bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return (true, "image/jpeg", ".jpg", 0, 0, null);
        }
        // WebP: RIFF....WEBP
        if (bytes.Length >= 12 && bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F'
            && bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P')
        {
            return (true, "image/webp", ".webp", 0, 0, null);
        }
        // BMP: BM
        if (bytes.Length >= 26 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
        {
            var w = BitConverter.ToInt32(bytes, 18);
            var h = Math.Abs(BitConverter.ToInt32(bytes, 22));
            return (true, "image/bmp", ".bmp", w, h, null);
        }
        // TIFF: II*\0 or MM\0*
        if ((bytes[0] == 0x49 && bytes[1] == 0x49 && bytes[2] == 0x2A && bytes[3] == 0x00)
            || (bytes[0] == 0x4D && bytes[1] == 0x4D && bytes[2] == 0x00 && bytes[3] == 0x2A))
        {
            return (true, "image/tiff", ".tiff", 0, 0, null);
        }
        // Safe SVG check
        var ext = Path.GetExtension(fileName);
        if (ext.Equals(".svg", StringComparison.OrdinalIgnoreCase))
        {
            var head = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 16_384));
            if (!head.Contains("<svg", StringComparison.OrdinalIgnoreCase))
                return (false, "", "", 0, 0, "The .svg file does not contain a valid <svg> root element.");
            if (UnsafeSvgRegex().IsMatch(head))
                return (false, "", "", 0, 0, "SVG rejected for security: active scripts or event handlers detected.");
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
        _ => DiagramType.SystemArchitecture
    };

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string((name ?? "image").Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrEmpty(clean) ? "image" : clean[..Math.Min(48, clean.Length)];
    }

    private static VisualAttachmentValidationResult Invalid(string message) =>
        new(false, null, false, null, [], message);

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
