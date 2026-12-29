using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Storage;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Desktop.Hosting;
using SkiliteScholar.Desktop.Views;
using SkiliteScholar.Infrastructure.Logging;
using SkiliteScholar.Infrastructure.Storage;

namespace SkiliteScholar.Desktop;

/// <summary>
/// Application entry point and lifecycle owner.
/// </summary>
/// <remarks>
/// Derives explicitly from <see cref="System.Windows.Application"/>: inside the
/// <c>SkiliteScholar.Desktop</c> namespace the bare name <c>Application</c> would resolve to the
/// <c>SkiliteScholar.Application</c> project namespace.
/// </remarks>
public partial class App : System.Windows.Application
{
    private const string SingleInstanceName = "Local\\SkiliteScholar.Desktop.SingleInstance";

    private IHost? _host;
    private SingleInstanceGuard? _instanceGuard;
    private Serilog.Core.Logger? _logger;
    private ILoggerFactory? _bootstrapLoggerFactory;
    private GlobalExceptionHandler? _exceptionHandler;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        _instanceGuard = SingleInstanceGuard.TryAcquire(SingleInstanceName);
        if (_instanceGuard is null)
        {
            MessageBox.Show(
                "Skilite Scholar is already running. Switch to the open window to continue working.",
                "Skilite Scholar",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        IApplicationPaths paths;
        try
        {
            paths = Hosting.StartupPaths.Resolve(e.Args);
            _logger = SerilogConfiguration.CreateLogger(paths);
            Serilog.Log.Logger = _logger;
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "Skilite Scholar could not prepare its local data folder and must close.\n\n" + ex.Message,
                "Skilite Scholar",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        _bootstrapLoggerFactory = AppHost.CreateBootstrapLoggerFactory(_logger);
        var startupLogger = _bootstrapLoggerFactory.CreateLogger("SkiliteScholar.Desktop.Startup");
        _exceptionHandler = new GlobalExceptionHandler(this, _bootstrapLoggerFactory.CreateLogger("SkiliteScholar.Desktop.Errors"), paths);
        _exceptionHandler.Register();

        try
        {
            var info = ApplicationInfoFactory.Create();
            startupLogger.LogInformation(
                "Starting {Product} {Edition} {Version} on {Runtime} ({Architecture})",
                info.ProductName, info.Edition, info.Version, info.RuntimeVersion, info.Architecture);

            _host = AppHost.Build(paths, _logger, e.Args);
            await _host.StartAsync();

            await _host.Services.GetRequiredService<StartupCoordinator>().RunAsync();

            // Check for a valid DPAPI-protected remembered session before showing authentication.
            var sessionService = _host.Services.GetRequiredService<ISessionService>();
            var restored = await sessionService.TryRestoreRememberedSessionAsync();
            if (restored is not null)
            {
                var currentUser = _host.Services.GetRequiredService<ICurrentUserContext>();
                currentUser.SetAuthenticated(
                    restored.ResearcherId,
                    restored.NormalizedPhoneNumber,
                    restored.DisplayName,
                    restored.Initials,
                    restored.AvatarFilePath,
                    restored.SessionId);

                await _host.Services.GetRequiredService<IResearcherPreferencesService>().LoadForCurrentResearcherAsync();
                startupLogger.LogInformation("Restored remembered session for researcher {ResearcherId}", restored.ResearcherId);
                ShowMainWindow();
            }
            else
            {
                ShowAuthWindow();
            }

            startupLogger.LogInformation("Startup completed");
        }
        catch (Exception ex)
        {
            startupLogger.LogCritical(ex, "Application startup failed");
            MessageBox.Show(
                "Skilite Scholar could not start because its local storage or database could not be initialised. " +
                "Your existing research data has not been deleted.\n\n" +
                $"Technical details were written to the log files in:\n{paths.LogsDirectory}",
                "Skilite Scholar could not start",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void ShowAuthWindow()
    {
        if (_host is null)
        {
            Shutdown(0);
            return;
        }

        var authWindow = _host.Services.GetRequiredService<AuthWindow>();
        MainWindow = authWindow;
        authWindow.Closed += (_, _) =>
        {
            if (authWindow.Authenticated)
            {
                ShowMainWindow();
            }
            else
            {
                Shutdown(0);
            }
        };
        authWindow.Show();
    }

    private void ShowMainWindow()
    {
        if (_host is null)
        {
            Shutdown(0);
            return;
        }

        var mainWindow = _host.Services.GetRequiredService<MainWindow>();
        MainWindow = mainWindow;
        mainWindow.Closed += (_, _) =>
        {
            if (mainWindow.IsSigningOut)
            {
                ShowAuthWindow();
            }
            else
            {
                Shutdown(0);
            }
        };
        mainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _logger?.Information("Application shutting down (exit code {ExitCode})", e.ApplicationExitCode);

        if (_host is not null)
        {
            try
            {
                Task.Run(() => _host.StopAsync(TimeSpan.FromSeconds(5))).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                _logger?.Error(ex, "Error while stopping the application host");
            }
            finally
            {
                _host.Dispose();
                _host = null;
            }
        }

        _exceptionHandler?.Unregister();
        _logger?.Information("Application shutdown complete");
        _bootstrapLoggerFactory?.Dispose();
        Serilog.Log.CloseAndFlush();
        _logger?.Dispose();
        _instanceGuard?.Dispose();

        base.OnExit(e);
    }
}
