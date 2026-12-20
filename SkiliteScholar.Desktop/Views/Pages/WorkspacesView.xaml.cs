using System.Windows.Controls;
using System.Windows.Input;
using SkiliteScholar.Desktop.ViewModels.Pages;

namespace SkiliteScholar.Desktop.Views.Pages;

public partial class WorkspacesView : UserControl
{
    public WorkspacesView()
    {
        InitializeComponent();
        PreviewKeyDown += OnWorkspacesViewPreviewKeyDown;
    }

    private void OnWorkspacesViewPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is WorkspacesViewModel { IsDeletePanelOpen: true } vm)
        {
            vm.CancelDeleteCommand.Execute(null);
            e.Handled = true;
        }
    }
}
