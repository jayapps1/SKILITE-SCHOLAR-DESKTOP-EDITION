using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Assistant;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.AI;
using SkiliteScholar.Infrastructure.Assistant;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Questionnaires;
using SkiliteScholar.Infrastructure.ResearchStarter;
using SkiliteScholar.Infrastructure.Retrieval;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Sources;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Infrastructure.Templates;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Questionnaires;

/// <summary>
/// Comprehensive deterministic mocked-HTTP test suite covering:
/// - Google OAuth PKCE, state validation, token refresh, revocation, and local researcher isolation
/// - Shared Google Forms import (sections, grid expansion, unsupported types, PII exclusion, paginated responses)
/// - Idempotent Google Forms sync, updated response reconciliation, researcher-cleaned override protection,
///   non-destructive remote-deleted review flagging, and mapping preservation
/// - Shared Google Sheets worksheet import, row identity sync, schema-change reconciliation preview, and failure/cancellation recovery
/// - Separate questionnaire document extraction, column-to-question mapping suggestions, and multi-contributor team dataset merge
/// - Offline access and PII-free AI Research Context integration.
/// </summary>
public sealed partial class GoogleFormsSheetsAndTeamMergeTests
{
    private sealed class ControllableClock(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class InMemoryCredentialStore : ISecureCredentialStore
    {
        private readonly ConcurrentDictionary<(Guid, string), byte[]> _secrets = new();
        private string? _token;
        public Task SaveSecretAsync(Guid ownerId, string key, byte[] secretBytes, CancellationToken ct = default) { _secrets[(ownerId, key)] = (byte[])secretBytes.Clone(); return Task.CompletedTask; }
        public Task<byte[]?> TryReadSecretAsync(Guid ownerId, string key, CancellationToken ct = default) => Task.FromResult(_secrets.TryGetValue((ownerId, key), out var b) ? (byte[])b.Clone() : null);
        public Task<bool> ExistsAsync(Guid ownerId, string key, CancellationToken ct = default) => Task.FromResult(_secrets.ContainsKey((ownerId, key)));
        public Task DeleteSecretAsync(Guid ownerId, string key, CancellationToken ct = default) { _secrets.TryRemove((ownerId, key), out _); return Task.CompletedTask; }
        public Task DeleteAllForOwnerAsync(Guid ownerId, CancellationToken ct = default) { foreach (var k in _secrets.Keys.Where(x => x.Item1 == ownerId).ToList()) _secrets.TryRemove(k, out _); return Task.CompletedTask; }
        public Task SaveRememberedSessionTokenAsync(string token, CancellationToken ct = default) { _token = token; return Task.CompletedTask; }
        public Task<string?> TryReadRememberedSessionTokenAsync(CancellationToken ct = default) => Task.FromResult(_token);
        public Task ClearRememberedSessionTokenAsync(CancellationToken ct = default) { _token = null; return Task.CompletedTask; }
    }

    private sealed class MockHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }

    private sealed class StubGoogleOAuthService(string accessToken = "mock-google-access-token", string email = "researcher@university.edu.gh") : IGoogleOAuthService
    {
        public bool ShouldFailWithUnauthorized { get; set; }
        public Task<GoogleConnectionStatusDto> GetConnectionStatusAsync(CancellationToken ct = default) =>
            Task.FromResult(new GoogleConnectionStatusDto(true, !ShouldFailWithUnauthorized, email,
                [GoogleOAuthScopes.FormsBodyReadOnly, GoogleOAuthScopes.FormsResponsesReadOnly, GoogleOAuthScopes.SpreadsheetsReadOnly],
                DateTime.UtcNow.AddHours(1), true, "Connected"));
        public Task<GoogleSignInResult> SignInAsync(GoogleScopeSelection s, CancellationToken ct = default) =>
            Task.FromResult(new GoogleSignInResult(true, email, GoogleOAuthScopes.BuildScopeList(s), null));
        public Task<string> GetValidAccessTokenAsync(GoogleScopeSelection s, CancellationToken ct = default) =>
            ShouldFailWithUnauthorized
                ? throw new UnauthorizedAccessException("Google access token expired or revoked.")
                : Task.FromResult(accessToken);
        public Task<GoogleConnectionTestResult> TestConnectionAsync(string? f = null, string? s = null, CancellationToken ct = default) =>
            Task.FromResult(new GoogleConnectionTestResult(!ShouldFailWithUnauthorized,
                ShouldFailWithUnauthorized ? GoogleIntegrationState.AccessRevoked : GoogleIntegrationState.Connected,
                !ShouldFailWithUnauthorized, null, email,
                [GoogleOAuthScopes.FormsBodyReadOnly, GoogleOAuthScopes.FormsResponsesReadOnly, GoogleOAuthScopes.SpreadsheetsReadOnly],
                "Stub verified", null, DateTime.UtcNow));
        public Task DisconnectAndRevokeAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Phase2Harness : IDisposable
    {
        public IsolatedStorageScope Scope { get; } = new();
        public ControllableClock Clock { get; } = new(new DateTimeOffset(2026, 12, 20, 14, 0, 0, TimeSpan.Zero));
        public InMemoryCredentialStore CredStore { get; } = new();
        public TotpService Totp { get; } = new();
        public TotpEnrollmentService Enrollment { get; }
        public CurrentUserContext CurrentUser { get; } = new();
        public WorkspaceContext WorkspaceContext { get; } = new();
        public SettingsService Settings { get; }
        public MemoryCacheService MemoryCache { get; }
        public DiskCacheService DiskCache { get; }
        public AuthenticationService Auth { get; }
        public WorkspaceService Workspaces { get; }
        public ResearchStarterService Starters { get; }
        public ResearchStarterContextService StarterContexts { get; }
        public ResearchTemplateService Templates { get; }
        public ResearchTemplateContextService TemplateContexts { get; }
        public QuestionnaireWorkbenchService Questionnaires { get; }
        public TabularDatasetImportService TabularImporter { get; }
        public QuestionnaireDocumentExtractorService DocExtractor { get; }
        public ResearchContextEngine ContextEngine { get; }
        public ResearchPromptBuilder PromptBuilder { get; }
        public string FixturesDir { get; }

        public Phase2Harness()
        {
            new ApplicationDirectoryInitializer(Scope.Paths, NullLogger<ApplicationDirectoryInitializer>.Instance).EnsureDirectories();
            new DatabaseInitializer(Scope.Paths, Scope.ContextFactory, Clock, NullLogger<DatabaseInitializer>.Instance)
                .InitializeAsync().GetAwaiter().GetResult();

            Settings = new SettingsService(Scope.ContextFactory, Clock, NullLogger<SettingsService>.Instance);
            Settings.LoadAsync().GetAwaiter().GetResult();
            MemoryCache = new MemoryCacheService(Settings, NullLogger<MemoryCacheService>.Instance);
            DiskCache = new DiskCacheService(Scope.Paths, Settings, Clock, NullLogger<DiskCacheService>.Instance);
            Enrollment = new TotpEnrollmentService(Totp, Clock);
            var sessions = new SessionService(Scope.ContextFactory, CredStore, Scope.Paths, CurrentUser, Clock);
            var audit = new AuthenticationAuditService(Scope.ContextFactory, CurrentUser, Clock, NullLogger<AuthenticationAuditService>.Instance);
            var rPrefs = new ResearcherPreferencesService(Scope.ContextFactory, CurrentUser, Clock);
            var wsStorage = new WorkspaceStorageService(Scope.Paths, NullLogger<WorkspaceStorageService>.Instance);

            Auth = new AuthenticationService(
                Scope.ContextFactory, new PhoneNumberNormalizer(), Totp, Enrollment, new RecoveryCodeService(),
                CredStore, sessions, audit, CurrentUser, WorkspaceContext, rPrefs, MemoryCache, DiskCache, Scope.Paths, Clock);
            var profiles = new UserProfileService(Scope.ContextFactory, CurrentUser, Scope.Paths, Clock, MemoryCache);
            Workspaces = new WorkspaceService(
                Scope.ContextFactory, CurrentUser, WorkspaceContext, wsStorage, Auth, MemoryCache, DiskCache, Clock,
                NullLogger<WorkspaceService>.Instance);

            Starters = new ResearchStarterService(Scope.ContextFactory, CurrentUser, Workspaces, MemoryCache, Clock, NullLogger<ResearchStarterService>.Instance);
            StarterContexts = new ResearchStarterContextService(Starters, profiles, CurrentUser, MemoryCache, Clock);
            Templates = new ResearchTemplateService(Scope.ContextFactory, CurrentUser, Workspaces, wsStorage, MemoryCache, Clock, NullLogger<ResearchTemplateService>.Instance);
            TemplateContexts = new ResearchTemplateContextService(Templates, Starters, CurrentUser, MemoryCache, Clock);

            var extractor = new DocumentTextExtractor(NullLogger<DocumentTextExtractor>.Instance);
            var sources = new AcademicSourceService(Scope.ContextFactory, CurrentUser, Workspaces, wsStorage, extractor, new ReferenceMetadataParser(), MemoryCache, Clock, NullLogger<AcademicSourceService>.Instance);
            var aiCreds = new AiCredentialService(CurrentUser, CredStore);
            var aiConfig = new AiProviderConfigurationService(Scope.ContextFactory, CurrentUser, aiCreds, MemoryCache, Clock, NullLogger<AiProviderConfigurationService>.Instance);
            var catalog = new AiModelCatalogService([], aiConfig, aiCreds, CurrentUser, MemoryCache, NullLogger<AiModelCatalogService>.Instance);
            var usage = new AiUsageAndPolicyService(Scope.ContextFactory, CurrentUser, Workspaces, Clock);
            var aiExec = new AiExecutionService([], aiConfig, catalog, aiCreds, usage, usage, CurrentUser, Clock, NullLogger<AiExecutionService>.Instance);
            var retrieval = new SemanticRetrievalService(Scope.ContextFactory, CurrentUser, Workspaces, wsStorage, aiConfig, aiExec, MemoryCache);

            Questionnaires = new QuestionnaireWorkbenchService(
                Scope.ContextFactory, CurrentUser, Workspaces, MemoryCache, Clock, NullLogger<QuestionnaireWorkbenchService>.Instance);
            TabularImporter = new TabularDatasetImportService(
                Scope.ContextFactory, CurrentUser, Workspaces, MemoryCache, Clock, NullLogger<TabularDatasetImportService>.Instance);
            DocExtractor = new QuestionnaireDocumentExtractorService(extractor, TabularImporter);

            var budget = new ContextBudgetService();
            PromptBuilder = new ResearchPromptBuilder(budget);
            ContextEngine = new ResearchContextEngine(
                Scope.ContextFactory, CurrentUser, Workspaces, StarterContexts, TemplateContexts, retrieval, sources, aiConfig, budget, Clock,
                questionnaireService: Questionnaires);

            FixturesDir = Path.Combine(Scope.RootDirectory, "Phase2GoogleFixtures");
            Directory.CreateDirectory(FixturesDir);
        }

        public async Task RegisterAndSignInAsync(string phone)
        {
            var check = await Auth.CheckPhoneForRegistrationAsync("GH", phone);
            var pending = Enrollment.StartRegistrationEnrollment(check.NormalizedPhoneNumber!, check.CountryIsoCode, check.CountryDialCode);
            var secret = Totp.FromBase32(pending.ManualSetupKey);
            Enrollment.VerifyEnrollmentCode(pending.EnrollmentId, Totp.ComputeCode(secret, Clock.GetUtcNow().UtcDateTime));
            await Auth.CompleteRegistrationAsync(pending.EnrollmentId, false);
        }

        public GoogleFormsAndSheetsService CreateGoogleService(
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder,
            IGoogleOAuthService? oauth = null) =>
            new(
                Scope.ContextFactory, CurrentUser, Workspaces, oauth ?? new StubGoogleOAuthService(),
                MemoryCache, new HttpClient(new MockHttpHandler(responder)), Clock,
                NullLogger<GoogleFormsAndSheetsService>.Instance);

        public void Dispose()
        {
            MemoryCache.Dispose();
            Settings.Dispose();
            Scope.Dispose();
        }
    }

