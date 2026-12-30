using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Cloud;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Retrieval;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Assistant;
using SkiliteScholar.Domain.Retrieval;
using SkiliteScholar.Domain.Workspaces;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed record TemplateSectionChoice(Guid? SectionId, string DisplayLabel);

public sealed record EnumDisplayOption<TEnum>(TEnum Value, string Label) where TEnum : struct, Enum;

public sealed record SuggestedResearchAction(
    string Label,
    ResearchContextMode Mode,
    ResearchRequestType RequestType,
    Func<string, string?, string> PromptFactory);

public sealed partial class AiAssistantViewModel : PageViewModel
{
    private readonly IResearchConversationService _conversationService;
    private readonly IResearchGenerationService _generationService;
    private readonly IResearchContextService _contextService;
    private readonly ISavedResearchDraftService _draftService;
    private readonly IResearchTemplateService _templateService;
    private readonly IWorkspaceService _workspaceService;
    private readonly IWorkspaceContext _workspaceContext;
    private readonly INavigationService _navigationService;
    private readonly IDialogService _dialogService;
    private readonly INotificationService _notifications;
    private readonly ILogger<AiAssistantViewModel> _logger;
    private readonly IAiProviderProfileService? _providerProfileService;
    private readonly IAiModelRoutingService? _routingService;
    private readonly ICloudConnectionService? _cloudConnectionService;
    private readonly ICurrentUserContext? _currentUser;

    private Guid? _loadedWorkspaceId;
    private CancellationTokenSource? _genCts;
    private bool _isLoading;

    public AiAssistantViewModel(
        IResearchConversationService conversationService,
        IResearchGenerationService generationService,
        IResearchContextService contextService,
        ISavedResearchDraftService draftService,
        IResearchTemplateService templateService,
        IWorkspaceService workspaceService,
        IWorkspaceContext workspaceContext,
        INavigationService navigationService,
        IDialogService dialogService,
        INotificationService notifications,
        ILogger<AiAssistantViewModel> logger,
        IAiProviderProfileService? providerProfileService = null,
        IAiModelRoutingService? routingService = null,
        ICloudConnectionService? cloudConnectionService = null,
        ICurrentUserContext? currentUser = null)
        : base(AppRoutes.AiAssistant)
    {
        _conversationService = conversationService;
        _generationService = generationService;
        _contextService = contextService;
        _draftService = draftService;
        _templateService = templateService;
        _workspaceService = workspaceService;
        _workspaceContext = workspaceContext;
        _navigationService = navigationService;
        _dialogService = dialogService;
        _notifications = notifications;
        _logger = logger;
        _providerProfileService = providerProfileService;
        _routingService = routingService;
        _cloudConnectionService = cloudConnectionService;
        _currentUser = currentUser;

        SuggestedActions = BuildSuggestedActions();
        ContextModeOptions = BuildContextModeOptions();
        RequestTypeOptions = BuildRequestTypeOptions();
        RetrievalModeOptions = BuildRetrievalModeOptions();
        SelectedContextModeOption = ContextModeOptions.First(x => x.Value == ResearchContextMode.SourceGroundedResearch);
        SelectedRequestTypeOption = RequestTypeOptions.First(x => x.Value == ResearchRequestType.SourceGroundedQuestion);
        SelectedRetrievalModeOption = RetrievalModeOptions.First(x => x.Value == RetrievalMode.Hybrid);
    }

    public IReadOnlyList<ResearchContextMode> ContextModes { get; } = Enum.GetValues<ResearchContextMode>();
    public IReadOnlyList<ResearchRequestType> RequestTypes { get; } = Enum.GetValues<ResearchRequestType>();
    public IReadOnlyList<RetrievalMode> RetrievalModes { get; } = Enum.GetValues<RetrievalMode>();
    public IReadOnlyList<EnumDisplayOption<ResearchContextMode>> ContextModeOptions { get; }
    public IReadOnlyList<EnumDisplayOption<ResearchRequestType>> RequestTypeOptions { get; }
    public IReadOnlyList<EnumDisplayOption<RetrievalMode>> RetrievalModeOptions { get; }
    public IReadOnlyList<SuggestedResearchAction> SuggestedActions { get; }

    public ObservableCollection<AiProviderProfileDto> AvailableProviderProfiles { get; } = [];
    public ObservableCollection<string> AvailableModelsForSelectedProvider { get; } = [];
    public ObservableCollection<ResearchConversationSummaryDto> Conversations { get; } = [];
    public ObservableCollection<ResearchMessageDto> Messages { get; } = [];
    public ObservableCollection<TemplateSectionChoice> ActiveTemplateSections { get; } = [];
    public ObservableCollection<EvidenceReferenceDto> PreviewEvidence { get; } = [];
    public ObservableCollection<string> ContextWarnings { get; } = [];
    public ObservableCollection<SavedResearchDraftDto> SavedDrafts { get; } = [];

    [ObservableProperty] public partial bool IsLeftSidebarExpanded { get; set; } = true;
    [ObservableProperty] public partial string ConversationSearchStatusText { get; set; } = string.Empty;
    [ObservableProperty] public partial string SourceSearchQuery { get; set; } = string.Empty;
    [ObservableProperty] public partial string SourceSearchStatusText { get; set; } = string.Empty;

    public event EventHandler? ScrollToLatestMessageRequested;
    [ObservableProperty] public partial AiProviderProfileDto? SelectedProviderProfile { get; set; }
    [ObservableProperty] public partial string? SelectedModelId { get; set; }
    [ObservableProperty] public partial string ActiveProviderModeLabel { get; set; } = "Not Configured";
    [ObservableProperty] public partial string ActiveConnectionStatusLabel { get; set; } = "Not Configured";
    [ObservableProperty] public partial string ActiveCapabilitiesSummary { get; set; } = string.Empty;
    [ObservableProperty] public partial string ManagedCreditsBadge { get; set; } = string.Empty;
    [ObservableProperty] public partial bool ShowManagedCreditsBadge { get; set; }
    [ObservableProperty] public partial bool HasNoConfiguredProvider { get; set; }

