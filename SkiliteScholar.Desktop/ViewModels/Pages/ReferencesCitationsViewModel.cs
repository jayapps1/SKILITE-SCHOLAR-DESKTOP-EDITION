using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using SkiliteScholar.Application.Abstractions.Platform;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>
/// Unified workspace-scoped References &amp; Citations ViewModel.
/// Connects directly to IAcademicSourceService (for canonical PDF/DOCX/TXT paper upload, content-hash duplicate detection,
/// text/metadata extraction, attaching/viewing papers, and archiving) and IUnifiedReferenceLibraryService
/// so References &amp; Citations and Sources &amp; Evidence always stay 100% synchronized.
/// </summary>
public sealed partial class SelectableMetadataFieldDiffItem : ObservableObject
{
    public MetadataFieldDiffDto Diff { get; }
    [ObservableProperty] public partial bool IsSelected { get; set; }

    public string StatusBadge =>
        Diff.IsProtectedByStrongerProvenance ? "Protected"
        : Diff.IsConflicting ? "Conflict"
        : string.IsNullOrWhiteSpace(Diff.CurrentValue) ? "Missing -> Fill"
        : "Update";

    public SelectableMetadataFieldDiffItem(MetadataFieldDiffDto diff)
    {
        Diff = diff;
        IsSelected = diff.RecommendedToApply && !diff.IsProtectedByStrongerProvenance;
    }
}

public sealed record SelectableCitationImportEntry(
    ParsedReferenceCandidate Candidate,
    string Title,
    string AuthorsDisplay,
    string YearDisplay,
    string Format);

public sealed partial class ReferencesCitationsViewModel : PageViewModel, IDisposable
{
    private readonly IWorkspaceContext _workspaceContext;
    private readonly IAcademicSourceService _sourceService;
    private readonly IUnifiedReferenceLibraryService _referenceLibrary;
    private readonly IDocumentCitationService _citationService;
    private readonly ICitationFormattingEngine _formattingEngine;
    private readonly IScholarlyMetadataEnrichmentService _enrichmentService;
    private readonly IReferenceReconciliationService _reconciliationService;
    private readonly IFolderLauncher _folderLauncher;
    private readonly INavigationService _navigationService;
    private readonly IDialogService _dialogService;
    private readonly INotificationService _notifications;
    private readonly ILogger<ReferencesCitationsViewModel> _logger;
    private bool _disposed;

    public ReferencesCitationsViewModel(
        IWorkspaceContext workspaceContext,
        IAcademicSourceService sourceService,
        IUnifiedReferenceLibraryService referenceLibrary,
        IDocumentCitationService citationService,
        ICitationFormattingEngine formattingEngine,
        IScholarlyMetadataEnrichmentService enrichmentService,
        IReferenceReconciliationService reconciliationService,
        IFolderLauncher folderLauncher,
        INavigationService navigationService,
        IDialogService dialogService,
        INotificationService notifications,
        ILogger<ReferencesCitationsViewModel> logger)
        : base(AppRoutes.ReferencesCitations)
    {
        _workspaceContext = workspaceContext;
        _sourceService = sourceService;
        _referenceLibrary = referenceLibrary;
        _citationService = citationService;
        _formattingEngine = formattingEngine;
        _enrichmentService = enrichmentService;
        _reconciliationService = reconciliationService;
        _folderLauncher = folderLauncher;
        _navigationService = navigationService;
        _dialogService = dialogService;
        _notifications = notifications;
        _logger = logger;

        _workspaceContext.Changed += OnWorkspaceChanged;
    }

    public IReadOnlyList<AcademicSourceType> SourceTypes { get; } = Enum.GetValues<AcademicSourceType>();
    public IReadOnlyList<EvidenceVerificationStatus> VerificationStatuses { get; } = Enum.GetValues<EvidenceVerificationStatus>();
    public IReadOnlyList<CitationStyleOption> CitationStyles { get; } =
        [CitationStyleOption.APA, CitationStyleOption.IEEE, CitationStyleOption.Harvard, CitationStyleOption.Chicago, CitationStyleOption.Vancouver, CitationStyleOption.MLA, CitationStyleOption.Numbered];

    public ObservableCollection<WorkspaceReferenceDto> References { get; } = [];
    public ObservableCollection<DuplicateReferenceGroupDto> DuplicateGroups { get; } = [];
    public ObservableCollection<ScholarlyMetadataCandidateDto> EnrichmentCandidates { get; } = [];
    public ObservableCollection<FormattedBibliographyEntryDto> CitedEntries { get; } = [];
    public ObservableCollection<WorkspaceReferenceDto> UncitedReferences { get; } = [];
    public ObservableCollection<WorkspaceReferenceDto> MissingMetadataReferences { get; } = [];
    public ObservableCollection<DocumentCitationAnchorDto> BrokenAnchors { get; } = [];
    public ObservableCollection<SelectableMetadataFieldDiffItem> ReviewFieldDiffs { get; } = [];
    public ObservableCollection<SelectableCitationImportEntry> PendingMultiCitationEntries { get; } = [];

    [ObservableProperty] public partial bool HasActiveWorkspace { get; set; }
    [ObservableProperty] public partial string WorkspaceTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string SearchQuery { get; set; } = string.Empty;
    [ObservableProperty] public partial int SelectedTabIndex { get; set; }
    [ObservableProperty] public partial CitationStyleOption ActiveCitationStyle { get; set; } = CitationStyleOption.IEEE;
    [ObservableProperty] public partial string LibrarySummaryText { get; set; } = "0 references";
    [ObservableProperty] public partial string FormattedBibliographyText { get; set; } = "No references cited yet.";
    [ObservableProperty] public partial string EditorModeBanner { get; set; } = "Select a reference or click + Add Reference.";

