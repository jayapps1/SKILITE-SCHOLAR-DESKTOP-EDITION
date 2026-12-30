using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Infrastructure.Analysis;
using SkiliteScholar.Desktop.Services;

namespace SkiliteScholar.Desktop.Tests;

public sealed partial class QuestionnaireManagerWorkflowTests
{
    private static QuestionnaireEvidenceReadiness WriterReadiness(WriterSyncFixture f, QuestionnaireEvidenceReadinessState state) =>
        new(f.Workspace, f.Section, state, state != QuestionnaireEvidenceReadinessState.Unnecessary,
            "Relevant questionnaire responses are available but have not yet been analysed.",
            [new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "Synthetic independent instrument", 2, false, false, 0)], [], []);

    [Fact]
    public Task D2A_WriterMissingAnalysisPromptStopsGenerationUntilAnExplicitEvidenceChoice() => OnDispatcher(async () =>
    {
        WriterSyncFixture? f = null;
        var workflow = Proxy<IQuestionnaireWorkflowService>((method, _) => method.Name == nameof(IQuestionnaireWorkflowService.GetEvidenceReadinessAsync)
            ? Task.FromResult(WriterReadiness(f!, QuestionnaireEvidenceReadinessState.NotAnalysed)) : EmptyReturn(method));
        using (f = new(workflow: workflow))
        {
            Assert.True(f.Vm.CanUseSavedAiDrafts); f.Source = f.Source with { PlainTextSnapshot = "Previously saved manuscript." };
            await f.Vm.RunAiDraftActionCommand.ExecuteAsync(null);
            Assert.True(f.Vm.IsQuestionnaireEvidencePromptVisible); Assert.Equal(0, f.AiCalls); Assert.Empty(f.GenerationRequests);
            Assert.Equal("Previously saved manuscript.", f.Source.PlainTextSnapshot);
            f.Vm.CancelQuestionnaireEvidencePromptCommand.Execute(null);
            Assert.False(f.Vm.IsQuestionnaireEvidencePromptVisible); Assert.Equal(0, f.AiCalls);
        }
    });

    [Fact]
    public Task D2A_ExplicitContinueWithoutFindingsSendsOneOriginalWritingRequestWithQuestionnaireEvidenceExcluded() => OnDispatcher(async () =>
    {
        WriterSyncFixture? f = null;
        var workflow = Proxy<IQuestionnaireWorkflowService>((method, _) => method.Name == nameof(IQuestionnaireWorkflowService.GetEvidenceReadinessAsync)
            ? Task.FromResult(WriterReadiness(f!, QuestionnaireEvidenceReadinessState.NotAnalysed)) : EmptyReturn(method));
        using (f = new(workflow: workflow))
        {
            await f.Vm.RunAiDraftActionCommand.ExecuteAsync(null); Assert.Equal(0, f.AiCalls);
            await f.Vm.ContinueWithoutQuestionnaireFindingsCommand.ExecuteAsync(null);
            Assert.Equal(1, f.AiCalls); Assert.False(Assert.Single(f.GenerationRequests).IncludeApprovedQuestionnaireFindings);
            Assert.False(f.Vm.IsQuestionnaireEvidencePromptVisible); Assert.Empty(f.Applied); Assert.Empty(f.Approved);
        }
    });

    [Fact]
    public Task D2A_WriterAnalyseAndReviewPreparesOwnedSectionVersionAndNavigatesWithoutGeneratingWriting() => OnDispatcher(async () =>
    {
        WriterSyncFixture? f = null; var navigation = new ResearchAnalysisNavigationContext(); var routes = new List<string>();
        var workflow = Proxy<IQuestionnaireWorkflowService>((method, _) => method.Name == nameof(IQuestionnaireWorkflowService.GetEvidenceReadinessAsync)
            ? Task.FromResult(WriterReadiness(f!, QuestionnaireEvidenceReadinessState.NotAnalysed)) : EmptyReturn(method));
        var nav = Proxy<INavigationService>((method, args) => { if (method.Name == nameof(INavigationService.NavigateTo)) routes.Add((string)args[0]!); return EmptyReturn(method); });
        using (f = new(workflow: workflow, analysisNavigation: navigation, navigation: nav))
        {
            f.Source = f.Source with { PlainTextSnapshot = "Preserved original section." };
            await f.Vm.RunAiDraftActionCommand.ExecuteAsync(null);
            await f.Vm.ReviewWriterQuestionnaireEvidenceCommand.ExecuteAsync(null);
            var ticket = navigation.ConsumeQuestionnaireHandoff(f.Workspace, f.Owner);
            Assert.NotNull(ticket); Assert.Equal(f.Section, ticket.WriterSectionId); Assert.Equal(f.Source.ConcurrencyVersion, ticket.WriterSectionVersion); Assert.True(ticket.Analyse);
            Assert.Contains(AppRoutes.QuestionnairesData, routes); Assert.Equal(0, f.AiCalls); Assert.Equal("Preserved original section.", f.Source.PlainTextSnapshot);
        }
    });

    [Fact]
    public Task D2A_UnsavedManuscriptCannotBeDiscardedByWriterAnalysisNavigationWhenSaveCannotComplete() => OnDispatcher(async () =>
    {
        WriterSyncFixture? f = null; var navigation = new ResearchAnalysisNavigationContext();
        var workflow = Proxy<IQuestionnaireWorkflowService>((method, _) => method.Name == nameof(IQuestionnaireWorkflowService.GetEvidenceReadinessAsync)
            ? Task.FromResult(WriterReadiness(f!, QuestionnaireEvidenceReadinessState.NotAnalysed)) : EmptyReturn(method));
        using (f = new(workflow: workflow, analysisNavigation: navigation))
        {
            await f.Vm.RunAiDraftActionCommand.ExecuteAsync(null);
            f.Vm.HasUnsavedChanges = true;
            await f.Vm.ReviewWriterQuestionnaireEvidenceCommand.ExecuteAsync(null);
            Assert.True(f.Vm.HasUnsavedChanges); Assert.Null(navigation.ConsumeQuestionnaireHandoff(f.Workspace, f.Owner)); Assert.Equal(0, f.AiCalls);
            Assert.Contains("Save current manuscript edits", f.Vm.WriterQuestionnaireEvidenceStatus);
        }
    });

    [Fact]
    public Task D2A_LateWriterEvidenceReadCannotRestoreAnotherResearchersPrivateEvidenceOrStartGeneration() => OnDispatcher(async () =>
    {
        WriterSyncFixture? f = null;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delayed = new TaskCompletionSource<QuestionnaireEvidenceReadiness>(TaskCreationOptions.RunContinuationsAsynchronously);
        var workflow = Proxy<IQuestionnaireWorkflowService>((method, _) =>
        {
            if (method.Name != nameof(IQuestionnaireWorkflowService.GetEvidenceReadinessAsync)) return EmptyReturn(method);
            entered.SetResult(); return delayed.Task;
        });
        using (f = new(workflow: workflow))
        {
            var pending = f.Vm.RunAiDraftActionCommand.ExecuteAsync(null); await entered.Task;
            var original = WriterReadiness(f, QuestionnaireEvidenceReadinessState.NotAnalysed);
            f.User.SetAuthenticated(Guid.NewGuid(), "Another synthetic researcher", "AS", "+233209990124", null, Guid.NewGuid());
            delayed.SetResult(original); await pending;
            Assert.Null(f.Vm.WriterQuestionnaireReadiness); Assert.Empty(f.Vm.WriterEvidenceInstruments);
            Assert.False(f.Vm.IsQuestionnaireEvidencePromptVisible); Assert.Equal(0, f.AiCalls);
        }
    });

    [Fact]
    public void D2A_NavigationTicketsAreOneUseAndRejectForeignOwnerWorkspaceAndForgedReturnIdentity()
    {
        var navigation = new ResearchAnalysisNavigationContext(); var workspace = Guid.NewGuid(); var owner = Guid.NewGuid();
        var ticket = new WriterQuestionnaireHandoff(Guid.NewGuid(), workspace, owner, Guid.NewGuid(), 4, Guid.NewGuid(), true);
        navigation.PrepareWriterQuestionnaireHandoff(ticket);
        Assert.Null(navigation.ConsumeQuestionnaireHandoff(workspace, Guid.NewGuid())); Assert.Null(navigation.GetWriterReturnTarget(workspace, owner));
        navigation.PrepareWriterQuestionnaireHandoff(ticket); Assert.Equal(ticket, navigation.ConsumeQuestionnaireHandoff(workspace, owner));
        Assert.Null(navigation.GetWriterReturnTarget(Guid.NewGuid(), owner));
        Assert.Throws<InvalidOperationException>(() => navigation.PrepareWriterReturn(ticket with { Id = Guid.NewGuid() }));
        navigation.PrepareWriterReturn(ticket); Assert.Equal(ticket, navigation.ConsumeWriterReturn(workspace, owner)); Assert.Null(navigation.ConsumeWriterReturn(workspace, owner));
    }
}
