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
    private Func<string>? _selectedTextProvider;

    public IReadOnlyList<CitationStyleOption> AvailableCitationStyles { get; } =
    [
        CitationStyleOption.IEEE,
        CitationStyleOption.APA,
        CitationStyleOption.Harvard,
        CitationStyleOption.Vancouver
    ];

    public ObservableCollection<SelectableWorkspaceReferenceViewModel> SelectableSources { get; } = [];
    public ObservableCollection<SelectableWorkspaceReferenceViewModel> CitationPickerReferences { get; } = [];
    public ObservableCollection<DocumentCitationAnchorDto> SectionCitations { get; } = [];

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
            BibliographyStatsSummary = $"{report.CitedReferences.Count} cited · {report.UncitedReferences.Count} uncited · {report.BrokenCitationAnchors.Count} broken";

            SectionCitations.Clear();
            if (SelectedSectionId.HasValue)
            {
                var anchors = await _documentCitationService.ListSectionCitationsAsync(workspaceId, SelectedSectionId.Value);
                foreach (var a in anchors) SectionCitations.Add(a);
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
    private async Task RemoveSectionCitationAsync(DocumentCitationAnchorDto? anchor)
    {
        if (IsReadOnly || anchor is null || _workspaceContext.Current is null) return;
        await _documentCitationService.RemoveCitationAsync(_workspaceContext.Current.Id, anchor.Id);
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
        try
        {
            var updated = await _sectionAiDraftService.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
                CurrentAiPreview.WorkspaceId,
                CurrentAiPreview.SectionId,
                CurrentAiPreview,
                DraftInsertionMode.ReplaceSection,
                ConfirmedReplaceOverwrite: true,
                AlsoSaveToSavedDrafts: false,
                OriginalSelectedTextToReplace: CapturedSelectedText));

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