    // Professional Add Reference modal/panel state
    [ObservableProperty] public partial bool IsAddReferencePanelOpen { get; set; }
    [ObservableProperty] public partial string AddReferenceUploadStatus { get; set; } = string.Empty;
    [ObservableProperty] public partial string QuickDoiOrTitleSearch { get; set; } = string.Empty;
    [ObservableProperty] public partial MetadataReviewProposalDto? ActiveReviewProposal { get; set; }
    [ObservableProperty] public partial bool HasActiveReviewProposal { get; set; }
    [ObservableProperty] public partial string ReviewProposalSummary { get; set; } = string.Empty;
    [ObservableProperty] public partial bool HasPendingMultiCitationPicker { get; set; }
    [ObservableProperty] public partial string PendingMultiCitationPrompt { get; set; } = string.Empty;
    [ObservableProperty] public partial SelectableCitationImportEntry? SelectedMultiCitationEntry { get; set; }

    private string? _pendingMultiCitationSourceLabel;
    private MetadataFieldOrigin _pendingMultiCitationOrigin = MetadataFieldOrigin.ImportedBibTex;
    private IReadOnlyList<ReferenceAuthorInput>? _pendingProposalAuthors;

    [ObservableProperty] public partial WorkspaceReferenceDto? SelectedReference { get; set; }
    [ObservableProperty] public partial bool IsEditingReference { get; set; }

    // Reference Editor Fields
    [ObservableProperty] public partial Guid? EditReferenceId { get; set; }
    [ObservableProperty] public partial string EditTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string EditAuthorsText { get; set; } = string.Empty;
    [ObservableProperty] public partial AcademicSourceType EditSourceType { get; set; } = AcademicSourceType.JournalArticle;
    [ObservableProperty] public partial string EditYear { get; set; } = string.Empty;
    [ObservableProperty] public partial string EditJournal { get; set; } = string.Empty;
    [ObservableProperty] public partial string EditPublisher { get; set; } = string.Empty;
    [ObservableProperty] public partial string EditEdition { get; set; } = string.Empty;
    [ObservableProperty] public partial string EditVolume { get; set; } = string.Empty;
    [ObservableProperty] public partial string EditIssue { get; set; } = string.Empty;
    [ObservableProperty] public partial string EditPageRange { get; set; } = string.Empty;
    [ObservableProperty] public partial string EditDoi { get; set; } = string.Empty;
    [ObservableProperty] public partial string EditIsbn { get; set; } = string.Empty;
    [ObservableProperty] public partial string EditIssn { get; set; } = string.Empty;
    [ObservableProperty] public partial string EditUrl { get; set; } = string.Empty;
    [ObservableProperty] public partial string EditAccessDate { get; set; } = string.Empty;
    [ObservableProperty] public partial string EditInstitution { get; set; } = string.Empty;
    [ObservableProperty] public partial string EditKeywords { get; set; } = string.Empty;
    [ObservableProperty] public partial string EditAbstract { get; set; } = string.Empty;
    [ObservableProperty] public partial EvidenceVerificationStatus EditVerificationStatus { get; set; } = EvidenceVerificationStatus.Unverified;

    // Live Citation Preview
    [ObservableProperty] public partial string SelectedReferenceIeeePreview { get; set; } = string.Empty;
    [ObservableProperty] public partial string SelectedReferenceApaPreview { get; set; } = string.Empty;
    [ObservableProperty] public partial string SelectedReferenceHarvardPreview { get; set; } = string.Empty;
    [ObservableProperty] public partial string SelectedReferenceVancouverPreview { get; set; } = string.Empty;

    // Import Preview
    [ObservableProperty] public partial WorkspaceReferenceImportPreviewDto? PendingImportPreview { get; set; }
    [ObservableProperty] public partial bool HasPendingImportPreview { get; set; }
    [ObservableProperty] public partial string ImportPreviewSummary { get; set; } = string.Empty;

    // Scholarly Metadata Enrichment
    [ObservableProperty] public partial string EnrichmentQuery { get; set; } = string.Empty;
    [ObservableProperty] public partial string EnrichmentStatusText { get; set; } = string.Empty;

    protected override async Task OnNavigatedToAsync()
    {
        await LoadWorkspaceDataAsync();
    }

    partial void OnSearchQueryChanged(string value)
    {
        _ = LoadWorkspaceDataAsync();
    }

    partial void OnSelectedReferenceChanged(WorkspaceReferenceDto? value)
    {
        if (value is null)
        {
            SelectedReferenceIeeePreview = string.Empty;
            SelectedReferenceApaPreview = string.Empty;
            SelectedReferenceHarvardPreview = string.Empty;
            SelectedReferenceVancouverPreview = string.Empty;
            return;
        }

        LoadReferenceIntoEditor(value);
        SyncScopeFieldsFromReference(value);
        SelectedReferenceIeeePreview = _formattingEngine.FormatBibliographyEntry(CitationStyleOption.IEEE, value, 1);
        SelectedReferenceApaPreview = _formattingEngine.FormatBibliographyEntry(CitationStyleOption.APA, value);
        SelectedReferenceHarvardPreview = _formattingEngine.FormatBibliographyEntry(CitationStyleOption.Harvard, value);
        SelectedReferenceVancouverPreview = _formattingEngine.FormatBibliographyEntry(CitationStyleOption.Vancouver, value, 1);
        EnrichmentQuery = !string.IsNullOrWhiteSpace(value.Doi) ? value.Doi : value.Title;
        EditorModeBanner = $"Editing reference ({value.AttachmentBadge} · {value.RagEligibilityBadge} · {value.Completeness.ScorePercent}% metadata)";
    }

