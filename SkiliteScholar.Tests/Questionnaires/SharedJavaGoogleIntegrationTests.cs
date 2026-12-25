using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Questionnaires;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Questionnaires;

/// <summary>
/// Phase 2B automated tests covering the limited Desktop-to-Java shared Google OAuth integration:
/// HTTPS enforcement for non-loopback endpoints, backend-unavailable offline fallback, explicit
/// Skilite Platform account linking (including TOTP challenge and per-researcher DPAPI isolation),
/// single-use OAuth launch tickets + polling, live verification, Java-proxied Forms &amp; Sheets
/// import/sync with cleaned-override protection, and disconnect/unlink preserving local datasets.
/// </summary>
public sealed class SharedJavaGoogleIntegrationTests
{
    private sealed class FixedClock(DateTimeOffset initial) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => initial;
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

    private sealed class TestEnv : IDisposable
    {
        public IsolatedStorageScope Scope { get; } = new();
        public FixedClock Clock { get; } = new(new DateTimeOffset(2026, 12, 24, 18, 0, 0, TimeSpan.Zero));
        public InMemoryCredentialStore CredStore { get; } = new();
        public CurrentUserContext CurrentUser { get; } = new();
        public WorkspaceContext WorkspaceContext { get; } = new();
        public SettingsService Settings { get; }
        public MemoryCacheService MemoryCache { get; }
        public DiskCacheService DiskCache { get; }
        public TotpService Totp { get; } = new();
        public TotpEnrollmentService Enrollment { get; }
        public AuthenticationService Auth { get; }
        public WorkspaceService Workspaces { get; }
        public QuestionnaireWorkbenchService Questionnaires { get; }

        public TestEnv()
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
            Workspaces = new WorkspaceService(
                Scope.ContextFactory, CurrentUser, WorkspaceContext, wsStorage, Auth, MemoryCache, DiskCache, Clock,
                NullLogger<WorkspaceService>.Instance);
            Questionnaires = new QuestionnaireWorkbenchService(
                Scope.ContextFactory, CurrentUser, Workspaces, MemoryCache, Clock, NullLogger<QuestionnaireWorkbenchService>.Instance);
        }

        public async Task<(Guid ResearcherId, WorkspaceDto Workspace)> RegisterAndCreateWorkspaceAsync(string phone, string name)
        {
            var check = await Auth.CheckPhoneForRegistrationAsync("GH", phone);
            var pending = Enrollment.StartRegistrationEnrollment(check.NormalizedPhoneNumber!, check.CountryIsoCode, check.CountryDialCode);
            var secret = Totp.FromBase32(pending.ManualSetupKey);
            Enrollment.VerifyEnrollmentCode(pending.EnrollmentId, Totp.ComputeCode(secret, Clock.GetUtcNow().UtcDateTime));
            var completed = await Auth.CompleteRegistrationAsync(pending.EnrollmentId, false);
            Assert.True(completed.Succeeded);
            var ws = await Workspaces.CreateAsync(new CreateWorkspaceRequest($"WS-{name}", "Desc", ResearchMode.Hybrid));
            return (completed.ResearcherId!.Value, ws);
        }

