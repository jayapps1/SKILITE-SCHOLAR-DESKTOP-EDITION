using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Writer;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class SelectableWorkspaceReferenceViewModel(WorkspaceReferenceDto reference) : ObservableObject
{
    public WorkspaceReferenceDto Reference { get; } = reference;
    public Guid ReferenceId => Reference.Id;
    public string Title => Reference.Title;
    public string Subtitle => $"{Reference.AuthorsDisplay} ({Reference.YearDisplay}) · {Reference.RagEligibilityBadge} · {Reference.Completeness.ScorePercent}% metadata";
    public bool IsEligibleForRag => Reference.IsEligibleForRagEvidence;

    [ObservableProperty] public partial bool IsSelected { get; set; }
}

/// <summary>
/// Phase 7B Final Citations, Selected Sources checklist, and Selected-Text editing integration
/// for ResearchWriterViewModel.
/// </summary>
public sealed partial class ResearchWriterViewModel
{
    private readonly ReferenceMetadataChanges? _metadataChanges;
    private readonly ReferenceReviewNavigation? _referenceReviewNavigation;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> _metadataRefreshRevisions = new();

    private void OnReferenceMetadataChanged(object? sender, ReferenceMetadataChanged change)
    {
        if (_disposed || _workspaceContext.Current?.Id != change.WorkspaceId || _currentUser.ResearcherId != change.ResearcherId) return;
        _metadataRefreshRevisions.AddOrUpdate(change.ReferenceId, change.Revision, (_, previous) => Math.Max(previous, change.Revision));
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
            _ = dispatcher.BeginInvoke(new Action(() => _ = RefreshChangedReferenceAsync(change)));
        else _ = RefreshChangedReferenceAsync(change);
    }