    [ObservableProperty] public partial EnumDisplayOption<ResearchContextMode>? SelectedContextModeOption { get; set; }
    [ObservableProperty] public partial EnumDisplayOption<ResearchRequestType>? SelectedRequestTypeOption { get; set; }
    [ObservableProperty] public partial EnumDisplayOption<RetrievalMode>? SelectedRetrievalModeOption { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    public partial bool HasWorkspace { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    public partial bool IsWorkspaceArchived { get; set; }

    [ObservableProperty] public partial string WorkspaceTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string ConversationSearchQuery { get; set; } = string.Empty;
    [ObservableProperty] public partial ResearchConversationSummaryDto? SelectedConversation { get; set; }
    [ObservableProperty] public partial string RenameTitleText { get; set; } = string.Empty;

    [ObservableProperty] public partial string PromptInput { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsGenerating { get; set; }
    [ObservableProperty] public partial bool ShowContextPanel { get; set; } = false;
    [ObservableProperty] public partial bool ShowSuggestedActions { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedModeDescription))]
    public partial ResearchContextMode SelectedMode { get; set; } = ResearchContextMode.SourceGroundedResearch;

    [ObservableProperty] public partial ResearchRequestType SelectedRequestType { get; set; } = ResearchRequestType.SourceGroundedQuestion;
    [ObservableProperty] public partial RetrievalMode SelectedRetrievalMode { get; set; } = RetrievalMode.Hybrid;
    [ObservableProperty] public partial TemplateSectionChoice? SelectedSection { get; set; }

    [ObservableProperty] public partial bool IncludeResearchStarter { get; set; } = true;
    [ObservableProperty] public partial bool IncludeActiveTemplate { get; set; } = true;
    [ObservableProperty] public partial bool IncludeAcademicRetrieval { get; set; } = true;
    [ObservableProperty] public partial bool IncludeProjectEvidence { get; set; }
    [ObservableProperty] public partial bool IncludeResearchNotes { get; set; } = true;
    [ObservableProperty] public partial bool AuthorizeExternalAiSession { get; set; }

    [ObservableProperty] public partial string ContextPreviewSummary { get; set; } = "Click 'Preview Context' to inspect exact sources, research notes, section guidance, and estimated input tokens before sending.";
    [ObservableProperty] public partial string LastUsageSummary { get; set; } = "No generation run yet in this conversation.";
    [ObservableProperty] public partial string SavedDraftsHeader { get; set; } = "SAVED RESEARCH DRAFTS (0)";
    [ObservableProperty] public partial string? InspectedCitationDetail { get; set; }
    [ObservableProperty] public partial bool HasInspectedCitation { get; set; }

    public bool IsEditable => HasWorkspace && !IsWorkspaceArchived;
    public bool HasSelectedConversation => SelectedConversation is not null;

    public string SelectedModeDescription => SelectedMode switch
    {
        ResearchContextMode.GeneralResearch => "General Research: Ask exploratory questions using your project context. General AI answers are not verified academic citations.",
        ResearchContextMode.SourceGroundedResearch => "Source-Grounded Research: Grounded strictly in retrieved passages from your workspace's indexed academic sources.",
        ResearchContextMode.SectionAssistance => "Section Assistance: Follows your active institutional template section's purpose, required topics, and writing preferences.",
        ResearchContextMode.ProjectDocumentation => "Project Documentation: Uses confirmed project facts and explicitly eligible technical evidence (excluding local-only/secret files).",
        ResearchContextMode.AcademicWritingImprovement => "Academic Writing Improvement: Refines clarity, coherence, flow, and natural scholarly tone without fabricating citations.",
        ResearchContextMode.AiDraftPreparation => "AI Draft Preparation: Produces structured, reviewable section drafts anchored to your template guidance and retrieved evidence.",
        _ => string.Empty
    };

    partial void OnSelectedConversationChanged(ResearchConversationSummaryDto? value)
    {
        OnPropertyChanged(nameof(HasSelectedConversation));
        if (_isLoading) return;
        if (value is null)
        {
            Messages.Clear();
            RenameTitleText = string.Empty;
            return;
        }
        RenameTitleText = value.Title;
        _ = LoadConversationDetailAsync(value.Id);
    }

    protected override async Task OnNavigatedToAsync()
    {
        _workspaceContext.Changed += OnWorkspaceContextChanged;
        if (_currentUser is not null) _currentUser.Changed += OnAssistantSessionChanged;
        await LoadForActiveWorkspaceAsync();
    }

    public override void OnNavigatedFrom()
    {
        _workspaceContext.Changed -= OnWorkspaceContextChanged;
        if (_currentUser is not null) _currentUser.Changed -= OnAssistantSessionChanged;
        ClearAssistantContext();
        _genCts?.Cancel();
    }

    partial void OnSelectedContextModeOptionChanged(EnumDisplayOption<ResearchContextMode>? value)
    {
        if (value is not null && SelectedMode != value.Value)
        {
            SelectedMode = value.Value;
        }
    }

    partial void OnSelectedRequestTypeOptionChanged(EnumDisplayOption<ResearchRequestType>? value)
    {
        if (value is not null && SelectedRequestType != value.Value)
        {
            SelectedRequestType = value.Value;
        }
    }

    partial void OnSelectedRetrievalModeOptionChanged(EnumDisplayOption<RetrievalMode>? value)
    {
        if (value is not null && SelectedRetrievalMode != value.Value)
        {
            SelectedRetrievalMode = value.Value;
        }
    }

    partial void OnSelectedProviderProfileChanged(AiProviderProfileDto? value)
    {
        AvailableModelsForSelectedProvider.Clear();
        if (value is null)
        {
            SelectedModelId = null;
            ActiveProviderModeLabel = "Not Configured";
            ActiveConnectionStatusLabel = "Not Configured";
            ActiveCapabilitiesSummary = "Configure a personal, local, or Skilite Cloud provider in AI Providers.";
            ShowManagedCreditsBadge = false;
            HasNoConfiguredProvider = AvailableProviderProfiles.Count == 0;
            return;
        }

        HasNoConfiguredProvider = false;
        ActiveProviderModeLabel = value.AdapterKind switch
        {
            AiAdapterKind.OllamaLocal => "Local AI",
            AiAdapterKind.SkiliteCloudManaged => "Skilite Cloud AI",
            _ => "Personal API"
        };
        ActiveConnectionStatusLabel = value.StatusBadgeText;

        var genModels = value.Models.Where(m => m.SupportsTextGeneration || !m.CapabilitiesKnown).Select(m => m.ModelId).ToList();
        if (genModels.Count == 0)
        {
            genModels = value.Models.Select(m => m.ModelId).ToList();
        }
        foreach (var m in genModels) AvailableModelsForSelectedProvider.Add(m);
        if (string.IsNullOrWhiteSpace(SelectedModelId) || !AvailableModelsForSelectedProvider.Contains(SelectedModelId))
        {
            SelectedModelId = AvailableModelsForSelectedProvider.FirstOrDefault();
        }

        var supportsEmb = value.Models.Any(m => m.SupportsEmbeddings);
        ActiveCapabilitiesSummary = supportsEmb
            ? "Text Generation · Embeddings"
            : "Text Generation (uses separate embedding provider or local keyword fallback)";

        ShowManagedCreditsBadge = value.AdapterKind == AiAdapterKind.SkiliteCloudManaged;
        if (ShowManagedCreditsBadge)
        {
            _ = RefreshManagedCreditsBadgeAsync();
        }
    }

    [RelayCommand]
    private void ToggleLeftSidebar() => IsLeftSidebarExpanded = !IsLeftSidebarExpanded;

    [RelayCommand]
    private void ToggleContextPanel() => ShowContextPanel = !ShowContextPanel;

    [RelayCommand]
    private void ToggleSuggestedActions() => ShowSuggestedActions = !ShowSuggestedActions;

    [RelayCommand]
    private void OpenWorkspaces() => _navigationService.NavigateTo(AppRoutes.Workspaces);

    [RelayCommand]
    private void OpenSettings() => _navigationService.NavigateTo(AppRoutes.Settings);

    [RelayCommand]
    private void OpenAiProviders() => _navigationService.NavigateTo(AppRoutes.AiProviders);

    [RelayCommand]
    private void OpenPlansAndBilling() => _navigationService.NavigateTo(AppRoutes.PlansBilling);

    [RelayCommand]
    private void ApplySuggestedAction(SuggestedResearchAction? action)
    {
        if (action is null) return;
        SelectedMode = action.Mode;
        SelectedRequestType = action.RequestType;
        SelectedContextModeOption = ContextModeOptions.FirstOrDefault(o => o.Value == action.Mode);
        SelectedRequestTypeOption = RequestTypeOptions.FirstOrDefault(o => o.Value == action.RequestType);
        var sectionLabel = SelectedSection?.SectionId.HasValue == true ? SelectedSection.DisplayLabel : null;
        PromptInput = action.PromptFactory(
            string.IsNullOrWhiteSpace(WorkspaceTitle) ? "this research project" : WorkspaceTitle,
            sectionLabel);
    }

    [RelayCommand]
    private async Task SearchConversationsAsync()
    {
        if (!_loadedWorkspaceId.HasValue) return;
        var scope = CaptureAssistantScope();
        var list = await _conversationService.ListAsync(_loadedWorkspaceId.Value, ConversationSearchQuery);
        if (!IsAssistantScopeCurrent(scope)) return;
        ConversationSearchStatusText = string.IsNullOrWhiteSpace(ConversationSearchQuery)
            ? string.Empty
            : (list.Count == 0
                ? $"No conversations matched \"{ConversationSearchQuery.Trim()}\"."
                : $"Found {list.Count} matching conversation(s).");
        _isLoading = true;
        try
        {
            var prevId = SelectedConversation?.Id;
            Conversations.Clear();
            foreach (var c in list) Conversations.Add(c);
            SelectedConversation = prevId.HasValue ? Conversations.FirstOrDefault(c => c.Id == prevId.Value) : Conversations.FirstOrDefault();
        }
        finally
        {
            _isLoading = false;
        }

        if (SelectedConversation is not null)
        {
            RenameTitleText = SelectedConversation.Title;
            await LoadConversationDetailAsync(SelectedConversation.Id);
            ScrollToLatestMessageRequested?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            Messages.Clear();
        }
    }

    [RelayCommand]
    private async Task ClearConversationSearchAsync()
    {
        ConversationSearchQuery = string.Empty;
        ConversationSearchStatusText = string.Empty;
        await SearchConversationsAsync();
    }

    [RelayCommand]
    private async Task SearchIndexedSourcesAsync()
    {
        if (!_loadedWorkspaceId.HasValue) return;
        var scope = CaptureAssistantScope();
        var query = string.IsNullOrWhiteSpace(SourceSearchQuery) ? PromptInput : SourceSearchQuery.Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            SourceSearchStatusText = "Enter a topic or keyword to search indexed academic sources.";
            return;
        }

        await RunBusyAsync(async () =>
        {
            var snapshot = await _contextService.BuildSnapshotAsync(new BuildResearchContextRequest(
                WorkspaceId: _loadedWorkspaceId.Value,
                UserPrompt: query,
                Mode: ResearchContextMode.SourceGroundedResearch,
                RequestType: ResearchRequestType.SourceGroundedQuestion,
                SelectedSectionId: SelectedSection?.SectionId,
                ConversationId: SelectedConversation?.Id,
                RetrievalMode: SelectedRetrievalMode,
                IncludeResearchStarter: false,
                IncludeActiveTemplate: false,
                IncludeAcademicRetrieval: true,
                IncludeProjectEvidence: IncludeProjectEvidence,
                IncludeResearchNotes: IncludeResearchNotes,
                ProviderProfileIdOverride: SelectedProviderProfile?.Id,
                ModelIdOverride: SelectedModelId));

            if (!IsAssistantScopeCurrent(scope)) return;
            ApplyContextPreview(snapshot.Context, _contextService.FormatReadablePreview(snapshot));
            ShowContextPanel = true;
            SourceSearchStatusText = PreviewEvidence.Count == 0
                ? $"No indexed academic source passages matched \"{query}\"."
                : $"Retrieved {PreviewEvidence.Count} supporting passage(s) from indexed workspace sources.";
        }, "Searching indexed academic sources…", "Source search failed.", _logger);
    }

