using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Domain.Analysis;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed record AnalysisIntentOption(string Title, string Description, AnalysisMethodKind DefaultMethod, QuestionnaireAnalysisScope? Scope = null);
public sealed record ReportSectionOption(Guid Id, string DisplayLabel);

/// <summary>
/// Dedicated, deterministic Research Analysis workspace (Overview, Analysis, Results &amp; Findings).
/// Operates fully offline for dataset validation, descriptive &amp; inferential statistics, qualitative
/// open-ended coding, chart generation/export, and saved findings management; optional AI academic
/// interpretation never alters computed statistical values.
/// </summary>
public sealed partial class ResearchAnalysisViewModel : PageViewModel, IDisposable
{
    private readonly IStatisticalAnalysisService _analysisService;
    private readonly IStatisticalChartRenderer _chartRenderer;
    private readonly IResearchAnalysisReportService _reportService;
    private readonly IResearchIntelligenceService? _intelligenceService;
    private readonly IResearchAnalysisNavigationContext _navContext;
    private readonly IQuestionnaireWorkbenchService _questionnaireService;
    private readonly IResearchDocumentService _documentService;
    private readonly IWorkspaceContext _workspaceContext;
    private readonly INavigationService _navigationService;
    private readonly INotificationService _notifications;
    private readonly ILogger<ResearchAnalysisViewModel> _logger;

    private Guid? _loadedWorkspaceId;
    private bool _disposed;

    public ResearchAnalysisViewModel(
        IStatisticalAnalysisService analysisService,
        IStatisticalChartRenderer chartRenderer,
        IResearchAnalysisReportService reportService,
        IResearchAnalysisNavigationContext navContext,
        IQuestionnaireWorkbenchService questionnaireService,
        IResearchDocumentService documentService,
        IWorkspaceContext workspaceContext,
        INavigationService navigationService,
        INotificationService notifications,
        ILogger<ResearchAnalysisViewModel> logger,
        IResearchIntelligenceService? intelligenceService = null,
        SkiliteScholar.Application.ResearchStarter.IResearchStarterService? starterService = null,
        SkiliteScholar.Application.ResearchStarter.IResearchContextChanges? researchContextChanges = null)
        : base(AppRoutes.ResearchAnalysis)
    {
        _intelligenceService = intelligenceService;
        _starterService = starterService;
        _sharedResearchSubscription = new(researchContextChanges, workspaceContext, RefreshAnalysisResearchContextAsync,
            _ => ErrorMessage = "Research context changed. Refresh to retry shared objective and research question loading.");
        _analysisService = analysisService;
        _chartRenderer = chartRenderer;
        _reportService = reportService;
        _navContext = navContext;
        _questionnaireService = questionnaireService;
        _documentService = documentService;
        _workspaceContext = workspaceContext;
        _navigationService = navigationService;
        _notifications = notifications;
        _logger = logger;

        AnalysisMethods = Enum.GetValues<AnalysisMethodKind>();
        ChartTypes = Enum.GetValues<StatisticalChartType>();
        FindingStatuses = Enum.GetValues<AnalysisFindingStatus>();
        ColorPalettes = ["AcademicBlue", "ColorblindSafe", "GrayscalePrint", "DivergingLikert"];
        GuidedIntents =
        [
            new("Intelligent Automatic Analysis", "Summarise all eligible items independently, without individual mapping or a secondary variable.", AnalysisMethodKind.DescriptiveSummary, QuestionnaireAnalysisScope.EntireQuestionnaire),
            new("Analyse Respondent Characteristics", "Summarise demographic items with their own valid and missing counts.", AnalysisMethodKind.FrequencyDistribution, QuestionnaireAnalysisScope.Demographics),
            new("Analyse by Research Objective", "Summarise approved items linked to a selected objective.", AnalysisMethodKind.DescriptiveSummary, QuestionnaireAnalysisScope.Objective),
            new("Analyse by Research Question", "Summarise approved items linked to a selected research question.", AnalysisMethodKind.DescriptiveSummary, QuestionnaireAnalysisScope.ResearchQuestion),
            new("Analyse Questionnaire Sections", "Summarise items in a chosen questionnaire section.", AnalysisMethodKind.DescriptiveSummary, QuestionnaireAnalysisScope.Sections),
            new("Analyse Selected Questions", "Choose any eligible items; each is analysed independently.", AnalysisMethodKind.DescriptiveSummary, QuestionnaireAnalysisScope.SelectedQuestions),
            new("Compare respondent groups", "Welch's t-test, Mann-Whitney U, One-Way ANOVA or Kruskal-Wallis.", AnalysisMethodKind.IndependentTTest),
            new("Explore relationships", "Cross-tabulation/Chi-square, Pearson/Spearman correlation or Linear Regression.", AnalysisMethodKind.PearsonCorrelation),
            new("Evaluate scale reliability", "Cronbach's alpha internal consistency for multi-item Likert scales.", AnalysisMethodKind.CronbachAlpha),
            new("Analyse Written Responses", "Count written responses, then review actual answers and approve themes.", AnalysisMethodKind.QualitativeThematicSummary, QuestionnaireAnalysisScope.WrittenResponses),
            new("Evaluate research objectives", "Multi-questionnaire synthesis preserving population denominators.", AnalysisMethodKind.ObjectiveMultiQuestionnaireSynthesis)
        ];
    }

