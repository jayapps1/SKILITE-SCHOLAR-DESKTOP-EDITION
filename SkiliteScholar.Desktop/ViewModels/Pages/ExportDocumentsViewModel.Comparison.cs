using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Domain.Export;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class ReviewableChangeItem : ObservableObject
{
    public ParagraphComparisonItemDto Item { get; }
    [ObservableProperty] public partial MergeDecisionKind Decision { get; set; }
    [ObservableProperty] public partial string ManualResolvedText { get; set; }

    public ReviewableChangeItem(ParagraphComparisonItemDto item)
    {
        Item = item;
        Decision = item.ProposedDecision;
        ManualResolvedText = item.ProposedMergedText ?? item.ExternalText ?? item.CurrentText ?? string.Empty;
    }

    public string ChangeHeader =>
        $"{Item.SectionHeading} • ¶{Item.ParagraphIndex + 1} • {Item.ChangeKind}" +
        (Item.IsMovedParagraph ? " [Moved]" : string.Empty) +
        (Item.IsFormattingOnly ? " [Formatting]" : string.Empty) +
        (Item.IsWordTrackedRevision ? " [Word Tracked]" : string.Empty);
}

/// <summary>
/// Phase 6 partial ViewModel for side-by-side / three-way Document Comparison,
/// selective merge actions, conflict resolution editor, optional AI reconciliation,
/// supervisor feedback management, saved sessions, and merge history.
/// </summary>
public sealed partial class ExportDocumentsViewModel
{
    public IReadOnlyList<string> ComparisonFilterOptions { get; } =
    [
        "All Changes", "Conflicts Only", "Text Changes", "Formatting Only",
        "Moved Paragraphs", "Word Tracked Revisions", "Unreviewed", "Accepted", "Rejected"
    ];

    public IReadOnlyList<SupervisorFeedbackStatus> SupervisorFeedbackStatuses { get; } =
        Enum.GetValues<SupervisorFeedbackStatus>();

    public ObservableCollection<ReviewableChangeItem> AllComparisonChanges { get; } = [];
    public ObservableCollection<ReviewableChangeItem> FilteredComparisonChanges { get; } = [];
    public ObservableCollection<ComparisonSessionSummaryDto> SavedComparisonSessions { get; } = [];
    public ObservableCollection<SupervisorFeedbackDto> SupervisorFeedbackItems { get; } = [];
    public ObservableCollection<DocumentMergeHistorySummaryDto> MergeHistory { get; } = [];

    [ObservableProperty] public partial string CompareExternalFilePath { get; set; } = string.Empty;
    [ObservableProperty] public partial bool HasActiveComparison { get; set; }
    [ObservableProperty] public partial string ComparisonStatusBanner { get; set; } = "Select an externally edited Word document (.docx) to run Two-Way or Three-Way comparison.";
    [ObservableProperty] public partial string ComparisonModeDetail { get; set; } = string.Empty;
    [ObservableProperty] public partial string SelectedChangeFilter { get; set; } = "All Changes";
    [ObservableProperty] public partial string ChangeSearchQuery { get; set; } = string.Empty;
    [ObservableProperty] public partial ReviewableChangeItem? SelectedChangeItem { get; set; }
    [ObservableProperty] public partial bool BulkAcceptSafeNonConflicting { get; set; }
    [ObservableProperty] public partial string MergePreviewSummary { get; set; } = string.Empty;
    [ObservableProperty] public partial string MergeRevisionLabel { get; set; } = string.Empty;
    [ObservableProperty] public partial SupervisorFeedbackDto? SelectedFeedbackItem { get; set; }
    [ObservableProperty] public partial SupervisorFeedbackStatus SelectedFeedbackStatus { get; set; } = SupervisorFeedbackStatus.Pending;
    [ObservableProperty] public partial string SelectedFeedbackResolutionNotes { get; set; } = string.Empty;

    private DocumentComparisonResultDto? _activeComparison;
    private Guid? _activeComparisonSessionId;

    partial void OnSelectedChangeFilterChanged(string value) => ApplyComparisonFilter();
    partial void OnChangeSearchQueryChanged(string value) => ApplyComparisonFilter();

    partial void OnSelectedFeedbackItemChanged(SupervisorFeedbackDto? value)
    {
        if (value is null) return;
        SelectedFeedbackStatus = value.Status;
        SelectedFeedbackResolutionNotes = value.ResolutionNotes;
    }

