using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Domain.Sources;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>
/// Phase 7B.6A.3 — AI Citation Finder interactive discovery, verification, reconciliation,
/// BibTeX/RIS generation, and reviewable batch investigation workflow for <see cref="ReferencesCitationsViewModel"/>.
/// </summary>
public sealed partial class ReferencesCitationsViewModel
{
    private CancellationTokenSource? _citationFinderCts;
    private long _citationFinderRequestVersion;

    public IReadOnlyList<CitationInvestigationMode> CitationFinderModes { get; } =
    [
        CitationInvestigationMode.StandardVerification,
        CitationInvestigationMode.AiAssistedVerification,
        CitationInvestigationMode.DeepInvestigation
    ];

    public IReadOnlyList<BatchCitationInvestigationScope> BatchInvestigationScopes { get; } =
    [
        BatchCitationInvestigationScope.NeedsMetadataReview,
        BatchCitationInvestigationScope.ConflictingDoi,
        BatchCitationInvestigationScope.AllWorkspaceReferences
    ];

    [ObservableProperty] public partial bool IsCitationFinderOpen { get; set; }
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartCitationInvestigation))]
    public partial bool IsCitationFinderBusy { get; set; }
    public bool CanStartCitationInvestigation => !IsCitationFinderBusy;
    [ObservableProperty] public partial CitationInvestigationMode SelectedFinderMode { get; set; } = CitationInvestigationMode.StandardVerification;
    [ObservableProperty] public partial BatchCitationInvestigationScope SelectedBatchScope { get; set; } = BatchCitationInvestigationScope.NeedsMetadataReview;
    [ObservableProperty] public partial string CitationFinderUserHint { get; set; } = string.Empty;
    [ObservableProperty] public partial string CitationFinderStatusText { get; set; } = "Select an investigation mode and click Start Investigation.";
    [ObservableProperty] public partial string CitationFinderAiUsageSummary { get; set; } = string.Empty;
    [ObservableProperty] public partial bool CitationFinderAllowReplaceProtected { get; set; }
    [ObservableProperty] public partial int CitationFinderTabIndex { get; set; }

    [ObservableProperty] public partial WorkspaceReferenceDto? CitationFinderTargetReference { get; set; }
    [ObservableProperty] public partial CitationInvestigationResultDto? ActiveInvestigationResult { get; set; }
    [ObservableProperty] public partial MetadataReviewProposalDto? ActiveFinderProposal { get; set; }
    [ObservableProperty] public partial string FinderFormattedCitationPreview { get; set; } = string.Empty;
    [ObservableProperty] public partial string FinderBibTeXPreview { get; set; } = string.Empty;
    [ObservableProperty] public partial string FinderRisPreview { get; set; } = string.Empty;
    [ObservableProperty] public partial string BatchProgressSummary { get; set; } = string.Empty;

    public ObservableCollection<ScholarlyEvidenceCandidateDto> FinderEvidenceCandidates { get; } = [];
    public ObservableCollection<SelectableMetadataFieldDiffItem> FinderFieldDiffs { get; } = [];
    public ObservableCollection<string> FinderDiscrepancyNotes { get; } = [];
    public ObservableCollection<string> FinderDiagnostics { get; } = [];
    public ObservableCollection<BatchCitationInvestigationItemDto> BatchInvestigationItems { get; } = [];

    [RelayCommand]
    private void OpenCitationFinder(WorkspaceReferenceDto? target = null)
    {
        if (_citationFinderService is null)
        {
            _notifications.ShowWarning("AI Citation Finder unavailable", "Citation finder service is not registered.");
            return;
        }

        var refTarget = target ?? SelectedReference;
        if (refTarget is null)
        {
            _notifications.ShowWarning("Select a reference", "Select a reference first to verify or investigate its citation metadata.");
            return;
        }

        CancelCitationFinderInternal();
        CitationFinderTargetReference = refTarget;
        CitationFinderUserHint = string.Empty;
        CitationFinderAllowReplaceProtected = false;
        ActiveInvestigationResult = null;
        ActiveFinderProposal = null;
        FinderEvidenceCandidates.Clear();
        FinderFieldDiffs.Clear();
        FinderDiscrepancyNotes.Clear();
        FinderDiagnostics.Clear();
        FinderFormattedCitationPreview = _formattingEngine.FormatBibliographyEntry(ActiveCitationStyle, refTarget);
        FinderBibTeXPreview = _citationFinderService.GenerateBibTeXPreview(refTarget);
        FinderRisPreview = _citationFinderService.GenerateRisPreview(refTarget);
        CitationFinderAiUsageSummary = "Standard Verification consumes 0 AI credits. AI-Assisted / Deep modes use your configured AI provider.";
        CitationFinderStatusText = $"Ready to investigate \"{refTarget.Title}\".";
        CitationFinderTabIndex = 0;
        IsDuplicateReviewDialogOpen = false;
        IsCitationFinderOpen = true;
    }

    [RelayCommand]
    private void CloseCitationFinder()
    {
        CancelCitationFinderInternal();
        IsCitationFinderOpen = false;
    }

    [RelayCommand]
    private void CancelCitationFinder()
    {
        CancelCitationFinderInternal();
        IsCitationFinderBusy = false;
        CitationFinderStatusText = "Investigation cancelled.";
    }

    [RelayCommand]
    private async Task StartCitationInvestigationAsync()
    {
        var active = _workspaceContext.Current;
        var target = CitationFinderTargetReference;
        if (_citationFinderService is null || active is null || target is null) return;

        CancelCitationFinderInternal();
        var cts = new CancellationTokenSource();
        _citationFinderCts = cts;
        var version = Interlocked.Increment(ref _citationFinderRequestVersion);
        var targetId = target.Id;

        IsCitationFinderBusy = true;
        CitationFinderStatusText = SelectedFinderMode == CitationInvestigationMode.StandardVerification
            ? $"Running deterministic scholarly verification (0 AI credits) for \"{target.Title}\"..."
            : $"Running {SelectedFinderMode} with scholarly registry verification for \"{target.Title}\"...";

        try
        {
            var result = await _citationFinderService.InvestigateReferenceAsync(
                new CitationInvestigationRequest(
                    active.Id,
                    targetId,
                    SelectedFinderMode,
                    string.IsNullOrWhiteSpace(CitationFinderUserHint) ? null : CitationFinderUserHint.Trim(),
                    ActiveCitationStyle),
                cts.Token);

            // Reject stale responses if reference changed or a newer request started
            if (version != Volatile.Read(ref _citationFinderRequestVersion) || CitationFinderTargetReference?.Id != targetId)
            {
                return;
            }

            BindInvestigationResult(result);
        }
        catch (OperationCanceledException)
        {
            CitationFinderStatusText = "Investigation cancelled.";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AI Citation Finder failed for reference {ReferenceId}", targetId);
            CitationFinderStatusText = $"Investigation failed: {ex.Message}";
            _notifications.ShowWarning("Citation investigation failed", ex.Message);
        }
        finally
        {
            if (version == Volatile.Read(ref _citationFinderRequestVersion))
            {
                IsCitationFinderBusy = false;
            }
        }
    }

    [RelayCommand]
    private async Task SelectFinderCandidateForProposalAsync(ScholarlyEvidenceCandidateDto? candidate)
    {
        var active = _workspaceContext.Current;
        var target = CitationFinderTargetReference;
        if (_citationFinderService is null || active is null || target is null || candidate is null) return;

        try
        {
            var proposal = await _reconciliationService.BuildScholarlyCandidateReviewProposalAsync(
                active.Id, target.Id, candidate.Candidate);

            ActiveFinderProposal = proposal;
            FinderFieldDiffs.Clear();
            foreach (var diff in proposal.FieldDiffs)
            {
                FinderFieldDiffs.Add(new SelectableMetadataFieldDiffItem(diff));
            }

            RefreshFinderCitationPreviews(target, proposal);
            CitationFinderStatusText = $"Loaded proposal from {candidate.ProviderName}: \"{candidate.Candidate.Title}\". Review fields before applying.";
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not load candidate proposal", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ApplyCitationFinderProposalAsync()
    {
        var active = _workspaceContext.Current;
        var target = CitationFinderTargetReference;
        var proposal = ActiveFinderProposal;
        if (_citationFinderService is null || active is null || target is null || proposal is null) return;
        if (HasPendingReferenceEditorChanges)
        {
            _notifications.ShowWarning("Reference form has unsaved edits", "Save or discard the form edits before applying the Citation Finder correction.");
            return;
        }

        var selectedValues = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<ReferenceAuthorInput>? selectedAuthors = null;

        foreach (var item in FinderFieldDiffs.Where(d => d.IsSelected))
        {
            if (string.Equals(item.Diff.FieldName, "authors", StringComparison.OrdinalIgnoreCase))
            {
                selectedAuthors = proposal.ProposedAuthors;
            }
            else
            {
                selectedValues[item.Diff.FieldName] = item.Diff.ProposedValue;
            }
        }

        if (selectedValues.Count == 0 && selectedAuthors is null)
        {
            _notifications.ShowWarning("No fields selected", "Select at least one metadata field to apply.");
            return;
        }

        WorkspaceReferenceDto? persisted = null;
        try
        {
            string? Proposed(string field) => proposal.FieldDiffs.FirstOrDefault(diff =>
                diff.FieldName.Equals(field, StringComparison.OrdinalIgnoreCase))?.ProposedValue;
            var evidence = new BibliographicIdentitySnapshot(Proposed("title") ?? target.Title,
                proposal.ProposedAuthors ?? target.Authors.Select(a => new ReferenceAuthorInput(a.DisplayName, a.FamilyName,
                    a.GivenName, a.IsOrganization, a.IsEditor)).ToArray(),
                int.TryParse(Proposed("year"), out var year) ? year : target.PublicationYear,
                Proposed("journalOrConference") ?? target.JournalOrConference, Proposed("publisher") ?? target.Publisher,
                Proposed("doi") ?? target.Doi, target.SourceType);
            persisted = await _citationFinderService.ApplyInvestigationProposalAsync(new ApplyMetadataReviewRequest(
                active.Id, target.Id, proposal.ExpectedConcurrencyVersion, selectedValues, selectedAuthors,
                MetadataFieldOrigin.ScholarlyProvider, true, CitationFinderAllowReplaceProtected,
                OperationId: proposal.ProposalId, EvidenceProvider: proposal.ProposalSourceLabel, EvidenceIdentity: evidence));
            if (_workspaceContext.Current?.Id != active.Id) return;
            CitationFinderTargetReference = persisted;
            ActiveFinderProposal = null;
            FinderFieldDiffs.Clear();
            RefreshFinderCitationPreviews(persisted, null);
            var previous = References.FirstOrDefault(r => r.Id == persisted.Id);
            if (previous is not null) References[References.IndexOf(previous)] = persisted;
            SelectedReference = persisted;
            var report = await _citationService.BuildBibliographyReportAsync(active.Id);
            if (_workspaceContext.Current?.Id != active.Id) return;
            FormattedBibliographyText = report.FormattedBibliographyText;
            var fieldCount = selectedValues.Count + (selectedAuthors is null ? 0 : 1);
            CitationFinderStatusText = $"Reference saved. {fieldCount} selected field(s) approved. Citation previews and bibliography refreshed.";
            if (persisted.MetadataRefreshPending)
                _notifications.ShowWarning("Reference saved", "The correction is saved. Reopen affected views to retry a pending refresh.");
            else _notifications.ShowSuccess("Reference updated", CitationFinderStatusText);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Citation correction or dependent refresh failed");
            if (persisted is not null || ex is ReferenceMetadataSavedRefreshException)
            {
                CitationFinderStatusText = "Reference saved. A view could not refresh; reopen the reference to retry.";
                _notifications.ShowWarning("Reference saved; refresh pending", CitationFinderStatusText);
            }
            else
            {
                CitationFinderStatusText = "The correction was not saved. Refresh the proposal, check protected fields and publication identity, then try again.";
                _notifications.ShowWarning("Correction not saved", CitationFinderStatusText);
            }
        }
    }

    [RelayCommand]
    private async Task StartBatchCitationInvestigationAsync()
    {
        var active = _workspaceContext.Current;
        if (_citationFinderService is null || active is null) return;

        CancelCitationFinderInternal();
        var cts = new CancellationTokenSource();
        _citationFinderCts = cts;
        var version = Interlocked.Increment(ref _citationFinderRequestVersion);

        IsCitationFinderBusy = true;
        CitationFinderTabIndex = 3; // Batch Queue tab
        BatchInvestigationItems.Clear();
        BatchProgressSummary = "Starting batch citation investigation (changes are never auto-applied)...";

        var progress = new Progress<BatchCitationInvestigationProgressDto>(p =>
        {
            BatchProgressSummary = $"{p.CompletedCount}/{p.TotalCount} — {p.StatusMessage}";
        });

        try
        {
            var batch = await _citationFinderService.InvestigateBatchAsync(
                active.Id,
                SelectedBatchScope,
                SelectedFinderMode,
                selectedReferenceIds: null,
                progress: progress,
                ct: cts.Token);

            if (version != Volatile.Read(ref _citationFinderRequestVersion)) return;

            BatchInvestigationItems.Clear();
            foreach (var item in batch.Items)
            {
                BatchInvestigationItems.Add(item);
            }

            BatchProgressSummary = $"Evaluated {batch.TotalEvaluated} reference(s): {batch.CorroboratedCount} corroborated, {batch.ReviewRequiredCount} review required, {batch.ConflictCount} conflict(s), {batch.UnresolvedCount} unresolved" +
                (batch.WasCancelled ? " (cancelled)." : ".");
        }
        catch (OperationCanceledException)
        {
            BatchProgressSummary = "Batch investigation cancelled.";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Batch citation investigation failed");
            BatchProgressSummary = $"Batch investigation failed: {ex.Message}";
        }
        finally
        {
            if (version == Volatile.Read(ref _citationFinderRequestVersion))
            {
                IsCitationFinderBusy = false;
            }
        }
    }

    [RelayCommand]
    private void InspectBatchInvestigationItem(BatchCitationInvestigationItemDto? item)
    {
        if (item is null) return;
        var target = References.FirstOrDefault(r => r.Id == item.ReferenceId);
        if (target is not null)
        {
            CitationFinderTargetReference = target;
            SelectedReference = target;
        }
        BindInvestigationResult(item.Result);
        CitationFinderTabIndex = 0;
    }

    [RelayCommand]
    private void CopyFinderBibTeX()
    {
        if (string.IsNullOrWhiteSpace(FinderBibTeXPreview)) return;
        Clipboard.SetText(FinderBibTeXPreview);
        _notifications.ShowSuccess("Copied BibTeX", "Verified BibTeX entry copied to clipboard.");
    }

    [RelayCommand]
    private void CopyFinderRis()
    {
        if (string.IsNullOrWhiteSpace(FinderRisPreview)) return;
        Clipboard.SetText(FinderRisPreview);
        _notifications.ShowSuccess("Copied RIS", "Verified RIS entry copied to clipboard.");
    }

    [RelayCommand]
    private void CopyFinderFormattedCitation()
    {
        if (string.IsNullOrWhiteSpace(FinderFormattedCitationPreview)) return;
        Clipboard.SetText(FinderFormattedCitationPreview);
        _notifications.ShowSuccess("Copied citation", "Formatted citation copied to clipboard.");
    }

    private void BindInvestigationResult(CitationInvestigationResultDto result)
    {
        ActiveInvestigationResult = result;
        ActiveFinderProposal = result.RecommendedProposal;

        FinderEvidenceCandidates.Clear();
        foreach (var cand in result.EvidenceCandidates)
        {
            FinderEvidenceCandidates.Add(cand);
        }

        FinderFieldDiffs.Clear();
        if (result.RecommendedProposal is not null)
        {
            foreach (var diff in result.RecommendedProposal.FieldDiffs)
            {
                FinderFieldDiffs.Add(new SelectableMetadataFieldDiffItem(diff));
            }
        }

        FinderDiscrepancyNotes.Clear();
        foreach (var note in result.DiscrepancyNotes)
        {
            FinderDiscrepancyNotes.Add(note);
        }

        FinderDiagnostics.Clear();
        foreach (var d in result.Diagnostics)
        {
            FinderDiagnostics.Add(d);
        }

        FinderFormattedCitationPreview = result.FormattedCitationPreview;
        FinderBibTeXPreview = result.BibTeXPreview;
        FinderRisPreview = result.RisPreview;

        CitationFinderAiUsageSummary = result.UsedAi
            ? $"AI-assisted ({result.AiModelUsed ?? "configured model"}): {result.AiInputTokens} input + {result.AiOutputTokens} output tokens."
            : "Deterministic verification only (0 AI tokens consumed).";

        CitationFinderStatusText = result.ExistingDoiConflict
            ? $"DOI CONFLICT DETECTED — {result.ClassificationLabel}. Review evidence carefully before applying."
            : $"{result.ClassificationLabel} — {result.EvidenceCandidates.Count} scholarly evidence candidate(s) evaluated.";
    }

    private void RefreshFinderCitationPreviews(WorkspaceReferenceDto target, MetadataReviewProposalDto? proposal)
    {
        if (_citationFinderService is null) return;
        FinderBibTeXPreview = _citationFinderService.GenerateBibTeXPreview(target, proposal);
        FinderRisPreview = _citationFinderService.GenerateRisPreview(target, proposal);

        if (proposal is null)
        {
            FinderFormattedCitationPreview = _formattingEngine.FormatBibliographyEntry(ActiveCitationStyle, target);
            return;
        }

        string? ProposedField(string name) => proposal.FieldDiffs
            .FirstOrDefault(d => string.Equals(d.FieldName, name, StringComparison.OrdinalIgnoreCase))?.ProposedValue;

        var proposedYear = int.TryParse(ProposedField("Year") ?? ProposedField("PublicationYear"), out var yr) ? yr : target.PublicationYear;
        var proposedAuthors = proposal.ProposedAuthors is { Count: > 0 }
            ? proposal.ProposedAuthors.Select((a, idx) => new ReferenceAuthorDto(
                Guid.Empty, a.DisplayName, a.FamilyName, a.GivenName, a.IsOrganization, a.IsEditor, idx)).ToList()
            : target.Authors;

        var previewRef = target with
        {
            Title = ProposedField("Title") ?? target.Title,
            Authors = proposedAuthors,
            PublicationYear = proposedYear,
            JournalOrConference = ProposedField("Journal") ?? ProposedField("JournalOrConference") ?? ProposedField("Conference") ?? target.JournalOrConference,
            Publisher = ProposedField("Publisher") ?? target.Publisher,
            Volume = ProposedField("Volume") ?? target.Volume,
            Issue = ProposedField("Issue") ?? target.Issue,
            PageRange = ProposedField("Pages") ?? ProposedField("PageRange") ?? target.PageRange,
            ArticleNumber = ProposedField("articleNumber") ?? target.ArticleNumber,
            Doi = ProposedField("DOI") ?? ProposedField("Doi") ?? target.Doi,
            Url = ProposedField("URL") ?? ProposedField("Url") ?? target.Url,
            CitationKey = ProposedField("CitationKey") ?? target.CitationKey
        };
        FinderFormattedCitationPreview = _formattingEngine.FormatBibliographyEntry(ActiveCitationStyle, previewRef);
    }

    private void CancelCitationFinderInternal()
    {
        if (_citationFinderCts is not null)
        {
            try { _citationFinderCts.Cancel(); } catch { /* ignore */ }
            _citationFinderCts.Dispose();
            _citationFinderCts = null;
        }
    }
}