    public IReadOnlyList<AnalysisMethodKind> AnalysisMethods { get; }
    public IReadOnlyList<StatisticalChartType> ChartTypes { get; }
    public IReadOnlyList<AnalysisFindingStatus> FindingStatuses { get; }
    public IReadOnlyList<string> ColorPalettes { get; }
    public IReadOnlyList<AnalysisIntentOption> GuidedIntents { get; }

    public ObservableCollection<QuestionnaireSummaryDto> AvailableDatasets { get; } = [];
    public ObservableCollection<VariableValidationSummaryDto> DatasetVariables { get; } = [];
    public ObservableCollection<string> ValidationWarnings { get; } = [];
    public ObservableCollection<SavedAnalysisRunDto> SavedRuns { get; } = [];
    public ObservableCollection<MultiQuestionnaireObjectiveSynthesisDto> ObjectiveSyntheses { get; } = [];
    public ObservableCollection<QuestionnaireGroundedRqSuggestionDto> QuestionnaireRqSuggestions { get; } = [];
    public ObservableCollection<ComprehensiveObjectiveTraceabilityDto> ComprehensiveTraceability { get; } = [];
    public ObservableCollection<CitationVerificationDiagnosticDto> CitationDiagnostics { get; } = [];
    public ObservableCollection<QualitativeResponseItemDto> OpenEndedResponses { get; } = [];
    public ObservableCollection<QualitativeThemeCodeDto> QualitativeThemes { get; } = [];
    public ObservableCollection<ReportSectionOption> ReportSections { get; } = [];

