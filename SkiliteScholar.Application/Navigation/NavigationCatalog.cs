namespace SkiliteScholar.Application.Navigation;

/// <summary>
/// The single source of truth for the application's navigation structure.
/// </summary>
public static class NavigationCatalog
{
    private static readonly NavigationDestination[] Destinations =
    [
        new(AppRoutes.Dashboard, "Dashboard", NavigationGroup.General,
            "Overview of your local research environment.", RequiresWorkspace: false, IsAvailable: true),
        new(AppRoutes.Workspaces, "Workspaces", NavigationGroup.General,
            "Create and organise isolated research workspaces.", RequiresWorkspace: false, IsAvailable: true),

        new(AppRoutes.ResearchStarter, "Research Starter", NavigationGroup.ResearchManagement,
            "Define the topic, problem statement, aim, objectives and scope.", RequiresWorkspace: true, IsAvailable: true),
        new(AppRoutes.ResearchTemplates, "Research Templates", NavigationGroup.ResearchManagement,
            "Manage default, institutional and custom document structures.", RequiresWorkspace: true, IsAvailable: true),
        new(AppRoutes.SourcesEvidence, "Sources and Evidence", NavigationGroup.ResearchManagement,
            "Build an academic source library and manage project evidence.", RequiresWorkspace: true, IsAvailable: true),

        new(AppRoutes.AiAssistant, "AI Research Assistant", NavigationGroup.ResearchTools,
            "Ask grounded questions about your research and indexed sources.", RequiresWorkspace: true, IsAvailable: true),
        new(AppRoutes.ResearchWriter, "Research Writer", NavigationGroup.ResearchTools,
            "Write sections manually, with AI assistance, or in hybrid mode.", RequiresWorkspace: true, IsAvailable: true),
        new(AppRoutes.DiagramStudio, "Diagram Studio", NavigationGroup.ResearchTools,
            "Design UML, architecture, ERD, methodology and chart diagrams.", RequiresWorkspace: true, IsAvailable: true),
        new(AppRoutes.LiteratureMatrix, "Literature Review Matrix", NavigationGroup.ResearchTools,
            "Compare studies, existing systems, research gaps and synthesis.", RequiresWorkspace: true, IsAvailable: true),
        new(AppRoutes.QuestionnairesData, "Questionnaires and Data", NavigationGroup.ResearchTools,
            "Build questionnaires, enter responses, import Excel/CSV datasets and map to objectives.", RequiresWorkspace: true, IsAvailable: true),
        new(AppRoutes.ResearchAnalysis, "Research Analysis", NavigationGroup.ResearchTools,
            "Deterministic statistical summaries, inferential tests, visualizations and academic findings.", RequiresWorkspace: true, IsAvailable: true),

        new(AppRoutes.ReferencesCitations, "References and Citations", NavigationGroup.Documentation,
            "Manage academic references, citations and formatted bibliographies.", RequiresWorkspace: true, IsAvailable: true),
        new(AppRoutes.ExportDocuments, "Export Documents", NavigationGroup.Documentation,
            "Compile and export formatted DOCX and PDF academic manuscripts.", RequiresWorkspace: true, IsAvailable: true),

        new(AppRoutes.AiProviders, "AI Providers", NavigationGroup.System,
            "Manage personal, local and managed AI connections and model routing.", RequiresWorkspace: false, IsAvailable: true),
        new(AppRoutes.PlansBilling, "Plans & Billing", NavigationGroup.System,
            "Compare plans, manage subscriptions, AI credits, checkout and invoices.", RequiresWorkspace: false, IsAvailable: true),
        new(AppRoutes.Settings, "Settings", NavigationGroup.System,
            "Appearance, fonts, cache and local data preferences.", RequiresWorkspace: false, IsAvailable: true),
        new(AppRoutes.HelpAbout, "Help and About", NavigationGroup.System,
            "Keyboard shortcuts, application information and support.", RequiresWorkspace: false, IsAvailable: true)
    ];

    private static readonly NavigationDestination[] ProfileDestinations =
    [
        new(AppRoutes.MyProfile, "My Profile", NavigationGroup.System,
            "Personal and academic researcher profile details.", RequiresWorkspace: false, IsAvailable: true, ShowInSidebar: false),
        new(AppRoutes.AccountSecurity, "Account and Security", NavigationGroup.System,
            "Authenticator, recovery codes, sessions and inactivity locking.", RequiresWorkspace: false, IsAvailable: true, ShowInSidebar: false),
        new(AppRoutes.WorkspaceOverview, "Workspace Overview", NavigationGroup.General,
            "Details, storage and module shortcuts for the active workspace.", RequiresWorkspace: true, IsAvailable: true, ShowInSidebar: false)
    ];

    private static readonly NavigationDestination[] AllWithProfile = [.. Destinations, .. ProfileDestinations];

    /// <summary>The 13 primary sidebar navigation destinations.</summary>
    public static IReadOnlyList<NavigationDestination> All => Destinations;

    /// <summary>All navigable destinations, including profile and security pages accessed from the toolbar dropdown.</summary>
    public static IReadOnlyList<NavigationDestination> AllNavigable => AllWithProfile;

    public static string HomeRoute => AppRoutes.Dashboard;

    public static NavigationDestination? Find(string? key) =>
        key is null ? null : AllWithProfile.FirstOrDefault(d => string.Equals(d.Key, key, StringComparison.OrdinalIgnoreCase));

    public static NavigationDestination Get(string key) =>
        Find(key) ?? throw new ArgumentException($"Unknown navigation route '{key}'.", nameof(key));

    public static IEnumerable<IGrouping<NavigationGroup, NavigationDestination>> Grouped() =>
        Destinations.GroupBy(d => d.Group).OrderBy(g => g.Key);

    public static string GetGroupTitle(NavigationGroup group) => group switch
    {
        NavigationGroup.General => "General",
        NavigationGroup.ResearchManagement => "Research Management",
        NavigationGroup.ResearchTools => "Research Tools",
        NavigationGroup.Documentation => "Documentation",
        NavigationGroup.System => "System",
        _ => group.ToString()
    };
}
