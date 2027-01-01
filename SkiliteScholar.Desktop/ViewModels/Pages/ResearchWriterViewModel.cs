using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Literature;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Writer;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class WriterOutlineNodeViewModel : ObservableObject
{
    public WriterOutlineNodeViewModel(ResearchDocumentSectionSummaryDto summary)
    {
        Summary = summary;
        SectionId = summary.Id;
        TemplateSectionId = summary.TemplateSectionId;
        ParentSectionId = summary.ParentSectionId;
        DisplayHeading = summary.DisplayHeading;
        WordCount = summary.WordCount;
        CompletionStatus = summary.CompletionStatus;
        IsArchivedByTemplateSync = summary.IsArchivedByTemplateSync;
    }

    public ResearchDocumentSectionSummaryDto Summary { get; private set; }
    public Guid SectionId { get; }
    public Guid? TemplateSectionId { get; }
    public Guid? ParentSectionId { get; }
    public ObservableCollection<WriterOutlineNodeViewModel> Children { get; } = [];

    [ObservableProperty] public partial string DisplayHeading { get; set; }
    [ObservableProperty] public partial int WordCount { get; set; }
    [ObservableProperty] public partial SectionCompletionStatus CompletionStatus { get; set; }
    [ObservableProperty] public partial bool IsArchivedByTemplateSync { get; set; }
    [ObservableProperty] public partial bool IsExpanded { get; set; } = true;
    [ObservableProperty] public partial bool IsSelected { get; set; }

    public string StatusBadgeText => IsArchivedByTemplateSync
        ? "Archived"
        : CompletionStatus switch
        {
            SectionCompletionStatus.Reviewed => "Reviewed",
            SectionCompletionStatus.DraftComplete => "Draft Done",
            SectionCompletionStatus.InProgress => "In Progress",
            _ => "Not Started"
        };

    public string WordCountDisplay => WordCount > 0 ? $"{WordCount:N0} w" : "—";

    public void UpdateMetrics(int words, SectionCompletionStatus status)
    {
        WordCount = words;
        CompletionStatus = status;
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(WordCountDisplay));
    }
}

/// <summary>
/// Phase 7A Native WPF Research Writer ViewModel.
/// Orchestrates template-driven document outline, persistent structured rich-text editing,
/// debounced autosave, crash recovery, saved AI draft insertion, and Guest/Starter/Paid access enforcement.
/// </summary>
public sealed partial class ResearchWriterViewModel : PageViewModel, IDisposable
{
    private readonly IWorkspaceContext _workspaceContext;
    private readonly IWorkspaceStorageService _workspaceStorage;
    private readonly IResearchDocumentService _documentService;
    private readonly IResearchTemplateService _templateService;
    private readonly IResearchStarterContextService _starterContextService;
    private readonly ISavedResearchDraftService _savedDraftService;
    private readonly ISectionAiDraftService _sectionAiDraftService;
    private readonly IVisualAttachmentService _visualAttachmentService;
    private readonly IAcademicQuickCommandRegistry _quickCommandRegistry;
    private readonly IAiProviderProfileService _providerProfileService;
    private readonly IUnifiedReferenceLibraryService _referenceLibraryService;
    private readonly IDocumentCitationService _documentCitationService;
    private readonly IDocumentVersionService _versionService;
    private readonly IManuscriptReviewService _reviewService;
    private readonly IResearchTraceabilityService _traceabilityService;
    private readonly IDiagramStudioService _diagramStudioService;
    private readonly IDocumentFigureService _documentFigureService;
    private readonly IDocumentTableService _documentTableService;
    private readonly ICurrentUserContext _currentUser;
    private readonly IFeatureAccessPolicy _featureAccess;
    private readonly INavigationService _navigationService;
    private readonly IDialogService _dialogService;
    private readonly INotificationService _notifications;
    private readonly ILogger<ResearchWriterViewModel> _logger;
    private readonly SkiliteScholar.Application.Analysis.IStatisticalAnalysisService? _statisticalAnalysisService;
    private readonly SkiliteScholar.Application.Analysis.IResearchAnalysisReportService? _analysisReportService;
    private readonly SkiliteScholar.Application.Export.IManuscriptRecoveryService? _manuscriptRecoveryService;
    private readonly IDiagramRenderingEngine? _diagramRenderingEngine;
    private readonly IAiProviderHealthService? _aiProviderHealthService;
    private readonly IAiModelRoutingService? _aiRoutingService;
    private readonly IAiConfigurationChangeNotifier? _aiConfigChangeNotifier;

    private readonly DispatcherTimer _autosaveTimer;
    private ResearchTemplateDto? _activeTemplate;
    private ResearchDocumentSectionDetailDto? _loadedSection;
    private Guid? _activeDocumentId;
    private Func<(StructuredSectionContent Content, string PlainText)>? _editorContentProvider;
    private bool _disposed;

