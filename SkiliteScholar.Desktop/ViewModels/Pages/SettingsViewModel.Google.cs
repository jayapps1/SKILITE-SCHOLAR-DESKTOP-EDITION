using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Questionnaires;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>
/// Centrally managed &amp; shared-backend Google Forms &amp; Sheets integration settings for researchers.
/// Exposes explicit Skilite Platform account linking, Google account connection, live connection
/// verification, reconnect, and disconnect actions — never displays OAuth client credentials,
/// secrets, or personal OAuth configuration forms.
/// </summary>
public sealed partial class SettingsViewModel
{
    private CancellationTokenSource? _googleSettingsCts;

    public event EventHandler? ClearPlatformPasswordBoxRequested;

    /// <summary>
    /// Transient password input populated from PasswordBox; cleared immediately after link attempt.
    /// </summary>
    public string PendingPlatformLinkPassword { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(GoogleStatusBadgeText),
        nameof(CanConnectGoogle),
        nameof(CanReconnectGoogle),
        nameof(CanTestGoogleConnection),
        nameof(CanDisconnectGoogle),
        nameof(IsGoogleUnavailable),
        nameof(IsGoogleBackendUnavailable),
        nameof(IsGoogleAccountLinkingRequired),
        nameof(ShowPlatformLinkForm),
        nameof(CanUnlinkPlatformAccount))]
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
    [NotifyPropertyChangedFor(
        nameof(CanConnectGoogle),
        nameof(CanReconnectGoogle),
        nameof(CanTestGoogleConnection),
        nameof(CanDisconnectGoogle),
        nameof(CanLinkPlatformAccount),
        nameof(CanUnlinkPlatformAccount))]
    public partial bool IsGoogleBusy { get; set; }

    // Phase 2B: Explicit Skilite Platform Account Linking (reuses Java backend Google OAuth)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowPlatformLinkForm), nameof(CanLinkPlatformAccount), nameof(CanUnlinkPlatformAccount))]
    public partial bool IsPlatformAccountLinked { get; set; }

    [ObservableProperty]
    public partial string? LinkedPlatformEmail { get; set; }

    [ObservableProperty]
    public partial string PlatformLinkEmail { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PlatformLinkTotpCode { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool PlatformLinkRequiresTotp { get; set; }

    [ObservableProperty]
    public partial string? PlatformLinkFeedbackMessage { get; set; }

    public string GoogleStatusBadgeText => GoogleOAuthOptions.GetDisplayLabel(GoogleState);
    public bool IsGoogleUnavailable => GoogleState == GoogleIntegrationState.IntegrationUnavailable;
    public bool IsGoogleBackendUnavailable => GoogleState == GoogleIntegrationState.BackendUnavailable;
    public bool IsGoogleAccountLinkingRequired => GoogleState == GoogleIntegrationState.AccountLinkingRequired;
    public bool ShowPlatformLinkForm => _javaPlatformLinkService is not null && !IsPlatformAccountLinked && IsGoogleAccountLinkingRequired;
    public bool CanLinkPlatformAccount => _javaPlatformLinkService is not null && !IsGoogleBusy && !IsPlatformAccountLinked && IsGoogleAccountLinkingRequired;
    public bool CanUnlinkPlatformAccount => _javaPlatformLinkService is not null && !IsGoogleBusy && IsPlatformAccountLinked;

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
            IsPlatformAccountLinked = false;
            LinkedPlatformEmail = null;
            return;
        }

        try
        {
            if (_javaPlatformLinkService is not null)
            {
                var linkStatus = await _javaPlatformLinkService.GetLinkStatusAsync();
                IsPlatformAccountLinked = linkStatus.IsLinked;
                LinkedPlatformEmail = linkStatus.LinkedEmail;
            }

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
    private async Task RefreshGoogleStatusAsync()
    {
        if (IsGoogleBusy) return;
        IsGoogleBusy = true;
        try
        {
            PlatformLinkFeedbackMessage = null;
            await LoadGoogleIntegrationStateAsync();
        }
        finally
        {
            IsGoogleBusy = false;
            NotifyGoogleCommandStates();
        }
    }

    [RelayCommand]
    private async Task LinkPlatformAccountAsync()
    {
        if (_javaPlatformLinkService is null || IsGoogleBusy) return;
        IsGoogleBusy = true;
        PlatformLinkFeedbackMessage = null;

        var password = PendingPlatformLinkPassword;
        PendingPlatformLinkPassword = string.Empty;
        ClearPlatformPasswordBoxRequested?.Invoke(this, EventArgs.Empty);

        try
        {
            var result = await _javaPlatformLinkService.LinkWithCredentialsAsync(
                PlatformLinkEmail,
                password,
                string.IsNullOrWhiteSpace(PlatformLinkTotpCode) ? null : PlatformLinkTotpCode);

            if (!result.Succeeded)
            {
                PlatformLinkRequiresTotp = result.RequiresTotpCode;
                PlatformLinkFeedbackMessage = result.ErrorMessage;
                return;
            }

            PlatformLinkRequiresTotp = false;
            PlatformLinkTotpCode = string.Empty;
            PlatformLinkFeedbackMessage = null;
            IsPlatformAccountLinked = true;
            LinkedPlatformEmail = result.LinkedEmail;

            await LoadGoogleIntegrationStateAsync();
            _notifications.ShowSuccess("Skilite Platform account linked",
                $"Linked {result.LinkedEmail ?? "your account"}. You can now connect Google Forms & Sheets.");
        }
        catch (Exception ex)
        {
            PlatformLinkFeedbackMessage = "Could not link your Skilite Platform account. Check your connection and try again.";
            _logger?.LogWarning(ex, "Skilite Platform account link failed");
        }
        finally
        {
            IsGoogleBusy = false;
            NotifyGoogleCommandStates();
        }
    }

    [RelayCommand]
    private async Task UnlinkPlatformAccountAsync()
    {
        if (_javaPlatformLinkService is null || IsGoogleBusy) return;
        IsGoogleBusy = true;
        try
        {
            await _javaPlatformLinkService.UnlinkAsync();
            IsPlatformAccountLinked = false;
            LinkedPlatformEmail = null;
            GoogleTestResultSummary = null;
            GoogleTestResultDetail = null;
            PlatformLinkFeedbackMessage = null;
            await LoadGoogleIntegrationStateAsync();
            _notifications.Show("Platform account unlinked",
                "Unlinked your Skilite Platform account. Your local TOTP profile and imported research datasets remain untouched.");
        }
        finally
        {
            IsGoogleBusy = false;
            NotifyGoogleCommandStates();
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
                if (current.IsClientConfigured && !current.IsConnected && current.State != GoogleIntegrationState.AccountLinkingRequired)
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
        OnPropertyChanged(nameof(IsGoogleBackendUnavailable));
        OnPropertyChanged(nameof(IsGoogleAccountLinkingRequired));
        OnPropertyChanged(nameof(ShowPlatformLinkForm));
        OnPropertyChanged(nameof(CanLinkPlatformAccount));
        OnPropertyChanged(nameof(CanUnlinkPlatformAccount));
        OnPropertyChanged(nameof(CanConnectGoogle));
        OnPropertyChanged(nameof(CanReconnectGoogle));
        OnPropertyChanged(nameof(CanTestGoogleConnection));
        OnPropertyChanged(nameof(CanDisconnectGoogle));
    }
}
