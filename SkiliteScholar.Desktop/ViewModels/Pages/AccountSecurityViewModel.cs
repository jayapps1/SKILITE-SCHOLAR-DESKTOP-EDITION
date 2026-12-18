using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Domain.Auth;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed record InactivityLockOption(int Minutes, string Label);

public sealed partial class AccountSecurityViewModel : PageViewModel, IDisposable
{
    private readonly IAuthenticationService _authService;
    private readonly ITotpEnrollmentService _enrollmentService;
    private readonly ISessionService _sessionService;
    private readonly IAccountLockService _lockService;
    private readonly IResearcherPreferencesService _preferencesService;
    private readonly ICurrentUserContext _currentUser;
    private readonly IDialogService _dialogService;
    private readonly INotificationService _notifications;
    private readonly ILogger<AccountSecurityViewModel> _logger;

    private PendingEnrollmentView? _replacementEnrollment;
    private bool _isLoading;

    public AccountSecurityViewModel(
        IAuthenticationService authService,
        ITotpEnrollmentService enrollmentService,
        ISessionService sessionService,
        IAccountLockService lockService,
        IResearcherPreferencesService preferencesService,
        ICurrentUserContext currentUser,
        IDialogService dialogService,
        INotificationService notifications,
        ILogger<AccountSecurityViewModel> logger)
        : base(AppRoutes.AccountSecurity)
    {
        _authService = authService;
        _enrollmentService = enrollmentService;
        _sessionService = sessionService;
        _lockService = lockService;
        _preferencesService = preferencesService;
        _currentUser = currentUser;
        _dialogService = dialogService;
        _notifications = notifications;
        _logger = logger;

        Countries = CountryDialCodeCatalog.All;
        SelectedCountry = CountryDialCodeCatalog.Ghana;
        InactivityOptions =
        [
            new(5, "5 minutes"),
            new(10, "10 minutes"),
            new(15, "15 minutes (recommended)"),
            new(30, "30 minutes"),
            new(60, "60 minutes"),
            new(0, "Disabled")
        ];
    }

    public IReadOnlyList<CountryDialCodeInfo> Countries { get; }

    public IReadOnlyList<InactivityLockOption> InactivityOptions { get; }

    public ObservableCollection<SessionSummary> ActiveSessions { get; } = [];

    public ObservableCollection<SecurityActivityItem> RecentActivity { get; } = [];

    public ObservableCollection<string> NewlyGeneratedRecoveryCodes { get; } = [];

