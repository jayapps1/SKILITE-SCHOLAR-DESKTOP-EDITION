using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.Workspaces;

namespace SkiliteScholar.Infrastructure.Questionnaires;

public sealed partial class GoogleFormsAndSheetsService
{
    public async Task<IReadOnlyList<GoogleCollectionConflictReviewDto>> ListCollectionConflictsAsync(Guid workspaceId, Guid publicationId,
        CancellationToken cancellationToken = default)
    {
        var actor = await AuthorizeCollectionOwnerAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var p = await db.GoogleQuestionnairePublications.AsNoTracking().SingleOrDefaultAsync(p => p.Id == publicationId && p.WorkspaceId == workspaceId
            && p.ResearcherId == actor, cancellationToken).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
        var q = await LoadQuestionnaireGraphAsync(db, workspaceId, actor, p.QuestionnaireId, cancellationToken).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
        var conflicts = await db.GoogleCollectionConflicts.AsNoTracking().Where(c => c.PublicationId == p.Id && c.ResearcherId == actor && c.WorkspaceId == workspaceId)
            .OrderByDescending(c => c.CreatedUtc).ToListAsync(cancellationToken).ConfigureAwait(false);
        var plan = JsonSerializer.Deserialize<GooglePublicationReadiness>(p.PlanJson, CollectionJson)!;
        var confirmationJson = await db.GoogleCollectionOperations.AsNoTracking().Where(o => o.PublicationId == p.Id && o.ResearcherId == actor
            && o.Kind == GoogleCollectionOperationKind.Publish).Select(o => o.RequestJson).SingleAsync(cancellationToken).ConfigureAwait(false);
        var options = JsonSerializer.Deserialize<PublishGoogleQuestionnaireRequest>(confirmationJson!, CollectionJson)!.Options;
        var detail = QuestionnaireWorkbenchService.MapDetail(q, false);
        var design = QuestionnaireWorkbenchService.ReadDesign(q);
        var localPlan = GooglePublicationCompiler.Assess(workspaceId, detail, design, options, p.DestinationAccount);
        var localPreview = $"Population: {q.TargetPopulation}\nPurpose: {q.ResearchPurpose}\nCollection stage: {design.CollectionStage}\nLocal approval: {q.InstrumentApprovalState}\n\n"
            + QuestionnaireInstrumentRendering.PlainText(QuestionnaireInstrumentRendering.Build(detail, design, QuestionnaireExportAudience.Respondent));
        var localChanges = CompareLocalCollectionStructure(plan.Snapshot, detail, design);
        CheckCollectionActor(actor);
        return conflicts.Select(c => new GoogleCollectionConflictReviewDto(c.Id, p.Id, p.Version, q.DatasetRevision, c.CreatedUtc,
            localPreview, $"Population: {plan.Snapshot.Population}\nPurpose: {plan.Snapshot.Purpose}\nCollection stage: {plan.Snapshot.Design.CollectionStage}\n\n" + plan.Preview,
            "Observed external structure only; Google does not certify the documented study context.\n\n" + GoogleCollectionStructureComparison.Preview(c.CurrentExternalJson),
            localChanges.Concat(GoogleCollectionStructureComparison.Compare(c.PublishedExternalJson, c.CurrentExternalJson)).ToArray(),
            localPlan.MeasurementFingerprint == p.MeasurementFingerprint, c.Resolved, c.Resolution) { LocalResponseCount = q.Respondents.Count }).ToArray();
    }

