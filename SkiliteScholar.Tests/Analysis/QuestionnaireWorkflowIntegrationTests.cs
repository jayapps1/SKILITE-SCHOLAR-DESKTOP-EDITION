using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Infrastructure.Analysis;

namespace SkiliteScholar.Tests.Analysis;

public sealed partial class ResearchAnalysisAndChartsTests
{
    private static QuestionnaireWorkflowService Workflow(TestEnv env, IStatisticalAnalysisService? statistics = null) =>
        new(env.Scope.ContextFactory, env.CurrentUser, env.Questionnaires, statistics ?? env.Analysis, env.Clock);

    private static async Task<QuestionnaireDetailDto> WorkflowFixture(TestEnv env, Guid workspace, string discipline)
    {
        var q = await env.Questionnaires.CreateAsync(workspace, new(discipline + " independent research instrument"));
        var ids = Enumerable.Range(0, 7).Select(_ => Guid.NewGuid()).ToArray();
        q = await env.Questionnaires.SaveQuestionsAsync(workspace, q.Id,
        [
            new(ids[0], "Experience", "CHANNEL", "Preferred channel", QuestionnaireQuestionType.SingleChoice, false, 0, ["Online", "Onsite"]),
            new(ids[1], "Measurement", "AMOUNT", "Measured quantity", QuestionnaireQuestionType.Numeric, false, 1, []),
            new(ids[2], "Rating", "RATING", "Support rating", QuestionnaireQuestionType.LikertScale, false, 2, ["1", "2", "3", "4", "5"], 1, 5),
            new(ids[3], "Resources", "RESOURCES", "Resources used", QuestionnaireQuestionType.MultipleChoice, false, 3, ["Library", "Training", "Equipment"]),
            new(ids[4], "Review", "COMMENT", "Describe a research support improvement", QuestionnaireQuestionType.OpenEndedText, false, 4, []),
            new(ids[5], "Characteristics", "AGE", "Age group", QuestionnaireQuestionType.SingleChoice, false, 5, ["18-29", "30-49"]),
            new(ids[6], "Administration", "TRACK", "Internal tracking code", QuestionnaireQuestionType.ShortText, false, 6, [])
        ]);
        q = await env.Questionnaires.SetClassificationAsync(workspace, q.Id, ids[5], q.DatasetRevision, QuestionnaireFieldRole.Demographic);
        q = await env.Questionnaires.SetClassificationAsync(workspace, q.Id, ids[6], q.DatasetRevision, QuestionnaireFieldRole.Administrative);
        return await env.Questionnaires.BulkSaveRespondentsAsync(workspace, q.Id,
        [
            new(null, "SYN-1", null, [new(ids[0], "Online"), new(ids[1], "10"), new(ids[2], "4"), new(ids[3], "Library;Training"), new(ids[4], "More training opportunities"), new(ids[5], "18-29"), new(ids[6], "T-1")]),
            new(null, "SYN-2", null, [new(ids[0], "Onsite"), new(ids[1], "20"), new(ids[2], "5"), new(ids[3], "Library"), new(ids[4], "Accessible research materials"), new(ids[5], "30-49"), new(ids[6], "T-2")]),
            new(null, "SYN-3", null, [new(ids[0], "Online"), new(ids[1], ""), new(ids[2], "4"), new(ids[3], "Training"), new(ids[4], ""), new(ids[5], "18-29"), new(ids[6], "T-3")])
        ]);
    }

