using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Workspaces;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class ResearchAnalysisViewModel
{
    private Guid? _analysisManagerOwner;
    private long _analysisManagerEpoch;
    private bool _suppressManagerDatasetLoad;
    public IReadOnlyList<PlanningChoice<QuestionnaireAnalysisScope>> GuidedScopeChoices { get; } =
    [new(QuestionnaireAnalysisScope.EntireQuestionnaire, "Intelligent Automatic Analysis"), new(QuestionnaireAnalysisScope.Objective, "By research objective"),
     new(QuestionnaireAnalysisScope.ResearchQuestion, "By research question"), new(QuestionnaireAnalysisScope.Sections, "By questionnaire section"),
     new(QuestionnaireAnalysisScope.SelectedQuestions, "Selected items"), new(QuestionnaireAnalysisScope.Demographics, "Respondent characteristics"),
     new(QuestionnaireAnalysisScope.WrittenResponses, "Written responses")];
    public bool GuidedNeedsObjective => GuidedScope == QuestionnaireAnalysisScope.Objective;
    public bool GuidedNeedsResearchQuestion => GuidedScope == QuestionnaireAnalysisScope.ResearchQuestion;
    public bool GuidedNeedsSection => GuidedScope == QuestionnaireAnalysisScope.Sections;
    public bool GuidedNeedsSelectedItems => GuidedScope == QuestionnaireAnalysisScope.SelectedQuestions || IsAdvancedAnalysisExpanded;
    partial void OnGuidedScopeChanged(QuestionnaireAnalysisScope value) => NotifyGuidedScope();
    partial void OnIsAdvancedAnalysisExpandedChanged(bool value) => NotifyGuidedScope();
    private void NotifyGuidedScope()
    {
        OnPropertyChanged(nameof(GuidedNeedsObjective)); OnPropertyChanged(nameof(GuidedNeedsResearchQuestion));
        OnPropertyChanged(nameof(GuidedNeedsSection)); OnPropertyChanged(nameof(GuidedNeedsSelectedItems));
    }
    [RelayCommand] private Task RunGuidedQuestionnaireAnalysisAsync()
    {
        if (SelectedDataset is null || IsBusy) return Task.CompletedTask;
        if (GuidedNeedsObjective && AnalysisObjective is null || GuidedNeedsResearchQuestion && AnalysisResearchQuestion is null
            || GuidedNeedsSection && string.IsNullOrWhiteSpace(QuestionnaireSection)
            || GuidedScope == QuestionnaireAnalysisScope.SelectedQuestions && !QuestionSelections.Any(q => q.IsSelected))
        { ErrorMessage = "Choose the objective, research question, section or items required by this scope. Automatic analysis needs no mapping."; return Task.CompletedTask; }
        return RunQuestionnaireBatchAsync([SelectedDataset.Id], GuidedScope);
    }
    private bool AnalysisManagerContextCurrent(Guid workspace, Guid? owner, long? epoch = null) => _loadedWorkspaceId == workspace
        && (!epoch.HasValue || epoch == _analysisManagerEpoch)
        && (_workspaceContext.Current is { } current ? current.Id == workspace && (!owner.HasValue || current.OwnerResearcherId == owner) : !owner.HasValue);
    private void ClearAnalysisManagerContext()
    {
        _questionnaireAnalysisCancellation?.Cancel();
        SavedRuns.Clear(); AvailableDatasets.Clear(); DatasetVariables.Clear(); ValidationWarnings.Clear();
        QuestionResults.Clear(); QuestionSelections.Clear(); QuestionnaireSelections.Clear(); QuestionnaireSections.Clear(); ComparisonItems.Clear();
        AnalysisObjectives.Clear(); AnalysisResearchQuestions.Clear(); OpenEndedResponses.Clear(); QualitativeThemes.Clear();
        ObjectiveSyntheses.Clear(); QuestionnaireRqSuggestions.Clear(); ComprehensiveTraceability.Clear(); CitationDiagnostics.Clear();
        SelectedDataset = null; ValidationReport = null; SelectedQuestionResult = null; ActiveResult = null;
        ChartPreviewImage = null; CurrentPngBytes = null; CurrentSvgMarkup = null; AcademicInterpretationText = "";
        IncludeSimulatedData = false; GuidedScope = QuestionnaireAnalysisScope.EntireQuestionnaire; IsAdvancedAnalysisExpanded = false;
        AnalysisObjective = null; AnalysisResearchQuestion = null; QuestionnaireSection = null; AnalysisPopulation = "";
    }
    private void ApplyManagerNavigationRequest(ResearchAnalysisManagerRequest? request, WorkspaceReference active)
    {
        if (request is null || request.WorkspaceId != active.Id || request.ResearcherId != active.OwnerResearcherId
            || SelectedDataset?.Id != request.QuestionnaireId) return;
        GuidedScope = request.Scope; IncludeSimulatedData = request.IncludeSimulated; ActiveTabIndex = 1;
        IsAdvancedAnalysisExpanded = request.OpenAdvancedSettings;
        if (request.SavedRunId is { } id)
        {
            var run = SavedRuns.FirstOrDefault(r => r.Id == id && r.WorkspaceId == active.Id && r.QuestionnaireId == request.QuestionnaireId);
            if (run is not null) OpenSavedRun(run);
        }
        else if (request.CalculatedResult is { } result)
        {
            if (result.WorkspaceId == active.Id && result.QuestionnaireId == request.QuestionnaireId && result.DatasetRevision == ValidationReport?.DatasetRevision)
                SelectedQuestionResult = result;
            else ErrorMessage = "The source changed since this result was calculated. Re-run analysis before saving a new finding.";
        }
    }
}
