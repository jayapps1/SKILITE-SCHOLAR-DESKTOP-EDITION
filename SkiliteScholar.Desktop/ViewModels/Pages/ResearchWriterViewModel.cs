using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Desktop.Services;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed class ResearchWriterViewModel(IWorkspaceContext workspaceContext, INavigationService navigationService)
    : ModulePageViewModel(AppRoutes.ResearchWriter, workspaceContext, navigationService)
{
    public override string Purpose =>
        "Write each section of your research document in the mode that suits you.";

    public override IReadOnlyList<string> PlannedCapabilities { get; } =
    [
        "Manual writing with section navigation",
        "AI-assisted drafting grounded in your sources",
        "Hybrid mode combining your text with suggestions",
        "Natural, humanised academic writing style",
        "Section guidance drawn from the selected template"
    ];
}
