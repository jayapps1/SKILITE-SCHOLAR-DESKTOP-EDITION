using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Analysis;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class QuestionnaireAnalysisSelection : ObservableObject
{
    public required QuestionnaireSummaryDto Dataset { get; init; }
    [ObservableProperty] public partial bool IsSelected { get; set; }
}
public sealed partial class AnalysisQuestionSelection : ObservableObject
{
    public required QuestionnaireQuestionDto Question { get; init; }
    public string RoleLabel => QuestionnairePresentationLabels.Role(Question.FieldRole);
    [ObservableProperty] public partial bool IsSelected { get; set; }
}
public sealed record AnalysisMethodOption(AnalysisMethodKind Method, string Label, string Guidance);
public sealed partial class QuestionnaireComparisonSelection : ObservableObject
{
    public required QuestionnaireItemSelection Identity { get; init; }
    public required string Label { get; init; }
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

public sealed partial class ResearchAnalysisViewModel
{
    private readonly SkiliteScholar.Application.ResearchStarter.IResearchStarterService? _starterService;
    private CancellationTokenSource? _questionnaireAnalysisCancellation;
    public ObservableCollection<QuestionnaireAnalysisSelection> QuestionnaireSelections { get; } = [];
    public ObservableCollection<AnalysisQuestionSelection> QuestionSelections { get; } = [];
    public ObservableCollection<StatisticalAnalysisResultDto> QuestionResults { get; } = [];
    public ObservableCollection<SelectableMappingTargetItem> AnalysisObjectives { get; } = [];
    public ObservableCollection<SelectableMappingTargetItem> AnalysisResearchQuestions { get; } = [];
    public ObservableCollection<string> QuestionnaireSections { get; } = [];
    public ObservableCollection<QuestionnaireComparisonSelection> ComparisonItems { get; } = [];
    [ObservableProperty] public partial bool ComparisonScalesReviewed { get; set; }
    [ObservableProperty] public partial bool ComparisonSamplingReviewed { get; set; }
    [ObservableProperty] public partial string ComparisonIntention { get; set; } = string.Empty;
    public IReadOnlyList<QuestionnaireAnalysisScope> GuidedScopes { get; } = Enum.GetValues<QuestionnaireAnalysisScope>();
    [ObservableProperty] public partial QuestionnaireAnalysisScope GuidedScope { get; set; }
    [ObservableProperty] public partial bool IsAdvancedAnalysisExpanded { get; set; }
    [ObservableProperty] public partial SelectableMappingTargetItem? AnalysisObjective { get; set; }
    [ObservableProperty] public partial SelectableMappingTargetItem? AnalysisResearchQuestion { get; set; }
    [ObservableProperty] public partial string? QuestionnaireSection { get; set; }
    [ObservableProperty] public partial string AnalysisPopulation { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IncludeSimulatedData { get; set; }
    [ObservableProperty] public partial string AnalysisProgressText { get; set; } = "Review classifications in Questionnaires & Data before confirming analysis. Basic summaries require no mappings.";
    [ObservableProperty] public partial StatisticalAnalysisResultDto? SelectedQuestionResult { get; set; }
    partial void OnSelectedQuestionResultChanged(StatisticalAnalysisResultDto? value)
    {
        if (value is null) return;
        ActiveResult = value;
        OpenEndedResponses.Clear(); QualitativeThemes.Clear();
        if (SelectedDataset?.Id == value.QuestionnaireId && value.QuestionIds.Count == 1)
            PrimaryVariable = DatasetVariables.FirstOrDefault(item => item.QuestionId == value.QuestionIds[0]);
        SelectedChartType = value.RecommendedChartType;
        ChartTitleInput = value.VariableSummaryTitle;
        ChartAcademicCaption = string.Empty;
        AcademicInterpretationText = string.Empty;
        SelectedFindingStatus = AnalysisFindingStatus.Completed;
        ChartPreviewImage = null;
        CurrentPngBytes = null;
        CurrentSvgMarkup = null;
        if (value.Succeeded && value.ChartSeries.Count > 0) RenderCurrentChart();
        ActiveTabIndex = 1;
    }

    public IReadOnlyList<AnalysisMethodOption> FriendlyAnalysisMethods { get; } =
    [
        new(AnalysisMethodKind.DescriptiveSummary, "Summarise Responses", "One or multiple selected items. Each retains its own denominator."),
        new(AnalysisMethodKind.FrequencyDistribution, "Count Response Categories", "One or multiple categorical items; percentages use valid responses."),
        new(AnalysisMethodKind.MultipleResponseSummary, "Summarise Multiple Selections", "Multiple-response items. Option percentages may exceed 100%."),
        new(AnalysisMethodKind.CrossTabChiSquare, "Compare Response Categories", "Two categorical items; inspect expected counts and independent observations."),
        new(AnalysisMethodKind.FisherExactTest, "Compare Small Category Tables", "Two categorical items with a 2 by 2 table; independent observations."),
        new(AnalysisMethodKind.PearsonCorrelation, "Explore a Linear Relationship", "Two numeric items with paired valid observations; inspect linearity and outliers."),
        new(AnalysisMethodKind.SpearmanCorrelation, "Explore a Ranked Relationship", "Two numeric or ordinal items; inspect monotonicity."),
        new(AnalysisMethodKind.IndependentTTest, "Compare Two Independent Groups", "One numeric outcome and a grouping item with two independent groups."),
        new(AnalysisMethodKind.PairedTTest, "Compare Paired Measurements", "Two matched numeric measurements from a valid paired study design."),
        new(AnalysisMethodKind.OneWayAnova, "Compare Three or More Groups", "Numeric outcome and categorical grouping item; inspect independence and distribution assumptions."),
        new(AnalysisMethodKind.MannWhitneyU, "Compare Two Groups Using Ranks", "Numeric or ordinal outcome and two independent groups."),
        new(AnalysisMethodKind.KruskalWallis, "Compare Multiple Groups Using Ranks", "Numeric or ordinal outcome and categorical independent groups."),
        new(AnalysisMethodKind.LinearRegression, "Examine a Predictor of an Outcome", "One numeric outcome and one numeric predictor. This calculator supports a single predictor."),
        new(AnalysisMethodKind.CronbachAlpha, "Check Questionnaire Scale Reliability", "Explicitly select multiple related scale items measuring the same construct. Numeric type alone does not establish a scale."),
        new(AnalysisMethodKind.QualitativeThematicSummary, "Analyse Written Responses", "One or multiple text fields. Themes and quotations require researcher review."),
        new(AnalysisMethodKind.ObjectiveMultiQuestionnaireSynthesis, "Review Findings by Research Objective", "Keeps questionnaires and populations separate; does not pool responses.")
    ];
    public string MethodGuidance => FriendlyAnalysisMethods.First(m => m.Method == SelectedMethod).Guidance;
    public bool UsesSecondaryVariable => SelectedMethod is AnalysisMethodKind.CrossTabChiSquare or AnalysisMethodKind.FisherExactTest
        or AnalysisMethodKind.PearsonCorrelation or AnalysisMethodKind.SpearmanCorrelation or AnalysisMethodKind.IndependentTTest
        or AnalysisMethodKind.PairedTTest or AnalysisMethodKind.OneWayAnova or AnalysisMethodKind.MannWhitneyU
        or AnalysisMethodKind.KruskalWallis or AnalysisMethodKind.LinearRegression;
    partial void OnSelectedMethodChanged(AnalysisMethodKind value)
    {
        OnPropertyChanged(nameof(MethodGuidance)); OnPropertyChanged(nameof(UsesSecondaryVariable));
        SecondaryVariable = null;
    }

    [RelayCommand] private void CancelQuestionnaireAnalysis() => _questionnaireAnalysisCancellation?.Cancel();
    [RelayCommand]
    private async Task LoadComparisonItemsAsync()
    {
        if (!_loadedWorkspaceId.HasValue) return;
        var workspace = _loadedWorkspaceId.Value;
        await RunBusyAsync(async () =>
        {
            var rows = new List<QuestionnaireComparisonSelection>();
            foreach (var selected in QuestionnaireSelections.Where(q => q.IsSelected).ToArray())
            {
                var q = await _questionnaireService.GetByIdAsync(workspace, selected.Dataset.Id);
                if (q is null) continue;
                rows.AddRange(q.Questions.Where(i => i.FieldRole is Domain.Questionnaires.QuestionnaireFieldRole.ResearchItem or Domain.Questionnaires.QuestionnaireFieldRole.Demographic)
                    .Select(i => new QuestionnaireComparisonSelection { Identity = new(q.Id, i.Id), Label = q.Title + " | " + i.DisplayQuestion + " | " + i.QuestionType }));
            }
            if (_loadedWorkspaceId != workspace) return;
            ComparisonItems.Clear(); foreach (var row in rows) ComparisonItems.Add(row);
        }, "Loading comparison items…", "Could not load comparison items.", _logger);
    }
    [RelayCommand]
    private async Task CompareQuestionnaireItemsAsync()
    {
        if (!_loadedWorkspaceId.HasValue) return;
        var workspace = _loadedWorkspaceId.Value;
        await RunBusyAsync(async () =>
        {
            var result = await _analysisService.CompareQuestionnaireItemsAsync(new(workspace,
                ComparisonItems.Where(i => i.IsSelected).Select(i => i.Identity).ToArray(), ComparisonScalesReviewed,
                ComparisonSamplingReviewed, ComparisonIntention, IncludeSimulatedData));
            if (_loadedWorkspaceId != workspace) return;
            QuestionResults.Clear(); foreach (var item in result.Questionnaires.SelectMany(q => q.Results)) QuestionResults.Add(item);
            SelectedQuestionResult = QuestionResults.FirstOrDefault();
            AnalysisProgressText = string.Join(" ", result.Warnings) + " " + result.ParticipantCountNote;
        }, "Comparing independently calculated questionnaire results…", "Comparison requires compatible items and an explicit review of scales, populations, sampling and research intention.", _logger);
    }
    [RelayCommand]
    private async Task InsertQuestionnaireAppendixAsync()
    {
        if (!_loadedWorkspaceId.HasValue || SelectedDataset is null || SelectedReportSection is null) return;
        await RunBusyAsync(async () =>
        {
            var result = await _reportService.InsertQuestionnaireAppendixAsync(_loadedWorkspaceId.Value, SelectedDataset.Id, SelectedReportSection.Id);
            if (!result.Succeeded) ErrorMessage = result.Message;
            else _notifications.ShowSuccess("Questionnaire appendix inserted", result.Message);
        }, "Inserting questionnaire appendix…", "Could not insert questionnaire appendix.", _logger);
    }
    [RelayCommand] private Task AnalyseEntireQuestionnaireAsync() => SelectedDataset is null ? Task.CompletedTask : RunQuestionnaireBatchAsync([SelectedDataset.Id], QuestionnaireAnalysisScope.EntireQuestionnaire);
    [RelayCommand] private Task AnalyseSelectedQuestionnairesAsync() => RunQuestionnaireBatchAsync(QuestionnaireSelections.Where(s => s.IsSelected).Select(s => s.Dataset.Id).ToArray(), GuidedScope);
    [RelayCommand] private Task AnalyseAllQuestionnairesAsync() => RunQuestionnaireBatchAsync(AvailableDatasets.Where(q => q.Status != Domain.Questionnaires.QuestionnaireStatus.Archived).Select(q => q.Id).ToArray(), GuidedScope);

    private async Task RunQuestionnaireBatchAsync(IReadOnlyList<Guid> ids, QuestionnaireAnalysisScope scope)
    {
        if (!_loadedWorkspaceId.HasValue || ids.Count == 0 || _questionnaireAnalysisCancellation is not null) return;
        var workspaceId = _loadedWorkspaceId.Value;
        using var cancellation = new CancellationTokenSource();
        _questionnaireAnalysisCancellation = cancellation;
        try
        {
            await RunBusyAsync(async () =>
            {
                var progress = new Progress<QuestionnaireAnalysisProgress>(p => { if (_loadedWorkspaceId == workspaceId && !cancellation.IsCancellationRequested) AnalysisProgressText = p.Message; });
                var batch = await _analysisService.AnalyseQuestionnairesAsync(new(workspaceId, ids, scope,
                    scope == QuestionnaireAnalysisScope.SelectedQuestions ? QuestionSelections.Where(q => q.IsSelected).Select(q => q.Question.Id).ToArray() : [], scope == QuestionnaireAnalysisScope.Objective ? AnalysisObjective?.Id : null,
                    scope == QuestionnaireAnalysisScope.ResearchQuestion ? AnalysisResearchQuestion?.Id : null, scope == QuestionnaireAnalysisScope.Sections && QuestionnaireSection is not null ? [QuestionnaireSection] : null,
                    ExcludePotentialDuplicates, Population: string.IsNullOrWhiteSpace(AnalysisPopulation) ? null : AnalysisPopulation.Trim(), IncludeSimulated: IncludeSimulatedData), progress, cancellation.Token);
                if (_loadedWorkspaceId != workspaceId || cancellation.IsCancellationRequested) return;
                QuestionResults.Clear();
                foreach (var result in batch.Questionnaires.SelectMany(q => q.Results)) QuestionResults.Add(result);
                AnalysisProgressText = $"{batch.TotalSubmissions} submissions. {batch.ParticipantCountNote} " + string.Join(" ", batch.Warnings);
                SelectedQuestionResult = QuestionResults.FirstOrDefault();
            }, "Analysing questionnaire items…", "Questionnaire analysis failed. Previous results remain available; correct the selection and retry.", _logger);
        }
        catch (OperationCanceledException) { AnalysisProgressText = "Analysis cancelled. Previous results remain available. Retry does not save duplicate findings."; }
        finally
        {
            if (cancellation.IsCancellationRequested) AnalysisProgressText = "Analysis cancelled. Previous completed results remain available; retry does not save duplicate findings.";
            _questionnaireAnalysisCancellation = null;
        }
    }
}
