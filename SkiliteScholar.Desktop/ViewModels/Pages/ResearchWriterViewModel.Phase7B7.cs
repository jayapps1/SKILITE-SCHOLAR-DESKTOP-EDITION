using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Literature;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Domain.Writer;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>
/// Per-block review card for structured AI draft approval (GAP-01).
/// Supports individual Accept, Reject, Edit, and Regenerate actions on paragraphs,
/// headings, lists, and editable tables.
/// </summary>
public sealed partial class DraftBlockReviewItemViewModel : ObservableObject
{
    public Guid BlockKey { get; } = Guid.NewGuid();
    public int OriginalIndex { get; }
    public DraftBlockKind Kind { get; }
    public string KindBadge { get; }

    [ObservableProperty] public partial DraftBlockDecisionState DecisionState { get; set; } = DraftBlockDecisionState.Accepted;
    [ObservableProperty] public partial string EditableText { get; set; }
    [ObservableProperty] public partial string TableCaption { get; set; }
    [ObservableProperty] public partial string TableSourceAttribution { get; set; }
    [ObservableProperty] public partial bool IsEditing { get; set; }

    public StructuredBlock SourceBlock { get; private set; }
    public bool IsTableBlock => Kind == DraftBlockKind.Table;
    public bool IsAccepted => DecisionState is DraftBlockDecisionState.Accepted or DraftBlockDecisionState.Edited;
    public bool IsRejected => DecisionState == DraftBlockDecisionState.Rejected;
    public string StateBadge => DecisionState.ToString();

    public DraftBlockReviewItemViewModel(int index, StructuredBlock block)
    {
        OriginalIndex = index;
        SourceBlock = block;
        Kind = block.BlockType switch
        {
            "table" => DraftBlockKind.Table,
            "heading1" or "heading2" or "heading3" => DraftBlockKind.Heading,
            "bullet_list" or "numbered_list" => DraftBlockKind.List,
            "image" => DraftBlockKind.ProposedFigure,
            _ => DraftBlockKind.Paragraph
        };
        KindBadge = Kind switch
        {
            DraftBlockKind.Table => $"Table ({block.TableRows?.Count ?? 0} rows)",
            DraftBlockKind.Heading => "Subheading",
            DraftBlockKind.List => "List",
            DraftBlockKind.ProposedFigure => "Figure",
            _ => "Paragraph"
        };
        EditableText = StructuredDraftBlockReviewHelper.ExtractBlockPlainText(block);
        TableCaption = block.TableCaption ?? string.Empty;
        TableSourceAttribution = block.TableSourceAttribution ?? string.Empty;
    }

    partial void OnDecisionStateChanged(DraftBlockDecisionState value)
    {
        OnPropertyChanged(nameof(IsAccepted));
        OnPropertyChanged(nameof(IsRejected));
        OnPropertyChanged(nameof(StateBadge));
    }

    public StructuredBlock ToEffectiveBlock()
    {
        if (DecisionState != DraftBlockDecisionState.Edited)
        {
            return SourceBlock;
        }

        if (Kind == DraftBlockKind.Table)
        {
            if (EditableText == StructuredDraftBlockReviewHelper.ExtractBlockPlainText(SourceBlock))
                return SourceBlock with { TableCaption = TableCaption, TableSourceAttribution = TableSourceAttribution };
            var lines = (EditableText ?? string.Empty)
                .Replace("\r\n", "\n")
                .Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var rows = lines
                .Select(l => new StructuredTableRow(l.Split('|').Select(c => c.Trim()).ToList()))
                .Where(r => r.Cells.Count > 0)
                .ToList();
            return SourceBlock with
            {
                TableRows = rows.Count > 0 ? rows : SourceBlock.TableRows,
                TableCaption = string.IsNullOrWhiteSpace(TableCaption) ? null : TableCaption.Trim(),
                TableSourceAttribution = string.IsNullOrWhiteSpace(TableSourceAttribution) ? null : TableSourceAttribution.Trim()
            };
        }

        return SourceBlock with
        {
            Runs = [new StructuredInlineRun(EditableText ?? string.Empty)]
        };
    }

    public void ApplyEditedTable(IReadOnlyList<StructuredTableRow> rows, string caption, string source)
    {
        SourceBlock = SourceBlock with { TableRows = rows, TableCaption = caption, TableSourceAttribution = source };
        EditableText = StructuredDraftBlockReviewHelper.ExtractBlockPlainText(SourceBlock);
        TableCaption = caption;
        TableSourceAttribution = source;
        DecisionState = DraftBlockDecisionState.Edited;
        IsEditing = false;
    }

    public void ApplyRegeneratedBlock(StructuredBlock replacement)
    {
        SourceBlock = replacement;
        EditableText = StructuredDraftBlockReviewHelper.ExtractBlockPlainText(replacement);
        DecisionState = DraftBlockDecisionState.Accepted;
        IsEditing = false;
    }
}

/// <summary>
/// Interactive review card for a proposed Mermaid diagram inside an AI draft preview (GAP-02).
/// </summary>
public sealed partial class ProposedDiagramReviewItemViewModel : ObservableObject
{
    public Guid ProposalId { get; }
    public string SuggestedTitle { get; }
    public string DiagramKind { get; }

    [ObservableProperty] public partial string EditableMermaidSource { get; set; }
    [ObservableProperty] public partial string EditableCaption { get; set; }
    [ObservableProperty] public partial bool IsApproved { get; set; }
    [ObservableProperty] public partial bool IsRejected { get; set; }
    [ObservableProperty] public partial bool IsInserted { get; set; }
    [ObservableProperty] public partial Guid? SavedDiagramArtifactId { get; set; }
    [ObservableProperty] public partial string ValidationBadge { get; set; }

    public ProposedDiagramReviewItemViewModel(ProposedDiagramDraftDto dto)
    {
        ProposalId = dto.ProposalId;
        SuggestedTitle = dto.Title;
        DiagramKind = dto.DiagramType;
        EditableMermaidSource = dto.EditableMermaidSource;
        EditableCaption = dto.Title;
        ValidationBadge = dto.IsValidSyntax && dto.IsSafeForRendering
            ? $"Valid {dto.DiagramType} Mermaid"
            : $"Needs review: {string.Join("; ", dto.ValidationIssues)}";
    }
}

