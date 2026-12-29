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
using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>
/// Phase 7B.2 Java Web Reference Library Alignment extension for <see cref="ReferencesCitationsViewModel"/>:
/// summary metrics, scope &amp; relevance filtering, 7-style citation printing engine (with narrative/parenthetical preview),
/// comprehensive Review Reference Metadata dialog with all 11 Citation Metadata Sources actions,
/// structured metadata comparison, provenance &amp; DOI candidate inspection, bulk PDF re-scan, and EndNote XML export.
/// </summary>
public sealed partial class ReferencesCitationsViewModel
{
    public IReadOnlyList<ReferenceRelevanceStatus> RelevanceOptions { get; } = Enum.GetValues<ReferenceRelevanceStatus>();
    public IReadOnlyList<string> ReferenceFilterOptions { get; } =
    [
        "All References",
        "Needs Metadata Review",
        "Active in Research Design",
        "Active in Report Citations",
        "Relevant",
        "Partially Relevant",
        "Irrelevant",
        "Unreviewed"
    ];

    public IReadOnlyList<string> InTextFormatOptions { get; } = ["Parenthetical", "Narrative"];

    public IReadOnlyList<string> EndNoteImportSubFormats { get; } = ["EndNote XML (.xml)", "EndNote Tagged (.enw)"];

    // Summary KPI metrics
    [ObservableProperty] public partial int TotalReferencesCount { get; set; }
    [ObservableProperty] public partial int ActiveResearchDesignCount { get; set; }
    [ObservableProperty] public partial int ActiveReportCitationsCount { get; set; }
    [ObservableProperty] public partial int NeedsMetadataReviewCount { get; set; }

    // Filter state
    [ObservableProperty] public partial string SelectedReferenceFilter { get; set; } = "All References";

    // Citation Style & In-Text Preview state
    [ObservableProperty] public partial string SelectedInTextFormat { get; set; } = "Parenthetical";
    [ObservableProperty] public partial string SelectedReferenceInTextPreview { get; set; } = string.Empty;
    [ObservableProperty] public partial string SelectedReferenceActiveBibPreview { get; set; } = string.Empty;
    [ObservableProperty] public partial string SelectedReferenceChicagoPreview { get; set; } = string.Empty;
    [ObservableProperty] public partial string SelectedReferenceMlaPreview { get; set; } = string.Empty;
    [ObservableProperty] public partial string SelectedReferenceNumberedPreview { get; set; } = string.Empty;

    // Scope, Relevance & Citation Key editor fields
    [ObservableProperty] public partial string EditCitationKey { get; set; } = string.Empty;
    [ObservableProperty] public partial bool EditGroundsResearchDesign { get; set; } = true;
    [ObservableProperty] public partial bool EditActiveInReportCitations { get; set; } = true;
    [ObservableProperty] public partial ReferenceRelevanceStatus EditProjectRelevance { get; set; } = ReferenceRelevanceStatus.Unreviewed;
    [ObservableProperty] public partial string ScopeWarningNotice { get; set; } = string.Empty;

    // Comprehensive Review Reference Metadata Dialog state
    [ObservableProperty] public partial bool IsReviewDialogOpen { get; set; }
    [ObservableProperty] public partial int ReviewDialogTabIndex { get; set; }
    [ObservableProperty] public partial string SelectedMetadataSourceAction { get; set; } = "LOOKUP";
    [ObservableProperty] public partial string ReviewSourceInputText { get; set; } = string.Empty;
    [ObservableProperty] public partial string SelectedEndNoteSubFormat { get; set; } = "EndNote XML (.xml)";
    [ObservableProperty] public partial bool AllowReplaceProtectedMetadata { get; set; }
    [ObservableProperty] public partial string ReviewSourceActionHint { get; set; } =
        "Search scholarly registries (Crossref, DataCite, OpenAlex) using the current DOI or publication title.";

    public ObservableCollection<DoiCandidateDto> ReviewDoiCandidates { get; } = [];
    public ObservableCollection<string> ReviewRejectedDois { get; } = [];

