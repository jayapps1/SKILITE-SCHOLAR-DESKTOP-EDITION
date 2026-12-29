using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class GooglePublicationWarningItem(GoogleCompatibilityFinding finding, Action changed) : ObservableObject
{
    public GoogleCompatibilityFinding Finding { get; } = finding;
    public bool RequiresAcknowledgement => Finding.RequiresAcknowledgement;
    public string Message => Finding.Message;
    [ObservableProperty] public partial bool IsAcknowledged { get; set; }
    partial void OnIsAcknowledgedChanged(bool value) => changed();
}

public sealed partial class QuestionnairesDataViewModel
{
    private readonly IGoogleQuestionnaireCollectionService? _googleCollection;
    private CancellationTokenSource? _googleCollectionCancellation;
    private GooglePublicationReadiness? _googlePublicationReadiness;
    public ObservableCollection<GooglePublicationDto> GooglePublications { get; } = [];
    public ObservableCollection<GooglePublicationHistoryDto> GoogleCollectionHistory { get; } = [];
    public ObservableCollection<GooglePublicationWarningItem> GooglePublicationWarnings { get; } = [];
    public IReadOnlyList<GoogleSpreadsheetMode> GoogleSpreadsheetChoices { get; } = [GoogleSpreadsheetMode.NativeLinkedVerified, GoogleSpreadsheetMode.IndependentMirror, GoogleSpreadsheetMode.ExistingReadOnly];
    [ObservableProperty] public partial GooglePublicationDto? SelectedGooglePublication { get; set; }
    [ObservableProperty] public partial string GooglePublicationPreview { get; set; } = "";
    [ObservableProperty] public partial string GoogleCollectionMessage { get; set; } = "Review a saved, locally approved questionnaire before publishing. Manual release acceptance remains pending.";
    [ObservableProperty] public partial bool GoogleCollectionPermissionConsent { get; set; }
    [ObservableProperty] public partial bool ExternalGoogleActionsAuthorized { get; set; }
    [ObservableProperty] public partial bool SimulatedGooglePublicationConfirmed { get; set; }
    [ObservableProperty] public partial bool GoogleRequireConsent { get; set; } = true;
    [ObservableProperty] public partial string GoogleConsentExceptionReason { get; set; } = "";
    [ObservableProperty] public partial bool GoogleCollectEmail { get; set; }
    [ObservableProperty] public partial bool GoogleAcceptResponses { get; set; } = true;
    [ObservableProperty] public partial bool GoogleClosingBeforeSubmission { get; set; }
    [ObservableProperty] public partial bool GoogleMixedCollectionApproved { get; set; }
    [ObservableProperty] public partial string GoogleMixedCollectionReason { get; set; } = "";
    [ObservableProperty] public partial string GooglePublicationJustification { get; set; } = "";
    [ObservableProperty] public partial bool GoogleFullResponseReconciliation { get; set; }
    [ObservableProperty] public partial GoogleSpreadsheetMode SelectedGoogleSpreadsheetMode { get; set; } = GoogleSpreadsheetMode.NativeLinkedVerified;
    [ObservableProperty] public partial string GoogleCollectionSpreadsheetId { get; set; } = "";
    [ObservableProperty] public partial string GoogleNativeSetupScript { get; set; } = "";

    public bool CanReviewGooglePublication => _googleCollection is not null && ActiveQuestionnaire is { Status: not QuestionnaireStatus.Archived } && IsNotBusy && !IsWorkspaceArchived;
    public bool CanPublishGoogleQuestionnaire => CanReviewGooglePublication && _googlePublicationReadiness is { CanPublish: true } plan
        && ExternalGoogleActionsAuthorized && (!plan.Snapshot.IsSimulated || SimulatedGooglePublicationConfirmed)
        && GooglePublicationWarnings.All(w => !w.RequiresAcknowledgement || w.IsAcknowledged)
        && !string.IsNullOrWhiteSpace(GooglePublicationJustification);
    public bool CanUseSelectedGoogleCollection => CanReviewGooglePublication && SelectedGooglePublication is not null;
    public bool CanChangeGoogleCollection => CanUseSelectedGoogleCollection && ExternalGoogleActionsAuthorized;
    public string GoogleCollectionCounts => SelectedGooglePublication?.Reconciliation is { } r
        ? $"Last completed reconciliation: API records retrieved: {r.RetrievedRecords}; distinct external IDs: {r.DistinctExternalIds}; "
            + $"spreadsheet rows: {r.SpreadsheetRows?.ToString() ?? "unavailable"}; local source rows: {r.LocalRecords}; "
            + $"duplicate fetched IDs: {r.DuplicateExternalRecords}; invalid/review: {r.InvalidRecords}/{r.AwaitingReview}; consent refusals: {r.ConsentRefusals}; "
            + $"ineligible: {r.IneligibleRecords}; researcher-excluded: {r.ExcludedRecords}; unavailable remotely: {r.UnavailableRemotely}; "
            + $"available for analysis: {r.AvailableForAnalysis}. Google UI total: unavailable. Recorded failed synchronization attempts for this questionnaire: "
            + GoogleCollectionHistory.Count(h => h.Kind == GoogleCollectionOperationKind.Synchronize && h.State == GoogleCollectionOperationState.Failed) + ". "
            + string.Join(" ", r.Explanations)
        : $"No completed managed reconciliation is recorded. Local rows: {ActiveQuestionnaire?.Respondents.Count ?? 0}. "
            + "Google UI total, complete API retrieval count, worksheet row count and legacy consent/provenance classifications remain unverified; zero missing responses is not certified.";

