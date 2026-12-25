using SkiliteScholar.Application.Navigation;

namespace SkiliteScholar.Desktop.Services;

/// <summary>
/// Segoe Fluent Icons glyphs used for navigation destinations and shared UI concepts.
/// </summary>
public static class Glyphs
{
    public const string Menu = "\uE700";
    public const string Back = "\uE72B";
    public const string Dashboard = "\uF246";
    public const string Workspaces = "\uE8B7";
    public const string ResearchStarter = "\uEA80";
    public const string Templates = "\uE8A1";
    public const string Sources = "\uE8F1";
    public const string AiAssistant = "\uE8F2";
    public const string Writer = "\uE70F";
    public const string Diagram = "\uEC26";
    public const string Matrix = "\uE8A9";
    public const string Questionnaires = "\uE9D9";
    public const string References = "\uE82D";
    public const string Export = "\uEDE1";
    public const string Settings = "\uE713";
    public const string Help = "\uE897";
    public const string Document = "\uE8A5";
    public const string Database = "\uEE94";
    public const string Folder = "\uE838";
    public const string History = "\uE81C";
    public const string Progress = "\uE9D2";
    public const string Key = "\uE8D7";
    public const string Font = "\uE8D2";
    public const string Info = "\uE946";
    public const string Add = "\uE710";
    public const string Refresh = "\uE72C";
    public const string ChevronRight = "\uE76C";
    public const string Sun = "\uE706";
    public const string Moon = "\uE708";
    public const string System = "\uE7F8";
    public const string Logs = "\uE9F9";
    public const string Person = "\uE77B";
    public const string Shield = "\uE72E";
    public const string Lock = "\uE72E";
    public const string SignOut = "\uE7E8";
    public const string Copy = "\uE8C8";
    public const string Save = "\uE74E";
    public const string Print = "\uE749";

    public static string ForRoute(string routeKey) => routeKey switch
    {
        AppRoutes.Dashboard => Dashboard,
        AppRoutes.Workspaces => Workspaces,
        AppRoutes.ResearchStarter => ResearchStarter,
        AppRoutes.ResearchTemplates => Templates,
        AppRoutes.SourcesEvidence => Sources,
        AppRoutes.AiAssistant => AiAssistant,
        AppRoutes.ResearchWriter => Writer,
        AppRoutes.DiagramStudio => Diagram,
        AppRoutes.LiteratureMatrix => Matrix,
        AppRoutes.QuestionnairesData => Questionnaires,
        AppRoutes.ResearchAnalysis => "\uE9D2",
        AppRoutes.ReferencesCitations => References,
        AppRoutes.ExportDocuments => Export,
        AppRoutes.Settings => Settings,
        AppRoutes.AiProviders => "\uE950",
        AppRoutes.PlansBilling => "\uE8C7",
        AppRoutes.HelpAbout => Help,
        AppRoutes.MyProfile => Person,
        AppRoutes.AccountSecurity => Shield,
        AppRoutes.WorkspaceOverview => Workspaces,
        _ => Info
    };
}
