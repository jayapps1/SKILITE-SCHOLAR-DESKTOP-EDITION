using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Microsoft.Win32;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Desktop.ViewModels.Shell;
using SkiliteScholar.Infrastructure.Auth;

namespace SkiliteScholar.Desktop.Views;

/// <summary>
/// Main application shell. Code-behind handles window chrome, profile dropdown placement,
/// inactivity timer, and Windows workstation lock integration; all application logic lives in <see cref="ShellViewModel"/>.
/// </summary>
public partial class MainWindow : Window
{
    private readonly ShellViewModel _viewModel;
    private readonly IAccountLockService _lockService;
    private readonly IResearcherPreferencesService _preferencesService;
    private readonly TimeProvider _timeProvider;
    private readonly DispatcherTimer _inactivityTimer;
    private bool _initialized;
    private bool _closeApproved;
    private bool _checkingClose;
    private bool _windowClosed;

    public MainWindow(
        ShellViewModel viewModel,
        IAccountLockService lockService,
        IResearcherPreferencesService preferencesService,
        TimeProvider timeProvider)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _lockService = lockService;
        _preferencesService = preferencesService;
        _timeProvider = timeProvider;
        DataContext = viewModel;

        FitToWorkArea();

        _inactivityTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _inactivityTimer.Tick += OnInactivityTick;

        PreviewMouseDown += (_, _) => _lockService.RecordUserActivity();
        PreviewKeyDown += (_, _) => _lockService.RecordUserActivity();

        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += OnClosed;
        StateChanged += (_, _) => UpdateWindowStateVisuals();
    }

    public bool IsSigningOut { get; private set; }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        UpdateWindowStateVisuals();
        _viewModel.SignOutRequested += OnSignOutRequested;
        SystemEvents.SessionSwitch += OnSystemSessionSwitch;
        _inactivityTimer.Start();
        _viewModel.Initialize();
    }

    private void OnSignOutRequested(object? sender, EventArgs e)
    {
        IsSigningOut = true;
        Close();
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        // Forced sign-out and locking retain immediate security enforcement.
        if (_closeApproved || IsSigningOut || _lockService.IsLocked) return;
        e.Cancel = true;
        if (_checkingClose) return;
        _checkingClose = true;
        IsEnabled = false;
        try
        {
            if (!await _viewModel.PrepareEditorTransitionAsync() || _windowClosed) return;
            _closeApproved = true;
            _ = Dispatcher.BeginInvoke(new Action(Close));
        }
        finally { _checkingClose = false; IsEnabled = true; }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _windowClosed = true;
        _inactivityTimer.Stop();
        _inactivityTimer.Tick -= OnInactivityTick;
        SystemEvents.SessionSwitch -= OnSystemSessionSwitch;
        _viewModel.SignOutRequested -= OnSignOutRequested;
        _viewModel.Dispose();
    }

    private async void OnInactivityTick(object? sender, EventArgs e)
    {
        var lockMinutes = _preferencesService.Current.InactivityLockMinutes;
        if (lockMinutes <= 0 || _lockService.IsLocked)
        {
            return;
        }

        if (_lockService is AccountLockService impl)
        {
            var idle = _timeProvider.GetUtcNow().UtcDateTime - impl.LastActivityUtc;
            if (idle >= TimeSpan.FromMinutes(lockMinutes))
            {
                await _lockService.LockAsync("Inactivity timeout");
            }
        }
    }

    private void OnSystemSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock)
        {
            Dispatcher.BeginInvoke(async () => await _lockService.LockAsync("Windows workstation locked"));
        }
    }

    private void OnProfileMenuClick(object sender, RoutedEventArgs e)
    {
        if (ProfileMenuButton.ContextMenu is { } menu)
        {
            menu.PlacementTarget = ProfileMenuButton;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }

    private void FitToWorkArea()
    {
        var workArea = SystemParameters.WorkArea;
        Width = Math.Max(MinWidth, Math.Min(Width, workArea.Width * 0.92));
        Height = Math.Max(MinHeight, Math.Min(Height, workArea.Height * 0.92));
    }

    private void UpdateWindowStateVisuals()
    {
        var maximized = WindowState == WindowState.Maximized;
        RootBorder.BorderThickness = maximized ? new Thickness(0) : new Thickness(1);
        RootBorder.Margin = maximized ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);

        MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
        var label = maximized ? "Restore" : "Maximise";
        MaximizeButton.ToolTip = label;
        System.Windows.Automation.AutomationProperties.SetName(MaximizeButton, label);
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void OnMaximizeClick(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
        {
            SystemCommands.RestoreWindow(this);
        }
        else
        {
            SystemCommands.MaximizeWindow(this);
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);
}
