using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Citations;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class SourcesEvidenceViewModel
{
    private readonly ReferenceMetadataChanges? _metadataChanges;
    private bool _metadataSubscriptionDisposed;
    private bool _isRefreshingMetadata;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, int> _metadataRefreshRevisions = new();

    private void OnReferenceMetadataChanged(object? sender, ReferenceMetadataChanged change)
    {
        if (_metadataSubscriptionDisposed || _loadedWorkspaceId != change.WorkspaceId || _workspaceContext.Current?.Id != change.WorkspaceId
            || (_workspaceContext.Current.OwnerResearcherId != Guid.Empty && _workspaceContext.Current.OwnerResearcherId != change.ResearcherId)) return;
        _metadataRefreshRevisions.AddOrUpdate(change.ReferenceId, change.Revision, (_, previous) => Math.Max(previous, change.Revision));
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
            _ = dispatcher.BeginInvoke(new Action(() => _ = RefreshCorrectedSourceAsync(change)));
        else _ = RefreshCorrectedSourceAsync(change);
    }

    private async Task RefreshCorrectedSourceAsync(ReferenceMetadataChanged change)
    {
        if (_referenceLibrary is null) return;
        try
        {
            // A metadata-only correction must not reload the document's extracted text, chunks or attachments.
            var reference = await _referenceLibrary.GetByIdAsync(change.WorkspaceId, change.ReferenceId);
            if (_metadataSubscriptionDisposed || reference is null || _loadedWorkspaceId != change.WorkspaceId
                || _workspaceContext.Current?.Id != change.WorkspaceId
                || reference.MetadataRevision < _metadataRefreshRevisions.GetValueOrDefault(change.ReferenceId)) return;
            if (SelectedSourceSummary?.Id == reference.Id && IsEditingSourceMetadata) return;
            var wasSelected = SelectedSourceSummary?.Id == reference.Id;
            var previous = Sources.FirstOrDefault(source => source.Id == reference.Id);
            if (previous is null) return;
            var updated = previous with { Title = reference.Title, AuthorsDisplay = reference.AuthorsDisplay,
                PublicationYear = reference.PublicationYear, JournalOrConference = reference.JournalOrConference,
                Doi = reference.Doi, UpdatedUtc = reference.UpdatedUtc, MetadataProvenance = reference.MetadataProvenance };
            _isRefreshingMetadata = true;
            try
            {
                Sources[Sources.IndexOf(previous)] = updated;
                if (wasSelected)
                {
                    SelectedSourceSummary = updated;
                    if (SelectedSourceDetail is { } detail && detail.Id == reference.Id)
                        ApplySourceDetail(detail with { Title = reference.Title, PublicationYear = reference.PublicationYear,
                            PublicationDate = reference.PublicationDate, SourceType = reference.SourceType,
                            JournalOrConference = reference.JournalOrConference, Publisher = reference.Publisher,
                            Edition = reference.Edition, Volume = reference.Volume, Issue = reference.Issue,
                            PageRange = reference.PageRange, Doi = reference.Doi, Isbn = reference.Isbn, Issn = reference.Issn,
                            Url = reference.Url, Abstract = reference.Abstract, Keywords = reference.Keywords,
                            Language = reference.Language, Institution = reference.Institution, AccessDate = reference.AccessDate,
                            MetadataProvenance = reference.MetadataProvenance, UpdatedUtc = reference.UpdatedUtc,
                            ConcurrencyVersion = reference.MetadataRevision,
                            Authors = reference.Authors.Select(author => new SkiliteScholar.Application.Sources.AcademicAuthorDto(author.Id,
                                author.DisplayName, author.FamilyName, author.GivenName, author.IsOrganization, author.DisplayOrder, author.IsEditor)).ToArray() });
                }
            }
            finally { _isRefreshingMetadata = false; }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Could not refresh corrected publication in Research Library"); }
    }

    public void Dispose()
    {
        if (_metadataSubscriptionDisposed) return;
        _metadataSubscriptionDisposed = true;
        if (_metadataChanges is not null) _metadataChanges.Changed -= OnReferenceMetadataChanged;
        _workspaceContext.Changed -= OnWorkspaceContextChanged;
        _importCts?.Cancel();
        _indexingCts?.Cancel();
    }
}
