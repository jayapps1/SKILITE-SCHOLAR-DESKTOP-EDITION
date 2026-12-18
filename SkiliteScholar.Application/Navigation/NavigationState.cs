namespace SkiliteScholar.Application.Navigation;

/// <summary>
/// UI-independent navigation state: current destination, back history and breadcrumbs.
/// </summary>
public sealed class NavigationState
{
    public const int MaxHistory = 50;

    private readonly LinkedList<NavigationDestination> _history = new();

    public NavigationDestination? Current { get; private set; }

    public bool CanGoBack => _history.Count > 0;

    public int HistoryCount => _history.Count;

    /// <summary>
    /// Moves to <paramref name="routeKey"/>. Navigating to the current destination is a no-op.
    /// </summary>
    /// <returns><c>true</c> if the current destination changed.</returns>
    /// <exception cref="ArgumentException">The route is unknown.</exception>
    public bool NavigateTo(string routeKey)
    {
        var destination = NavigationCatalog.Get(routeKey);
        if (Current is not null && Current.Key == destination.Key)
        {
            return false;
        }

        if (Current is not null)
        {
            _history.AddLast(Current);
            while (_history.Count > MaxHistory)
            {
                _history.RemoveFirst();
            }
        }

        Current = destination;
        return true;
    }

    /// <summary>Returns the destination <see cref="GoBack"/> would move to, without changing state.</summary>
    public NavigationDestination? PeekBack() => _history.Last?.Value;

    /// <summary>Returns to the previous destination, if any.</summary>
    public NavigationDestination? GoBack()
    {
        if (_history.Last is null)
        {
            return null;
        }

        Current = _history.Last.Value;
        _history.RemoveLast();
        return Current;
    }

    /// <summary>
    /// Builds the breadcrumb trail for the current destination: Home › Group › Page.
    /// </summary>
    public IReadOnlyList<BreadcrumbSegment> GetBreadcrumbs()
    {
        if (Current is null)
        {
            return [];
        }

        var isHome = Current.Key == NavigationCatalog.HomeRoute;
        var segments = new List<BreadcrumbSegment>
        {
            new("Home", isHome ? null : NavigationCatalog.HomeRoute, IsCurrent: false)
        };

        if (!isHome)
        {
            segments.Add(new BreadcrumbSegment(NavigationCatalog.GetGroupTitle(Current.Group), null, IsCurrent: false));
        }

        segments.Add(new BreadcrumbSegment(Current.Title, null, IsCurrent: true));
        return segments;
    }

    /// <summary>
    /// Whether the current destination needs a workspace that has not been selected.
    /// </summary>
    public bool IsWorkspaceMissing(bool hasWorkspace) =>
        Current is { RequiresWorkspace: true } && !hasWorkspace;
}
