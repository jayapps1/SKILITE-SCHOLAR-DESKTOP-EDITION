using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Domain.Diagrams;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>
/// Phase 8 Intelligent Diagram Studio ViewModel (three-panel collapsible layout).
/// Supports manual node/edge/syntax editing (Guest + Starter + Paid), AI diagram generation &amp; refinement
/// (Starter/Companion/Platinum), revision history &amp; restore, SVG/PNG/JSON export,
/// and mandatory direct insertion &amp; dynamic synchronization into Research Writer sections.
/// </summary>
public sealed partial class DiagramStudioViewModel : PageViewModel, IDisposable
{
    private readonly IWorkspaceContext _workspaceContext;
    private readonly IDiagramStudioService _diagramService;
    private readonly IDiagramRenderingEngine _renderer;
    private readonly IDocumentFigureService _figureService;
    private readonly IResearchDocumentService _documentService;
    private readonly IUnifiedReferenceLibraryService _referenceLibrary;
    private readonly IAiProviderProfileService _providerProfileService;
    private readonly ICurrentUserContext _currentUser;
    private readonly IFeatureAccessPolicy _featureAccess;
    private readonly INavigationService _navigationService;
    private readonly IDialogService _dialogService;
    private readonly INotificationService _notifications;
    private readonly ILogger<DiagramStudioViewModel> _logger;
    private bool _disposed;

    public DiagramStudioViewModel(
        IWorkspaceContext workspaceContext,
        IDiagramStudioService diagramService,
        IDiagramRenderingEngine renderer,
        IDocumentFigureService figureService,
        IResearchDocumentService documentService,
        IUnifiedReferenceLibraryService referenceLibrary,
        IAiProviderProfileService providerProfileService,
        ICurrentUserContext currentUser,
        IFeatureAccessPolicy featureAccess,
        INavigationService navigationService,
        IDialogService dialogService,
        INotificationService notifications,
        ILogger<DiagramStudioViewModel> logger)
        : base(AppRoutes.DiagramStudio)
    {
        _workspaceContext = workspaceContext;
        _diagramService = diagramService;
        _renderer = renderer;
        _figureService = figureService;
        _documentService = documentService;
        _referenceLibrary = referenceLibrary;
        _providerProfileService = providerProfileService;
        _currentUser = currentUser;
        _featureAccess = featureAccess;
        _navigationService = navigationService;
        _dialogService = dialogService;
        _notifications = notifications;
        _logger = logger;

        SupportedDiagramTypes = _renderer.GetSupportedTypes();
        _workspaceContext.Changed += OnWorkspaceChanged;
        _currentUser.Changed += OnCurrentUserChanged;
    }

    public IReadOnlyList<DiagramTypeDescriptor> SupportedDiagramTypes { get; }
    public IReadOnlyList<DiagramLayoutDirection> LayoutDirections { get; } = Enum.GetValues<DiagramLayoutDirection>();
    public IReadOnlyList<AiDiagramAction> AiActions { get; } = Enum.GetValues<AiDiagramAction>();

    public ObservableCollection<DiagramArtifactDto> Diagrams { get; } = [];
    public ObservableCollection<DiagramRevisionDto> Revisions { get; } = [];
    public ObservableCollection<ResearchDocumentSectionSummaryDto> ReportSections { get; } = [];
    public ObservableCollection<WorkspaceReferenceDto> WorkspaceReferences { get; } = [];
    public ObservableCollection<AiProviderProfileDto> ConfiguredProviders { get; } = [];

    [ObservableProperty] public partial bool HasActiveWorkspace { get; set; }
    [ObservableProperty] public partial string WorkspaceTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsLeftPanelExpanded { get; set; } = true;
    [ObservableProperty] public partial bool IsRightPanelExpanded { get; set; } = true;
    [ObservableProperty] public partial string SearchQuery { get; set; } = string.Empty;
    [ObservableProperty] public partial int CanvasZoomPercent { get; set; } = 100;

