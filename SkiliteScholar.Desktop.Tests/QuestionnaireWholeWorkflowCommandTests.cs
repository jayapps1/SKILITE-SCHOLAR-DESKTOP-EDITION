using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Desktop.ViewModels.Pages;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Domain.Analysis;

namespace SkiliteScholar.Desktop.Tests;

public sealed partial class QuestionnaireManagerWorkflowTests
{
    private sealed class WholeWorkflowTransport : IDisposable
    {
        internal ManagerFixture F;
        internal QuestionnaireWorkflowSnapshot? Saved;
        internal List<QuestionnaireWorkflowRequest> Requests = [];
        internal List<ReviewQuestionnaireWorkflowRequest> Reviews = [];
        internal List<string> Routes = [];
        internal int ChartCalls;
        internal Func<QuestionnaireWorkflowRequest, CancellationToken, Task<QuestionnaireWorkflowSnapshot>>? Override;
        internal WholeWorkflowTransport()
        {
            var workflow = Proxy<IQuestionnaireWorkflowService>((method, args) => method.Name switch
            {
                nameof(IQuestionnaireWorkflowService.AnalyseEntireQuestionnaireAsync) => Analyse((QuestionnaireWorkflowRequest)args[0]!, (CancellationToken)args[2]!),
                nameof(IQuestionnaireWorkflowService.LoadLatestAnalysisAsync) => Task.FromResult(Saved),
                nameof(IQuestionnaireWorkflowService.ReviewFindingsAsync) => Review((ReviewQuestionnaireWorkflowRequest)args[0]!),
                _ => EmptyReturn(method)
            });
            var charts = Proxy<IStatisticalChartRenderer>((_, _) => { ChartCalls++; throw new InvalidOperationException("Table-only fixture must not render a chart."); });
            var navigation = Proxy<INavigationService>((method, args) => { if (method.Name == nameof(INavigationService.NavigateTo)) Routes.Add((string)args[0]!); return EmptyReturn(method); });
            F = new(workflow: workflow, workflowCharts: charts, navigation: navigation);
        }
        private async Task<QuestionnaireWorkflowSnapshot> Analyse(QuestionnaireWorkflowRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            if (Override is not null) return await Override(request, ct);
            if (Saved is not null) return Saved with { ReusedExistingAnalysis = true };
            var batch = await F.Analyse(new(request.WorkspaceId, [request.QuestionnaireId]));
            var dataset = batch.Questionnaires.Single(); var original = dataset.Results.Single();
            var result = original with { Tables = [new("Saved distribution", ["Option", "Frequency", "Percent"], [["Available", "2", "100.0%"]], "Synthetic transport fixture; real calculations covered by integration tests.")] };
            var finding = new QuestionnaireWorkflowFinding(Guid.NewGuid(), original.QuestionIds.Single(), "Questionnaire result", "Question-by-question results",
                result, "Two valid observations; descriptive evidence only.", AnalysisFindingStatus.Completed, true, [], []);
            return Saved = new(Guid.NewGuid(), request.WorkspaceId, request.QuestionnaireId, dataset.QuestionnaireTitle, dataset.DatasetRevision, dataset.DatasetRevision,
                true, false, false, false, "synthetic-source-review", dataset with { Results = [result] }, [finding], [], ["Independent submissions; no unique-person claim."], DateTime.UtcNow);
        }
        private Task<QuestionnaireWorkflowSnapshot> Review(ReviewQuestionnaireWorkflowRequest request)
        {
            Reviews.Add(request);
            Saved = Saved! with { Findings = Saved!.Findings.Select(f => request.Decisions.FirstOrDefault(d => d.FindingId == f.Id) is { } d
                ? f with { Interpretation = d.EditedInterpretation ?? f.Interpretation, Status = d.Decision == QuestionnaireFindingDecisionKind.Approve ? AnalysisFindingStatus.ApprovedFinding : AnalysisFindingStatus.DraftInterpretation,
                    IncludedInReport = d.Decision != QuestionnaireFindingDecisionKind.Exclude } : f).ToArray() };
            return Task.FromResult(Saved);
        }
        public void Dispose() => F.Dispose();
    }

