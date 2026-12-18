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
        Unloaded += (_, _) => ApiKeyPasswordBox.Clear();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is SettingsViewModel oldVm)
        {
            oldVm.ClearApiKeyBoxRequested -= OnClearApiKeyBoxRequested;
        }

        if (e.NewValue is SettingsViewModel newVm)
        {
            newVm.ClearApiKeyBoxRequested += OnClearApiKeyBoxRequested;
        }
    }

    private void OnClearApiKeyBoxRequested(object? sender, EventArgs e) => ApiKeyPasswordBox.Clear();

    private void ApiKeyPasswordBox_OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm && sender is PasswordBox box)
        {
            vm.PendingApiKeyInput = box.Password;
        }
    }
}
