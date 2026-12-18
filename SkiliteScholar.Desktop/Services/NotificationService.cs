using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Desktop.Controls;

namespace SkiliteScholar.Desktop.Services;

/// <summary>
/// A transient in-app notification ("toast").
/// </summary>
public sealed partial class NotificationItem : ObservableObject
{
    private readonly Action<NotificationItem> _dismiss;

    public NotificationItem(string title, string message, InfoBarSeverity severity, Action<NotificationItem> dismiss)
    {
        Title = title;
        Message = message;
        Severity = severity;
        _dismiss = dismiss;
    }

    public string Title { get; }

    public string Message { get; }

    public InfoBarSeverity Severity { get; }

    [RelayCommand]
    private void Dismiss() => _dismiss(this);
}

public interface INotificationService
{
    ReadOnlyObservableCollection<NotificationItem> Notifications { get; }

    void Show(string title, string message, InfoBarSeverity severity = InfoBarSeverity.Info);

    void ShowSuccess(string title, string message = "") => Show(title, message, InfoBarSeverity.Success);

    void ShowWarning(string title, string message = "") => Show(title, message, InfoBarSeverity.Warning);

    void ShowError(string title, string message = "") => Show(title, message, InfoBarSeverity.Error);

    void Dismiss(NotificationItem item);
}

/// <summary>
/// Shows stacked, auto-dismissing notifications in the main window. Errors stay longer so they can be read.
/// </summary>
public sealed class NotificationService : INotificationService
{
    private const int MaxVisible = 4;
    private readonly ObservableCollection<NotificationItem> _items = [];

    public NotificationService()
    {
        Notifications = new ReadOnlyObservableCollection<NotificationItem>(_items);
    }

    public ReadOnlyObservableCollection<NotificationItem> Notifications { get; }

    public void Show(string title, string message, InfoBarSeverity severity = InfoBarSeverity.Info)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            return;
        }

        if (!dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => Show(title, message, severity));
            return;
        }

        var item = new NotificationItem(title, message ?? string.Empty, severity, Dismiss);
        _items.Add(item);
        while (_items.Count > MaxVisible)
        {
            _items.RemoveAt(0);
        }

        var lifetime = severity switch
        {
            InfoBarSeverity.Error => TimeSpan.FromSeconds(12),
            InfoBarSeverity.Warning => TimeSpan.FromSeconds(8),
            _ => TimeSpan.FromSeconds(5)
        };

        var timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = lifetime };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            Dismiss(item);
        };
        timer.Start();
    }

    public void Dismiss(NotificationItem item) => _items.Remove(item);
}
