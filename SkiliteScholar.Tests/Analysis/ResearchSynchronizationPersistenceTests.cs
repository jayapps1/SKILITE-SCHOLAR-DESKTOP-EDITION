using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.ResearchStarter;

namespace SkiliteScholar.Tests.Analysis;

public sealed partial class ResearchAnalysisAndChartsTests
{
    private static ResearchAlignmentService Synchronizer(TestEnv env, IResearchContextChanges? changes = null) =>
        new(env.Scope.ContextFactory, env.CurrentUser, env.Workspaces, env.MemoryCache, env.Clock, contextChanges: changes);

    private static async Task<Guid> ComponentManuscript(TestEnv env, Guid workspace, string text,
        SectionClassification classification = SectionClassification.ResearchObjectives, string title = "Study Objectives")
    {
        await using var db = env.Scope.ContextFactory.CreateDbContext();
        var document = new ResearchDocument { Id = Guid.NewGuid(), WorkspaceId = workspace, Title = "Synthetic manuscript", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow };
        var section = new ResearchDocumentSection { Id = Guid.NewGuid(), ResearchDocumentId = document.Id, Title = title,
            Classification = classification, PlainTextSnapshot = text,
            StructuredContentJson = JsonSerializer.Serialize(new StructuredSectionContent(1, [new("paragraph", Runs: [new(text)])])),
            CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow };
        document.Sections.Add(section); db.ResearchDocuments.Add(document); await db.SaveChangesAsync(); return section.Id;
    }
    private static ApproveResearchComponentsRequest ApproveAll(ResearchSynchronizationReview review) => new(review.WorkspaceId, review.Id, review.Version,
        review.Candidates.Select(c => new ResearchComponentApproval(c.Id, ResearchComponentDecision.ApproveNew)).ToArray());

