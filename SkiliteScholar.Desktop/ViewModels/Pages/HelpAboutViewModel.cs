using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.About;
using SkiliteScholar.Application.Abstractions.Platform;
using SkiliteScholar.Application.Abstractions.Storage;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Desktop.Services;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed record KeyboardShortcut(string Keys, string Action);

public sealed record HelpTopic(string Glyph, string Title, string Description);

public sealed partial class HelpAboutViewModel : PageViewModel
{
    private readonly IFolderLauncher _folderLauncher;
    private readonly IApplicationPaths _paths;
    private readonly INotificationService _notifications;
    private readonly INavigationService _navigationService;

    public HelpAboutViewModel(
        ApplicationInfo applicationInfo,
        IFolderLauncher folderLauncher,
        IApplicationPaths paths,
        INotificationService notifications,
        INavigationService navigationService)
        : base(AppRoutes.HelpAbout)
    {
        ApplicationInfo = applicationInfo;
        _folderLauncher = folderLauncher;
        _paths = paths;
        _notifications = notifications;
        _navigationService = navigationService;
    }

    public ApplicationInfo ApplicationInfo { get; }

    public string DataDirectory => _paths.RootDirectory;

    public IReadOnlyList<KeyboardShortcut> Shortcuts { get; } =
    [
        new("Ctrl + B", "Expand or collapse the navigation sidebar"),
        new("Alt + Left", "Go back to the previous page"),
        new("Ctrl + 1", "Open the dashboard"),
        new("Ctrl + ,", "Open settings"),
        new("F1", "Open help and about")
    ];

    public IReadOnlyList<HelpTopic> Topics { get; } =
    [
        new(Glyphs.Workspaces, "Workspaces", "Each research project will live in its own isolated workspace. Select the active workspace from the toolbar."),
        new(Glyphs.Database, "Local and offline", "Skilite Scholar stores everything on this computer. Manual features work without an internet connection and no account is required."),
        new(Glyphs.Key, "Passwordless TOTP authentication", "Sign in offline using your phone number as a local identifier and a 6-digit code from Google Authenticator, Microsoft Authenticator, or 2FAS. If codes fail, check that both your PC and phone use automatic time."),
        new(Glyphs.Shield, "Recovery codes & locking", "Store your 10 single-use recovery codes separately from your phone. Use Lost Access to Authenticator to replace a lost device. Losing both authenticator and all recovery codes makes the local account unrecoverable."),
        new(Glyphs.Lock, "Sessions & local privacy", "Remembered sessions expire after up to 7 days and never bypass an active application lock. Secrets are protected using Windows DPAPI (CurrentUser); multiple local profiles sharing one Windows account rely on application ownership checks."),
        new(Glyphs.Logs, "Troubleshooting", "If something goes wrong, a description of the problem is written to the log files in the Logs folder without logging secrets or recovery codes.")
    ];

    [RelayCommand]
    private void OpenLogsFolder()
    {
        if (!_folderLauncher.TryOpenFolder(_paths.LogsDirectory, out var error))
        {
            _notifications.ShowError("Unable to open folder", error ?? string.Empty);
        }
    }

    [RelayCommand]
    private void OpenSettings() => _navigationService.NavigateTo(AppRoutes.Settings);
}
