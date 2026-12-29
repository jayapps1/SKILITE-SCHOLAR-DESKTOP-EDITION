using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Questionnaires;

public sealed partial class GoogleFormsAndSheetsService
{
    private static readonly JsonSerializerOptions CollectionJson = new(JsonSerializerDefaults.Web);

    /// <summary>Claims a durable intent before external creation, then verifies an unpublished form before opening it.</summary>
    public async Task<GooglePublicationOutcome> PublishAsync(PublishGoogleQuestionnaireRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!request.ExternalActionsAuthorized)
            throw new InvalidOperationException("Explicit researcher confirmation is required before creating Google resources.");
        var actor = await AuthorizeCollectionOwnerAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        await using (var priorDb = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            var prior = await priorDb.GoogleCollectionOperations.AsNoTracking().SingleOrDefaultAsync(o => o.ResearcherId == actor
                && o.WorkspaceId == request.WorkspaceId && o.QuestionnaireId == request.QuestionnaireId
                && o.OperationKey == "publish:" + request.ReadinessFingerprint, cancellationToken).ConfigureAwait(false);
            if (prior is not null)
            {
                var original = JsonSerializer.Deserialize<PublishGoogleQuestionnaireRequest>(prior.RequestJson!, CollectionJson)!;
                if (original.ExpectedRevision != request.ExpectedRevision || original.Options != request.Options)
                    throw new InvalidOperationException("The request no longer matches its saved publication confirmation. Review a fresh preview.");
                var retained = await ExistingPublicationOutcomeAsync(priorDb, prior, cancellationToken).ConfigureAwait(false);
                CheckCollectionActor(actor); return retained;
            }
        }
        var plan = await AssessPublicationAsync(request.WorkspaceId, request.QuestionnaireId, request.Options, cancellationToken).ConfigureAwait(false);
        CheckCollectionActor(actor);
        if (!plan.CanPublish) throw new InvalidOperationException("Resolve the publication-readiness blockers before publishing.");
        if (plan.LocalRevision != request.ExpectedRevision || plan.Fingerprint != request.ReadinessFingerprint)
            throw new InvalidOperationException("The saved instrument, settings or destination changed. Review a fresh publication preview.");
        if (plan.Snapshot.IsSimulated && !request.SimulatedPublicationConfirmed)
            throw new InvalidOperationException("Confirm this is an isolated simulated test publication before proceeding.");
        if (plan.RequiredAcknowledgements.Except(request.AcknowledgedWarnings, StringComparer.Ordinal).Any()
            || plan.RequiredAcknowledgements.Count > 0 && string.IsNullOrWhiteSpace(request.WarningJustification))
            throw new InvalidOperationException("Acknowledge each publication warning and record the researcher justification.");

