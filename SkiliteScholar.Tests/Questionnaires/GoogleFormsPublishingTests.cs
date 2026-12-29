using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Questionnaires;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Tests.Questionnaires;

public sealed partial class GoogleFormsSheetsAndTeamMergeTests
{
    [Fact]
    public async Task ReviewedPublishingIsDurableIdempotentAndDoesNotCreateRespondentsOrRebindHistory()
    {
        using var h = new Phase2Harness();
        var (q, options) = await CreatePublishableAsync(h, "0549900031");
        var google = new PublicationGoogle();
        var service = PublishingService(h, google);
        var plan = await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options);
        Assert.True(plan.CanPublish, string.Join("; ", plan.Findings.Select(f => f.Message)));
        var request = PublishRequest(plan, options);
        var outcome = await service.PublishAsync(request);
        Assert.True(outcome.Succeeded, outcome.Message);
        Assert.Equal(GooglePublicationState.Published, outcome.Publication!.Publication);
        Assert.Equal(GoogleCollectionState.AcceptingResponses, outcome.Publication.Collection);
        Assert.Contains("/d/e/", outcome.Publication.RespondentLink);
        Assert.Equal(1, google.Creates);
        Assert.Equal(1, google.Publishes);
        // A fresh service instance must use the persisted operation claim, not an in-memory guard.
        var again = await PublishingService(h, google).PublishAsync(request);
        Assert.True(again.Succeeded);
        Assert.Equal(outcome.Publication.Id, again.Publication!.Id);
        Assert.Equal(1, google.Creates);
        await using (var db = await h.Scope.ContextFactory.CreateDbContextAsync())
        {
            Assert.Equal(0, await db.QuestionnaireRespondents.CountAsync());
            Assert.Equal(1, await db.GoogleQuestionnairePublications.CountAsync());
            Assert.Equal(1, await db.GoogleCollectionOperations.CountAsync());
            Assert.Equal(q.DatasetRevision, (await db.ResearchQuestionnaires.SingleAsync()).DatasetRevision);
        }
        // Publishing captured the same revision that the next local edit will preserve.
        // That edit must reuse the immutable snapshot rather than violate its unique index.
        var draft = await h.Questionnaires.SetInstrumentApprovalAsync(q.WorkspaceId, q.Id, q.DatasetRevision, InstrumentApprovalState.Draft);
        Assert.Equal(q.DatasetRevision + 1, draft.DatasetRevision);
        await using var verify = await h.Scope.ContextFactory.CreateDbContextAsync();
        Assert.Equal(1, await verify.QuestionnaireInstrumentRevisions.CountAsync(r => r.QuestionnaireId == q.Id && r.RevisionNumber == q.DatasetRevision));
    }

    [Fact]
    public async Task LostCreateResponseIsRetainedAsUncertainAndNeverBlindlyCreatedAgain()
    {
        using var h = new Phase2Harness();
        var (q, options) = await CreatePublishableAsync(h, "0549900032");
        var google = new PublicationGoogle { LoseCreateResponse = true };
        var service = PublishingService(h, google);
        var plan = await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options);
        var request = PublishRequest(plan, options);
        var result = await service.PublishAsync(request);
        Assert.False(result.Succeeded);
        Assert.True(result.RequiresReconciliation);
        Assert.Null(result.Publication!.FormId);
        Assert.Equal(1, google.Creates);
        var again = await PublishingService(h, google).PublishAsync(request);
        Assert.False(again.Succeeded);
        Assert.True(again.RequiresReconciliation);
        Assert.Equal(1, google.Creates);
        await using var db = await h.Scope.ContextFactory.CreateDbContextAsync();
        var receipt = await db.GoogleCollectionOperations.SingleAsync();
        Assert.Equal(GoogleCollectionOperationState.Uncertain, receipt.State);
        Assert.Equal("CreatingUnpublishedForm", receipt.Stage);
        Assert.DoesNotContain("PRIVATE", receipt.SafeError!);
    }

    [Fact]
    public async Task FailedStructureReadbackKeepsKnownFormAndNeverOpensCollection()
    {
        using var h = new Phase2Harness();
        var (q, options) = await CreatePublishableAsync(h, "0549900033");
        var google = new PublicationGoogle { CorruptStructure = true };
        var service = PublishingService(h, google);
        var plan = await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options);
        var result = await service.PublishAsync(PublishRequest(plan, options));
        Assert.False(result.Succeeded);
        Assert.True(result.RequiresReconciliation);
        Assert.Equal("synthetic_form_123", result.Publication!.FormId);
        Assert.Equal(0, google.Publishes);
        Assert.Equal(1, google.Creates);
    }

    [Fact]
    public async Task MissingExplicitAuthorizationCreatesNoReceiptOrExternalResource()
    {
        using var h = new Phase2Harness();
        var (q, options) = await CreatePublishableAsync(h, "0549900034");
        var google = new PublicationGoogle();
        var service = PublishingService(h, google);
        var plan = await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.PublishAsync(PublishRequest(plan, options) with { ExternalActionsAuthorized = false }));
        Assert.Equal(0, google.Creates);
        await using var db = await h.Scope.ContextFactory.CreateDbContextAsync();
        Assert.Equal(0, await db.GoogleCollectionOperations.CountAsync());
    }

    [Fact]
    public async Task LostCreateRecoveryFindsExactMarkerAndCompletesTheExistingFormOnlyAfterAuthorization()
    {
        using var h = new Phase2Harness();
        var (q, options) = await CreatePublishableAsync(h, "0549900035");
        var google = new PublicationGoogle { LoseCreateResponse = true };
        var service = PublishingService(h, google);
        var failed = await service.PublishAsync(PublishRequest(await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options), options));
        Assert.True(failed.RequiresReconciliation);
        var recovered = await PublishingService(h, google).ReconcilePublicationAsync(q.WorkspaceId, failed.Publication!.Id, false);
        Assert.False(recovered.Succeeded);
        Assert.Equal("synthetic_form_123", recovered.Publication!.FormId);
        Assert.Equal(0, google.Publishes);
        Assert.Equal(1, google.Creates);
        var completed = await PublishingService(h, google).ReconcilePublicationAsync(q.WorkspaceId, failed.Publication.Id, true);
        Assert.True(completed.Succeeded, completed.Message);
        Assert.Equal("synthetic_form_123", completed.Publication!.FormId);
        Assert.Equal(1, google.Creates);
        Assert.Equal(1, google.Publishes);
    }

    private static PublishGoogleQuestionnaireRequest PublishRequest(GooglePublicationReadiness plan, GooglePublicationOptions options)
        => new(plan.WorkspaceId, plan.QuestionnaireId, plan.LocalRevision, plan.Fingerprint, options,
            true, false, plan.RequiredAcknowledgements, "Synthetic mocked publication; no real participants or live resource.");

    private static async Task<(QuestionnaireDetailDto, GooglePublicationOptions)> CreatePublishableAsync(Phase2Harness h, string phone)
    {
        await h.RegisterAndSignInAsync(phone);
        var workspace = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Synthetic publication fixture", "No live research", ResearchMode.Hybrid));
        var id = Guid.NewGuid();
        var design = QuestionnaireInstrumentDesign.Empty with { Introduction = "Synthetic instrument introduction.", Instructions = "Describe your experience.",
            Language = "English", CollectionStage = "Pilot", Items = [new(id, null, QuestionnaireItemOrigin.ResearcherCreated)] };
        var q = await h.Questionnaires.CreateAuthoredAsync(workspace.Id, new("Synthetic publication", null, "Synthetic population", "Compatibility tests", design,
            [new(id, null, "Q1", "Describe your experience with the service.", QuestionnaireQuestionType.ShortText, true, 0, [])]));
        q = await h.Questionnaires.SetInstrumentApprovalAsync(workspace.Id, q.Id, q.DatasetRevision, InstrumentApprovalState.Approved);
        return (q, new(RequireExplicitConsent: false, ConsentExceptionJustification: "Synthetic automated compatibility fixture only."));
    }

    private static GoogleFormsAndSheetsService PublishingService(Phase2Harness h, PublicationGoogle google, IDbContextFactory<ScholarDbContext>? contexts = null)
        => new(contexts ?? h.Scope.ContextFactory, h.CurrentUser, h.Workspaces, new PublicationOAuth(), h.MemoryCache,
            new HttpClient(new MockHttpHandler(google.SendAsync)), h.Clock, NullLogger<GoogleFormsAndSheetsService>.Instance,
            directGoogleOptions: new() { ClientId = "synthetic-desktop-client" });

    private sealed class PublicationOAuth : IGoogleOAuthService
    {
        public Task<GoogleConnectionStatusDto> GetConnectionStatusAsync(CancellationToken ct = default)
            => Task.FromResult(new GoogleConnectionStatusDto(true, true, "synthetic@example.invalid", [GoogleOAuthScopes.DriveFile], DateTime.UtcNow.AddHours(1), true, "Synthetic fixture"));
        public Task<string> GetValidAccessTokenAsync(GoogleScopeSelection requiredScopes, CancellationToken ct = default)
        { Assert.True(requiredScopes is GoogleScopeSelection.AppCreatedFiles or GoogleScopeSelection.FormsReadOnly or GoogleScopeSelection.FormsAndSheets); return Task.FromResult("synthetic-oauth-token"); }
        public Task<GoogleSignInResult> SignInAsync(GoogleScopeSelection scopes, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DisconnectAndRevokeAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GoogleConnectionTestResult> TestConnectionAsync(string? form = null, string? sheet = null, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class PublicationGoogle
    {
        public int Creates { get; private set; }
        public int Publishes { get; private set; }
        public bool LoseCreateResponse { get; init; }
        public bool CorruptStructure { get; init; }
        public List<JsonObject> Responses { get; } = [];
        public int ResponseReads { get; private set; }
        public int SheetsCreated { get; private set; }
        public int MirrorAppends { get; private set; }
        public JsonArray MirrorRows { get; } = [];
        public bool LoseNextAppendResponse { get; set; }
        public bool DenySpreadsheetAccess { get; set; }
        public bool DenyFormCreate { get; set; }
        public int FormCreateRequests { get; private set; }
        public string? LinkedSheetId { get; set; }
        public Func<CancellationToken, Task>? BeforeCreate { get; set; }
        public Func<CancellationToken, Task>? BeforeResponseRead { get; set; }
        private readonly Dictionary<string, JsonObject> _forms = new(StringComparer.Ordinal);
        private JsonObject? _structureBeforeExternalEdit;
        private JsonObject _form = new();
        public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal("synthetic-oauth-token", request.Headers.Authorization?.Parameter);
            var body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(ct))!.AsObject();
            if (request.RequestUri!.Host == "forms.googleapis.com" && request.RequestUri.AbsolutePath.Split('/').Length > 3)
            {
                var id = request.RequestUri.AbsolutePath.Split('/')[3].Split(':')[0];
                if (_forms.TryGetValue(id, out var existingForm)) _form = existingForm;
            }
            if (request.RequestUri!.Host == "sheets.googleapis.com")
            {
                if (DenySpreadsheetAccess) return new(HttpStatusCode.Forbidden) { Content = new StringContent("PRIVATE permission diagnostic") };
                JsonObject result;
                if (request.Method == HttpMethod.Post && request.RequestUri.AbsolutePath == "/v4/spreadsheets")
                {
                    SheetsCreated++;
                    Assert.Equal("SkiliteResponses", body!["sheets"]![0]!["properties"]!["title"]!.GetValue<string>());
                    result = new() { ["spreadsheetId"] = "synthetic_sheet_123" };
                }
                else if (request.RequestUri.AbsolutePath.Contains("/values/", StringComparison.Ordinal))
                {
                    if (request.Method == HttpMethod.Post)
                    {
                        MirrorAppends++;
                        Assert.Contains("valueInputOption=RAW", request.RequestUri.Query);
                        Assert.Contains("insertDataOption=INSERT_ROWS", request.RequestUri.Query);
                        foreach (var row in body!["values"]!.AsArray()) MirrorRows.Add(row!.DeepClone());
                        if (LoseNextAppendResponse) { LoseNextAppendResponse = false; throw new HttpRequestException("Synthetic lost append response"); }
                    }
                    result = new() { ["values"] = MirrorRows.DeepClone() };
                }
                else result = new() { ["spreadsheetId"] = request.RequestUri.Segments.Last(),
                    ["sheets"] = new JsonArray(new JsonObject { ["properties"] = new JsonObject { ["sheetId"] = 0, ["title"] = "SkiliteResponses" } }) };
                return new(HttpStatusCode.OK) { Content = new StringContent(result.ToJsonString()) };
            }
            if (request.Method == HttpMethod.Get && request.RequestUri!.Host == "www.googleapis.com")
            {
                var marker = _form["info"]!["documentTitle"]!.GetValue<string>();
                Assert.Contains(marker, Uri.UnescapeDataString(request.RequestUri.Query));
                return new(HttpStatusCode.OK) { Content = new StringContent(new JsonObject { ["files"] = new JsonArray(new JsonObject
                    { ["id"] = "synthetic_form_123", ["name"] = marker, ["mimeType"] = "application/vnd.google-apps.form" }), ["incompleteSearch"] = false }.ToJsonString()) };
            }
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/responses", StringComparison.Ordinal))
            {
                ResponseReads++;
                if (BeforeResponseRead is not null) await BeforeResponseRead(ct);
                return new(HttpStatusCode.OK) { Content = new StringContent(new JsonObject { ["responses"] = new JsonArray(Responses.Select(r => (JsonNode)r.DeepClone()).ToArray()) }.ToJsonString()) };
            }
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/v1/forms")
            {
                FormCreateRequests++;
                if (DenyFormCreate) return new(HttpStatusCode.Forbidden) { Content = new StringContent("PRIVATE provider rejection") };
                if (BeforeCreate is not null) await BeforeCreate(ct);
                Creates++;
                Assert.Equal("?unpublished=true", request.RequestUri.Query);
                Assert.Single(body!); // forms.create accepts initial info only.
                var id = "synthetic_form_" + (122 + Creates);
                _form = new() { ["formId"] = id, ["info"] = body!["info"]!.DeepClone(), ["revisionId"] = "revision-1", ["items"] = new JsonArray() };
                _forms[id] = _form;
                if (LoseCreateResponse) throw new HttpRequestException("PRIVATE lost create result");
            }
            else if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith(":batchUpdate", StringComparison.Ordinal))
            {
                Assert.Equal(_form["revisionId"]!.GetValue<string>(), body!["writeControl"]!["requiredRevisionId"]!.GetValue<string>());
                foreach (var operation in (JsonArray)body["requests"]!)
                {
                    if (operation!["updateFormInfo"] is { } info) _form["info"] = info["info"]!.DeepClone();
                    else if (operation["updateSettings"] is { } settings) _form["settings"] = settings["settings"]!.DeepClone();
                    else if (operation["createItem"] is { } create)
                    {
                        var item = create["item"]!.DeepClone();
                        item["itemId"] = "google-item-" + ((JsonArray)_form["items"]!).Count;
                        if (item["questionItem"]?["question"] is JsonObject question) question["questionId"] = "google-question-" + ((JsonArray)_form["items"]!).Count;
                        ((JsonArray)_form["items"]!).Add(item);
                    }
                    else if (operation["updateItem"] is { } update)
                        _form["items"]![update["location"]!["index"]!.GetValue<int>()] = update["item"]!.DeepClone();
                    else throw new InvalidOperationException("Unexpected mocked Google write.");
                }
                _form["revisionId"] = "revision-2";
                if (CorruptStructure) _form["items"]![0]!["title"] = "Unexpected external wording";
            }
            else if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath.EndsWith(":setPublishSettings", StringComparison.Ordinal))
            {
                Publishes++;
                _form["publishSettings"] = body!["publishSettings"]!.DeepClone();
                _form["responderUri"] = "https://docs.google.com/forms/d/e/synthetic-public-form/viewform";
            }
            else Assert.Equal(HttpMethod.Get, request.Method);
            if (LinkedSheetId is not null) _form["linkedSheetId"] = LinkedSheetId;
            return new(HttpStatusCode.OK) { Content = new StringContent(_form.ToJsonString(), Encoding.UTF8, "application/json") };
        }

        public JsonObject Response(string id, string answer, string timestamp = "2026-12-29T12:00:00Z")
        {
            var item = ((JsonArray)_form["items"]!).First(i => i?["questionItem"] is not null)!;
            var questionId = item["questionItem"]!["question"]!["questionId"]!.GetValue<string>();
            return new() { ["responseId"] = id, ["createTime"] = "2026-12-29T12:00:00Z", ["lastSubmittedTime"] = timestamp,
                ["answers"] = new JsonObject { [questionId] = new JsonObject { ["textAnswers"] = new JsonObject
                    { ["answers"] = new JsonArray(new JsonObject { ["value"] = answer }) } } } };
        }

        public JsonObject ConsentResponse(string id, bool agree)
        {
            var row = Response(id, agree ? "Yes" : "No");
            if (agree)
            {
                var question = ((JsonArray)_form["items"]!).Last(i => i?["questionItem"] is not null)!;
                row["answers"]![question["questionItem"]!["question"]!["questionId"]!.GetValue<string>()] = new JsonObject
                    { ["textAnswers"] = new JsonObject { ["answers"] = new JsonArray(new JsonObject { ["value"] = "Same legitimate research answer" }) } };
            }
            return row;
        }

        public void ChangeExternalQuestion(string wording)
        {
            _structureBeforeExternalEdit ??= (JsonObject)_form.DeepClone();
            var item = ((JsonArray)_form["items"]!).Last(i => i?["questionItem"] is not null)!;
            item["title"] = wording; _form["revisionId"] = "external-structure-change";
        }

        public void RestoreExternalStructure()
        {
            _form["items"] = _structureBeforeExternalEdit!["items"]!.DeepClone();
            _form["info"] = _structureBeforeExternalEdit["info"]!.DeepClone();
            _form["settings"] = _structureBeforeExternalEdit["settings"]!.DeepClone();
            _form["revisionId"] = "restored-external-structure";
        }
    }
}
