using System.Windows;
using System.Windows.Controls;

namespace SkiliteScholar.Desktop.Controls;

/// <summary>
/// Lays out two children side by side (flexible primary + fixed-width secondary) when there is enough
/// room, and stacks them vertically below <see cref="Breakpoint"/>. Keeps pages usable at small window
/// sizes and high display scaling without clipping.
/// </summary>
public class TwoColumnPanel : Panel
{
    public static readonly DependencyProperty BreakpointProperty =
        DependencyProperty.Register(nameof(Breakpoint), typeof(double), typeof(TwoColumnPanel),
            new FrameworkPropertyMetadata(860d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty SecondaryWidthProperty =
        DependencyProperty.Register(nameof(SecondaryWidth), typeof(double), typeof(TwoColumnPanel),
            new FrameworkPropertyMetadata(340d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty SpacingProperty =
        DependencyProperty.Register(nameof(Spacing), typeof(double), typeof(TwoColumnPanel),
            new FrameworkPropertyMetadata(24d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double Breakpoint
    {
        get => (double)GetValue(BreakpointProperty);
        set => SetValue(BreakpointProperty, value);
    }

    public double SecondaryWidth
    {
        get => (double)GetValue(SecondaryWidthProperty);
        set => SetValue(SecondaryWidthProperty, value);
    }

    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    private bool IsWide(double width) => !double.IsInfinity(width) && width >= Breakpoint;

    protected override Size MeasureOverride(Size availableSize)
    {
        var children = InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed).ToList();
        if (children.Count == 0)
        {
            return default;
        }

        var width = availableSize.Width;
        if (children.Count == 1 || !IsWide(width))
        {
            double height = 0, maxWidth = 0;
            for (var i = 0; i < children.Count; i++)
            {
                children[i].Measure(new Size(width, double.PositiveInfinity));
                height += children[i].DesiredSize.Height + (i > 0 ? Spacing : 0);
                maxWidth = Math.Max(maxWidth, children[i].DesiredSize.Width);
            }

            return new Size(double.IsInfinity(width) ? maxWidth : width, height);
        }

        var primaryWidth = Math.Max(0, width - SecondaryWidth - Spacing);
        children[0].Measure(new Size(primaryWidth, double.PositiveInfinity));
        children[1].Measure(new Size(SecondaryWidth, double.PositiveInfinity));
        return new Size(width, Math.Max(children[0].DesiredSize.Height, children[1].DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var children = InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed).ToList();
        if (children.Count == 0)
        {
            return finalSize;
        }

        if (children.Count == 1 || !IsWide(finalSize.Width))
        {
            double y = 0;
            foreach (var child in children)
            {
                child.Arrange(new Rect(0, y, finalSize.Width, child.DesiredSize.Height));
                y += child.DesiredSize.Height + Spacing;
            }

            return finalSize;
        }

        var primaryWidth = Math.Max(0, finalSize.Width - SecondaryWidth - Spacing);
        children[0].Arrange(new Rect(0, 0, primaryWidth, finalSize.Height));
        children[1].Arrange(new Rect(primaryWidth + Spacing, 0, SecondaryWidth, finalSize.Height));
        return finalSize;
    }
}
