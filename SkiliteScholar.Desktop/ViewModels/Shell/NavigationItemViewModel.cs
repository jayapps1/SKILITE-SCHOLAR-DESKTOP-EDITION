using CommunityToolkit.Mvvm.ComponentModel;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Desktop.Services;

namespace SkiliteScholar.Desktop.ViewModels.Shell;

public sealed partial class NavigationItemViewModel : ObservableObject
{
    public NavigationItemViewModel(NavigationDestination destination)
    {
        RouteKey = destination.Key;
        Title = destination.Title;
        Summary = destination.Summary;
        IsAvailable = destination.IsAvailable;
        Glyph = Glyphs.ForRoute(destination.Key);
    }

    public string RouteKey { get; }

    public string Title { get; }

    public string Summary { get; }

    public string Glyph { get; }

    public bool IsAvailable { get; }

    public string ToolTipText => IsAvailable ? Title : $"{Title} (planned)";

    [ObservableProperty]
    public partial bool IsActive { get; set; }
}

public sealed record NavigationGroupViewModel(string Title, IReadOnlyList<NavigationItemViewModel> Items);

public sealed record BreadcrumbItemViewModel(string Title, string? RouteKey, bool IsCurrent, bool IsFirst)
{
    public bool IsLink => RouteKey is not null && !IsCurrent;
}
