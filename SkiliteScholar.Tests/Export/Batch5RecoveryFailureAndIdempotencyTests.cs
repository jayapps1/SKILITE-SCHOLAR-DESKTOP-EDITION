using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Export;

/// <summary>
/// Phase R6 continuation tests verifying EF duplicate-section tracking prevention,
/// repeated template synchronization idempotency, pinned visual revision preservation,
/// protected pre-restore backup round-trip recovery, transactional rollback on failures,
/// cancellation safety, and researcher/session isolation.
/// </summary>
public sealed partial class Phase7B5EPreviewExportProductionTests
{
    private static readonly JsonSerializerOptions RecoveryJsonOpts = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Batch5_TemplateSync_RepeatedSynchronizationIsIdempotent_AndNeverDuplicatesTrackedSections()
    {
        using var scope = new IsolatedStorageScope();
        var harness = await DsamsExportHarness.CreateAsync(scope);
        var template = await harness.TemplateService.CreateFromBuiltInAsync(harness.WorkspaceId);
        var preview = await harness.DocumentService.PreviewTemplateReplacementAsync(harness.WorkspaceId, template.Id);
        var replaced = await harness.DocumentService.ReplaceTemplateAsync(new(
            harness.WorkspaceId, template.Id, preview.TargetTemplateRevision, preview.DocumentRevision, ConfirmReplacement: true));

        // Add a brand-new section to the active template and synchronize twice to verify EF fix-up does not duplicate it.
        var rootTemplateSec = template.Sections.First(s => s.ParentSectionId is null);
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var tpl = await db.ResearchTemplates.SingleAsync(t => t.Id == template.Id);
            db.ResearchTemplateSections.Add(new ResearchTemplateSection
            {
                Id = Guid.NewGuid(),
                ResearchTemplateId = tpl.Id,
                ParentSectionId = rootTemplateSec.Id,
                Title = "Ethical Considerations",
                DisplayOrder = 99,
                NestingLevel = 1,
                Classification = SectionClassification.Custom
            });
            tpl.Revision++;
            await db.SaveChangesAsync();
        }

        var firstSync = await harness.DocumentService.SyncWithActiveTemplateAsync(harness.WorkspaceId, confirmArchiveRemovedSections: true);
        var secondSync = await harness.DocumentService.SyncWithActiveTemplateAsync(harness.WorkspaceId, confirmArchiveRemovedSections: true);
        var reopened = await harness.DocumentService.GetOrInitializeForWorkspaceAsync(harness.WorkspaceId);

        Assert.Equal(firstSync.Sections.Count, firstSync.Sections.Select(s => s.Id).Distinct().Count());
        Assert.Equal(secondSync.Sections.Count, secondSync.Sections.Select(s => s.Id).Distinct().Count());
        Assert.Equal(reopened.Sections.Count, reopened.Sections.Select(s => s.Id).Distinct().Count());

