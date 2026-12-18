using System.Windows;
using System.Windows.Controls;

namespace SkiliteScholar.Desktop.Controls;

/// <summary>
/// Shared page layout for modules that are scheduled for later development phases.
/// </summary>
public partial class ModuleOverview : UserControl
{
    public static readonly DependencyProperty ExtraProperty =
        DependencyProperty.Register(nameof(Extra), typeof(object), typeof(ModuleOverview), new PropertyMetadata(null));

    public ModuleOverview()
    {
        InitializeComponent();
    }

    /// <summary>Optional module-specific content shown below the planned capabilities.</summary>
    public object? Extra
    {
        get => GetValue(ExtraProperty);
        set => SetValue(ExtraProperty, value);
    }
}
