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
        ILogger<DiagramStudioViewModel> logger,
        IVisualAttachmentService? visualAttachments = null,
        VisualSectionSelection? visualSectionSelection = null)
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
        _visualAttachments = visualAttachments;
        _visualSectionSelection = visualSectionSelection;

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
    [ObservableProperty] public partial bool IsRightPanelExpanded { get; set; }
    [ObservableProperty] public partial string SearchQuery { get; set; } = string.Empty;
    [ObservableProperty] public partial int CanvasZoomPercent { get; set; } = 100;

    // Active Diagram Editor State
    [ObservableProperty] public partial DiagramArtifactDto? SelectedDiagram { get; set; }
    [ObservableProperty] public partial Guid? EditDiagramId { get; set; }
    [ObservableProperty] public partial string EditTitle { get; set; } = "New academic diagram";
    [ObservableProperty] public partial DiagramType EditDiagramType { get; set; } = DiagramType.ConceptualFramework;
    [ObservableProperty] public partial DiagramLayoutDirection EditLayoutDirection { get; set; } = DiagramLayoutDirection.TopToBottom;
    [ObservableProperty] public partial string EditCaption { get; set; } = "Proposed research diagram";
    [ObservableProperty] public partial string EditDescription { get; set; } = string.Empty;
    [ObservableProperty] public partial string EditSourceAttribution { get; set; } = string.Empty;
    [ObservableProperty] public partial string EditSourceSyntax { get; set; } = string.Empty;
    [ObservableProperty] public partial string? PreviewPngPath { get; set; }
    [ObservableProperty] public partial object? PreviewImage { get; set; }
    [ObservableProperty] public partial bool IsSourceExpanded { get; set; }
    public double CanvasZoomFactor => CanvasZoomPercent / 100.0;
    partial void OnCanvasZoomPercentChanged(int value) => OnPropertyChanged(nameof(CanvasZoomFactor));
    [ObservableProperty] public partial string? SvgPreviewPath { get; set; }
    partial void OnPreviewPngPathChanged(string? value)
    {
        var svg = string.Equals(Path.GetExtension(value), ".svg", StringComparison.OrdinalIgnoreCase);
        SvgPreviewPath = svg ? value : null;
        PreviewImage = null; // The view validates and decodes local raster bytes asynchronously.
    }
    [ObservableProperty] public partial string ValidationStatusText { get; set; } = "Ready";

    // Target Report Section & AI Generation State
    [ObservableProperty] public partial ResearchDocumentSectionSummaryDto? TargetReportSection { get; set; }
    [ObservableProperty] public partial WorkspaceReferenceDto? LinkedReference { get; set; }
    [ObservableProperty] public partial AiDiagramAction SelectedAiAction { get; set; } = AiDiagramAction.GenerateDiagram;
    [ObservableProperty] public partial AiProviderProfileDto? SelectedProviderProfile { get; set; }
    partial void OnSelectedProviderProfileChanged(AiProviderProfileDto? value) => AuthorizeExternalTransmission = false;
    [ObservableProperty] public partial string AiInstructions { get; set; } = string.Empty;
    [ObservableProperty] public partial bool AutoSelectDiagramType { get; set; } = true;
    [ObservableProperty] public partial bool IncludeAcademicExplanation { get; set; } = true;
    [ObservableProperty] public partial bool AuthorizeExternalTransmission { get; set; }
    [ObservableProperty] public partial string? GeneratedExplanationPreview { get; set; }
    [ObservableProperty] public partial bool IsGeneratingAi { get; set; }

    public bool CanUseAiDiagrams => _featureAccess.Evaluate(AppFeature.AiResearchAssistant).IsAllowed;
    public string GuestRestrictionMessage => FeatureAccessPolicy.GuestAiRestrictionMessage;

    private DiagramDefinitionModel _workingDefinition = DiagramDefinitionModel.Empty(DiagramType.ConceptualFramework);
    private DiagramOrigin _workingOrigin = DiagramOrigin.Manual;
    private bool _hasAiProposal;
    private readonly Dictionary<Guid, (int Revision, string? Explanation)> _diagramExplanations = [];
    partial void OnEditSourceSyntaxChanged(string value)
    {
        if (_hasAiProposal && value != _renderer.GenerateSourceSyntax(_workingDefinition))
        { _hasAiProposal = false; GeneratedExplanationPreview = null; }
    }

    protected override async Task OnNavigatedToAsync()
    {
        _studioActive = true;
        OnPropertyChanged(nameof(CanUseAiDiagrams));
        await LoadWorkspaceDataAsync();
    }

    partial void OnSearchQueryChanged(string value) => _ = LoadWorkspaceDataAsync();

    partial void OnSelectedDiagramChanged(DiagramArtifactDto? value)
    {
        if (value is null) return;
        SelectedVisualEvidence = null;
        EditDiagramId = value.Id;
        EditTitle = value.Title;
        EditDiagramType = value.DiagramType;
        EditLayoutDirection = value.LayoutDirection;
        EditCaption = value.Caption;
        EditDescription = value.Description ?? string.Empty;
        EditSourceAttribution = value.SourceAttribution ?? string.Empty;
        EditSourceSyntax = value.SourceSyntax;
        PreviewPngPath = value.RenderedPngFullPath ?? value.RenderedSvgFullPath;
        _workingDefinition = value.Definition;
        _workingOrigin = value.Origin; _hasAiProposal = false;
        GeneratedExplanationPreview = _diagramExplanations.TryGetValue(value.Id, out var explanation)
            && explanation.Revision == value.CurrentRevisionNumber ? explanation.Explanation : null;
        UpdateVisualDestinationSuggestion();
        ValidationStatusText = $"Rev {value.CurrentRevisionNumber} · Linked in {value.LinkedFigureCount} report figure(s)";
        if (string.IsNullOrWhiteSpace(PreviewPngPath))
            ValidationStatusText += " · PNG preview unavailable; the complete SVG is retained.";
        _ = LoadRevisionsAsync(value.Id);
        _ = LoadDiagramDestinationAsync(value);
    }

    [RelayCommand]
    private async Task LoadWorkspaceDataAsync()
    {
        var active = _workspaceContext.Current;
        var scope = CaptureStudioScope();
        var load = ++_libraryLoad;
        if (active is null || !IsStudioScopeCurrent(scope))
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
            if (!IsStudioScopeCurrent(scope) || load != _libraryLoad) return;
            var keepId = SelectedDiagram?.Id;
            Diagrams.Clear();
            foreach (var d in list.Where(d => d.RendererVersion != "UploadedVisualEvidence-1.0")) Diagrams.Add(d);

            var doc = await _documentService.GetOrInitializeForWorkspaceAsync(active.Id);
            if (!IsStudioScopeCurrent(scope) || load != _libraryLoad) return;
            ReportSections.Clear();
            foreach (var s in doc.Sections.Where(x => !x.IsArchivedByTemplateSync)) ReportSections.Add(s);
            var writerSelection = _visualSectionSelection?.Get(scope.Owner, scope.Workspace);
            if (writerSelection.HasValue) TargetReportSection = ReportSections.FirstOrDefault(s => s.Id == writerSelection.Value);
            if (TargetReportSection is not null)
                TargetReportSection = ReportSections.FirstOrDefault(s => s.Id == TargetReportSection.Id);

            var refs = await _referenceLibrary.ListForWorkspaceAsync(active.Id);
            if (!IsStudioScopeCurrent(scope) || load != _libraryLoad) return;
            WorkspaceReferences.Clear();
            foreach (var r in refs) WorkspaceReferences.Add(r);

            if (CanUseAiDiagrams && ConfiguredProviders.Count == 0)
            {
                var profiles = await _providerProfileService.ListForCurrentResearcherAsync();
                if (!IsStudioScopeCurrent(scope) || load != _libraryLoad) return;
                foreach (var p in profiles.Where(x => x.IsEnabled)) ConfiguredProviders.Add(p);
                SelectedProviderProfile = ConfiguredProviders.FirstOrDefault(p => p.IsDefaultGeneration) ?? ConfiguredProviders.FirstOrDefault();
            }

            SelectedDiagram = keepId.HasValue ? Diagrams.FirstOrDefault(d => d.Id == keepId.Value) : Diagrams.FirstOrDefault();
            if (SelectedDiagram is null && SelectedVisualEvidence is null) CreateNewStarterDiagram();
            await LoadVisualLibraryAsync(scope.Workspace);
            UpdateVisualDestinationSuggestion();
        }, "Loading Diagram Studio…", "Could not load diagrams for this workspace.", _logger);
    }

    [RelayCommand]
    private void CreateNewStarterDiagram()
    {
        SelectedDiagram = null; SelectedVisualEvidence = null; _hasAiProposal = false; _workingOrigin = DiagramOrigin.Manual;
        GeneratedExplanationPreview = null;
        EditDiagramId = null;
        _workingDefinition = _renderer.CreateStarterTemplate(EditDiagramType);
        EditTitle = $"{EditDiagramType} Diagram";
        EditCaption = $"Proposed {EditDiagramType} for {WorkspaceTitle}";
        EditDescription = string.Empty;
        EditSourceAttribution = string.Empty;
        EditSourceSyntax = _renderer.GenerateSourceSyntax(_workingDefinition);
        PreviewImage = null; SvgPreviewPath = null;
        ValidationStatusText = "Illustrative starter loaded. Replace example concepts/data and review the source before saving; it is not research evidence.";
    }

    [RelayCommand]
    private async Task SaveDiagramAndSyncFiguresAsync()
    {
        if (_workspaceContext.Current is null) return;
        var scope = CaptureStudioScope();
        if (!IsStudioScopeCurrent(scope)) return;
        if (SelectedVisualEvidence is not null)
        {
            try { await SaveSelectedVisualMetadataAsync(); }
            catch (Exception ex) { if (IsStudioScopeCurrent(scope)) _notifications.ShowWarning("Metadata not saved", ex.Message); }
            return;
        }
        var parsed = string.Equals(EditSourceSyntax, _renderer.GenerateSourceSyntax(_workingDefinition), StringComparison.Ordinal)
            ? _workingDefinition : _renderer.TryParseSourceSyntax(EditDiagramType, EditSourceSyntax);
        if (parsed is null)
        {
            _notifications.ShowWarning("Source could not be validated", "The current source is unsupported or invalid. No previous definition was silently saved in its place.");
            return;
        }
        var defToSave = (parsed ?? _workingDefinition) with { DiagramType = EditDiagramType, LayoutDirection = EditLayoutDirection,
            OriginalSourceEvidenceId = _workingDefinition.OriginalSourceEvidenceId };
        var capturedSaveSource = EditSourceSyntax; var capturedSaveId = EditDiagramId;
        var capturedProposal = _hasAiProposal; var capturedExplanation = GeneratedExplanationPreview;

        try
        {
            var saved = await _diagramService.SaveDiagramAsync(new SaveDiagramArtifactRequest(
                scope.Workspace,
                EditDiagramId,
                EditTitle,
                EditDiagramType,
                _workingOrigin,
                EditLayoutDirection,
                EditCaption,
                defToSave,
                EditSourceSyntax,
                EditDescription,
                EditSourceAttribution,
                LinkedReference?.Id,
                RevisionLabel: _hasAiProposal ? "Accepted AI proposal" : "Researcher-edited revision",
                ExpectedConcurrencyVersion: SelectedDiagram?.ConcurrencyVersion));

            if (!IsStudioScopeCurrent(scope)) return;
            if (capturedProposal) _diagramExplanations[saved.Id] = (saved.CurrentRevisionNumber, capturedExplanation);
            if (capturedSaveSource != EditSourceSyntax || capturedSaveId != EditDiagramId)
            { _notifications.ShowSuccess("Captured revision saved", "The saved revision is available in the library. Newer editor changes were retained."); return; }

            // A saved revision is available for review; inserted occurrences remain pinned until explicit sync.
            PreviewPngPath = saved.RenderedPngFullPath;
            ValidationStatusText = $"Saved Rev {saved.CurrentRevisionNumber} · Existing manuscript figures retain their approved revision.";
            if (string.IsNullOrWhiteSpace(PreviewPngPath))
                ValidationStatusText += " PNG preview unavailable; the complete SVG is retained.";
            _notifications.ShowSuccess("Diagram saved", $"Saved \"{saved.Title}\" (Rev {saved.CurrentRevisionNumber}). Review updates in Writer before replacing inserted figures.");

            await LoadWorkspaceDataAsync();
            SelectedDiagram = Diagrams.FirstOrDefault(d => d.Id == saved.Id);
        }
        catch (Exception ex)
        {
            if (!IsStudioScopeCurrent(scope)) return;
            ValidationStatusText = ex.Message;
            _notifications.ShowWarning("Could not save diagram", ex.Message);
        }
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task GenerateAiDiagramAndOptionallyInsertAsync(string? mode, CancellationToken ct)
    {
        if (IsGeneratingAi || !CanUseAiDiagrams || _workspaceContext.Current is null) return;
        var scope = CaptureStudioScope();
        if (!IsStudioScopeCurrent(scope)) return;
        Guid? staticOriginal = null;
        if (SelectedVisualEvidence is { } staticVisual)
        {
            if (SelectedAiAction != AiDiagramAction.GenerateDiagram)
            { ValidationStatusText = "This original image has no editable model. Refinement requires actual editable source."; return; }
            if (!await _dialogService.ConfirmAsync("Create a separate diagram?",
                "This static image cannot be edited as a diagram model. Generate a separate proposed diagram from your description? The original will be retained; this is not a verified reconstruction of its contents.",
                "Create Separate Diagram", "Keep Original") || !IsStudioScopeCurrent(scope)) return;
            staticOriginal = staticVisual.EvidenceId;
        }
        if (AutoSelectDiagramType && SelectedAiAction == AiDiagramAction.GenerateDiagram)
        {
            var suggestion = DiagramClassification.Suggest(null, AiInstructions);
            if (suggestion.Type.HasValue)
            {
                if (!SupportedDiagramTypes.Any(t => t.Type == suggestion.Type.Value))
                { ValidationStatusText = "This requested notation has no native renderer. Upload an exported PNG/SVG, or explicitly choose a supported alternative."; return; }
                EditDiagramType = suggestion.Type.Value;
            }
            else if (suggestion.Reason.StartsWith("Several", StringComparison.Ordinal))
            { ValidationStatusText = suggestion.Reason; return; }
        }
        IsGeneratingAi = true;
        var capturedAction = SelectedAiAction; var capturedType = EditDiagramType; var capturedInstructions = AiInstructions;
        var capturedProvider = SelectedProviderProfile?.Id; var capturedSection = TargetReportSection?.Id;
        var capturedDiagram = EditDiagramId; var capturedSource = EditSourceSyntax;
        var capturedTitle = EditTitle; var capturedCaption = EditCaption;
        var capturedVisual = SelectedVisualEvidence?.EvidenceId;
        bool EditorCurrent() => capturedDiagram == EditDiagramId && capturedSource == EditSourceSyntax
            && capturedTitle == EditTitle && capturedCaption == EditCaption && capturedVisual == SelectedVisualEvidence?.EvidenceId
            && capturedAction == SelectedAiAction && capturedType == EditDiagramType && capturedInstructions == AiInstructions
            && capturedProvider == SelectedProviderProfile?.Id && capturedSection == TargetReportSection?.Id;
        ValidationStatusText = $"Generating {EditDiagramType} via AI…";
        try
        {
            var preview = await _diagramService.GenerateAiDiagramPreviewAsync(new AiDiagramGenerationRequest(
                scope.Workspace,
                EditDiagramType,
                SelectedAiAction,
                TargetReportSection?.Id,
                SelectedAiAction == AiDiagramAction.GenerateDiagram ? null : EditDiagramId,
                AiInstructions,
                EditLayoutDirection,
                SelectedProviderProfile?.Id,
                null,
                AuthorizeExternalTransmission,
                IncludeAcademicExplanation), ct);

            if (!IsStudioScopeCurrent(scope)) return;

            if (!preview.Succeeded)
            {
                ValidationStatusText = preview.ErrorMessage ?? "AI generation failed.";
                _notifications.ShowWarning("AI Diagram failed", ValidationStatusText);
                return;
            }

            var rendered = await Task.Run(() => _renderer.Render(preview.Definition, includePng: true), ct);
            if (!IsStudioScopeCurrent(scope)) return;
            if (!EditorCurrent()) { ValidationStatusText = "Diagram result was not applied because the selection or draft changed. Current edits are preserved."; return; }
            _workingDefinition = preview.Definition with { OriginalSourceEvidenceId = capturedAction == AiDiagramAction.GenerateDiagram
                ? staticOriginal : _workingDefinition.OriginalSourceEvidenceId };
            if (SelectedAiAction == AiDiagramAction.GenerateDiagram)
            {
                SelectedDiagram = null; SelectedVisualEvidence = null; EditDiagramId = null; LinkedReference = null;
                EditDescription = "Separate AI-assisted proposed diagram; not verified implementation evidence or an edit of an uploaded original.";
                EditSourceAttribution = "AI-assisted diagram (researcher review required).";
            }
            _workingOrigin = DiagramOrigin.AiGenerated;
            EditTitle = preview.SuggestedTitle; EditCaption = preview.SuggestedCaption;
            EditSourceSyntax = preview.SourceSyntax; GeneratedExplanationPreview = preview.SuggestedExplanation;
            _hasAiProposal = true;
            PreviewPngPath = null;
            SvgPreviewPath = null;
            if (rendered.PngBytes is { Length: > 0 })
            {
                using var stream = new MemoryStream(rendered.PngBytes);
                var bitmap = new System.Windows.Media.Imaging.BitmapImage();
                bitmap.BeginInit(); bitmap.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze(); PreviewImage = bitmap;
            }
            else PreviewImage = null;
            ValidationStatusText = rendered.PngBytes is { Length: > 0 }
                ? "Proposed revision — review the visual and caption, then Save. Insert separately after approval."
                : "Visual preview unavailable. SVG/source retained; review renderer limitations before saving.";
            _notifications.ShowSuccess("Diagram proposal ready", ValidationStatusText);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (IsStudioScopeCurrent(scope)) ValidationStatusText = "Diagram generation cancelled. Saved originals and manuscript figures are preserved.";
        }
        catch (Exception ex)
        {
            if (!IsStudioScopeCurrent(scope)) return;
            ValidationStatusText = ex.Message;
            _notifications.ShowWarning("AI Diagram error", ex.Message);
        }
        finally
        {
            if (IsStudioScopeCurrent(scope)) IsGeneratingAi = false;
        }
    }

    [RelayCommand]
    private async Task InsertSelectedDiagramIntoReportAsync()
    {
        if (_workspaceContext.Current is null || TargetReportSection is null || (SelectedDiagram is null && SelectedVisualEvidence is null))
        {
            _notifications.ShowWarning("Select diagram & section", "Save a diagram and select a destination report section first.");
            return;
        }

        try
        {
            if (SelectedVisualEvidence is not null)
            {
                await InsertSelectedVisualAsync();
                return;
            }
            var fig = await _figureService.InsertDiagramIntoSectionAsync(new InsertFigureIntoReportRequest(
                _workspaceContext.Current.Id,
                TargetReportSection.Id,
                SelectedDiagram!.Id,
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
        _notifications.ShowSuccess("Revision restored", $"Restored Revision {rev.RevisionNumber} as a new revision. Existing manuscript figures were preserved.");
        await LoadWorkspaceDataAsync();
    }

    [RelayCommand] private void ToggleLeftPanel() => IsLeftPanelExpanded = !IsLeftPanelExpanded;
    [RelayCommand] private void ToggleRightPanel() => IsRightPanelExpanded = !IsRightPanelExpanded;
    [RelayCommand] private void ZoomIn() => CanvasZoomPercent = Math.Min(400, CanvasZoomPercent + 15);
    [RelayCommand] private void ZoomOut() => CanvasZoomPercent = Math.Max(10, CanvasZoomPercent - 15);
    [RelayCommand] private void ResetZoom() => CanvasZoomPercent = 100;
    [RelayCommand] private void OpenWorkspaces() => _navigationService.NavigateTo(AppRoutes.Workspaces);
    [RelayCommand] private void OpenResearchWriter() => _navigationService.NavigateTo(AppRoutes.ResearchWriter);

    private async Task LoadRevisionsAsync(Guid diagramId)
    {
        if (_workspaceContext.Current is null) return;
        try
        {
            var scope = CaptureStudioScope();
            var revs = await _diagramService.ListRevisionsAsync(_workspaceContext.Current.Id, diagramId);
            if (!IsStudioScopeCurrent(scope) || SelectedDiagram?.Id != diagramId) return;
            Revisions.Clear();
            foreach (var r in revs) Revisions.Add(r);
        }
        catch { }
    }

    private void OnWorkspaceChanged(object? sender, EventArgs e)
    {
        if (!_studioDispatcher.CheckAccess()) { _studioDispatcher.BeginInvoke(() => OnWorkspaceChanged(sender, e)); return; }
        ClearStudioScope();
        if (_studioActive) _ = LoadWorkspaceDataAsync();
    }
    private void OnCurrentUserChanged(object? sender, EventArgs e)
    {
        if (!_studioDispatcher.CheckAccess()) { _studioDispatcher.BeginInvoke(() => OnCurrentUserChanged(sender, e)); return; }
        OnPropertyChanged(nameof(CanUseAiDiagrams));
        OnWorkspaceChanged(sender, e);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _workspaceContext.Changed -= OnWorkspaceChanged;
        _currentUser.Changed -= OnCurrentUserChanged;
    }
}
