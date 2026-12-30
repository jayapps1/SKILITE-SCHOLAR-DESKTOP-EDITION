using System.Reflection;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Desktop.ViewModels.Pages;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Infrastructure.Analysis;

namespace SkiliteScholar.Desktop.Tests;

public sealed partial class QuestionnaireManagerWorkflowTests
{
    [Fact]
    public Task ManagerLoadsWorkspaceCountsAndIndependentLifecycleStatesFromActualProjectionTransport() => OnDispatcher(async () =>
    {
        using var f = new ManagerFixture(DatasetSourceType.GoogleForms);
        var approved = f.AddInstrument("Approved independent instrument", 0) with { InstrumentApproval = InstrumentApprovalState.Approved };
        f.Details[approved.Id] = approved;
        var draft = f.AddInstrument("Draft needing review", 0); f.RequiresReview.Add(draft.Id);
        f.Findings[f.First.Id] = [new(Guid.NewGuid(), f.First.Id, "Saved calculated finding", "Approved finding", true, true, false, true, ["Approved findings", "Report readiness"], DateTime.UtcNow)];
        await f.Vm.ActivateAsync();
        Assert.Null(f.Vm.ErrorMessage); Assert.Equal(3, f.Vm.TotalQuestionnairesCount); Assert.Equal(3, f.Vm.ManagerCards.Count);
        Assert.Equal(1, f.Vm.ManagerApprovedCount); Assert.Equal(1, f.Vm.ManagerPublishedCount); Assert.Equal(2, f.Vm.ManagerImportedCount);
        Assert.Equal(0, f.Vm.ManagerAwaitingAnalysisCount); Assert.Equal(1, f.Vm.ManagerFindingCount); Assert.Equal(1, f.Vm.ManagerAttentionCount);
        var google = f.Vm.ManagerCards.Single(c => c.Item.Id == f.First.Id).Item;
        Assert.Equal("Google Forms", google.Source); Assert.Equal("Published", google.PublicationLabel); Assert.Equal("Collection closed", google.CollectionLabel);
        Assert.Equal("Not synchronized", google.SynchronizationLabel); Assert.Contains("saved analysis", google.AnalysisLabel);
        var transient = new GooglePublicationDto(Guid.NewGuid(), google.Id, 1, "synthetic-form", null, null, "fixture@example.invalid", false,
            GooglePublicationState.ResourceCreated, GoogleCollectionState.Unknown, GoogleSynchronizationState.ChangesDetected, GoogleSpreadsheetMode.None, null, null, null, 1);
        Assert.Contains("verification", transient.PublicationLabel); Assert.DoesNotContain("ResourceCreated", transient.PublicationLabel);
        Assert.Contains("review", transient.SynchronizationLabel); Assert.DoesNotContain("ChangesDetected", transient.SynchronizationLabel);
        Assert.Equal("View Responses", google.PrimaryAction); Assert.Equal("Publish", f.Vm.ManagerCards.Single(c => c.Item.Id == approved.Id).Item.PrimaryAction);
        Assert.Equal("Edit", f.Vm.ManagerCards.Single(c => c.Item.Id == draft.Id).Item.PrimaryAction);
        Assert.Equal(0, f.GeneratedCalls); Assert.Empty(f.AnalysisRequests);
    });

    [Theory]
    [InlineData("Manual")]
    [InlineData("AI")]
    [InlineData("Import")]
    [InlineData("GoogleForms")]
    [InlineData("Document")]
    [InlineData("Plan")]
    [InlineData("Duplicate")]
    public Task CreationChooserRoutesExistingWorkflowsWithoutGeneratingOrSavingAnything(string mode) => OnDispatcher(async () =>
    {
        using var f = new ManagerFixture(); await f.Vm.ActivateAsync();
        await f.Vm.ShowCreateQuestionnaireCommand.ExecuteAsync(null); Assert.True(f.Vm.IsCreationChooserOpen);
        Assert.Contains("Manual", f.Vm.ManagerContextMessage);
        await f.Vm.ChooseQuestionnaireCreationCommand.ExecuteAsync(mode);
        Assert.Equal(0, f.Vm.ManagerArea); Assert.False(f.Vm.IsCreationChooserOpen); Assert.Equal(mode, f.Vm.QuestionnaireCreationMode);
        Assert.Equal(mode == "AI", f.Vm.IsCreationGenerationVisible); Assert.Equal(mode == "Document", f.Vm.IsCreationDocumentVisible);
        Assert.Equal(mode == "Duplicate", f.Vm.IsCreationDuplicateVisible);
        if (mode is "Manual" or "Plan") { Assert.True(f.Vm.IsAddDataPanelOpen); Assert.Equal("Manual", f.Vm.ActiveAddDataFlow); }
        if (mode == "GoogleForms") Assert.Equal("GoogleForms", f.Vm.ActiveAddDataFlow);
        Assert.Equal(0, f.CreatedCalls); Assert.Equal(0, f.DuplicateCalls); Assert.Equal(0, f.GeneratedCalls); Assert.Empty(f.AnalysisRequests);
    });

    [Fact]
    public Task ManualCreationAndIndependentDuplicationUseCanonicalCommandsAndOpenTheEditor() => OnDispatcher(async () =>
    {
        using var f = new ManagerFixture(); await f.Vm.ActivateAsync();
        await f.Vm.ChooseQuestionnaireCreationCommand.ExecuteAsync("Manual"); f.Vm.NewQuestionnaireTitle = "New manual instrument";
        await f.Vm.CreateQuestionnaireCommand.ExecuteAsync(null);
        Assert.Equal(1, f.CreatedCalls); Assert.Equal("New manual instrument", f.Vm.ActiveQuestionnaire!.Title);
        Assert.True(f.Vm.IsBuilderSubMode); Assert.False(f.Vm.IsAddDataPanelOpen); Assert.Equal("Choose", f.Vm.QuestionnaireCreationMode);
        await f.Vm.ChooseQuestionnaireCreationCommand.ExecuteAsync("Duplicate"); var source = f.Vm.ActiveQuestionnaire.Id;
        f.Vm.ManagerDuplicateTitle = "Independent draft copy"; await f.Vm.DuplicateManagedQuestionnaireCommand.ExecuteAsync(null);
        Assert.Equal(1, f.DuplicateCalls); Assert.Equal(source, f.LastDuplicateSource); Assert.NotEqual(source, f.Vm.ActiveQuestionnaire.Id);
        Assert.Equal("Independent draft copy", f.Vm.ActiveQuestionnaire.Title); Assert.Empty(f.Vm.ActiveQuestionnaire.Respondents);
        Assert.True(f.Vm.IsBuilderSubMode); Assert.Equal(0, f.GeneratedCalls);
    });