    [RelayCommand]
    private async Task NewConversationAsync()
    {
        if (!IsEditable || !_loadedWorkspaceId.HasValue) return;
        var scope = CaptureAssistantScope();

        await RunBusyAsync(async () =>
        {
            var created = await _conversationService.CreateAsync(
                _loadedWorkspaceId.Value,
                "New Research Conversation",
                SelectedMode,
                SelectedSection?.SectionId);
            if (!IsAssistantScopeCurrent(scope)) return;

            await SearchConversationsAsync();
            SelectedConversation = Conversations.FirstOrDefault(c => c.Id == created.Id);
        }, "Creating conversation…", "Could not create conversation.", _logger);
    }

    [RelayCommand]
    private async Task RenameConversationAsync()
    {
        if (!IsEditable || !_loadedWorkspaceId.HasValue || SelectedConversation is null || string.IsNullOrWhiteSpace(RenameTitleText)) return;

        await RunBusyAsync(async () =>
        {
            await _conversationService.RenameAsync(_loadedWorkspaceId.Value, SelectedConversation.Id, RenameTitleText.Trim());
            await SearchConversationsAsync();
            _notifications.ShowSuccess("Conversation renamed", "Updated conversation title.");
        }, "Renaming conversation…", "Could not rename conversation.", _logger);
    }

