using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Infrastructure.Questionnaires;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class EditableQuestionnaireQuestionItem : ObservableObject
{
    public Guid Id { get; init; } = Guid.NewGuid();
    [ObservableProperty] public partial string? SectionTitle { get; set; }
    [ObservableProperty] public partial string VariableCode { get; set; } = string.Empty;
    [ObservableProperty] public partial string QuestionText { get; set; } = string.Empty;
    [ObservableProperty] public partial QuestionnaireQuestionType QuestionType { get; set; } = QuestionnaireQuestionType.OpenEndedText;
    [ObservableProperty] public partial bool IsRequired { get; set; }
    [ObservableProperty] public partial int? ScaleMin { get; set; }
    [ObservableProperty] public partial int? ScaleMax { get; set; }
    [ObservableProperty] public partial string? ScaleMinLabel { get; set; }
    [ObservableProperty] public partial string? ScaleMaxLabel { get; set; }
    [ObservableProperty] public partial string OptionsCsv { get; set; } = string.Empty;
    /// <summary>Original option labels survive a save when the multiline editor was not changed.</summary>
    public IReadOnlyList<string>? OriginalOptions { get; set; }
    public QuestionnaireItemDesign? LoadedMetadata { get; set; }
    public IReadOnlyList<QuestionnaireItemOrigin> ItemOrigins { get; } = Enum.GetValues<QuestionnaireItemOrigin>();
    [ObservableProperty] public partial QuestionnaireItemOrigin Origin { get; set; } = QuestionnaireItemOrigin.ResearcherCreated;
    [ObservableProperty] public partial string? Construct { get; set; }
    [ObservableProperty] public partial string? AnalysisMethod { get; set; }
    [ObservableProperty] public partial string? Attribution { get; set; }
    [ObservableProperty] public partial string? UseRestrictions { get; set; }
    [ObservableProperty] public partial bool IsConsent { get; set; }
    [ObservableProperty] public partial bool AllowOtherOption { get; set; }
    [ObservableProperty] public partial string OtherOptionLabel { get; set; } = "Other";
    [ObservableProperty] public partial string GridRowsText { get; set; } = "";
    [ObservableProperty] public partial string GridColumnsText { get; set; } = "";
    [ObservableProperty] public partial int? MinimumSelections { get; set; }
    [ObservableProperty] public partial int? MaximumSelections { get; set; }
    [ObservableProperty] public partial int? MinimumTextLength { get; set; }
    [ObservableProperty] public partial int? MaximumTextLength { get; set; }
    [ObservableProperty] public partial double? MinimumNumericValue { get; set; }
    [ObservableProperty] public partial double? MaximumNumericValue { get; set; }
    public IReadOnlyList<string> ReadOptions() => OriginalOptions is not null && string.Join("\n", OriginalOptions) == OptionsCsv
        ? OriginalOptions : OptionsCsv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    public QuestionnaireItemDesign? ReadMetadata() => LoadedMetadata is null && string.IsNullOrWhiteSpace(GridRowsText) && string.IsNullOrWhiteSpace(GridColumnsText)
        && Origin == QuestionnaireItemOrigin.ResearcherCreated && string.IsNullOrWhiteSpace(Construct) && string.IsNullOrWhiteSpace(AnalysisMethod)
        && string.IsNullOrWhiteSpace(Attribution) && string.IsNullOrWhiteSpace(UseRestrictions)
        && !IsConsent && !AllowOtherOption && MinimumSelections is null && MaximumSelections is null && MinimumTextLength is null && MaximumTextLength is null && MinimumNumericValue is null && MaximumNumericValue is null
        ? null : (LoadedMetadata ?? new QuestionnaireItemDesign(Id, null, QuestionnaireItemOrigin.ResearcherCreated)) with
        { QuestionId = Id, Origin = Origin, Construct = Construct, AnalysisMethod = AnalysisMethod, Attribution = Attribution, UseRestrictions = UseRestrictions, IsConsent = IsConsent, AllowOtherOption = AllowOtherOption, OtherOptionLabel = OtherOptionLabel, GridRows = LoadedMetadata is not null && string.Join("\n", LoadedMetadata.GridRows) == GridRowsText ? LoadedMetadata.GridRows : GridRowsText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
          GridColumns = LoadedMetadata is not null && string.Join("\n", LoadedMetadata.GridColumns) == GridColumnsText ? LoadedMetadata.GridColumns : GridColumnsText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
          MinimumSelections = MinimumSelections, MaximumSelections = MaximumSelections, MinimumTextLength = MinimumTextLength,
          MaximumTextLength = MaximumTextLength, MinimumNumericValue = MinimumNumericValue, MaximumNumericValue = MaximumNumericValue };
    [ObservableProperty] public partial bool IsSelectedForReview { get; set; }
    [ObservableProperty] public partial string ContentReviewLabel { get; set; } = "Load saved design to read content review";
    [ObservableProperty] public partial int MappingCount { get; set; }
}

public sealed partial class EditableRespondentAnswerItem : ObservableObject
{
    public Guid QuestionId { get; init; }
    public string VariableCode { get; init; } = string.Empty;
    public string QuestionText { get; init; } = string.Empty;
    public QuestionnaireQuestionType QuestionType { get; init; }
    public bool IsRequired { get; init; }
    public string OptionHint { get; init; } = string.Empty;
    [ObservableProperty] public partial string RawValue { get; set; } = string.Empty;
    [ObservableProperty] public partial string? ValidationWarning { get; set; }
}

public sealed partial class EditableImportColumnItem : ObservableObject
{
    public int ColumnIndex { get; init; }
    public string RawHeader { get; init; } = string.Empty;
    public string SamplePreview { get; init; } = string.Empty;
    public int MissingCount { get; init; }
    public bool IsDuplicateHeader { get; init; }
    [ObservableProperty] public partial bool IncludeColumn { get; set; } = true;
    [ObservableProperty] public partial bool TreatAsTimestampMetadata { get; set; }
    [ObservableProperty] public partial Guid? TargetExistingQuestionId { get; set; }
    [ObservableProperty] public partial string QuestionText { get; set; } = string.Empty;
    [ObservableProperty] public partial QuestionnaireQuestionType QuestionType { get; set; } = QuestionnaireQuestionType.OpenEndedText;
    [ObservableProperty] public partial bool IsRequired { get; set; }
    [ObservableProperty] public partial string OptionsCsv { get; set; } = string.Empty;
}

public sealed partial class SelectableMappingTargetItem : ObservableObject
{
    public Guid Id { get; init; }
    public string Label { get; init; } = string.Empty;
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

public sealed record TemplateSectionMappingOption(Guid? SectionId, string Label);

public sealed partial class QuestionnairesDataViewModel : PageViewModel, IDisposable
{
    private readonly IQuestionnaireWorkbenchService _workbenchService;
    private readonly ITabularDatasetImportService _importService;
    private readonly IQuestionnaireDocumentExtractorService _documentExtractor;
    private readonly IGoogleOAuthService _googleOAuth;
    private readonly IGoogleFormsAndSheetsService _googleDataService;
    private readonly IGoogleResourceDiscoveryService? _resourceDiscovery;
    private readonly IResearchAnalysisNavigationContext? _analysisNavContext;
    private readonly IResearchStarterService _starterService;
    private readonly IResearchTemplateService _templateService;
    private readonly IWorkspaceContext _workspaceContext;
    private readonly INavigationService _navigationService;
    private readonly INotificationService _notifications;
    private readonly ILogger<QuestionnairesDataViewModel> _logger;
    private readonly IResearchAlignmentService? _researchAlignment;
    private readonly IQuestionnaireDraftGenerationService? _draftGeneration;
    private readonly SkiliteScholar.Application.AI.IAiModelRoutingService? _questionnaireRouting;
    private readonly IQuestionnaireInstrumentExportService? _instrumentExport;
    private readonly IQuestionnaireBatchGenerationService? _batchGeneration;
    private readonly IResearchEvidenceLifecycleService? _evidenceLifecycle;

    private Guid? _loadedWorkspaceId;
    private CancellationTokenSource? _importCts;
    private bool _disposed;

