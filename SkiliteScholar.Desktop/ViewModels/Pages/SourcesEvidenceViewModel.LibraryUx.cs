using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Domain.Sources;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>
/// Phase 7B presentation-layer UX state and commands for the redesigned Sources &amp; Evidence module:
/// human-readable filter/sort options, collapsible read-only details panels with explicit Edit toggles,
/// clean paginated local document reader, and safe Project Evidence -> Academic Source correction.
/// </summary>
public sealed partial class SourcesEvidenceViewModel
{
    private List<SourcesEvidenceUxHelpers.ReaderPage> _readerPages = [];

    // ==================== HUMAN-READABLE FILTER & SORT OPTIONS ====================
    public IReadOnlyList<SourcesEvidenceUxHelpers.DisplayOption<string>> SourceSortDisplayOptions { get; } =
        SourcesEvidenceUxHelpers.CreateSourceSortOptions();

    public IReadOnlyList<SourcesEvidenceUxHelpers.DisplayOption<AcademicSourceType?>> SourceTypeFilterOptions { get; } =
        SourcesEvidenceUxHelpers.CreateSourceTypeFilterOptions();

    public IReadOnlyList<SourcesEvidenceUxHelpers.DisplayOption<ProjectEvidenceCategory?>> EvidenceCategoryFilterOptions { get; } =
        SourcesEvidenceUxHelpers.CreateEvidenceCategoryFilterOptions();

