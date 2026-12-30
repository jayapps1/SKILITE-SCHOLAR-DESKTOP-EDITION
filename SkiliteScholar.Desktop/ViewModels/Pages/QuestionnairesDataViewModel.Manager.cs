using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>Card commands retain their owner inside context-menu popup binding scopes.</summary>
public sealed record QuestionnaireManagerCard(QuestionnaireManagerItem Item, QuestionnairesDataViewModel Owner);
public sealed record QuestionnaireFindingGroup(string Title, IReadOnlyList<QuestionnaireManagerFinding> Findings)
{
    public bool IsEmpty => Findings.Count == 0;
    public string EmptyMessage => Title == "Report readiness"
        ? "No current approved genuine findings are available here for report review. Collection alone does not establish achievement."
        : "No saved results in this category yet. Analyse the questionnaire, then review and save appropriate findings.";
}

/// <summary>Task-focused navigation and deterministic orchestration reuse the canonical services.</summary>
public sealed partial class QuestionnairesDataViewModel
{
    private readonly IQuestionnaireManagerService? _managerService;
    private readonly IStatisticalAnalysisService? _managerAnalysis;
    private CancellationTokenSource? _managerLoadCancellation;
    private CancellationTokenSource? _managerAnalysisCancellation;
    private Guid? _managerWorkspaceOwner;
    private long _managerLoadVersion;
    private long _detailLoadVersion;
    private bool _managerNavigationChanging;
    private bool _suppressQuestionnaireSelectionLoad;
    private bool _resettingManager;
    private Guid? _managerAnalysisInstrument;
    private int _managerAnalysisRevision;
    public const string ManagerSimulationWarning = "SIMULATED TEST DATA — NOT FOR EMPIRICAL SUBMISSION";
    public ObservableCollection<QuestionnaireManagerCard> ManagerCards { get; } = [];
    public ObservableCollection<QuestionnaireFindingGroup> ManagerFindingGroups { get; } = [];
    public ObservableCollection<AnalysisQuestionSelection> ManagerQuestionSelections { get; } = [];
    public ObservableCollection<string> ManagerSections { get; } = [];
    public ObservableCollection<StatisticalAnalysisResultDto> ManagerAnalysisResults { get; } = [];
    public IReadOnlyList<PlanningChoice<QuestionnaireAnalysisScope>> ManagerAnalysisScopes { get; } =
    [new(QuestionnaireAnalysisScope.EntireQuestionnaire, "Intelligent Automatic Analysis"),
     new(QuestionnaireAnalysisScope.Objective, "Analyse by research objective"),
     new(QuestionnaireAnalysisScope.ResearchQuestion, "Analyse by research question"),
     new(QuestionnaireAnalysisScope.Sections, "Analyse a questionnaire section"),
     new(QuestionnaireAnalysisScope.SelectedQuestions, "Analyse selected items"),
     new(QuestionnaireAnalysisScope.Demographics, "Respondent characteristics"),
     new(QuestionnaireAnalysisScope.WrittenResponses, "Written responses")];
    [ObservableProperty] public partial QuestionnaireManagerSnapshot? ManagerSnapshot { get; set; }
    [ObservableProperty] public partial QuestionnaireManagerCard? SelectedManagerCard { get; set; }
    [ObservableProperty] public partial int ManagerArea { get; set; }
    [ObservableProperty] public partial bool IsCreationChooserOpen { get; set; }
    [ObservableProperty] public partial string QuestionnaireCreationMode { get; set; } = "Choose";
    [ObservableProperty] public partial string ManagerContextMessage { get; set; } = "Manual creation and supported imports remain available without an AI provider.";
    [ObservableProperty] public partial string ManagerDuplicateTitle { get; set; } = "";
    [ObservableProperty] public partial bool IsGooglePublicationPanelExpanded { get; set; }
    [ObservableProperty] public partial bool IsInstrumentDesignPanelExpanded { get; set; }
    [ObservableProperty] public partial bool IsManagerRelationshipsExpanded { get; set; }
    [ObservableProperty] public partial bool IncludeManagerSimulatedData { get; set; }
    [ObservableProperty] public partial bool IsManagerAdvancedSettingsExpanded { get; set; }
    [ObservableProperty] public partial PlanningChoice<QuestionnaireAnalysisScope>? SelectedManagerAnalysisScope { get; set; }
    [ObservableProperty] public partial SelectableMappingTargetItem? ManagerAnalysisObjective { get; set; }
    [ObservableProperty] public partial SelectableMappingTargetItem? ManagerAnalysisResearchQuestion { get; set; }
    [ObservableProperty] public partial string? ManagerAnalysisSection { get; set; }
    [ObservableProperty] public partial string ManagerAnalysisPopulation { get; set; } = "";
    [ObservableProperty] public partial bool ManagerExcludeDuplicates { get; set; }
    [ObservableProperty] public partial string ManagerAnalysisStatus { get; set; } = "Automatic analysis summarizes eligible items independently. Research relationships are optional for basic summaries.";
    public bool IsManagerQuestionnaires => ManagerArea == 0;
    public bool IsManagerResponses => ManagerArea == 1;
    public bool IsManagerAnalyse => ManagerArea == 2;
    public bool IsManagerFindings => ManagerArea == 3;
    public bool IsManagerAdvanced => ManagerArea == 4;
    public bool IsManagerOverview => IsManagerQuestionnaires && IsDashboardListSubMode && !IsCreationChooserOpen && QuestionnaireCreationMode == "Choose";
    public string ManagerAreaLabel => ManagerArea switch { 1 => "Responses", 2 => "Analysis", 3 => "Research Findings", 4 => "Advanced Tools", _ => "Questionnaires" };
    public bool IsCreationGenerationVisible => IsManagerQuestionnaires && QuestionnaireCreationMode == "AI";
    public bool IsCreationDocumentVisible => IsManagerQuestionnaires && QuestionnaireCreationMode == "Document";
    public bool IsCreationDuplicateVisible => IsManagerQuestionnaires && QuestionnaireCreationMode == "Duplicate";
    public bool HasManagerCards => ManagerCards.Count > 0;
    public bool IsManagerSimulation => SelectedManagerCard?.Item.Summary.IsSimulated == true;
    public bool ManagerNeedsObjective => SelectedManagerAnalysisScope?.Value == QuestionnaireAnalysisScope.Objective;
    public bool ManagerNeedsResearchQuestion => SelectedManagerAnalysisScope?.Value == QuestionnaireAnalysisScope.ResearchQuestion;
    public bool ManagerNeedsSection => SelectedManagerAnalysisScope?.Value == QuestionnaireAnalysisScope.Sections;
    public bool ManagerNeedsSelectedItems => SelectedManagerAnalysisScope?.Value == QuestionnaireAnalysisScope.SelectedQuestions;
    public int ManagerApprovedCount => ManagerSnapshot?.Approved ?? 0;
    public int ManagerPublishedCount => ManagerSnapshot?.Published ?? 0;
    public int ManagerImportedCount => ManagerSnapshot?.ImportedSubmissions ?? 0;
    public int ManagerAwaitingAnalysisCount => ManagerSnapshot?.AwaitingAnalysis ?? 0;
    public int ManagerFindingCount => ManagerSnapshot?.AvailableFindings ?? 0;
    public int ManagerAttentionCount => ManagerSnapshot?.RequiringAttention ?? 0;
    public string ManagerAnalysisAvailabilityMessage => ActiveQuestionnaire is null ? "Select a questionnaire to analyse."
        : IsManagerSimulation && !IncludeManagerSimulatedData ? "No simulated submissions are currently eligible. Advanced Settings offers explicit inclusion for isolated test analysis."
        : ActiveQuestionnaire.Respondents.Count == 0 ? "Collect or import responses before analysis. Questionnaire creation alone does not create findings."
        : SelectedManagerCard?.Item.Responses.AvailableForAnalysis == 0 ? "No submissions are currently eligible; review participation, exclusions and source availability."
        : "Review item-specific valid counts and limitations after analysis.";
    public bool CanRunManagerAnalysis => _managerAnalysis is not null && IsNotBusy && ActiveQuestionnaire is { Respondents.Count: > 0 }
        && (SelectedManagerCard is null || SelectedManagerCard.Item.Responses.AvailableForAnalysis > 0)
        && (!IsManagerSimulation || IncludeManagerSimulatedData)
        && (!ManagerNeedsObjective || ManagerAnalysisObjective is not null)
        && (!ManagerNeedsResearchQuestion || ManagerAnalysisResearchQuestion is not null)
        && (!ManagerNeedsSection || !string.IsNullOrWhiteSpace(ManagerAnalysisSection))
        && (!ManagerNeedsSelectedItems || ManagerQuestionSelections.Any(q => q.IsSelected));