    private async Task RefreshChangedReferenceAsync(ReferenceMetadataChanged change)
    {
        try
        {
            var reference = await _referenceLibraryService.GetByIdAsync(change.WorkspaceId, change.ReferenceId);
            var snapshot = await _documentCitationService.BuildRefreshSnapshotAsync(change.WorkspaceId);
            if (_disposed || reference is null || reference.MetadataRevision < _metadataRefreshRevisions.GetValueOrDefault(change.ReferenceId)
                || _workspaceContext.Current?.Id != change.WorkspaceId
                || _currentUser.ResearcherId != change.ResearcherId) return;
            foreach (var collection in new[] { SelectableSources, CitationPickerReferences })
            {
                var previous = collection.FirstOrDefault(item => item.ReferenceId == reference.Id);
                if (previous is not null) collection[collection.IndexOf(previous)] =
                    new SelectableWorkspaceReferenceViewModel(reference) { IsSelected = previous.IsSelected };
            }
            BibliographyPreviewText = snapshot.Bibliography.FormattedBibliographyText;
            BibliographyStatsSummary = snapshot.Bibliography.Inventory?.SummaryText ?? "References refreshed.";
            SectionCitations.Clear();
            foreach (var anchor in snapshot.Anchors.Where(anchor => anchor.ResearchDocumentSectionId == SelectedSectionId)) SectionCitations.Add(anchor);
            RefreshLiveCitationRunsRequested?.Invoke(this, snapshot.Anchors.ToDictionary(a => a.Id, a => a.FormattedInTextLabel));
            await RefreshIntegrityDashboardAsync();
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Could not refresh a corrected reference in Writer"); }
    }

    private Func<string>? _selectedTextProvider;

    public IReadOnlyList<CitationStyleOption> AvailableCitationStyles { get; } = CitationStyleCatalog.AllStyles;

    public ObservableCollection<SelectableWorkspaceReferenceViewModel> SelectableSources { get; } = [];
    public ObservableCollection<SelectableWorkspaceReferenceViewModel> CitationPickerReferences { get; } = [];
    public ObservableCollection<DocumentCitationAnchorDto> SectionCitations { get; } = [];
    public ObservableCollection<DocumentCitationAnchorDto> DisconnectedSectionCitations { get; } = [];

    [ObservableProperty] public partial CitationStyleOption DocumentCitationStyle { get; set; } = CitationStyleOption.IEEE;
    [ObservableProperty] public partial string SourceFilterQuery { get; set; } = string.Empty;
    [ObservableProperty] public partial string CitationSearchQuery { get; set; } = string.Empty;
    [ObservableProperty] public partial string InsertCitationLocator { get; set; } = string.Empty;
    [ObservableProperty] public partial bool InsertCitationIsNarrative { get; set; }
    [ObservableProperty] public partial string BibliographyPreviewText { get; set; } = "No references cited yet.";
    [ObservableProperty] public partial string BibliographyStatsSummary { get; set; } = "0 cited · 0 uncited";
    [ObservableProperty] public partial string CapturedSelectedText { get; set; } = string.Empty;
    [ObservableProperty] public partial bool HasCapturedSelectedText { get; set; }

    public event EventHandler<string>? InsertFormattedTextRequested;
    public event EventHandler<(Guid AnchorId, string FormattedLabel)>? InsertLiveCitationRunRequested;
    public event EventHandler<IReadOnlyDictionary<Guid, string>>? RefreshLiveCitationRunsRequested;

    public void RegisterSelectedTextProvider(Func<string> provider) => _selectedTextProvider = provider;

    [RelayCommand]
    private void CaptureEditorSelection()
    {
        var text = _selectedTextProvider?.Invoke()?.Trim() ?? string.Empty;
        CapturedSelectedText = text;
        HasCapturedSelectedText = !string.IsNullOrWhiteSpace(text);
        AiDraftStatusMessage = HasCapturedSelectedText
            ? $"Captured {text.Length:N0} character(s) of selected text for targeted editing."
            : "Highlight text inside the editor first, then click Capture Selection.";
    }

    [RelayCommand]
    private void ClearCapturedSelection()
    {
        CapturedSelectedText = string.Empty;
        HasCapturedSelectedText = false;
    }

    [RelayCommand]
    private void OpenCitationsTab()
    {
        IsRightPanelExpanded = true;
        RightPanelSelectedTabIndex = 2;
    }

    partial void OnSourceFilterQueryChanged(string value)
    {
        _ = LoadWorkspaceReferencesForWriterAsync();
    }

    partial void OnCitationSearchQueryChanged(string value)
    {
        _ = LoadWorkspaceReferencesForWriterAsync();
    }

    private async Task LoadWorkspaceReferencesForWriterAsync()
    {
        if (_workspaceContext.Current is null)
        {
            SelectableSources.Clear();
            CitationPickerReferences.Clear();
            SectionCitations.Clear();
            return;
        }

        var wsId = _workspaceContext.Current.Id;
        try
        {
            var previouslySelectedSourceIds = SelectableSources.Where(s => s.IsSelected).Select(s => s.ReferenceId).ToHashSet();
            var previouslySelectedCiteIds = CitationPickerReferences.Where(s => s.IsSelected).Select(s => s.ReferenceId).ToHashSet();

            var filteredSources = await _referenceLibraryService.ListForWorkspaceAsync(wsId, SourceFilterQuery);
            SelectableSources.Clear();
            foreach (var r in filteredSources)
            {
                SelectableSources.Add(new SelectableWorkspaceReferenceViewModel(r) { IsSelected = previouslySelectedSourceIds.Contains(r.Id) });
            }

            var filteredCiteRefs = await _referenceLibraryService.ListForWorkspaceAsync(wsId, CitationSearchQuery);
            CitationPickerReferences.Clear();
            foreach (var r in filteredCiteRefs)
            {
                CitationPickerReferences.Add(new SelectableWorkspaceReferenceViewModel(r) { IsSelected = previouslySelectedCiteIds.Contains(r.Id) });
            }

            await RefreshSectionCitationsAndBibliographyAsync(wsId);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not load workspace references for Research Writer.");
        }
    }

    private async Task RefreshSectionCitationsAndBibliographyAsync(Guid workspaceId)
    {
        try
        {
            DocumentCitationStyle = await _documentCitationService.GetDocumentCitationStyleAsync(workspaceId);
            var report = await _documentCitationService.BuildBibliographyReportAsync(workspaceId);
            BibliographyPreviewText = string.IsNullOrWhiteSpace(report.FormattedBibliographyText)
                ? "No references cited in this manuscript yet."
                : report.FormattedBibliographyText;
            BibliographyStatsSummary = report.Inventory?.SummaryText ?? $"{report.CitedReferences.Count} cited; {report.BrokenCitationAnchors.Count} broken";

            SectionCitations.Clear();
            if (SelectedSectionId.HasValue)
            {
                var anchors = await _documentCitationService.ListSectionCitationsAsync(workspaceId, SelectedSectionId.Value);
                foreach (var a in anchors) SectionCitations.Add(a);
                var sectionId = SelectedSectionId.Value;
                var disconnected = await _documentCitationService.ListDisconnectedSectionCitationsAsync(workspaceId, sectionId);
                if (_workspaceContext.Current?.Id != workspaceId || SelectedSectionId != sectionId) return;
                DisconnectedSectionCitations.Clear();
                foreach (var a in disconnected) DisconnectedSectionCitations.Add(a);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not refresh citations/bibliography.");
        }
    }

    [RelayCommand]
    private async Task ChangeDocumentCitationStyleAsync(CitationStyleOption style)
    {
        if (IsReadOnly || _workspaceContext.Current is null) return;
        try
        {
            var report = await _documentCitationService.SetDocumentCitationStyleAsync(_workspaceContext.Current.Id, style);
            DocumentCitationStyle = report.CitationStyle;
            BibliographyPreviewText = string.IsNullOrWhiteSpace(report.FormattedBibliographyText)
                ? "No references cited in this manuscript yet."
                : report.FormattedBibliographyText;
            await RefreshSectionCitationsAndBibliographyAsync(_workspaceContext.Current.Id);
            if (SelectedSectionId.HasValue)
            {
                var updatedAnchors = await _documentCitationService.ListSectionCitationsAsync(_workspaceContext.Current.Id, SelectedSectionId.Value);
                RefreshLiveCitationRunsRequested?.Invoke(this, updatedAnchors.ToDictionary(a => a.Id, a => a.FormattedInTextLabel));
            }
            _notifications.ShowSuccess("Citation style updated", $"Live inline citations and bibliography switched to {style}.");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not change citation style", ex.Message);
        }
    }

    [RelayCommand]
    private async Task InsertSelectedCitationsAsync()
    {
        if (IsReadOnly || _workspaceContext.Current is null || !SelectedSectionId.HasValue) return;
        var selectedIds = CitationPickerReferences.Where(r => r.IsSelected).Select(r => r.ReferenceId).ToList();
        if (selectedIds.Count == 0)
        {
            _notifications.ShowWarning("No reference selected", "Select one or more references from the list to insert a citation.");
            return;
        }

        try
        {
            var inserted = await _documentCitationService.InsertCitationGroupAsync(new InsertDocumentCitationRequest(
                WorkspaceId: _workspaceContext.Current.Id,
                SectionId: SelectedSectionId.Value,
                ReferenceIds: selectedIds,
                Locator: InsertCitationLocator,
                IsNarrative: InsertCitationIsNarrative));

            var firstAnchor = inserted.FirstOrDefault();
            var label = firstAnchor?.FormattedInTextLabel;
            if (firstAnchor is not null && !string.IsNullOrWhiteSpace(label))
            {
                InsertLiveCitationRunRequested?.Invoke(this, (firstAnchor.Id, label));
            }

            foreach (var r in CitationPickerReferences) r.IsSelected = false;
            InsertCitationLocator = string.Empty;
            await RefreshSectionCitationsAndBibliographyAsync(_workspaceContext.Current.Id);
            _notifications.ShowSuccess("Citation inserted", $"Inserted {label} and updated project bibliography.");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not insert citation", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ReconnectCitationAtCaretAsync(DocumentCitationAnchorDto? anchor)
    {
        if (IsReadOnly || anchor is null || anchor.IsBroken || _workspaceContext.Current is null ||
            anchor.ResearchDocumentSectionId != SelectedSectionId || InsertLiveCitationRunRequested is null) return;
        var workspaceId = _workspaceContext.Current.Id;
        var sectionId = SelectedSectionId;
        await FlushPendingSaveAsync();
        if (HasUnsavedChanges || _workspaceContext.Current?.Id != workspaceId || SelectedSectionId != sectionId) return;
        if (!await _dialogService.ConfirmAsync("Reconnect citation?",
            $"Restore the original citation group for '{anchor.ReferenceTitle}' at the current caret? Review this placement before continuing.",
            "Reconnect at caret", "Cancel")) return;
        if (_workspaceContext.Current?.Id != workspaceId || SelectedSectionId != sectionId) return;
        try
        {
            var current = await _documentCitationService.ListDisconnectedSectionCitationsAsync(workspaceId, sectionId!.Value);
            var candidate = current.FirstOrDefault(a => a.Id == anchor.Id && !a.IsBroken);
            if (candidate is null || _workspaceContext.Current?.Id != workspaceId || SelectedSectionId != sectionId) return;
            InsertLiveCitationRunRequested.Invoke(this, (candidate.Id, candidate.FormattedInTextLabel));
            await FlushPendingSaveAsync();
            await RefreshSectionCitationsAndBibliographyAsync(workspaceId);
            if (!HasUnsavedChanges) _notifications.ShowSuccess("Citation reconnected", "The original citation identity was restored and saved.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not reconnect citation");
            _notifications.ShowWarning("Citation reconnection needs review", "Review the editor and save status before retrying.");
        }
    }

    public event EventHandler<Guid>? RemoveLiveCitationRunRequested;

    [RelayCommand]
    private async Task RemoveSectionCitationAsync(DocumentCitationAnchorDto? anchor)
    {
        if (IsReadOnly || anchor is null || _workspaceContext.Current is null) return;
        await _documentCitationService.RemoveCitationAsync(_workspaceContext.Current.Id, anchor.Id);
        RemoveLiveCitationRunRequested?.Invoke(this, anchor.Id);
        await RefreshSectionCitationsAndBibliographyAsync(_workspaceContext.Current.Id);
        _notifications.ShowSuccess("Citation removed", "Removed citation anchor and recalculated numbering.");
    }

    [RelayCommand]
    private async Task RefreshBibliographyAsync()
    {
        if (_workspaceContext.Current is null) return;
        await RefreshSectionCitationsAndBibliographyAsync(_workspaceContext.Current.Id);
    }

    [RelayCommand]
    private void InsertBibliographyIntoSection()
    {
        if (IsReadOnly || string.IsNullOrWhiteSpace(BibliographyPreviewText)) return;
        InsertFormattedTextRequested?.Invoke(this, $"\n\n{BibliographyPreviewText}\n");
        _notifications.ShowSuccess("Bibliography inserted", "Inserted formatted bibliography into the current section.");
    }

    [RelayCommand]
    private async Task ReplaceSelectedTextWithPreviewAsync()
    {
        if (CurrentAiPreview is null || !HasCapturedSelectedText || IsReadOnly || _workspaceContext.Current is null) return;
        var workspace = _workspaceContext.Current.Id; var section = SelectedSectionId; var owner = _currentUser.ResearcherId;
        try
        {
            await FlushPendingSaveAsync();
            if (HasUnsavedChanges || _workspaceContext.Current?.Id != workspace || SelectedSectionId != section || _currentUser.ResearcherId != owner) return;
            var updated = await _sectionAiDraftService.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
                CurrentAiPreview.WorkspaceId,
                CurrentAiPreview.SectionId,
                CurrentAiPreview,
                DraftInsertionMode.ReplaceSection,
                ConfirmedReplaceOverwrite: true,
                AlsoSaveToSavedDrafts: false,
                OriginalSelectedTextToReplace: CurrentAiPreview.GenerationRequest?.SelectedTextExcerpt ?? CapturedSelectedText));
            if (_workspaceContext.Current?.Id != workspace || SelectedSectionId != section || _currentUser.ResearcherId != owner) return;

            _loadedSection = updated;
            SectionWordCount = updated.WordCount;
            SectionCharacterCount = updated.CharacterCount;
            HasUnsavedChanges = false;
            ClearCapturedSelection();
            SectionContentLoaded?.Invoke(this, updated);
            await RefreshSectionCitationsAndBibliographyAsync(_workspaceContext.Current.Id);
            _notifications.ShowSuccess("Selected text updated", "Replaced only the selected passage while preserving unrelated text and anchors.");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not replace selected text", ex.Message);
        }
    }
}
