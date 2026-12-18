using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Desktop.Services;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed class ExportDocumentsViewModel(IWorkspaceContext workspaceContext, INavigationService navigationService)
    : ModulePageViewModel(AppRoutes.ExportDocuments, workspaceContext, navigationService)
{
    public override string Purpose =>
        "Produce a professionally formatted research document from your workspace.";

    public override IReadOnlyList<string> PlannedCapabilities { get; } =
    [
        "Formatted DOCX export based on your template",
        "Default document fonts and spacing from Settings",
        "Diagrams, tables, citations and bibliography included",
        "Export history for each workspace"
    ];
}
