using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Desktop.Services;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed class DiagramStudioViewModel(IWorkspaceContext workspaceContext, INavigationService navigationService)
    : ModulePageViewModel(AppRoutes.DiagramStudio, workspaceContext, navigationService)
{
    public override string Purpose =>
        "Create software engineering and research diagrams that stay consistent with your project.";

    public override IReadOnlyList<string> PlannedCapabilities { get; } =
    [
        "Mermaid.js diagram editing with live preview (WebView2)",
        "Use case, class, sequence, ER, flowchart and architecture diagrams",
        "Export diagrams for inclusion in documents",
        "Diagram library for each workspace"
    ];
}