    public IReadOnlyList<SourcesEvidenceUxHelpers.DisplayOption<ProjectEvidenceCategory>> EvidenceCategoryDisplayOptions { get; } =
        SourcesEvidenceUxHelpers.CreateEvidenceCategoryOptions();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveSourceFilters))]
    public partial SourcesEvidenceUxHelpers.DisplayOption<string> SelectedSortOption { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveSourceFilters))]
    public partial SourcesEvidenceUxHelpers.DisplayOption<AcademicSourceType?> SelectedSourceTypeFilter { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveEvidenceFilters))]
    public partial SourcesEvidenceUxHelpers.DisplayOption<ProjectEvidenceCategory?> SelectedEvidenceCategoryFilter { get; set; }

    public bool HasActiveSourceFilters =>
        !string.IsNullOrWhiteSpace(SourceSearchQuery)
        || SelectedSourceTypeFilter?.Value is not null
        || IncludeArchivedSources
        || !string.Equals(SelectedSortBy, "UpdatedDesc", StringComparison.Ordinal);

    public bool HasActiveEvidenceFilters =>
        !string.IsNullOrWhiteSpace(EvidenceSearchQuery)
        || SelectedEvidenceCategoryFilter?.Value is not null
        || IncludeArchivedEvidence;

    // ==================== COLLAPSIBLE DETAILS & EDIT MODE TOGGLES ====================
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DetailsPanelToggleLabel))]
    public partial bool IsDetailsPanelExpanded { get; set; } = true;

    public string DetailsPanelToggleLabel => IsDetailsPanelExpanded ? "Hide Details" : "Show Details";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSourceReadOnlyMode))]
    public partial bool IsEditingSourceMetadata { get; set; }

    public bool IsSourceReadOnlyMode => HasSelectedSource && !IsEditingSourceMetadata;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEvidenceReadOnlyMode))]
    public partial bool IsEditingEvidenceDetails { get; set; }

    public bool IsEvidenceReadOnlyMode => HasSelectedEvidence && !IsEditingEvidenceDetails;

    // ==================== READ-ONLY DISPLAY PROPERTIES ====================
    [ObservableProperty] public partial string SelectedSourceAuthorsDisplay { get; set; } = "Unknown Author";
    [ObservableProperty] public partial string SelectedSourceTypeDisplay { get; set; } = string.Empty;
    [ObservableProperty] public partial string SelectedSourceProcessingDisplay { get; set; } = string.Empty;
    [ObservableProperty] public partial string SelectedSourceIndexingDisplay { get; set; } = string.Empty;
    [ObservableProperty] public partial string SelectedSourceCitationPreview { get; set; } = string.Empty;
    [ObservableProperty] public partial string SelectedSourceTagsDisplay { get; set; } = string.Empty;
    [ObservableProperty] public partial string SelectedSourceVenueDisplay { get; set; } = string.Empty;

    [ObservableProperty] public partial string SelectedEvidenceCategoryDisplay { get; set; } = string.Empty;
    [ObservableProperty] public partial string SelectedEvidenceVerificationDisplay { get; set; } = string.Empty;
    [ObservableProperty] public partial string SelectedEvidenceAiContextDisplay { get; set; } = string.Empty;
    [ObservableProperty] public partial string SelectedEvidenceSizeDisplay { get; set; } = string.Empty;
    [ObservableProperty] public partial bool CanImportEvidenceAsAcademicSource { get; set; }

    // ==================== CLEAN PAGINATED DOCUMENT READER ====================
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReaderPageStatusText), nameof(CanGoToPreviousReaderPage), nameof(CanGoToNextReaderPage), nameof(HasMultipleReaderPages))]
    public partial int CurrentReaderPageIndex { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReaderPageStatusText), nameof(CanGoToPreviousReaderPage), nameof(CanGoToNextReaderPage), nameof(HasMultipleReaderPages))]
    public partial int TotalReaderPages { get; set; }

    [ObservableProperty] public partial double ReaderZoomFontSize { get; set; } = 13.5;
    [ObservableProperty] public partial bool ShowRawExtractionDiagnostics { get; set; }
    [ObservableProperty] public partial string ReaderSearchStatusText { get; set; } = string.Empty;

    public bool HasMultipleReaderPages => TotalReaderPages > 1;
    public bool CanGoToPreviousReaderPage => TotalReaderPages > 0 && CurrentReaderPageIndex > 0;
    public bool CanGoToNextReaderPage => TotalReaderPages > 0 && CurrentReaderPageIndex < TotalReaderPages - 1;
    public string ReaderPageStatusText => TotalReaderPages > 0
        ? $"Page {CurrentReaderPageIndex + 1} of {TotalReaderPages}"
        : "No pages";

    // ==================== KNOWLEDGE BASE EXTRA METRICS ====================
    [ObservableProperty] public partial int KbTotalSources { get; set; }
    [ObservableProperty] public partial int KbFullTextSources { get; set; }
    [ObservableProperty] public partial int KbFailedSources { get; set; }
    [ObservableProperty] public partial int KbTotalChunks { get; set; }
    [ObservableProperty] public partial bool ShowKbAdvancedDiagnostics { get; set; }

    // ==================== LIBRARY COUNT BADGES ====================
    [ObservableProperty] public partial int AcademicSourceCount { get; set; }
    [ObservableProperty] public partial int ProjectEvidenceCount { get; set; }
    [ObservableProperty] public partial int ResearchNoteCount { get; set; }

    // ==================== PHASE 7B.2: UNIFIED PASTE / DOI LOOKUP / REPAIR / EXPORT ====================
    [ObservableProperty] public partial bool IsPasteOrDoiImportOpen { get; set; }
    [ObservableProperty] public partial string PastedCitationText { get; set; } = string.Empty;
    [ObservableProperty] public partial string DoiOrTitleQuery { get; set; } = string.Empty;
    [ObservableProperty] public partial string DoiLookupStatusText { get; set; } = string.Empty;
    public ObservableCollection<ScholarlyMetadataCandidateDto> DoiLookupCandidates { get; } = [];

    private void InitializePhase7BUxDefaults()
    {
        SelectedSortOption = SourceSortDisplayOptions[0];
        SelectedSourceTypeFilter = SourceTypeFilterOptions[0];
        SelectedEvidenceCategoryFilter = EvidenceCategoryFilterOptions[0];
    }

    partial void OnSelectedSortOptionChanged(SourcesEvidenceUxHelpers.DisplayOption<string> value)
    {
        if (value is null) return;
        SelectedSortBy = value.Value;
        if (!_isLoading && _loadedWorkspaceId.HasValue)
        {
            _ = SearchSourcesAsync();
        }
    }

    partial void OnSelectedSourceTypeFilterChanged(SourcesEvidenceUxHelpers.DisplayOption<AcademicSourceType?> value)
    {
        if (!_isLoading && _loadedWorkspaceId.HasValue)
        {
            _ = SearchSourcesAsync();
        }
    }

    partial void OnSelectedEvidenceCategoryFilterChanged(SourcesEvidenceUxHelpers.DisplayOption<ProjectEvidenceCategory?> value)
    {
        if (!_isLoading && _loadedWorkspaceId.HasValue)
        {
            _ = SearchEvidenceAsync();
        }
    }

    partial void OnIncludeArchivedSourcesChanged(bool value)
    {
        OnPropertyChanged(nameof(HasActiveSourceFilters));
        if (!_isLoading && _loadedWorkspaceId.HasValue)
        {
            _ = SearchSourcesAsync();
        }
    }

    partial void OnIncludeArchivedEvidenceChanged(bool value)
    {
        OnPropertyChanged(nameof(HasActiveEvidenceFilters));
        if (!_isLoading && _loadedWorkspaceId.HasValue)
        {
            _ = SearchEvidenceAsync();
        }
    }

    partial void OnSourceSearchQueryChanged(string value)
    {
        OnPropertyChanged(nameof(HasActiveSourceFilters));
    }

    partial void OnEvidenceSearchQueryChanged(string value)
    {
        OnPropertyChanged(nameof(HasActiveEvidenceFilters));
    }

    partial void OnShowRawExtractionDiagnosticsChanged(bool value)
    {
        RebuildReaderPagesFromSelectedSource();
    }

    // ==================== COMMANDS ====================

    [RelayCommand]
    private void ToggleDetailsPanel() => IsDetailsPanelExpanded = !IsDetailsPanelExpanded;

    [RelayCommand]
    private void BeginEditSourceMetadata()
    {
        if (!CanEditSelectedSource) return;
        IsEditingSourceMetadata = true;
    }

    [RelayCommand]
    private void CancelEditSourceMetadata()
    {
        IsEditingSourceMetadata = false;
        if (SelectedSourceDetail is not null)
        {
            ApplySourceDetail(SelectedSourceDetail);
        }
    }

    [RelayCommand]
    private void BeginEditEvidenceDetails()
    {
        if (!CanEditSelectedEvidence) return;
        IsEditingEvidenceDetails = true;
    }

    [RelayCommand]
    private void CancelEditEvidenceDetails()
    {
        IsEditingEvidenceDetails = false;
        if (SelectedEvidence is not null)
        {
            _ = ApplySelectedEvidenceAsync(SelectedEvidence);
        }
    }

    [RelayCommand]
    private async Task ClearSourceFiltersAsync()
    {
        _isLoading = true;
        try
        {
            SourceSearchQuery = string.Empty;
            IncludeArchivedSources = false;
            SelectedSourceTypeFilter = SourceTypeFilterOptions[0];
            SelectedSortOption = SourceSortDisplayOptions[0];
            SelectedSortBy = "UpdatedDesc";
        }
        finally
        {
            _isLoading = false;
        }
        OnPropertyChanged(nameof(HasActiveSourceFilters));
        await SearchSourcesAsync();
    }

    [RelayCommand]
    private async Task ClearEvidenceFiltersAsync()
    {
        _isLoading = true;
        try
        {
            EvidenceSearchQuery = string.Empty;
            IncludeArchivedEvidence = false;
            SelectedEvidenceCategoryFilter = EvidenceCategoryFilterOptions[0];
        }
        finally
        {
            _isLoading = false;
        }
        OnPropertyChanged(nameof(HasActiveEvidenceFilters));
        await SearchEvidenceAsync();
    }

    [RelayCommand]
    private void NextReaderPage()
    {
        if (!CanGoToNextReaderPage) return;
        CurrentReaderPageIndex++;
        ApplyCurrentReaderPage();
    }

    [RelayCommand]
    private void PreviousReaderPage()
    {
        if (!CanGoToPreviousReaderPage) return;
        CurrentReaderPageIndex--;
        ApplyCurrentReaderPage();
    }

    [RelayCommand]
    private void ReaderZoomIn()
    {
        ReaderZoomFontSize = Math.Min(20.0, Math.Round(ReaderZoomFontSize + 1.5, 1));
    }

    [RelayCommand]
    private void ReaderZoomOut()
    {
        ReaderZoomFontSize = Math.Max(10.5, Math.Round(ReaderZoomFontSize - 1.5, 1));
    }

    [RelayCommand]
    private void ReaderResetZoom()
    {
        ReaderZoomFontSize = 13.5;
    }

    [RelayCommand]
    private void SearchWithinReader()
    {
        if (_readerPages.Count == 0)
        {
            ReaderSearchStatusText = "No readable text to search.";
            return;
        }

        var term = (ReaderSearchTerm ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(term))
        {
            ReaderSearchStatusText = string.Empty;
            return;
        }

        var matchingIndices = new List<int>();
        for (var i = 0; i < _readerPages.Count; i++)
        {
            if (_readerPages[i].Content.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                matchingIndices.Add(i);
            }
        }

        if (matchingIndices.Count == 0)
        {
            ReaderSearchStatusText = $"No matches for \"{term}\".";
            return;
        }

        // Advance to next matching page after current page, or wrap to first match.
        var nextMatch = matchingIndices.FirstOrDefault(idx => idx > CurrentReaderPageIndex, matchingIndices[0]);
        CurrentReaderPageIndex = nextMatch;
        ApplyCurrentReaderPage();
        ReaderSearchStatusText = $"Found on {matchingIndices.Count} page(s) — showing Page {nextMatch + 1}.";
    }

    /// <summary>
    /// Safe correction workflow for academic PDFs or DOCX documents that were mistakenly uploaded
    /// under Project Evidence. Reuses IAcademicSourceService (including SHA-256 duplicate detection,
    /// bibliographic extraction, and full-text chunking) and never silently deletes the original evidence.
    /// </summary>
    [RelayCommand]
    private async Task ImportEvidenceAsAcademicSourceAsync()
    {
        if (!IsEditable || SelectedEvidence is null || !_loadedWorkspaceId.HasValue) return;

        var evidence = SelectedEvidence;
        if (!SourcesEvidenceUxHelpers.IsPromotableToAcademicSource(evidence.FileExtension))
        {
            _notifications.ShowWarning(
                "Unsupported document type",
                "Only PDF, DOCX, TXT, and Markdown files can be imported as Academic Sources.");
            return;
        }

        if (string.IsNullOrWhiteSpace(evidence.ManagedFileFullPath) || !File.Exists(evidence.ManagedFileFullPath))
        {
            _notifications.ShowWarning(
                "Managed file unavailable",
                "The stored evidence file could not be located on disk.");
            return;
        }

        await RunBusyAsync(async () =>
        {
            var first = await _sourceService.ImportFileWithOriginalNameAsync(
                _loadedWorkspaceId.Value,
                evidence.ManagedFileFullPath,
                originalFileNameOverride: evidence.OriginalFileName,
                allowDuplicateImport: false);

            await RefreshStatsAsync();
            await SearchSourcesAsync();

            if (first.SkippedAsDuplicate && first.DuplicateMatch is not null)
            {
                ActiveTabIndex = 0;
                SelectedSourceSummary = Sources.FirstOrDefault(s => s.Id == first.DuplicateMatch.ExistingSourceId);
                _notifications.Show(
                    "Already in Academic Sources",
                    $"\"{first.DuplicateMatch.ExistingTitle}\" is already in your Academic Source Library. Your original Project Evidence record was kept intact.");
                return;
            }

            if (first.Succeeded && first.AcademicSourceId.HasValue)
            {
                ActiveTabIndex = 0;
                SelectedSourceSummary = Sources.FirstOrDefault(s => s.Id == first.AcademicSourceId.Value);
                _notifications.ShowSuccess(
                    "Imported as Academic Source",
                    $"Added \"{evidence.OriginalFileName}\" to Academic Sources with extracted bibliographic metadata. Your original Project Evidence record was preserved.");
                return;
            }

            ErrorMessage = first.ErrorMessage ?? "Could not import this file as an Academic Source.";
        }, "Importing as Academic Source…", "Could not import evidence as Academic Source.", _logger);
    }

    [RelayCommand]
    private void TogglePasteOrDoiImport()
    {
        IsPasteOrDoiImportOpen = !IsPasteOrDoiImportOpen;
        if (IsPasteOrDoiImportOpen)
        {
            DoiLookupStatusText = "Enter a DOI (e.g. 10.1016/...) or publication title to look up authoritative metadata via Crossref, DataCite, and OpenAlex, or paste BibTeX, RIS, or a formatted citation below.";
        }
    }

    [RelayCommand]
    private async Task PreviewPastedCitationsAsync()
    {
        if (!IsEditable || !_loadedWorkspaceId.HasValue) return;
        if (string.IsNullOrWhiteSpace(PastedCitationText))
        {
            ErrorMessage = "Paste BibTeX, RIS, EndNote, or formatted citation text first.";
            return;
        }

        await RunBusyAsync(async () =>
        {
            var preview = await _sourceService.PreviewReferenceTextAsync(_loadedWorkspaceId.Value, PastedCitationText);
            if (!preview.Succeeded || preview.Candidates.Count == 0)
            {
                ErrorMessage = preview.ErrorMessage ?? "Could not parse any references from the pasted text.";
                return;
            }

            ReferenceCandidates.Clear();
            foreach (var c in preview.Candidates)
            {
                ReferenceCandidates.Add(new SelectableReferenceCandidate { Source = c, IsSelected = c.IsSelected });
            }

            ReferenceImportHeader = $"{preview.FormatName} · {preview.Candidates.Count} entry/entries parsed (review missing fields and duplicates before importing)";
            IsReferenceImportOpen = true;
            IsPasteOrDoiImportOpen = false;
            ErrorMessage = null;
        }, "Parsing pasted references…", "Could not parse pasted references.", _logger);
    }

    [RelayCommand]
    private async Task LookupDoiOrTitleAsync()
    {
        if (!IsEditable || !_loadedWorkspaceId.HasValue) return;
        if (_enrichmentService is null)
        {
            DoiLookupStatusText = "Online metadata lookup service is not configured. You can still import BibTeX, RIS, or edit metadata offline.";
            return;
        }

        if (string.IsNullOrWhiteSpace(DoiOrTitleQuery))
        {
            DoiLookupStatusText = "Enter a DOI or publication title to search.";
            return;
        }

        await RunBusyAsync(async () =>
        {
            var matches = await _enrichmentService.SearchAsync(DoiOrTitleQuery.Trim());
            DoiLookupCandidates.Clear();
            foreach (var m in matches) DoiLookupCandidates.Add(m);

            DoiLookupStatusText = matches.Count == 0
                ? "No authoritative matches found (or network is offline). Import BibTeX/RIS or edit metadata manually."
                : $"Found {matches.Count} candidate match(es) from scholarly registries. Review before importing or applying.";
        }, "Querying Crossref / DataCite / OpenAlex…", "Metadata lookup failed.", _logger);
    }

    [RelayCommand]
    private async Task ImportDoiCandidateAsync(ScholarlyMetadataCandidateDto? candidate)
    {
        if (!IsEditable || !_loadedWorkspaceId.HasValue || candidate is null) return;

        await RunBusyAsync(async () =>
        {
            var authors = candidate.Authors
                .Select((a, idx) => new AcademicAuthorDto(Guid.NewGuid(), a.DisplayName, a.FamilyName, a.GivenName, a.IsOrganization, idx))
                .ToList();

            var req = new SaveAcademicSourceMetadataRequest(
                Title: candidate.Title,
                PublicationYear: candidate.PublicationYear,
                PublicationDate: null,
                SourceType: candidate.SourceType,
                JournalOrConference: candidate.JournalOrConference,
                Publisher: candidate.Publisher,
                Edition: null,
                Volume: candidate.Volume,
                Issue: candidate.Issue,
                PageRange: candidate.PageRange,
                Doi: candidate.Doi,
                Isbn: candidate.Isbn,
                Issn: candidate.Issn,
                Url: candidate.Url,
                Abstract: candidate.Abstract,
                Keywords: null,
                Language: "English",
                Institution: null,
                AccessDate: null,
                UserNotes: null,
                MetadataProvenance: MetadataProvenance.EnrichedScholarly,
                Authors: authors,
                Tags: []);

            var created = await _sourceService.CreateManualReferenceAsync(_loadedWorkspaceId.Value, req);
            IsPasteOrDoiImportOpen = false;
            ActiveTabIndex = 0;
            await RefreshStatsAsync();
            await SearchSourcesAsync();
            SelectedSourceSummary = Sources.FirstOrDefault(s => s.Id == created.Id);
            _notifications.ShowSuccess("Reference imported", $"Added \"{created.Title}\" via {candidate.ProviderName}. You can attach a PDF anytime.");
        }, "Importing scholarly reference…", "Could not import reference.", _logger);
    }

    [RelayCommand]
    private async Task ApplyDoiCandidateToSelectedSourceAsync(ScholarlyMetadataCandidateDto? candidate)
    {
        if (!CanEditSelectedSource || SelectedSourceDetail is null || !_loadedWorkspaceId.HasValue || candidate is null) return;

        await RunBusyAsync(async () =>
        {
            var existing = SelectedSourceDetail;
            var authors = candidate.Authors.Count > 0
                ? candidate.Authors.Select((a, idx) => new AcademicAuthorDto(Guid.NewGuid(), a.DisplayName, a.FamilyName, a.GivenName, a.IsOrganization, idx)).ToList()
                : existing.Authors.ToList();

            var req = new SaveAcademicSourceMetadataRequest(
                Title: string.IsNullOrWhiteSpace(candidate.Title) ? existing.Title : candidate.Title,
                PublicationYear: candidate.PublicationYear ?? existing.PublicationYear,
                PublicationDate: existing.PublicationDate,
                SourceType: candidate.SourceType != AcademicSourceType.Other ? candidate.SourceType : existing.SourceType,
                JournalOrConference: candidate.JournalOrConference ?? existing.JournalOrConference,
                Publisher: candidate.Publisher ?? existing.Publisher,
                Edition: existing.Edition,
                Volume: candidate.Volume ?? existing.Volume,
                Issue: candidate.Issue ?? existing.Issue,
                PageRange: candidate.PageRange ?? existing.PageRange,
                Doi: candidate.Doi ?? existing.Doi,
                Isbn: candidate.Isbn ?? existing.Isbn,
                Issn: candidate.Issn ?? existing.Issn,
                Url: candidate.Url ?? existing.Url,
                Abstract: candidate.Abstract ?? existing.Abstract,
                Keywords: existing.Keywords,
                Language: existing.Language,
                Institution: existing.Institution,
                AccessDate: existing.AccessDate,
                UserNotes: existing.UserNotes,
                MetadataProvenance: MetadataProvenance.EnrichedScholarly,
                Authors: authors,
                Tags: existing.Tags.ToList(),
                ExpectedConcurrencyVersion: existing.ConcurrencyVersion);

            var updated = await _sourceService.UpdateMetadataAsync(_loadedWorkspaceId.Value, existing.Id, req);
            IsPasteOrDoiImportOpen = false;
            ApplySourceDetail(updated);
            await SearchSourcesAsync();
            _notifications.ShowSuccess("Metadata enriched", $"Applied {candidate.ProviderName} metadata to \"{updated.Title}\".");
        }, "Applying scholarly metadata…", "Could not apply metadata.", _logger);
    }

    [RelayCommand]
    private async Task ReExtractSelectedSourceMetadataAsync()
    {
        if (!CanReprocessSource || SelectedSourceDetail is null || !_loadedWorkspaceId.HasValue) return;

        await RunBusyAsync(async () =>
        {
            var updated = await _sourceService.ReExtractMetadataAsync(
                _loadedWorkspaceId.Value,
                SelectedSourceDetail.Id,
                preserveManualOverrides: true);
            ApplySourceDetail(updated);
            await SearchSourcesAsync();
            _notifications.ShowSuccess(
                "Metadata re-extracted",
                $"Updated \"{updated.Title}\" ({updated.Authors.Count} author(s), {updated.PublicationYear?.ToString() ?? "n.d."}, {SourcesEvidenceUxHelpers.FormatSourceType(updated.SourceType)}).");
        }, "Re-extracting bibliographic metadata…", "Could not re-extract metadata.", _logger);
    }

    [RelayCommand]
    private async Task LookupMetadataForSelectedSourceAsync()
    {
        if (SelectedSourceDetail is null) return;
        DoiOrTitleQuery = !string.IsNullOrWhiteSpace(SelectedSourceDetail.Doi)
            ? SelectedSourceDetail.Doi
            : SelectedSourceDetail.Title;
        IsPasteOrDoiImportOpen = true;
        await LookupDoiOrTitleAsync();
    }

    [RelayCommand]
    private void CopyFormattedCitation()
    {
        if (string.IsNullOrWhiteSpace(SelectedSourceCitationPreview)) return;
        Clipboard.SetText(SelectedSourceCitationPreview);
        _notifications.ShowSuccess("Citation copied", "Formatted reference copied to clipboard.");
    }

    [RelayCommand]
    private async Task ExportBibTexAsync() => await ExportReferencesCoreAsync(isRis: false);

    [RelayCommand]
    private async Task ExportRisAsync() => await ExportReferencesCoreAsync(isRis: true);

    private async Task ExportReferencesCoreAsync(bool isRis)
    {
        if (!_loadedWorkspaceId.HasValue || _referenceLibrary is null) return;

        var dialog = new SaveFileDialog
        {
            Title = isRis ? "Export Workspace References (RIS)" : "Export Workspace References (BibTeX)",
            Filter = isRis ? "RIS Reference File (*.ris)|*.ris" : "BibTeX Reference File (*.bib)|*.bib",
            FileName = isRis ? "references.ris" : "references.bib"
        };
        if (dialog.ShowDialog() != true) return;

        await RunBusyAsync(async () =>
        {
            var content = isRis
                ? await _referenceLibrary.ExportRisAsync(_loadedWorkspaceId.Value)
                : await _referenceLibrary.ExportBibTeXAsync(_loadedWorkspaceId.Value);
            await File.WriteAllTextAsync(dialog.FileName, content, Encoding.UTF8);
            _notifications.ShowSuccess("References exported", $"Saved {(isRis ? "RIS" : "BibTeX")} file to {Path.GetFileName(dialog.FileName)}.");
        }, "Exporting references…", "Could not export references.", _logger);
    }

    // ==================== INTERNAL PRESENTATION SYNC HELPERS ====================

    private void UpdateReadOnlySourcePresentation(AcademicSourceDetailDto detail)
    {
        SelectedSourceAuthorsDisplay = detail.Authors.Count > 0
            ? string.Join("; ", detail.Authors.OrderBy(a => a.DisplayOrder).Select(a => a.DisplayName))
            : "No authors recorded";
        SelectedSourceTypeDisplay = SourcesEvidenceUxHelpers.FormatSourceType(detail.SourceType);
        SelectedSourceProcessingDisplay = SourcesEvidenceUxHelpers.FormatProcessingStatus(detail.ProcessingStatus);
        SelectedSourceIndexingDisplay = SourcesEvidenceUxHelpers.FormatSemanticStatus(detail.SemanticIndexingStatus);
        SelectedSourceCitationPreview = SourcesEvidenceUxHelpers.FormatCitationPreview(detail);
        SelectedSourceTagsDisplay = detail.Tags.Count > 0 ? string.Join(", ", detail.Tags) : "No tags";

        var venueParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(detail.JournalOrConference)) venueParts.Add(detail.JournalOrConference);
        if (!string.IsNullOrWhiteSpace(detail.Publisher)) venueParts.Add(detail.Publisher);
        if (detail.PublicationYear.HasValue) venueParts.Add(detail.PublicationYear.Value.ToString());
        SelectedSourceVenueDisplay = venueParts.Count > 0 ? string.Join(" · ", venueParts) : "Publication venue not recorded";

        RebuildReaderPagesFromSelectedSource();
        OnPropertyChanged(nameof(IsSourceReadOnlyMode));
    }

    private void RebuildReaderPagesFromSelectedSource()
    {
        ReaderSearchStatusText = string.Empty;
        var detail = SelectedSourceDetail;
        if (detail?.CurrentExtractedDocument is { HasReadableText: true } doc)
        {
            _readerPages = SourcesEvidenceUxHelpers.BuildReaderPages(
                doc.FullText,
                doc.Locations,
                ShowRawExtractionDiagnostics).ToList();
            TotalReaderPages = _readerPages.Count;
            CurrentReaderPageIndex = 0;
            ApplyCurrentReaderPage();
        }
        else
        {
            _readerPages = [];
            TotalReaderPages = 0;
            CurrentReaderPageIndex = 0;
        }
    }

    private void ApplyCurrentReaderPage()
    {
        if (_readerPages.Count == 0 || CurrentReaderPageIndex < 0 || CurrentReaderPageIndex >= _readerPages.Count)
        {
            return;
        }

        ReaderDisplayText = _readerPages[CurrentReaderPageIndex].Content;
    }

    private void UpdateReadOnlyEvidencePresentation(ProjectEvidenceDto? item)
    {
        if (item is null)
        {
            SelectedEvidenceCategoryDisplay = string.Empty;
            SelectedEvidenceVerificationDisplay = string.Empty;
            SelectedEvidenceAiContextDisplay = string.Empty;
            SelectedEvidenceSizeDisplay = string.Empty;
            CanImportEvidenceAsAcademicSource = false;
            IsEditingEvidenceDetails = false;
            OnPropertyChanged(nameof(IsEvidenceReadOnlyMode));
            return;
        }

        SelectedEvidenceCategoryDisplay = SourcesEvidenceUxHelpers.FormatEvidenceCategory(item.Category);
        SelectedEvidenceVerificationDisplay = SourcesEvidenceUxHelpers.FormatVerificationStatus(item.VerificationStatus);
        SelectedEvidenceAiContextDisplay = item.ContainsLikelySecrets
            ? "Excluded from AI assistance (potential secret detected)"
            : item.IncludeInAiContext
                ? "Available to AI research assistance"
                : "Excluded from AI research assistance";
        SelectedEvidenceSizeDisplay = DashboardViewModel.FormatBytes(item.SizeBytes);
        CanImportEvidenceAsAcademicSource = IsEditable && SourcesEvidenceUxHelpers.IsPromotableToAcademicSource(item.FileExtension);
        OnPropertyChanged(nameof(IsEvidenceReadOnlyMode));
    }
}