    [Fact]
    public Task D2A_OneClickCommandBypassesAdvancedScopeAutomaticallyDisplaysSavedTablesAndDoesNotRenderATableOnlyChart() => OnDispatcher(async () =>
    {
        using var t = new WholeWorkflowTransport(); await t.F.Vm.ActivateAsync();
        await t.F.Vm.OpenManagerAnalysisCommand.ExecuteAsync(t.F.Vm.ManagerCards.Single());
        t.F.Vm.SelectedManagerAnalysisScope = t.F.Vm.ManagerAnalysisScopes.Single(c => c.Value == QuestionnaireAnalysisScope.Objective);
        Assert.Null(t.F.Vm.ManagerAnalysisObjective);
        await t.F.Vm.AnalyseWholeActiveQuestionnaireCommand.ExecuteAsync(null);
        Assert.Equal(t.F.First.Id, Assert.Single(t.Requests).QuestionnaireId); Assert.Equal(3, t.F.Vm.ManagerArea);
        var row = Assert.Single(t.F.Vm.WholeWorkflowFindings);
        Assert.Equal("2", row.Tables[0].Rows[0][1]); Assert.Equal(0, t.ChartCalls); Assert.NotNull(t.F.Vm.CompleteQuestionnaireAnalysis);
        Assert.Empty(t.F.AnalysisRequests); Assert.Equal(0, t.F.GeneratedCalls); Assert.Equal(0, t.F.SavedFindingCalls);
    });

    [Fact]
    public Task D2A_ConsolidatedApprovalCommandRequiresReviewConfirmationAndSendsEditedInterpretationWithExplicitDecisions() => OnDispatcher(async () =>
    {
        using var t = new WholeWorkflowTransport(); await t.F.Vm.ActivateAsync();
        await t.F.Vm.AnalyseEntireManagedQuestionnaireCommand.ExecuteAsync(t.F.Vm.ManagerCards.Single());
        Assert.False(t.F.Vm.CanApproveWholeFindings); Assert.Empty(t.Reviews);
        var row = Assert.Single(t.F.Vm.WholeWorkflowFindings); row.Interpretation = "Researcher-reviewed descriptive interpretation.";
        row.IsSelected = false; t.F.Vm.WholeWorkflowReviewConfirmed = true; Assert.False(t.F.Vm.CanApproveWholeFindings);
        row.IsSelected = true; Assert.True(t.F.Vm.CanApproveWholeFindings);
        await t.F.Vm.ApproveWholeFindingsCommand.ExecuteAsync(null);
        var review = Assert.Single(t.Reviews); Assert.True(review.LimitationsReviewed);
        Assert.Equal(QuestionnaireFindingDecisionKind.Approve, Assert.Single(review.Decisions).Decision);
        Assert.Equal("Researcher-reviewed descriptive interpretation.", review.Decisions[0].EditedInterpretation);
        Assert.True(Assert.Single(t.F.Vm.WholeWorkflowFindings).Finding.IsApproved); Assert.Equal(0, t.F.GeneratedCalls);
    });

    [Fact]
    public Task D2A_WholeAnalysisFailureRetainsPriorSavedPresentationAndAllowsAnExplicitRetry() => OnDispatcher(async () =>
    {
        using var t = new WholeWorkflowTransport(); await t.F.Vm.ActivateAsync();
        await t.F.Vm.AnalyseEntireManagedQuestionnaireCommand.ExecuteAsync(t.F.Vm.ManagerCards.Single());
        var before = t.F.Vm.CompleteQuestionnaireAnalysis;
        t.Override = (_, _) => throw new InvalidOperationException("Synthetic persistence failure");
        await t.F.Vm.AnalyseWholeActiveQuestionnaireCommand.ExecuteAsync(null);
        Assert.Same(before, t.F.Vm.CompleteQuestionnaireAnalysis); Assert.Single(t.F.Vm.WholeWorkflowFindings);
        t.Override = null; await t.F.Vm.AnalyseWholeActiveQuestionnaireCommand.ExecuteAsync(null);
        Assert.True(t.F.Vm.CompleteQuestionnaireAnalysis!.ReusedExistingAnalysis); Assert.Equal(0, t.F.GeneratedCalls);
    });

