using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Domain.ResearchStarter;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>A compact, searchable matrix shares canonical Part A plans and questionnaire relationships.</summary>
public sealed partial class QuestionnairesDataViewModel
{
    private IReadOnlyList<ResearchAlignmentMatrixRow> _matrixRows = [];
    public ObservableCollection<ResearchAlignmentMatrixRow> AlignmentMatrixRows { get; } = [];
    public ObservableCollection<ResearchAlignmentMatrixGroup> AlignmentMatrixGroups { get; } = [];
    private IReadOnlyDictionary<Guid, string> _matrixQuestions = new Dictionary<Guid, string>();
    private IReadOnlyDictionary<Guid, string> _matrixQuestionnaires = new Dictionary<Guid, string>();
    private IReadOnlyDictionary<Guid, string> _matrixInstruments = new Dictionary<Guid, string>();
    private IReadOnlyDictionary<Guid, Guid?> _matrixInstrumentTargets = new Dictionary<Guid, Guid?>();
    public IReadOnlyList<PlanningChoice<ResearchAlignmentMatrixView>> AlignmentMatrixViewChoices { get; } =
    [new(ResearchAlignmentMatrixView.Objective, "By research objective"), new(ResearchAlignmentMatrixView.ResearchQuestion, "By research question"),
     new(ResearchAlignmentMatrixView.Questionnaire, "By questionnaire"), new(ResearchAlignmentMatrixView.Instrument, "By instrument"),
     new(ResearchAlignmentMatrixView.Population, "By population"), new(ResearchAlignmentMatrixView.MissingEvidence, "Missing evidence"),
     new(ResearchAlignmentMatrixView.UnresolvedIssues, "Unresolved alignment issues")];
    [ObservableProperty] public partial PlanningChoice<ResearchAlignmentMatrixView>? SelectedAlignmentMatrixView { get; set; }
    partial void OnSelectedAlignmentMatrixViewChanged(PlanningChoice<ResearchAlignmentMatrixView>? value) => FilterMatrix();
    [ObservableProperty] public partial string AlignmentMatrixSearch { get; set; } = "";
    [ObservableProperty] public partial bool AlignmentMatrixMissingOnly { get; set; }
    [ObservableProperty] public partial bool AlignmentMatrixReviewOnly { get; set; }
    [ObservableProperty] public partial string AlignmentMatrixSummary { get; set; } = "Refresh to read actual saved research relationships.";
    partial void OnAlignmentMatrixSearchChanged(string value) => FilterMatrix();
    partial void OnAlignmentMatrixMissingOnlyChanged(bool value) => FilterMatrix();
    partial void OnAlignmentMatrixReviewOnlyChanged(bool value) => FilterMatrix();

    private void FilterMatrix()
    {
        AlignmentMatrixRows.Clear();
        foreach (var row in _matrixRows.Where(r => (!AlignmentMatrixMissingOnly || !r.DataCollected && r.ApprovedFindings.Count == 0)
            && (!AlignmentMatrixReviewOnly || r.RequiresReview)
            && (string.IsNullOrWhiteSpace(AlignmentMatrixSearch) || (r.Objective + "\n" + r.Detail).Contains(AlignmentMatrixSearch, StringComparison.OrdinalIgnoreCase))))
            AlignmentMatrixRows.Add(row);
        AlignmentMatrixGroups.Clear();
        foreach (var group in ResearchAlignmentMatrixViews.Group(AlignmentMatrixRows.ToArray(), SelectedAlignmentMatrixView?.Value ?? ResearchAlignmentMatrixView.Objective,
            _matrixQuestions, _matrixQuestionnaires, _matrixInstruments, _matrixInstrumentTargets).Where(g => g.Rows.Count > 0))
            AlignmentMatrixGroups.Add(group);
    }