    public bool IsReviewInputTextVisible => SelectedMetadataSourceAction is "DOI" or "SOURCE_URL" or "RIS" or "BIBTEX" or "ENDNOTE";
    public bool IsReviewFileUploadVisible => SelectedMetadataSourceAction is "RIS" or "BIBTEX" or "ENDNOTE";
    public bool IsReviewEndNoteSubFormatVisible => SelectedMetadataSourceAction == "ENDNOTE";

    // Interactive Summary Card active states (UAT-REF-04)
    public bool IsTotalFilterActive => SelectedReferenceFilter == "All References";
    public bool IsResearchDesignFilterActive => SelectedReferenceFilter == "Active in Research Design";
    public bool IsReportCitationsFilterActive => SelectedReferenceFilter == "Active in Report Citations";
    public bool IsNeedsReviewFilterActive => SelectedReferenceFilter == "Needs Metadata Review";

    // Side-by-Side Duplicate Review Dialog state (UAT-REF-01 / UAT-REF-02)
    [ObservableProperty] public partial bool IsDuplicateReviewDialogOpen { get; set; }
    [ObservableProperty] public partial DuplicateReferenceGroupDto? ActiveDuplicateGroup { get; set; }
    [ObservableProperty] public partial WorkspaceReferenceDto? DuplicateLeftRef { get; set; }
    [ObservableProperty] public partial WorkspaceReferenceDto? DuplicateRightRef { get; set; }
    [ObservableProperty] public partial WorkspaceReferenceDto? SelectedCanonicalDuplicateRef { get; set; }
    [ObservableProperty] public partial string DuplicateConflictSummary { get; set; } = string.Empty;
    [ObservableProperty] public partial string DuplicateMergePreviewSummary { get; set; } = string.Empty;
    [ObservableProperty] public partial bool CanMergeActiveDuplicateGroup { get; set; }

    [RelayCommand]
    private void FilterBySummaryCard(string? filterName)
    {
        var target = string.IsNullOrWhiteSpace(filterName) ? "All References" : filterName;
        SelectedTabIndex = 0;
        if (string.Equals(SelectedReferenceFilter, target, StringComparison.Ordinal))
        {
            _ = LoadWorkspaceDataAsync();
        }
        else
        {
            SelectedReferenceFilter = target;
        }
    }

    [RelayCommand]
    private async Task OpenDuplicateReviewAsync(DuplicateReferenceGroupDto? group)
    {
        if (_workspaceContext.Current is null || group is null || group.References.Count < 2) return;

        ActiveDuplicateGroup = group;
        DuplicateLeftRef = group.References[0];
        DuplicateRightRef = group.References[1];
        SelectedCanonicalDuplicateRef = group.References
            .OrderByDescending(r => r.Completeness.ScorePercent)
            .ThenByDescending(r => r.HasAttachedDocument)
            .First();

        var conflicts = group.ConflictingFields is { Count: > 0 }
            ? string.Join(" · ", group.ConflictingFields)
            : "No conflicting identity fields detected.";

        DuplicateConflictSummary = $"{group.ClassificationLabel} — {group.MatchReason}" +
            (group.ConflictingFields is { Count: > 0 } ? $"\nConflicting fields: {conflicts}" : string.Empty);

        var secondaries = group.References.Where(r => r.Id != SelectedCanonicalDuplicateRef.Id).Select(r => r.Id).ToList();
        var preview = await _referenceLibrary.PreviewMergeAsync(_workspaceContext.Current.Id, SelectedCanonicalDuplicateRef.Id, secondaries);

        CanMergeActiveDuplicateGroup = !group.IsMergeBlocked && !preview.IsBlockedByIdentityConflict;
        DuplicateMergePreviewSummary = preview.IsBlockedByIdentityConflict
            ? $"MERGE BLOCKED: {string.Join(" ", preview.IdentityConflictReasons ?? ["Conflicting bibliographic identities."])}"
            : $"Merge plan: Keep \"{preview.PrimaryReference.Title}\" as canonical. Preserves {preview.PreservedCitationsCount} citation(s), {preview.PreservedAttachmentsCount} attachment(s), {preview.PreservedChunksCount} RAG chunk(s), and {preview.PreservedNotesCount} note(s).";

        IsDuplicateReviewDialogOpen = true;
    }