public sealed partial class ResearchWriterViewModel
{
    // ── GAP-01 & GAP-02: Per-Block Structured Draft Review & Proposed Diagrams ──
    public ObservableCollection<DraftBlockReviewItemViewModel> DraftBlockReviewItems { get; } = [];
    public ObservableCollection<ProposedDiagramReviewItemViewModel> ProposedDiagramReviewItems { get; } = [];
    public ObservableCollection<DraftArtefactDependencyDto> DraftArtefactDependencies { get; } = [];

    public bool HasDraftBlockReviewItems => DraftBlockReviewItems.Count > 0;
    public bool HasProposedDiagramReviewItems => ProposedDiagramReviewItems.Count > 0;
    public bool HasDraftArtefactDependencies => DraftArtefactDependencies.Count > 0;

    // ── GAP-03: Statistical Results & Chart Picker ──
    public ObservableCollection<SavedAnalysisRunDto> SavedStatisticalRuns { get; } = [];
    [ObservableProperty] public partial SavedAnalysisRunDto? SelectedStatisticalRun { get; set; }
    [ObservableProperty] public partial bool StatIncludeTable { get; set; } = true;
    [ObservableProperty] public partial bool StatIncludeChart { get; set; } = true;
    [ObservableProperty] public partial bool StatIncludeInterpretation { get; set; } = true;
    [ObservableProperty] public partial bool AllowStaleStatisticalInsertion { get; set; }
    [ObservableProperty] public partial string StatisticalPickerStatus { get; set; } = "Select a saved statistical analysis snapshot to insert.";

    // ── GAP-06: Interrupted Draft Checkpoint Recovery ──
    [ObservableProperty] public partial bool HasInterruptedDraftCheckpoint { get; set; }
    [ObservableProperty] public partial string InterruptedDraftBannerText { get; set; } = string.Empty;

    // ── Academic Integrity Dashboard & Manuscript Health ──
    public ObservableCollection<AcademicIntegrityIndicatorDto> IntegrityIndicators { get; } = [];
    public ObservableCollection<ManuscriptRecoveryFindingDto> FilteredHealthFindings { get; } = [];
    public ObservableCollection<IntegrityFindingGroup> IntegrityFindingGroups { get; } = [];
    [ObservableProperty] public partial string IntegritySearchText { get; set; } = string.Empty;
    partial void OnIntegritySearchTextChanged(string value) => ApplyIntegrityFilter(SelectedIntegrityFilterKey);
    [ObservableProperty] public partial string IntegrityFilterSummary { get; set; } = "No scan results yet.";
    [ObservableProperty] public partial string SelectedIntegritySeverity { get; set; } = "All";
    public IReadOnlyList<string> IntegritySeverityOptions { get; } = ["All", "Critical", "Warning", "Info"];
    partial void OnSelectedIntegritySeverityChanged(string value) => ApplyIntegrityFilter(SelectedIntegrityFilterKey);
    private CancellationTokenSource? _integrityScanCts;
    public sealed record IntegrityFindingGroup(string Label, IReadOnlyList<ManuscriptRecoveryFindingDto> Findings);

    private List<ManuscriptRecoveryFindingDto> _allHealthFindings = [];
    [ObservableProperty] public partial string? SelectedIntegrityFilterKey { get; set; }
    [ObservableProperty] public partial string IntegrityDashboardStatusText { get; set; } = "Run scan to inspect manuscript health (0 AI credits).";
    [ObservableProperty] public partial int HealthAutoFixableCount { get; set; }

    public void PopulateStructuredDraftReviewFromPreview(SectionAiDraftPreviewDto? preview)
    {
        DraftBlockReviewItems.Clear();
        ProposedDiagramReviewItems.Clear();
        DraftArtefactDependencies.Clear();

        if (preview is not null && preview.Succeeded)
        {
            var blocks = preview.StructuredContent?.Blocks ?? [];
            for (var i = 0; i < blocks.Count; i++)
            {
                DraftBlockReviewItems.Add(new DraftBlockReviewItemViewModel(i, blocks[i]));
            }

            if (preview.ProposedDiagrams is { Count: > 0 })
            {
                foreach (var d in preview.ProposedDiagrams)
                {
                    ProposedDiagramReviewItems.Add(new ProposedDiagramReviewItemViewModel(d));
                }
            }
        }

        OnPropertyChanged(nameof(HasDraftBlockReviewItems));
        OnPropertyChanged(nameof(HasProposedDiagramReviewItems));
        OnPropertyChanged(nameof(HasDraftArtefactDependencies));
    }

    [RelayCommand]
    private void AcceptDraftBlock(DraftBlockReviewItemViewModel? item)
    {
        if (item is null) return;
        item.DecisionState = item.IsEditing ? DraftBlockDecisionState.Edited : DraftBlockDecisionState.Accepted;
        item.IsEditing = false;
        RecomputeRejectedArtefactDependencies();
    }

    [RelayCommand]
    private void RejectDraftBlock(DraftBlockReviewItemViewModel? item)
    {
        if (item is null) return;
        item.DecisionState = DraftBlockDecisionState.Rejected;
        item.IsEditing = false;
        RecomputeRejectedArtefactDependencies();
    }

    [RelayCommand]
    private void ToggleEditDraftBlock(DraftBlockReviewItemViewModel? item)
    {
        if (item is null) return;
        item.IsEditing = !item.IsEditing;
        if (!item.IsEditing)
        {
            item.DecisionState = DraftBlockDecisionState.Edited;
        }
        RecomputeRejectedArtefactDependencies();
    }