    [Fact]
    public async Task D2_EmptyStarterManualObjectivesPersistWithStableIdentityAndNoAiUsageAcrossServiceRecreation()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901201", "Education study");
        const string text = "1. To examine documented barriers to school attendance.\n2. To assess teacher support requirements.";
        var section = await ComponentManuscript(env, ws.Id, text); var service = Synchronizer(env);
        var review = await service.ReviewSectionComponentsAsync(new(ws.Id, section, Guid.NewGuid(), 1));
        Assert.Equal(2, review.Candidates.Count); Assert.DoesNotContain((await service.GetCanonicalStructureAsync(ws.Id)).Context.Components, c => c.Kind == AlignmentComponentKind.Objective);
        var approved = await service.ApproveSectionComponentsAsync(ApproveAll(review));
        Assert.Equal(2, approved.ApprovedComponentIds!.Count);
        var canonical = await Synchronizer(env).GetCanonicalStructureAsync(ws.Id);
        Assert.Equal(approved.ApprovedComponentIds.Order(), canonical.Context.Components.Where(c => c.Kind == AlignmentComponentKind.Objective).Select(c => c.Id).Order());
        await using var db = env.Scope.ContextFactory.CreateDbContext();
        Assert.Equal(text, (await db.ResearchDocumentSections.SingleAsync(s => s.Id == section)).PlainTextSnapshot);
        Assert.Empty(await db.AiUsageRecords.ToListAsync()); Assert.True(await db.ResearchAlignmentRevisions.CountAsync() >= 2);
        Assert.All((await service.ReviewAsync(ws.Id)).Entries.Where(e => e.Method == "Reviewed Writer synchronization"), e => Assert.Equal(AlignmentReviewStatus.Approved, e.Status));
    }

    [Fact]
    public async Task D2_RepeatedAcceptanceAndRenumberedManualSynchronizationReuseCanonicalIdentities()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901202", "Business study");
        var section = await ComponentManuscript(env, ws.Id, "1. To investigate inventory control practices.");
        var service = Synchronizer(env); var review = await service.ReviewSectionComponentsAsync(new(ws.Id, section, Guid.NewGuid(), 1));
        var request = ApproveAll(review); var first = await service.ApproveSectionComponentsAsync(request);
        var again = await Synchronizer(env).ApproveSectionComponentsAsync(request); Assert.Equal(first.ApprovedComponentIds, again.ApprovedComponentIds);
        await using (var edit = env.Scope.ContextFactory.CreateDbContext())
        { var row = await edit.ResearchDocumentSections.SingleAsync(s => s.Id == section); row.PlainTextSnapshot = "7. To investigate inventory control practices."; row.ConcurrencyVersion++; await edit.SaveChangesAsync(); }
        var reordered = await service.ReviewSectionComponentsAsync(new(ws.Id, section, Guid.NewGuid(), 2));
        Assert.Equal(first.ApprovedComponentIds![0], reordered.Candidates.Single().ExactMatchId);
        await service.ApproveSectionComponentsAsync(ApproveAll(reordered));
        await using var db = env.Scope.ContextFactory.CreateDbContext(); Assert.Single(await db.ResearchObjectives.ToListAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApproveSectionComponentsAsync(request with { Decisions = [new(review.Candidates[0].Id, ResearchComponentDecision.Reject)] }));
    }

    [Fact]
    public async Task D2_RejectedAndDeferredCandidatesNeverBecomeAuthoritativeAndDecisionsSurviveRestart()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901203", "Agriculture study");
        var section = await ComponentManuscript(env, ws.Id, "1. To examine soil conservation practices.\n2. To investigate irrigation requirements.\n3. To review extension support needs.");
        var service = Synchronizer(env); var review = await service.ReviewSectionComponentsAsync(new(ws.Id, section, Guid.NewGuid(), 1));
        var result = await service.ApproveSectionComponentsAsync(new(ws.Id, review.Id, review.Version,
            [new(review.Candidates[0].Id, ResearchComponentDecision.Reject), new(review.Candidates[1].Id, ResearchComponentDecision.ReviewLater), new(review.Candidates[2].Id, ResearchComponentDecision.ApproveNew)]));
        Assert.Equal("Review required", result.Status);
        var canonical = await service.GetCanonicalStructureAsync(ws.Id);
        Assert.Equal("To review extension support needs.", Assert.Single(canonical.Context.Components, c => c.Kind == AlignmentComponentKind.Objective).Text);
        var reopened = Assert.Single(await Synchronizer(env).ListComponentReviewsAsync(ws.Id, section));
        Assert.Equal(ResearchComponentDecision.Reject, reopened.Decisions[0].Decision); Assert.Equal(3, reopened.Decisions.Count);
    }

    [Fact]
    public async Task D2_ExplicitConflictRevisionRequiresImpactAndPreservesTheOriginalObjectiveIdentity()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901204", "Environmental study");
        var objective = await SeedAlignmentPlan(env, ws.Id, "Investigate existing waste management practices");
        const string proposed = "To evaluate documented waste separation requirements.";
        var section = await ComponentManuscript(env, ws.Id, "1. " + proposed); var service = Synchronizer(env);
        var review = await service.ReviewSectionComponentsAsync(new(ws.Id, section, Guid.NewGuid(), 1,
            StructuredCandidates: [new(AlignmentComponentKind.Objective, proposed, objective)]));
        Assert.Contains("Investigate existing", review.Candidates[0].ApprovedWording); Assert.NotNull(review.Candidates[0].Impact);
        var request = new ApproveResearchComponentsRequest(ws.Id, review.Id, review.Version, [new(review.Candidates[0].Id, ResearchComponentDecision.ApproveRevision)]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApproveSectionComponentsAsync(request));
        Assert.Equal("Investigate existing waste management practices", (await service.GetCanonicalStructureAsync(ws.Id)).Context.Components.Single(c => c.Id == objective).Text);
        await service.ApproveSectionComponentsAsync(request with { ImpactReviewed = true });
        Assert.Equal(proposed, (await service.GetCanonicalStructureAsync(ws.Id)).Context.Components.Single(c => c.Id == objective).Text);
        await using var db = env.Scope.ContextFactory.CreateDbContext(); Assert.Single(await db.ResearchObjectives.ToListAsync()); Assert.True(await db.ResearchAlignmentRevisions.AnyAsync());
    }

    [Fact]
    public async Task D2_ArchiveAndReviewedRestorationRetainRowsAndExcludeArchivedComponentsFromStarterContext()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901205", "Engineering study");
        var objective = await SeedAlignmentPlan(env, ws.Id, "Review documented engineering requirements"); var service = Synchronizer(env);
        var before = await service.GetCanonicalStructureAsync(ws.Id);
        await service.SetComponentArchivedAsync(new(ws.Id, objective, AlignmentComponentKind.Objective, before.Context.Fingerprint, true, "Preserve superseded design scope"), true);
        var archived = await service.GetCanonicalStructureAsync(ws.Id); Assert.DoesNotContain(archived.Context.Components, c => c.Id == objective); Assert.Equal(objective, Assert.Single(archived.Archived).Id);
        var starter = new ResearchStarterService(env.Scope.ContextFactory, env.CurrentUser, env.Workspaces, env.MemoryCache, env.Clock, NullLogger<ResearchStarterService>.Instance);
        Assert.Empty((await starter.GetForWorkspaceAsync(ws.Id))!.Objectives);
        await service.SetComponentArchivedAsync(new(ws.Id, objective, AlignmentComponentKind.Objective, archived.Context.Fingerprint, true, "Restore reviewed original scope"), false);
        Assert.Equal(objective, Assert.Single((await starter.GetForWorkspaceAsync(ws.Id))!.Objectives).Id);
        await using var db = env.Scope.ContextFactory.CreateDbContext(); Assert.Equal(objective, (await db.ResearchObjectives.SingleAsync()).Id);
    }

    [Fact]
    public async Task D2_ResearchChangesRejectStaleReviewAndForeignRelationshipsWithoutChangingManuscript()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901206", "Public administration study");
        var section = await ComponentManuscript(env, ws.Id, "1. To examine service delivery requirements."); var service = Synchronizer(env);
        var review = await service.ReviewSectionComponentsAsync(new(ws.Id, section, Guid.NewGuid(), 1));
        await SeedAlignmentPlan(env, ws.Id);
        await Assert.ThrowsAsync<ResearchStarterConcurrencyException>(() => service.ApproveSectionComponentsAsync(ApproveAll(review)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReviewSectionComponentsAsync(new(ws.Id, section, Guid.NewGuid(), 1,
            StructuredCandidates: [new(AlignmentComponentKind.Objective, "To examine service delivery requirements.", Guid.NewGuid())])));
        await using var db = env.Scope.ContextFactory.CreateDbContext(); Assert.Equal("1. To examine service delivery requirements.", (await db.ResearchDocumentSections.SingleAsync()).PlainTextSnapshot);
        Assert.Single(await db.ResearchObjectives.ToListAsync());
    }
}
