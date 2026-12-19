using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Literature;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Domain.Literature;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class MatrixCellEditItem : ObservableObject
{
    public string ColumnKey { get; }
    public string ColumnHeader { get; }

    [ObservableProperty] public partial string Value { get; set; } = string.Empty;
    [ObservableProperty] public partial EvidenceVerificationKind VerificationKind { get; set; }
    [ObservableProperty] public partial string? SourcePassage { get; set; }
    [ObservableProperty] public partial string? PageOrSectionLocation { get; set; }
    [ObservableProperty] public partial bool IsAiExtracted { get; set; }

    public string ProvenanceLabel =>
        string.IsNullOrWhiteSpace(PageOrSectionLocation)
            ? VerificationKind.ToString()
            : $"{VerificationKind} • {PageOrSectionLocation}";

    public MatrixCellEditItem(string columnKey, string columnHeader, MatrixCellValue? cell)
    {
        ColumnKey = columnKey;
        ColumnHeader = columnHeader;
        if (cell is not null)
        {
            Value = cell.Value;
            VerificationKind = cell.VerificationKind;
            SourcePassage = cell.SourcePassage;
            PageOrSectionLocation = cell.PageOrSectionLocation;
            IsAiExtracted = cell.IsAiExtracted;
        }
        else
        {
            VerificationKind = EvidenceVerificationKind.ResearcherObservation;
        }
    }
}

public sealed partial class SelectableSourceItem : ObservableObject
{
    public SelectableLiteratureSourceDto Source { get; }
    [ObservableProperty] public partial bool IsSelected { get; set; }

    public string StatusSummary =>
        $"{(Source.HasExtractedText ? "Text Extracted" : "Metadata Only")} • " +
        $"{(Source.IsIndexedForRag ? "RAG Indexed" : "Not Indexed")}" +
        (Source.AlreadyInMatrix ? " • Already in Matrix" : string.Empty);

    public SelectableSourceItem(SelectableLiteratureSourceDto source) => Source = source;
}

/// <summary>
/// Phase 8A Literature Review Matrix, Comparative System Analysis, Research Gap Tracking,
/// Evidence-Grounded AI Synthesis, Direct Research Writer Integration, and CSV/XLSX/JSON Export ViewModel.
/// </summary>
public sealed partial class LiteratureMatrixViewModel : PageViewModel, IDisposable
{
    private readonly IWorkspaceContext _workspaceContext;
    private readonly ILiteratureMatrixService _matrixService;
    private readonly IDocumentTableService _tableService;
    private readonly IResearchDocumentService _documentService;
    private readonly ICurrentUserContext _currentUser;
    private readonly IFeatureAccessPolicy _featureAccess;
    private readonly INavigationService _navigationService;
    private readonly INotificationService _notifications;
    private readonly ILogger<LiteratureMatrixViewModel> _logger;
    private bool _disposed;
    private Guid? _activeDocumentId;

    public LiteratureMatrixViewModel(
        IWorkspaceContext workspaceContext,
        ILiteratureMatrixService matrixService,
        IDocumentTableService tableService,
        IResearchDocumentService documentService,
        ICurrentUserContext currentUser,
        IFeatureAccessPolicy featureAccess,
        INavigationService navigationService,
        INotificationService notifications,
        ILogger<LiteratureMatrixViewModel> logger)
        : base(AppRoutes.LiteratureMatrix)
    {
        _workspaceContext = workspaceContext;
        _matrixService = matrixService;
        _tableService = tableService;
        _documentService = documentService;
        _currentUser = currentUser;
        _featureAccess = featureAccess;
        _navigationService = navigationService;
        _notifications = notifications;
        _logger = logger;

        _workspaceContext.Changed += OnWorkspaceChanged;
        _currentUser.Changed += OnCurrentUserChanged;
    }

