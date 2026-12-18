using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Platform;
using SkiliteScholar.Application.Abstractions.Storage;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Dashboard;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Desktop.Services;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>
/// A dashboard shortcut to a module, flagged when the module is not yet implemented.
/// </summary>
public sealed record QuickAction(string Title, string Description, string Glyph, string RouteKey, bool IsAvailable)
{
    public string AvailabilityText => IsAvailable ? "Available" : "Planned";
}

public sealed partial class DashboardViewModel : PageViewModel
{
    private readonly IDashboardService _dashboardService;
    private readonly IUserProfileService _profileService;
    private readonly ICurrentUserContext _currentUser;
    private readonly IWorkspaceService _workspaceService;
    private readonly IWorkspaceContext _workspaceContext;
    private readonly INavigationService _navigationService;
    private readonly IFolderLauncher _folderLauncher;
    private readonly IApplicationPaths _paths;
    private readonly INotificationService _notifications;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DashboardViewModel> _logger;

    public DashboardViewModel(
        IDashboardService dashboardService,
        IUserProfileService profileService,
        ICurrentUserContext currentUser,
        IWorkspaceService workspaceService,
        IWorkspaceContext workspaceContext,
        INavigationService navigationService,
        IFolderLauncher folderLauncher,
        IApplicationPaths paths,
        INotificationService notifications,
        TimeProvider timeProvider,
        ILogger<DashboardViewModel> logger)
        : base(AppRoutes.Dashboard)
    {
        _dashboardService = dashboardService;
        _profileService = profileService;
        _currentUser = currentUser;
        _workspaceService = workspaceService;
        _workspaceContext = workspaceContext;
        _navigationService = navigationService;
        _folderLauncher = folderLauncher;
        _paths = paths;
        _notifications = notifications;
        _timeProvider = timeProvider;
        _logger = logger;

        QuickActions = new[]
        {
            CreateAction(AppRoutes.Workspaces, "Create a workspace", "Start an isolated research project."),
            CreateAction(AppRoutes.ResearchStarter, "Start new research", "Define topic, problem and objectives."),
            CreateAction(AppRoutes.SourcesEvidence, "Add academic sources", "Build your literature library."),
            CreateAction(AppRoutes.ResearchWriter, "Write a section", "Draft research content."),
            CreateAction(AppRoutes.DiagramStudio, "Design a diagram", "Model your system with Mermaid."),
            CreateAction(AppRoutes.Settings, "Adjust preferences", "Theme, fonts and local data.")
        };
    }

    public IReadOnlyList<QuickAction> QuickActions { get; }