    [Fact]
    public Task ResponseActionsSwitchFromManualEntryToExternalViewingWithoutReusingTheEntryMode() => OnDispatcher(async () =>
    {
        using var f = new ManagerFixture(); var manual = f.AddInstrument("Empty manual instrument", 0);
        await f.Vm.ActivateAsync(); var localCard = f.Vm.ManagerCards.Single(c => c.Item.Id == manual.Id);
        await f.Vm.OpenManagerResponsesCommand.ExecuteAsync(localCard);
        Assert.True(f.Vm.IsManagerResponses); Assert.True(f.Vm.IsEntrySubMode); Assert.True(f.Vm.IsQuestionnairesNav);
        var existing = f.Vm.ManagerCards.Single(c => c.Item.Id == f.First.Id);
        await f.Vm.OpenManagerPrimaryCommand.ExecuteAsync(existing);
        Assert.True(f.Vm.IsManagerResponses); Assert.False(f.Vm.IsEntrySubMode); Assert.True(f.Vm.IsDatasetsNav);
        Assert.Equal(2, f.Vm.Respondents.Count); Assert.Equal(0, f.CreatedCalls);
    });

    [Fact]
    public Task ApprovedInstrumentPublicationActionOpensExistingReviewPanelWithoutPublishing() => OnDispatcher(async () =>
    {
        using var f = new ManagerFixture(responses: 0); f.Details[f.First.Id] = f.First with { InstrumentApproval = InstrumentApprovalState.Approved };
        await f.Vm.ActivateAsync(); await f.Vm.OpenManagerPrimaryCommand.ExecuteAsync(f.Vm.ManagerCards.Single());
        Assert.True(f.Vm.IsBuilderSubMode); Assert.True(f.Vm.IsGooglePublicationPanelExpanded); Assert.False(f.Vm.ExternalGoogleActionsAuthorized);
        Assert.Equal(0, f.ExternalWriteCalls); Assert.Equal(0, f.GeneratedCalls);
    });

    [Fact]
    public Task MappingTableLoadsAll37SavedRowsAndFiltersWithoutAutogeneratingOrReclassifying() => OnDispatcher(async () =>
    {
        using var f = new ManagerFixture(responses: 0);
        var questions = Enumerable.Range(0, 37).Select(i => ManagerFixture.Question(i, i < 34 ? QuestionnaireFieldRole.ResearchItem : i < 36 ? QuestionnaireFieldRole.Demographic : QuestionnaireFieldRole.Administrative)
            with { MappingStatus = i == 0 ? QuestionnaireMappingStatus.RequiresReview : QuestionnaireMappingStatus.Unmapped }).ToArray();
        f.Details[f.First.Id] = f.First with { Questions = questions };
        await f.Vm.ActivateAsync(); Assert.Equal(37, f.Vm.MappingReviewRows.Count); Assert.Equal(37, f.Vm.MappingReviewView.Cast<object>().Count());
        Assert.Contains("Research items: 34", f.Vm.ClassificationSummary); Assert.Contains("Demographic: 2", f.Vm.ClassificationSummary); Assert.Contains("Administrative: 1", f.Vm.ClassificationSummary);
        Assert.Contains("Approved/manual: 0", f.Vm.ClassificationSummary); Assert.Contains("Requires review: 1", f.Vm.ClassificationSummary);
        f.Vm.OnlyRequiresReview = true; Assert.Single(f.Vm.MappingReviewView.Cast<QuestionnaireMappingReviewRow>());
        f.Vm.OnlyRequiresReview = false; f.Vm.MappingSearch = "Item 36"; Assert.Single(f.Vm.MappingReviewView.Cast<QuestionnaireMappingReviewRow>());
        f.Vm.MappingSearch = ""; f.Vm.OnlyUnmapped = true; Assert.Equal(36, f.Vm.MappingReviewView.Cast<object>().Count());
        Assert.Equal("Administrative field", f.Vm.MappingReviewRows.Last().FieldRoleLabel);
        Assert.DoesNotContain("ResearchItem", string.Join(" ", f.Vm.MappingReviewRows.Select(r => r.FieldRoleLabel)));
        Assert.Equal(0, f.MappingMutationCalls); Assert.Equal(0, f.GeneratedCalls);
    });

    [Fact]
    public Task SavedRelationshipsResolveExistingTargetsWithoutManualRelinkingOrSuggestions() => OnDispatcher(async () =>
    {
        using var f = new ManagerFixture(); var objective = Guid.NewGuid(); var question = Guid.NewGuid();
        var item = f.First.Questions[0];
        f.Details[f.First.Id] = f.First with { Questions = [item with { MappingStatus = QuestionnaireMappingStatus.Manual,
            Mappings = [new(Guid.NewGuid(), item.Id, objective, question, null, "Reviewed relationship")] }, f.First.Questions[1]] };
        f.StarterData = new { Objectives = new[] { new { Id = objective, Statement = "Review documented support practices" } }, Questions = new[] { new { Id = question, QuestionText = "How is support experienced?" } } };
        f.Relationships[f.First.Id] = new(["Review documented support practices"], ["How is support experienced?"], ["Support experience"], ["Research findings"], 1, 0, 0, 1, true);
        await f.Vm.ActivateAsync();
        Assert.Contains("Review documented support practices", f.Vm.MappingReviewRows[0].Suggestion.ObjectiveLabels);
        Assert.Contains("How is support experienced?", f.Vm.MappingReviewRows[0].Suggestion.ResearchQuestionLabels);
        await f.Vm.OpenManagerRelationshipsCommand.ExecuteAsync(f.Vm.ManagerCards.Single());
        Assert.True(f.Vm.IsManagerRelationshipsExpanded); Assert.Equal(0, f.Vm.ManagerArea);
        Assert.Contains("Support experience", f.Vm.SelectedManagerCard!.Item.Relationships.ConstructsDescription);
        Assert.Contains("Research findings", f.Vm.SelectedManagerCard.Item.Relationships.ReportSectionsDescription);
        Assert.Equal(0, f.MappingMutationCalls); Assert.Equal(0, f.GeneratedCalls);
    });

