using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SkiliteScholar.Desktop.Views.Pages;

public partial class ReferencesCitationsView : UserControl
{
    public ReferencesCitationsView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Phase 7B.6A.1 (UAT-REF-03): Smooth, comfortable, independent mouse-wheel scrolling for the
    /// Reference Library list, Metadata Inspector, and Duplicate Review panels.
    /// Prevents excessive multi-card jumping (360px/notch) and duplicate parent-scroll routing
    /// while respecting Windows WheelScrollLines preferences and precision touchpads.
    /// </summary>
    private void OnIndependentPanelPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || e.Delta == 0) return;

        var sv = sender as ScrollViewer ?? FindDescendantScrollViewer(sender as DependencyObject);
        if (sv is null || sv.ScrollableHeight <= 0) return;

        var lines = SystemParameters.WheelScrollLines > 0 ? SystemParameters.WheelScrollLines : 3;
        var pixelsPerNotch = Math.Clamp(lines * 16.0, 24.0, 72.0);
        var step = -(e.Delta / 120.0) * pixelsPerNotch;
        var target = Math.Clamp(sv.VerticalOffset + step, 0.0, sv.ScrollableHeight);

        sv.ScrollToVerticalOffset(target);
        e.Handled = true;
    }

    private static ScrollViewer? FindDescendantScrollViewer(DependencyObject? root)
    {
        if (root is null) return null;
        if (root is ScrollViewer sv) return sv;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindDescendantScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (found is not null) return found;
        }
        return null;
    }
}
