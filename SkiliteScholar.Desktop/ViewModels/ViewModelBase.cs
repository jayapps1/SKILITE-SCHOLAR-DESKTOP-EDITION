using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;

namespace SkiliteScholar.Desktop.ViewModels;

/// <summary>
/// Base for all view models: busy/loading state and user-facing error state.
/// </summary>
public abstract partial class ViewModelBase : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string? BusyMessage { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; set; }

    public bool IsNotBusy => !IsBusy;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    [RelayCommand]
    private void ClearError() => ErrorMessage = null;

    /// <summary>
    /// Runs <paramref name="operation"/> while showing a loading state. Failures are logged with full
    /// detail and surfaced to the user as <paramref name="failureMessage"/> (never as a stack trace).
    /// </summary>
    /// <returns><c>true</c> if the operation completed successfully.</returns>
    protected async Task<bool> RunBusyAsync(Func<Task> operation, string busyMessage, string failureMessage, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(operation);

        ErrorMessage = null;
        BusyMessage = busyMessage;
        IsBusy = true;
        try
        {
            await operation();
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Operation failed: {Operation}", busyMessage);
            ErrorMessage = failureMessage;
            return false;
        }
        finally
        {
            IsBusy = false;
            BusyMessage = null;
        }
    }
}
