using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Questionnaires;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>
/// Centrally managed &amp; shared-backend Google Workspace (Forms &amp; Sheets) integration settings.
/// Exposes direct Google account connection, explicit Skilite Platform linking, live verification,
/// reconnect/disconnect actions, per-service authorization statuses, and a collapsible sanitized
/// diagnostics panel — never displays OAuth client secrets or personal OAuth configuration forms.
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
        nameof(IsGoogleConnected),
        nameof(IsGoogleDisconnected),
        nameof(CanConnectGoogle),
        nameof(CanReconnectGoogle),
        nameof(CanTestGoogleConnection),
        nameof(CanDisconnectGoogle),
        nameof(CanRetryGoogleConnection),
        nameof(IsGoogleUnavailable),
        nameof(IsGoogleBackendUnavailable),
        nameof(IsGoogleAccountLinkingRequired),
        nameof(ShowPlatformLinkForm),
        nameof(CanUnlinkPlatformAccount),
        nameof(GoogleFormsStatusText),
        nameof(GoogleSheetsStatusText))]
    public partial GoogleIntegrationState GoogleState { get; set; } = GoogleIntegrationState.NotConnected;

    [ObservableProperty]
    public partial bool IsGoogleClientConfigured { get; set; }

    [ObservableProperty]
    public partial string? GoogleConnectedEmail { get; set; }

    [ObservableProperty]
    public partial string? GoogleConnectedDisplayName { get; set; }

    [ObservableProperty]
    public partial string GoogleStatusMessage { get; set; } = "Checking Google integration availability…";

    [ObservableProperty]
    public partial string GooglePermissionsSummary { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GoogleFormsStatusText))]
    public partial bool IsGoogleFormsAuthorized { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GoogleSheetsStatusText))]
    public partial bool IsGoogleSheetsAuthorized { get; set; }

    [ObservableProperty]
    public partial DateTime? GoogleLastVerifiedUtc { get; set; }

    [ObservableProperty]
    public partial string GoogleLastVerifiedText { get; set; } = "Not verified yet";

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
        nameof(CanRetryGoogleConnection),
        nameof(CanLinkPlatformAccount),
        nameof(CanUnlinkPlatformAccount),
        nameof(CanRefreshGoogleStatus))]
    public partial bool IsGoogleBusy { get; set; }

    // Collapsible Connection Diagnostics (strictly secret-free)
    [ObservableProperty]
    public partial GoogleConnectionDiagnosticsDto? GoogleDiagnostics { get; set; }

    public string DiagnosticConnectionMode => GoogleDiagnostics?.ConnectionMode ?? "Shared Java Platform Backend";
    public string DiagnosticBackendAddress => GoogleDiagnostics?.ConfiguredBackendAddress ?? JavaIntegrationBackendOptions.DefaultLocalDevelopmentUrl;
    public string DiagnosticBackendReachability => GoogleDiagnostics is null ? "Not checked yet" : (GoogleDiagnostics.IsBackendReachable ? "Reachable" : "Unreachable");
    public string DiagnosticEndpointAvailability => GoogleDiagnostics is null ? "Not checked yet" : (GoogleDiagnostics.IsIntegrationEndpointAvailable ? "Available" : "Unavailable");
    public string DiagnosticOAuthConfigStatus => GoogleDiagnostics is null ? "Not checked yet" : (GoogleDiagnostics.IsOAuthConfigured ? "Configured on backend" : "Not configured");
    public string DiagnosticLastAttemptText => GoogleDiagnostics?.LastAttemptUtc.HasValue == true
        ? GoogleDiagnostics.LastAttemptUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
        : "Not attempted yet";
    public string DiagnosticSanitizedError => string.IsNullOrWhiteSpace(GoogleDiagnostics?.SanitizedErrorDescription)
        ? "None"
        : GoogleConnectionDiagnosticsDto.SanitizeText(GoogleDiagnostics.SanitizedErrorDescription);
    public string DiagnosticRecoveryAction => GoogleDiagnostics?.RecommendedRecoveryAction
        ?? "Click Refresh Status to verify backend and Google integration availability.";

    // Explicit Skilite Platform Account Linking (reuses shared Java backend Google OAuth)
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
    public bool IsGoogleConnected => GoogleState == GoogleIntegrationState.Connected;
    public bool IsGoogleDisconnected => !IsGoogleConnected;
    public bool IsGoogleUnavailable => GoogleState == GoogleIntegrationState.IntegrationUnavailable;
    public bool IsGoogleBackendUnavailable => GoogleState is GoogleIntegrationState.BackendUnavailable or GoogleIntegrationState.IntegrationEndpointUnavailable or GoogleIntegrationState.NetworkError;
    public bool IsGoogleAccountLinkingRequired => GoogleState == GoogleIntegrationState.AccountLinkingRequired;
    public bool ShowPlatformLinkForm => _javaPlatformLinkService is not null && !IsPlatformAccountLinked && IsGoogleAccountLinkingRequired;
    public bool CanLinkPlatformAccount => _javaPlatformLinkService is not null && !IsGoogleBusy && !IsPlatformAccountLinked && IsGoogleAccountLinkingRequired;
    public bool CanUnlinkPlatformAccount => _javaPlatformLinkService is not null && !IsGoogleBusy && IsPlatformAccountLinked;
    public bool CanRefreshGoogleStatus => !IsGoogleBusy;
    public bool CanRetryGoogleConnection => !IsGoogleBusy &&
        GoogleState is GoogleIntegrationState.BackendUnavailable or GoogleIntegrationState.IntegrationEndpointUnavailable or GoogleIntegrationState.NetworkError or GoogleIntegrationState.ConnectionFailed;

    public bool CanConnectGoogle => IsGoogleClientConfigured && !IsGoogleBusy && GoogleState == GoogleIntegrationState.NotConnected;
    public bool CanReconnectGoogle => IsGoogleClientConfigured && !IsGoogleBusy &&
        GoogleState is GoogleIntegrationState.Connected or GoogleIntegrationState.ConnectionExpired or GoogleIntegrationState.AccessRevoked or GoogleIntegrationState.InsufficientPermissions or GoogleIntegrationState.ConnectionFailed;
    public bool CanTestGoogleConnection => IsGoogleClientConfigured && !IsGoogleBusy &&
        GoogleState is GoogleIntegrationState.Connected or GoogleIntegrationState.ConnectionExpired or GoogleIntegrationState.InsufficientPermissions or GoogleIntegrationState.ConnectionFailed;
    public bool CanDisconnectGoogle => !IsGoogleBusy &&
        GoogleState is GoogleIntegrationState.Connected or GoogleIntegrationState.ConnectionExpired or GoogleIntegrationState.AccessRevoked or GoogleIntegrationState.InsufficientPermissions;

    public string GoogleFormsStatusText => IsGoogleFormsAuthorized ? "Authorized (Read-only)" : "Not authorized";
    public string GoogleSheetsStatusText => IsGoogleSheetsAuthorized ? "Authorized (Read-only)" : "Not authorized";

    private async Task LoadGoogleIntegrationStateAsync()
    {
        if (_googleOAuthService is null)
        {
            IsGoogleClientConfigured = false;
            GoogleState = GoogleIntegrationState.IntegrationUnavailable;
            GoogleStatusMessage = GoogleOAuthOptions.IntegrationUnavailableMessage;
            GoogleConnectedEmail = null;
            GoogleConnectedDisplayName = null;
            IsGoogleFormsAuthorized = false;
            IsGoogleSheetsAuthorized = false;
            GooglePermissionsSummary = string.Empty;
            IsPlatformAccountLinked = false;
            LinkedPlatformEmail = null;
            NotifyGoogleCommandStates();
            return;
        }

        try
        {
            if (_javaPlatformLinkService is not null)
            {
                var linkStatus = await _javaPlatformLinkService.GetLinkStatusAsync();
                IsPlatformAccountLinked = linkStatus.IsLinked;
                LinkedPlatformEmail = linkStatus.LinkedEmail;
                if (linkStatus.Diagnostics is not null)
                {
                    GoogleDiagnostics = linkStatus.Diagnostics;
                }
            }

            var status = await _googleOAuthService.GetConnectionStatusAsync();
            ApplyGoogleStatus(status);
        }
        catch (Exception ex)
        {
            GoogleState = GoogleIntegrationState.ConnectionFailed;
            GoogleStatusMessage = "Could not determine Google connection status. Previously imported datasets remain available offline.";
            _logger?.LogWarning(ex, "Failed to load Google integration status in Settings");
            NotifyGoogleCommandStates();
        }
    }

    [RelayCommand]
    private async Task RefreshGoogleStatusAsync()
    {
        if (IsGoogleBusy) return;
        IsGoogleBusy = true;
        GoogleStatusMessage = "Checking backend and Google connection status…";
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
                $"Linked {result.LinkedEmail ?? "your account"}. Click Connect Google Account to authorise Forms & Sheets.");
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
            GoogleLastVerifiedUtc = null;
            GoogleLastVerifiedText = "Not verified yet";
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
        GoogleState = GoogleIntegrationState.AwaitingGoogleAuthorization;
        GoogleStatusMessage = "Awaiting Google authorization in your browser… Return here after granting read-only permissions.";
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
                    GoogleStatusMessage = res.ErrorMessage ?? "Google authorization did not complete.";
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
            GoogleStatusMessage = "Google authorization failed. Please try again.";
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
        var priorState = GoogleState;
        GoogleState = GoogleIntegrationState.VerificationInProgress;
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
                GoogleLastVerifiedUtc = result.TestedUtc;
                GoogleLastVerifiedText = result.TestedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
                GoogleStatusMessage = result.SummaryMessage;
                _notifications.ShowSuccess("Google connection verified", result.SummaryMessage);
            }
            else
            {
                GoogleStatusMessage = result.SummaryMessage;
                _notifications.ShowWarning("Google connection check", result.SummaryMessage);
            }
        }
        catch (Exception ex)
        {
            GoogleState = priorState;
            GoogleTestResultSummary = "Verification failed unexpectedly.";
            _logger?.LogWarning(ex, "Google connection verification threw an exception");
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
            GoogleLastVerifiedUtc = null;
            GoogleLastVerifiedText = "Not verified yet";
            GoogleTestResultSummary = null;
            GoogleTestResultDetail = null;
            await LoadGoogleIntegrationStateAsync();
            _notifications.Show("Google disconnected",
                "Local Google tokens were removed and remote revocation was requested. If Google was unreachable, review app access in your Google account. Previously imported questionnaires and datasets remain available offline.");
        }
        finally
        {
            IsGoogleBusy = false;
            NotifyGoogleCommandStates();
        }
    }

    [RelayCommand]
    private void CopyGoogleDiagnostics()
    {
        var diag = GoogleDiagnostics ?? new GoogleConnectionDiagnosticsDto(
            DiagnosticConnectionMode,
            DiagnosticBackendAddress,
            !IsGoogleBackendUnavailable,
            GoogleState != GoogleIntegrationState.IntegrationEndpointUnavailable,
            IsGoogleClientConfigured,
            null,
            null,
            GoogleState is GoogleIntegrationState.Connected or GoogleIntegrationState.NotConnected ? null : GoogleStatusMessage,
            DiagnosticRecoveryAction);

        var report = diag.BuildRedactedDiagnosticReport(GoogleState, GoogleLastVerifiedUtc);
        try
        {
            Clipboard.SetText(report);
            _notifications.ShowSuccess("Diagnostics copied",
                "Copied redacted Google integration diagnostics to clipboard (no tokens or secrets included).");
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Could not copy Google diagnostics to clipboard");
            _notifications.ShowWarning("Clipboard unavailable", "Could not access the system clipboard. Please try again.");
        }
    }

    [RelayCommand]
    private void OpenQuestionnairesWorkbench() => _navigationService.NavigateTo(AppRoutes.QuestionnairesData);

    private void ApplyGoogleStatus(GoogleConnectionStatusDto status)
    {
        IsGoogleClientConfigured = status.IsClientConfigured;
        GoogleState = status.State;
        GoogleConnectedEmail = status.ConnectedEmail;
        GoogleConnectedDisplayName = status.ConnectedDisplayName;
        IsGoogleFormsAuthorized = status.IsFormsAuthorized;
        IsGoogleSheetsAuthorized = status.IsSheetsAuthorized;
        GoogleStatusMessage = status.StatusMessage ?? GoogleOAuthOptions.GetDisplayLabel(status.State);
        if (status.Diagnostics is not null)
        {
            GoogleDiagnostics = status.Diagnostics;
        }

        var perms = new List<string>();
        if (status.IsFormsAuthorized) perms.Add("Google Forms (read-only)");
        if (status.IsSheetsAuthorized) perms.Add("Google Sheets (read-only)");
        if (status.IsConnected && status.GrantedScopes.Contains(GoogleOAuthScopes.DriveFile, StringComparer.Ordinal))
            perms.Add("App-authorized files: create Forms/Sheets and publish approved questionnaires");
        GooglePermissionsSummary = perms.Count > 0 ? $"Permissions: {string.Join(" · ", perms)}" : string.Empty;

        NotifyGoogleCommandStates();
    }

    private void NotifyGoogleCommandStates()
    {
        OnPropertyChanged(nameof(GoogleStatusBadgeText));
        OnPropertyChanged(nameof(IsGoogleConnected));
        OnPropertyChanged(nameof(IsGoogleDisconnected));
        OnPropertyChanged(nameof(IsGoogleUnavailable));
        OnPropertyChanged(nameof(IsGoogleBackendUnavailable));
        OnPropertyChanged(nameof(IsGoogleAccountLinkingRequired));
        OnPropertyChanged(nameof(ShowPlatformLinkForm));
        OnPropertyChanged(nameof(CanLinkPlatformAccount));
        OnPropertyChanged(nameof(CanUnlinkPlatformAccount));
        OnPropertyChanged(nameof(CanRefreshGoogleStatus));
        OnPropertyChanged(nameof(CanRetryGoogleConnection));
        OnPropertyChanged(nameof(CanConnectGoogle));
        OnPropertyChanged(nameof(CanReconnectGoogle));
        OnPropertyChanged(nameof(CanTestGoogleConnection));
        OnPropertyChanged(nameof(CanDisconnectGoogle));
        OnPropertyChanged(nameof(GoogleFormsStatusText));
        OnPropertyChanged(nameof(GoogleSheetsStatusText));
        OnPropertyChanged(nameof(DiagnosticConnectionMode));
        OnPropertyChanged(nameof(DiagnosticBackendAddress));
        OnPropertyChanged(nameof(DiagnosticBackendReachability));
        OnPropertyChanged(nameof(DiagnosticEndpointAvailability));
        OnPropertyChanged(nameof(DiagnosticOAuthConfigStatus));
        OnPropertyChanged(nameof(DiagnosticLastAttemptText));
        OnPropertyChanged(nameof(DiagnosticSanitizedError));
        OnPropertyChanged(nameof(DiagnosticRecoveryAction));
    }
}
