using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using SkiliteScholar.Application.About;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Settings;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Domain.Settings;

namespace SkiliteScholar.Desktop.ViewModels.Auth;

public enum AuthMode
{
    Login,
    RegisterStep1,
    RegisterStep2,
    RegisterStep3,
    RecoveryStep1,
    RecoveryStep2,
    RecoveryStep3,
    Help
}

public sealed partial class AuthWindowViewModel : ViewModelBase, IDisposable
{
    private readonly IAuthenticationService _authService;
    private readonly ITotpEnrollmentService _enrollmentService;
    private readonly ISettingsService _settingsService;
    private readonly IThemeService _themeService;
    private readonly ILogger<AuthWindowViewModel> _logger;
    private readonly ICurrentUserContext? _currentUser;
    private readonly IGuestWorkspaceTransferService? _guestTransfer;

    private PendingEnrollmentView? _activeEnrollment;
    private AuthMode _modeBeforeHelp = AuthMode.Login;
    private bool _disposed;

    public AuthWindowViewModel(
        IAuthenticationService authService,
        ITotpEnrollmentService enrollmentService,
        ISettingsService settingsService,
        IThemeService themeService,
        ApplicationInfo applicationInfo,
        ILogger<AuthWindowViewModel> logger,
        ICurrentUserContext? currentUser = null,
        IGuestWorkspaceTransferService? guestTransfer = null)
    {
        _authService = authService;
        _enrollmentService = enrollmentService;
        _settingsService = settingsService;
        _themeService = themeService;
        _logger = logger;
        _currentUser = currentUser;
        _guestTransfer = guestTransfer;
        ApplicationInfo = applicationInfo;

        Countries = CountryDialCodeCatalog.All;
        SelectedCountry = CountryDialCodeCatalog.Ghana;
        _themeService.ThemeChanged += OnThemeChanged;
    }

    public ApplicationInfo ApplicationInfo { get; }

    public IReadOnlyList<CountryDialCodeInfo> Countries { get; }

    public ObservableCollection<string> RecoveryCodes { get; } = [];

