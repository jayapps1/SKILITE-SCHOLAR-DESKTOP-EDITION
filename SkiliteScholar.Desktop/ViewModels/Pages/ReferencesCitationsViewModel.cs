using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Desktop.Services;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed class ReferencesCitationsViewModel(IWorkspaceContext workspaceContext, INavigationService navigationService)
    : ModulePageViewModel(AppRoutes.ReferencesCitations, workspaceContext, navigationService)
{
    public override string Purpose =>
        "Keep citations accurate and consistent throughout your research document.";

    public override IReadOnlyList<string> PlannedCapabilities { get; } =
    [
        "Numbered citations inserted while writing",
        "Automatic bibliography generation",
        "Citation details drawn from the source library",
        "Checks for uncited sources and missing references"
    ];
}
