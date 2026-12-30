using CommunityToolkit.Mvvm.ComponentModel;
using System.Windows.Threading;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class AiAssistantViewModel
{
    // The view model is created on its UI dispatcher. Session events can arrive from async services.
    private readonly Dispatcher _assistantDispatcher = Dispatcher.CurrentDispatcher;
    private long _assistantContextVersion;
    private Guid? _assistantOwner;
    private Guid? _assistantSession;
    private readonly record struct AssistantScope(Guid Workspace, Guid? Owner, Guid? Session, long Version);
    [ObservableProperty] public partial string SelectedTextContext { get; set; } = "";
    [ObservableProperty] public partial bool IncludeRelatedWriting { get; set; } = true;
    [ObservableProperty] public partial bool IncludeApprovedFindings { get; set; } = true;
    private AssistantScope CaptureAssistantScope() => new(_loadedWorkspaceId ?? Guid.Empty, _assistantOwner, _assistantSession, _assistantContextVersion);
    private bool IsAssistantScopeCurrent(AssistantScope scope) => scope.Workspace != Guid.Empty
        && scope.Version == _assistantContextVersion && scope.Workspace == _loadedWorkspaceId && scope.Workspace == _workspaceContext.Current?.Id
        && scope.Owner == _assistantOwner && (_currentUser is null || _currentUser.IsAuthenticated && !_currentUser.IsLocked
            && _currentUser.ResearcherId == scope.Owner && _currentUser.ActiveSessionId == scope.Session);

    /// <summary>Clear private state before asynchronous loads; persisted conversations remain untouched.</summary>
    private void ClearAssistantContext()
    {
        _assistantContextVersion++; _genCts?.Cancel(); IsGenerating = false;
        _loadedWorkspaceId = null; _assistantOwner = null; _assistantSession = null;
        _isLoading = true;
        try
        {
            SelectedConversation = null; Conversations.Clear(); Messages.Clear(); SavedDrafts.Clear();
            PreviewEvidence.Clear(); ContextWarnings.Clear(); ActiveTemplateSections.Clear();
            AvailableProviderProfiles.Clear(); AvailableModelsForSelectedProvider.Clear(); SelectedProviderProfile = null;
            PromptInput = ""; SelectedTextContext = ""; ConversationSearchQuery = ""; SourceSearchQuery = "";
            AuthorizeExternalAiSession = false; SelectedSection = null; ErrorMessage = null;
            ConversationSearchStatusText = ""; SourceSearchStatusText = ""; ManagedCreditsBadge = "";
            SavedDraftsHeader = "SAVED RESEARCH DRAFTS (0)";
            ContextPreviewSummary = "Using the current research workspace. Preview optional context before sending.";
            LastUsageSummary = ""; WorkspaceTitle = ""; RenameTitleText = ""; DismissInspectedCitation();
        }
        finally { _isLoading = false; }
    }
    private void OnAssistantSessionChanged(object? sender, EventArgs args) => OnWorkspaceContextChanged(sender, args);
}
