using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Citations;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class ExportDocumentsViewModel
{
    private readonly ReferenceMetadataChanges? _metadataChanges;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> _metadataRefreshRevisions = new();
    public event EventHandler<IReadOnlyList<string>>? EditorBibliographyRefreshed;

    private void OnReferenceMetadataChanged(object? sender, ReferenceMetadataChanged change)
    {
        if (_disposed || _workspaceContext.Current?.Id != change.WorkspaceId || _currentUser.ResearcherId != change.ResearcherId) return;
        _metadataRefreshRevisions.AddOrUpdate(change.ReferenceId, change.Revision, (_, previous) => Math.Max(previous, change.Revision));
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
            _ = dispatcher.BeginInvoke(new Action(() => _ = RefreshReferenceMetadataAsync(change)));
        else _ = RefreshReferenceMetadataAsync(change);
    }

    private async Task RefreshReferenceMetadataAsync(ReferenceMetadataChanged change)
    {
        if (_citationService is null || _referenceLibrary is null) return;
        try
        {
            var updated = await _referenceLibrary.GetByIdAsync(change.WorkspaceId, change.ReferenceId);
            var snapshot = await _citationService.BuildRefreshSnapshotAsync(change.WorkspaceId);
            if (_disposed || updated is null || updated.MetadataRevision < _metadataRefreshRevisions.GetValueOrDefault(change.ReferenceId)
                || _workspaceContext.Current?.Id != change.WorkspaceId
                || _currentUser.ResearcherId != change.ResearcherId) return;
            var wasSelected = SelectedCitationReference?.Id == updated.Id;
            foreach (var collection in new[] { WorkspaceReferences, FilteredCitationReferences, AvailableRepairReferences })
            {
                var previous = collection.FirstOrDefault(r => r.Id == updated.Id);
                if (previous is not null) collection[collection.IndexOf(previous)] = updated;
            }
            if (wasSelected) SelectedCitationReference = updated;
            EditorCitationLabelsRefreshed?.Invoke(this, snapshot.Anchors.ToDictionary(a => a.Id, a => a.FormattedInTextLabel));
            EditorBibliographyRefreshed?.Invoke(this, snapshot.Bibliography.CitedReferences.Select(r => r.FormattedEntry).ToArray());
            CurrentSnapshot = null;
            PreviewPages.Clear();
            SelectedPreviewPage = null;
            PreviewPageRenderedText = "References were updated. Compile & Preview to refresh the paginated document.";
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Could not refresh corrected reference metadata in document editors"); }
    }
}
