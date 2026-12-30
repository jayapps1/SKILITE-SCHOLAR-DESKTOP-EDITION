using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Tests.Analysis;

public sealed partial class ResearchAnalysisAndChartsTests
{
    [Fact]
    public async Task D2A_WriterReadinessMovesFromMissingAnalysisThroughReviewToApprovedCurrentAndExcludesUnapprovedRows()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901311", "Research evidence readiness");
        var q = await WorkflowFixture(env, ws.Id, "Education");
        var section = await ComponentManuscript(env, ws.Id, "Existing accepted results prose.", SectionClassification.Results, "Study findings");
        var service = Workflow(env);
        Assert.Equal(QuestionnaireEvidenceReadinessState.NotAnalysed, (await service.GetEvidenceReadinessAsync(ws.Id, section)).State);
        var saved = await service.AnalyseEntireQuestionnaireAsync(new(ws.Id, q.Id));
        Assert.Equal(QuestionnaireEvidenceReadinessState.NeedsReview, (await service.GetEvidenceReadinessAsync(ws.Id, section)).State);
        await service.ReviewFindingsAsync(new(ws.Id, q.Id, saved.Id, saved.ReviewFingerprint,
            [new(saved.Findings[0].Id, QuestionnaireFindingDecisionKind.Approve), new(saved.Findings[1].Id, QuestionnaireFindingDecisionKind.Exclude)], true));
        var ready = await service.GetEvidenceReadinessAsync(ws.Id, section);
        Assert.Equal(QuestionnaireEvidenceReadinessState.ApprovedCurrent, ready.State); Assert.Equal(saved.Findings[0].Id, Assert.Single(ready.ApprovedRunIds));
        Assert.Equal(1, Assert.Single(ready.Instruments).ApprovedFindings);
        var intelligence = new SkiliteScholar.Infrastructure.Analysis.ResearchIntelligenceService(env.Scope.ContextFactory, env.CurrentUser, env.Workspaces, env.Clock);
        var summaries = await intelligence.BuildStatisticalContextSummariesAsync(ws.Id);
        Assert.DoesNotContain(summaries, s => s.RunId == saved.Id || s.RunId == saved.Findings[1].Id);
        await using var db = env.Scope.ContextFactory.CreateDbContext();
        Assert.Equal("Existing accepted results prose.", (await db.ResearchDocumentSections.SingleAsync()).PlainTextSnapshot);
        Assert.Empty(await db.AiUsageRecords.ToListAsync());
    }

    [Fact]
    public async Task D2A_ResponseRefreshMakesOldEvidenceOutdatedButNewCompletedAnalysisRequiresReviewRatherThanAnotherRefresh()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901312", "Outdated evidence");
        var q = await WorkflowFixture(env, ws.Id, "Marketing"); var section = await ComponentManuscript(env, ws.Id, "", SectionClassification.Results, "Results");
        var service = Workflow(env); var saved = await service.AnalyseEntireQuestionnaireAsync(new(ws.Id, q.Id));
        await service.ReviewFindingsAsync(new(ws.Id, q.Id, saved.Id, saved.ReviewFingerprint, [new(saved.Findings[0].Id, QuestionnaireFindingDecisionKind.Approve)], true));
        await env.Questionnaires.SaveRespondentAsync(ws.Id, q.Id, new(null, "SYN-NEW", null, [new(q.Questions[0].Id, "Online")]));
        var outdated = await service.GetEvidenceReadinessAsync(ws.Id, section); Assert.Equal(QuestionnaireEvidenceReadinessState.Outdated, outdated.State); Assert.Empty(outdated.ApprovedRunIds);
        var refreshed = await service.AnalyseEntireQuestionnaireAsync(new(ws.Id, q.Id));
        Assert.Equal(QuestionnaireEvidenceReadinessState.NeedsReview, (await service.GetEvidenceReadinessAsync(ws.Id, section)).State);
        Assert.Equal(refreshed.Id, (await service.LoadLatestAnalysisAsync(ws.Id, q.Id))!.Id);
    }

    [Fact]
    public async Task D2A_AnalysisFirstThenCanonicalAlignmentRetainsCalculatedValuesAndHistoryWithoutRepeatingStatistics()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901313", "Alignment after analysis");
        var q = await WorkflowFixture(env, ws.Id, "Agriculture"); var (statistics, probe) = ProbeStatistics(env); var service = Workflow(env, statistics);
        var saved = await service.AnalyseEntireQuestionnaireAsync(new(ws.Id, q.Id)); string original;
        await using (var db = env.Scope.ContextFactory.CreateDbContext()) original = (await db.ResearchAnalysisRuns.SingleAsync(r => r.Id == saved.Id)).ResultsJson;
        var objective = await SeedAlignmentPlan(env, ws.Id, "Examine documented research support requirements");
        await env.Questionnaires.SaveQuestionMappingsAsync(ws.Id, q.Id, q.Questions[0].Id, new([objective], [], null));
        var revised = await service.AnalyseEntireQuestionnaireAsync(new(ws.Id, q.Id));
        Assert.True(revised.ReusedCalculations); Assert.Equal(1, probe.CalculationCalls); Assert.NotEqual(saved.Id, revised.Id);
        Assert.Equal(saved.Findings.Select(f => f.Result.ComputedUtc), revised.Findings.Select(f => f.Result.ComputedUtc));
        Assert.Contains(objective, revised.Findings.Single(f => f.QuestionId == q.Questions[0].Id).ObjectiveIds);
        Assert.DoesNotContain(saved.Findings, f => f.IsApproved); Assert.Equal(revised.Id, (await service.LoadLatestAnalysisAsync(ws.Id, q.Id))!.Id);
        await using var verify = env.Scope.ContextFactory.CreateDbContext();
        Assert.Equal(original, (await verify.ResearchAnalysisRuns.SingleAsync(r => r.Id == saved.Id)).ResultsJson); Assert.Equal(21, await verify.QuestionnaireResponseValues.CountAsync());
    }

    [Fact]
    public async Task D2A_SimulatedDataNeedsAnExplicitAnalysisActionAndNeverBecomesGenuineWriterEvidence()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901314", "Isolated simulation");
        var q = await WorkflowFixture(env, ws.Id, "Engineering");
        q = await env.Questionnaires.ConfigureStudyAsync(ws.Id, q.Id, q.DatasetRevision, "Synthetic test population", "Isolated testing", true);
        var section = await ComponentManuscript(env, ws.Id, "", SectionClassification.Results, "Evaluation findings"); var service = Workflow(env);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AnalyseEntireQuestionnaireAsync(new(ws.Id, q.Id)));
        var saved = await service.AnalyseEntireQuestionnaireAsync(new(ws.Id, q.Id, IncludeSimulated: true));
        Assert.True(saved.IsSimulated); Assert.All(saved.Findings, f => Assert.True(f.Result.IsSimulated));
        Assert.Contains(saved.Warnings, w => w.Contains(QuestionnaireClassification.SimulatedLabel));
        Assert.All(saved.Findings.SelectMany(f => f.Result.Tables), table => Assert.Contains(QuestionnaireClassification.SimulatedLabel, table.Footnote));
        await service.ReviewFindingsAsync(new(ws.Id, q.Id, saved.Id, saved.ReviewFingerprint, [new(saved.Findings[0].Id, QuestionnaireFindingDecisionKind.Approve)], true));
        var readiness = await service.GetEvidenceReadinessAsync(ws.Id, section);
        Assert.Equal(QuestionnaireEvidenceReadinessState.Simulated, readiness.State); Assert.Empty(readiness.ApprovedRunIds);
        Assert.True((await service.LoadLatestAnalysisAsync(ws.Id, q.Id, includeSimulated: true))!.IsSimulated);
    }

    [Fact]
    public async Task D2A_IndependentRequirementsAndEvaluationInstrumentsNeverPoolTheirSubmissionsOrFindings()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901315", "Digital Student Attendance Management System for Universities in Ghana");
        var first = await WorkflowFixture(env, ws.Id, "Requirements"); var second = await WorkflowFixture(env, ws.Id, "Evaluation");
        await env.Questionnaires.SaveRespondentAsync(ws.Id, second.Id, new(null, "SYN-E4", null, [new(second.Questions[0].Id, "Onsite")]));
        var service = Workflow(env); var requirements = await service.AnalyseEntireQuestionnaireAsync(new(ws.Id, first.Id)); var evaluation = await service.AnalyseEntireQuestionnaireAsync(new(ws.Id, second.Id));
        Assert.Equal(3, requirements.Dataset.ImportedResponses); Assert.Equal(4, evaluation.Dataset.ImportedResponses);
        Assert.All(requirements.Findings, f => Assert.Equal(first.Id, f.Result.QuestionnaireId));
        Assert.All(evaluation.Findings, f => Assert.Equal(second.Id, f.Result.QuestionnaireId));
        Assert.Empty(requirements.Findings.Select(f => f.Id).Intersect(evaluation.Findings.Select(f => f.Id)));
    }

    [Theory]
    [InlineData("Documentary evidence")]
    [InlineData("Laboratory observation")]
    [InlineData("Technical evaluation")]
    public async Task D2A_NonQuestionnaireResearchDoesNotAcquireAnUnnecessaryQuestionnaireEvidencePrompt(string methodology)
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901316", methodology);
        var section = await ComponentManuscript(env, ws.Id, "Existing independently documented evidence.", SectionClassification.Results, methodology + " results");
        var ready = await Workflow(env).GetEvidenceReadinessAsync(ws.Id, section);
        Assert.Equal(QuestionnaireEvidenceReadinessState.Unnecessary, ready.State); Assert.False(ready.RequiresEvidence); Assert.Empty(ready.Instruments);
    }

    [Fact]
    public async Task D2A_UnrelatedTemplateSectionsDoNotReceiveAllQuestionnaireFindingsAndForeignSectionsAreRejected()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901317", "Section relevance");
        await WorkflowFixture(env, ws.Id, "Business"); var section = await ComponentManuscript(env, ws.Id, "", SectionClassification.LiteratureReview, "Literature synthesis");
        var ready = await Workflow(env).GetEvidenceReadinessAsync(ws.Id, section); Assert.Equal(QuestionnaireEvidenceReadinessState.Unnecessary, ready.State); Assert.Empty(ready.ApprovedRunIds);
        var other = await env.Workspaces.CreateAsync(new("Another owned workspace", null, SkiliteScholar.Domain.Workspaces.ResearchMode.Hybrid));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Workflow(env).GetEvidenceReadinessAsync(other.Id, section));
    }
}
