using SkiliteScholar.Application.Navigation;

namespace SkiliteScholar.Tests.Navigation;

public sealed class NavigationStateTests
{
    [Fact]
    public void NavigateTo_AndGoBack_MaintainsHistoryAndBreadcrumbs()
    {
        var state = new NavigationState();

        Assert.True(state.NavigateTo(AppRoutes.Dashboard));
        Assert.False(state.CanGoBack);
        Assert.Equal(AppRoutes.Dashboard, state.Current?.Key);

        // Navigating to the current route is a no-op.
        Assert.False(state.NavigateTo(AppRoutes.Dashboard));
        Assert.False(state.CanGoBack);

        // Dashboard breadcrumbs: Home -> Dashboard
        var homeBreadcrumbs = state.GetBreadcrumbs();
        Assert.Equal(2, homeBreadcrumbs.Count);
        Assert.Equal("Home", homeBreadcrumbs[0].Title);
        Assert.Equal("Dashboard", homeBreadcrumbs[1].Title);
        Assert.True(homeBreadcrumbs[1].IsCurrent);

        // Navigate to Research Writer: Home -> Research Tools -> Research Writer
        Assert.True(state.NavigateTo(AppRoutes.ResearchWriter));
        Assert.True(state.CanGoBack);
        Assert.Equal(AppRoutes.Dashboard, state.PeekBack()?.Key);

        var writerBreadcrumbs = state.GetBreadcrumbs();
        Assert.Equal(3, writerBreadcrumbs.Count);
        Assert.Equal(AppRoutes.Dashboard, writerBreadcrumbs[0].RouteKey);
        Assert.Equal("Research Tools", writerBreadcrumbs[1].Title);
        Assert.Equal("Research Writer", writerBreadcrumbs[2].Title);

        // Go back returns to Dashboard.
        var previous = state.GoBack();
        Assert.Equal(AppRoutes.Dashboard, previous?.Key);
        Assert.False(state.CanGoBack);
    }

    [Fact]
    public void NavigateTo_UnknownRoute_ThrowsArgumentException()
    {
        var state = new NavigationState();
        Assert.Throws<ArgumentException>(() => state.NavigateTo("non-existent-route"));
    }

    [Fact]
    public void IsWorkspaceMissing_TrueOnlyForWorkspaceScopedDestinationsWithoutSelection()
    {
        var state = new NavigationState();

        state.NavigateTo(AppRoutes.Settings);
        Assert.False(state.IsWorkspaceMissing(hasWorkspace: false));

        state.NavigateTo(AppRoutes.ResearchStarter);
        Assert.True(state.IsWorkspaceMissing(hasWorkspace: false));
        Assert.False(state.IsWorkspaceMissing(hasWorkspace: true));
    }

    [Fact]
    public void Catalog_ContainsAllSeventeenIntentionalDestinations_WithUniqueValidRoutes()
    {
        // Current sidebar catalog spans 5 groups and 17 intentional destinations (including ResearchAnalysis, AI Providers, Plans & Billing).
        Assert.Equal(17, NavigationCatalog.All.Count);
        Assert.Equal(5, NavigationCatalog.Grouped().Count());
        Assert.Equal(NavigationCatalog.All.Count, NavigationCatalog.All.Select(d => d.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var dest in NavigationCatalog.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(dest.Key));
            Assert.Equal(dest.Key, NavigationCatalog.Get(dest.Key).Key);
        }
    }
}