    // Active Diagram Editor State
    [ObservableProperty] public partial DiagramArtifactDto? SelectedDiagram { get; set; }
    [ObservableProperty] public partial Guid? EditDiagramId { get; set; }
    [ObservableProperty] public partial string EditTitle { get; set; } = "New System Architecture";
    [ObservableProperty] public partial DiagramType EditDiagramType { get; set; } = DiagramType.SystemArchitecture;
    [ObservableProperty] public partial DiagramLayoutDirection EditLayoutDirection { get; set; } = DiagramLayoutDirection.TopToBottom;
    [ObservableProperty] public partial string EditCaption { get; set; } = "Proposed System Architecture";
    [ObservableProperty] public partial string EditDescription { get; set; } = string.Empty;
    [ObservableProperty] public partial string EditSourceAttribution { get; set; } = string.Empty;
    [ObservableProperty] public partial string EditSourceSyntax { get; set; } = string.Empty;
    [ObservableProperty] public partial string? PreviewPngPath { get; set; }
    [ObservableProperty] public partial string ValidationStatusText { get; set; } = "Ready";

    // Target Report Section & AI Generation State
    [ObservableProperty] public partial ResearchDocumentSectionSummaryDto? TargetReportSection { get; set; }
    [ObservableProperty] public partial WorkspaceReferenceDto? LinkedReference { get; set; }
    [ObservableProperty] public partial AiDiagramAction SelectedAiAction { get; set; } = AiDiagramAction.GenerateDiagram;
    [ObservableProperty] public partial AiProviderProfileDto? SelectedProviderProfile { get; set; }
    [ObservableProperty] public partial string AiInstructions { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IncludeAcademicExplanation { get; set; } = true;
    [ObservableProperty] public partial bool AuthorizeExternalTransmission { get; set; } = true;
    [ObservableProperty] public partial string? GeneratedExplanationPreview { get; set; }
    [ObservableProperty] public partial bool IsGeneratingAi { get; set; }

    public bool CanUseAiDiagrams => _featureAccess.Evaluate(AppFeature.AiResearchAssistant).IsAllowed;
    public string GuestRestrictionMessage => FeatureAccessPolicy.GuestAiRestrictionMessage;

    private DiagramDefinitionModel _workingDefinition = DiagramDefinitionModel.Empty(DiagramType.SystemArchitecture);

    protected override async Task OnNavigatedToAsync()
    {
        OnPropertyChanged(nameof(CanUseAiDiagrams));
        await LoadWorkspaceDataAsync();
    }

    partial void OnSearchQueryChanged(string value) => _ = LoadWorkspaceDataAsync();

    partial void OnSelectedDiagramChanged(DiagramArtifactDto? value)
    {
        if (value is null) return;
        EditDiagramId = value.Id;
        EditTitle = value.Title;
        EditDiagramType = value.DiagramType;
        EditLayoutDirection = value.LayoutDirection;
        EditCaption = value.Caption;
        EditDescription = value.Description ?? string.Empty;
        EditSourceAttribution = value.SourceAttribution ?? string.Empty;
        EditSourceSyntax = value.SourceSyntax;
        PreviewPngPath = value.RenderedPngFullPath;
        _workingDefinition = value.Definition;
        ValidationStatusText = $"Rev {value.CurrentRevisionNumber} · Linked in {value.LinkedFigureCount} report figure(s)";
        if (string.IsNullOrWhiteSpace(PreviewPngPath))
            ValidationStatusText += " · PNG preview unavailable; the complete SVG is retained.";
        _ = LoadRevisionsAsync(value.Id);
    }

    [RelayCommand]
    private async Task LoadWorkspaceDataAsync()
    {
        var active = _workspaceContext.Current;
        if (active is null)
        {
            HasActiveWorkspace = false;
            WorkspaceTitle = string.Empty;
            Diagrams.Clear();
            ReportSections.Clear();
            return;
        }

        HasActiveWorkspace = true;
        WorkspaceTitle = active.Name;

        await RunBusyAsync(async () =>
        {
            var list = await _diagramService.ListForWorkspaceAsync(active.Id, SearchQuery);
            var keepId = SelectedDiagram?.Id;
            Diagrams.Clear();
            foreach (var d in list) Diagrams.Add(d);

            var doc = await _documentService.GetOrInitializeForWorkspaceAsync(active.Id);
            ReportSections.Clear();
            foreach (var s in doc.Sections.Where(x => !x.IsArchivedByTemplateSync)) ReportSections.Add(s);
            TargetReportSection ??= ReportSections.FirstOrDefault();

            var refs = await _referenceLibrary.ListForWorkspaceAsync(active.Id);
            WorkspaceReferences.Clear();
            foreach (var r in refs) WorkspaceReferences.Add(r);

            if (CanUseAiDiagrams && ConfiguredProviders.Count == 0)
            {
                var profiles = await _providerProfileService.ListForCurrentResearcherAsync();
                foreach (var p in profiles.Where(x => x.IsEnabled)) ConfiguredProviders.Add(p);
                SelectedProviderProfile = ConfiguredProviders.FirstOrDefault(p => p.IsDefaultGeneration) ?? ConfiguredProviders.FirstOrDefault();
            }

            SelectedDiagram = keepId.HasValue ? Diagrams.FirstOrDefault(d => d.Id == keepId.Value) : Diagrams.FirstOrDefault();
            if (SelectedDiagram is null) CreateNewStarterDiagram();
        }, "Loading Diagram Studio…", "Could not load diagrams for this workspace.", _logger);
    }

    [RelayCommand]
    private void CreateNewStarterDiagram()
    {
        EditDiagramId = null;
        _workingDefinition = _renderer.CreateStarterTemplate(EditDiagramType);
        EditTitle = $"{EditDiagramType} Diagram";
        EditCaption = $"Proposed {EditDiagramType} for {WorkspaceTitle}";
        EditDescription = string.Empty;
        EditSourceAttribution = string.Empty;
        EditSourceSyntax = _renderer.GenerateSourceSyntax(_workingDefinition);
        ValidationStatusText = "Starter template loaded — edit syntax or properties, then Save.";
    }

    [RelayCommand]
    private async Task SaveDiagramAndSyncFiguresAsync()
    {
        if (_workspaceContext.Current is null) return;
        var parsed = _renderer.TryParseSourceSyntax(EditDiagramType, EditSourceSyntax);
        var defToSave = (parsed ?? _workingDefinition) with { DiagramType = EditDiagramType, LayoutDirection = EditLayoutDirection };

        try
        {
            var saved = await _diagramService.SaveDiagramAsync(new SaveDiagramArtifactRequest(
                _workspaceContext.Current.Id,
                EditDiagramId,
                EditTitle,
                EditDiagramType,
                DiagramOrigin.Manual,
                EditLayoutDirection,
                EditCaption,
                defToSave,
                EditSourceSyntax,
                EditDescription,
                EditSourceAttribution,
                LinkedReference?.Id));

            // Dynamic Editable Relationship: automatically update all linked figures in Research Writer!
            var syncedCount = await _figureService.SyncLinkedFiguresForDiagramAsync(_workspaceContext.Current.Id, saved.Id);
            PreviewPngPath = saved.RenderedPngFullPath;
            ValidationStatusText = $"Saved Rev {saved.CurrentRevisionNumber} · Synced {syncedCount} linked report figure(s).";
            if (string.IsNullOrWhiteSpace(PreviewPngPath))
                ValidationStatusText += " PNG preview unavailable; the complete SVG is retained.";
            _notifications.ShowSuccess("Diagram saved", syncedCount > 0
                ? $"Saved Rev {saved.CurrentRevisionNumber} and updated {syncedCount} linked figure(s) in your manuscript."
                : $"Saved \"{saved.Title}\" (Rev {saved.CurrentRevisionNumber}).");

            await LoadWorkspaceDataAsync();
            SelectedDiagram = Diagrams.FirstOrDefault(d => d.Id == saved.Id);
        }
        catch (Exception ex)
        {
            ValidationStatusText = ex.Message;
            _notifications.ShowWarning("Could not save diagram", ex.Message);
        }
    }

    [RelayCommand]
    private async Task GenerateAiDiagramAndOptionallyInsertAsync(string? mode)
    {
        if (!CanUseAiDiagrams || _workspaceContext.Current is null) return;
        IsGeneratingAi = true;
        ValidationStatusText = $"Generating {EditDiagramType} via AI…";
        try
        {
            var preview = await _diagramService.GenerateAiDiagramPreviewAsync(new AiDiagramGenerationRequest(
                _workspaceContext.Current.Id,
                EditDiagramType,
                SelectedAiAction,
                TargetReportSection?.Id,
                EditDiagramId,
                AiInstructions,
                EditLayoutDirection,
                SelectedProviderProfile?.Id,
                null,
                AuthorizeExternalTransmission,
                IncludeAcademicExplanation));

            if (!preview.Succeeded)
            {
                ValidationStatusText = preview.ErrorMessage ?? "AI generation failed.";
                _notifications.ShowWarning("AI Diagram failed", ValidationStatusText);
                return;
            }

            _workingDefinition = preview.Definition;
            EditTitle = preview.SuggestedTitle;
            EditCaption = preview.SuggestedCaption;
            EditSourceSyntax = preview.SourceSyntax;
            GeneratedExplanationPreview = preview.SuggestedExplanation;

            if (string.Equals(mode, "insert", StringComparison.OrdinalIgnoreCase) && TargetReportSection is not null)
            {
                // Reuse existing DiagramId when updating the currently selected diagram to prevent duplicate artifacts
                var targetDiagramId = SelectedDiagram?.Id;
                var saved = await _diagramService.SaveDiagramAsync(new SaveDiagramArtifactRequest(
                    _workspaceContext.Current.Id, targetDiagramId, EditTitle, EditDiagramType, DiagramOrigin.AiGenerated,
                    EditLayoutDirection, EditCaption, _workingDefinition, EditSourceSyntax, EditDescription,
                    EditSourceAttribution, LinkedReference?.Id));

                var fig = await _figureService.InsertDiagramIntoSectionAsync(new InsertFigureIntoReportRequest(
                    _workspaceContext.Current.Id, TargetReportSection.Id, saved.Id, saved.Caption,
                    GeneratedExplanationPreview, saved.SourceAttribution, saved.LinkedReferenceId));

                _notifications.ShowSuccess("Inserted into Report", $"Generated and inserted {fig.FigureNumberLabel} directly into \"{fig.SectionHeading}\".");
                await LoadWorkspaceDataAsync();
                SelectedDiagram = Diagrams.FirstOrDefault(d => d.Id == saved.Id);
            }
            else
            {
                ValidationStatusText = "AI preview generated — review syntax/caption, then Save or Insert into Report.";
                _notifications.ShowSuccess("AI Diagram preview ready", "Review the generated diagram and click Save or Insert into Report.");
            }
        }
        catch (Exception ex)
        {
            ValidationStatusText = ex.Message;
            _notifications.ShowWarning("AI Diagram error", ex.Message);
        }
        finally
        {
            IsGeneratingAi = false;
        }
    }

    [RelayCommand]
    private async Task InsertSelectedDiagramIntoReportAsync()
    {
        if (_workspaceContext.Current is null || SelectedDiagram is null || TargetReportSection is null)
        {
            _notifications.ShowWarning("Select diagram & section", "Save a diagram and select a destination report section first.");
            return;
        }

        try
        {
            var fig = await _figureService.InsertDiagramIntoSectionAsync(new InsertFigureIntoReportRequest(
                _workspaceContext.Current.Id,
                TargetReportSection.Id,
                SelectedDiagram.Id,
                EditCaption,
                GeneratedExplanationPreview,
                EditSourceAttribution,
                LinkedReference?.Id));

            _notifications.ShowSuccess("Figure inserted", $"Inserted {fig.FigureNumberLabel} directly into \"{fig.SectionHeading}\".");
            await LoadWorkspaceDataAsync();
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not insert figure", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ExportSvgAsync()
    {
        if (_workspaceContext.Current is null || SelectedDiagram is null) return;
        var dlg = new SaveFileDialog { Title = "Export Sanitized SVG", Filter = "SVG Image (*.svg)|*.svg", FileName = $"{SelectedDiagram.Title}.svg" };
        if (dlg.ShowDialog() != true) return;
        var (svg, _, _, _) = await _diagramService.ExportDiagramAssetsAsync(_workspaceContext.Current.Id, SelectedDiagram.Id);
        await File.WriteAllTextAsync(dlg.FileName, svg, Encoding.UTF8);
        _notifications.ShowSuccess("SVG exported", $"Exported sanitized SVG to {Path.GetFileName(dlg.FileName)}.");
    }

    [RelayCommand]
    private async Task ExportPngAsync()
    {
        if (_workspaceContext.Current is null || SelectedDiagram is null) return;
        var dlg = new SaveFileDialog { Title = "Export High-Resolution PNG", Filter = "PNG Image (*.png)|*.png", FileName = $"{SelectedDiagram.Title}.png" };
        if (dlg.ShowDialog() != true) return;
        var (_, png, _, _) = await _diagramService.ExportDiagramAssetsAsync(_workspaceContext.Current.Id, SelectedDiagram.Id);
        if (png is { Length: > 0 })
        {
            await File.WriteAllBytesAsync(dlg.FileName, png);
            _notifications.ShowSuccess("PNG exported", $"Exported PNG to {Path.GetFileName(dlg.FileName)}.");
        }
    }

    [RelayCommand]
    private async Task RestoreDiagramRevisionAsync(DiagramRevisionDto? rev)
    {
        if (_workspaceContext.Current is null || SelectedDiagram is null || rev is null) return;
        var restored = await _diagramService.RestoreRevisionAsync(_workspaceContext.Current.Id, SelectedDiagram.Id, rev.Id);
        await _figureService.SyncLinkedFiguresForDiagramAsync(_workspaceContext.Current.Id, restored.Id);
        _notifications.ShowSuccess("Revision restored", $"Restored Revision {rev.RevisionNumber} and synced linked report figures.");
        await LoadWorkspaceDataAsync();
    }

    [RelayCommand] private void ToggleLeftPanel() => IsLeftPanelExpanded = !IsLeftPanelExpanded;
    [RelayCommand] private void ToggleRightPanel() => IsRightPanelExpanded = !IsRightPanelExpanded;
    [RelayCommand] private void ZoomIn() => CanvasZoomPercent = Math.Min(200, CanvasZoomPercent + 15);
    [RelayCommand] private void ZoomOut() => CanvasZoomPercent = Math.Max(60, CanvasZoomPercent - 15);
    [RelayCommand] private void ResetZoom() => CanvasZoomPercent = 100;
    [RelayCommand] private void OpenWorkspaces() => _navigationService.NavigateTo(AppRoutes.Workspaces);
    [RelayCommand] private void OpenResearchWriter() => _navigationService.NavigateTo(AppRoutes.ResearchWriter);

    private async Task LoadRevisionsAsync(Guid diagramId)
    {
        if (_workspaceContext.Current is null) return;
        try
        {
            var revs = await _diagramService.ListRevisionsAsync(_workspaceContext.Current.Id, diagramId);
            Revisions.Clear();
            foreach (var r in revs) Revisions.Add(r);
        }
        catch { }
    }

    private async void OnWorkspaceChanged(object? sender, EventArgs e) => await LoadWorkspaceDataAsync();
    private void OnCurrentUserChanged(object? sender, EventArgs e) => OnPropertyChanged(nameof(CanUseAiDiagrams));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _workspaceContext.Changed -= OnWorkspaceChanged;
        _currentUser.Changed -= OnCurrentUserChanged;
    }
}
