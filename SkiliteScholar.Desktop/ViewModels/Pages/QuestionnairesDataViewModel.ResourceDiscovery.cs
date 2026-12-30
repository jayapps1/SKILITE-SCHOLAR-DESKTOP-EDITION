using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.Questionnaires;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class QuestionnairesDataViewModel
{
    private CancellationTokenSource? _resourceDiscoveryCancellation;
    public ObservableCollection<GoogleResourceChoice> GoogleFormChoices { get; } = [];
    public ObservableCollection<GoogleResourceChoice> GoogleSheetChoices { get; } = [];
    [ObservableProperty] public partial GoogleResourceChoice? SelectedGoogleFormChoice { get; set; }
    [ObservableProperty] public partial GoogleResourceChoice? SelectedGoogleSheetChoice { get; set; }
    [ObservableProperty] public partial string GoogleResourceDiscoveryMessage { get; set; } = "Paste a link, or find files already available to this app.";

    partial void OnSelectedGoogleFormChoiceChanged(GoogleResourceChoice? value)
    {
        if (value is not null && GoogleFormChoices.Contains(value))
        {
            PendingGoogleFormPreview = null;
            GoogleFormUrlInput = value.ImportLink;
        }
    }
    partial void OnSelectedGoogleSheetChoiceChanged(GoogleResourceChoice? value)
    {
        if (value is not null && GoogleSheetChoices.Contains(value))
        {
            PendingGoogleSheetPreview = null;
            GoogleSheetUrlInput = value.ImportLink;
        }
    }
    [RelayCommand] private Task FindGoogleFormsAsync() => FindGoogleResourcesAsync(GoogleResourceKind.Form);
    [RelayCommand] private Task FindGoogleSheetsAsync() => FindGoogleResourcesAsync(GoogleResourceKind.Spreadsheet);
    [RelayCommand] private void CancelGoogleResourceDiscovery() => _resourceDiscoveryCancellation?.Cancel();

    private async Task FindGoogleResourcesAsync(GoogleResourceKind kind)
    {
        if (IsBusy) return;
        ResetGoogleResourceDiscovery();
        if (_resourceDiscovery is not { } discovery || _loadedWorkspaceId is not { } workspace)
        {
            GoogleResourceDiscoveryMessage = "Paste the Form editor link or spreadsheet link for this connection.";
            return;
        }
        var owner = _managerWorkspaceOwner;
        using var cancellation = new CancellationTokenSource();
        _resourceDiscoveryCancellation = cancellation;
        await RunBusyAsync(async () =>
        {
            try
            {
                var result = await discovery.FindResourcesAsync(workspace, kind, cancellation.Token);
                if (cancellation.IsCancellationRequested || !IsManagerContextCurrent(workspace, owner)) return;
                var target = kind == GoogleResourceKind.Form ? GoogleFormChoices : GoogleSheetChoices;
                foreach (var resource in result.Resources) target.Add(resource);
                GoogleResourceDiscoveryMessage = result.Message;
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                if (IsManagerContextCurrent(workspace, owner)) GoogleResourceDiscoveryMessage = "Resource search cancelled. You can still paste a link.";
            }
            finally { if (ReferenceEquals(_resourceDiscoveryCancellation, cancellation)) _resourceDiscoveryCancellation = null; }
        }, "Finding files available to this app…", "Could not list Google resources. You can still paste a link and preview it.", _logger);
    }

    private void ResetGoogleResourceDiscovery()
    {
        _resourceDiscoveryCancellation?.Cancel();
        SelectedGoogleFormChoice = null; SelectedGoogleSheetChoice = null;
        GoogleFormChoices.Clear(); GoogleSheetChoices.Clear();
        GoogleResourceDiscoveryMessage = "Paste a link, or find files already available to this app.";
    }
}
