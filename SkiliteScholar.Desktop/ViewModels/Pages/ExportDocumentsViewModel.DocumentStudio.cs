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

public sealed record AssembledFinalDocumentPayload(
    string DocumentTitle,
    string? Subtitle,
    string? InstitutionName,
    string? StudentName,
    string? SupervisorName,
    string? AcademicYear,
    DocumentFormattingSettingsDto Formatting,
    double MarginLeftInches,
    double MarginRightInches,
    double MarginTopInches,
    double MarginBottomInches,
    IReadOnlyList<ResearchDocumentSectionDetailDto> Sections,
    IReadOnlyList<string> BibliographyEntries);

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
    public ObservableCollection<WorkspaceReferenceDto> WorkspaceReferences { get; } = [];
    public ObservableCollection<WorkspaceReferenceDto> FilteredCitationReferences { get; } = [];

    // Shared AcademicRichDocumentEditor coordination events
    public event EventHandler<ResearchDocumentSectionDetailDto>? SectionEditorLoadRequested;
    public event EventHandler<AssembledFinalDocumentPayload>? FinalDocumentLoadRequested;
    public event EventHandler<(bool IsFinalEditor, Guid AnchorId, string FormattedInTextLabel)>? EditorCitationInserted;
    public event EventHandler<IReadOnlyDictionary<Guid, string>>? EditorCitationLabelsRefreshed;

    // Structure & Section Editor state (Image 1)
    [ObservableProperty] public partial ResearchDocumentSectionSummaryDto? SelectedStructureSection { get; set; }
    [ObservableProperty] public partial bool IsStructureSidebarVisible { get; set; } = true;
    [ObservableProperty] public partial bool IsProjectSourcesExpanded { get; set; }
    [ObservableProperty] public partial string SelectedStructureSectionParentText { get; set; } = string.Empty;
    [ObservableProperty] public partial string SelectedStructureSectionRevisionText { get; set; } = "Rev 1";
    [ObservableProperty] public partial string ActiveSectionSaveStatus { get; set; } = "Saved";
    private ResearchDocumentSectionDetailDto? _loadedStructureSectionDetail;

    // Final Document Editor state (Image 2)
    [ObservableProperty] public partial string FinalDocumentVersionLabel { get; set; } = "Rev 1 · Draft";
    [ObservableProperty] public partial bool HasUnsavedFinalDocumentChanges { get; set; }
    private readonly Dictionary<Guid, int> _finalSectionConcurrencyMap = [];

    // Citation Insertion Modal (triggered from shared editor + Citation button)
    [ObservableProperty] public partial bool IsInsertCitationModalOpen { get; set; }
    [ObservableProperty] public partial string CitationPickerSearchQuery { get; set; } = string.Empty;
    [ObservableProperty] public partial WorkspaceReferenceDto? SelectedCitationReference { get; set; }
    [ObservableProperty] public partial string CitationLocatorInput { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsNarrativeCitation { get; set; }
    private bool _citationPickerTargetsFinalEditor;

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

    partial void OnSelectedStructureSectionChanged(ResearchDocumentSectionSummaryDto? value)
    {
        if (value is null || _workspaceContext.Current is null) return;
        var parent = value.ParentSectionId.HasValue
            ? AllSections.FirstOrDefault(s => s.Id == value.ParentSectionId.Value)?.DisplayHeading
            : "Top-level Chapter";
        SelectedStructureSectionParentText = parent ?? "Top-level Chapter";
        SelectedStructureSectionRevisionText = $"Rev {value.ConcurrencyVersion} · {value.WordCount} words · {value.CompletionStatus}";
        _ = LoadSelectedStructureSectionIntoEditorAsync(_workspaceContext.Current.Id, value.Id);
    }

    partial void OnCitationPickerSearchQueryChanged(string value)
    {
        RefreshFilteredCitationReferences();
    }

    private void RefreshFilteredCitationReferences()
    {
        FilteredCitationReferences.Clear();
        var q = CitationPickerSearchQuery?.Trim() ?? string.Empty;
        foreach (var r in WorkspaceReferences)
        {
            if (string.IsNullOrEmpty(q)
                || r.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                || r.AuthorsDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (r.Doi?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false))
            {
                FilteredCitationReferences.Add(r);
            }
        }
        SelectedCitationReference ??= FilteredCitationReferences.FirstOrDefault();
    }

    [RelayCommand]
    private void ToggleStructureSidebar() => IsStructureSidebarVisible = !IsStructureSidebarVisible;

    [RelayCommand]
    private void EditDocumentFromPreview()
    {
        ActiveSecondaryTool = "None";
        ActiveReportSectionIndex = 1;
        OnPropertyChanged(nameof(IsStructureSectionActive));
        OnPropertyChanged(nameof(IsFinalEditorSectionActive));
        OnPropertyChanged(nameof(IsPreviewExportsSectionActive));
        OnPropertyChanged(nameof(IsEvidenceFiguresSectionActive));
    }

    [RelayCommand]
    private void OpenAiDraftForSelectedSection()
    {
        _notifications.Show("AI Draft Assistant", "Opening Research Writer with full AI Draft, Visual Attachments, and RAG context for your active workspace.");
        _navigationService.NavigateTo(AppRoutes.ResearchWriter);
    }

    public async Task LoadSelectedStructureSectionIntoEditorAsync(Guid workspaceId, Guid sectionId, CancellationToken ct = default)
    {
        try
        {
            var detail = await _documentService.GetSectionAsync(workspaceId, sectionId, ct);
            if (detail is null) return;
            _loadedStructureSectionDetail = detail;
            ActiveSectionSaveStatus = "Saved";
            SectionEditorLoadRequested?.Invoke(this, detail);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load selected section into Structure & Section Editor.");
        }
    }

    public async Task SaveActiveSectionFromEditorAsync(StructuredSectionContent content, string plainText)
    {
        var active = _workspaceContext.Current;
        if (active is null || _loadedStructureSectionDetail is null) return;

        await RunBusyAsync(async () =>
        {
            var res = await _documentService.SaveSectionContentAsync(new SaveSectionContentRequest(
                active.Id,
                _loadedStructureSectionDetail.Id,
                content,
                plainText,
                _loadedStructureSectionDetail.ConcurrencyVersion));

            if (res.Succeeded)
            {
                _loadedStructureSectionDetail = _loadedStructureSectionDetail with
                {
                    Content = content,
                    PlainTextSnapshot = plainText,
                    WordCount = res.SectionWordCount,
                    CharacterCount = res.SectionCharacterCount,
                    ConcurrencyVersion = res.NewConcurrencyVersion
                };
                ActiveSectionSaveStatus = $"Saved ({res.SectionWordCount} words · Rev {res.NewConcurrencyVersion})";
                SelectedStructureSectionRevisionText = $"Rev {res.NewConcurrencyVersion} · {res.SectionWordCount} words";

                await RefreshSectionsAndFinalDocumentAsync(active.Id, forceReloadFinal: !HasUnsavedFinalDocumentChanges);
                await CompilePreviewAsync();
                _notifications.ShowSuccess("Section saved", $"Saved \"{_loadedStructureSectionDetail.Title}\" ({res.SectionWordCount} words).");
            }
            else
            {
                _notifications.ShowWarning("Could not save section", res.ErrorMessage ?? "Save failed.");
            }
        }, "Saving section…", "Could not save section.", _logger);
    }

    [RelayCommand]
    private async Task UpdateFinalDocumentAsync()
    {
        var active = _workspaceContext.Current;
        if (active is null) return;

        if (HasUnsavedFinalDocumentChanges)
        {
            var proceed = await _dialogService.ConfirmAsync(
                "Update Final Document?",
                "You have unsaved edits in the Final Document Editor. Reassembling from the latest saved sections will replace unsaved buffer changes. Save your edits first or continue to refresh?",
                confirmText: "Refresh from Saved Sections",
                cancelText: "Keep Editing");
            if (!proceed) return;
        }

        await RunBusyAsync(async () =>
        {
            await RefreshSectionsAndFinalDocumentAsync(active.Id, forceReloadFinal: true);
            HasUnsavedFinalDocumentChanges = false;
            FinalEditorSaveStatusText = $"Updated Final Document from {AllSections.Count} saved section(s) at {DateTime.Now:HH:mm}.";
            _notifications.ShowSuccess("Final Document updated", "Assembled the latest saved chapters, sections, and bibliography.");
        }, "Assembling Final Document…", "Could not assemble Final Document.", _logger);
    }

    public async Task SaveFinalDocumentFromEditorAsync(Dictionary<Guid, (StructuredSectionContent Content, string PlainText)> sectionsById)
    {
        var active = _workspaceContext.Current;
        if (active is null || sectionsById.Count == 0) return;

        await RunBusyAsync(async () =>
        {
            var savedCount = 0;
            foreach (var (secId, (content, plainText)) in sectionsById)
            {
                var expectedVersion = _finalSectionConcurrencyMap.TryGetValue(secId, out var ver) ? ver : 0;
                var saveRes = await _documentService.SaveSectionContentAsync(new SaveSectionContentRequest(
                    active.Id,
                    secId,
                    content,
                    plainText,
                    expectedVersion));

                if (saveRes.Succeeded)
                {
                    _finalSectionConcurrencyMap[secId] = saveRes.NewConcurrencyVersion;
                    savedCount++;
                }
            }

            HasUnsavedFinalDocumentChanges = false;
            await RefreshSectionsAndFinalDocumentAsync(active.Id, forceReloadFinal: false);
            await CompilePreviewAsync();
            FinalEditorSaveStatusText = $"Saved changes across {savedCount} section(s) and refreshed A4 Preview & Exports.";
            _notifications.ShowSuccess("Final Document saved", $"Reconciled edits across {savedCount} section(s).");
        }, "Reconciling Final Document changes…", "Could not save Final Document edits.", _logger);
    }

    private async Task RefreshSectionsAndFinalDocumentAsync(Guid workspaceId, bool forceReloadFinal, CancellationToken ct = default)
    {
        var doc = await _documentService.GetOrInitializeForWorkspaceAsync(workspaceId, ct);
        AllSections.Clear();
        TopChapters.Clear();
        foreach (var sec in doc.Sections.Where(s => !s.IsArchivedByTemplateSync))
        {
            AllSections.Add(sec);
            if (!sec.ParentSectionId.HasValue) TopChapters.Add(new SelectableChapterItem(sec));
        }
        SelectedStructureSection ??= AllSections.FirstOrDefault();

        var totalRev = Math.Max(1, AllSections.Sum(s => s.ConcurrencyVersion));
        FinalDocumentVersionLabel = $"Rev {totalRev} · {SelectedCitationStyle}";

        if (_referenceLibrary is not null)
        {
            var refs = await _referenceLibrary.ListForWorkspaceAsync(workspaceId, cancellationToken: ct);
            WorkspaceReferences.Clear();
            foreach (var r in refs) WorkspaceReferences.Add(r);
            RefreshFilteredCitationReferences();
        }

        if (!forceReloadFinal) return;

        var details = new List<ResearchDocumentSectionDetailDto>();
        _finalSectionConcurrencyMap.Clear();
        foreach (var sec in AllSections)
        {
            var d = await _documentService.GetSectionAsync(workspaceId, sec.Id, ct);
            if (d is not null)
            {
                details.Add(d);
                _finalSectionConcurrencyMap[d.Id] = d.ConcurrencyVersion;
            }
        }

        var bibEntries = CurrentSnapshot?.Bibliography.Select(b => b.FormattedReference).ToList() ?? [];
        var fmt = new DocumentFormattingSettingsDto(
            string.IsNullOrWhiteSpace(FontFamily) ? "Times New Roman" : FontFamily,
            BodyFontSizePt > 0 ? BodyFontSizePt : 12.0,
            LineSpacing is >= 1.0 and <= 3.0 ? LineSpacing : 1.5,
            6.0,
            Domain.Writer.DocumentPaperAppearance.LightPaper);

        FinalDocumentLoadRequested?.Invoke(this, new AssembledFinalDocumentPayload(
            string.IsNullOrWhiteSpace(ResearchTitle) ? WorkspaceTitle : ResearchTitle,
            Programme,
            InstitutionName,
            StudentName,
            SupervisorName,
            AcademicYear,
            fmt,
            MarginLeftInches,
            MarginRightInches,
            MarginTopInches,
            MarginBottomInches,
            details,
            bibEntries));
    }

    public void OpenInsertCitationModal(bool forFinalEditor)
    {
        _citationPickerTargetsFinalEditor = forFinalEditor;
        CitationLocatorInput = string.Empty;
        IsNarrativeCitation = false;
        RefreshFilteredCitationReferences();
        IsInsertCitationModalOpen = true;
    }

    [RelayCommand]
    private void CloseInsertCitationModal() => IsInsertCitationModalOpen = false;

    [RelayCommand]
    private async Task ConfirmInsertCitationAsync()
    {
        var active = _workspaceContext.Current;
        if (active is null || SelectedCitationReference is null || _citationService is null)
        {
            _notifications.ShowWarning("Select a reference", "Choose a verified reference from your workspace library to insert a citation.");
            return;
        }

        var targetSectionId = SelectedStructureSection?.Id ?? AllSections.FirstOrDefault()?.Id;
        if (targetSectionId is null) return;

        await RunBusyAsync(async () =>
        {
            var anchors = await _citationService.InsertCitationGroupAsync(new InsertDocumentCitationRequest(
                active.Id,
                targetSectionId.Value,
                [SelectedCitationReference.Id],
                string.IsNullOrWhiteSpace(CitationLocatorInput) ? null : CitationLocatorInput.Trim(),
                IsNarrativeCitation));

            var inserted = anchors.FirstOrDefault();
            if (inserted is not null)
            {
                EditorCitationInserted?.Invoke(this, (_citationPickerTargetsFinalEditor, inserted.Id, inserted.FormattedInTextLabel));
                IsInsertCitationModalOpen = false;
                _notifications.ShowSuccess("Citation inserted", $"Inserted structured citation {inserted.FormattedInTextLabel}.");
            }
        }, "Inserting structured citation…", "Could not insert citation.", _logger);
    }

    [RelayCommand]
    private async Task ExportFinalSubmissionPdfAsync()
    {
        var active = _workspaceContext.Current;
        if (active is null) return;

        if (_citationRepairService is not null)
        {
            var unresolved = await _citationRepairService.ScanUnresolvedCitationsAsync(active.Id);
            UnresolvedCitationCount = unresolved.Count;
            if (unresolved.Count > 0)
            {
                _notifications.ShowWarning(
                    "Unresolved evidence markers detected",
                    $"Final PDF export is blocked while {unresolved.Count} unresolved internal marker(s) remain. Use 'Review & Repair Citations' first, or use Draft PDF.");
                await OpenCitationRepairDialogAsync();
                return;
            }
        }

        SelectedFormat = ExportFormat.Pdf;
        await ExportDocumentCommand.ExecuteAsync(null);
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
        await RefreshSectionsAndFinalDocumentAsync(workspaceId, forceReloadFinal: true, ct);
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
                var labelMap = new Dictionary<Guid, string>();
                foreach (var sec in AllSections)
                {
                    var secAnchors = await _citationService.ListSectionCitationsAsync(active.Id, sec.Id);
                    foreach (var a in secAnchors) labelMap[a.Id] = a.FormattedInTextLabel;
                }
                if (labelMap.Count > 0) EditorCitationLabelsRefreshed?.Invoke(this, labelMap);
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
