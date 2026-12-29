using System.Globalization;
using System.Net;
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
    public async Task<GooglePublicationSyncOutcome> SynchronizeAsync(SynchronizeGooglePublicationRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.OperationId == Guid.Empty) throw new ArgumentException("A stable synchronization operation identity is required.");
        var actor = await AuthorizeCollectionOwnerAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        if (directGoogleOptions?.IsConfigured != true)
            throw new InvalidOperationException("Restore the direct desktop Google OAuth configuration before synchronizing this publication. A platform connection is not a Google API credential.");
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var publication = await db.GoogleQuestionnairePublications.SingleOrDefaultAsync(p => p.Id == request.PublicationId
            && p.ResearcherId == actor && p.WorkspaceId == request.WorkspaceId, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("This collection is unavailable in the researcher workspace.");
        var q = await LoadQuestionnaireGraphAsync(db, request.WorkspaceId, actor, publication.QuestionnaireId, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("The collection questionnaire is unavailable.");
        if (await db.Workspaces.AnyAsync(w => w.Id == request.WorkspaceId && w.Status == WorkspaceStatus.Archived, cancellationToken).ConfigureAwait(false)
            || q.Status == QuestionnaireStatus.Archived) throw new InvalidOperationException("Archived research is read-only.");
        var previous = await db.GoogleCollectionOperations.AsNoTracking().SingleOrDefaultAsync(o => o.Id == request.OperationId
            && o.ResearcherId == actor && o.PublicationId == publication.Id, cancellationToken).ConfigureAwait(false);
        CheckCollectionActor(actor);
        if (previous is { State: GoogleCollectionOperationState.Completed, OutcomeJson: not null })
            return JsonSerializer.Deserialize<GooglePublicationSyncOutcome>(previous.OutcomeJson, CollectionJson)!;
        if (previous is not null) return EmptySync(request.OperationId, "This synchronization identity already has a saved operation. Review its history before starting a new attempt.");
        if (publication.PublicationState != GooglePublicationState.Published || string.IsNullOrWhiteSpace(publication.ExternalFormId))
            return EmptySync(request.OperationId, "Reconcile the publication before synchronizing its responses.");
        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (publication.ActiveSyncOperationId.HasValue && publication.SyncLeaseUntilUtc > now)
            return EmptySync(request.OperationId, "Another synchronization is already running for this collection.");
        var plan = JsonSerializer.Deserialize<GooglePublicationReadiness>(publication.PlanJson, CollectionJson)
            ?? throw new InvalidOperationException("The immutable publication plan could not be read.");
        var publishRequest = await db.GoogleCollectionOperations.AsNoTracking().Where(o => o.PublicationId == publication.Id
            && o.ResearcherId == actor && o.Kind == GoogleCollectionOperationKind.Publish).Select(o => o.RequestJson)
            .SingleAsync(cancellationToken).ConfigureAwait(false);
        var options = JsonSerializer.Deserialize<PublishGoogleQuestionnaireRequest>(publishRequest!, CollectionJson)!.Options;
        var operation = new GoogleCollectionOperation
        {
            Id = request.OperationId, ResearcherId = actor, WorkspaceId = request.WorkspaceId, QuestionnaireId = publication.QuestionnaireId,
            PublicationId = publication.Id, Kind = GoogleCollectionOperationKind.Synchronize, State = GoogleCollectionOperationState.Running,
            OperationKey = "sync:" + publication.Id.ToString("N") + ":" + request.OperationId.ToString("N"), Stage = "Retrieving",
            CreatedUtc = now, UpdatedUtc = now, Version = 1
        };
        publication.ActiveSyncOperationId = operation.Id; publication.SyncLeaseUntilUtc = now.AddMinutes(5);
        publication.SynchronizationState = GoogleSynchronizationState.Running; publication.Version++;
        db.GoogleCollectionOperations.Add(operation);
        CheckCollectionActor(actor);
        try { await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false); }
        catch (DbUpdateException) { return EmptySync(request.OperationId, "Another collection operation acquired the synchronization claim. Refresh its history."); }
        try
        {
            var token = await googleOAuth.GetValidAccessTokenAsync(GoogleScopeSelection.FormsReadOnly, cancellationToken).ConfigureAwait(false);
            var account = await googleOAuth.GetConnectionStatusAsync(cancellationToken).ConfigureAwait(false);
            CheckCollectionActor(actor);
            if (!string.Equals(account.ConnectedEmail, publication.DestinationAccount, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("Reconnect the publication's destination Google account.");
            var transport = new GoogleCollectionTransport(httpClient);
            using var metadata = await transport.SendAsync(HttpMethod.Get, new(FormsApiBase + "/" + publication.ExternalFormId), token,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            var form = JsonNode.Parse(metadata.RootElement.GetRawText())!.AsObject();
            CheckCollectionActor(actor);
            try
            {
                if (form["formId"]?.GetValue<string>() != publication.ExternalFormId)
                    throw new InvalidOperationException("The external resource identity differs from the collection.");
                var verifiedMap = GooglePublicationDocument.Verify(plan, form, true, options);
                var expectedMap = JsonSerializer.Deserialize<GoogleExternalQuestionMap[]>(publication.ExternalQuestionMapJson, CollectionJson)!;
                if (!verifiedMap.SequenceEqual(expectedMap))
                    throw new InvalidOperationException("External question identities changed and require explicit reconciliation.");
            }
            catch (InvalidOperationException)
            {
                await RecordCollectionStructureConflictAsync(actor, publication, operation.Id, form, cancellationToken).ConfigureAwait(false);
                return EmptySync(operation.Id, "The external form differs from its published snapshot. A three-way conflict was saved; no responses or questionnaire wording were overwritten.");
            }
            DateTime? cursor = null;
            var full = request.FullReconciliation || !publication.LastSuccessfulSyncUtc.HasValue;
            if (!full && DateTime.TryParse(publication.ResponseCursor, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var savedCursor)) cursor = savedCursor;
            var batch = await new GoogleCollectionResponseReader(transport).ReadAsync(publication.ExternalFormId, token, cursor, cancellationToken).ConfigureAwait(false);
            CheckCollectionActor(actor);
            using var checkedAgain = await transport.SendAsync(HttpMethod.Get, new(FormsApiBase + "/" + publication.ExternalFormId), token,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            var finalForm = JsonNode.Parse(checkedAgain.RootElement.GetRawText())!.AsObject();
            try
            {
                if (finalForm["formId"]?.GetValue<string>() != publication.ExternalFormId)
                    throw new InvalidOperationException("The final external resource identity differs from the publication.");
                var finalMap = GooglePublicationDocument.Verify(plan, finalForm, true, options);
                if (!finalMap.SequenceEqual(JsonSerializer.Deserialize<GoogleExternalQuestionMap[]>(publication.ExternalQuestionMapJson, CollectionJson)!))
                    throw new InvalidOperationException("External identities changed while reading responses.");
            }
            catch (InvalidOperationException)
            {
                await RecordCollectionStructureConflictAsync(actor, publication, operation.Id, finalForm, cancellationToken).ConfigureAwait(false);
                return EmptySync(operation.Id, "The external structure changed during retrieval. A conflict snapshot was saved; no partial response batch was committed.");
            }
            if (form["revisionId"]?.GetValue<string>() != finalForm["revisionId"]?.GetValue<string>())
                throw new InvalidOperationException("The external revision changed during response retrieval. Its cause is not assumed; retry from a stable verified snapshot.");
            CheckCollectionActor(actor);
            return await ApplyCollectionResponsesAsync(actor, publication.Id, operation.Id, plan, batch, full, finalForm, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is GoogleCollectionTransportException or HttpRequestException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException or JsonException or DbUpdateException)
        {
            await FailCollectionSyncAsync(actor, publication.Id, operation.Id, ex is UnauthorizedAccessException
                || ex is GoogleCollectionTransportException { Status: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }, CancellationToken.None).ConfigureAwait(false);
            return EmptySync(operation.Id, "Synchronization did not complete. No partial response batch was committed; existing data and cleaned values remain available.");
        }
    }

    private async Task<GooglePublicationSyncOutcome> ApplyCollectionResponsesAsync(Guid actor, Guid publicationId, Guid operationId,
        GooglePublicationReadiness plan, GoogleCollectionResponseRetrieval batch, bool full, JsonObject verifiedForm, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        var p = await db.GoogleQuestionnairePublications.SingleAsync(x => x.Id == publicationId && x.ResearcherId == actor, ct).ConfigureAwait(false);
        if (p.ActiveSyncOperationId != operationId) throw new InvalidOperationException("The synchronization claim was superseded.");
        var op = await db.GoogleCollectionOperations.SingleAsync(x => x.Id == operationId && x.ResearcherId == actor, ct).ConfigureAwait(false);
        var q = await LoadQuestionnaireGraphAsync(db, p.WorkspaceId, actor, p.QuestionnaireId, ct).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException();
        var map = JsonSerializer.Deserialize<GoogleExternalQuestionMap[]>(p.ExternalQuestionMapJson, CollectionJson)!;
        var sourceRows = q.Respondents.Where(r => r.ExternalSourceResourceId == p.ExternalFormId).ToDictionary(r => r.ExternalResponseId!, StringComparer.Ordinal);
        var routeDetail = QuestionnaireWorkbenchService.MapDetail(q, false) with { Questions = plan.Snapshot.Questions };
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var added = 0; var updated = 0; var overrides = 0; var quarantined = 0; var changed = false;
        var received = batch.UniqueResponses.Select(r => r.ResponseId!).ToHashSet(StringComparer.Ordinal);
        var incomingVariants = batch.Records.Where(r => r.ResponseId is not null).GroupBy(r => r.ResponseId!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(r => r.OriginalJson).Distinct(StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        foreach (var incoming in batch.Records.Where(r => r.ResponseId is null)) Quarantine(incoming, incoming.ReviewReason ?? "Unidentified incoming record");
        foreach (var incoming in batch.UniqueResponses)
        {
            ct.ThrowIfCancellationRequested();
            var answers = TranslateCollectionAnswers(plan, map, incoming);
            if (incoming.RequiresReview || answers is null || answers.Values.Any(v => v?.Length > QuestionnaireResponseValue.MaxValueLength)
                || plan.Snapshot.Questions.Any(item => q.Questions.All(current => current.Id != item.Id)))
            { Quarantine(incoming, incoming.ReviewReason ?? "Incoming answers or historical instrument require explicit review before canonical import."); continue; }
            sourceRows.TryGetValue(incoming.ResponseId!, out var respondent);
            if (respondent is not null && respondent.ExternalLastSubmittedUtc > incoming.LastSubmittedUtc) continue;
            var isNew = respondent is null;
            if (respondent is null)
            {
                respondent = new QuestionnaireRespondent { Id = Guid.NewGuid(), QuestionnaireId = q.Id, InstrumentRevisionId = p.InstrumentRevisionId,
                    RespondentCode = "G-" + Guid.NewGuid().ToString("N"), ExternalResponseId = incoming.ResponseId, ExternalSourceResourceId = p.ExternalFormId,
                    SubmittedTimestampUtc = incoming.SubmittedUtc, CreatedUtc = now, UpdatedUtc = now };
                q.Respondents.Add(respondent); db.QuestionnaireRespondents.Add(respondent); sourceRows.Add(incoming.ResponseId!, respondent);
            }
            var previousState = JsonSerializer.Serialize(new { respondent.Id, respondent.ExternalResponseId, respondent.ExternalSourceResourceId,
                respondent.ExternalLastSubmittedUtc, respondent.IsRemoteDeletedPendingReview, respondent.ParticipationState,
                Values = respondent.Values.Select(v => new { v.QuestionId, v.RawValue, v.CleanedValue, v.HasUserCleanedOverride, v.Disposition, v.ValidationWarning, v.SyncConflictNote }) }, CollectionJson);
            var rowChanged = isNew || respondent.IsRemoteDeletedPendingReview || respondent.ExternalLastSubmittedUtc != incoming.LastSubmittedUtc;
            var participation = ParticipationFor(plan, answers);
            var invalid = false;
            foreach (var item in plan.Snapshot.Questions)
            {
                var raw = answers.GetValueOrDefault(item.Id);
                var value = respondent.Values.SingleOrDefault(v => v.QuestionId == item.Id);
                if (value is null) { value = new() { Id = Guid.NewGuid(), RespondentId = respondent.Id, QuestionId = item.Id }; respondent.Values.Add(value); db.QuestionnaireResponseValues.Add(value); rowChanged = true; }
                if (value.RawValue != raw)
                {
                    rowChanged = true;
                    if (value.HasUserCleanedOverride) { overrides++; value.SyncConflictNote = "The external answer changed after a local cleaned-value decision. Review both preserved values."; }
                    value.RawValue = raw;
                }
                var rules = plan.Snapshot.Design.Items.FirstOrDefault(i => i.QuestionId == item.Id);
                var question = PublishedQuestion(item);
                var clean = value.HasUserCleanedOverride ? value.CleanedValue : null;
                if (!value.HasUserCleanedOverride && rules?.AllowOtherOption == true
                    && QuestionnaireQuestionTypes.AnalysisType(item.QuestionType) == QuestionnaireQuestionType.SingleChoice
                    && !string.IsNullOrWhiteSpace(raw) && item.Options.All(o => o.Label != raw)) clean = rules.OtherOptionLabel + ": " + raw;
                var validated = QuestionnaireWorkbenchService.ValidateAndCleanValue(question, raw, clean, rules);
                if (!value.HasUserCleanedOverride) value.CleanedValue = validated.CleanedValue;
                value.IsMissing = validated.IsMissing;
                value.ValidationWarning = validated.Warning ?? QuestionnaireResponseRules.Validate(item.QuestionType, raw, value.CleanedValue, rules, item.Options.Select(o => o.Label).ToArray());
                value.Disposition = QuestionnaireResponseDisposition.Applicable;
                invalid |= value.ValidationWarning is not null;
                value.UpdatedUtc = now;
            }
            if (participation == QuestionnaireParticipationState.Refused)
            {
                foreach (var value in respondent.Values.Where(v => string.IsNullOrWhiteSpace(v.RawValue)))
                { value.Disposition = QuestionnaireResponseDisposition.SkippedByBranching; value.IsMissing = false; value.ValidationWarning = null; }
            }
            else
            {
                var route = QuestionnaireBranching.Evaluate(routeDetail, plan.Snapshot.Design, answers.Where(a => a.Value is not null).ToDictionary(a => a.Key, a => a.Value!));
                foreach (var value in respondent.Values.Where(v => route.DeliberatelySkippedQuestionIds.Contains(v.QuestionId) && string.IsNullOrWhiteSpace(v.RawValue)))
                { value.Disposition = QuestionnaireResponseDisposition.SkippedByBranching; value.IsMissing = false; value.ValidationWarning = null; }
                invalid = respondent.Values.Any(v => v.ValidationWarning is not null);
            }
            if (invalid && participation is not (QuestionnaireParticipationState.Refused or QuestionnaireParticipationState.AwaitingConsent)) participation = QuestionnaireParticipationState.AwaitingDataReview;
            if (respondent.ParticipationState == QuestionnaireParticipationState.ExcludedByResearcher) participation = respondent.ParticipationState;
            rowChanged |= respondent.ParticipationState != participation;
            respondent.ParticipationState = participation;
            respondent.ExternalLastSubmittedUtc = incoming.LastSubmittedUtc;
            respondent.IsRemoteDeletedPendingReview = false;
            if (rowChanged)
            {
                changed = true; if (isNew) added++; else updated++;
                respondent.UpdatedUtc = now;
                db.GoogleResponseRevisions.Add(new() { Id = Guid.NewGuid(), ResearcherId = actor, WorkspaceId = p.WorkspaceId, QuestionnaireId = q.Id,
                    RespondentId = respondent.Id, ExternalResponseId = incoming.ResponseId, OperationId = operationId, SourceResourceId = p.ExternalFormId!,
                    Reason = isNew ? "Initial external response" : "Before external response reconciliation", CreatedUtc = now,
                    SnapshotJson = JsonSerializer.Serialize(new { Previous = isNew ? null : previousState, Incoming = incoming.OriginalJson,
                        RetrievedVariants = incomingVariants[incoming.ResponseId!].Where(json => json != incoming.OriginalJson).ToArray() }, CollectionJson) });
            }
        }
        if (full && batch.UnidentifiedRecords == 0)
            foreach (var missing in sourceRows.Values.Where(r => !received.Contains(r.ExternalResponseId!) && !r.IsRemoteDeletedPendingReview))
            {
                db.GoogleResponseRevisions.Add(new() { Id = Guid.NewGuid(), ResearcherId = actor, WorkspaceId = p.WorkspaceId, QuestionnaireId = q.Id,
                    RespondentId = missing.Id, ExternalResponseId = missing.ExternalResponseId, OperationId = operationId, SourceResourceId = p.ExternalFormId!,
                    Reason = "Previously available response absent from complete full retrieval; retained pending review", CreatedUtc = now,
                    SnapshotJson = JsonSerializer.Serialize(new { missing.Id, missing.IsRemoteDeletedPendingReview, missing.ExternalLastSubmittedUtc }, CollectionJson) });
                missing.IsRemoteDeletedPendingReview = true; missing.UpdatedUtc = now; updated++; changed = true;
            }
        QuestionnaireWorkbenchService.FlagPotentialDuplicateRespondents(q);
        var relevant = sourceRows.Values.ToArray();
        await db.QuestionnaireInstrumentRevisions.Where(r => r.QuestionnaireId == q.Id).LoadAsync(ct).ConfigureAwait(false);
        using var availability = new InstrumentResponseAvailability(q);
        var analyticalQuestions = q.Questions.Where(QuestionnaireClassification.IsAnalytical).ToArray();
        var historicalReview = relevant.Where(r => analyticalQuestions.Any(item => availability.Get(r, item)
            == QuestionnaireResponseDisposition.HistoricalInstrumentReviewRequired)).Select(r => r.Id).ToHashSet();
        var eligible = relevant.Count(r => QuestionnaireClassification.Eligible(q, r, true) && !historicalReview.Contains(r.Id)
            && analyticalQuestions.Any(item => QuestionnaireQuestionTypes.AnalysisType(item.QuestionType).HasValue
                && availability.Get(r, item) == QuestionnaireResponseDisposition.Applicable
                && r.Values.Any(v => v.QuestionId == item.Id && !v.IsMissing && v.ValidationWarning is null)));
        var counts = new GoogleResponseReconciliation(null, batch.Records.Count, batch.UniqueResponses.Count, null, relevant.Length,
            batch.DuplicateRecords, quarantined + relevant.Count(r => r.ParticipationState == QuestionnaireParticipationState.AwaitingDataReview),
            relevant.Count(r => r.ParticipationState == QuestionnaireParticipationState.Refused),
            relevant.Count(r => !r.IsRemoteDeletedPendingReview && r.ParticipationState == QuestionnaireParticipationState.NotRecorded && !QuestionnaireClassification.Eligible(q, r, true)),
            relevant.Count(r => r.ParticipationState == QuestionnaireParticipationState.ExcludedByResearcher),
            quarantined + relevant.Count(r => historicalReview.Contains(r.Id)
                || r.ParticipationState is QuestionnaireParticipationState.AwaitingConsent or QuestionnaireParticipationState.AwaitingDataReview),
            relevant.Count(r => r.IsRemoteDeletedPendingReview), eligible, true,
            ["Google Forms REST does not supply the Google Forms UI total; that count is unavailable.",
                "Counts describe this source form; other mixed-collection sources and unknown legacy provenance are retained separately.",
                full && batch.UnidentifiedRecords == 0 ? "Absence flags were reconciled after complete full retrieval; no local rows were deleted."
                    : "No absence flags were created by this incremental or unidentified-record retrieval.",
                "Private original payloads and prior values are retained for review; consent refusals and pending data reviews are excluded from analysis."])
            { DatasetRevision = q.DatasetRevision + (changed ? 1 : 0) };
        if (changed)
        {
            q.DatasetRevision++; q.UpdatedUtc = now;
            var datasetRevision = new QuestionnaireDatasetRevision { Id = Guid.NewGuid(), QuestionnaireId = q.Id, RevisionNumber = q.DatasetRevision, SourceType = DatasetSourceType.GoogleForms,
                ExternalResourceId = p.ExternalFormId, ImportedRowCount = added, Summary = $"Verified collection sync: {added} added, {updated} updated; prior raw data retained.", CreatedUtc = now };
            q.Revisions.Add(datasetRevision); db.QuestionnaireDatasetRevisions.Add(datasetRevision);
        }
        q.LastSyncedUtc = now; q.LastSyncStatus = "Verified collection synchronization"; q.LastSyncError = null;
        if (relevant.Length > 0 && q.Respondents.All(r => r.ExternalSourceResourceId == p.ExternalFormId))
        {
            q.SourceType = DatasetSourceType.GoogleForms; q.ExternalResourceId = p.ExternalFormId;
            q.ExternalResourceUrl = p.EditorUri; q.ConnectedGoogleAccountEmail = p.DestinationAccount;
        }
        p.LastSuccessfulSyncUtc = now; p.UpdatedUtc = now; p.Version++;
        p.CollectionState = ReadGoogleCollectionState(verifiedForm); p.VerifiedExternalJson = verifiedForm.ToJsonString(); p.ExternalRevisionId = verifiedForm["revisionId"]?.GetValue<string>();
        if (batch.LatestTimestampUtc.HasValue) p.ResponseCursor = batch.LatestTimestampUtc.Value.ToString("O", CultureInfo.InvariantCulture);
        p.ActiveSyncOperationId = null; p.SyncLeaseUntilUtc = null;
        p.SynchronizationState = quarantined > 0 ? GoogleSynchronizationState.ChangesDetected : GoogleSynchronizationState.UpToDate;
        p.LastReconciliationJson = JsonSerializer.Serialize(counts, CollectionJson);
        var result = new GooglePublicationSyncOutcome(true, operationId, added, updated, overrides, counts,
            "All requested response pages were reconciled. Review any quarantined, unavailable or consent-excluded records before analysis.");
        op.State = GoogleCollectionOperationState.Completed; op.Stage = "Committed"; op.CompletedUtc = op.UpdatedUtc = now; op.Version++;
        op.OutcomeJson = JsonSerializer.Serialize(result, CollectionJson);
        CheckCollectionActor(actor);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        memoryCache.InvalidateWorkspace(q.WorkspaceId);
        return result;

        void Quarantine(GoogleIncomingCollectionResponse incoming, string reason)
        {
            quarantined++;
            var variants = incoming.ResponseId is null ? new[] { incoming.OriginalJson }
                : incomingVariants[incoming.ResponseId];
            foreach (var snapshot in variants)
                db.GoogleResponseRevisions.Add(new() { Id = Guid.NewGuid(), ResearcherId = actor, WorkspaceId = p.WorkspaceId, QuestionnaireId = q.Id,
                    OperationId = operationId, ExternalResponseId = incoming.ResponseId, SourceResourceId = p.ExternalFormId!,
                    Reason = reason, SnapshotJson = snapshot, CreatedUtc = now });
        }
    }

    private static Dictionary<Guid, string?>? TranslateCollectionAnswers(GooglePublicationReadiness plan, GoogleExternalQuestionMap[] map,
        GoogleIncomingCollectionResponse response)
    {
        if (response.Answers.Keys.Any(id => map.All(m => m.ExternalQuestionId != id))) return null;
        var result = new Dictionary<Guid, string?>();
        foreach (var item in plan.Snapshot.Questions)
        {
            var identities = map.Where(m => m.LocalQuestionId == item.Id).ToArray();
            if (QuestionnaireQuestionTypes.IsGrid(item.QuestionType))
            {
                var rows = new JsonObject(); var any = false;
                foreach (var identity in identities)
                {
                    var cells = response.Answers.GetValueOrDefault(identity.ExternalQuestionId) ?? [];
                    if (identity.GridRow is null || item.QuestionType == QuestionnaireQuestionType.MultipleChoiceGrid && cells.Length > 1) return null;
                    any |= cells.Length > 0;
                    rows[identity.GridRow] = item.QuestionType == QuestionnaireQuestionType.CheckboxGrid
                        ? new JsonArray(cells.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray()) : JsonValue.Create(cells.FirstOrDefault() ?? "");
                }
                result[item.Id] = any ? rows.ToJsonString() : null;
            }
            else
            {
                if (identities.Length != 1) return null;
                var values = response.Answers.GetValueOrDefault(identities[0].ExternalQuestionId) ?? [];
                if (values.Length > 1 && QuestionnaireQuestionTypes.AnalysisType(item.QuestionType) != QuestionnaireQuestionType.MultipleChoice) return null;
                result[item.Id] = values.Length == 0 ? null : string.Join("; ", values);
            }
        }
        return result;
    }

    private static QuestionnaireParticipationState ParticipationFor(GooglePublicationReadiness plan, IReadOnlyDictionary<Guid, string?> answers)
    {
        var consent = plan.Snapshot.Design.Items.SingleOrDefault(i => i.IsConsent);
        if (consent is null) return QuestionnaireParticipationState.NotRecorded;
        var answer = answers.GetValueOrDefault(consent.QuestionId);
        var branch = plan.Snapshot.Design.Branches.SingleOrDefault(b => b.QuestionId == consent.QuestionId && b.Answer == answer);
        return branch is null ? QuestionnaireParticipationState.AwaitingConsent : branch.EndParticipation
            ? QuestionnaireParticipationState.Refused : QuestionnaireParticipationState.Accepted;
    }

    private static QuestionnaireQuestion PublishedQuestion(QuestionnaireQuestionDto item) => new()
    {
        Id = item.Id, QuestionText = item.QuestionText, VariableCode = item.VariableCode, QuestionType = item.QuestionType,
        IsRequired = item.IsRequired, ScaleMin = item.ScaleMin, ScaleMax = item.ScaleMax,
        Options = item.Options.Select(o => new QuestionnaireQuestionOption { Id = o.Id, QuestionId = item.Id, Label = o.Label, NumericValue = o.NumericValue, DisplayOrder = o.DisplayOrder }).ToList()
    };

    private async Task FailCollectionSyncAsync(Guid actor, Guid publicationId, Guid operationId, bool authorization, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var p = await db.GoogleQuestionnairePublications.SingleAsync(p => p.Id == publicationId && p.ResearcherId == actor, ct).ConfigureAwait(false);
        var op = await db.GoogleCollectionOperations.SingleAsync(o => o.Id == operationId && o.ResearcherId == actor, ct).ConfigureAwait(false);
        if (op.State == GoogleCollectionOperationState.Completed) return;
        op.State = GoogleCollectionOperationState.Failed; op.Stage = "NotCommitted"; op.Version++;
        op.SafeError = "The synchronization did not complete. Existing response data was preserved.";
        op.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime; op.CompletedUtc = op.UpdatedUtc;
        if (p.ActiveSyncOperationId == operationId)
        { p.ActiveSyncOperationId = null; p.SyncLeaseUntilUtc = null; p.SynchronizationState = authorization ? GoogleSynchronizationState.AuthorizationRequired : GoogleSynchronizationState.Failed; p.Version++; }
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        memoryCache.InvalidateWorkspace(p.WorkspaceId);
    }

    private async Task RecordCollectionStructureConflictAsync(Guid actor, GoogleQuestionnairePublication publication, Guid operationId, JsonObject external, CancellationToken ct)
    {
        await using var db = await contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var p = await db.GoogleQuestionnairePublications.SingleAsync(p => p.Id == publication.Id && p.ResearcherId == actor, ct).ConfigureAwait(false);
        var op = await db.GoogleCollectionOperations.SingleAsync(o => o.Id == operationId && o.ResearcherId == actor, ct).ConfigureAwait(false);
        if (p.ActiveSyncOperationId != operationId) throw new InvalidOperationException("The synchronization claim changed.");
        var q = await LoadQuestionnaireGraphAsync(db, p.WorkspaceId, actor, p.QuestionnaireId, ct).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
        db.GoogleCollectionConflicts.Add(new() { Id = Guid.NewGuid(), ResearcherId = actor, WorkspaceId = p.WorkspaceId, QuestionnaireId = p.QuestionnaireId,
            PublicationId = p.Id, LocalSnapshotJson = JsonSerializer.Serialize(new { q.Title, q.DatasetRevision, Questions = QuestionnaireWorkbenchService.MapDetail(q, false).Questions,
                Design = QuestionnaireWorkbenchService.ReadDesign(q) }, CollectionJson), PublishedExternalJson = p.VerifiedExternalJson ?? "{}",
            CurrentExternalJson = external.ToJsonString(), Summary = "External instrument differs from the verified publication. Review all three definitions before choosing a resolution.", CreatedUtc = timeProvider.GetUtcNow().UtcDateTime });
        p.SynchronizationState = GoogleSynchronizationState.Conflict; p.ActiveSyncOperationId = null; p.SyncLeaseUntilUtc = null; p.Version++;
        q.DatasetRevision++; q.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        q.LastSyncStatus = "External structure conflict requires review"; q.LastSyncError = "External structure differed from its verified publication. Stored answers and local wording were preserved.";
        var revision = new QuestionnaireDatasetRevision { Id = Guid.NewGuid(), QuestionnaireId = q.Id, RevisionNumber = q.DatasetRevision,
            SourceType = DatasetSourceType.GoogleForms, ExternalResourceId = p.ExternalFormId, ImportedRowCount = 0,
            Summary = "External structure conflict detected; existing analyses/findings require review. No local wording or answers were overwritten.", CreatedUtc = q.UpdatedUtc };
        q.Revisions.Add(revision); db.QuestionnaireDatasetRevisions.Add(revision);
        op.State = GoogleCollectionOperationState.Conflict; op.Stage = "StructureConflict"; op.SafeError = "External structure requires review."; op.Version++;
        op.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime; op.CompletedUtc = op.UpdatedUtc;
        CheckCollectionActor(actor);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        memoryCache.InvalidateWorkspace(p.WorkspaceId);
    }

    private static GooglePublicationSyncOutcome EmptySync(Guid operationId, string message) => new(false, operationId, 0, 0, 0,
        new(null, 0, 0, null, 0, 0, 0, 0, 0, 0, 0, 0, 0, false, ["Retrieval/reconciliation did not complete; counts are unavailable rather than certified zero."]), message);
}