    public event EventHandler? AuthenticationSucceeded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(IsLoginMode), nameof(IsRegisterStep1), nameof(IsRegisterStep2), nameof(IsRegisterStep3),
        nameof(IsRecoveryStep1), nameof(IsRecoveryStep2), nameof(IsRecoveryStep3), nameof(IsHelpMode),
        nameof(HeaderTitle), nameof(HeaderSubtitle))]
    public partial AuthMode CurrentMode { get; set; } = AuthMode.Login;

    public bool IsLoginMode => CurrentMode == AuthMode.Login;
    public bool IsRegisterStep1 => CurrentMode == AuthMode.RegisterStep1;
    public bool IsRegisterStep2 => CurrentMode == AuthMode.RegisterStep2;
    public bool IsRegisterStep3 => CurrentMode == AuthMode.RegisterStep3;
    public bool IsRecoveryStep1 => CurrentMode == AuthMode.RecoveryStep1;
    public bool IsRecoveryStep2 => CurrentMode == AuthMode.RecoveryStep2;
    public bool IsRecoveryStep3 => CurrentMode == AuthMode.RecoveryStep3;
    public bool IsHelpMode => CurrentMode == AuthMode.Help;

    public string HeaderTitle => CurrentMode switch
    {
        AuthMode.Login => "Sign in to Skilite Scholar",
        AuthMode.RegisterStep1 => "Create Local Account (Step 1 of 3)",
        AuthMode.RegisterStep2 => "Set Up Authenticator (Step 2 of 3)",
        AuthMode.RegisterStep3 => "Save Recovery Codes (Step 3 of 3)",
        AuthMode.RecoveryStep1 => "Lost Access to Authenticator",
        AuthMode.RecoveryStep2 => "Set Up Replacement Authenticator",
        AuthMode.RecoveryStep3 => "Save New Recovery Codes",
        AuthMode.Help => "Authentication Help & Privacy",
        _ => "Skilite Scholar"
    };

    public string HeaderSubtitle => CurrentMode switch
    {
        AuthMode.Login => "Passwordless local sign-in using your phone number and 6-digit authenticator code.",
        AuthMode.RegisterStep1 => "Enter your phone number as your local account identifier. No SMS is sent.",
        AuthMode.RegisterStep2 => "Scan the QR code locally with Google Authenticator, Microsoft Authenticator, or 2FAS.",
        AuthMode.RegisterStep3 => "Store these 10 single-use recovery codes securely and separately from your authenticator.",
        AuthMode.RecoveryStep1 => "Verify your phone number and an unused single-use recovery code to replace your authenticator.",
        AuthMode.RecoveryStep2 => "Scan the new QR code and enter a fresh 6-digit code to replace your previous authenticator.",
        AuthMode.RecoveryStep3 => "Your previous recovery codes have been invalidated. Save these replacement codes now.",
        AuthMode.Help => "Offline guidance for passwordless local authentication and recovery.",
        _ => string.Empty
    };

    public string VersionText => $"Version {ApplicationInfo.Version}";

    public string ThemeToggleGlyph => _themeService.EffectiveTheme == EffectiveTheme.Dark ? Services.Glyphs.Sun : Services.Glyphs.Moon;

    public string ThemeToggleToolTip => _themeService.EffectiveTheme == EffectiveTheme.Dark
        ? "Switch to Light theme"
        : "Switch to Dark theme";

    [ObservableProperty]
    public partial CountryDialCodeInfo SelectedCountry { get; set; }

    [ObservableProperty]
    public partial string PhoneNumberInput { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TotpCodeInput { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string RecoveryCodeInput { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool RememberDevice { get; set; }

    [ObservableProperty]
    public partial string NormalizedPhoneDisplay { get; set; } = string.Empty;

    [ObservableProperty]
    public partial BitmapImage? QrCodeImage { get; set; }

    [ObservableProperty]
    public partial string ManualSetupKey { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ShowManualKey { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FinishRegistrationCommand), nameof(FinishRecoveryCommand))]
    public partial bool HasConfirmedRecoveryCodesSaved { get; set; }

    [ObservableProperty]
    public partial string? StatusMessage { get; set; }

    public async Task InitializeAsync()
    {
        var hasAccounts = await _authService.HasAnyAccountsAsync();
        CurrentMode = hasAccounts ? AuthMode.Login : AuthMode.RegisterStep1;
    }

    [RelayCommand]
    private async Task ToggleThemeAsync()
    {
        var next = ThemeResolver.GetToggledPreference(_themeService.EffectiveTheme);
        await _settingsService.UpdateAsync(p => p with { Theme = next });
    }

    [RelayCommand]
    private void GoToLogin()
    {
        DiscardPendingEnrollment();
        ClearMessages();
        TotpCodeInput = string.Empty;
        RecoveryCodeInput = string.Empty;
        CurrentMode = AuthMode.Login;
    }

    [RelayCommand]
    private void GoToRegister()
    {
        DiscardPendingEnrollment();
        ClearMessages();
        TotpCodeInput = string.Empty;
        CurrentMode = AuthMode.RegisterStep1;
    }

    [RelayCommand]
    private void GoToRecovery()
    {
        DiscardPendingEnrollment();
        ClearMessages();
        RecoveryCodeInput = string.Empty;
        TotpCodeInput = string.Empty;
        CurrentMode = AuthMode.RecoveryStep1;
    }

    [RelayCommand]
    private void OpenHelp()
    {
        if (CurrentMode != AuthMode.Help)
        {
            _modeBeforeHelp = CurrentMode;
            CurrentMode = AuthMode.Help;
        }
    }

    [RelayCommand]
    private void CloseHelp()
    {
        CurrentMode = _modeBeforeHelp;
    }

    [RelayCommand]
    private void ToggleManualKey() => ShowManualKey = !ShowManualKey;

    [RelayCommand]
    private async Task SignInAsync()
    {
        if (IsBusy)
        {
            return;
        }

        ClearMessages();
        LoginResult? result = null;

        await RunBusyAsync(async () =>
        {
            result = await _authService.LoginAsync(SelectedCountry.IsoCode, PhoneNumberInput, TotpCodeInput, RememberDevice);
        }, "Signing in…", "Sign-in could not be completed. Check the log files for details.", _logger);

        if (result is null)
        {
            return;
        }

        if (!result.Succeeded)
        {
            ErrorMessage = result.ErrorMessage;
            TotpCodeInput = string.Empty;
            return;
        }

        AuthenticationSucceeded?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task ContinueRegistrationStep1Async()
    {
        if (IsBusy)
        {
            return;
        }

        ClearMessages();
        PhoneAvailabilityResult? check = null;

        await RunBusyAsync(async () =>
        {
            check = await _authService.CheckPhoneForRegistrationAsync(SelectedCountry.IsoCode, PhoneNumberInput);
        }, "Checking phone number…", "Unable to validate phone number.", _logger);

        if (check is null)
        {
            return;
        }

        if (!check.IsAvailable || check.NormalizedPhoneNumber is null)
        {
            ErrorMessage = check.ErrorMessage;
            return;
        }

        DiscardPendingEnrollment();
        var enrollment = _enrollmentService.StartRegistrationEnrollment(
            check.NormalizedPhoneNumber,
            check.CountryIsoCode,
            check.CountryDialCode);

        SetActiveEnrollment(enrollment);
        TotpCodeInput = string.Empty;
        CurrentMode = AuthMode.RegisterStep2;
    }

    [RelayCommand]
    private void RegenerateEnrollment()
    {
        if (_activeEnrollment is null)
        {
            return;
        }

        ClearMessages();
        var regenerated = _enrollmentService.RegenerateEnrollment(_activeEnrollment.EnrollmentId);
        if (regenerated is null)
        {
            ErrorMessage = "Setup session expired. Please go back and try again.";
            return;
        }

        SetActiveEnrollment(regenerated);
        TotpCodeInput = string.Empty;
        StatusMessage = "Generated a new authenticator secret and QR code.";
    }

    [RelayCommand]
    private async Task VerifyRegistrationTotpAsync()
    {
        if (IsBusy || _activeEnrollment is null)
        {
            return;
        }

        ClearMessages();
        var verification = _enrollmentService.VerifyEnrollmentCode(_activeEnrollment.EnrollmentId, TotpCodeInput);
        if (!verification.Succeeded)
        {
            ErrorMessage = verification.ErrorMessage;
            TotpCodeInput = string.Empty;
            return;
        }

        // Complete registration atomically to generate the 10 single-use recovery codes for Step 3 display.
        RegistrationCompletionResult? completion = null;
        var enrollmentId = _activeEnrollment.EnrollmentId;

        await RunBusyAsync(async () =>
        {
            completion = await _authService.CompleteRegistrationAsync(enrollmentId, RememberDevice);
        }, "Activating local account…", "Account activation failed. Please try again.", _logger);

        if (completion is null || !completion.Succeeded)
        {
            ErrorMessage = completion?.ErrorMessage ?? "Account activation failed.";
            return;
        }

        _activeEnrollment = null;
        QrCodeImage = null;
        ManualSetupKey = string.Empty;
        RecoveryCodes.Clear();
        foreach (var code in completion.RecoveryCodes)
        {
            RecoveryCodes.Add(code);
        }

        HasConfirmedRecoveryCodesSaved = false;
        if (_guestTransfer is not null)
        {
            GuestWorkspaceCount = await _guestTransfer.GetGuestWorkspaceCountAsync();
            OnPropertyChanged(nameof(HasGuestWorkspacesToTransfer));
        }
        CurrentMode = AuthMode.RegisterStep3;
    }

    [ObservableProperty] public partial int GuestWorkspaceCount { get; set; }
    [ObservableProperty] public partial bool TransferGuestWorkspacesOnComplete { get; set; } = true;
    public bool HasGuestWorkspacesToTransfer => GuestWorkspaceCount > 0;

    [RelayCommand]
    private async Task ContinueAsGuestAsync()
    {
        if (IsBusy || _currentUser is null)
        {
            return;
        }

        ClearMessages();
        await RunBusyAsync(async () =>
        {
            if (_guestTransfer is not null)
            {
                await _guestTransfer.EnsureGuestOwnerAccountAsync();
            }

            _currentUser.EnterGuestMode();
        }, "Opening Guest Mode…", "Could not start Guest Mode. Please try again.", _logger);

        if (_currentUser.IsGuest)
        {
            AuthenticationSucceeded?.Invoke(this, EventArgs.Empty);
        }
    }

    [RelayCommand(CanExecute = nameof(CanFinishRecoveryCodesStep))]
    private async Task FinishRegistrationAsync()
    {
        if (TransferGuestWorkspacesOnComplete &&
            GuestWorkspaceCount > 0 &&
            _guestTransfer is not null &&
            _currentUser?.ResearcherId is { } newResearcherId &&
            newResearcherId != GuestIdentity.GuestOwnerId)
        {
            await _guestTransfer.TransferGuestWorkspacesToResearcherAsync(newResearcherId);
        }

        RecoveryCodes.Clear();
        AuthenticationSucceeded?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task VerifyRecoveryStep1Async()
    {
        if (IsBusy)
        {
            return;
        }

        ClearMessages();
        RecoveryStartResult? result = null;

        await RunBusyAsync(async () =>
        {
            result = await _authService.BeginRecoveryAsync(SelectedCountry.IsoCode, PhoneNumberInput, RecoveryCodeInput);
        }, "Verifying recovery code…", "Account recovery could not be started.", _logger);

        if (result is null)
        {
            return;
        }

        if (!result.Succeeded || result.NewEnrollment is null)
        {
            ErrorMessage = result.ErrorMessage;
            RecoveryCodeInput = string.Empty;
            return;
        }

        SetActiveEnrollment(result.NewEnrollment);
        TotpCodeInput = string.Empty;
        CurrentMode = AuthMode.RecoveryStep2;
    }

    [RelayCommand]
    private async Task CompleteRecoveryStep2Async()
    {
        if (IsBusy || _activeEnrollment is null)
        {
            return;
        }

        ClearMessages();
        RecoveryCompletionResult? result = null;
        var enrollmentId = _activeEnrollment.EnrollmentId;

        await RunBusyAsync(async () =>
        {
            result = await _authService.CompleteRecoveryAsync(enrollmentId, TotpCodeInput);
        }, "Replacing authenticator…", "Authenticator replacement failed.", _logger);

        if (result is null || !result.Succeeded)
        {
            ErrorMessage = result?.ErrorMessage ?? "Authenticator replacement failed.";
            TotpCodeInput = string.Empty;
            return;
        }

        _activeEnrollment = null;
        QrCodeImage = null;
        ManualSetupKey = string.Empty;
        RecoveryCodes.Clear();
        foreach (var code in result.ReplacementRecoveryCodes)
        {
            RecoveryCodes.Add(code);
        }

        HasConfirmedRecoveryCodesSaved = false;
        CurrentMode = AuthMode.RecoveryStep3;
    }

    [RelayCommand(CanExecute = nameof(CanFinishRecoveryCodesStep))]
    private void FinishRecovery()
    {
        RecoveryCodes.Clear();
        AuthenticationSucceeded?.Invoke(this, EventArgs.Empty);
    }

    private bool CanFinishRecoveryCodesStep() => HasConfirmedRecoveryCodesSaved;

    [RelayCommand]
    private void CopyRecoveryCodes()
    {
        if (RecoveryCodes.Count == 0)
        {
            return;
        }

        Clipboard.SetText(FormatRecoveryCodesDocument());
        StatusMessage = "Recovery codes copied to clipboard. Paste them into a secure password manager or offline document.";
    }

    [RelayCommand]
    private void SaveRecoveryCodesToFile()
    {
        if (RecoveryCodes.Count == 0)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Save Skilite Scholar Recovery Codes",
            FileName = "skilite-scholar-recovery-codes.txt",
            Filter = "Text files (*.txt)|*.txt",
            OverwritePrompt = true
        };

        if (dialog.ShowDialog() == true)
        {
            File.WriteAllText(dialog.FileName, FormatRecoveryCodesDocument());
            StatusMessage = "Recovery codes saved to the selected file.";
        }
    }

    [RelayCommand]
    private void PrintRecoveryCodes()
    {
        if (RecoveryCodes.Count == 0)
        {
            return;
        }

        var dialog = new PrintDialog();
        if (dialog.ShowDialog() == true)
        {
            var doc = new FlowDocument(new Paragraph(new Run(FormatRecoveryCodesDocument())))
            {
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 12,
                PagePadding = new Thickness(48)
            };
            dialog.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator, "Skilite Scholar Recovery Codes");
            StatusMessage = "Recovery codes sent to printer.";
        }
    }

    [RelayCommand]
    private void CopyManualKey()
    {
        if (!string.IsNullOrWhiteSpace(ManualSetupKey))
        {
            Clipboard.SetText(ManualSetupKey.Replace(" ", "", StringComparison.Ordinal));
            StatusMessage = "Manual setup key copied to clipboard.";
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _themeService.ThemeChanged -= OnThemeChanged;
        DiscardPendingEnrollment();
        RecoveryCodes.Clear();
    }

    private void SetActiveEnrollment(PendingEnrollmentView enrollment)
    {
        _activeEnrollment = enrollment;
        NormalizedPhoneDisplay = enrollment.NormalizedPhoneNumber;
        ManualSetupKey = enrollment.ManualSetupKey;
        ShowManualKey = false;
        QrCodeImage = LoadBitmap(enrollment.QrCodePng);
    }

    private void DiscardPendingEnrollment()
    {
        if (_activeEnrollment is not null)
        {
            _enrollmentService.DiscardEnrollment(_activeEnrollment.EnrollmentId);
            _activeEnrollment = null;
        }

        QrCodeImage = null;
        ManualSetupKey = string.Empty;
    }

    private void ClearMessages()
    {
        ErrorMessage = null;
        StatusMessage = null;
    }

    private string FormatRecoveryCodesDocument() =>
        $"Skilite Scholar Desktop Edition — Single-Use Recovery Codes\r\n" +
        $"Account: {NormalizedPhoneDisplay}\r\n" +
        $"Generated (UTC): {DateTime.UtcNow:yyyy-MM-dd HH:mm}\r\n" +
        $"Store these codes securely and separately from your authenticator device.\r\n" +
        $"Each code can be used only once.\r\n\r\n" +
        string.Join("\r\n", RecoveryCodes.Select((c, i) => $"{i + 1,2}. {c}"));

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

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        void Notify()
        {
            OnPropertyChanged(nameof(ThemeToggleGlyph));
            OnPropertyChanged(nameof(ThemeToggleToolTip));
        }

        if (dispatcher is null || dispatcher.CheckAccess())
        {
            Notify();
        }
        else
        {
            dispatcher.BeginInvoke(Notify);
        }
    }
}
