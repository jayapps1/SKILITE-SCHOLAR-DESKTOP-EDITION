using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Export;

public sealed partial class Phase7B5EPreviewExportProductionTests
{
    [Fact]
    public async Task Batch5_TemplateReplacement_IsReviewedAtomic_PreservesMappedIds_AndSyncRespectsRemoval()
    {
        using var scope = new IsolatedStorageScope();
        var harness = await DsamsExportHarness.CreateAsync(scope);
        var target = await harness.TemplateService.CreateFromBuiltInAsync(harness.WorkspaceId);
        var preview = await harness.DocumentService.PreviewTemplateReplacementAsync(harness.WorkspaceId, target.Id);
        var request = new ReplaceDocumentTemplateRequest(harness.WorkspaceId, target.Id, preview.TargetTemplateRevision,
            preview.DocumentRevision, false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.DocumentService.ReplaceTemplateAsync(request));
        await Assert.ThrowsAsync<DocumentConcurrencyException>(() => harness.DocumentService.ReplaceTemplateAsync(
            request with { ConfirmReplacement = true, ExpectedTemplateRevision = -1 }));
        Assert.Null(await harness.TemplateService.GetActiveForWorkspaceAsync(harness.WorkspaceId));
        var replaced = await harness.DocumentService.ReplaceTemplateAsync(request with { ConfirmReplacement = true });
        Assert.Equal(replaced.Sections.Count, replaced.Sections.Select(s => s.Id).Distinct().Count());
        Assert.Equal(target.Id, replaced.ActiveTemplateId);
        Assert.Equal(target.Id, (await harness.TemplateService.GetActiveForWorkspaceAsync(harness.WorkspaceId))!.Id);
        foreach (var row in preview.Rows.Where(r => r.ExistingSectionId.HasValue && r.TargetTemplateSectionId.HasValue))
            Assert.Equal(row.TargetTemplateSectionId, replaced.Sections.Single(s => s.Id == row.ExistingSectionId).TemplateSectionId);
        foreach (var row in preview.Rows.Where(r => r.Change == "Archive unmatched"))
            Assert.True(replaced.Sections.Single(s => s.Id == row.ExistingSectionId).IsArchivedByTemplateSync);
        var removable = replaced.Sections.First(s => s.TemplateSectionId.HasValue && s.ParentSectionId.HasValue && !s.IsArchivedByTemplateSync);
        var renamed = await harness.DocumentService.EditOutlineAsync(new(harness.WorkspaceId, DocumentOutlineAction.Rename,
            removable.Id, "Researcher approved custom heading", null, 0, replaced.ConcurrencyVersion));
        var moved = await harness.DocumentService.EditOutlineAsync(new(harness.WorkspaceId, DocumentOutlineAction.Move,
            removable.Id, null, null, 0, renamed.ConcurrencyVersion));
        var afterSync = await harness.DocumentService.SyncWithActiveTemplateAsync(harness.WorkspaceId, true);
        Assert.Equal("Researcher approved custom heading", afterSync.Sections.Single(s => s.Id == removable.Id).Title);
        Assert.Null(afterSync.Sections.Single(s => s.Id == removable.Id).ParentSectionId);
        var removed = await harness.DocumentService.EditOutlineAsync(new(harness.WorkspaceId, DocumentOutlineAction.Remove,
            removable.Id, null, null, 0, afterSync.ConcurrencyVersion, true));
        await harness.DocumentService.SyncWithActiveTemplateAsync(harness.WorkspaceId, true);
        var synchronized = await harness.DocumentService.GetOrInitializeForWorkspaceAsync(harness.WorkspaceId);
        Assert.True(synchronized.Sections.Single(s => s.Id == removable.Id).IsArchivedByTemplateSync);
        Assert.Equal(removed.Sections.Single(s => s.Id == removable.Id).WordCount,
            synchronized.Sections.Single(s => s.Id == removable.Id).WordCount);
        var reset = await harness.DocumentService.PreviewTemplateReplacementAsync(harness.WorkspaceId, target.Id, true);
        Assert.Contains(reset.Rows, r => r.ExistingSectionId == removable.Id && r.Change == "Reset / restore to template");
        var resetResult = await harness.DocumentService.ReplaceTemplateAsync(new(harness.WorkspaceId, target.Id,
            reset.TargetTemplateRevision, reset.DocumentRevision, true, ResetResearcherOutline: true));
        var resetSection = resetResult.Sections.Single(s => s.Id == removable.Id);
        Assert.False(resetSection.IsArchivedByTemplateSync);
        Assert.Equal(target.Sections.Single(s => s.Id == removable.TemplateSectionId).Title, resetSection.Title);
    }