    private async Task RefreshComparisonWorkspaceStateAsync(Guid workspaceId, CancellationToken ct)
    {
        var sessions = await _comparisonService.ListComparisonSessionsAsync(workspaceId, ct);
        SavedComparisonSessions.Clear();
        foreach (var s in sessions) SavedComparisonSessions.Add(s);

        var feedback = await _comparisonService.SyncAndListSupervisorFeedbackAsync(workspaceId, ct: ct);
        SupervisorFeedbackItems.Clear();
        foreach (var f in feedback) SupervisorFeedbackItems.Add(f);

        var history = await _comparisonService.ListMergeHistoryAsync(workspaceId, ct);
        MergeHistory.Clear();
        foreach (var h in history) MergeHistory.Add(h);
    }

    [RelayCommand]
    private async Task BrowseAndCompareWordDocumentAsync()
    {
        if (_workspaceContext.Current is null) return;
        var dlg = new OpenFileDialog
        {
            Title = "Select External Microsoft Word Document (.docx) to Compare",
            Filter = "Microsoft Word Document (*.docx)|*.docx",
            CheckFileExists = true
        };
        if (dlg.ShowDialog() != true) return;

        CompareExternalFilePath = dlg.FileName;
        _activeComparisonSessionId = null;
        await RunDocumentComparisonAsync();
    }

