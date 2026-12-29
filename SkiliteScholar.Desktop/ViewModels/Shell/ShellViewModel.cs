using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.About;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Settings;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Desktop.Hosting;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Domain.Settings;

namespace SkiliteScholar.Desktop.ViewModels.Shell;

/// <summary>
/// View model for the main window: navigation, breadcrumbs, sidebar, workspace selector,
/// theme toggle, researcher profile dropdown, application locking, notifications, dialogs and status bar.
/// </summary>
public sealed partial class ShellViewModel : ObservableObject, IDisposable
{
    public const double ExpandedSidebarWidth = 248;
    public const double CollapsedSidebarWidth = 60;

    private readonly INavigationService _navigationService;
    private readonly ISettingsService _settingsService;
    private readonly IResearcherPreferencesService _researcherPreferencesService;
    private readonly IThemeService _themeService;
    private readonly IDialogService _dialogService;
    private readonly IWorkspaceContext _workspaceContext;
    private readonly IWorkspaceService _workspaceService;
    private readonly IMemoryCacheService _memoryCacheService;
    private readonly ICurrentUserContext _currentUser;
    private readonly IAuthenticationService _authenticationService;
    private readonly IAccountLockService _lockService;
    private readonly ILogger<ShellViewModel> _logger;
    private readonly Dictionary<string, NavigationItemViewModel> _itemsByRoute;
    private bool _isApplyingPreferences;
    private bool _isSyncingWorkspaces;
    private bool _disposed;
    private bool _signOutRaised;

    public ShellViewModel(
        INavigationService navigationService,
        ISettingsService settingsService,
        IResearcherPreferencesService researcherPreferencesService,
        IThemeService themeService,
        INotificationService notificationService,
        IDialogService dialogService,
        IWorkspaceContext workspaceContext,
        IWorkspaceService workspaceService,
        IMemoryCacheService memoryCacheService,
        ICurrentUserContext currentUser,
        IAuthenticationService authenticationService,
        IAccountLockService lockService,
        ApplicationInfo applicationInfo,
        StartupState startupState,
        ILogger<ShellViewModel> logger)
    {
        _navigationService = navigationService;
        _settingsService = settingsService;
        _researcherPreferencesService = researcherPreferencesService;
        _themeService = themeService;
        _dialogService = dialogService;
        _workspaceContext = workspaceContext;
        _workspaceService = workspaceService;
        _memoryCacheService = memoryCacheService;
        _currentUser = currentUser;
        _authenticationService = authenticationService;
        _lockService = lockService;
        _logger = logger;
        ApplicationInfo = applicationInfo;
        StartupState = startupState;
        Notifications = notificationService.Notifications;

        NavigationGroups = NavigationCatalog.Grouped()
            .Select(g => new NavigationGroupViewModel(
                NavigationCatalog.GetGroupTitle(g.Key).ToUpperInvariant(),
                g.Select(d => new NavigationItemViewModel(d)).ToList()))
            .ToList();

        _itemsByRoute = NavigationGroups.SelectMany(g => g.Items).ToDictionary(i => i.RouteKey);

        _navigationService.Navigated += OnNavigated;
        _settingsService.PreferencesChanged += OnPreferencesChanged;
        _themeService.ThemeChanged += OnThemeChanged;
        _dialogService.ActiveDialogChanged += OnActiveDialogChanged;
        _workspaceContext.Changed += OnWorkspaceContextChanged;
        _currentUser.Changed += OnCurrentUserChanged;
        _lockService.LockStateChanged += OnLockStateChanged;

        SyncWorkspaces();
        SyncCurrentUser();
    }

    public ApplicationInfo ApplicationInfo { get; }

    public StartupState StartupState { get; }

    public IReadOnlyList<NavigationGroupViewModel> NavigationGroups { get; }

    public ObservableCollection<BreadcrumbItemViewModel> Breadcrumbs { get; } = [];

    public ReadOnlyObservableCollection<NotificationItem> Notifications { get; }

    public ObservableCollection<WorkspaceReference> AvailableWorkspaces { get; } = [];

    /// <summary>Raised when the researcher signs out, switches accounts, or deletes their account.</summary>
    public event EventHandler? SignOutRequested;

    public string WindowTitle => CurrentPage is null
        ? ApplicationInfo.ProductName
        : $"{CurrentPage.Title} · {ApplicationInfo.ProductName}";