    [RelayCommand]
    private void CloseDuplicateReviewDialog()
    {
        IsDuplicateReviewDialogOpen = false;
        ActiveDuplicateGroup = null;
    }

    [RelayCommand]
    private async Task MarkActiveDuplicateAsNotDuplicateAsync()
    {
        var active = _workspaceContext.Current;
        if (active is null || DuplicateLeftRef is null || DuplicateRightRef is null) return;

        await _referenceLibrary.MarkNotDuplicatePairAsync(active.Id, DuplicateLeftRef.Id, DuplicateRightRef.Id);
        IsDuplicateReviewDialogOpen = false;
        ActiveDuplicateGroup = null;
        _notifications.ShowSuccess("Marked as not a duplicate", "Both publications remain separate. This decision will be reassessed automatically if their metadata changes.");
        await LoadWorkspaceDataAsync();
    }

    [RelayCommand]
    private void OpenDuplicateRecordForEditing(WorkspaceReferenceDto? target)
    {
        if (target is null) return;
        IsDuplicateReviewDialogOpen = false;
        SelectedTabIndex = 0;
        SelectedReference = References.FirstOrDefault(r => r.Id == target.Id) ?? target;
        OpenReviewDialog(SelectedReference);
    }

    [RelayCommand]
    private async Task ConfirmMergeFromDuplicateReviewAsync()
    {
        var active = _workspaceContext.Current;
        if (active is null || ActiveDuplicateGroup is null || SelectedCanonicalDuplicateRef is null || !CanMergeActiveDuplicateGroup) return;

        var secondaries = ActiveDuplicateGroup.References.Where(r => r.Id != SelectedCanonicalDuplicateRef.Id).Select(r => r.Id).ToList();
        var result = await _referenceLibrary.MergeReferencesAsync(active.Id, SelectedCanonicalDuplicateRef.Id, secondaries);
        if (result.Succeeded)
        {
            IsDuplicateReviewDialogOpen = false;
            ActiveDuplicateGroup = null;
            await _citationService.RefreshInlineCitationsAsync(active.Id);
            _notifications.ShowSuccess("Duplicates merged", $"Merged {result.MergedCount} duplicate(s) and preserved {result.ReassignedCitationsCount} citation(s).");
            await LoadWorkspaceDataAsync();
        }
        else
        {
            _notifications.ShowWarning("Merge blocked", result.ErrorMessage ?? "Could not merge conflicting publications.");
        }
    }

    partial void OnSelectedReferenceFilterChanged(string value)
    {
        OnPropertyChanged(nameof(IsTotalFilterActive));
        OnPropertyChanged(nameof(IsResearchDesignFilterActive));
        OnPropertyChanged(nameof(IsReportCitationsFilterActive));
        OnPropertyChanged(nameof(IsNeedsReviewFilterActive));
        _ = LoadWorkspaceDataAsync();
    }

    partial void OnSelectedInTextFormatChanged(string value)
    {
        RefreshSelectedReferencePreviews(SelectedReference);
    }

    partial void OnActiveCitationStyleChanged(CitationStyleOption value)
    {
        RefreshSelectedReferencePreviews(SelectedReference);
    }

    partial void OnEditActiveInReportCitationsChanged(bool value)
    {
        ScopeWarningNotice = !value && SelectedReference is { CitationUsageCount: > 0 }
            ? $"Note: This reference is currently cited {SelectedReference.CitationUsageCount} time(s) in your manuscript. Existing citations will NOT be silently removed — they will remain intact and flagged for review."
            : string.Empty;
    }