    private GooglePublicationOptions GooglePublicationOptions() => new(GoogleAcceptResponses, GoogleCollectEmail, GoogleRequireConsent,
        GoogleConsentExceptionReason, GoogleClosingBeforeSubmission, GoogleMixedCollectionApproved, GoogleMixedCollectionReason);

    private void HandleGoogleCollectionPropertyChange(string? name)
    {
        HandleGoogleBatchPropertyChange(name);
        if (name is nameof(ActiveQuestionnaire) or nameof(GoogleRequireConsent) or nameof(GoogleConsentExceptionReason)
            or nameof(GoogleCollectEmail) or nameof(GoogleAcceptResponses) or nameof(GoogleClosingBeforeSubmission)
            or nameof(GoogleMixedCollectionApproved) or nameof(GoogleMixedCollectionReason))
        {
            _googlePublicationReadiness = null; GooglePublicationPreview = ""; GooglePublicationWarnings.Clear();
            ExternalGoogleActionsAuthorized = false; SimulatedGooglePublicationConfirmed = false;
            if (name == nameof(ActiveQuestionnaire))
            {
                GooglePublications.Clear(); GoogleCollectionHistory.Clear(); SelectedGooglePublication = null; GoogleNativeSetupScript = "";
                ClearGooglePrivateReview();
                GoogleResponseEligibilityReason = ""; SeparateGoogleConflictPublication = null; GoogleCollectionAnalysisStage = "Analysis status has not been loaded for this instrument.";
            }
        }
        if (name == nameof(SelectedGooglePublication))
        {
            ExternalGoogleActionsAuthorized = false; GoogleNativeSetupScript = "";
            GoogleCollectionConflicts.Clear(); SelectedGoogleConflict = null;
            ClearGooglePrivateReview();
            SeparateGoogleConflictPublication = null;
            GoogleCollectionSpreadsheetId = SelectedGooglePublication?.SpreadsheetId ?? "";
            OnPropertyChanged(nameof(GoogleCollectionCounts));
        }
        if (name is nameof(IsBusy) or nameof(IsWorkspaceArchived) or nameof(ActiveQuestionnaire) or nameof(SelectedGooglePublication)
            or nameof(ExternalGoogleActionsAuthorized) or nameof(SimulatedGooglePublicationConfirmed) or nameof(GooglePublicationJustification)
            or nameof(GoogleCollectionPermissionConsent)) NotifyGoogleCollectionCommands();
    }

