using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Questionnaires;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>
/// Centrally managed Google Forms &amp; Sheets integration settings for researchers.
/// Exposes only account connection, live connection verification, reconnect, and disconnect actions —
/// never displays OAuth client credentials, secrets, or personal OAuth configuration forms.
/// </summary>
public sealed partial class SettingsViewModel
{
    private CancellationTokenSource? _googleSettingsCts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(GoogleStatusBadgeText),
        nameof(CanConnectGoogle),
        nameof(CanReconnectGoogle),
        nameof(CanTestGoogleConnection),
        nameof(CanDisconnectGoogle),
        nameof(IsGoogleUnavailable))]
    public partial GoogleIntegrationState GoogleState { get; set; } = GoogleIntegrationState.NotConnected;

    [ObservableProperty]
    public partial bool IsGoogleClientConfigured { get; set; }

    [ObservableProperty]
    public partial string? GoogleConnectedEmail { get; set; }

    [ObservableProperty]
    public partial string GoogleStatusMessage { get; set; } = "Checking Google integration availability…";

    [ObservableProperty]
    public partial string GooglePermissionsSummary { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string? GoogleTestResultSummary { get; set; }

    [ObservableProperty]
    public partial string? GoogleTestResultDetail { get; set; }

    [ObservableProperty]
    public partial bool IsGoogleBusy { get; set; }

    public string GoogleStatusBadgeText => GoogleOAuthOptions.GetDisplayLabel(GoogleState);
    public bool IsGoogleUnavailable => GoogleState == GoogleIntegrationState.IntegrationUnavailable;
    public bool CanConnectGoogle => IsGoogleClientConfigured && !IsGoogleBusy && GoogleState == GoogleIntegrationState.NotConnected;
    public bool CanReconnectGoogle => IsGoogleClientConfigured && !IsGoogleBusy &&
        GoogleState is GoogleIntegrationState.Connected or GoogleIntegrationState.ConnectionExpired or GoogleIntegrationState.AccessRevoked or GoogleIntegrationState.ConnectionFailed;
    public bool CanTestGoogleConnection => IsGoogleClientConfigured && !IsGoogleBusy &&
        GoogleState is GoogleIntegrationState.Connected or GoogleIntegrationState.ConnectionExpired or GoogleIntegrationState.ConnectionFailed;
    public bool CanDisconnectGoogle => !IsGoogleBusy &&
        GoogleState is GoogleIntegrationState.Connected or GoogleIntegrationState.ConnectionExpired or GoogleIntegrationState.AccessRevoked;

    private async Task LoadGoogleIntegrationStateAsync()
    {
        if (_googleOAuthService is null)
        {
            IsGoogleClientConfigured = false;
            GoogleState = GoogleIntegrationState.IntegrationUnavailable;
            GoogleStatusMessage = GoogleOAuthOptions.IntegrationUnavailableMessage;
            GoogleConnectedEmail = null;
            GooglePermissionsSummary = string.Empty;
            return;
        }

        try
        {
            var status = await _googleOAuthService.GetConnectionStatusAsync();
            ApplyGoogleStatus(status);
        }
        catch (Exception ex)
        {
            GoogleState = GoogleIntegrationState.ConnectionFailed;
            GoogleStatusMessage = "Could not determine Google connection status.";
            _logger?.LogWarning(ex, "Failed to load Google integration status in Settings");
        }
    }

    [RelayCommand]
    private async Task ConnectGoogleAccountAsync()
    {
        if (_googleOAuthService is null || IsGoogleBusy) return;
        _googleSettingsCts?.Cancel();
        _googleSettingsCts = new CancellationTokenSource();

        IsGoogleBusy = true;
        GoogleState = GoogleIntegrationState.Connecting;
        GoogleStatusMessage = "Complete Google sign-in in your browser…";
        GoogleTestResultSummary = null;
        GoogleTestResultDetail = null;

        try
        {
            var res = await _googleOAuthService.SignInAsync(GoogleScopeSelection.FormsAndSheets, _googleSettingsCts.Token);
            if (!res.Succeeded)
            {
                var current = await _googleOAuthService.GetConnectionStatusAsync();
                ApplyGoogleStatus(current);
                if (current.IsClientConfigured && !current.IsConnected)
                {
                    GoogleState = GoogleIntegrationState.ConnectionFailed;
                    GoogleStatusMessage = res.ErrorMessage ?? "Google sign-in did not complete.";
                }
                return;
            }

            await LoadGoogleIntegrationStateAsync();
            _notifications.ShowSuccess("Google connected",
                $"Connected {res.ConnectedEmail ?? "your Google account"} with read-only Forms & Sheets access.");
        }
        catch (Exception ex)
        {
            GoogleState = GoogleIntegrationState.ConnectionFailed;
            GoogleStatusMessage = "Google sign-in failed. Please try again.";
            _logger?.LogWarning(ex, "Google sign-in failed from Settings");
        }
        finally
        {
            IsGoogleBusy = false;
            NotifyGoogleCommandStates();
        }
    }

    [RelayCommand]
    private async Task TestGoogleConnectionAsync()
    {
        if (_googleOAuthService is null || IsGoogleBusy) return;
        _googleSettingsCts?.Cancel();
        _googleSettingsCts = new CancellationTokenSource();

        IsGoogleBusy = true;
        GoogleTestResultSummary = "Verifying live Google API connectivity…";
        GoogleTestResultDetail = null;

        try
        {
            var result = await _googleOAuthService.TestConnectionAsync(cancellationToken: _googleSettingsCts.Token);
            GoogleState = result.ResultingState;
            GoogleConnectedEmail = result.ConnectedEmail ?? GoogleConnectedEmail;
            GoogleTestResultSummary = result.SummaryMessage;
            GoogleTestResultDetail = result.DetailMessage;

            if (result.Succeeded)
            {
                GoogleStatusMessage = result.SummaryMessage;
                _notifications.ShowSuccess("Google connection verified", result.SummaryMessage);
            }
            else
            {
                GoogleStatusMessage = result.SummaryMessage;
                _notifications.ShowWarning("Google connection check", result.SummaryMessage);
            }
        }
        finally
        {
            IsGoogleBusy = false;
            NotifyGoogleCommandStates();
        }
    }

    [RelayCommand]
    private async Task DisconnectGoogleAccountAsync()
    {
        if (_googleOAuthService is null || IsGoogleBusy) return;
        IsGoogleBusy = true;
        try
        {
            await _googleOAuthService.DisconnectAndRevokeAsync();
            GoogleTestResultSummary = null;
            GoogleTestResultDetail = null;
            await LoadGoogleIntegrationStateAsync();
            _notifications.Show("Google disconnected",
                "Google access has been disconnected. Previously imported questionnaires and datasets remain safely stored offline.");
        }
        finally
        {
            IsGoogleBusy = false;
            NotifyGoogleCommandStates();
        }
    }

    [RelayCommand]
    private void OpenQuestionnairesWorkbench() => _navigationService.NavigateTo(AppRoutes.QuestionnairesData);

    private void ApplyGoogleStatus(GoogleConnectionStatusDto status)
    {
        IsGoogleClientConfigured = status.IsClientConfigured;
        GoogleState = status.State;
        GoogleConnectedEmail = status.ConnectedEmail;
        GoogleStatusMessage = status.StatusMessage ?? GoogleOAuthOptions.GetDisplayLabel(status.State);

        var perms = new List<string>();
        if (status.GrantedScopes.Contains(GoogleOAuthScopes.FormsBodyReadOnly, StringComparer.OrdinalIgnoreCase))
            perms.Add("Google Forms (read-only)");
        if (status.GrantedScopes.Contains(GoogleOAuthScopes.SpreadsheetsReadOnly, StringComparer.OrdinalIgnoreCase))
            perms.Add("Google Sheets (read-only)");

        GooglePermissionsSummary = perms.Count > 0 ? $"Permissions: {string.Join(" · ", perms)}" : string.Empty;
        NotifyGoogleCommandStates();
    }

    private void NotifyGoogleCommandStates()
    {
        OnPropertyChanged(nameof(GoogleStatusBadgeText));
        OnPropertyChanged(nameof(IsGoogleUnavailable));
        OnPropertyChanged(nameof(CanConnectGoogle));
        OnPropertyChanged(nameof(CanReconnectGoogle));
        OnPropertyChanged(nameof(CanTestGoogleConnection));
        OnPropertyChanged(nameof(CanDisconnectGoogle));
    }
}
