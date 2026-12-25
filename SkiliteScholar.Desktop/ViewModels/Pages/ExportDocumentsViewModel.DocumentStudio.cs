using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed record ContinuousA4PageItem(
    int PhysicalPageIndex,
    string PageFooterLabel,
    string SectionBanner,
    bool IsCoverPage,
    bool IsLandscape,
    bool ShowDraftWatermark,
    string RenderedText)
{
    public bool HasFooterNumber => !string.IsNullOrWhiteSpace(PageFooterLabel);
    public double PaperMaxWidth => IsLandscape ? 980.0 : 760.0;
}

public sealed partial class EditableFinalSectionItem : ObservableObject
{
    public Guid SectionId { get; }
    public string DisplayHeading { get; }
    public int NestingLevel { get; }
    public int ConcurrencyVersion { get; set; }
    public StructuredSectionContent OriginalContent { get; set; }

    [ObservableProperty] public partial string EditableText { get; set; }
    [ObservableProperty] public partial bool IsDirty { get; set; }

    private string _baselineText;

    public EditableFinalSectionItem(
        Guid sectionId,
        string displayHeading,
        int nestingLevel,
        string initialText,
        int concurrencyVersion,
        StructuredSectionContent originalContent)
    {
        SectionId = sectionId;
        DisplayHeading = displayHeading;
        NestingLevel = nestingLevel;
        ConcurrencyVersion = concurrencyVersion;
        OriginalContent = originalContent;
        _baselineText = initialText;
        EditableText = initialText;
    }

    partial void OnEditableTextChanged(string value)
    {
        IsDirty = !string.Equals(value, _baselineText, StringComparison.Ordinal);
    }

    public void MarkSaved(string savedText, int newVersion, StructuredSectionContent savedContent)
    {
        _baselineText = savedText;
        ConcurrencyVersion = newVersion;
        OriginalContent = savedContent;
        IsDirty = false;
    }
}

public sealed partial class RepairableUnresolvedCitationItem : ObservableObject
{
    public UnresolvedManuscriptCitationDto Finding { get; }
    [ObservableProperty] public partial WorkspaceReferenceDto? SelectedReference { get; set; }

    public RepairableUnresolvedCitationItem(UnresolvedManuscriptCitationDto finding)
    {
        Finding = finding;
    }
}

/// <summary>
/// Phase 7B.3A Document Studio presentation state &amp; commands:
/// two-column A4 workspace, simplified Entire Project vs. Selected Content workflow,
/// collapsible settings &amp; on-demand Academic Quality Review drawer,
/// separated Draft vs. Final Publication exports, workspace citation-style synchronization,
/// and safe researcher-confirmed Review &amp; Repair Citations dialog.
/// </summary>
public sealed partial class ExportDocumentsViewModel
{
    public ObservableCollection<RepairableUnresolvedCitationItem> UnresolvedCitationItems { get; } = [];
    public ObservableCollection<WorkspaceReferenceDto> AvailableRepairReferences { get; } = [];

    // Phase 7B.3B: Continuous vertically-scrolling A4 pages, editable assembled manuscript, and Evidence & Figures
    public ObservableCollection<ContinuousA4PageItem> ContinuousPreviewPages { get; } = [];
    public ObservableCollection<EditableFinalSectionItem> EditableReportSections { get; } = [];
    public ObservableCollection<CompiledFigureItem> ReportFigures { get; } = [];
    public ObservableCollection<CompiledTableItem> ReportTables { get; } = [];

    // 4 Primary Project Report Sections (0=Structure & Section Editor, 1=Final Document Editor, 2=A4 Preview & Exports, 3=Evidence & Figures)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStructureSectionActive))]
    [NotifyPropertyChangedFor(nameof(IsFinalEditorSectionActive))]
    [NotifyPropertyChangedFor(nameof(IsPreviewExportsSectionActive))]
    [NotifyPropertyChangedFor(nameof(IsEvidenceFiguresSectionActive))]
    public partial int ActiveReportSectionIndex { get; set; } = 2;

    // Secondary tool view (None | CoverFormatting | ImportWord | CompareMerge | ExportHistory)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSecondaryToolOpen))]
    [NotifyPropertyChangedFor(nameof(IsPrimaryReportContentVisible))]
    [NotifyPropertyChangedFor(nameof(IsCoverFormattingToolOpen))]
    [NotifyPropertyChangedFor(nameof(IsImportWordToolOpen))]
    [NotifyPropertyChangedFor(nameof(IsCompareMergeToolOpen))]
    [NotifyPropertyChangedFor(nameof(IsExportHistoryToolOpen))]
    [NotifyPropertyChangedFor(nameof(ActiveSecondaryToolTitle))]
    public partial string ActiveSecondaryTool { get; set; } = "None";