    private void NotifyGoogleCollectionCommands()
    {
        PreviewGooglePublicationCommand.NotifyCanExecuteChanged(); PublishReviewedGoogleQuestionnaireCommand.NotifyCanExecuteChanged();
        LoadGoogleCollectionRecordsCommand.NotifyCanExecuteChanged(); SyncSelectedGoogleCollectionCommand.NotifyCanExecuteChanged();
        ReconcileSelectedGooglePublicationCommand.NotifyCanExecuteChanged(); OpenSelectedGoogleCollectionCommand.NotifyCanExecuteChanged();
        CloseSelectedGoogleCollectionCommand.NotifyCanExecuteChanged(); ConnectSelectedGoogleSpreadsheetCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanPublishGoogleQuestionnaire));
        NotifyGoogleBatchCommands();
        NotifyGoogleConflictCommands();
        NotifyGooglePrivateReviewCommands();
    }

    [RelayCommand]
    private async Task AuthorizeGoogleCollectionPermissionsAsync()
    {
        if (!GoogleCollectionPermissionConsent) { ErrorMessage = "Confirm the requested Google permissions before connecting."; return; }
        await RunBusyAsync(async () =>
        {
            var result = await _googleOAuth.SignInAsync(GoogleScopeSelection.FormsAndSheets | GoogleScopeSelection.AppCreatedFiles);
            GoogleCollectionMessage = result.Succeeded ? "Google connection updated. Review the destination account in a fresh publication preview." : result.ErrorMessage ?? "Google authorization was not completed.";
            _googlePublicationReadiness = null; GooglePublicationWarnings.Clear(); ExternalGoogleActionsAuthorized = false;
            InvalidateGoogleBatchPreview();
            GoogleCollectionPermissionConsent = false;
        }, "Connecting Google with explicit publication permissions…", "Could not authorize Google collection permissions.", _logger);
    }

    [RelayCommand(CanExecute = nameof(CanReviewGooglePublication))]
    private async Task PreviewGooglePublicationAsync()
    {
        if (ActiveQuestionnaire is not { } q || _googleCollection is null) return;
        InvalidateGoogleBatchPreview();
        await RunBusyAsync(async () =>
        {
            var plan = await _googleCollection.AssessPublicationAsync(q.WorkspaceId, q.Id, GooglePublicationOptions());
            if (ActiveQuestionnaire?.Id != q.Id) return;
            _googlePublicationReadiness = plan; GooglePublicationWarnings.Clear(); ExternalGoogleActionsAuthorized = false;
            foreach (var finding in plan.Findings) GooglePublicationWarnings.Add(new(finding, NotifyGoogleCollectionCommands));
            GooglePublicationPreview = $"Destination: {plan.DestinationAccount}\nSaved version: {plan.LocalRevision}\n\n" + plan.Preview;
            GoogleCollectionMessage = plan.CanPublish ? "Review every warning and confirm this exact saved instrument and destination before publishing. Local approval is not ethics approval."
                : "Publication is blocked. Resolve the listed issues and preview again.";
        }, "Checking Google publication compatibility…", "Could not assess the saved questionnaire.", _logger);
    }

    [RelayCommand(CanExecute = nameof(CanPublishGoogleQuestionnaire))]
    private async Task PublishReviewedGoogleQuestionnaireAsync()
    {
        if (_googlePublicationReadiness is not { } plan || _googleCollection is null) return;
        var request = new PublishGoogleQuestionnaireRequest(plan.WorkspaceId, plan.QuestionnaireId, plan.LocalRevision, plan.Fingerprint,
            GooglePublicationOptions(), ExternalGoogleActionsAuthorized, SimulatedGooglePublicationConfirmed,
            GooglePublicationWarnings.Where(w => w.IsAcknowledged).Select(w => w.Finding.Code).ToArray(), GooglePublicationJustification);
        await CollectionBusyAsync(async ct =>
        {
            var outcome = await _googleCollection.PublishAsync(request, ct); GoogleCollectionMessage = outcome.Message;
            await RefreshGoogleCollectionRecordsCoreAsync(outcome.Publication?.Id, ct);
        }, "Publishing the reviewed questionnaire…");
    }

    [RelayCommand(CanExecute = nameof(CanReviewGooglePublication))]
    private async Task LoadGoogleCollectionRecordsAsync()
        => await CollectionBusyAsync(ct => RefreshGoogleCollectionRecordsCoreAsync(null, ct), "Loading local collection history…");

    private async Task RefreshGoogleCollectionRecordsCoreAsync(Guid? preferred, CancellationToken ct)
    {
        if (_googleCollection is null || ActiveQuestionnaire is not { } q) return;
        var selected = preferred ?? SelectedGooglePublication?.Id;
        var publications = await _googleCollection.ListPublicationsAsync(q.WorkspaceId, q.Id, ct);
        var history = await _googleCollection.GetCollectionHistoryAsync(q.WorkspaceId, q.Id, ct);
        var summaries = await _workbenchService.BuildContextSummariesAsync(q.WorkspaceId, ct);
        if (ActiveQuestionnaire?.Id != q.Id) return;
        GooglePublications.Clear(); foreach (var item in publications) GooglePublications.Add(item);
        CanRefreshConnectedResponses = GooglePublications.Any(p => p.Publication == GooglePublicationState.Published)
            || !string.IsNullOrWhiteSpace(q.ExternalResourceId) && q.SourceType is DatasetSourceType.GoogleForms or DatasetSourceType.GoogleSheets;
        var summaryIndex = Questionnaires.ToList().FindIndex(s => s.Id == q.Id);
        if (summaryIndex >= 0 && GooglePublications.Any(p => p.Publication != GooglePublicationState.Disconnected
            && (p.Publication != GooglePublicationState.Failed || p.FormId is not null)))
            Questionnaires[summaryIndex] = Questionnaires[summaryIndex] with { HasGoogleCollection = true };
        GoogleCollectionHistory.Clear(); foreach (var item in history) GoogleCollectionHistory.Add(item);
        SelectedGooglePublication = GooglePublications.FirstOrDefault(p => p.Id == selected) ?? GooglePublications.FirstOrDefault();
        UpdateGoogleAnalysisStage(summaries.FirstOrDefault(s => s.QuestionnaireId == q.Id));
        OnPropertyChanged(nameof(GoogleCollectionCounts));
    }

    [RelayCommand(CanExecute = nameof(CanUseSelectedGoogleCollection))]
    private async Task SyncSelectedGoogleCollectionAsync()
    {
        if (SelectedGooglePublication is not { } p || ActiveQuestionnaire is not { } q || _googleCollection is null) return;
        await CollectionBusyAsync(async ct =>
        {
            var result = await _googleCollection.SynchronizeAsync(new(q.WorkspaceId, p.Id, Guid.NewGuid(), GoogleFullResponseReconciliation), ct);
            GoogleCollectionMessage = result.Message;
            await RefreshListAndSelectAsync(q.Id); await RefreshGoogleCollectionRecordsCoreAsync(p.Id, ct);
        }, "Synchronizing the selected source form…");
    }

    [RelayCommand(CanExecute = nameof(CanUseSelectedGoogleCollection))]
    private async Task ReconcileSelectedGooglePublicationAsync()
    {
        if (SelectedGooglePublication is not { } p || ActiveQuestionnaire is not { } q || _googleCollection is null) return;
        var authorized = ExternalGoogleActionsAuthorized;
        await CollectionBusyAsync(async ct =>
        {
            var result = await _googleCollection.ReconcilePublicationAsync(q.WorkspaceId, p.Id, authorized, ct);
            GoogleCollectionMessage = result.Message; await RefreshGoogleCollectionRecordsCoreAsync(p.Id, ct);
        }, "Reading back or recovering the existing publication…");
    }

    [RelayCommand(CanExecute = nameof(CanChangeGoogleCollection))] private Task OpenSelectedGoogleCollectionAsync() => ChangeCollectionAsync(true);
    [RelayCommand(CanExecute = nameof(CanChangeGoogleCollection))] private Task CloseSelectedGoogleCollectionAsync() => ChangeCollectionAsync(false);
    private async Task ChangeCollectionAsync(bool accepting)
    {
        if (SelectedGooglePublication is not { } p || ActiveQuestionnaire is not { } q || _googleCollection is null) return;
        var authorized = ExternalGoogleActionsAuthorized;
        await CollectionBusyAsync(async ct =>
        {
            var result = await _googleCollection.SetCollectionOpenAsync(q.WorkspaceId, p.Id, p.Version, accepting, authorized, ct);
            GoogleCollectionMessage = result.Message; await RefreshGoogleCollectionRecordsCoreAsync(p.Id, ct);
        }, accepting ? "Opening the selected collection…" : "Closing the selected collection…");
    }

    [RelayCommand(CanExecute = nameof(CanUseSelectedGoogleCollection))]
    private async Task ConnectSelectedGoogleSpreadsheetAsync()
    {
        if (SelectedGooglePublication is not { } p || ActiveQuestionnaire is not { } q || _googleCollection is null) return;
        var request = new GoogleSpreadsheetConnectionRequest(q.WorkspaceId, p.Id, SelectedGoogleSpreadsheetMode,
            string.IsNullOrWhiteSpace(GoogleCollectionSpreadsheetId) ? null : GoogleCollectionSpreadsheetId.Trim(), ExternalGoogleActionsAuthorized, p.Version);
        await CollectionBusyAsync(async ct =>
        {
            var result = await _googleCollection.ConnectSpreadsheetAsync(request, ct); GoogleCollectionMessage = result.Message;
            await RefreshGoogleCollectionRecordsCoreAsync(p.Id, ct);
        }, "Verifying the selected spreadsheet connection…");
    }

    [RelayCommand] private void CancelGoogleCollectionOperation() => _googleCollectionCancellation?.Cancel();
    [RelayCommand]
    private void PrepareNativeGoogleSetupScript()
    {
        if (SelectedGooglePublication is not { FormId: not null } p) { ErrorMessage = "Select an existing published form first."; return; }
        try
        {
            GoogleNativeSetupScript = GoogleNativeLinkSetupScript.Build(p.FormId,
                string.IsNullOrWhiteSpace(GoogleCollectionSpreadsheetId) ? null : GoogleCollectionSpreadsheetId.Trim(), p.IsSimulated);
            GoogleCollectionMessage = "Optional script prepared for review only. Skilite has not run it. Run the reviewed setup in your own authorised Google Apps Script project, then paste the returned sheet ID and verify native linkage here. No web deployment is needed.";
        }
        catch (ArgumentException) { ErrorMessage = "Use a valid spreadsheet ID before preparing native setup."; }
    }
    private async Task CollectionBusyAsync(Func<CancellationToken, Task> action, string message)
    {
        _googleCollectionCancellation?.Dispose(); _googleCollectionCancellation = new();
        try { await RunBusyAsync(() => action(_googleCollectionCancellation.Token), message, "The Google collection operation did not complete. Review its saved history before retrying.", _logger); }
        finally { ExternalGoogleActionsAuthorized = false; SimulatedGooglePublicationConfirmed = false; }
    }
}
