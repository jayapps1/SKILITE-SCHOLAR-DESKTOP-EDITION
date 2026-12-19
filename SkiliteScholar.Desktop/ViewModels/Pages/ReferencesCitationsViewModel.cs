using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>
/// Unified workspace-scoped References &amp; Citations ViewModel.
/// Replaces the placeholder with full reference management, BibTeX/RIS/EndNote/JSON import &amp; export,
/// duplicate detection &amp; lossless merging, Crossref/OpenAlex enrichment preview,
/// multi-style citation previews (IEEE, APA 7th, Harvard, Vancouver), and bibliography diagnostics.
/// </summary>
public sealed partial class ReferencesCitationsViewModel : PageViewModel, IDisposable
{
    private readonly IWorkspaceContext _workspaceContext;
    private readonly IUnifiedReferenceLibraryService _referenceLibrary;
    private readonly IDocumentCitationService _citationService;
    private readonly ICitationFormattingEngine _formattingEngine;
    private readonly IScholarlyMetadataEnrichmentService _enrichmentService;
    private readonly INavigationService _navigationService;
    private readonly IDialogService _dialogService;
    private readonly INotificationService _notifications;
    private readonly ILogger<ReferencesCitationsViewModel> _logger;
    private bool _disposed;

    public ReferencesCitationsViewModel(
        IWorkspaceContext workspaceContext,
        IUnifiedReferenceLibraryService referenceLibrary,
        IDocumentCitationService citationService,
        ICitationFormattingEngine formattingEngine,
        IScholarlyMetadataEnrichmentService enrichmentService,
        INavigationService navigationService,
        IDialogService dialogService,
        INotificationService notifications,
        ILogger<ReferencesCitationsViewModel> logger)
        : base(AppRoutes.ReferencesCitations)
    {
        _workspaceContext = workspaceContext;
        _referenceLibrary = referenceLibrary;
        _citationService = citationService;
        _formattingEngine = formattingEngine;
        _enrichmentService = enrichmentService;
        _navigationService = navigationService;
        _dialogService = dialogService;
        _notifications = notifications;
        _logger = logger;

        _workspaceContext.Changed += OnWorkspaceChanged;
    }

    public IReadOnlyList<AcademicSourceType> SourceTypes { get; } = Enum.GetValues<AcademicSourceType>();
    public IReadOnlyList<EvidenceVerificationStatus> VerificationStatuses { get; } = Enum.GetValues<EvidenceVerificationStatus>();
    public IReadOnlyList<CitationStyleOption> CitationStyles { get; } =
        [CitationStyleOption.IEEE, CitationStyleOption.APA, CitationStyleOption.Harvard, CitationStyleOption.Vancouver];

    public ObservableCollection<WorkspaceReferenceDto> References { get; } = [];
    public ObservableCollection<DuplicateReferenceGroupDto> DuplicateGroups { get; } = [];
    public ObservableCollection<ScholarlyMetadataCandidateDto> EnrichmentCandidates { get; } = [];
    public ObservableCollection<FormattedBibliographyEntryDto> CitedEntries { get; } = [];
    public ObservableCollection<WorkspaceReferenceDto> UncitedReferences { get; } = [];
    public ObservableCollection<WorkspaceReferenceDto> MissingMetadataReferences { get; } = [];
    public ObservableCollection<DocumentCitationAnchorDto> BrokenAnchors { get; } = [];

    [ObservableProperty] public partial bool HasActiveWorkspace { get; set; }
    [ObservableProperty] public partial string WorkspaceTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string SearchQuery { get; set; } = string.Empty;
    [ObservableProperty] public partial CitationStyleOption ActiveCitationStyle { get; set; } = CitationStyleOption.IEEE;
    [ObservableProperty] public partial string LibrarySummaryText { get; set; } = "0 references";
    [ObservableProperty] public partial string FormattedBibliographyText { get; set; } = "No references cited yet.";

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
        SelectedReferenceIeeePreview = _formattingEngine.FormatBibliographyEntry(CitationStyleOption.IEEE, value, 1);
        SelectedReferenceApaPreview = _formattingEngine.FormatBibliographyEntry(CitationStyleOption.APA, value);
        SelectedReferenceHarvardPreview = _formattingEngine.FormatBibliographyEntry(CitationStyleOption.Harvard, value);
        SelectedReferenceVancouverPreview = _formattingEngine.FormatBibliographyEntry(CitationStyleOption.Vancouver, value, 1);
        EnrichmentQuery = !string.IsNullOrWhiteSpace(value.Doi) ? value.Doi : value.Title;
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
            var list = await _referenceLibrary.ListForWorkspaceAsync(active.Id, SearchQuery);
            var selectedId = SelectedReference?.Id;
            References.Clear();
            foreach (var r in list) References.Add(r);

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

            LibrarySummaryText = $"{list.Count} total · {report.CitedReferences.Count} cited · {report.UncitedReferences.Count} uncited · {report.MissingMetadataReferences.Count} incomplete · {report.DuplicateGroups.Count} duplicate group(s)";
            SelectedReference = selectedId.HasValue ? References.FirstOrDefault(r => r.Id == selectedId.Value) : References.FirstOrDefault();
        }, "Loading reference library…", "Could not load references for this workspace.", _logger);
    }

    [RelayCommand]
    private void StartNewReference()
    {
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

            _notifications.ShowSuccess("Reference saved", $"Saved \"{saved.Title}\".");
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
                ? $"Found {results.Count} candidate(s). Review before applying to your reference."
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
        if (_workspaceContext.Current is null || SelectedReference is null || candidate is null) return;
        var ok = await _dialogService.ConfirmAsync(
            "Apply enriched metadata?",
            $"Fill missing bibliographic fields on \"{SelectedReference.Title}\" using {candidate.ProviderName} result \"{candidate.Title}\"?",
            "Apply Candidate",
            "Cancel");
        if (!ok) return;

        await _referenceLibrary.ApplyEnrichmentCandidateAsync(_workspaceContext.Current.Id, SelectedReference.Id, candidate, overwriteNonEmptyFields: false);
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
