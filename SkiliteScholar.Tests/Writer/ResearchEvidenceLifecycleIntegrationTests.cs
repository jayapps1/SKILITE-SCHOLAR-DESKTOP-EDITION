using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Writer;

public sealed partial class Phase7B5DAcademicDocumentCompilationTests
{
    [Fact]
    public async Task PartB_ManagedNonQuestionnaireEvidence_RequiresVerificationAndReview_PreservesPrivacyAndMarksStaleSupport()
    {
        using var scope = new IsolatedStorageScope(); var h = await DsamsHarness.CreateAsync(scope);
        var objective = Guid.NewGuid();
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var workspace = await db.Workspaces.SingleAsync(w => w.Id == h.WorkspaceId);
            var starter = await db.ResearchStarters.SingleOrDefaultAsync(s => s.WorkspaceId == h.WorkspaceId);
            if (starter is null) { starter = Domain.ResearchStarter.ResearchStarter.SeedFromWorkspace(workspace, DateTime.UtcNow); db.ResearchStarters.Add(starter); }
            starter.Objectives.Add(new() { Id = objective, ResearchStarterId = starter.Id, Statement = "Develop the documented research artefact", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        var file = Path.Combine(scope.RootDirectory, "synthetic-verification-record.txt");
        await File.WriteAllTextAsync(file, "Synthetic software fixture representing a researcher-managed verification document. No original research information.");
        var library = h.Services.GetRequiredService<IProjectEvidenceService>();
        var asset = await library.ImportAsync(h.WorkspaceId, new(file, "PRIVATE LOCAL EVIDENCE TITLE", ProjectEvidenceCategory.TestResult,
            "Synthetic managed evidence fixture", ["fixture"], null, objective, null, false));
        var service = h.Services.GetRequiredService<IResearchEvidenceLifecycleService>();
        var initial = await service.ReadAsync(h.WorkspaceId);
        var reference = initial.Evidence.Single(e => e.Id == asset.Id);
        Assert.True(reference.Available); Assert.False(reference.Reviewed);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RecordSupportAsync(new(h.WorkspaceId, objective, initial.Fingerprint,
            ObjectiveSupportDecisionKind.Supported, [asset.Id], "Unverified files cannot silently establish achievement", true)));
        asset = await library.UpdateAsync(h.WorkspaceId, asset.Id, new(asset.Title, asset.Category, asset.Description, asset.Tags,
            asset.CaptureOrCreationDate, objective, null, EvidenceVerificationStatus.Verified, "Reviewed synthetic verification fixture", false, asset.ConcurrencyVersion));
        var reviewed = await service.ReadAsync(h.WorkspaceId);
        var saved = await service.RecordSupportAsync(new(h.WorkspaceId, objective, reviewed.Fingerprint, ObjectiveSupportDecisionKind.Supported,
            [asset.Id], "PRIVATE REVIEW JUSTIFICATION retained locally", true));
        Assert.Contains("Supported", saved.Objectives.Single(o => o.ObjectiveId == objective).SupportLabel);
        Assert.False(saved.Objectives.Single(o => o.ObjectiveId == objective).RequiresReview);
        Assert.DoesNotContain("PRIVATE", await service.ApprovedWriterContextAsync(h.WorkspaceId));
        asset = await library.UpdateAsync(h.WorkspaceId, asset.Id, new(asset.Title, asset.Category, asset.Description, asset.Tags,
            asset.CaptureOrCreationDate, objective, null, EvidenceVerificationStatus.NeedsReview, "Source verification needs renewed review", false, asset.ConcurrencyVersion));
        var stale = await service.ReadAsync(h.WorkspaceId);
        Assert.True(stale.Objectives.Single(o => o.ObjectiveId == objective).RequiresReview);
        var integrity = await h.Services.GetRequiredService<IManuscriptReviewService>().RunOfflineReviewAsync(h.WorkspaceId);
        Assert.Contains(integrity.Findings, f => f.Explanation.Contains("support decision", StringComparison.OrdinalIgnoreCase));
        await using var final = scope.ContextFactory.CreateDbContext(); Assert.Equal(0, await final.AiUsageRecords.CountAsync());
    }
}
