using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Desktop.Services;

namespace SkiliteScholar.Desktop.ViewModels;

/// <summary>
/// Base for view models that back a navigation destination.
/// </summary>
public abstract class PageViewModel : ViewModelBase
{
    protected PageViewModel(string routeKey)
    {
        Destination = NavigationCatalog.Get(routeKey);
        Glyph = Glyphs.ForRoute(routeKey);
    }

    public NavigationDestination Destination { get; }

    public string Title => Destination.Title;

    public string Summary => Destination.Summary;

    public string Glyph { get; }

    /// <summary>Called by the navigation service after the page has been displayed.</summary>
    public Task ActivateAsync() => OnNavigatedToAsync();

    protected virtual Task OnNavigatedToAsync() => Task.CompletedTask;

    /// <summary>Flush pending edits before a voluntary navigation, workspace change, or shutdown.</summary>
    public virtual Task<bool> PrepareToLeaveAsync() => Task.FromResult(true);

    /// <summary>Called when the page is replaced; release event subscriptions here.</summary>
    public virtual void OnNavigatedFrom()
    {
    }
}
