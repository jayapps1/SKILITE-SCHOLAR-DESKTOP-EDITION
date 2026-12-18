using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SkiliteScholar.Desktop.Services;

/// <summary>
/// A modal confirmation shown as an overlay inside the main window.
/// </summary>
public sealed partial class DialogRequest : ObservableObject
{
    private readonly TaskCompletionSource<bool> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public DialogRequest(string title, string message, string confirmText, string cancelText, bool isDestructive)
    {
        Title = title;
        Message = message;
        ConfirmText = confirmText;
        CancelText = cancelText;
        IsDestructive = isDestructive;
    }

    public string Title { get; }

    public string Message { get; }

    public string ConfirmText { get; }

    public string CancelText { get; }

    public bool IsDestructive { get; }

    public Task<bool> Result => _completion.Task;

    [RelayCommand]
    private void Confirm() => _completion.TrySetResult(true);

    [RelayCommand]
    private void Cancel() => _completion.TrySetResult(false);
}

public interface IDialogService
{
    DialogRequest? ActiveDialog { get; }

    event EventHandler? ActiveDialogChanged;

    Task<bool> ConfirmAsync(string title, string message, string confirmText = "Confirm", string cancelText = "Cancel", bool isDestructive = false);
}

public sealed class DialogService : IDialogService
{
    public DialogRequest? ActiveDialog { get; private set; }

    public event EventHandler? ActiveDialogChanged;

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText = "Confirm", string cancelText = "Cancel", bool isDestructive = false)
    {
        // Only one dialog is shown at a time; a superseded dialog resolves as cancelled.
        ActiveDialog?.CancelCommand.Execute(null);

        var request = new DialogRequest(title, message, confirmText, cancelText, isDestructive);
        ActiveDialog = request;
        ActiveDialogChanged?.Invoke(this, EventArgs.Empty);

        try
        {
            return await request.Result;
        }
        finally
        {
            if (ReferenceEquals(ActiveDialog, request))
            {
                ActiveDialog = null;
                ActiveDialogChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }
}