    public QuestionnairesDataViewModel(
        IQuestionnaireWorkbenchService workbenchService,
        ITabularDatasetImportService importService,
        IQuestionnaireDocumentExtractorService documentExtractor,
        IGoogleOAuthService googleOAuth,
        IGoogleFormsAndSheetsService googleDataService,
        IResearchStarterService starterService,
        IResearchTemplateService templateService,
        IWorkspaceContext workspaceContext,
        INavigationService navigationService,
        INotificationService notifications,
        ILogger<QuestionnairesDataViewModel> logger,
        IResearchAnalysisNavigationContext? analysisNavContext = null,
        IResearchAlignmentService? researchAlignment = null,
        IQuestionnaireDraftGenerationService? draftGeneration = null,
        SkiliteScholar.Application.AI.IAiModelRoutingService? questionnaireRouting = null,
        IQuestionnaireInstrumentExportService? instrumentExport = null,
        IQuestionnaireBatchGenerationService? batchGeneration = null,
        IResearchEvidenceLifecycleService? evidenceLifecycle = null,
        IGoogleQuestionnaireCollectionService? googleCollection = null,
        IQuestionnaireManagerService? managerService = null,
        IStatisticalAnalysisService? managerAnalysis = null,
        IResearchContextChanges? researchContextChanges = null,
        IQuestionnaireWorkflowService? questionnaireWorkflow = null,
        IStatisticalChartRenderer? wholeWorkflowCharts = null,
        IGoogleResourceDiscoveryService? resourceDiscovery = null)
        : base(AppRoutes.QuestionnairesData)
    {
        _analysisNavContext = analysisNavContext;
        _researchAlignment = researchAlignment;
        _draftGeneration = draftGeneration;
        _questionnaireRouting = questionnaireRouting;
        _instrumentExport = instrumentExport;
        _batchGeneration = batchGeneration;
        _evidenceLifecycle = evidenceLifecycle;
        _googleCollection = googleCollection;
        _managerService = managerService;
        _managerAnalysis = managerAnalysis;
        _questionnaireWorkflow = questionnaireWorkflow;
        _wholeWorkflowCharts = wholeWorkflowCharts;
        _sharedResearchSubscription = new(researchContextChanges, workspaceContext, RefreshSharedResearchContextAsync,
            _ => ManagerContextMessage = "Research context changed. Refresh to retry loading shared relationships; saved research is preserved.");
        _workbenchService = workbenchService;
        _importService = importService;
        _documentExtractor = documentExtractor;
        _googleOAuth = googleOAuth;
        _googleDataService = googleDataService;
        _resourceDiscovery = resourceDiscovery ?? googleDataService as IGoogleResourceDiscoveryService;
        _starterService = starterService;
        _templateService = templateService;
        _workspaceContext = workspaceContext;
        _navigationService = navigationService;
        _notifications = notifications;
        _logger = logger;

        QuestionTypes = Enum.GetValues<QuestionnaireQuestionType>();
        SelectedQuestionnaireGenerationOperation = QuestionnaireGenerationOperations[0];
        SelectedAlignmentMatrixView = AlignmentMatrixViewChoices[0];
        SelectedManagerAnalysisScope = ManagerAnalysisScopes[0];
    }

    public IReadOnlyList<QuestionnaireQuestionType> QuestionTypes { get; }

    public ObservableCollection<QuestionnaireSummaryDto> Questionnaires { get; } = [];
    public ObservableCollection<EditableQuestionnaireQuestionItem> Questions { get; } = [];
    public ObservableCollection<EditableRespondentAnswerItem> IndividualAnswers { get; } = [];
    public ObservableCollection<QuestionnaireRespondentDto> Respondents { get; } = [];
    public ObservableCollection<DatasetRevisionDto> Revisions { get; } = [];
    public ObservableCollection<string> ValidationWarnings { get; } = [];

    // Objective / Research Question / Template Section mapping
    public ObservableCollection<SelectableMappingTargetItem> AvailableObjectives { get; } = [];
    public ObservableCollection<SelectableMappingTargetItem> AvailableResearchQuestions { get; } = [];
    public ObservableCollection<TemplateSectionMappingOption> AvailableTemplateSections { get; } = [];

    // Excel / CSV Import Preview
    public ObservableCollection<string> ImportWorksheets { get; } = [];
    public ObservableCollection<EditableImportColumnItem> ImportColumns { get; } = [];
    public ObservableCollection<string> ImportWarnings { get; } = [];

    // Phase 2: Google Forms / Google Sheets Preview & Sync
    public ObservableCollection<GoogleFormQuestionPreviewDto> GoogleFormPreviewQuestions { get; } = [];
    public ObservableCollection<GoogleSheetTabDto> GoogleSheetTabs { get; } = [];
    public ObservableCollection<string> GooglePreviewWarnings { get; } = [];

