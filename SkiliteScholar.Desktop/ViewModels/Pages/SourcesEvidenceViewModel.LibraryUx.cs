using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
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
            var results = await _sourceService.ImportFilesAsync(
                _loadedWorkspaceId.Value,
                [evidence.ManagedFileFullPath],
                allowDuplicateImport: false);

            var first = results.FirstOrDefault();
            if (first is null)
            {
                ErrorMessage = "No import result was returned.";
                return;
            }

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
                    $"Added \"{evidence.Title}\" to Academic Sources for citation and RAG indexing. The original Project Evidence record was preserved — remove it manually only if no longer needed.");
                return;
            }

            ErrorMessage = first.ErrorMessage ?? "Could not import this file as an Academic Source.";
        }, "Importing as Academic Source…", "Could not import evidence as Academic Source.", _logger);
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
