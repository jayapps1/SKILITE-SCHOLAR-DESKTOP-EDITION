using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Desktop.Services;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed class LiteratureMatrixViewModel(IWorkspaceContext workspaceContext, INavigationService navigationService)
    : ModulePageViewModel(AppRoutes.LiteratureMatrix, workspaceContext, navigationService)
{
    public override string Purpose =>
        "Compare studies systematically to identify themes, methods and research gaps.";

    public override IReadOnlyList<string> PlannedCapabilities { get; } =
    [
        "Structured matrix of authors, year, aim, methodology, findings and limitations",
        "Populate rows from the source library",
        "Highlight research gaps across studies",
        "Export the matrix to research documents"
    ];
}
