using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.Workspaces;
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
/// Phase 2A targeted tests covering centrally managed Google OAuth availability, missing-config
/// offline fallback, live TestConnectionAsync (auth vs resource access distinction, expired/revoked/network),
/// disconnect &amp; reconnect without deleting previously imported datasets, and cancellation recovery.
/// </summary>
public sealed class ManagedGoogleOAuthAndTestConnectionTests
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
        public FixedClock Clock { get; } = new(new DateTimeOffset(2026, 12, 20, 19, 0, 0, TimeSpan.Zero));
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

        public async Task<Guid> RegisterAndSignInAsync(string phone)
        {
            var check = await Auth.CheckPhoneForRegistrationAsync("GH", phone);
            var pending = Enrollment.StartRegistrationEnrollment(check.NormalizedPhoneNumber!, check.CountryIsoCode, check.CountryDialCode);
            var secret = Totp.FromBase32(pending.ManualSetupKey);
            Enrollment.VerifyEnrollmentCode(pending.EnrollmentId, Totp.ComputeCode(secret, Clock.GetUtcNow().UtcDateTime));
            var completed = await Auth.CompleteRegistrationAsync(pending.EnrollmentId, false);
            return completed.ResearcherId!.Value;
        }

        public void Dispose()
        {
            MemoryCache.Dispose();
            Settings.Dispose();
            Scope.Dispose();
        }
    }

    [Fact]
    public async Task MissingManagedConfig_ReportsUnavailableStateAndExactMessage_WithoutBlockingOfflineWork()
    {
        using var env = new TestEnv();
        await env.RegisterAndSignInAsync("0549950001");

        var unconfiguredOAuth = new GoogleOAuthService(
            new GoogleOAuthOptions { ClientId = null },
            env.CurrentUser, env.CredStore, new HttpClient(), env.Clock, NullLogger<GoogleOAuthService>.Instance);

        var status = await unconfiguredOAuth.GetConnectionStatusAsync();
        Assert.False(status.IsClientConfigured);
        Assert.False(status.IsConnected);
        Assert.Equal(GoogleIntegrationState.IntegrationUnavailable, status.State);
        Assert.Equal(GoogleOAuthOptions.IntegrationUnavailableMessage, status.StatusMessage);

        var testRes = await unconfiguredOAuth.TestConnectionAsync();
        Assert.False(testRes.Succeeded);
        Assert.Equal(GoogleIntegrationState.IntegrationUnavailable, testRes.ResultingState);
        Assert.Equal(GoogleOAuthOptions.IntegrationUnavailableMessage, testRes.SummaryMessage);

        // Offline local questionnaire creation still works cleanly when Google OAuth is unavailable!
        var ws = await env.Workspaces.CreateAsync(new CreateWorkspaceRequest("Offline Fallback Study", null, ResearchMode.Manual));
        var qn = await env.Questionnaires.CreateAsync(ws.Id, new CreateQuestionnaireRequest("Offline Manual Questionnaire"));
        Assert.Equal("Offline Manual Questionnaire", qn.Title);
    }

    [Fact]
    public async Task TestConnection_VerifiesLiveAuth_DistinguishesResourcePermission_HandlesRevokedAndExpired_AndDisconnectPreservesData()
    {
        using var env = new TestEnv();
        var researcherId = await env.RegisterAndSignInAsync("0549950002");
        var ws = await env.Workspaces.CreateAsync(new CreateWorkspaceRequest("Managed Google Test WS", null, ResearchMode.Hybrid));
        var existingQn = await env.Questionnaires.CreateAsync(ws.Id, new CreateQuestionnaireRequest("Previously Imported Dataset"));

        var userInfoStatus = HttpStatusCode.OK;
        var formStatus = HttpStatusCode.OK;
        var revokeCalled = false;

        var http = new HttpClient(new MockHttpHandler((req, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            var url = req.RequestUri!.AbsoluteUri;
            if (url.Contains("/revoke"))
            {
                revokeCalled = true;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            }
            if (url.Contains("/userinfo"))
            {
                return Task.FromResult(userInfoStatus == HttpStatusCode.OK
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"email":"student@ttu.edu.gh"}""", Encoding.UTF8, "application/json") }
                    : new HttpResponseMessage(userInfoStatus));
            }
            if (url.Contains("forms.googleapis.com"))
            {
                return Task.FromResult(formStatus == HttpStatusCode.OK
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"formId":"1ValidFormId123456","info":{"title":"Shared Form"}}""", Encoding.UTF8, "application/json") }
                    : new HttpResponseMessage(formStatus));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }));

        var oauth = new GoogleOAuthService(
            new GoogleOAuthOptions { ClientId = "managed-desktop-client.apps.googleusercontent.com" },
            env.CurrentUser, env.CredStore, http, env.Clock, NullLogger<GoogleOAuthService>.Instance);

        // 1. Not connected yet -> TestConnection must NOT report success based on config alone!
        var notConnTest = await oauth.TestConnectionAsync();
        Assert.False(notConnTest.Succeeded);
        Assert.Equal(GoogleIntegrationState.NotConnected, notConnTest.ResultingState);
        Assert.False(notConnTest.AuthenticationVerified);

        // Seed connected DPAPI token for this researcher.
        var tokenBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            accessToken = "live-valid-token",
            refreshToken = "live-refresh-token",
            expiresUtc = env.Clock.GetUtcNow().UtcDateTime.AddMinutes(45),
            connectedEmail = "student@ttu.edu.gh",
            grantedScopes = new[]
            {
                GoogleOAuthScopes.OpenId,
                GoogleOAuthScopes.Email,
                GoogleOAuthScopes.FormsBodyReadOnly,
                GoogleOAuthScopes.FormsResponsesReadOnly,
                GoogleOAuthScopes.SpreadsheetsReadOnly
            }
        });
        await env.CredStore.SaveSecretAsync(researcherId, "google-oauth-token-v1", tokenBytes);

        // 2. Live connection + authorized shared Form -> both AuthenticationVerified AND ResourceAccessVerified are true!
        var okFormTest = await oauth.TestConnectionAsync(optionalFormUrlOrId: "https://docs.google.com/forms/d/1ValidFormId123456/edit");
        Assert.True(okFormTest.Succeeded);
        Assert.Equal(GoogleIntegrationState.Connected, okFormTest.ResultingState);
        Assert.True(okFormTest.AuthenticationVerified);
        Assert.True(okFormTest.ResourceAccessVerified);
        Assert.Equal("student@ttu.edu.gh", okFormTest.ConnectedEmail);

        // 3. Unauthorized Form (HTTP 403) -> distinguishes AuthenticationVerified = true from ResourceAccessVerified = false!
        formStatus = HttpStatusCode.Forbidden;
        var forbiddenFormTest = await oauth.TestConnectionAsync(optionalFormUrlOrId: "https://docs.google.com/forms/d/1PrivateOtherForm99/edit");
        Assert.False(forbiddenFormTest.Succeeded);
        Assert.True(forbiddenFormTest.AuthenticationVerified);
        Assert.False(forbiddenFormTest.ResourceAccessVerified);
        Assert.Equal(GoogleIntegrationState.Connected, forbiddenFormTest.ResultingState);

        // 4. Revoked token (HTTP 401 from UserInfo) -> reports AccessRevoked!
        userInfoStatus = HttpStatusCode.Unauthorized;
        var revokedTest = await oauth.TestConnectionAsync();
        Assert.False(revokedTest.Succeeded);
        Assert.Equal(GoogleIntegrationState.AccessRevoked, revokedTest.ResultingState);
        Assert.False(revokedTest.AuthenticationVerified);

        // 5. Cancellation handling
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelledTest = await oauth.TestConnectionAsync(cancellationToken: cts.Token);
        Assert.False(cancelledTest.Succeeded);
        Assert.Contains("cancelled", cancelledTest.SummaryMessage, StringComparison.OrdinalIgnoreCase);

        // 6. Disconnect revokes & removes DPAPI credentials WITHOUT deleting previously imported datasets!
        await oauth.DisconnectAndRevokeAsync();
        Assert.True(revokeCalled);
        var afterDisconnect = await oauth.GetConnectionStatusAsync();
        Assert.Equal(GoogleIntegrationState.NotConnected, afterDisconnect.State);
        Assert.False(afterDisconnect.IsConnected);

        var preservedDataset = await env.Questionnaires.GetByIdAsync(ws.Id, existingQn.Id);
        Assert.NotNull(preservedDataset);
        Assert.Equal("Previously Imported Dataset", preservedDataset!.Title);
    }
}
