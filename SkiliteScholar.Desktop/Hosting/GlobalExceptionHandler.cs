using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Storage;

namespace SkiliteScholar.Desktop.Hosting;

/// <summary>
/// Global handlers for exceptions that escape normal error handling. Every exception is logged; the
/// user sees an understandable message rather than a stack trace.
/// </summary>
internal sealed class GlobalExceptionHandler
{
    private readonly System.Windows.Application _application;
    private readonly ILogger _logger;
    private readonly IApplicationPaths _paths;
    private int _dialogDepth;

    public GlobalExceptionHandler(System.Windows.Application application, ILogger logger, IApplicationPaths paths)
    {
        _application = application;
        _logger = logger;
        _paths = paths;
    }

    public void Register()
    {
        _application.DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    public void Unregister()
    {
        _application.DispatcherUnhandledException -= OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _logger.LogError(e.Exception, "Unhandled UI exception");

        // Keep the application running for recoverable UI errors, but always tell the user.
        e.Handled = true;
        ShowError(
            "Something went wrong",
            "An unexpected problem occurred while completing your last action. Your saved data has not been affected.\n\n" +
            $"Technical details were written to the log files in:\n{_paths.LogsDirectory}");
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        _logger.LogCritical(e.ExceptionObject as Exception, "Fatal unhandled exception (terminating: {IsTerminating})", e.IsTerminating);
        Serilog.Log.CloseAndFlush();

        if (e.IsTerminating)
        {
            ShowError(
                "Skilite Scholar must close",
                "A serious unexpected error occurred and the application needs to close.\n\n" +
                $"Technical details were written to the log files in:\n{_paths.LogsDirectory}");
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        _logger.LogError(e.Exception, "Unobserved background task exception");
        e.SetObserved();
    }

    private void ShowError(string title, string message)
    {
        // Guard against cascading dialogs if showing the message itself fails repeatedly.
        if (Interlocked.Increment(ref _dialogDepth) > 1)
        {
            Interlocked.Decrement(ref _dialogDepth);
            return;
        }

        try
        {
            var dispatcher = _application.Dispatcher;
            if (dispatcher.HasShutdownStarted)
            {
                return;
            }

            void Show()
            {
                var owner = _application.MainWindow is { IsVisible: true } window ? window : null;
                if (owner is null)
                {
                    MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);
                }
                else
                {
                    MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }

            if (dispatcher.CheckAccess())
            {
                Show();
            }
            else
            {
                dispatcher.Invoke(Show);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unable to display error message to the user");
        }
        finally
        {
            Interlocked.Decrement(ref _dialogDepth);
        }
    }
}