    [RelayCommand]
    private async Task RunDocumentComparisonAsync()
    {
        if (_workspaceContext.Current is null || string.IsNullOrWhiteSpace(CompareExternalFilePath)) return;
        IsBusy = true;
        try
        {
            var result = await _comparisonService.CompareWithExternalDocxAsync(new CompareExternalDocxRequest(
                _workspaceContext.Current.Id,
                CompareExternalFilePath,
                SelectedTrackedChangeMode));

            _activeComparison = result;
            HasActiveComparison = result.Succeeded;
            AllComparisonChanges.Clear();

            if (!result.Succeeded)
            {
                ComparisonStatusBanner = $"Comparison failed: {result.ErrorMessage}";
                ComparisonModeDetail = result.ModeExplanation;
                _notifications.ShowWarning("Comparison failed", result.ErrorMessage ?? "Could not compare document.");
                return;
            }

            foreach (var sec in result.Sections)
            {
                foreach (var p in sec.Paragraphs.Where(x => x.ChangeKind != ThreeWayChangeKind.Unchanged))
                {
                    AllComparisonChanges.Add(new ReviewableChangeItem(p));
                }
            }

            ApplyComparisonFilter();
            SelectedChangeItem = FilteredComparisonChanges.FirstOrDefault();

            ComparisonStatusBanner =
                $"{result.EffectiveMode} Comparison • {result.ExternalSourceLabel} • " +
                $"{result.SubstantiveChangeCount} substantive • {result.ConflictCount} conflict(s) • " +
                $"{result.StatisticalDiscrepancyCount} stat warning(s) • {result.SupervisorComments.Count} comment(s)";
            ComparisonModeDetail = result.ModeExplanation;
            MergeRevisionLabel = $"{result.EffectiveMode} merge — {result.ExternalSourceLabel}";

            // Sync imported supervisor comments into feedback panel automatically
            if (result.SupervisorComments.Count > 0)
            {
                var synced = await _comparisonService.SyncAndListSupervisorFeedbackAsync(
                    _workspaceContext.Current.Id, result.SupervisorComments, _activeComparisonSessionId);
                SupervisorFeedbackItems.Clear();
                foreach (var f in synced) SupervisorFeedbackItems.Add(f);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Document comparison failed.");
            _notifications.ShowWarning("Comparison error", ex.Message);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void NextComparisonChange()
    {
        if (FilteredComparisonChanges.Count == 0) return;
        var idx = SelectedChangeItem is null ? -1 : FilteredComparisonChanges.IndexOf(SelectedChangeItem);
        SelectedChangeItem = FilteredComparisonChanges[(idx + 1) % FilteredComparisonChanges.Count];
    }

    [RelayCommand]
    private void PreviousComparisonChange()
    {
        if (FilteredComparisonChanges.Count == 0) return;
        var idx = SelectedChangeItem is null ? 0 : FilteredComparisonChanges.IndexOf(SelectedChangeItem);
        SelectedChangeItem = FilteredComparisonChanges[(idx - 1 + FilteredComparisonChanges.Count) % FilteredComparisonChanges.Count];
    }

    [RelayCommand]
    private void KeepCurrentForSelectedChange()
    {
        if (SelectedChangeItem is null) return;
        SelectedChangeItem.Decision = MergeDecisionKind.KeepCurrent;
        ApplyComparisonFilter();
    }

    [RelayCommand]
    private void AcceptExternalForSelectedChange()
    {
        if (SelectedChangeItem is null) return;
        SelectedChangeItem.Decision = MergeDecisionKind.AcceptExternal;
        ApplyComparisonFilter();
    }

    [RelayCommand]
    private void ApplyManualResolutionForSelectedChange()
    {
        if (SelectedChangeItem is null) return;
        SelectedChangeItem.Decision = MergeDecisionKind.ManualResolution;
        ApplyComparisonFilter();
    }

    [RelayCommand]
    private void DeferSelectedChange()
    {
        if (SelectedChangeItem is null) return;
        SelectedChangeItem.Decision = MergeDecisionKind.Defer;
        ApplyComparisonFilter();
    }

    [RelayCommand]
    private async Task SuggestAiReconciliationForSelectedAsync()
    {
        if (_workspaceContext.Current is null || SelectedChangeItem is null) return;
        IsBusy = true;
        try
        {
            var res = await _comparisonService.SuggestAiReconciliationAsync(new AiReconciliationSuggestionRequest(
                _workspaceContext.Current.Id,
                SelectedChangeItem.Item.SectionHeading,
                SelectedChangeItem.Item.BaselineText,
                SelectedChangeItem.Item.CurrentText ?? string.Empty,
                SelectedChangeItem.Item.ExternalText ?? string.Empty));

            if (!res.Succeeded || string.IsNullOrWhiteSpace(res.SuggestedText))
            {
                _notifications.ShowWarning("AI reconciliation unavailable", res.ErrorMessage ?? "No suggestion returned.");
                return;
            }

            SelectedChangeItem.ManualResolvedText = res.SuggestedText;
            _notifications.ShowSuccess("AI suggestion ready", $"Loaded reviewable suggestion into the resolution editor ({res.ModelUsed ?? "AI"}). Click 'Use Manual Resolution' to adopt it.");
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task PreviewDocumentMergeAsync()
    {
        if (_workspaceContext.Current is null || _activeComparison is null) return;
        IsBusy = true;
        try
        {
            var decisions = CollectCurrentDecisions();
            var preview = await _comparisonService.BuildMergePreviewAsync(new MergePreviewRequest(
                _workspaceContext.Current.Id,
                CompareExternalFilePath,
                SelectedTrackedChangeMode,
                decisions,
                BulkAcceptSafeNonConflicting));

            MergePreviewSummary =
                (preview.CanCommit ? "READY TO COMMIT: " : "BLOCKED: ") +
                $"Accept {preview.AcceptedCount}, Combine {preview.CombinedCount}, Manual {preview.ManualResolutionCount}, " +
                $"Keep Current {preview.RejectedCount}, Defer {preview.DeferredCount}, Unresolved Conflicts {preview.UnresolvedConflictCount}" +
                (preview.BlockingErrors.Count > 0 ? $" • {string.Join(" | ", preview.BlockingErrors)}" : string.Empty);
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task CommitDocumentMergeAsync()
    {
        if (_workspaceContext.Current is null || _activeComparison is null) return;
        IsBusy = true;
        try
        {
            var decisions = CollectCurrentDecisions();
            var result = await _comparisonService.CommitMergeAsync(new CommitDocumentMergeRequest(
                _workspaceContext.Current.Id,
                CompareExternalFilePath,
                _activeComparison.CurrentDocumentConcurrencyVersion,
                SelectedTrackedChangeMode,
                decisions,
                BulkAcceptSafeNonConflicting,
                MergeRevisionLabel,
                _activeComparisonSessionId,
                ConfirmProceedWithWarnings: true));

            if (!result.Succeeded)
            {
                _notifications.ShowWarning("Merge blocked or rolled back", result.ErrorMessage ?? "Could not commit merge.");
                return;
            }

            HasActiveComparison = false;
            _activeComparison = null;
            AllComparisonChanges.Clear();
            FilteredComparisonChanges.Clear();
            MergePreviewSummary = string.Empty;
            await LoadWorkspaceExportDataAsync();

            _notifications.ShowSuccess("Merge committed",
                $"Updated {result.UpdatedSectionCount} section(s), added {result.AddedSectionCount} section(s). Pre-merge backup version saved automatically.");
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task SaveComparisonSessionAsync()
    {
        if (_workspaceContext.Current is null || _activeComparison is null) return;
        IsBusy = true;
        try
        {
            var saved = await _comparisonService.SaveComparisonSessionAsync(new SaveComparisonSessionRequest(
                _workspaceContext.Current.Id,
                _activeComparisonSessionId,
                MergeRevisionLabel,
                _activeComparison.EffectiveMode,
                _activeComparison.BaselineExportSnapshotId,
                CompareExternalFilePath,
                _activeComparison.ExternalSourceLabel,
                _activeComparison.ExternalFileSha256,
                _activeComparison.CurrentDocumentConcurrencyVersion,
                CollectCurrentDecisions()));

            _activeComparisonSessionId = saved.Id;
            await RefreshComparisonWorkspaceStateAsync(_workspaceContext.Current.Id, CancellationToken.None);
            _notifications.ShowSuccess("Session saved", $"Saved comparison session \"{saved.SessionTitle}\" for later resumption.");
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task ResumeComparisonSessionAsync(ComparisonSessionSummaryDto? session)
    {
        if (_workspaceContext.Current is null || session is null) return;
        IsBusy = true;
        try
        {
            var loaded = await _comparisonService.LoadComparisonSessionAsync(_workspaceContext.Current.Id, session.Id);
            if (loaded is null) return;

            _activeComparisonSessionId = loaded.Summary.Id;
            CompareExternalFilePath = loaded.ExternalFilePath;
            await RunDocumentComparisonAsync();

            var map = loaded.Decisions.ToDictionary(d => d.ChangeKey, StringComparer.Ordinal);
            foreach (var item in AllComparisonChanges)
            {
                if (map.TryGetValue(item.Item.ChangeKey, out var d))
                {
                    item.Decision = d.Decision;
                    if (!string.IsNullOrEmpty(d.ManualResolvedText)) item.ManualResolvedText = d.ManualResolvedText;
                }
            }
            ApplyComparisonFilter();

            if (loaded.Summary.IsStaleAgainstCurrentManuscript)
            {
                _notifications.ShowWarning("Manuscript changed", "The active manuscript was edited since this session was saved. Review refreshed changes before committing.");
            }
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task SaveSupervisorFeedbackUpdateAsync()
    {
        if (_workspaceContext.Current is null || SelectedFeedbackItem is null) return;
        IsBusy = true;
        try
        {
            await _comparisonService.UpdateSupervisorFeedbackAsync(new UpdateSupervisorFeedbackRequest(
                _workspaceContext.Current.Id,
                SelectedFeedbackItem.Id,
                SelectedFeedbackStatus,
                SelectedFeedbackResolutionNotes,
                LinkedChangeKey: SelectedChangeItem?.Item.ChangeKey));

            await RefreshComparisonWorkspaceStateAsync(_workspaceContext.Current.Id, CancellationToken.None);
            _notifications.ShowSuccess("Feedback updated", "Saved supervisor feedback status and resolution notes.");
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task CopySupervisorCorrectionSummaryAsync()
    {
        if (_workspaceContext.Current is null) return;
        var summary = await _comparisonService.GenerateSupervisorCorrectionSummaryAsync(_workspaceContext.Current.Id);
        Clipboard.SetText(summary);
        _notifications.ShowSuccess("Correction summary copied", "Clean supervisor correction summary (without internal IDs) copied to clipboard.");
    }

    private List<MergeChangeDecisionDto> CollectCurrentDecisions() =>
        AllComparisonChanges
            .Select(c => new MergeChangeDecisionDto(
                c.Item.ChangeKey,
                c.Decision,
                c.Decision == MergeDecisionKind.ManualResolution ? c.ManualResolvedText : null))
            .ToList();

    private void ApplyComparisonFilter()
    {
        FilteredComparisonChanges.Clear();
        var q = ChangeSearchQuery?.Trim() ?? string.Empty;

        foreach (var c in AllComparisonChanges)
        {
            var matchesFilter = SelectedChangeFilter switch
            {
                "Conflicts Only" => c.Item.IsBlockedFromBulkAccept,
                "Text Changes" => !c.Item.IsFormattingOnly,
                "Formatting Only" => c.Item.IsFormattingOnly,
                "Moved Paragraphs" => c.Item.IsMovedParagraph,
                "Word Tracked Revisions" => c.Item.IsWordTrackedRevision,
                "Unreviewed" => c.Decision == MergeDecisionKind.Pending,
                "Accepted" => c.Decision is MergeDecisionKind.AcceptExternal or MergeDecisionKind.CombineCompatible or MergeDecisionKind.ManualResolution,
                "Rejected" => c.Decision == MergeDecisionKind.KeepCurrent,
                _ => true
            };

            if (!matchesFilter) continue;

            if (!string.IsNullOrEmpty(q)
                && !c.Item.SectionHeading.Contains(q, StringComparison.OrdinalIgnoreCase)
                && !(c.Item.CurrentText?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
                && !(c.Item.ExternalText?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false))
            {
                continue;
            }

            FilteredComparisonChanges.Add(c);
        }
    }
}
