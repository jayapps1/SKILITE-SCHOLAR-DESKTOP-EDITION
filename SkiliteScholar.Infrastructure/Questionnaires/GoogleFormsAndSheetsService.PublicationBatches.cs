using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Questionnaires;

public sealed partial class GoogleFormsAndSheetsService
{
    public async Task<GooglePublicationBatchOutcome> PublishBatchAsync(IReadOnlyList<PublishGoogleQuestionnaireRequest> requests,
        CancellationToken cancellationToken = default)
    {
        if (requests.Count == 0) return new([]) { Message = "No questionnaires were selected." };
        if (requests.Select(r => r.WorkspaceId).Distinct().Count() != 1 || requests.Select(r => r.QuestionnaireId).Distinct().Count() != requests.Count)
            throw new ArgumentException("Select independent questionnaires once each within one researcher workspace.");
        var workspace = requests[0].WorkspaceId;
        var actor = await AuthorizeCollectionOwnerAsync(workspace, cancellationToken).ConfigureAwait(false);
        var key = GooglePublicationCompiler.Hash(requests.OrderBy(r => r.QuestionnaireId).Select(r => new { r.WorkspaceId, r.QuestionnaireId, r.ReadinessFingerprint }));
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (await db.Workspaces.AnyAsync(w => w.Id == workspace && w.Status == WorkspaceStatus.Archived, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("Archived workspaces are read-only.");
        var batch = await db.GooglePublicationBatchReceipts.SingleOrDefaultAsync(b => b.ResearcherId == actor && b.WorkspaceId == workspace
            && b.OperationKey == key, cancellationToken).ConfigureAwait(false);
        CheckCollectionActor(actor);
        if (batch is not null) return BatchOutcome(batch, "This exact batch already has saved progress. Load its history and explicitly retry failed items if needed.");
        var now = timeProvider.GetUtcNow().UtcDateTime;
        batch = new() { Id = Guid.NewGuid(), ResearcherId = actor, WorkspaceId = workspace, OperationKey = key,
            RequestsJson = JsonSerializer.Serialize(requests, CollectionJson), State = GoogleCollectionOperationState.Running,
            CreatedUtc = now, UpdatedUtc = now, Version = 1 };
        db.GooglePublicationBatchReceipts.Add(batch);
        CheckCollectionActor(actor);
        try { await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false); }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            var winner = await db.GooglePublicationBatchReceipts.AsNoTracking().SingleOrDefaultAsync(b => b.ResearcherId == actor
                && b.WorkspaceId == workspace && b.OperationKey == key, cancellationToken).ConfigureAwait(false);
            if (winner is null) throw;
            CheckCollectionActor(actor); return BatchOutcome(winner, "Another request already claimed this batch. Its saved progress was retained.");
        }
        return await ExecutePublicationBatchAsync(db, batch, requests.ToArray(), [], actor, null, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<GooglePublicationBatchDto>> ListPublicationBatchesAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var actor = await AuthorizeCollectionOwnerAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var receipts = await db.GooglePublicationBatchReceipts.AsNoTracking().Where(b => b.WorkspaceId == workspaceId && b.ResearcherId == actor)
            .OrderByDescending(b => b.CreatedUtc).ToListAsync(cancellationToken).ConfigureAwait(false);
        CheckCollectionActor(actor);
        return receipts.Select(b => new GooglePublicationBatchDto(b.Id, b.WorkspaceId, b.State, b.CreatedUtc, b.UpdatedUtc,
            JsonSerializer.Deserialize<PublishGoogleQuestionnaireRequest[]>(b.RequestsJson, CollectionJson)!,
            JsonSerializer.Deserialize<GooglePublicationOutcome[]>(b.OutcomesJson, CollectionJson)!)).ToArray();
    }

    public async Task<GooglePublicationBatchOutcome> ResumePublicationBatchAsync(Guid workspaceId, Guid batchId,
        IReadOnlyList<PublishGoogleQuestionnaireRequest> correctedFailedRequests, bool externalActionsAuthorized,
        CancellationToken cancellationToken = default)
    {
        if (!externalActionsAuthorized) throw new InvalidOperationException("Review the saved batch and explicitly authorize retrying its failed items.");
        var actor = await AuthorizeCollectionOwnerAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var batch = await db.GooglePublicationBatchReceipts.SingleOrDefaultAsync(b => b.Id == batchId && b.ResearcherId == actor
            && b.WorkspaceId == workspaceId, cancellationToken).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
        if (await db.Workspaces.AnyAsync(w => w.Id == workspaceId && w.Status == WorkspaceStatus.Archived, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("Archived workspaces are read-only.");
        var previous = JsonSerializer.Deserialize<GooglePublicationOutcome[]>(batch.OutcomesJson, CollectionJson)!;
        var requests = JsonSerializer.Deserialize<PublishGoogleQuestionnaireRequest[]>(batch.RequestsJson, CollectionJson)!;
        CheckCollectionActor(actor);
        if (batch.State == GoogleCollectionOperationState.Completed) return BatchOutcome(batch, "The saved batch is already complete; successful forms were not republished.");
        if (batch.State == GoogleCollectionOperationState.Running && batch.UpdatedUtc > timeProvider.GetUtcNow().UtcDateTime.AddMinutes(-5))
            return BatchOutcome(batch, "This batch is still running. Wait for its result before recovery.");
        if (correctedFailedRequests.Select(r => r.QuestionnaireId).Distinct().Count() != correctedFailedRequests.Count
            || correctedFailedRequests.Any(r => r.WorkspaceId != workspaceId || requests.All(old => old.QuestionnaireId != r.QuestionnaireId)))
            throw new ArgumentException("A failed-only retry may correct existing members of this batch, not add another instrument or workspace.");
        for (var index = 0; index < requests.Length; index++)
        {
            if (index < previous.Length && previous[index].Succeeded) continue;
            var corrected = correctedFailedRequests.SingleOrDefault(r => r.QuestionnaireId == requests[index].QuestionnaireId);
            if (corrected is not null && corrected.ReadinessFingerprint != requests[index].ReadinessFingerprint && index < previous.Length)
                previous[index] = previous[index] with { Publication = null, OperationId = null, RequiresReconciliation = false };
            requests[index] = (corrected ?? requests[index]) with { ExternalActionsAuthorized = true };
        }
        batch.RequestsJson = JsonSerializer.Serialize(requests, CollectionJson);
        batch.State = GoogleCollectionOperationState.Running; batch.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime; batch.Version++;
        CheckCollectionActor(actor);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return await ExecutePublicationBatchAsync(db, batch, requests, previous, actor,
            correctedFailedRequests.Count == 0 ? null : correctedFailedRequests.Select(r => r.QuestionnaireId).ToHashSet(), cancellationToken).ConfigureAwait(false);
    }

    private async Task<GooglePublicationBatchOutcome> ExecutePublicationBatchAsync(ScholarDbContext db, GooglePublicationBatchReceipt batch,
        PublishGoogleQuestionnaireRequest[] requests, IReadOnlyList<GooglePublicationOutcome> previous, Guid actor, HashSet<Guid>? selected, CancellationToken ct)
    {
        var outcomes = Enumerable.Range(0, requests.Length).Select(index => index < previous.Count ? previous[index]
            : new GooglePublicationOutcome(false, null, null, false, "Not yet attempted; saved for explicit batch continuation.")).ToList();
        try
        {
            for (var index = 0; index < requests.Length; index++)
            {
                ct.ThrowIfCancellationRequested(); CheckCollectionActor(actor);
                if (index < outcomes.Count && outcomes[index].Succeeded) continue;
                if (selected is not null && !selected.Contains(requests[index].QuestionnaireId)) continue;
                var claimVersion = await db.GooglePublicationBatchReceipts.AsNoTracking().Where(b => b.Id == batch.Id && b.ResearcherId == actor)
                    .Select(b => b.Version).SingleAsync(ct).ConfigureAwait(false);
                if (claimVersion != batch.Version) return await ReadBatchAfterCompetingClaimAsync();
                GooglePublicationOutcome result;
                if (index < outcomes.Count && outcomes[index].Publication is { } partial
                    && (outcomes[index].RequiresReconciliation || partial.Publication == GooglePublicationState.Failed))
                {
                    try { result = await ReconcilePublicationAsync(batch.WorkspaceId, partial.Id, true, ct).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or GoogleCollectionTransportException)
                    { result = new(false, partial, outcomes[index].OperationId, true, "This existing resource still requires account, permission or structure review. No duplicate was created."); }
                }
                else result = (await PublishBatchItemsAsync([requests[index]], ct).ConfigureAwait(false)).Results.Single();
                if (index < outcomes.Count) outcomes[index] = result; else outcomes.Add(result);
                // The independent publication receipt has already saved any known form ID. Save batch progress after each item as well.
                batch.OutcomesJson = JsonSerializer.Serialize(outcomes, CollectionJson); batch.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime; batch.Version++;
                await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            }
            batch.State = outcomes.Count == requests.Length && outcomes.All(r => r.Succeeded)
                ? GoogleCollectionOperationState.Completed : GoogleCollectionOperationState.Failed;
        }
        catch (OperationCanceledException) { batch.State = GoogleCollectionOperationState.Uncertain; }
        catch (DbUpdateConcurrencyException) { return await ReadBatchAfterCompetingClaimAsync(); }
        batch.OutcomesJson = JsonSerializer.Serialize(outcomes, CollectionJson); batch.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime; batch.Version++;
        await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
        CheckCollectionActor(actor);
        return BatchOutcome(batch, batch.State == GoogleCollectionOperationState.Completed
            ? "All independent batch publications completed. Successful forms and identities were retained."
            : "Partial progress is saved. Review failed or uncertain items and retry them explicitly; completed publications will be retained.");

        async Task<GooglePublicationBatchOutcome> ReadBatchAfterCompetingClaimAsync()
        {
            await using var fresh = await contextFactory.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false);
            var current = await fresh.GooglePublicationBatchReceipts.AsNoTracking().SingleAsync(b => b.Id == batch.Id && b.ResearcherId == actor).ConfigureAwait(false);
            CheckCollectionActor(actor); return BatchOutcome(current, "Another request updated this batch. Its durable progress was retained; refresh before retrying.");
        }
    }

    private static GooglePublicationBatchOutcome BatchOutcome(GooglePublicationBatchReceipt batch, string message)
        => new(JsonSerializer.Deserialize<GooglePublicationOutcome[]>(batch.OutcomesJson, CollectionJson)!) { BatchId = batch.Id, Message = message };
}