    public IReadOnlyList<LiteratureMatrixKind> MatrixKinds { get; } = Enum.GetValues<LiteratureMatrixKind>();
    public IReadOnlyList<MatrixEntryReviewStatus> ReviewStatuses { get; } = Enum.GetValues<MatrixEntryReviewStatus>();
    public IReadOnlyList<ResearchGapCategory> GapCategories { get; } = Enum.GetValues<ResearchGapCategory>();
    public IReadOnlyList<ResearchGapStatus> GapStatuses { get; } = Enum.GetValues<ResearchGapStatus>();
    public IReadOnlyList<LiteratureSynthesisMode> SynthesisModes { get; } = Enum.GetValues<LiteratureSynthesisMode>();
    public IReadOnlyList<AcademicWritingStyle> WritingStyles { get; } = Enum.GetValues<AcademicWritingStyle>();
    public IReadOnlyList<TableNumberingMode> NumberingModes { get; } = Enum.GetValues<TableNumberingMode>();

    public ObservableCollection<MatrixColumnDefinition> Columns { get; } = [];
    public ObservableCollection<LiteratureMatrixRowDto> Rows { get; } = [];
    public ObservableCollection<MatrixCellEditItem> ActiveRowCells { get; } = [];
    public ObservableCollection<SelectableSourceItem> SelectableSources { get; } = [];
    public ObservableCollection<ResearchGapDto> ResearchGaps { get; } = [];
    public ObservableCollection<ObjectiveLiteratureCoverageDto> ObjectiveCoverages { get; } = [];
    public ObservableCollection<ResearchDocumentSectionSummaryDto> ReportSections { get; } = [];

    [ObservableProperty] public partial bool HasActiveWorkspace { get; set; }
    [ObservableProperty] public partial string WorkspaceTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial bool CanUseAi { get; set; }
    [ObservableProperty] public partial string AiRestrictionBanner { get; set; } = string.Empty;

    [ObservableProperty] public partial LiteratureMatrixKind SelectedMatrixKind { get; set; } = LiteratureMatrixKind.LiteratureReview;
    [ObservableProperty] public partial LiteratureMatrixDto? CurrentMatrix { get; set; }
    [ObservableProperty] public partial LiteratureMatrixRowDto? SelectedRow { get; set; }
    [ObservableProperty] public partial MatrixColumnDefinition? SelectedColumn { get; set; }

    // Manual Row & Dynamic Column inputs
    [ObservableProperty] public partial string NewRowTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string NewRowAuthorYear { get; set; } = string.Empty;
    [ObservableProperty] public partial string NewColumnHeader { get; set; } = string.Empty;
    [ObservableProperty] public partial string RowTitleEdit { get; set; } = string.Empty;
    [ObservableProperty] public partial string RowAuthorYearEdit { get; set; } = string.Empty;
    [ObservableProperty] public partial string RowNotesEdit { get; set; } = string.Empty;
    [ObservableProperty] public partial MatrixEntryReviewStatus RowReviewStatusEdit { get; set; } = MatrixEntryReviewStatus.PendingReview;

    // Research Gap inputs
    [ObservableProperty] public partial string NewGapTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial ResearchGapCategory NewGapCategory { get; set; } = ResearchGapCategory.Technological;
    [ObservableProperty] public partial string NewGapDescription { get; set; } = string.Empty;

    // AI Synthesis & Direct Research Writer Insertion
    [ObservableProperty] public partial LiteratureSynthesisMode SelectedSynthesisMode { get; set; } = LiteratureSynthesisMode.SynthesizeByTheme;
    [ObservableProperty] public partial AcademicWritingStyle SelectedWritingStyle { get; set; } = AcademicWritingStyle.NaturalAcademic;
    [ObservableProperty] public partial string SynthesisAdditionalInstructions { get; set; } = string.Empty;
    [ObservableProperty] public partial string SynthesizedOutputText { get; set; } = string.Empty;
    [ObservableProperty] public partial ResearchDocumentSectionSummaryDto? SelectedTargetSection { get; set; }
    [ObservableProperty] public partial string TableCaptionInput { get; set; } = "Summary of Reviewed Literature";
    [ObservableProperty] public partial TableNumberingMode SelectedNumberingMode { get; set; } = TableNumberingMode.ChapterBased;

    private IReadOnlyList<Guid> _lastSynthesisRefIds = [];

    protected override async Task OnNavigatedToAsync()
    {
        RefreshAccessState();
        await LoadWorkspaceDataAsync();
    }