    [ObservableProperty] public partial string FinalEditorSaveStatusText { get; set; } = "Edit any section directly below and click 'Save Changes' to update the manuscript and A4 preview.";

    public bool IsStructureSectionActive => ActiveReportSectionIndex == 0 && !IsSecondaryToolOpen;
    public bool IsFinalEditorSectionActive => ActiveReportSectionIndex == 1 && !IsSecondaryToolOpen;
    public bool IsPreviewExportsSectionActive => ActiveReportSectionIndex == 2 && !IsSecondaryToolOpen;
    public bool IsEvidenceFiguresSectionActive => ActiveReportSectionIndex == 3 && !IsSecondaryToolOpen;

    public bool IsSecondaryToolOpen => !string.Equals(ActiveSecondaryTool, "None", StringComparison.OrdinalIgnoreCase);
    public bool IsPrimaryReportContentVisible => !IsSecondaryToolOpen;
    public bool IsCoverFormattingToolOpen => string.Equals(ActiveSecondaryTool, "CoverFormatting", StringComparison.OrdinalIgnoreCase);
    public bool IsImportWordToolOpen => string.Equals(ActiveSecondaryTool, "ImportWord", StringComparison.OrdinalIgnoreCase);
    public bool IsCompareMergeToolOpen => string.Equals(ActiveSecondaryTool, "CompareMerge", StringComparison.OrdinalIgnoreCase);
    public bool IsExportHistoryToolOpen => string.Equals(ActiveSecondaryTool, "ExportHistory", StringComparison.OrdinalIgnoreCase);

    public string ActiveSecondaryToolTitle => ActiveSecondaryTool switch
    {
        "CoverFormatting" => "Cover Page & Institutional Formatting",
        "ImportWord" => "Import Word Document (.docx)",
        "CompareMerge" => "Compare & Three-Way Merge",
        "ExportHistory" => "Export & Import History",
        _ => string.Empty
    };

