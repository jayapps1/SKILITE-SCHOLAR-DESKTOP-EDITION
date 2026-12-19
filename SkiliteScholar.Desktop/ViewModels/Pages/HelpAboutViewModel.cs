using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.About;
using SkiliteScholar.Application.Abstractions.Platform;
using SkiliteScholar.Application.Abstractions.Storage;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Desktop.Services;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed record KeyboardShortcut(string Keys, string Action);

public sealed record HelpTopic(string Glyph, string Title, string Description, string? QuickRoute = null, string? QuickActionLabel = null);

/// <summary>
/// Offline user guidance, keyboard shortcuts, privacy &amp; recovery documentation, and application diagnostics.
/// </summary>
public sealed partial class HelpAboutViewModel : PageViewModel
{
    private readonly IFolderLauncher _folderLauncher;
    private readonly IApplicationPaths _paths;
    private readonly INotificationService _notifications;
    private readonly INavigationService _navigationService;

    public HelpAboutViewModel(
        ApplicationInfo applicationInfo,
        IFolderLauncher folderLauncher,
        IApplicationPaths paths,
        INotificationService notifications,
        INavigationService navigationService)
        : base(AppRoutes.HelpAbout)
    {
        ApplicationInfo = applicationInfo;
        _folderLauncher = folderLauncher;
        _paths = paths;
        _notifications = notifications;
        _navigationService = navigationService;
    }

    public ApplicationInfo ApplicationInfo { get; }

    public string DataDirectory => _paths.RootDirectory;

    public IReadOnlyList<KeyboardShortcut> Shortcuts { get; } =
    [
        new("Ctrl + B", "Expand or collapse the navigation sidebar"),
        new("Alt + Left", "Go back to the previous page"),
        new("Ctrl + 1", "Open the Dashboard"),
        new("Ctrl + ,", "Open Settings"),
        new("Ctrl + S", "Save the active Research Writer section immediately"),
        new("F1", "Open Help and About")
    ];

    public IReadOnlyList<HelpTopic> Topics { get; } =
    [
        new(Glyphs.Dashboard, "Getting Started (Guest & Starter)",
            "You can explore and complete manual research immediately in Guest Mode without creating an account. To unlock personal or local AI providers and semantic RAG, create a free Starter account using your phone number and an authenticator app — any workspaces created in Guest Mode can be safely transferred into your new Starter profile.",
            AppRoutes.Workspaces, "Open Workspaces"),

        new(Glyphs.Workspaces, "Creating a Research Workspace",
            "Every software development research project lives in its own isolated workspace with dedicated SQLite records, files, templates, sources, diagrams, matrices, and export history. Switch between projects anytime from the top toolbar or Workspaces page.",
            AppRoutes.Workspaces, "Manage Workspaces"),

        new(Glyphs.ForRoute(AppRoutes.ResearchStarter), "Using Research Starter",
            "Complete the structured six-step Research Starter (project title, problem statement, aim, objectives, research questions, scope, technologies, and dynamic custom fields). This structured context guides Research Templates, Traceability, Literature Matrix objective coverage, and AI drafting.",
            AppRoutes.ResearchStarter, "Open Research Starter"),

        new(Glyphs.Templates, "Configuring Research Templates (Built-In, DOCX or PDF)",
            "Choose the built-in software engineering template, create a custom hierarchy manually, or import your institution's official DOCX or PDF guidelines. Only one template is active per workspace and drives the Research Writer outline.",
            AppRoutes.ResearchTemplates, "Open Templates"),

        new(Glyphs.References, "Uploading Academic Papers & Managing References",
            "Click Add Reference in References & Citations to upload PDF, DOCX, or TXT papers, import BibTeX/RIS/EndNote files, search by DOI/title, or enter references manually. Uploaded papers automatically sync with Sources & Evidence and prepare text chunks for offline keyword and semantic RAG search.",
            AppRoutes.ReferencesCitations, "Open References"),

        new(Glyphs.Key, "Configuring a Personal or Local AI Provider",
            "Starter users can connect their own OpenAI, Gemini, Anthropic, OpenAI-compatible, or local Ollama providers in AI Providers. API keys are encrypted locally with Windows DPAPI (CurrentUser) and are never uploaded or logged. Guests cannot configure AI credentials.",
            AppRoutes.AiProviders, "Configure AI Providers"),

        new(Glyphs.Writer, "Using Research Writer & AI Draft Assistant",
            "Draft each template section in the native rich-text editor with automatic debounced autosave, crash recovery snapshots, live citation style switching (IEEE, APA 7th, Harvard, Vancouver), version history comparison/restore, and quick commands (/cite, /literature, /compare, /diagram, /uml, /erd).",
            AppRoutes.ResearchWriter, "Open Research Writer"),

        new(Glyphs.Diagram, "Creating Diagrams & Literature Matrices",
            "Build UML, Architecture, ERD, Methodology, and quantitative Chart diagrams offline in Diagram Studio, and organize studies or comparative system analyses in Literature Review Matrix. Insert figures and tables directly into Research Writer sections with automatic dynamic numbering and update sync.",
            AppRoutes.DiagramStudio, "Open Diagram Studio"),

        new(Glyphs.Export, "Compiling & Exporting Academic Documents (DOCX & PDF)",
            "Use Export Documents to configure your academic cover page, institutional formatting presets, Roman/Arabic pagination, Table of Contents, List of Figures, List of Tables, and scoped bibliography. Export an individual section, single chapter, selected chapters, or your complete project to editable DOCX or paginated PDF completely offline.",
            AppRoutes.ExportDocuments, "Open Export Documents"),

        new(Glyphs.Shield, "Account Recovery & Security Guidance",
            "Local accounts use your phone number as an identifier and 6-digit TOTP codes from Google Authenticator, Microsoft Authenticator, or compatible apps. Store your 10 single-use recovery codes safely offline. If TOTP codes fail, ensure automatic date/time sync is enabled on both Windows and your phone. Losing both authenticator and all recovery codes makes a local account unrecoverable.",
            AppRoutes.AccountSecurity, "Account & Security"),

        new(Glyphs.Lock, "Privacy & Offline Operation",
            "All research manuscripts, sources, citations, matrices, diagrams, and exports are stored locally on your Windows PC. Manual research, editing, diagramming, and DOCX/PDF export work 100% offline with zero AI credits. External AI transmission happens only when explicitly triggered by a registered researcher.",
            AppRoutes.Settings, "Open Settings"),

        new(Glyphs.Logs, "Troubleshooting & Diagnostics",
            "If an operation fails, diagnostic details (redacted of API keys, TOTP secrets, and recovery codes) are recorded in the local Logs folder. Check Pre-Export Validation or Manuscript Review to inspect missing figures, broken citations, or outdated tables before exporting.")
    ];

    [RelayCommand]
    private void OpenLogsFolder()
    {
        if (!_folderLauncher.TryOpenFolder(_paths.LogsDirectory, out var error))
        {
            _notifications.ShowError("Unable to open logs folder", error ?? string.Empty);
        }
    }

    [RelayCommand]
    private void OpenDataFolder()
    {
        if (!_folderLauncher.TryOpenFolder(_paths.RootDirectory, out var error))
        {
            _notifications.ShowError("Unable to open data folder", error ?? string.Empty);
        }
    }

    [RelayCommand]
    private void OpenSettings() => _navigationService.NavigateTo(AppRoutes.Settings);

    [RelayCommand]
    private void NavigateToTopic(string? routeKey)
    {
        if (!string.IsNullOrWhiteSpace(routeKey))
        {
            _navigationService.NavigateTo(routeKey);
        }
    }
}