    [RelayCommand]
    private async Task RegenerateDraftBlockAsync(DraftBlockReviewItemViewModel? item)
    {
        if (item is null || CurrentAiPreview is null || _workspaceContext.Current is null || !SelectedSectionId.HasValue) return;
        try
        {
            var req = new RegenerateDraftBlockRequest(
                _workspaceContext.Current.Id,
                SelectedSectionId.Value,
                CurrentAiPreview,
                BuildCurrentAiDraftRequest(SelectedDraftAction),
                item.OriginalIndex);
            var res = await _sectionAiDraftService.RegenerateDraftBlockAsync(req);
            if (res.Succeeded && res.RegeneratedBlock is not null)
            {
                item.ApplyRegeneratedBlock(res.RegeneratedBlock);
                _notifications.ShowSuccess("Block Regenerated", $"Updated {item.KindBadge} block.");
            }
            else
            {
                _notifications.ShowWarning("Block regeneration failed", res.ErrorMessage ?? "Could not regenerate block.");
            }
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Block regeneration failed", ex.Message);
        }
    }

    [RelayCommand]
    private void CleanDanglingArtefactReference(DraftArtefactDependencyDto? dep)
    {
        if (dep is null) return;
        var accepted = DraftBlockReviewItems.Where(b => b.IsAccepted).ToList();
        if (dep.ProseBlockIndex >= 0 && dep.ProseBlockIndex < accepted.Count)
        {
            var target = accepted[dep.ProseBlockIndex];
            target.EditableText = dep.SuggestedCleanedProse;
            target.DecisionState = DraftBlockDecisionState.Edited;
            RecomputeRejectedArtefactDependencies();
            _notifications.ShowSuccess("Reference cleaned", "Removed dangling reference to rejected artefact.");
        }
    }

    [RelayCommand]
    private void MoveDraftBlockUp(DraftBlockReviewItemViewModel? item)
    {
        if (item is null) return;
        var idx = DraftBlockReviewItems.IndexOf(item);
        if (idx <= 0) return;
        DraftBlockReviewItems.Move(idx, idx - 1);
        RecomputeRejectedArtefactDependencies();
    }

    [RelayCommand]
    private void MoveDraftBlockDown(DraftBlockReviewItemViewModel? item)
    {
        if (item is null) return;
        var idx = DraftBlockReviewItems.IndexOf(item);
        if (idx < 0 || idx >= DraftBlockReviewItems.Count - 1) return;
        DraftBlockReviewItems.Move(idx, idx + 1);
        RecomputeRejectedArtefactDependencies();
    }

    [RelayCommand]
    private void EditDraftTableBlockInGrid(DraftBlockReviewItemViewModel? item)
    {
        if (item is null || !item.IsTableBlock) return;
        var effective = item.ToEffectiveBlock();
        var headers = effective.TableRows is { Count: > 0 } ? effective.TableRows[0].VisibleCells : ["Column 1", "Column 2"];
        var rows = effective.TableRows is { Count: > 1 }
            ? effective.TableRows.Skip(1).Select(r => r.VisibleCells).ToList()
            : [];

        var dlg = new SkiliteScholar.Desktop.Views.Dialogs.AcademicTableEditorDialog(
            "Edit AI-Proposed Academic Table",
            item.TableCaption,
            item.TableSourceAttribution,
            headers,
            rows,
            showCrossReferenceOption: false, structuredRows: effective.TableRows);
        if (System.Windows.Application.Current?.MainWindow is { } owner) dlg.Owner = owner;
        if (dlg.ShowDialog() == true && dlg.Result is { } edited)
        {
            var allLines = new List<string> { string.Join(" | ", edited.Headers) };
            allLines.AddRange(edited.Rows.Select(r => string.Join(" | ", r)));
            item.EditableText = string.Join("\n", allLines);
            item.TableCaption = edited.Caption;
            item.TableSourceAttribution = edited.SourceAttribution;
            item.DecisionState = DraftBlockDecisionState.Edited;
            item.IsEditing = false;
            if (edited.StructuredRows is not null) item.ApplyEditedTable(edited.StructuredRows, edited.Caption, edited.SourceAttribution);
            RecomputeRejectedArtefactDependencies();
        }
    }

    [RelayCommand]
    private async Task CreateManualTableWithGridEditorAsync()
    {
        if (IsReadOnly || _workspaceContext.Current is null || !_activeDocumentId.HasValue || !SelectedSectionId.HasValue) return;
        await FlushPendingSaveAsync();
        if (HasUnsavedChanges) return;
        var workspaceId = _workspaceContext.Current.Id;
        var documentId = _activeDocumentId.Value;
        var sectionId = SelectedSectionId.Value;
        InsertTableResult? res = null;
        var dlg = new SkiliteScholar.Desktop.Views.Dialogs.AcademicTableEditorDialog(
            "Create Academic Table",
            "Comparison Summary Table",
            "Source: Author's compilation",
            ["Criterion", "Approach A", "Approach B"],
            [["Accuracy", "", ""], ["Performance", "", ""]],
            showCrossReferenceOption: true,
            persistAsync: async edited =>
            {
                if (_workspaceContext.Current?.Id != workspaceId) return false;
                res = await _documentTableService.InsertCustomTableIntoSectionAsync(new InsertCustomTableIntoSectionRequest(
                    workspaceId, documentId, sectionId, edited.Caption, edited.Headers, edited.Rows,
                    edited.SourceAttribution, InsertCrossReferenceSentence: edited.InsertCrossReferenceSentence));
                return res.Succeeded;
            });
        if (System.Windows.Application.Current?.MainWindow is { } owner) dlg.Owner = owner;
        if (dlg.ShowDialog() != true || dlg.Result is null) return;

        if (res?.Succeeded == true)
        {
            await ReloadCurrentSectionAsync();
            await LoadFiguresAndDiagramsAsync(_workspaceContext.Current.Id);
            _notifications.ShowSuccess("Table Inserted", $"Inserted {res.Anchor?.FormattedLabel}: {res.Anchor?.Caption}.");
        }
        else
        {
            _notifications.ShowWarning("Could not insert table", res?.ErrorMessage ?? "Unknown error.");
        }
    }

