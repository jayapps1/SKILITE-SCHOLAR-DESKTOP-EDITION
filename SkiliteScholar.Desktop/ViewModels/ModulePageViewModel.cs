using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Desktop.Services;

namespace SkiliteScholar.Desktop.ViewModels;

/// <summary>
/// Base for research modules scheduled for later phases. Presents the module's purpose and planned
/// capabilities, and whether it needs a workspace, without simulating any functionality.
/// </summary>
public abstract partial class ModulePageViewModel : PageViewModel
{
    private readonly IWorkspaceContext _workspaceContext;
    private readonly INavigationService _navigationService;

    protected ModulePageViewModel(string routeKey, IWorkspaceContext workspaceContext, INavigationService navigationService)
        : base(routeKey)
    {
        _workspaceContext = workspaceContext;
        _navigationService = navigationService;
    }

    /// <summary>Paragraph describing what the module is for.</summary>
    public abstract string Purpose { get; }

    /// <summary>Capabilities planned for the module.</summary>
    public abstract IReadOnlyList<string> PlannedCapabilities { get; }

    public virtual string EmptyStateTitle => $"{Title} is not available yet";

    public virtual string AvailabilityNote =>
        "This module is scheduled for a later development phase. Opening this page does not create or change any data.";

    public bool IsAvailable => Destination.IsAvailable;

    public string StatusBadge => IsAvailable ? "Available" : "Planned";

    public bool RequiresWorkspace => Destination.RequiresWorkspace;

    public bool IsWorkspaceMissing => RequiresWorkspace && !_workspaceContext.HasWorkspace;

    public string ScopeDescription => RequiresWorkspace
        ? "Workspace-specific: data will be stored separately for each research workspace."
        : "Application-wide: available across all workspaces.";

    public string? CurrentWorkspaceName => _workspaceContext.Current?.Name;

    [RelayCommand]
    private void OpenWorkspaces() => _navigationService.NavigateTo(AppRoutes.Workspaces);

    protected override Task OnNavigatedToAsync()
    {
        _workspaceContext.Changed += OnWorkspaceChanged;
        return Task.CompletedTask;
    }

    public override void OnNavigatedFrom() => _workspaceContext.Changed -= OnWorkspaceChanged;

    private void OnWorkspaceChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(IsWorkspaceMissing));
        OnPropertyChanged(nameof(CurrentWorkspaceName));
    }
}
