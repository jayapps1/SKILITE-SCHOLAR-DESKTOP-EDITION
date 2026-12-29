using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.Workspaces;

namespace SkiliteScholar.Infrastructure.Questionnaires;

public sealed partial class GoogleFormsAndSheetsService
{
    /// <summary>Pages metadata separately from private raw content; viewing local evidence requires no live Google access.</summary>
    public async Task<GoogleResponseReviewPageDto> ListResponseReviewRecordsAsync(Guid workspaceId, Guid publicationId, int page = 0,
        bool includeHistorical = false, CancellationToken cancellationToken = default)
    {
        if (page < 0 || page > 1_000_000) throw new ArgumentOutOfRangeException(nameof(page));
        var actor = await AuthorizeCollectionOwnerAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var p = await db.GoogleQuestionnairePublications.AsNoTracking().SingleOrDefaultAsync(p => p.Id == publicationId && p.WorkspaceId == workspaceId
            && p.ResearcherId == actor, cancellationToken).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
        var query = db.GoogleResponseRevisions.AsNoTracking().Where(r => r.ResearcherId == actor && r.WorkspaceId == workspaceId
            && r.QuestionnaireId == p.QuestionnaireId && r.SourceResourceId == p.ExternalFormId && r.RespondentId == null);
        if (!includeHistorical) query = query.Where(r => r.ExternalResponseId == null || !db.QuestionnaireRespondents.Any(row => row.QuestionnaireId == p.QuestionnaireId
            && row.ExternalSourceResourceId == p.ExternalFormId && row.ExternalResponseId == r.ExternalResponseId));
        var records = await query.OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Skip(checked(page * 50)).Take(51)
            .Select(r => new GoogleResponseReviewRecordDto(r.Id, r.ExternalResponseId, r.CreatedUtc, r.Reason)).ToListAsync(cancellationToken).ConfigureAwait(false);
        CheckCollectionActor(actor);
        return new(page, records.Take(50).ToArray(), records.Count > 50);
    }

    public async Task<GooglePrivateResponseReviewDto> GetPrivateResponseReviewAsync(Guid workspaceId, Guid publicationId, Guid reviewId,
        CancellationToken cancellationToken = default)
    {
        var actor = await AuthorizeCollectionOwnerAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var p = await db.GoogleQuestionnairePublications.AsNoTracking().SingleOrDefaultAsync(p => p.Id == publicationId && p.WorkspaceId == workspaceId
            && p.ResearcherId == actor, cancellationToken).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
        var payload = await db.GoogleResponseRevisions.AsNoTracking().Where(r => r.Id == reviewId && r.ResearcherId == actor && r.WorkspaceId == workspaceId
            && r.QuestionnaireId == p.QuestionnaireId && r.SourceResourceId == p.ExternalFormId && r.RespondentId == null)
            .Select(r => r.SnapshotJson).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
        CheckCollectionActor(actor);
        return new(reviewId, payload);
    }

    public async Task<QuestionnaireDetailDto> ReviewResponseEligibilityAsync(ReviewGoogleResponseEligibilityRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Justification) || request.Justification.Length > 1500) throw new InvalidOperationException("Document the response eligibility reason in 1 to 1,500 characters.");
        var actor = await AuthorizeCollectionOwnerAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var q = await LoadQuestionnaireGraphAsync(db, request.WorkspaceId, actor, request.QuestionnaireId, cancellationToken).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
        if (q.DatasetRevision != request.ExpectedDatasetRevision) throw new InvalidOperationException("The dataset changed. Review the current response before changing eligibility.");
        if (q.Status == QuestionnaireStatus.Archived || await db.Workspaces.AnyAsync(w => w.Id == request.WorkspaceId && w.Status == WorkspaceStatus.Archived, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("Archived research is read-only.");
        var row = q.Respondents.SingleOrDefault(r => r.Id == request.RespondentId) ?? throw new UnauthorizedAccessException();
        if (string.IsNullOrWhiteSpace(row.ExternalResponseId) && string.IsNullOrWhiteSpace(row.ExternalSourceResourceId))
            throw new InvalidOperationException("Use the existing local respondent editing workflow for a local row.");
        var publications = await db.GoogleQuestionnairePublications.Where(p => p.ResearcherId == actor && p.WorkspaceId == request.WorkspaceId
            && p.QuestionnaireId == q.Id && p.ExternalFormId == row.ExternalSourceResourceId).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (!request.Exclude && (row.ParticipationState == QuestionnaireParticipationState.HistoricalCollectionReviewRequired
            || publications.Any(p => p.PublicationState == GooglePublicationState.Disconnected)))
            throw new InvalidOperationException("A historical disconnected collection requires a separate comparability review. A row-level action cannot pool its respondents into a new collection.");
        var previous = row.ParticipationState;
        row.ParticipationState = request.Exclude ? QuestionnaireParticipationState.ExcludedByResearcher
            : publications.Any(p => p.PublicationState == GooglePublicationState.Published)
                ? QuestionnaireParticipationState.AwaitingDataReview : QuestionnaireParticipationState.NotRecorded;
        row.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        db.GoogleResponseRevisions.Add(new() { Id = Guid.NewGuid(), ResearcherId = actor, WorkspaceId = q.WorkspaceId, QuestionnaireId = q.Id,
            RespondentId = row.Id, ExternalResponseId = row.ExternalResponseId, SourceResourceId = row.ExternalSourceResourceId ?? "Legacy provenance requires review",
            Reason = (request.Exclude ? "Researcher exclusion: " : "Researcher eligibility revalidation request: ") + request.Justification.Trim(),
            SnapshotJson = JsonSerializer.Serialize(new { row.Id, PreviousParticipation = previous, row.InstrumentRevisionId,
                row.IsRemoteDeletedPendingReview, row.ExternalSourceResourceId, row.ExternalResponseId }, CollectionJson), CreatedUtc = row.UpdatedUtc });
        q.DatasetRevision++; q.UpdatedUtc = row.UpdatedUtc;
        q.LastSyncStatus = "Response eligibility reviewed; source reconciliation and affected findings require review";
        foreach (var publication in publications) { publication.SynchronizationState = GoogleSynchronizationState.ChangesDetected; publication.Version++; }
        await db.QuestionnaireInstrumentRevisions.Where(r => r.QuestionnaireId == q.Id).LoadAsync(cancellationToken).ConfigureAwait(false);
        CheckCollectionActor(actor);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        memoryCache.InvalidateWorkspace(q.WorkspaceId);
        CheckCollectionActor(actor);
        return QuestionnaireWorkbenchService.MapDetail(q, false);
    }
}