    [RelayCommand]
    private async Task EditDocumentTableAnchorAsync(DocumentTableAnchorDto? anchor)
    {
        if (IsReadOnly || _workspaceContext.Current is null || anchor is null) return;
        await FlushPendingSaveAsync();
        if (HasUnsavedChanges) return;
        var tableSection = await _documentService.GetSectionAsync(_workspaceContext.Current.Id, anchor.ResearchDocumentSectionId);
        var richRows = tableSection?.Content.Blocks.FirstOrDefault(b => b.TableAnchorId == anchor.Id)?.TableRows;
        DocumentTableAnchorDto? updated = null;
        var workspaceId = _workspaceContext.Current.Id;
        var dlg = new SkiliteScholar.Desktop.Views.Dialogs.AcademicTableEditorDialog(
            $"Edit {anchor.FormattedLabel}",
            anchor.Caption,
            anchor.SourceAttribution,
            richRows is { Count: > 0 } ? richRows[0].VisibleCells : anchor.Headers,
            richRows?.Skip(1).Select(r => r.VisibleCells).ToArray() ?? anchor.Rows,
            showCrossReferenceOption: false, structuredRows: richRows,
            persistAsync: async edited =>
            {
                if (_workspaceContext.Current?.Id != workspaceId) return false;
                updated = await _documentTableService.UpdateTableContentAsync(new UpdateTableContentRequest(
                    workspaceId, anchor.Id, edited.Caption, edited.SourceAttribution,
                    edited.Headers, edited.Rows, edited.StructuredRows, tableSection?.ConcurrencyVersion));
                return updated is not null;
            });
        if (System.Windows.Application.Current?.MainWindow is { } owner) dlg.Owner = owner;
        if (dlg.ShowDialog() != true || dlg.Result is null) return;

        if (updated is not null)
        {
            await ReloadCurrentSectionAsync();
            await LoadFiguresAndDiagramsAsync(_workspaceContext.Current.Id);
            _notifications.ShowSuccess("Table Updated", $"Saved changes to {updated.FormattedLabel}: {updated.Caption}.");
        }
    }

    public async Task ConvertInternalHeadingAtBlockIndexAsync(int headingBlockIndex)
    {
        if (IsReadOnly || _workspaceContext.Current is null || !SelectedSectionId.HasValue) return;
        await FlushPendingSaveAsync();
        if (HasUnsavedChanges) return;

        var wsId = _workspaceContext.Current.Id;
        var parentId = SelectedSectionId.Value;
        var preview = await _documentService.PreviewConvertInternalHeadingAsync(wsId, parentId, headingBlockIndex);
        if (!preview.CanConvert)
        {
            _notifications.ShowWarning("Cannot convert heading", preview.ValidationMessage ?? "Heading cannot be converted.");
            return;
        }

        var confirmed = await _dialogService.ConfirmAsync(
            "Convert Heading to Structural Subsection",
            $"{preview.ValidationMessage}\n\nA recovery checkpoint of the parent section will be saved automatically before moving content.",
            "Convert Subsection",
            "Cancel");
        if (!confirmed) return;

        var res = await _documentService.ConvertInternalHeadingToSubsectionAsync(new ConvertInternalHeadingToSubsectionRequest(
            wsId, parentId, headingBlockIndex, ResearcherConfirmed: true));
        if (res.Succeeded && res.CreatedSubsection is not null)
        {
            SelectedSectionId = res.CreatedSubsection.Id;
            await LoadWorkspaceDocumentAsync();
            _notifications.ShowSuccess("Subsection Created", $"Converted internal heading into structural subsection {res.CreatedSubsection.DisplayHeading}.");
        }
        else
        {
            _notifications.ShowWarning("Conversion failed", res.ErrorMessage ?? "Could not convert heading.");
        }
    }

    [RelayCommand]
    private async Task ApplySelectedDraftBlocksAsync()
    {
        // Primary safe acceptance: when the section already has content or this was a Regenerate action,
        // recommend Replace Section Content (with recovery snapshot) instead of silently appending duplicate text.
        var hasExistingContent = _loadedSection is not null && !string.IsNullOrWhiteSpace(_loadedSection.PlainTextSnapshot);
        var defaultMode = hasExistingContent || CurrentAiPreview?.Action == SectionDraftAction.Regenerate
            ? DraftInsertionMode.ReplaceSection
            : DraftInsertionMode.AppendToSection;
        await ApplySelectedDraftBlocksCoreAsync(defaultMode);
    }

    [RelayCommand]
    private async Task AppendSelectedDraftBlocksAsync()
    {
        await ApplySelectedDraftBlocksCoreAsync(DraftInsertionMode.AppendToSection);
    }

    private async Task ApplySelectedDraftBlocksCoreAsync(DraftInsertionMode mode)
    {
        if (CurrentAiPreview is null || _workspaceContext.Current is null || !SelectedSectionId.HasValue || _isApplyingPreview) return;
        if (CurrentAiPreview.SectionId != SelectedSectionId.Value)
        {
            _notifications.ShowWarning("Section mismatch", "This AI draft preview belongs to a different section. Switch back or discard the preview.");
            return;
        }
        var curated = DraftBlockReviewItems
            .Where(b => b.IsAccepted)
            .Select(b => b.ToEffectiveBlock())
            .ToList();
        if (curated.Count == 0)
        {
            _notifications.ShowWarning("No accepted blocks", "Accept at least one block before inserting into the section.");
            return;
        }

        _isApplyingPreview = true;
        try
        {
            await FlushPendingSaveAsync();
        if (HasUnsavedChanges) return;

            var confirmedReplace = false;
            if (mode == DraftInsertionMode.ReplaceSection)
            {
                var existing = await _documentService.GetSectionAsync(_workspaceContext.Current.Id, SelectedSectionId.Value);
                if (existing is not null && !string.IsNullOrWhiteSpace(existing.PlainTextSnapshot))
                {
                    var ok = await _dialogService.ConfirmAsync(
                        "Replace existing section content?",
                        $"Replace existing text in \"{CurrentAiPreview.SectionHeading}\" with {curated.Count} approved block(s)? A recovery snapshot of your previous text will be saved automatically.",
                        "Replace & Backup Previous",
                        "Cancel",
                        isDestructive: true);
                    if (!ok) return;
                }
                confirmedReplace = true;
            }

            RecomputeRejectedArtefactDependencies();
            if (DraftArtefactDependencies.Count > 0)
            {
                var confirm = await _dialogService.ConfirmAsync(
                    "Dangling Artefact Reference Detected",
                    $"{DraftArtefactDependencies.Count} accepted paragraph(s) still reference a rejected table or diagram. Clean them first or insert anyway?",
                    "Insert Anyway",
                    "Cancel");
                if (!confirm) return;
            }

            var wsId = _workspaceContext.Current.Id;
            var updated = await _sectionAiDraftService.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
                wsId,
                SelectedSectionId.Value,
                CurrentAiPreview,
                mode,
                ConfirmedReplaceOverwrite: confirmedReplace,
                ExplicitAcceptIncompleteDraft: CurrentAiPreview.IsIncompleteOrTruncated,
                CuratedBlocks: curated,
                AllowDanglingRejectedArtefactReferences: true,
                IdempotencyKey: CurrentAiPreview.PreviewId));
            await RecordWriterResearchAcceptanceAsync(CurrentAiPreview, null);