        public void Dispose()
        {
            MemoryCache.Dispose();
            Settings.Dispose();
            Scope.Dispose();
        }
    }

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, object payload) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json") };

    [Fact]
    public void NonLoopbackHttpBackendUrlIsRejectedForSecurity()
    {
        var loopback = new JavaIntegrationBackendOptions { BaseUrl = "http://localhost:8096/" };
        Assert.True(loopback.TryGetValidatedBaseUri(out var lbUri, out _));
        Assert.Equal("http://localhost:8096", lbUri!.ToString().TrimEnd('/'));

        var prodHttps = new JavaIntegrationBackendOptions { BaseUrl = "https://api.skilitescholar.example/" };
        Assert.True(prodHttps.TryGetValidatedBaseUri(out var httpsUri, out _));
        Assert.Equal("https://api.skilitescholar.example", httpsUri!.ToString().TrimEnd('/'));

        var insecureRemote = new JavaIntegrationBackendOptions { BaseUrl = "http://api.skilitescholar.example" };
        Assert.False(insecureRemote.TryGetValidatedBaseUri(out _, out var err));
        Assert.Contains("HTTPS", err!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task BackendUnavailableStateReturnsCleanFallbackAndNeverBlocksOfflineStartup()
    {
        using var env = new TestEnv();
        await env.RegisterAndCreateWorkspaceAsync("+233240001001", "Offline Researcher");

        var opts = new JavaIntegrationBackendOptions { BaseUrl = "http://localhost:8096" };
        var directOpts = new GoogleOAuthOptions();
        var failingHttp = new HttpClient(new MockHttpHandler((_, _) =>
            throw new HttpRequestException("Connection refused", new SocketException((int)SocketError.ConnectionRefused))));

        var linkSvc = new JavaPlatformLinkService(opts, env.CurrentUser, env.CredStore, failingHttp, env.Clock, NullLogger<JavaPlatformLinkService>.Instance);
        var directSvc = new GoogleOAuthService(directOpts, env.CurrentUser, env.CredStore, failingHttp, env.Clock, NullLogger<GoogleOAuthService>.Instance);
        var oauth = new JavaBackedGoogleOAuthService(opts, linkSvc, directSvc, directOpts, failingHttp, env.Clock, NullLogger<JavaBackedGoogleOAuthService>.Instance);

        var status = await oauth.GetConnectionStatusAsync();
        Assert.False(status.IsConnected);
        Assert.Equal(GoogleIntegrationState.BackendUnavailable, status.State);
        Assert.NotNull(status.Diagnostics);
        Assert.False(status.Diagnostics!.IsBackendReachable);

        var test = await oauth.TestConnectionAsync();
        Assert.False(test.Succeeded);
        Assert.Equal(GoogleIntegrationState.BackendUnavailable, test.ResultingState);
    }

    [Fact]
    public async Task ProbeClassifiesMissingEndpointServerErrorOAuthUnconfiguredNetworkErrorAndNeverSendsDoubleSlash()
    {
        using var env = new TestEnv();
        await env.RegisterAndCreateWorkspaceAsync("+233240001009", "Diag Researcher");

        var opts = new JavaIntegrationBackendOptions { BaseUrl = "http://localhost:8096" };
        var directOpts = new GoogleOAuthOptions();
        var requestedUris = new List<string>();
        var mode = "404";

        var http = new HttpClient(new MockHttpHandler((req, _) =>
        {
            requestedUris.Add(req.RequestUri!.AbsoluteUri);
            return mode switch
            {
                "404" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)),
                "500" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)),
                "unconfigured" => Task.FromResult(JsonResponse(HttpStatusCode.OK, new { available = true, configured = false })),
                "network" => throw new HttpRequestException("TLS handshake failed"),
                _ => Task.FromResult(JsonResponse(HttpStatusCode.OK, new { available = true, configured = true }))
            };
        }));

        var linkSvc = new JavaPlatformLinkService(opts, env.CurrentUser, env.CredStore, http, env.Clock, NullLogger<JavaPlatformLinkService>.Instance);
        var directSvc = new GoogleOAuthService(directOpts, env.CurrentUser, env.CredStore, http, env.Clock, NullLogger<GoogleOAuthService>.Instance);
        var oauth = new JavaBackedGoogleOAuthService(opts, linkSvc, directSvc, directOpts, http, env.Clock, NullLogger<JavaBackedGoogleOAuthService>.Instance);

        // 1. Running backend missing desktop endpoint (HTTP 404) -> IntegrationEndpointUnavailable (NOT BackendUnavailable!)
        mode = "404";
        var s404 = await oauth.GetConnectionStatusAsync();
        Assert.Equal(GoogleIntegrationState.IntegrationEndpointUnavailable, s404.State);
        Assert.True(s404.Diagnostics!.IsBackendReachable);
        Assert.False(s404.Diagnostics.IsIntegrationEndpointAvailable);
        Assert.Equal(404, s404.Diagnostics.LastHttpStatusCode);

        // 2. Running backend returning HTTP 500 -> ConnectionFailed (NOT BackendUnavailable!)
        mode = "500";
        var s500 = await oauth.GetConnectionStatusAsync();
        Assert.Equal(GoogleIntegrationState.ConnectionFailed, s500.State);
        Assert.True(s500.Diagnostics!.IsBackendReachable);

        // 3. Running backend with configured=false -> IntegrationUnavailable (OAuth configuration unavailable)
        mode = "unconfigured";
        var sUnconf = await oauth.GetConnectionStatusAsync();
        Assert.Equal(GoogleIntegrationState.IntegrationUnavailable, sUnconf.State);
        Assert.True(sUnconf.Diagnostics!.IsIntegrationEndpointAvailable);
        Assert.False(sUnconf.Diagnostics.IsOAuthConfigured);

        // 4. Generic network/TLS error -> NetworkError
        mode = "network";
        var sNet = await oauth.GetConnectionStatusAsync();
        Assert.Equal(GoogleIntegrationState.NetworkError, sNet.State);

        // 5. Verify EVERY request URI had single slash (never //api/v1/...)
        Assert.NotEmpty(requestedUris);
        Assert.All(requestedUris, u => Assert.DoesNotContain("//api/", u, StringComparison.Ordinal));

        // 6. Verify diagnostic report redacts secrets/tokens
        var diag = new GoogleConnectionDiagnosticsDto(
            "Shared Java Platform Backend", "http://localhost:8096", true, true, true, env.Clock.GetUtcNow().UtcDateTime, 401,
            "Failed with Bearer secret-jwt-123 and client_secret=abc and refresh_token=xyz",
            "Re-link account");
        var report = diag.BuildRedactedDiagnosticReport(GoogleIntegrationState.ConnectionFailed);
        Assert.DoesNotContain("secret-jwt-123", report);
        Assert.DoesNotContain("client_secret=abc", report);
        Assert.DoesNotContain("refresh_token=xyz", report);
        Assert.Contains("[REDACTED]", report);
    }

    [Fact]
    public async Task ExplicitAccountLinkingSupportsTotpChallengeAndPerResearcherIsolation()
    {
        using var env = new TestEnv();
        var (researcherA, _) = await env.RegisterAndCreateWorkspaceAsync("+233240001002", "Researcher A");

        var opts = new JavaIntegrationBackendOptions { BaseUrl = "http://localhost:8096" };
        var directOpts = new GoogleOAuthOptions();

        var http = new HttpClient(new MockHttpHandler(async (req, ct) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/desktop/availability"))
                return JsonResponse(HttpStatusCode.OK, new { available = true, configured = true });
            if (path.EndsWith("/api/v1/auth/login"))
            {
                var body = await req.Content!.ReadAsStringAsync(ct);
                if (!body.Contains("PASSWORD_AND_TOTP"))
                    return JsonResponse(HttpStatusCode.BadRequest, new { message = "TOTP authenticator code is required" });
                return JsonResponse(HttpStatusCode.OK, new
                {
                    accessToken = "java-jwt-A",
                    refreshToken = "java-refresh-A",
                    expiresIn = 900,
                    user = new { id = "11111111-1111-1111-1111-111111111111", email = "researcherA@ttu.edu.gh" }
                });
            }
            if (path.EndsWith("/api/v1/auth/logout"))
                return JsonResponse(HttpStatusCode.OK, new { ok = true });
            if (path.EndsWith("/api/v1/integrations/google"))
                return JsonResponse(HttpStatusCode.OK, new { configured = true, connection = (object?)null });

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var linkSvc = new JavaPlatformLinkService(opts, env.CurrentUser, env.CredStore, http, env.Clock, NullLogger<JavaPlatformLinkService>.Instance);
        var directSvc = new GoogleOAuthService(directOpts, env.CurrentUser, env.CredStore, http, env.Clock, NullLogger<GoogleOAuthService>.Instance);
        var oauth = new JavaBackedGoogleOAuthService(opts, linkSvc, directSvc, directOpts, http, env.Clock, NullLogger<JavaBackedGoogleOAuthService>.Instance);

        // Before linking -> AccountLinkingRequired
        var before = await oauth.GetConnectionStatusAsync();
        Assert.Equal(GoogleIntegrationState.AccountLinkingRequired, before.State);

        // Step 1: password only -> backend asks for TOTP
        var step1 = await linkSvc.LinkWithCredentialsAsync("researcherA@ttu.edu.gh", "secret-pass");
        Assert.False(step1.Succeeded);
        Assert.True(step1.RequiresTotpCode);

        // Step 2: password + 6-digit TOTP -> linked!
        var step2 = await linkSvc.LinkWithCredentialsAsync("researcherA@ttu.edu.gh", "secret-pass", "123456");
        Assert.True(step2.Succeeded);
        Assert.Equal("researcherA@ttu.edu.gh", step2.LinkedEmail);

        // Now Google status is NotConnected (ready to click Connect Google Account)
        var afterLink = await oauth.GetConnectionStatusAsync();
        Assert.Equal(GoogleIntegrationState.NotConnected, afterLink.State);
        Assert.True(afterLink.IsClientConfigured);

        // Switch to Researcher B -> Researcher B must NOT inherit Researcher A's platform link!
        await env.RegisterAndCreateWorkspaceAsync("+233240001003", "Researcher B");
        var researcherBStatus = await oauth.GetConnectionStatusAsync();
        Assert.Equal(GoogleIntegrationState.AccountLinkingRequired, researcherBStatus.State);
        Assert.NotEqual(researcherA, env.CurrentUser.ResearcherId);
    }

    [Fact]
    public async Task JavaBackedSignInUsesSingleUseTicketPollsUntilConnectedAndTestsLive()
    {
        using var env = new TestEnv();
        await env.RegisterAndCreateWorkspaceAsync("+233240001004", "OAuth Researcher");

        var opts = new JavaIntegrationBackendOptions { BaseUrl = "http://localhost:8096" };
        var directOpts = new GoogleOAuthOptions();
        var connected = false;
        string? launchedUrl = null;

        var http = new HttpClient(new MockHttpHandler((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/desktop/availability"))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { available = true, configured = true }));
            if (path.EndsWith("/api/v1/auth/login"))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    accessToken = "java-jwt-oauth",
                    refreshToken = "java-refresh-oauth",
                    expiresIn = 900,
                    user = new { id = "22222222-2222-2222-2222-222222222222", email = "scholar@ttu.edu.gh" }
                }));
            if (path.EndsWith("/desktop/authorize/ticket"))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    launchUrl = "http://localhost:8096/api/v1/integrations/google/desktop/authorize/launch?ticket=one-time-ticket-123",
                    expiresInSeconds = 120
                }));
            if (path.EndsWith("/api/v1/integrations/google"))
            {
                return Task.FromResult(connected
                    ? JsonResponse(HttpStatusCode.OK, new { configured = true, connection = new { status = "CONNECTED", account_email = "scholar.google@gmail.com" } })
                    : JsonResponse(HttpStatusCode.OK, new { configured = true, connection = (object?)null }));
            }
            if (path.EndsWith("/desktop/test"))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    succeeded = true,
                    state = "Connected",
                    authenticationVerified = true,
                    resourceAccessVerified = true,
                    email = "scholar.google@gmail.com",
                    grantedScopes = new[] { GoogleOAuthScopes.FormsBodyReadOnly, GoogleOAuthScopes.FormsResponsesReadOnly, GoogleOAuthScopes.SpreadsheetsReadOnly },
                    summaryMessage = "Google authentication and read-only access to the selected Google Form succeeded."
                }));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }));

        var linkSvc = new JavaPlatformLinkService(opts, env.CurrentUser, env.CredStore, http, env.Clock, NullLogger<JavaPlatformLinkService>.Instance);
        await linkSvc.LinkWithCredentialsAsync("scholar@ttu.edu.gh", "password123");

        var directSvc = new GoogleOAuthService(directOpts, env.CurrentUser, env.CredStore, http, env.Clock, NullLogger<GoogleOAuthService>.Instance);
        var oauth = new JavaBackedGoogleOAuthService(
            opts, linkSvc, directSvc, directOpts, http, env.Clock, NullLogger<JavaBackedGoogleOAuthService>.Instance,
            browserLauncher: url =>
            {
                launchedUrl = url;
                connected = true; // Simulate user completing Google consent in browser
                return Task.CompletedTask;
            });

        var signIn = await oauth.SignInAsync(GoogleScopeSelection.FormsAndSheets);
        Assert.True(signIn.Succeeded);
        Assert.Equal("scholar.google@gmail.com", signIn.ConnectedEmail);
        Assert.Contains("ticket=one-time-ticket-123", launchedUrl!);
        Assert.False(await env.CredStore.ExistsAsync(env.CurrentUser.ResearcherId!.Value, "google-oauth-v1")); // No Google tokens stored on Desktop!

        var test = await oauth.TestConnectionAsync(optionalFormUrlOrId: "https://docs.google.com/forms/d/FormId1234567890/edit");
        Assert.True(test.Succeeded);
        Assert.True(test.AuthenticationVerified);
        Assert.True(test.ResourceAccessVerified);
        Assert.Equal(GoogleIntegrationState.Connected, test.ResultingState);
    }

    [Fact]
    public async Task JavaProxyImportsAndSynchronizesGoogleFormAndSheetPreservingCleanedOverridesAndOfflineData()
    {
        using var env = new TestEnv();
        var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("+233240001005", "Sync Researcher");

        var opts = new JavaIntegrationBackendOptions { BaseUrl = "http://localhost:8096" };
        var directOpts = new GoogleOAuthOptions();
        var syncRound = 1;
        var directGoogleCalls = 0;

        var http = new HttpClient(new MockHttpHandler((req, _) =>
        {
            var host = req.RequestUri!.Host;
            if (host.Contains("googleapis.com", StringComparison.OrdinalIgnoreCase))
            {
                directGoogleCalls++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            }

            var path = req.RequestUri.AbsolutePath;
            if (path.EndsWith("/desktop/availability"))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { available = true, configured = true }));
            if (path.EndsWith("/api/v1/auth/login"))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    accessToken = "java-jwt-sync",
                    refreshToken = "java-refresh-sync",
                    expiresIn = 900,
                    user = new { id = "33333333-3333-3333-3333-333333333333", email = "sync@ttu.edu.gh" }
                }));
            if (path.EndsWith("/api/v1/integrations/google"))
            {
                if (req.Method == HttpMethod.Delete)
                    return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { ok = true }));
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { configured = true, connection = new { status = "CONNECTED", account_email = "sync@gmail.com" } }));
            }
            if (path.EndsWith("/desktop/forms/raw"))
            {
                object[] responses = syncRound == 1
                    ?
                    [
                        new { responseId = "resp-1", lastSubmittedTime = "2026-12-20T10:00:00Z", answers = new { q1 = new { textAnswers = new { answers = new[] { new { value = "5" } } } } } },
                        new { responseId = "resp-2", lastSubmittedTime = "2026-12-20T10:05:00Z", answers = new { q1 = new { textAnswers = new { answers = new[] { new { value = "3" } } } } } }
                    ]
                    :
                    [
                        // resp-1 changed remotely to "1", resp-2 removed remotely, resp-3 added!
                        new { responseId = "resp-1", lastSubmittedTime = "2026-12-21T10:00:00Z", answers = new { q1 = new { textAnswers = new { answers = new[] { new { value = "1" } } } } } },
                        new { responseId = "resp-3", lastSubmittedTime = "2026-12-21T10:05:00Z", answers = new { q1 = new { textAnswers = new { answers = new[] { new { value = "4" } } } } } }
                    ];

                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    formId = "FormProxyId12345",
                    form = new
                    {
                        info = new { title = "Shared OAuth Survey", description = "Via Java Proxy" },
                        items = new[]
                        {
                            new
                            {
                                title = "System Usability Rating",
                                questionItem = new
                                {
                                    question = new { questionId = "q1", required = true, scaleQuestion = new { low = 1, high = 5 } }
                                }
                            }
                        }
                    },
                    responses
                }));
            }
            if (path.EndsWith("/desktop/sheets/raw"))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    spreadsheetId = "SheetProxyId12345",
                    selectedWorksheetTitle = "Responses",
                    selectedWorksheetId = "0",
                    range = "A1:ZZ5000",
                    metadata = new
                    {
                        properties = new { title = "Field Survey Sheet" },
                        sheets = new[] { new { properties = new { sheetId = 0, title = "Responses", gridProperties = new { rowCount = 100, columnCount = 5 } } } }
                    },
                    values = new
                    {
                        values = new[]
                        {
                            new[] { "RespondentID", "Satisfaction" },
                            new[] { "S-01", "High" },
                            new[] { "S-02", "Medium" }
                        }
                    }
                }));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }));

        var linkSvc = new JavaPlatformLinkService(opts, env.CurrentUser, env.CredStore, http, env.Clock, NullLogger<JavaPlatformLinkService>.Instance);
        await linkSvc.LinkWithCredentialsAsync("sync@ttu.edu.gh", "pass");
        var directSvc = new GoogleOAuthService(directOpts, env.CurrentUser, env.CredStore, http, env.Clock, NullLogger<GoogleOAuthService>.Instance);
        var oauth = new JavaBackedGoogleOAuthService(opts, linkSvc, directSvc, directOpts, http, env.Clock, NullLogger<JavaBackedGoogleOAuthService>.Instance);
        var dataSvc = new GoogleFormsAndSheetsService(
            env.Scope.ContextFactory, env.CurrentUser, env.Workspaces, oauth, env.MemoryCache, http, env.Clock,
            NullLogger<GoogleFormsAndSheetsService>.Instance, opts, directOpts);

        // 1. Inspect & Import Google Form via Java proxy
        var preview = await dataSvc.InspectGoogleFormAsync("https://docs.google.com/forms/d/FormProxyId12345/edit");
        Assert.True(preview.Succeeded);
        Assert.Equal("Shared OAuth Survey", preview.Title);
        Assert.Equal(2, preview.ResponseCount);

        var imported = await dataSvc.CommitGoogleFormImportAsync(new CommitGoogleFormImportRequest(
            ws.Id, "FormProxyId12345", null, null, ExcludeDetectedPiiFields: true, ExcludedExternalQuestionIds: null));
        Assert.True(imported.Succeeded);
        var qId = imported.QuestionnaireId!.Value;

        // 2. Apply a researcher-cleaned override to resp-1
        var detail = await env.Questionnaires.GetByIdAsync(ws.Id, qId);
        var resp1 = detail!.Respondents.Single(r => r.ExternalResponseId == "resp-1");
        var q1Id = detail.Questions.Single().Id;
        await env.Questionnaires.SaveRespondentAsync(ws.Id, qId, new SaveRespondentRequest(
            resp1.Id, resp1.RespondentCode, null, [new SaveRespondentAnswerRequest(q1Id, "5", "4")]));

        // 3. Synchronise round 2 -> resp-1 cleaned override preserved, resp-2 flagged (not deleted), resp-3 added!
        syncRound = 2;
        var sync = await dataSvc.RefreshConnectedResponsesAsync(ws.Id, qId, forceFullReconciliation: true);
        Assert.True(sync.Succeeded);
        Assert.Equal(1, sync.NewResponsesAdded);
        Assert.Equal(1, sync.ProtectedCleanedOverrides);
        Assert.Equal(1, sync.RemoteDeletedFlaggedForReview);
        Assert.Equal(3, sync.TotalResponsesAfterSync);

        // 4. Inspect Google Sheet via Java proxy
        var sheetPreview = await dataSvc.InspectGoogleSheetAsync("https://docs.google.com/spreadsheets/d/SheetProxyId12345/edit");
        Assert.True(sheetPreview.Succeeded);
        Assert.Equal("Field Survey Sheet", sheetPreview.SpreadsheetTitle);
        Assert.Equal(2, sheetPreview.TabularPreview!.TotalDataRowCount);

        // 5. Verify Google APIs were NEVER called directly from Desktop
        Assert.Equal(0, directGoogleCalls);

        // 6. Disconnect Google & Unlink Platform Account -> local imported questionnaire remains intact offline!
        await oauth.DisconnectAndRevokeAsync();
        await linkSvc.UnlinkAsync();
        var offlineDetail = await env.Questionnaires.GetByIdAsync(ws.Id, qId);
        Assert.NotNull(offlineDetail);
        Assert.Equal(3, offlineDetail!.Respondents.Count);
    }

    [Fact]
    public async Task GoogleFormImport_PreventsZeroQuestionImport_SurfacesLinkedSheetRecovery_AndSupportsStructureOnlyAndDuplicatePrevention()
    {
        using var env = new TestEnv();
        var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("+233240001012", "Extraction Researcher");

        var opts = new JavaIntegrationBackendOptions { BaseUrl = "http://localhost:8096" };
        var directOpts = new GoogleOAuthOptions();
        var returnEmptyStructure = true;
        var formFetchCalls = 0;

        var http = new HttpClient(new MockHttpHandler((req, _) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/desktop/availability"))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { available = true, configured = true }));
            if (path.EndsWith("/api/v1/auth/login"))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    accessToken = "java-jwt-extract",
                    refreshToken = "java-refresh-extract",
                    expiresIn = 900,
                    user = new { id = "44444444-4444-4444-4444-444444444444", email = "extract@ttu.edu.gh" }
                }));
            if (path.EndsWith("/api/v1/integrations/google"))
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new { configured = true, connection = new { status = "CONNECTED", account_email = "extract@gmail.com" } }));
            if (path.EndsWith("/desktop/forms/raw"))
            {
                formFetchCalls++;
                var responses = Enumerable.Range(1, 18).Select(i => new
                {
                    responseId = $"resp-{i:D2}",
                    lastSubmittedTime = "2026-12-24T10:00:00Z",
                    answers = new { q1 = new { textAnswers = new { answers = new[] { new { value = "Agree" } } } } }
                }).ToArray();

                if (returnEmptyStructure)
                {
                    return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                    {
                        formId = "EmptyStructForm12345",
                        linkedSheetId = "LinkedSheetRecovery12345",
                        form = new { info = new { title = "Survey With Missing Items" }, items = Array.Empty<object>() },
                        responses
                    }));
                }

                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    formId = "EmptyStructForm12345",
                    revisionId = "rev-42",
                    linkedSheetId = "LinkedSheetRecovery12345",
                    form = new
                    {
                        info = new { title = "Actual Research Survey", description = "Full questionnaire" },
                        items = new object[]
                        {
                            new { title = "Section A: Usability", pageBreakItem = new { } },
                            new { title = "Instruction", description = "Rate honestly.", textItem = new { } },
                            new
                            {
                                title = "The platform is easy to use",
                                questionItem = new
                                {
                                    question = new
                                    {
                                        questionId = "q1",
                                        required = true,
                                        choiceQuestion = new { type = "RADIO", options = new[] { new { value = "Agree" }, new { value = "Disagree" } } }
                                    }
                                }
                            },
                            new
                            {
                                title = "Overall Rating",
                                questionItem = new
                                {
                                    question = new { questionId = "q2", required = false, ratingQuestion = new { ratingScaleLevel = 5 } }
                                }
                            }
                        }
                    },
                    responses
                }));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }));

        var linkSvc = new JavaPlatformLinkService(opts, env.CurrentUser, env.CredStore, http, env.Clock, NullLogger<JavaPlatformLinkService>.Instance);
        await linkSvc.LinkWithCredentialsAsync("extract@ttu.edu.gh", "pass");
        var directSvc = new GoogleOAuthService(directOpts, env.CurrentUser, env.CredStore, http, env.Clock, NullLogger<GoogleOAuthService>.Instance);
        var oauth = new JavaBackedGoogleOAuthService(opts, linkSvc, directSvc, directOpts, http, env.Clock, NullLogger<JavaBackedGoogleOAuthService>.Instance);
        var dataSvc = new GoogleFormsAndSheetsService(
            env.Scope.ContextFactory, env.CurrentUser, env.Workspaces, oauth, env.MemoryCache, http, env.Clock,
            NullLogger<GoogleFormsAndSheetsService>.Instance, opts, directOpts);

        // 1. 18 responses + 0 questions -> auto-retries once, surfaces actionable warning + linkedSheetId, and blocks empty import!
        var brokenPreview = await dataSvc.InspectGoogleFormAsync("EmptyStructForm12345");
        Assert.True(brokenPreview.Succeeded);
        Assert.Equal(0, brokenPreview.QuestionCount);
        Assert.Equal(18, brokenPreview.ResponseCount);
        Assert.Equal("LinkedSheetRecovery12345", brokenPreview.LinkedSheetId);
        Assert.Contains("18 response(s)", brokenPreview.StructureRetrievalWarning!, StringComparison.OrdinalIgnoreCase);
        Assert.True(formFetchCalls >= 2); // Auto-retried once!

        var blockedCommit = await dataSvc.CommitGoogleFormImportAsync(new CommitGoogleFormImportRequest(
            ws.Id, "EmptyStructForm12345", null, null, true, null));
        Assert.False(blockedCommit.Succeeded);
        Assert.Empty(await env.Questionnaires.ListAsync(ws.Id));

        // 2. Now form structure succeeds -> extracts actual title, sections, guidance, questions (choice + rating)
        returnEmptyStructure = false;
        var goodPreview = await dataSvc.InspectGoogleFormAsync("EmptyStructForm12345");
        Assert.Equal("Actual Research Survey", goodPreview.Title);
        Assert.Equal(2, goodPreview.QuestionCount);
        Assert.Equal(18, goodPreview.ResponseCount);
        Assert.Equal("rev-42", goodPreview.RevisionId);
        Assert.Null(goodPreview.StructureRetrievalWarning);

        // 3. Structure-only import (IncludeResponses: false) imports 2 questions & 0 responses
        var structOnly = await dataSvc.CommitGoogleFormImportAsync(new CommitGoogleFormImportRequest(
            ws.Id, "EmptyStructForm12345", null, null, true, null, IncludeResponses: false));
        Assert.True(structOnly.Succeeded);
        var structDetail = await env.Questionnaires.GetByIdAsync(ws.Id, structOnly.QuestionnaireId!.Value);
        Assert.Equal(2, structDetail!.Questions.Count);
        Assert.Empty(structDetail.Respondents);

        // 4. Repeated import with IncludeResponses: true reuses the SAME questionnaire (no duplicate!) and imports all 18 responses
        var withResponses = await dataSvc.CommitGoogleFormImportAsync(new CommitGoogleFormImportRequest(
            ws.Id, "EmptyStructForm12345", null, null, true, null, IncludeResponses: true));
        Assert.True(withResponses.Succeeded);
        Assert.Equal(structOnly.QuestionnaireId, withResponses.QuestionnaireId);
        Assert.Single(await env.Questionnaires.ListAsync(ws.Id));
        var fullDetail = await env.Questionnaires.GetByIdAsync(ws.Id, withResponses.QuestionnaireId!.Value);
        Assert.Equal(18, fullDetail!.Respondents.Count);
    }
}