    [Fact]
    public async Task GoogleOAuth_StateValidation_EncryptedPersistence_Refresh_AndResearcherIsolation()
    {
        // Protocol/store-boundary coverage uses the harness credential fake. Actual DPAPI
        // persistence is verified separately by GoogleCredentialRefreshUsesRealDpapiPersistenceWithoutPlaintextOnDisk.
        Assert.True(GoogleOAuthService.ValidateOAuthState("abc123state", "abc123state"));
        Assert.False(GoogleOAuthService.ValidateOAuthState("abc123state", "tampered-state"));
        Assert.False(string.IsNullOrWhiteSpace(GoogleOAuthService.ComputeS256Challenge("test-verifier-1234567890")));

        using var h = new Phase2Harness();
        await h.RegisterAndSignInAsync("0549900001");

        var refreshCalled = false;
        var oauthHttp = new HttpClient(new MockHttpHandler((req, _) =>
        {
            if (req.RequestUri!.AbsoluteUri.Contains("/token"))
            {
                var body = req.Content!.ReadAsStringAsync().Result;
                if (body.Contains("grant_type=refresh_token"))
                {
                    refreshCalled = true;
                    return Task.FromResult(JsonResponse(new
                    {
                        access_token = "refreshed-access-token-xyz",
                        expires_in = 3600,
                        scope = $"{GoogleOAuthScopes.FormsBodyReadOnly} {GoogleOAuthScopes.FormsResponsesReadOnly}"
                    }));
                }
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }));

        var oauthOpts = new GoogleOAuthOptions { ClientId = "test-desktop-client.apps.googleusercontent.com" };
        var oauth = new GoogleOAuthService(oauthOpts, h.CurrentUser, h.CredStore, oauthHttp, h.Clock, NullLogger<GoogleOAuthService>.Instance);

        // Seed an expired access token with valid refresh token in the harness store for Researcher A.
        var researcherAId = h.CurrentUser.ResearcherId!.Value;
        var expiredRecord = JsonSerializer.SerializeToUtf8Bytes(new
        {
            accessToken = "old-expired-token",
            refreshToken = "valid-refresh-token-A",
            expiresUtc = h.Clock.GetUtcNow().UtcDateTime.AddMinutes(-5),
            connectedEmail = "researcherA@ttu.edu.gh",
            grantedScopes = new[] { GoogleOAuthScopes.FormsBodyReadOnly, GoogleOAuthScopes.FormsResponsesReadOnly }
        });
        await h.CredStore.SaveSecretAsync(researcherAId, "google-oauth-token-v1", expiredRecord);

        // Automatic refresh succeeds for Researcher A.
        var freshToken = await oauth.GetValidAccessTokenAsync(GoogleScopeSelection.FormsReadOnly);
        Assert.True(refreshCalled);
        Assert.Equal("refreshed-access-token-xyz", freshToken);

        // Incremental scope enforcement: requesting Sheets scope when only Forms was granted throws UnauthorizedAccessException.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => oauth.GetValidAccessTokenAsync(GoogleScopeSelection.SheetsReadOnly));

        // Researcher B must NEVER access Researcher A's Google credentials!
        await h.Auth.LogoutAsync();
        await h.RegisterAndSignInAsync("0549900002");
        var statusB = await oauth.GetConnectionStatusAsync();
        Assert.False(statusB.IsConnected);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => oauth.GetValidAccessTokenAsync(GoogleScopeSelection.FormsReadOnly));
    }

