using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Infrastructure.ResearchStarter;

namespace SkiliteScholar.Tests.Analysis;

public sealed partial class ResearchAnalysisAndChartsTests
{
    private static ResearchEvidenceLifecycleService Lifecycle(TestEnv env) => new(env.Scope.ContextFactory, env.CurrentUser,
        env.Workspaces, Alignment(env), env.Questionnaires, env.MemoryCache, env.Clock);

    [Fact]
    public async Task PartB_EvidenceLifecycle_PlansCannotEstablishAchievement_AndDecisionsSurviveRestartWithStaleProtection()
    {
        using var env = new TestEnv();
        var (_, workspace) = await env.RegisterAndCreateWorkspaceAsync("0549950285", "Synthetic evidence planning");
        var objective = await SeedAlignmentPlan(env, workspace.Id, "Design a research artefact");
        var planning = Alignment(env); var initial = await planning.ReviewAsync(workspace.Id);
        var plan = await planning.ProposeInstrumentAsync(workspace.Id, initial.Input.Fingerprint,
            new("Design artefact", "Documented evidence corpus", "Verify the proposed design", "Planned", [objective], [], ["design"], "Planning does not establish completed work"));
        await planning.DecideAsync(new(workspace.Id, plan.Id, plan.Version, initial.Input.Fingerprint, AlignmentReviewStatus.Approved));
        var service = Lifecycle(env); var snapshot = await service.ReadAsync(workspace.Id); var row = Assert.Single(snapshot.Objectives);
        Assert.True(row.EvidencePlanned); Assert.False(row.DataCollected); Assert.False(row.DataAnalysed); Assert.Null(row.SupportReview);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RecordSupportAsync(new(workspace.Id, objective, snapshot.Fingerprint,
            ObjectiveSupportDecisionKind.Supported, [], "A plan is not evidence of achievement", true)));
        snapshot = await service.RecordSupportAsync(new(workspace.Id, objective, snapshot.Fingerprint,
            ObjectiveSupportDecisionKind.InsufficientEvidence, [], "The artefact and verification evidence have not yet been collected", true));
        var restarted = await Lifecycle(env).ReadAsync(workspace.Id);
        Assert.Equal(ObjectiveSupportDecisionKind.InsufficientEvidence, Assert.Single(restarted.Objectives).SupportReview!.Decision);
        Assert.DoesNotContain((await planning.ReviewAsync(workspace.Id)).Entries, e => e.Suggestion.Kind == AlignmentComponentKind.ObjectiveSupport);
        await using (var db = env.Scope.ContextFactory.CreateDbContext())
        {
            Assert.Equal("Design a research artefact", (await db.ResearchObjectives.SingleAsync(o => o.Id == objective)).Statement);
            var changed = await db.ResearchObjectives.SingleAsync(o => o.Id == objective); changed.Statement = "Design a revised research artefact"; await db.SaveChangesAsync();
        }
        var stale = await service.ReadAsync(workspace.Id);
        Assert.True(Assert.Single(stale.Objectives).RequiresReview);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RecordSupportAsync(new(workspace.Id, objective, snapshot.Fingerprint,
            ObjectiveSupportDecisionKind.Supported, [], "An obsolete review cannot approve changed research", true)));
    }

    [Fact]
    public async Task PartB_EvidenceLifecycle_SimulationCannotEstablishEmpiricalSupport_AndUnrelatedObjectiveReviewRemainsCurrent()
    {
        using var env = new TestEnv();
        var (_, workspace) = await env.RegisterAndCreateWorkspaceAsync("0549950286", "Synthetic evidence decisions");
        var objective = await SeedAlignmentPlan(env, workspace.Id, "Assess service experience"); var second = Guid.NewGuid();
        await using (var db = env.Scope.ContextFactory.CreateDbContext())
        {
            var starter = await db.ResearchStarters.SingleAsync(s => s.WorkspaceId == workspace.Id);
            db.ResearchObjectives.Add(new() { Id = second, ResearchStarterId = starter.Id, Statement = "Review documentary evidence", CreatedUtc = env.Clock.GetUtcNow().UtcDateTime, UpdatedUtc = env.Clock.GetUtcNow().UtcDateTime });
            await db.SaveChangesAsync();
        }
        var q = await env.Questionnaires.CreateAsync(workspace.Id, new("Simulated experience instrument")); var item = Guid.NewGuid();
        q = await env.Questionnaires.SaveQuestionsAsync(workspace.Id, q.Id, [new(item, "Experience", "Q01", "Rate service experience", QuestionnaireQuestionType.Numeric, true, 0, [])]);
        q = await env.Questionnaires.SaveQuestionMappingsAsync(workspace.Id, q.Id, item, new([objective], [], null));
        q = await env.Questionnaires.ConfigureStudyAsync(workspace.Id, q.Id, q.DatasetRevision, "Synthetic stakeholders", "Baseline assessment", true);
        q = await env.Questionnaires.BulkSaveRespondentsAsync(workspace.Id, q.Id, Enumerable.Range(1, 3).Select(i => new SkiliteScholar.Application.Questionnaires.SaveRespondentRequest(null, $"SIM-{i}", null, [new(item, i.ToString())])).ToArray());
        var result = await env.Analysis.RunAnalysisAsync(new(workspace.Id, q.Id, AnalysisMethodKind.DescriptiveSummary, [item]));
        await env.Analysis.SaveAnalysisRunAsync(new(workspace.Id, q.Id, "Simulated approved finding", result, Status: AnalysisFindingStatus.ApprovedFinding, LinkedObjectiveIds: [objective]));
        var service = Lifecycle(env); var snapshot = await service.ReadAsync(workspace.Id);
        var finding = snapshot.Evidence.Single(e => e.Kind == "Approved finding");
        Assert.True(finding.IsSimulated); Assert.False(snapshot.Objectives.Single(o => o.ObjectiveId == objective).DataCollected);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RecordSupportAsync(new(workspace.Id, objective, snapshot.Fingerprint,
            ObjectiveSupportDecisionKind.Supported, [finding.Id], "Simulation must not become genuine empirical evidence", true)));
        snapshot = await service.RecordSupportAsync(new(workspace.Id, objective, snapshot.Fingerprint,
            ObjectiveSupportDecisionKind.SimulationOnly, [finding.Id], "Software workflow tested using explicitly simulated records", true));
        Assert.Contains("no genuine empirical", snapshot.Objectives.Single(o => o.ObjectiveId == objective).SupportLabel);
        snapshot = await service.RecordSupportAsync(new(workspace.Id, second, snapshot.Fingerprint,
            ObjectiveSupportDecisionKind.InsufficientEvidence, [], "Documentary review has not yet been completed", true));
        await env.Questionnaires.SaveRespondentAsync(workspace.Id, q.Id, new(null, "SIM-NEW", null, [new(item, "4")]));
        var changed = await service.ReadAsync(workspace.Id);
        Assert.True(changed.Objectives.Single(o => o.ObjectiveId == objective).RequiresReview);
        Assert.False(changed.Objectives.Single(o => o.ObjectiveId == second).RequiresReview);
        await using var final = env.Scope.ContextFactory.CreateDbContext(); Assert.Equal(0, await final.AiUsageRecords.CountAsync());
    }
    [Fact]
    public async Task PartB_TechnicalObjective_CannotBeEstablishedByQuestionnaireOpinionsAlone()
    {
        using var env = new TestEnv();
        var (_, workspace) = await env.RegisterAndCreateWorkspaceAsync("0549950295", "Synthetic technical objective guard");
        var objective = await SeedAlignmentPlan(env, workspace.Id);
        await using (var db = env.Scope.ContextFactory.CreateDbContext())
        {
            var starter = await db.ResearchStarters.Include(s => s.Objectives).SingleAsync(s => s.WorkspaceId == workspace.Id);
            starter.Objectives.Single(o => o.Id == objective).Statement = "Develop a documented service prototype";
            await db.SaveChangesAsync();
        }
        var q = await env.Questionnaires.CreateAsync(workspace.Id, new("Synthetic stakeholder opinions"));
        var item = Guid.NewGuid();
        q = await env.Questionnaires.SaveQuestionsAsync(workspace.Id, q.Id,
            [new(item, "Experience", "Q01", "Rate service experience", QuestionnaireQuestionType.Numeric, true, 0, [])]);
        q = await env.Questionnaires.SaveQuestionMappingsAsync(workspace.Id, q.Id, item, new([objective], [], null));
        q = await env.Questionnaires.BulkSaveRespondentsAsync(workspace.Id, q.Id,
            Enumerable.Range(1, 3).Select(i => new SaveRespondentRequest(null, $"SYNTHETIC-TECH-{i}", null, [new(item, i.ToString())])).ToArray());
        var result = await env.Analysis.RunAnalysisAsync(new(workspace.Id, q.Id, AnalysisMethodKind.DescriptiveSummary, [item]));
        Assert.True(result.Succeeded, result.ErrorMessage);
        await env.Analysis.SaveAnalysisRunAsync(new(workspace.Id, q.Id, "Reviewed synthetic opinion finding", result,
            Status: AnalysisFindingStatus.ApprovedFinding, LinkedObjectiveIds: [objective]));
        var service = Lifecycle(env); var snapshot = await service.ReadAsync(workspace.Id);
        var finding = snapshot.Evidence.Single(e => e.Kind == "Approved finding");
        Assert.True(finding.Available); Assert.True(finding.Reviewed); Assert.False(finding.IsNonQuestionnaire);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.RecordSupportAsync(new(workspace.Id, objective,
            snapshot.Fingerprint, ObjectiveSupportDecisionKind.Supported, [finding.Id], "Opinions do not demonstrate implementation completion", true)));
        Assert.Contains("Questionnaire opinions alone", error.Message);
    }

}
