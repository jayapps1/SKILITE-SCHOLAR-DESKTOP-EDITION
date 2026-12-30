using SkiliteScholar.Desktop.Services;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class ResearchAnalysisViewModel
{
    private readonly ResearchContextSubscription? _sharedResearchSubscription;
    private async Task RefreshAnalysisResearchContextAsync()
    {
        if (_starterService is null || _workspaceContext.Current is not { } active || _loadedWorkspaceId != active.Id) return;
        var owner = active.OwnerResearcherId; var objective = AnalysisObjective?.Id; var question = AnalysisResearchQuestion?.Id;
        var starter = await _starterService.GetForWorkspaceAsync(active.Id);
        if (!AnalysisManagerContextCurrent(active.Id, owner)) return;
        AnalysisObjectives.Clear(); AnalysisResearchQuestions.Clear();
        foreach (var o in starter?.Objectives ?? []) AnalysisObjectives.Add(new() { Id = o.Id, Label = o.Statement });
        foreach (var q in starter?.Questions ?? []) AnalysisResearchQuestions.Add(new() { Id = q.Id, Label = q.QuestionText });
        AnalysisObjective = AnalysisObjectives.FirstOrDefault(o => o.Id == objective);
        AnalysisResearchQuestion = AnalysisResearchQuestions.FirstOrDefault(q => q.Id == question);
        await RefreshSavedRunsAsync();
        if (!AnalysisManagerContextCurrent(active.Id, owner)) return;
        AnalysisProgressText = "Shared research context updated. Saved calculations are preserved; review affected academic interpretations and relationships.";
    }
}
