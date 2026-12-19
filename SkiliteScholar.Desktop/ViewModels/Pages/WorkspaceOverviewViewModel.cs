using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Platform;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed record WorkspaceModuleLink(string Title, string Description, string Glyph, string RouteKey, string StatusLabel);

public sealed partial class WorkspaceOverviewViewModel : PageViewModel
{
    private readonly IWorkspaceService _workspaceService;
    private readonly IResearchStarterService _starterService;
    private readonly IResearchTemplateService _templateService;
    private readonly IAcademicSourceService _sourceService;
    private readonly IResearchTraceabilityService _traceabilityService;
    private readonly IWorkspaceContext _workspaceContext;
    private readonly INavigationService _navigationService;
    private readonly IFolderLauncher _folderLauncher;
    private readonly INotificationService _notifications;
    private readonly ILogger<WorkspaceOverviewViewModel> _logger;

    public WorkspaceOverviewViewModel(
        IWorkspaceService workspaceService,
        IResearchStarterService starterService,
        IResearchTemplateService templateService,
        IAcademicSourceService sourceService,
        IResearchTraceabilityService traceabilityService,
        IWorkspaceContext workspaceContext,
        INavigationService navigationService,
        IFolderLauncher folderLauncher,
        INotificationService notifications,
        ILogger<WorkspaceOverviewViewModel> logger)
        : base(AppRoutes.WorkspaceOverview)
    {
        _workspaceService = workspaceService;
        _starterService = starterService;
        _templateService = templateService;
        _sourceService = sourceService;
        _traceabilityService = traceabilityService;
        _workspaceContext = workspaceContext;
        _navigationService = navigationService;
        _folderLauncher = folderLauncher;
        _notifications = notifications;
        _logger = logger;

        ModuleLinks =
        [
            new("Research Starter", "Topic, problem statement, aim, objectives and custom fields.", Glyphs.ResearchStarter, AppRoutes.ResearchStarter, "Available"),
            new("Research Templates", "Default, institutional DOCX and custom structures.", Glyphs.Templates, AppRoutes.ResearchTemplates, "Available"),
            new("Sources and Evidence", "Academic literature library, notes, and project evidence.", Glyphs.Sources, AppRoutes.SourcesEvidence, "Available"),
            new("AI Research Assistant", "Grounded Q&A using local embeddings and context.", Glyphs.AiAssistant, AppRoutes.AiAssistant, "Available"),
            new("Research Writer", "Manual, AI-assisted and hybrid section drafting.", Glyphs.Writer, AppRoutes.ResearchWriter, "Available"),
            new("Diagram Studio", "UML, ERD, architecture, methodology & data diagrams with direct report insertion.", Glyphs.Diagram, AppRoutes.DiagramStudio, "Available"),
            new("Literature Review Matrix", "Compare studies, existing systems, research gaps & synthesis.", Glyphs.Matrix, AppRoutes.LiteratureMatrix, "Available"),
            new("References and Citations", "Numbered citations and bibliography.", Glyphs.References, AppRoutes.ReferencesCitations, "Available"),
            new("Export Documents", "Compiled DOCX & PDF academic manuscript export with cover page, TOC & bibliography.", Glyphs.Export, AppRoutes.ExportDocuments, "Available")
        ];
    }

