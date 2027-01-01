using System.Windows;
using System.Windows.Controls;
using SkiliteScholar.Desktop.ViewModels.Pages;

namespace SkiliteScholar.Desktop.Views.Pages;

public partial class AiProvidersView : UserControl
{
    public AiProvidersView()
    {
        InitializeComponent();
    }

    private void OnProviderApiKeyPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is AiProvidersViewModel vm && sender is PasswordBox box)
        {
            vm.PendingApiKeyInput = box.Password;
        }
    }
}
