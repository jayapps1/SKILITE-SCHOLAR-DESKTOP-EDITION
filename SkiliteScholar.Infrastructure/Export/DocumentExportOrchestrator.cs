using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Export;

/// <summary>
/// Orchestrates document compilation, pre-export validation, warning confirmation, DOCX/PDF export,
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
            var bytesWritten = request.Format == ExportFormat.Pdf
                ? await pdfExporter.ExportAsync(snapshot, finalPath, ct).ConfigureAwait(false)
                : await docxExporter.ExportAsync(snapshot, finalPath, ct).ConfigureAwait(false);

            record.FileSizeBytes = bytesWritten;
            record.Status = ExportJobStatus.Succeeded;
            await PersistHistoryAsync(record, CancellationToken.None).ConfigureAwait(false);

            logger.LogInformation("Exported {Format} ({Scope}, {Pages} pages, {Bytes} bytes) to {FileName}.",
                request.Format, snapshot.ScopeDescription, snapshot.Pages.Count, bytesWritten, record.FileName);

            return new DocumentExportResultDto(true, Map(record), snapshot.Validation);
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

        return rows.OrderByDescending(r => r.CreatedUtc).Select(Map).ToList();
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

    private static DocumentExportHistoryDto Map(DocumentExportHistoryRecord r) =>
        new(r.Id, r.WorkspaceId, r.ResearchDocumentId, r.DocumentRevision, r.CompilationSnapshotId,
            r.Format, r.Scope, r.ScopeDescription, r.CitationStyle, r.CitationPolicy,
            r.FilePath, r.FileName, r.FileSizeBytes, r.PageCount, r.Status, r.WarningCount, r.ErrorMessage, r.CreatedUtc);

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
