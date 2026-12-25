using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Export;

/// <summary>
/// Orchestrates document compilation, pre-export validation, warning confirmation, DOCX/PDF export,
/// Editable Research Document round-trip metadata embedding, immutable Export Snapshot persistence,
/// non-destructive output naming, and persistent workspace-scoped export history.
/// Accessible offline to Guest and Registered users with zero AI credit consumption.
/// </summary>
public sealed class DocumentExportOrchestrator(
    IDbContextFactory<ScholarDbContext> dbFactory,
    ICurrentUserContext currentUser,
    IAcademicDocumentCompiler compiler,
    IDocxDocumentExporter docxExporter,
    IPdfDocumentExporter pdfExporter,
    TimeProvider timeProvider,
    ILogger<DocumentExportOrchestrator> logger) : IDocumentExportOrchestrator
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    public Task<CompiledDocumentSnapshot> CompileAndValidateAsync(
        ExportCompilationRequest request,
        CancellationToken ct = default) =>
        compiler.CompileAsync(request, ct);

    public async Task<DocumentExportResultDto> ExportAsync(
        DocumentExportRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeWorkspaceAsync(request.WorkspaceId, ct).ConfigureAwait(false);

        var snapshot = await compiler.CompileAsync(request.CompilationRequest, ct).ConfigureAwait(false);

        if (snapshot.Validation.HasBlockingErrors)
        {
            return new DocumentExportResultDto(
                false, null, snapshot.Validation,
                $"Export blocked by {snapshot.Validation.BlockingErrorCount} technical error(s). Resolve blocking errors first.");
        }

        if (snapshot.Validation.WarningCount > 0 && !request.ConfirmProceedWithWarnings)
        {
            return new DocumentExportResultDto(
                false, null, snapshot.Validation,
                $"Document has {snapshot.Validation.WarningCount} academic warning(s). Confirm to export draft with warnings.");
        }

        // Never silently overwrite an existing export file
        var finalPath = EnsureNonOverwritingPath(request.OutputFilePath);
        var now = timeProvider.GetUtcNow();
        var record = new DocumentExportHistoryRecord
        {
            Id = Guid.NewGuid(),
            WorkspaceId = request.WorkspaceId,
            ResearchDocumentId = snapshot.ResearchDocumentId,
            DocumentRevision = snapshot.DocumentRevision,
            CompilationSnapshotId = snapshot.SnapshotId,
            Format = request.Format,
            ExportMode = request.Format == ExportFormat.Docx ? request.ExportMode : DocxExportMode.AcademicSubmission,
            Scope = request.CompilationRequest.Scope,
            ScopeDescription = snapshot.ScopeDescription,
            CitationStyle = snapshot.EffectiveCitationStyle,
            CitationPolicy = snapshot.CitationPolicy,
            FilePath = finalPath,
            FileName = Path.GetFileName(finalPath),
            PageCount = snapshot.Pages.Count,
            WarningCount = snapshot.Validation.WarningCount,
            CreatedUtc = now
        };

        try
        {
            DocxRoundTripManifest? roundTripManifest = null;
            Guid? activeTemplateId = null;
            int activeTemplateRevision = 0;

            if (request.Format == ExportFormat.Docx && request.ExportMode == DocxExportMode.EditableResearchDocument)
            {
                (roundTripManifest, activeTemplateId, activeTemplateRevision) = await BuildRoundTripManifestAsync(
                    request.WorkspaceId, snapshot, now, ct).ConfigureAwait(false);
            }

            var bytesWritten = request.Format == ExportFormat.Pdf
                ? await pdfExporter.ExportAsync(snapshot, finalPath, ct).ConfigureAwait(false)
                : await docxExporter.ExportAsync(snapshot, finalPath, request.ExportMode, roundTripManifest, ct).ConfigureAwait(false);

            record.FileSizeBytes = bytesWritten;
            record.Status = ExportJobStatus.Succeeded;

            Guid? savedSnapshotId = null;
            if (roundTripManifest is not null)
            {
                var fileSha256 = await ComputeFileSha256Async(finalPath, CancellationToken.None).ConfigureAwait(false);
                var baselineSections = snapshot.Sections.Select((s, idx) =>
                {
                    var paras = s.Blocks
                        .Where(b => b.BlockType is not ("image" or "table") && b.Runs is { Count: > 0 })
                        .Select(b => string.Concat(b.Runs!.Select(r => r.Text)).Trim())
                        .Where(t => !string.IsNullOrWhiteSpace(t))
                        .ToList();
                    if (paras.Count == 0 && !string.IsNullOrWhiteSpace(s.PlainText))
                    {
                        paras = s.PlainText.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                    }
                    return new ExportBaselineSectionRecord(
                        s.SectionId, s.ParentSectionId, s.DisplayNumber, s.Title, s.FullHeading,
                        s.NestingLevel, idx, s.PlainText, paras, s.Blocks);
                }).ToList();

                var exportSnap = new DocumentExportSnapshot
                {
                    Id = roundTripManifest.ExportSnapshotId,
                    WorkspaceId = request.WorkspaceId,
                    ResearchDocumentId = snapshot.ResearchDocumentId,
                    DocumentRevision = snapshot.DocumentRevision,
                    ActiveTemplateId = activeTemplateId,
                    ActiveTemplateRevision = activeTemplateRevision,
                    ExportMode = DocxExportMode.EditableResearchDocument,
                    ExportScope = request.CompilationRequest.Scope,
                    CitationStyle = snapshot.EffectiveCitationStyle,
                    SchemaVersion = roundTripManifest.SchemaVersion,
                    ExportedFileName = record.FileName,
                    ExportedFileSha256 = fileSha256,
                    SectionsSnapshotJson = JsonSerializer.Serialize(roundTripManifest.Sections, JsonOpts),
                    CitationsSnapshotJson = JsonSerializer.Serialize(roundTripManifest.Citations, JsonOpts),
                    FiguresSnapshotJson = JsonSerializer.Serialize(roundTripManifest.Figures, JsonOpts),
                    TablesSnapshotJson = JsonSerializer.Serialize(roundTripManifest.Tables, JsonOpts),
                    BaselineFullContentJson = JsonSerializer.Serialize(baselineSections, JsonOpts),
                    CreatedUtc = now
                };
                await PersistExportSnapshotAsync(exportSnap, CancellationToken.None).ConfigureAwait(false);
                savedSnapshotId = exportSnap.Id;
            }

            await PersistHistoryAsync(record, CancellationToken.None).ConfigureAwait(false);

            logger.LogInformation("Exported {Format} ({Mode}, {Scope}, {Pages} pages, {Bytes} bytes) to {FileName}.",
                request.Format, record.ExportMode, snapshot.ScopeDescription, snapshot.Pages.Count, bytesWritten, record.FileName);

            return new DocumentExportResultDto(true, Map(record, savedSnapshotId), snapshot.Validation);
        }
        catch (OperationCanceledException)
        {
            record.Status = ExportJobStatus.Cancelled;
            record.ErrorMessage = "Export was cancelled by the researcher.";
            await PersistHistoryAsync(record, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            record.Status = ExportJobStatus.Failed;
            record.ErrorMessage = ex.Message;
            await PersistHistoryAsync(record, CancellationToken.None).ConfigureAwait(false);
            logger.LogWarning(ex, "Document export failed for workspace {WorkspaceId}.", request.WorkspaceId);
            return new DocumentExportResultDto(false, Map(record), snapshot.Validation, ex.Message);
        }
    }

    public async Task<IReadOnlyList<DocumentExportHistoryDto>> GetExportHistoryAsync(
        Guid workspaceId,
        CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var rows = await db.DocumentExportHistoryRecords
            .AsNoTracking()
            .Where(h => h.WorkspaceId == workspaceId)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return rows.OrderByDescending(r => r.CreatedUtc).Select(r => Map(r)).ToList();
    }

    public async Task RemoveHistoryEntryAsync(
        Guid workspaceId,
        Guid historyRecordId,
        bool deleteFileOnDisk = false,
        CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var rec = await db.DocumentExportHistoryRecords
            .FirstOrDefaultAsync(h => h.WorkspaceId == workspaceId && h.Id == historyRecordId, ct)
            .ConfigureAwait(false);
        if (rec is null) return;

        if (deleteFileOnDisk && !string.IsNullOrWhiteSpace(rec.FilePath) && File.Exists(rec.FilePath))
        {
            File.Delete(rec.FilePath);
        }

        db.DocumentExportHistoryRecords.Remove(rec);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private async Task PersistHistoryAsync(DocumentExportHistoryRecord record, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        db.DocumentExportHistoryRecords.Add(record);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private static string EnsureNonOverwritingPath(string requestedPath)
    {
        if (!File.Exists(requestedPath)) return requestedPath;
        var dir = Path.GetDirectoryName(requestedPath) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(requestedPath);
        var ext = Path.GetExtension(requestedPath);
        var counter = 2;
        string candidate;
        do
        {
            candidate = Path.Combine(dir, $"{stem}_v{counter++}{ext}");
        } while (File.Exists(candidate));
        return candidate;
    }

    private async Task PersistExportSnapshotAsync(DocumentExportSnapshot exportSnapshot, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        db.DocumentExportSnapshots.Add(exportSnapshot);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private async Task<(DocxRoundTripManifest Manifest, Guid? TemplateId, int TemplateRevision)> BuildRoundTripManifestAsync(
        Guid workspaceId,
        CompiledDocumentSnapshot snapshot,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var doc = await db.ResearchDocuments.AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == snapshot.ResearchDocumentId && d.WorkspaceId == workspaceId, ct)
            .ConfigureAwait(false);

        var scopedSectionIds = snapshot.Sections.Select(s => s.SectionId).ToHashSet();
        var anchors = await db.DocumentCitationAnchors.AsNoTracking()
            .Where(a => a.WorkspaceId == workspaceId && a.ResearchDocumentId == snapshot.ResearchDocumentId)
            .OrderBy(a => a.PositionOrder)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var bibByRef = snapshot.Bibliography.ToDictionary(b => b.ReferenceId, b => b.CitationKey);

        var manifestSections = snapshot.Sections.Select(s =>
        {
            var paraHashes = s.Blocks
                .Where(b => b.BlockType is not ("image" or "table") && b.Runs is { Count: > 0 })
                .Select(b => ComputeTextSha256(string.Concat(b.Runs!.Select(r => r.Text)).Trim()))
                .ToList();

            return new DocxManifestSectionEntry(
                s.SectionId,
                s.ParentSectionId,
                AcademicDocxExporter.BuildBookmarkName("sk_sec", s.SectionId),
                s.DisplayNumber,
                s.Title,
                s.FullHeading,
                s.NestingLevel,
                s.WordCount,
                ComputeTextSha256(s.PlainText),
                paraHashes);
        }).ToList();

        var manifestCitations = anchors
            .Where(a => scopedSectionIds.Contains(a.ResearchDocumentSectionId))
            .Select(a =>
            {
                var label = a.ReferenceId.HasValue && bibByRef.TryGetValue(a.ReferenceId.Value, out var key)
                    ? key
                    : a.CitationGroupKey;
                return new DocxManifestCitationEntry(
                    a.Id,
                    a.ResearchDocumentSectionId,
                    a.ReferenceId,
                    a.CitationGroupKey,
                    a.Locator,
                    a.IsNarrative,
                    label);
            }).ToList();

        var manifestFigures = snapshot.Figures
            .Select(f => new DocxManifestFigureEntry(
                f.FigureAnchorId,
                f.SectionId,
                f.FormattedLabel,
                f.Caption,
                f.PngBytes is { Length: > 0 } ? Convert.ToHexStringLower(SHA256.HashData(f.PngBytes)) : null))
            .ToList();

        var manifestTables = snapshot.Tables
            .Select(t =>
            {
                var canonical = string.Join("\n", new[] { string.Join("|", t.Headers) }.Concat(t.Rows.Select(r => string.Join("|", r))));
                var isStat = t.Caption.Contains("statist", StringComparison.OrdinalIgnoreCase)
                    || t.Caption.Contains("descriptive", StringComparison.OrdinalIgnoreCase)
                    || t.Caption.Contains("frequency", StringComparison.OrdinalIgnoreCase)
                    || t.Caption.Contains("correlation", StringComparison.OrdinalIgnoreCase)
                    || t.Caption.Contains("chi-square", StringComparison.OrdinalIgnoreCase)
                    || t.Caption.Contains("t-test", StringComparison.OrdinalIgnoreCase)
                    || t.Caption.Contains("anova", StringComparison.OrdinalIgnoreCase)
                    || t.Caption.Contains("reliability", StringComparison.OrdinalIgnoreCase)
                    || t.SourceAttribution.Contains("Skilite", StringComparison.OrdinalIgnoreCase)
                    || t.SourceAttribution.Contains("Dataset", StringComparison.OrdinalIgnoreCase)
                    || t.Headers.Any(h => h.Equals("Mean", StringComparison.OrdinalIgnoreCase)
                        || h.Equals("SD", StringComparison.OrdinalIgnoreCase)
                        || h.Equals("p-value", StringComparison.OrdinalIgnoreCase)
                        || h.Equals("Frequency", StringComparison.OrdinalIgnoreCase)
                        || h.Equals("Percent", StringComparison.OrdinalIgnoreCase));

                return new DocxManifestTableEntry(
                    t.TableAnchorId,
                    t.SectionId,
                    t.FormattedLabel,
                    t.Caption,
                    isStat,
                    ComputeTextSha256(canonical),
                    t.Headers,
                    t.Rows);
            }).ToList();

        var manifest = new DocxRoundTripManifest(
            SchemaVersion: "1.0",
            ExportSnapshotId: Guid.NewGuid(),
            WorkspaceId: workspaceId,
            ResearchDocumentId: snapshot.ResearchDocumentId,
            DocumentRevision: snapshot.DocumentRevision,
            ActiveTemplateId: doc?.ActiveTemplateId,
            ActiveTemplateRevision: doc?.ActiveTemplateRevision ?? 0,
            CitationStyle: snapshot.EffectiveCitationStyle,
            ExportScope: snapshot.Request.Scope,
            ExportedUtc: now,
            Sections: manifestSections,
            Citations: manifestCitations,
            Figures: manifestFigures,
            Tables: manifestTables);

        return (manifest, doc?.ActiveTemplateId, doc?.ActiveTemplateRevision ?? 0);
    }

    private static string ComputeTextSha256(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text ?? string.Empty)));

    private static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken ct)
    {
        await using var fs = File.OpenRead(filePath);
        var hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }

    private static DocumentExportHistoryDto Map(DocumentExportHistoryRecord r, Guid? snapshotId = null) =>
        new(r.Id, r.WorkspaceId, r.ResearchDocumentId, r.DocumentRevision, r.CompilationSnapshotId,
            r.Format, r.Scope, r.ScopeDescription, r.CitationStyle, r.CitationPolicy,
            r.FilePath, r.FileName, r.FileSizeBytes, r.PageCount, r.Status, r.WarningCount, r.ErrorMessage, r.CreatedUtc,
            r.ExportMode, snapshotId);

    private async Task AuthorizeWorkspaceAsync(Guid workspaceId, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || currentUser.ResearcherId is null || currentUser.IsLocked)
            throw new UnauthorizedAccessException("An active unlocked session is required.");
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ws = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == workspaceId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Workspace was not found.");
        if (ws.OwnerResearcherId != currentUser.ResearcherId.Value)
            throw new UnauthorizedAccessException("You do not have permission to access this workspace.");
    }
}