    [ObservableProperty]
    public partial object? CurrentView { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    public partial PageViewModel? CurrentPage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSidebarCollapsed), nameof(SidebarWidth), nameof(SidebarToggleToolTip))]
    public partial bool IsSidebarExpanded { get; set; } = true;

    public bool IsSidebarCollapsed => !IsSidebarExpanded;

    public double SidebarWidth => IsSidebarExpanded ? ExpandedSidebarWidth : CollapsedSidebarWidth;

    public string SidebarToggleToolTip => IsSidebarExpanded ? "Collapse navigation (Ctrl+B)" : "Expand navigation (Ctrl+B)";

    public bool IsDarkThemeActive => _themeService.EffectiveTheme == EffectiveTheme.Dark;

    public string ThemeToggleGlyph => IsDarkThemeActive ? Glyphs.Sun : Glyphs.Moon;

    public string ThemeToggleToolTip => IsDarkThemeActive
        ? (_themeService.Preference == ThemePreference.System
            ? "Switch to Light theme (currently following Windows Dark mode)"
            : "Switch to Light theme")
        : (_themeService.Preference == ThemePreference.System
            ? "Switch to Dark theme (currently following Windows Light mode)"
            : "Switch to Dark theme");

    [ObservableProperty]
    public partial ThemePreference SelectedTheme { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ActiveWorkspaceText))]
    public partial WorkspaceReference? SelectedWorkspace { get; set; }

    [ObservableProperty]
    public partial DialogRequest? ActiveDialog { get; set; }

    // Authenticated researcher profile summary
    [ObservableProperty]
    public partial string ResearcherDisplayName { get; set; } = "Researcher";

    [ObservableProperty]
    public partial string ResearcherPhone { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ResearcherInitials { get; set; } = "RS";

    [ObservableProperty]
    public partial BitmapImage? ResearcherAvatar { get; set; }

    [ObservableProperty]
    public partial bool HasResearcherAvatar { get; set; }

    // Application Lock state
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NavigateCommand), nameof(GoBackCommand), nameof(ManageWorkspacesCommand))]
    public partial bool IsApplicationLocked { get; set; }

    [ObservableProperty]
    public partial string UnlockTotpInput { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasUnlockError))]
    public partial string? UnlockErrorMessage { get; set; }

    public bool HasUnlockError => !string.IsNullOrWhiteSpace(UnlockErrorMessage);

    public bool HasWorkspaces => AvailableWorkspaces.Count > 0;

    public string WorkspacePlaceholder => HasWorkspaces ? "Select a workspace" : "No workspaces yet";

    public string ActiveWorkspaceText => SelectedWorkspace is null ? "No workspace selected" : $"Workspace: {SelectedWorkspace.Name}";

    public string DatabaseStatusText => StartupState.IsDatabaseReady ? "Local database ready" : "Database unavailable";

    public string VersionText => $"Version {ApplicationInfo.Version}";

    public void Initialize()
    {
        ApplyResearcherPreferences();
        NotifyThemeToggleChanged();
        SyncCurrentUser();
        IsApplicationLocked = _lockService.IsLocked;
        _ = SyncResearcherWorkspacesOnStartAsync();
        _navigationService.NavigateTo(NavigationCatalog.HomeRoute);
    }

    private async Task SyncResearcherWorkspacesOnStartAsync()
    {
        try
        {
            await _workspaceService.SyncWorkspaceContextAsync(restoreLastOpened: true);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not sync researcher workspaces at startup");
        }
    }

    [RelayCommand(CanExecute = nameof(CanUseProtectedShell))]
    private void Navigate(string? routeKey)
    {
        if (!string.IsNullOrWhiteSpace(routeKey) && NavigationCatalog.Find(routeKey) is not null)
        {
            _navigationService.NavigateTo(routeKey);
        }
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void GoBack() => _navigationService.GoBack();

    private bool CanGoBack() => !IsApplicationLocked && _navigationService.CanGoBack;

    private bool CanUseProtectedShell() => !IsApplicationLocked;

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarExpanded = !IsSidebarExpanded;

    [RelayCommand]
    private void ToggleTheme()
    {
        var next = ThemeResolver.GetToggledPreference(_themeService.EffectiveTheme);
        SelectedTheme = next;
    }

    [RelayCommand(CanExecute = nameof(CanUseProtectedShell))]
    private void ManageWorkspaces() => _navigationService.NavigateTo(AppRoutes.Workspaces);

    [RelayCommand]
    private async Task LockApplicationAsync()
    {
        await _lockService.LockAsync("Manual lock");
    }

    [RelayCommand]
    private async Task UnlockApplicationAsync()
    {
        UnlockErrorMessage = null;
        var result = await _lockService.UnlockWithTotpAsync(UnlockTotpInput);
        UnlockTotpInput = string.Empty;

        if (!result.Succeeded)
        {
            UnlockErrorMessage = result.ErrorMessage ?? "Invalid authenticator code.";
        }
    }

    [RelayCommand]
    private async Task LogoutAsync()
    {
        await PerformSignOutAsync();
    }

    [RelayCommand]
    private async Task SwitchAccountAsync()
    {
        await PerformSignOutAsync();
    }

    partial void OnIsSidebarExpandedChanged(bool value)
    {
        if (!_isApplyingPreferences)
        {
            PersistShellPreference(p => p with { IsSidebarCollapsed = !value });
        }
    }

    partial void OnSelectedThemeChanged(ThemePreference value)
    {
        if (!_isApplyingPreferences)
        {
            PersistShellPreference(p => p with { Theme = value });
        }
    }

    partial void OnSelectedWorkspaceChanged(WorkspaceReference? value)
    {
        if (_isSyncingWorkspaces)
        {
            return;
        }

        if (_workspaceContext.Current?.Id != value?.Id)
        {
            if (value is null)
            {
                _ = ClearSelectedWorkspaceAsync();
            }
            else
            {
                _ = OpenSelectedWorkspaceAsync(value.Id);
            }
        }
    }

    private async Task ClearSelectedWorkspaceAsync()
    {
        if (await PrepareEditorTransitionAsync()) _workspaceContext.Select(null);
        else SyncWorkspaces();
    }

    private async Task OpenSelectedWorkspaceAsync(Guid workspaceId)
    {
        try
        {
            if (!await PrepareEditorTransitionAsync()) { SyncWorkspaces(); return; }
            await _workspaceService.OpenAsync(workspaceId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Unable to switch active workspace");
        }
    }

    public Task<bool> PrepareEditorTransitionAsync() =>
        _navigationService.CurrentViewModel?.PrepareToLeaveAsync() ?? Task.FromResult(true);

    private async Task PerformSignOutAsync()
    {
        if (!_lockService.IsLocked && !await PrepareEditorTransitionAsync()) return;
        _lockService.ResetForLogout();
        await _authenticationService.LogoutAsync();
        _themeService.Apply(_settingsService.Current);
        RaiseSignOutOnce();
    }

    private async void PersistShellPreference(Func<ResearcherPreferenceSnapshot, ResearcherPreferenceSnapshot> update)
    {
        try
        {
            if (_currentUser.IsAuthenticated && !_currentUser.IsLocked)
            {
                var updated = await _researcherPreferencesService.SaveForCurrentResearcherAsync(update(_researcherPreferencesService.Current));
                ApplySnapshotToTheme(updated);
            }
            else
            {
                await _settingsService.UpdateAsync(p => p with { Theme = SelectedTheme, IsSidebarCollapsed = !IsSidebarExpanded });
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to persist shell preference");
        }
    }

    private void ApplyResearcherPreferences()
    {
        var prefs = _researcherPreferencesService.Current;
        _isApplyingPreferences = true;
        try
        {
            SelectedTheme = prefs.Theme;
            IsSidebarExpanded = !prefs.IsSidebarCollapsed;
        }
        finally
        {
            _isApplyingPreferences = false;
        }

        ApplySnapshotToTheme(prefs);
    }

    private void ApplySnapshotToTheme(ResearcherPreferenceSnapshot snapshot)
    {
        var merged = _settingsService.Current with
        {
            Theme = snapshot.Theme,
            InterfaceFontFamily = snapshot.InterfaceFontFamily,
            InterfaceTextSize = snapshot.InterfaceTextSize,
            DocumentFontFamily = snapshot.DocumentFontFamily,
            DocumentFontSize = snapshot.DocumentFontSize,
            DocumentLineSpacing = snapshot.DocumentLineSpacing,
            DocumentPaperAppearance = snapshot.DocumentPaperAppearance,
            IsSidebarCollapsed = snapshot.IsSidebarCollapsed
        };

        _themeService.Apply(merged);
    }

    private void OnNavigated(object? sender, NavigatedEventArgs e)
    {
        CurrentView = e.View;
        CurrentPage = e.ViewModel;

        foreach (var item in _itemsByRoute.Values)
        {
            item.IsActive = item.RouteKey == e.Destination.Key;
        }

        Breadcrumbs.Clear();
        var segments = _navigationService.Breadcrumbs;
        for (var i = 0; i < segments.Count; i++)
        {
            Breadcrumbs.Add(new BreadcrumbItemViewModel(segments[i].Title, segments[i].RouteKey, segments[i].IsCurrent, i == 0));
        }

        GoBackCommand.NotifyCanExecuteChanged();
    }

    private void OnPreferencesChanged(object? sender, UserPreferences preferences)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        dispatcher?.BeginInvoke(() =>
        {
            _isApplyingPreferences = true;
            try
            {
                SelectedTheme = preferences.Theme;
                IsSidebarExpanded = !preferences.IsSidebarCollapsed;
            }
            finally
            {
                _isApplyingPreferences = false;
            }
        });
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            NotifyThemeToggleChanged();
        }
        else
        {
            dispatcher.BeginInvoke(NotifyThemeToggleChanged);
        }
    }

    private void NotifyThemeToggleChanged()
    {
        OnPropertyChanged(nameof(IsDarkThemeActive));
        OnPropertyChanged(nameof(ThemeToggleGlyph));
        OnPropertyChanged(nameof(ThemeToggleToolTip));
    }

    private void OnActiveDialogChanged(object? sender, EventArgs e) => ActiveDialog = _dialogService.ActiveDialog;

    private void OnWorkspaceContextChanged(object? sender, EventArgs e) => SyncWorkspaces();

    private void OnCurrentUserChanged(object? sender, EventArgs e)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        void Handle()
        {
            if (!_currentUser.IsAuthenticated)
            {
                _themeService.Apply(_settingsService.Current);
                RaiseSignOutOnce();
                return;
            }

            SyncCurrentUser();
        }

        if (dispatcher is null || dispatcher.CheckAccess())
        {
            Handle();
        }
        else
        {
            dispatcher.BeginInvoke(Handle);
        }
    }

    private void OnLockStateChanged(object? sender, bool locked)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        void Handle()
        {
            IsApplicationLocked = locked;
            if (locked && _currentUser.ResearcherId.HasValue)
            {
                _memoryCacheService.InvalidateResearcher(_currentUser.ResearcherId.Value);
            }
            else if (!locked)
            {
                UnlockErrorMessage = null;
                UnlockTotpInput = string.Empty;
            }
        }

        if (dispatcher is null || dispatcher.CheckAccess())
        {
            Handle();
        }
        else
        {
            dispatcher.BeginInvoke(Handle);
        }
    }

    private void SyncCurrentUser()
    {
        ResearcherDisplayName = _currentUser.DisplayName;
        ResearcherPhone = _currentUser.NormalizedPhoneNumber ?? string.Empty;
        ResearcherInitials = _currentUser.Initials;

        if (!string.IsNullOrWhiteSpace(_currentUser.AvatarFilePath) && File.Exists(_currentUser.AvatarFilePath))
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(_currentUser.AvatarFilePath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            ResearcherAvatar = bmp;
            HasResearcherAvatar = true;
        }
        else
        {
            ResearcherAvatar = null;
            HasResearcherAvatar = false;
        }
    }

    private void SyncWorkspaces()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        void Apply()
        {
            _isSyncingWorkspaces = true;
            try
            {
                AvailableWorkspaces.Clear();
                foreach (var workspace in _workspaceContext.Available)
                {
                    AvailableWorkspaces.Add(workspace);
                }

                SelectedWorkspace = _workspaceContext.Current is null
                    ? null
                    : AvailableWorkspaces.FirstOrDefault(w => w.Id == _workspaceContext.Current.Id);

                OnPropertyChanged(nameof(HasWorkspaces));
                OnPropertyChanged(nameof(WorkspacePlaceholder));
            }
            finally
            {
                _isSyncingWorkspaces = false;
            }
        }

        if (dispatcher is null || dispatcher.CheckAccess())
        {
            Apply();
        }
        else
        {
            dispatcher.BeginInvoke(Apply);
        }
    }

    private void RaiseSignOutOnce()
    {
        if (_signOutRaised)
        {
            return;
        }

        _signOutRaised = true;
        SignOutRequested?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _navigationService.Navigated -= OnNavigated;
        _settingsService.PreferencesChanged -= OnPreferencesChanged;
        _themeService.ThemeChanged -= OnThemeChanged;
        _dialogService.ActiveDialogChanged -= OnActiveDialogChanged;
        _workspaceContext.Changed -= OnWorkspaceContextChanged;
        _currentUser.Changed -= OnCurrentUserChanged;
        _lockService.LockStateChanged -= OnLockStateChanged;
    }
}