    [Theory]
    [InlineData("Education")]
    [InlineData("Agriculture")]
    [InlineData("Marketing")]
    [InlineData("Engineering")]
    [InlineData("Social science")]
    [InlineData("Environmental studies")]
    public async Task D2A_CrossDisciplineWholeAnalysisPersistsActualDistributionsTablesAndRecoverableChartsWithoutObjectives(string discipline)
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901301", discipline);
        var q = await WorkflowFixture(env, ws.Id, discipline); var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = await Workflow(env).AnalyseEntireQuestionnaireAsync(new(ws.Id, q.Id));
        watch.Stop(); Console.WriteLine($"D2A_WHOLE_ANALYSIS_MS={discipline}:{watch.Elapsed.TotalMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        Assert.True(result.IsCurrent); Assert.Equal(3, result.Dataset.ImportedResponses); Assert.Equal(6, result.Findings.Count);
        Assert.DoesNotContain(result.Findings, f => f.Question.Contains("tracking"));
        Assert.All(result.Findings, f => { Assert.True(f.Result.Succeeded, f.Result.ErrorMessage); Assert.False(f.IsApproved); });
        var categorical = Assert.Single(result.Findings, f => f.Question == "Preferred channel");
        Assert.Equal(3, categorical.Result.ValidCount); Assert.Contains(categorical.Result.Tables.SelectMany(t => t.Rows), row => row.Contains("Online") && row.Contains("2"));
        var numeric = Assert.Single(result.Findings, f => f.Question == "Measured quantity");
        Assert.Equal(2, numeric.Result.ValidCount); Assert.Equal(1, numeric.Result.MissingCount); Assert.Equal(15d, numeric.Result.PrimaryStatisticValue);
        Assert.Equal(AnalysisMethodKind.MultipleResponseSummary, Assert.Single(result.Findings, f => f.Question == "Resources used").Result.Method);
        Assert.Contains(result.Findings, f => f.Category == "Respondent characteristics");
        Assert.Contains(result.Findings, f => f.Category == "Written-response review");
        Assert.All(result.Findings.Where(f => f.Result.ChartSeries.Count > 0), f => Assert.NotEmpty(env.Charts.RenderChart(f.Result, new(f.Result.RecommendedChartType)).PngBytes));
        var restored = await Workflow(env).LoadLatestAnalysisAsync(ws.Id, q.Id);
        Assert.Equal(result.Id, restored!.Id); Assert.Equal(result.Findings.Select(f => f.Id), restored.Findings.Select(f => f.Id));
        Assert.Equal(categorical.Result.Tables[0].Rows, restored.Findings.Single(f => f.Id == categorical.Id).Result.Tables[0].Rows);
        await using var db = env.Scope.ContextFactory.CreateDbContext(); Assert.Equal(7, await db.ResearchAnalysisRuns.CountAsync());
        Assert.Empty(await db.AiUsageRecords.ToListAsync()); Assert.Equal(3, await db.QuestionnaireRespondents.CountAsync());
    }

