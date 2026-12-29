using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Controls;
using System.Windows.Documents;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using SkiliteScholar.Application.Abstractions.Storage;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Literature;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class SelectableChapterItem : ObservableObject
{
    public ResearchDocumentSectionSummaryDto Section { get; }
    [ObservableProperty] public partial bool IsSelected { get; set; } = true;
    public SelectableChapterItem(ResearchDocumentSectionSummaryDto section) => Section = section;
}

public sealed partial class SelectableRecoveredSectionItem : ObservableObject
{
    public DocxRecoveredSectionDto Recovered { get; }
    [ObservableProperty] public partial bool IsSelected { get; set; }
    public SelectableRecoveredSectionItem(DocxRecoveredSectionDto recovered)
    {
        Recovered = recovered;
        IsSelected = recovered.IsSelectedForImport;
    }

    public string MappingSummary => Recovered.TargetSectionHeading is not null
        ? $"→ {Recovered.TargetSectionHeading}"
        : "→ Create New Section";
}

/// <summary>
/// Phase 9A &amp; 9B Export Documents ViewModel:
/// Academic Cover Page Designer, Institutional Formatting &amp; Presets, Flexible Scope Selector,
/// Real Paginated Document Preview (matching PDF pagination), Pre-Export Validation,
/// Cancellable DOCX &amp; PDF Export, Native Print Dialog, and Persistent Export History.
/// </summary>
public sealed partial class ExportDocumentsViewModel : PageViewModel, IDisposable
{
    private readonly IWorkspaceContext _workspaceContext;
    private readonly IDocumentExportProfileService _profileService;
    private readonly IDocumentExportOrchestrator _orchestrator;
    private readonly IDocxRoundTripService _roundTripService;
    private readonly IDocumentComparisonService _comparisonService;
    private readonly IResearchDocumentService _documentService;
    private readonly ICurrentUserContext _currentUser;
    private readonly INavigationService _navigationService;
    private readonly IDialogService _dialogService;
    private readonly INotificationService _notifications;
    private readonly ILogger<ExportDocumentsViewModel> _logger;
    private readonly IManuscriptCitationRepairService? _citationRepairService;
    private readonly IUnifiedReferenceLibraryService? _referenceLibrary;
    private readonly IDocumentCitationService? _citationService;
    private readonly IWorkspaceStorageService? _workspaceStorage;
    private CancellationTokenSource? _exportCts;
    private bool _disposed;
    private bool _suppressCitationStyleSync;
    private readonly Dictionary<Guid, HashSet<Guid>> _retainedChapterSelectionByWorkspace = new();
    private Guid? _lastLoadedWorkspaceId;

    public ExportDocumentsViewModel(
        IWorkspaceContext workspaceContext,
        IDocumentExportProfileService profileService,
        IDocumentExportOrchestrator orchestrator,
        IDocxRoundTripService roundTripService,
        IDocumentComparisonService comparisonService,
        IResearchDocumentService documentService,
        ICurrentUserContext currentUser,
        INavigationService navigationService,
        IDialogService dialogService,
        INotificationService notifications,
        ILogger<ExportDocumentsViewModel> logger,
        IManuscriptCitationRepairService? citationRepairService = null,
        IUnifiedReferenceLibraryService? referenceLibrary = null,
        IDocumentCitationService? citationService = null,
        IWorkspaceStorageService? workspaceStorage = null,
        ReferenceMetadataChanges? metadataChanges = null)
        : base(AppRoutes.ExportDocuments)
    {
        _workspaceContext = workspaceContext;
        _profileService = profileService;
        _orchestrator = orchestrator;
        _roundTripService = roundTripService;
        _comparisonService = comparisonService;
        _documentService = documentService;
        _currentUser = currentUser;
        _navigationService = navigationService;
        _dialogService = dialogService;
        _notifications = notifications;
        _logger = logger;
        _citationRepairService = citationRepairService;
        _referenceLibrary = referenceLibrary;
        _citationService = citationService;
        _workspaceStorage = workspaceStorage;
        _metadataChanges = metadataChanges;
        if (_metadataChanges is not null) _metadataChanges.Changed += OnReferenceMetadataChanged;

        InstitutionalPresets = _profileService.GetInstitutionalPresets();
        _workspaceContext.Changed += OnWorkspaceChanged;
        _currentUser.Changed += OnCurrentUserChanged;
    }

    public string? ActiveWorkspaceRootPath
    {
        get
        {
            var ws = _workspaceContext.Current;
            if (ws is null || _workspaceStorage is null) return null;
            return _workspaceStorage.GetWorkspaceRootPath(ws.OwnerResearcherId, ws.Id);
        }
    }