    public ResearchWriterViewModel(
        IWorkspaceContext workspaceContext,
        IWorkspaceStorageService workspaceStorage,
        IResearchDocumentService documentService,
        IResearchTemplateService templateService,
        IResearchStarterContextService starterContextService,
        ISavedResearchDraftService savedDraftService,
        ISectionAiDraftService sectionAiDraftService,
        IVisualAttachmentService visualAttachmentService,
        IAcademicQuickCommandRegistry quickCommandRegistry,
        IAiProviderProfileService providerProfileService,
        IUnifiedReferenceLibraryService referenceLibraryService,
        IDocumentCitationService documentCitationService,
        IDocumentVersionService versionService,
        IManuscriptReviewService reviewService,
        IResearchTraceabilityService traceabilityService,
        IDiagramStudioService diagramStudioService,
        IDocumentFigureService documentFigureService,
        IDocumentTableService documentTableService,
        ICurrentUserContext currentUser,
        IFeatureAccessPolicy featureAccess,
        INavigationService navigationService,
        IDialogService dialogService,
        INotificationService notifications,
        ILogger<ResearchWriterViewModel> logger,
        SkiliteScholar.Application.Analysis.IStatisticalAnalysisService? statisticalAnalysisService = null,
        SkiliteScholar.Application.Analysis.IResearchAnalysisReportService? analysisReportService = null,
        SkiliteScholar.Application.Export.IManuscriptRecoveryService? manuscriptRecoveryService = null,
        IDiagramRenderingEngine? diagramRenderingEngine = null,
        ReferenceMetadataChanges? metadataChanges = null,
        ReferenceReviewNavigation? referenceReviewNavigation = null,
        IResearchComponentSynchronizationService? researchSynchronization = null,
        IResearchContextChanges? researchContextChanges = null,
        IQuestionnaireWorkflowService? questionnaireWorkflow = null,
        IResearchAnalysisNavigationContext? analysisNavigation = null,
        VisualSectionSelection? visualSectionSelection = null,
        IAiProviderHealthService? aiProviderHealthService = null,
        IAiModelRoutingService? aiRoutingService = null,
        IAiConfigurationChangeNotifier? aiConfigChangeNotifier = null)
        : base(AppRoutes.ResearchWriter)
    {
        _workspaceContext = workspaceContext;
        _visualSectionSelection = visualSectionSelection;
        _aiProviderHealthService = aiProviderHealthService;
        _aiRoutingService = aiRoutingService;
        _aiConfigChangeNotifier = aiConfigChangeNotifier;
        if (_aiConfigChangeNotifier is not null)
        {
            _aiConfigChangeNotifier.Changed += (_, _) =>
            {
                // Clear superseded configuration/compatibility errors when AI config updates.
                if (!IsGeneratingAiDraft && !string.IsNullOrWhiteSpace(AiDraftStatusMessage))
                {
                    AiDraftStatusMessage = string.Empty;
                }
                _ = RefreshWriterAiStatusAsync();
            };
        }
        _researchSynchronization = researchSynchronization;
        _writerQuestionnaireWorkflow = questionnaireWorkflow;
        _writerAnalysisNavigation = analysisNavigation;
        _sharedResearchSubscription = new(researchContextChanges, workspaceContext, RefreshWriterSharedResearchAsync,
            _ => ResearchSynchronizationStatus = "Shared research could not be refreshed. Keep your draft and retry Synchronise Research Components.");
        _workspaceStorage = workspaceStorage;
        _documentService = documentService;
        _templateService = templateService;
        _starterContextService = starterContextService;
        _savedDraftService = savedDraftService;
        _sectionAiDraftService = sectionAiDraftService;
        _visualAttachmentService = visualAttachmentService;
        _quickCommandRegistry = quickCommandRegistry;
        _providerProfileService = providerProfileService;
        _referenceLibraryService = referenceLibraryService;
        _documentCitationService = documentCitationService;
        _versionService = versionService;
        _reviewService = reviewService;
        _traceabilityService = traceabilityService;
        _diagramStudioService = diagramStudioService;
        _documentFigureService = documentFigureService;
        _documentTableService = documentTableService;
        _currentUser = currentUser;
        _featureAccess = featureAccess;
        _navigationService = navigationService;
        _dialogService = dialogService;
        _notifications = notifications;
        _logger = logger;
        _statisticalAnalysisService = statisticalAnalysisService;
        _analysisReportService = analysisReportService;
        _manuscriptRecoveryService = manuscriptRecoveryService;
        _diagramRenderingEngine = diagramRenderingEngine;
        _metadataChanges = metadataChanges;
        _referenceReviewNavigation = referenceReviewNavigation;
        if (_metadataChanges is not null) _metadataChanges.Changed += OnReferenceMetadataChanged;

        _autosaveTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _autosaveTimer.Tick += OnAutosaveTimerTick;

        _workspaceContext.Changed += OnWorkspaceChanged;
        _currentUser.Changed += OnCurrentUserChanged;
        InitializeAiDraftCommands();
    }

    public event EventHandler<ResearchDocumentSectionDetailDto>? SectionContentLoaded;
    public event EventHandler<DocumentFormattingSettingsDto>? FormattingChanged;

    public ObservableCollection<WriterOutlineNodeViewModel> OutlineRoots { get; } = [];
    public ObservableCollection<SavedResearchDraftDto> SavedDrafts { get; } = [];

    public IReadOnlyList<string> FontFamilies { get; } = ["Times New Roman", "Georgia", "Calibri", "Cambria", "Segoe UI", "Arial", "Consolas"];
    public IReadOnlyList<double> FontSizes { get; } = [10, 11, 12, 13, 14, 16, 18, 20, 24];
    public IReadOnlyList<double> LineSpacings { get; } = [1.0, 1.15, 1.5, 2.0];
    public IReadOnlyList<SectionCompletionStatus> CompletionStatuses { get; } =
        [SectionCompletionStatus.NotStarted, SectionCompletionStatus.InProgress, SectionCompletionStatus.DraftComplete, SectionCompletionStatus.Reviewed];