        var key = "publish:" + plan.Fingerprint;
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        // Keep the preflight reads and intent insert in one SQLite snapshot. A competing
        // claimant cannot insert from an obsolete snapshot after the first intent has
        // already finished and left the active-state unique index.
        await db.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var claimTransaction = ((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred: true);
        await db.Database.UseTransactionAsync(claimTransaction, cancellationToken).ConfigureAwait(false);
        var existing = await db.GoogleCollectionOperations.AsNoTracking()
            .SingleOrDefaultAsync(o => o.ResearcherId == actor && o.OperationKey == key, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            var existingOutcome = await ExistingPublicationOutcomeAsync(db, existing, cancellationToken).ConfigureAwait(false);
            CheckCollectionActor(actor);
            return existingOutcome;
        }
        var unchanged = await db.GoogleQuestionnairePublications.AsNoTracking().FirstOrDefaultAsync(p => p.ResearcherId == actor
            && p.WorkspaceId == request.WorkspaceId && p.QuestionnaireId == request.QuestionnaireId
            && p.StructureFingerprint == plan.StructureFingerprint && p.DestinationAccount == plan.DestinationAccount
            && p.PublicationState == GooglePublicationState.Published && p.SynchronizationState != GoogleSynchronizationState.Conflict, cancellationToken).ConfigureAwait(false);
        CheckCollectionActor(actor);
        if (unchanged is not null)
            return new(true, MapPublication(unchanged), null, false,
                "This unchanged instrument already has a completed publication. No duplicate form was created; refresh its external status before sharing.");
        var q = await LoadQuestionnaireGraphAsync(db, request.WorkspaceId, actor, request.QuestionnaireId, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("The questionnaire is unavailable in this researcher workspace.");
        if (q.DatasetRevision != request.ExpectedRevision) throw new InvalidOperationException("The questionnaire changed. Review a fresh preview.");
        if (await db.Workspaces.AnyAsync(w => w.Id == request.WorkspaceId && w.Status == WorkspaceStatus.Archived, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("Archived workspaces are read-only.");
        // Recheck all confirmation dependencies on the same graph used for the durable snapshot.
        var currentPlan = GooglePublicationCompiler.Assess(request.WorkspaceId, QuestionnaireWorkbenchService.MapDetail(q, false),
            QuestionnaireWorkbenchService.ReadDesign(q), request.Options, plan.DestinationAccount,
            q.Questions.Where(i => i.IsUnsupportedExternalType).Select(i => i.Id).ToHashSet());
        if (currentPlan.Fingerprint != plan.Fingerprint || !currentPlan.CanPublish)
            throw new InvalidOperationException("Publication dependencies changed. Review a fresh preview.");
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var revision = await db.QuestionnaireInstrumentRevisions.SingleOrDefaultAsync(r => r.QuestionnaireId == q.Id
            && r.RevisionNumber == q.DatasetRevision, cancellationToken).ConfigureAwait(false);
        if (revision is null)
        {
            revision = QuestionnaireWorkbenchService.CaptureInstrument(q, actor, "Google publication structure snapshot", now);
            db.QuestionnaireInstrumentRevisions.Add(revision);
        }
        var publication = new GoogleQuestionnairePublication
        {
            Id = Guid.NewGuid(), ResearcherId = actor, WorkspaceId = q.WorkspaceId, QuestionnaireId = q.Id,
            InstrumentRevisionId = revision.Id, PublishedLocalRevision = q.DatasetRevision,
            StructureFingerprint = plan.StructureFingerprint, MeasurementFingerprint = plan.MeasurementFingerprint,
            LocalSnapshotJson = JsonSerializer.Serialize(plan.Snapshot, CollectionJson), PlanJson = JsonSerializer.Serialize(plan, CollectionJson),
            DestinationAccount = plan.DestinationAccount, IsSimulated = plan.Snapshot.IsSimulated, IsCurrent = false,
            MixedCollectionApproved = request.Options.ConfirmMixedCollection, MixedCollectionReason = request.Options.MixedCollectionReason,
            PublicationState = GooglePublicationState.Preparing, CollectionState = GoogleCollectionState.NotStarted,
            SynchronizationState = GoogleSynchronizationState.Never, CreatedUtc = now, UpdatedUtc = now, Version = 1
        };
        var operation = new GoogleCollectionOperation
        {
            Id = Guid.NewGuid(), ResearcherId = actor, WorkspaceId = q.WorkspaceId, QuestionnaireId = q.Id,
            PublicationId = publication.Id, Kind = GoogleCollectionOperationKind.Publish, State = GoogleCollectionOperationState.Running,
            OperationKey = key, Stage = "Prepared", RequestJson = JsonSerializer.Serialize(request, CollectionJson),
            CreatedUtc = now, UpdatedUtc = now, Version = 1
        };
        db.GoogleQuestionnairePublications.Add(publication);
        db.GoogleCollectionOperations.Add(operation);
        CheckCollectionActor(actor);
        try { await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false); }
        catch (DbUpdateException)
        {
            await claimTransaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            await db.Database.UseTransactionAsync(null, CancellationToken.None).ConfigureAwait(false);
            // A unique intent claim arbitrates double-clicks and parallel desktop instances.
            db.ChangeTracker.Clear();
            var winner = await db.GoogleCollectionOperations.AsNoTracking().SingleOrDefaultAsync(o => o.ResearcherId == actor
                && o.OperationKey == key, cancellationToken).ConfigureAwait(false);
            if (winner is null)
            {
                var active = await db.GoogleQuestionnairePublications.AsNoTracking().FirstOrDefaultAsync(p => p.ResearcherId == actor
                    && p.WorkspaceId == request.WorkspaceId && p.QuestionnaireId == request.QuestionnaireId
                    && (p.PublicationState == GooglePublicationState.Preparing || p.PublicationState == GooglePublicationState.ResourceCreated
                        || p.PublicationState == GooglePublicationState.Verifying), cancellationToken).ConfigureAwait(false);
                CheckCollectionActor(actor);
                if (active is not null) return new(false, MapPublication(active), null, true, "Another publication for this instrument is in progress. Its resource was retained; no competing form was created.");
                throw new InvalidOperationException("The publication claim changed. Refresh its history and preview before another attempt.");
            }
            return await ExistingPublicationOutcomeAsync(db, winner, cancellationToken).ConfigureAwait(false);
        }
        await claimTransaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        await db.Database.UseTransactionAsync(null, cancellationToken).ConfigureAwait(false);
        return await ExecuteNewPublicationAsync(db, publication, operation, plan, request.Options, actor, cancellationToken).ConfigureAwait(false);
    }

    private async Task<GooglePublicationBatchOutcome> PublishBatchItemsAsync(IReadOnlyList<PublishGoogleQuestionnaireRequest> requests,
        CancellationToken cancellationToken = default)
    {
        var results = new List<GooglePublicationOutcome>();
        foreach (var request in requests)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var actor = await AuthorizeCollectionOwnerAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
                await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
                var completed = await db.GoogleCollectionOperations.AsNoTracking().SingleOrDefaultAsync(o => o.ResearcherId == actor
                    && o.WorkspaceId == request.WorkspaceId && o.QuestionnaireId == request.QuestionnaireId
                    && o.OperationKey == "publish:" + request.ReadinessFingerprint && o.State == GoogleCollectionOperationState.Completed,
                    cancellationToken).ConfigureAwait(false);
                if (completed is not null)
                {
                    var saved = await ExistingPublicationOutcomeAsync(db, completed, cancellationToken).ConfigureAwait(false);
                    CheckCollectionActor(actor); results.Add(saved); continue;
                }
                results.Add(await PublishAsync(request, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException)
            {
                // No exception payload, account details or provider response is recorded in batch diagnostics.
                results.Add(new(false, null, null, false, "This instrument could not pass its current authorization or readiness checks. Review it independently."));
            }
        }
        return new(results);
    }

    private async Task<GooglePublicationOutcome> ExecuteNewPublicationAsync(ScholarDbContext db,
        GoogleQuestionnairePublication publication, GoogleCollectionOperation operation, GooglePublicationReadiness plan,
        GooglePublicationOptions options, Guid actor, CancellationToken ct)
    {
        var transport = new GoogleCollectionTransport(httpClient);
        try
        {
            var token = await googleOAuth.GetValidAccessTokenAsync(GoogleScopeSelection.AppCreatedFiles, ct).ConfigureAwait(false);
            CheckCollectionActor(actor);
            var account = await googleOAuth.GetConnectionStatusAsync(ct).ConfigureAwait(false);
            CheckCollectionActor(actor);
            if (!string.Equals(account.ConnectedEmail, plan.DestinationAccount, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("The Google destination account changed. Review a fresh preview.");
            if (publication.ExternalFormId is null)
            {
                await SaveStageAsync("CreatingUnpublishedForm", ct).ConfigureAwait(false);
                using var created = await transport.SendAsync(HttpMethod.Post, new(FormsApiBase + "?unpublished=true"), token,
                new JsonObject { ["info"] = new JsonObject { ["title"] = GooglePublicationDocument.Title(plan),
                    ["documentTitle"] = RecoveryDocumentTitle(publication.Id) } }.ToJsonString(), ct).ConfigureAwait(false);
                var formId = created.RootElement.TryGetProperty("formId", out var id) ? id.GetString() : null;
                if (string.IsNullOrWhiteSpace(formId) || !RawGoogleIdRegex().IsMatch(formId))
                    throw new GoogleCollectionTransportException("Google did not return a valid form identity. Reconcile before retrying.", null, true);
                publication.ExternalFormId = operation.KnownExternalId = formId;
                publication.EditorUri = "https://docs.google.com/forms/d/" + formId + "/edit";
                publication.PublicationState = GooglePublicationState.ResourceCreated;
                // Preserve the known identity even if cancellation/session change occurs after Google creates the resource.
                await SaveStageAsync("ResourceCreated", CancellationToken.None).ConfigureAwait(false);
            }
            CheckCollectionActor(actor);
            var endpoint = FormsApiBase + "/" + publication.ExternalFormId;
            var form = await ReadFormAsync(endpoint, token, ct).ConfigureAwait(false);
            var routingVerified = false;
            if (form["items"] is JsonArray initialItems && initialItems.Count > 0)
            {
                // A recovered atomic batch may already have completed. Verify it before
                // deciding whether any remaining write is necessary; never append it twice.
                try { GooglePublicationDocument.Verify(plan, form, true, options); routingVerified = true; }
                catch (InvalidOperationException) { GooglePublicationDocument.Verify(plan, form, false, options); }
            }
            else
            {
                var batch = GooglePublicationDocument.InitialBatch(plan, options);
                var revision = form["revisionId"]?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(revision)) throw new InvalidOperationException("Google did not return a guarded-update revision.");
                batch["writeControl"] = new JsonObject { ["requiredRevisionId"] = revision };
                CheckCollectionActor(actor);
                await SaveStageAsync("WritingReviewedStructure", ct).ConfigureAwait(false);
                using (await transport.SendAsync(HttpMethod.Post, new(endpoint + ":batchUpdate"), token, batch.ToJsonString(), ct).ConfigureAwait(false)) { }
                form = await ReadFormAsync(endpoint, token, ct).ConfigureAwait(false);
                GooglePublicationDocument.Verify(plan, form, false, options);
            }
            if (plan.Snapshot.Design.Branches.Count > 0 && !routingVerified)
            {
                var routes = GooglePublicationDocument.RoutingBatch(plan, form);
                CheckCollectionActor(actor);
                await SaveStageAsync("WritingReviewedRouting", ct).ConfigureAwait(false);
                using (await transport.SendAsync(HttpMethod.Post, new(endpoint + ":batchUpdate"), token, routes.ToJsonString(), ct).ConfigureAwait(false)) { }
                form = await ReadFormAsync(endpoint, token, ct).ConfigureAwait(false);
            }
            var map = GooglePublicationDocument.Verify(plan, form, true, options);
            publication.ExternalQuestionMapJson = JsonSerializer.Serialize(map, CollectionJson);
            publication.VerifiedExternalJson = form.ToJsonString();
            publication.ExternalRevisionId = form["revisionId"]?.GetValue<string>();
            publication.PublicationState = GooglePublicationState.Verifying;
            await SaveStageAsync("StructureVerified", ct).ConfigureAwait(false);
            CheckCollectionActor(actor);
            await SaveStageAsync("PublishingVerifiedForm", ct).ConfigureAwait(false);
            var settings = new JsonObject { ["publishSettings"] = new JsonObject { ["publishState"] = new JsonObject
                { ["isPublished"] = true, ["isAcceptingResponses"] = options.AcceptResponses } }, ["updateMask"] = "publishState" };
            if (form["publishSettings"]?["publishState"]?["isPublished"]?.GetValue<bool>() != true
                || (form["publishSettings"]?["publishState"]?["isAcceptingResponses"]?.GetValue<bool>() ?? false) != options.AcceptResponses)
                using (await transport.SendAsync(HttpMethod.Post, new(endpoint + ":setPublishSettings"), token, settings.ToJsonString(), ct).ConfigureAwait(false)) { }
            form = await ReadFormAsync(endpoint, token, ct).ConfigureAwait(false);
            GooglePublicationDocument.Verify(plan, form, true, options);
            if (form["publishSettings"]?["publishState"]?["isPublished"]?.GetValue<bool>() != true
                || (form["publishSettings"]?["publishState"]?["isAcceptingResponses"]?.GetValue<bool>() ?? false) != options.AcceptResponses)
                throw new InvalidOperationException("The requested external publication/collection state could not be verified.");
            var responder = form["responderUri"]?.GetValue<string>();
            if (!Uri.TryCreate(responder, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != "docs.google.com"
                || !uri.AbsolutePath.StartsWith("/forms/", StringComparison.Ordinal) || !string.IsNullOrEmpty(uri.UserInfo))
                throw new InvalidOperationException("Google did not return a verified respondent URL. Reconcile before sharing.");
            CheckCollectionActor(actor);
            publication.ResponderUri = uri.AbsoluteUri;
            publication.PublicationState = GooglePublicationState.Published;
            publication.CollectionState = options.AcceptResponses ? GoogleCollectionState.AcceptingResponses : GoogleCollectionState.Closed;
            publication.PublishedUtc = timeProvider.GetUtcNow().UtcDateTime;
            publication.VerifiedExternalJson = form.ToJsonString();
            publication.ExternalRevisionId = form["revisionId"]?.GetValue<string>();
            var previous = await db.GoogleQuestionnairePublications.Where(p => p.Id != publication.Id && p.ResearcherId == actor
                && p.QuestionnaireId == publication.QuestionnaireId && p.IsCurrent).ToListAsync(ct).ConfigureAwait(false);
            foreach (var old in previous) { old.IsCurrent = false; old.Version++; }
            publication.IsCurrent = true;
            operation.State = GoogleCollectionOperationState.Completed;
            operation.CompletedUtc = timeProvider.GetUtcNow().UtcDateTime;
            await SaveStageAsync("PublishedAndVerified", ct).ConfigureAwait(false);
            return new(true, MapPublication(publication), operation.Id, false, "The reviewed instrument was published and read back successfully. Google account/access restrictions still require researcher acceptance.");
        }
        catch (Exception ex) when (ex is GoogleCollectionTransportException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException)
        {
            var rejectedCreate = operation.Stage == "CreatingUnpublishedForm" && publication.ExternalFormId is null
                && ex is GoogleCollectionTransportException { OutcomeUncertain: false, Status: { } status }
                && (int)status is >= 400 and < 500;
            var uncertain = !rejectedCreate && (ex is GoogleCollectionTransportException { OutcomeUncertain: true }
                || operation.Stage != "Prepared");
            if (rejectedCreate) operation.Stage = "CreateRejected";
            publication.PublicationState = uncertain ? GooglePublicationState.ReconciliationRequired : GooglePublicationState.Failed;
            publication.CollectionState = uncertain ? GoogleCollectionState.Unknown : GoogleCollectionState.NotStarted;
            operation.State = uncertain ? GoogleCollectionOperationState.Uncertain : GoogleCollectionOperationState.Failed;
            operation.SafeError = (ex is GoogleCollectionTransportException transportFailure ? transportFailure.Message + " " : "")
                + "Publication did not reach a verified completion. Preserve any saved resource and review this operation before retrying.";
            operation.CompletedUtc = timeProvider.GetUtcNow().UtcDateTime;
            await SaveStageAsync(operation.Stage, CancellationToken.None).ConfigureAwait(false);
            return new(false, MapPublication(publication), operation.Id, uncertain, operation.SafeError);
        }

        async Task SaveStageAsync(string stage, CancellationToken token)
        {
            operation.Stage = stage;
            operation.UpdatedUtc = publication.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
            operation.Version++; publication.Version++;
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            memoryCache.InvalidateWorkspace(publication.WorkspaceId);
        }
        async Task<JsonObject> ReadFormAsync(string endpoint, string token, CancellationToken cancellation)
        {
            CheckCollectionActor(actor);
            using var result = await transport.SendAsync(HttpMethod.Get, new(endpoint), token, cancellationToken: cancellation).ConfigureAwait(false);
            CheckCollectionActor(actor);
            return JsonNode.Parse(result.RootElement.GetRawText())!.AsObject();
        }
    }

    private static string RecoveryDocumentTitle(Guid publicationId) => "Skilite publication " + publicationId.ToString("N");

    private static async Task<GooglePublicationOutcome> ExistingPublicationOutcomeAsync(ScholarDbContext db,
        GoogleCollectionOperation operation, CancellationToken ct)
    {
        var publication = await db.GoogleQuestionnairePublications.AsNoTracking().SingleAsync(p => p.Id == operation.PublicationId
            && p.ResearcherId == operation.ResearcherId && p.WorkspaceId == operation.WorkspaceId, ct).ConfigureAwait(false);
        var complete = operation.State == GoogleCollectionOperationState.Completed && publication.PublicationState == GooglePublicationState.Published;
        return new(complete, MapPublication(publication), operation.Id, !complete,
            complete ? "This reviewed publication already exists; no duplicate form was created."
                : "This publication intent already has a saved operation. Reconcile its known or uncertain external outcome before retrying.");
    }
}