    public IReadOnlyList<InstitutionalFormattingPresetDto> InstitutionalPresets { get; }
    public IReadOnlyList<ExportScopeKind> ExportScopes { get; } = Enum.GetValues<ExportScopeKind>();
    public IReadOnlyList<ExportFormat> ExportFormats { get; } = Enum.GetValues<ExportFormat>();
    public IReadOnlyList<DocxExportMode> DocxExportModes { get; } = Enum.GetValues<DocxExportMode>();
    public IReadOnlyList<TrackedChangeImportMode> TrackedChangeModes { get; } = Enum.GetValues<TrackedChangeImportMode>();
    public IReadOnlyList<DocxImportActionMode> ImportActionModes { get; } = Enum.GetValues<DocxImportActionMode>();
    public IReadOnlyList<CitationStyleOption> CitationStyles { get; } = Enum.GetValues<CitationStyleOption>();
    public IReadOnlyList<PartialExportCitationPolicy> CitationPolicies { get; } = Enum.GetValues<PartialExportCitationPolicy>();
    public IReadOnlyList<BibliographyInclusionPolicy> BibliographyPolicies { get; } = Enum.GetValues<BibliographyInclusionPolicy>();
    [ObservableProperty] public partial BibliographyInclusionPolicy SelectedBibliographyPolicy { get; set; } = BibliographyInclusionPolicy.CitedInSelectedScope;
    public IReadOnlyList<PaperSizeKind> PaperSizes { get; } = Enum.GetValues<PaperSizeKind>();
    public IReadOnlyList<PageOrientationKind> PageOrientations { get; } = Enum.GetValues<PageOrientationKind>();
    public IReadOnlyList<FigureNumberingMode> FigureNumberingModes { get; } = Enum.GetValues<FigureNumberingMode>();
    public IReadOnlyList<TableNumberingMode> TableNumberingModes { get; } = Enum.GetValues<TableNumberingMode>();

    public ObservableCollection<ResearchDocumentSectionSummaryDto> AllSections { get; } = [];
    public ObservableCollection<SelectableChapterItem> TopChapters { get; } = [];
    public ObservableCollection<ExportValidationIssueDto> ValidationIssues { get; } = [];
    public ObservableCollection<CompiledDocumentPage> PreviewPages { get; } = [];
    public ObservableCollection<CompiledTocEntry> TocEntries { get; } = [];
    public ObservableCollection<DocumentExportHistoryDto> ExportHistory { get; } = [];
    public ObservableCollection<SelectableRecoveredSectionItem> ImportRecoveredSections { get; } = [];
    public ObservableCollection<string> ImportPreviewWarnings { get; } = [];
    public ObservableCollection<WordCommentSummaryDto> ImportDetectedComments { get; } = [];
    public ObservableCollection<StatisticalDiscrepancyDto> ImportStatisticalDiscrepancies { get; } = [];
    public ObservableCollection<DocumentRoundTripImportSummaryDto> WordImportHistory { get; } = [];

    [ObservableProperty] public partial bool HasActiveWorkspace { get; set; }
    [ObservableProperty] public partial string WorkspaceTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string ReadinessSummary { get; set; } = "Compile the workspace to inspect readiness.";
    [ObservableProperty] public partial bool IsExporting { get; set; }
    [ObservableProperty] public partial string ExportProgressText { get; set; } = string.Empty;

    // Scope & Export Options
    [ObservableProperty] public partial ExportScopeKind SelectedScope { get; set; } = ExportScopeKind.CompleteProject;
    [ObservableProperty] public partial ExportFormat SelectedFormat { get; set; } = ExportFormat.Docx;
    [ObservableProperty] public partial DocxExportMode SelectedDocxExportMode { get; set; } = DocxExportMode.EditableResearchDocument;

    // Phase 5: Word Reimport Preview State
    [ObservableProperty] public partial string SelectedImportFilePath { get; set; } = string.Empty;
    [ObservableProperty] public partial bool HasImportPreview { get; set; }
    [ObservableProperty] public partial string ImportSummaryBanner { get; set; } = "Select a Microsoft Word (.docx) file to analyze structure, comments, tracked changes, citations, and statistical integrity before importing.";
    [ObservableProperty] public partial TrackedChangeImportMode SelectedTrackedChangeMode { get; set; } = TrackedChangeImportMode.AcceptFinalVisible;
    [ObservableProperty] public partial DocxImportActionMode SelectedImportActionMode { get; set; } = DocxImportActionMode.ImportAsNewRevision;
    [ObservableProperty] public partial string ImportRevisionLabel { get; set; } = string.Empty;
    private DocxImportPreviewDto? _currentImportPreview;
    [ObservableProperty] public partial ResearchDocumentSectionSummaryDto? SelectedTargetSection { get; set; }
    [ObservableProperty] public partial bool IncludeSubsections { get; set; } = true;
    [ObservableProperty] public partial CitationStyleOption SelectedCitationStyle { get; set; } = CitationStyleOption.APA;
    [ObservableProperty] public partial PartialExportCitationPolicy SelectedCitationPolicy { get; set; } = PartialExportCitationPolicy.PreserveCompleteDocumentNumbering;
    [ObservableProperty] public partial FigureNumberingMode SelectedFigureNumbering { get; set; } = FigureNumberingMode.ChapterBased;
    [ObservableProperty] public partial TableNumberingMode SelectedTableNumbering { get; set; } = TableNumberingMode.ChapterBased;

    // Cover Page & Formatting Profile fields
    [ObservableProperty] public partial InstitutionalFormattingPresetDto? SelectedPreset { get; set; }
    [ObservableProperty] public partial string InstitutionName { get; set; } = string.Empty;
    [ObservableProperty] public partial string Faculty { get; set; } = string.Empty;
    [ObservableProperty] public partial string Department { get; set; } = string.Empty;
    [ObservableProperty] public partial string Programme { get; set; } = string.Empty;
    [ObservableProperty] public partial string ResearchTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string StudentName { get; set; } = string.Empty;
    [ObservableProperty] public partial string IndexNumber { get; set; } = string.Empty;
    [ObservableProperty] public partial string SupervisorName { get; set; } = string.Empty;
    [ObservableProperty] public partial string AcademicYear { get; set; } = string.Empty;
    [ObservableProperty] public partial string Qualification { get; set; } = string.Empty;
    [ObservableProperty] public partial string SubmissionDate { get; set; } = string.Empty;