    [RelayCommand]
    private async Task LoadWorkspaceDataAsync()
    {
        var active = _workspaceContext.Current;
        if (active is null)
        {
            HasActiveWorkspace = false;
            WorkspaceTitle = string.Empty;
            References.Clear();
            DuplicateGroups.Clear();
            CitedEntries.Clear();
            UncitedReferences.Clear();
            MissingMetadataReferences.Clear();
            BrokenAnchors.Clear();
            return;
        }

        HasActiveWorkspace = true;
        WorkspaceTitle = active.Name;

        await RunBusyAsync(async () =>
        {
            var allList = await _referenceLibrary.ListForWorkspaceAsync(active.Id, SearchQuery);
            UpdateLibraryMetricsAndFilter(allList);
            var filtered = ApplyReferenceFilter(allList);
            var selectedId = SelectedReference?.Id;
            References.Clear();
            foreach (var r in filtered) References.Add(r);

            var report = await _citationService.BuildBibliographyReportAsync(active.Id);
            ActiveCitationStyle = report.CitationStyle;
            FormattedBibliographyText = string.IsNullOrWhiteSpace(report.FormattedBibliographyText)
                ? "No references cited in this workspace's manuscript yet."
                : report.FormattedBibliographyText;

            CitedEntries.Clear();
            foreach (var c in report.CitedReferences) CitedEntries.Add(c);

            UncitedReferences.Clear();
            foreach (var u in report.UncitedReferences) UncitedReferences.Add(u);

            MissingMetadataReferences.Clear();
            foreach (var m in report.MissingMetadataReferences) MissingMetadataReferences.Add(m);

            BrokenAnchors.Clear();
            foreach (var b in report.BrokenCitationAnchors) BrokenAnchors.Add(b);

            DuplicateGroups.Clear();
            foreach (var d in report.DuplicateGroups) DuplicateGroups.Add(d);

            LibrarySummaryText = $"{allList.Count} total · {ActiveResearchDesignCount} research design · {ActiveReportCitationsCount} report citations · {NeedsMetadataReviewCount} need review · {report.DuplicateGroups.Count} duplicate group(s)";
            SelectedReference = selectedId.HasValue ? References.FirstOrDefault(r => r.Id == selectedId.Value) : References.FirstOrDefault();
        }, "Loading reference library…", "Could not load references for this workspace.", _logger);
    }

    /// <summary>
    /// Opens the functional Add Reference panel with Upload Paper (default), Import BibTeX/RIS/EndNote/JSON,
    /// Search DOI/Title, Enter Manually, and Existing Sources sync.
    /// </summary>
    [RelayCommand]
    private void OpenAddReferencePanel()
    {
        if (_workspaceContext.Current is null)
        {
            _notifications.ShowWarning("No active workspace", "Select a research workspace before adding references.");
            return;
        }

        AddReferenceUploadStatus = string.Empty;
        IsAddReferencePanelOpen = true;
    }

    [RelayCommand]
    private void CloseAddReferencePanel()
    {
        IsAddReferencePanelOpen = false;
    }

    /// <summary>
    /// Recommended default Add Reference flow: upload one or more PDF, DOCX, or TXT academic papers
    /// through the canonical IAcademicSourceService (shared with Sources &amp; Evidence).
    /// </summary>
    [RelayCommand]
    private async Task UploadAcademicPapersAsync()
    {
        if (_workspaceContext.Current is null)
        {
            _notifications.ShowWarning("No active workspace", "Select a research workspace before uploading papers.");
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Upload Academic Papers (PDF, DOCX, TXT)",
            Filter = "Academic Documents (*.pdf;*.docx;*.txt)|*.pdf;*.docx;*.txt|PDF Files (*.pdf)|*.pdf|Word Documents (*.docx)|*.docx|Text Files (*.txt)|*.txt",
            Multiselect = true
        };
        if (dialog.ShowDialog() != true || dialog.FileNames.Length == 0) return;

        await UploadAcademicPaperPathsAsync(dialog.FileNames);
    }

    /// <summary>Testable entry point for uploading one or more paper paths (used by both file picker and drag-and-drop).</summary>
    public async Task<IReadOnlyList<SourceImportItemResult>> UploadAcademicPaperPathsAsync(IReadOnlyList<string> filePaths)
    {
        if (_workspaceContext.Current is null || filePaths.Count == 0) return [];
        var wsId = _workspaceContext.Current.Id;

        AddReferenceUploadStatus = $"Validating and importing {filePaths.Count} paper(s)…";
        var progress = new Progress<SourceImportProgress>(p =>
            AddReferenceUploadStatus = $"{p.StageMessage}: {p.CurrentFileName} ({p.CompletedCount}/{p.TotalCount})");

        var results = await _sourceService.ImportFilesAsync(wsId, filePaths, allowDuplicateImport: false, progress);
        var succeeded = results.Where(r => r.Succeeded).ToList();
        var duplicates = results.Where(r => r.SkippedAsDuplicate || (r.DuplicateMatch is not null && !r.Succeeded)).ToList();
        var failed = results.Where(r => !r.Succeeded && !r.SkippedAsDuplicate && r.DuplicateMatch is null).ToList();

        IsAddReferencePanelOpen = false;
        SelectedTabIndex = 0;
        await LoadWorkspaceDataAsync();

        if (succeeded.Count > 0)
        {
            var firstId = succeeded[0].AcademicSourceId;
            if (firstId.HasValue)
            {
                SelectedReference = References.FirstOrDefault(r => r.Id == firstId.Value);
            }
            _notifications.ShowSuccess(
                "Academic paper(s) added",
                $"Uploaded {succeeded.Count} paper(s) into {WorkspaceTitle}. Now available in both References & Citations and Sources & Evidence. Review extracted metadata on the right.");
        }

        if (duplicates.Count > 0)
        {
            _notifications.ShowWarning(
                "Duplicate paper(s) detected",
                $"{duplicates.Count} file(s) already exist in this workspace (matched by content hash or metadata) and were skipped.");
        }

        if (failed.Count > 0)
        {
            _notifications.ShowWarning(
                "Some uploads could not be processed",
                string.Join("; ", failed.Select(f => $"{Path.GetFileName(f.SourceFilePath)}: {f.ErrorMessage}")));
        }

        AddReferenceUploadStatus = string.Empty;
        return results;
    }

