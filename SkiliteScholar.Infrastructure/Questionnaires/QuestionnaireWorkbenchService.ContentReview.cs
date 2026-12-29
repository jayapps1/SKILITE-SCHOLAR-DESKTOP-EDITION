using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Infrastructure.Questionnaires;

public sealed partial class QuestionnaireWorkbenchService
{
    /// <summary>Content review fields are managed by review operations, never accepted from editable metadata.</summary>
    private static QuestionnaireItemDesign PreserveContentDecision(QuestionnaireItemDesign incoming, QuestionnaireItemDesign? previous, bool invalidate) => incoming with
    {
        ContentReview = invalidate ? QuestionnaireContentReviewState.Pending : previous?.ContentReview ?? QuestionnaireContentReviewState.Pending,
        ContentReviewReason = invalidate ? null : previous?.ContentReviewReason,
        ContentReviewedRevision = invalidate ? null : previous?.ContentReviewedRevision,
        ContentReviewedUtc = invalidate ? null : previous?.ContentReviewedUtc
    };

    /// <summary>Persists version-guarded decisions for explicit item IDs, including section or bulk selections.</summary>
    public async Task<QuestionnaireDetailDto> ReviewContentAsync(ReviewQuestionnaireContentRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(request.State) || string.IsNullOrWhiteSpace(request.Justification))
            throw new ArgumentException("Choose a content review decision and record its justification.");
        var (actor, _) = await EnsureAuthorizedAsync(request.WorkspaceId, true, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var q = await LoadGraphAsync(db, request.WorkspaceId, actor, request.QuestionnaireId, false, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException();
        if (q.Status == QuestionnaireStatus.Archived || q.DatasetRevision != request.ExpectedRevision)
            throw new InvalidOperationException("Refresh the active instrument before reviewing its current items.");
        if (request.QuestionIds.Count == 0 || request.QuestionIds.Distinct().Count() != request.QuestionIds.Count
            || request.QuestionIds.Any(id => q.Questions.All(item => item.Id != id)))
            throw new UnauthorizedAccessException("Select distinct items belonging to this questionnaire.");
        PreserveInstrument(db, q, actor, "Researcher questionnaire content review");
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var design = NormalizeSections(ReadDesign(q), q);
        q.InstrumentDesignJson = JsonSerializer.Serialize(design with { Items = design.Items.Select(item =>
            request.QuestionIds.Contains(item.QuestionId) ? item with { ContentReview = request.State,
                ContentReviewReason = request.Justification.Trim(), ContentReviewedRevision = q.DatasetRevision + 1, ContentReviewedUtc = now } : item).ToArray() });
        q.InstrumentApprovalState = InstrumentApprovalState.Draft.ToString();
        q.DatasetRevision++; q.UpdatedUtc = now;
        CheckAuthoringActor(actor);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        memoryCache.InvalidateWorkspace(request.WorkspaceId);
        return MapDetail(q, false);
    }
}
