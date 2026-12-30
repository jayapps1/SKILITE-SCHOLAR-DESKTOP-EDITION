using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Domain.ResearchStarter;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class QuestionnairesDataViewModel
{
    [ObservableProperty] public partial SelectableQuestionnaireGenerationPlan? SelectedManualInstrumentPlan { get; set; }

    /// <summary>Duplicates saved structure into an independent unapproved draft; datasets and collection connections stay with the source.</summary>
    [RelayCommand]
    private async Task DuplicateQuestionnaireAsync()
    {
        if (!_loadedWorkspaceId.HasValue || ActiveQuestionnaire is null || IsWorkspaceArchived) return;
        var workspace = _loadedWorkspaceId.Value; var source = ActiveQuestionnaire.Id;
        var title = string.IsNullOrWhiteSpace(NewQuestionnaireTitle) ? ActiveQuestionnaire.Title + " (copy)" : NewQuestionnaireTitle;
        await RunBusyAsync(async () =>
        {
            var copy = await _workbenchService.DuplicateInstrumentAsync(workspace, source, title);
            if (_loadedWorkspaceId != workspace) return;
            ApplyDetail(copy); await RefreshListOnlyAsync(copy.Id);
            NewQuestionnaireTitle = "";
            _notifications.ShowSuccess("Independent draft created", "Review copied relationships and content before approving. Responses and collection connections remain with the original.");
        }, "Duplicating saved instrument...", "Could not duplicate this instrument. Check its approved plan and enter a shorter copy title if needed.", _logger);
    }

    /// <summary>Loads owner-scoped approved plans independently of provider configuration or AI credits.</summary>
    [RelayCommand]
    private async Task RefreshManualInstrumentPlansAsync()
    {
        if (!_loadedWorkspaceId.HasValue || _researchAlignment is null) return;
        var workspace = _loadedWorkspaceId.Value;
        await RunBusyAsync(async () =>
        {
            var review = await Task.Run(() => _researchAlignment.ReviewAsync(workspace));
            if (_loadedWorkspaceId != workspace) return;
            PopulateInstrumentPlans(review);
        }, "Loading approved instrument plans...", "Could not load instrument plans.", _logger);
    }

    private void PopulateInstrumentPlans(AlignmentReview review)
    {
        var selected = QuestionnaireGenerationPlans.Where(p => p.IsSelected).Select(p => p.Id).ToHashSet();
        var manual = SelectedManualInstrumentPlan?.Id;
        QuestionnaireGenerationPlans.Clear();
        foreach (var entry in review.Entries.Where(e => e.Status is AlignmentReviewStatus.Approved or AlignmentReviewStatus.Manual
            && e.Suggestion.Instrument is not null && (e.Suggestion.Instrument.InstrumentType.Contains("questionnaire", StringComparison.OrdinalIgnoreCase)
                || e.Suggestion.Instrument.InstrumentType.Contains("survey", StringComparison.OrdinalIgnoreCase))))
        {
            var plan = entry.Suggestion.Instrument!;
            QuestionnaireGenerationPlans.Add(new() { Id = entry.Id, IsSelected = selected.Contains(entry.Id), Title = entry.Suggestion.Text,
                Population = plan.Population, Purpose = plan.Purpose, Stage = plan.Stage });
        }
        SelectedManualInstrumentPlan = QuestionnaireGenerationPlans.SingleOrDefault(p => p.Id == manual);
    }

    /// <summary>Creates a canonical, response-free draft linked to the approved plan; no provider is invoked.</summary>
    [RelayCommand]
    private async Task CreateManualFromPlanAsync()
    {
        if (!_loadedWorkspaceId.HasValue || SelectedManualInstrumentPlan is null || IsWorkspaceArchived) return;
        var workspace = _loadedWorkspaceId.Value; var plan = SelectedManualInstrumentPlan;
        await RunBusyAsync(async () =>
        {
            var design = QuestionnaireInstrumentDesign.Empty with { InstrumentPlanId = plan.Id, CollectionStage = plan.Stage };
            var created = await _workbenchService.CreateAuthoredAsync(workspace,
                new(plan.Title, "Manual draft from an approved instrument plan", plan.Population, plan.Purpose, design, []));
            if (_loadedWorkspaceId != workspace) return;
            ApplyDetail(created); await RefreshListOnlyAsync(created.Id);
            IsAddDataPanelOpen = false; QuestionnaireCreationMode = "Choose"; ManagerArea = 0; QuestionnaireSubModeIndex = 1;
            _notifications.ShowSuccess("Manual draft created", "Add questions, review relationships and approve the finished instrument separately.");
        }, "Creating manual instrument draft...", "Could not create the plan-linked draft. Refresh its approved plan.", _logger);
    }
}
