using System.Windows;
using System.Windows.Controls;

namespace SkiliteScholar.Desktop.Controls;

/// <summary>
/// Uniform grid whose column count adapts to the available width so that each item is at least
/// <see cref="MinItemWidth"/> wide.
/// </summary>
public class ResponsiveUniformGrid : Panel
{
    public static readonly DependencyProperty MinItemWidthProperty =
        DependencyProperty.Register(nameof(MinItemWidth), typeof(double), typeof(ResponsiveUniformGrid),
            new FrameworkPropertyMetadata(200d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty MaxColumnsProperty =
        DependencyProperty.Register(nameof(MaxColumns), typeof(int), typeof(ResponsiveUniformGrid),
            new FrameworkPropertyMetadata(4, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty SpacingProperty =
        DependencyProperty.Register(nameof(Spacing), typeof(double), typeof(ResponsiveUniformGrid),
            new FrameworkPropertyMetadata(16d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double MinItemWidth
    {
        get => (double)GetValue(MinItemWidthProperty);
        set => SetValue(MinItemWidthProperty, value);
    }

    public int MaxColumns
    {
        get => (int)GetValue(MaxColumnsProperty);
        set => SetValue(MaxColumnsProperty, value);
    }

    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    private int GetColumns(double width, int count)
    {
        if (count == 0)
        {
            return 1;
        }

        if (double.IsInfinity(width))
        {
            return Math.Min(count, Math.Max(1, MaxColumns));
        }

        var columns = (int)Math.Floor((width + Spacing) / (MinItemWidth + Spacing));
        return Math.Clamp(columns, 1, Math.Max(1, Math.Min(MaxColumns, count)));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var children = InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed).ToList();
        var columns = GetColumns(availableSize.Width, children.Count);
        var itemWidth = double.IsInfinity(availableSize.Width)
            ? MinItemWidth
            : Math.Max(0, (availableSize.Width - (columns - 1) * Spacing) / columns);

        double rowHeight = 0;
        foreach (var child in children)
        {
            child.Measure(new Size(itemWidth, double.PositiveInfinity));
            rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
        }

        var rows = (int)Math.Ceiling(children.Count / (double)columns);
        var height = rows * rowHeight + Math.Max(0, rows - 1) * Spacing;
        var width = double.IsInfinity(availableSize.Width) ? columns * itemWidth + (columns - 1) * Spacing : availableSize.Width;
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var children = InternalChildren.Cast<UIElement>().Where(c => c.Visibility != Visibility.Collapsed).ToList();
        var columns = GetColumns(finalSize.Width, children.Count);
        var itemWidth = Math.Max(0, (finalSize.Width - (columns - 1) * Spacing) / columns);
        var rowHeight = children.Count == 0 ? 0 : children.Max(c => c.DesiredSize.Height);

        for (var i = 0; i < children.Count; i++)
        {
            var row = i / columns;
            var column = i % columns;
            children[i].Arrange(new Rect(column * (itemWidth + Spacing), row * (rowHeight + Spacing), itemWidth, rowHeight));
        }

        return finalSize;
    }
}