    [ObservableProperty] public partial bool IsGoogleConnected { get; set; }
    [ObservableProperty] public partial bool IsGoogleAvailable { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GoogleStatusBadgeText), nameof(CanConnectGoogleDirectly), nameof(IsGoogleAccountLinkingRequired))]
    public partial GoogleIntegrationState GoogleState { get; set; } = GoogleIntegrationState.NotConnected;
    public string GoogleStatusBadgeText => GoogleOAuthOptions.GetDisplayLabel(GoogleState);
    public bool CanConnectGoogleDirectly => IsGoogleAvailable && !IsGoogleConnected &&
        GoogleState == GoogleIntegrationState.NotConnected;
    public bool IsGoogleAccountLinkingRequired => GoogleState == GoogleIntegrationState.AccountLinkingRequired;
    [ObservableProperty] public partial string GoogleStatusText { get; set; } = "Google account not connected (optional).";
    [ObservableProperty] public partial string GoogleFormUrlInput { get; set; } = string.Empty;
    [ObservableProperty] public partial bool GoogleExcludePii { get; set; } = true;
    [ObservableProperty] public partial string GoogleSheetUrlInput { get; set; } = string.Empty;
    [ObservableProperty] public partial string GoogleSheetRangeInput { get; set; } = "A1:ZZ5000";
    [ObservableProperty] public partial string GoogleRowIdentityColumnInput { get; set; } = string.Empty;
    [ObservableProperty] public partial GoogleSheetTabDto? SelectedGoogleSheetTab { get; set; }
    [ObservableProperty] public partial GoogleFormImportPreviewResult? PendingGoogleFormPreview { get; set; }
    [ObservableProperty] public partial GoogleSheetImportPreviewResult? PendingGoogleSheetPreview { get; set; }
    [ObservableProperty] public partial string ContributorLabelInput { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsSharedTeamResource { get; set; }
    [ObservableProperty] public partial string ImportRowIdentityColumnInput { get; set; } = string.Empty;
    [ObservableProperty] public partial bool CanRefreshConnectedResponses { get; set; }
    [ObservableProperty] public partial string SyncStatusSummary { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveWorkspace))]
    public partial bool IsWorkspaceMissing { get; set; }
    public bool HasActiveWorkspace => !IsWorkspaceMissing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    public partial bool IsWorkspaceArchived { get; set; }
    public bool IsEditable => !IsWorkspaceArchived;

    [ObservableProperty] public partial string WorkspaceTitle { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedQuestionnaire))]
    public partial QuestionnaireSummaryDto? SelectedQuestionnaireSummary { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedQuestionnaire))]
    public partial QuestionnaireDetailDto? ActiveQuestionnaire { get; set; }
    public bool HasSelectedQuestionnaire => ActiveQuestionnaire is not null;

    // Active tab: 0=Builder, 1=EnterResponses, 2=ViewDataset, 3=Mapping, 4=ImportPreview, 5=GoogleIntegration
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBuilderTab), nameof(IsEntryTab), nameof(IsDatasetTab), nameof(IsMappingTab), nameof(IsImportTab), nameof(IsGoogleTab))]
    public partial int ActiveTabIndex { get; set; } = 0;

    public bool IsBuilderTab => ActiveTabIndex == 0;
    public bool IsEntryTab => ActiveTabIndex == 1;
    public bool IsDatasetTab => ActiveTabIndex == 2;
    public bool IsMappingTab => ActiveTabIndex == 3;
    public bool IsImportTab => ActiveTabIndex == 4;
    public bool IsGoogleTab => ActiveTabIndex == 5;

    // Create / Edit Questionnaire
    [ObservableProperty] public partial string NewQuestionnaireTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string NewQuestionnaireDescription { get; set; } = string.Empty;
    [ObservableProperty] public partial string EditTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string? EditDescription { get; set; }

    // Builder: single + bulk paste
    [ObservableProperty] public partial string NewQuestionText { get; set; } = string.Empty;
    [ObservableProperty] public partial string NewQuestionSection { get; set; } = "Section A";
    [ObservableProperty] public partial QuestionnaireQuestionType NewQuestionType { get; set; } = QuestionnaireQuestionType.LikertScale;
    [ObservableProperty] public partial string NewQuestionOptionsCsv { get; set; } = string.Empty;
    [ObservableProperty] public partial bool NewQuestionIsRequired { get; set; }
    [ObservableProperty] public partial string BulkQuestionsText { get; set; } = string.Empty;
    public ObservableCollection<string> BulkQuestionPreview { get; } = [];
    public ObservableCollection<QuestionnaireQualityFinding> QuestionnaireQualityFindings { get; } = [];
    [ObservableProperty] public partial EditableQuestionnaireQuestionItem? SelectedQualityQuestion { get; set; }
    [ObservableProperty] public partial QuestionnaireQualityFinding? SelectedQualityFinding { get; set; }
    [ObservableProperty] public partial string QualityDecisionJustification { get; set; } = "";
    [ObservableProperty] public partial string QualityDecisionStatus { get; set; } = "";

    /// <summary>Edits the same staged item used by the structure editor; no duplicate question identity is created.</summary>
    [RelayCommand]
    private void EditQualityQuestion(QuestionnaireQualityFinding? finding)
    {
        SelectedQualityFinding = finding;
        SelectedQualityQuestion = Questions.SingleOrDefault(q => q.Id == finding?.QuestionId);
    }

    /// <summary>Records the audit decision without applying or discarding staged wording edits.</summary>
    [RelayCommand]
    private async Task RecordQualityDecisionAsync(string? action)
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire is null || SelectedQualityFinding is null) return;
        var workspace = _loadedWorkspaceId.Value; var id = ActiveQuestionnaire.Id; var finding = SelectedQualityFinding;
        var request = new ReviewQuestionnaireQualityRequest(workspace, id, ActiveQuestionnaire.DatasetRevision, finding.QuestionId,
            finding.Reason, action == "accept", QualityDecisionJustification);
        await RunBusyAsync(async () =>
        {
            var saved = await _workbenchService.ReviewQualityFindingAsync(request);
            if (_loadedWorkspaceId != workspace || ActiveQuestionnaire?.Id != id) return;
            ActiveQuestionnaire = ActiveQuestionnaire with { DatasetRevision = saved.DatasetRevision };
            if (_designQuestionnaireId == id) _designRevision = saved.DatasetRevision;
            QualityDecisionStatus = "Review decision saved with its justification. Wording is unchanged; structural errors still require correction.";
        }, "Recording quality review decision…", "Could not record this quality review decision.", _logger);
    }

    /// <summary>Reviews saved instrument content; unsaved edits are never implicitly installed by an audit.</summary>
    [RelayCommand]
    private async Task ReviewQuestionnaireQualityAsync()
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire is null) return;
        var workspaceId = _loadedWorkspaceId.Value;
        var questionnaireId = ActiveQuestionnaire.Id;
        await RunBusyAsync(async () =>
        {
            var saved = await _workbenchService.GetByIdAsync(workspaceId, questionnaireId);
            if (saved is null || _loadedWorkspaceId != workspaceId || ActiveQuestionnaire?.Id != questionnaireId) return;
            QuestionnaireQualityFindings.Clear();
            foreach (var finding in QuestionnaireQualityReview.Check(saved)) QuestionnaireQualityFindings.Add(finding);
            _notifications.ShowSuccess("Saved instrument reviewed", $"{QuestionnaireQualityFindings.Count} findings. Save edits before rechecking. Heuristics do not establish scientific validity.");
        }, "Reviewing saved questionnaire…", "Could not review questionnaire.", _logger);
    }

    partial void OnBulkQuestionsTextChanged(string value)
    {
        BulkQuestionPreview.Clear(); _bulkImpactFingerprint = null;
    }

    /// <summary>Shows interpretation and original line errors without persisting any instrument changes.</summary>
    [RelayCommand]
    private void PreviewBulkQuestions()
    {
        BulkQuestionPreview.Clear();
        var preview = QuestionnaireBulkParser.Parse(BulkQuestionsText, NewQuestionSection, NewQuestionType);
        foreach (var question in preview.Questions)
            BulkQuestionPreview.Add($"{question.VariableCode ?? "New item"}: {question.QuestionText} ({question.OptionLabels.Count} options)");
        foreach (var issue in preview.Issues)
            BulkQuestionPreview.Add($"Line {issue.LineNumber}: {issue.Correction} Original: {issue.OriginalLine}");
        BulkQuestionPreview.Add(preview.CanApply ? "Ready to append. Existing items retain their identities." : "Correct the input before adding questions.");
    }

    // Response Entry: Individual & Spreadsheet Paste
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSpreadsheetEntryMode))]
    public partial bool IsIndividualEntryMode { get; set; } = true;
    public bool IsSpreadsheetEntryMode => !IsIndividualEntryMode;

    [ObservableProperty] public partial Guid? EditingRespondentId { get; set; }
    [ObservableProperty] public partial string RespondentCodeInput { get; set; } = string.Empty;
    [ObservableProperty] public partial string SpreadsheetPasteText { get; set; } = string.Empty;
    [ObservableProperty] public partial string DatasetSummaryLine { get; set; } = "No dataset selected.";

    // Mapping state
    [ObservableProperty] public partial EditableQuestionnaireQuestionItem? SelectedMappingQuestion { get; set; }
    [ObservableProperty] public partial TemplateSectionMappingOption? SelectedTemplateSectionOption { get; set; }
    [ObservableProperty] public partial string MappingNotes { get; set; } = string.Empty;

    // Import Preview state
    [ObservableProperty] public partial TabularImportPreviewResult? PendingImport { get; set; }
    [ObservableProperty] public partial string? SelectedImportWorksheet { get; set; }
    [ObservableProperty] public partial int ImportHeaderRowIndex { get; set; }
    [ObservableProperty] public partial bool ImportAppendToActive { get; set; }
    [ObservableProperty] public partial string ImportNewTitle { get; set; } = string.Empty;

    protected override async Task OnNavigatedToAsync()
    {
        _workspaceContext.Changed += OnWorkspaceContextChanged;
        await LoadForActiveWorkspaceAsync();
        await ConsumeWriterQuestionnaireHandoffAsync();
    }

    public override void OnNavigatedFrom()
    {
        ResetGoogleResourceDiscovery();
        _workspaceContext.Changed -= OnWorkspaceContextChanged;
        _importCts?.Cancel();
        _wholeWorkflowCancellation?.Cancel();
    }

    partial void OnSelectedQuestionnaireSummaryChanged(QuestionnaireSummaryDto? value)
    {
        var card = ManagerCards.FirstOrDefault(c => c.Item.Id == value?.Id);
        if (SelectedManagerCard?.Item.Id != value?.Id) SelectedManagerCard = card;
        if (!_suppressQuestionnaireSelectionLoad && value is not null && _loadedWorkspaceId.HasValue && ActiveQuestionnaire?.Id != value.Id)
        {
            _ = RunBusyAsync(() => LoadQuestionnaireDetailAsync(value.Id), "Loading selected questionnaire…", "Could not load this questionnaire. Refresh the manager and select it again.", _logger);
        }
    }

    partial void OnSelectedMappingQuestionChanged(EditableQuestionnaireQuestionItem? value)
    {
        LoadMappingStateForQuestion(value);
    }

    [RelayCommand] private void OpenWorkspaces() => _navigationService.NavigateTo(AppRoutes.Workspaces);
    [RelayCommand] private void OpenGoogleSettings() => _navigationService.NavigateTo(AppRoutes.Settings);
    [RelayCommand] private void SelectTab(string? indexStr) { if (int.TryParse(indexStr, out var i)) ActiveTabIndex = i; }
    [RelayCommand] private void SetEntryMode(string? mode) => IsIndividualEntryMode = !string.Equals(mode, "spreadsheet", StringComparison.OrdinalIgnoreCase);

    [RelayCommand]
    private async Task CreateQuestionnaireAsync()
    {
        if (!_loadedWorkspaceId.HasValue || IsWorkspaceArchived) return;
        var title = string.IsNullOrWhiteSpace(NewQuestionnaireTitle)
            ? $"Research Questionnaire {Questionnaires.Count + 1}"
            : NewQuestionnaireTitle.Trim();

        await RunBusyAsync(async () =>
        {
            var created = await _workbenchService.CreateAsync(_loadedWorkspaceId.Value, new CreateQuestionnaireRequest(title, NewQuestionnaireDescription));
            NewQuestionnaireTitle = string.Empty;
            NewQuestionnaireDescription = string.Empty;
            await RefreshListAndSelectAsync(created.Id);
            IsAddDataPanelOpen = false;
            QuestionnaireCreationMode = "Choose";
            PrimarySectionIndex = 0;
            QuestionnaireSubModeIndex = 1;
            ActiveTabIndex = 0;
            _notifications.ShowSuccess("Questionnaire created", $"Created \"{created.Title}\".");
        }, "Creating questionnaire…", "Could not create questionnaire.", _logger);
    }

    [RelayCommand]
    private async Task SaveMetadataAsync()
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire is null || IsWorkspaceArchived) return;
        await RunBusyAsync(async () =>
        {
            var updated = await _workbenchService.UpdateMetadataAsync(_loadedWorkspaceId.Value, ActiveQuestionnaire.Id, EditTitle, EditDescription);
            ApplyDetail(updated);
            await RefreshListOnlyAsync(updated.Id);
            _notifications.ShowSuccess("Saved", "Updated questionnaire title and description.");
        }, "Saving metadata…", "Could not save questionnaire details.", _logger);
    }

    [RelayCommand]
    private async Task DeleteQuestionnaireAsync()
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire is null || IsWorkspaceArchived) return;
        var title = ActiveQuestionnaire.Title;
        var id = ActiveQuestionnaire.Id;
        await RunBusyAsync(async () =>
        {
            await _workbenchService.ArchiveQuestionnaireAsync(_loadedWorkspaceId.Value, id, true);
            ActiveQuestionnaire = null;
            await RefreshListAndSelectAsync(null);
            _notifications.Show("Questionnaire archived", $"Archived \"{title}\". Responses, mappings and saved findings are retained. Archived evidence requires review before further use.");
        }, "Deleting questionnaire…", "Could not delete questionnaire.", _logger);
    }

    [RelayCommand]
    private void AddSingleQuestion()
    {
        if (ActiveQuestionnaire is null || IsWorkspaceArchived || string.IsNullOrWhiteSpace(NewQuestionText)) return;
        var sequence = Questions.Count + 1;
        while (Questions.Any(q => q.VariableCode.Equals($"Q{sequence}", StringComparison.OrdinalIgnoreCase))) sequence++;
        Questions.Add(new EditableQuestionnaireQuestionItem
        {
            Id = Guid.NewGuid(),
            SectionTitle = string.IsNullOrWhiteSpace(NewQuestionSection) ? "General" : NewQuestionSection.Trim(),
            VariableCode = $"Q{sequence}",
            QuestionText = NewQuestionText.Trim(),
            QuestionType = NewQuestionType,
            IsRequired = NewQuestionIsRequired,
            OptionsCsv = string.Join("\n", NewQuestionOptionsCsv.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        });
        NewQuestionText = string.Empty;
        NewQuestionOptionsCsv = string.Empty;
    }

    [RelayCommand]
    private async Task BulkAddQuestionsAsync()
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire is null || IsWorkspaceArchived || string.IsNullOrWhiteSpace(BulkQuestionsText)) return;
        if (HasStagedQuestionEdits())
        {
            _notifications.ShowWarning("Unsaved question edits", "Save or reload the current question edits before appending a bulk entry.");
            return;
        }
        await RunBusyAsync(async () =>
        {
            var updated = await _workbenchService.AppendReviewedBulkAsync(new(
                _loadedWorkspaceId.Value, ActiveQuestionnaire.Id, ActiveQuestionnaire.DatasetRevision, BulkQuestionsText,
                NewQuestionSection, NewQuestionType, InstrumentAmendmentReason, InstrumentImpactReviewed) { ImpactFingerprint = _bulkImpactFingerprint });
            BulkQuestionsText = string.Empty;
            ApplyDetail(updated);
            await RefreshListOnlyAsync(updated.Id);
            _notifications.ShowSuccess("Questions added", $"Questionnaire now has {updated.Questions.Count} question(s).");
        }, "Adding pasted questions…", "Could not add pasted questions.", _logger);
    }

    [RelayCommand]
    private void MoveQuestionUp(EditableQuestionnaireQuestionItem? item)
    {
        if (item is null || IsWorkspaceArchived) return;
        var idx = Questions.IndexOf(item);
        if (idx > 0) Questions.Move(idx, idx - 1);
    }

    [RelayCommand]
    private void MoveQuestionDown(EditableQuestionnaireQuestionItem? item)
    {
        if (item is null || IsWorkspaceArchived) return;
        var idx = Questions.IndexOf(item);
        if (idx >= 0 && idx < Questions.Count - 1) Questions.Move(idx, idx + 1);
    }

    [RelayCommand]
    private void RemoveQuestion(EditableQuestionnaireQuestionItem? item)
    {
        if (item is not null && !IsWorkspaceArchived) Questions.Remove(item);
    }

    /// <summary>Duplicates wording into a new draft identity; mappings require independent researcher review.</summary>
    [RelayCommand]
    private void DuplicateQuestion(EditableQuestionnaireQuestionItem? item)
    {
        if (item is null || IsWorkspaceArchived) return;
        var sequence = Questions.Count + 1;
        while (Questions.Any(q => q.VariableCode == $"Q{sequence}")) sequence++;
        Questions.Add(new() { VariableCode = $"Q{sequence}", SectionTitle = item.SectionTitle, QuestionText = item.QuestionText,
            QuestionType = item.QuestionType, IsRequired = item.IsRequired, OptionsCsv = item.OptionsCsv, OriginalOptions = item.OriginalOptions,
            LoadedMetadata = item.ReadMetadata(), Origin = item.Origin, Construct = item.Construct, AnalysisMethod = item.AnalysisMethod, Attribution = item.Attribution, UseRestrictions = item.UseRestrictions, IsConsent = item.IsConsent, AllowOtherOption = item.AllowOtherOption, OtherOptionLabel = item.OtherOptionLabel, GridRowsText = item.GridRowsText, GridColumnsText = item.GridColumnsText,
            MinimumSelections = item.MinimumSelections, MaximumSelections = item.MaximumSelections, MinimumTextLength = item.MinimumTextLength,
            MaximumTextLength = item.MaximumTextLength, MinimumNumericValue = item.MinimumNumericValue, MaximumNumericValue = item.MaximumNumericValue,
            ScaleMin = item.ScaleMin, ScaleMax = item.ScaleMax, ScaleMinLabel = item.ScaleMinLabel, ScaleMaxLabel = item.ScaleMaxLabel });
    }

    [RelayCommand]
    private async Task SaveQuestionsAsync()
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire is null || IsWorkspaceArchived) return;
        await RunBusyAsync(async () =>
        {
            var reqs = BuildStagedQuestionRequests();

            var updated = await _workbenchService.AmendStructureAsync(new(_loadedWorkspaceId.Value, ActiveQuestionnaire.Id,
                ActiveQuestionnaire.DatasetRevision, reqs, InstrumentAmendmentReason, InstrumentImpactReviewed) { ImpactFingerprint = _structureImpactFingerprint });
            ApplyDetail(updated);
            await RefreshListOnlyAsync(updated.Id);
            _notifications.ShowSuccess("Questions saved", $"Saved {updated.Questions.Count} question(s) (Dataset rev {updated.DatasetRevision}).");
        }, "Saving questionnaire questions…", "Could not save questionnaire questions.", _logger);
    }

    [RelayCommand]
    private void StartNewRespondent()
    {
        EditingRespondentId = null;
        RespondentCodeInput = string.Empty;
        RebuildIndividualAnswerForm(null);
    }

    [RelayCommand]
    private void EditRespondent(QuestionnaireRespondentDto? respondent)
    {
        if (respondent is null) return;
        EditingRespondentId = respondent.Id;
        RespondentCodeInput = respondent.RespondentCode;
        RebuildIndividualAnswerForm(respondent);
        IsIndividualEntryMode = true;
        ActiveTabIndex = 1;
    }

    [RelayCommand]
    private async Task SaveIndividualRespondentAsync()
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire is null || IsWorkspaceArchived) return;
        await RunBusyAsync(async () =>
        {
            var answers = IndividualAnswers
                .Select(a => new SaveRespondentAnswerRequest(a.QuestionId, a.RawValue))
                .ToList();

            var updated = await _workbenchService.SaveRespondentAsync(
                _loadedWorkspaceId.Value,
                ActiveQuestionnaire.Id,
                new SaveRespondentRequest(EditingRespondentId, RespondentCodeInput, null, answers));

            ApplyDetail(updated);
            await RefreshListOnlyAsync(updated.Id);
            StartNewRespondent();
            _notifications.ShowSuccess("Response saved", $"Saved respondent row (Total responses: {updated.Respondents.Count}).");
        }, "Saving respondent response…", "Could not save respondent response.", _logger);
    }

    [RelayCommand]
    private async Task PasteSpreadsheetRowsAsync()
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire is null || IsWorkspaceArchived || string.IsNullOrWhiteSpace(SpreadsheetPasteText)) return;
        if (ActiveQuestionnaire.Questions.Count == 0)
        {
            ErrorMessage = "Add questionnaire questions before pasting response rows.";
            return;
        }

        await RunBusyAsync(async () =>
        {
            var lines = SpreadsheetPasteText.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var orderedQuestions = ActiveQuestionnaire.Questions.OrderBy(q => q.DisplayOrder).ToList();
            var batch = new List<SaveRespondentRequest>();

            foreach (var line in lines)
            {
                var cells = line.Contains('\t')
                    ? line.Split('\t').Select(c => c.Trim()).ToList()
                    : TabularDatasetImportService.ParseCsv(line).FirstOrDefault() ?? [];

                if (cells.All(string.IsNullOrWhiteSpace)) continue;

                var answers = new List<SaveRespondentAnswerRequest>();
                for (var i = 0; i < orderedQuestions.Count; i++)
                {
                    var val = i < cells.Count ? cells[i] : null;
                    answers.Add(new SaveRespondentAnswerRequest(orderedQuestions[i].Id, val));
                }

                batch.Add(new SaveRespondentRequest(null, null, null, answers));
            }

            if (batch.Count == 0) return;

            var updated = await _workbenchService.BulkSaveRespondentsAsync(_loadedWorkspaceId.Value, ActiveQuestionnaire.Id, batch);
            SpreadsheetPasteText = string.Empty;
            ApplyDetail(updated);
            await RefreshListOnlyAsync(updated.Id);
            _notifications.ShowSuccess("Rows imported", $"Saved {batch.Count} spreadsheet response row(s).");
        }, "Saving pasted response rows…", "Could not save pasted response rows.", _logger);
    }

    [RelayCommand]
    private async Task DeleteRespondentAsync(QuestionnaireRespondentDto? respondent)
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire is null || respondent is null || IsWorkspaceArchived) return;
        await RunBusyAsync(async () =>
        {
            var updated = await _workbenchService.DeleteRespondentAsync(_loadedWorkspaceId.Value, ActiveQuestionnaire.Id, respondent.Id);
            ApplyDetail(updated);
            await RefreshListOnlyAsync(updated.Id);
        }, "Deleting respondent…", "Could not delete respondent row.", _logger);
    }

    [RelayCommand]
    private async Task SaveQuestionMappingAsync()
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire is null || SelectedMappingQuestion is null || IsWorkspaceArchived) return;
        await RunBusyAsync(async () =>
        {
            var objIds = AvailableObjectives.Where(o => o.IsSelected).Select(o => o.Id).ToList();
            var rqIds = AvailableResearchQuestions.Where(q => q.IsSelected).Select(q => q.Id).ToList();
            var secId = SelectedTemplateSectionOption?.SectionId;

            var updated = await _workbenchService.SaveQuestionMappingsAsync(
                _loadedWorkspaceId.Value,
                ActiveQuestionnaire.Id,
                SelectedMappingQuestion.Id,
                new SaveQuestionMappingsRequest(objIds, rqIds, secId, MappingNotes));

            var qId = SelectedMappingQuestion.Id;
            ApplyDetail(updated);
            SelectedMappingQuestion = Questions.FirstOrDefault(q => q.Id == qId);
            _notifications.ShowSuccess("Mapping saved", "Saved research objective & question mapping.");
        }, "Saving objective mapping…", "Could not save objective mapping.", _logger);
    }

    [RelayCommand] private Task ImportExcelAsync() => BrowseAndInspectTabularFileAsync("Excel workbooks (*.xlsx)|*.xlsx");
    [RelayCommand] private Task ImportCsvAsync() => BrowseAndInspectTabularFileAsync("CSV files (*.csv)|*.csv");

    private async Task BrowseAndInspectTabularFileAsync(string filter)
    {
        if (!_loadedWorkspaceId.HasValue || IsWorkspaceArchived) return;
        var dlg = new OpenFileDialog
        {
            Title = "Select Survey Dataset File",
            Filter = filter
        };
        if (dlg.ShowDialog() != true) return;

        await InspectImportFileAsync(dlg.FileName, null, null);
    }

    [RelayCommand]
    private async Task RefreshImportPreviewAsync()
    {
        if (PendingImport?.SourceFilePath is null) return;
        await InspectImportFileAsync(PendingImport.SourceFilePath, SelectedImportWorksheet, ImportHeaderRowIndex);
    }

    private async Task InspectImportFileAsync(string filePath, string? sheetName, int? headerRow)
    {
        _importCts?.Cancel();
        _importCts = new CancellationTokenSource();
        var ct = _importCts.Token;

        await RunBusyAsync(async () =>
        {
            var preview = await _importService.InspectFileAsync(
                filePath, sheetName, headerRow, ActiveQuestionnaire?.Questions, ct);

            if (!preview.Succeeded)
            {
                ErrorMessage = preview.ErrorMessage ?? "Could not inspect selected dataset file.";
                return;
            }

            PendingImport = preview;
            ImportWorksheets.Clear();
            foreach (var ws in preview.AvailableWorksheets) ImportWorksheets.Add(ws);
            SelectedImportWorksheet = preview.SelectedWorksheetName;
            ImportHeaderRowIndex = preview.SelectedHeaderRowIndex;
            ImportNewTitle = Path.GetFileNameWithoutExtension(preview.OriginalFileName ?? "Imported Dataset");
            ImportAppendToActive = ActiveQuestionnaire is not null;

            ImportWarnings.Clear();
            foreach (var w in preview.Warnings) ImportWarnings.Add(w);

            var suggestedCols = ActiveQuestionnaire is not null
                ? _documentExtractor.SuggestColumnMappings(preview.Columns, ActiveQuestionnaire.Questions)
                : preview.Columns;

            ImportColumns.Clear();
            foreach (var c in suggestedCols)
            {
                ImportColumns.Add(new EditableImportColumnItem
                {
                    ColumnIndex = c.ColumnIndex,
                    RawHeader = c.RawHeader,
                    SamplePreview = string.Join(" | ", c.SampleValues),
                    MissingCount = c.MissingValueCount,
                    IsDuplicateHeader = c.IsDuplicateHeader,
                    IncludeColumn = true,
                    TreatAsTimestampMetadata = c.IsMetadataOrTimestampColumn,
                    TargetExistingQuestionId = c.SuggestedExistingQuestionId,
                    QuestionText = c.NormalizedHeader,
                    QuestionType = c.SuggestedQuestionType,
                    OptionsCsv = string.Join(", ", c.DetectedDistinctOptions)
                });
            }

            ErrorMessage = null;
            ActiveTabIndex = 4;
        }, "Inspecting spreadsheet / CSV structure…", "Failed to inspect file.", _logger);
    }

    [RelayCommand]
    private async Task CommitImportAsync()
    {
        if (!_loadedWorkspaceId.HasValue || PendingImport?.SourceFilePath is null || IsWorkspaceArchived) return;
        _importCts?.Cancel();
        _importCts = new CancellationTokenSource();
        var ct = _importCts.Token;

        await RunBusyAsync(async () =>
        {
            var mappings = ImportColumns.Select(c => new TabularColumnMappingDto(
                c.ColumnIndex,
                c.IncludeColumn,
                c.TreatAsTimestampMetadata,
                ImportAppendToActive ? c.TargetExistingQuestionId : null,
                c.QuestionText,
                "Imported Variables",
                c.QuestionType,
                c.IsRequired,
                c.OptionsCsv.Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList())).ToList();

            var outcome = await _importService.CommitImportAsync(new CommitTabularImportRequest(
                WorkspaceId: _loadedWorkspaceId.Value,
                TargetQuestionnaireId: ImportAppendToActive ? ActiveQuestionnaire?.Id : null,
                NewQuestionnaireTitle: ImportNewTitle,
                NewQuestionnaireDescription: $"Imported from {PendingImport.OriginalFileName}",
                SourceFilePath: PendingImport.SourceFilePath,
                SelectedWorksheetName: SelectedImportWorksheet,
                HeaderRowIndex: ImportHeaderRowIndex,
                ColumnMappings: mappings,
                ContributorLabel: string.IsNullOrWhiteSpace(ContributorLabelInput) ? null : ContributorLabelInput.Trim(),
                RowIdentityColumnHeader: string.IsNullOrWhiteSpace(ImportRowIdentityColumnInput) ? null : ImportRowIdentityColumnInput.Trim()), ct);

            if (!outcome.Succeeded || !outcome.QuestionnaireId.HasValue)
            {
                ErrorMessage = outcome.ErrorMessage ?? "Dataset import failed.";
                return;
            }

            PendingImport = null;
            IsAddDataPanelOpen = false;
            await RefreshListAndSelectAsync(outcome.QuestionnaireId.Value);
            PrimarySectionIndex = 1;
            ActiveTabIndex = 2;
            _notifications.ShowSuccess("Dataset imported",
                $"Imported {outcome.RespondentsImported} respondent(s) and {outcome.QuestionsCreated} new variable(s).");
        }, "Importing dataset rows…", "Could not commit dataset import.", _logger);
    }

    [RelayCommand]
    private void CancelImport()
    {
        _importCts?.Cancel();
        PendingImport = null;
        PendingGoogleFormPreview = null;
        PendingGoogleSheetPreview = null;
        SelectableGoogleFormQuestions.Clear();
        GoogleFormPreviewQuestions.Clear();
        ImportColumns.Clear();
        ImportWarnings.Clear();
        IsAddDataPanelOpen = false;
        ActiveAddDataFlow = "Choose";
        RecomputeGoogleSelectionSummary();
    }

    // ==================== PHASE 2: GOOGLE OAUTH, FORMS, SHEETS, SYNC & QUESTIONNAIRE DOC EXTRACTION ====================

    [RelayCommand]
    private async Task SignInWithGoogleAsync()
    {
        _importCts?.Cancel();
        _importCts = new CancellationTokenSource();
        GoogleState = GoogleIntegrationState.Connecting;
        GoogleStatusText = "Complete Google sign-in in your browser…";
        await RunBusyAsync(async () =>
        {
            var res = await _googleOAuth.SignInAsync(GoogleScopeSelection.FormsAndSheets, _importCts.Token);
            if (!res.Succeeded)
            {
                ErrorMessage = res.ErrorMessage ?? "Google sign-in did not complete.";
            }
            else
            {
                _notifications.ShowSuccess("Google connected", $"Signed in as {res.ConnectedEmail ?? "Google account"} (read-only Forms & Sheets).");
            }
            await RefreshGoogleStatusAsync();
        }, "Opening Google sign-in in your browser…", "Google sign-in failed.", _logger);
    }

    [RelayCommand]
    private async Task TestGoogleConnectionAsync()
    {
        _importCts?.Cancel();
        _importCts = new CancellationTokenSource();
        await RunBusyAsync(async () =>
        {
            var formTarget = string.IsNullOrWhiteSpace(GoogleFormUrlInput) ? null : GoogleFormUrlInput.Trim();
            var sheetTarget = formTarget is null && !string.IsNullOrWhiteSpace(GoogleSheetUrlInput) ? GoogleSheetUrlInput.Trim() : null;

            var result = await _googleOAuth.TestConnectionAsync(formTarget, sheetTarget, _importCts.Token);
            GoogleState = result.ResultingState;
            IsGoogleConnected = result.ResultingState == GoogleIntegrationState.Connected;
            GoogleStatusText = result.SummaryMessage;

            if (result.Succeeded)
            {
                _notifications.ShowSuccess("Google connection verified", result.SummaryMessage);
            }
            else
            {
                ErrorMessage = string.IsNullOrWhiteSpace(result.DetailMessage)
                    ? result.SummaryMessage
                    : $"{result.SummaryMessage} {result.DetailMessage}";
            }
        }, "Testing live Google connection…", "Google connection verification failed.", _logger);
    }

    [RelayCommand]
    private async Task DisconnectGoogleAsync()
    {
        await RunBusyAsync(async () =>
        {
            await _googleOAuth.DisconnectAndRevokeAsync();
            await RefreshGoogleStatusAsync();
            _notifications.Show("Google disconnected", "Local Google tokens were removed and remote revocation was requested. If Google was unreachable, review app access in your Google account. Imported datasets remain available offline.");
        }, "Disconnecting Google…", "Could not disconnect Google account.", _logger);
    }

    [RelayCommand]
    private async Task PreviewGoogleFormAsync()
    {
        if (string.IsNullOrWhiteSpace(GoogleFormUrlInput))
        {
            ErrorMessage = "Enter an authorized Google Forms editor link or Form ID.";
            return;
        }

        _importCts?.Cancel();
        _importCts = new CancellationTokenSource();
        await RunBusyAsync(async () =>
        {
            var preview = await _googleDataService.InspectGoogleFormAsync(GoogleFormUrlInput, _importCts.Token);
            if (!preview.Succeeded)
            {
                ErrorMessage = preview.ErrorMessage;
                return;
            }

            PendingGoogleFormPreview = preview;
            GoogleFormPreviewQuestions.Clear();
            foreach (var q in preview.Questions) GoogleFormPreviewQuestions.Add(q);
            PopulateSelectableGoogleQuestions(preview);
            GooglePreviewWarnings.Clear();
            foreach (var w in preview.Warnings) GooglePreviewWarnings.Add(w);
            ErrorMessage = null;
        }, "Inspecting Google Form structure and responses…", "Could not inspect Google Form.", _logger);
    }

    [RelayCommand(CanExecute = nameof(CanConfirmGoogleFormImport))]
    private async Task CommitGoogleFormImportAsync()
    {
        if (!_loadedWorkspaceId.HasValue || PendingGoogleFormPreview is null || IsWorkspaceArchived) return;
        RecomputeGoogleSelectionSummary();
        if (SelectedGoogleQuestionCount == 0)
        {
            ErrorMessage = GoogleFormImportValidationMessage ?? "Select at least one question before importing.";
            return;
        }

        _importCts?.Cancel();
        _importCts = new CancellationTokenSource();
        await RunBusyAsync(async () =>
        {
            var excludedIds = SelectableGoogleFormQuestions
                .Where(q => !q.IsSelected)
                .Select(q => q.ExternalQuestionId)
                .ToHashSet(StringComparer.Ordinal);

            var expectedTitle = PendingGoogleFormPreview.Title ?? "Imported Google Form";
            var outcome = await _googleDataService.CommitGoogleFormImportAsync(new CommitGoogleFormImportRequest(
                WorkspaceId: _loadedWorkspaceId.Value,
                FormUrlOrId: PendingGoogleFormPreview.FormId!,
                TargetExistingQuestionnaireId: ImportAppendToActive ? ActiveQuestionnaire?.Id : null,
                OverrideTitle: null,
                ExcludeDetectedPiiFields: GoogleExcludePii,
                ExcludedExternalQuestionIds: excludedIds,
                ContributorLabel: string.IsNullOrWhiteSpace(ContributorLabelInput) ? null : ContributorLabelInput.Trim(),
                IsSharedResource: IsSharedTeamResource,
                IncludeResponses: GoogleImportIncludeResponses), _importCts.Token);

            if (!outcome.Succeeded || !outcome.QuestionnaireId.HasValue)
            {
                ErrorMessage = outcome.ErrorMessage;
                return;
            }

            PendingGoogleFormPreview = null;
            GoogleFormPreviewQuestions.Clear();
            SelectableGoogleFormQuestions.Clear();
            await RefreshListAndSelectAsync(outcome.QuestionnaireId.Value);

            LastImportedQuestionnaireTitle = ActiveQuestionnaire?.Title ?? expectedTitle;
            LastImportedQuestionCount = ActiveQuestionnaire?.Questions.Count ?? outcome.QuestionsCreated;
            LastImportedResponseCount = ActiveQuestionnaire?.Respondents.Count ?? outcome.RespondentsImported;
            LastImportedDatasetStatus = LastImportedResponseCount > 0
                ? $"Dataset ready ({LastImportedResponseCount} response(s))"
                : "Structure imported (0 responses — ready for response collection or sync)";
            ActiveAddDataFlow = "GoogleFormsComplete";
            IsAddDataPanelOpen = true;
            RecomputeGoogleSelectionSummary();

            _notifications.ShowSuccess("Google Form imported",
                $"Imported \"{LastImportedQuestionnaireTitle}\" ({LastImportedQuestionCount} question(s), {LastImportedResponseCount} response(s)).");
        }, "Importing Google Form dataset…", "Google Form import failed.", _logger);
    }

    [RelayCommand]
    private async Task PreviewGoogleSheetAsync()
    {
        if (string.IsNullOrWhiteSpace(GoogleSheetUrlInput))
        {
            ErrorMessage = "Enter an authorized Google Sheets link or Spreadsheet ID.";
            return;
        }

        _importCts?.Cancel();
        _importCts = new CancellationTokenSource();
        await RunBusyAsync(async () =>
        {
            var preview = await _googleDataService.InspectGoogleSheetAsync(
                GoogleSheetUrlInput,
                SelectedGoogleSheetTab?.Title,
                GoogleSheetRangeInput,
                null,
                ActiveQuestionnaire?.Questions,
                _importCts.Token);

            if (!preview.Succeeded)
            {
                ErrorMessage = preview.ErrorMessage;
                return;
            }

            PendingGoogleSheetPreview = preview;
            GoogleSheetTabs.Clear();
            foreach (var t in preview.AvailableWorksheets) GoogleSheetTabs.Add(t);
            SelectedGoogleSheetTab = GoogleSheetTabs.FirstOrDefault(t => t.Title == preview.SelectedWorksheetTitle);
            GooglePreviewWarnings.Clear();
            foreach (var w in preview.Warnings) GooglePreviewWarnings.Add(w);
            ErrorMessage = null;
        }, "Inspecting Google Sheet worksheets and values…", "Could not inspect Google Sheet.", _logger);
    }

    [RelayCommand]
    private async Task CommitGoogleSheetImportAsync()
    {
        if (!_loadedWorkspaceId.HasValue || PendingGoogleSheetPreview?.TabularPreview is null || IsWorkspaceArchived) return;
        _importCts?.Cancel();
        _importCts = new CancellationTokenSource();
        await RunBusyAsync(async () =>
        {
            var suggestedCols = ImportAppendToActive && ActiveQuestionnaire is not null
                ? _documentExtractor.SuggestColumnMappings(PendingGoogleSheetPreview.TabularPreview.Columns, ActiveQuestionnaire.Questions)
                : PendingGoogleSheetPreview.TabularPreview.Columns;

            var colMappings = suggestedCols.Select(c => new TabularColumnMappingDto(
                c.ColumnIndex,
                true,
                c.IsMetadataOrTimestampColumn,
                ImportAppendToActive ? c.SuggestedExistingQuestionId : null,
                c.NormalizedHeader,
                PendingGoogleSheetPreview.SelectedWorksheetTitle,
                c.SuggestedQuestionType,
                false,
                c.DetectedDistinctOptions)).ToList();

            var outcome = await _googleDataService.CommitGoogleSheetImportAsync(new CommitGoogleSheetImportRequest(
                WorkspaceId: _loadedWorkspaceId.Value,
                SpreadsheetUrlOrId: PendingGoogleSheetPreview.SpreadsheetId!,
                WorksheetTitle: PendingGoogleSheetPreview.SelectedWorksheetTitle ?? "Sheet1",
                WorksheetId: PendingGoogleSheetPreview.SelectedWorksheetId,
                Range: PendingGoogleSheetPreview.SelectedRange,
                HeaderRowIndex: PendingGoogleSheetPreview.TabularPreview.SelectedHeaderRowIndex,
                TargetExistingQuestionnaireId: ImportAppendToActive ? ActiveQuestionnaire?.Id : null,
                NewQuestionnaireTitle: PendingGoogleSheetPreview.SpreadsheetTitle,
                RowIdentityColumnHeader: string.IsNullOrWhiteSpace(GoogleRowIdentityColumnInput) ? null : GoogleRowIdentityColumnInput.Trim(),
                ColumnMappings: colMappings,
                ContributorLabel: string.IsNullOrWhiteSpace(ContributorLabelInput) ? null : ContributorLabelInput.Trim(),
                IsSharedResource: IsSharedTeamResource), _importCts.Token);

            if (!outcome.Succeeded || !outcome.QuestionnaireId.HasValue)
            {
                ErrorMessage = outcome.ErrorMessage;
                return;
            }

            PendingGoogleSheetPreview = null;
            IsAddDataPanelOpen = false;
            await RefreshListAndSelectAsync(outcome.QuestionnaireId.Value);
            PrimarySectionIndex = 1;
            ActiveTabIndex = 2;
            _notifications.ShowSuccess("Google Sheet imported",
                $"Imported {outcome.RespondentsImported} row(s) and {outcome.QuestionsCreated} variable(s).");
        }, "Importing Google Sheet dataset…", "Google Sheet import failed.", _logger);
    }

    [RelayCommand]
    private async Task RefreshConnectedResponsesAsync()
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire is null || IsWorkspaceArchived) return;
        _importCts?.Cancel();
        _importCts = new CancellationTokenSource();
        await RunBusyAsync(async () =>
        {
            var outcome = await _googleDataService.RefreshConnectedResponsesAsync(
                _loadedWorkspaceId.Value, ActiveQuestionnaire.Id, forceFullReconciliation: true, _importCts.Token);

            if (!outcome.Succeeded)
            {
                ErrorMessage = outcome.ErrorMessage ?? "Synchronisation did not complete.";
                return;
            }

            await LoadQuestionnaireDetailAsync(ActiveQuestionnaire.Id);
            await RefreshListOnlyAsync(ActiveQuestionnaire.Id);
            _notifications.ShowSuccess("Responses synchronised",
                $"+{outcome.NewResponsesAdded} new, {outcome.ExistingResponsesUpdated} updated, {outcome.ProtectedCleanedOverrides} cleaned override(s) protected, {outcome.RemoteDeletedFlaggedForReview} flagged for review.");
        }, "Refreshing responses from Google…", "Response synchronisation failed.", _logger);
    }

    [RelayCommand]
    private async Task ImportQuestionnaireDocumentAsync()
    {
        if (!_loadedWorkspaceId.HasValue || IsWorkspaceArchived) return;
        var dlg = new OpenFileDialog
        {
            Title = "Import Questionnaire Document (PDF, DOCX, TXT, XLSX, CSV)",
            Filter = "Questionnaire Documents (*.pdf;*.docx;*.txt;*.xlsx;*.csv)|*.pdf;*.docx;*.txt;*.xlsx;*.csv"
        };
        if (dlg.ShowDialog() != true) return;

        await RunBusyAsync(async () =>
        {
            var extracted = await _documentExtractor.ExtractFromFileAsync(dlg.FileName);
            if (!extracted.Succeeded)
            {
                ErrorMessage = extracted.ErrorMessage ?? "Could not extract questions from the selected document.";
                return;
            }

            var created = await _workbenchService.CreateAsync(_loadedWorkspaceId.Value, new CreateQuestionnaireRequest(
                extracted.SuggestedTitle ?? "Extracted Questionnaire",
                $"Extracted from {extracted.SourceFileName}",
                DatasetSourceType.DocumentExtracted));

            var reqs = extracted.Questions.Select((q, idx) => new SaveQuestionnaireQuestionRequest(
                Guid.NewGuid(), q.SectionTitle, $"Q{idx + 1}", q.QuestionText, q.SuggestedType, q.IsRequired, idx, q.DetectedOptions)).ToList();

            var saved = await _workbenchService.SaveQuestionsAsync(_loadedWorkspaceId.Value, created.Id, reqs);
            await RefreshListAndSelectAsync(saved.Id);
            ActiveTabIndex = 0;
            _notifications.ShowSuccess("Questionnaire extracted",
                $"Extracted {saved.Questions.Count} question(s) from {extracted.SourceFileName}. Review and edit them in the Builder, then import or merge responses.");
        }, "Extracting questionnaire questions…", "Failed to extract questionnaire document.", _logger);
    }

    private async Task RefreshGoogleStatusAsync()
    {
        ResetGoogleResourceDiscovery();
        // Isolate optional remote Google status retrieval so backend or OAuth issues
        // only update the compact indicator and never prevent local questionnaires from loading.
        try
        {
            var status = await _googleOAuth.GetConnectionStatusAsync();
            IsGoogleAvailable = status.IsClientConfigured;
            IsGoogleConnected = status.IsConnected;
            GoogleState = status.State;
            GoogleStatusText = status.StatusMessage ?? GoogleOAuthOptions.GetDisplayLabel(status.State);
        }
        catch (Exception ex)
        {
            IsGoogleAvailable = false;
            IsGoogleConnected = false;
            GoogleState = GoogleIntegrationState.ConnectionFailed;
            GoogleStatusText = "Google status unavailable. Local questionnaires and offline imports remain available.";
            _logger.LogWarning(ex, "Optional Google status refresh failed while opening Questionnaires & Data");
        }
        finally
        {
            OnPropertyChanged(nameof(CanConnectGoogleDirectly));
            OnPropertyChanged(nameof(IsGoogleAccountLinkingRequired));
            OnPropertyChanged(nameof(CompactGoogleConnectionText));
        }
    }

    private async Task LoadForActiveWorkspaceAsync()
    {
        var active = _workspaceContext.Current;
        if (_loadedWorkspaceId != active?.Id || _managerWorkspaceOwner != active?.OwnerResearcherId)
        {
            ResetManagerContext(); ResetInstrumentAuthoringState();
        }
        _managerWorkspaceOwner = active?.OwnerResearcherId;
        if (active is null)
        {
            _loadedWorkspaceId = null;
            IsWorkspaceMissing = true;
            return;
        }

        IsWorkspaceMissing = false;
        _loadedWorkspaceId = active.Id;
        WorkspaceTitle = active.Name;

        await RunBusyAsync(async () =>
        {
            await RefreshGoogleStatusAsync();
            if (!IsManagerContextCurrent(active.Id, active.OwnerResearcherId)) return;
            await LoadMappingTargetsAsync(active.Id);
            if (!IsManagerContextCurrent(active.Id, active.OwnerResearcherId)) return;
            await RefreshListAndSelectAsync(null);
        }, "Loading Questionnaires & Data…", "Could not load questionnaires for this workspace.", _logger);
    }

    private async Task LoadMappingTargetsAsync(Guid workspaceId)
    {
        var owner = _managerWorkspaceOwner;
        AvailableObjectives.Clear();
        AvailableResearchQuestions.Clear();
        AvailableTemplateSections.Clear();
        AvailableTemplateSections.Add(new TemplateSectionMappingOption(null, "(No template section linked)"));

        var starter = await _starterService.GetForWorkspaceAsync(workspaceId);
        if (!IsManagerContextCurrent(workspaceId, owner)) return;
        if (starter is not null)
        {
            foreach (var o in starter.Objectives)
                AvailableObjectives.Add(new SelectableMappingTargetItem { Id = o.Id, Label = o.Statement });
            foreach (var q in starter.Questions)
                AvailableResearchQuestions.Add(new SelectableMappingTargetItem { Id = q.Id, Label = q.QuestionText });
        }

        var tpl = await _templateService.GetActiveForWorkspaceAsync(workspaceId);
        if (!IsManagerContextCurrent(workspaceId, owner)) return;
        if (tpl is not null)
        {
            foreach (var s in tpl.Sections)
                AvailableTemplateSections.Add(new TemplateSectionMappingOption(s.Id, string.IsNullOrWhiteSpace(s.DisplayNumber) ? s.Title : $"{s.DisplayNumber} {s.Title}"));
        }
    }

    private async Task RefreshListAndSelectAsync(Guid? selectId)
    {
        if (!_loadedWorkspaceId.HasValue) return;
        var workspace = _loadedWorkspaceId.Value; var owner = _managerWorkspaceOwner;
        var list = await _workbenchService.ListAsync(workspace);
        if (!IsManagerContextCurrent(workspace, owner)) return;
        Questionnaires.Clear();
        foreach (var q in list) Questionnaires.Add(q);

        var target = selectId.HasValue
            ? Questionnaires.FirstOrDefault(q => q.Id == selectId.Value)
            : Questionnaires.FirstOrDefault();

        _suppressQuestionnaireSelectionLoad = true;
        try { SelectedQuestionnaireSummary = target; } finally { _suppressQuestionnaireSelectionLoad = false; }
        if (target is not null)
        {
            await LoadQuestionnaireDetailAsync(target.Id);
        }
        else
        {
            ActiveQuestionnaire = null;
            Questions.Clear();
            Respondents.Clear();
            Revisions.Clear();
            DatasetSummaryLine = "No questionnaires in this workspace yet.";
        }
        RefreshDashboardKpis();
        await RefreshManagerCoreAsync();
    }

    private async Task RefreshListOnlyAsync(Guid currentId)
    {
        if (!_loadedWorkspaceId.HasValue) return;
        var workspace = _loadedWorkspaceId.Value; var owner = _managerWorkspaceOwner;
        var list = await _workbenchService.ListAsync(workspace);
        if (!IsManagerContextCurrent(workspace, owner)) return;
        Questionnaires.Clear();
        foreach (var q in list) Questionnaires.Add(q);
        SelectedQuestionnaireSummary = Questionnaires.FirstOrDefault(q => q.Id == currentId);
        RefreshDashboardKpis(); await RefreshManagerCoreAsync();
    }

    private async Task LoadQuestionnaireDetailAsync(Guid questionnaireId)
    {
        if (!_loadedWorkspaceId.HasValue) return;
        var workspace = _loadedWorkspaceId.Value; var owner = _managerWorkspaceOwner; var version = ++_detailLoadVersion;
        var detail = await Task.Run(() => _workbenchService.GetByIdAsync(workspace, questionnaireId));
        if (detail is not null && detail.WorkspaceId == workspace && IsManagerContextCurrent(workspace, owner) && version == _detailLoadVersion)
        {
            var refreshSimulationCounts = IncludeManagerSimulatedData && ActiveQuestionnaire?.Id != detail.Id;
            ApplyDetail(detail);
            if (refreshSimulationCounts) await RefreshManagerCoreAsync();
        }
    }

    private void ApplyDetail(QuestionnaireDetailDto detail)
    {
        var instrumentChanged = ActiveQuestionnaire?.Id != detail.Id;
        if (instrumentChanged) { IsGooglePublicationPanelExpanded = false; IsInstrumentDesignPanelExpanded = false; IsManagerRelationshipsExpanded = false; }
        var selectedQuestion = instrumentChanged ? null : SelectedMappingQuestion?.Id;
        _structureImpactFingerprint = null; _bulkImpactFingerprint = null; InstrumentImpactReviewed = false;
        QuestionnaireQualityFindings.Clear();
        SelectedQualityQuestion = null;
        SelectedQualityFinding = null; QualityDecisionJustification = ""; QualityDecisionStatus = "";
        ApprovedInstrumentPreview = "";
        if (ActiveQuestionnaire?.Id != detail.Id)
        {
            _designQuestionnaireId = null;
            InstrumentHistory.Clear();
            InstrumentStateText = "Load the saved design before editing.";
        }
        StudyPopulation = detail.TargetPopulation ?? string.Empty;
        StudyPurpose = detail.ResearchPurpose ?? string.Empty;
        StudyIsSimulated = detail.IsSimulated;
        MappingReviewRows.Clear();
        ActiveQuestionnaire = detail;
        OnPropertyChanged(nameof(ClassificationSummary));
        IsWorkspaceArchived = detail.IsWorkspaceArchived;
        EditTitle = detail.Title;
        EditDescription = detail.Description;

        Questions.Clear();
        foreach (var q in detail.Questions)
        {
            Questions.Add(new EditableQuestionnaireQuestionItem
            {
                Id = q.Id,
                SectionTitle = q.SectionTitle,
                VariableCode = q.VariableCode,
                QuestionText = q.QuestionText,
                QuestionType = q.QuestionType,
                IsRequired = q.IsRequired,
                OptionsCsv = string.Join("\n", q.Options.Select(o => o.Label)), OriginalOptions = q.Options.Select(o => o.Label).ToArray(),
                ScaleMin = q.ScaleMin, ScaleMax = q.ScaleMax, ScaleMinLabel = q.ScaleMinLabel, ScaleMaxLabel = q.ScaleMaxLabel,
                MappingCount = q.Mappings.Count
            });
        }

        Respondents.Clear();
        foreach (var r in detail.Respondents) Respondents.Add(r);

        Revisions.Clear();
        foreach (var rev in detail.Revisions) Revisions.Add(rev);

        ValidationWarnings.Clear();
        foreach (var w in detail.Validation.Warnings) ValidationWarnings.Add(w);

        DatasetSummaryLine = $"Rev {detail.DatasetRevision} · {detail.Questions.Count} question(s) · {detail.Respondents.Count} respondent(s) · {detail.SourceType}";
        CanRefreshConnectedResponses = !string.IsNullOrWhiteSpace(detail.ExternalResourceId) &&
            detail.SourceType is DatasetSourceType.GoogleForms or DatasetSourceType.GoogleSheets;
        SyncStatusSummary = detail.LastSyncedUtc.HasValue
            ? $"Last synced {detail.LastSyncedUtc.Value.ToLocalTime():yyyy-MM-dd HH:mm} ({detail.LastSyncStatus ?? "Synced"})" +
              (string.IsNullOrWhiteSpace(detail.LastSyncError) ? string.Empty : $" — {detail.LastSyncError}")
            : string.Empty;
        RefreshDashboardKpis();
        RebuildIndividualAnswerForm(null);
        SelectedMappingQuestion = Questions.FirstOrDefault(q => q.Id == selectedQuestion) ?? Questions.FirstOrDefault();
        LoadMappingStateForQuestion(SelectedMappingQuestion);
        PopulateSavedMappingRows(detail, instrumentChanged);
        PopulateManagerAnalysis(detail);
    }

    private void RebuildIndividualAnswerForm(QuestionnaireRespondentDto? respondent)
    {
        IndividualAnswers.Clear();
        if (ActiveQuestionnaire is null) return;

        var existingByQ = respondent?.Values.ToDictionary(v => v.QuestionId) ?? [];
        foreach (var q in ActiveQuestionnaire.Questions)
        {
            existingByQ.TryGetValue(q.Id, out var existing);
            IndividualAnswers.Add(new EditableRespondentAnswerItem
            {
                QuestionId = q.Id,
                VariableCode = q.VariableCode,
                QuestionText = q.QuestionText,
                QuestionType = q.QuestionType,
                IsRequired = q.IsRequired,
                OptionHint = q.Options.Count > 0 ? $"Options: {string.Join(" | ", q.Options.Select(o => o.Label))}" : q.QuestionType.ToString(),
                RawValue = existing?.RawValue ?? string.Empty,
                ValidationWarning = existing is not null && existing.Disposition != QuestionnaireResponseDisposition.Applicable ? existing.AvailabilityLabel : existing?.ValidationWarning
            });
        }
    }

    private void LoadMappingStateForQuestion(EditableQuestionnaireQuestionItem? questionItem)
    {
        foreach (var o in AvailableObjectives) o.IsSelected = false;
        foreach (var q in AvailableResearchQuestions) q.IsSelected = false;
        SelectedTemplateSectionOption = AvailableTemplateSections.FirstOrDefault();
        MappingNotes = string.Empty;

        if (questionItem is null || ActiveQuestionnaire is null) return;
        var dto = ActiveQuestionnaire.Questions.FirstOrDefault(q => q.Id == questionItem.Id);
        if (dto is null) return;

        var mappedObjs = dto.Mappings.Where(m => m.ResearchObjectiveId.HasValue).Select(m => m.ResearchObjectiveId!.Value).ToHashSet();
        var mappedRqs = dto.Mappings.Where(m => m.ResearchQuestionId.HasValue).Select(m => m.ResearchQuestionId!.Value).ToHashSet();
        var mappedSec = dto.Mappings.FirstOrDefault(m => m.TemplateSectionId.HasValue)?.TemplateSectionId;

        foreach (var o in AvailableObjectives) o.IsSelected = mappedObjs.Contains(o.Id);
        foreach (var q in AvailableResearchQuestions) q.IsSelected = mappedRqs.Contains(q.Id);
        SelectedTemplateSectionOption = AvailableTemplateSections.FirstOrDefault(s => s.SectionId == mappedSec) ?? AvailableTemplateSections.FirstOrDefault();
        MappingNotes = dto.Mappings.FirstOrDefault(m => !string.IsNullOrWhiteSpace(m.MappingNotes))?.MappingNotes ?? string.Empty;
    }

    private void OnWorkspaceContextChanged(object? sender, EventArgs e)
    {
        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher)
            dispatcher.BeginInvoke(async () => await LoadForActiveWorkspaceAsync());
        else _ = LoadForActiveWorkspaceAsync();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ResetGoogleResourceDiscovery();
        _importCts?.Cancel();
        _importCts?.Dispose();
        _questionnaireGenerationCancellation?.Cancel();
        _questionnaireGenerationCancellation?.Dispose();
        _googleCollectionCancellation?.Cancel();
        _googleCollectionCancellation?.Dispose();
        _managerLoadCancellation?.Cancel(); _managerAnalysisCancellation?.Cancel();
        _wholeWorkflowCancellation?.Cancel();
        _sharedResearchSubscription?.Dispose();
        _workspaceContext.Changed -= OnWorkspaceContextChanged;
    }
}
