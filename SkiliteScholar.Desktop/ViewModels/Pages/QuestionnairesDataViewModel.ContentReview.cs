using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.Questionnaires;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class QuestionnairesDataViewModel
{
    [ObservableProperty] public partial string ContentReviewReason { get; set; } = "";
    [ObservableProperty] public partial EditableQuestionnaireSection? SelectedContentReviewSection { get; set; }

    [RelayCommand]
    private Task ApproveContentItemAsync(EditableQuestionnaireQuestionItem? item) => ReviewContentSelectionAsync(
        item is null ? [] : [item.Id], QuestionnaireContentReviewState.Approved);

    [RelayCommand]
    private Task RejectContentItemAsync(EditableQuestionnaireQuestionItem? item) => ReviewContentSelectionAsync(
        item is null ? [] : [item.Id], QuestionnaireContentReviewState.Rejected);

    [RelayCommand]
    private Task ApproveSelectedContentAsync() => ReviewContentSelectionAsync(Questions.Where(q => q.IsSelectedForReview).Select(q => q.Id).ToArray(), QuestionnaireContentReviewState.Approved);

    [RelayCommand]
    private Task RejectSelectedContentAsync() => ReviewContentSelectionAsync(Questions.Where(q => q.IsSelectedForReview).Select(q => q.Id).ToArray(), QuestionnaireContentReviewState.Rejected);

    [RelayCommand]
    private Task ApproveContentSectionAsync() => ReviewContentSelectionAsync(SectionReviewIds(), QuestionnaireContentReviewState.Approved);

    [RelayCommand]
    private Task RejectContentSectionAsync() => ReviewContentSelectionAsync(SectionReviewIds(), QuestionnaireContentReviewState.Rejected);

    private Guid[] SectionReviewIds() => SelectedContentReviewSection is null ? [] : _loadedDesign.Items
        .Where(item => item.SectionId == SelectedContentReviewSection.Id).Select(item => item.QuestionId).ToArray();

    /// <summary>Reviews only saved content; unsaved words or routing must be resolved before decisions are recorded.</summary>
    private async Task ReviewContentSelectionAsync(IReadOnlyList<Guid> ids, QuestionnaireContentReviewState state)
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire is null || ids.Count == 0 || IsWorkspaceArchived) return;
        if (HasStagedQuestionEdits() || ActiveQuestionnaire.Id != _designQuestionnaireId || ActiveQuestionnaire.DatasetRevision != _designRevision || HasRoutingEdits())
        { _notifications.ShowWarning("Review saved content", "Save or reload staged edits and load the current instrument design before reviewing content."); return; }
        var workspace = _loadedWorkspaceId.Value; var id = ActiveQuestionnaire.Id;
        await RunBusyAsync(async () =>
        {
            var saved = await _workbenchService.ReviewContentAsync(new(workspace, id, ActiveQuestionnaire.DatasetRevision, ids, state, ContentReviewReason));
            if (_loadedWorkspaceId != workspace || ActiveQuestionnaire?.Id != id) return;
            ApplyDetail(saved); await RefreshListOnlyAsync(id);
        }, "Recording content review...", "Could not record the review. Refresh the instrument and supply a justification.", _logger);
        if (_loadedWorkspaceId == workspace && ActiveQuestionnaire?.Id == id) await LoadInstrumentDesignAsync();
    }
}
