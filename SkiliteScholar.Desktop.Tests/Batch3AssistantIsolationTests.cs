using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Desktop.ViewModels.Pages;
using SkiliteScholar.Domain.Assistant;

namespace SkiliteScholar.Desktop.Tests;

public sealed partial class QuestionnaireManagerWorkflowTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Batch3_LateAssistantConversationListCannotPopulateAnotherWorkspaceOrLockedProfile(bool lockProfile) => OnDispatcher(async () =>
    {
        var owner = Guid.NewGuid(); var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var context = new WorkspaceContext();
        context.SetAvailableForResearcher(owner, [new(first, "First", owner), new(second, "Second", owner)]); context.Select(first);
        var user = new CurrentUserContext(); user.SetAuthenticated(owner, "+233200000000", "Synthetic researcher", "SR", null, Guid.NewGuid());
        var pending = new TaskCompletionSource<IReadOnlyList<ResearchConversationSummaryDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var conversations = Proxy<IResearchConversationService>((method, args) => method.Name == nameof(IResearchConversationService.ListAsync)
            ? (Guid)args[0]! == first ? pending.Task : Task.FromResult<IReadOnlyList<ResearchConversationSummaryDto>>([]) : EmptyReturn(method));
        var workspaces = Proxy<IWorkspaceService>((method, args) => method.Name == nameof(IWorkspaceService.GetByIdAsync)
            ? Task.FromResult<WorkspaceDto?>(Dto<WorkspaceDto>(new { Id = (Guid)args[0]!, OwnerResearcherId = owner, Title = (Guid)args[0]! == first ? "First" : "Second", StorageDirectoryPath = "Synthetic" }))
            : EmptyReturn(method));
        var vm = new AiAssistantViewModel(conversations, Proxy<IResearchGenerationService>(), Proxy<IResearchContextService>(),
            Proxy<ISavedResearchDraftService>(), Proxy<IResearchTemplateService>(), workspaces, context,
            Proxy<INavigationService>(), Proxy<IDialogService>(), Proxy<INotificationService>(), NullLogger<AiAssistantViewModel>.Instance, currentUser: user);
        var load = vm.ActivateAsync();
        await Eventually(() => vm.WorkspaceTitle == "First");
        vm.PromptInput = "PRIVATE ORIGINAL PROMPT"; vm.SelectedTextContext = "PRIVATE ORIGINAL PASSAGE"; vm.AuthorizeExternalAiSession = true;
        vm.Conversations.Add(new(Guid.NewGuid(), first, "PRIVATE ORIGINAL SCREEN STATE", ResearchContextMode.GeneralResearch, null,
            ConversationLifecycleStatus.Active, 0, DateTime.UtcNow, DateTime.UtcNow));
        var boundView = System.Windows.Data.CollectionViewSource.GetDefaultView(vm.Conversations);
        Assert.NotNull(boundView);
        if (lockProfile) await Task.Run(() => user.SetLocked(true)); else context.Select(second);
        pending.SetResult([new(Guid.NewGuid(), first, "PRIVATE ORIGINAL CONVERSATION", ResearchContextMode.GeneralResearch, null,
            ConversationLifecycleStatus.Active, 0, DateTime.UtcNow, DateTime.UtcNow)]);
        await load;
        await Eventually(() => lockProfile ? !vm.HasWorkspace : vm.WorkspaceTitle == "Second");
        Assert.Empty(vm.Conversations); Assert.Empty(vm.Messages); Assert.Empty(vm.SavedDrafts); Assert.Empty(vm.PreviewEvidence);
        Assert.Empty(vm.PromptInput); Assert.Empty(vm.SelectedTextContext);
        Assert.False(vm.AuthorizeExternalAiSession);
        vm.OnNavigatedFrom();
    });

    [Fact]
    public Task Batch3_LeavingAssistantClearsPrivateComposerAndPreviewState() => OnDispatcher(async () =>
    {
        var context = new WorkspaceContext();
        var vm = new AiAssistantViewModel(Proxy<IResearchConversationService>(), Proxy<IResearchGenerationService>(), Proxy<IResearchContextService>(),
            Proxy<ISavedResearchDraftService>(), Proxy<IResearchTemplateService>(), Proxy<IWorkspaceService>(), context,
            Proxy<INavigationService>(), Proxy<IDialogService>(), Proxy<INotificationService>(), NullLogger<AiAssistantViewModel>.Instance);
        await vm.ActivateAsync();
        vm.PromptInput = "Private synthetic question"; vm.SelectedTextContext = "Private synthetic passage"; vm.LastUsageSummary = "Private previous usage";
        vm.OnNavigatedFrom();
        Assert.Empty(vm.PromptInput); Assert.Empty(vm.SelectedTextContext); Assert.Empty(vm.LastUsageSummary); Assert.Empty(vm.ContextWarnings);
    });
}