    [Fact]
    public async Task SharedGoogleForms_StructureMapping_PaginatedImport_IdempotentSync_OverrideProtection_RemoteDeleteFlag_AndPrivacy()
    {
        // Tests 3, 4, 5, 6, 9, 10, 11, 12, 14 + Shared Google Form acceptance test!
        // Reject public responder link explicitly.
        Assert.False(GoogleFormsAndSheetsService.TryParseGoogleFormId("https://docs.google.com/forms/d/e/1FAIpQLScPublicLink/viewform", out _, out var pubErr));
        Assert.Contains("Public response-submission links", pubErr!, StringComparison.OrdinalIgnoreCase);
        Assert.True(GoogleFormsAndSheetsService.TryParseGoogleFormId("https://docs.google.com/forms/d/1AbCdEfGhIjKlMnOpQrStUvWxYz/edit", out var parsedFormId, out _));
        Assert.Equal("1AbCdEfGhIjKlMnOpQrStUvWxYz", parsedFormId);

        using var h = new Phase2Harness();
        await h.RegisterAndSignInAsync("0549900003");
        var ws = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("AgriLink Shared Field Survey", "Shared team Google Form study", ResearchMode.Hybrid));

        var starter = await h.Starters.CreateOrGetDraftAsync(ws.Id);
        var obj1Id = Guid.NewGuid();
        await h.Starters.SaveDraftAsync(ws.Id, new SaveResearchStarterRequest(
            starter.ProjectTitle, "AgriLink Ghana field survey.", "Marketplace", "Farmers", "Mobile app",
            "Pricing opacity.", null, null, null, null, null, "Evaluate buyer trust.", null, null, null, null,
            4, starter.ConcurrencyVersion, WritingPreferencesDto.Default,
            [new(obj1Id, "To assess farmer satisfaction with mobile pricing alerts.", "Evaluation", 0)], [], []));

        var syncPhase = 1;
        var formJson = JsonSerializer.Serialize(new
        {
            info = new { title = "Shared AgriLink Farmer Survey", description = "Collected collaboratively by field enumerators." },
            items = new object[]
            {
                new { title = "Demographics", pageBreakItem = new { } },
                new { title = "Respondent Email Address", questionItem = new { question = new { questionId = "q_email", required = false, textQuestion = new { } } } },
                new { title = "Do you sell produce via mobile phone?", questionItem = new { question = new { questionId = "q_yesno", required = true, choiceQuestion = new { type = "RADIO", options = new[] { new { value = "Yes" }, new { value = "No" } } } } } },
                new { title = "Rate satisfaction with direct buyer alerts", questionItem = new { question = new { questionId = "q_likert", required = true, scaleQuestion = new { low = 1, high = 5, lowLabel = "Poor", highLabel = "Excellent" } } } },
                new { title = "Upload farm receipt photo", questionItem = new { question = new { questionId = "q_file", required = false, fileUploadQuestion = new { } } } },
                new
                {
                    title = "Service Quality Grid",
                    questionGroupItem = new
                    {
                        grid = new { columns = new { type = "RADIO", options = new[] { new { value = "Good" }, new { value = "Fair" } } } },
                        questions = new[]
                        {
                            new { questionId = "q_grid_1", required = true, rowQuestion = new { title = "SMS Delivery Speed" } },
                            new { questionId = "q_grid_2", required = true, rowQuestion = new { title = "Price Accuracy" } }
                        }
                    }
                }
            }
        });