    [Fact]
    public async Task Batch5_OutlineRemoval_RequiresReview_RetainsDescendants_AndVersionRestoresStructure()
    {
        using var scope = new IsolatedStorageScope();
        var harness = await DsamsExportHarness.CreateAsync(scope);
        var service = harness.DocumentService;
        var original = await service.GetOrInitializeForWorkspaceAsync(harness.WorkspaceId);
        var checkpoint = await harness.VersionService.CreateCheckpointAsync(new(harness.WorkspaceId, null,
            DocumentVersionScope.FullDocument, DocumentVersionReason.ManualCheckpoint, "Original outline"));
        var impact = await service.PreviewOutlineRemovalAsync(harness.WorkspaceId, harness.Sec14Id);
        Assert.Equal(3, impact.SectionTitles.Count);
        Assert.True(impact.WordCount > 0);
        var request = new EditDocumentOutlineRequest(harness.WorkspaceId, DocumentOutlineAction.Remove,
            harness.Sec14Id, null, null, 0, impact.DocumentRevision);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EditOutlineAsync(request));
        var removed = await service.EditOutlineAsync(request with { ConfirmRemoval = true });
        var expectedIds = new[] { harness.Sec14Id, harness.Sec141Id, harness.Sec142Id };
        Assert.All(removed.Sections.Where(s => expectedIds.Contains(s.Id)), s => Assert.True(s.IsArchivedByTemplateSync));
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var retained = await db.ResearchDocumentSections.Where(s => expectedIds.Contains(s.Id)).ToListAsync();
            Assert.Equal(3, retained.Count);
            Assert.Single(retained.Select(s => s.OutlineRemovalId).Distinct());
            Assert.All(retained, s => Assert.NotNull(s.OutlineRemovalId));
            Assert.True(await db.ResearchDocumentVersions.AnyAsync(v => v.IsProtected && v.Label == "Before outline change"));
        }
        await Assert.ThrowsAsync<DocumentConcurrencyException>(() => service.EditOutlineAsync(request with { ConfirmRemoval = true }));
        var restored = await service.EditOutlineAsync(new(harness.WorkspaceId, DocumentOutlineAction.Restore,
            harness.Sec14Id, null, null, 0, removed.ConcurrencyVersion));
        Assert.All(restored.Sections.Where(s => expectedIds.Contains(s.Id)), s => Assert.False(s.IsArchivedByTemplateSync));
        var renamed = await service.EditOutlineAsync(new(harness.WorkspaceId, DocumentOutlineAction.Rename,
            harness.Sec14Id, "Renamed approved objectives", null, 0, restored.ConcurrencyVersion));
        var extra = await service.EditOutlineAsync(new(harness.WorkspaceId, DocumentOutlineAction.Add,
            null, "New researcher section", null, 0, renamed.ConcurrencyVersion));
        var extraId = extra.Sections.Single(s => s.Title == "New researcher section").Id;
        var result = await harness.VersionService.RestoreDocumentVersionAsync(harness.WorkspaceId, checkpoint.Id);
        Assert.True(result.Succeeded);
        var recovered = await service.GetOrInitializeForWorkspaceAsync(harness.WorkspaceId);
        foreach (var section in original.Sections)
        {
            var current = recovered.Sections.Single(s => s.Id == section.Id);
            Assert.Equal(section.Title, current.Title);
            Assert.Equal(section.ParentSectionId, current.ParentSectionId);
            Assert.Equal(section.DisplayOrder, current.DisplayOrder);
            Assert.Equal(section.DisplayNumber, current.DisplayNumber);
            Assert.Equal(section.IsArchivedByTemplateSync, current.IsArchivedByTemplateSync);
        }
        Assert.True(recovered.Sections.Single(s => s.Id == extraId).IsArchivedByTemplateSync);
    }

    [Fact]
    public async Task Batch5_OutlineMove_RejectsDescendantCycles_WithoutChangingContent()
    {
        using var scope = new IsolatedStorageScope();
        var harness = await DsamsExportHarness.CreateAsync(scope);
        var original = await harness.DocumentService.GetOrInitializeForWorkspaceAsync(harness.WorkspaceId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => harness.DocumentService.EditOutlineAsync(new(
            harness.WorkspaceId, DocumentOutlineAction.Move, harness.Sec14Id, null, harness.Sec141Id, 0, original.ConcurrencyVersion)));
        var current = await harness.DocumentService.GetOrInitializeForWorkspaceAsync(harness.WorkspaceId);
        Assert.Equal(original.ConcurrencyVersion, current.ConcurrencyVersion);
        Assert.Equal(original.Sections.Select(s => (s.Id, s.ParentSectionId, s.WordCount)), current.Sections.Select(s => (s.Id, s.ParentSectionId, s.WordCount)));
    }
}
