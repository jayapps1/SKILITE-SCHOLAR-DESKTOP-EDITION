using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Desktop.ViewModels;

namespace SkiliteScholar.Desktop.Services;

/// <summary>
/// Maps a route to the view and view model types that render it.
/// </summary>
public sealed record PageRegistration(string RouteKey, Type ViewType, Type ViewModelType);

public sealed class NavigatedEventArgs(NavigationDestination destination, FrameworkElement view, PageViewModel viewModel) : EventArgs
{
    public NavigationDestination Destination { get; } = destination;

    public FrameworkElement View { get; } = view;

    public PageViewModel ViewModel { get; } = viewModel;
}

/// <summary>
/// Central in-window navigation. Views are swapped inside the main window's content region.
/// </summary>
public interface INavigationService
{
    NavigationDestination? Current { get; }

    PageViewModel? CurrentViewModel { get; }

    bool CanGoBack { get; }

    IReadOnlyList<BreadcrumbSegment> Breadcrumbs { get; }

    event EventHandler<NavigatedEventArgs>? Navigated;

    /// <returns><c>true</c> when navigation occurred.</returns>
    bool NavigateTo(string routeKey);

    bool GoBack();
}

public sealed class NavigationService : INavigationService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<NavigationService> _logger;
    private readonly Dictionary<string, PageRegistration> _registrations;
    private readonly NavigationState _state = new();

    public NavigationService(IServiceProvider services, IEnumerable<PageRegistration> registrations, ILogger<NavigationService> logger)
    {
        _services = services;
        _logger = logger;
        _registrations = registrations.ToDictionary(r => r.RouteKey, StringComparer.OrdinalIgnoreCase);

        var missing = NavigationCatalog.AllNavigable.Where(d => !_registrations.ContainsKey(d.Key)).Select(d => d.Key).ToList();
        if (missing.Count > 0)
        {
            throw new InvalidOperationException("No view registered for route(s): " + string.Join(", ", missing));
        }
    }

    public NavigationDestination? Current => _state.Current;

    public PageViewModel? CurrentViewModel { get; private set; }

    public bool CanGoBack => _state.CanGoBack;

    public IReadOnlyList<BreadcrumbSegment> Breadcrumbs => _state.GetBreadcrumbs();

    public event EventHandler<NavigatedEventArgs>? Navigated;

    public bool NavigateTo(string routeKey)
    {
        var destination = NavigationCatalog.Get(routeKey);
        if (_state.Current?.Key == destination.Key)
        {
            return false;
        }

        // Build the page first so a failure leaves the navigation state unchanged.
        var (view, viewModel) = CreatePage(destination.Key);
        _state.NavigateTo(destination.Key);
        Activate(destination, view, viewModel);
        return true;
    }

    public bool GoBack()
    {
        var previous = _state.PeekBack();
        if (previous is null)
        {
            return false;
        }

        var (view, viewModel) = CreatePage(previous.Key);
        _state.GoBack();
        Activate(previous, view, viewModel);
        return true;
    }

    private (FrameworkElement View, PageViewModel ViewModel) CreatePage(string routeKey)
    {
        var registration = _registrations[routeKey];
        var viewModel = (PageViewModel)_services.GetRequiredService(registration.ViewModelType);
        var view = (FrameworkElement)_services.GetRequiredService(registration.ViewType);
        view.DataContext = viewModel;
        return (view, viewModel);
    }

    private void Activate(NavigationDestination destination, FrameworkElement view, PageViewModel viewModel)
    {
        if (CurrentViewModel is not null)
        {
            CurrentViewModel.OnNavigatedFrom();
            if (CurrentViewModel is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }

        CurrentViewModel = viewModel;

        _logger.LogDebug("Navigated to {Route}", destination.Key);
        Navigated?.Invoke(this, new NavigatedEventArgs(destination, view, viewModel));

        ActivateAndReportFailures(viewModel);
    }

    /// <remarks>
    /// Intentionally <c>async void</c>: any exception escaping page activation is re-raised on the WPF
    /// dispatcher, where the global exception handler logs it and shows a friendly message.
    /// </remarks>
    private static async void ActivateAndReportFailures(PageViewModel viewModel)
    {
        await viewModel.ActivateAsync();
    }
}