    public bool HasContinuousPages => ContinuousPreviewPages.Count > 0;
    public bool HasReportFigures => ReportFigures.Count > 0;
    public bool HasReportTables => ReportTables.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConfigPanelToggleLabel))]
    public partial bool IsConfigPanelVisible { get; set; } = true;

    // On-demand Academic Quality Review drawer (default closed so A4 preview gets full ~70% width!)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValidationPanelToggleLabel))]
    public partial bool IsValidationPanelVisible { get; set; }

    [ObservableProperty] public partial bool IsCitationRepairDialogOpen { get; set; }
    [ObservableProperty] public partial string CitationRepairStatusText { get; set; } = string.Empty;
    [ObservableProperty] public partial int UnresolvedCitationCount { get; set; }

    [ObservableProperty] public partial string PreviewPageStatusBarText { get; set; } = "Click 'Compile & Preview' to inspect your academic document.";
    [ObservableProperty] public partial string PreviewAccuracyNotice { get; set; } = "Approximate layout preview compiled from the same canonical document model as export. Open the exported .docx in Microsoft Word to update the Table of Contents field and verify final pagination.";
    [ObservableProperty] public partial string? LastExportedFilePath { get; set; }

    public string ConfigPanelToggleLabel => IsConfigPanelVisible ? "Hide Settings" : "Show Settings";
    public string ValidationPanelToggleLabel => $"Academic Quality Review ({ValidationIssues.Count})";

    public bool IsEntireProjectSelected
    {
        get => SelectedScope == ExportScopeKind.CompleteProject;
        set
        {
            if (value && SelectedScope != ExportScopeKind.CompleteProject)
            {
                SelectedScope = ExportScopeKind.CompleteProject;
            }
        }
    }

    public bool IsSelectedContentMode
    {
        get => SelectedScope != ExportScopeKind.CompleteProject;
        set
        {
            if (value && SelectedScope == ExportScopeKind.CompleteProject)
            {
                SelectedScope = ExportScopeKind.SelectedChapters;
            }
        }
    }

    public bool ShowSingleSectionSelector =>
        SelectedScope is ExportScopeKind.IndividualSection or ExportScopeKind.IndividualChapter;

    public bool ShowMultiChapterSelector =>
        SelectedScope == ExportScopeKind.SelectedChapters;

    public bool ShowDocxExportModeSelector =>
        SelectedFormat == ExportFormat.Docx;

    public bool HasLastExportedFile =>
        !string.IsNullOrWhiteSpace(LastExportedFilePath) && File.Exists(LastExportedFilePath);

    public bool HasUnresolvedCitations => UnresolvedCitationCount > 0;

    partial void OnSelectedScopeChanged(ExportScopeKind value)
    {
        OnPropertyChanged(nameof(IsEntireProjectSelected));
        OnPropertyChanged(nameof(IsSelectedContentMode));
        OnPropertyChanged(nameof(ShowSingleSectionSelector));
        OnPropertyChanged(nameof(ShowMultiChapterSelector));
    }

    partial void OnSelectedFormatChanged(ExportFormat value)
    {
        OnPropertyChanged(nameof(ShowDocxExportModeSelector));
    }

    partial void OnLastExportedFilePathChanged(string? value)
    {
        OnPropertyChanged(nameof(HasLastExportedFile));
    }

    partial void OnUnresolvedCitationCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasUnresolvedCitations));
    }

    partial void OnSelectedCitationStyleChanged(CitationStyleOption value)
    {
        if (_suppressCitationStyleSync || _workspaceContext.Current is null) return;
        _ = SyncWorkspaceCitationStyleAsync();
    }

    [RelayCommand]
    private void SelectReportSection(string? indexText)
    {
        if (int.TryParse(indexText, out var idx) && idx is >= 0 and <= 3)
        {
            ActiveSecondaryTool = "None";
            ActiveReportSectionIndex = idx;
            OnPropertyChanged(nameof(IsStructureSectionActive));
            OnPropertyChanged(nameof(IsFinalEditorSectionActive));
            OnPropertyChanged(nameof(IsPreviewExportsSectionActive));
            OnPropertyChanged(nameof(IsEvidenceFiguresSectionActive));
        }
    }

    [RelayCommand]
    private void SelectSecondaryTool(string? toolKey)
    {
        ActiveSecondaryTool = string.IsNullOrWhiteSpace(toolKey) ? "None" : toolKey;
        OnPropertyChanged(nameof(IsStructureSectionActive));
        OnPropertyChanged(nameof(IsFinalEditorSectionActive));
        OnPropertyChanged(nameof(IsPreviewExportsSectionActive));
        OnPropertyChanged(nameof(IsEvidenceFiguresSectionActive));
    }

    [RelayCommand]
    private void CloseSecondaryTool()
    {
        ActiveSecondaryTool = "None";
        OnPropertyChanged(nameof(IsStructureSectionActive));
        OnPropertyChanged(nameof(IsFinalEditorSectionActive));
        OnPropertyChanged(nameof(IsPreviewExportsSectionActive));
        OnPropertyChanged(nameof(IsEvidenceFiguresSectionActive));
    }

    [RelayCommand]
    private void OpenDiagramStudio() => _navigationService.NavigateTo(AppRoutes.DiagramStudio);

    [RelayCommand]
    private void OpenSourcesEvidence() => _navigationService.NavigateTo(AppRoutes.SourcesEvidence);

    [RelayCommand]
    private void OpenSectionInFinalEditor(ResearchDocumentSectionSummaryDto? section)
    {
        ActiveSecondaryTool = "None";
        ActiveReportSectionIndex = 1;
        OnPropertyChanged(nameof(IsStructureSectionActive));
        OnPropertyChanged(nameof(IsFinalEditorSectionActive));
        OnPropertyChanged(nameof(IsPreviewExportsSectionActive));
        OnPropertyChanged(nameof(IsEvidenceFiguresSectionActive));
        if (section is not null)
        {
            FinalEditorSaveStatusText = $"Editing assembled manuscript (focused: {section.DisplayHeading}). Click 'Save Changes' to persist edits.";
        }
    }

    private async Task LoadEditableFinalSectionsAsync(Guid workspaceId, CancellationToken ct = default)
    {
        EditableReportSections.Clear();
        foreach (var sec in AllSections)
        {
            var detail = await _documentService.GetSectionAsync(workspaceId, sec.Id, ct);
            if (detail is null) continue;
            EditableReportSections.Add(new EditableFinalSectionItem(
                detail.Id,
                sec.DisplayHeading,
                detail.NestingLevel,
                detail.PlainTextSnapshot ?? string.Empty,
                detail.ConcurrencyVersion,
                detail.Content));
        }
    }

    [RelayCommand]
    private async Task SaveFinalDocumentEditsAsync()
    {
        var active = _workspaceContext.Current;
        if (active is null) return;

        var dirtyItems = EditableReportSections.Where(s => s.IsDirty).ToList();
        if (dirtyItems.Count == 0)
        {
            FinalEditorSaveStatusText = "No unsaved changes in the assembled manuscript.";
            return;
        }

        await RunBusyAsync(async () =>
        {
            var savedCount = 0;
            foreach (var item in dirtyItems)
            {
                var updatedContent = BuildStructuredContentFromEditedText(item.EditableText, item.OriginalContent);
                var saveRes = await _documentService.SaveSectionContentAsync(new SaveSectionContentRequest(
                    active.Id,
                    item.SectionId,
                    updatedContent,
                    item.EditableText,
                    item.ConcurrencyVersion));

                if (saveRes.Succeeded)
                {
                    item.MarkSaved(item.EditableText, saveRes.NewConcurrencyVersion, updatedContent);
                    savedCount++;
                }
            }

            if (savedCount > 0)
            {
                var doc = await _documentService.GetOrInitializeForWorkspaceAsync(active.Id);
                AllSections.Clear();
                foreach (var sec in doc.Sections.Where(s => !s.IsArchivedByTemplateSync))
                {
                    AllSections.Add(sec);
                }

                await CompilePreviewAsync();
                FinalEditorSaveStatusText = $"Saved changes to {savedCount} section(s) and refreshed A4 Preview & Exports.";
                _notifications.ShowSuccess("Manuscript updated", $"Saved {savedCount} section(s) from Final Document Editor.");
            }
        }, "Saving manuscript changes…", "Could not save manuscript edits.", _logger);
    }

    /// <summary>
    /// Converts edited plain text back into structured paragraphs while preserving any
    /// non-prose image or table blocks that belong to the section.
    /// </summary>
    private static StructuredSectionContent BuildStructuredContentFromEditedText(
        string editedText,
        StructuredSectionContent existing)
    {
        var blocks = new List<StructuredBlock>();
        var paragraphs = (editedText ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries);

        foreach (var rawPara in paragraphs)
        {
            var trimmed = rawPara.Trim();
            if (string.IsNullOrWhiteSpace(trimmed)) continue;
            blocks.Add(new StructuredBlock(
                BlockType: "paragraph",
                Alignment: "Justify",
                Runs: [new StructuredInlineRun(trimmed)]));
        }

        // Preserve any canonical image/table anchor blocks from the original section
        foreach (var preserved in existing.Blocks.Where(b => b.BlockType is "image" or "table"))
        {
            blocks.Add(preserved);
        }

        return new StructuredSectionContent(existing.Version > 0 ? existing.Version : 1, blocks);
    }

    [RelayCommand]
    private void ToggleConfigPanel() => IsConfigPanelVisible = !IsConfigPanelVisible;

    [RelayCommand]
    private void ToggleValidationPanel() => IsValidationPanelVisible = !IsValidationPanelVisible;

    [RelayCommand]
    private void FitPageZoom() => PreviewZoom = 0.85;

    [RelayCommand]
    private void FitWidthZoom() => PreviewZoom = 1.0;

    [RelayCommand]
    private void SelectAllChapters()
    {
        foreach (var ch in TopChapters) ch.IsSelected = true;
    }

    [RelayCommand]
    private void ClearSelectedChapters()
    {
        foreach (var ch in TopChapters) ch.IsSelected = false;
    }

    [RelayCommand]
    private void OpenResearchWriter() => _navigationService.NavigateTo(AppRoutes.ResearchWriter);

    [RelayCommand]
    private void OpenReferenceLibrary() => _navigationService.NavigateTo(AppRoutes.ReferencesCitations);

    [RelayCommand]
    private async Task SyncWorkspaceCitationStyleAsync()
    {
        var active = _workspaceContext.Current;
        if (active is null) return;

        if (_citationService is not null)
        {
            await RunBusyAsync(async () =>
            {
                await _citationService.SetDocumentCitationStyleAsync(active.Id, SelectedCitationStyle);
                await _citationService.RefreshInlineCitationsAsync(active.Id);
                await LoadEditableFinalSectionsAsync(active.Id);
                await CompilePreviewCommand.ExecuteAsync(null);
                _notifications.ShowSuccess("Citation style synchronized", $"Updated manuscript citations and preview to {SelectedCitationStyle}.");
            }, "Synchronizing citation style…", "Could not update citation style.", _logger);
        }
        else
        {
            await CompilePreviewCommand.ExecuteAsync(null);
        }
    }

    [RelayCommand]
    private async Task ExportDraftDocxAsync()
    {
        SelectedFormat = ExportFormat.Docx;
        SelectedDocxExportMode = DocxExportMode.EditableResearchDocument;
        await ExportDocumentCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private async Task ExportDraftPdfAsync()
    {
        SelectedFormat = ExportFormat.Pdf;
        await ExportDocumentCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private async Task ExportFinalSubmissionDocxAsync()
    {
        var active = _workspaceContext.Current;
        if (active is null) return;

        // Final academic submission must not silently export unresolved [E#] evidence markers!
        if (_citationRepairService is not null)
        {
            var unresolved = await _citationRepairService.ScanUnresolvedCitationsAsync(active.Id);
            UnresolvedCitationCount = unresolved.Count;
            if (unresolved.Count > 0)
            {
                _notifications.ShowWarning(
                    "Unresolved evidence markers detected",
                    $"Final publication export is blocked while {unresolved.Count} unresolved internal marker(s) (e.g. [E1]) remain. Use 'Review & Repair Citations' first, or use Draft Export.");
                await OpenCitationRepairDialogAsync();
                return;
            }
        }

        SelectedFormat = ExportFormat.Docx;
        SelectedDocxExportMode = DocxExportMode.AcademicSubmission;
        await ExportDocumentCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private async Task OpenCitationRepairDialogAsync()
    {
        var active = _workspaceContext.Current;
        if (active is null || _citationRepairService is null)
        {
            _notifications.ShowWarning("Citation repair unavailable", "Select an active workspace to inspect unresolved citations.");
            return;
        }

        await RunBusyAsync(async () =>
        {
            var findings = await _citationRepairService.ScanUnresolvedCitationsAsync(active.Id);
            UnresolvedCitationItems.Clear();
            foreach (var f in findings)
            {
                UnresolvedCitationItems.Add(new RepairableUnresolvedCitationItem(f));
            }
            UnresolvedCitationCount = findings.Count;

            AvailableRepairReferences.Clear();
            if (_referenceLibrary is not null)
            {
                var refs = await _referenceLibrary.ListForWorkspaceAsync(active.Id);
                foreach (var r in refs) AvailableRepairReferences.Add(r);
            }

            CitationRepairStatusText = findings.Count == 0
                ? "No unresolved internal evidence markers ([E1], [E2], etc.) were found in this manuscript."
                : $"Found {findings.Count} unresolved marker(s). Select the matching verified reference for each marker you want to repair. A backup revision is created automatically before applying.";
            IsCitationRepairDialogOpen = true;
        }, "Scanning manuscript for unresolved citations…", "Could not scan citations.", _logger);
    }

    [RelayCommand]
    private void CloseCitationRepairDialog()
    {
        IsCitationRepairDialogOpen = false;
    }

    [RelayCommand]
    private async Task ApplyApprovedCitationRepairsAsync()
    {
        var active = _workspaceContext.Current;
        if (active is null || _citationRepairService is null) return;

        var approved = UnresolvedCitationItems
            .Where(i => i.SelectedReference is not null)
            .Select(i => new ApprovedCitationRepairItem(i.Finding.SectionId, i.Finding.EvidenceOrdinal, i.SelectedReference!.Id))
            .ToList();

        if (approved.Count == 0)
        {
            _notifications.ShowWarning("No references selected", "Choose a target reference from your workspace library for at least one unresolved marker.");
            return;
        }

        await RunBusyAsync(async () =>
        {
            var result = await _citationRepairService.ApplyApprovedRepairsAsync(
                new ApplyCitationRepairsRequest(active.Id, approved));
            UnresolvedCitationCount = result.RemainingUnresolvedCount;
            IsCitationRepairDialogOpen = false;
            await CompilePreviewCommand.ExecuteAsync(null);
            _notifications.ShowSuccess("Citations repaired", result.SummaryMessage);
        }, "Creating backup and applying citation repairs…", "Could not apply citation repairs.", _logger);
    }

    [RelayCommand]
    private void OpenLastExportedDocument()
    {
        if (string.IsNullOrWhiteSpace(LastExportedFilePath) || !File.Exists(LastExportedFilePath))
        {
            _notifications.ShowWarning("No exported file", "Export a Word or PDF document first.");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(LastExportedFilePath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _notifications.ShowError("Cannot open document", ex.Message);
        }
    }
}