    partial void OnManagerAreaChanged(int value)
    {
        if (!_managerNavigationChanging)
        {
            _managerNavigationChanging = true;
            PrimarySectionIndex = value switch { 0 => 0, 1 => 1, 4 => 2, _ => -1 };
            _managerNavigationChanging = false;
        }
        NotifyManagerPresentation();
    }
    partial void OnPrimarySectionIndexChanged(int value)
    {
        if (_managerNavigationChanging) return;
        _managerNavigationChanging = true;
        ManagerArea = value switch { 1 => 1, 2 => 4, _ => 0 };
        _managerNavigationChanging = false;
    }
    partial void OnQuestionnaireCreationModeChanged(string value) => NotifyManagerPresentation();
    partial void OnIsCreationChooserOpenChanged(bool value) => NotifyManagerPresentation();
    partial void OnSelectedManagerAnalysisScopeChanged(PlanningChoice<QuestionnaireAnalysisScope>? value) => NotifyManagerPresentation();
    partial void OnManagerAnalysisObjectiveChanged(SelectableMappingTargetItem? value) => NotifyManagerPresentation();
    partial void OnManagerAnalysisResearchQuestionChanged(SelectableMappingTargetItem? value) => NotifyManagerPresentation();
    partial void OnManagerAnalysisSectionChanged(string? value) => NotifyManagerPresentation();
    partial void OnIncludeManagerSimulatedDataChanged(bool value)
    {
        NotifyManagerPresentation();
        if (!_resettingManager && _managerService is not null && _loadedWorkspaceId.HasValue) _ = RefreshQuestionnaireManagerAsync();
    }
    partial void OnSelectedManagerCardChanged(QuestionnaireManagerCard? value)
    {
        if (value is not null && SelectedQuestionnaireSummary?.Id != value.Item.Id)
            SelectedQuestionnaireSummary = Questionnaires.FirstOrDefault(q => q.Id == value.Item.Id);
        RebuildManagerFindings(); NotifyManagerPresentation();
    }
    private void NotifyManagerPresentation()
    {
        foreach (var name in new[] { nameof(IsManagerQuestionnaires), nameof(IsManagerResponses), nameof(IsManagerAnalyse), nameof(IsManagerFindings), nameof(IsManagerAdvanced),
            nameof(ManagerAreaLabel), nameof(IsManagerOverview), nameof(IsCreationGenerationVisible), nameof(IsCreationDocumentVisible), nameof(IsCreationDuplicateVisible), nameof(HasManagerCards), nameof(IsManagerSimulation),
            nameof(ManagerNeedsObjective), nameof(ManagerNeedsResearchQuestion), nameof(ManagerNeedsSection), nameof(ManagerNeedsSelectedItems), nameof(ManagerApprovedCount),
            nameof(ManagerPublishedCount), nameof(ManagerImportedCount), nameof(ManagerAwaitingAnalysisCount), nameof(ManagerFindingCount), nameof(ManagerAttentionCount), nameof(ManagerAnalysisAvailabilityMessage), nameof(CanRunManagerAnalysis) }) OnPropertyChanged(name);
        AnalyseManagedQuestionnaireCommand.NotifyCanExecuteChanged();
    }
    private bool IsManagerContextCurrent(Guid workspace, Guid? owner) => _loadedWorkspaceId == workspace
        && (_workspaceContext.Current is { } active ? active.Id == workspace && (!owner.HasValue || active.OwnerResearcherId == owner) : !owner.HasValue);

