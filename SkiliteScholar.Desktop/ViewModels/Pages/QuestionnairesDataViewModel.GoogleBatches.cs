using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.Questionnaires;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class GoogleBatchQuestionnaireItem(QuestionnaireSummaryDto summary, Action selectionChanged) : ObservableObject
{
    public QuestionnaireSummaryDto Summary { get; } = summary;
    public string Label => $"{Summary.Title} · {Summary.TargetPopulation} · {Summary.ResearchPurpose} · {Summary.InstrumentReviewLabel}";
    public GooglePublicationReadiness? Readiness { get; set; }
    public ObservableCollection<GooglePublicationWarningItem> Warnings { get; } = [];
    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial string Preview { get; set; } = "";
    [ObservableProperty] public partial string Status { get; set; } = "Not reviewed for this batch.";
    partial void OnIsSelectedChanged(bool value) => selectionChanged();
}

public sealed partial class QuestionnairesDataViewModel
{
    private bool _googleBatchPreviewReady;
    private Guid? _googleBatchWorkspace;
    public ObservableCollection<GoogleBatchQuestionnaireItem> GoogleBatchChoices { get; } = [];
    public ObservableCollection<GooglePublicationBatchDto> SavedGooglePublicationBatches { get; } = [];
    [ObservableProperty] public partial GooglePublicationBatchDto? SelectedGooglePublicationBatch { get; set; }
    public string GoogleBatchSummary => $"Selected: {GoogleBatchChoices.Count(r => r.IsSelected)}; "
        + $"ready after review: {GoogleBatchChoices.Count(r => r.IsSelected && r.Readiness?.CanPublish == true)}. "
        + "Each questionnaire retains its own population, purpose, structure, form and responses. Completed items are retained when retrying a saved batch.";
    public bool CanReviewGoogleBatch => CanReviewGooglePublication && GoogleBatchChoices.Any(r => r.IsSelected);
    private bool GoogleBatchConfirmationComplete => CanReviewGoogleBatch && _googleBatchPreviewReady && ExternalGoogleActionsAuthorized
        && !string.IsNullOrWhiteSpace(GooglePublicationJustification)
        && GoogleBatchChoices.Any(r => r.IsSelected && r.Readiness?.CanPublish == true)
        && GoogleBatchChoices.Where(r => r.IsSelected && r.Readiness?.CanPublish == true).All(r =>
            (!r.Readiness!.Snapshot.IsSimulated || SimulatedGooglePublicationConfirmed)
            && r.Warnings.All(w => !w.RequiresAcknowledgement || w.IsAcknowledged));
    public bool CanStartGooglePublicationBatch => GoogleBatchConfirmationComplete && SelectedGooglePublicationBatch is null;
    public bool CanResumeGooglePublicationBatch => GoogleBatchConfirmationComplete && SelectedGooglePublicationBatch is not null;

    private void NotifyGoogleBatchCommands()
    {
        LoadGoogleBatchChoicesCommand.NotifyCanExecuteChanged(); LoadSavedGooglePublicationBatchesCommand.NotifyCanExecuteChanged();
        PreviewSelectedGoogleBatchCommand.NotifyCanExecuteChanged(); PublishReviewedGoogleBatchCommand.NotifyCanExecuteChanged();
        ResumeFailedGoogleBatchCommand.NotifyCanExecuteChanged(); OnPropertyChanged(nameof(GoogleBatchSummary));
    }

    private void InvalidateGoogleBatchPreview()
    {
        _googleBatchPreviewReady = false;
        foreach (var row in GoogleBatchChoices) { row.Readiness = null; row.Warnings.Clear(); row.Preview = ""; }
        ExternalGoogleActionsAuthorized = false; NotifyGoogleBatchCommands();
    }

    private void HandleGoogleBatchPropertyChange(string? name)
    {
        if (name is nameof(ActiveQuestionnaire) or nameof(GoogleRequireConsent) or nameof(GoogleConsentExceptionReason)
            or nameof(GoogleCollectEmail) or nameof(GoogleAcceptResponses) or nameof(GoogleClosingBeforeSubmission)
            or nameof(GoogleMixedCollectionApproved) or nameof(GoogleMixedCollectionReason))
        {
            InvalidateGoogleBatchPreview();
            if (name == nameof(ActiveQuestionnaire) && _googleBatchWorkspace != ActiveQuestionnaire?.WorkspaceId)
            { GoogleBatchChoices.Clear(); SavedGooglePublicationBatches.Clear(); SelectedGooglePublicationBatch = null; _googleBatchWorkspace = ActiveQuestionnaire?.WorkspaceId; }
        }
    }

    [RelayCommand(CanExecute = nameof(CanReviewGooglePublication))]
    private void LoadGoogleBatchChoices()
    {
        SelectedGooglePublicationBatch = null;
        InitializeGoogleBatchChoices(null);
        GoogleCollectionMessage = "Select independent questionnaires, review each exact instrument and acknowledge its warnings before publishing. No external action has been taken.";
    }

    private void InitializeGoogleBatchChoices(GooglePublicationBatchDto? saved)
    {
        GoogleBatchChoices.Clear(); _googleBatchPreviewReady = false; ExternalGoogleActionsAuthorized = false;
        var workspace = ActiveQuestionnaire?.WorkspaceId;
        _googleBatchWorkspace = workspace;
        foreach (var summary in Questionnaires.Where(q => q.WorkspaceId == workspace))
        {
            var index = saved is null ? -1 : saved.Requests.ToList().FindIndex(r => r.QuestionnaireId == summary.Id);
            if (saved is not null && index < 0) continue;
            var row = new GoogleBatchQuestionnaireItem(summary, InvalidateGoogleBatchPreview);
            GoogleBatchChoices.Add(row);
            if (index >= 0)
            {
                var completed = index < saved!.Results.Count && saved.Results[index].Succeeded;
                row.IsSelected = !completed;
                row.Status = completed ? "Completed publication retained; excluded from failed-only retry."
                    : index < saved.Results.Count ? saved.Results[index].Message : "Pending when the saved batch stopped.";
            }
        }
        NotifyGoogleBatchCommands();
    }

