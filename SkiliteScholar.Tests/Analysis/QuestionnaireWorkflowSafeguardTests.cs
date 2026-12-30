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
    public async Task D2A_UnsupportedRankingIsPersistedAsAnHonestLimitationAndCannotBeApprovedWhileTextOnlyResultsRemainAvailable()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901321", "Supported measurements");
        var rank = Guid.NewGuid(); var text = Guid.NewGuid(); var q = await env.Questionnaires.CreateAsync(ws.Id, new("Mixed supported structures"));
        q = await env.Questionnaires.SaveQuestionsAsync(ws.Id, q.Id,
            [new(rank, null, "RANK", "Rank research support priorities", QuestionnaireQuestionType.Ranking, false, 0, ["Library", "Training"]),
             new(text, null, "TEXT", "Describe research support", QuestionnaireQuestionType.OpenEndedText, false, 1, [])]);
        q = await env.Questionnaires.SaveRespondentAsync(ws.Id, q.Id, new(null, "SYN-1", null, [new(rank, "Training;Library"), new(text, "Accessible materials")]));
        var saved = await Workflow(env).AnalyseEntireQuestionnaireAsync(new(ws.Id, q.Id));
        var unsupported = Assert.Single(saved.Findings, f => f.QuestionId == rank); Assert.False(unsupported.CanApprove); Assert.False(unsupported.Result.Succeeded);
        var written = Assert.Single(saved.Findings, f => f.QuestionId == text); Assert.True(written.Result.Succeeded); Assert.Empty(written.Result.ChartSeries);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Workflow(env).ReviewFindingsAsync(new(ws.Id, q.Id, saved.Id, saved.ReviewFingerprint,
            [new(unsupported.Id, QuestionnaireFindingDecisionKind.Approve)], true)));
        await using var db = env.Scope.ContextFactory.CreateDbContext(); Assert.Equal("Training;Library", (await db.QuestionnaireResponseValues.SingleAsync(v => v.QuestionId == rank)).RawValue);
    }

    [Fact]
    public async Task D2A_ConsentExclusionsRoutingAndMissingCellsRetainRawRowsAndItemSpecificDenominators()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901322", "Eligibility and routing");
        var q = await WorkflowFixture(env, ws.Id, "Social science");
        await using (var db = env.Scope.ContextFactory.CreateDbContext())
        {
            var respondents = await db.QuestionnaireRespondents.Include(r => r.Values).OrderBy(r => r.RespondentCode).ToListAsync();
            respondents[0].ParticipationState = QuestionnaireParticipationState.Refused;
            respondents[1].Values.Single(v => v.QuestionId == q.Questions[0].Id).Disposition = QuestionnaireResponseDisposition.SkippedByBranching;
            await db.SaveChangesAsync();
        }
        var saved = await Workflow(env).AnalyseEntireQuestionnaireAsync(new(ws.Id, q.Id));
        Assert.Equal(3, saved.Dataset.ImportedResponses); Assert.Equal(2, saved.Dataset.EligibleResponses); Assert.Equal(1, saved.Dataset.ExcludedResponses);
        var channel = Assert.Single(saved.Findings, f => f.QuestionId == q.Questions[0].Id);
        Assert.Equal(1, channel.Result.ValidCount); Assert.Equal(0, channel.Result.MissingCount);
        Assert.Equal(1, Assert.Single(saved.Findings, f => f.Question == "Measured quantity").Result.MissingCount);
        await using var verify = env.Scope.ContextFactory.CreateDbContext(); Assert.Equal(21, await verify.QuestionnaireResponseValues.CountAsync());
        Assert.Equal("Online", (await verify.QuestionnaireResponseValues.SingleAsync(v => v.QuestionId == q.Questions[0].Id && v.Respondent!.RespondentCode == "SYN-1")).RawValue);
    }

    [Fact]
    public async Task D2A_LegacySavedFindingsAndTheExistingD2SchemaRemainReadableAndUnchangedAlongsideCompleteRuns()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901323", "Historical analysis compatibility");
        var q = await WorkflowFixture(env, ws.Id, "Business");
        var calculated = await env.Analysis.RunAnalysisAsync(new(ws.Id, q.Id, AnalysisMethodKind.FrequencyDistribution, [q.Questions[0].Id]));
        var legacy = await env.Analysis.SaveAnalysisRunAsync(new(ws.Id, q.Id, "Previously approved historical finding", calculated, Status: AnalysisFindingStatus.ApprovedFinding));
        string bytes;
        await using (var db = env.Scope.ContextFactory.CreateDbContext())
        {
            Assert.Contains("20261230055622_ResearchComponentSynchronization", await db.Database.GetAppliedMigrationsAsync());
            bytes = (await db.ResearchAnalysisRuns.SingleAsync(r => r.Id == legacy.Id)).ResultsJson;
        }
        Assert.Null(await Workflow(env).LoadLatestAnalysisAsync(ws.Id, q.Id));
        var complete = await Workflow(env).AnalyseEntireQuestionnaireAsync(new(ws.Id, q.Id));
        var runs = await env.Analysis.ListSavedRunsAsync(ws.Id); Assert.Contains(runs, r => r.Id == legacy.Id && !r.IsWholeQuestionnaireAggregate);
        Assert.True(runs.Single(r => r.Id == complete.Id).IsWholeQuestionnaireAggregate);
        await Assert.ThrowsAsync<InvalidOperationException>(() => env.Analysis.UpdateRunStatusAndInterpretationAsync(ws.Id, complete.Id, AnalysisFindingStatus.ApprovedFinding, "Cannot approve a complete aggregate implicitly"));
        await using var verify = env.Scope.ContextFactory.CreateDbContext();
        Assert.Equal(bytes, (await verify.ResearchAnalysisRuns.SingleAsync(r => r.Id == legacy.Id)).ResultsJson);
        Assert.Empty(await verify.Database.GetPendingMigrationsAsync());
    }

    [Theory]
    [InlineData(SectionClassification.Custom, "Evaluation findings")]
    [InlineData(SectionClassification.Chapter, "CHAPTER XI: Evaluation findings")]
    [InlineData(SectionClassification.Testing, "Evaluation findings")]
    public async Task D2A_NamedEvaluationSectionSelectsApprovedEvidenceFromTheRelevantIndependentInstrumentPurpose(SectionClassification classification, string title)
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901324", "Independent section evidence");
        var requirements = await WorkflowFixture(env, ws.Id, "Requirements"); var evaluation = await WorkflowFixture(env, ws.Id, "Evaluation");
        await env.Questionnaires.ConfigureStudyAsync(ws.Id, requirements.Id, requirements.DatasetRevision, "Group A", "Requirements investigation", false);
        await env.Questionnaires.ConfigureStudyAsync(ws.Id, evaluation.Id, evaluation.DatasetRevision, "Group B", "Evaluation of documented outcomes", false);
        var service = Workflow(env); var first = await service.AnalyseEntireQuestionnaireAsync(new(ws.Id, requirements.Id)); var second = await service.AnalyseEntireQuestionnaireAsync(new(ws.Id, evaluation.Id));
        foreach (var saved in new[] { first, second }) await service.ReviewFindingsAsync(new(ws.Id, saved.QuestionnaireId, saved.Id, saved.ReviewFingerprint,
            [new(saved.Findings[0].Id, QuestionnaireFindingDecisionKind.Approve)], true));
        var section = await ComponentManuscript(env, ws.Id, "", classification, title);
        var ready = await service.GetEvidenceReadinessAsync(ws.Id, section);
        Assert.Equal(evaluation.Id, Assert.Single(ready.Instruments).Id); Assert.Equal(second.Findings[0].Id, Assert.Single(ready.ApprovedRunIds));
        Assert.DoesNotContain(first.Findings[0].Id, ready.ApprovedRunIds);
    }

    [Theory]
    [InlineData("A survey using questionnaires", QuestionnaireEvidenceReadinessState.Unavailable)]
    [InlineData("Documentary analysis without questionnaires", QuestionnaireEvidenceReadinessState.Unnecessary)]
    public async Task D2A_ReadinessHonoursDeclaredMethodologyWithoutInventingACompulsoryQuestionnaire(string methodology, QuestionnaireEvidenceReadinessState expected)
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901325", "Methodological independence");
        await SeedAlignmentPlan(env, ws.Id);
        await using (var db = env.Scope.ContextFactory.CreateDbContext()) { (await db.ResearchStarters.SingleAsync()).ResearchMethodology = methodology; await db.SaveChangesAsync(); }
        var section = await ComponentManuscript(env, ws.Id, "", SectionClassification.Results, "Study results");
        Assert.Equal(expected, (await Workflow(env).GetEvidenceReadinessAsync(ws.Id, section)).State);
    }
}