    [RelayCommand] private void SelectManagerArea(string? value)
    {
        if (!int.TryParse(value, out var area) || area is < 0 or > 4) return;
        ManagerArea = area; IsAddDataPanelOpen = false; IsCreationChooserOpen = false; QuestionnaireCreationMode = "Choose";
        if (area == 0) QuestionnaireSubModeIndex = 0;
        if (area == 1) QuestionnaireSubModeIndex = 0;
        if (area == 3 && _questionnaireWorkflow is not null && !IsBusy) _ = ReloadCompleteFindingsAsync();
    }
    [RelayCommand] private void CancelManagerOperation()
    { _managerLoadCancellation?.Cancel(); _managerAnalysisCancellation?.Cancel(); _wholeWorkflowCancellation?.Cancel(); }
    [RelayCommand] private async Task RefreshQuestionnaireManagerAsync()
    {
        if (_managerService is null || !_loadedWorkspaceId.HasValue) return;
        await RunBusyAsync(RefreshManagerCoreAsync, "Loading questionnaire manager…", "Could not refresh the manager. Check the selected workspace and try Refresh again; saved research is preserved.", _logger);
    }
    private async Task RefreshManagerCoreAsync()
    {
        if (_managerService is null || !_loadedWorkspaceId.HasValue) return;
        _managerLoadCancellation?.Cancel(); _managerLoadCancellation?.Dispose();
        using var cancellation = new CancellationTokenSource(); _managerLoadCancellation = cancellation;
        var workspace = _loadedWorkspaceId.Value; var owner = _managerWorkspaceOwner; var version = ++_managerLoadVersion; var include = IncludeManagerSimulatedData;
        try
        {
            // SQLite async calls can execute synchronously; explicitly keep this read projection off the dispatcher.
            var snapshot = await Task.Run(() => _managerService.LoadAsync(workspace, include, cancellation.Token), cancellation.Token);
            if (!IsManagerContextCurrent(workspace, owner) || cancellation.IsCancellationRequested || version != _managerLoadVersion
                || snapshot.WorkspaceId != workspace || owner.HasValue && snapshot.ResearcherId != owner) return;
            var selected = ActiveQuestionnaire?.Id ?? SelectedManagerCard?.Item.Id;
            ManagerSnapshot = snapshot; ManagerCards.Clear();
            foreach (var item in snapshot.Questionnaires) ManagerCards.Add(new(item, this));
            SelectedManagerCard = ManagerCards.FirstOrDefault(c => c.Item.Id == selected) ?? ManagerCards.FirstOrDefault();
            RebuildManagerFindings(); NotifyManagerPresentation();
        }
        finally { if (ReferenceEquals(_managerLoadCancellation, cancellation)) _managerLoadCancellation = null; }
    }
    private void RebuildManagerFindings()
    {
        var findings = SelectedManagerCard?.Item.Findings ?? ManagerCards.SelectMany(c => c.Item.Findings).ToArray();
        ManagerFindingGroups.Clear();
        foreach (var title in new[] { "Respondent demographics", "Question-by-question analysis", "Tables and charts", "Research objective findings", "Research question findings", "Qualitative findings", "Data quality and limitations", "Findings awaiting review", "Approved findings", "Report readiness" })
            ManagerFindingGroups.Add(new(title, findings.Where(f => f.Categories.Contains(title)).ToArray()));
    }