    partial void OnSelectedGooglePublicationBatchChanged(GooglePublicationBatchDto? value)
    {
        if (value is not null) InitializeGoogleBatchChoices(value);
        NotifyGoogleBatchCommands();
    }

    [RelayCommand(CanExecute = nameof(CanReviewGooglePublication))]
    private async Task LoadSavedGooglePublicationBatchesAsync()
        => await CollectionBusyAsync(async ct =>
        {
            await RefreshSavedGoogleBatchesAsync(null, ct);
            GoogleCollectionMessage = "Saved batch progress loaded locally. Completed publications are retained. Preview selected failed instruments again before authorizing a retry.";
        }, "Loading saved publication batches…");

    private async Task RefreshSavedGoogleBatchesAsync(Guid? preferred, CancellationToken ct)
    {
        if (_googleCollection is null || ActiveQuestionnaire is not { } q) return;
        var batches = await _googleCollection.ListPublicationBatchesAsync(q.WorkspaceId, ct);
        if (ActiveQuestionnaire?.WorkspaceId != q.WorkspaceId) return;
        SavedGooglePublicationBatches.Clear(); foreach (var item in batches) SavedGooglePublicationBatches.Add(item);
        SelectedGooglePublicationBatch = SavedGooglePublicationBatches.FirstOrDefault(b => b.Id == preferred) ?? SavedGooglePublicationBatches.FirstOrDefault();
    }

    [RelayCommand(CanExecute = nameof(CanReviewGoogleBatch))]
    private async Task PreviewSelectedGoogleBatchAsync()
    {
        if (_googleCollection is null) return;
        var selected = GoogleBatchChoices.Where(r => r.IsSelected).ToArray();
        var options = GooglePublicationOptions();
        _googlePublicationReadiness = null; GooglePublicationWarnings.Clear(); GooglePublicationPreview = "";
        await CollectionBusyAsync(async ct =>
        {
            foreach (var row in selected)
            {
                ct.ThrowIfCancellationRequested();
                var plan = await _googleCollection.AssessPublicationAsync(row.Summary.WorkspaceId, row.Summary.Id, options, ct);
                if (!GoogleBatchChoices.Contains(row) || !row.IsSelected) return;
                row.Readiness = plan; row.Warnings.Clear();
                foreach (var finding in plan.Findings) row.Warnings.Add(new(finding, NotifyGoogleBatchCommands));
                row.Preview = $"Destination: {plan.DestinationAccount}; saved version: {plan.LocalRevision}\n\n" + plan.Preview;
                row.Status = plan.CanPublish ? "Ready for explicit warning review and confirmation." : "Blocked; no external form will be created for this instrument.";
            }
            if (options != GooglePublicationOptions()) { InvalidateGoogleBatchPreview(); GoogleCollectionMessage = "Batch settings changed. Preview each selected instrument again."; return; }
            _googleBatchPreviewReady = true;
            GoogleCollectionMessage = "Each selected instrument has its own exact preview. Acknowledge warnings for ready instruments. Blocked or failed items remain individually reviewable; successful forms are retained.";
            NotifyGoogleBatchCommands();
        }, "Reviewing independent batch instruments…");
    }

    private PublishGoogleQuestionnaireRequest[] ReviewedGoogleBatchRequests() => GoogleBatchChoices.Where(r => r.IsSelected && r.Readiness is not null)
        .Select(r => new PublishGoogleQuestionnaireRequest(r.Readiness!.WorkspaceId, r.Readiness.QuestionnaireId,
            r.Readiness.LocalRevision, r.Readiness.Fingerprint, GooglePublicationOptions(), ExternalGoogleActionsAuthorized,
            SimulatedGooglePublicationConfirmed, r.Warnings.Where(w => w.IsAcknowledged).Select(w => w.Finding.Code).ToArray(), GooglePublicationJustification)).ToArray();

    [RelayCommand(CanExecute = nameof(CanStartGooglePublicationBatch))]
    private async Task PublishReviewedGoogleBatchAsync()
    {
        if (_googleCollection is null) return;
        var requests = ReviewedGoogleBatchRequests();
        await CollectionBusyAsync(async ct =>
        {
            var result = await _googleCollection.PublishBatchAsync(requests, ct); GoogleCollectionMessage = result.Message ?? "Batch progress saved.";
            await RefreshSavedGoogleBatchesAsync(result.BatchId, ct);
            await RefreshGoogleCollectionRecordsCoreAsync(null, ct);
        }, "Publishing independently reviewed questionnaires…");
    }

    [RelayCommand(CanExecute = nameof(CanResumeGooglePublicationBatch))]
    private async Task ResumeFailedGoogleBatchAsync()
    {
        if (_googleCollection is null || SelectedGooglePublicationBatch is not { } batch) return;
        var requests = ReviewedGoogleBatchRequests(); var authorized = ExternalGoogleActionsAuthorized;
        await CollectionBusyAsync(async ct =>
        {
            var result = await _googleCollection.ResumePublicationBatchAsync(batch.WorkspaceId, batch.Id, requests, authorized, ct);
            GoogleCollectionMessage = result.Message ?? "Failed-only retry progress saved.";
            await RefreshSavedGoogleBatchesAsync(batch.Id, ct);
            await RefreshGoogleCollectionRecordsCoreAsync(null, ct);
        }, "Retrying selected failed batch members…");
    }
}
