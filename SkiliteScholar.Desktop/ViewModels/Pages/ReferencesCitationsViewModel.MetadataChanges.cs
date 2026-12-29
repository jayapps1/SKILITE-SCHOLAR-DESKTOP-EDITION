using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Citations;
using Microsoft.Extensions.Logging;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class ReferencesCitationsViewModel
{
    [ObservableProperty] public partial string CitationInventorySummaryText { get; set; } = "Citation inventory not loaded.";
    public ObservableCollection<ReferenceMetadataRevisionDto> MetadataHistory { get; } = [];
    [ObservableProperty] public partial ReferenceMetadataRevisionDto? SelectedMetadataHistory { get; set; }
    [ObservableProperty] public partial string MetadataHistoryComparison { get; set; } = "Select a revision to compare its values.";

    partial void OnSelectedMetadataHistoryChanged(ReferenceMetadataRevisionDto? value)
    {
        MetadataHistoryComparison = value is null ? "Select a revision to compare its values." : string.Join("\n\n",
            value.CurrentValues.Keys.Where(key => value.PreviousValues[key] != value.CurrentValues[key]).Select(key =>
            {
                string Display(string? text)
                {
                    if (key == "authors" && text is not null)
                        return string.Join(", ", System.Text.Json.JsonSerializer.Deserialize<ReferenceAuthorInput[]>(text,
                            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))?.Select(a => a.DisplayName) ?? []);
                    return string.IsNullOrWhiteSpace(text) ? "(empty)" : text;
                }
                var label = key switch { "journalOrConference" => "Journal or conference", "pageRange" => "Pages", "doi" => "DOI", _ => key };
                return $"{label}\nPrevious: {Display(value.PreviousValues[key])}\nSaved: {Display(value.CurrentValues[key])}";
            }));
    }

    [ObservableProperty] public partial string MetadataHistoryStatus { get; set; } = "Open a reference to review its metadata history.";

    [RelayCommand]
    private async Task LoadMetadataHistoryAsync()
    {
        var workspace = _workspaceContext.Current;
        var reference = CitationFinderTargetReference ?? SelectedReference;
        if (workspace is null || reference is null) return;
        try
        {
            var history = await _reconciliationService.GetMetadataHistoryAsync(workspace.Id, reference.Id);
            var inventory = await _citationService.GetInventorySummaryAsync(workspace.Id, includeHistoricalSnapshots: true);
            if (_workspaceContext.Current?.Id != workspace.Id) return;
            CitationInventorySummaryText = inventory.SummaryText;
            MetadataHistory.Clear();
            foreach (var item in history) MetadataHistory.Add(item);
            SelectedMetadataHistory = history.FirstOrDefault();
            MetadataHistoryStatus = $"{history.Count} saved metadata revision(s) for {reference.Title}. Current revision: {reference.MetadataRevision}.";
            CitationFinderTabIndex = 4;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load reference metadata history");
            MetadataHistoryStatus = "Metadata history could not be loaded. Reopen this reference and try again.";
        }
    }

    [RelayCommand]
    private async Task RestoreMetadataRevisionAsync()
    {
        var workspace = _workspaceContext.Current;
        var revision = SelectedMetadataHistory;
        var reference = CitationFinderTargetReference ?? SelectedReference;
        if (workspace is null || revision is null || reference?.Id != revision.ReferenceId) return;
        var fields = revision.CurrentValues.Keys.Where(key => revision.PreviousValues[key] != revision.CurrentValues[key]).ToArray();
        if (!await _dialogService.ConfirmAsync("Restore previous metadata values?",
            $"Restore {fields.Length} changed field(s) on this reference? This creates a new revision and preserves citation connections.\n\n{MetadataHistoryComparison}",
            confirmText: "Restore metadata", cancelText: "Cancel")) return;
        try
        {
            var updated = await _reconciliationService.RollbackMetadataRevisionAsync(workspace.Id, reference.Id,
                revision.Id, reference.MetadataRevision);
            if (_workspaceContext.Current?.Id != workspace.Id) return;
            CitationFinderTargetReference = updated;
            SelectedReference = updated;
            ActiveFinderProposal = null;
            FinderFieldDiffs.Clear();
            RefreshFinderCitationPreviews(updated, null);
            await LoadMetadataHistoryAsync();
            _notifications.ShowSuccess("Previous metadata restored", "A new metadata revision was saved. Existing citation connections were preserved.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Metadata rollback failed");
            _notifications.ShowWarning("Metadata was not restored", "The reference may have changed. Reload its current values and compare them before trying again.");
        }
    }

    private readonly ReferenceMetadataChanges? _metadataChanges;
    private readonly ReferenceReviewNavigation? _referenceReviewNavigation;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> _metadataRefreshRevisions = new();

    private async Task OpenRequestedReferenceReviewAsync()
    {
        var workspaceId = _workspaceContext.Current?.Id;
        if (!workspaceId.HasValue) return;
        var requested = _referenceReviewNavigation?.Take(workspaceId.Value);
        if (requested is null) return;
        try
        {
            var reference = await _referenceLibrary.GetByIdAsync(workspaceId.Value, requested.ReferenceId);
            if (reference is null || _workspaceContext.Current?.Id != workspaceId) return;
            if (!References.Any(item => item.Id == reference.Id)) References.Add(reference);
            SelectedReference = reference;
            if (requested.OpenCitationFinder) OpenCitationFinder(reference);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not open requested reference review");
            _notifications.ShowWarning("Reference could not be opened", "The reference is unavailable in this workspace. Refresh the library and try again.");
        }
    }

    private void OnReferenceMetadataChanged(object? sender, ReferenceMetadataChanged change)
    {
        if (_disposed || _workspaceContext.Current?.Id != change.WorkspaceId) return;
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
            var reference = await _referenceLibrary.GetByIdAsync(change.WorkspaceId, change.ReferenceId);
            if (_disposed || reference is null || reference.MetadataRevision < _metadataRefreshRevisions.GetValueOrDefault(change.ReferenceId)
                || _workspaceContext.Current?.Id != change.WorkspaceId) return;
            var previous = References.FirstOrDefault(r => r.Id == reference.Id);
            var wasSelected = SelectedReference?.Id == reference.Id;
            var pendingForm = wasSelected && HasPendingReferenceEditorChanges;
            if (previous is not null && !pendingForm) References[References.IndexOf(previous)] = reference;
            if (wasSelected && !pendingForm) SelectedReference = reference;
            if (pendingForm) EditorModeBanner = "This reference changed in another view. Your form edits are preserved; reload before saving.";
            if (CitationFinderTargetReference?.Id == reference.Id && ActiveFinderProposal is null)
            {
                CitationFinderTargetReference = reference;
                RefreshFinderCitationPreviews(reference, null);
            }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Could not refresh corrected reference details"); }
    }
}
