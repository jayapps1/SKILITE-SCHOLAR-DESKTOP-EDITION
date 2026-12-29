using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Retrieval;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Domain.Sources;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class SelectableReferenceCandidate : ObservableObject
{
    public required ParsedReferenceCandidate Source { get; init; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public string Title => Source.Metadata.Title;
    public string AuthorsSummary => Source.Metadata.Authors.Count == 0
        ? "Unknown author"
        : string.Join("; ", Source.Metadata.Authors.Select(a => a.DisplayName));
    public string YearDisplay => Source.Metadata.PublicationYear?.ToString() ?? "n.d.";
    public string StatusSummary => !Source.IsValid
        ? "Invalid entry"
        : Source.DuplicateMatch is not null
            ? $"Duplicate: {Source.DuplicateMatch.Reason}"
            : Source.MissingFields.Count > 0
                ? $"Missing: {string.Join(", ", Source.MissingFields)}"
                : "Ready to import";
}

public sealed partial class SourcesEvidenceViewModel : PageViewModel, IDisposable
{
    private readonly IAcademicSourceService _sourceService;
    private readonly IResearchNoteService _noteService;
    private readonly IProjectEvidenceService _evidenceService;
    private readonly IEmbeddingIndexService _embeddingIndexService;
    private readonly ISemanticRetrievalService _semanticRetrievalService;
    private readonly IWorkspaceContext _workspaceContext;
    private readonly INavigationService _navigationService;
    private readonly IDialogService _dialogService;
    private readonly INotificationService _notifications;
    private readonly ILogger<SourcesEvidenceViewModel> _logger;
    private readonly IScholarlyMetadataEnrichmentService? _enrichmentService;
    private readonly IUnifiedReferenceLibraryService? _referenceLibrary;

    private Guid? _loadedWorkspaceId;
    private CancellationTokenSource? _importCts;
    private bool _isLoading;

    public SourcesEvidenceViewModel(
        IAcademicSourceService sourceService,
        IResearchNoteService noteService,
        IProjectEvidenceService evidenceService,
        IEmbeddingIndexService embeddingIndexService,
        ISemanticRetrievalService semanticRetrievalService,
        IWorkspaceContext workspaceContext,
        INavigationService navigationService,
        IDialogService dialogService,
        INotificationService notifications,
        ILogger<SourcesEvidenceViewModel> logger,
        IScholarlyMetadataEnrichmentService? enrichmentService = null,
        IUnifiedReferenceLibraryService? referenceLibrary = null,
        ReferenceMetadataChanges? metadataChanges = null)
        : base(AppRoutes.SourcesEvidence)
    {
        _sourceService = sourceService;
        _noteService = noteService;
        _evidenceService = evidenceService;
        _embeddingIndexService = embeddingIndexService;
        _semanticRetrievalService = semanticRetrievalService;
        _workspaceContext = workspaceContext;
        _navigationService = navigationService;
        _dialogService = dialogService;
        _notifications = notifications;
        _logger = logger;
        _enrichmentService = enrichmentService;
        _referenceLibrary = referenceLibrary;
        _metadataChanges = metadataChanges;
        if (_metadataChanges is not null) _metadataChanges.Changed += OnReferenceMetadataChanged;
        InitializePhase7BUxDefaults();
    }

    // Lookup option lists
    public IReadOnlyList<AcademicSourceType> SourceTypeOptions { get; } = Enum.GetValues<AcademicSourceType>();
    public IReadOnlyList<MetadataProvenance> ProvenanceOptions { get; } = Enum.GetValues<MetadataProvenance>();
    public IReadOnlyList<ProjectEvidenceCategory> EvidenceCategoryOptions { get; } = Enum.GetValues<ProjectEvidenceCategory>();
    public IReadOnlyList<EvidenceVerificationStatus> VerificationStatusOptions { get; } = Enum.GetValues<EvidenceVerificationStatus>();
    public IReadOnlyList<ResearchNoteKind> NoteKindOptions { get; } = Enum.GetValues<ResearchNoteKind>();
    public IReadOnlyList<string> SortOptions { get; } = ["UpdatedDesc", "TitleAsc", "YearDesc", "YearAsc", "CreatedDesc"];

    // Collections
    public ObservableCollection<AcademicSourceSummaryDto> Sources { get; } = [];
    public ObservableCollection<SelectableReferenceCandidate> ReferenceCandidates { get; } = [];
    public ObservableCollection<DocumentLocationEntry> ReaderLocations { get; } = [];
    public ObservableCollection<ProjectEvidenceDto> EvidenceItems { get; } = [];
    public ObservableCollection<ResearchNoteDto> Notes { get; } = [];

    // Workspace & Tab state
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    public partial bool HasWorkspace { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditable))]
    public partial bool IsWorkspaceArchived { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSourcesTab), nameof(IsEvidenceTab), nameof(IsNotesTab), nameof(IsKnowledgeBaseTab))]
    public partial int ActiveTabIndex { get; set; } = 0;

    public bool IsSourcesTab => ActiveTabIndex == 0;
    public bool IsEvidenceTab => ActiveTabIndex == 1;
    public bool IsNotesTab => ActiveTabIndex == 2;
    public bool IsEditable => HasWorkspace && !IsWorkspaceArchived;

    // Library statistics summary bar
    [ObservableProperty] public partial string StatsSummaryText { get; set; } = "0 academic sources · 0 project evidence items · 0 notes";

    // Import progress
    [ObservableProperty] public partial bool IsImporting { get; set; }
    [ObservableProperty] public partial string ImportProgressText { get; set; } = string.Empty;
    [ObservableProperty] public partial double ImportProgressPercent { get; set; }

    // ==================== TAB 0: ACADEMIC SOURCES ====================
    [ObservableProperty] public partial string SourceSearchQuery { get; set; } = string.Empty;
    [ObservableProperty] public partial string SelectedSortBy { get; set; } = "UpdatedDesc";
    [ObservableProperty] public partial bool IncludeArchivedSources { get; set; }

    [ObservableProperty]
    public partial AcademicSourceSummaryDto? SelectedSourceSummary { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedSource), nameof(CanEditSelectedSource), nameof(CanOpenOriginalSource), nameof(CanReprocessSource), nameof(ShowReaderPanel), nameof(IsSourceReadOnlyMode))]
    public partial AcademicSourceDetailDto? SelectedSourceDetail { get; set; }

    // Reference import review modal/panel
    [ObservableProperty] public partial bool IsReferenceImportOpen { get; set; }
    [ObservableProperty] public partial string ReferenceImportHeader { get; set; } = string.Empty;

    // Editable metadata fields for selected source (or new manual reference)
    [ObservableProperty] public partial string EditTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string EditAuthorsSemicolon { get; set; } = string.Empty;
    [ObservableProperty] public partial string EditYearText { get; set; } = string.Empty;
    [ObservableProperty] public partial AcademicSourceType EditSourceType { get; set; } = AcademicSourceType.JournalArticle;
    [ObservableProperty] public partial string? EditJournalOrConference { get; set; }
    [ObservableProperty] public partial string? EditPublisher { get; set; }
    [ObservableProperty] public partial string? EditVolume { get; set; }
    [ObservableProperty] public partial string? EditIssue { get; set; }
    [ObservableProperty] public partial string? EditPageRange { get; set; }
    [ObservableProperty] public partial string? EditDoi { get; set; }
    [ObservableProperty] public partial string? EditIsbn { get; set; }
    [ObservableProperty] public partial string? EditUrl { get; set; }
    [ObservableProperty] public partial string? EditKeywords { get; set; }
    [ObservableProperty] public partial string? EditTagsCsv { get; set; }
    [ObservableProperty] public partial string? EditAbstract { get; set; }
    [ObservableProperty] public partial string? EditUserNotes { get; set; }
    [ObservableProperty] public partial MetadataProvenance EditProvenance { get; set; } = MetadataProvenance.Manual;

    // Extracted text reader
    [ObservableProperty] public partial string ReaderSearchTerm { get; set; } = string.Empty;
    [ObservableProperty] public partial string ReaderDisplayText { get; set; } = string.Empty;
    [ObservableProperty] public partial string ReaderMetaSummary { get; set; } = string.Empty;

    public bool HasSelectedSource => SelectedSourceDetail is not null;
    public bool CanEditSelectedSource => IsEditable && SelectedSourceDetail is not null && SelectedSourceDetail.LifecycleStatus == SourceLifecycleStatus.Active;
    public bool CanOpenOriginalSource => SelectedSourceDetail is not null && !string.IsNullOrWhiteSpace(SelectedSourceDetail.ManagedFileFullPath);
    public bool CanReprocessSource => CanEditSelectedSource && CanOpenOriginalSource;
    public bool ShowReaderPanel => SelectedSourceDetail?.CurrentExtractedDocument is not null;

    // ==================== TAB 1: PROJECT EVIDENCE ====================
    [ObservableProperty] public partial string EvidenceSearchQuery { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IncludeArchivedEvidence { get; set; }
    [ObservableProperty] public partial ProjectEvidenceCategory NewEvidenceCategory { get; set; } = ProjectEvidenceCategory.SourceCode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedEvidence), nameof(CanEditSelectedEvidence), nameof(HasEvidenceImagePreview), nameof(HasEvidenceTextPreview), nameof(IsEvidenceReadOnlyMode))]
    public partial ProjectEvidenceDto? SelectedEvidence { get; set; }

    [ObservableProperty] public partial string EditEvidenceTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial ProjectEvidenceCategory EditEvidenceCategory { get; set; } = ProjectEvidenceCategory.SourceCode;
    [ObservableProperty] public partial string? EditEvidenceDescription { get; set; }
    [ObservableProperty] public partial string? EditEvidenceTagsCsv { get; set; }
    [ObservableProperty] public partial EvidenceVerificationStatus EditEvidenceVerification { get; set; } = EvidenceVerificationStatus.Unverified;
    [ObservableProperty] public partial string? EditEvidenceVerificationNotes { get; set; }
    [ObservableProperty] public partial bool EditEvidenceIncludeInAi { get; set; } = true;
    [ObservableProperty] public partial BitmapImage? EvidenceImagePreview { get; set; }
    [ObservableProperty] public partial string EvidenceTextPreview { get; set; } = string.Empty;

    public bool HasSelectedEvidence => SelectedEvidence is not null;
    public bool CanEditSelectedEvidence => IsEditable && SelectedEvidence is not null && SelectedEvidence.LifecycleStatus == SourceLifecycleStatus.Active;
    public bool HasEvidenceImagePreview => EvidenceImagePreview is not null;
    public bool HasEvidenceTextPreview => !string.IsNullOrWhiteSpace(EvidenceTextPreview);

    // ==================== TAB 2: RESEARCH NOTES ====================
    [ObservableProperty] public partial string NoteSearchQuery { get; set; } = string.Empty;
    [ObservableProperty] public partial ResearchNoteDto? SelectedNote { get; set; }
    [ObservableProperty] public partial string NoteTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial ResearchNoteKind NoteKind { get; set; } = ResearchNoteKind.Commentary;
    [ObservableProperty] public partial string? NoteQuotedPassage { get; set; }
    [ObservableProperty] public partial string? NotePageOrLocation { get; set; }
    [ObservableProperty] public partial string NoteContent { get; set; } = string.Empty;

    partial void OnSelectedSourceSummaryChanged(AcademicSourceSummaryDto? value)
    {
        if (_isRefreshingMetadata) return;
        if (_isLoading) return;
        IsEditingSourceMetadata = false;
        if (value is null)
        {
            SelectedSourceDetail = null;
            return;
        }
        _ = LoadSourceDetailAsync(value.Id);
    }

    partial void OnSelectedEvidenceChanged(ProjectEvidenceDto? value)
    {
        if (_isLoading) return;
        IsEditingEvidenceDetails = false;
        _ = ApplySelectedEvidenceAsync(value);
    }

    partial void OnSelectedNoteChanged(ResearchNoteDto? value)
    {
        if (value is null) return;
        NoteTitle = value.Title;
        NoteKind = value.NoteKind;
        NoteQuotedPassage = value.QuotedPassage;
        NotePageOrLocation = value.PageOrLocation;
        NoteContent = value.Content;
    }

    protected override async Task OnNavigatedToAsync()
    {
        _workspaceContext.Changed += OnWorkspaceContextChanged;
        await LoadForActiveWorkspaceAsync();
    }

    public override void OnNavigatedFrom()
    {
        _workspaceContext.Changed -= OnWorkspaceContextChanged;
        _importCts?.Cancel();
        _indexingCts?.Cancel();
    }

    [RelayCommand]
    private void SelectTab(string? tabIndex)
    {
        if (int.TryParse(tabIndex, out var idx) && idx is >= 0 and <= 3)
        {
            ActiveTabIndex = idx;
            if (idx == 3)
            {
                _ = RefreshKnowledgeBaseAsync();
            }
        }
    }

    [RelayCommand]
    private void OpenWorkspaces() => _navigationService.NavigateTo(AppRoutes.Workspaces);

    // ==================== ACADEMIC SOURCE COMMANDS ====================

    [RelayCommand]
    private async Task SearchSourcesAsync()
    {
        if (!_loadedWorkspaceId.HasValue) return;
        var filter = new SourceSearchFilter(
            Query: SourceSearchQuery,
            SourceType: SelectedSourceTypeFilter?.Value,
            IncludeArchived: IncludeArchivedSources,
            SortBy: SelectedSortBy);

        var list = await _sourceService.SearchAsync(_loadedWorkspaceId.Value, filter);
        _isLoading = true;
        try
        {
            var prevId = SelectedSourceSummary?.Id;
            Sources.Clear();
            foreach (var s in list) Sources.Add(s);
            SelectedSourceSummary = prevId.HasValue ? Sources.FirstOrDefault(x => x.Id == prevId.Value) : Sources.FirstOrDefault();
        }
        finally
        {
            _isLoading = false;
        }

        if (SelectedSourceSummary is not null)
        {
            await LoadSourceDetailAsync(SelectedSourceSummary.Id);
        }
        else
        {
            SelectedSourceDetail = null;
        }
    }

    [RelayCommand]
    private async Task ImportAcademicDocumentsAsync()
    {
        if (!IsEditable || !_loadedWorkspaceId.HasValue) return;

        var dialog = new OpenFileDialog
        {
            Title = "Import Academic Sources (PDF, DOCX, TXT, Markdown)",
            Filter = "Supported Academic Documents (*.pdf;*.docx;*.txt;*.md)|*.pdf;*.docx;*.txt;*.md|PDF Documents (*.pdf)|*.pdf|Word Documents (*.docx)|*.docx|Text & Markdown (*.txt;*.md)|*.txt;*.md",
            Multiselect = true,
            CheckFileExists = true
        };

        if (dialog.ShowDialog() != true || dialog.FileNames.Length == 0) return;

        _importCts?.Cancel();
        _importCts = new CancellationTokenSource();
        IsImporting = true;
        ImportProgressPercent = 0;
        ImportProgressText = $"Preparing to import {dialog.FileNames.Length} file(s)…";

        try
        {
            var progress = new Progress<SourceImportProgress>(p =>
            {
                ImportProgressText = $"{p.CompletedCount}/{p.TotalCount} · {p.CurrentFileName} ({p.StageMessage})";
                ImportProgressPercent = p.TotalCount > 0 ? (p.CompletedCount * 100.0 / p.TotalCount) : 0;
            });

            var results = await _sourceService.ImportFilesAsync(
                _loadedWorkspaceId.Value,
                dialog.FileNames,
                allowDuplicateImport: false,
                progress: progress,
                cancellationToken: _importCts.Token);

            var imported = results.Count(r => r.Succeeded);
            var dups = results.Count(r => r.SkippedAsDuplicate);
            var failed = results.Count(r => !r.Succeeded && !r.SkippedAsDuplicate);

            await RefreshStatsAsync();
            await SearchSourcesAsync();

            var summary = $"Imported: {imported}";
            if (dups > 0) summary += $" · Skipped duplicates: {dups}";
            if (failed > 0) summary += $" · Failed: {failed}";
            _notifications.ShowSuccess("Academic source import finished", summary);
        }
        catch (OperationCanceledException)
        {
            _notifications.Show("Import cancelled", "Document import was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Academic document import failed.");
            ErrorMessage = ex.Message;
        }
        finally
        {
            IsImporting = false;
            ImportProgressText = string.Empty;
        }
    }

    [RelayCommand]
    private void CancelImport() => _importCts?.Cancel();

    [RelayCommand]
    private async Task ImportReferencesAsync()
    {
        if (!IsEditable || !_loadedWorkspaceId.HasValue) return;

        var dialog = new OpenFileDialog
        {
            Title = "Import BibTeX, RIS, or EndNote References",
            Filter = "Reference Files (*.bib;*.bibtex;*.ris;*.xml;*.enw)|*.bib;*.bibtex;*.ris;*.xml;*.enw|All Files (*.*)|*.*",
            CheckFileExists = true
        };

        if (dialog.ShowDialog() != true) return;

        await RunBusyAsync(async () =>
        {
            var preview = await _sourceService.PreviewReferenceFileAsync(_loadedWorkspaceId.Value, dialog.FileName);
            if (!preview.Succeeded)
            {
                ErrorMessage = preview.ErrorMessage ?? "Could not parse reference file.";
                return;
            }

            ReferenceCandidates.Clear();
            foreach (var c in preview.Candidates)
            {
                ReferenceCandidates.Add(new SelectableReferenceCandidate { Source = c, IsSelected = c.IsSelected });
            }

            ReferenceImportHeader = $"{preview.FormatName} Import · {preview.FileName} ({preview.Candidates.Count} entries detected; metadata-only until you attach a PDF/DOCX)";
            IsReferenceImportOpen = true;
            ErrorMessage = null;
        }, "Parsing reference file…", "Could not parse references.", _logger);
    }

    [RelayCommand]
    private async Task CommitReferenceImportAsync()
    {
        if (!IsEditable || !_loadedWorkspaceId.HasValue) return;
        var selected = ReferenceCandidates.Where(c => c.IsSelected).Select(c => c.Source with { IsSelected = true }).ToList();
        if (selected.Count == 0)
        {
            ErrorMessage = "Select at least one valid reference to import.";
            return;
        }

        await RunBusyAsync(async () =>
        {
            var created = await _sourceService.CommitReferenceImportAsync(_loadedWorkspaceId.Value, selected);
            IsReferenceImportOpen = false;
            ReferenceCandidates.Clear();
            await RefreshStatsAsync();
            await SearchSourcesAsync();
            _notifications.ShowSuccess("References imported", $"Added {created.Count} metadata-only reference(s) to your library.");
        }, "Importing references…", "Could not import references.", _logger);
    }

    [RelayCommand]
    private void CancelReferenceImport()
    {
        IsReferenceImportOpen = false;
        ReferenceCandidates.Clear();
    }

    [RelayCommand]
    private async Task AddManualReferenceAsync()
    {
        if (!IsEditable || !_loadedWorkspaceId.HasValue) return;

        await RunBusyAsync(async () =>
        {
            var req = new SaveAcademicSourceMetadataRequest(
                Title: "New Academic Reference",
                PublicationYear: null,
                PublicationDate: null,
                SourceType: AcademicSourceType.JournalArticle,
                JournalOrConference: null, Publisher: null, Edition: null, Volume: null, Issue: null,
                PageRange: null, Doi: null, Isbn: null, Issn: null, Url: null, Abstract: null,
                Keywords: null, Language: "English", Institution: null, AccessDate: null, UserNotes: null,
                MetadataProvenance: MetadataProvenance.Manual,
                Authors: [],
                Tags: []);

            var created = await _sourceService.CreateManualReferenceAsync(_loadedWorkspaceId.Value, req);
            await RefreshStatsAsync();
            await SearchSourcesAsync();
            SelectedSourceSummary = Sources.FirstOrDefault(s => s.Id == created.Id);
            IsDetailsPanelExpanded = true;
            IsEditingSourceMetadata = true;
            _notifications.ShowSuccess("Reference created", "Created a metadata-only reference. Fill in its details and save, or attach a PDF/DOCX.");
        }, "Creating reference…", "Could not create reference.", _logger);
    }

    [RelayCommand]
    private async Task SaveSourceMetadataAsync()
    {
        if (!CanEditSelectedSource || SelectedSourceDetail is null || !_loadedWorkspaceId.HasValue) return;

        int? year = null;
        if (!string.IsNullOrWhiteSpace(EditYearText))
        {
            if (!int.TryParse(EditYearText.Trim(), out var parsedYear))
            {
                ErrorMessage = "Publication year must be a valid 4-digit year.";
                return;
            }
            year = parsedYear;
        }

        var authors = EditAuthorsSemicolon
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select((name, idx) => new AcademicAuthorDto(Guid.NewGuid(), name, null, null, false, idx))
            .ToList();

        var tags = (EditTagsCsv ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        var req = new SaveAcademicSourceMetadataRequest(
            Title: EditTitle,
            PublicationYear: year,
            PublicationDate: SelectedSourceDetail.PublicationDate,
            SourceType: EditSourceType,
            JournalOrConference: EditJournalOrConference,
            Publisher: EditPublisher,
            Edition: SelectedSourceDetail.Edition,
            Volume: EditVolume,
            Issue: EditIssue,
            PageRange: EditPageRange,
            Doi: EditDoi,
            Isbn: EditIsbn,
            Issn: SelectedSourceDetail.Issn,
            Url: EditUrl,
            Abstract: EditAbstract,
            Keywords: EditKeywords,
            Language: SelectedSourceDetail.Language,
            Institution: SelectedSourceDetail.Institution,
            AccessDate: SelectedSourceDetail.AccessDate,
            UserNotes: EditUserNotes,
            MetadataProvenance: EditProvenance,
            Authors: authors,
            Tags: tags,
            ExpectedConcurrencyVersion: SelectedSourceDetail.ConcurrencyVersion);

        await RunBusyAsync(async () =>
        {
            var updated = await _sourceService.UpdateMetadataAsync(_loadedWorkspaceId.Value, SelectedSourceDetail.Id, req);
            IsEditingSourceMetadata = false;
            ApplySourceDetail(updated);
            await SearchSourcesAsync();
            _notifications.ShowSuccess("Metadata saved", $"Updated \"{updated.Title}\".");
        }, "Saving source metadata…", "Could not save source metadata.", _logger);
    }

    [RelayCommand]
    private async Task AttachOrReplaceSourceFileAsync()
    {
        if (!CanEditSelectedSource || SelectedSourceDetail is null || !_loadedWorkspaceId.HasValue) return;

        var dialog = new OpenFileDialog
        {
            Title = "Attach or Replace Full-Text Document",
            Filter = "Supported Academic Documents (*.pdf;*.docx;*.txt;*.md)|*.pdf;*.docx;*.txt;*.md",
            CheckFileExists = true
        };
        if (dialog.ShowDialog() != true) return;

        await RunBusyAsync(async () =>
        {
            var updated = await _sourceService.AttachOrReplaceDocumentAsync(_loadedWorkspaceId.Value, SelectedSourceDetail.Id, dialog.FileName);
            ApplySourceDetail(updated);
            await RefreshStatsAsync();
            await SearchSourcesAsync();
            _notifications.ShowSuccess("Document attached", $"Processed revision {updated.Revisions.FirstOrDefault()?.RevisionNumber ?? 1} ({updated.CurrentChunkCount} chunks).");
        }, "Processing attached document…", "Could not attach or process document.", _logger);
    }

    [RelayCommand]
    private async Task ReprocessSourceAsync()
    {
        if (!CanReprocessSource || SelectedSourceDetail is null || !_loadedWorkspaceId.HasValue) return;

        await RunBusyAsync(async () =>
        {
            var updated = await _sourceService.ReprocessSourceAsync(_loadedWorkspaceId.Value, SelectedSourceDetail.Id);
            ApplySourceDetail(updated);
            await RefreshStatsAsync();
            await SearchSourcesAsync();
            _notifications.ShowSuccess("Reprocessing complete", $"Status: {updated.ProcessingStatus} · {updated.CurrentChunkCount} chunks.");
        }, "Reprocessing document…", "Could not reprocess document.", _logger);
    }

    [RelayCommand]
    private void OpenOriginalSourceFile()
    {
        var path = SelectedSourceDetail?.ManagedFileFullPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            _notifications.ShowWarning("File unavailable", "No managed document file is attached to this source.");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _notifications.ShowError("Cannot open file", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ArchiveOrRestoreSourceAsync()
    {
        if (!IsEditable || SelectedSourceDetail is null || !_loadedWorkspaceId.HasValue) return;

        await RunBusyAsync(async () =>
        {
            var updated = SelectedSourceDetail.LifecycleStatus == SourceLifecycleStatus.Active
                ? await _sourceService.ArchiveSourceAsync(_loadedWorkspaceId.Value, SelectedSourceDetail.Id)
                : await _sourceService.RestoreSourceAsync(_loadedWorkspaceId.Value, SelectedSourceDetail.Id);
            ApplySourceDetail(updated);
            await RefreshStatsAsync();
            await SearchSourcesAsync();
        }, "Updating source status…", "Could not update source status.", _logger);
    }

    [RelayCommand]
    private async Task DeleteSourcePermanentlyAsync()
    {
        if (!IsEditable || SelectedSourceDetail is null || !_loadedWorkspaceId.HasValue) return;

        var confirmed = await _dialogService.ConfirmAsync(
            "Delete academic source permanently?",
            $"Permanently delete \"{SelectedSourceDetail.Title}\", its extracted text, chunks, and managed file copy? Original external files outside the workspace are never deleted.",
            "Delete Permanently",
            "Cancel",
            isDestructive: true);
        if (!confirmed) return;

        await RunBusyAsync(async () =>
        {
            var partialWarning = await _sourceService.DeleteSourcePermanentlyAsync(_loadedWorkspaceId.Value, SelectedSourceDetail.Id);
            SelectedSourceDetail = null;
            await RefreshStatsAsync();
            await SearchSourcesAsync();
            if (!string.IsNullOrWhiteSpace(partialWarning))
            {
                _notifications.ShowWarning("Partial cleanup notice", partialWarning);
            }
            else
            {
                _notifications.Show("Source deleted", "The academic source and its managed files were removed.");
            }
        }, "Deleting source…", "Could not delete source.", _logger);
    }

    [RelayCommand]
    private void CopyExtractedText()
    {
        if (string.IsNullOrWhiteSpace(ReaderDisplayText)) return;
        Clipboard.SetText(ReaderDisplayText);
        _notifications.ShowSuccess("Copied", "Extracted text copied to clipboard.");
    }

    [RelayCommand]
    private void CreateNoteFromSelectedSource()
    {
        if (SelectedSourceDetail is null) return;
        NoteTitle = $"Note on {SelectedSourceDetail.Title}";
        NoteKind = ResearchNoteKind.DirectQuotation;
        NotePageOrLocation = ReaderLocations.FirstOrDefault()?.Label ?? "Document";
        NoteQuotedPassage = SelectedSourceDetail.CurrentExtractedDocument?.FullText is { Length: > 0 } txt
            ? (txt.Length > 400 ? txt[..400] + "…" : txt)
            : string.Empty;
        NoteContent = string.Empty;
        SelectedNote = null;
        ActiveTabIndex = 2;
    }

    // ==================== PROJECT EVIDENCE COMMANDS ====================

    [RelayCommand]
    private async Task SearchEvidenceAsync()
    {
        if (!_loadedWorkspaceId.HasValue) return;
        var list = await _evidenceService.SearchAsync(
            _loadedWorkspaceId.Value,
            EvidenceSearchQuery,
            category: SelectedEvidenceCategoryFilter?.Value,
            includeArchived: IncludeArchivedEvidence);
        _isLoading = true;
        try
        {
            var prevId = SelectedEvidence?.Id;
            EvidenceItems.Clear();
            foreach (var item in list) EvidenceItems.Add(item);
            SelectedEvidence = prevId.HasValue ? EvidenceItems.FirstOrDefault(e => e.Id == prevId.Value) : EvidenceItems.FirstOrDefault();
        }
        finally
        {
            _isLoading = false;
        }
        await ApplySelectedEvidenceAsync(SelectedEvidence);
    }

    [RelayCommand]
    private async Task ImportEvidenceFileAsync()
    {
        if (!IsEditable || !_loadedWorkspaceId.HasValue) return;

        var dialog = new OpenFileDialog
        {
            Title = "Upload Project Evidence",
            Filter = "Supported Evidence (*.cs;*.java;*.py;*.js;*.ts;*.sql;*.json;*.xml;*.md;*.txt;*.pdf;*.docx;*.csv;*.png;*.jpg;*.jpeg)|*.cs;*.java;*.py;*.js;*.ts;*.sql;*.json;*.xml;*.md;*.txt;*.pdf;*.docx;*.csv;*.png;*.jpg;*.jpeg",
            CheckFileExists = true
        };
        if (dialog.ShowDialog() != true) return;

        await RunBusyAsync(async () =>
        {
            var inferredCategory = SourcesEvidenceUxHelpers.InferEvidenceCategory(dialog.FileName);
            var effectiveCategory = NewEvidenceCategory == ProjectEvidenceCategory.SourceCode
                && inferredCategory != ProjectEvidenceCategory.SourceCode
                ? inferredCategory
                : NewEvidenceCategory;

            var created = await _evidenceService.ImportAsync(_loadedWorkspaceId.Value, new ImportProjectEvidenceRequest(
                SourceFilePath: dialog.FileName,
                Title: null,
                Category: effectiveCategory,
                Description: null,
                Tags: [],
                CaptureOrCreationDate: null,
                LinkedObjectiveId: null,
                LinkedTemplateSectionId: null,
                IncludeInAiContext: true));

            await RefreshStatsAsync();
            await SearchEvidenceAsync();
            SelectedEvidence = EvidenceItems.FirstOrDefault(e => e.Id == created.Id);

            if (created.ContainsLikelySecrets)
            {
                _notifications.ShowWarning("Potential secret detected", created.SecretWarningSummary ?? "Excluded from future AI context by default.");
            }
            else if (SourcesEvidenceUxHelpers.IsPromotableToAcademicSource(created.FileExtension))
            {
                _notifications.ShowSuccess(
                    "Evidence uploaded",
                    $"Saved \"{created.Title}\" under {SourcesEvidenceUxHelpers.FormatEvidenceCategory(created.Category)}. If this is an academic paper, use \"Import as Academic Source\" in the details panel.");
            }
            else
            {
                _notifications.ShowSuccess("Evidence uploaded", $"Saved \"{created.Title}\" under {SourcesEvidenceUxHelpers.FormatEvidenceCategory(created.Category)}.");
            }
        }, "Importing project evidence…", "Could not import project evidence.", _logger);
    }

    [RelayCommand]
    private async Task SaveEvidenceDetailsAsync()
    {
        if (!CanEditSelectedEvidence || SelectedEvidence is null || !_loadedWorkspaceId.HasValue) return;

        var tags = (EditEvidenceTagsCsv ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        await RunBusyAsync(async () =>
        {
            var updated = await _evidenceService.UpdateAsync(_loadedWorkspaceId.Value, SelectedEvidence.Id, new UpdateProjectEvidenceRequest(
                Title: EditEvidenceTitle,
                Category: EditEvidenceCategory,
                Description: EditEvidenceDescription,
                Tags: tags,
                CaptureOrCreationDate: SelectedEvidence.CaptureOrCreationDate,
                LinkedObjectiveId: SelectedEvidence.LinkedObjectiveId,
                LinkedTemplateSectionId: SelectedEvidence.LinkedTemplateSectionId,
                VerificationStatus: EditEvidenceVerification,
                VerificationNotes: EditEvidenceVerificationNotes,
                IncludeInAiContext: EditEvidenceIncludeInAi,
                ExpectedConcurrencyVersion: SelectedEvidence.ConcurrencyVersion));

            IsEditingEvidenceDetails = false;
            await SearchEvidenceAsync();
            SelectedEvidence = EvidenceItems.FirstOrDefault(e => e.Id == updated.Id);
            _notifications.ShowSuccess("Evidence updated", $"Saved changes to \"{updated.Title}\".");
        }, "Saving evidence…", "Could not update project evidence.", _logger);
    }

    [RelayCommand]
    private void OpenOriginalEvidenceFile()
    {
        var path = SelectedEvidence?.ManagedFileFullPath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { _notifications.ShowError("Cannot open file", ex.Message); }
    }

    [RelayCommand]
    private async Task DeleteEvidencePermanentlyAsync()
    {
        if (!IsEditable || SelectedEvidence is null || !_loadedWorkspaceId.HasValue) return;

        var confirmed = await _dialogService.ConfirmAsync(
            "Delete project evidence?",
            $"Permanently delete \"{SelectedEvidence.Title}\" and its managed file copy?",
            "Delete Permanently",
            "Cancel",
            isDestructive: true);
        if (!confirmed) return;

        await RunBusyAsync(async () =>
        {
            var warn = await _evidenceService.DeletePermanentlyAsync(_loadedWorkspaceId.Value, SelectedEvidence.Id);
            SelectedEvidence = null;
            await RefreshStatsAsync();
            await SearchEvidenceAsync();
            if (!string.IsNullOrWhiteSpace(warn)) _notifications.ShowWarning("Partial cleanup notice", warn);
            else _notifications.Show("Evidence deleted", "Project evidence item removed.");
        }, "Deleting evidence…", "Could not delete evidence.", _logger);
    }

    // ==================== RESEARCH NOTES COMMANDS ====================

    [RelayCommand]
    private async Task SearchNotesAsync()
    {
        if (!_loadedWorkspaceId.HasValue) return;
        var list = await _noteService.ListAsync(_loadedWorkspaceId.Value, null, NoteSearchQuery);
        Notes.Clear();
        foreach (var n in list) Notes.Add(n);
    }

    [RelayCommand]
    private void NewNote()
    {
        SelectedNote = null;
        NoteTitle = string.Empty;
        NoteKind = ResearchNoteKind.Commentary;
        NoteQuotedPassage = string.Empty;
        NotePageOrLocation = string.Empty;
        NoteContent = string.Empty;
    }

    [RelayCommand]
    private async Task SaveNoteAsync()
    {
        if (!IsEditable || !_loadedWorkspaceId.HasValue) return;

        var req = new SaveResearchNoteRequest(
            AcademicSourceId: SelectedNote?.AcademicSourceId ?? SelectedSourceDetail?.Id,
            Title: NoteTitle,
            Content: NoteContent,
            NoteKind: NoteKind,
            QuotedPassage: NoteQuotedPassage,
            PageOrLocation: NotePageOrLocation,
            AttributionText: SelectedSourceDetail is not null ? $"{SelectedSourceDetail.Title} ({SelectedSourceDetail.PublicationYear?.ToString() ?? "n.d."})" : SelectedNote?.AttributionText,
            LinkedObjectiveId: null,
            LinkedTemplateSectionId: null);

        await RunBusyAsync(async () =>
        {
            if (SelectedNote is null)
            {
                var created = await _noteService.CreateAsync(_loadedWorkspaceId.Value, req);
                await RefreshStatsAsync();
                await SearchNotesAsync();
                SelectedNote = Notes.FirstOrDefault(n => n.Id == created.Id);
                _notifications.ShowSuccess("Note saved", $"Created note \"{created.Title}\".");
            }
            else
            {
                var updated = await _noteService.UpdateAsync(_loadedWorkspaceId.Value, SelectedNote.Id, req);
                await SearchNotesAsync();
                SelectedNote = Notes.FirstOrDefault(n => n.Id == updated.Id);
                _notifications.ShowSuccess("Note updated", $"Updated \"{updated.Title}\".");
            }
        }, "Saving note…", "Could not save note.", _logger);
    }

    [RelayCommand]
    private async Task DeleteNoteAsync()
    {
        if (!IsEditable || SelectedNote is null || !_loadedWorkspaceId.HasValue) return;

        await RunBusyAsync(async () =>
        {
            await _noteService.DeleteAsync(_loadedWorkspaceId.Value, SelectedNote.Id);
            NewNote();
            await RefreshStatsAsync();
            await SearchNotesAsync();
            _notifications.Show("Note deleted", "Research note removed.");
        }, "Deleting note…", "Could not delete note.", _logger);
    }

    // ==================== PRIVATE LOADERS ====================

    private async Task LoadForActiveWorkspaceAsync()
    {
        var active = _workspaceContext.Current;
        if (active is null)
        {
            _loadedWorkspaceId = null;
            HasWorkspace = false;
            IsWorkspaceArchived = false;
            Sources.Clear();
            EvidenceItems.Clear();
            Notes.Clear();
            SelectedSourceDetail = null;
            SelectedEvidence = null;
            return;
        }

        _loadedWorkspaceId = active.Id;
        HasWorkspace = true;
        IsWorkspaceArchived = false;
        IsReferenceImportOpen = false;

        await RunBusyAsync(async () =>
        {
            await RefreshStatsAsync();
            await SearchSourcesAsync();
            await SearchEvidenceAsync();
            await SearchNotesAsync();
            await RefreshKnowledgeBaseAsync();
        }, "Loading Sources & Evidence…", "Could not load Sources and Evidence.", _logger);
    }

    private async Task RefreshStatsAsync()
    {
        if (!_loadedWorkspaceId.HasValue) return;
        var stats = await _sourceService.GetWorkspaceStatsAsync(_loadedWorkspaceId.Value);
        AcademicSourceCount = stats.TotalSources;
        ProjectEvidenceCount = stats.TotalEvidence;
        ResearchNoteCount = stats.TotalNotes;
        KbTotalSources = stats.TotalSources;
        KbFullTextSources = stats.FullTextSources;
        KbFailedSources = stats.FailedSources;
        KbTotalChunks = stats.TotalChunks;
        StatsSummaryText =
            $"{stats.TotalSources} academic sources ({stats.FullTextSources} full-text, {stats.MetadataOnlySources} metadata-only, {stats.TotalChunks:N0} chunks) · " +
            $"{stats.TotalEvidence} project evidence items · {stats.TotalNotes} research notes";
    }

    private async Task LoadSourceDetailAsync(Guid sourceId)
    {
        if (!_loadedWorkspaceId.HasValue) return;
        var workspaceId = _loadedWorkspaceId.Value;
        var detail = await _sourceService.GetByIdAsync(workspaceId, sourceId);
        if (detail is not null && _loadedWorkspaceId == workspaceId && _workspaceContext.Current?.Id == workspaceId
            && SelectedSourceSummary?.Id == sourceId && !IsEditingSourceMetadata)
        {
            ApplySourceDetail(detail);
        }
    }

    private void ApplySourceDetail(AcademicSourceDetailDto detail)
    {
        SelectedSourceDetail = detail;
        IsWorkspaceArchived = detail.IsWorkspaceArchived;

        EditTitle = detail.Title;
        EditAuthorsSemicolon = string.Join("; ", detail.Authors.Select(a => a.DisplayName));
        EditYearText = detail.PublicationYear?.ToString() ?? string.Empty;
        EditSourceType = detail.SourceType;
        EditJournalOrConference = detail.JournalOrConference;
        EditPublisher = detail.Publisher;
        EditVolume = detail.Volume;
        EditIssue = detail.Issue;
        EditPageRange = detail.PageRange;
        EditDoi = detail.Doi;
        EditIsbn = detail.Isbn;
        EditUrl = detail.Url;
        EditKeywords = detail.Keywords;
        EditTagsCsv = string.Join(", ", detail.Tags);
        EditAbstract = detail.Abstract;
        EditUserNotes = detail.UserNotes;
        EditProvenance = detail.MetadataProvenance;

        ReaderLocations.Clear();
        if (detail.CurrentExtractedDocument is not null)
        {
            foreach (var loc in detail.CurrentExtractedDocument.Locations) ReaderLocations.Add(loc);
            ReaderDisplayText = detail.CurrentExtractedDocument.HasReadableText
                ? detail.CurrentExtractedDocument.FullText
                : (detail.CurrentExtractedDocument.WarningsSummary ?? "No readable text could be extracted from this document.");
            ReaderMetaSummary =
                $"Extractor: {detail.CurrentExtractedDocument.ExtractorName} · " +
                $"{detail.CurrentExtractedDocument.CharacterCount:N0} chars (~{detail.CurrentExtractedDocument.EstimatedTokenCount:N0} est. tokens) · " +
                $"{detail.CurrentChunkCount} chunks · Semantic index: {detail.SemanticIndexingStatus}";
        }
        else
        {
            ReaderDisplayText = detail.ProcessingStatus == DocumentProcessingStatus.MetadataOnly
                ? "Metadata-only reference. Use 'Attach / Replace File' to add the full-text PDF, DOCX, TXT, or Markdown document."
                : (detail.ProcessingError ?? "No extracted text available.");
            ReaderMetaSummary = $"Status: {SourcesEvidenceUxHelpers.FormatProcessingStatus(detail.ProcessingStatus)} · Semantic index: {SourcesEvidenceUxHelpers.FormatSemanticStatus(detail.SemanticIndexingStatus)}";
        }

        UpdateReadOnlySourcePresentation(detail);
    }

    private async Task ApplySelectedEvidenceAsync(ProjectEvidenceDto? item)
    {
        EvidenceImagePreview = null;
        EvidenceTextPreview = string.Empty;
        UpdateReadOnlyEvidencePresentation(item);
        if (item is null) return;

        IsWorkspaceArchived = item.IsWorkspaceArchived;
        EditEvidenceTitle = item.Title;
        EditEvidenceCategory = item.Category;
        EditEvidenceDescription = item.Description;
        EditEvidenceTagsCsv = string.Join(", ", item.Tags);
        EditEvidenceVerification = item.VerificationStatus;
        EditEvidenceVerificationNotes = item.VerificationNotes;
        EditEvidenceIncludeInAi = item.IncludeInAiContext;

        if (item.FileExtension is ".png" or ".jpg" or ".jpeg" && File.Exists(item.ManagedFileFullPath))
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(item.ManagedFileFullPath, UriKind.Absolute);
                bmp.DecodePixelWidth = 900;
                bmp.EndInit();
                bmp.Freeze();
                EvidenceImagePreview = bmp;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not decode image preview for evidence {EvidenceId}", item.Id);
            }
        }
        else if (item.FileExtension == ".csv" && _loadedWorkspaceId.HasValue)
        {
            var csv = await _evidenceService.TryReadCsvPreviewAsync(_loadedWorkspaceId.Value, item.Id, maxRows: 50);
            if (csv is not null)
            {
                var sb = new StringBuilder();
                sb.AppendLine(string.Join(" | ", csv.Headers));
                sb.AppendLine(new string('-', 60));
                foreach (var row in csv.Rows)
                {
                    sb.AppendLine(string.Join(" | ", row));
                }
                if (csv.WasTruncated) sb.AppendLine($"... preview truncated at {csv.Rows.Count} rows.");
                EvidenceTextPreview = sb.ToString();
            }
        }
        else if (!string.IsNullOrWhiteSpace(item.ExtractedTextPreview))
        {
            // Render with line numbers for code/SQL/JSON/text previews.
            var lines = item.ExtractedTextPreview.Replace("\r\n", "\n").Split('\n');
            var sb = new StringBuilder();
            var limit = Math.Min(lines.Length, 400);
            for (var i = 0; i < limit; i++)
            {
                sb.AppendLine($"{i + 1,4} | {lines[i]}");
            }
            if (lines.Length > limit) sb.AppendLine($"... ({lines.Length - limit} more lines; open original file to view all)");
            EvidenceTextPreview = sb.ToString();
        }
    }

    private void OnWorkspaceContextChanged(object? sender, EventArgs e)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        dispatcher?.BeginInvoke(async () => await LoadForActiveWorkspaceAsync());
    }
}