    partial void OnSelectedMetadataSourceActionChanged(string value)
    {
        OnPropertyChanged(nameof(IsReviewInputTextVisible));
        OnPropertyChanged(nameof(IsReviewFileUploadVisible));
        OnPropertyChanged(nameof(IsReviewEndNoteSubFormatVisible));
        ReviewSourceInputText = value switch
        {
            "DOI" => SelectedReference?.Doi ?? string.Empty,
            "SOURCE_URL" => SelectedReference?.Url ?? string.Empty,
            _ => string.Empty
        };
        ReviewSourceActionHint = value switch
        {
            "LOOKUP" => "Search Crossref, DataCite, and OpenAlex using the current DOI or publication title. Ambiguous candidates stay unapproved.",
            "DOI" => "Enter a DOI (e.g. 10.1016/j.procs.2019.11.127) or https://doi.org/... URL to look up and compare metadata.",
            "REMOVE_DOI" => "Explicitly remove the canonical DOI and remember it as a rejected candidate so PDF re-scans never restore it.",
            "RIS" => "Upload a .ris file or paste RIS text to compare and enrich this reference without creating a duplicate.",
            "BIBTEX" => "Upload a .bib file or paste BibTeX text to compare and enrich this reference without creating a duplicate.",
            "ENDNOTE" => "Upload or paste EndNote XML (.xml) or EndNote Tagged (.enw) content to compare and enrich this reference.",
            "SOURCE_URL" => "Store a publisher or institutional repository URL for review. It does not automatically verify other fields.",
            "PDF_RESCAN" => "Re-extract bibliographic metadata and DOI candidates from the attached PDF. Document chunks and embeddings stay unchanged.",
            _ => string.Empty
        };
    }

    private void UpdateLibraryMetricsAndFilter(IReadOnlyList<WorkspaceReferenceDto> allRefs)
    {
        TotalReferencesCount = allRefs.Count;
        ActiveResearchDesignCount = allRefs.Count(r => r.GroundsResearchDesign);
        ActiveReportCitationsCount = allRefs.Count(r => r.ActiveInReportCitations);
        NeedsMetadataReviewCount = allRefs.Count(r => r.RequiresMetadataReview);
    }

    private IReadOnlyList<WorkspaceReferenceDto> ApplyReferenceFilter(IReadOnlyList<WorkspaceReferenceDto> allRefs)
    {
        return SelectedReferenceFilter switch
        {
            "Needs Metadata Review" => allRefs.Where(r => r.RequiresMetadataReview).ToList(),
            "Active in Research Design" => allRefs.Where(r => r.GroundsResearchDesign).ToList(),
            "Active in Report Citations" => allRefs.Where(r => r.ActiveInReportCitations).ToList(),
            "Relevant" => allRefs.Where(r => r.ProjectRelevance == ReferenceRelevanceStatus.Relevant).ToList(),
            "Partially Relevant" => allRefs.Where(r => r.ProjectRelevance == ReferenceRelevanceStatus.PartiallyRelevant).ToList(),
            "Irrelevant" => allRefs.Where(r => r.ProjectRelevance == ReferenceRelevanceStatus.Irrelevant).ToList(),
            "Unreviewed" => allRefs.Where(r => r.ProjectRelevance == ReferenceRelevanceStatus.Unreviewed).ToList(),
            _ => allRefs
        };
    }

    private void SyncScopeFieldsFromReference(WorkspaceReferenceDto r)
    {
        EditCitationKey = r.CitationKey;
        EditGroundsResearchDesign = r.GroundsResearchDesign;
        EditActiveInReportCitations = r.ActiveInReportCitations;
        EditProjectRelevance = r.ProjectRelevance;
        ScopeWarningNotice = string.Empty;
        RefreshSelectedReferencePreviews(r);
    }

    private void RefreshSelectedReferencePreviews(WorkspaceReferenceDto? r)
    {
        if (r is null)
        {
            SelectedReferenceInTextPreview = string.Empty;
            SelectedReferenceActiveBibPreview = string.Empty;
            SelectedReferenceChicagoPreview = string.Empty;
            SelectedReferenceMlaPreview = string.Empty;
            SelectedReferenceNumberedPreview = string.Empty;
            return;
        }

        var isNarrative = string.Equals(SelectedInTextFormat, "Narrative", StringComparison.OrdinalIgnoreCase);
        SelectedReferenceInTextPreview = _formattingEngine.FormatInTextCitationGroup(
            ActiveCitationStyle,
            [(r, 1, null, null)],
            isNarrative: isNarrative);
        SelectedReferenceActiveBibPreview = _formattingEngine.FormatBibliographyEntry(ActiveCitationStyle, r, 1);
        SelectedReferenceChicagoPreview = _formattingEngine.FormatBibliographyEntry(CitationStyleOption.Chicago, r);
        SelectedReferenceMlaPreview = _formattingEngine.FormatBibliographyEntry(CitationStyleOption.MLA, r);
        SelectedReferenceNumberedPreview = _formattingEngine.FormatBibliographyEntry(CitationStyleOption.Numbered, r, 1);
    }

