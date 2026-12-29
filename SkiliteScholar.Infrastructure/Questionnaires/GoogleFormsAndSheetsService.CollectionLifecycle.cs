using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.Workspaces;

namespace SkiliteScholar.Infrastructure.Questionnaires;

public sealed partial class GoogleFormsAndSheetsService
{
    /// <summary>Explicitly opens or closes an already published collection without deleting its form or local responses.</summary>
    public async Task<GooglePublicationOutcome> SetCollectionOpenAsync(Guid workspaceId, Guid publicationId, int expectedVersion,
        bool acceptingResponses, bool externalActionsAuthorized, CancellationToken cancellationToken = default)
    {
        if (!externalActionsAuthorized) throw new InvalidOperationException("Explicit researcher confirmation is required before changing external collection.");
        if (directGoogleOptions?.IsConfigured != true) throw new InvalidOperationException("The direct desktop Google OAuth client is required.");
        var actor = await AuthorizeCollectionOwnerAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var p = await db.GoogleQuestionnairePublications.SingleOrDefaultAsync(p => p.Id == publicationId && p.ResearcherId == actor
            && p.WorkspaceId == workspaceId, cancellationToken).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
        var q = await LoadQuestionnaireGraphAsync(db, workspaceId, actor, p.QuestionnaireId, cancellationToken).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
        if (q.Status == QuestionnaireStatus.Archived || await db.Workspaces.AnyAsync(w => w.Id == workspaceId && w.Status == WorkspaceStatus.Archived, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("Archived research is read-only.");
        if (p.Version != expectedVersion) throw new InvalidOperationException("The collection state changed. Refresh it before confirming this action.");
        if (p.PublicationState != GooglePublicationState.Published || p.ExternalFormId is null)
            throw new InvalidOperationException("Reconcile the publication before changing collection.");
        var account = await googleOAuth.GetConnectionStatusAsync(cancellationToken).ConfigureAwait(false);
        CheckCollectionActor(actor);
        if (!string.Equals(account.ConnectedEmail, p.DestinationAccount, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Reconnect the collection's destination account.");
        var token = await googleOAuth.GetValidAccessTokenAsync(GoogleScopeSelection.AppCreatedFiles, cancellationToken).ConfigureAwait(false);
        CheckCollectionActor(actor);
        var op = new GoogleCollectionOperation { Id = Guid.NewGuid(), ResearcherId = actor, WorkspaceId = workspaceId, QuestionnaireId = q.Id,
            PublicationId = p.Id, Kind = GoogleCollectionOperationKind.ChangeCollection, State = GoogleCollectionOperationState.Running,
            OperationKey = $"collection:{p.Id:N}:{expectedVersion}:{acceptingResponses}", Stage = "VerifyingCollection",
            RequestJson = JsonSerializer.Serialize(new { acceptingResponses, expectedVersion }, CollectionJson),
            CreatedUtc = timeProvider.GetUtcNow().UtcDateTime, UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime, Version = 1 };
        p.Version++; db.GoogleCollectionOperations.Add(op);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var transport = new GoogleCollectionTransport(httpClient);
        var endpoint = FormsApiBase + "/" + p.ExternalFormId;
        try
        {
            using var current = await transport.SendAsync(HttpMethod.Get, new(endpoint), token, cancellationToken: cancellationToken).ConfigureAwait(false);
            var form = JsonNode.Parse(current.RootElement.GetRawText())!.AsObject();
            var plan = JsonSerializer.Deserialize<GooglePublicationReadiness>(p.PlanJson, CollectionJson)!;
            if (form["formId"]?.GetValue<string>() != p.ExternalFormId) throw new InvalidOperationException("The external collection identity was not confirmed.");
            if (acceptingResponses)
            {
                var actualMap = GooglePublicationDocument.Verify(plan, form, true);
                if (!actualMap.SequenceEqual(JsonSerializer.Deserialize<GoogleExternalQuestionMap[]>(p.ExternalQuestionMapJson, CollectionJson)!))
                    throw new InvalidOperationException("External question identities changed. Reconcile before reopening collection.");
                var expectedEmail = p.VerifiedExternalJson is null ? null : JsonNode.Parse(p.VerifiedExternalJson)?["settings"]?["emailCollectionType"]?.GetValue<string>();
                if (expectedEmail is null || form["settings"]?["emailCollectionType"]?.GetValue<string>() != expectedEmail)
                    throw new InvalidOperationException("External email collection differs from its verified privacy setting. Review it before reopening collection.");
            }
            if (ReadGoogleCollectionState(form) == GoogleCollectionState.Unknown)
                throw new InvalidOperationException("Google did not expose a controllable publication state for this form.");
            CheckCollectionActor(actor);
            op.Stage = "ChangingExternalCollection"; op.Version++; op.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            var body = new JsonObject { ["publishSettings"] = new JsonObject { ["publishState"] = new JsonObject
                { ["isPublished"] = true, ["isAcceptingResponses"] = acceptingResponses } }, ["updateMask"] = "publishState" };
            using (await transport.SendAsync(HttpMethod.Post, new(endpoint + ":setPublishSettings"), token, body.ToJsonString(), cancellationToken).ConfigureAwait(false)) { }
            using var verified = await transport.SendAsync(HttpMethod.Get, new(endpoint), token, cancellationToken: cancellationToken).ConfigureAwait(false);
            var readback = JsonNode.Parse(verified.RootElement.GetRawText())!.AsObject();
            var state = ReadGoogleCollectionState(readback);
            if (state != (acceptingResponses ? GoogleCollectionState.AcceptingResponses : GoogleCollectionState.Closed))
                throw new InvalidOperationException("The requested collection setting was not confirmed by read-back.");
            CheckCollectionActor(actor);
            p.CollectionState = state; p.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime; p.Version++;
            op.State = GoogleCollectionOperationState.Completed; op.Stage = "CollectionSettingVerified"; op.Version++;
            op.CompletedUtc = p.UpdatedUtc; op.UpdatedUtc = p.UpdatedUtc;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            memoryCache.InvalidateWorkspace(workspaceId);
            return new(true, MapPublication(p), op.Id, false, acceptingResponses ? "Google confirmed that collection is accepting responses." : "Google confirmed that collection is closed. Existing forms and response data were retained.");
        }
        catch (Exception ex) when (ex is GoogleCollectionTransportException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException or JsonException)
        {
            var uncertain = op.Stage == "ChangingExternalCollection";
            if (uncertain) p.CollectionState = GoogleCollectionState.Unknown;
            p.Version++; p.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
            op.State = uncertain ? GoogleCollectionOperationState.Uncertain : GoogleCollectionOperationState.Failed;
            op.SafeError = "The collection change did not reach verified completion. Refresh the existing form's status before retrying.";
            op.CompletedUtc = p.UpdatedUtc; op.UpdatedUtc = p.UpdatedUtc; op.Version++;
            await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            memoryCache.InvalidateWorkspace(workspaceId);
            return new(false, MapPublication(p), op.Id, uncertain, op.SafeError);
        }
    }
}