    partial void OnSelectedMatrixKindChanged(LiteratureMatrixKind value)
    {
        TableCaptionInput = value == LiteratureMatrixKind.ComparativeSystemAnalysis
            ? "Comparative Analysis of Existing Systems"
            : "Summary of Reviewed Literature";
        _ = LoadWorkspaceDataAsync();
    }

    partial void OnSelectedRowChanged(LiteratureMatrixRowDto? value)
    {
        ActiveRowCells.Clear();
        if (value is null || CurrentMatrix is null)
        {
            RowTitleEdit = string.Empty;
            RowAuthorYearEdit = string.Empty;
            RowNotesEdit = string.Empty;
            return;
        }

        RowTitleEdit = value.TitleOrSystemName;
        RowAuthorYearEdit = value.AuthorAndYear;
        RowNotesEdit = value.ResearcherNotes;
        RowReviewStatusEdit = value.ReviewStatus;

        foreach (var col in CurrentMatrix.Columns)
        {
            value.Cells.TryGetValue(col.Key, out var cell);
            ActiveRowCells.Add(new MatrixCellEditItem(col.Key, col.Header, cell));
        }
    }

    private void RefreshAccessState()
    {
        var aiDecision = _featureAccess.Evaluate(AppFeature.AiResearchAssistant);
        CanUseAi = aiDecision.IsAllowed;
        AiRestrictionBanner = aiDecision.IsAllowed
            ? string.Empty
            : (aiDecision.DenialReason ?? FeatureAccessPolicy.GuestAiRestrictionMessage);
    }