            _loadedSection = updated;
            SectionWordCount = updated.WordCount;
            SectionCharacterCount = updated.CharacterCount;
            SelectedSectionStatus = updated.CompletionStatus;
            HasUnsavedChanges = false;
            SaveStatusText = mode == DraftInsertionMode.ReplaceSection ? "Section replaced & saved" : "Approved blocks appended & saved";
            LastSavedDisplay = $"Last saved {DateTime.Now:HH:mm:ss}";
            UpdateMainChapterToggleState(updated);
            UpdateOutlineNodeMetrics(updated.Id, updated.WordCount, updated.CompletionStatus);
            SectionContentLoaded?.Invoke(this, updated);
            await RefreshSectionCitationsAndBibliographyAsync(wsId);
            await RefreshIntegrityDashboardAsync();

            // Preserve any pending proposed diagrams so approving prose never silently drops diagrams!
            DraftBlockReviewItems.Clear();
            OnPropertyChanged(nameof(HasDraftBlockReviewItems));
            var hasPendingDiagrams = ProposedDiagramReviewItems.Any(d => !d.IsInserted && !d.IsRejected);
            if (!hasPendingDiagrams)
            {
                CurrentAiPreview = null;
                HasCurrentAiPreview = false;
                PopulateStructuredDraftReviewFromPreview(null);
            }
            else
            {
                // Sync concurrency version so remaining diagram approvals/actions stay aligned
                CurrentAiPreview = CurrentAiPreview with { SectionConcurrencyVersionAtGeneration = updated.ConcurrencyVersion };
            }