    // Primary 3-tab navigation: 0=Overview, 1=Analysis, 2=Results & Findings
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOverviewTab), nameof(IsAnalysisTab), nameof(IsResultsTab))]
    public partial int ActiveTabIndex { get; set; } = 0;

    public bool IsOverviewTab => ActiveTabIndex == 0;
    public bool IsAnalysisTab => ActiveTabIndex == 1;
    public bool IsResultsTab => ActiveTabIndex == 2;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveWorkspace))]
    public partial bool IsWorkspaceMissing { get; set; }
    public bool HasActiveWorkspace => !IsWorkspaceMissing;

    [ObservableProperty] public partial string WorkspaceTitle { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedDataset))]
    public partial QuestionnaireSummaryDto? SelectedDataset { get; set; }
    public bool HasSelectedDataset => SelectedDataset is not null;

    [ObservableProperty] public partial DatasetValidationReportDto? ValidationReport { get; set; }

    // Analysis Configuration
    [ObservableProperty] public partial AnalysisMethodKind SelectedMethod { get; set; } = AnalysisMethodKind.DescriptiveSummary;
    [ObservableProperty] public partial VariableValidationSummaryDto? PrimaryVariable { get; set; }
    [ObservableProperty] public partial VariableValidationSummaryDto? SecondaryVariable { get; set; }
    [ObservableProperty] public partial bool ExcludePotentialDuplicates { get; set; }

    // Active Result & Visualization
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveResult), nameof(FormattedTablesText), nameof(PrimaryStatisticDisplay))]
    public partial StatisticalAnalysisResultDto? ActiveResult { get; set; }
    public bool HasActiveResult => ActiveResult is not null && ActiveResult.Succeeded;

    [ObservableProperty] public partial StatisticalChartType SelectedChartType { get; set; } = StatisticalChartType.VerticalBar;
    [ObservableProperty] public partial string ChartTitleInput { get; set; } = string.Empty;
    [ObservableProperty] public partial string ChartXAxisLabel { get; set; } = string.Empty;
    [ObservableProperty] public partial string ChartYAxisLabel { get; set; } = string.Empty;
    [ObservableProperty] public partial string SelectedPalette { get; set; } = "AcademicBlue";
    [ObservableProperty] public partial bool ChartDisplayPercentages { get; set; }
    [ObservableProperty] public partial bool ChartShowDataLabels { get; set; } = true;
    [ObservableProperty] public partial bool ChartShowLegend { get; set; } = true;
    [ObservableProperty] public partial bool ChartSortDescending { get; set; }
    [ObservableProperty] public partial string ChartAcademicCaption { get; set; } = string.Empty;
    [ObservableProperty] public partial BitmapImage? ChartPreviewImage { get; set; }
    [ObservableProperty] public partial string? CurrentSvgMarkup { get; set; }
    [ObservableProperty] public partial byte[]? CurrentPngBytes { get; set; }

    // Academic Interpretation & Report Integration
    [ObservableProperty] public partial string AcademicInterpretationText { get; set; } = string.Empty;
    [ObservableProperty] public partial string? InterpretationModelBadge { get; set; }
    [ObservableProperty] public partial AnalysisFindingStatus SelectedFindingStatus { get; set; } = AnalysisFindingStatus.Completed;
    [ObservableProperty] public partial ReportSectionOption? SelectedReportSection { get; set; }
    [ObservableProperty] public partial bool InsertIncludeTable { get; set; } = true;
    [ObservableProperty] public partial bool InsertIncludeChart { get; set; } = true;
    [ObservableProperty] public partial bool InsertIncludeInterpretation { get; set; } = true;

    // Qualitative Open-Ended Workflow
    [ObservableProperty] public partial string QualitativeSearchQuery { get; set; } = string.Empty;
    [ObservableProperty] public partial string NewThemeName { get; set; } = string.Empty;
    [ObservableProperty] public partial string NewThemeDescription { get; set; } = string.Empty;
    [ObservableProperty] public partial string NewThemeQuote { get; set; } = string.Empty;

    public string PrimaryStatisticDisplay => ActiveResult is null || !ActiveResult.Succeeded
        ? string.Empty
        : !string.IsNullOrWhiteSpace(ActiveResult.PrimaryStatisticLabel) && ActiveResult.PrimaryStatisticValue.HasValue
            ? $"{ActiveResult.PrimaryStatisticLabel}: {ActiveResult.PrimaryStatisticValue.Value:F3}" +
              (ActiveResult.PValue.HasValue ? $"  ·  p = {ActiveResult.PValue.Value:F4}" : string.Empty) +
              (!string.IsNullOrWhiteSpace(ActiveResult.EffectSizeLabel) && ActiveResult.EffectSizeValue.HasValue
                  ? $"  ·  {ActiveResult.EffectSizeLabel} = {ActiveResult.EffectSizeValue.Value:F3}" : string.Empty)
            : $"Valid n = {ActiveResult.ValidCount} (Missing = {ActiveResult.MissingCount})";

    public string FormattedTablesText
    {
        get
        {
            if (ActiveResult is null || !ActiveResult.Succeeded || ActiveResult.Tables.Count == 0) return string.Empty;
            var sb = new StringBuilder();
            foreach (var t in ActiveResult.Tables)
            {
                sb.AppendLine(t.Title);
                sb.AppendLine(string.Join("  |  ", t.Headers));
                sb.AppendLine(new string('-', Math.Min(90, string.Join("  |  ", t.Headers).Length + 8)));
                foreach (var row in t.Rows) sb.AppendLine(string.Join("  |  ", row));
                if (!string.IsNullOrWhiteSpace(t.Footnote)) sb.AppendLine($"Note: {t.Footnote}");
                sb.AppendLine();
            }
            return sb.ToString().TrimEnd();
        }
    }

    protected override async Task OnNavigatedToAsync()
    {
        _workspaceContext.Changed += OnWorkspaceContextChanged;
        await LoadForActiveWorkspaceAsync();
    }

    public override void OnNavigatedFrom()
    {
        _workspaceContext.Changed -= OnWorkspaceContextChanged;
    }

    partial void OnSelectedDatasetChanged(QuestionnaireSummaryDto? value)
    {
        if (!_suppressManagerDatasetLoad && value is not null && _loadedWorkspaceId.HasValue)
        {
            _ = ValidateAndRefreshForDatasetAsync(value.Id);
        }
    }

    [RelayCommand] private void SelectTab(string? idx) { if (int.TryParse(idx, out var i)) ActiveTabIndex = i; }
    [RelayCommand] private void OpenWorkspaces() => _navigationService.NavigateTo(AppRoutes.Workspaces);
    [RelayCommand] private void OpenQuestionnaires() => _navigationService.NavigateTo(AppRoutes.QuestionnairesData);

    [RelayCommand]
    private void ApplyGuidedIntent(AnalysisIntentOption? intent)
    {
        if (intent is null) return;
        SelectedMethod = intent.DefaultMethod;
        if (intent.Scope.HasValue) GuidedScope = intent.Scope.Value;
        IsAdvancedAnalysisExpanded = !intent.Scope.HasValue;
        ActiveTabIndex = 1;
        if (intent.DefaultMethod == AnalysisMethodKind.QualitativeThematicSummary && PrimaryVariable?.MeasurementLevel != Domain.Analysis.VariableMeasurementLevel.OpenEndedText)
        {
            PrimaryVariable = DatasetVariables.FirstOrDefault(v => v.MeasurementLevel == Domain.Analysis.VariableMeasurementLevel.OpenEndedText) ?? PrimaryVariable;
        }
    }

    [RelayCommand]
    private async Task RunAnalysisAsync()
    {
        if (!_loadedWorkspaceId.HasValue || SelectedDataset is null) return;
        ErrorMessage = null;

        await RunBusyAsync(async () =>
        {
            if (SelectedMethod == AnalysisMethodKind.ObjectiveMultiQuestionnaireSynthesis)
            {
                var syn = await _analysisService.SynthesizeObjectivesAcrossQuestionnairesAsync(_loadedWorkspaceId.Value);
                ObjectiveSyntheses.Clear();
                foreach (var s in syn) ObjectiveSyntheses.Add(s);
                ActiveTabIndex = 2;
                _notifications.ShowSuccess("Objective synthesis refreshed", $"Evaluated {syn.Count} research objective(s) across workspace questionnaires.");
                return;
            }

            if (SelectedMethod == AnalysisMethodKind.QualitativeThematicSummary && PrimaryVariable is not null)
            {
                await LoadOpenEndedResponsesAndThemesAsync();
                _notifications.ShowSuccess("Open-ended responses loaded", $"Loaded {OpenEndedResponses.Count} written response(s) for qualitative coding.");
                return;
            }

            var selectedIds = QuestionSelections.Where(v => v.IsSelected).Select(v => v.Question.Id).ToList();
            if (UsesSecondaryVariable) selectedIds = PrimaryVariable is not null ? [PrimaryVariable.QuestionId] : [];
            if (selectedIds.Count == 0)
            {
                ErrorMessage = "Select the items to analyse, or use Analyse Entire Questionnaire. Reliability requires explicitly selected related scale items.";
                return;
            }

            var res = await _analysisService.RunAnalysisAsync(new RunStatisticalAnalysisRequest(
                WorkspaceId: _loadedWorkspaceId.Value,
                QuestionnaireId: SelectedDataset.Id,
                Method: SelectedMethod,
                SelectedQuestionIds: selectedIds,
                GroupingQuestionId: UsesSecondaryVariable ? SecondaryVariable?.QuestionId : null,
                SecondaryQuestionId: UsesSecondaryVariable ? SecondaryVariable?.QuestionId : null,
                ExcludePotentialDuplicates: ExcludePotentialDuplicates));

            if (!res.Succeeded)
            {
                ErrorMessage = res.ErrorMessage;
                ActiveResult = null;
                return;
            }

            ActiveResult = res;
            SelectedChartType = res.RecommendedChartType;
            ChartTitleInput = res.VariableSummaryTitle;
            ChartAcademicCaption = $"Figure: {res.VariableSummaryTitle} ({res.MethodDisplayName}, n = {res.ValidCount}).";
            AcademicInterpretationText = string.Empty;
            InterpretationModelBadge = null;
            RenderCurrentChart();
            ActiveTabIndex = 1;
        }, "Running deterministic statistical analysis…", "Statistical analysis failed.", _logger);
    }

    [RelayCommand]
    private void RenderCurrentChart()
    {
        if (ActiveResult is null || !ActiveResult.Succeeded) return;
        // Table/text-only findings have no chart to render. Clear an older preview
        // rather than invent a chart or fail when reviewing a valid saved result.
        if (ActiveResult.ChartSeries.Count == 0 && ActiveResult.MatrixData is null)
        {
            ChartPreviewImage = null; CurrentPngBytes = null; CurrentSvgMarkup = null;
            return;
        }
        var rendered = _chartRenderer.RenderChart(ActiveResult, BuildCurrentChartOptions());
        CurrentSvgMarkup = rendered.SvgMarkup;
        CurrentPngBytes = rendered.PngBytes;
        ChartAcademicCaption = rendered.Caption;

        var bmp = new BitmapImage();
        using var ms = new MemoryStream(rendered.PngBytes);
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        ChartPreviewImage = bmp;
    }

    [RelayCommand]
    private async Task GenerateAiInterpretationAsync(string? mode)
    {
        if (!_loadedWorkspaceId.HasValue || ActiveResult is null || !ActiveResult.Succeeded) return;
        var label = string.IsNullOrWhiteSpace(mode) ? "Academic Interpretation" : mode;
        await RunBusyAsync(async () =>
        {
            var (ok, content, model, err) = await _reportService.GenerateAcademicInterpretationAsync(
                _loadedWorkspaceId.Value, ActiveResult, label);
            if (!ok)
            {
                ErrorMessage = err;
                return;
            }

            AcademicInterpretationText = content;
            InterpretationModelBadge = string.IsNullOrWhiteSpace(model) ? "AI Draft" : $"AI Draft · {model}";
            SelectedFindingStatus = AnalysisFindingStatus.DraftInterpretation;
            _notifications.ShowSuccess("Interpretation generated", "Review the draft carefully before approving or inserting into your report.");
        }, $"Generating {label}…", "Could not generate AI interpretation.", _logger);
    }

    [RelayCommand]
    private async Task SaveCurrentAnalysisRunAsync()
    {
        if (!_loadedWorkspaceId.HasValue || SelectedDataset is null || ActiveResult is null || !ActiveResult.Succeeded) return;
        await RunBusyAsync(async () =>
        {
            await _analysisService.SaveAnalysisRunAsync(new SaveAnalysisRunRequest(
                WorkspaceId: _loadedWorkspaceId.Value,
                QuestionnaireId: ActiveResult.QuestionnaireId,
                Title: $"{ActiveResult.MethodDisplayName}: {ActiveResult.VariableSummaryTitle}",
                Result: ActiveResult,
                ChartOptions: BuildCurrentChartOptions(),
                AcademicInterpretation: string.IsNullOrWhiteSpace(AcademicInterpretationText) ? null : AcademicInterpretationText.Trim(),
                Status: SelectedFindingStatus));

            await RefreshSavedRunsAsync();
            ActiveTabIndex = 2;
            _notifications.ShowSuccess("Analysis run saved", "Saved deterministic results, chart settings, and provenance to Results & Findings.");
        }, "Saving analysis run…", "Could not save analysis run.", _logger);
    }

    [RelayCommand]
    private void OpenSavedRun(SavedAnalysisRunDto? run)
    {
        if (run?.Result is null) return;
        ActiveResult = run.Result;
        SelectedChartType = run.ChartOptions?.ChartType ?? run.Result.RecommendedChartType;
        ChartTitleInput = run.ChartOptions?.Title ?? run.Result.VariableSummaryTitle;
        ChartAcademicCaption = run.ChartOptions?.AcademicCaption ?? string.Empty;
        AcademicInterpretationText = run.AcademicInterpretation ?? string.Empty;
        SelectedFindingStatus = run.Status;
        RenderCurrentChart();
        ActiveTabIndex = 1;
    }

    [RelayCommand]
    private async Task ApproveSavedRunAsync(SavedAnalysisRunDto? run)
    {
        if (!_loadedWorkspaceId.HasValue || run is null) return;
        await _analysisService.UpdateRunStatusAndInterpretationAsync(
            _loadedWorkspaceId.Value, run.Id, AnalysisFindingStatus.ApprovedFinding, run.AcademicInterpretation);
        await RefreshSavedRunsAsync();
        _notifications.ShowSuccess("Finding approved", $"Marked \"{run.Title}\" as Approved Finding.");
    }

    [RelayCommand]
    private async Task DeleteSavedRunAsync(SavedAnalysisRunDto? run)
    {
        if (!_loadedWorkspaceId.HasValue || run is null) return;
        await _analysisService.DeleteSavedRunAsync(_loadedWorkspaceId.Value, run.Id);
        await RefreshSavedRunsAsync();
    }

    [RelayCommand]
    private void CopyStatisticalTable()
    {
        if (string.IsNullOrWhiteSpace(FormattedTablesText)) return;
        Clipboard.SetText(FormattedTablesText);
        _notifications.ShowSuccess("Table copied", "Copied deterministic statistical table to clipboard.");
    }

    [RelayCommand]
    private void ExportChartPng()
    {
        if (CurrentPngBytes is null || CurrentPngBytes.Length == 0) return;
        var dlg = new SaveFileDialog { Filter = "PNG Image (*.png)|*.png", FileName = "analysis_chart.png" };
        if (dlg.ShowDialog() != true) return;
        File.WriteAllBytes(dlg.FileName, CurrentPngBytes);
        _notifications.ShowSuccess("Chart exported", $"Saved PNG chart to {Path.GetFileName(dlg.FileName)}.");
    }

    [RelayCommand]
    private void ExportChartSvg()
    {
        if (string.IsNullOrWhiteSpace(CurrentSvgMarkup)) return;
        var dlg = new SaveFileDialog { Filter = "SVG Vector Graphic (*.svg)|*.svg", FileName = "analysis_chart.svg" };
        if (dlg.ShowDialog() != true) return;
        File.WriteAllText(dlg.FileName, CurrentSvgMarkup, Encoding.UTF8);
        _notifications.ShowSuccess("Chart exported", $"Saved SVG vector chart to {Path.GetFileName(dlg.FileName)}.");
    }

    [RelayCommand]
    private void ExportResultsCsv()
    {
        if (ActiveResult is null || !ActiveResult.Succeeded) return;
        var dlg = new SaveFileDialog { Filter = "CSV File (*.csv)|*.csv", FileName = "statistical_results.csv" };
        if (dlg.ShowDialog() != true) return;
        File.WriteAllText(dlg.FileName, _chartRenderer.ExportResultsCsv(ActiveResult), Encoding.UTF8);
        _notifications.ShowSuccess("Results exported", $"Saved CSV results to {Path.GetFileName(dlg.FileName)}.");
    }

    [RelayCommand]
    private async Task InsertIntoReportAsync()
    {
        if (!_loadedWorkspaceId.HasValue || ActiveResult is null || !ActiveResult.Succeeded || SelectedReportSection is null) return;
        if (SelectedFindingStatus != AnalysisFindingStatus.ApprovedFinding)
        {
            ErrorMessage = "Review this finding and choose Approved Finding before inserting it into Research Writer.";
            return;
        }
        await RunBusyAsync(async () =>
        {
            var saved = await _analysisService.SaveAnalysisRunAsync(new(_loadedWorkspaceId.Value, ActiveResult.QuestionnaireId,
                ActiveResult.VariableSummaryTitle, ActiveResult, BuildCurrentChartOptions(), AcademicInterpretationText,
                AnalysisFindingStatus.ApprovedFinding));
            var (ok, msg) = await _reportService.InsertSavedAnalysisRunIntoReportAsync(_loadedWorkspaceId.Value,
                SelectedReportSection.Id, saved.Id, InsertIncludeChart, InsertIncludeTable, InsertIncludeInterpretation);

            if (ok) _notifications.ShowSuccess("Inserted into Report", msg);
            else ErrorMessage = msg;
        }, "Inserting results into Research Writer…", "Could not insert results into report.", _logger);
    }

    private (Guid QuestionnaireId, Guid QuestionId)? CurrentWrittenResponseSource =>
        ActiveResult is { Method: AnalysisMethodKind.QualitativeThematicSummary } && ActiveResult.QuestionIds.Count == 1
            ? (ActiveResult.QuestionnaireId, ActiveResult.QuestionIds[0])
            : SelectedDataset is not null && PrimaryVariable?.MeasurementLevel == VariableMeasurementLevel.OpenEndedText
                ? (SelectedDataset.Id, PrimaryVariable.QuestionId) : null;

    [RelayCommand]
    private async Task LoadOpenEndedResponsesAndThemesAsync()
    {
        if (!_loadedWorkspaceId.HasValue || CurrentWrittenResponseSource is not { } source) return;
        var workspace = _loadedWorkspaceId.Value;
        await RunBusyAsync(async () =>
        {
            var responses = await _analysisService.GetOpenEndedResponsesAsync(workspace, source.QuestionnaireId, source.QuestionId, QualitativeSearchQuery);
            var themes = await _analysisService.ListQualitativeThemesAsync(workspace, source.QuestionnaireId, source.QuestionId);
            if (_loadedWorkspaceId != workspace || CurrentWrittenResponseSource != source) return;
            OpenEndedResponses.Clear(); foreach (var response in responses) OpenEndedResponses.Add(response);
            QualitativeThemes.Clear(); foreach (var theme in themes) QualitativeThemes.Add(theme);
        }, "Loading original written responses...", "Could not load written responses for the selected questionnaire item.", _logger);
    }

    [RelayCommand]
    private async Task SaveQualitativeThemeAsync()
    {
        if (!_loadedWorkspaceId.HasValue || CurrentWrittenResponseSource is not { } source || string.IsNullOrWhiteSpace(NewThemeName)) return;
        var workspace = _loadedWorkspaceId.Value;
        var quote = NewThemeQuote.Trim();
        var supporting = string.IsNullOrWhiteSpace(quote) ? Array.Empty<Guid>() : OpenEndedResponses
            .Where(response => response.ResponseText.Contains(quote, StringComparison.Ordinal)).Select(response => response.RespondentId).ToArray();
        if (!string.IsNullOrWhiteSpace(quote) && supporting.Length == 0)
        {
            ErrorMessage = "Load the original responses and use a verbatim quotation from the selected questionnaire item.";
            return;
        }
        var saved = await RunBusyAsync(async () =>
        {
            await _analysisService.SaveQualitativeThemeAsync(new(workspace, source.QuestionnaireId, source.QuestionId,
                NewThemeName, NewThemeDescription, IsAiSuggested: false, IsApproved: true, supporting,
                string.IsNullOrWhiteSpace(quote) ? [] : [quote]));
        }, "Saving approved theme...", "Could not save the theme. Check its source item and supporting quotation.", _logger);
        if (!saved || _loadedWorkspaceId != workspace || CurrentWrittenResponseSource != source) return;
        NewThemeName = string.Empty; NewThemeDescription = string.Empty; NewThemeQuote = string.Empty;
        await LoadOpenEndedResponsesAndThemesAsync();
        _notifications.ShowSuccess("Theme saved", "Saved the approved theme with its originating questionnaire and supporting responses.");
    }

    [RelayCommand]
    private async Task RefreshResearchIntelligenceAsync()
    {
        if (!_loadedWorkspaceId.HasValue || _intelligenceService is null) return;
        await RunBusyAsync(async () =>
        {
            var rqs = await _intelligenceService.SuggestQuestionnaireGroundedResearchQuestionsAsync(_loadedWorkspaceId.Value);
            QuestionnaireRqSuggestions.Clear();
            foreach (var r in rqs) QuestionnaireRqSuggestions.Add(r);

            var trace = await _intelligenceService.BuildComprehensiveTraceabilityAsync(_loadedWorkspaceId.Value);
            ComprehensiveTraceability.Clear();
            foreach (var t in trace) ComprehensiveTraceability.Add(t);

            var cites = await _intelligenceService.VerifyManuscriptCitationsAsync(_loadedWorkspaceId.Value);
            CitationDiagnostics.Clear();
            foreach (var c in cites) CitationDiagnostics.Add(c);
        }, "Refreshing research traceability and citation verification…", "Could not refresh research intelligence.", _logger);
    }

    [RelayCommand]
    private async Task ApproveSuggestedResearchQuestionAsync(QuestionnaireGroundedRqSuggestionDto? suggestion)
    {
        if (!_loadedWorkspaceId.HasValue || _intelligenceService is null || suggestion is null) return;
        await RunBusyAsync(async () =>
        {
            var added = await _intelligenceService.ApproveResearchQuestionSuggestionsAsync(
                _loadedWorkspaceId.Value, [suggestion.ProposedResearchQuestion], replaceExisting: false);
            if (added > 0)
            {
                QuestionnaireRqSuggestions.Remove(suggestion);
                _notifications.ShowSuccess("Research question approved", "Added approved questionnaire-grounded research question to Research Starter.");
            }
            else
            {
                _notifications.Show("Already present", "This research question is already in your Research Starter.");
            }
        }, "Approving research question…", "Could not approve research question.", _logger);
    }

    private ChartCustomizationOptions BuildCurrentChartOptions() => new(
        ChartType: SelectedChartType,
        Title: ChartTitleInput,
        XAxisLabel: ChartXAxisLabel,
        YAxisLabel: ChartYAxisLabel,
        ShowLegend: ChartShowLegend,
        ShowDataLabels: ChartShowDataLabels,
        DisplayPercentages: ChartDisplayPercentages,
        SortByValueDescending: ChartSortDescending,
        ColorPalette: SelectedPalette,
        AcademicCaption: ChartAcademicCaption);

    private async Task LoadForActiveWorkspaceAsync()
    {
        var active = _workspaceContext.Current;
        var epoch = ++_analysisManagerEpoch;
        if (_loadedWorkspaceId != active?.Id || _analysisManagerOwner != active?.OwnerResearcherId) ClearAnalysisManagerContext();
        _analysisManagerOwner = active?.OwnerResearcherId;
        var managerRequest = _navContext.ConsumeManagerRequest();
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
            var datasets = await _questionnaireService.ListAsync(active.Id);
            if (!AnalysisManagerContextCurrent(active.Id, active.OwnerResearcherId, epoch)) return;
            AvailableDatasets.Clear();
            foreach (var d in datasets) AvailableDatasets.Add(d);

            var pendingId = _navContext.ConsumePendingQuestionnaireId();
            var target = pendingId.HasValue
                ? AvailableDatasets.FirstOrDefault(d => d.Id == pendingId.Value) ?? AvailableDatasets.FirstOrDefault()
                : AvailableDatasets.FirstOrDefault();

            _suppressManagerDatasetLoad = true;
            try { SelectedDataset = target; } finally { _suppressManagerDatasetLoad = false; }
            if (target is not null)
            {
                await ValidateAndRefreshForDatasetAsync(target.Id);
            }

            await RefreshSavedRunsAsync();
            await LoadReportSectionsAsync(active.Id);
            if (!AnalysisManagerContextCurrent(active.Id, active.OwnerResearcherId, epoch)) return;

            var syn = await _analysisService.SynthesizeObjectivesAcrossQuestionnairesAsync(active.Id);
            if (!AnalysisManagerContextCurrent(active.Id, active.OwnerResearcherId, epoch)) return;
            ObjectiveSyntheses.Clear();
            foreach (var s in syn) ObjectiveSyntheses.Add(s);

            if (_intelligenceService is not null)
            {
                var rqs = await _intelligenceService.SuggestQuestionnaireGroundedResearchQuestionsAsync(active.Id);
                if (!AnalysisManagerContextCurrent(active.Id, active.OwnerResearcherId, epoch)) return;
                QuestionnaireRqSuggestions.Clear();
                foreach (var r in rqs) QuestionnaireRqSuggestions.Add(r);

                var trace = await _intelligenceService.BuildComprehensiveTraceabilityAsync(active.Id);
                if (!AnalysisManagerContextCurrent(active.Id, active.OwnerResearcherId, epoch)) return;
                ComprehensiveTraceability.Clear();
                foreach (var t in trace) ComprehensiveTraceability.Add(t);

                var cites = await _intelligenceService.VerifyManuscriptCitationsAsync(active.Id);
                if (!AnalysisManagerContextCurrent(active.Id, active.OwnerResearcherId, epoch)) return;
                CitationDiagnostics.Clear();
                foreach (var c in cites) CitationDiagnostics.Add(c);
            }
            ApplyManagerNavigationRequest(managerRequest, active);
        }, "Loading Research Analysis workspace…", "Could not load Research Analysis workspace.", _logger);
    }

    private async Task ValidateAndRefreshForDatasetAsync(Guid questionnaireId)
    {
        if (!_loadedWorkspaceId.HasValue) return;
        try
        {
            var report = await _analysisService.ValidateDatasetAsync(_loadedWorkspaceId.Value, questionnaireId);
            if (SelectedDataset?.Id != questionnaireId || _loadedWorkspaceId != report.WorkspaceId) return;
            var detail = await _questionnaireService.GetByIdAsync(report.WorkspaceId, questionnaireId);
            if (SelectedDataset?.Id != questionnaireId || _loadedWorkspaceId != report.WorkspaceId) return;
            QuestionSelections.Clear(); QuestionnaireSections.Clear();
            foreach (var item in detail?.Questions ?? []) QuestionSelections.Add(new() { Question = item });
            foreach (var section in (detail?.Questions ?? []).Select(q => q.SectionTitle).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct()) QuestionnaireSections.Add(section!);
            QuestionnaireSelections.Clear();
            foreach (var dataset in AvailableDatasets) QuestionnaireSelections.Add(new() { Dataset = dataset, IsSelected = dataset.Id == questionnaireId });
            if (_starterService is not null)
            {
                var starter = await _starterService.GetForWorkspaceAsync(report.WorkspaceId);
                if (SelectedDataset?.Id != questionnaireId || _loadedWorkspaceId != report.WorkspaceId) return;
                AnalysisObjectives.Clear(); AnalysisResearchQuestions.Clear();
                foreach (var objective in starter?.Objectives ?? []) AnalysisObjectives.Add(new() { Id = objective.Id, Label = objective.Statement });
                foreach (var question in starter?.Questions ?? []) AnalysisResearchQuestions.Add(new() { Id = question.Id, Label = question.QuestionText });
            }
            ValidationReport = report;
            DatasetVariables.Clear();
            foreach (var v in report.Variables) DatasetVariables.Add(v);
            ValidationWarnings.Clear();
            foreach (var w in report.DatasetWarnings) ValidationWarnings.Add(w);
            PrimaryVariable = DatasetVariables.FirstOrDefault(v => !v.IsPotentialPiiOrIdentifier) ?? DatasetVariables.FirstOrDefault();
            SecondaryVariable = null;
            await RefreshSavedRunsAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Could not validate dataset: {ex.Message}";
            _logger.LogWarning(ex, "Dataset validation failed for questionnaire {QuestionnaireId}", questionnaireId);
        }
    }

    private async Task RefreshSavedRunsAsync()
    {
        if (!_loadedWorkspaceId.HasValue) return;
        var workspace = _loadedWorkspaceId.Value; var owner = _analysisManagerOwner; var selected = SelectedDataset?.Id;
        var runs = await _analysisService.ListSavedRunsAsync(workspace, selected);
        if (!AnalysisManagerContextCurrent(workspace, owner) || SelectedDataset?.Id != selected) return;
        SavedRuns.Clear();
        foreach (var r in runs) SavedRuns.Add(r);
    }

    private async Task LoadReportSectionsAsync(Guid workspaceId)
    {
        try
        {
            var doc = await _documentService.GetOrInitializeForWorkspaceAsync(workspaceId);
            ReportSections.Clear();
            foreach (var s in doc.Sections)
                ReportSections.Add(new ReportSectionOption(s.Id, string.IsNullOrWhiteSpace(s.DisplayNumber) ? s.Title : $"{s.DisplayNumber} {s.Title}"));
            SelectedReportSection = ReportSections.FirstOrDefault();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Report sections not yet initialized for workspace {WorkspaceId}", workspaceId);
        }
    }

    private void OnWorkspaceContextChanged(object? sender, EventArgs e)
    {
        ClearAnalysisManagerContext();
        _questionnaireAnalysisCancellation?.Cancel();
        QuestionResults.Clear(); QuestionSelections.Clear(); QuestionnaireSelections.Clear();
        AnalysisObjectives.Clear(); AnalysisResearchQuestions.Clear();
        SelectedQuestionResult = null; ActiveResult = null; ChartPreviewImage = null;
        CurrentPngBytes = null; CurrentSvgMarkup = null;
        _ = LoadForActiveWorkspaceAsync();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _sharedResearchSubscription?.Dispose();
        _questionnaireAnalysisCancellation?.Cancel();
        _workspaceContext.Changed -= OnWorkspaceContextChanged;
    }
}
