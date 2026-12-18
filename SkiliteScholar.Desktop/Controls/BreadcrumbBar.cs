using System.Collections;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using SkiliteScholar.Desktop.ViewModels.Shell;

namespace SkiliteScholar.Desktop.Controls;

/// <summary>
/// Renders breadcrumb segments as a single line of text with clickable links. Being a single
/// <see cref="TextBlock"/>, it trims with an ellipsis instead of clipping when space is limited.
/// </summary>
public class BreadcrumbBar : TextBlock
{
    public static readonly DependencyProperty ItemsSourceProperty =
        DependencyProperty.Register(nameof(ItemsSource), typeof(IEnumerable), typeof(BreadcrumbBar),
            new PropertyMetadata(null, OnItemsSourceChanged));

    public static readonly DependencyProperty NavigateCommandProperty =
        DependencyProperty.Register(nameof(NavigateCommand), typeof(ICommand), typeof(BreadcrumbBar),
            new PropertyMetadata(null, (d, _) => ((BreadcrumbBar)d).Rebuild()));

    public BreadcrumbBar()
    {
        TextTrimming = TextTrimming.CharacterEllipsis;
        TextWrapping = TextWrapping.NoWrap;
        VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(this, "Breadcrumb");
    }

    public IEnumerable? ItemsSource
    {
        get => (IEnumerable?)GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    public ICommand? NavigateCommand
    {
        get => (ICommand?)GetValue(NavigateCommandProperty);
        set => SetValue(NavigateCommandProperty, value);
    }

    private static void OnItemsSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var bar = (BreadcrumbBar)d;
        if (e.OldValue is INotifyCollectionChanged oldCollection)
        {
            oldCollection.CollectionChanged -= bar.OnCollectionChanged;
        }

        if (e.NewValue is INotifyCollectionChanged newCollection)
        {
            newCollection.CollectionChanged += bar.OnCollectionChanged;
        }

        bar.Rebuild();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => Rebuild();

    private void Rebuild()
    {
        Inlines.Clear();
        var items = ItemsSource?.OfType<BreadcrumbItemViewModel>().ToList() ?? [];

        foreach (var item in items)
        {
            if (!item.IsFirst)
            {
                var separator = new Run("  \uE76C  ") { FontSize = 9, BaselineAlignment = BaselineAlignment.Center };
                separator.SetResourceReference(TextElement.FontFamilyProperty, "Font.Icons");
                separator.SetResourceReference(TextElement.ForegroundProperty, "Brush.Text.Secondary");
                Inlines.Add(separator);
            }

            if (item.IsLink)
            {
                var link = new Hyperlink(new Run(item.Title))
                {
                    Command = NavigateCommand,
                    CommandParameter = item.RouteKey,
                    TextDecorations = null,
                    Cursor = Cursors.Hand
                };
                link.SetResourceReference(TextElement.ForegroundProperty, "Brush.Text.Link");
                link.MouseEnter += (_, _) => link.TextDecorations = System.Windows.TextDecorations.Underline;
                link.MouseLeave += (_, _) => link.TextDecorations = null;
                Inlines.Add(link);
            }
            else
            {
                var run = new Run(item.Title);
                if (item.IsCurrent)
                {
                    run.FontWeight = FontWeights.SemiBold;
                    run.SetResourceReference(TextElement.ForegroundProperty, "Brush.Text.Primary");
                }
                else
                {
                    run.SetResourceReference(TextElement.ForegroundProperty, "Brush.Text.Secondary");
                }

                Inlines.Add(run);
            }
        }

        ToolTip = items.Count == 0 ? null : string.Join(" › ", items.Select(i => i.Title));
    }
}