            var verb = mode == DraftInsertionMode.ReplaceSection ? "Replaced section with" : "Appended";
            _notifications.ShowSuccess("Approved Blocks Applied", $"{verb} {curated.Count} approved block(s) in \"{updated.Title}\".");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not apply selected blocks", ex.Message);
        }
        finally
        {
            _isApplyingPreview = false;
        }
    }

    [RelayCommand]
    private async Task ApproveAndInsertProposedDiagramAsync(ProposedDiagramReviewItemViewModel? item)
    {
        if (item is null || _workspaceContext.Current is null || !SelectedSectionId.HasValue) return;
        try
        {
            var wsId = _workspaceContext.Current.Id;
            var validation = MermaidDiagramValidator.Validate(item.EditableMermaidSource);
            if (!validation.IsValid || !validation.IsSafe)
            {
                item.ValidationBadge = $"Invalid: {string.Join("; ", validation.Issues)}";
                _notifications.ShowWarning("Diagram validation failed", item.ValidationBadge);
                return;
            }

            var diagramType = MapMermaidKindToDiagramType(item.DiagramKind);
            var parsedDef = _diagramRenderingEngine?.TryParseSourceSyntax(diagramType, item.EditableMermaidSource)
                ?? new DiagramDefinitionModel(1, diagramType, DiagramLayoutDirection.TopToBottom,
                    [new DiagramNodeModel("N1", item.SuggestedTitle, "rounded")], []);

            var saved = await _diagramStudioService.SaveDiagramAsync(new SaveDiagramArtifactRequest(
                WorkspaceId: wsId,
                DiagramId: item.SavedDiagramArtifactId,
                Title: item.SuggestedTitle,
                DiagramType: diagramType,
                Origin: DiagramOrigin.AiGenerated,
                LayoutDirection: parsedDef.LayoutDirection,
                Caption: string.IsNullOrWhiteSpace(item.EditableCaption) ? item.SuggestedTitle : item.EditableCaption.Trim(),
                Definition: parsedDef,
                SourceSyntax: item.EditableMermaidSource,
                Description: $"Approved from AI draft for {SelectedSectionHeading}"));

            item.SavedDiagramArtifactId = saved.Id;
            item.IsApproved = true;
            item.IsRejected = false;

            if (!item.IsInserted)
            {
                var fig = await _documentFigureService.InsertDiagramIntoSectionAsync(new InsertFigureIntoReportRequest(
                    wsId,
                    SelectedSectionId.Value,
                    saved.Id,
                    saved.Caption,
                    InsertCrossReferenceSentence: true));
                item.IsInserted = true;
                item.ValidationBadge = $"Saved & inserted as {fig.FigureNumberLabel}";
                await ReloadCurrentSectionAsync();
                // Keep CurrentAiPreview concurrency version synchronized so approving a diagram before
                // accepting prose blocks never triggers a stale-version DocumentConcurrencyException.
                if (CurrentAiPreview is not null && _loadedSection is not null && CurrentAiPreview.SectionId == _loadedSection.Id)
                {
                    CurrentAiPreview = CurrentAiPreview with { SectionConcurrencyVersionAtGeneration = _loadedSection.ConcurrencyVersion };
                }
                _notifications.ShowSuccess("Diagram Inserted", $"Saved editable Mermaid source and inserted {fig.FigureNumberLabel}.");
            }
            else
            {
                await _documentFigureService.SyncLinkedFiguresForDiagramAsync(wsId, saved.Id);
                item.ValidationBadge = "Updated linked diagram revision";
                _notifications.ShowSuccess("Diagram Updated", "Updated saved diagram and synchronized linked figure.");
            }
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Diagram save/insert failed", ex.Message);
        }
    }

    [RelayCommand]
    private void RejectProposedDiagram(ProposedDiagramReviewItemViewModel? item)
    {
        if (item is null) return;
        item.IsRejected = true;
        item.IsApproved = false;
        item.ValidationBadge = "Rejected (not saved)";
        RecomputeRejectedArtefactDependencies();
    }

    [RelayCommand]
    private async Task LoadSavedStatisticalRunsAsync()
    {
        if (_statisticalAnalysisService is null || _workspaceContext.Current is null) return;
        try
        {
            var runs = await _statisticalAnalysisService.ListSavedRunsAsync(_workspaceContext.Current.Id);
            SavedStatisticalRuns.Clear();
            foreach (var r in runs) SavedStatisticalRuns.Add(r);
            StatisticalPickerStatus = runs.Count == 0
                ? "No saved statistical analysis snapshots in this workspace yet. Run an analysis in Research Analysis first."
                : $"{runs.Count} saved statistical snapshot(s) available ({runs.Count(r => r.IsPotentiallyStale)} stale).";
        }
        catch (Exception ex)
        {
            StatisticalPickerStatus = $"Could not load statistical snapshots: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task InsertSelectedStatisticalRunAsync()
    {
        if (_analysisReportService is null || _workspaceContext.Current is null || !SelectedSectionId.HasValue || SelectedStatisticalRun is null) return;
        try
        {
            var (ok, msg) = await _analysisReportService.InsertSavedAnalysisRunIntoReportAsync(
                _workspaceContext.Current.Id,
                SelectedSectionId.Value,
                SelectedStatisticalRun.Id,
                StatIncludeChart,
                StatIncludeTable,
                StatIncludeInterpretation,
                AllowStaleStatisticalInsertion);

            StatisticalPickerStatus = msg;
            if (ok)
            {
                await ReloadCurrentSectionAsync();
                _notifications.ShowSuccess("Statistical Result Inserted", msg);
            }
            else
            {
                _notifications.ShowWarning("Statistical insertion blocked", msg);
            }
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Statistical insertion failed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task CheckInterruptedDraftCheckpointAsync()
    {
        if (_workspaceContext.Current is null || !SelectedSectionId.HasValue)
        {
            HasInterruptedDraftCheckpoint = false;
            return;
        }
        try
        {
            var recovered = await _sectionAiDraftService.RecoverInterruptedDraftCheckpointAsync(
                _workspaceContext.Current.Id, SelectedSectionId.Value);
            HasInterruptedDraftCheckpoint = recovered is not null;
            InterruptedDraftBannerText = recovered is not null
                ? $"Interrupted AI draft checkpoint found ({recovered.WordCount:N0} words, {recovered.GeneratedUtc:g} UTC). Restore to review or continue writing."
                : string.Empty;
        }
        catch
        {
            HasInterruptedDraftCheckpoint = false;
        }
    }

    [RelayCommand]
    private async Task RestoreInterruptedDraftCheckpointAsync()
    {
        if (_workspaceContext.Current is null || !SelectedSectionId.HasValue) return;
        var recovered = await _sectionAiDraftService.RecoverInterruptedDraftCheckpointAsync(
            _workspaceContext.Current.Id, SelectedSectionId.Value);
        if (recovered is null)
        {
            HasInterruptedDraftCheckpoint = false;
            return;
        }
        CurrentAiPreview = recovered;
        PopulateStructuredDraftReviewFromPreview(recovered);
        HasInterruptedDraftCheckpoint = false;
        _notifications.ShowSuccess("Checkpoint Restored", $"Restored interrupted draft ({recovered.WordCount:N0} words) with preserved evidence citations.");
    }

    [RelayCommand]
    private async Task DiscardInterruptedDraftCheckpointAsync()
    {
        if (_workspaceContext.Current is null || !SelectedSectionId.HasValue) return;
        await _sectionAiDraftService.DiscardInterruptedDraftCheckpointAsync(_workspaceContext.Current.Id, SelectedSectionId.Value);
        HasInterruptedDraftCheckpoint = false;
        InterruptedDraftBannerText = string.Empty;
    }

    [RelayCommand]
    private async Task RefreshIntegrityDashboardAsync()
    {
        if (_manuscriptRecoveryService is null || _workspaceContext.Current is null) return;
        _integrityScanCts?.Cancel();
        _integrityScanCts?.Dispose();
        var scan = _integrityScanCts = new CancellationTokenSource();
        var workspaceId = _workspaceContext.Current.Id;
        var revision = _editorRevision;
        try
        {
            var report = await _manuscriptRecoveryService.AssessHealthAndPreviewRecoveryAsync(workspaceId, scan.Token);
            if (scan.IsCancellationRequested || _workspaceContext.Current?.Id != workspaceId || revision != _editorRevision) return;
            _allHealthFindings = report.Findings.ToList();
            HealthAutoFixableCount = report.AutoFixableCount;
            IntegrityIndicators.Clear();
            if (report.IntegrityOverview is not null)
            {
                foreach (var ind in report.IntegrityOverview.Indicators) IntegrityIndicators.Add(ind);
            }
            ApplyIntegrityFilter(SelectedIntegrityFilterKey);
            IntegrityDashboardStatusText = report.IsHealthy
                ? "Manuscript health check passed — 0 active integrity findings (0 AI credits)."
                : $"{report.CriticalCount} critical, {report.WarningCount} warning(s), {report.AutoFixableCount} safe auto-fixable (0 AI credits).";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (scan.IsCancellationRequested || _workspaceContext.Current?.Id != workspaceId) return;
            IntegrityDashboardStatusText = $"Health scan failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private void FilterIntegrityByIndicator(AcademicIntegrityIndicatorDto? indicator)
    {
        SelectedIntegrityFilterKey = SelectedIntegrityFilterKey == indicator?.Key ? null : indicator?.Key;
        ApplyIntegrityFilter(SelectedIntegrityFilterKey);
    }

    [RelayCommand]
    private async Task NavigateToHealthFindingAsync(ManuscriptRecoveryFindingDto? finding)
    {
        if (finding?.SectionId is null) return;
        var match = FlattenOutlineNodes(OutlineRoots).FirstOrDefault(n => n.SectionId == finding.SectionId.Value);
        if (match is not null)
        {
            await SelectOutlineSectionAsync(match);
        }
    }

    private bool CanOpenIntegrityReviewTool(ManuscriptRecoveryFindingDto? finding) => finding?.ActionKind is
        RecoveryActionKind.FlagPublicationIdentityConflict or RecoveryActionKind.FlagPublicationIdentityUnverified or RecoveryActionKind.FlagPublicationMetadataQuality or RecoveryActionKind.FlagNarrativeMetadataReview
        or RecoveryActionKind.FlagIncompleteCitedMetadata or RecoveryActionKind.FlagInactiveCitedReference
        or RecoveryActionKind.FlagBrokenReferenceAnchor or RecoveryActionKind.PruneGhostCitationAnchor
        or RecoveryActionKind.FlagMissingDiagram or RecoveryActionKind.FlagMissingFigureAsset
        or RecoveryActionKind.FlagUnconfirmedDecisionConflict
        || (finding?.ActionKind == RecoveryActionKind.FlagMissingArtefact
            && !finding.Reason.Contains("table", StringComparison.OrdinalIgnoreCase));

    [RelayCommand(CanExecute = nameof(CanOpenIntegrityReviewTool))]
    private async Task OpenIntegrityReviewToolAsync(ManuscriptRecoveryFindingDto? finding)
    {
        if (finding is null) return;
        await FlushPendingSaveAsync();
        if (HasUnsavedChanges) return;
        var route = finding.ActionKind switch
        {
            RecoveryActionKind.FlagUnconfirmedDecisionConflict => AppRoutes.ResearchStarter,
            RecoveryActionKind.FlagMissingDiagram or RecoveryActionKind.FlagMissingFigureAsset
                or RecoveryActionKind.FlagMissingArtefact => AppRoutes.DiagramStudio,
            _ => AppRoutes.ReferencesCitations
        };
        if (route == AppRoutes.ReferencesCitations && finding.TargetEntityId is Guid referenceId
            && finding.ActionKind is RecoveryActionKind.FlagPublicationIdentityConflict or RecoveryActionKind.FlagPublicationIdentityUnverified
                or RecoveryActionKind.FlagPublicationMetadataQuality or RecoveryActionKind.FlagNarrativeMetadataReview)
            _referenceReviewNavigation?.Request(new(_workspaceContext.Current!.Id, referenceId, true));
        _navigationService.NavigateTo(route);
    }

    [RelayCommand]
    private async Task ApplySafeHealthFixesAsync()
    {
        if (_manuscriptRecoveryService is null || _workspaceContext.Current is null) return;
        try
        {
            await FlushPendingSaveAsync();
            if (HasUnsavedChanges) return;
            var workspaceId = _workspaceContext.Current.Id;
            var preview = await _manuscriptRecoveryService.AssessHealthAndPreviewRecoveryAsync(workspaceId);
            var selected = preview.Findings.Where(f => f.CanAutoApply && f.Confidence == RecoveryConfidence.DeterministicSafe).ToArray();
            if (selected.Length == 0) { await RefreshIntegrityDashboardAsync(); return; }
            var summary = string.Join("\n", selected.GroupBy(f => new { f.ActionKind, f.SectionHeading })
                .Select(g => $"{g.Key.SectionHeading}: {g.Key.ActionKind} ({g.Count()})"));
            if (!await _dialogService.ConfirmAsync("Review safe manuscript corrections",
                $"{selected.Length} verified structural corrections:\n{summary}\n\nDisconnected citations will be preserved. A protected recovery checkpoint will be created.",
                "Apply reviewed corrections", "Cancel")) return;
            if (_workspaceContext.Current?.Id != workspaceId) return;
            var res = await _manuscriptRecoveryService.ApplyRecoveryAsync(
                new ApplyManuscriptRecoveryRequest(workspaceId, selected.Select(f => f.FindingId).ToArray(),
                    ExpectedDocumentRevision: preview.DocumentRevision));
            if (res.Succeeded)
            {
                _notifications.ShowSuccess("Manuscript Recovery Applied", res.Summary);
                await RefreshIntegrityDashboardAsync();
                await ReloadCurrentSectionAsync();
            }
            else
            {
                _notifications.ShowWarning("Recovery failed", res.ErrorMessage ?? res.Summary);
            }
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Recovery error", ex.Message);
        }
    }

    private void RecomputeRejectedArtefactDependencies()
    {
        DraftArtefactDependencies.Clear();
        var accepted = DraftBlockReviewItems.Where(b => b.IsAccepted).Select(b => b.ToEffectiveBlock()).ToList();
        var rejectedTables = DraftBlockReviewItems.Where(b => b.IsRejected && b.IsTableBlock).Select(b => string.IsNullOrWhiteSpace(b.TableCaption) ? b.KindBadge : b.TableCaption).ToList();
        var rejectedDiagrams = ProposedDiagramReviewItems.Where(d => d.IsRejected).Select(d => d.SuggestedTitle).ToList();

        var deps = StructuredDraftBlockReviewHelper.DetectRejectedArtefactDependencies(
            accepted,
            rejectedAnyTable: rejectedTables.Count > 0,
            rejectedAnyDiagramOrFigure: rejectedDiagrams.Count > 0,
            rejectedTableLabels: rejectedTables,
            rejectedDiagramOrFigureLabels: rejectedDiagrams);

        foreach (var dep in deps) DraftArtefactDependencies.Add(dep);
        OnPropertyChanged(nameof(HasDraftArtefactDependencies));
    }

    private void ApplyIntegrityFilter(string? key)
    {
        FilteredHealthFindings.Clear();
        IEnumerable<ManuscriptRecoveryFindingDto> q = _allHealthFindings;
        if (!string.IsNullOrWhiteSpace(key))
        {
            q = key switch
            {
                "evidence_gaps" => q.Where(f => f.ActionKind == RecoveryActionKind.FlagEvidenceSufficiencyGap && f.SectionHeading != "Manuscript Evidence Diversity"),
                "unsupported_claims" => q.Where(f => f.ActionKind is RecoveryActionKind.FlagUnsupportedClaim or RecoveryActionKind.FlagRawEvidenceMarker),
                "citation_concentration" => q.Where(f => f.ActionKind == RecoveryActionKind.FlagEvidenceSufficiencyGap && f.SectionHeading == "Manuscript Evidence Diversity"),
                "unconfirmed_decisions" => q.Where(f => f.ActionKind == RecoveryActionKind.FlagUnconfirmedDecisionConflict && f.SectionHeading.StartsWith("Research Decision (", StringComparison.Ordinal)),
                "conflicting_decisions" => q.Where(f => f.ActionKind == RecoveryActionKind.FlagUnconfirmedDecisionConflict && !f.SectionHeading.StartsWith("Research Decision (", StringComparison.Ordinal)),
                "missing_tables" => q.Where(f => f.ActionKind == RecoveryActionKind.FlagMissingTable || (f.ActionKind == RecoveryActionKind.FlagMissingArtefact && f.Reason.Contains("table", StringComparison.OrdinalIgnoreCase))),
                "missing_diagrams" => q.Where(f => f.ActionKind == RecoveryActionKind.FlagMissingDiagram || (f.ActionKind == RecoveryActionKind.FlagMissingArtefact && (f.Reason.Contains("diagram", StringComparison.OrdinalIgnoreCase) || f.Reason.Contains("figure", StringComparison.OrdinalIgnoreCase)))),
                "incomplete_sections" => q.Where(f => f.ActionKind == RecoveryActionKind.FlagIncompleteContent),
                "repetitive_content" => q.Where(f => f.ActionKind == RecoveryActionKind.FlagCrossSectionRepetition),
                "placeholder_writing" => q.Where(f => f.ActionKind == RecoveryActionKind.FlagPlaceholderSection),
                "metadata_conflicts" => q.Where(f => f.ActionKind is RecoveryActionKind.FlagIncompleteCitedMetadata or RecoveryActionKind.FlagInactiveCitedReference or RecoveryActionKind.FlagPublicationIdentityConflict or RecoveryActionKind.FlagPublicationMetadataQuality or RecoveryActionKind.FlagNarrativeMetadataReview),
                "unverified_publications" => q.Where(f => f.ActionKind == RecoveryActionKind.FlagPublicationIdentityUnverified),
                "broken_cross_refs" => q.Where(f => f.ActionKind is RecoveryActionKind.FlagBrokenReferenceAnchor or RecoveryActionKind.PruneGhostCitationAnchor or RecoveryActionKind.FlagMissingFigureAsset),
                "stale_statistics" => q.Where(f => f.ActionKind == RecoveryActionKind.FlagStaleStatisticalResult),
                _ => q
            };
        }
        if (!string.IsNullOrWhiteSpace(IntegritySearchText))
            q = q.Where(f => $"{f.SectionHeading} {f.Reason} {f.ProposedPreview}".Contains(IntegritySearchText.Trim(), StringComparison.OrdinalIgnoreCase));
        if (SelectedIntegritySeverity != "All") q = q.Where(f => f.Severity.ToString() == SelectedIntegritySeverity);
        foreach (var f in q) FilteredHealthFindings.Add(f);
        IntegrityFilterSummary = $"{FilteredHealthFindings.Count} of {_allHealthFindings.Count} findings; {_allHealthFindings.Count(f => f.Severity == RecoveryFindingSeverity.Info)} informational; {_allHealthFindings.Count(f => !f.CanAutoApply)} require review.";
        IntegrityFindingGroups.Clear();
        foreach (var group in FilteredHealthFindings.GroupBy(f => new { f.ActionKind, f.SectionHeading, f.Severity }))
            IntegrityFindingGroups.Add(new IntegrityFindingGroup(
                $"{group.Key.Severity}: {group.Key.SectionHeading} ? {group.Key.ActionKind} ({group.Count()})", group.ToArray()));
    }

    private async Task ReloadCurrentSectionAsync()
    {
        if (_workspaceContext.Current is null || !SelectedSectionId.HasValue) return;
        var detail = await _documentService.GetSectionAsync(_workspaceContext.Current.Id, SelectedSectionId.Value);
        if (detail is not null)
        {
            _loadedSection = detail;
            SectionContentLoaded?.Invoke(this, detail);
        }
    }

    private static DiagramType MapMermaidKindToDiagramType(string? kind)
        => (kind ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "erdiagram" or "er" => DiagramType.EntityRelationshipDiagram,
            "sequencediagram" or "sequence" => DiagramType.UmlSequence,
            "classdiagram" or "class" => DiagramType.UmlClass,
            "statediagram" or "statediagram-v2" or "state" => DiagramType.UmlState,
            "usecase" or "umlusecase" => DiagramType.UmlUseCase,
            "gantt" or "ganttchart" or "timeline" => DiagramType.GanttChart,
            "architecture" or "systemarchitecture" => DiagramType.SystemArchitecture,
            "conceptual" or "conceptualframework" => DiagramType.ConceptualFramework,
            "theoretical" or "theoreticalframework" => DiagramType.TheoreticalFramework,
            "methodology" or "researchprocess" => DiagramType.ResearchProcessDiagram,
            _ => DiagramType.Flowchart
        };

    private static IEnumerable<WriterOutlineNodeViewModel> FlattenOutlineNodes(IEnumerable<WriterOutlineNodeViewModel> roots)
    {
        foreach (var r in roots)
        {
            yield return r;
            foreach (var c in FlattenOutlineNodes(r.Children)) yield return c;
        }
    }
}