    public string Greeting
    {
        get
        {
            var hour = _timeProvider.GetLocalNow().Hour;
            return hour switch
            {
                < 12 => "Good morning",
                < 18 => "Good afternoon",
                _ => "Good evening"
            };
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRecentWorkspaces), nameof(HasRecentActivity))]
    public partial DashboardSummary? Overview { get; set; }

    [ObservableProperty]
    public partial bool ShowProfilePrompt { get; set; }

    [ObservableProperty]
    public partial int ProfileCompletionPercent { get; set; }

    public string WorkspaceCountText => Format(Overview?.WorkspaceCount);

    public string WorkspaceBreakdownCaption => Overview is null
        ? "Isolated research projects"
        : $"{Overview.ActiveWorkspaceCount:N0} active · {Overview.ArchivedWorkspaceCount:N0} archived";

    public string WorkspaceStorageText => Overview is null ? "0 bytes" : FormatBytes(Overview.WorkspaceStorageBytes);

    public bool HasActiveWorkspace => _workspaceContext.HasWorkspace;

    public string ActiveWorkspaceName => _workspaceContext.Current?.Name ?? "No workspace selected";

    public string SourceCountText => Format(Overview?.SourceCount);

    public string DocumentCountText => Format(Overview?.DocumentCount);

    public string DiagramCountText => Format(Overview?.DiagramCount);

    public bool HasRecentWorkspaces => Overview?.RecentWorkspaces.Count > 0;

    public bool HasRecentActivity => Overview?.RecentActivity.Count > 0;

    public bool IsDatabaseAvailable => Overview?.Storage.IsDatabaseAvailable == true;

    public string DatabaseStatusText => Overview is null
        ? "Checking…"
        : Overview.Storage.IsDatabaseAvailable ? "Ready" : Overview.Storage.ErrorMessage ?? "Unavailable";

    public string DataDirectory => _paths.RootDirectory;

    public string DatabaseFile => _paths.DatabaseFilePath;

    public string DatabaseSizeText => Overview is null ? "—" : FormatBytes(Overview.Storage.DatabaseSizeBytes);

    public string SchemaVersionText => Overview?.Storage.LatestMigration is { } migration
        ? $"{Overview.Storage.AppliedMigrationCount} migration(s) · {migration}"
        : "—";

    public string FreeSpaceText => Overview?.Storage.AvailableDiskBytes is { } bytes ? FormatBytes(bytes) : "Unknown";

    protected override Task OnNavigatedToAsync() => LoadAsync();

    [RelayCommand]
    private async Task RefreshAsync() => await LoadAsync();

    [RelayCommand]
    private void Navigate(string? routeKey)
    {
        if (!string.IsNullOrWhiteSpace(routeKey))
        {
            _navigationService.NavigateTo(routeKey);
        }
    }

    [RelayCommand]
    private void OpenDataFolder()
    {
        if (!_folderLauncher.TryOpenFolder(_paths.RootDirectory, out var error))
        {
            _notifications.ShowError("Unable to open folder", error ?? string.Empty);
        }
    }

    [RelayCommand]
    private async Task OpenRecentWorkspaceAsync(Guid workspaceId)
    {
        var ok = await RunBusyAsync(
            () => _workspaceService.OpenAsync(workspaceId),
            "Opening workspace…",
            "Could not open the selected workspace.",
            _logger);

        if (ok)
        {
            _navigationService.NavigateTo(AppRoutes.WorkspaceOverview);
        }
    }

    [RelayCommand]
    private void OpenActiveWorkspaceOverview()
    {
        _navigationService.NavigateTo(_workspaceContext.HasWorkspace ? AppRoutes.WorkspaceOverview : AppRoutes.Workspaces);
    }

    [RelayCommand]
    private void CompleteProfile() => _navigationService.NavigateTo(AppRoutes.MyProfile);

    [RelayCommand]
    private async Task DismissProfilePromptAsync()
    {
        ShowProfilePrompt = false;
        if (_currentUser.IsAuthenticated && !_currentUser.IsLocked)
        {
            await _profileService.DismissProfilePromptAsync();
        }
    }

    private async Task LoadAsync()
    {
        await RunBusyAsync(
            async () =>
            {
                Overview = await _dashboardService.GetSummaryAsync();
                if (_currentUser.IsAuthenticated && !_currentUser.IsLocked)
                {
                    var profile = await _profileService.GetCurrentProfileAsync();
                    ProfileCompletionPercent = profile.CompletionPercent;
                    ShowProfilePrompt = !profile.ProfilePromptDismissed && profile.CompletionPercent < 100;
                }
            },
            "Loading dashboard…",
            "The dashboard could not be loaded. Check the log file for details and try again.",
            _logger);

        OnPropertyChanged(string.Empty);
    }

    private static QuickAction CreateAction(string routeKey, string title, string description)
    {
        var destination = NavigationCatalog.Get(routeKey);
        return new QuickAction(title, description, Glyphs.ForRoute(routeKey), routeKey, destination.IsAvailable);
    }

    private static string Format(int? value) => value?.ToString("N0", CultureInfo.CurrentCulture) ?? "—";

    internal static string FormatBytes(long bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{bytes:N0} bytes"
            : string.Format(CultureInfo.CurrentCulture, "{0:0.#} {1}", size, units[unit]);
    }
}
