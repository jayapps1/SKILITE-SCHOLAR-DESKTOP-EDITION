using System.Windows;
using System.Windows.Controls;
using SkiliteScholar.Desktop.ViewModels.Pages;

namespace SkiliteScholar.Desktop.Views.Pages;

public partial class AiAssistantView : UserControl
{
    public AiAssistantView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is AiAssistantViewModel oldVm)
        {
            oldVm.ScrollToLatestMessageRequested -= OnScrollToLatestRequested;
        }
        if (e.NewValue is AiAssistantViewModel newVm)
        {
            newVm.ScrollToLatestMessageRequested += OnScrollToLatestRequested;
        }
    }

    private void OnScrollToLatestRequested(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() => ConversationScrollViewer?.ScrollToEnd());
    }
}