    [RelayCommand] private async Task ShowCreateQuestionnaireAsync()
    {
        SelectManagerArea("0"); IsCreationChooserOpen = true;
        if (_researchAlignment is not null)
        {
            await RefreshManualInstrumentPlansAsync();
            if (QuestionnaireGenerationPlans.Count == 1 && SelectedManualInstrumentPlan is null) SelectedManualInstrumentPlan = QuestionnaireGenerationPlans[0];
            ManagerContextMessage = QuestionnaireGenerationPlans.Count > 0 ? $"{QuestionnaireGenerationPlans.Count} approved instrument plan(s) are available. Their saved population, purpose and stage can be reused."
                : "No approved instrument plan is available. You can still create manually or import an existing questionnaire.";
        }
    }
    [RelayCommand] private async Task ChooseQuestionnaireCreationAsync(string? mode)
    {
        if (mode is not ("Manual" or "AI" or "Import" or "GoogleForms" or "Document" or "Plan" or "Duplicate")) return;
        ManagerArea = 0; IsCreationChooserOpen = false; QuestionnaireCreationMode = mode;
        if (mode is "Manual" or "Plan") { OpenAddData(); ActiveAddDataFlow = "Manual"; }
        else if (mode == "Import") OpenAddData();
        else if (mode == "GoogleForms") { OpenAddData(); await SelectAddDataFlowAsync("GoogleForms"); }
        else if (mode == "AI")
        {
            var plan = SelectedManualInstrumentPlan ?? (QuestionnaireGenerationPlans.Count == 1 ? QuestionnaireGenerationPlans[0] : null);
            if (plan is not null)
            {
                if (string.IsNullOrWhiteSpace(GenerationTitle)) GenerationTitle = plan.Title;
                if (string.IsNullOrWhiteSpace(GenerationPopulation)) GenerationPopulation = plan.Population;
                if (string.IsNullOrWhiteSpace(GenerationPurpose)) GenerationPurpose = plan.Purpose;
                if (string.IsNullOrWhiteSpace(GenerationStage) || GenerationStage == "Undocumented") GenerationStage = plan.Stage;
            }
            if (_researchAlignment is null || _questionnaireRouting is null)
                GenerationContextPreview = "AI generation needs a configured provider and saved research context. Available approved-plan fields have been reused; manual creation and supported imports remain available.";
            await RefreshQuestionnaireGenerationAsync();
        }
        else if (mode == "Duplicate") ManagerDuplicateTitle = ActiveQuestionnaire is null ? "" : ActiveQuestionnaire.Title + " (copy)";
    }
    [RelayCommand] private async Task DuplicateManagedQuestionnaireAsync()
    {
        if (ActiveQuestionnaire is null || !_loadedWorkspaceId.HasValue || !IsManagerContextCurrent(_loadedWorkspaceId.Value, _managerWorkspaceOwner)) return;
        var previous = NewQuestionnaireTitle; NewQuestionnaireTitle = ManagerDuplicateTitle;
        try { await DuplicateQuestionnaireAsync(); } finally { NewQuestionnaireTitle = previous; }
        QuestionnaireCreationMode = "Choose"; ManagerArea = 0; QuestionnaireSubModeIndex = 1;
    }
    private bool OwnsManagerCard(QuestionnaireManagerCard? card) => card is not null && _loadedWorkspaceId == card.Item.Summary.WorkspaceId
        && IsManagerContextCurrent(card.Item.Summary.WorkspaceId, _managerWorkspaceOwner) && Questionnaires.Any(q => q.Id == card.Item.Id);
    private void SetQuestionnaireSelectionWithoutLoad(QuestionnaireSummaryDto summary)
    {
        _suppressQuestionnaireSelectionLoad = true;
        try { SelectedQuestionnaireSummary = summary; }
        finally { _suppressQuestionnaireSelectionLoad = false; }
    }
    private async Task RunManagerCardAsync(QuestionnaireManagerCard? card, Func<Task> action)
    {
        if (!OwnsManagerCard(card) || IsBusy) return;
        _suppressQuestionnaireSelectionLoad = true;
        try { SelectedManagerCard = card; SelectedQuestionnaireSummary = Questionnaires.First(q => q.Id == card!.Item.Id); }
        finally { _suppressQuestionnaireSelectionLoad = false; }
        await RunBusyAsync(action, "Opening questionnaire workflow…", "Could not open this questionnaire action. Refresh the manager and try again.", _logger);
    }
    [RelayCommand] private async Task OpenManagerPrimaryAsync(QuestionnaireManagerCard? card)
    {
        await RunManagerCardAsync(card, async () =>
        {
            if (card!.Item.Responses.Recorded > 0) { await EnterResponsesFromDashboardAsync(card.Item.Summary); ManagerArea = 1; }
            else { await OpenQuestionnaireFromDashboardAsync(card.Item.Summary); IsGooglePublicationPanelExpanded = card.Item.IsApproved; }
        });
    }
    [RelayCommand] private async Task OpenManagerAnalysisAsync(QuestionnaireManagerCard? card)
    {
        await RunManagerCardAsync(card, async () => { await LoadQuestionnaireDetailAsync(card!.Item.Id); ManagerArea = 2; });
    }
    [RelayCommand] private async Task OpenManagerResponsesAsync(QuestionnaireManagerCard? card)
    { await RunManagerCardAsync(card, async () => { await EnterResponsesFromDashboardAsync(card!.Item.Summary); ManagerArea = 1; }); }
    [RelayCommand] private async Task OpenManagerFindingsAsync(QuestionnaireManagerCard? card)
    {
        await RunManagerCardAsync(card, async () => { await LoadQuestionnaireDetailAsync(card!.Item.Id); ManagerArea = 3; await ReloadWholeAnalysisCoreAsync(); });
    }
    [RelayCommand] private async Task OpenManagerRelationshipsAsync(QuestionnaireManagerCard? card)
    {
        await RunManagerCardAsync(card, async () => { await LoadQuestionnaireDetailAsync(card!.Item.Id);
            ManagerArea = 0; QuestionnaireSubModeIndex = 0; IsManagerRelationshipsExpanded = true; });
    }
    [RelayCommand] private async Task SyncManagerQuestionnaireAsync(QuestionnaireManagerCard? card)
    { await RunManagerCardAsync(card, async () => { await SyncQuestionnaireFromDashboardAsync(card!.Item.Summary); await RefreshManagerCoreAsync(); }); }
    [RelayCommand] private async Task EditManagedQuestionnaireAsync(QuestionnaireManagerCard? card)
    { await RunManagerCardAsync(card, () => OpenQuestionnaireFromDashboardAsync(card!.Item.Summary)); }
    [RelayCommand] private async Task DuplicateManagerCardAsync(QuestionnaireManagerCard? card)
    { await RunManagerCardAsync(card, async () => { await LoadQuestionnaireDetailAsync(card!.Item.Id); await ChooseQuestionnaireCreationAsync("Duplicate"); }); }
    [RelayCommand] private async Task OpenManagedExportAsync(QuestionnaireManagerCard? card)
    { await RunManagerCardAsync(card, async () => { await OpenQuestionnaireFromDashboardAsync(card!.Item.Summary); IsInstrumentDesignPanelExpanded = true; await LoadInstrumentDesignAsync(); }); }
    [RelayCommand] private async Task OpenManagedAdvancedAsync(QuestionnaireManagerCard? card)
    { await RunManagerCardAsync(card, async () => { await LoadQuestionnaireDetailAsync(card!.Item.Id); ManagerArea = 4; }); }
    [RelayCommand] private async Task ImportManagedDocumentAsync()
    {
        var previous = ActiveQuestionnaire?.Id;
        await ImportQuestionnaireDocumentAsync();
        if (ActiveQuestionnaire?.Id != previous) { QuestionnaireCreationMode = "Choose"; ManagerArea = 0; QuestionnaireSubModeIndex = 1; }
    }
    [RelayCommand] private void OpenManagerAdvancedAnalysis() => NavigateManagerAnalysis(null, null, true);
    [RelayCommand] private void ReviewManagerCalculatedResult(StatisticalAnalysisResultDto? result)
    { if (result is not null) NavigateManagerAnalysis(null, result); }
    [RelayCommand] private void ReviewManagerFinding(QuestionnaireManagerFinding? finding)
    {
        if (finding is null || SelectedManagerCard?.Item.Id != finding.QuestionnaireId) return;
        NavigateManagerAnalysis(finding.Id, null);
    }
    private void NavigateManagerAnalysis(Guid? savedRun, StatisticalAnalysisResultDto? result, bool advanced = false)
    {
        if (ActiveQuestionnaire is not { } q || !_loadedWorkspaceId.HasValue || !IsManagerContextCurrent(q.WorkspaceId, _managerWorkspaceOwner)) return;
        if (result is not null && (result.WorkspaceId != q.WorkspaceId || result.QuestionnaireId != q.Id || result.DatasetRevision != q.DatasetRevision))
        { ErrorMessage = "The result belongs to an older source revision. Refresh and analyse the current questionnaire before review."; return; }
        if (_analysisNavContext is not null)
            _analysisNavContext.PrepareManagerRequest(new(q.WorkspaceId, _managerWorkspaceOwner ?? _workspaceContext.Current?.OwnerResearcherId ?? Guid.Empty,
                q.Id, SelectedManagerAnalysisScope?.Value ?? QuestionnaireAnalysisScope.EntireQuestionnaire, IncludeManagerSimulatedData, savedRun, result, advanced));
        _navigationService.NavigateTo(AppRoutes.ResearchAnalysis);
    }

