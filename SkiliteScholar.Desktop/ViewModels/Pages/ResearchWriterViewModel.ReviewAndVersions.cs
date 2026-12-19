using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Writer;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

/// <summary>
/// Phase 7C Document Version History, Manuscript Review &amp; Research Traceability integration
/// for ResearchWriterViewModel.
/// </summary>
public sealed partial class ResearchWriterViewModel
{
    public ObservableCollection<DocumentVersionSummaryDto> DocumentVersions { get; } = [];
    public ObservableCollection<VersionDiffLineDto> ActiveVersionDiffLines { get; } = [];
    public ObservableCollection<ManuscriptReviewFindingDto> ReviewFindings { get; } = [];
    public ObservableCollection<TraceabilityLinkDto> TraceabilityLinks { get; } = [];

    [ObservableProperty] public partial string NewCheckpointLabel { get; set; } = string.Empty;
    [ObservableProperty] public partial DocumentVersionSummaryDto? SelectedVersion { get; set; }
    [ObservableProperty] public partial string VersionComparisonSummary { get; set; } = string.Empty;
    [ObservableProperty] public partial string ReviewSummaryText { get; set; } = "Run an offline or AI manuscript review to inspect issues.";
    [ObservableProperty] public partial bool IsRunningReview { get; set; }

    [RelayCommand]
    private void OpenReviewTab()
    {
        IsRightPanelExpanded = true;
        RightPanelSelectedTabIndex = 3;
    }

    [RelayCommand]
    private void OpenVersionHistoryTab()
    {
        IsRightPanelExpanded = true;
        RightPanelSelectedTabIndex = 4;
    }

    private async Task LoadReviewAndVersionsAsync(Guid workspaceId)
    {
        try
        {
            var versions = await _versionService.ListVersionsAsync(workspaceId, SelectedSectionId);
            DocumentVersions.Clear();
            foreach (var v in versions) DocumentVersions.Add(v);

            var findings = await _reviewService.ListFindingsAsync(workspaceId, includeResolvedAndDismissed: false);
            ReviewFindings.Clear();
            foreach (var f in findings) ReviewFindings.Add(f);
            ReviewSummaryText = findings.Count == 0
                ? "No open manuscript review issues."
                : $"{findings.Count} open issue(s): {findings.Count(f => f.Severity == ReviewSeverity.Error)} error(s), {findings.Count(f => f.Severity == ReviewSeverity.Warning)} warning(s).";

            var links = await _traceabilityService.ListMatrixAsync(workspaceId);
            TraceabilityLinks.Clear();
            foreach (var l in links) TraceabilityLinks.Add(l);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not load version history or review findings.");
        }
    }

    [RelayCommand]
    private async Task CreateManualSectionCheckpointAsync()
    {
        if (IsReadOnly || _workspaceContext.Current is null || !SelectedSectionId.HasValue) return;
        await FlushPendingSaveAsync();
        try
        {
            var label = string.IsNullOrWhiteSpace(NewCheckpointLabel)
                ? $"Checkpoint — {SelectedSectionHeading} ({DateTime.Now:HH:mm})"
                : NewCheckpointLabel.Trim();
            await _versionService.CreateCheckpointAsync(new CreateDocumentVersionRequest(
                _workspaceContext.Current.Id, SelectedSectionId.Value, DocumentVersionScope.Section,
                DocumentVersionReason.ManualCheckpoint, label, IsProtected: true));
            NewCheckpointLabel = string.Empty;
            await LoadReviewAndVersionsAsync(_workspaceContext.Current.Id);
            _notifications.ShowSuccess("Checkpoint saved", $"Created protected section checkpoint \"{label}\".");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not create checkpoint", ex.Message);
        }
    }

    [RelayCommand]
    private async Task CreateFullDocumentCheckpointAsync()
    {
        if (IsReadOnly || _workspaceContext.Current is null) return;
        await FlushPendingSaveAsync();
        try
        {
            var label = string.IsNullOrWhiteSpace(NewCheckpointLabel)
                ? $"Full Manuscript Checkpoint ({DateTime.Now:yyyy-MM-dd HH:mm})"
                : NewCheckpointLabel.Trim();
            await _versionService.CreateCheckpointAsync(new CreateDocumentVersionRequest(
                _workspaceContext.Current.Id, null, DocumentVersionScope.FullDocument,
                DocumentVersionReason.ManualCheckpoint, label, IsProtected: true));
            NewCheckpointLabel = string.Empty;
            await LoadReviewAndVersionsAsync(_workspaceContext.Current.Id);
            _notifications.ShowSuccess("Manuscript checkpoint saved", $"Created protected full-document checkpoint \"{label}\".");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Could not create checkpoint", ex.Message);
        }
    }