        var googleSvc = h.CreateGoogleService((req, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var url = req.RequestUri!.AbsoluteUri;
            if (url.EndsWith($"/forms/{parsedFormId}", StringComparison.Ordinal))
                return Task.FromResult(RawJsonResponse(formJson));

            if (url.Contains("/responses"))
            {
                if (syncPhase == 1 && !url.Contains("pageToken=page2"))
                {
                    return Task.FromResult(JsonResponse(new
                    {
                        nextPageToken = "page2",
                        responses = new[]
                        {
                            new
                            {
                                responseId = "resp_001",
                                lastSubmittedTime = "2026-12-19T08:00:00Z",
                                answers = new Dictionary<string, object>
                                {
                                    ["q_email"] = new { textAnswers = new { answers = new[] { new { value = "private.farmer@example.com" } } } },
                                    ["q_yesno"] = new { textAnswers = new { answers = new[] { new { value = "Yes" } } } },
                                    ["q_likert"] = new { textAnswers = new { answers = new[] { new { value = "4" } } } },
                                    ["q_grid_1"] = new { textAnswers = new { answers = new[] { new { value = "Good" } } } },
                                    ["q_grid_2"] = new { textAnswers = new { answers = new[] { new { value = "Fair" } } } }
                                }
                            }
                        }
                    }));
                }

                if (syncPhase == 1 && url.Contains("pageToken=page2"))
                {
                    return Task.FromResult(JsonResponse(new
                    {
                        responses = new[]
                        {
                            new
                            {
                                responseId = "resp_002",
                                lastSubmittedTime = "2026-12-19T09:00:00Z",
                                answers = new Dictionary<string, object>
                                {
                                    ["q_yesno"] = new { textAnswers = new { answers = new[] { new { value = "No" } } } },
                                    ["q_likert"] = new { textAnswers = new { answers = new[] { new { value = "3" } } } },
                                    ["q_grid_1"] = new { textAnswers = new { answers = new[] { new { value = "Fair" } } } }
                                }
                            }
                        }
                    }));
                }

                // Sync phase 2: resp_001 updated (q_likert 4 -> 5), resp_002 removed remotely, resp_003 added!
                return Task.FromResult(JsonResponse(new
                {
                    responses = new object[]
                    {
                        new
                        {
                            responseId = "resp_001",
                            lastSubmittedTime = "2026-12-20T10:00:00Z",
                            answers = new Dictionary<string, object>
                            {
                                ["q_yesno"] = new { textAnswers = new { answers = new[] { new { value = "Yes" } } } },
                                ["q_likert"] = new { textAnswers = new { answers = new[] { new { value = "5" } } } },
                                ["q_grid_1"] = new { textAnswers = new { answers = new[] { new { value = "Good" } } } }
                            }
                        },
                        new
                        {
                            responseId = "resp_003",
                            lastSubmittedTime = "2026-12-20T11:00:00Z",
                            answers = new Dictionary<string, object>
                            {
                                ["q_yesno"] = new { textAnswers = new { answers = new[] { new { value = "Yes" } } } },
                                ["q_likert"] = new { textAnswers = new { answers = new[] { new { value = "5" } } } }
                            }
                        }
                    }
                }));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        // Inspect preview: 6 total questions (incl. expanded 2-row grid + 1 unsupported fileUpload + 1 PII email), 2 paginated responses!
        var preview = await googleSvc.InspectGoogleFormAsync($"https://docs.google.com/forms/d/{parsedFormId}/edit");
        Assert.True(preview.Succeeded, preview.ErrorMessage);
        Assert.Equal(6, preview.QuestionCount);
        Assert.Equal(2, preview.ResponseCount);
        Assert.Equal(1, preview.UnsupportedQuestionCount);
        Assert.Equal(1, preview.DetectedPiiFieldCount);
        Assert.Contains(preview.Questions, q => q.ExternalGroupTitle == "Service Quality Grid" && q.QuestionText.Contains("SMS Delivery Speed"));

        // Commit import excluding detected PII email field!
        var commit = await googleSvc.CommitGoogleFormImportAsync(new CommitGoogleFormImportRequest(
            ws.Id, parsedFormId, null, null, ExcludeDetectedPiiFields: true, null, "Shared Enumerator Team", IsSharedResource: true));
        Assert.True(commit.Succeeded, commit.ErrorMessage);
        Assert.Equal(5, commit.QuestionsCreated); // Email excluded!
        Assert.Equal(2, commit.RespondentsImported);

        var detail = await h.Questionnaires.GetByIdAsync(ws.Id, commit.QuestionnaireId!.Value);
        Assert.NotNull(detail);
        Assert.True(detail!.IsSharedExternalResource);
        var likertQ = detail.Questions.First(q => q.QuestionType == QuestionnaireQuestionType.LikertScale);

        // Map Likert question to Objective 1 + set a researcher-cleaned override on resp_001!
        await h.Questionnaires.SaveQuestionMappingsAsync(ws.Id, detail.Id, likertQ.Id, new SaveQuestionMappingsRequest([obj1Id], [], null, "Mapped to Obj 1"));
        var resp1 = detail.Respondents.First(r => r.ExternalResponseId == "resp_001");
        await h.Questionnaires.SaveRespondentAsync(ws.Id, detail.Id, new SaveRespondentRequest(
            resp1.Id, resp1.RespondentCode, resp1.SubmittedTimestampUtc,
            [new(likertQ.Id, "4", CleanedValue: "4 (Verified)")]));

        // Repeated sync in Phase 1 produces ZERO duplicates!
        var idempotentSync = await googleSvc.RefreshConnectedResponsesAsync(ws.Id, detail.Id);
        Assert.True(idempotentSync.Succeeded, idempotentSync.ErrorMessage);
        Assert.Equal(0, idempotentSync.NewResponsesAdded);
        Assert.Equal(2, idempotentSync.TotalResponsesAfterSync);

        // Sync Phase 2: resp_003 added, resp_001 updated while preserving researcher-cleaned override, resp_002 flagged (NOT deleted), mapping preserved!
        syncPhase = 2;
        var phase2Sync = await googleSvc.RefreshConnectedResponsesAsync(ws.Id, detail.Id, forceFullReconciliation: true);
        Assert.True(phase2Sync.Succeeded, phase2Sync.ErrorMessage);
        Assert.Equal(1, phase2Sync.NewResponsesAdded);
        Assert.Equal(1, phase2Sync.ExistingResponsesUpdated);
        Assert.Equal(1, phase2Sync.ProtectedCleanedOverrides);
        Assert.Equal(1, phase2Sync.RemoteDeletedFlaggedForReview);
        Assert.Equal(3, phase2Sync.TotalResponsesAfterSync);

        // Offline access & verification: read directly from local SQLite without any Google HTTP call!
        var offlineDetail = await h.Questionnaires.GetByIdAsync(ws.Id, detail.Id);
        Assert.Equal(3, offlineDetail!.Respondents.Count);
        var r1After = offlineDetail.Respondents.First(r => r.ExternalResponseId == "resp_001");
        var r1Val = r1After.Values.First(v => v.QuestionId == likertQ.Id);
        Assert.Equal("5", r1Val.RawValue);
        Assert.Equal("4 (Verified)", r1Val.CleanedValue); // Protected!
        Assert.NotNull(r1Val.SyncConflictNote);
        Assert.True(offlineDetail.Respondents.First(r => r.ExternalResponseId == "resp_002").IsRemoteDeletedPendingReview);
        Assert.Contains(offlineDetail.Questions.First(q => q.Id == likertQ.Id).Mappings, m => m.ResearchObjectiveId == obj1Id);

        // Privacy-safe AI context: includes metadata, sync status, objective mapping, response count — NEVER raw PII or raw answers!
        var ctx = await h.ContextEngine.BuildContextAsync(new BuildResearchContextRequest(
            ws.Id, "Summarize our farmer survey alignment", ResearchContextMode.GeneralResearch, ResearchRequestType.MethodologyAssistance, IncludeAcademicRetrieval: false));
        var prompt = h.PromptBuilder.BuildPrompt(ctx);
        Assert.Contains("Shared AgriLink Farmer Survey", prompt.UserPrompt);
        Assert.Contains("Responses: 3", prompt.UserPrompt);
        Assert.Contains("Mapped Objectives: 1", prompt.UserPrompt);
        Assert.DoesNotContain("private.farmer@example.com", prompt.UserPrompt);
    }

    [Fact]
    public async Task SharedGoogleSheets_WorksheetImport_RowIdentitySync_SchemaChangePreview_AndCancellationRecovery()
    {
        // Tests 7, 8, 14 + Shared Google Sheets acceptance test!
        using var h = new Phase2Harness();
        await h.RegisterAndSignInAsync("0549900004");
        var ws = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Hotel Shared Sheet Study", "Shared Google Sheet", ResearchMode.Hybrid));

        var sheetId = "1SheetIdSharedHotel1234567890";
        var schemaBroken = false;
        var googleSvc = h.CreateGoogleService((req, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var url = req.RequestUri!.AbsoluteUri;
            if (url.Contains("fields=properties.title"))
            {
                return Task.FromResult(JsonResponse(new
                {
                    properties = new { title = "Shared Hotel Survey Responses" },
                    sheets = new[]
                    {
                        new { properties = new { sheetId = 101, title = "Instructions", gridProperties = new { rowCount = 10, columnCount = 2 } } },
                        new { properties = new { sheetId = 202, title = "Responses", gridProperties = new { rowCount = 100, columnCount = 4 } } }
                    }
                }));
            }

            if (url.Contains("/values/"))
            {
                var rows = schemaBroken
                    ? new[] { new[] { "Timestamp", "RenamedColumn", "Satisfaction" }, new[] { "2026-12-20", "A", "5" } }
                    : new[]
                    {
                        new[] { "Response ID", "Timestamp", "Check-In Fast", "Wait Minutes" },
                        new[] { "SH-01", "2026-12-19 10:00", "Yes", "3" },
                        new[] { "SH-02", "2026-12-19 11:00", "No", "12" }
                    };
                return Task.FromResult(JsonResponse(new { values = rows }));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        var preview = await googleSvc.InspectGoogleSheetAsync($"https://docs.google.com/spreadsheets/d/{sheetId}/edit", worksheetTitle: "Responses");
        Assert.True(preview.Succeeded, preview.ErrorMessage);
        Assert.Equal("Responses", preview.SelectedWorksheetTitle);
        Assert.Equal(2, preview.TabularPreview!.TotalDataRowCount);

        var commit = await googleSvc.CommitGoogleSheetImportAsync(new CommitGoogleSheetImportRequest(
            ws.Id, sheetId, "Responses", "202", "A1:ZZ5000", 0, null, null,
            RowIdentityColumnHeader: "Response ID",
            ColumnMappings: preview.TabularPreview.Columns.Select(c => new TabularColumnMappingDto(
                c.ColumnIndex, true, c.IsMetadataOrTimestampColumn, null, c.NormalizedHeader, "Responses",
                c.SuggestedQuestionType, false, c.DetectedDistinctOptions)).ToList(),
            ContributorLabel: "Team Member: Ama",
            IsSharedResource: true));

        Assert.True(commit.Succeeded, commit.ErrorMessage);
        Assert.Equal(2, commit.RespondentsImported);

        // Simulate remote schema change where Row Identity Column disappears -> must request Reconciliation Preview safely!
        schemaBroken = true;
        var schemaSync = await googleSvc.RefreshConnectedResponsesAsync(ws.Id, commit.QuestionnaireId!.Value);
        Assert.False(schemaSync.Succeeded);
        Assert.True(schemaSync.RequiresReconciliationPreview);
        Assert.Contains("Schema change", schemaSync.ErrorMessage!, StringComparison.OrdinalIgnoreCase);

        // Cancellation handling
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelled = await googleSvc.InspectGoogleSheetAsync(sheetId, cancellationToken: cts.Token);
        Assert.False(cancelled.Succeeded);
        Assert.Contains("cancelled", cancelled.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task TeamCollaboration_SeparateQuestionnaireExtraction_AutoMapping_AndMultiContributorMerge_PreservesObjectives()
    {
        // Acceptance tests for: separate questionnaire & response files + merging datasets from multiple team contributors!
        using var h = new Phase2Harness();
        await h.RegisterAndSignInAsync("0549900005");
        var ws = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Team Merged Research Project", "Multi-enumerator study", ResearchMode.Hybrid));

        var starter = await h.Starters.CreateOrGetDraftAsync(ws.Id);
        var obj1Id = Guid.NewGuid();
        var rq1Id = Guid.NewGuid();
        await h.Starters.SaveDraftAsync(ws.Id, new SaveResearchStarterRequest(
            starter.ProjectTitle, "Multi-contributor field data.", "Web App", "Users", "System",
            "Gap", null, null, null, null, null, "Aim", null, null, null, null,
            4, starter.ConcurrencyVersion, WritingPreferencesDto.Default,
            [new(obj1Id, "To measure user adoption across districts.", "Evaluation", 0)],
            [new(rq1Id, "What percentage of respondents adopt the mobile tool?", 0, [obj1Id])], []));

        // 1. Separate questionnaire document upload (TXT/PDF/DOCX extraction)
        var qDocPath = Path.Combine(h.FixturesDir, "team-questionnaire.txt");
        await File.WriteAllTextAsync(qDocPath, """
            SECTION A: Adoption
            1. Do you use the mobile marketplace app? (Yes / No)*
            2. Rate ease of use on a scale of 1 to 5
            3. Primary market town
            """);

        var extracted = await h.DocExtractor.ExtractFromFileAsync(qDocPath);
        Assert.True(extracted.Succeeded, extracted.ErrorMessage);
        Assert.Equal(3, extracted.Questions.Count);
        Assert.Equal(QuestionnaireQuestionType.YesNo, extracted.Questions[0].SuggestedType);
        Assert.Equal(QuestionnaireQuestionType.LikertScale, extracted.Questions[1].SuggestedType);

        var qn = await h.Questionnaires.CreateAsync(ws.Id, new CreateQuestionnaireRequest("Unified Team Questionnaire", null, DatasetSourceType.DocumentExtracted));
        qn = await h.Questionnaires.SaveQuestionsAsync(ws.Id, qn.Id, extracted.Questions.Select((q, i) =>
            new SaveQuestionnaireQuestionRequest(Guid.NewGuid(), q.SectionTitle, $"Q{i + 1}", q.QuestionText, q.SuggestedType, q.IsRequired, i, q.DetectedOptions)).ToList());

        var adoptionQId = qn.Questions[0].Id;
        await h.Questionnaires.SaveQuestionMappingsAsync(ws.Id, qn.Id, adoptionQId, new SaveQuestionMappingsRequest([obj1Id], [rq1Id], null, "Mapped before team merge"));

        // 2. Contributor 1 (Kwame) supplies CSV responses with slightly different headers -> auto-mapped to existing questions!
        var csv1Path = Path.Combine(h.FixturesDir, "kwame-responses.csv");
        await File.WriteAllTextAsync(csv1Path,
            "Response ID,Use mobile marketplace app,Ease of use scale,Primary market town\n" +
            "TM-001,Yes,5,Kumasi\n" +
            "TM-002,No,3,Sunyani\n");

        var prev1 = await h.TabularImporter.InspectFileAsync(csv1Path, existingQuestions: qn.Questions);
        var suggested1 = h.DocExtractor.SuggestColumnMappings(prev1.Columns, qn.Questions);
        Assert.Equal(adoptionQId, suggested1[1].SuggestedExistingQuestionId);

        var merge1 = await h.TabularImporter.CommitImportAsync(new CommitTabularImportRequest(
            ws.Id, qn.Id, null, null, csv1Path, "CSV", 0,
            suggested1.Select(c => new TabularColumnMappingDto(
                c.ColumnIndex, !c.IsMetadataOrTimestampColumn, c.IsMetadataOrTimestampColumn,
                c.SuggestedExistingQuestionId, c.NormalizedHeader, null, c.SuggestedQuestionType, false, c.DetectedDistinctOptions)).ToList(),
            ContributorLabel: "Kwame (Ashanti Team)",
            RowIdentityColumnHeader: "Response ID"));
        Assert.True(merge1.Succeeded, merge1.ErrorMessage);
        Assert.Equal(2, merge1.RespondentsImported);

        // 3. Contributor 2 (Esi) supplies CSV containing 1 overlapping duplicate ID (TM-002) and 1 new row (TM-003)!
        var csv2Path = Path.Combine(h.FixturesDir, "esi-responses.csv");
        await File.WriteAllTextAsync(csv2Path,
            "Response ID,Use mobile marketplace app,Ease of use scale,Primary market town\n" +
            "TM-002,No,3,Sunyani\n" +
            "TM-003,Yes,4,Takoradi\n");

        var prev2 = await h.TabularImporter.InspectFileAsync(csv2Path, existingQuestions: qn.Questions);
        var suggested2 = h.DocExtractor.SuggestColumnMappings(prev2.Columns, qn.Questions);
        var merge2 = await h.TabularImporter.CommitImportAsync(new CommitTabularImportRequest(
            ws.Id, qn.Id, null, null, csv2Path, "CSV", 0,
            suggested2.Select(c => new TabularColumnMappingDto(
                c.ColumnIndex, !c.IsMetadataOrTimestampColumn, c.IsMetadataOrTimestampColumn,
                c.SuggestedExistingQuestionId, c.NormalizedHeader, null, c.SuggestedQuestionType, false, c.DetectedDistinctOptions)).ToList(),
            ContributorLabel: "Esi (Western Team)",
            RowIdentityColumnHeader: "Response ID"));

        Assert.True(merge2.Succeeded, merge2.ErrorMessage);
        Assert.Equal(1, merge2.RespondentsImported); // Duplicate TM-002 skipped with review warning!
        Assert.Contains(merge2.Warnings, w => w.Contains("TM-002", StringComparison.Ordinal));

        // Verify unified questionnaire (NO duplicate questionnaire created!), both contributors recorded, and objective mapping preserved!
        var allQns = await h.Questionnaires.ListAsync(ws.Id);
        Assert.Single(allQns);
        var mergedDetail = await h.Questionnaires.GetByIdAsync(ws.Id, qn.Id);
        Assert.Equal(3, mergedDetail!.Respondents.Count);
        Assert.Contains(mergedDetail.Revisions, r => r.ContributorLabel == "Kwame (Ashanti Team)");
        Assert.Contains(mergedDetail.Revisions, r => r.ContributorLabel == "Esi (Western Team)");
        var adoptionMappings = mergedDetail.Questions.First(q => q.Id == adoptionQId).Mappings;
        Assert.Contains(adoptionMappings, m => m.ResearchObjectiveId == obj1Id);
        Assert.Contains(adoptionMappings, m => m.ResearchQuestionId == rq1Id);
    }

    private static HttpResponseMessage JsonResponse(object payload) =>
        RawJsonResponse(JsonSerializer.Serialize(payload));

    private static HttpResponseMessage RawJsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}