    public IReadOnlyList<WorkspaceModuleLink> ModuleLinks { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(HasWorkspace), nameof(WorkspaceTitle), nameof(WorkspaceDescription),
        nameof(ResearchModeText), nameof(StatusText), nameof(CreatedText),
        nameof(UpdatedText), nameof(LastOpenedText), nameof(StorageUsageText), nameof(StoragePath))]
    public partial WorkspaceDto? Workspace { get; set; }

    public bool HasWorkspace => Workspace is not null;

    [ObservableProperty] public partial string ProgressSectionsCompletedText { get; set; } = "0 / 0 required";
    [ObservableProperty] public partial string ProgressEmptyRequiredText { get; set; } = "0 empty";
    [ObservableProperty] public partial string ProgressWordCountText { get; set; } = "0 words";
    [ObservableProperty] public partial string ProgressCitationsText { get; set; } = "0 cited · 0 unresolved";
    [ObservableProperty] public partial string ProgressReviewIssuesText { get; set; } = "0 open";
    [ObservableProperty] public partial string ProgressObjectivesText { get; set; } = "0 / 0 covered";
    [ObservableProperty] public partial string ProgressLastModifiedText { get; set; } = "Not yet modified";

    public string WorkspaceTitle => Workspace?.Title ?? "No workspace selected";

    public string WorkspaceDescription => string.IsNullOrWhiteSpace(Workspace?.ShortDescription)
        ? "No description provided for this workspace."
        : Workspace.ShortDescription;

    public string ResearchDisciplineText => "Software Development";

    public string ResearchModeText => Workspace?.ResearchMode switch
    {
        ResearchMode.Manual => "Manual",
        ResearchMode.AiAssisted => "AI-Assisted",
        ResearchMode.Hybrid => "Hybrid",
        _ => "—"
    };

    public string StatusText => Workspace?.Status == WorkspaceStatus.Archived ? "Archived" : "Active";

    public string CreatedText => Workspace?.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "—";

    public string UpdatedText => Workspace?.UpdatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "—";

    public string LastOpenedText => Workspace?.LastOpenedUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "—";

    public string StorageUsageText => Workspace is null ? "0 bytes" : DashboardViewModel.FormatBytes(Workspace.StorageBytes);

    public string StoragePath => Workspace?.StorageDirectoryPath ?? "—";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResearchStarterStatusText), nameof(ResearchStarterActionLabel))]
    public partial ResearchStarterStatus StarterStatus { get; set; } = ResearchStarterStatus.NotStarted;

    public string ResearchStarterStatusText => StarterStatus switch
    {
        ResearchStarterStatus.Ready => "Ready",
        ResearchStarterStatus.Draft => "Draft (in progress)",
        _ => "Not Started"
    };

    public string ResearchStarterActionLabel => StarterStatus switch
    {
        ResearchStarterStatus.Ready => "Edit Research Starter",
        ResearchStarterStatus.Draft => "Continue Research Setup",
        _ => "Start Research Setup"
    };

    [ObservableProperty]
    public partial string ResearchTemplateStatusText { get; set; } = "No Template";

    [ObservableProperty]
    public partial string ResearchTemplateDetailsText { get; set; } = "Choose built-in, upload DOCX, or create manually";

    [ObservableProperty]
    public partial string ResearchTemplateActionLabel { get; set; } = "Configure Template";

    [ObservableProperty]
    public partial string LibrarySummaryText { get; set; } = "0 academic sources · 0 project evidence items";

    protected override async Task OnNavigatedToAsync()
    {
        _workspaceContext.Changed += OnWorkspaceContextChanged;
        await LoadAsync();
    }

    public override void OnNavigatedFrom()
    {
        _workspaceContext.Changed -= OnWorkspaceContextChanged;
    }

    [RelayCommand]
    private void NavigateToModule(string? routeKey)
    {
        if (!string.IsNullOrWhiteSpace(routeKey))
        {
            _navigationService.NavigateTo(routeKey);
        }
    }

    [RelayCommand]
    private void OpenWorkspaces() => _navigationService.NavigateTo(AppRoutes.Workspaces);

    [RelayCommand]
    private void OpenFolder()
    {
        if (Workspace is null)
        {
            return;
        }

        if (!_folderLauncher.TryOpenFolder(Workspace.StorageDirectoryPath, out var error))
        {
            _notifications.ShowError("Unable to open folder", error ?? string.Empty);
        }
    }

    [RelayCommand]
    private async Task CloseWorkspaceAsync()
    {
        await _workspaceService.CloseActiveAsync();
        _navigationService.NavigateTo(AppRoutes.Workspaces);
    }

    private async Task LoadAsync()
    {
        var active = _workspaceContext.Current;
        if (active is null)
        {
            Workspace = null;
            return;
        }

        await RunBusyAsync(async () =>
        {
            Workspace = await _workspaceService.GetByIdAsync(active.Id);
            if (Workspace is not null)
            {
                StarterStatus = await _starterService.GetStatusAsync(active.Id);
                try
                {
                    var prog = await _traceabilityService.GetDocumentProgressAsync(active.Id);
                    ProgressSectionsCompletedText = $"{prog.CompletedRequiredSectionsCount} / {prog.RequiredSectionsCount} required ({prog.OptionalSectionsCount} optional)";
                    ProgressEmptyRequiredText = $"{prog.EmptyRequiredSectionsCount} empty · {prog.SectionsRequiringReviewCount} in progress";
                    ProgressWordCountText = $"{prog.TotalWordCount:N0} words";
                    ProgressCitationsText = $"{prog.CitedReferencesCount} cited · {prog.UnresolvedCitationsCount} unresolved";
                    ProgressReviewIssuesText = $"{prog.OpenReviewIssuesCount} open issue(s)";
                    ProgressObjectivesText = $"{prog.CoveredObjectivesCount} / {prog.TotalObjectivesCount} traced";
                    ProgressLastModifiedText = prog.LastDocumentModifiedUtc.HasValue
                        ? prog.LastDocumentModifiedUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                        : "Not yet modified";
                }
                catch { }
                var templates = await _templateService.ListForWorkspaceAsync(active.Id);
                var activeTemplate = templates.FirstOrDefault(t => t.Status == TemplateStatus.Active);
                var draftTemplate = templates.FirstOrDefault(t => t.Status == TemplateStatus.Draft);

                if (activeTemplate is not null)
                {
                    var origin = activeTemplate.Origin switch
                    {
                        TemplateOrigin.BuiltIn => "Built-In Copy",
                        TemplateOrigin.ImportedDocx => "Imported DOCX",
                        TemplateOrigin.ImportedPdf => "Imported PDF",
                        _ => "Manual"
                    };
                    ResearchTemplateStatusText = $"Active · {activeTemplate.Name}";
                    ResearchTemplateDetailsText = $"{origin} · {activeTemplate.SectionCount} sections · Updated {activeTemplate.UpdatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}";
                    ResearchTemplateActionLabel = "Edit Template";
                }
                else if (draftTemplate is not null)
                {
                    ResearchTemplateStatusText = $"Draft · {draftTemplate.Name}";
                    ResearchTemplateDetailsText = $"{draftTemplate.SectionCount} sections · Not yet activated";
                    ResearchTemplateActionLabel = "Continue Template";
                }
                else
                {
                    ResearchTemplateStatusText = "No Template";
                    ResearchTemplateDetailsText = "Choose built-in, upload DOCX, or create manually";
                    ResearchTemplateActionLabel = "Configure Template";
                }

                var libStats = await _sourceService.GetWorkspaceStatsAsync(active.Id);
                LibrarySummaryText = $"{libStats.TotalSources} academic source(s) ({libStats.FullTextSources} full-text, {libStats.MetadataOnlySources} metadata-only) · {libStats.TotalEvidence} evidence item(s)";
            }
        }, "Loading workspace overview…", "Could not load workspace details.", _logger);
    }

    private void OnWorkspaceContextChanged(object? sender, EventArgs e)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        dispatcher?.BeginInvoke(async () => await LoadAsync());
    }
}
