using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>
/// Selectable preview row for an individual Google Forms question during guided import.
/// Preserves the researcher's explicit per-question selection and PII/unsupported indicators.
/// </summary>
public sealed partial class SelectableGoogleFormQuestionItem : ObservableObject
{
    private readonly Action _onSelectionChanged;

    public SelectableGoogleFormQuestionItem(GoogleFormQuestionPreviewDto dto, bool initiallySelected, Action onSelectionChanged)
    {
        Dto = dto;
        _onSelectionChanged = onSelectionChanged;
        IsSelected = initiallySelected;
    }

    public GoogleFormQuestionPreviewDto Dto { get; }
    public string ExternalQuestionId => Dto.ExternalQuestionId;
    public string QuestionText => Dto.QuestionText;
    public string SectionTitle => Dto.SectionTitle ?? "Section 1";
    public QuestionnaireQuestionType MappedQuestionType => Dto.MappedQuestionType;
    public bool IsRequired => Dto.IsRequired;
    public bool IsPotentialPiiField => Dto.IsPotentialPiiField;
    public bool IsUnsupportedType => Dto.IsUnsupportedType;
    public string? UnsupportedTypeNote => Dto.UnsupportedTypeNote;
    public string OptionSummary => Dto.OptionLabels.Count > 0
        ? string.Join(" · ", Dto.OptionLabels.Take(5)) + (Dto.OptionLabels.Count > 5 ? $" (+{Dto.OptionLabels.Count - 5} more)" : string.Empty)
        : (Dto.ScaleMin.HasValue && Dto.ScaleMax.HasValue ? $"Scale {Dto.ScaleMin}–{Dto.ScaleMax}" : "Free-text / value");

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    partial void OnIsSelectedChanged(bool value) => _onSelectionChanged();
}