    [Fact]
    public Task ApprovedPlanContextIsReadAndPrefilledWithoutProviderOrAiGeneration() => OnDispatcher(async () =>
    {
        using var f = new ManagerFixture(approvedPlan: true); await f.Vm.ActivateAsync();
        await f.Vm.ShowCreateQuestionnaireCommand.ExecuteAsync(null);
        Assert.Equal(1, f.ContextReadCalls); Assert.Single(f.Vm.QuestionnaireGenerationPlans); Assert.NotNull(f.Vm.SelectedManualInstrumentPlan);
        await f.Vm.ChooseQuestionnaireCreationCommand.ExecuteAsync("AI");
        Assert.Equal("Approved pilot questionnaire", f.Vm.GenerationTitle); Assert.Equal("Approved population", f.Vm.GenerationPopulation);
        Assert.Equal("Approved purpose", f.Vm.GenerationPurpose); Assert.Equal("Pilot", f.Vm.GenerationStage);
        Assert.Equal(0, f.GeneratedCalls); Assert.Equal(0, f.CreatedCalls); Assert.False(f.Vm.GenerationTransmissionApproved);
        f.Vm.GenerationPurpose = "Researcher edited purpose";
        await f.Vm.ChooseQuestionnaireCreationCommand.ExecuteAsync("AI"); Assert.Equal("Researcher edited purpose", f.Vm.GenerationPurpose);
    });

    [Fact]
    public Task MissingProviderRetainsSavedContextAndExplainsAvailableCreationOptions() => OnDispatcher(async () =>
    {
        using var f = new ManagerFixture(approvedPlan: true, routingWithoutProfile: true); await f.Vm.ActivateAsync();
        await f.Vm.ShowCreateQuestionnaireCommand.ExecuteAsync(null); await f.Vm.ChooseQuestionnaireCreationCommand.ExecuteAsync("AI");
        Assert.Null(f.Vm.ErrorMessage); Assert.Contains("Saved research context", f.Vm.GenerationContextPreview);
        Assert.Contains("Settings", f.Vm.GenerationContextPreview); Assert.Contains("Manual creation", f.Vm.GenerationContextPreview);
        Assert.Single(f.Vm.QuestionnaireGenerationPlans); Assert.Equal("Approved population", f.Vm.GenerationPopulation);
        Assert.False(f.Vm.GenerationTransmissionApproved); Assert.Equal(0, f.GeneratedCalls); Assert.Equal(0, f.CreatedCalls);
    });

    [Fact]
    public Task SynchronizeCardUsesExistingOwnedFullReconciliationCommandAndRefreshesCounts() => OnDispatcher(async () =>
    {
        using var f = new ManagerFixture(DatasetSourceType.GoogleForms); await f.Vm.ActivateAsync();
        await f.Vm.SyncManagerQuestionnaireCommand.ExecuteAsync(f.Vm.ManagerCards.Single());
        Assert.Null(f.Vm.ErrorMessage); var request = Assert.Single(f.SyncRequests);
        Assert.Equal(f.Workspace, request.Workspace); Assert.Equal(f.First.Id, request.Questionnaire); Assert.True(request.Full);
        Assert.Equal(2, f.Vm.ManagerCards.Single().Item.Responses.Recorded); Assert.Equal(0, f.ExternalWriteCalls); Assert.Equal(0, f.GeneratedCalls);
    });

    [Fact]
    public Task EmptyAnalysisAndZeroMatchFiltersExplainNextActionsAndDoNotExecuteAnalysis() => OnDispatcher(async () =>
    {
        using var f = new ManagerFixture(responses: 0); await f.Vm.ActivateAsync(); await f.Vm.OpenManagerAnalysisCommand.ExecuteAsync(f.Vm.ManagerCards.Single());
        Assert.Contains("Collect or import", f.Vm.ManagerAnalysisAvailabilityMessage); Assert.False(f.Vm.AnalyseManagedQuestionnaireCommand.CanExecute(null));
        await f.Vm.AnalyseManagedQuestionnaireCommand.ExecuteAsync(null); Assert.Empty(f.AnalysisRequests);
        f.Vm.SelectedReviewRow = f.Vm.MappingReviewRows[0]; f.Vm.MappingSearch = "No synthetic field matches this";
        Assert.Empty(f.Vm.MappingReviewView.Cast<object>()); Assert.Null(f.Vm.SelectedReviewRow); Assert.Contains("clear filters", f.Vm.MappingFilterSummary);
        f.Vm.ClearMappingFiltersCommand.Execute(null); Assert.Equal(2, f.Vm.MappingReviewView.Cast<object>().Count());
    });