    [RelayCommand(CanExecute = nameof(CanRunManagerAnalysis))]
    private async Task AnalyseManagedQuestionnaireAsync()
    {
        if (!CanRunManagerAnalysis || _managerAnalysis is null || ActiveQuestionnaire is not { } q || !_loadedWorkspaceId.HasValue) return;
        var workspace = _loadedWorkspaceId.Value; var owner = _managerWorkspaceOwner; var revision = q.DatasetRevision;
        using var cancellation = new CancellationTokenSource(); _managerAnalysisCancellation = cancellation;
        var request = new QuestionnaireBatchAnalysisRequest(workspace, [q.Id], SelectedManagerAnalysisScope?.Value ?? QuestionnaireAnalysisScope.EntireQuestionnaire,
            ManagerNeedsSelectedItems ? ManagerQuestionSelections.Where(i => i.IsSelected).Select(i => i.Question.Id).ToArray() : [], ManagerNeedsObjective ? ManagerAnalysisObjective?.Id : null,
            ManagerNeedsResearchQuestion ? ManagerAnalysisResearchQuestion?.Id : null, ManagerNeedsSection && ManagerAnalysisSection is not null ? [ManagerAnalysisSection] : null, ManagerExcludeDuplicates,
            string.IsNullOrWhiteSpace(ManagerAnalysisPopulation) ? null : ManagerAnalysisPopulation.Trim(), IncludeManagerSimulatedData);
        try
        {
            await RunBusyAsync(async () =>
            {
                var progress = new Progress<QuestionnaireAnalysisProgress>(p => { if (IsManagerContextCurrent(workspace, owner) && !cancellation.IsCancellationRequested) ManagerAnalysisStatus = p.Message; });
                var result = await Task.Run(() => _managerAnalysis.AnalyseQuestionnairesAsync(request, progress, cancellation.Token), cancellation.Token);
                if (!IsManagerContextCurrent(workspace, owner) || cancellation.IsCancellationRequested || ActiveQuestionnaire?.Id != q.Id || ActiveQuestionnaire.DatasetRevision != revision) return;
                ManagerAnalysisResults.Clear();
                foreach (var item in result.Questionnaires.SelectMany(i => i.Results)) ManagerAnalysisResults.Add(item);
                ManagerAnalysisStatus = result.ParticipantCountNote + " " + string.Join(" ", result.Warnings) + " Results are not automatically approved or inserted into a report. Review and save appropriate findings.";
            }, "Analysing questionnaire…", "Analysis could not complete. Review the current selections and retry; previously completed results are preserved.", _logger);
        }
        finally { if (cancellation.IsCancellationRequested && IsManagerContextCurrent(workspace, owner)) ManagerAnalysisStatus = "Analysis cancelled. Previously completed results are preserved in this workspace."; _managerAnalysisCancellation = null; }
    }
    private void PopulateManagerAnalysis(QuestionnaireDetailDto detail)
    {
        var instrumentChanged = _managerAnalysisInstrument != detail.Id;
        var same = !instrumentChanged && _managerAnalysisRevision == detail.DatasetRevision;
        if (same) return;
        _managerAnalysisInstrument = detail.Id; _managerAnalysisRevision = detail.DatasetRevision;
        ManagerQuestionSelections.Clear(); ManagerSections.Clear(); ManagerAnalysisResults.Clear();
        foreach (var q in detail.Questions)
        {
            var row = new AnalysisQuestionSelection { Question = q };
            row.PropertyChanged += (_, _) => NotifyManagerPresentation(); ManagerQuestionSelections.Add(row);
        }
        foreach (var section in detail.Questions.Select(q => q.SectionTitle).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct()) ManagerSections.Add(section!);
        if (instrumentChanged)
        {
            _resettingManager = true; IncludeManagerSimulatedData = false; _resettingManager = false;
            SelectedManagerAnalysisScope = ManagerAnalysisScopes[0]; ManagerAnalysisObjective = null; ManagerAnalysisResearchQuestion = null; ManagerAnalysisSection = null;
        }
        NotifyManagerPresentation();
    }
    private void ResetManagerContext()
    {
        ResetGoogleResourceDiscovery();
        // Resource links can identify private instruments just as their titles can.
        GoogleFormUrlInput = ""; GoogleSheetUrlInput = ""; GoogleSheetRangeInput = "A1:ZZ5000";
        ClearWholeWorkflow();
        _resettingManager = true;
        _managerAnalysisInstrument = null; _managerAnalysisRevision = 0;
        _importCts?.Cancel();
        ++_managerLoadVersion; ++_detailLoadVersion; _managerLoadCancellation?.Cancel(); _managerAnalysisCancellation?.Cancel();
        ManagerSnapshot = null; ManagerCards.Clear(); SelectedManagerCard = null; ManagerFindingGroups.Clear(); ManagerAnalysisResults.Clear();
        ManagerQuestionSelections.Clear(); ManagerSections.Clear(); IncludeManagerSimulatedData = false;
        SelectedQuestionnaireSummary = null; ActiveQuestionnaire = null; Questions.Clear(); Respondents.Clear(); Revisions.Clear(); MappingReviewRows.Clear();
        IndividualAnswers.Clear(); EditingRespondentId = null; RespondentCodeInput = ""; SpreadsheetPasteText = "";
        EditTitle = ""; EditDescription = ""; MappingNotes = ""; NewQuestionText = ""; BulkQuestionsText = "";
        NewQuestionnaireTitle = ""; NewQuestionnaireDescription = ""; ManagerDuplicateTitle = "";
        StudyPopulation = ""; StudyPurpose = ""; StudyIsSimulated = false; SelectedMappingQuestion = null; SelectedReviewRow = null;
        ValidationWarnings.Clear(); DatasetSummaryLine = "No dataset selected."; SyncStatusSummary = ""; CanRefreshConnectedResponses = false;
        ManagerAnalysisPopulation = ""; ManagerAnalysisObjective = null; ManagerAnalysisResearchQuestion = null; ManagerAnalysisSection = null;
        PendingImport = null; ImportColumns.Clear(); ImportWarnings.Clear(); CloseAddData();
        AvailableObjectives.Clear(); AvailableResearchQuestions.Clear(); AvailableTemplateSections.Clear();
        IsCreationChooserOpen = false; QuestionnaireCreationMode = "Choose"; ManagerArea = 0;
        _resettingManager = false;
        RefreshDashboardKpis(); NotifyManagerPresentation();
    }
}