/// <summary>
/// Simplified Questionnaires &amp; Data dashboard, unified Add Data panel, 4-step guided Google Forms
/// import wizard, simplified Google Sheets import, and contextual dataset actions.
/// </summary>
public sealed partial class QuestionnairesDataViewModel
{
    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(IsBusy) or nameof(ActiveQuestionnaire) or nameof(IsEditable))
        {
            if (e.PropertyName == nameof(ActiveQuestionnaire) && CompleteQuestionnaireAnalysis is { } saved && ActiveQuestionnaire?.Id != saved.QuestionnaireId) ClearWholeWorkflow();
            else if (e.PropertyName == nameof(ActiveQuestionnaire) && CompleteQuestionnaireAnalysis is { } prior
                && ActiveQuestionnaire is { } current && current.DatasetRevision != prior.CurrentDatasetRevision) MarkWholeWorkflowOutdated(current.DatasetRevision);
            NotifyWholeWorkflowCommands();
        }
        if (e.PropertyName == nameof(IsBusy) && !IsBusy && _sharedResearchRefreshPending)
        { _sharedResearchRefreshPending = false; _sharedResearchSubscription?.RequestRefresh(); }
        if (e.PropertyName is nameof(IsBusy) or nameof(IsWorkspaceArchived)
            or nameof(PendingGoogleFormPreview) or nameof(SelectedGoogleQuestionCount))
            OnPropertyChanged(nameof(CanConfirmGoogleFormImport));
        if (e.PropertyName == nameof(CanConfirmGoogleFormImport))
            CommitGoogleFormImportCommand.NotifyCanExecuteChanged();
        HandleGoogleCollectionPropertyChange(e.PropertyName);
        if (e.PropertyName is nameof(IsBusy) or nameof(ActiveQuestionnaire) or nameof(QuestionnaireSubModeIndex)) NotifyManagerPresentation();
    }

    public ObservableCollection<SelectableGoogleFormQuestionItem> SelectableGoogleFormQuestions { get; } = [];

    // Workspace Dashboard KPI Summaries
    [ObservableProperty] public partial int TotalQuestionnairesCount { get; set; }
    [ObservableProperty] public partial int TotalCollectedResponsesCount { get; set; }
    [ObservableProperty] public partial int AvailableDatasetsCount { get; set; }
    [ObservableProperty] public partial int MappedVariablesCount { get; set; }

    // Simplified 3-tab primary navigation: 0=Questionnaires, 1=Datasets, 2=ResearchMapping
    // (Sub-mode inside Questionnaires tab: 0=Dashboard List, 1=Question Builder, 2=Enter Responses)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsQuestionnairesNav), nameof(IsDatasetsNav), nameof(IsMappingNav))]
    public partial int PrimarySectionIndex { get; set; } = 0;

    public bool IsQuestionnairesNav => PrimarySectionIndex == 0 || PrimarySectionIndex == 1 && QuestionnaireSubModeIndex == 2;
    public bool IsDatasetsNav => PrimarySectionIndex == 1 && QuestionnaireSubModeIndex != 2;
    public bool IsMappingNav => PrimarySectionIndex == 2;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDashboardListSubMode), nameof(IsBuilderSubMode), nameof(IsEntrySubMode), nameof(IsQuestionnairesNav), nameof(IsDatasetsNav))]
    public partial int QuestionnaireSubModeIndex { get; set; } = 0;

    public bool IsDashboardListSubMode => QuestionnaireSubModeIndex == 0;
    public bool IsBuilderSubMode => QuestionnaireSubModeIndex == 1;
    public bool IsEntrySubMode => QuestionnaireSubModeIndex == 2;

    // Unified Add Data Panel
    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(IsAddDataChooserVisible),
        nameof(IsAddDataManualVisible),
        nameof(IsAddDataGoogleFormsVisible),
        nameof(IsAddDataGoogleSheetsVisible),
        nameof(IsAddDataGoogleFormsCompleteVisible),
        nameof(IsAddDataTabularPreviewVisible))]
    public partial bool IsAddDataPanelOpen { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(IsAddDataChooserVisible),
        nameof(IsAddDataManualVisible),
        nameof(IsAddDataGoogleFormsVisible),
        nameof(IsAddDataGoogleSheetsVisible),
        nameof(IsAddDataGoogleFormsCompleteVisible),
        nameof(IsAddDataTabularPreviewVisible))]
    public partial string ActiveAddDataFlow { get; set; } = "Choose";

    public bool IsAddDataChooserVisible => IsAddDataPanelOpen && ActiveAddDataFlow == "Choose";
    public bool IsAddDataManualVisible => IsAddDataPanelOpen && ActiveAddDataFlow == "Manual";
    public bool IsAddDataGoogleFormsVisible => IsAddDataPanelOpen && ActiveAddDataFlow == "GoogleForms";
    public bool IsAddDataGoogleSheetsVisible => IsAddDataPanelOpen && ActiveAddDataFlow == "GoogleSheets";
    public bool IsAddDataGoogleFormsCompleteVisible => IsAddDataPanelOpen && ActiveAddDataFlow == "GoogleFormsComplete";
    public bool IsAddDataTabularPreviewVisible => IsAddDataPanelOpen && ActiveAddDataFlow == "TabularPreview";

    // Guided Google Forms Import Wizard state
    [ObservableProperty] public partial bool GoogleImportIncludeResponses { get; set; } = true;
    [ObservableProperty] public partial int SelectedGoogleQuestionCount { get; set; }
    [ObservableProperty] public partial string? GoogleFormImportValidationMessage { get; set; }
    [ObservableProperty] public partial string? LastImportedQuestionnaireTitle { get; set; }
    [ObservableProperty] public partial int LastImportedQuestionCount { get; set; }
    [ObservableProperty] public partial int LastImportedResponseCount { get; set; }
    [ObservableProperty] public partial string? LastImportedDatasetStatus { get; set; }
    [ObservableProperty] public partial string? GoogleSheetSourceContextNote { get; set; }

    public bool CanConfirmGoogleFormImport =>
        PendingGoogleFormPreview is not null &&
        SelectedGoogleQuestionCount > 0 &&
        IsNotBusy &&
        !IsWorkspaceArchived;

    public bool HasLinkedSheetFallback =>
        !string.IsNullOrWhiteSpace(PendingGoogleFormPreview?.LinkedSheetId);

    public bool HasGoogleFormStructureWarning =>
        !string.IsNullOrWhiteSpace(PendingGoogleFormPreview?.StructureRetrievalWarning);

    public string CompactGoogleConnectionText => IsGoogleConnected
        ? $"Google Connected"
        : GoogleStatusBadgeText;

    partial void OnGoogleExcludePiiChanged(bool value)
    {
        if (SelectableGoogleFormQuestions.Count == 0) return;
        foreach (var item in SelectableGoogleFormQuestions)
        {
            if (item.IsPotentialPiiField)
            {
                item.IsSelected = !value;
            }
        }
        RecomputeGoogleSelectionSummary();
    }

    [RelayCommand]
    private void SelectPrimarySection(string? indexStr)
    {
        if (!int.TryParse(indexStr, out var i)) return;
        PrimarySectionIndex = i;
        if (i == 0) QuestionnaireSubModeIndex = 0;
    }

    [RelayCommand]
    private void SelectQuestionnaireSubMode(string? indexStr)
    {
        if (!int.TryParse(indexStr, out var i)) return;
        if (i == 2 && ActiveQuestionnaire is { } q && (q.Respondents.Count > 0
            || q.SourceType is DatasetSourceType.GoogleForms or DatasetSourceType.GoogleSheets
            || Questionnaires.Any(s => s.Id == q.Id && s.HasGoogleCollection)))
        { QuestionnaireSubModeIndex = 0; PrimarySectionIndex = 1; ActiveTabIndex = 2; }
        else QuestionnaireSubModeIndex = i;
    }

    [RelayCommand]
    private void OpenAddData()
    {
        ErrorMessage = null;
        GoogleSheetSourceContextNote = null;
        ActiveAddDataFlow = "Choose";
        IsAddDataPanelOpen = true;
    }

    [RelayCommand]
    private void CloseAddData()
    {
        QuestionnaireCreationMode = "Choose";
        IsAddDataPanelOpen = false;
        ActiveAddDataFlow = "Choose";
        PendingGoogleFormPreview = null;
        PendingGoogleSheetPreview = null;
        SelectableGoogleFormQuestions.Clear();
        GoogleFormPreviewQuestions.Clear();
        GooglePreviewWarnings.Clear();
        RecomputeGoogleSelectionSummary();
    }

    [RelayCommand]
    private async Task SelectAddDataFlowAsync(string? flow)
    {
        if (string.IsNullOrWhiteSpace(flow)) return;
        ErrorMessage = null;

        switch (flow)
        {
            case "Manual":
                ActiveAddDataFlow = "Manual";
                break;
            case "PdfDocx":
                IsAddDataPanelOpen = false;
                await ImportQuestionnaireDocumentAsync();
                PrimarySectionIndex = 0;
                QuestionnaireSubModeIndex = 1;
                break;
            case "GoogleForms":
                ActiveAddDataFlow = "GoogleForms";
                await RefreshGoogleStatusAsync();
                break;
            case "GoogleSheets":
                ActiveAddDataFlow = "GoogleSheets";
                await RefreshGoogleStatusAsync();
                break;
            case "Excel":
                await ImportExcelAsync();
                if (PendingImport is not null)
                {
                    ActiveAddDataFlow = "TabularPreview";
                    IsAddDataPanelOpen = true;
                }
                break;
            case "Csv":
                await ImportCsvAsync();
                if (PendingImport is not null)
                {
                    ActiveAddDataFlow = "TabularPreview";
                    IsAddDataPanelOpen = true;
                }
                break;
            default:
                ActiveAddDataFlow = "Choose";
                break;
        }
    }

    [RelayCommand]
    private void SelectAllGoogleQuestions()
    {
        foreach (var q in SelectableGoogleFormQuestions)
        {
            q.IsSelected = !(GoogleExcludePii && q.IsPotentialPiiField);
        }
        RecomputeGoogleSelectionSummary();
    }

    [RelayCommand]
    private void DeselectAllGoogleQuestions()
    {
        foreach (var q in SelectableGoogleFormQuestions)
        {
            q.IsSelected = false;
        }
        RecomputeGoogleSelectionSummary();
    }

    [RelayCommand]
    private async Task UseLinkedGoogleSheetFallbackAsync()
    {
        if (string.IsNullOrWhiteSpace(PendingGoogleFormPreview?.LinkedSheetId)) return;
        GoogleSheetUrlInput = PendingGoogleFormPreview.LinkedSheetId;
        GoogleSheetSourceContextNote =
            "Recovering via the Form's linked Google Sheet. Imported questions will be spreadsheet-derived from column headers and may not preserve all original Google Forms metadata.";
        PendingGoogleFormPreview = null;
        SelectableGoogleFormQuestions.Clear();
        ActiveAddDataFlow = "GoogleSheets";
        await PreviewGoogleSheetAsync();
    }

    [RelayCommand]
    private void ViewImportedQuestionnaire()
    {
        IsAddDataPanelOpen = false;
        PrimarySectionIndex = 0;
        QuestionnaireSubModeIndex = 1;
    }

    [RelayCommand]
    private void ViewImportedDataset()
    {
        IsAddDataPanelOpen = false;
        PrimarySectionIndex = 1;
    }

    [RelayCommand]
    private void AnalyseActiveDataset()
    {
        if (ActiveQuestionnaire is null)
        {
            _notifications.ShowWarning("No dataset selected", "Select a questionnaire with collected responses first.");
            return;
        }

        if (ActiveQuestionnaire.Respondents.Count == 0)
        {
            _notifications.ShowWarning("Dataset has no responses yet",
                "Import responses or enter responses manually before running analysis on this dataset.");
            return;
        }

        IsAddDataPanelOpen = false;
        if (_analysisNavContext is not null)
        {
            _analysisNavContext.PendingQuestionnaireId = ActiveQuestionnaire.Id;
        }
        _navigationService.NavigateTo(AppRoutes.ResearchAnalysis);
        _notifications.ShowSuccess("Opened Research Analysis",
            $"Loaded \"{ActiveQuestionnaire.Title}\" ({ActiveQuestionnaire.Respondents.Count} response(s)) in the dedicated Research Analysis workspace.");
    }

    [RelayCommand]
    private async Task OpenQuestionnaireFromDashboardAsync(QuestionnaireSummaryDto? summary)
    {
        if (summary is null) return;
        SetQuestionnaireSelectionWithoutLoad(summary);
        await LoadQuestionnaireDetailAsync(summary.Id);
        PrimarySectionIndex = 0;
        QuestionnaireSubModeIndex = 1;
    }

    [RelayCommand]
    private async Task EnterResponsesFromDashboardAsync(QuestionnaireSummaryDto? summary)
    {
        if (summary is null) return;
        SetQuestionnaireSelectionWithoutLoad(summary);
        await LoadQuestionnaireDetailAsync(summary.Id);
        PrimarySectionIndex = 0;
        if (summary.RespondentCount > 0 || summary.HasGoogleCollection
            || summary.SourceType is DatasetSourceType.GoogleForms or DatasetSourceType.GoogleSheets)
        { QuestionnaireSubModeIndex = 0; PrimarySectionIndex = 1; ActiveTabIndex = 2; }
        else QuestionnaireSubModeIndex = 2;
    }

    [RelayCommand]
    private async Task ViewDatasetFromDashboardAsync(QuestionnaireSummaryDto? summary)
    {
        if (summary is null) return;
        SetQuestionnaireSelectionWithoutLoad(summary);
        await LoadQuestionnaireDetailAsync(summary.Id);
        QuestionnaireSubModeIndex = 0;
        PrimarySectionIndex = 1;
    }

    [RelayCommand]
    private async Task MapQuestionnaireFromDashboardAsync(QuestionnaireSummaryDto? summary)
    {
        if (summary is null) return;
        SetQuestionnaireSelectionWithoutLoad(summary);
        await LoadQuestionnaireDetailAsync(summary.Id);
        PrimarySectionIndex = 2;
    }

    [RelayCommand]
    private async Task SyncQuestionnaireFromDashboardAsync(QuestionnaireSummaryDto? summary)
    {
        if (summary is null) return;
        SetQuestionnaireSelectionWithoutLoad(summary);
        await LoadQuestionnaireDetailAsync(summary.Id);
        await RefreshConnectedResponsesAsync();
    }

    private void PopulateSelectableGoogleQuestions(GoogleFormImportPreviewResult preview)
    {
        SelectableGoogleFormQuestions.Clear();
        foreach (var q in preview.Questions)
        {
            var initialSelect = q.IncludeByDefault && !(GoogleExcludePii && q.IsPotentialPiiField);
            SelectableGoogleFormQuestions.Add(new SelectableGoogleFormQuestionItem(q, initialSelect, RecomputeGoogleSelectionSummary));
        }
        RecomputeGoogleSelectionSummary();
    }

    private void RecomputeGoogleSelectionSummary()
    {
        SelectedGoogleQuestionCount = SelectableGoogleFormQuestions.Count(q => q.IsSelected);

        if (PendingGoogleFormPreview is null)
        {
            GoogleFormImportValidationMessage = null;
        }
        else if (PendingGoogleFormPreview.QuestionCount == 0)
        {
            GoogleFormImportValidationMessage = PendingGoogleFormPreview.StructureRetrievalWarning
                ?? "No questionnaire questions were retrieved from Google Forms. Cannot import an empty questionnaire.";
        }
        else if (SelectedGoogleQuestionCount == 0)
        {
            var allPii = GoogleExcludePii && PendingGoogleFormPreview.Questions.All(q => q.IsPotentialPiiField);
            GoogleFormImportValidationMessage = allPii
                ? "All detected questions are currently excluded by the personal-information filter. Uncheck PII exclusion or select eligible questions."
                : "Select at least one question to enable import.";
        }
        else
        {
            GoogleFormImportValidationMessage = null;
        }

        OnPropertyChanged(nameof(CanConfirmGoogleFormImport));
        OnPropertyChanged(nameof(HasLinkedSheetFallback));
        OnPropertyChanged(nameof(HasGoogleFormStructureWarning));
    }

    private void RefreshDashboardKpis()
    {
        TotalQuestionnairesCount = Questionnaires.Count;
        TotalCollectedResponsesCount = Questionnaires.Sum(q => q.RespondentCount);
        AvailableDatasetsCount = Questionnaires.Count(q => q.RespondentCount > 0);
        MappedVariablesCount = Questions.Count(q => q.MappingCount > 0);
    }
}