    [RelayCommand]
    private async Task DeleteConversationAsync()
    {
        if (!IsEditable || !_loadedWorkspaceId.HasValue || SelectedConversation is null) return;
        var scope = CaptureAssistantScope();
        var conversationId = SelectedConversation.Id;

        var confirmed = await _dialogService.ConfirmAsync(
            "Delete conversation?",
            $"Permanently delete \"{SelectedConversation.Title}\" and all its messages and citation anchors?",
            "Delete",
            "Cancel",
            isDestructive: true);
        if (!confirmed || !IsAssistantScopeCurrent(scope) || SelectedConversation?.Id != conversationId) return;

        await RunBusyAsync(async () =>
        {
            await _conversationService.DeleteAsync(scope.Workspace, conversationId);
            if (!IsAssistantScopeCurrent(scope)) return;
            await SearchConversationsAsync();
            _notifications.Show("Conversation deleted", "Conversation removed.");
        }, "Deleting conversation…", "Could not delete conversation.", _logger);
    }

    [RelayCommand]
    private async Task PreviewContextAsync()
    {
        if (!_loadedWorkspaceId.HasValue) return;
        var scope = CaptureAssistantScope();

        await RunBusyAsync(async () =>
        {
            var prompt = string.IsNullOrWhiteSpace(PromptInput) ? "Preview workspace research context" : PromptInput.Trim();
            var snapshot = await _contextService.BuildSnapshotAsync(new BuildResearchContextRequest(
                WorkspaceId: _loadedWorkspaceId.Value,
                UserPrompt: prompt,
                Mode: SelectedMode,
                RequestType: SelectedRequestType,
                SelectedSectionId: SelectedSection?.SectionId,
                ConversationId: SelectedConversation?.Id,
                RetrievalMode: SelectedRetrievalMode,
                IncludeResearchStarter: IncludeResearchStarter,
                IncludeActiveTemplate: IncludeActiveTemplate,
                IncludeAcademicRetrieval: IncludeAcademicRetrieval,
                IncludeProjectEvidence: IncludeProjectEvidence,
                IncludeResearchNotes: IncludeResearchNotes,
                IncludeRelatedWriting: IncludeRelatedWriting,
                IncludeApprovedQuestionnaireFindings: IncludeApprovedFindings,
                SelectedTextExcerpt: SelectedTextContext,
                ProviderProfileIdOverride: SelectedProviderProfile?.Id,
                ModelIdOverride: SelectedModelId));

            if (!IsAssistantScopeCurrent(scope)) return;
            ApplyContextPreview(snapshot.Context, _contextService.FormatReadablePreview(snapshot));
        }, "Assembling local context preview…", "Could not build research context preview.", _logger);
    }