    /// <summary>Loads each instrument independently and never pools responses or treats simulation as genuine evidence.</summary>
    [RelayCommand]
    private async Task RefreshAlignmentMatrixAsync()
    {
        if (!_loadedWorkspaceId.HasValue || _researchAlignment is null) return;
        var workspace = _loadedWorkspaceId.Value;
        await RunBusyAsync(async () =>
        {
            var review = await _researchAlignment.ReviewAsync(workspace);
            var summaries = await _workbenchService.ListAsync(workspace);
            var instruments = new List<QuestionnaireDetailDto>();
            foreach (var summary in summaries)
            {
                var instrument = await _workbenchService.GetByIdAsync(workspace, summary.Id);
                if (instrument is not null) instruments.Add(instrument);
            }
            if (_loadedWorkspaceId != workspace) return;
            var matrix = ResearchAlignmentMatrixBuilder.Build(review, instruments);
            _matrixQuestions = review.Input.Components.Where(c => c.Kind == AlignmentComponentKind.Question).ToDictionary(c => c.Id, c => c.Text);
            _matrixQuestionnaires = summaries.ToDictionary(q => q.Id, q => q.Title);
            var instrumentLabels = summaries.ToDictionary(q => q.Id, q => "Questionnaire: " + q.Title);
            var targets = summaries.ToDictionary(q => q.Id, q => (Guid?)q.Id);
            foreach (var plan in review.Entries.Where(e => e.Suggestion.Instrument is not null))
            { instrumentLabels[plan.Id] = "Instrument plan: " + plan.Suggestion.Text; targets[plan.Id] = plan.Suggestion.Instrument!.QuestionnaireId; }
            _matrixInstruments = instrumentLabels; _matrixInstrumentTargets = targets;
            _matrixRows = matrix.Rows; AlignmentMatrixSummary = matrix.Summary;
            if (_evidenceLifecycle is not null)
            {
                var evidence = await _evidenceLifecycle.ReadAsync(workspace);
                if (_loadedWorkspaceId != workspace) return;
                DisplayEvidenceLifecycle(evidence);
                _matrixRows = _matrixRows.Select(row =>
                {
                    var lifecycle = evidence.Objectives.SingleOrDefault(o => o.ObjectiveId == row.ObjectiveId);
                    return lifecycle is null ? row : row with { EvidencePlanned = lifecycle.EvidencePlanned, DataCollected = lifecycle.DataCollected,
                        RequiresReview = row.RequiresReview || lifecycle.RequiresReview, EvidenceLifecycleDetail = lifecycle.LifecycleDescription,
                        ResearcherSupportStatus = lifecycle.SupportReview is null ? null : lifecycle.SupportLabel,
                        AdditionalEvidenceNames = evidence.Evidence.Where(e => lifecycle.EvidenceIds.Contains(e.Id)).Select(e => e.Title + " (" + e.Kind + ")").ToArray() };
                }).ToArray();
                AlignmentMatrixSummary = evidence.Summary;
            }
            FilterMatrix();
        }, "Loading research coverage…", "Could not load the research alignment matrix.", _logger);
    }

    [RelayCommand]
    private async Task OpenMatrixQuestionnaireAsync(ResearchAlignmentMatrixGroup? group)
    {
        if (!_loadedWorkspaceId.HasValue || group?.QuestionnaireId is not { } id) return;
        if (HasStagedQuestionEdits()) { _notifications.ShowWarning("Unsaved question edits", "Save or reload the current edits before navigating to another instrument."); return; }
        var workspace = _loadedWorkspaceId.Value;
        var summary = (await _workbenchService.ListAsync(workspace)).SingleOrDefault(q => q.Id == id);
        if (_loadedWorkspaceId != workspace) return;
        if (summary is not null) await OpenQuestionnaireFromDashboardAsync(summary);
    }

    private void NavigateMatrixRoute(string route)
    {
        if (HasStagedQuestionEdits()) { _notifications.ShowWarning("Unsaved question edits", "Save or reload the current question edits before leaving the editor."); return; }
        _navigationService.NavigateTo(route);
    }
    [RelayCommand] private void OpenMatrixResearchStarter() => NavigateMatrixRoute(AppRoutes.ResearchStarter);
    [RelayCommand] private void OpenMatrixEvidenceLibrary() => NavigateMatrixRoute(AppRoutes.SourcesEvidence);
}
