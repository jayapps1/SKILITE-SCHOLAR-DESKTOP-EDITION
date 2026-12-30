using System.Windows.Controls;
using System.Windows;

namespace SkiliteScholar.Desktop.Views.Pages;

public partial class QuestionnaireManagerPanels : UserControl
{
    public QuestionnaireManagerPanels() => InitializeComponent();

    // Popup placement is view behavior; all research operations remain MVVM commands.
    private void OpenCardActions(object sender, RoutedEventArgs e)
    {
        if (sender is Button { ContextMenu: { } menu } button)
        { menu.PlacementTarget = button; menu.IsOpen = true; e.Handled = true; }
    }
}