    [RelayCommand]
    private async Task SendMessageAsync()
    {
        if (!IsEditable || !_loadedWorkspaceId.HasValue || IsGenerating) return;
        var scope = CaptureAssistantScope();
        if (string.IsNullOrWhiteSpace(PromptInput))
        {
            ErrorMessage = "Enter a research question or section request first.";
            return;
        }

        if (!await EnsureExternalAiConsentAsync() || !IsAssistantScopeCurrent(scope)) return;

        // Auto-create a conversation if none is selected yet.
        if (SelectedConversation is null)
        {
            await NewConversationAsync();
            if (!IsAssistantScopeCurrent(scope)) return;
            if (SelectedConversation is null) return;
        }

        var convId = SelectedConversation.Id;
        var promptText = PromptInput.Trim();
        PromptInput = string.Empty;
        ErrorMessage = null;

        _genCts?.Cancel();
        _genCts = new CancellationTokenSource();
        IsGenerating = true;

        try
        {
            var outcome = await _generationService.SendMessageAsync(new SendResearchMessageRequest(
                ConversationId: convId,
                WorkspaceId: _loadedWorkspaceId.Value,
                UserPrompt: promptText,
                Mode: SelectedMode,
                RequestType: SelectedRequestType,
                UserAuthorizedExternalTransmission: true,
                SelectedSectionId: SelectedSection?.SectionId,
                RetrievalMode: SelectedRetrievalMode,
                IncludeResearchStarter: IncludeResearchStarter,
                IncludeActiveTemplate: IncludeActiveTemplate,
                IncludeAcademicRetrieval: IncludeAcademicRetrieval,
                IncludeProjectEvidence: IncludeProjectEvidence,
                ProviderProfileIdOverride: SelectedProviderProfile?.Id,
                ModelIdOverride: SelectedModelId,
                IncludeResearchNotes: IncludeResearchNotes,
                IncludeApprovedQuestionnaireFindings: IncludeApprovedFindings,
                IncludeRelatedWriting: IncludeRelatedWriting,
                SelectedTextExcerpt: string.IsNullOrWhiteSpace(SelectedTextContext) ? null : SelectedTextContext), _genCts.Token);
            if (!IsAssistantScopeCurrent(scope) || SelectedConversation?.Id != convId) return;

            if (outcome.ContextUsed is not null)
            {
                ApplyContextPreview(outcome.ContextUsed, null);
            }

            if (!outcome.Succeeded)
            {
                ErrorMessage = outcome.ErrorMessage ?? "AI generation did not succeed.";
                if (string.IsNullOrWhiteSpace(PromptInput)) PromptInput = promptText;
            }

            // Clear stale conversation search filter if it would hide the active conversation receiving a response.
            if (!string.IsNullOrWhiteSpace(ConversationSearchQuery))
            {
                ConversationSearchQuery = string.Empty;
                ConversationSearchStatusText = string.Empty;
            }

            await SearchConversationsAsync();
            await LoadConversationDetailAsync(convId);
            if (!IsAssistantScopeCurrent(scope)) return;
            ScrollToLatestMessageRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (OperationCanceledException)
        {
            if (IsAssistantScopeCurrent(scope)) _notifications.Show("Generation cancelled", "The AI generation request was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AI research generation failed.");
            if (IsAssistantScopeCurrent(scope)) ErrorMessage = ex.Message;
        }
        finally
        {
            if (IsAssistantScopeCurrent(scope)) IsGenerating = false;
        }
    }

    [RelayCommand]
    private void CancelGeneration() => _genCts?.Cancel();

    [RelayCommand]
    private async Task RegenerateLastResponseAsync()
    {
        if (!IsEditable || !_loadedWorkspaceId.HasValue || SelectedConversation is null || IsGenerating) return;
        var scope = CaptureAssistantScope();
        var conversationId = SelectedConversation.Id;
        if (!await EnsureExternalAiConsentAsync() || !IsAssistantScopeCurrent(scope) || SelectedConversation?.Id != conversationId) return;

        _genCts?.Cancel();
        _genCts = new CancellationTokenSource();
        IsGenerating = true;
        try
        {
            var outcome = await _generationService.RegenerateLastResponseAsync(
                scope.Workspace, conversationId, userAuthorizedExternalTransmission: true, _genCts.Token);
            if (!IsAssistantScopeCurrent(scope) || SelectedConversation?.Id != conversationId) return;
            if (!outcome.Succeeded) ErrorMessage = outcome.ErrorMessage;
            await LoadConversationDetailAsync(conversationId);
        }
        catch (OperationCanceledException)
        {
            if (IsAssistantScopeCurrent(scope)) _notifications.Show("Regeneration cancelled", "The regeneration request was cancelled.");
        }
        catch (Exception ex)
        {
            if (IsAssistantScopeCurrent(scope)) ErrorMessage = ex.Message;
        }
        finally
        {
            if (IsAssistantScopeCurrent(scope)) IsGenerating = false;
        }
    }

    [RelayCommand]
    private Task ExpandMessageAsync(ResearchMessageDto? msg) =>
        TransformMessageInternalAsync(msg, WritingTransformAction.Expand);

    [RelayCommand]
    private Task ShortenMessageAsync(ResearchMessageDto? msg) =>
        TransformMessageInternalAsync(msg, WritingTransformAction.Shorten);

    [RelayCommand]
    private Task ImproveToneAsync(ResearchMessageDto? msg) =>
        TransformMessageInternalAsync(msg, WritingTransformAction.ImproveAcademicTone);

    private async Task TransformMessageInternalAsync(ResearchMessageDto? msg, WritingTransformAction action)
    {
        if (!IsEditable || !_loadedWorkspaceId.HasValue || SelectedConversation is null || msg is null || IsGenerating) return;
        if (!Messages.Contains(msg)) return;
        var scope = CaptureAssistantScope();
        var conversationId = SelectedConversation.Id;
        if (!await EnsureExternalAiConsentAsync() || !IsAssistantScopeCurrent(scope) || SelectedConversation?.Id != conversationId) return;

        _genCts?.Cancel();
        _genCts = new CancellationTokenSource();
        IsGenerating = true;
        ErrorMessage = null;
        try
        {
            var outcome = await _generationService.TransformMessageAsync(
                scope.Workspace, conversationId, msg.Id, action,
                userAuthorizedExternalTransmission: true, _genCts.Token);
            if (!IsAssistantScopeCurrent(scope) || SelectedConversation?.Id != conversationId) return;
            if (!outcome.Succeeded) ErrorMessage = outcome.ErrorMessage;
            await LoadConversationDetailAsync(conversationId);
        }
        catch (OperationCanceledException)
        {
            if (IsAssistantScopeCurrent(scope)) _notifications.Show("Transform cancelled", "The writing refinement request was cancelled.");
        }
        catch (Exception ex)
        {
            if (IsAssistantScopeCurrent(scope)) ErrorMessage = ex.Message;
        }
        finally
        {
            if (IsAssistantScopeCurrent(scope)) IsGenerating = false;
        }
    }

    [RelayCommand]
    private async Task SaveAsResearchDraftAsync(ResearchMessageDto? msg)
    {
        if (!IsEditable || !_loadedWorkspaceId.HasValue || msg is null || string.IsNullOrWhiteSpace(msg.Content)) return;
        if (!Messages.Contains(msg)) return;
        var scope = CaptureAssistantScope();

        await RunBusyAsync(async () =>
        {
            var title = SelectedSection?.SectionId.HasValue == true
                ? $"Draft — {SelectedSection.DisplayLabel}"
                : $"Draft — {SelectedConversation?.Title ?? WorkspaceTitle}";

            var citationsSummary = msg.Citations.Count > 0
                ? string.Join("; ", msg.Citations.Select(c => $"{c.SourceTitle} ({c.LocationLabel})"))
                : null;

            await _draftService.SaveAsync(new SaveResearchDraftRequest(
                WorkspaceId: _loadedWorkspaceId.Value,
                Title: title,
                Content: msg.Content,
                ContextMode: msg.ContextMode,
                SourceConversationId: msg.ConversationId,
                SourceMessageId: msg.Id,
                TargetTemplateSectionId: msg.SelectedSectionId ?? SelectedSection?.SectionId,
                ModelUsed: msg.ModelUsed,
                StarterContextRevision: msg.StarterContextRevision,
                ActiveTemplateRevision: msg.ActiveTemplateRevision,
                ProvisionalCitationsSummary: citationsSummary));
            if (!IsAssistantScopeCurrent(scope)) return;

            await LoadSavedDraftsAsync();
            _notifications.ShowSuccess("Saved as research draft", "Draft stored safely for review in the Research Writer (no existing content overwritten).");
        }, "Saving research draft…", "Could not save research draft.", _logger);
    }

    [RelayCommand]
    private async Task DeleteSavedDraftAsync(SavedResearchDraftDto? draft)
    {
        if (!IsEditable || !_loadedWorkspaceId.HasValue || draft is null) return;

        var ok = await _dialogService.ConfirmAsync(
            "Delete saved draft?",
            $"Remove saved draft \"{draft.Title}\"?",
            "Delete",
            "Cancel",
            isDestructive: true);
        if (!ok) return;

        await RunBusyAsync(async () =>
        {
            await _draftService.DeleteAsync(_loadedWorkspaceId.Value, draft.Id);
            await LoadSavedDraftsAsync();
            _notifications.Show("Draft removed", "Saved research draft deleted.");
        }, "Deleting draft…", "Could not delete saved draft.", _logger);
    }

    [RelayCommand]
    private void CopyDraftContent(SavedResearchDraftDto? draft)
    {
        if (draft is null || !SavedDrafts.Contains(draft) || string.IsNullOrWhiteSpace(draft.Content)) return;
        Clipboard.SetText(draft.Content);
        _notifications.ShowSuccess("Copied", "Saved draft copied to clipboard.");
    }

    [RelayCommand]
    private void CopyMessageContent(ResearchMessageDto? msg)
    {
        if (msg is null || !Messages.Contains(msg) || string.IsNullOrWhiteSpace(msg.Content)) return;
        Clipboard.SetText(msg.Content);
        _notifications.ShowSuccess("Copied", "Response copied to clipboard.");
    }

    [RelayCommand]
    private void InspectCitation(CitationAnchorDto? citation)
    {
        if (citation is null) return;

        var link = Messages
            .SelectMany(m => m.EvidenceLinks)
            .FirstOrDefault(e => e.EvidenceRefId == citation.EvidenceRefId);

        var excerpt = link?.PassageExcerpt
            ?? PreviewEvidence.FirstOrDefault(e => e.EvidenceRefId == citation.EvidenceRefId)?.RetrievedPassage
            ?? citation.ClaimExcerpt
            ?? "Passage excerpt available in Sources and Evidence library.";

        var similarityText = link?.CosineSimilarity.HasValue == true
            ? $" · Similarity: {link.CosineSimilarity.Value:F2}"
            : string.Empty;

        InspectedCitationDetail =
            $"Source: {citation.SourceTitle}\n" +
            $"Location: {citation.LocationLabel} · Status: {citation.ReviewStatus}{similarityText}\n" +
            $"EvidenceRefId: {citation.EvidenceRefId:D}\n" +
            $"Supporting passage: {excerpt}";
        HasInspectedCitation = true;
    }

    [RelayCommand]
    private void DismissInspectedCitation()
    {
        InspectedCitationDetail = null;
        HasInspectedCitation = false;
    }

    private async Task<bool> EnsureExternalAiConsentAsync()
    {
        if (AuthorizeExternalAiSession) return true;

        var ok = await _dialogService.ConfirmAsync(
            "Authorize external AI request?",
            "Sending this request will transmit the selected workspace context, recent conversation, optional manuscript excerpts, selected passage and retrieved evidence to your configured AI provider. Review the context and remove private information from your own text before sending. Stored credentials are excluded. Proceed?",
            "Authorize & Send",
            "Cancel");
        if (!ok) return false;
        AuthorizeExternalAiSession = true;
        return true;
    }

    private async Task LoadForActiveWorkspaceAsync()
    {
        var active = _workspaceContext.Current;
        ClearAssistantContext();
        if (_currentUser is not null && (!_currentUser.IsAuthenticated || _currentUser.IsLocked)) active = null;
        if (active is null)
        {
            _loadedWorkspaceId = null;
            HasWorkspace = false;
            IsWorkspaceArchived = false;
            WorkspaceTitle = string.Empty;
            Conversations.Clear();
            Messages.Clear();
            ActiveTemplateSections.Clear();
            PreviewEvidence.Clear();
            ContextWarnings.Clear();
            SavedDrafts.Clear();
            SavedDraftsHeader = "SAVED RESEARCH DRAFTS (0)";
            DismissInspectedCitation();
            return;
        }

        _loadedWorkspaceId = active.Id;
        _assistantOwner = _currentUser?.ResearcherId ?? active.OwnerResearcherId;
        _assistantSession = _currentUser?.ActiveSessionId;
        var scope = CaptureAssistantScope();
        HasWorkspace = true;

        await RunBusyAsync(async () =>
        {
            var ws = await _workspaceService.GetByIdAsync(active.Id);
            if (!IsAssistantScopeCurrent(scope)) return;
            if (ws is null)
            {
                HasWorkspace = false;
                return;
            }

            WorkspaceTitle = ws.Title;
            IsWorkspaceArchived = ws.Status == WorkspaceStatus.Archived;
            DismissInspectedCitation();

            // Load active template sections for Section Assistance and Draft Preparation modes.
            ActiveTemplateSections.Clear();
            ActiveTemplateSections.Add(new TemplateSectionChoice(null, "None (General workspace context)"));
            var activeTpl = await _templateService.GetActiveForWorkspaceAsync(active.Id);
            if (!IsAssistantScopeCurrent(scope)) return;
            if (activeTpl is not null)
            {
                foreach (var sec in activeTpl.Sections)
                {
                    ActiveTemplateSections.Add(new TemplateSectionChoice(sec.Id, sec.DisplayTitle));
                }
            }
            SelectedSection = ActiveTemplateSections.FirstOrDefault();

            await LoadProviderSelectorAsync(active.Id);
            if (!IsAssistantScopeCurrent(scope)) return;
            await SearchConversationsAsync();
            if (!IsAssistantScopeCurrent(scope)) return;
            await LoadSavedDraftsAsync();
            ShowSuggestedActions = Messages.Count == 0;
        }, "Loading AI Research Assistant…", "Could not load AI Research Assistant.", _logger);
    }

    private async Task LoadProviderSelectorAsync(Guid workspaceId)
    {
        var scope = CaptureAssistantScope();
        if (_providerProfileService is null || (_currentUser?.IsGuest == true))
        {
            HasNoConfiguredProvider = true;
            return;
        }

        try
        {
            var profiles = await _providerProfileService.ListForCurrentResearcherAsync();
            if (!IsAssistantScopeCurrent(scope)) return;
            var enabled = profiles.Where(p => p.IsEnabled).ToList();
            AvailableProviderProfiles.Clear();
            foreach (var p in enabled) AvailableProviderProfiles.Add(p);

            AiProviderProfileDto? preferred = null;
            string? preferredModel = null;
            if (_routingService is not null)
            {
                var route = await _routingService.ResolveRouteAsync(AiTaskRole.ResearchAssistant, workspaceId);
                if (!IsAssistantScopeCurrent(scope)) return;
                if (route is not null)
                {
                    preferred = AvailableProviderProfiles.FirstOrDefault(p => p.Id == route.Value.Profile.Id);
                    preferredModel = route.Value.ModelId;
                }
            }

            preferred ??= AvailableProviderProfiles.FirstOrDefault(p => p.IsDefaultGeneration)
                       ?? AvailableProviderProfiles.FirstOrDefault();

            SelectedProviderProfile = preferred;
            if (!string.IsNullOrWhiteSpace(preferredModel) && AvailableModelsForSelectedProvider.Contains(preferredModel))
            {
                SelectedModelId = preferredModel;
            }
            HasNoConfiguredProvider = AvailableProviderProfiles.Count == 0;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not load AI provider selector state.");
        }
    }

    private async Task RefreshManagedCreditsBadgeAsync()
    {
        var scope = CaptureAssistantScope();
        if (_cloudConnectionService is null)
        {
            ManagedCreditsBadge = "Skilite Cloud AI";
            return;
        }

        try
        {
            var status = await _cloudConnectionService.GetStatusAsync(refreshFromServer: false);
            if (!IsAssistantScopeCurrent(scope)) return;
            if (!status.IsLinked)
            {
                ManagedCreditsBadge = "Not Linked — Open Plans & Billing";
            }
            else if (!status.ManagedAiEnabled)
            {
                ManagedCreditsBadge = $"{status.PlanTier} Plan — Upgrade for Managed AI";
            }
            else
            {
                ManagedCreditsBadge = $"{status.PlanTier} Plan · Managed AI Active";
            }
        }
        catch
        {
            ManagedCreditsBadge = "Skilite Cloud AI";
        }
    }

    private static IReadOnlyList<EnumDisplayOption<ResearchContextMode>> BuildContextModeOptions() =>
    [
        new(ResearchContextMode.SourceGroundedResearch, "Source-Grounded Research"),
        new(ResearchContextMode.GeneralResearch, "General Research"),
        new(ResearchContextMode.SectionAssistance, "Section Assistance"),
        new(ResearchContextMode.ProjectDocumentation, "Technical Documentation"),
        new(ResearchContextMode.AcademicWritingImprovement, "Academic Writing Improvement"),
        new(ResearchContextMode.AiDraftPreparation, "AI Draft Preparation")
    ];

    private static IReadOnlyList<EnumDisplayOption<ResearchRequestType>> BuildRequestTypeOptions() =>
    [
        new(ResearchRequestType.SourceGroundedQuestion, "Source-Grounded Question"),
        new(ResearchRequestType.GeneralQuestion, "General Research Question"),
        new(ResearchRequestType.TopicExplanation, "Topic Explanation"),
        new(ResearchRequestType.BackgroundGeneration, "Background Context"),
        new(ResearchRequestType.ProblemStatementAssistance, "Problem Statement"),
        new(ResearchRequestType.ObjectiveRefinement, "Objective Refinement"),
        new(ResearchRequestType.ResearchQuestionSuggestions, "Research Questions"),
        new(ResearchRequestType.LiteratureComparison, "Literature Comparison"),
        new(ResearchRequestType.ResearchGapExploration, "Research Gap Analysis"),
        new(ResearchRequestType.MethodologyAssistance, "Research Methodology"),
        new(ResearchRequestType.TechnicalExplanation, "Technical Documentation"),
        new(ResearchRequestType.SectionDrafting, "Section Drafting"),
        new(ResearchRequestType.SourceSummarization, "Source Summarization"),
        new(ResearchRequestType.EvidenceVerificationAssistance, "Evidence Verification")
    ];

    private static IReadOnlyList<EnumDisplayOption<RetrievalMode>> BuildRetrievalModeOptions() =>
    [
        new(RetrievalMode.Hybrid, "Hybrid (Semantic + Keyword)"),
        new(RetrievalMode.Semantic, "Semantic Vector Search"),
        new(RetrievalMode.LocalKeyword, "Offline Keyword Search")
    ];

    private async Task LoadSavedDraftsAsync()
    {
        if (!_loadedWorkspaceId.HasValue) return;
        var scope = CaptureAssistantScope();
        var list = await _draftService.ListAsync(_loadedWorkspaceId.Value);
        if (!IsAssistantScopeCurrent(scope)) return;
        SavedDrafts.Clear();
        foreach (var d in list) SavedDrafts.Add(d);
        SavedDraftsHeader = $"SAVED RESEARCH DRAFTS ({SavedDrafts.Count})";
    }

    private async Task LoadConversationDetailAsync(Guid conversationId)
    {
        if (!_loadedWorkspaceId.HasValue) return;
        var scope = CaptureAssistantScope();
        var detail = await _conversationService.GetByIdAsync(_loadedWorkspaceId.Value, conversationId);
        if (!IsAssistantScopeCurrent(scope) || SelectedConversation?.Id != conversationId) return;
        Messages.Clear();
        if (detail is null) return;

        foreach (var m in detail.Messages) Messages.Add(m);
        ShowSuggestedActions = Messages.Count == 0;

        var lastAi = detail.Messages.LastOrDefault(m => m.Role == ResearchMessageRole.Assistant);
        LastUsageSummary = lastAi is null
            ? "No AI responses yet in this conversation."
            : $"Last response: {lastAi.ModelUsed ?? "—"} · In: {lastAi.InputTokens:N0} · Out: {lastAi.OutputTokens:N0} · {lastAi.DurationMs} ms · Validated citations: {lastAi.Citations.Count}";
    }

    private void ApplyContextPreview(AssembledResearchContext ctx, string? formattedPreview)
    {
        if (ctx.WorkspaceId != _loadedWorkspaceId || !IsAssistantScopeCurrent(CaptureAssistantScope())) return;
        var providerLabel = !string.IsNullOrWhiteSpace(ctx.ActiveProviderDisplayName)
            ? $"{ctx.ActiveProviderDisplayName} ({ctx.ActiveProviderModeLabel})"
            : ctx.ConfiguredProvider.ToString();

        ContextPreviewSummary = formattedPreview ??
            ($"Provider: {providerLabel} · Model: {ctx.ConfiguredModelId} · " +
             $"Est. input: ~{ctx.EstimatedInputTokens:N0}/{ctx.MaxInputTokenBudget:N0} tokens" +
             (ctx.WasTrimmedForBudget ? " (trimmed)" : string.Empty) +
             $" · Evidence: {ctx.RetrievedAcademicEvidence.Count} academic, {ctx.SelectedProjectEvidence.Count} project" +
             (ctx.UsedKeywordFallback ? " · Keyword fallback" : string.Empty));

        PreviewEvidence.Clear();
        foreach (var e in ctx.RetrievedAcademicEvidence) PreviewEvidence.Add(e);

        ContextWarnings.Clear();
        foreach (var w in ctx.MissingInformationWarnings) ContextWarnings.Add(w);
        foreach (var ex in ctx.ExcludedContextNotes) ContextWarnings.Add(ex);
    }

    private void OnWorkspaceContextChanged(object? sender, EventArgs e)
    {
        if (!_assistantDispatcher.CheckAccess())
        {
            _assistantDispatcher.BeginInvoke(new Action(() => OnWorkspaceContextChanged(sender, e)));
            return;
        }
        ClearAssistantContext();
        _ = LoadForActiveWorkspaceAsync();
    }

    private static IReadOnlyList<SuggestedResearchAction> BuildSuggestedActions() =>
    [
        new("Develop Problem Statement", ResearchContextMode.SectionAssistance, ResearchRequestType.ProblemStatementAssistance,
            (ws, sec) => $"Develop a clear academic problem statement for \"{ws}\"{(sec is not null ? $" targeting section \"{sec}\"" : string.Empty)}, grounded in the workspace Research Starter and retrieved evidence."),
        new("Refine Objectives", ResearchContextMode.SectionAssistance, ResearchRequestType.ObjectiveRefinement,
            (ws, _) => $"Review and refine the specific research objectives for \"{ws}\" so each objective is appropriate to the discipline and methodology, and aligned with the main aim."),
        new("Generate Research Questions", ResearchContextMode.SectionAssistance, ResearchRequestType.ResearchQuestionSuggestions,
            (ws, _) => $"Propose well-scoped academic research questions for \"{ws}\" that directly map to the workspace's specific objectives."),
        new("Explain Concept", ResearchContextMode.GeneralResearch, ResearchRequestType.TopicExplanation,
            (ws, _) => $"Explain the relevant disciplinary concepts underlying \"{ws}\" in clear academic prose suitable for a thesis background."),
        new("Summarize Sources", ResearchContextMode.SourceGroundedResearch, ResearchRequestType.SourceSummarization,
            (ws, _) => $"Summarize the key findings, methods, and limitations across the retrieved academic sources for \"{ws}\" with inline [EVIDENCE_ID:...] markers."),
        new("Compare Existing Systems", ResearchContextMode.SourceGroundedResearch, ResearchRequestType.LiteratureComparison,
            (ws, _) => $"Compare existing software systems and approaches discussed in the retrieved academic sources for \"{ws}\", highlighting strengths and trade-offs."),
        new("Identify Research Gaps", ResearchContextMode.SourceGroundedResearch, ResearchRequestType.ResearchGapExploration,
            (ws, _) => $"Identify concrete, source-supported research gaps in the literature for \"{ws}\" and explain how the proposed software solution addresses them."),
        new("Suggest Methodology", ResearchContextMode.SectionAssistance, ResearchRequestType.MethodologyAssistance,
            (ws, sec) => $"Suggest an appropriate software development and empirical evaluation methodology for \"{ws}\"{(sec is not null ? $" for \"{sec}\"" : string.Empty)}."),
        new("Describe Architecture", ResearchContextMode.ProjectDocumentation, ResearchRequestType.TechnicalExplanation,
            (ws, _) => $"Describe the proposed software architecture, key components, and data flow for \"{ws}\" using only confirmed workspace facts and eligible project evidence."),
        new("Functional & Non-Functional Reqs", ResearchContextMode.ProjectDocumentation, ResearchRequestType.SectionDrafting,
            (ws, _) => $"Draft structured functional and non-functional requirements for \"{ws}\" grounded in the Research Starter and eligible project evidence."),
        new("Prepare Chapter Outline", ResearchContextMode.AiDraftPreparation, ResearchRequestType.SectionDrafting,
            (ws, sec) => $"Prepare a detailed academic outline for {(sec is not null ? $"\"{sec}\"" : $"the active template chapters")} of \"{ws}\", noting where citations and project evidence are needed."),
        new("Improve Academic Writing", ResearchContextMode.AcademicWritingImprovement, ResearchRequestType.SectionDrafting,
            (ws, _) => $"Improve the clarity, coherence, and natural scholarly tone of the following draft for \"{ws}\" without introducing unsupported claims:\n\n[Paste your draft paragraph here]")
    ];
}
