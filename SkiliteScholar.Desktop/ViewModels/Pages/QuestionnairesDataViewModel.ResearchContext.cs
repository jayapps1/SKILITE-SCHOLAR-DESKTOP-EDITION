using SkiliteScholar.Desktop.Services;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class QuestionnairesDataViewModel
{
    private readonly ResearchContextSubscription? _sharedResearchSubscription;
    private bool _sharedResearchRefreshPending;

    private async Task RefreshSharedResearchContextAsync()
    {
        if (IsBusy) { _sharedResearchRefreshPending = true; return; }
        if (_workspaceContext.Current is not { } active || _loadedWorkspaceId != active.Id) return;
        var owner = _managerWorkspaceOwner;
        var objectiveIds = AvailableObjectives.Where(o => o.IsSelected).Select(o => o.Id).ToHashSet();
        var questionIds = AvailableResearchQuestions.Where(q => q.IsSelected).Select(q => q.Id).ToHashSet();
        var selectedObjective = ManagerAnalysisObjective?.Id; var selectedQuestion = ManagerAnalysisResearchQuestion?.Id;
        var selectedRows = MappingReviewRows.Where(r => r.IsSelected).Select(r => r.Suggestion.QuestionId).ToHashSet();
        await LoadMappingTargetsAsync(active.Id);
        if (!IsManagerContextCurrent(active.Id, owner)) return;
        foreach (var o in AvailableObjectives) o.IsSelected = objectiveIds.Contains(o.Id);
        foreach (var q in AvailableResearchQuestions) q.IsSelected = questionIds.Contains(q.Id);
        ManagerAnalysisObjective = AvailableObjectives.FirstOrDefault(o => o.Id == selectedObjective);
        ManagerAnalysisResearchQuestion = AvailableResearchQuestions.FirstOrDefault(q => q.Id == selectedQuestion);
        if (ActiveQuestionnaire is { } current)
        {
            var detail = await Task.Run(() => _workbenchService.GetByIdAsync(active.Id, current.Id));
            if (!IsManagerContextCurrent(active.Id, owner) || ActiveQuestionnaire?.Id != current.Id) return;
            if (detail is not null)
            {
                PopulateSavedMappingRows(detail, false);
                foreach (var row in MappingReviewRows) row.IsSelected = selectedRows.Contains(row.Suggestion.QuestionId);
            }
        }
        await RefreshManualInstrumentPlansAsync();
        if (!IsManagerContextCurrent(active.Id, owner)) return;
        await RefreshManagerCoreAsync();
        if (!IsManagerContextCurrent(active.Id, owner)) return;
        if (_researchAlignment is not null) await RefreshAlignmentMatrixAsync();
        if (!IsManagerContextCurrent(active.Id, owner)) return;
        if (IsCreationGenerationVisible) await RefreshQuestionnaireGenerationAsync();
        ManagerContextMessage = "Shared research objectives and questions updated. Existing responses and calculated statistics are preserved; review affected relationships.";
        await RefreshWholeWorkflowFreshnessAsync();
    }
}