    [RelayCommand]
    private void OpenReviewDialog(WorkspaceReferenceDto? target)
    {
        if (target is not null) SelectedReference = target;
        if (SelectedReference is null)
        {
            _notifications.ShowWarning("No reference selected", "Select a reference to review its metadata.");
            return;
        }

        SyncScopeFieldsFromReference(SelectedReference);
        SelectedMetadataSourceAction = "LOOKUP";
        ReviewDialogTabIndex = 0;
        IsReviewDialogOpen = true;
    }

    [RelayCommand]
    private void CloseReviewDialog()
    {
        IsReviewDialogOpen = false;
    }

    [RelayCommand]
    private void SelectMetadataSourceAction(string? action)
    {
        if (!string.IsNullOrWhiteSpace(action))
        {
            SelectedMetadataSourceAction = action;
        }
    }

    [RelayCommand]
    private async Task BrowseMetadataSourceFileAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose Citation Metadata File (RIS, BibTeX, EndNote XML/Tagged)",
            Filter = "Citation Metadata (*.ris;*.bib;*.xml;*.enw;*.txt)|*.ris;*.bib;*.xml;*.enw;*.txt|All Files (*.*)|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog() != true) return;

        var info = new FileInfo(dialog.FileName);
        if (info.Length > 1_000_000)
        {
            _notifications.ShowWarning("File too large", "Choose a metadata file smaller than 1 MB.");
            return;
        }