    [ObservableProperty] public partial PaperSizeKind PaperSize { get; set; } = PaperSizeKind.A4;
    [ObservableProperty] public partial PageOrientationKind Orientation { get; set; } = PageOrientationKind.Portrait;
    [ObservableProperty] public partial string FontFamily { get; set; } = "Times New Roman";
    [ObservableProperty] public partial double BodyFontSizePt { get; set; } = 12.0;
    [ObservableProperty] public partial double LineSpacing { get; set; } = 1.5;
    [ObservableProperty] public partial double MarginTopInches { get; set; } = 1.0;
    [ObservableProperty] public partial double MarginBottomInches { get; set; } = 1.0;
    [ObservableProperty] public partial double MarginLeftInches { get; set; } = 1.25;
    [ObservableProperty] public partial double MarginRightInches { get; set; } = 1.0;
    [ObservableProperty] public partial string HeaderText { get; set; } = string.Empty;
    [ObservableProperty] public partial string FooterText { get; set; } = string.Empty;
    [ObservableProperty] public partial string FormattingSourceBadge { get; set; } = string.Empty;

    [ObservableProperty] public partial bool IncludeCoverPage { get; set; } = true;
    [ObservableProperty] public partial bool IncludeDeclaration { get; set; } = true;
    [ObservableProperty] public partial bool IncludeAcknowledgements { get; set; } = true;
    [ObservableProperty] public partial bool IncludeAbstract { get; set; } = true;
    [ObservableProperty] public partial bool IncludeTableOfContents { get; set; } = true;
    [ObservableProperty] public partial bool IncludeListOfFigures { get; set; } = true;
    [ObservableProperty] public partial bool IncludeListOfTables { get; set; } = true;
    [ObservableProperty] public partial bool IncludeReferences { get; set; } = true;
    [ObservableProperty] public partial bool IncludeAppendices { get; set; } = true;
    [ObservableProperty] public partial bool IncludeDraftWatermark { get; set; }
    [ObservableProperty] public partial bool ChapterPageBreaks { get; set; } = true;
    [ObservableProperty] public partial bool ShowPageBorder { get; set; }

    // Preview State
    [ObservableProperty] public partial CompiledDocumentSnapshot? CurrentSnapshot { get; set; }
    [ObservableProperty] public partial CompiledDocumentPage? SelectedPreviewPage { get; set; }
    [ObservableProperty] public partial string PreviewPageRenderedText { get; set; } = "Click 'Compile & Preview' to inspect paginated pages.";
    [ObservableProperty] public partial double PreviewZoom { get; set; } = 1.0;

    private DocumentExportProfileDto? _loadedProfile;

    protected override async Task OnNavigatedToAsync()
    {
        await LoadWorkspaceExportDataAsync();
    }