    [ObservableProperty]
    public partial string CurrentPhoneNumber { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AuthenticatorStatusText { get; set; } = "Active";

    [ObservableProperty]
    public partial int RemainingRecoveryCodes { get; set; }

    [ObservableProperty]
    public partial InactivityLockOption? SelectedInactivityOption { get; set; }

    // Replace authenticator flow
    [ObservableProperty]
    public partial bool IsReplacingAuthenticator { get; set; }

    [ObservableProperty]
    public partial BitmapImage? ReplacementQrImage { get; set; }

    [ObservableProperty]
    public partial string ReplacementManualKey { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ReplaceCurrentTotpInput { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ReplaceNewTotpInput { get; set; } = string.Empty;

    // Regenerate recovery codes flow
    [ObservableProperty]
    public partial string RegenerateTotpInput { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ShowGeneratedRecoveryCodes { get; set; }

    // Change phone number flow
    [ObservableProperty]
    public partial CountryDialCodeInfo SelectedCountry { get; set; }

    [ObservableProperty]
    public partial string NewPhoneInput { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ChangePhoneTotpInput { get; set; } = string.Empty;

    // Delete local account flow
    [ObservableProperty]
    public partial string DeleteAccountTotpInput { get; set; } = string.Empty;

    protected override Task OnNavigatedToAsync() => LoadOverviewAsync();

    partial void OnSelectedInactivityOptionChanged(InactivityLockOption? value)
    {
        if (_isLoading || value is null)
        {
            return;
        }

        _ = SaveInactivityOptionAsync(value.Minutes);
    }

    [RelayCommand]
    private async Task LockNowAsync()
    {
        await _lockService.LockAsync("Manual lock from Account and Security");
    }

    [RelayCommand]
    private void StartReplaceAuthenticator()
    {
        if (!_currentUser.ResearcherId.HasValue || string.IsNullOrWhiteSpace(_currentUser.NormalizedPhoneNumber))
        {
            return;
        }

        DiscardReplacementEnrollment();
        _replacementEnrollment = _enrollmentService.StartReplacementEnrollment(
            _currentUser.ResearcherId.Value,
            _currentUser.NormalizedPhoneNumber,
            isRecoverySession: false);

        ReplacementManualKey = _replacementEnrollment.ManualSetupKey;
        ReplacementQrImage = LoadBitmap(_replacementEnrollment.QrCodePng);
        ReplaceCurrentTotpInput = string.Empty;
        ReplaceNewTotpInput = string.Empty;
        IsReplacingAuthenticator = true;
    }

    [RelayCommand]
    private void CancelReplaceAuthenticator()
    {
        DiscardReplacementEnrollment();
        IsReplacingAuthenticator = false;
    }

    [RelayCommand]
    private async Task CompleteReplaceAuthenticatorAsync()
    {
        if (_replacementEnrollment is null)
        {
            return;
        }

        AuthenticatorReplacementResult? result = null;
        var enrollmentId = _replacementEnrollment.EnrollmentId;

        await RunBusyAsync(async () =>
        {
            result = await _authService.CompleteAuthenticatorReplacementAsync(enrollmentId, ReplaceCurrentTotpInput, ReplaceNewTotpInput);
        }, "Replacing authenticator…", "Authenticator could not be replaced.", _logger);

        if (result is null)
        {
            return;
        }

        if (!result.Succeeded)
        {
            _notifications.ShowWarning("Authenticator replacement failed", result.ErrorMessage ?? string.Empty);
            return;
        }

        _replacementEnrollment = null;
        IsReplacingAuthenticator = false;
        ReplacementQrImage = null;
        ReplacementManualKey = string.Empty;
        _notifications.ShowSuccess("Authenticator replaced", "Your new authenticator is active and previous sessions have been revoked.");
        await LoadOverviewAsync();
    }

    [RelayCommand]
    private async Task RegenerateRecoveryCodesAsync()
    {
        var confirmed = await _dialogService.ConfirmAsync(
            "Regenerate recovery codes?",
            "All existing unused recovery codes will immediately stop working and 10 new single-use codes will be generated.",
            "Regenerate");

        if (!confirmed)
        {
            return;
        }

        RegenerateRecoveryCodesResult? result = null;
        await RunBusyAsync(async () =>
        {
            result = await _authService.RegenerateRecoveryCodesAsync(RegenerateTotpInput);
        }, "Regenerating recovery codes…", "Could not regenerate recovery codes.", _logger);

        RegenerateTotpInput = string.Empty;

        if (result is null)
        {
            return;
        }

        if (!result.Succeeded)
        {
            _notifications.ShowWarning("Verification failed", result.ErrorMessage ?? string.Empty);
            return;
        }

        NewlyGeneratedRecoveryCodes.Clear();
        foreach (var code in result.RecoveryCodes)
        {
            NewlyGeneratedRecoveryCodes.Add(code);
        }

        ShowGeneratedRecoveryCodes = true;
        _notifications.ShowSuccess("Recovery codes regenerated", "Save your 10 new single-use recovery codes now.");
        await LoadOverviewAsync();
    }

    [RelayCommand]
    private void CopyGeneratedRecoveryCodes()
    {
        if (NewlyGeneratedRecoveryCodes.Count == 0)
        {
            return;
        }

        Clipboard.SetText(string.Join("\r\n", NewlyGeneratedRecoveryCodes));
        _notifications.ShowSuccess("Copied", "New recovery codes copied to clipboard.");
    }

    [RelayCommand]
    private void SaveGeneratedRecoveryCodes()
    {
        if (NewlyGeneratedRecoveryCodes.Count == 0)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Save Skilite Scholar Recovery Codes",
            FileName = "skilite-scholar-recovery-codes.txt",
            Filter = "Text files (*.txt)|*.txt"
        };

        if (dialog.ShowDialog() == true)
        {
            File.WriteAllLines(dialog.FileName, NewlyGeneratedRecoveryCodes);
            _notifications.ShowSuccess("Saved", "Recovery codes written to the selected file.");
        }
    }

    [RelayCommand]
    private async Task RevokeSessionAsync(Guid sessionId)
    {
        await RunBusyAsync(() => _sessionService.RevokeSessionAsync(sessionId),
            "Revoking session…", "Could not revoke session.", _logger);
        await LoadOverviewAsync();
    }

    [RelayCommand]
    private async Task ChangePhoneNumberAsync()
    {
        AuthActionResult? result = null;
        await RunBusyAsync(async () =>
        {
            result = await _authService.ChangePhoneNumberAsync(SelectedCountry.IsoCode, NewPhoneInput, ChangePhoneTotpInput);
        }, "Updating phone number…", "Could not update phone number.", _logger);

        ChangePhoneTotpInput = string.Empty;
        if (result is null)
        {
            return;
        }

        if (!result.Succeeded)
        {
            _notifications.ShowWarning("Phone number not changed", result.ErrorMessage ?? string.Empty);
            return;
        }

        NewPhoneInput = string.Empty;
        _notifications.ShowSuccess("Phone number updated", "Your local account identifier has been updated.");
        await LoadOverviewAsync();
    }

    [RelayCommand]
    private async Task DeleteLocalAccountAsync()
    {
        var confirmed = await _dialogService.ConfirmAsync(
            "Delete this local researcher account?",
            "This permanently removes your profile, TOTP credentials, recovery codes, sessions and researcher-specific cache. Other local accounts and shared application data are not affected.",
            "Delete Local Account",
            isDestructive: true);

        if (!confirmed)
        {
            return;
        }

        AuthActionResult? result = null;
        await RunBusyAsync(async () =>
        {
            result = await _authService.DeleteAccountAsync(DeleteAccountTotpInput);
        }, "Deleting local account…", "Could not delete local account.", _logger);

        DeleteAccountTotpInput = string.Empty;
        if (result is not null && !result.Succeeded)
        {
            _notifications.ShowWarning("Account deletion failed", result.ErrorMessage ?? string.Empty);
        }
    }

    public void Dispose() => DiscardReplacementEnrollment();

    private async Task LoadOverviewAsync()
    {
        _isLoading = true;
        try
        {
            await RunBusyAsync(async () =>
            {
                var overview = await _authService.GetSecurityOverviewAsync();
                CurrentPhoneNumber = overview.NormalizedPhoneNumber;
                AuthenticatorStatusText = $"Active (Credential v{overview.ActiveCredentialVersion} · enrolled {overview.CredentialCreatedUtc.ToLocalTime():yyyy-MM-dd})";
                RemainingRecoveryCodes = overview.RemainingRecoveryCodes;
                SelectedInactivityOption = InactivityOptions.FirstOrDefault(o => o.Minutes == overview.InactivityLockMinutes)
                    ?? InactivityOptions.First(o => o.Minutes == ResearcherPreferences.DefaultInactivityLockMinutes);

                ActiveSessions.Clear();
                foreach (var session in overview.ActiveSessions)
                {
                    ActiveSessions.Add(session);
                }

                RecentActivity.Clear();
                foreach (var item in overview.RecentActivity)
                {
                    RecentActivity.Add(item);
                }
            }, "Loading security overview…", "Could not load account security details.", _logger);
        }
        finally
        {
            _isLoading = false;
        }
    }

    private async Task SaveInactivityOptionAsync(int minutes)
    {
        try
        {
            await _preferencesService.UpdateInactivityLockMinutesAsync(minutes);
            _notifications.ShowSuccess("Inactivity lock updated",
                minutes == 0 ? "Automatic inactivity locking disabled." : $"Application will lock after {minutes} minutes of inactivity.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save inactivity lock setting");
            _notifications.ShowError("Setting not saved", "Could not save inactivity lock preference.");
        }
    }

    private void DiscardReplacementEnrollment()
    {
        if (_replacementEnrollment is not null)
        {
            _enrollmentService.DiscardEnrollment(_replacementEnrollment.EnrollmentId);
            _replacementEnrollment = null;
        }
    }

    private static BitmapImage LoadBitmap(byte[] pngBytes)
    {
        using var ms = new MemoryStream(pngBytes);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }
}