        ReviewSourceInputText = await File.ReadAllTextAsync(dialog.FileName, Encoding.UTF8);
    }

    [RelayCommand]
    private async Task CompareMetadataForSelectedAsync()
    {
        var active = _workspaceContext.Current;
        if (active is null || SelectedReference is null) return;

        switch (SelectedMetadataSourceAction)
        {
            case "PDF_RESCAN":
                await RunBusyAsync(async () =>
                {
                    var proposal = await _reconciliationService.BuildRescanReviewProposalAsync(active.Id, SelectedReference.Id);
                    PopulateReviewProposalState(proposal);
                }, "Re-scanning PDF metadata…", "Could not re-scan PDF.", _logger);
                break;

            case "REMOVE_DOI":
                await RemoveIncorrectDoiCommand.ExecuteAsync(null);
                break;

            case "LOOKUP":
                EnrichmentQuery = !string.IsNullOrWhiteSpace(SelectedReference.Doi) ? SelectedReference.Doi : SelectedReference.Title;
                await SearchScholarlyEnrichmentCommand.ExecuteAsync(null);
                break;

            case "DOI":
                if (string.IsNullOrWhiteSpace(ReviewSourceInputText))
                {
                    _notifications.ShowWarning("DOI required", "Enter a DOI or DOI URL first.");
                    return;
                }
                EnrichmentQuery = ReviewSourceInputText.Trim();
                await SearchScholarlyEnrichmentCommand.ExecuteAsync(null);
                break;

            case "SOURCE_URL":
                if (string.IsNullOrWhiteSpace(ReviewSourceInputText))
                {
                    _notifications.ShowWarning("URL required", "Enter a publisher or repository HTTPS URL first.");
                    return;
                }
                await RunBusyAsync(async () =>
                {
                    var proposal = await _reconciliationService.BuildPublisherUrlReviewProposalAsync(
                        active.Id, SelectedReference.Id, ReviewSourceInputText.Trim());
                    PopulateReviewProposalState(proposal);
                }, "Fetching publisher page metadata…", "Could not fetch publisher page metadata.", _logger);
                break;

            case "RIS":
            case "BIBTEX":
            case "ENDNOTE":
                if (string.IsNullOrWhiteSpace(ReviewSourceInputText))
                {
                    _notifications.ShowWarning("Citation record required", "Upload a file or paste a citation record first.");
                    return;
                }
                await RunBusyAsync(async () =>
                {
                    var origin = SelectedMetadataSourceAction switch
                    {
                        "RIS" => MetadataFieldOrigin.ImportedRis,
                        "ENDNOTE" => MetadataFieldOrigin.ImportedEndNote,
                        _ => MetadataFieldOrigin.ImportedBibTex
                    };
                    var label = SelectedMetadataSourceAction switch
                    {
                        "RIS" => "Imported RIS",
                        "ENDNOTE" => SelectedEndNoteSubFormat,
                        _ => "Imported BibTeX"
                    };
                    var proposal = await _reconciliationService.BuildCitationImportReviewProposalAsync(
                        active.Id, SelectedReference.Id, ReviewSourceInputText, label, origin);
                    PopulateReviewProposalState(proposal);
                }, "Comparing imported citation metadata…", "Could not compare citation metadata.", _logger);
                break;
        }
    }

    private void PopulateReviewProposalState(MetadataReviewProposalDto proposal)
    {
        ActiveReviewProposal = proposal;
        _pendingProposalAuthors = proposal.ProposedAuthors?.ToList();
        HasActiveReviewProposal = true;
        ReviewFieldDiffs.Clear();
        foreach (var diff in proposal.FieldDiffs)
        {
            ReviewFieldDiffs.Add(new SelectableMetadataFieldDiffItem(diff));
        }

        ReviewDoiCandidates.Clear();
        foreach (var c in proposal.DoiCandidates) ReviewDoiCandidates.Add(c);

        ReviewRejectedDois.Clear();
        foreach (var r in proposal.RejectedDois) ReviewRejectedDois.Add(r);

        ReviewProposalSummary = $"{proposal.ProposalSourceLabel} · Identity: {proposal.IdentityComparison.Relationship} · {proposal.FieldDiffs.Count} field(s) compared";
    }

    [RelayCommand]
    private async Task ApplyAllAvailableMetadataProposalAsync()
    {
        foreach (var item in ReviewFieldDiffs)
        {
            item.IsSelected = !item.Diff.IsProtectedByStrongerProvenance || AllowReplaceProtectedMetadata;
        }
        await ApplyRecommendedMetadataProposalCommand.ExecuteAsync(null);
    }

    [RelayCommand]
    private async Task SaveReviewDialogAsync()
    {
        await SaveEditedReferenceCommand.ExecuteAsync(null);
        var active = _workspaceContext.Current;
        if (active is not null && SelectedReference is not null)
        {
            await RunBusyAsync(async () =>
            {
                var updated = await _referenceLibrary.UpdateReferenceScopesAsync(
                    active.Id,
                    SelectedReference.Id,
                    EditGroundsResearchDesign,
                    EditActiveInReportCitations,
                    EditProjectRelevance,
                    EditCitationKey);
                await LoadWorkspaceDataAsync();
                SelectedReference = References.FirstOrDefault(r => r.Id == updated.Id);
                IsReviewDialogOpen = false;
            }, "Saving reference scopes and relevance…", "Could not save reference scopes.", _logger);
        }
    }

    [RelayCommand]
    private async Task BulkRescanAllPdfsAsync()
    {
        var active = _workspaceContext.Current;
        if (active is null) return;

        var attached = References.Where(r => r.HasAttachedDocument).ToList();
        if (attached.Count == 0)
        {
            _notifications.Show("No attached PDFs", "Upload academic papers in Sources & Evidence before running a bulk metadata re-scan.");
            return;
        }

        await RunBusyAsync(async () =>
        {
            var updatedCount = 0;
            foreach (var r in attached)
            {
                try
                {
                    await _sourceService.ReExtractMetadataAsync(active.Id, r.Id, preserveManualOverrides: true);
                    updatedCount++;
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Bulk re-scan skipped reference {ReferenceId}", r.Id);
                }
            }
            await LoadWorkspaceDataAsync();
            _notifications.ShowSuccess("Bulk metadata re-scan complete", $"Re-scanned {updatedCount} of {attached.Count} attached source(s) while preserving manually confirmed metadata.");
        }, $"Re-scanning {attached.Count} attached PDF(s)…", "Bulk metadata re-scan failed.", _logger);
    }

    [RelayCommand]
    private async Task ExportEndNoteXmlAsync()
    {
        var active = _workspaceContext.Current;
        if (active is null) return;

        var dialog = new SaveFileDialog
        {
            Title = "Export Workspace References (EndNote XML)",
            Filter = "EndNote XML (*.xml)|*.xml",
            FileName = "references-endnote.xml"
        };
        if (dialog.ShowDialog() != true) return;

        await RunBusyAsync(async () =>
        {
            var xml = await _referenceLibrary.ExportEndNoteXmlAsync(active.Id);
            await File.WriteAllTextAsync(dialog.FileName, xml, Encoding.UTF8);
            _notifications.ShowSuccess("EndNote XML exported", $"Saved {Path.GetFileName(dialog.FileName)} (EndNote XML interchange format).");
        }, "Exporting EndNote XML…", "Could not export EndNote XML.", _logger);
    }

    [RelayCommand]
    private async Task ExportEndNoteTaggedAsync()
    {
        var active = _workspaceContext.Current;
        if (active is null) return;

        var dialog = new SaveFileDialog
        {
            Title = "Export Workspace References (EndNote Tagged)",
            Filter = "EndNote Tagged (*.enw)|*.enw",
            FileName = "references-endnote.enw"
        };
        if (dialog.ShowDialog() != true) return;

        await RunBusyAsync(async () =>
        {
            var enw = await _referenceLibrary.ExportEndNoteTaggedAsync(active.Id);
            await File.WriteAllTextAsync(dialog.FileName, enw, Encoding.UTF8);
            _notifications.ShowSuccess("EndNote Tagged exported", $"Saved {Path.GetFileName(dialog.FileName)} (EndNote Tagged format).");
        }, "Exporting EndNote Tagged…", "Could not export EndNote Tagged.", _logger);
    }

    [RelayCommand]
    private async Task ExportSelectedReferenceAsync(string? format)
    {
        var active = _workspaceContext.Current;
        if (active is null || SelectedReference is null) return;

        var fmt = (format ?? "bibtex").ToLowerInvariant();
        var (title, filter, ext) = fmt switch
        {
            "ris" => ("Export Selected Reference (RIS)", "RIS File (*.ris)|*.ris", ".ris"),
            "endnote" => ("Export Selected Reference (EndNote XML)", "EndNote XML (*.xml)|*.xml", ".xml"),
            "enw" => ("Export Selected Reference (EndNote Tagged)", "EndNote Tagged (*.enw)|*.enw", ".enw"),
            _ => ("Export Selected Reference (BibTeX)", "BibTeX File (*.bib)|*.bib", ".bib")
        };

        var dialog = new SaveFileDialog
        {
            Title = title,
            Filter = filter,
            FileName = $"{(string.IsNullOrWhiteSpace(SelectedReference.CitationKey) ? "reference" : SelectedReference.CitationKey)}{ext}"
        };
        if (dialog.ShowDialog() != true) return;

        await RunBusyAsync(async () =>
        {
            IReadOnlyList<Guid> ids = [SelectedReference.Id];
            var content = fmt switch
            {
                "ris" => await _referenceLibrary.ExportRisAsync(active.Id, ids),
                "endnote" => await _referenceLibrary.ExportEndNoteXmlAsync(active.Id, ids),
                "enw" => await _referenceLibrary.ExportEndNoteTaggedAsync(active.Id, ids),
                _ => await _referenceLibrary.ExportBibTeXAsync(active.Id, ids)
            };
            await File.WriteAllTextAsync(dialog.FileName, content, Encoding.UTF8);
            _notifications.ShowSuccess("Reference exported", $"Saved {Path.GetFileName(dialog.FileName)}.");
        }, "Exporting selected reference…", "Could not export selected reference.", _logger);
    }

    [RelayCommand]
    private void CopySelectedReferenceCitation()
    {
        if (string.IsNullOrWhiteSpace(SelectedReferenceActiveBibPreview)) return;
        Clipboard.SetText(SelectedReferenceActiveBibPreview);
        _notifications.ShowSuccess("Copied", "Formatted reference copied to clipboard.");
    }

    [RelayCommand]
    private void ClearReferenceFilters()
    {
        SearchQuery = string.Empty;
        SelectedReferenceFilter = "All References";
    }
}