    [Fact]
    public Task AnalysisCancellationRetainsPreviousResultsAndRetryUsesTheSameCanonicalEngine() => OnDispatcher(async () =>
    {
        using var f = new ManagerFixture(); await f.Vm.ActivateAsync(); await f.Vm.OpenManagerAnalysisCommand.ExecuteAsync(f.Vm.ManagerCards.Single());
        await f.Vm.AnalyseManagedQuestionnaireCommand.ExecuteAsync(null); var previous = Assert.Single(f.Vm.ManagerAnalysisResults);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.AnalysisOverride = async (_, _, ct) => { entered.SetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, ct); return null!; };
        var pending = f.Vm.AnalyseManagedQuestionnaireCommand.ExecuteAsync(null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        f.Vm.CancelManagerOperationCommand.Execute(null); await pending;
        Assert.Same(previous, Assert.Single(f.Vm.ManagerAnalysisResults)); Assert.Contains("cancelled", f.Vm.ManagerAnalysisStatus);
        f.AnalysisOverride = null; await f.Vm.AnalyseManagedQuestionnaireCommand.ExecuteAsync(null);
        Assert.Single(f.Vm.ManagerAnalysisResults); Assert.Equal(3, f.AnalysisRequests.Count); Assert.Equal(0, f.SavedFindingCalls); Assert.Equal(0, f.GeneratedCalls);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ReviewHandoffOpensExactOwnedCalculatedOrSavedResultWithoutInventingAChart(bool saved) => OnDispatcher(async () =>
    {
        using var f = new ManagerFixture(); await f.Vm.ActivateAsync(); await f.Vm.OpenManagerAnalysisCommand.ExecuteAsync(f.Vm.ManagerCards.Single());
        await f.Vm.AnalyseManagedQuestionnaireCommand.ExecuteAsync(null); var result = Assert.Single(f.Vm.ManagerAnalysisResults);
        if (saved)
        {
            var id = Guid.NewGuid();
            f.SavedRuns.Add(new(id, f.Workspace, f.First.Id, f.First.Title, 1, 1, false, "Saved result without chart data", result.Method,
                SkiliteScholar.Domain.Analysis.AnalysisFindingStatus.ApprovedFinding, result, null, null, [], [], DateTime.UtcNow, DateTime.UtcNow));
            f.Findings[f.First.Id] = [new(id, f.First.Id, "Saved result without chart data", "Approved finding", true, true, false, true, ["Approved findings"], DateTime.UtcNow)];
            await f.Vm.RefreshQuestionnaireManagerCommand.ExecuteAsync(null);
            f.Vm.ReviewManagerFindingCommand.Execute(f.Vm.ManagerCards.Single().Item.Findings.Single());
        }
        else f.Vm.ReviewManagerCalculatedResultCommand.Execute(result);
        var renderCalls = 0;
        using var analysis = AnalysisForReview(f, () => renderCalls++);
        await analysis.ActivateAsync();
        Assert.Null(analysis.ErrorMessage); Assert.Same(result, analysis.ActiveResult); Assert.Equal(0, renderCalls);
        Assert.Equal(1, analysis.ActiveTabIndex); Assert.Null(f.AnalysisNavigation.ConsumeManagerRequest());
        Assert.Single(f.AnalysisRequests); Assert.Equal(0, f.SavedFindingCalls); Assert.Equal(0, f.GeneratedCalls);
    });

    [Fact]
    public Task ReviewHandoffRejectsForeignResearcherContextEvenWithAKnownQuestionnaireIdentity() => OnDispatcher(async () =>
    {
        using var f = new ManagerFixture(); await f.Vm.ActivateAsync();
        f.AnalysisNavigation.PrepareManagerRequest(new(f.Workspace, Guid.NewGuid(), f.First.Id, IncludeSimulated: true));
        using var analysis = AnalysisForReview(f, () => throw new InvalidOperationException("No result should render"));
        await analysis.ActivateAsync(); Assert.Null(analysis.ActiveResult); Assert.False(analysis.IncludeSimulatedData);
        Assert.Empty(f.AnalysisRequests); Assert.Equal(0, f.SavedFindingCalls);
    });

    [Fact]
    public Task SynchronousLocalProjectionRunsOffTheDispatcherAndDoesNotFreezeNavigation() => OnDispatcher(async () =>
    {
        using var f = new ManagerFixture(); await f.Vm.ActivateAsync(); var uiThread = Environment.CurrentManagedThreadId;
        using var gate = new ManualResetEventSlim(); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var serviceThread = 0;
        f.LoadOverride = (ws, include, ct) => { serviceThread = Environment.CurrentManagedThreadId; entered.SetResult(); gate.Wait(ct); return Task.FromResult(f.Snapshot(ws, include)); };
        var pending = f.Vm.RefreshQuestionnaireManagerCommand.ExecuteAsync(null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var responsive = false;
        try { await Dispatcher.CurrentDispatcher.InvokeAsync(() => responsive = true); }
        finally { gate.Set(); }
        await pending; Assert.True(responsive); Assert.NotEqual(uiThread, serviceThread); Assert.Single(f.Vm.ManagerCards);
    });

    private static ResearchAnalysisViewModel AnalysisForReview(ManagerFixture f, Action rendering, IResearchContextChanges? changes = null)
    {
        var chart = Proxy<IStatisticalChartRenderer>((_, _) => { rendering(); throw new InvalidOperationException("A result without chart data must remain a table/text result."); });
        var documents = Proxy<IResearchDocumentService>((method, _) => method.Name == nameof(IResearchDocumentService.GetOrInitializeForWorkspaceAsync)
            ? Task.FromResult(Dto<ResearchDocumentDto>(new { Id = Guid.NewGuid(), WorkspaceId = f.Workspace, Sections = Array.Empty<object>() })) : EmptyReturn(method));
        return new(f.Analysis, chart, null!, f.AnalysisNavigation, f.Workbench, documents, f.Context, Proxy<INavigationService>(),
            Proxy<INotificationService>(), NullLogger<ResearchAnalysisViewModel>.Instance, starterService: f.Starter, researchContextChanges: changes);
    }

    [Theory]
    [InlineData(QuestionnaireAnalysisScope.EntireQuestionnaire)]
    [InlineData(QuestionnaireAnalysisScope.Objective)]
    [InlineData(QuestionnaireAnalysisScope.ResearchQuestion)]
    [InlineData(QuestionnaireAnalysisScope.Sections)]
    [InlineData(QuestionnaireAnalysisScope.SelectedQuestions)]
    [InlineData(QuestionnaireAnalysisScope.Demographics)]
    [InlineData(QuestionnaireAnalysisScope.WrittenResponses)]
    public Task AnalysisShowsOnlyRequiredScopeSelectorsAndPreservesAdvancedAccess(QuestionnaireAnalysisScope scope) => OnDispatcher(async () =>
    {
        using var f = new ManagerFixture(); await f.Vm.ActivateAsync();
        Assert.Equal(QuestionnaireAnalysisScope.EntireQuestionnaire, f.Vm.SelectedManagerAnalysisScope!.Value);
        Assert.Equal("Intelligent Automatic Analysis", f.Vm.SelectedManagerAnalysisScope.Label);
        await f.Vm.OpenManagerAnalysisCommand.ExecuteAsync(f.Vm.ManagerCards.Single()); Assert.True(f.Vm.IsManagerAnalyse);
        f.Vm.SelectedManagerAnalysisScope = f.Vm.ManagerAnalysisScopes.Single(s => s.Value == scope);
        Assert.Equal(scope == QuestionnaireAnalysisScope.Objective, f.Vm.ManagerNeedsObjective);
        Assert.Equal(scope == QuestionnaireAnalysisScope.ResearchQuestion, f.Vm.ManagerNeedsResearchQuestion);
        Assert.Equal(scope == QuestionnaireAnalysisScope.Sections, f.Vm.ManagerNeedsSection);
        Assert.Equal(scope == QuestionnaireAnalysisScope.SelectedQuestions, f.Vm.ManagerNeedsSelectedItems);
        Assert.False(f.Vm.IsManagerAdvancedSettingsExpanded); f.Vm.IsManagerAdvancedSettingsExpanded = true; Assert.True(f.Vm.IsManagerAdvancedSettingsExpanded);
        if (scope == QuestionnaireAnalysisScope.Objective) f.Vm.ManagerAnalysisObjective = new() { Id = Guid.NewGuid(), Label = "Chosen objective" };
        if (scope == QuestionnaireAnalysisScope.ResearchQuestion) f.Vm.ManagerAnalysisResearchQuestion = new() { Id = Guid.NewGuid(), Label = "Chosen research question" };
        if (scope == QuestionnaireAnalysisScope.Sections) f.Vm.ManagerAnalysisSection = "Experience";
        if (scope == QuestionnaireAnalysisScope.SelectedQuestions) f.Vm.ManagerQuestionSelections[0].IsSelected = true;
        Assert.True(f.Vm.AnalyseManagedQuestionnaireCommand.CanExecute(null));
        await f.Vm.AnalyseManagedQuestionnaireCommand.ExecuteAsync(null);
        var request = Assert.Single(f.AnalysisRequests); Assert.Equal(scope, request.Scope);
        Assert.Equal(scope == QuestionnaireAnalysisScope.Objective ? f.Vm.ManagerAnalysisObjective?.Id : null, request.ObjectiveId);
        Assert.Equal(scope == QuestionnaireAnalysisScope.ResearchQuestion ? f.Vm.ManagerAnalysisResearchQuestion?.Id : null, request.ResearchQuestionId);
        if (scope == QuestionnaireAnalysisScope.SelectedQuestions) Assert.Single(request.QuestionIds!); else Assert.Empty(request.QuestionIds!);
        f.Vm.OpenManagerAdvancedAnalysisCommand.Execute(null); Assert.True(f.AnalysisNavigation.ConsumeManagerRequest()!.OpenAdvancedSettings);
    });

    [Fact]
    public Task SinglePrimaryAnalysisExecutesExistingEngineWithoutMappingsAndHandsOffExactResultForReview() => OnDispatcher(async () =>
    {
        using var f = new ManagerFixture(); await f.Vm.ActivateAsync(); await f.Vm.OpenManagerAnalysisCommand.ExecuteAsync(f.Vm.ManagerCards.Single());
        Assert.True(f.Vm.AnalyseManagedQuestionnaireCommand.CanExecute(null)); await f.Vm.AnalyseManagedQuestionnaireCommand.ExecuteAsync(null);
        Assert.Null(f.Vm.ErrorMessage); var request = Assert.Single(f.AnalysisRequests);
        Assert.Equal(QuestionnaireAnalysisScope.EntireQuestionnaire, request.Scope); Assert.Equal(new[] { f.First.Id }, request.QuestionnaireIds);
        Assert.Null(request.ObjectiveId); Assert.Null(request.ResearchQuestionId); Assert.False(request.IncludeSimulated);
        var result = Assert.Single(f.Vm.ManagerAnalysisResults); Assert.Equal(2, result.ValidCount);
        f.Vm.ReviewManagerCalculatedResultCommand.Execute(result); var navigation = f.AnalysisNavigation.ConsumeManagerRequest();
        Assert.NotNull(navigation); Assert.Same(result, navigation.CalculatedResult); Assert.Equal(f.Owner, navigation.ResearcherId); Assert.Equal(f.Workspace, navigation.WorkspaceId);
        Assert.Equal(0, f.MappingMutationCalls); Assert.Equal(0, f.SavedFindingCalls); Assert.Equal(0, f.GeneratedCalls);
    });

    [Fact]
    public Task SimulationCountsExcludeByDefaultAndOnlyExplicitInclusionReachesAnalysis() => OnDispatcher(async () =>
    {
        using var f = new ManagerFixture(simulated: true, responses: 133); await f.Vm.ActivateAsync();
        var initial = f.Vm.ManagerCards.Single().Item.Responses;
        Assert.Equal(133, initial.Imported); Assert.Equal(0, initial.Eligible); Assert.Equal(133, initial.Excluded); Assert.Equal(133, initial.Simulated); Assert.Equal(0, initial.AvailableForAnalysis);
        await f.Vm.OpenManagerAnalysisCommand.ExecuteAsync(f.Vm.ManagerCards.Single()); Assert.False(f.Vm.AnalyseManagedQuestionnaireCommand.CanExecute(null));
        f.Vm.IncludeManagerSimulatedData = true; await Eventually(() => !f.Vm.IsBusy && f.Vm.ManagerCards.Single().Item.Responses.AvailableForAnalysis == 133);
        Assert.True(f.Vm.AnalyseManagedQuestionnaireCommand.CanExecute(null)); await f.Vm.AnalyseManagedQuestionnaireCommand.ExecuteAsync(null);
        Assert.True(Assert.Single(f.AnalysisRequests).IncludeSimulated); Assert.True(Assert.Single(f.Vm.ManagerAnalysisResults).IsSimulated);
        Assert.Equal("SIMULATED TEST DATA — NOT FOR EMPIRICAL SUBMISSION", QuestionnairesDataViewModel.ManagerSimulationWarning);
    });

    [Fact]
    public Task FindingsDashboardUsesSavedCategoriesAndEmptyGuidanceWithoutApprovingOrInserting() => OnDispatcher(async () =>
    {
        using var f = new ManagerFixture(); var id = Guid.NewGuid();
        f.Findings[f.First.Id] = [new(id, f.First.Id, "Saved approved result", "Approved finding", true, true, false, true, ["Approved findings", "Tables and charts", "Report readiness"], DateTime.UtcNow)];
        await f.Vm.ActivateAsync(); await f.Vm.OpenManagerFindingsCommand.ExecuteAsync(f.Vm.ManagerCards.Single());
        Assert.True(f.Vm.IsManagerFindings); Assert.Equal(10, f.Vm.ManagerFindingGroups.Count);
        var approved = f.Vm.ManagerFindingGroups.Single(g => g.Title == "Approved findings"); Assert.Single(approved.Findings);
        var empty = f.Vm.ManagerFindingGroups.Single(g => g.Title == "Qualitative findings"); Assert.True(empty.IsEmpty); Assert.Contains("No saved results", empty.EmptyMessage);
        f.Vm.ReviewManagerFindingCommand.Execute(approved.Findings.Single()); Assert.Equal(id, f.AnalysisNavigation.ConsumeManagerRequest()!.SavedRunId);
        Assert.Equal(0, f.SavedFindingCalls); Assert.Equal(0, f.GeneratedCalls);
    });

    [Fact]
    public Task CancelAndFailedRefreshPreservePreviousContextResultsAndAllowRecovery() => OnDispatcher(async () =>
    {
        using var f = new ManagerFixture(); await f.Vm.ActivateAsync(); var before = f.Vm.ManagerCards.Single().Item;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.LoadOverride = async (_, _, ct) => { entered.SetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, ct); return null!; };
        var pending = f.Vm.RefreshQuestionnaireManagerCommand.ExecuteAsync(null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        f.Vm.CancelManagerOperationCommand.Execute(null); await pending; Assert.False(f.Vm.IsBusy); Assert.Same(before, f.Vm.ManagerCards.Single().Item);
        f.LoadOverride = (_, _, _) => throw new InvalidOperationException("Synthetic unavailable source");
        await f.Vm.RefreshQuestionnaireManagerCommand.ExecuteAsync(null); Assert.NotNull(f.Vm.ErrorMessage); Assert.Same(before, f.Vm.ManagerCards.Single().Item);
        f.LoadOverride = null; await f.Vm.RefreshQuestionnaireManagerCommand.ExecuteAsync(null); Assert.Null(f.Vm.ErrorMessage); Assert.Single(f.Vm.ManagerCards);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task LateWorkspaceOrProfileResultsCannotRestorePrivateStateOrExecuteOldCardActions(bool changeResearcher) => OnDispatcher(async () =>
    {
        using var f = new ManagerFixture(); await f.Vm.ActivateAsync(); var old = f.Vm.ManagerCards.Single();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.LoadOverride = async (ws, include, _) => { if (ws == f.Workspace) { entered.TrySetResult(); await release.Task; } return f.Snapshot(ws, include); };
        var pending = f.Vm.RefreshQuestionnaireManagerCommand.ExecuteAsync(null); await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var owner = changeResearcher ? Guid.NewGuid() : f.Owner; var other = Guid.NewGuid(); f.WorkspaceOwners[other] = owner;
        f.Context.SetAvailableForResearcher(owner, [new(other, "Other isolated workspace", owner)]); f.Context.Select(other);
        await Eventually(() => f.Vm.WorkspaceTitle == "Other isolated workspace" && f.Vm.ManagerCards.Count == 0);
        release.SetResult(); await pending;
        Assert.Empty(f.Vm.ManagerCards); Assert.Empty(f.Vm.Respondents); Assert.Empty(f.Vm.IndividualAnswers); Assert.Empty(f.Vm.MappingReviewRows);
        Assert.Empty(f.Vm.ManagerAnalysisResults); Assert.False(f.Vm.IncludeManagerSimulatedData); Assert.Null(f.Vm.ActiveQuestionnaire);
        var calls = f.GetCalls; await f.Vm.OpenManagerPrimaryCommand.ExecuteAsync(old); Assert.Equal(calls, f.GetCalls);
    });

    // Exercise actual WPF collection views on their owning dispatcher. No Window or application is launched.
    private static Task OnDispatcher(Func<Task> test)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await test(); completion.TrySetResult(); }
                catch (Exception ex) { completion.TrySetException(ex); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        return completion.Task;
    }

    private static async Task Eventually(Func<bool> predicate)
    {
        var limit = DateTime.UtcNow.AddSeconds(10);
        while (!predicate() && DateTime.UtcNow < limit) await Task.Delay(10);
        Assert.True(predicate(), "The actual asynchronous command did not reach its expected state.");
    }

    private sealed class ManagerFixture : IDisposable
    {
        public Guid Owner { get; } = Guid.NewGuid(); public Guid Workspace { get; } = Guid.NewGuid();
        public WorkspaceContext Context { get; } = new(); public ResearchAnalysisNavigationContext AnalysisNavigation { get; } = new();
        public Dictionary<Guid, Guid> WorkspaceOwners { get; } = [];
        public Dictionary<Guid, QuestionnaireDetailDto> Details { get; } = [];
        public Dictionary<Guid, IReadOnlyList<QuestionnaireManagerFinding>> Findings { get; } = [];
        public Dictionary<Guid, QuestionnaireManagerRelationships> Relationships { get; } = [];
        public object? StarterData;
        public List<(Guid Workspace, Guid Questionnaire, bool Full)> SyncRequests { get; } = [];
        public HashSet<Guid> RequiresReview { get; } = [];
        public List<QuestionnaireBatchAnalysisRequest> AnalysisRequests { get; } = [];
        public List<SavedAnalysisRunDto> SavedRuns { get; } = [];
        public IQuestionnaireWorkbenchService Workbench { get; }
        public IStatisticalAnalysisService Analysis { get; }
        public IResearchStarterService Starter { get; }
        public Func<Guid, Task<ResearchStarterDto?>>? StarterReadOverride;
        public QuestionnaireDetailDto First { get; }
        public QuestionnairesDataViewModel Vm { get; }
        public int CreatedCalls, DuplicateCalls, GeneratedCalls, MappingMutationCalls, SavedFindingCalls, ExternalWriteCalls, GetCalls, ContextReadCalls;
        public Guid? LastDuplicateSource;
        public Func<Guid, bool, CancellationToken, Task<QuestionnaireManagerSnapshot>>? LoadOverride;
        public Func<QuestionnaireBatchAnalysisRequest, IProgress<QuestionnaireAnalysisProgress>?, CancellationToken, Task<QuestionnaireBatchAnalysisDto>>? AnalysisOverride;
        public ManagerFixture(DatasetSourceType source = DatasetSourceType.ManualEntry, bool simulated = false, int responses = 2, bool approvedPlan = false, bool routingWithoutProfile = false, IResearchContextChanges? changes = null,
            IQuestionnaireWorkflowService? workflow = null, IStatisticalChartRenderer? workflowCharts = null, INavigationService? navigation = null,
            IGoogleResourceDiscoveryService? discovery = null)
        {
            WorkspaceOwners[Workspace] = Owner; Context.SetAvailableForResearcher(Owner, [new(Workspace, "Synthetic manager workspace", Owner)]); Context.Select(Workspace);
            First = AddInstrument("Synthetic questionnaire", responses) with { SourceType = source, IsSimulated = simulated, ExternalResourceId = source == DatasetSourceType.GoogleForms ? "synthetic-form" : null };
            Details[First.Id] = First;
            var workbench = Proxy<IQuestionnaireWorkbenchService>((method, args) => method.Name switch
            {
                nameof(IQuestionnaireWorkbenchService.ListAsync) => Task.FromResult<IReadOnlyList<QuestionnaireSummaryDto>>(Details.Values.Where(d => d.WorkspaceId == (Guid)args[0]!).Select(Summary).ToArray()),
                nameof(IQuestionnaireWorkbenchService.GetByIdAsync) => Get((Guid)args[1]!),
                nameof(IQuestionnaireWorkbenchService.CreateAsync) => Create((Guid)args[0]!, (CreateQuestionnaireRequest)args[1]!),
                nameof(IQuestionnaireWorkbenchService.DuplicateInstrumentAsync) => Duplicate((Guid)args[1]!, (string)args[2]!),
                nameof(IQuestionnaireWorkbenchService.SuggestMappingsAsync) or nameof(IQuestionnaireWorkbenchService.SetClassificationAsync) or nameof(IQuestionnaireWorkbenchService.ApplyMappingReviewAsync) => MappingMutation(method),
                _ => EmptyReturn(method)
            });
            var analysis = Proxy<IStatisticalAnalysisService>((method, args) => method.Name switch
            {
                nameof(IStatisticalAnalysisService.AnalyseQuestionnairesAsync) => ExecuteAnalysis(args),
                nameof(IStatisticalAnalysisService.ValidateDatasetAsync) => Task.FromResult(Dto<DatasetValidationReportDto>(new
                { WorkspaceId = (Guid)args[0]!, QuestionnaireId = (Guid)args[1]!, DatasetRevision = Details[(Guid)args[1]!].DatasetRevision,
                    TotalRespondents = Details[(Guid)args[1]!].Respondents.Count, Variables = Array.Empty<object>(), DatasetWarnings = Array.Empty<string>(), RecommendedIntents = Array.Empty<string>() })),
                nameof(IStatisticalAnalysisService.ListSavedRunsAsync) => Task.FromResult<IReadOnlyList<SavedAnalysisRunDto>>(SavedRuns.Where(r => r.WorkspaceId == (Guid)args[0]! && (args[1] is null || r.QuestionnaireId == (Guid)args[1]!)).ToArray()),
                nameof(IStatisticalAnalysisService.SaveAnalysisRunAsync) => Saved(method),
                _ => EmptyReturn(method)
            });
            Workbench = workbench; Analysis = analysis;
            var manager = Proxy<IQuestionnaireManagerService>((_, args) => LoadOverride?.Invoke((Guid)args[0]!, (bool)args[1]!, (CancellationToken)args[2]!)
                ?? Task.FromResult(Snapshot((Guid)args[0]!, (bool)args[1]!)));
            var oauth = Proxy<IGoogleOAuthService>((method, _) => method.Name == nameof(IGoogleOAuthService.GetConnectionStatusAsync)
                ? Task.FromResult(Dto<GoogleConnectionStatusDto>(new { IsClientConfigured = false, IsConnected = false, GrantedScopes = Array.Empty<string>(), StatusMessage = "Synthetic disconnected account" })) : EmptyReturn(method));
            var google = Proxy<IGoogleFormsAndSheetsService>((method, args) =>
            {
                if (method.Name != nameof(IGoogleFormsAndSheetsService.RefreshConnectedResponsesAsync)) return EmptyReturn(method);
                var ws = (Guid)args[0]!; var id = (Guid)args[1]!; SyncRequests.Add((ws, id, (bool)args[2]!));
                return Task.FromResult(new ResponseSyncOutcome(true, id, Details[id].DatasetRevision, 0, 0, 0, 0, Details[id].Respondents.Count, false, [], null, DateTime.UtcNow));
            });
            var starter = Proxy<IResearchStarterService>((method, args) => method.Name == nameof(IResearchStarterService.GetForWorkspaceAsync)
                ? StarterReadOverride?.Invoke((Guid)args[0]!) ?? (StarterData is not null ? ReturnData(method, StarterData) : EmptyReturn(method)) : EmptyReturn(method));
            Starter = starter;
            var alignment = approvedPlan ? Proxy<IResearchAlignmentService>((method, _) =>
            {
                if (method.Name != nameof(IResearchAlignmentService.ReviewAsync)) { GeneratedCalls++; throw new InvalidOperationException("Only saved alignment review is allowed during context retrieval."); }
                ContextReadCalls++;
                return Task.FromResult(new AlignmentReview(new(Workspace, Owner, "synthetic-plan-context", 1, "Synthetic research project", null, null, null, false, []),
                    [new(Guid.NewGuid(), new(AlignmentComponentKind.Instrument, "Approved pilot questionnaire", "Researcher reviewed plan", Instrument: new("Questionnaire", "Approved population", "Approved purpose", "Pilot", [], [], [], "Synthetic scope only")), AlignmentReviewStatus.Approved, 1, "synthetic-plan-context", "Researcher review")], []));
            }) : null;
            Vm = new(workbench, Proxy<ITabularDatasetImportService>(), Proxy<IQuestionnaireDocumentExtractorService>(), oauth,
                google, starter, Proxy<IResearchTemplateService>(), Context,
                navigation ?? Proxy<INavigationService>(), Proxy<INotificationService>(), NullLogger<QuestionnairesDataViewModel>.Instance,
                analysisNavContext: AnalysisNavigation, researchAlignment: alignment,
                questionnaireRouting: routingWithoutProfile ? Proxy<SkiliteScholar.Application.AI.IAiModelRoutingService>() : null,
                draftGeneration: Proxy<IQuestionnaireDraftGenerationService>((method, _) => { GeneratedCalls++; throw new InvalidOperationException("Deterministic navigation must not generate AI content: " + method.Name); }),
                googleCollection: Proxy<IGoogleQuestionnaireCollectionService>((method, _) =>
                {
                    if (method.Name is nameof(IGoogleQuestionnaireCollectionService.PublishAsync) or nameof(IGoogleQuestionnaireCollectionService.PublishBatchAsync))
                    { ExternalWriteCalls++; throw new InvalidOperationException("Opening a publication panel must not publish resources."); }
                    return EmptyReturn(method);
                }), managerService: manager, managerAnalysis: analysis, researchContextChanges: changes, questionnaireWorkflow: workflow, wholeWorkflowCharts: workflowCharts,
                resourceDiscovery: discovery);
        }
        public QuestionnaireDetailDto AddInstrument(string title, int responses)
        {
            var id = Guid.NewGuid(); var questions = new[] { Question(0), Question(1) };
            var rows = Enumerable.Range(0, responses).Select(i => new QuestionnaireRespondentDto(Guid.NewGuid(), "SYN-" + i, null, i + 2, false,
                [new(Guid.NewGuid(), questions[0].Id, "PRIVATE SYNTHETIC ANSWER " + i, null, false, null)], DateTime.UtcNow, DateTime.UtcNow)).ToArray();
            var dto = new QuestionnaireDetailDto(id, Workspace, title, null, QuestionnaireStatus.Active, DatasetSourceType.ManualEntry, 1,
                null, null, null, false, questions, rows, [], new(responses, questions.Length, 0, 0, 0, []), DateTime.UtcNow, DateTime.UtcNow)
            { TargetPopulation = "Independent population", ResearchPurpose = "Independent purpose" };
            Details[id] = dto; return dto;
        }
        public static QuestionnaireQuestionDto Question(int index, QuestionnaireFieldRole role = QuestionnaireFieldRole.ResearchItem) => new(Guid.NewGuid(), "Experience", "Q" + (index + 1), "Item " + (index + 1), QuestionnaireQuestionType.ShortText, false,
            index, null, null, null, null, null, [], []) { FieldRole = role };
        public static QuestionnaireSummaryDto Summary(QuestionnaireDetailDto q) => new(q.Id, q.WorkspaceId, q.Title, q.Description, q.Status, q.SourceType, q.DatasetRevision,
            q.Questions.Count, q.Respondents.Count, q.Questions.Count(i => i.Mappings.Count > 0), null, q.CreatedUtc, q.UpdatedUtc)
        { IsSimulated = q.IsSimulated, TargetPopulation = q.TargetPopulation, ResearchPurpose = q.ResearchPurpose, InstrumentReviewState = q.InstrumentApproval.ToString(), HasGoogleCollection = q.SourceType == DatasetSourceType.GoogleForms };
        public QuestionnaireManagerSnapshot Snapshot(Guid workspace, bool include) => new(workspace, WorkspaceOwners[workspace], Details.Values.Where(d => d.WorkspaceId == workspace).Select(d =>
        {
            var eligible = d.IsSimulated && !include ? 0 : d.Respondents.Count;
            return new QuestionnaireManagerItem(Summary(d), "Pilot", new(d.Respondents.Count, d.Respondents.Count, eligible, d.Respondents.Count - eligible, d.IsSimulated ? d.Respondents.Count : 0, eligible, d.Respondents.Count),
                d.SourceType == DatasetSourceType.GoogleForms, d.SourceType == DatasetSourceType.GoogleForms ? "Published" : "Not published", "Collection closed", "Not synchronized",
                Relationships.GetValueOrDefault(d.Id) ?? new([], [], [], [], 0, 0, RequiresReview.Contains(d.Id) ? 1 : 0, d.Questions.Count, false), Findings.GetValueOrDefault(d.Id) ?? [], RequiresReview.Contains(d.Id) ? ["Relationship review needed"] : []);
        }).ToArray());
        private Task<QuestionnaireDetailDto?> Get(Guid id) { GetCalls++; return Task.FromResult(Details.GetValueOrDefault(id)); }
        private Task<QuestionnaireDetailDto> Create(Guid workspace, CreateQuestionnaireRequest request)
        { CreatedCalls++; return Task.FromResult(AddInstrument(request.Title, 0)); }
        private Task<QuestionnaireDetailDto> Duplicate(Guid id, string title)
        { DuplicateCalls++; LastDuplicateSource = id; var q = AddInstrument(title, 0); return Task.FromResult(q); }
        private object MappingMutation(MethodInfo method) { MappingMutationCalls++; return EmptyReturn(method)!; }
        private object Saved(MethodInfo method) { SavedFindingCalls++; return EmptyReturn(method)!; }
        private Task<QuestionnaireBatchAnalysisDto> ExecuteAnalysis(object?[] args)
        {
            var request = (QuestionnaireBatchAnalysisRequest)args[0]!; AnalysisRequests.Add(request);
            return AnalysisOverride?.Invoke(request, (IProgress<QuestionnaireAnalysisProgress>?)args[1], (CancellationToken)args[2]!) ?? Analyse(request);
        }
        internal Task<QuestionnaireBatchAnalysisDto> Analyse(QuestionnaireBatchAnalysisRequest request)
        {
            var q = Details[request.QuestionnaireIds.Single()];
            var result = Dto<StatisticalAnalysisResultDto>(new { Succeeded = true, WorkspaceId = q.WorkspaceId, QuestionnaireId = q.Id, QuestionnaireTitle = q.Title,
                DatasetRevision = q.DatasetRevision, MethodDisplayName = "Descriptive summary", VariableSummaryTitle = "Actual synthetic transport result", ValidCount = q.Respondents.Count,
                SampleSize = q.Respondents.Count, QuestionIds = new[] { q.Questions[0].Id }, Tables = Array.Empty<object>(), AssumptionsAndLimitations = Array.Empty<string>(),
                AlternativeRecommendations = Array.Empty<string>(), EligibleChartTypes = Array.Empty<object>(), ChartSeries = Array.Empty<object>(), IsSimulated = q.IsSimulated });
            return Task.FromResult(new QuestionnaireBatchAnalysisDto([new(q.Id, q.Title, q.DatasetRevision, q.TargetPopulation, q.ResearchPurpose, q.IsSimulated, q.Respondents.Count, q.Respondents.Count, 0, 0, 0, 0, [result])], q.Respondents.Count, "Samples remain independent.", []));
        }
        public void Dispose() => Vm.Dispose();
    }
    private static T Dto<T>(object value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;
    private static object ReturnData(MethodInfo method, object value)
    {
        var type = method.ReturnType.GenericTypeArguments[0];
        var dto = JsonSerializer.Deserialize(JsonSerializer.Serialize(value), type);
        return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(type).Invoke(null, [dto])!;
    }
    private static T Proxy<T>(Func<MethodInfo, object?[], object?>? handler = null) where T : class
    { var proxy = DispatchProxy.Create<T, ManagerProxy>(); ((ManagerProxy)(object)proxy).Handler = handler ?? ((method, _) => EmptyReturn(method)); return proxy; }
    private static object? EmptyReturn(MethodInfo method)
    {
        if (method.ReturnType == typeof(void)) return null;
        if (method.ReturnType == typeof(Task)) return Task.CompletedTask;
        if (method.ReturnType.IsGenericType && method.ReturnType.GetGenericTypeDefinition() == typeof(Task<>))
        {
            var type = method.ReturnType.GenericTypeArguments[0]; object? value = type.IsValueType ? Activator.CreateInstance(type) : null;
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>)) value = Array.CreateInstance(type.GenericTypeArguments[0], 0);
            return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(type).Invoke(null, [value]);
        }
        return method.ReturnType.IsValueType ? Activator.CreateInstance(method.ReturnType) : null;
    }
    public class ManagerProxy : DispatchProxy
    { public Func<MethodInfo, object?[], object?> Handler { get; set; } = null!; protected override object? Invoke(MethodInfo? method, object?[]? args) => Handler(method!, args ?? []); }
}