    private async Task LoadWorkspaceDataAsync(CancellationToken ct = default)
    {
        var ws = _workspaceContext.Current;
        HasActiveWorkspace = ws is not null;
        WorkspaceTitle = ws?.Name ?? "No active workspace selected";

        if (ws is null)
        {
            CurrentMatrix = null;
            Columns.Clear();
            Rows.Clear();
            ActiveRowCells.Clear();
            SelectableSources.Clear();
            ResearchGaps.Clear();
            ObjectiveCoverages.Clear();
            ReportSections.Clear();
            return;
        }

        IsBusy = true;
        try
        {
            var matrix = await _matrixService.GetOrCreateDefaultMatrixAsync(ws.Id, SelectedMatrixKind, ct);
            ApplyMatrix(matrix);

            var sources = await _matrixService.GetSelectableSourcesAsync(ws.Id, matrix.Id, ct);
            SelectableSources.Clear();
            foreach (var s in sources) SelectableSources.Add(new SelectableSourceItem(s));

            var gaps = await _matrixService.GetResearchGapsAsync(ws.Id, ct);
            ResearchGaps.Clear();
            foreach (var g in gaps) ResearchGaps.Add(g);

            var coverage = await _matrixService.GetObjectiveCoverageAsync(ws.Id, ct);
            ObjectiveCoverages.Clear();
            foreach (var c in coverage) ObjectiveCoverages.Add(c);

            try
            {
                var doc = await _documentService.GetOrInitializeForWorkspaceAsync(ws.Id, ct);
                _activeDocumentId = doc.Id;
                ReportSections.Clear();
                foreach (var sec in doc.Sections.Where(s => !s.IsArchivedByTemplateSync))
                {
                    ReportSections.Add(sec);
                }
                SelectedTargetSection ??= ReportSections.FirstOrDefault(s =>
                    s.Title.Contains("Literature", StringComparison.OrdinalIgnoreCase) ||
                    s.Title.Contains("Related", StringComparison.OrdinalIgnoreCase))
                    ?? ReportSections.FirstOrDefault();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Research document not initialized yet when loading Literature Matrix.");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load Literature Matrix data.");
            _notifications.ShowWarning("Could not load matrix", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyMatrix(LiteratureMatrixDto matrix)
    {
        var prevRowId = SelectedRow?.Id;
        CurrentMatrix = matrix;

        Columns.Clear();
        foreach (var c in matrix.Columns) Columns.Add(c);

        Rows.Clear();
        foreach (var r in matrix.Rows) Rows.Add(r);

        SelectedRow = Rows.FirstOrDefault(r => r.Id == prevRowId) ?? Rows.FirstOrDefault();
    }

    [RelayCommand]
    private void OpenWorkspaces() => _navigationService.NavigateTo(AppRoutes.Workspaces);

    [RelayCommand]
    private void OpenResearchWriter() => _navigationService.NavigateTo(AppRoutes.ResearchWriter);

    [RelayCommand]
    private async Task AddSelectedSourcesToMatrixAsync()
    {
        if (_workspaceContext.Current is null || CurrentMatrix is null) return;
        var ids = SelectableSources.Where(s => s.IsSelected).Select(s => s.Source.SourceId).ToList();
        if (ids.Count == 0)
        {
            _notifications.Show("Select sources", "Check one or more academic sources to populate the matrix.");
            return;
        }

        IsBusy = true;
        try
        {
            var updated = await _matrixService.AddRowsFromSourcesAsync(_workspaceContext.Current.Id, CurrentMatrix.Id, ids);
            ApplyMatrix(updated);
            await LoadWorkspaceDataAsync();
            _notifications.ShowSuccess("Sources added", $"Added {ids.Count} source(s) to {CurrentMatrix.Title}.");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not add sources", ex.Message);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task AddManualRowAsync()
    {
        if (_workspaceContext.Current is null || CurrentMatrix is null) return;
        if (string.IsNullOrWhiteSpace(NewRowTitle))
        {
            _notifications.ShowWarning("Title required", "Enter a publication title or system name first.");
            return;
        }

        IsBusy = true;
        try
        {
            var created = await _matrixService.AddManualRowAsync(
                _workspaceContext.Current.Id, CurrentMatrix.Id, NewRowTitle.Trim(), NewRowAuthorYear.Trim());
            NewRowTitle = string.Empty;
            NewRowAuthorYear = string.Empty;
            await LoadWorkspaceDataAsync();
            SelectedRow = Rows.FirstOrDefault(r => r.Id == created.Id);
            _notifications.ShowSuccess("Entry added", $"Added \"{created.TitleOrSystemName}\".");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not add entry", ex.Message);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task SaveSelectedRowAsync()
    {
        if (_workspaceContext.Current is null || CurrentMatrix is null || SelectedRow is null) return;

        IsBusy = true;
        try
        {
            var dict = new Dictionary<string, MatrixCellValue>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in ActiveRowCells)
            {
                dict[item.ColumnKey] = new MatrixCellValue(
                    item.Value?.Trim() ?? string.Empty,
                    item.VerificationKind,
                    item.SourcePassage,
                    item.PageOrSectionLocation,
                    item.IsAiExtracted);
            }

            await _matrixService.UpdateRowAsync(
                _workspaceContext.Current.Id,
                CurrentMatrix.Id,
                SelectedRow.Id,
                new UpdateMatrixRowRequest(
                    RowTitleEdit,
                    RowAuthorYearEdit,
                    dict,
                    SelectedRow.LinkedObjectiveIds,
                    SelectedRow.SupportingEvidenceSummary,
                    RowNotesEdit,
                    RowReviewStatusEdit));

            await LoadWorkspaceDataAsync();
            _notifications.ShowSuccess("Entry saved", "Matrix row changes persisted to the workspace.");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not save entry", ex.Message);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task DeleteSelectedRowAsync()
    {
        if (_workspaceContext.Current is null || CurrentMatrix is null || SelectedRow is null) return;
        IsBusy = true;
        try
        {
            await _matrixService.DeleteRowAsync(_workspaceContext.Current.Id, CurrentMatrix.Id, SelectedRow.Id);
            await LoadWorkspaceDataAsync();
            _notifications.Show("Entry removed", "Removed entry from the matrix.");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not remove entry", ex.Message);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task ExtractSelectedRowWithAiAsync()
    {
        if (_workspaceContext.Current is null || CurrentMatrix is null || SelectedRow is null) return;
        if (!CanUseAi)
        {
            _notifications.ShowWarning("Account Required", FeatureAccessPolicy.GuestAiRestrictionMessage);
            return;
        }

        IsBusy = true;
        try
        {
            await _matrixService.ExtractRowFromSourceWithAiAsync(_workspaceContext.Current.Id, CurrentMatrix.Id, SelectedRow.Id);
            await LoadWorkspaceDataAsync();
            _notifications.ShowSuccess("Extraction complete", "Evidence-grounded extraction finished. Please review extracted cells before marking Reviewed.");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("AI extraction failed", ex.Message);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task AddCustomColumnAsync()
    {
        if (_workspaceContext.Current is null || CurrentMatrix is null || string.IsNullOrWhiteSpace(NewColumnHeader)) return;
        IsBusy = true;
        try
        {
            var updated = await _matrixService.AddColumnAsync(_workspaceContext.Current.Id, CurrentMatrix.Id, NewColumnHeader.Trim());
            NewColumnHeader = string.Empty;
            ApplyMatrix(updated);
            _notifications.ShowSuccess("Column added", "Custom matrix column added.");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not add column", ex.Message);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task RemoveSelectedColumnAsync()
    {
        if (_workspaceContext.Current is null || CurrentMatrix is null || SelectedColumn is null) return;
        IsBusy = true;
        try
        {
            var updated = await _matrixService.RemoveColumnAsync(_workspaceContext.Current.Id, CurrentMatrix.Id, SelectedColumn.Key);
            ApplyMatrix(updated);
            _notifications.Show("Column removed", $"Removed column \"{SelectedColumn.Header}\".");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not remove column", ex.Message);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task AddResearchGapAsync()
    {
        if (_workspaceContext.Current is null || string.IsNullOrWhiteSpace(NewGapTitle)) return;
        IsBusy = true;
        try
        {
            await _matrixService.CreateResearchGapAsync(
                _workspaceContext.Current.Id, NewGapTitle.Trim(), NewGapCategory, NewGapDescription.Trim());
            NewGapTitle = string.Empty;
            NewGapDescription = string.Empty;
            await LoadWorkspaceDataAsync();
            _notifications.ShowSuccess("Research gap recorded", "Added research gap to the workspace.");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not add research gap", ex.Message);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task SuggestResearchGapsWithAiAsync()
    {
        if (_workspaceContext.Current is null || CurrentMatrix is null) return;
        if (!CanUseAi)
        {
            _notifications.ShowWarning("Account Required", FeatureAccessPolicy.GuestAiRestrictionMessage);
            return;
        }

        IsBusy = true;
        try
        {
            var suggested = await _matrixService.SuggestResearchGapsWithAiAsync(_workspaceContext.Current.Id, CurrentMatrix.Id);
            await LoadWorkspaceDataAsync();
            _notifications.ShowSuccess("Gaps recommended", $"Generated {suggested.Count} AI-recommended research gap(s) for your review.");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Gap suggestion failed", ex.Message);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task ConfirmResearchGapAsync(ResearchGapDto? gap)
    {
        if (_workspaceContext.Current is null || gap is null) return;
        await _matrixService.UpdateResearchGapAsync(
            _workspaceContext.Current.Id, gap.Id, gap.Title, gap.Category, gap.Description,
            ResearchGapStatus.ConfirmedByResearcher, gap.SupportingReferenceIds, gap.LinkedObjectiveIds, gap.EvidenceNotes);
        await LoadWorkspaceDataAsync();
    }

    [RelayCommand]
    private async Task RunLiteratureSynthesisAsync()
    {
        if (_workspaceContext.Current is null || CurrentMatrix is null) return;
        if (!CanUseAi)
        {
            _notifications.ShowWarning("Account Required", FeatureAccessPolicy.GuestAiRestrictionMessage);
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _matrixService.SynthesizeLiteratureAsync(new LiteratureSynthesisRequest(
                _workspaceContext.Current.Id,
                CurrentMatrix.Id,
                SelectedSynthesisMode,
                TargetSectionId: SelectedTargetSection?.Id,
                WritingStyle: SelectedWritingStyle,
                AdditionalInstructions: SynthesisAdditionalInstructions));

            if (!result.Succeeded)
            {
                _notifications.ShowWarning("Synthesis failed", result.ErrorMessage ?? "Could not synthesize literature.");
                return;
            }

            SynthesizedOutputText = result.SynthesizedText;
            _lastSynthesisRefIds = result.ReferencedSourceIds;
            var warnNote = result.Warnings.Count > 0 ? $" ({result.Warnings.Count} review note(s))" : string.Empty;
            _notifications.ShowSuccess("Synthesis ready", $"Generated grounded academic synthesis{warnNote}.");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Synthesis error", ex.Message);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task InsertSynthesisIntoWriterAsync()
    {
        if (_workspaceContext.Current is null || SelectedTargetSection is null || string.IsNullOrWhiteSpace(SynthesizedOutputText))
        {
            _notifications.ShowWarning("Nothing to insert", "Generate or edit synthesis text and select a target section first.");
            return;
        }

        IsBusy = true;
        try
        {
            await _matrixService.InsertSynthesisIntoWriterSectionAsync(
                _workspaceContext.Current.Id, SelectedTargetSection.Id, SynthesizedOutputText, _lastSynthesisRefIds, appendToSection: true);
            _notifications.ShowSuccess("Inserted into Research Writer", $"Appended literature synthesis to \"{SelectedTargetSection.DisplayHeading}\".");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Insert failed", ex.Message);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task InsertTableIntoWriterAsync()
    {
        if (_workspaceContext.Current is null || CurrentMatrix is null || SelectedTargetSection is null || !_activeDocumentId.HasValue)
        {
            _notifications.ShowWarning("Select target section", "Initialize the Research Writer document and choose a target section first.");
            return;
        }

        IsBusy = true;
        try
        {
            var res = await _tableService.InsertMatrixTableIntoSectionAsync(new InsertTableIntoSectionRequest(
                _workspaceContext.Current.Id,
                _activeDocumentId.Value,
                SelectedTargetSection.Id,
                CurrentMatrix.Id,
                TableCaptionInput,
                NumberingMode: SelectedNumberingMode));

            if (!res.Succeeded || res.Anchor is null)
            {
                _notifications.ShowWarning("Insert table failed", res.ErrorMessage ?? "Could not insert table.");
                return;
            }

            _notifications.ShowSuccess("Table inserted", $"Inserted {res.Anchor.FormattedLabel}: {res.Anchor.Caption} into \"{SelectedTargetSection.DisplayHeading}\".");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Insert table error", ex.Message);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task ExportMatrixAsync(string? formatName)
    {
        if (_workspaceContext.Current is null || CurrentMatrix is null) return;
        var format = Enum.TryParse<MatrixExportFormat>(formatName, ignoreCase: true, out var parsed)
            ? parsed
            : MatrixExportFormat.Csv;

        IsBusy = true;
        try
        {
            var exported = await _matrixService.ExportMatrixAsync(_workspaceContext.Current.Id, CurrentMatrix.Id, format);
            var ext = format switch
            {
                MatrixExportFormat.Xlsx => "xlsx",
                MatrixExportFormat.Json => "json",
                _ => "csv"
            };
            var dlg = new SaveFileDialog
            {
                FileName = exported.FileName,
                DefaultExt = $".{ext}",
                Filter = format switch
                {
                    MatrixExportFormat.Xlsx => "Excel Workbook (*.xlsx)|*.xlsx",
                    MatrixExportFormat.Json => "JSON Data (*.json)|*.json",
                    _ => "CSV File (*.csv)|*.csv"
                }
            };
            if (dlg.ShowDialog() == true)
            {
                await File.WriteAllBytesAsync(dlg.FileName, exported.Bytes);
                _notifications.ShowSuccess("Exported", $"Saved {Path.GetFileName(dlg.FileName)}.");
            }
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Export failed", ex.Message);
        }
        finally { IsBusy = false; }
    }

    private void OnWorkspaceChanged(object? sender, EventArgs e) => _ = LoadWorkspaceDataAsync();

    private void OnCurrentUserChanged(object? sender, EventArgs e)
    {
        RefreshAccessState();
        _ = LoadWorkspaceDataAsync();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _workspaceContext.Changed -= OnWorkspaceChanged;
        _currentUser.Changed -= OnCurrentUserChanged;
    }
}