    [ObservableProperty] public partial bool HasActiveWorkspace { get; set; }
    [ObservableProperty] public partial string WorkspaceTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string? WorkspaceRootPath { get; set; }
    [ObservableProperty] public partial string DocumentTitle { get; set; } = string.Empty;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEdit))]
    public partial bool IsReadOnly { get; set; }
    public bool CanEdit => !IsReadOnly;
    [ObservableProperty] public partial bool HasTemplateUpdateAvailable { get; set; }

    [ObservableProperty] public partial bool IsLeftPanelExpanded { get; set; } = true;
    [ObservableProperty] public partial bool IsRightPanelExpanded { get; set; } = true;
    [ObservableProperty] public partial bool IsFindReplaceOpen { get; set; }
    [ObservableProperty] public partial string FindQuery { get; set; } = string.Empty;
    [ObservableProperty] public partial string ReplaceQuery { get; set; } = string.Empty;

    [ObservableProperty] public partial string SelectedFontFamily { get; set; } = "Times New Roman";
    [ObservableProperty] public partial double SelectedFontSize { get; set; } = 12.0;
    [ObservableProperty] public partial double SelectedLineSpacing { get; set; } = 1.5;
    [ObservableProperty] public partial int ZoomPercent { get; set; } = 100;
    [ObservableProperty] public partial bool IsLightPaperMode { get; set; } = true;

    [ObservableProperty] public partial Guid? SelectedSectionId { get; set; }
    [ObservableProperty] public partial string SelectedSectionHeading { get; set; } = "Select a section";
    [ObservableProperty] public partial SectionCompletionStatus SelectedSectionStatus { get; set; } = SectionCompletionStatus.NotStarted;
    [ObservableProperty] public partial int SectionWordCount { get; set; }
    [ObservableProperty] public partial int SectionCharacterCount { get; set; }
    [ObservableProperty] public partial int DocumentTotalWordCount { get; set; }
    [ObservableProperty] public partial int DocumentTotalCharacterCount { get; set; }

    [ObservableProperty] public partial bool HasUnsavedChanges { get; set; }
    [ObservableProperty] public partial string SaveStatusText { get; set; } = "All changes saved";
    [ObservableProperty] public partial string LastSavedDisplay { get; set; } = "Not saved yet";

    // Batch 6A.1: Compact Research Writer AI Status Summary
    [ObservableProperty] public partial string WriterAiProviderStatusSummary { get; set; } = "AI: Checking configuration...";
    [ObservableProperty] public partial string WriterAiWarningMessage { get; set; } = string.Empty;
    [ObservableProperty] public partial bool HasWriterAiWarning { get; set; }

    // Right panel: Template guidance, Project context & Saved Drafts
    [ObservableProperty] public partial string SectionGuidancePurpose { get; set; } = "No specific template guidance for this section.";
    [ObservableProperty] public partial string SectionGuidanceTopics { get; set; } = string.Empty;
    [ObservableProperty] public partial string SectionGuidanceTargetWords { get; set; } = "Flexible";
    [ObservableProperty] public partial string ProjectContextSummary { get; set; } = "Complete Research Starter to view your project topic, aim, and problem summary here.";
    [ObservableProperty] public partial SavedResearchDraftDto? SelectedDraft { get; set; }
    [ObservableProperty] public partial string SelectedDraftPreview { get; set; } = string.Empty;

    // Recovery banner
    [ObservableProperty] public partial bool HasPendingRecovery { get; set; }
    [ObservableProperty] public partial string RecoveryBannerMessage { get; set; } = string.Empty;
    private DocumentRecoverySnapshotDto? _pendingRecoverySnapshot;

    // Phase 7E.3: Main Chapter AI Generation Toggle (MAIN CHAPTER HEADINGS ONLY)
    [ObservableProperty] public partial bool IsSelectedSectionMainChapter { get; set; }
    [ObservableProperty] public partial bool IsSelectedChapterAiGenerationEnabled { get; set; } = true;
    [ObservableProperty] public partial string ChapterAiGenerationExplanation { get; set; } = string.Empty;
    [ObservableProperty] public partial bool HasExistingContentUnderDisabledChapter { get; set; }
    [ObservableProperty] public partial string SelectedChapterWordBreakdownText { get; set; } = string.Empty;
    private bool _suppressChapterToggleCallback;

    public bool IsGuestMode => _currentUser.IsGuest;
    public bool IsEditable => !IsReadOnly;
    public bool CanUseSavedAiDrafts => _featureAccess.Evaluate(AppFeature.AiResearchAssistant).IsAllowed;
    public string GuestDraftRestrictionMessage => FeatureAccessPolicy.GuestAiRestrictionMessage;
    public DocumentFormattingSettingsDto CurrentFormatting => new(
        SelectedFontFamily, SelectedFontSize, SelectedLineSpacing, 6.0,
        IsLightPaperMode ? DocumentPaperAppearance.LightPaper : DocumentPaperAppearance.FollowAppTheme);

    public void RegisterEditorContentProvider(Func<(StructuredSectionContent Content, string PlainText)> provider) =>
        _editorContentProvider = provider;

    public void NotifyEditorContentModified(int liveWords, int liveChars)
    {
        if (IsReadOnly || SelectedSectionId is null) return;
        _editorRevision++;
        SectionWordCount = liveWords;
        SectionCharacterCount = liveChars;
        HasUnsavedChanges = true;
        SaveStatusText = "Unsaved changes…";
        _autosaveTimer.Stop();
        _autosaveTimer.Start();
    }

    protected override async Task OnNavigatedToAsync()
    {
        _writerVisualActive = true;
        OnPropertyChanged(nameof(IsGuestMode));
        OnPropertyChanged(nameof(CanUseSavedAiDrafts));
        await RefreshWriterAiStatusAsync();
        await LoadWorkspaceDocumentAsync();
        if (_researchSynchronization is not null) await RefreshWriterSharedResearchAsync();
        await RestoreQuestionnaireWriterReturnAsync();
    }

    [RelayCommand]
    private void OpenAiProviders() => _navigationService.NavigateTo(AppRoutes.AiProviders);

    private async Task RefreshWriterAiStatusAsync()
    {
        try
        {
            var activeWorkspaceId = _workspaceContext.Current?.Id;
            var effectiveRoute = _aiRoutingService is not null
                ? await _aiRoutingService.ResolveEffectiveRouteAsync(AiTaskRole.AiDraftGeneration, activeWorkspaceId)
                : null;

            if (_aiProviderHealthService is not null)
            {
                var summary = await _aiProviderHealthService.GetDashboardAsync(refreshProviderBalances: false);
                if (summary.IsUsingSkiliteCloudAi)
                {
                    WriterAiProviderStatusSummary = summary.CloudManagedAiEnabled
                        ? "AI: Skilite Cloud"
                        : "AI: Skilite Cloud (Setup required)";
                }
                else if (effectiveRoute is not null)
                {
                    var isLocal = effectiveRoute.Profile.AdapterKind == AiAdapterKind.OllamaLocal;
                    var prefix = isLocal ? "AI: Local" : $"AI: {effectiveRoute.Profile.ProviderDisplayName}";
                    var overrideTag = effectiveRoute.IsIndependentAssignment ? " · Custom task" : string.Empty;
                    WriterAiProviderStatusSummary = $"{prefix} · {effectiveRoute.ModelId}{overrideTag}";
                }
                else
                {
                    WriterAiProviderStatusSummary = $"AI: {summary.ActiveAccessMethodLabel}";
                }

                WriterAiWarningMessage = summary.ActiveWarnings.FirstOrDefault()?.Message ?? string.Empty;
                HasWriterAiWarning = !string.IsNullOrWhiteSpace(WriterAiWarningMessage);
                return;
            }

            if (effectiveRoute is not null)
            {
                var isLocal = effectiveRoute.Profile.AdapterKind == AiAdapterKind.OllamaLocal;
                var prefix = isLocal ? "AI: Local" : $"AI: {effectiveRoute.Profile.ProviderDisplayName}";
                var overrideTag = effectiveRoute.IsIndependentAssignment ? " · Custom task" : string.Empty;
                WriterAiProviderStatusSummary = $"{prefix} · {effectiveRoute.ModelId}{overrideTag}";
                WriterAiWarningMessage = string.Empty;
                HasWriterAiWarning = false;
                return;
            }

            var profiles = await _providerProfileService.ListForCurrentResearcherAsync();
            var gen = profiles.FirstOrDefault(p => p.IsDefaultGeneration && p.IsEnabled)
                ?? profiles.FirstOrDefault(p => p.IsEnabled);
            if (gen is null)
            {
                WriterAiProviderStatusSummary = "AI: Not connected — open Manage AI";
                WriterAiWarningMessage = string.Empty;
                HasWriterAiWarning = false;
                return;
            }

            var model = AiModelRecommendationPolicy.SelectRecommendedGenerationModel(gen.AdapterKind, gen.ProviderPresetId, gen.Models)?.ModelId ?? "Auto";
            WriterAiProviderStatusSummary = $"AI: {gen.ProviderDisplayName} · {model}";
            WriterAiWarningMessage = string.Empty;
            HasWriterAiWarning = false;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Unable to refresh compact Writer AI status summary.");
            WriterAiProviderStatusSummary = "AI: Status unavailable — open Manage AI";
            WriterAiWarningMessage = string.Empty;
            HasWriterAiWarning = false;
        }
    }

    public override void OnNavigatedFrom()
    {
        _writerVisualActive = false;
        ClearWriterVisualScope();
        CancelPendingAiDraft();
        _ = FlushPendingSaveAsync();
    }

    [RelayCommand]
    private async Task LoadWorkspaceDocumentAsync()
    {
        _autosaveTimer.Stop();
        var active = _workspaceContext.Current;
        if (active is null)
        {
            HasActiveWorkspace = false;
            WorkspaceTitle = string.Empty;
            OutlineRoots.Clear();
            SavedDrafts.Clear();
            return;
        }

        HasActiveWorkspace = true;
        WorkspaceTitle = active.Name;
        WorkspaceRootPath = _workspaceStorage.GetWorkspaceRootPath(active.OwnerResearcherId, active.Id);

        await RunBusyAsync(async () =>
        {
            var doc = await _documentService.GetOrInitializeForWorkspaceAsync(active.Id);
            _activeDocumentId = doc.Id;
            _activeTemplate = await _templateService.GetActiveForWorkspaceAsync(active.Id);
            ReplacementTemplates.Clear();
            TemplateReplacementRows.Clear();
            _templateReplacementPreview = null;
            foreach (var template in await _templateService.ListForWorkspaceAsync(active.Id))
                if (template.Status != SkiliteScholar.Domain.Templates.TemplateStatus.Archived) ReplacementTemplates.Add(template);

            DocumentTitle = doc.Title;
            IsReadOnly = doc.IsWorkspaceArchived;
            HasTemplateUpdateAvailable = doc.HasTemplateUpdateAvailable;
            DocumentTotalWordCount = doc.TotalWordCount;
            DocumentTotalCharacterCount = doc.TotalCharacterCount;
            SelectedFontFamily = doc.Formatting.FontFamily;
            SelectedFontSize = doc.Formatting.BodyFontSizePt;
            SelectedLineSpacing = doc.Formatting.LineSpacing;
            IsLightPaperMode = doc.Formatting.PaperAppearance == DocumentPaperAppearance.LightPaper;
            LastSavedDisplay = doc.LastSavedUtc.HasValue
                ? $"Last saved {doc.LastSavedUtc.Value.ToLocalTime():HH:mm:ss}"
                : "Not saved yet";

            BuildOutlineTree(doc.Sections);
            await LoadProjectContextAsync(active.Id);
            await LoadSavedDraftsAsync(active.Id);
            await LoadWorkspaceReferencesForWriterAsync();
            await LoadSavedStatisticalRunsAsync();

            var recoverySnaps = await _documentService.GetPendingRecoverySnapshotsAsync(active.Id);
            _pendingRecoverySnapshot = recoverySnaps.FirstOrDefault(s => s.State == DocumentRecoveryState.UnsavedEdits);
            HasPendingRecovery = _pendingRecoverySnapshot is not null;
            if (_pendingRecoverySnapshot is not null)
            {
                RecoveryBannerMessage = $"Unsaved edits from {_pendingRecoverySnapshot.CapturedUtc.ToLocalTime():g} were found for \"{_pendingRecoverySnapshot.SectionTitle}\" ({_pendingRecoverySnapshot.WordCount:N0} words).";
            }

            var targetId = SelectedSectionId.HasValue && doc.Sections.Any(s => s.Id == SelectedSectionId.Value)
                ? SelectedSectionId.Value
                : doc.Sections.FirstOrDefault(s => !s.IsArchivedByTemplateSync)?.Id ?? doc.Sections.FirstOrDefault()?.Id;

            if (targetId.HasValue)
            {
                await LoadSectionInternalAsync(active.Id, targetId.Value);
            }
        }, "Loading research manuscript…", "Could not load the research document for this workspace.", _logger);
    }

    [RelayCommand]
    private async Task SelectOutlineSectionAsync(WriterOutlineNodeViewModel? node)
    {
        if (node is null || _workspaceContext.Current is null) return;
        if (SelectedSectionId == node.SectionId) return;

        // Cancel any in-flight AI draft for the departing section and clear stale preview cards
        CancelAiDraftGeneration();
        CurrentAiPreview = null;
        PopulateStructuredDraftReviewFromPreview(null);

        await FlushPendingSaveAsync();
        if (HasUnsavedChanges)
        {
            _notifications.ShowWarning("Save required", "Your edits remain in the editor. Retry saving before changing sections.");
            return;
        }
        await LoadSectionInternalAsync(_workspaceContext.Current.Id, node.SectionId);
    }

    [RelayCommand]
    private async Task SaveNowAsync()
    {
        await SaveCurrentSectionCoreAsync(showToast: true);
    }

    [RelayCommand]
    private async Task UpdateSelectedSectionStatusAsync(SectionCompletionStatus status)
    {
        if (IsReadOnly || _workspaceContext.Current is null || !SelectedSectionId.HasValue) return;
        try
        {
            var updated = await _documentService.UpdateSectionStatusAsync(_workspaceContext.Current.Id, SelectedSectionId.Value, status);
            SelectedSectionStatus = updated.CompletionStatus;
            if (_loadedSection is not null)
            {
                _loadedSection = _loadedSection with { CompletionStatus = updated.CompletionStatus, ConcurrencyVersion = updated.ConcurrencyVersion };
            }
            UpdateOutlineNodeMetrics(SelectedSectionId.Value, updated.WordCount, updated.CompletionStatus);
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Status update failed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task SyncWithTemplateAsync()
    {
        if (IsReadOnly || _workspaceContext.Current is null) return;
        await FlushPendingSaveAsync();

        var preview = await _documentService.PreviewTemplateSyncAsync(_workspaceContext.Current.Id);
        if (!preview.HasChanges)
        {
            HasTemplateUpdateAvailable = false;
            _notifications.Show("Up to date", "Your document outline already matches the active template.");
            return;
        }

        var confirmArchive = false;
        if (preview.SectionsToArchiveWithContent > 0)
        {
            var ok = await _dialogService.ConfirmAsync(
                "Archive removed template sections?",
                $"The updated template removes {preview.SectionsToArchiveWithContent} section(s) that already contain written text ({string.Join(", ", preview.AffectedRemovedSectionTitles.Take(4))}). Their content will be archived safely and never deleted. Continue?",
                "Update Outline & Archive",
                "Cancel");
            if (!ok) return;
            confirmArchive = true;
        }

        await _documentService.SyncWithActiveTemplateAsync(_workspaceContext.Current.Id, confirmArchive);
        _notifications.ShowSuccess("Document outline updated", "Template headings and ordering were synchronized while preserving your written content.");
        await LoadWorkspaceDocumentAsync();
    }

    [RelayCommand]
    private async Task AppendSelectedDraftAsync()
    {
        await InsertSelectedDraftCoreAsync(DraftInsertionMode.AppendToSection, confirmedReplace: false);
    }

    [RelayCommand]
    private async Task ReplaceWithSelectedDraftAsync()
    {
        if (SelectedDraft is null) return;
        var ok = await _dialogService.ConfirmAsync(
            "Replace current section content?",
            $"Replace all existing text in \"{SelectedSectionHeading}\" with the saved draft \"{SelectedDraft.Title}\"? This action will overwrite the section's current text.",
            "Replace Section",
            "Cancel",
            isDestructive: true);
        if (!ok) return;

        await InsertSelectedDraftCoreAsync(DraftInsertionMode.ReplaceSection, confirmedReplace: true);
    }

    [RelayCommand]
    private async Task RestoreRecoveryAsync()
    {
        if (_pendingRecoverySnapshot is null || _workspaceContext.Current is null) return;
        if (SelectedSectionId.HasValue && SelectedSectionId.Value != _pendingRecoverySnapshot.SectionId)
        {
            await FlushPendingSaveAsync();
        }
        await LoadSectionInternalAsync(_workspaceContext.Current.Id, _pendingRecoverySnapshot.SectionId);
        if (_loadedSection is not null)
        {
            var recovered = _loadedSection with
            {
                Content = _pendingRecoverySnapshot.Content,
                PlainTextSnapshot = _pendingRecoverySnapshot.PlainTextSnapshot,
                WordCount = _pendingRecoverySnapshot.WordCount
            };
            SectionContentLoaded?.Invoke(this, recovered);
            HasUnsavedChanges = true;
            SaveStatusText = "Recovered unsaved edits — press Ctrl+S to save";
        }
        HasPendingRecovery = false;
        _notifications.ShowSuccess("Edits recovered", "Restored your interrupted edits into the editor. Automatic saving is pending.");
    }

    [RelayCommand]
    private async Task DiscardRecoveryAsync()
    {
        if (_pendingRecoverySnapshot is null || _workspaceContext.Current is null) return;
        await _documentService.DiscardRecoverySnapshotAsync(_workspaceContext.Current.Id, _pendingRecoverySnapshot.SectionId);
        _pendingRecoverySnapshot = null;
        HasPendingRecovery = false;
    }

    [ObservableProperty] public partial bool IsFocusedWritingMode { get; set; }
    private bool _preFocusLeftExpanded = true;
    private bool _preFocusRightExpanded;
    public string FocusModeButtonText => IsFocusedWritingMode ? "Exit Focus" : "Focus Mode";

    partial void OnIsFocusedWritingModeChanged(bool value) => OnPropertyChanged(nameof(FocusModeButtonText));

    [RelayCommand] private void ToggleLeftPanel() => IsLeftPanelExpanded = !IsLeftPanelExpanded;
    [RelayCommand] private void ToggleRightPanel() => IsRightPanelExpanded = !IsRightPanelExpanded;

    [RelayCommand]
    private void ToggleFocusedWritingMode()
    {
        if (!IsFocusedWritingMode)
        {
            _preFocusLeftExpanded = IsLeftPanelExpanded;
            _preFocusRightExpanded = IsRightPanelExpanded;
            IsLeftPanelExpanded = false;
            IsRightPanelExpanded = false;
            IsFocusedWritingMode = true;
        }
        else
        {
            IsFocusedWritingMode = false;
            IsLeftPanelExpanded = _preFocusLeftExpanded;
            IsRightPanelExpanded = _preFocusRightExpanded;
        }
    }
    [RelayCommand] private void ToggleFindReplace() => IsFindReplaceOpen = !IsFindReplaceOpen;
    [RelayCommand] private void ZoomIn() => ZoomPercent = Math.Min(200, ZoomPercent + 10);
    [RelayCommand] private void ZoomOut() => ZoomPercent = Math.Max(75, ZoomPercent - 10);
    [RelayCommand] private void ResetZoom() => ZoomPercent = 100;
    [RelayCommand] private void OpenWorkspaces() => _navigationService.NavigateTo(AppRoutes.Workspaces);
    [RelayCommand] private void OpenTemplates() => _navigationService.NavigateTo(AppRoutes.ResearchTemplates);

    [RelayCommand]
    private async Task TogglePaperAppearanceAsync()
    {
        IsLightPaperMode = !IsLightPaperMode;
        FormattingChanged?.Invoke(this, CurrentFormatting);
        if (!IsReadOnly && _workspaceContext.Current is not null)
        {
            try
            {
                await _documentService.UpdateDocumentMetadataAsync(_workspaceContext.Current.Id, DocumentTitle, CurrentFormatting);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not persist paper appearance setting.");
            }
        }
    }

    partial void OnSelectedDraftChanged(SavedResearchDraftDto? value)
    {
        SelectedDraftPreview = value?.Content ?? string.Empty;
    }

    public Task<ValidatedImageAssetResult> ImportImageAsync(string sourcePath)
    {
        if (_workspaceContext.Current is null || IsReadOnly)
        {
            return Task.FromResult(new ValidatedImageAssetResult(false, null, null, "Select an active, editable workspace first."));
        }
        return _documentService.ImportValidatedImageAssetAsync(_workspaceContext.Current.Id, sourcePath);
    }

    public async Task FlushPendingSaveAsync()
    {
        _autosaveTimer.Stop();
        if (HasUnsavedChanges && !IsReadOnly && SelectedSectionId.HasValue)
        {
            await SaveCurrentSectionCoreAsync(showToast: false);
        }
    }

    public override async Task<bool> PrepareToLeaveAsync()
    {
        await FlushPendingSaveAsync();
        return !HasUnsavedChanges;
    }

    private async Task InsertSelectedDraftCoreAsync(DraftInsertionMode mode, bool confirmedReplace)
    {
        if (IsReadOnly || _workspaceContext.Current is null || !SelectedSectionId.HasValue || SelectedDraft is null) return;
        await FlushPendingSaveAsync();

        try
        {
            var updated = await _documentService.InsertSavedDraftAsync(new InsertSavedDraftRequest(
                _workspaceContext.Current.Id, SelectedSectionId.Value, SelectedDraft.Id, mode, confirmedReplace));
            _loadedSection = updated;
            SectionWordCount = updated.WordCount;
            SectionCharacterCount = updated.CharacterCount;
            SelectedSectionStatus = updated.CompletionStatus;
            HasUnsavedChanges = false;
            SaveStatusText = "Draft inserted & saved";
            LastSavedDisplay = $"Last saved {DateTime.Now:HH:mm:ss}";
            UpdateOutlineNodeMetrics(updated.Id, updated.WordCount, updated.CompletionStatus);
            SectionContentLoaded?.Invoke(this, updated);
            _notifications.ShowSuccess("Saved draft inserted", $"Inserted \"{SelectedDraft.Title}\" with citation provenance preserved.");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not insert draft", ex.Message);
        }
    }

    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private long _editorRevision;
    private Guid? _loadedWorkspaceId;

    private async Task SaveCurrentSectionCoreAsync(bool showToast)
    {
        await _saveGate.WaitAsync();
        try
        {
        if (IsReadOnly || _workspaceContext.Current is null || _loadedSection is null || _editorContentProvider is null) return;
        _autosaveTimer.Stop();
        var workspaceId = _loadedWorkspaceId ?? _workspaceContext.Current.Id;
        var section = _loadedSection;
        var revision = _editorRevision;
        var (content, plainText) = _editorContentProvider();
        SaveStatusText = "Saving changes…";

        try
        {
            var result = await _documentService.SaveSectionContentAsync(new SaveSectionContentRequest(
                workspaceId,
                section.Id,
                content,
                plainText,
                section.ConcurrencyVersion));

            if (_loadedWorkspaceId != workspaceId || _loadedSection?.Id != section.Id) return;

            _loadedSection = section with
            {
                Content = content,
                PlainTextSnapshot = plainText,
                WordCount = result.SectionWordCount,
                CharacterCount = result.SectionCharacterCount,
                ConcurrencyVersion = result.NewConcurrencyVersion,
                LastSavedUtc = result.SavedUtc
            };

            if (revision != _editorRevision)
            {
                HasUnsavedChanges = true;
                SaveStatusText = "Unsaved changes…";
                _autosaveTimer.Start();
                return;
            }
            SectionWordCount = result.SectionWordCount;
            SectionCharacterCount = result.SectionCharacterCount;
            DocumentTotalWordCount = result.DocumentTotalWordCount;
            DocumentTotalCharacterCount = result.DocumentTotalCharacterCount;
            HasUnsavedChanges = false;
            if (_pendingRecoverySnapshot?.SectionId == section.Id && _pendingRecoverySnapshot.CapturedUtc <= result.SavedUtc)
            {
                _pendingRecoverySnapshot = null;
                HasPendingRecovery = false;
                RecoveryBannerMessage = string.Empty;
            }
            SaveStatusText = "All changes saved";
            LastSavedDisplay = $"Last saved {result.SavedUtc.ToLocalTime():HH:mm:ss}";
            UpdateOutlineNodeMetrics(_loadedSection.Id, result.SectionWordCount, SelectedSectionStatus);
            if (_workspaceContext.Current?.Id == workspaceId) _ = RefreshIntegrityDashboardAsync();

            if (showToast)
            {
                _notifications.ShowSuccess("Section saved", $"Saved \"{SelectedSectionHeading}\" ({result.SectionWordCount:N0} words).");
            }
        }
        catch (DocumentConcurrencyException ex)
        {
            if (_loadedWorkspaceId != workspaceId || _loadedSection?.Id != section.Id) return;
            SaveStatusText = "Save conflict — refresh required";
            _notifications.ShowWarning("Concurrency conflict", ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not save section; capturing recovery snapshot.");
            if (_loadedWorkspaceId != workspaceId || _loadedSection?.Id != section.Id) return;
            SaveStatusText = "Save failed — retry save";
            if (_editorContentProvider is not null)
            {
                var (c, p) = _editorContentProvider();
                try
                {
                    await _documentService.SaveRecoverySnapshotAsync(workspaceId, section.Id, c, p);
                    if (_loadedWorkspaceId == workspaceId && _loadedSection?.Id == section.Id)
                        SaveStatusText = "Save failed — recovery snapshot stored; retry save";
                }
                catch { }
            }
            if (showToast) _notifications.ShowWarning("Save failed", ex.Message);
        }
        }
        finally { _saveGate.Release(); }
    }

    private async Task LoadSectionInternalAsync(Guid workspaceId, Guid sectionId, bool preserveStagedVisuals = false)
    {
        var owner = _currentUser.ResearcherId; var session = _currentUser.ActiveSessionId;
        var detail = await _documentService.GetSectionAsync(workspaceId, sectionId);
        if (detail is null || _workspaceContext.Current?.Id != workspaceId || _currentUser.ResearcherId != owner
            || _currentUser.ActiveSessionId != session || _currentUser.IsLocked) return;

        _loadedWorkspaceId = workspaceId;
        _loadedSection = detail;
        SelectedSectionId = detail.Id;
        _visualSectionSelection?.Set(_currentUser.ResearcherId, workspaceId, detail.Id);
        SelectedSectionHeading = SkiliteScholar.Domain.Templates.TemplateHierarchyEngine.FormatSectionHeading(detail.Title, detail.DisplayNumber);
        OutlineEditTitle = detail.Title;
        SelectedSectionStatus = detail.CompletionStatus;
        SectionWordCount = detail.WordCount;
        SectionCharacterCount = detail.CharacterCount;
        HasUnsavedChanges = false;
        UpdateMainChapterToggleState(detail);
        SaveStatusText = "All changes saved";
        LastSavedDisplay = detail.LastSavedUtc.HasValue
            ? $"Last saved {detail.LastSavedUtc.Value.ToLocalTime():HH:mm:ss}"
            : "Not saved yet";

        MarkSelectedNode(OutlineRoots, detail.Id);
        if (!preserveStagedVisuals) ClearTemporaryVisualAttachments();
        UpdateFigurePlacementLocations(detail);
        UpdateTemplateGuidance(detail.TemplateSectionId);
        SectionContentLoaded?.Invoke(this, detail);
        await RefreshWorkspaceImageEvidenceAsync(workspaceId);
        await LoadAiDraftContextForSectionAsync(workspaceId, sectionId);
        await RefreshSectionCitationsAndBibliographyAsync(workspaceId);
        await LoadReviewAndVersionsAsync(workspaceId);
        await LoadFiguresAndDiagramsAsync(workspaceId);
        await CheckInterruptedDraftCheckpointAsync();
        await RefreshWriterQuestionnaireEvidenceAsync();
    }

    private void UpdateMainChapterToggleState(ResearchDocumentSectionDetailDto detail)
    {
        _suppressChapterToggleCallback = true;
        try
        {
            IsSelectedSectionMainChapter = detail.IsMainChapterHeading;
            IsSelectedChapterAiGenerationEnabled = detail.IsAiGenerationEnabled;
            ChapterAiGenerationExplanation = detail.IsAiGenerationEnabled
                ? "AI may generate chapter-level content while avoiding material assigned to its subsections."
                : "AI generation is disabled for this chapter heading. Its subsections can still be generated normally.";
            HasExistingContentUnderDisabledChapter = detail.IsMainChapterHeading
                && !detail.IsAiGenerationEnabled
                && (detail.WordCount > 0 || !string.IsNullOrWhiteSpace(detail.PlainTextSnapshot));

            if (detail.IsMainChapterHeading)
            {
                var node = Flatten(OutlineRoots).FirstOrDefault(n => n.SectionId == detail.Id);
                var descendantWords = node is not null ? SumDescendantWords(node) : 0;
                SelectedChapterWordBreakdownText = $"Direct heading: {detail.WordCount:N0} words  •  Subsections: {descendantWords:N0} words";
            }
            else
            {
                SelectedChapterWordBreakdownText = string.Empty;
            }
        }
        finally
        {
            _suppressChapterToggleCallback = false;
        }
    }

    private static int SumDescendantWords(WriterOutlineNodeViewModel node)
    {
        var total = 0;
        foreach (var child in node.Children)
        {
            total += child.WordCount + SumDescendantWords(child);
        }
        return total;
    }

    partial void OnIsSelectedChapterAiGenerationEnabledChanged(bool value)
    {
        if (_suppressChapterToggleCallback || !IsSelectedSectionMainChapter) return;
        _ = PersistSelectedChapterAiGenerationAsync(value);
    }

    private async Task PersistSelectedChapterAiGenerationAsync(bool enabled)
    {
        if (IsReadOnly || _workspaceContext.Current is null || !SelectedSectionId.HasValue || !IsSelectedSectionMainChapter)
        {
            return;
        }

        try
        {
            var updated = await _documentService.SetChapterAiGenerationEnabledAsync(
                _workspaceContext.Current.Id,
                SelectedSectionId.Value,
                enabled);

            if (_loadedSection is not null && _loadedSection.Id == updated.Id)
            {
                _loadedSection = _loadedSection with { IsAiGenerationEnabled = updated.IsAiGenerationEnabled };
                UpdateMainChapterToggleState(_loadedSection);
            }

            _notifications.Show(
                updated.IsAiGenerationEnabled ? "Chapter AI generation enabled" : "Chapter AI generation disabled",
                updated.IsAiGenerationEnabled
                    ? $"AI may now generate chapter-level framing under \"{updated.DisplayHeading}\" while respecting its subsections."
                    : $"AI generation is disabled for \"{updated.DisplayHeading}\" (0 AI credits). Existing content is preserved and subsections remain enabled.");
        }
        catch (Exception ex)
        {
            _suppressChapterToggleCallback = true;
            IsSelectedChapterAiGenerationEnabled = !enabled;
            _suppressChapterToggleCallback = false;
            _notifications.ShowWarning("Could not update chapter setting", ex.Message);
        }
    }

    [RelayCommand]
    private void ExpandAllOutline()
    {
        foreach (var node in Flatten(OutlineRoots)) node.IsExpanded = true;
    }

    [RelayCommand]
    private void CollapseAllOutline()
    {
        foreach (var node in Flatten(OutlineRoots)) node.IsExpanded = false;
    }

    private void BuildOutlineTree(IReadOnlyList<ResearchDocumentSectionSummaryDto> sections)
    {
        OutlineRoots.Clear();
        OutlineParentChoices.Clear();
        OutlineParentChoices.Add(new(null, "Document root"));
        foreach (var section in sections.Where(s => !s.IsArchivedByTemplateSync))
            OutlineParentChoices.Add(new(section.Id, section.DisplayHeading));
        OutlineEditParent = OutlineParentChoices[0];
        var map = sections.ToDictionary(s => s.Id, s => new WriterOutlineNodeViewModel(s));
        foreach (var sec in sections)
        {
            var node = map[sec.Id];
            if (sec.ParentSectionId.HasValue && map.TryGetValue(sec.ParentSectionId.Value, out var parent))
            {
                parent.Children.Add(node);
            }
            else
            {
                OutlineRoots.Add(node);
            }
        }
    }

    private void UpdateTemplateGuidance(Guid? templateSectionId)
    {
        var ts = templateSectionId.HasValue
            ? _activeTemplate?.Sections.FirstOrDefault(s => s.Id == templateSectionId.Value)
            : null;
        if (ts is null)
        {
            SectionGuidancePurpose = "Write clear, structured academic prose aligned with your research context.";
            SectionGuidanceTopics = string.Empty;
            SectionGuidanceTargetWords = "Flexible";
            return;
        }

        SectionGuidancePurpose = !string.IsNullOrWhiteSpace(ts.Guidance.Purpose)
            ? ts.Guidance.Purpose!
            : (!string.IsNullOrWhiteSpace(ts.Guidance.Description) ? ts.Guidance.Description! : "Follow your active template's academic requirements for this section.");
        SectionGuidanceTopics = ts.Guidance.RequiredTopics ?? string.Empty;
        SectionGuidanceTargetWords = ts.Guidance.TargetWordCount.HasValue
            ? $"~{ts.Guidance.TargetWordCount.Value:N0} words"
            : "Flexible";
    }

    private async Task LoadProjectContextAsync(Guid workspaceId)
    {
        var owner = _currentUser.ResearcherId;
        try
        {
            var snap = await _starterContextService.BuildSnapshotAsync(workspaceId);
            if (_workspaceContext.Current?.Id != workspaceId || _currentUser.ResearcherId != owner || _currentUser.IsLocked) return;
            if (_writingDefaultsWorkspace != workspaceId && snap?.WritingPreferences is { } preferences)
            {
                _writingDefaultsWorkspace = workspaceId;
                SelectedWritingStyle = preferences.WritingStyle switch
                {
                    Domain.ResearchStarter.WritingStylePreference.FormalAcademic => AcademicWritingStyle.FormalAcademic,
                    Domain.ResearchStarter.WritingStylePreference.SimpleAcademic => AcademicWritingStyle.SimpleAndClear,
                    Domain.ResearchStarter.WritingStylePreference.Technical => AcademicWritingStyle.TechnicalDocumentation,
                    _ => AcademicWritingStyle.NaturalAcademic
                };
                SelectedWritingDepth = preferences.ExplanationDepth switch
                {
                    Domain.ResearchStarter.ExplanationDepthPreference.Concise => AcademicWritingDepth.Concise,
                    Domain.ResearchStarter.ExplanationDepthPreference.Comprehensive => AcademicWritingDepth.Comprehensive,
                    _ => AcademicWritingDepth.Balanced
                };
            }
            ProjectContextSummary = snap is null
                ? "Complete Research Starter to view your project topic, aim, and problem summary here."
                : $"Topic: {snap.ProjectTitle}\nAim: {snap.ResearchAim ?? "Not yet specified"}\nProblem: {snap.ProblemDescription ?? "Not yet specified"}";
        }
        catch
        {
            if (_workspaceContext.Current?.Id != workspaceId || _currentUser.ResearcherId != owner) return;
            ProjectContextSummary = "Research Starter context is unavailable.";
        }
    }

    private async Task LoadSavedDraftsAsync(Guid workspaceId)
    {
        SavedDrafts.Clear();
        if (!CanUseSavedAiDrafts) return;
        try
        {
            var drafts = await _savedDraftService.ListAsync(workspaceId);
            foreach (var d in drafts) SavedDrafts.Add(d);
            SelectedDraft = SavedDrafts.FirstOrDefault();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not load saved research drafts.");
        }
    }

    private void UpdateOutlineNodeMetrics(Guid sectionId, int words, SectionCompletionStatus status)
    {
        foreach (var node in Flatten(OutlineRoots))
        {
            if (node.SectionId == sectionId)
            {
                node.UpdateMetrics(words, status);
                break;
            }
        }
    }

    private static void MarkSelectedNode(IEnumerable<WriterOutlineNodeViewModel> nodes, Guid selectedId)
    {
        foreach (var n in nodes)
        {
            n.IsSelected = n.SectionId == selectedId;
            MarkSelectedNode(n.Children, selectedId);
        }
    }

    private static IEnumerable<WriterOutlineNodeViewModel> Flatten(IEnumerable<WriterOutlineNodeViewModel> roots)
    {
        foreach (var n in roots)
        {
            yield return n;
            foreach (var child in Flatten(n.Children)) yield return child;
        }
    }

    private async void OnAutosaveTimerTick(object? sender, EventArgs e)
    {
        _autosaveTimer.Stop();
        await SaveCurrentSectionCoreAsync(showToast: false);
    }

    private async void OnWorkspaceChanged(object? sender, EventArgs e)
    {
        if (!_writerVisualDispatcher.CheckAccess()) { _ = _writerVisualDispatcher.BeginInvoke(() => OnWorkspaceChanged(sender, e)); return; }
        ClearOutlineEditingScope();
        ClearWriterVisualScope();
        ClearWriterResearchContext();
        CancelPendingAiDraft();
        DiscardCurrentPreview();
        SubsectionResults.Clear();
        await FlushPendingSaveAsync();
        if (HasUnsavedChanges)
        {
            _notifications.ShowWarning("Workspace switch paused", "The previous workspace still has unsaved edits. Retry Save before opening another manuscript.");
            return;
        }
        await LoadWorkspaceDocumentAsync();
        if (_researchSynchronization is not null) await RefreshWriterSharedResearchAsync();
    }

    private void OnCurrentUserChanged(object? sender, EventArgs e)
    {
        if (!_writerVisualDispatcher.CheckAccess()) { _writerVisualDispatcher.BeginInvoke(() => OnCurrentUserChanged(sender, e)); return; }
        ClearOutlineEditingScope();
        ClearWriterVisualScope();
        if (_currentUser.IsLocked || _currentUser.ResearcherId != _writerResearchOwner) ClearWriterResearchContext();
        OnPropertyChanged(nameof(IsGuestMode));
        OnPropertyChanged(nameof(CanUseSavedAiDrafts));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _sharedResearchSubscription?.Dispose();
        _researchSynchronizationCancellation?.Cancel();
        CancelPendingAiDraft();
        _integrityScanCts?.Cancel();
        _integrityScanCts?.Dispose();
        if (_metadataChanges is not null) _metadataChanges.Changed -= OnReferenceMetadataChanged;
        _autosaveTimer.Stop();
        _autosaveTimer.Tick -= OnAutosaveTimerTick;
        _workspaceContext.Changed -= OnWorkspaceChanged;
        _currentUser.Changed -= OnCurrentUserChanged;
    }
}
