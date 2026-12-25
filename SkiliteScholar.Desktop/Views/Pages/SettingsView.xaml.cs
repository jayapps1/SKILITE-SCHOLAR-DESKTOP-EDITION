using System.Windows;
using System.Windows.Controls;
using SkiliteScholar.Desktop.ViewModels.Pages;

namespace SkiliteScholar.Desktop.Views.Pages;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += (_, _) =>
        {
            ApiKeyPasswordBox.Clear();
            PlatformLinkPasswordBox.Clear();
        };
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is SettingsViewModel oldVm)
        {
            oldVm.ClearApiKeyBoxRequested -= OnClearApiKeyBoxRequested;
            oldVm.ClearPlatformPasswordBoxRequested -= OnClearPlatformPasswordBoxRequested;
        }

        if (e.NewValue is SettingsViewModel newVm)
        {
            newVm.ClearApiKeyBoxRequested += OnClearApiKeyBoxRequested;
            newVm.ClearPlatformPasswordBoxRequested += OnClearPlatformPasswordBoxRequested;
        }
    }

    private void OnClearApiKeyBoxRequested(object? sender, EventArgs e) => ApiKeyPasswordBox.Clear();

    private void OnClearPlatformPasswordBoxRequested(object? sender, EventArgs e) => PlatformLinkPasswordBox.Clear();

    private void ApiKeyPasswordBox_OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm && sender is PasswordBox box)
        {
            vm.PendingApiKeyInput = box.Password;
        }
    }

    private void PlatformLinkPasswordBox_OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm && sender is PasswordBox box)
        {
            vm.PendingPlatformLinkPassword = box.Password;
        }
    }
}