    [Fact]
    public Task D2A_CancelWholeAnalysisKeepsThePreviousResultAndDoesNotApproveAnything() => OnDispatcher(async () =>
    {
        using var t = new WholeWorkflowTransport(); await t.F.Vm.ActivateAsync();
        await t.F.Vm.AnalyseEntireManagedQuestionnaireCommand.ExecuteAsync(t.F.Vm.ManagerCards.Single()); var previous = t.F.Vm.CompleteQuestionnaireAnalysis;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        t.Override = async (_, ct) => { entered.SetResult(); await Task.Delay(Timeout.Infinite, ct); return t.Saved!; };
        var pending = t.F.Vm.AnalyseWholeActiveQuestionnaireCommand.ExecuteAsync(null); await entered.Task;
        t.F.Vm.CancelWholeQuestionnaireAnalysisCommand.Execute(null); await pending;
        Assert.Same(previous, t.F.Vm.CompleteQuestionnaireAnalysis); Assert.Empty(t.Reviews); Assert.Contains("cancelled", t.F.Vm.WholeWorkflowStatus);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task D2A_LateWholeAnalysisCannotPopulateAnotherWorkspaceOrResearcher(bool switchProfile) => OnDispatcher(async () =>
    {
        using var t = new WholeWorkflowTransport(); await t.F.Vm.ActivateAsync();
        await t.F.Vm.AnalyseEntireManagedQuestionnaireCommand.ExecuteAsync(t.F.Vm.ManagerCards.Single()); var old = t.Saved!;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var delayed = new TaskCompletionSource<QuestionnaireWorkflowSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        t.Override = (_, _) => { entered.SetResult(); return delayed.Task; };
        var pending = t.F.Vm.AnalyseWholeActiveQuestionnaireCommand.ExecuteAsync(null); await entered.Task;
        var owner = switchProfile ? Guid.NewGuid() : t.F.Owner; var workspace = Guid.NewGuid(); t.F.WorkspaceOwners[workspace] = owner;
        t.F.Context.SetAvailableForResearcher(owner, [new(workspace, "New context", owner)]); t.F.Context.Select(workspace);
        delayed.SetResult(old); await pending; await Eventually(() => !t.F.Vm.IsBusy);
        Assert.Null(t.F.Vm.CompleteQuestionnaireAnalysis); Assert.Empty(t.F.Vm.WholeWorkflowFindings); Assert.Empty(t.Reviews); Assert.Equal(0, t.F.GeneratedCalls);
    });

    [Fact]
    public Task D2A_WriterHandoffOpensOneOwnedAnalysisAndReturnsTheOriginalSectionWithoutAWritingRequest() => OnDispatcher(async () =>
    {
        using var t = new WholeWorkflowTransport(); var section = Guid.NewGuid();
        var ticket = new WriterQuestionnaireHandoff(Guid.NewGuid(), t.F.Workspace, t.F.Owner, section, 7, t.F.First.Id, true);
        t.F.AnalysisNavigation.PrepareWriterQuestionnaireHandoff(ticket); await t.F.Vm.ActivateAsync();
        Assert.Single(t.Requests); Assert.NotNull(t.F.Vm.CompleteQuestionnaireAnalysis); Assert.Equal(3, t.F.Vm.ManagerArea);
        t.F.Vm.ReturnToWriterFromFindingsCommand.Execute(null);
        Assert.Contains(AppRoutes.ResearchWriter, t.Routes);
        var returned = t.F.AnalysisNavigation.ConsumeWriterReturn(t.F.Workspace, t.F.Owner);
        Assert.Equal(section, returned!.WriterSectionId); Assert.Equal(7, returned.WriterSectionVersion); Assert.Equal(0, t.F.GeneratedCalls);
    });
}
