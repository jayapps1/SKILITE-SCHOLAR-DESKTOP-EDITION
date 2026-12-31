using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Export;

public sealed partial class Phase7B5EPreviewExportProductionTests
{
    [Fact]
    public async Task Batch5_FullRecovery_RestoresDeletedFigure_TableRowsAndFormatting_WithProtectedAtomicBackup()
    {
        using var scope = new IsolatedStorageScope();
        var harness = await DsamsExportHarness.CreateAsync(scope);
        await using var db = scope.ContextFactory.CreateDbContext();
        var figure = await db.DocumentFigureAnchors.AsNoTracking().SingleAsync(a => a.WorkspaceId == harness.WorkspaceId);
        var table = await db.DocumentTableAnchors.AsNoTracking().SingleAsync(a => a.WorkspaceId == harness.WorkspaceId);
        var profile = await db.DocumentExportProfiles.AsNoTracking().SingleAsync(p => p.WorkspaceId == harness.WorkspaceId);
        var checkpoint = await harness.VersionService.CreateCheckpointAsync(new(harness.WorkspaceId, null,
            DocumentVersionScope.FullDocument, DocumentVersionReason.ManualCheckpoint, "Approved original objects"));
        var changedFigure = await db.DocumentFigureAnchors.SingleAsync(a => a.Id == figure.Id);
        db.DocumentFigureAnchors.Remove(changedFigure);
        var changedTable = await db.DocumentTableAnchors.SingleAsync(a => a.Id == table.Id);
        changedTable.RowsJson = "[[\"Unapproved replacement\"]]";
        changedTable.Caption = "Changed caption";
        var changedProfile = await db.DocumentExportProfiles.SingleAsync(p => p.Id == profile.Id);
        changedProfile.BodyFontSizePt = 18;
        changedProfile.MarginLeftInches = 2;
        await db.SaveChangesAsync();
        var restored = await harness.VersionService.RestoreDocumentVersionAsync(harness.WorkspaceId, checkpoint.Id);
        Assert.True(restored.Succeeded);
        db.ChangeTracker.Clear();
        var restoredFigure = await db.DocumentFigureAnchors.SingleAsync(a => a.Id == figure.Id);
        Assert.Equal(figure.Caption, restoredFigure.Caption);
        Assert.Equal(figure.SyncedDiagramRevision, restoredFigure.SyncedDiagramRevision);
        Assert.Equal(figure.ExplanationDiagramRevision, restoredFigure.ExplanationDiagramRevision);
        var restoredTable = await db.DocumentTableAnchors.SingleAsync(a => a.Id == table.Id);
        Assert.Equal(table.RowsJson, restoredTable.RowsJson);
        Assert.Equal(table.HeadersJson, restoredTable.HeadersJson);
        Assert.Equal(table.Caption, restoredTable.Caption);
        var restoredProfile = await db.DocumentExportProfiles.SingleAsync(p => p.Id == profile.Id);
        Assert.Equal(profile.BodyFontSizePt, restoredProfile.BodyFontSizePt);
        Assert.Equal(profile.MarginLeftInches, restoredProfile.MarginLeftInches);
        var backup = await db.ResearchDocumentVersions.SingleAsync(v => v.Id == restored.PreRestoreBackupVersionId);
        Assert.True(backup.IsProtected);
        Assert.Equal(DocumentVersionReason.PreRestoreBackup, backup.Reason);
        Assert.Contains("Unapproved replacement", backup.DocumentStateSnapshotJson);
    }
}
