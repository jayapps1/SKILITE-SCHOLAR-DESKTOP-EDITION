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
using SkiliteScholar.Application.Auth;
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
    private readonly IResearchDocumentService _documentService;
    private readonly ICurrentUserContext _currentUser;
    private readonly INavigationService _navigationService;
    private readonly IDialogService _dialogService;
    private readonly INotificationService _notifications;
    private readonly ILogger<ExportDocumentsViewModel> _logger;
    private CancellationTokenSource? _exportCts;
    private bool _disposed;

    public ExportDocumentsViewModel(
        IWorkspaceContext workspaceContext,
        IDocumentExportProfileService profileService,
        IDocumentExportOrchestrator orchestrator,
        IResearchDocumentService documentService,
        ICurrentUserContext currentUser,
        INavigationService navigationService,
        IDialogService dialogService,
        INotificationService notifications,
        ILogger<ExportDocumentsViewModel> logger)
        : base(AppRoutes.ExportDocuments)
    {
        _workspaceContext = workspaceContext;
        _profileService = profileService;
        _orchestrator = orchestrator;
        _documentService = documentService;
        _currentUser = currentUser;
        _navigationService = navigationService;
        _dialogService = dialogService;
        _notifications = notifications;
        _logger = logger;

        InstitutionalPresets = _profileService.GetInstitutionalPresets();
        _workspaceContext.Changed += OnWorkspaceChanged;
        _currentUser.Changed += OnCurrentUserChanged;
    }

    public IReadOnlyList<InstitutionalFormattingPresetDto> InstitutionalPresets { get; }
    public IReadOnlyList<ExportScopeKind> ExportScopes { get; } = Enum.GetValues<ExportScopeKind>();
    public IReadOnlyList<ExportFormat> ExportFormats { get; } = Enum.GetValues<ExportFormat>();
    public IReadOnlyList<CitationStyleOption> CitationStyles { get; } = Enum.GetValues<CitationStyleOption>();
    public IReadOnlyList<PartialExportCitationPolicy> CitationPolicies { get; } = Enum.GetValues<PartialExportCitationPolicy>();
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

    [ObservableProperty] public partial bool HasActiveWorkspace { get; set; }
    [ObservableProperty] public partial string WorkspaceTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string ReadinessSummary { get; set; } = "Compile the workspace to inspect readiness.";
    [ObservableProperty] public partial bool IsExporting { get; set; }
    [ObservableProperty] public partial string ExportProgressText { get; set; } = string.Empty;

    // Scope & Export Options
    [ObservableProperty] public partial ExportScopeKind SelectedScope { get; set; } = ExportScopeKind.CompleteProject;
    [ObservableProperty] public partial ExportFormat SelectedFormat { get; set; } = ExportFormat.Docx;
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

    partial void OnSelectedPreviewPageChanged(CompiledDocumentPage? value)
    {
        if (value is null)
        {
            PreviewPageRenderedText = "No page selected.";
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"[Page {value.PhysicalPageIndex} | Display Number: {(string.IsNullOrEmpty(value.FormattedPageNumber) ? "(Hidden - Cover)" : value.FormattedPageNumber)} | {(value.IsLandscape ? "Landscape" : "Portrait")}]");
        if (value.ShowDraftWatermark) sb.AppendLine("--- DRAFT WATERMARK ENABLED ---");
        sb.AppendLine();

        foreach (var b in value.Blocks)
        {
            if (b.Kind == "table" && b.Table is not null)
            {
                sb.AppendLine(b.Text);
                sb.AppendLine(string.Join(" | ", b.Table.Headers));
                sb.AppendLine(new string('-', 60));
                foreach (var r in b.Table.Rows.Skip(b.TableStartRowIndex).Take(b.TableRowCount))
                {
                    sb.AppendLine(string.Join(" | ", r));
                }
                sb.AppendLine();
            }
            else if (b.Kind == "figure")
            {
                sb.AppendLine($"[FIGURE IMAGE: {b.Figure?.WidthPx ?? 0}x{b.Figure?.HeightPx ?? 0}px]");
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

        PreviewPageRenderedText = sb.ToString().TrimEnd();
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
            ExportHistory.Clear();
            return;
        }

        IsBusy = true;
        try
        {
            var prof = await _profileService.GetOrInitializeProfileAsync(ws.Id, ct);
            ApplyProfileToFields(prof);

            var doc = await _documentService.GetOrInitializeForWorkspaceAsync(ws.Id, ct);
            AllSections.Clear();
            TopChapters.Clear();
            foreach (var sec in doc.Sections.Where(s => !s.IsArchivedByTemplateSync))
            {
                AllSections.Add(sec);
                if (!sec.ParentSectionId.HasValue)
                {
                    TopChapters.Add(new SelectableChapterItem(sec));
                }
            }
            SelectedTargetSection ??= AllSections.FirstOrDefault();

            await RefreshHistoryAsync(ws.Id, ct);
            await CompilePreviewAsync();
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

    [RelayCommand]
    private async Task CompilePreviewAsync()
    {
        if (_workspaceContext.Current is null) return;
        IsBusy = true;
        try
        {
            var req = BuildCompilationRequest(_workspaceContext.Current.Id);
            var snap = await _orchestrator.CompileAndValidateAsync(req);
            CurrentSnapshot = snap;

            ValidationIssues.Clear();
            foreach (var i in snap.Validation.Issues) ValidationIssues.Add(i);

            PreviewPages.Clear();
            foreach (var pg in snap.Pages) PreviewPages.Add(pg);

            TocEntries.Clear();
            foreach (var t in snap.TocEntries) TocEntries.Add(t);

            SelectedPreviewPage = PreviewPages.FirstOrDefault();
            ReadinessSummary =
                $"{snap.ScopeDescription} • {snap.Pages.Count} page(s) • {snap.Figures.Count} figure(s) • {snap.Tables.Count} table(s) • {snap.Bibliography.Count} reference(s) • " +
                (snap.Validation.HasBlockingErrors
                    ? $"{snap.Validation.BlockingErrorCount} blocking error(s)"
                    : snap.Validation.WarningCount > 0
                        ? $"{snap.Validation.WarningCount} warning(s)"
                        : "Ready for export");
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
                new DocumentExportRequest(_workspaceContext.Current.Id, compReq, SelectedFormat, dlg.FileName, ConfirmProceedWithWarnings: false),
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
                    new DocumentExportRequest(_workspaceContext.Current.Id, compReq, SelectedFormat, dlg.FileName, ConfirmProceedWithWarnings: true),
                    _exportCts.Token);
            }

            if (res.Succeeded && res.HistoryRecord is not null)
            {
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
            SelectedTableNumbering);

    private async Task RefreshHistoryAsync(Guid workspaceId, CancellationToken ct = default)
    {
        var history = await _orchestrator.GetExportHistoryAsync(workspaceId, ct);
        ExportHistory.Clear();
        foreach (var h in history) ExportHistory.Add(h);
    }

    private static string SanitizeFileName(string? name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string((name ?? "SkiliteScholar_Document").Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrEmpty(clean) ? "SkiliteScholar_Document" : clean;
    }

    private void OnWorkspaceChanged(object? sender, EventArgs e) => _ = LoadWorkspaceExportDataAsync();
    private void OnCurrentUserChanged(object? sender, EventArgs e) => _ = LoadWorkspaceExportDataAsync();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _exportCts?.Cancel();
        _exportCts?.Dispose();
        _workspaceContext.Changed -= OnWorkspaceChanged;
        _currentUser.Changed -= OnCurrentUserChanged;
    }
}