    public async Task<GooglePublicationOutcome> ResolveCollectionConflictAsync(ResolveGoogleCollectionConflictRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!request.ReviewConfirmed || string.IsNullOrWhiteSpace(request.Justification) || request.Justification.Length > 1500)
            throw new InvalidOperationException("Review all three structures and record a justification before resolving a collection conflict.");
        if (!Enum.IsDefined(request.Resolution)) throw new ArgumentException("Unknown conflict resolution.");
        var actor = await AuthorizeCollectionOwnerAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        if (directGoogleOptions?.IsConfigured != true) throw new InvalidOperationException("The direct desktop Google OAuth client is required for external resolution checks.");
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var conflict = await db.GoogleCollectionConflicts.SingleOrDefaultAsync(c => c.Id == request.ConflictId && c.WorkspaceId == request.WorkspaceId
            && c.ResearcherId == actor, cancellationToken).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
        var p = await db.GoogleQuestionnairePublications.SingleAsync(p => p.Id == conflict.PublicationId && p.ResearcherId == actor
            && p.WorkspaceId == request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        var q = await LoadQuestionnaireGraphAsync(db, request.WorkspaceId, actor, p.QuestionnaireId, cancellationToken).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
        if (p.Version != request.ExpectedPublicationVersion || q.DatasetRevision != request.ExpectedLocalRevision)
            throw new InvalidOperationException("The local instrument or publication changed. Review a fresh conflict comparison.");
        if (q.Status == QuestionnaireStatus.Archived || await db.Workspaces.AnyAsync(w => w.Id == request.WorkspaceId && w.Status == WorkspaceStatus.Archived, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("Archived research is read-only.");
        if (conflict.Resolved) return new(true, MapPublication(p), null, false, "This reviewed resolution is already retained in the collection history.");
        var account = await googleOAuth.GetConnectionStatusAsync(cancellationToken).ConfigureAwait(false);
        if (!string.Equals(account.ConnectedEmail, p.DestinationAccount, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Reconnect the original publication's destination account before verifying its resolution.");
        var token = await googleOAuth.GetValidAccessTokenAsync(GoogleScopeSelection.FormsReadOnly, cancellationToken).ConfigureAwait(false);
        CheckCollectionActor(actor);
        using var metadata = await new GoogleCollectionTransport(httpClient).SendAsync(HttpMethod.Get, new(FormsApiBase + "/" + p.ExternalFormId), token,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        var external = JsonNode.Parse(metadata.RootElement.GetRawText())!.AsObject();
        var resolutionOperationId = Guid.NewGuid();
        if (external["formId"]?.GetValue<string>() != p.ExternalFormId) throw new InvalidOperationException("The original external identity was not confirmed.");
        if (request.Resolution == GoogleConflictResolution.VerifyRestoredPublishedStructure)
        {
            var plan = JsonSerializer.Deserialize<GooglePublicationReadiness>(p.PlanJson, CollectionJson)!;
            var originalConfirmation = await db.GoogleCollectionOperations.AsNoTracking().Where(o => o.PublicationId == p.Id
                && o.ResearcherId == actor && o.Kind == GoogleCollectionOperationKind.Publish).Select(o => o.RequestJson).SingleAsync(cancellationToken).ConfigureAwait(false);
            var options = JsonSerializer.Deserialize<PublishGoogleQuestionnaireRequest>(originalConfirmation!, CollectionJson)!.Options;
            var map = GooglePublicationDocument.Verify(plan, external, true, options);
            if (!map.SequenceEqual(JsonSerializer.Deserialize<GoogleExternalQuestionMap[]>(p.ExternalQuestionMapJson, CollectionJson)!))
                throw new InvalidOperationException("The original external question identities were not restored. Preserve history and use a separate reviewed publication instead.");
            p.VerifiedExternalJson = external.ToJsonString(); p.ExternalRevisionId = external["revisionId"]?.GetValue<string>();
            p.SynchronizationState = GoogleSynchronizationState.ChangesDetected; p.CollectionState = ReadGoogleCollectionState(external);
            q.LastSyncStatus = "Published structure restored and verified; refresh responses before analysis review"; q.LastSyncError = null;
            conflict.Resolution = "Original published structure and stable external identities restored and read back. " + request.Justification.Trim();
        }
        else
        {
            if (request.SeparatePublicationId is null || request.SeparatePublicationId == p.Id)
                throw new InvalidOperationException("Choose a separate, successfully verified publication of this canonical instrument.");
            var separate = await db.GoogleQuestionnairePublications.AsNoTracking().SingleOrDefaultAsync(other => other.Id == request.SeparatePublicationId
                && other.ResearcherId == actor && other.WorkspaceId == request.WorkspaceId && other.QuestionnaireId == q.Id
                && other.PublicationState == GooglePublicationState.Published, cancellationToken).ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("The separate publication is unavailable or not verified.");
            if (separate.ExternalFormId == p.ExternalFormId) throw new InvalidOperationException("The separate version must preserve the original form as a distinct resource.");
            var separateConfirmation = await db.GoogleCollectionOperations.AsNoTracking().Where(o => o.PublicationId == separate.Id
                && o.ResearcherId == actor && o.Kind == GoogleCollectionOperationKind.Publish).Select(o => o.RequestJson).SingleAsync(cancellationToken).ConfigureAwait(false);
            var separateOptions = JsonSerializer.Deserialize<PublishGoogleQuestionnaireRequest>(separateConfirmation!, CollectionJson)!.Options;
            var currentPlan = GooglePublicationCompiler.Assess(request.WorkspaceId, QuestionnaireWorkbenchService.MapDetail(q, false),
                QuestionnaireWorkbenchService.ReadDesign(q), separateOptions, separate.DestinationAccount);
            if (currentPlan.StructureFingerprint != separate.StructureFingerprint)
                throw new InvalidOperationException("The separate publication does not match the reviewed local structure. Review its exact revision before resolving this conflict.");
            var currentState = ReadGoogleCollectionState(external);
            if (currentState is not (GoogleCollectionState.Closed or GoogleCollectionState.NotStarted))
                return new(false, MapPublication(p), null, true, "Close and verify the previous collection explicitly before retaining it as a historical disconnected source. No Google settings were changed by this review.");
            p.PublicationState = GooglePublicationState.Disconnected; p.IsCurrent = false; p.CollectionState = currentState;
            var eligibilityChanged = false;
            foreach (var row in q.Respondents.Where(r => r.ExternalSourceResourceId == p.ExternalFormId
                && r.ParticipationState is QuestionnaireParticipationState.Accepted or QuestionnaireParticipationState.NotRecorded))
            {
                db.GoogleResponseRevisions.Add(new() { Id = Guid.NewGuid(), ResearcherId = actor, WorkspaceId = p.WorkspaceId, QuestionnaireId = q.Id,
                    RespondentId = row.Id, ExternalResponseId = row.ExternalResponseId, SourceResourceId = p.ExternalFormId!, OperationId = resolutionOperationId,
                    Reason = "Historical source withdrawn from current collection analysis pending explicit comparability review", CreatedUtc = timeProvider.GetUtcNow().UtcDateTime,
                    SnapshotJson = JsonSerializer.Serialize(new { row.Id, row.ParticipationState, row.InstrumentRevisionId, row.ExternalSourceResourceId }, CollectionJson) });
                row.ParticipationState = QuestionnaireParticipationState.HistoricalCollectionReviewRequired;
                row.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime; eligibilityChanged = true;
            }
            if (eligibilityChanged) { q.DatasetRevision++; q.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime; }
            q.LastSyncStatus = "Historical source retained separately; synchronize the new reviewed publication"; q.LastSyncError = null;
            conflict.Resolution = "Historical form, response identities and snapshots retained; local connection disconnected in favour of separate verified publication "
                + separate.Id.ToString("N") + ". " + request.Justification.Trim();
        }
        conflict.Resolved = true; p.Version++; p.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        var operation = new GoogleCollectionOperation { Id = resolutionOperationId, ResearcherId = actor, WorkspaceId = p.WorkspaceId, QuestionnaireId = q.Id, PublicationId = p.Id,
            Kind = GoogleCollectionOperationKind.ResolveConflict, State = GoogleCollectionOperationState.Completed,
            OperationKey = "conflict-review:" + Guid.NewGuid().ToString("N"), Stage = request.Resolution.ToString(),
            RequestJson = JsonSerializer.Serialize(request, CollectionJson), CreatedUtc = p.UpdatedUtc, UpdatedUtc = p.UpdatedUtc, CompletedUtc = p.UpdatedUtc, Version = 1 };
        db.GoogleCollectionOperations.Add(operation);
        CheckCollectionActor(actor);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false); memoryCache.InvalidateWorkspace(p.WorkspaceId);
        return new(true, MapPublication(p), operation.Id, false, "The explicit resolution was recorded. Local wording, historical raw answers and accepted manuscript content were preserved; stale findings still require review.");
    }

    private static IReadOnlyList<GoogleStructureChange> CompareLocalCollectionStructure(GoogleInstrumentSnapshot published,
        QuestionnaireDetailDto current, QuestionnaireInstrumentDesign design)
    {
        var changes = new List<GoogleStructureChange>();
        var previous = published.Questions.ToDictionary(q => q.Id); var now = current.Questions.ToDictionary(q => q.Id);
        foreach (var id in previous.Keys.Union(now.Keys))
        {
            previous.TryGetValue(id, out var before); now.TryGetValue(id, out var after);
            if (before is null) { changes.Add(new("Local vs published", "Added local question", "", after!.QuestionText, false, false, false)); continue; }
            if (after is null) { changes.Add(new("Local vs published", "Removed local question", before.QuestionText, "", false, false, false)); continue; }
            var options = GooglePublicationCompiler.Hash(before.Options.Select(o => new { o.Label, o.NumericValue, o.DisplayOrder }))
                != GooglePublicationCompiler.Hash(after.Options.Select(o => new { o.Label, o.NumericValue, o.DisplayOrder }));
            var rules = before.IsRequired != after.IsRequired || before.QuestionType != after.QuestionType || before.ScaleMin != after.ScaleMin || before.ScaleMax != after.ScaleMax
                || before.ScaleMinLabel != after.ScaleMinLabel || before.ScaleMaxLabel != after.ScaleMaxLabel
                || QuestionnaireResponseRules.Signature(published.Design.Items.FirstOrDefault(i => i.QuestionId == id)) != QuestionnaireResponseRules.Signature(design.Items.FirstOrDefault(i => i.QuestionId == id));
            var routing = GooglePublicationCompiler.Hash(published.Design.Branches.Where(b => b.QuestionId == id)) != GooglePublicationCompiler.Hash(design.Branches.Where(b => b.QuestionId == id))
                || published.Design.Items.FirstOrDefault(i => i.QuestionId == id)?.SectionId != design.Items.FirstOrDefault(i => i.QuestionId == id)?.SectionId;
            var mapping = GooglePublicationCompiler.Hash(before.Mappings) != GooglePublicationCompiler.Hash(after.Mappings);
            if (before.QuestionText != after.QuestionText || options || rules || routing || mapping)
                changes.Add(new("Local vs published", mapping ? "Question or objective mapping changed" : "Question structure changed", before.QuestionText, after.QuestionText, options, routing, rules));
        }
        if (GooglePublicationCompiler.Hash(published.Design.Sections) != GooglePublicationCompiler.Hash(design.Sections)
            || published.Design.Introduction != design.Introduction || published.Design.Instructions != design.Instructions || published.Design.ClosingStatement != design.ClosingStatement)
            changes.Add(new("Local vs published", "Section, introduction or instruction metadata changed", published.Design.Introduction, design.Introduction, false, true, false));
        return changes;
    }
}
