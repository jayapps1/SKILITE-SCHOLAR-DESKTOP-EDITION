using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.Workspaces;

namespace SkiliteScholar.Infrastructure.Questionnaires;

public sealed partial class GoogleFormsAndSheetsService
{
    /// <summary>Reconciles known resources or an exact private recovery marker; never guesses that a lost create failed.</summary>
    public async Task<GooglePublicationOutcome> ReconcilePublicationAsync(Guid workspaceId, Guid publicationId,
        bool externalActionsAuthorized, CancellationToken cancellationToken = default)
    {
        var actor = await AuthorizeCollectionOwnerAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        if (directGoogleOptions?.IsConfigured != true) throw new InvalidOperationException("The direct desktop Google OAuth client is required.");
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var p = await db.GoogleQuestionnairePublications.SingleOrDefaultAsync(p => p.Id == publicationId
            && p.WorkspaceId == workspaceId && p.ResearcherId == actor, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("This publication is unavailable in the researcher workspace.");
        var q = await LoadQuestionnaireGraphAsync(db, workspaceId, actor, p.QuestionnaireId, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException();
        if (q.Status == QuestionnaireStatus.Archived || await db.Workspaces.AnyAsync(w => w.Id == workspaceId && w.Status == WorkspaceStatus.Archived, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("Archived research is read-only.");
        var op = await db.GoogleCollectionOperations.SingleAsync(o => o.PublicationId == publicationId && o.ResearcherId == actor
            && o.Kind == GoogleCollectionOperationKind.Publish, cancellationToken).ConfigureAwait(false);
        if (op.State == GoogleCollectionOperationState.Running && op.UpdatedUtc > timeProvider.GetUtcNow().UtcDateTime.AddMinutes(-5))
            return new(false, MapPublication(p), op.Id, true, "This publication operation is still running. Wait for its result before recovery.");
        var account = await googleOAuth.GetConnectionStatusAsync(cancellationToken).ConfigureAwait(false);
        CheckCollectionActor(actor);
        if (!string.Equals(account.ConnectedEmail, p.DestinationAccount, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Reconnect the destination account recorded in this publication.");
        var token = await googleOAuth.GetValidAccessTokenAsync(GoogleScopeSelection.AppCreatedFiles, cancellationToken).ConfigureAwait(false);
        CheckCollectionActor(actor);
        var transport = new GoogleCollectionTransport(httpClient);
        if (p.ExternalFormId is null && op.State == GoogleCollectionOperationState.Failed && op.Stage is "Prepared" or "CreateRejected")
        {
            if (!externalActionsAuthorized)
                return new(false, MapPublication(p), op.Id, true, op.Stage == "Prepared"
                    ? "This saved attempt failed before any external create was sent. Review the original confirmation before explicitly retrying it."
                    : "Google explicitly rejected this create request. Review the saved account, permissions and confirmation before authorizing another attempt.");
            var savedPlan = JsonSerializer.Deserialize<GooglePublicationReadiness>(p.PlanJson, CollectionJson)!;
            var savedRequest = JsonSerializer.Deserialize<PublishGoogleQuestionnaireRequest>(op.RequestJson!, CollectionJson)!;
            op.State = GoogleCollectionOperationState.Running; op.CompletedUtc = null; op.SafeError = null; op.Version++; p.Version++;
            p.PublicationState = GooglePublicationState.Preparing;
            op.UpdatedUtc = p.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return await ExecuteNewPublicationAsync(db, p, op, savedPlan, savedRequest.Options, actor, cancellationToken).ConfigureAwait(false);
        }
        if (p.ExternalFormId is null)
        {
            var marker = RecoveryDocumentTitle(p.Id);
            var query = "name = '" + marker + "' and mimeType = 'application/vnd.google-apps.form' and trashed = false";
            var uri = "https://www.googleapis.com/drive/v3/files?pageSize=2&fields=files(id,name,mimeType),nextPageToken,incompleteSearch&q=" + Uri.EscapeDataString(query);
            using var result = await transport.SendAsync(HttpMethod.Get, new(uri), token, cancellationToken: cancellationToken).ConfigureAwait(false);
            var listing = JsonNode.Parse(result.RootElement.GetRawText())!.AsObject();
            if (listing["incompleteSearch"]?.GetValue<bool>() == true || !string.IsNullOrEmpty(listing["nextPageToken"]?.GetValue<string>())
                || listing["files"] is not JsonArray files || files.Count != 1
                || files[0]?["name"]?.GetValue<string>() != marker
                || files[0]?["mimeType"]?.GetValue<string>() != "application/vnd.google-apps.form")
                return new(false, MapPublication(p), op.Id, true,
                    "The lost create could not be matched to exactly one accessible recovery marker. No new form was created; retry reconciliation after checking the destination account.");
            var id = files[0]?["id"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(id) || !RawGoogleIdRegex().IsMatch(id))
                return new(false, MapPublication(p), op.Id, true, "Google did not return a valid recoverable form identity. No new form was created.");
            CheckCollectionActor(actor);
            p.ExternalFormId = op.KnownExternalId = id;
            p.EditorUri = "https://docs.google.com/forms/d/" + id + "/edit";
            p.Version++; op.Version++; op.Stage = "ResourceRecovered";
            p.UpdatedUtc = op.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        var plan = JsonSerializer.Deserialize<GooglePublicationReadiness>(p.PlanJson, CollectionJson)
            ?? throw new InvalidOperationException("The saved publication plan could not be read.");
        var request = JsonSerializer.Deserialize<PublishGoogleQuestionnaireRequest>(op.RequestJson!, CollectionJson)
            ?? throw new InvalidOperationException("The saved publication confirmation could not be read.");
        using var metadata = await transport.SendAsync(HttpMethod.Get, new(FormsApiBase + "/" + p.ExternalFormId), token,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        var form = JsonNode.Parse(metadata.RootElement.GetRawText())!.AsObject();
        CheckCollectionActor(actor);
        if (form["formId"]?.GetValue<string>() != p.ExternalFormId)
            throw new InvalidOperationException("Google returned a different resource identity. Recovery was stopped.");
        if (p.PublicationState == GooglePublicationState.Published)
        {
            try { GooglePublicationDocument.Verify(plan, form, true, request.Options); }
            catch (InvalidOperationException)
            { return new(false, MapPublication(p), op.Id, true, "The external form differs from the publication snapshot. Review the change before collection."); }
            p.CollectionState = ReadGoogleCollectionState(form);
            p.VerifiedExternalJson = form.ToJsonString(); p.ExternalRevisionId = form["revisionId"]?.GetValue<string>();
            p.Version++; p.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            memoryCache.InvalidateWorkspace(workspaceId);
            return new(true, MapPublication(p), op.Id, false, "The existing form was read back. Its collection status reflects the current external setting; no external setting was changed.");
        }
        if (!externalActionsAuthorized)
            return new(false, MapPublication(p), op.Id, true,
                "The resource identity was recovered. Review the saved instrument/account/settings and explicitly authorize completion of this existing form.");
        CheckCollectionActor(actor);
        op.State = GoogleCollectionOperationState.Running; op.CompletedUtc = null; op.SafeError = null; op.Stage = "RecoveryClaimed";
        p.PublicationState = GooglePublicationState.Preparing;
        op.UpdatedUtc = p.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime; op.Version++; p.Version++;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            memoryCache.InvalidateWorkspace(workspaceId);
        return await ExecuteNewPublicationAsync(db, p, op, plan, request.Options, actor, cancellationToken).ConfigureAwait(false);
    }

    private static GoogleCollectionState ReadGoogleCollectionState(JsonObject form)
    {
        if (form["publishSettings"]?["publishState"] is not JsonObject state
            || state["isPublished"] is not JsonValue published || !published.TryGetValue<bool>(out var isPublished))
            return GoogleCollectionState.Unknown;
        if (!isPublished) return GoogleCollectionState.NotStarted;
        return state["isAcceptingResponses"]?.GetValue<bool>() == true ? GoogleCollectionState.AcceptingResponses : GoogleCollectionState.Closed;
    }
}