    public class WorkflowStatisticsProbe : DispatchProxy
    {
        public IStatisticalAnalysisService Target = null!;
        public int CalculationCalls;
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == nameof(IStatisticalAnalysisService.AnalyseQuestionnairesAsync)) CalculationCalls++;
            try { return targetMethod.Invoke(Target, args); }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            { ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); throw; }
        }
    }
    private static (IStatisticalAnalysisService Service, WorkflowStatisticsProbe Probe) ProbeStatistics(TestEnv env)
    {
        var service = DispatchProxy.Create<IStatisticalAnalysisService, WorkflowStatisticsProbe>();
        var probe = (WorkflowStatisticsProbe)service; probe.Target = env.Analysis; return (service, probe);
    }

    [Fact]
    public async Task D2A_ConcurrentClicksAndServiceRecreationReuseOneCompleteAnalysisWithoutRepeatingCalculations()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901302", "Analysis identity");
        var q = await WorkflowFixture(env, ws.Id, "Business"); var (statistics, probe) = ProbeStatistics(env); var workflow = Workflow(env, statistics);
        var request = new QuestionnaireWorkflowRequest(ws.Id, q.Id);
        var results = await Task.WhenAll(workflow.AnalyseEntireQuestionnaireAsync(request), workflow.AnalyseEntireQuestionnaireAsync(request));
        Assert.Equal(results[0].Id, results[1].Id); Assert.Equal(1, probe.CalculationCalls);
        var again = await Workflow(env, statistics).AnalyseEntireQuestionnaireAsync(request);
        Assert.True(again.ReusedExistingAnalysis); Assert.Equal(results[0].Id, again.Id); Assert.Equal(1, probe.CalculationCalls);
        await using var db = env.Scope.ContextFactory.CreateDbContext(); Assert.Equal(7, await db.ResearchAnalysisRuns.CountAsync());
    }

    [Fact]
    public async Task D2A_CompleteSaveIsAtomicAndPersistenceFailureRecoversWithoutPartialFindingsOrRawDataChanges()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901303", "Atomic findings");
        var q = await WorkflowFixture(env, ws.Id, "Agriculture");
        await using (var db = env.Scope.ContextFactory.CreateDbContext())
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER SyntheticWorkflowFailure BEFORE INSERT ON ResearchAnalysisRuns WHEN NEW.Title = 'Preferred channel' BEGIN SELECT RAISE(ABORT, 'synthetic complete-run fault'); END;");
        await Assert.ThrowsAsync<DbUpdateException>(() => Workflow(env).AnalyseEntireQuestionnaireAsync(new(ws.Id, q.Id)));
        await using (var db = env.Scope.ContextFactory.CreateDbContext())
        { Assert.Empty(await db.ResearchAnalysisRuns.ToListAsync()); Assert.Equal(21, await db.QuestionnaireResponseValues.CountAsync()); await db.Database.ExecuteSqlRawAsync("DROP TRIGGER SyntheticWorkflowFailure;"); }
        Assert.Equal(6, (await Workflow(env).AnalyseEntireQuestionnaireAsync(new(ws.Id, q.Id))).Findings.Count);
    }

    [Fact]
    public async Task D2A_BulkReviewPersistsExplicitApprovalsExclusionsAndEditedInterpretationsWithoutApprovingTheAggregate()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901304", "Consolidated review");
        var q = await WorkflowFixture(env, ws.Id, "Education"); var workflow = Workflow(env); var saved = await workflow.AnalyseEntireQuestionnaireAsync(new(ws.Id, q.Id));
        var decisions = saved.Findings.Select((f, i) => new QuestionnaireFindingDecision(f.Id, i < 2 ? QuestionnaireFindingDecisionKind.Approve : QuestionnaireFindingDecisionKind.Exclude,
            i == 0 ? "Reviewed descriptive distribution; no causal or significance claim." : null)).ToArray();
        var request = new ReviewQuestionnaireWorkflowRequest(ws.Id, q.Id, saved.Id, saved.ReviewFingerprint, decisions, false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => workflow.ReviewFindingsAsync(request));
        var reviewed = await workflow.ReviewFindingsAsync(request with { LimitationsReviewed = true });
        Assert.Equal(2, reviewed.Findings.Count(f => f.IsApproved)); Assert.Equal(4, reviewed.Findings.Count(f => !f.IncludedInReport));
        Assert.Contains("Reviewed descriptive", reviewed.Findings[0].Interpretation);
        var reloaded = await Workflow(env).LoadLatestAnalysisAsync(ws.Id, q.Id); Assert.Equal(2, reloaded!.Findings.Count(f => f.IsApproved));
        await using var db = env.Scope.ContextFactory.CreateDbContext(); Assert.Equal(AnalysisFindingStatus.Completed, (await db.ResearchAnalysisRuns.SingleAsync(r => r.Id == saved.Id)).Status);
    }

    [Fact]
    public async Task D2A_ChangedResponsesRetainOldResultsButRejectOutdatedReviewAndRefreshWithANewSnapshot()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901305", "Source freshness");
        var q = await WorkflowFixture(env, ws.Id, "Marketing"); var workflow = Workflow(env); var saved = await workflow.AnalyseEntireQuestionnaireAsync(new(ws.Id, q.Id));
        var item = q.Questions[0].Id;
        await env.Questionnaires.SaveRespondentAsync(ws.Id, q.Id, new(null, "SYN-4", null, [new(item, "Online")]));
        Assert.False((await workflow.LoadLatestAnalysisAsync(ws.Id, q.Id))!.IsCurrent);
        await Assert.ThrowsAsync<InvalidOperationException>(() => workflow.ReviewFindingsAsync(new(ws.Id, q.Id, saved.Id, saved.ReviewFingerprint,
            [new(saved.Findings[0].Id, QuestionnaireFindingDecisionKind.Approve)], true)));
        var refreshed = await workflow.AnalyseEntireQuestionnaireAsync(new(ws.Id, q.Id)); Assert.NotEqual(saved.Id, refreshed.Id); Assert.Equal(4, refreshed.Dataset.ImportedResponses);
        await using var db = env.Scope.ContextFactory.CreateDbContext(); Assert.Equal(14, await db.ResearchAnalysisRuns.CountAsync());
    }

    [Fact]
    public async Task D2A_CancelledAndForeignOwnerOperationsCannotPersistOrRetrieveAnotherResearcherAnalysis()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901306", "Owned workflow");
        var q = await WorkflowFixture(env, ws.Id, "Social science"); using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Workflow(env).AnalyseEntireQuestionnaireAsync(new(ws.Id, q.Id), cancellationToken: cancellation.Token));
        await env.RegisterAndCreateWorkspaceAsync("0549901307", "Another researcher");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Workflow(env).LoadLatestAnalysisAsync(ws.Id, q.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Workflow(env).AnalyseEntireQuestionnaireAsync(new(ws.Id, q.Id)));
        await using var db = env.Scope.ContextFactory.CreateDbContext(); Assert.Empty(await db.ResearchAnalysisRuns.ToListAsync());
    }
}
