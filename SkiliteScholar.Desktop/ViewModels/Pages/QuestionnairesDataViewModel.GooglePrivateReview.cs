using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.Questionnaires;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class QuestionnairesDataViewModel
{
    public ObservableCollection<GoogleResponseReviewRecordDto> GooglePrivateReviewRecords { get; } = [];
    [ObservableProperty] public partial GoogleResponseReviewRecordDto? SelectedGooglePrivateReview { get; set; }
    [ObservableProperty] public partial string GooglePrivateReviewPayload { get; set; } = "";
    [ObservableProperty] public partial bool IncludeHistoricalGoogleReviewEvents { get; set; }
    [ObservableProperty] public partial int GooglePrivateReviewPage { get; set; }
    [ObservableProperty] public partial bool HasMoreGooglePrivateReviewRecords { get; set; }
    public bool CanReadGooglePrivatePayload => CanUseSelectedGoogleCollection && SelectedGooglePrivateReview is not null;
    public bool CanReadNextGoogleReviewPage => CanUseSelectedGoogleCollection && HasMoreGooglePrivateReviewRecords;
    public bool CanReadPreviousGoogleReviewPage => CanUseSelectedGoogleCollection && GooglePrivateReviewPage > 0;
    partial void OnSelectedGooglePrivateReviewChanged(GoogleResponseReviewRecordDto? value)
    { GooglePrivateReviewPayload = ""; NotifyGooglePrivateReviewCommands(); }
    private void ClearGooglePrivateReview()
    {
        GooglePrivateReviewRecords.Clear(); SelectedGooglePrivateReview = null; GooglePrivateReviewPayload = "";
        GooglePrivateReviewPage = 0; HasMoreGooglePrivateReviewRecords = false;
    }
    private void NotifyGooglePrivateReviewCommands()
    {
        LoadGooglePrivateReviewRecordsCommand.NotifyCanExecuteChanged(); ReadSelectedGooglePrivatePayloadCommand.NotifyCanExecuteChanged();
        NextGooglePrivateReviewPageCommand.NotifyCanExecuteChanged(); PreviousGooglePrivateReviewPageCommand.NotifyCanExecuteChanged();
    }
    [RelayCommand(CanExecute = nameof(CanUseSelectedGoogleCollection))]
    private Task LoadGooglePrivateReviewRecordsAsync() => LoadPrivateReviewPageAsync(0);
    [RelayCommand(CanExecute = nameof(CanReadNextGoogleReviewPage))]
    private Task NextGooglePrivateReviewPageAsync() => LoadPrivateReviewPageAsync(GooglePrivateReviewPage + 1);
    [RelayCommand(CanExecute = nameof(CanReadPreviousGoogleReviewPage))]
    private Task PreviousGooglePrivateReviewPageAsync() => LoadPrivateReviewPageAsync(GooglePrivateReviewPage - 1);
    private async Task LoadPrivateReviewPageAsync(int page)
    {
        if (_googleCollection is null || SelectedGooglePublication is not { } p || ActiveQuestionnaire is not { } q) return;
        await CollectionBusyAsync(async ct =>
        {
            var result = await _googleCollection.ListResponseReviewRecordsAsync(q.WorkspaceId, p.Id, page, IncludeHistoricalGoogleReviewEvents, ct);
            if (SelectedGooglePublication?.Id != p.Id || ActiveQuestionnaire?.Id != q.Id) return;
            GooglePrivateReviewRecords.Clear(); foreach (var row in result.Records) GooglePrivateReviewRecords.Add(row);
            GooglePrivateReviewPage = result.Page; HasMoreGooglePrivateReviewRecords = result.HasMore; SelectedGooglePrivateReview = null;
            GooglePrivateReviewPayload = ""; NotifyGooglePrivateReviewCommands();
        }, "Loading local private review-event metadata…");
    }
    [RelayCommand(CanExecute = nameof(CanReadGooglePrivatePayload))]
    private async Task ReadSelectedGooglePrivatePayloadAsync()
    {
        if (_googleCollection is null || SelectedGooglePublication is not { } p || ActiveQuestionnaire is not { } q || SelectedGooglePrivateReview is not { } review) return;
        await CollectionBusyAsync(async ct =>
        {
            var payload = await _googleCollection.GetPrivateResponseReviewAsync(q.WorkspaceId, p.Id, review.Id, ct);
            if (SelectedGooglePublication?.Id == p.Id && ActiveQuestionnaire?.Id == q.Id && SelectedGooglePrivateReview?.Id == review.Id)
                GooglePrivateReviewPayload = payload.OriginalPayloadJson;
        }, "Reading this researcher's retained incoming payload locally…");
    }
}