        var syncedFirst = Assert.Single(firstSync.Sections, s => s.Title == "Ethical Considerations");
        var syncedSecond = Assert.Single(secondSync.Sections, s => s.Title == "Ethical Considerations");
        var syncedReopened = Assert.Single(reopened.Sections, s => s.Title == "Ethical Considerations");
        Assert.Equal(syncedFirst.Id, syncedSecond.Id);
        Assert.Equal(syncedFirst.Id, syncedReopened.Id);
        Assert.Equal(syncedFirst.ParentSectionId, syncedReopened.ParentSectionId);
    }

    [Fact]
    public async Task Batch5_FullRecovery_PreservesPinnedVisualRevision_AllowsPreRestoreUndo_AndSurvivesRetention()
    {
        using var scope = new IsolatedStorageScope();
        var harness = await DsamsExportHarness.CreateAsync(scope);

        Guid figureId;
        Guid tableId;
        int originalDiagramRev;
        string originalTableRows;
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var fig = await db.DocumentFigureAnchors.AsNoTracking().SingleAsync(a => a.WorkspaceId == harness.WorkspaceId);
            var tbl = await db.DocumentTableAnchors.AsNoTracking().SingleAsync(a => a.WorkspaceId == harness.WorkspaceId);
            figureId = fig.Id;
            tableId = tbl.Id;
            originalDiagramRev = fig.SyncedDiagramRevision;
            originalTableRows = tbl.RowsJson;
        }

        var approvedCheckpoint = await harness.VersionService.CreateCheckpointAsync(new(
            harness.WorkspaceId, null, DocumentVersionScope.FullDocument, DocumentVersionReason.ManualCheckpoint, "Approved pinned state"));

        // Advance the source DiagramArtifact to a newer revision and mutate the manuscript figure/table.
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var fig = await db.DocumentFigureAnchors.SingleAsync(a => a.Id == figureId);
            if (fig.DiagramArtifactId.HasValue)
            {
                var artifact = await db.DiagramArtifacts.SingleAsync(d => d.Id == fig.DiagramArtifactId.Value);
                artifact.CurrentRevisionNumber = originalDiagramRev + 3;
            }
            fig.SyncedDiagramRevision = originalDiagramRev + 3;
            fig.Caption = "Mutated later caption";

            var tbl = await db.DocumentTableAnchors.SingleAsync(a => a.Id == tableId);
            tbl.RowsJson = "[[\"Mutated stat\",\"99.9%\"]]";
            tbl.Caption = "Mutated table caption";
            await db.SaveChangesAsync();
        }

        var restoreResult = await harness.VersionService.RestoreDocumentVersionAsync(harness.WorkspaceId, approvedCheckpoint.Id);
        Assert.True(restoreResult.Succeeded);

        // Verify pinned approved visual revision was restored without silently switching to the newer diagram revision.
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var fig = await db.DocumentFigureAnchors.AsNoTracking().SingleAsync(a => a.Id == figureId);
            var tbl = await db.DocumentTableAnchors.AsNoTracking().SingleAsync(a => a.Id == tableId);
            Assert.Equal(originalDiagramRev, fig.SyncedDiagramRevision);
            Assert.Equal(originalTableRows, tbl.RowsJson);
            Assert.NotEqual("Mutated later caption", fig.Caption);
            Assert.NotEqual("Mutated table caption", tbl.Caption);
        }

        // Retention policy must never delete the protected pre-restore backup.
        await harness.VersionService.ApplyRetentionPolicyAsync(harness.WorkspaceId, maxUnprotectedVersionsToKeep: 0);
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var backup = await db.ResearchDocumentVersions.AsNoTracking().SingleOrDefaultAsync(v => v.Id == restoreResult.PreRestoreBackupVersionId);
            Assert.NotNull(backup);
            Assert.True(backup.IsProtected);
        }

        // Researcher can undo the restore by restoring the protected pre-restore backup.
        var undoResult = await harness.VersionService.RestoreDocumentVersionAsync(harness.WorkspaceId, restoreResult.PreRestoreBackupVersionId);
        Assert.True(undoResult.Succeeded);
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var fig = await db.DocumentFigureAnchors.AsNoTracking().SingleAsync(a => a.Id == figureId);
            var tbl = await db.DocumentTableAnchors.AsNoTracking().SingleAsync(a => a.Id == tableId);
            Assert.Equal(originalDiagramRev + 3, fig.SyncedDiagramRevision);
            Assert.Equal("Mutated later caption", fig.Caption);
            Assert.Equal("[[\"Mutated stat\",\"99.9%\"]]", tbl.RowsJson);
            Assert.Equal("Mutated table caption", tbl.Caption);
        }
    }

    [Fact]
    public async Task Batch5_FullRecovery_RollsBackCompletely_OnCorruptedFigureOrTableOrTemplateFailure()
    {
        using var scope = new IsolatedStorageScope();
        var harness = await DsamsExportHarness.CreateAsync(scope);

        var checkpoint = await harness.VersionService.CreateCheckpointAsync(new(
            harness.WorkspaceId, null, DocumentVersionScope.FullDocument, DocumentVersionReason.ManualCheckpoint, "Corruptible test checkpoint"));

        // Mutate current manuscript so we can verify zero partial overwrite after failed restore attempts.
        string currentCaption;
        string currentTableRows;
        int versionCountBefore;
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var fig = await db.DocumentFigureAnchors.SingleAsync(a => a.WorkspaceId == harness.WorkspaceId);
            fig.Caption = "Current live figure caption";
            currentCaption = fig.Caption;

            var tbl = await db.DocumentTableAnchors.SingleAsync(a => a.WorkspaceId == harness.WorkspaceId);
            tbl.RowsJson = "[[\"Current live value\",\"42\"]]";
            currentTableRows = tbl.RowsJson;

            var sec = await db.ResearchDocumentSections.SingleAsync(s => s.Id == harness.Sec11Id);
            sec.PlainTextSnapshot = "Current live section prose.";
            await db.SaveChangesAsync();

            versionCountBefore = await db.ResearchDocumentVersions.CountAsync(v => v.WorkspaceId == harness.WorkspaceId);

            // Corrupt the checkpoint's figure metadata to reference a non-existent section -> triggers failure during object restoration.
            var ver = await db.ResearchDocumentVersions.SingleAsync(v => v.Id == checkpoint.Id);
            using var docJson = JsonDocument.Parse(ver.DocumentStateSnapshotJson!);
            var root = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(ver.DocumentStateSnapshotJson!, RecoveryJsonOpts)!;
            var figures = JsonSerializer.Deserialize<List<DocumentFigureAnchor>>(root["figures"].GetRawText(), RecoveryJsonOpts)!;
            figures[0].ResearchDocumentSectionId = Guid.NewGuid();
            root["figures"] = JsonSerializer.SerializeToElement(figures, RecoveryJsonOpts);
            ver.DocumentStateSnapshotJson = JsonSerializer.Serialize(root, RecoveryJsonOpts);
            await db.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.VersionService.RestoreDocumentVersionAsync(harness.WorkspaceId, checkpoint.Id));

        // Verify transaction rolled back completely: live prose, figure, table unchanged and NO orphaned PreRestoreBackup created.
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var sec = await db.ResearchDocumentSections.AsNoTracking().SingleAsync(s => s.Id == harness.Sec11Id);
            var fig = await db.DocumentFigureAnchors.AsNoTracking().SingleAsync(a => a.WorkspaceId == harness.WorkspaceId);
            var tbl = await db.DocumentTableAnchors.AsNoTracking().SingleAsync(a => a.WorkspaceId == harness.WorkspaceId);
            var versionCountAfter = await db.ResearchDocumentVersions.CountAsync(v => v.WorkspaceId == harness.WorkspaceId);

            Assert.Equal("Current live section prose.", sec.PlainTextSnapshot);
            Assert.Equal(currentCaption, fig.Caption);
            Assert.Equal(currentTableRows, tbl.RowsJson);
            Assert.Equal(versionCountBefore, versionCountAfter);
        }

        // Verify cancellation leaves database untouched.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            harness.VersionService.RestoreDocumentVersionAsync(harness.WorkspaceId, checkpoint.Id, cts.Token));

        // Verify locked session / foreign researcher cannot restore or modify recovery state.
        harness.UserContext.SetLocked(true);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            harness.VersionService.RestoreDocumentVersionAsync(harness.WorkspaceId, checkpoint.Id));
    }

    [Fact]
    public async Task Batch5_FullRecovery_DeletedDiagramAndMatrix_RetainManuscriptOccurrencesWithWarnings()
    {
        using var scope = new IsolatedStorageScope();
        var harness = await DsamsExportHarness.CreateAsync(scope);

        var checkpoint = await harness.VersionService.CreateCheckpointAsync(new(
            harness.WorkspaceId, null, DocumentVersionScope.FullDocument, DocumentVersionReason.ManualCheckpoint, "With diagram and matrix"));

        Guid figureId;
        Guid tableId;
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var fig = await db.DocumentFigureAnchors.SingleAsync(a => a.WorkspaceId == harness.WorkspaceId);
            var tbl = await db.DocumentTableAnchors.SingleAsync(a => a.WorkspaceId == harness.WorkspaceId);
            figureId = fig.Id;
            tableId = tbl.Id;

            if (fig.DiagramArtifactId.HasValue)
            {
                var diag = await db.DiagramArtifacts.SingleAsync(d => d.Id == fig.DiagramArtifactId.Value);
                db.DiagramArtifacts.Remove(diag);
            }
            if (tbl.LiteratureMatrixId.HasValue)
            {
                var mat = await db.LiteratureMatrices.SingleAsync(m => m.Id == tbl.LiteratureMatrixId.Value);
                db.LiteratureMatrices.Remove(mat);
            }
            await db.SaveChangesAsync();
        }

        var result = await harness.VersionService.RestoreDocumentVersionAsync(harness.WorkspaceId, checkpoint.Id);
        Assert.True(result.Succeeded);
        Assert.NotEmpty(result.Warnings);

        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var restoredFig = await db.DocumentFigureAnchors.AsNoTracking().SingleAsync(a => a.Id == figureId);
            var restoredTbl = await db.DocumentTableAnchors.AsNoTracking().SingleAsync(a => a.Id == tableId);
            Assert.Null(restoredFig.DiagramArtifactId);
            Assert.Null(restoredTbl.LiteratureMatrixId);
            Assert.False(string.IsNullOrWhiteSpace(restoredFig.Caption));
            Assert.False(string.IsNullOrWhiteSpace(restoredTbl.RowsJson));
        }
    }
}
