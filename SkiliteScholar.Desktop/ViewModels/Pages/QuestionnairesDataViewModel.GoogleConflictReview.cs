using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed record GoogleConflictResolutionChoice(GoogleConflictResolution Mode, string Label);

public sealed partial class QuestionnairesDataViewModel
{
    public ObservableCollection<GoogleCollectionConflictReviewDto> GoogleCollectionConflicts { get; } = [];
    [ObservableProperty] public partial GoogleCollectionConflictReviewDto? SelectedGoogleConflict { get; set; }
    [ObservableProperty] public partial bool GoogleConflictReviewConfirmed { get; set; }
    [ObservableProperty] public partial string GoogleConflictJustification { get; set; } = "";
    [ObservableProperty] public partial GoogleConflictResolution GoogleConflictResolutionMode { get; set; }
    [ObservableProperty] public partial GooglePublicationDto? SeparateGoogleConflictPublication { get; set; }
    [ObservableProperty] public partial string GoogleResponseEligibilityReason { get; set; } = "";
    [ObservableProperty] public partial string GoogleCollectionAnalysisStage { get; set; } = "Analysis status has not been loaded.";
    public IReadOnlyList<GoogleConflictResolutionChoice> GoogleConflictResolutionChoices { get; } =
    [new(GoogleConflictResolution.VerifyRestoredPublishedStructure, "Verify the original published structure was restored in Google"),
        new(GoogleConflictResolution.RetainHistoryAndUseSeparatePublication, "Retain the closed historical source and use a separate reviewed form")];
    public bool CanResolveGoogleConflict => CanUseSelectedGoogleCollection && SelectedGoogleConflict is { Resolved: false }
        && GoogleConflictReviewConfirmed && !string.IsNullOrWhiteSpace(GoogleConflictJustification)
        && (GoogleConflictResolutionMode != GoogleConflictResolution.RetainHistoryAndUseSeparatePublication || SeparateGoogleConflictPublication is not null);
    public string GoogleConflictImpact => SelectedGoogleConflict is { } c
        ? $"Local response rows retained: {c.LocalResponseCount}. Local measured structure matches the published fingerprint: {c.MeasurementFingerprintMatches}. "
            + "Comparison is structural, not scientific or ethics certification. External content is the observed snapshot; refresh source checks to detect later edits."
        : "No conflict comparison is selected.";

    partial void OnSelectedGoogleConflictChanged(GoogleCollectionConflictReviewDto? value)
    { GoogleConflictReviewConfirmed = false; GoogleConflictJustification = ""; SeparateGoogleConflictPublication = null; OnPropertyChanged(nameof(GoogleConflictImpact)); NotifyGoogleConflictCommands(); }
    partial void OnGoogleConflictReviewConfirmedChanged(bool value) => NotifyGoogleConflictCommands();
    partial void OnGoogleConflictJustificationChanged(string value) => NotifyGoogleConflictCommands();
    partial void OnGoogleConflictResolutionModeChanged(GoogleConflictResolution value) => NotifyGoogleConflictCommands();
    partial void OnSeparateGoogleConflictPublicationChanged(GooglePublicationDto? value) => NotifyGoogleConflictCommands();
    private void NotifyGoogleConflictCommands()
    { LoadGoogleCollectionConflictsCommand.NotifyCanExecuteChanged(); ResolveSelectedGoogleConflictCommand.NotifyCanExecuteChanged(); }

    [RelayCommand(CanExecute = nameof(CanUseSelectedGoogleCollection))]
    private async Task LoadGoogleCollectionConflictsAsync()
    {
        if (_googleCollection is null || SelectedGooglePublication is not { } p || ActiveQuestionnaire is not { } q) return;
        await CollectionBusyAsync(async ct =>
        {
            var conflicts = await _googleCollection.ListCollectionConflictsAsync(q.WorkspaceId, p.Id, ct);
            if (SelectedGooglePublication?.Id != p.Id || ActiveQuestionnaire?.Id != q.Id) return;
            GoogleCollectionConflicts.Clear(); foreach (var conflict in conflicts) GoogleCollectionConflicts.Add(conflict);
            SelectedGoogleConflict = GoogleCollectionConflicts.FirstOrDefault(c => !c.Resolved) ?? GoogleCollectionConflicts.FirstOrDefault();
        }, "Loading preserved structure comparisons…");
    }

    [RelayCommand(CanExecute = nameof(CanResolveGoogleConflict))]
    private async Task ResolveSelectedGoogleConflictAsync()
    {
        if (_googleCollection is null || SelectedGoogleConflict is not { } conflict || ActiveQuestionnaire is not { } q) return;
        var request = new ResolveGoogleCollectionConflictRequest(q.WorkspaceId, conflict.Id, conflict.PublicationVersion, conflict.LocalRevision,
            GoogleConflictResolutionMode, GoogleConflictReviewConfirmed, GoogleConflictJustification, SeparateGoogleConflictPublication?.Id);
        await CollectionBusyAsync(async ct =>
        {
            var result = await _googleCollection.ResolveCollectionConflictAsync(request, ct); GoogleCollectionMessage = result.Message;
            await RefreshListAndSelectAsync(q.Id); await RefreshGoogleCollectionRecordsCoreAsync(conflict.PublicationId, ct);
        }, "Verifying the explicitly reviewed conflict resolution…");
    }

    [RelayCommand]
    private async Task ReviewExternalRespondentAsync(QuestionnaireRespondentDto? respondent)
    {
        if (_googleCollection is null || ActiveQuestionnaire is not { } q || respondent is null || !respondent.IsExternalResponse || IsBusy || IsWorkspaceArchived) return;
        if (string.IsNullOrWhiteSpace(GoogleResponseEligibilityReason)) { ErrorMessage = "Document the reason before excluding a response or requesting eligibility revalidation."; return; }
        var request = new ReviewGoogleResponseEligibilityRequest(q.WorkspaceId, q.Id, respondent.Id, q.DatasetRevision,
            respondent.ParticipationState != QuestionnaireParticipationState.ExcludedByResearcher, GoogleResponseEligibilityReason);
        await CollectionBusyAsync(async ct =>
        {
            var updated = await _googleCollection.ReviewResponseEligibilityAsync(request, ct);
            if (ActiveQuestionnaire?.Id != q.Id) return;
            ApplyDetail(updated); await RefreshListOnlyAsync(q.Id); GoogleResponseEligibilityReason = "";
            GoogleCollectionMessage = request.Exclude ? "Response excluded from analysis; original raw answers and source identity retained. Affected findings require review."
                : "Eligibility revalidation requested. Consent, validation and historical comparability rules still apply; synchronize a managed source before analysis.";
        }, "Recording response eligibility review…");
    }

    private void UpdateGoogleAnalysisStage(QuestionnaireContextSummaryDto? summary)
    {
        GoogleCollectionAnalysisStage = summary is null
            ? ActiveQuestionnaire?.Respondents.Count > 0 ? "Local data available; instrument and analysis status require review." : "No collected data."
            : (summary.CurrentApprovedFindingCount > 0 ? "Current approved findings recorded. " : summary.CurrentAnalysisCount > 0
                ? "Current analysis recorded; findings require final review. " : summary.RespondentCount > 0 ? "Data available; analysis pending. " : "No collected data. ")
                + $"Current analyses: {summary.CurrentAnalysisCount}; current approved findings: {summary.CurrentApprovedFindingCount}; "
                + $"stale analyses/findings requiring review: {summary.StaleAnalysisCount}. Publication does not establish objective achievement.";
    }
}