    [RelayCommand]
    private async Task CompareSelectedVersionAsync(DocumentVersionSummaryDto? version)
    {
        var target = version ?? SelectedVersion;
        if (target is null || _workspaceContext.Current is null) return;
        SelectedVersion = target;
        try
        {
            var cmp = await _versionService.CompareWithCurrentAsync(_workspaceContext.Current.Id, target.Id);
            VersionComparisonSummary = $"\"{cmp.VersionLabel}\": {cmp.VersionWordCount:N0}w vs Current {cmp.CurrentWordCount:N0}w (+{cmp.AddedLinesCount} / -{cmp.RemovedLinesCount} lines)";
            ActiveVersionDiffLines.Clear();
            foreach (var line in cmp.DiffLines.Take(80)) ActiveVersionDiffLines.Add(line);
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Comparison failed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task RestoreSelectedVersionAsync(DocumentVersionSummaryDto? version)
    {
        var target = version ?? SelectedVersion;
        if (IsReadOnly || target is null || _workspaceContext.Current is null) return;

        var ok = await _dialogService.ConfirmAsync(
            "Restore previous version?",
            $"Restore \"{target.Label}\"? An automatic pre-restore backup checkpoint will be captured first, and all intervening version history will be preserved.",
            "Restore Version",
            "Cancel");
        if (!ok) return;

        try
        {
            var res = target.Scope == DocumentVersionScope.FullDocument
                ? await _versionService.RestoreDocumentVersionAsync(_workspaceContext.Current.Id, target.Id)
                : await _versionService.RestoreSectionVersionAsync(_workspaceContext.Current.Id, target.Id);

            await LoadWorkspaceDocumentAsync();
            var warnNote = res.UnresolvedHistoricalCitationsCount > 0
                ? $" ({res.UnresolvedHistoricalCitationsCount} unresolved historical citation(s) preserved for review)."
                : string.Empty;
            _notifications.ShowSuccess("Version restored", $"Restored \"{target.Label}\"{warnNote}");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Restore failed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task RunOfflineManuscriptReviewAsync()
    {
        if (_workspaceContext.Current is null) return;
        await FlushPendingSaveAsync();
        IsRunningReview = true;
        try
        {
            var summary = await _reviewService.RunOfflineReviewAsync(_workspaceContext.Current.Id, ManuscriptReviewScope.FullManuscript);
            ReviewFindings.Clear();
            foreach (var f in summary.Findings.Where(x => x.Status is ReviewFindingStatus.Open or ReviewFindingStatus.Outdated))
            {
                ReviewFindings.Add(f);
            }
            ReviewSummaryText = $"Offline review: {summary.ErrorCount} error(s) · {summary.WarningCount} warning(s) · {summary.InfoCount} info (0 AI credits).";
            _notifications.ShowSuccess("Offline review complete", ReviewSummaryText);
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Review failed", ex.Message);
        }
        finally
        {
            IsRunningReview = false;
        }
    }

    [RelayCommand]
    private async Task RunAiManuscriptReviewAsync()
    {
        if (!CanUseSavedAiDrafts || IsReadOnly || _workspaceContext.Current is null) return;
        await FlushPendingSaveAsync();
        IsRunningReview = true;
        try
        {
            var summary = await _reviewService.RunAiReviewAsync(new RunAiManuscriptReviewRequest(
                _workspaceContext.Current.Id,
                SelectedSectionId,
                SelectedSectionId.HasValue ? ManuscriptReviewScope.Section : ManuscriptReviewScope.FullManuscript,
                AuthorizeExternalTransmission,
                SelectedProviderProfile?.Id,
                string.IsNullOrWhiteSpace(ModelOverrideInput) ? null : ModelOverrideInput.Trim()));

            ReviewFindings.Clear();
            foreach (var f in summary.Findings.Where(x => x.Status is ReviewFindingStatus.Open or ReviewFindingStatus.Outdated))
            {
                ReviewFindings.Add(f);
            }
            ReviewSummaryText = $"AI recommendations added — {summary.OpenCount} open finding(s) to review manually.";
            _notifications.ShowSuccess("AI review complete", "Non-destructive AI recommendations added to the Review panel.");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("AI review failed", ex.Message);
        }
        finally
        {
            IsRunningReview = false;
        }
    }

    [RelayCommand]
    private async Task NavigateToFindingSectionAsync(ManuscriptReviewFindingDto? finding)
    {
        if (finding?.SectionId is null || _workspaceContext.Current is null) return;
        await FlushPendingSaveAsync();
        await LoadSectionInternalAsync(_workspaceContext.Current.Id, finding.SectionId.Value);
    }

    [RelayCommand]
    private async Task ResolveReviewFindingAsync(ManuscriptReviewFindingDto? finding)
    {
        if (finding is null || _workspaceContext.Current is null || IsReadOnly) return;
        await _reviewService.MarkFindingResolvedAsync(_workspaceContext.Current.Id, finding.Id);
        await LoadReviewAndVersionsAsync(_workspaceContext.Current.Id);
    }

    [RelayCommand]
    private async Task DismissReviewFindingAsync(ManuscriptReviewFindingDto? finding)
    {
        if (finding is null || _workspaceContext.Current is null || IsReadOnly) return;
        await _reviewService.DismissFindingAsync(_workspaceContext.Current.Id, finding.Id, "Dismissed by researcher after manual review.");
        await LoadReviewAndVersionsAsync(_workspaceContext.Current.Id);
    }
}