    private static string RenderPageText(CompiledDocumentPage page)
    {
        var sb = new StringBuilder();
        if (page.ShowDraftWatermark)
        {
            sb.AppendLine("DRAFT — WORKING COPY");
            sb.AppendLine();
        }

        foreach (var b in page.Blocks)
        {
            if (b.Kind == "table" && b.Table is not null)
            {
                if (!string.IsNullOrWhiteSpace(b.Text)) sb.AppendLine(b.Text);
                sb.AppendLine(string.Join(" | ", b.Table.Headers));
                sb.AppendLine(new string('-', 60));
                foreach (var r in b.Table.Rows.Skip(b.TableStartRowIndex).Take(b.TableRowCount))
                {
                    sb.AppendLine(string.Join(" | ", r));
                }
                if (!string.IsNullOrWhiteSpace(b.Table.SourceAttribution))
                {
                    sb.AppendLine(b.Table.SourceAttribution);
                }
                sb.AppendLine();
            }
            else if (b.Kind == "figure")
            {
                sb.AppendLine(b.Text);
                sb.AppendLine();
            }
            else if (b.Kind is "toc_row" or "lof_row" or "lot_row")
            {
                sb.AppendLine($"{new string(' ', b.IndentLevel * 3)}{b.Text}  .....  {b.RightLabel}");
            }
            else
            {
                sb.AppendLine(b.Text);
                sb.AppendLine();
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static IReadOnlyList<A4PreviewBlockViewItem> BuildVisualPreviewBlocks(CompiledDocumentPage page, string fontFamily)
    {
        var items = new List<A4PreviewBlockViewItem>();
        if (page.ShowDraftWatermark)
        {
            items.Add(new A4PreviewBlockViewItem(
                "watermark", "DRAFT — WORKING COPY", fontFamily, 11.0, true, true, "Center",
                false, false, null, null, null, null, null));
        }

        foreach (var b in page.Blocks)
        {
            if (b.Kind == "table" && b.Table is not null)
            {
                var sliceRows = b.Table.Rows.Skip(b.TableStartRowIndex).Take(b.TableRowCount).ToList();
                var isLastSlice = b.TableStartRowIndex + b.TableRowCount >= b.Table.Rows.Count;
                items.Add(new A4PreviewBlockViewItem(
                    "table", string.Empty, fontFamily, b.FontSizePt, true, false, "Left",
                    IsTable: true, IsFigure: false,
                    Caption: b.Text,
                    SourceAttribution: isLastSlice ? b.Table.SourceAttribution : null,
                    TableHeaders: b.Table.Headers,
                    TableRows: sliceRows,
                    FigurePngBytes: null));
            }
            else if (b.Kind == "figure")
            {
                items.Add(new A4PreviewBlockViewItem(
                    "figure", string.Empty, fontFamily, b.FontSizePt, true, false, "Center",
                    IsTable: false, IsFigure: true,
                    Caption: b.Text,
                    SourceAttribution: b.Figure?.SourceAttribution,
                    TableHeaders: null, TableRows: null,
                    FigurePngBytes: b.Figure?.PngBytes));
            }
            else if (b.Kind is "toc_row" or "lof_row" or "lot_row")
            {
                items.Add(new A4PreviewBlockViewItem(
                    b.Kind, $"{b.Text}  .....  {b.RightLabel}", fontFamily, Math.Max(11.0, b.FontSizePt),
                    b.Bold, b.Italic, "Left", false, false, null, null, null, null, null, b.RightLabel, b.IndentLevel));
            }
            else
            {
                items.Add(new A4PreviewBlockViewItem(
                    b.Kind, b.Text, fontFamily, Math.Max(11.0, b.FontSizePt),
                    b.Bold, b.Italic, b.Alignment, false, false, null, null, null, null, null, null, b.IndentLevel));
            }
        }

        return items;
    }

    partial void OnSelectedPreviewPageChanged(CompiledDocumentPage? value)
    {
        if (value is null)
        {
            PreviewPageRenderedText = "No page selected.";
            return;
        }

        PreviewPageRenderedText = RenderPageText(value);
    }

    private async Task LoadWorkspaceExportDataAsync(CancellationToken ct = default)
    {
        var ws = _workspaceContext.Current;
        HasActiveWorkspace = ws is not null;
        WorkspaceTitle = ws?.Name ?? "No active workspace selected";

        if (ws is null)
        {
            AllSections.Clear();
            TopChapters.Clear();
            ValidationIssues.Clear();
            PreviewPages.Clear();
            ContinuousPreviewPages.Clear();
            EditableReportSections.Clear();
            ReportFigures.Clear();
            ReportTables.Clear();
            ExportHistory.Clear();
            return;
        }

        IsBusy = true;
        try
        {
            var prof = await _profileService.GetOrInitializeProfileAsync(ws.Id, ct);
            ApplyProfileToFields(prof);

            // Load authoritative persisted citation style from ResearchDocument (single source of truth)
            if (_citationService is not null)
            {
                _suppressCitationStyleSync = true;
                try
                {
                    SelectedCitationStyle = await _citationService.GetDocumentCitationStyleAsync(ws.Id, ct);
                }
                finally
                {
                    _suppressCitationStyleSync = false;
                }
            }

            var doc = await _documentService.GetOrInitializeForWorkspaceAsync(ws.Id, ct);
            RebuildSectionCollectionsPreservingSelection(ws.Id, doc.Sections);
            SelectedTargetSection ??= AllSections.FirstOrDefault();

            await RefreshHistoryAsync(ws.Id, ct);
            await CompilePreviewAsync();
            await LoadEditableFinalSectionsAsync(ws.Id, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load Export Documents workspace state.");
            _notifications.ShowWarning("Export setup", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyProfileToFields(DocumentExportProfileDto p)
    {
        _loadedProfile = p;
        InstitutionName = p.InstitutionName;
        Faculty = p.Faculty;
        Department = p.Department;
        Programme = p.Programme;
        ResearchTitle = p.ResearchTitle;
        StudentName = p.StudentName;
        IndexNumber = p.IndexNumber;
        SupervisorName = p.SupervisorName;
        AcademicYear = p.AcademicYear;
        Qualification = p.Qualification;
        SubmissionDate = p.SubmissionDate;
        PaperSize = p.PaperSize;
        Orientation = p.Orientation;
        FontFamily = p.FontFamily;
        BodyFontSizePt = p.BodyFontSizePt;
        LineSpacing = p.LineSpacing;
        MarginTopInches = p.MarginTopInches;
        MarginBottomInches = p.MarginBottomInches;
        MarginLeftInches = p.MarginLeftInches;
        MarginRightInches = p.MarginRightInches;
        HeaderText = p.HeaderText;
        FooterText = p.FooterText;
        FormattingSourceBadge = $"{p.FormattingSource} — {p.PresetName}";
        IncludeCoverPage = p.IncludeCoverPage;
        IncludeDeclaration = p.IncludeDeclaration;
        IncludeAcknowledgements = p.IncludeAcknowledgements;
        IncludeAbstract = p.IncludeAbstract;
        IncludeTableOfContents = p.IncludeTableOfContents;
        IncludeListOfFigures = p.IncludeListOfFigures;
        IncludeListOfTables = p.IncludeListOfTables;
        IncludeReferences = p.IncludeReferences;
        IncludeAppendices = p.IncludeAppendices;
        IncludeDraftWatermark = p.IncludeDraftWatermark;
        ChapterPageBreaks = p.ChapterPageBreaks;
        ShowPageBorder = p.ShowPageBorder;
    }

    [RelayCommand]
    private void OpenWorkspaces() => _navigationService.NavigateTo(AppRoutes.Workspaces);

    [RelayCommand]
    private async Task SaveProfileAndFormattingAsync()
    {
        if (_workspaceContext.Current is null || _loadedProfile is null) return;
        IsBusy = true;
        try
        {
            var updated = _loadedProfile with
            {
                InstitutionName = InstitutionName,
                Faculty = Faculty,
                Department = Department,
                Programme = Programme,
                ResearchTitle = ResearchTitle,
                StudentName = StudentName,
                IndexNumber = IndexNumber,
                SupervisorName = SupervisorName,
                AcademicYear = AcademicYear,
                Qualification = Qualification,
                SubmissionDate = SubmissionDate,
                PaperSize = PaperSize,
                Orientation = Orientation,
                FontFamily = FontFamily,
                BodyFontSizePt = BodyFontSizePt,
                LineSpacing = LineSpacing,
                MarginTopInches = MarginTopInches,
                MarginBottomInches = MarginBottomInches,
                MarginLeftInches = MarginLeftInches,
                MarginRightInches = MarginRightInches,
                HeaderText = HeaderText,
                FooterText = FooterText,
                FormattingSource = FormattingSourceKind.ManualOverride,
                PresetName = "Manual Researcher Formatting",
                IncludeCoverPage = IncludeCoverPage,
                IncludeDeclaration = IncludeDeclaration,
                IncludeAcknowledgements = IncludeAcknowledgements,
                IncludeAbstract = IncludeAbstract,
                IncludeTableOfContents = IncludeTableOfContents,
                IncludeListOfFigures = IncludeListOfFigures,
                IncludeListOfTables = IncludeListOfTables,
                IncludeReferences = IncludeReferences,
                IncludeAppendices = IncludeAppendices,
                IncludeDraftWatermark = IncludeDraftWatermark,
                ChapterPageBreaks = ChapterPageBreaks,
                ShowPageBorder = ShowPageBorder
            };

            var saved = await _profileService.SaveProfileAsync(updated);
            ApplyProfileToFields(saved);
            await CompilePreviewAsync();
            _notifications.ShowSuccess("Formatting saved", "Cover page and academic formatting settings saved for this workspace.");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not save formatting", ex.Message);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task ApplySelectedPresetAsync()
    {
        if (_workspaceContext.Current is null || SelectedPreset is null) return;
        IsBusy = true;
        try
        {
            var saved = await _profileService.ApplyPresetAsync(_workspaceContext.Current.Id, SelectedPreset.Name);
            ApplyProfileToFields(saved);
            await CompilePreviewAsync();
            _notifications.ShowSuccess("Preset applied", $"Applied \"{SelectedPreset.Name}\" without modifying your original template.");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Preset failed", ex.Message);
        }
        finally { IsBusy = false; }
    }

    private void RebuildSectionCollectionsPreservingSelection(Guid workspaceId, IEnumerable<ResearchDocumentSectionSummaryDto> sections)
    {
        // Capture current workspace's checked chapter IDs before clearing so style/refresh/save never wipes user selections
        if (_lastLoadedWorkspaceId == workspaceId && TopChapters.Count > 0)
        {
            _retainedChapterSelectionByWorkspace[workspaceId] = TopChapters
                .Where(c => c.IsSelected)
                .Select(c => c.Section.Id)
                .ToHashSet();
        }

        var hasRetained = _retainedChapterSelectionByWorkspace.TryGetValue(workspaceId, out var retainedSet);
        var activeList = sections.Where(s => !s.IsArchivedByTemplateSync).ToList();
        var validIds = activeList.Select(s => s.Id).ToHashSet();
        if (hasRetained && retainedSet is not null)
        {
            retainedSet.RemoveWhere(id => !validIds.Contains(id));
        }

        AllSections.Clear();
        TopChapters.Clear();
        foreach (var sec in activeList)
        {
            AllSections.Add(sec);
            if (!sec.ParentSectionId.HasValue)
            {
                var item = new SelectableChapterItem(sec)
                {
                    IsSelected = !hasRetained || (retainedSet?.Contains(sec.Id) ?? true)
                };
                TopChapters.Add(item);
            }
        }
        _lastLoadedWorkspaceId = workspaceId;
    }

    [RelayCommand]
    private async Task CompilePreviewAsync()
    {
        if (_workspaceContext.Current is null) return;
        if (!await FlushPendingEditorChangesAsync())
        {
            PreviewPageStatusBarText = "Preview paused: save or resolve pending editor edits first.";
            return;
        }

        if (SelectedScope == ExportScopeKind.SelectedChapters && TopChapters.All(c => !c.IsSelected) && !IncludeCoverPage && !IncludeReferences)
        {
            ContinuousPreviewPages.Clear();
            PreviewPages.Clear();
            PreviewPageStatusBarText = "Select at least one chapter (or front-matter/references) to preview or export.";
            ReadinessSummary = "No chapters selected.";
            OnPropertyChanged(nameof(HasContinuousPages));
            return;
        }

        IsBusy = true;
        try
        {
            var req = BuildCompilationRequest(_workspaceContext.Current.Id);
            var snap = await _orchestrator.CompileAndValidateAsync(req);
            CurrentSnapshot = snap;

            ValidationIssues.Clear();
            foreach (var i in snap.Validation.Issues) ValidationIssues.Add(i);

            var resolvedFont = AcademicFontNormalizer.Normalize(snap.Profile.FontFamily);
            PreviewPages.Clear();
            ContinuousPreviewPages.Clear();
            foreach (var pg in snap.Pages)
            {
                PreviewPages.Add(pg);
                var footerLabel = string.IsNullOrEmpty(pg.FormattedPageNumber)
                    ? string.Empty
                    : pg.FormattedPageNumber;
                ContinuousPreviewPages.Add(new ContinuousA4PageItem(
                    pg.PhysicalPageIndex,
                    footerLabel,
                    pg.SectionBanner,
                    pg.IsCoverPage,
                    pg.IsLandscape,
                    pg.ShowDraftWatermark,
                    RenderPageText(pg),
                    resolvedFont,
                    BuildVisualPreviewBlocks(pg, resolvedFont)));
            }

            ReportFigures.Clear();
            foreach (var f in snap.Figures) ReportFigures.Add(f);

            ReportTables.Clear();
            foreach (var t in snap.Tables) ReportTables.Add(t);

            TocEntries.Clear();
            foreach (var t in snap.TocEntries) TocEntries.Add(t);

            SelectedPreviewPage = PreviewPages.FirstOrDefault();
            PreviewPageStatusBarText = $"{snap.ScopeDescription} · {snap.Pages.Count} page(s) · {snap.EffectiveCitationStyle} · {snap.Bibliography.Count} cited reference(s)";
            ReadinessSummary =
                $"{snap.ScopeDescription} • {snap.Pages.Count} page(s) • {snap.Figures.Count} figure(s) • {snap.Tables.Count} table(s) • {snap.Bibliography.Count} reference(s) • " +
                (snap.Validation.HasBlockingErrors
                    ? $"{snap.Validation.BlockingErrorCount} blocking error(s)"
                    : snap.Validation.WarningCount > 0
                        ? $"{snap.Validation.WarningCount} warning(s)"
                        : "Ready for export");

            OnPropertyChanged(nameof(ValidationPanelToggleLabel));
            OnPropertyChanged(nameof(HasContinuousPages));
            OnPropertyChanged(nameof(HasReportFigures));
            OnPropertyChanged(nameof(HasReportTables));
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Compilation failed", ex.Message);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task ExportDocumentAsync()
    {
        if (_workspaceContext.Current is null) return;

        if (!await FlushPendingEditorChangesAsync())
        {
            _notifications.ShowWarning("Export paused", "Pending editor edits could not be saved. Retry Save or resolve the conflict before exporting.");
            return;
        }

        var ext = SelectedFormat == ExportFormat.Pdf ? "pdf" : "docx";
        var defaultName = $"{SanitizeFileName(ResearchTitle ?? WorkspaceTitle)}.{ext}";
        var dlg = new SaveFileDialog
        {
            FileName = defaultName,
            DefaultExt = $".{ext}",
            Filter = SelectedFormat == ExportFormat.Pdf
                ? "PDF Document (*.pdf)|*.pdf"
                : "Microsoft Word Document (*.docx)|*.docx"
        };

        if (dlg.ShowDialog() != true) return;

        IsExporting = true;
        ExportProgressText = $"Compiling and exporting {SelectedFormat}...";
        _exportCts?.Cancel();
        _exportCts = new CancellationTokenSource();

        try
        {
            var compReq = BuildCompilationRequest(_workspaceContext.Current.Id);
            var res = await _orchestrator.ExportAsync(
                new DocumentExportRequest(_workspaceContext.Current.Id, compReq, SelectedFormat, dlg.FileName, ConfirmProceedWithWarnings: false, ExportMode: SelectedDocxExportMode),
                _exportCts.Token);

            if (!res.Succeeded && !res.ValidationReport.HasBlockingErrors && res.ValidationReport.WarningCount > 0)
            {
                var proceed = await _dialogService.ConfirmAsync(
                    "Export Draft with Academic Warnings?",
                    $"Validation found {res.ValidationReport.WarningCount} academic warning(s). Do you want to export anyway?",
                    confirmText: "Export Anyway",
                    cancelText: "Cancel");

                if (!proceed) return;

                res = await _orchestrator.ExportAsync(
                    new DocumentExportRequest(_workspaceContext.Current.Id, compReq, SelectedFormat, dlg.FileName, ConfirmProceedWithWarnings: true, ExportMode: SelectedDocxExportMode),
                    _exportCts.Token);
            }

            if (res.Succeeded && res.HistoryRecord is not null)
            {
                LastExportedFilePath = res.HistoryRecord.FilePath;
                await RefreshHistoryAsync(_workspaceContext.Current.Id);
                _notifications.ShowSuccess("Export succeeded", $"Saved {res.HistoryRecord.FileName} ({res.HistoryRecord.PageCount} pages).");
            }
            else
            {
                _notifications.ShowWarning("Export blocked or failed", res.ErrorMessage ?? "Could not export document.");
            }
        }
        catch (OperationCanceledException)
        {
            _notifications.Show("Export cancelled", "Document export was cancelled cleanly.");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Export error", ex.Message);
        }
        finally
        {
            IsExporting = false;
            ExportProgressText = string.Empty;
        }
    }

    [RelayCommand]
    private void CancelExport() => _exportCts?.Cancel();

    [RelayCommand]
    private void PrintDocument()
    {
        if (CurrentSnapshot is null || CurrentSnapshot.Pages.Count == 0)
        {
            _notifications.ShowWarning("Compile first", "Compile the document before opening the Print dialog.");
            return;
        }

        var printDlg = new PrintDialog();
        if (printDlg.ShowDialog() != true) return;

        var flowDoc = new FlowDocument { PagePadding = new System.Windows.Thickness(60) };
        foreach (var pg in CurrentSnapshot.Pages)
        {
            foreach (var blk in pg.Blocks)
            {
                flowDoc.Blocks.Add(new Paragraph(new Run(blk.Text))
                {
                    FontWeight = blk.Bold ? System.Windows.FontWeights.Bold : System.Windows.FontWeights.Normal,
                    FontSize = blk.FontSizePt
                });
            }
        }
        printDlg.PrintDocument(((IDocumentPaginatorSource)flowDoc).DocumentPaginator, CurrentSnapshot.DocumentTitle);
        _notifications.ShowSuccess("Sent to printer", $"Submitted \"{CurrentSnapshot.DocumentTitle}\" to the selected printer.");
    }

    [RelayCommand]
    private void ZoomIn() => PreviewZoom = Math.Min(1.8, Math.Round(PreviewZoom + 0.15, 2));

    [RelayCommand]
    private void ZoomOut() => PreviewZoom = Math.Max(0.6, Math.Round(PreviewZoom - 0.15, 2));

    [RelayCommand]
    private void ResetZoom() => PreviewZoom = 1.0;

    [RelayCommand]
    private void NextPage()
    {
        if (SelectedPreviewPage is null || PreviewPages.Count == 0) return;
        var idx = PreviewPages.IndexOf(SelectedPreviewPage);
        if (idx >= 0 && idx + 1 < PreviewPages.Count) SelectedPreviewPage = PreviewPages[idx + 1];
    }

    [RelayCommand]
    private void PreviousPage()
    {
        if (SelectedPreviewPage is null || PreviewPages.Count == 0) return;
        var idx = PreviewPages.IndexOf(SelectedPreviewPage);
        if (idx > 0) SelectedPreviewPage = PreviewPages[idx - 1];
    }

    [RelayCommand]
    private void OpenExportedFile(DocumentExportHistoryDto? item)
    {
        if (item is null || !File.Exists(item.FilePath))
        {
            _notifications.ShowWarning("File not found", "The exported file is no longer at its recorded location.");
            return;
        }
        Process.Start(new ProcessStartInfo(item.FilePath) { UseShellExecute = true });
    }

    [RelayCommand]
    private void OpenExportedFolder(DocumentExportHistoryDto? item)
    {
        if (item is null) return;
        var dir = Path.GetDirectoryName(item.FilePath);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{item.FilePath}\"") { UseShellExecute = true });
    }

    [RelayCommand]
    private async Task RemoveHistoryItemAsync(DocumentExportHistoryDto? item)
    {
        if (_workspaceContext.Current is null || item is null) return;
        await _orchestrator.RemoveHistoryEntryAsync(_workspaceContext.Current.Id, item.Id, deleteFileOnDisk: false);
        await RefreshHistoryAsync(_workspaceContext.Current.Id);
    }

    private ExportCompilationRequest BuildCompilationRequest(Guid workspaceId) =>
        new(
            workspaceId,
            SelectedScope,
            SelectedTargetSection?.Id,
            TopChapters.Where(c => c.IsSelected).Select(c => c.Section.Id).ToList(),
            IncludeSubsections,
            SelectedCitationStyle,
            SelectedCitationPolicy,
            IncludeCoverPage,
            IncludeTableOfContents,
            IncludeListOfFigures,
            IncludeListOfTables,
            IncludeReferences,
            IncludeAppendices,
            IncludeDraftWatermark,
            SelectedFigureNumbering,
            SelectedTableNumbering,
            SelectedSectionIds: SelectedScope == ExportScopeKind.SelectedSections
                ? TopChapters.Where(c => c.IsSelected).Select(c => c.Section.Id).ToList()
                : null,
            BibliographyPolicy: SelectedBibliographyPolicy);

    [RelayCommand]
    private async Task BrowseAndAnalyzeWordDocumentAsync()
    {
        if (_workspaceContext.Current is null) return;
        var dlg = new OpenFileDialog
        {
            Title = "Select Microsoft Word Document (.docx) to Import",
            Filter = "Microsoft Word Document (*.docx)|*.docx",
            CheckFileExists = true
        };
        if (dlg.ShowDialog() != true) return;

        SelectedImportFilePath = dlg.FileName;
        await AnalyzeSelectedWordDocumentAsync();
    }

    [RelayCommand]
    private async Task AnalyzeSelectedWordDocumentAsync()
    {
        if (_workspaceContext.Current is null || string.IsNullOrWhiteSpace(SelectedImportFilePath)) return;

        IsBusy = true;
        try
        {
            var preview = await _roundTripService.AnalyzeForImportAsync(
                _workspaceContext.Current.Id,
                SelectedImportFilePath,
                SelectedTrackedChangeMode);

            _currentImportPreview = preview;
            ImportRecoveredSections.Clear();
            foreach (var sec in preview.RecoveredSections) ImportRecoveredSections.Add(new SelectableRecoveredSectionItem(sec));

            ImportPreviewWarnings.Clear();
            foreach (var w in preview.Warnings) ImportPreviewWarnings.Add(w);

            ImportDetectedComments.Clear();
            foreach (var c in preview.Comments) ImportDetectedComments.Add(c);

            ImportStatisticalDiscrepancies.Clear();
            foreach (var d in preview.StatisticalDiscrepancies) ImportStatisticalDiscrepancies.Add(d);

            HasImportPreview = preview.Validation.IsValid;
            if (!preview.Validation.IsValid)
            {
                ImportSummaryBanner = $"Validation failed: {preview.Validation.Errors.FirstOrDefault() ?? "Invalid .docx package."}";
                _notifications.ShowWarning("Word import rejected", ImportSummaryBanner);
                return;
            }

            var originBadge = preview.HasCrossWorkspaceMetadata
                ? "Cross-Workspace (Treated as External)"
                : preview.HasSkiliteMetadata
                    ? $"Skilite Round-Trip Match (Rev {preview.MatchedExportRevision?.ToString() ?? "?"})"
                    : "External Word Document";

            ImportSummaryBanner =
                $"{preview.SourceFileName} • {originBadge} • {preview.RecoveredSections.Count} section(s) • " +
                $"{preview.Comments.Count} comment(s) • {preview.TrackedChanges.Count} tracked change(s) • " +
                $"{preview.StatisticalDiscrepancies.Count} statistical discrepancy(ies)" +
                (preview.IsDuplicateImport ? " • DUPLICATE IMPORT DETECTED" : string.Empty);

            if (string.IsNullOrWhiteSpace(ImportRevisionLabel))
            {
                ImportRevisionLabel = $"Word reimport — {preview.SourceFileName}";
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not analyze Word document for import.");
            _notifications.ShowWarning("Word analysis failed", ex.Message);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task CommitWordImportAsync()
    {
        if (_workspaceContext.Current is null || _currentImportPreview is null || !_currentImportPreview.Validation.IsValid) return;

        IsBusy = true;
        try
        {
            var overrides = ImportRecoveredSections
                .Select(item => new SectionImportMappingOverride(
                    item.Recovered.RecoveredIndex,
                    item.Recovered.TargetSectionId,
                    Include: item.IsSelected,
                    CreateAsNewSection: item.Recovered.IsNewSection))
                .ToList();

            var result = await _roundTripService.CommitReimportAsync(new CommitDocxReimportRequest(
                _workspaceContext.Current.Id,
                _currentImportPreview.SourceFilePath,
                SelectedImportActionMode,
                SelectedTrackedChangeMode,
                overrides,
                ImportRevisionLabel,
                ConfirmProceedWithWarnings: true));

            if (!result.Succeeded)
            {
                _notifications.ShowWarning("Word import failed", result.ErrorMessage ?? "Could not commit Word import.");
                return;
            }

            CancelWordImportPreview();
            await LoadWorkspaceExportDataAsync();

            var msg = SelectedImportActionMode == DocxImportActionMode.ImportAsNewDraft
                ? "Saved imported Word content as a new Saved Research Draft without modifying your active manuscript."
                : $"Updated {result.UpdatedSectionCount} section(s) and added {result.AddedSectionCount} section(s). A pre-import backup version was saved automatically.";
            _notifications.ShowSuccess("Word import completed", msg);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not commit Word import.");
            _notifications.ShowWarning("Word import error", ex.Message);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void CancelWordImportPreview()
    {
        _currentImportPreview = null;
        HasImportPreview = false;
        SelectedImportFilePath = string.Empty;
        ImportRevisionLabel = string.Empty;
        ImportRecoveredSections.Clear();
        ImportPreviewWarnings.Clear();
        ImportDetectedComments.Clear();
        ImportStatisticalDiscrepancies.Clear();
        ImportSummaryBanner = "Import preview cancelled. Your active manuscript was not modified.";
    }

    private async Task RefreshHistoryAsync(Guid workspaceId, CancellationToken ct = default)
    {
        var history = await _orchestrator.GetExportHistoryAsync(workspaceId, ct);
        ExportHistory.Clear();
        foreach (var h in history) ExportHistory.Add(h);

        var imports = await _roundTripService.ListImportHistoryAsync(workspaceId, ct);
        WordImportHistory.Clear();
        foreach (var imp in imports) WordImportHistory.Add(imp);

        await RefreshComparisonWorkspaceStateAsync(workspaceId, ct);
    }

    private static string SanitizeFileName(string? name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string((name ?? "SkiliteScholar_Document").Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrEmpty(clean) ? "SkiliteScholar_Document" : clean;
    }

    private async void OnWorkspaceChanged(object? sender, EventArgs e)
    {
        if (!await FlushPendingEditorChangesAsync()) return;
        await LoadWorkspaceExportDataAsync();
    }
    private void OnCurrentUserChanged(object? sender, EventArgs e) => _ = LoadWorkspaceExportDataAsync();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_metadataChanges is not null) _metadataChanges.Changed -= OnReferenceMetadataChanged;
        _exportCts?.Cancel();
        _exportCts?.Dispose();
        _workspaceContext.Changed -= OnWorkspaceChanged;
        _currentUser.Changed -= OnCurrentUserChanged;
    }
}
