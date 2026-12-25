namespace SkiliteScholar.Application.Navigation;

/// <summary>
/// Stable identifiers for every navigable destination in the application.
/// </summary>
public static class AppRoutes
{
    public const string Dashboard = "dashboard";
    public const string Workspaces = "workspaces";
    public const string ResearchStarter = "research-starter";
    public const string ResearchTemplates = "research-templates";
    public const string SourcesEvidence = "sources-evidence";
    public const string AiAssistant = "ai-assistant";
    public const string ResearchWriter = "research-writer";
    public const string DiagramStudio = "diagram-studio";
    public const string LiteratureMatrix = "literature-matrix";
    public const string QuestionnairesData = "questionnaires-data";
    public const string ResearchAnalysis = "research-analysis";
    public const string ReferencesCitations = "references-citations";
    public const string ExportDocuments = "export-documents";
    public const string Settings = "settings";
    public const string AiProviders = "ai-providers";
    public const string PlansBilling = "plans-billing";
    public const string HelpAbout = "help-about";
    public const string MyProfile = "my-profile";
    public const string AccountSecurity = "account-security";
    public const string WorkspaceOverview = "workspace-overview";
}

public enum NavigationGroup
{
    General = 0,
    ResearchManagement = 1,
    ResearchTools = 2,
    Documentation = 3,
    System = 4
}

/// <param name="Key">Route identifier (see <see cref="AppRoutes"/>).</param>
/// <param name="Title">Display title.</param>
/// <param name="Group">Sidebar group.</param>
/// <param name="Summary">One-line description used for tooltips and headers.</param>
/// <param name="RequiresWorkspace">Whether the module operates on the selected workspace.</param>
/// <param name="IsAvailable">Whether the module is functional in the current release.</param>
public sealed record NavigationDestination(
    string Key,
    string Title,
    NavigationGroup Group,
    string Summary,
    bool RequiresWorkspace,
    bool IsAvailable,
    bool ShowInSidebar = true);

public sealed record BreadcrumbSegment(string Title, string? RouteKey, bool IsCurrent);
