using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class QuestionnaireMappingReviewRow : ObservableObject
{
    public required QuestionnaireMappingSuggestionDto Suggestion { get; init; }
    public string FieldRoleLabel => QuestionnairePresentationLabels.Role(Suggestion.FieldRole);
    public string StatusLabel => QuestionnairePresentationLabels.Mapping(Suggestion.Status);
    [ObservableProperty] public partial bool IsSelected { get; set; }
}

public sealed partial class QuestionnairesDataViewModel
{
    /// <summary>Loading persisted records must not generate suggestions merely to make the table visible.</summary>
    private void PopulateSavedMappingRows(QuestionnaireDetailDto detail, bool instrumentChanged)
    {
        SelectedReviewRow = null;
        if (instrumentChanged) { MappingSearch = ""; OnlyUnmapped = false; OnlyRequiresReview = false; }
        MappingReviewRows.Clear();
        foreach (var q in detail.Questions.OrderBy(q => q.DisplayOrder))
        {
            var objectives = q.Mappings.Where(m => m.ResearchObjectiveId.HasValue).Select(m => m.ResearchObjectiveId!.Value).Distinct().ToArray();
            var researchQuestions = q.Mappings.Where(m => m.ResearchQuestionId.HasValue).Select(m => m.ResearchQuestionId!.Value).Distinct().ToArray();
            var section = q.Mappings.FirstOrDefault(m => m.TemplateSectionId.HasValue)?.TemplateSectionId;
            MappingReviewRows.Add(new() { Suggestion = new(q.Id, q.DisplayQuestion, q.FieldRole, objectives, researchQuestions, section,
                q.MappingConfidence, "Saved relationship state; suggestions have not been regenerated.", q.MappingStatus, "", detail.DatasetRevision,
                string.Join("; ", objectives.Select(id => AvailableObjectives.FirstOrDefault(o => o.Id == id)?.Label ?? "Linked objective unavailable; review relationship")),
                string.Join("; ", researchQuestions.Select(id => AvailableResearchQuestions.FirstOrDefault(o => o.Id == id)?.Label ?? "Linked research question unavailable; review relationship")),
                section.HasValue ? AvailableTemplateSections.FirstOrDefault(s => s.SectionId == section)?.Label ?? "Linked report section unavailable" : null) });
        }
        RefreshMappingFilter();
    }
    public ObservableCollection<QuestionnaireMappingReviewRow> MappingReviewRows { get; } = [];
    public ICollectionView MappingReviewView => CollectionViewSource.GetDefaultView(MappingReviewRows);
    public string MappingFilterSummary => $"Showing {MappingReviewView.Cast<object>().Count()} of {MappingReviewRows.Count} saved fields. "
        + (MappingReviewRows.Count > 0 && MappingReviewView.IsEmpty ? "No fields match these filters; clear filters to view saved records." : "Loading this table does not generate or approve mappings.");
    public IReadOnlyList<QuestionnaireFieldRole> FieldRoles { get; } = Enum.GetValues<QuestionnaireFieldRole>();
    [ObservableProperty] public partial QuestionnaireMappingReviewRow? SelectedReviewRow { get; set; }
    [ObservableProperty] public partial QuestionnaireFieldRole CorrectedFieldRole { get; set; }
    [ObservableProperty] public partial string MappingSearch { get; set; } = string.Empty;
    [ObservableProperty] public partial bool OnlyUnmapped { get; set; }
    [ObservableProperty] public partial bool OnlyRequiresReview { get; set; }
    [ObservableProperty] public partial string StudyPopulation { get; set; } = string.Empty;
    [ObservableProperty] public partial string StudyPurpose { get; set; } = string.Empty;
    [ObservableProperty] public partial bool StudyIsSimulated { get; set; }
    public string ClassificationSummary => ActiveQuestionnaire is null ? "Select a questionnaire." :
        $"Imported fields: {ActiveQuestionnaire.Questions.Count} | Research items: {ActiveQuestionnaire.Questions.Count(q => q.FieldRole == QuestionnaireFieldRole.ResearchItem)} | Demographic: {ActiveQuestionnaire.Questions.Count(q => q.FieldRole == QuestionnaireFieldRole.Demographic)} | Administrative: {ActiveQuestionnaire.Questions.Count(q => q.FieldRole == QuestionnaireFieldRole.Administrative)} | Approved/manual: {ActiveQuestionnaire.Questions.Count(q => q.MappingStatus is QuestionnaireMappingStatus.Approved or QuestionnaireMappingStatus.Manual)} | Requires review: {ActiveQuestionnaire.Questions.Count(q => q.MappingStatus == QuestionnaireMappingStatus.RequiresReview)}";
    partial void OnSelectedReviewRowChanged(QuestionnaireMappingReviewRow? value)
    {
        if (value is null) return;
        SelectedMappingQuestion = Questions.FirstOrDefault(q => q.Id == value.Suggestion.QuestionId);
        CorrectedFieldRole = value.Suggestion.FieldRole;
    }
    partial void OnMappingSearchChanged(string value) => RefreshMappingFilter();
    partial void OnOnlyUnmappedChanged(bool value) => RefreshMappingFilter();
    partial void OnOnlyRequiresReviewChanged(bool value) => RefreshMappingFilter();
    private void RefreshMappingFilter()
    {
        MappingReviewView.Filter = item => item is QuestionnaireMappingReviewRow row
            && (string.IsNullOrWhiteSpace(MappingSearch) || row.Suggestion.QuestionLabel.Contains(MappingSearch, StringComparison.OrdinalIgnoreCase))
            && (!OnlyUnmapped || row.Suggestion.Status == QuestionnaireMappingStatus.Unmapped)
            && (!OnlyRequiresReview || row.Suggestion.Status == QuestionnaireMappingStatus.RequiresReview);
        MappingReviewView.Refresh();
        if (SelectedReviewRow is { } selected && !MappingReviewView.Contains(selected)) SelectedReviewRow = null;
        OnPropertyChanged(nameof(MappingFilterSummary));
    }
    [RelayCommand] private void ClearMappingFilters() { MappingSearch = ""; OnlyUnmapped = false; OnlyRequiresReview = false; RefreshMappingFilter(); }
    [RelayCommand]
    private async Task AutoMapQuestionnaireAsync()
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire is null) return;
        var workspaceId = _loadedWorkspaceId.Value; var id = ActiveQuestionnaire.Id;
        await RunBusyAsync(async () =>
        {
            var rows = await _workbenchService.SuggestMappingsAsync(workspaceId, id);
            if (_loadedWorkspaceId != workspaceId || ActiveQuestionnaire?.Id != id) return;
            var detail = await _workbenchService.GetByIdAsync(workspaceId, id);
            if (_loadedWorkspaceId != workspaceId || ActiveQuestionnaire?.Id != id) return;
            if (detail is not null) ApplyDetail(detail);
            MappingReviewRows.Clear(); foreach (var row in rows) MappingReviewRows.Add(new() { Suggestion = row });
            RefreshMappingFilter();
        }, "Preparing local mapping suggestions…", "Could not suggest mappings.", _logger);
        await RefreshQuestionnaireManagerAsync();
    }
    [RelayCommand] private Task ApproveSelectedMappingsAsync() => ReviewMappingsAsync(MappingReviewAction.Approve, false);
    [RelayCommand] private Task ApproveHighConfidenceMappingsAsync() => ReviewMappingsAsync(MappingReviewAction.Approve, true);
    [RelayCommand] private Task ClearSuggestedMappingsAsync() => ReviewMappingsAsync(MappingReviewAction.ClearSuggestion, false);
    [RelayCommand] private Task ResetSelectedMappingsAsync() => ReviewMappingsAsync(MappingReviewAction.Reset, false);
    private async Task ReviewMappingsAsync(MappingReviewAction action, bool highConfidence)
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire is null) return;
        var ids = MappingReviewRows.Where(r => highConfidence || r.IsSelected).Select(r => r.Suggestion.QuestionId).ToArray();
        var saved = await RunBusyAsync(async () => ApplyDetail(await _workbenchService.ApplyMappingReviewAsync(
            new(_loadedWorkspaceId.Value, ActiveQuestionnaire.Id, ActiveQuestionnaire.DatasetRevision, ids, action, highConfidence))),
            "Saving mapping review…", "Could not save mapping review.", _logger);
        if (saved) await AutoMapQuestionnaireAsync();
    }
    [RelayCommand]
    private async Task CorrectClassificationAsync()
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire is null || SelectedReviewRow is null) return;
        var saved = await RunBusyAsync(async () => ApplyDetail(await _workbenchService.SetClassificationAsync(_loadedWorkspaceId.Value,
            ActiveQuestionnaire.Id, SelectedReviewRow.Suggestion.QuestionId, ActiveQuestionnaire.DatasetRevision, CorrectedFieldRole)),
            "Saving classification…", "Could not save classification.", _logger);
        if (saved) await AutoMapQuestionnaireAsync();
    }
    [RelayCommand]
    private async Task RestoreQuestionnaireAsync()
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire is null) return;
        await RunBusyAsync(async () => ApplyDetail(await _workbenchService.ArchiveQuestionnaireAsync(_loadedWorkspaceId.Value,
            ActiveQuestionnaire.Id, false)), "Restoring questionnaire…", "Could not restore questionnaire.", _logger);
        await RefreshListAndSelectAsync(ActiveQuestionnaire?.Id);
    }
    [RelayCommand]
    private async Task SaveStudyDetailsAsync()
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire is null) return;
        await RunBusyAsync(async () => ApplyDetail(await _workbenchService.ConfigureStudyAsync(_loadedWorkspaceId.Value,
            ActiveQuestionnaire.Id, ActiveQuestionnaire.DatasetRevision, StudyPopulation, StudyPurpose, StudyIsSimulated)),
            "Saving questionnaire study details…", "Could not save study details.", _logger);
    }
}
