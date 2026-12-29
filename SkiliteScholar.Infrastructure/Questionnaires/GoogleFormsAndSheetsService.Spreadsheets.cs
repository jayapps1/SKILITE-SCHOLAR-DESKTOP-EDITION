using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Questionnaires;

public sealed partial class GoogleFormsAndSheetsService
{
    private static readonly string[] MirrorHeaders = ["SkiliteEventId", "SourceFormId", "ExternalResponseId", "LastSubmittedUtc", "Status", "InstrumentRevision", "RawAnswersJson"];

    /// <summary>
    /// Native linkage is read back from Forms, never inferred from a created spreadsheet.
    /// Independent mirrors are explicitly labelled append-only response-version histories.
    /// </summary>
    public async Task<GooglePublicationOutcome> ConnectSpreadsheetAsync(GoogleSpreadsheetConnectionRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await AuthorizeCollectionOwnerAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        if (directGoogleOptions?.IsConfigured != true) throw new InvalidOperationException("The direct desktop Google OAuth client is required.");
        if (request.Mode == GoogleSpreadsheetMode.IndependentMirror && !request.ExternalActionsAuthorized)
            throw new InvalidOperationException("Explicit researcher authorization is required before creating or writing an independent Google spreadsheet mirror.");
        if (request.Mode == GoogleSpreadsheetMode.None) throw new InvalidOperationException("Choose an explicit spreadsheet connection mode. No external resource will be deleted.");
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var p = await db.GoogleQuestionnairePublications.SingleOrDefaultAsync(p => p.Id == request.PublicationId && p.ResearcherId == actor
            && p.WorkspaceId == request.WorkspaceId, cancellationToken).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
        var q = await LoadQuestionnaireGraphAsync(db, request.WorkspaceId, actor, p.QuestionnaireId, cancellationToken).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
        if (q.Status == QuestionnaireStatus.Archived || await db.Workspaces.AnyAsync(w => w.Id == request.WorkspaceId && w.Status == WorkspaceStatus.Archived, cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("Archived research is read-only.");
        if (p.Version != request.ExpectedPublicationVersion) throw new InvalidOperationException("The collection changed. Refresh before connecting its spreadsheet.");
        if (p.PublicationState != GooglePublicationState.Published || p.ExternalFormId is null)
            throw new InvalidOperationException("Reconcile the published form before connecting its spreadsheet.");
        var account = await googleOAuth.GetConnectionStatusAsync(cancellationToken).ConfigureAwait(false);
        CheckCollectionActor(actor);
        if (!string.Equals(account.ConnectedEmail, p.DestinationAccount, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Reconnect the publication's destination account.");
        var token = await googleOAuth.GetValidAccessTokenAsync(request.Mode == GoogleSpreadsheetMode.IndependentMirror
            ? GoogleScopeSelection.AppCreatedFiles : GoogleScopeSelection.FormsAndSheets, cancellationToken).ConfigureAwait(false);
        CheckCollectionActor(actor);
        var transport = new GoogleCollectionTransport(httpClient);
        if (request.Mode is GoogleSpreadsheetMode.NativeLinkedVerified or GoogleSpreadsheetMode.ExistingReadOnly)
        {
            var id = request.SpreadsheetId;
            if (string.IsNullOrWhiteSpace(id) || !RawGoogleIdRegex().IsMatch(id)) throw new ArgumentException("Choose a valid authorised spreadsheet identity.");
            using var sheet = await transport.SendAsync(HttpMethod.Get, new(SheetsApiBase + "/" + id + "?fields=spreadsheetId,properties(title),sheets(properties)"), token,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (sheet.RootElement.GetProperty("spreadsheetId").GetString() != id) throw new InvalidOperationException("The spreadsheet identity could not be verified.");
            if (request.Mode == GoogleSpreadsheetMode.NativeLinkedVerified)
            {
                using var form = await transport.SendAsync(HttpMethod.Get, new(FormsApiBase + "/" + p.ExternalFormId), token,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                if (!form.RootElement.TryGetProperty("linkedSheetId", out var linked) || linked.GetString() != id)
                    return new(false, MapPublication(p), null, false,
                        "Forms did not report this spreadsheet as its native response destination. Configure native linkage in Google or with the reviewed optional setup script, then verify again. An independent mirror remains a separate mode.");
            }
            CheckCollectionActor(actor);
            p.SpreadsheetId = id; p.SpreadsheetMode = request.Mode; p.WorksheetId = null; p.WorksheetTitle = null;
            p.Version++; p.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
            db.GoogleCollectionOperations.Add(new() { Id = Guid.NewGuid(), ResearcherId = actor, WorkspaceId = p.WorkspaceId, QuestionnaireId = q.Id,
                PublicationId = p.Id, Kind = GoogleCollectionOperationKind.Spreadsheet, State = GoogleCollectionOperationState.Completed,
                OperationKey = "sheet-verify:" + Guid.NewGuid().ToString("N"), Stage = request.Mode.ToString(), KnownExternalId = id,
                CreatedUtc = p.UpdatedUtc, UpdatedUtc = p.UpdatedUtc, CompletedUtc = p.UpdatedUtc, Version = 1 });
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return new(true, MapPublication(p), null, false, request.Mode == GoogleSpreadsheetMode.NativeLinkedVerified
                ? "Forms confirmed this native linked spreadsheet. Google controls its response worksheet; Skilite did not overwrite it."
                : "The authorised spreadsheet is connected read-only. It is not represented as a native Forms response destination.");
        }
        if (request.Mode != GoogleSpreadsheetMode.IndependentMirror) throw new ArgumentException("Unknown spreadsheet connection mode.");
        if (p.SpreadsheetId is not null && p.SpreadsheetMode != GoogleSpreadsheetMode.IndependentMirror
            || request.SpreadsheetId is not null && request.SpreadsheetId != p.SpreadsheetId)
            throw new InvalidOperationException("An independent mirror may only write its own dedicated spreadsheet. Existing unrelated sheets are not write targets.");

        var bootstrapKey = "mirror-create:" + p.Id.ToString("N");
        var bootstrap = await db.GoogleCollectionOperations.SingleOrDefaultAsync(o => o.ResearcherId == actor && o.OperationKey == bootstrapKey, cancellationToken).ConfigureAwait(false);
        if (p.SpreadsheetId is null)
        {
            var marker = "Skilite response mirror " + p.Id.ToString("N");
            if (bootstrap is not null)
            {
                if (bootstrap.KnownExternalId is not null) p.SpreadsheetId = bootstrap.KnownExternalId;
                else
                {
                    var query = "name = '" + marker + "' and mimeType = 'application/vnd.google-apps.spreadsheet' and trashed = false";
                    using var found = await transport.SendAsync(HttpMethod.Get,
                        new("https://www.googleapis.com/drive/v3/files?pageSize=2&fields=files(id,name,mimeType),nextPageToken,incompleteSearch&q=" + Uri.EscapeDataString(query)), token,
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                    var listing = JsonNode.Parse(found.RootElement.GetRawText())!.AsObject();
                    if (listing["incompleteSearch"]?.GetValue<bool>() == true || !string.IsNullOrEmpty(listing["nextPageToken"]?.GetValue<string>())
                        || listing["files"] is not JsonArray matches || matches.Count != 1 || matches[0]?["name"]?.GetValue<string>() != marker)
                        return new(false, MapPublication(p), bootstrap.Id, true, "The uncertain mirror create did not match exactly one recovery marker. No additional spreadsheet was created.");
                    p.SpreadsheetId = matches[0]?["id"]?.GetValue<string>();
                    if (p.SpreadsheetId is null || !RawGoogleIdRegex().IsMatch(p.SpreadsheetId)) throw new InvalidOperationException("The recovered spreadsheet identity is invalid.");
                    bootstrap.KnownExternalId = p.SpreadsheetId;
                }
            }
            else
            {
                bootstrap = new() { Id = Guid.NewGuid(), ResearcherId = actor, WorkspaceId = p.WorkspaceId, QuestionnaireId = q.Id, PublicationId = p.Id,
                    Kind = GoogleCollectionOperationKind.Spreadsheet, State = GoogleCollectionOperationState.Running, OperationKey = bootstrapKey,
                    Stage = "CreatingIndependentMirror", CreatedUtc = timeProvider.GetUtcNow().UtcDateTime, UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime, Version = 1 };
                db.GoogleCollectionOperations.Add(bootstrap); p.Version++;
                CheckCollectionActor(actor);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    var create = new JsonObject { ["properties"] = new JsonObject { ["title"] = marker },
                        ["sheets"] = new JsonArray(new JsonObject { ["properties"] = new JsonObject { ["sheetId"] = 0, ["title"] = "SkiliteResponses" } }) };
                    using var created = await transport.SendAsync(HttpMethod.Post, new(SheetsApiBase), token, create.ToJsonString(), cancellationToken).ConfigureAwait(false);
                    var id = created.RootElement.TryGetProperty("spreadsheetId", out var externalId) ? externalId.GetString() : null;
                    if (id is null || !RawGoogleIdRegex().IsMatch(id)) throw new GoogleCollectionTransportException("The mirror create did not return a verifiable identity.", null, true);
                    p.SpreadsheetId = bootstrap.KnownExternalId = id;
                    bootstrap.Stage = "MirrorResourceCreated"; bootstrap.Version++; p.Version++;
                    await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is GoogleCollectionTransportException or OperationCanceledException)
                {
                    bootstrap.State = GoogleCollectionOperationState.Uncertain; bootstrap.SafeError = "The mirror create outcome requires reconciliation. No automatic duplicate create is permitted.";
                    bootstrap.Version++; await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
                    return new(false, MapPublication(p), bootstrap.Id, true, bootstrap.SafeError);
                }
            }
            p.SpreadsheetMode = GoogleSpreadsheetMode.IndependentMirror; p.WorksheetId = 0; p.WorksheetTitle = "SkiliteResponses"; p.Version++;
            bootstrap.State = GoogleCollectionOperationState.Completed; bootstrap.Stage = "MirrorIdentityRecorded"; bootstrap.Version++;
            bootstrap.CompletedUtc = bootstrap.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
            CheckCollectionActor(actor);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        var range = Uri.EscapeDataString("'SkiliteResponses'!A:G");
        var valuesEndpoint = SheetsApiBase + "/" + p.SpreadsheetId + "/values/" + range;
        using var currentValues = await transport.SendAsync(HttpMethod.Get, new(valuesEndpoint + "?valueRenderOption=FORMULA"), token,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        var current = JsonNode.Parse(currentValues.RootElement.GetRawText())!.AsObject();
        var existingRows = current["values"] as JsonArray ?? [];
        var knownEvents = new HashSet<string>(StringComparer.Ordinal);
        if (existingRows.Count > 0)
        {
            if (existingRows[0] is not JsonArray header || !header.Select(c => c?.GetValue<string>() ?? "").SequenceEqual(MirrorHeaders))
                return new(false, MapPublication(p), null, true, "The independent mirror header was changed externally. No existing cells were overwritten.");
            foreach (var row in existingRows.Skip(1))
            {
                if (row is not JsonArray cells || cells.Count < 7 || cells[0]?.GetValue<string>() is not { } eventId
                    || !knownEvents.Add(eventId) || cells[1]?.GetValue<string>() != p.ExternalFormId
                    || eventId != GooglePublicationCompiler.Hash(cells.Skip(1).Select(c => c?.GetValue<string>() ?? "").ToArray()))
                    return new(false, MapPublication(p), null, true, "The mirror contains unrecognised or duplicate event identities. Review it before appending; existing rows were preserved.");
            }
        }
        if (p.LastMirrorFingerprint is not null && p.LastMirrorFingerprint != GooglePublicationCompiler.Hash(existingRows.ToJsonString()))
        {
            var interrupted = await db.GoogleCollectionOperations.AsNoTracking().Where(o => o.PublicationId == p.Id && o.ResearcherId == actor
                && o.Kind == GoogleCollectionOperationKind.Spreadsheet && o.State == GoogleCollectionOperationState.Uncertain && o.RequestJson != null)
                .Select(o => o.RequestJson!).ToListAsync(cancellationToken).ConfigureAwait(false);
            var recoveredPrefix = interrupted.Any(json =>
            {
                var saved = JsonNode.Parse(json)!.AsObject();
                var count = saved["baseRows"]!.GetValue<int>();
                if (count > existingRows.Count || saved["baseFingerprint"]?.GetValue<string>() != p.LastMirrorFingerprint) return false;
                var prefix = new JsonArray(existingRows.Take(count).Select(r => r?.DeepClone()).ToArray());
                var intended = saved["eventIds"]!.AsArray().Select(n => n!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
                return GooglePublicationCompiler.Hash(prefix.ToJsonString()) == p.LastMirrorFingerprint
                    && existingRows.Skip(count).All(row => intended.Contains(row![0]!.GetValue<string>()));
            });
            if (!recoveredPrefix) return new(false, MapPublication(p), null, true,
                "The mirror changed outside its recorded append operations. Review those changes; no existing cells were overwritten.");
        }
        var pending = new List<string[]>();
        if (existingRows.Count == 0) pending.Add(MirrorHeaders);
        foreach (var respondent in q.Respondents.Where(r => r.ExternalSourceResourceId == p.ExternalFormId).OrderBy(r => r.ExternalResponseId, StringComparer.Ordinal))
        {
            var raw = JsonSerializer.Serialize(respondent.Values.OrderBy(v => v.QuestionId).ToDictionary(v => v.QuestionId, v => v.RawValue), CollectionJson);
            var status = (p.IsSimulated ? "SIMULATED / " : "") + (respondent.IsRemoteDeletedPendingReview ? "Unavailable remotely; retained" : respondent.ParticipationState.ToString());
            var values = new[] { p.ExternalFormId!, respondent.ExternalResponseId!, respondent.ExternalLastSubmittedUtc?.ToString("O") ?? "", status,
                respondent.InstrumentRevisionId?.ToString("N") ?? "Legacy unpinned", raw };
            var eventId = GooglePublicationCompiler.Hash(values);
            if (!knownEvents.Contains(eventId)) pending.Add([eventId, .. values]);
        }
        if (pending.Count == 0)
        {
            var uncertain = await db.GoogleCollectionOperations.Where(o => o.PublicationId == p.Id && o.ResearcherId == actor
                && o.Kind == GoogleCollectionOperationKind.Spreadsheet && o.State == GoogleCollectionOperationState.Uncertain && o.RequestJson != null)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var old in uncertain)
            {
                var expectedEvents = JsonNode.Parse(old.RequestJson!)!["eventIds"]?.AsArray();
                if (expectedEvents is null || expectedEvents.Any(id => !knownEvents.Contains(id!.GetValue<string>()))) continue;
                old.State = GoogleCollectionOperationState.Completed; old.Stage = "RecoveredByReadback"; old.Version++;
                old.SafeError = null; old.CompletedUtc = old.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
            }
            if (uncertain.Count > 0)
            {
                p.LastMirrorFingerprint = GooglePublicationCompiler.Hash(existingRows.ToJsonString()); p.Version++;
                CheckCollectionActor(actor); await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            return new(true, MapPublication(p), null, false, "The append-only independent mirror already contains these response versions. It is not native Forms linkage.");
        }
        var operationKey = "mirror-append:" + p.Id.ToString("N") + ":" + GooglePublicationCompiler.Hash(pending);
        var receipt = await db.GoogleCollectionOperations.SingleOrDefaultAsync(o => o.ResearcherId == actor && o.OperationKey == operationKey, cancellationToken).ConfigureAwait(false);
        if (receipt is { State: GoogleCollectionOperationState.Running } && receipt.UpdatedUtc > timeProvider.GetUtcNow().UtcDateTime.AddMinutes(-5))
            return new(false, MapPublication(p), receipt.Id, true, "This mirror append is still running. Reconcile its receipt before another attempt.");
        if (receipt is null)
        {
            receipt = new() { Id = Guid.NewGuid(), ResearcherId = actor, WorkspaceId = p.WorkspaceId, QuestionnaireId = q.Id, PublicationId = p.Id,
                Kind = GoogleCollectionOperationKind.Spreadsheet, State = GoogleCollectionOperationState.Running, OperationKey = operationKey,
                RequestJson = JsonSerializer.Serialize(new { baseRows = existingRows.Count, baseFingerprint = p.LastMirrorFingerprint,
                    eventIds = pending.Where(r => r != MirrorHeaders).Select(r => r[0]).ToArray() }, CollectionJson),
                Stage = "AppendingMirrorEvents", CreatedUtc = timeProvider.GetUtcNow().UtcDateTime, UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime, Version = 1 };
            db.GoogleCollectionOperations.Add(receipt);
        }
        else { receipt.State = GoogleCollectionOperationState.Running; receipt.Version++; receipt.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime; }
        p.Version++; CheckCollectionActor(actor);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Insert new history rows only. External edits and existing responses are never overwritten.
            // Bounded requests avoid an oversized all-or-nothing write; receipts and stable event IDs support recovery.
            var chunk = new List<string[]>(); var bytes = 0;
            foreach (var row in pending)
            {
                var size = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(row, CollectionJson));
                if (size > 1_500_000) throw new InvalidOperationException("A response mirror event exceeds the safe Sheets request size.");
                if (bytes + size > 1_500_000 && chunk.Count > 0) { await AppendAsync(chunk).ConfigureAwait(false); chunk.Clear(); bytes = 0; }
                chunk.Add(row); bytes += size;
            }
            if (chunk.Count > 0) await AppendAsync(chunk).ConfigureAwait(false);
            using var verified = await transport.SendAsync(HttpMethod.Get, new(valuesEndpoint + "?valueRenderOption=FORMULA"), token, cancellationToken: cancellationToken).ConfigureAwait(false);
            var finalRows = JsonNode.Parse(verified.RootElement.GetRawText())!["values"]!.AsArray();
            var ids = finalRows.Skip(1).Select(r => r?[0]?.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
            if (pending.Where(r => r != MirrorHeaders).Any(r => !ids.Contains(r[0]))) throw new InvalidOperationException("Appended mirror events were not verified by read-back.");
            CheckCollectionActor(actor);
            p.LastMirrorFingerprint = GooglePublicationCompiler.Hash(finalRows.ToJsonString()); p.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime; p.Version++;
            receipt.State = GoogleCollectionOperationState.Completed; receipt.Stage = "MirrorEventsVerified"; receipt.Version++;
            receipt.UpdatedUtc = p.UpdatedUtc; receipt.CompletedUtc = p.UpdatedUtc;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return new(true, MapPublication(p), receipt.Id, false,
                "Independent append-only response-version mirror verified. Edited responses add new event rows, so sheet event-row counts can exceed distinct Forms responses. This is not native Forms linkage.");
        }
        catch (Exception ex) when (ex is GoogleCollectionTransportException or InvalidOperationException or OperationCanceledException or JsonException)
        {
            receipt.State = GoogleCollectionOperationState.Uncertain; receipt.SafeError = "The mirror append requires reconciliation. Existing rows were not overwritten; retry reads stable event identities before appending missing versions.";
            receipt.Version++; await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            return new(false, MapPublication(p), receipt.Id, true, receipt.SafeError);
        }
        async Task AppendAsync(List<string[]> rows)
        {
            CheckCollectionActor(actor);
            var body = JsonSerializer.Serialize(new { range = "'SkiliteResponses'!A:G", majorDimension = "ROWS", values = rows }, CollectionJson);
            using (await transport.SendAsync(HttpMethod.Post, new(valuesEndpoint + ":append?valueInputOption=RAW&insertDataOption=INSERT_ROWS"), token, body, cancellationToken).ConfigureAwait(false)) { }
        }
    }
}