    [RelayCommand]
    private async Task AttachPaperToSelectedReferenceAsync()
    {
        if (_workspaceContext.Current is null || SelectedReference is null)
        {
            _notifications.ShowWarning("Select a reference", "Select an existing reference first to attach a PDF, DOCX, or TXT paper.");
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = $"Attach Paper to \"{SelectedReference.Title}\"",
            Filter = "Academic Documents (*.pdf;*.docx;*.txt)|*.pdf;*.docx;*.txt",
            Multiselect = false
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            await _sourceService.AttachOrReplaceDocumentAsync(_workspaceContext.Current.Id, SelectedReference.Id, dialog.FileName, "Attached via References & Citations");
            _notifications.ShowSuccess("Paper attached", $"Attached {Path.GetFileName(dialog.FileName)} and extracted searchable text.");
            await LoadWorkspaceDataAsync();
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not attach paper", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ViewOriginalPaperAsync()
    {
        if (_workspaceContext.Current is null || SelectedReference is null) return;
        try
        {
            var fullPath = await _reconciliationService.ResolveOriginalPaperFullPathAsync(_workspaceContext.Current.Id, SelectedReference.Id);
            if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
            {
                _notifications.ShowWarning("No paper attached", "This reference is metadata-only. Click Attach Paper to link a PDF, DOCX, or TXT file.");
                return;
            }
            Process.Start(new ProcessStartInfo(fullPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not open original paper", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ImportCitationMetadataForSelectedAsync()
    {
        if (_workspaceContext.Current is null || SelectedReference is null)
        {
            _notifications.ShowWarning("Select a reference", "Select an existing reference in the list before importing BibTeX, RIS, or EndNote metadata to update it.");
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = $"Import Citation Metadata for \"{SelectedReference.Title}\"",
            Filter = "Citation Metadata (*.bib;*.ris;*.enw;*.xml;*.json)|*.bib;*.ris;*.enw;*.xml;*.json|All Files (*.*)|*.*",
            Multiselect = false
        };
        if (dialog.ShowDialog() != true) return;

        await ImportCitationMetadataFileForSelectedAsync(dialog.FileName);
    }

    /// <summary>Testable entry point for updating the selected reference from a BibTeX/RIS/EndNote file without creating a duplicate record.</summary>
    public async Task ImportCitationMetadataFileForSelectedAsync(string filePath)
    {
        if (_workspaceContext.Current is null || SelectedReference is null) return;
        try
        {
            var ext = Path.GetExtension(filePath).ToLowerInvariant();
            var origin = ext switch
            {
                ".ris" => MetadataFieldOrigin.ImportedRis,
                ".enw" or ".xml" => MetadataFieldOrigin.ImportedEndNote,
                _ => MetadataFieldOrigin.ImportedBibTex
            };
            var sourceLabel = Path.GetFileName(filePath);
            var parsed = await _reconciliationService.ParseCitationFileForSelectedReferenceAsync(filePath);
            if (!parsed.Succeeded || parsed.Candidates.Count == 0)
            {
                _notifications.ShowWarning("Could not parse citation file", parsed.ErrorMessage ?? "No valid citation entries were found in the selected file.");
                return;
            }

            if (parsed.Candidates.Count > 1)
            {
                // NEVER automatically select the first entry of a multi-entry BibTeX/RIS file!
                PendingMultiCitationEntries.Clear();
                foreach (var c in parsed.Candidates)
                {
                    var authors = c.Metadata.Authors.Count == 0 ? "Unknown author" : string.Join(", ", c.Metadata.Authors.Select(a => a.DisplayName));
                    var year = c.Metadata.PublicationYear?.ToString() ?? "n.d.";
                    PendingMultiCitationEntries.Add(new SelectableCitationImportEntry(c, c.Metadata.Title, authors, year, c.RawFormat));
                }
                _pendingMultiCitationSourceLabel = sourceLabel;
                _pendingMultiCitationOrigin = origin;
                SelectedMultiCitationEntry = null;
                PendingMultiCitationPrompt = $"\"{sourceLabel}\" contains {parsed.Candidates.Count} citation entries. Select the exact entry matching \"{SelectedReference.Title}\" ({SelectedReference.OriginalFileNameDisplay}):";
                HasPendingMultiCitationPicker = true;
                return;
            }

            await BuildReviewProposalForCandidateAsync(parsed.Candidates[0], sourceLabel, origin);
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Citation metadata import failed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ConfirmSelectedMultiCitationEntryAsync()
    {
        if (SelectedMultiCitationEntry is null)
        {
            _notifications.ShowWarning("Select an entry", "Choose the matching citation entry from the list first.");
            return;
        }
        var chosen = SelectedMultiCitationEntry.Candidate;
        var label = _pendingMultiCitationSourceLabel ?? "Citation Metadata";
        var origin = _pendingMultiCitationOrigin;
        HasPendingMultiCitationPicker = false;
        PendingMultiCitationEntries.Clear();
        await BuildReviewProposalForCandidateAsync(chosen, label, origin);
    }

    [RelayCommand]
    private void CancelMultiCitationPicker()
    {
        HasPendingMultiCitationPicker = false;
        PendingMultiCitationEntries.Clear();
        SelectedMultiCitationEntry = null;
    }

    private async Task BuildReviewProposalForCandidateAsync(ParsedReferenceCandidate candidate, string sourceLabel, MetadataFieldOrigin origin)
    {
        if (_workspaceContext.Current is null || SelectedReference is null) return;
        var proposal = await _reconciliationService.BuildCitationImportReviewProposalForCandidateAsync(
            _workspaceContext.Current.Id, SelectedReference.Id, candidate, sourceLabel, origin);

        _pendingProposalAuthors = candidate.Metadata.Authors
            .Select(a => new ReferenceAuthorInput(a.DisplayName, a.FamilyName, a.GivenName, a.IsOrganization, IsEditor: false))
            .ToList();
        PresentReviewProposal(proposal);
    }

    private void PresentReviewProposal(MetadataReviewProposalDto proposal)
    {
        ActiveReviewProposal = proposal;
        ReviewFieldDiffs.Clear();
        foreach (var d in proposal.FieldDiffs)
        {
            ReviewFieldDiffs.Add(new SelectableMetadataFieldDiffItem(d));
        }

        var warningTag = proposal.IdentityComparison.Relationship == PublicationIdentityRelationship.DifferentPublication
            ? " [WARNING: Different Publication!]"
            : proposal.IdentityComparison.HasConflictingDoi
                ? " [WARNING: Conflicting DOI!]"
                : string.Empty;

        ReviewProposalSummary =
            $"{proposal.ProposalSourceLabel} -> \"{SelectedReference?.Title}\" ({SelectedReference?.OriginalFileNameDisplay}) • " +
            $"Identity: {proposal.IdentityComparison.Relationship}{warningTag} • " +
            $"Citation Readiness: {proposal.CurrentAssessment.Status} -> {proposal.ProposedAssessment.Status}";
        HasActiveReviewProposal = true;
    }

    [RelayCommand]
    private async Task RescanMetadataForSelectedAsync()
    {
        if (_workspaceContext.Current is null || SelectedReference is null) return;
        try
        {
            var proposal = await _reconciliationService.BuildRescanReviewProposalAsync(_workspaceContext.Current.Id, SelectedReference.Id);
            _pendingProposalAuthors = null;
            PresentReviewProposal(proposal);
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Re-scan metadata unavailable", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ApplyRecommendedMetadataProposalAsync()
    {
        if (_workspaceContext.Current is null || ActiveReviewProposal is null) return;
        try
        {
            // Explicit confirmation if identity differs or DOI conflicts
            if (ActiveReviewProposal.IdentityComparison.Relationship == PublicationIdentityRelationship.DifferentPublication ||
                ActiveReviewProposal.IdentityComparison.HasConflictingDoi)
            {
                var confirmed = await _dialogService.ConfirmAsync(
                    "Confirm Conflicting Publication Metadata?",
                    $"{ActiveReviewProposal.IdentityComparison.Explanation}\n\nAre you sure you want to apply these selected fields to \"{SelectedReference?.Title}\"?",
                    confirmText: "Apply Anyway",
                    cancelText: "Cancel");
                if (!confirmed) return;
            }

            var selectedItems = ReviewFieldDiffs.Where(d => d.IsSelected).ToList();
            if (selectedItems.Count == 0)
            {
                _notifications.Show("No fields selected", "Check one or more proposed fields to apply, or click Keep Current.");
                return;
            }

            var selectedFields = selectedItems.ToDictionary(d => d.Diff.FieldName, d => d.Diff.ProposedValue, StringComparer.OrdinalIgnoreCase);
            var applyAuthors = selectedItems.Any(i => string.Equals(i.Diff.FieldName, "authors", StringComparison.OrdinalIgnoreCase))
                ? _pendingProposalAuthors
                : null;

            await _reconciliationService.ApplyMetadataReviewAsync(new ApplyMetadataReviewRequest(
                _workspaceContext.Current.Id,
                ActiveReviewProposal.ReferenceId,
                ActiveReviewProposal.ExpectedConcurrencyVersion,
                selectedFields,
                ProposedAuthors: applyAuthors,
                AppliedOrigin: selectedItems[0].Diff.ProposedOrigin,
                MarkAsResearcherConfirmed: true));

            await _citationService.RefreshInlineCitationsAsync(_workspaceContext.Current.Id);
            HasActiveReviewProposal = false;
            ActiveReviewProposal = null;
            ReviewFieldDiffs.Clear();
            _pendingProposalAuthors = null;
            await LoadWorkspaceDataAsync();
            _notifications.ShowSuccess("Metadata updated", $"Updated {selectedFields.Count} field(s) on the existing reference and refreshed citations.");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not apply proposal", ex.Message);
        }
    }

    [RelayCommand]
    private void DismissReviewProposal()
    {
        HasActiveReviewProposal = false;
        ActiveReviewProposal = null;
        ReviewFieldDiffs.Clear();
        _pendingProposalAuthors = null;
    }

    [RelayCommand]
    private async Task RemoveIncorrectDoiAsync()
    {
        if (_workspaceContext.Current is null || SelectedReference is null) return;
        try
        {
            var detail = await _sourceService.GetByIdAsync(_workspaceContext.Current.Id, SelectedReference.Id);
            if (detail is null) return;
            await _reconciliationService.RemoveOrReplaceDoiAsync(
                _workspaceContext.Current.Id, SelectedReference.Id, detail.ConcurrencyVersion, replacementDoi: null);
            await _citationService.RefreshInlineCitationsAsync(_workspaceContext.Current.Id);
            await LoadWorkspaceDataAsync();
            _notifications.ShowSuccess("DOI removed", "Removed incorrect DOI and recorded it in rejected DOIs so future scans will not restore it.");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not remove DOI", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ArchiveSelectedReferenceAsync()
    {
        if (_workspaceContext.Current is null || SelectedReference is null) return;
        var target = SelectedReference;
        var ok = await _dialogService.ConfirmAsync(
            "Archive reference?",
            $"Archive \"{target.Title}\"? It will be hidden from active search while preserving its record and any existing citations.",
            "Archive",
            "Cancel");
        if (!ok) return;

        try
        {
            await _sourceService.ArchiveSourceAsync(_workspaceContext.Current.Id, target.Id);
            _notifications.ShowSuccess("Reference archived", $"Archived \"{target.Title}\".");
            await LoadWorkspaceDataAsync();
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not archive reference", ex.Message);
        }
    }

    [RelayCommand]
    private void StartNewReference()
    {
        IsAddReferencePanelOpen = false;
        SelectedTabIndex = 0;
        SelectedReference = null;
        EditReferenceId = null;
        EditTitle = string.Empty;
        EditAuthorsText = string.Empty;
        EditSourceType = AcademicSourceType.JournalArticle;
        EditYear = string.Empty;
        EditJournal = string.Empty;
        EditPublisher = string.Empty;
        EditEdition = string.Empty;
        EditVolume = string.Empty;
        EditIssue = string.Empty;
        EditPageRange = string.Empty;
        EditDoi = string.Empty;
        EditIsbn = string.Empty;
        EditIssn = string.Empty;
        EditUrl = string.Empty;
        EditAccessDate = string.Empty;
        EditInstitution = string.Empty;
        EditKeywords = string.Empty;
        EditAbstract = string.Empty;
        EditVerificationStatus = EvidenceVerificationStatus.Unverified;
        IsEditingReference = true;
        EditorModeBanner = $"Creating NEW manual reference in \"{WorkspaceTitle}\" — enter details below and click Save.";
    }

    [RelayCommand]
    private async Task QuickLookupAndAddFromDoiAsync()
    {
        if (string.IsNullOrWhiteSpace(QuickDoiOrTitleSearch)) return;
        EnrichmentQuery = QuickDoiOrTitleSearch.Trim();
        IsAddReferencePanelOpen = false;
        SelectedTabIndex = 0;
        await SearchScholarlyEnrichmentAsync();
    }

    [RelayCommand]
    private async Task AddEnrichmentCandidateAsNewReferenceAsync(ScholarlyMetadataCandidateDto? candidate)
    {
        if (_workspaceContext.Current is null || candidate is null) return;
        var saved = await _referenceLibrary.SaveReferenceAsync(new SaveReferenceRequest(
            WorkspaceId: _workspaceContext.Current.Id,
            ReferenceId: null,
            Title: candidate.Title,
            SourceType: candidate.SourceType,
            Authors: candidate.Authors,
            PublicationYear: candidate.PublicationYear,
            JournalOrConference: candidate.JournalOrConference,
            Publisher: candidate.Publisher,
            Volume: candidate.Volume,
            Issue: candidate.Issue,
            PageRange: candidate.PageRange,
            Doi: candidate.Doi,
            Isbn: candidate.Isbn,
            Issn: candidate.Issn,
            Url: candidate.Url,
            Abstract: candidate.Abstract,
            VerificationStatus: EvidenceVerificationStatus.Verified,
            ProvenanceOverride: MetadataProvenance.EnrichedScholarly));
        _notifications.ShowSuccess("Reference added", $"Added \"{saved.Title}\" from {candidate.ProviderName}.");
        await LoadWorkspaceDataAsync();
        SelectedReference = References.FirstOrDefault(r => r.Id == saved.Id);
    }

    [RelayCommand]
    private async Task SaveEditedReferenceAsync()
    {
        if (_workspaceContext.Current is null) return;
        if (string.IsNullOrWhiteSpace(EditTitle))
        {
            _notifications.ShowWarning("Missing title", "Enter a reference title before saving.");
            return;
        }

        int? year = int.TryParse(EditYear?.Trim(), out var y) ? y : null;
        var authors = (EditAuthorsText ?? string.Empty)
            .Split([';', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(a => new ReferenceAuthorInput(a.Trim()))
            .ToList();

        try
        {
            var saved = await _referenceLibrary.SaveReferenceAsync(new SaveReferenceRequest(
                WorkspaceId: _workspaceContext.Current.Id,
                ReferenceId: EditReferenceId,
                Title: EditTitle,
                SourceType: EditSourceType,
                Authors: authors,
                PublicationYear: year,
                JournalOrConference: EditJournal,
                Publisher: EditPublisher,
                Edition: EditEdition,
                Volume: EditVolume,
                Issue: EditIssue,
                PageRange: EditPageRange,
                Doi: EditDoi,
                Isbn: EditIsbn,
                Issn: EditIssn,
                Url: EditUrl,
                AccessDate: EditAccessDate,
                Abstract: EditAbstract,
                Keywords: EditKeywords,
                Institution: EditInstitution,
                VerificationStatus: EditVerificationStatus));

            // Refresh live inline citations in Research Writer whenever reference metadata changes!
            await _citationService.RefreshInlineCitationsAsync(_workspaceContext.Current.Id);
            _notifications.ShowSuccess("Reference saved", $"Saved \"{saved.Title}\" and refreshed citations.");
            await LoadWorkspaceDataAsync();
            SelectedReference = References.FirstOrDefault(r => r.Id == saved.Id);
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not save reference", ex.Message);
        }
    }

    [RelayCommand]
    private async Task DeleteSelectedReferenceAsync()
    {
        if (_workspaceContext.Current is null || SelectedReference is null) return;
        var target = SelectedReference;
        var force = false;

        if (target.CitationUsageCount > 0)
        {
            var ok = await _dialogService.ConfirmAsync(
                "Delete cited reference?",
                $"\"{target.Title}\" is cited {target.CitationUsageCount} time(s) in your manuscript. Deleting it will mark those citation anchors as broken. Continue?",
                "Delete Anyway",
                "Cancel",
                isDestructive: true);
            if (!ok) return;
            force = true;
        }
        else
        {
            var ok = await _dialogService.ConfirmAsync(
                "Delete reference?",
                $"Remove \"{target.Title}\" from this workspace's Reference Library?",
                "Delete",
                "Cancel",
                isDestructive: true);
            if (!ok) return;
        }

        try
        {
            await _referenceLibrary.DeleteReferenceAsync(_workspaceContext.Current.Id, target.Id, forceDeleteCited: force);
            _notifications.ShowSuccess("Reference deleted", $"Removed \"{target.Title}\".");
            await LoadWorkspaceDataAsync();
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not delete reference", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ImportReferencesFileAsync()
    {
        if (_workspaceContext.Current is null) return;
        IsAddReferencePanelOpen = false;
        var dialog = new OpenFileDialog
        {
            Title = "Import References (BibTeX, RIS, EndNote Tagged, JSON)",
            Filter = "Reference Files (*.bib;*.ris;*.enw;*.txt;*.json)|*.bib;*.ris;*.enw;*.txt;*.json|All Files (*.*)|*.*",
            Multiselect = false
        };
        if (dialog.ShowDialog() != true) return;

        var preview = await _referenceLibrary.PreviewImportFileAsync(_workspaceContext.Current.Id, dialog.FileName);
        if (!preview.Succeeded)
        {
            _notifications.ShowWarning("Import preview failed", preview.ErrorMessage ?? "Could not read reference file.");
            return;
        }

        PendingImportPreview = preview;
        HasPendingImportPreview = true;
        ImportPreviewSummary = $"{preview.FileName} ({preview.DetectedFormat}): {preview.TotalDetected} detected · {preview.ValidCount} valid · {preview.PotentialDuplicateCount} potential duplicate(s) · {preview.AlreadyInWorkspaceCount} already in workspace · {preview.IncompleteMetadataCount} incomplete";
    }

    [RelayCommand]
    private async Task ConfirmImportEligibleAsync()
    {
        if (_workspaceContext.Current is null || PendingImportPreview is null) return;
        var eligible = PendingImportPreview.Candidates.Where(c => c.IsValid && !c.AlreadyInWorkspace).ToList();
        if (eligible.Count == 0)
        {
            _notifications.ShowWarning("Nothing new to import", "All valid references in this file are already in the active workspace.");
            HasPendingImportPreview = false;
            PendingImportPreview = null;
            return;
        }

        var imported = await _referenceLibrary.CommitImportAsync(_workspaceContext.Current.Id, eligible, PendingImportPreview.DetectedFormat);
        HasPendingImportPreview = false;
        PendingImportPreview = null;
        _notifications.ShowSuccess("References imported", $"Imported {imported.Count} reference(s) into {WorkspaceTitle}.");
        await LoadWorkspaceDataAsync();
    }

    [RelayCommand]
    private void CancelImportPreview()
    {
        HasPendingImportPreview = false;
        PendingImportPreview = null;
    }

    [RelayCommand]
    private async Task ExportBibTeXAsync()
    {
        if (_workspaceContext.Current is null) return;
        var dialog = new SaveFileDialog { Title = "Export Workspace References to BibTeX", Filter = "BibTeX (*.bib)|*.bib", FileName = "references.bib" };
        if (dialog.ShowDialog() != true) return;

        var content = await _referenceLibrary.ExportBibTeXAsync(_workspaceContext.Current.Id);
        await File.WriteAllTextAsync(dialog.FileName, content, Encoding.UTF8);
        _notifications.ShowSuccess("BibTeX exported", $"Saved workspace references to {Path.GetFileName(dialog.FileName)}.");
    }

    [RelayCommand]
    private async Task ExportRisAsync()
    {
        if (_workspaceContext.Current is null) return;
        var dialog = new SaveFileDialog { Title = "Export Workspace References to RIS", Filter = "RIS (*.ris)|*.ris", FileName = "references.ris" };
        if (dialog.ShowDialog() != true) return;

        var content = await _referenceLibrary.ExportRisAsync(_workspaceContext.Current.Id);
        await File.WriteAllTextAsync(dialog.FileName, content, Encoding.UTF8);
        _notifications.ShowSuccess("RIS exported", $"Saved workspace references to {Path.GetFileName(dialog.FileName)}.");
    }

    [RelayCommand]
    private void OpenDuplicatesTab()
    {
        IsAddReferencePanelOpen = false;
        SelectedTabIndex = 2;
        _ = LoadWorkspaceDataAsync();
    }

    [RelayCommand]
    private async Task MergeDuplicateGroupAsync(DuplicateReferenceGroupDto? group)
    {
        if (_workspaceContext.Current is null || group is null || group.References.Count < 2) return;
        var primary = group.References.OrderByDescending(r => r.Completeness.ScorePercent).ThenByDescending(r => r.HasAttachedDocument).First();
        var secondaries = group.References.Where(r => r.Id != primary.Id).Select(r => r.Id).ToList();

        var preview = await _referenceLibrary.PreviewMergeAsync(_workspaceContext.Current.Id, primary.Id, secondaries);
        var ok = await _dialogService.ConfirmAsync(
            "Merge duplicate references?",
            $"Merge {secondaries.Count} duplicate(s) into \"{primary.Title}\"? Preserves {preview.PreservedCitationsCount} citation(s), {preview.PreservedAttachmentsCount} attachment(s), {preview.PreservedChunksCount} RAG chunk(s), and {preview.PreservedNotesCount} note(s).",
            "Merge References",
            "Cancel");
        if (!ok) return;

        var result = await _referenceLibrary.MergeReferencesAsync(_workspaceContext.Current.Id, primary.Id, secondaries);
        if (result.Succeeded)
        {
            await _citationService.RefreshInlineCitationsAsync(_workspaceContext.Current.Id);
            _notifications.ShowSuccess("Duplicates merged", $"Merged {result.MergedCount} duplicate(s) and preserved {result.ReassignedCitationsCount} citation(s).");
            await LoadWorkspaceDataAsync();
        }
    }

    [RelayCommand]
    private async Task SearchScholarlyEnrichmentAsync()
    {
        if (string.IsNullOrWhiteSpace(EnrichmentQuery)) return;
        EnrichmentStatusText = "Querying Crossref & OpenAlex with only your search query…";
        EnrichmentCandidates.Clear();
        try
        {
            var results = await _enrichmentService.SearchAsync(EnrichmentQuery);
            foreach (var c in results) EnrichmentCandidates.Add(c);
            EnrichmentStatusText = results.Count > 0
                ? $"Found {results.Count} candidate(s). Review before applying or adding."
                : "No matching records returned by Crossref or OpenAlex.";
        }
        catch (Exception ex)
        {
            EnrichmentStatusText = $"Lookup unavailable: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ApplyEnrichmentCandidateAsync(ScholarlyMetadataCandidateDto? candidate)
    {
        if (_workspaceContext.Current is null || candidate is null) return;
        if (SelectedReference is null)
        {
            await AddEnrichmentCandidateAsNewReferenceAsync(candidate);
            return;
        }

        var ok = await _dialogService.ConfirmAsync(
            "Apply enriched metadata?",
            $"Fill missing bibliographic fields on \"{SelectedReference.Title}\" using {candidate.ProviderName} result \"{candidate.Title}\"?",
            "Apply Candidate",
            "Cancel");
        if (!ok) return;

        await _referenceLibrary.ApplyEnrichmentCandidateAsync(_workspaceContext.Current.Id, SelectedReference.Id, candidate, overwriteNonEmptyFields: false);
        await _citationService.RefreshInlineCitationsAsync(_workspaceContext.Current.Id);
        _notifications.ShowSuccess("Metadata enriched", "Updated reference record and marked verified.");
        await LoadWorkspaceDataAsync();
    }

    [RelayCommand]
    private async Task ChangeCitationStyleAsync(CitationStyleOption style)
    {
        if (_workspaceContext.Current is null) return;
        try
        {
            await _citationService.SetDocumentCitationStyleAsync(_workspaceContext.Current.Id, style);
            await LoadWorkspaceDataAsync();
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not update citation style", ex.Message);
        }
    }

    [RelayCommand] private void OpenWorkspaces() => _navigationService.NavigateTo(AppRoutes.Workspaces);
    [RelayCommand] private void OpenSourcesEvidence() => _navigationService.NavigateTo(AppRoutes.SourcesEvidence);
    [RelayCommand] private void OpenResearchWriter() => _navigationService.NavigateTo(AppRoutes.ResearchWriter);

    private void LoadReferenceIntoEditor(WorkspaceReferenceDto r)
    {
        EditReferenceId = r.Id;
        EditTitle = r.Title;
        EditAuthorsText = string.Join("; ", r.Authors.OrderBy(a => a.DisplayOrder).Select(a => a.DisplayName));
        EditSourceType = r.SourceType;
        EditYear = r.PublicationYear?.ToString() ?? string.Empty;
        EditJournal = r.JournalOrConference ?? string.Empty;
        EditPublisher = r.Publisher ?? string.Empty;
        EditEdition = r.Edition ?? string.Empty;
        EditVolume = r.Volume ?? string.Empty;
        EditIssue = r.Issue ?? string.Empty;
        EditPageRange = r.PageRange ?? string.Empty;
        EditDoi = r.Doi ?? string.Empty;
        EditIsbn = r.Isbn ?? string.Empty;
        EditIssn = r.Issn ?? string.Empty;
        EditUrl = r.Url ?? string.Empty;
        EditAccessDate = r.AccessDate ?? string.Empty;
        EditInstitution = r.Institution ?? string.Empty;
        EditKeywords = r.Keywords ?? string.Empty;
        EditAbstract = r.Abstract ?? string.Empty;
        EditVerificationStatus = r.VerificationStatus;
        IsEditingReference = true;
    }

    private async void OnWorkspaceChanged(object? sender, EventArgs e)
    {
        IsAddReferencePanelOpen = false;
        HasPendingImportPreview = false;
        PendingImportPreview = null;
        EnrichmentCandidates.Clear();
        await LoadWorkspaceDataAsync();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _workspaceContext.Changed -= OnWorkspaceChanged;
    }
}
