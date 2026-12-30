using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.ResearchStarter;

namespace SkiliteScholar.Desktop.Tests;

public sealed partial class QuestionnaireManagerWorkflowTests
{
    private static object SharedStarter(Guid objective, Guid question) => new
    {
        Objectives = new[] { new { Id = objective, Statement = "Approved shared research objective", DisplayOrder = 0 } },
        Questions = new[] { new { Id = question, QuestionText = "Approved shared research question?", DisplayOrder = 0, RelatedObjectiveIds = new[] { objective } } }
    };

    [Fact]
    public Task D2_CommittedResearchRefreshesManagerTargetsRelationshipsAndSavedPlanningWithoutPaidCalls() => OnDispatcher(async () =>
    {
        var changes = new ResearchContextChanges(); using var f = new ManagerFixture(approvedPlan: true, changes: changes);
        await f.Vm.ActivateAsync(); Assert.Empty(f.Vm.AvailableObjectives); Assert.Empty(f.Vm.AvailableResearchQuestions);
        var objective = Guid.NewGuid(); var question = Guid.NewGuid(); f.StarterData = SharedStarter(objective, question);
        f.Relationships[f.First.Id] = new(["Approved shared research objective"], ["Approved shared research question?"], ["Documented construct"], [], 1, 0, 0, 0, true);
        var reads = f.ContextReadCalls; changes.Publish(new(f.Workspace, f.Owner, 2));
        await Eventually(() => f.Vm.AvailableObjectives.Count == 1 && f.Vm.ManagerCards.Single().Item.Relationships.Objectives.Count == 1 && !f.Vm.IsBusy);
        Assert.Equal(objective, f.Vm.AvailableObjectives.Single().Id); Assert.Equal(question, f.Vm.AvailableResearchQuestions.Single().Id);
        Assert.True(f.ContextReadCalls > reads); Assert.Single(f.Vm.QuestionnaireGenerationPlans);
        Assert.Equal(0, f.GeneratedCalls); Assert.Equal(0, f.MappingMutationCalls); Assert.Empty(f.AnalysisRequests);
    });

    [Fact]
    public Task D2_ForeignOwnerAndWorkspaceNotificationsCannotRefreshPrivateManagerContext() => OnDispatcher(async () =>
    {
        var changes = new ResearchContextChanges(); using var f = new ManagerFixture(changes: changes); await f.Vm.ActivateAsync();
        f.StarterData = SharedStarter(Guid.NewGuid(), Guid.NewGuid());
        changes.Publish(new(Guid.NewGuid(), f.Owner, 2)); changes.Publish(new(f.Workspace, Guid.NewGuid(), 3));
        await Task.Delay(35); Assert.Empty(f.Vm.AvailableObjectives); Assert.Empty(f.Vm.AvailableResearchQuestions);
        changes.Publish(new(f.Workspace, f.Owner, 4)); await Eventually(() => f.Vm.AvailableObjectives.Count == 1);
        Assert.Equal(f.Workspace, f.Vm.ActiveQuestionnaire!.WorkspaceId); Assert.Equal(0, f.GeneratedCalls);
    });

    [Fact]
    public Task D2_AnalysisSelectorRefreshPreservesTheActualCalculatedResultWithoutRerunningStatistics() => OnDispatcher(async () =>
    {
        var changes = new ResearchContextChanges(); using var f = new ManagerFixture(changes: changes); await f.Vm.ActivateAsync();
        await f.Vm.OpenManagerAnalysisCommand.ExecuteAsync(f.Vm.ManagerCards.Single()); await f.Vm.AnalyseManagedQuestionnaireCommand.ExecuteAsync(null);
        var result = f.Vm.ManagerAnalysisResults.Single(); f.Vm.ReviewManagerCalculatedResultCommand.Execute(result);
        using var analysis = AnalysisForReview(f, () => throw new InvalidOperationException("No chart requested"), changes);
        await analysis.ActivateAsync(); Assert.Same(result, analysis.ActiveResult);
        var objective = Guid.NewGuid(); var question = Guid.NewGuid(); f.StarterData = SharedStarter(objective, question);
        changes.Publish(new(f.Workspace, f.Owner, 2));
        await Eventually(() => analysis.AnalysisObjectives.Count == 1 && analysis.AnalysisResearchQuestions.Count == 1);
        Assert.Equal(objective, analysis.AnalysisObjectives.Single().Id); Assert.Equal(question, analysis.AnalysisResearchQuestions.Single().Id);
        Assert.Same(result, analysis.ActiveResult); Assert.Single(f.AnalysisRequests); Assert.Equal(0, f.SavedFindingCalls); Assert.Equal(0, f.GeneratedCalls);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task D2_LateResearchContextRefreshCannotPopulateAnotherWorkspaceOrResearcher(bool switchProfile) => OnDispatcher(async () =>
    {
        var changes = new ResearchContextChanges(); using var f = new ManagerFixture(changes: changes); await f.Vm.ActivateAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = new TaskCompletionSource<ResearchStarterDto?>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.StarterReadOverride = workspace => { if (workspace != f.Workspace) return Task.FromResult<ResearchStarterDto?>(null); entered.TrySetResult(); return delayed.Task; };
        changes.Publish(new(f.Workspace, f.Owner, 2)); await entered.Task;
        var nextWorkspace = Guid.NewGuid(); var nextOwner = switchProfile ? Guid.NewGuid() : f.Owner;
        f.WorkspaceOwners[nextWorkspace] = nextOwner;
        f.Context.SetAvailableForResearcher(nextOwner, [new(nextWorkspace, "Next owned workspace", nextOwner)]); f.Context.Select(nextWorkspace);
        delayed.SetResult(Dto<ResearchStarterDto>(SharedStarter(Guid.NewGuid(), Guid.NewGuid())));
        await Eventually(() => f.Vm.ActiveQuestionnaire is null && !f.Vm.IsBusy);
        Assert.Empty(f.Vm.AvailableObjectives); Assert.Empty(f.Vm.AvailableResearchQuestions); Assert.Empty(f.Vm.ManagerCards);
        Assert.Equal(0, f.GeneratedCalls); Assert.Empty(f.AnalysisRequests);
    });

    [Fact]
    public Task D2_ResearchRefreshWaitsForCurrentAnalysisAndRetainsItsCompletedResult() => OnDispatcher(async () =>
    {
        var changes = new ResearchContextChanges(); using var f = new ManagerFixture(changes: changes); await f.Vm.ActivateAsync();
        await f.Vm.OpenManagerAnalysisCommand.ExecuteAsync(f.Vm.ManagerCards.Single());
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.AnalysisOverride = async (request, _, _) => { entered.SetResult(); await release.Task; return await f.Analyse(request); };
        var pending = f.Vm.AnalyseManagedQuestionnaireCommand.ExecuteAsync(null); await entered.Task;
        f.StarterData = SharedStarter(Guid.NewGuid(), Guid.NewGuid()); changes.Publish(new(f.Workspace, f.Owner, 2));
        await Task.Delay(25); Assert.Empty(f.Vm.AvailableObjectives); release.SetResult(); await pending;
        await Eventually(() => f.Vm.AvailableObjectives.Count == 1); Assert.Single(f.Vm.ManagerAnalysisResults); Assert.Single(f.AnalysisRequests);
    });
}
