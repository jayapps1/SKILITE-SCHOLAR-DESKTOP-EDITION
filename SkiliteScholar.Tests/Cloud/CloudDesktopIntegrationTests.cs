using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Cloud;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Infrastructure.AI;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Cloud;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Cloud;

public sealed class CloudDesktopIntegrationTests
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

    private sealed class StubGatewayClient : ICloudAiGatewayClient
    {
        public string GatewayBaseUrl => "https://cloud.skilite.test";
        public bool SimulateOffline { get; set; }
        public bool SimulateRevoked { get; set; }
        public int GenerationCalls { get; private set; }

        public Task<(bool Succeeded, Guid ConnectionId, string DeviceSessionToken, DateTime ExpiresUtc, CloudAccountInfoDto? Account, CloudEntitlementInfoDto? Entitlement, string? Error)>
            LinkDeviceAsync(string oidcAccessToken, string deviceName, string deviceFingerprint, CancellationToken ct = default)
        {
            if (SimulateOffline) return Task.FromResult<(bool, Guid, string, DateTime, CloudAccountInfoDto?, CloudEntitlementInfoDto?, string?)>((false, Guid.Empty, "", default, null, null, "Offline"));
            var accId = Guid.NewGuid();
            var connId = Guid.NewGuid();
            var acc = new CloudAccountInfoDto(accId, "researcher@uni.edu", "Dr. Mensah", "Companion", "Active", DateTime.UtcNow);
            var ent = new CloudEntitlementInfoDto(accId, "Companion", "Active", true, ["gpt-4o-mini", "text-embedding-3-small"], 200, 0, 4096, false, null, "Managed AI enabled.");
            return Task.FromResult<(bool, Guid, string, DateTime, CloudAccountInfoDto?, CloudEntitlementInfoDto?, string?)>((true, connId, "skc_device_token_abc", DateTime.UtcNow.AddDays(30), acc, ent, null));
        }

        public Task<CloudAccountInfoDto?> GetAccountProfileAsync(string token, CancellationToken ct = default)
        {
            if (SimulateOffline) throw new HttpRequestException("Cloud unreachable");
            if (SimulateRevoked) throw new UnauthorizedAccessException("Revoked");
            return Task.FromResult<CloudAccountInfoDto?>(new CloudAccountInfoDto(Guid.NewGuid(), "researcher@uni.edu", "Dr. Mensah", "Companion", "Active", DateTime.UtcNow));
        }

        public Task<CloudEntitlementInfoDto?> GetEntitlementAsync(string token, CancellationToken ct = default)
        {
            if (SimulateOffline) throw new HttpRequestException("Cloud unreachable");
            if (SimulateRevoked) throw new UnauthorizedAccessException("Revoked");
            return Task.FromResult<CloudEntitlementInfoDto?>(new CloudEntitlementInfoDto(Guid.NewGuid(), "Companion", "Active", true, ["gpt-4o-mini"], 200, 1, 4096, false, null, "OK"));
        }

        public Task<IReadOnlyList<CloudDeviceInfoDto>> ListDevicesAsync(string token, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<CloudDeviceInfoDto>>([]);
        public Task<bool> RevokeDeviceAsync(string token, Guid connectionId, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> DisconnectCurrentDeviceAsync(string token, CancellationToken ct = default) => Task.FromResult(!SimulateOffline);
        public Task<IReadOnlyList<AiModelDescriptor>> GetManagedModelsAsync(string token, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AiModelDescriptor>>([new("gpt-4o-mini", AiModelCapability.TextGeneration, "SkiliteCloud")]);
        public Task<CloudConnectionTestOutcome> TestConnectionAsync(string token, CancellationToken ct = default) =>
            Task.FromResult(new CloudConnectionTestOutcome(!SimulateOffline, SimulateOffline ? "Offline" : "Connected", "OK", "Companion", !SimulateOffline, 1, DateTime.UtcNow));

        public Task<AiGenerationResponse> GenerateTextAsync(string token, AiGenerationRequest request, TimeSpan timeout, CancellationToken ct = default)
        {
            GenerationCalls++;
            return Task.FromResult(new AiGenerationResponse(true, request.RequestId, "Managed cloud response", "corr-1", "gpt-4o-mini", 20, 15, AiUsageMeasurementKind.Measured, 0m, "Managed", 10, AiErrorCategory.None, null, DateTime.UtcNow));
        }

        public Task<AiEmbeddingResponse> GenerateEmbeddingsAsync(string token, AiEmbeddingRequest request, TimeSpan timeout, CancellationToken ct = default) =>
            Task.FromResult(new AiEmbeddingResponse(true, request.RequestId, [new float[] { 1f, 0f }], 2, "corr-2", "text-embedding-3-small", 5, AiUsageMeasurementKind.Measured, 0m, "Managed", 8, AiErrorCategory.None, null, DateTime.UtcNow));

        public Task<CloudUsageOverviewDto?> GetUsageSummaryAsync(string token, CancellationToken ct = default) =>
            Task.FromResult<CloudUsageOverviewDto?>(null);

        public Task<IReadOnlyList<CloudPlanInfoDto>> GetPlanCatalogAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<CloudPlanInfoDto>>([]);
    }

    private sealed class StubPersonalOpenAiProvider : IAiProvider
    {
        public AiProviderKind ProviderKind => AiProviderKind.OpenAi;
        public string ProviderKey => "openai";
        public int GenerationCalls { get; private set; }
        public Task<IReadOnlyList<AiModelDescriptor>> ListModelsAsync(string apiKey, TimeSpan timeout, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);
        public Task<AiGenerationResponse> GenerateTextAsync(string apiKey, AiGenerationRequest request, TimeSpan timeout, CancellationToken ct = default)
        {
            GenerationCalls++;
            return Task.FromResult(new AiGenerationResponse(true, request.RequestId, "Personal OpenAI response", "req-p1", "gpt-4o-mini", 10, 10, AiUsageMeasurementKind.Measured, 0m, "Personal", 5, AiErrorCategory.None, null, DateTime.UtcNow));
        }
        public Task<AiEmbeddingResponse> GenerateEmbeddingsAsync(string apiKey, AiEmbeddingRequest request, TimeSpan timeout, CancellationToken ct = default) =>
            Task.FromResult(new AiEmbeddingResponse(true, request.RequestId, [], 0, null, null, 0, AiUsageMeasurementKind.Unavailable, null, null, 0, AiErrorCategory.None, null, DateTime.UtcNow));
    }

    [Fact]
    public async Task LinkingRequiresFreshTotp_IsolatesResearchers_HandlesOffline_AndRespectsExplicitProviderSelection()
    {
        using var scope = new IsolatedStorageScope();
        var clock = new ControllableClock(new DateTimeOffset(2026, 12, 18, 18, 0, 0, TimeSpan.Zero));
        new ApplicationDirectoryInitializer(scope.Paths, NullLogger<ApplicationDirectoryInitializer>.Instance).EnsureDirectories();
        await new DatabaseInitializer(scope.Paths, scope.ContextFactory, clock, NullLogger<DatabaseInitializer>.Instance).InitializeAsync();

        using var settings = new SettingsService(scope.ContextFactory, clock, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        using var memCache = new MemoryCacheService(settings, NullLogger<MemoryCacheService>.Instance);
        var diskCache = new DiskCacheService(scope.Paths, settings, clock, NullLogger<DiskCacheService>.Instance);
        var creds = new InMemoryCredentialStore();
        var totp = new TotpService();
        var enrollment = new TotpEnrollmentService(totp, clock);
        var currentUser = new CurrentUserContext();
        var wsContext = new SkiliteScholar.Application.Workspaces.WorkspaceContext();
        var sessions = new SessionService(scope.ContextFactory, creds, scope.Paths, currentUser, clock);
        var audit = new AuthenticationAuditService(scope.ContextFactory, currentUser, clock, NullLogger<AuthenticationAuditService>.Instance);
        var rPrefs = new ResearcherPreferencesService(scope.ContextFactory, currentUser, clock);
        var auth = new AuthenticationService(scope.ContextFactory, new PhoneNumberNormalizer(), totp, enrollment, new RecoveryCodeService(),
            creds, sessions, audit, currentUser, wsContext, rPrefs, memCache, diskCache, scope.Paths, clock);

        // Register Researcher A
        var checkA = await auth.CheckPhoneForRegistrationAsync("GH", "0549500001");
        var pendA = enrollment.StartRegistrationEnrollment(checkA.NormalizedPhoneNumber!, checkA.CountryIsoCode, checkA.CountryDialCode);
        var secretA = totp.FromBase32(pendA.ManualSetupKey);
        enrollment.VerifyEnrollmentCode(pendA.EnrollmentId, totp.ComputeCode(secretA, clock.GetUtcNow().UtcDateTime));
        Assert.True((await auth.CompleteRegistrationAsync(pendA.EnrollmentId, false)).Succeeded);

        var gateway = new StubGatewayClient();
        var oidc = new OidcPkceAuthenticator(new CloudGatewayClientOptions());
        var cloudConn = new CloudConnectionService(currentUser, creds, auth, gateway, oidc, clock, NullLogger<CloudConnectionService>.Instance);

        // 1. Linking with invalid local TOTP must fail
        var badTotp = await cloudConn.LinkWithVerifiedOidcTokenAsync("000000", "fake-oidc-token");
        Assert.False(badTotp.Succeeded);

        // 2. Linking with fresh valid TOTP succeeds
        clock.Advance(TimeSpan.FromSeconds(35));
        var validCode = totp.ComputeCode(secretA, clock.GetUtcNow().UtcDateTime);
        var linked = await cloudConn.LinkWithVerifiedOidcTokenAsync(validCode, "verified-oidc-token");
        Assert.True(linked.Succeeded);
        Assert.Equal(CloudConnectionState.Connected, linked.Status.State);

        // 3. Offline resilience: when cloud goes unreachable, GetStatusAsync returns Offline without throwing
        gateway.SimulateOffline = true;
        var offlineStatus = await cloudConn.GetStatusAsync(refreshFromServer: true);
        Assert.Equal(CloudConnectionState.Offline, offlineStatus.State);
        gateway.SimulateOffline = false;

        // 4. Explicit provider selection: defaults to Personal OpenAI (no silent switching!)
        var aiCreds = new AiCredentialService(currentUser, creds);
        var aiConfig = new AiProviderConfigurationService(scope.ContextFactory, currentUser, aiCreds, memCache, clock, NullLogger<AiProviderConfigurationService>.Instance);
        await aiConfig.SaveForCurrentResearcherAsync(new SaveAiConfigurationRequest(AiProviderKind.OpenAi, "gpt-4o-mini", "text-embedding-3-small", 1536, 60, 4096, 2, 200, 25m, true, NewApiKey: "sk-personal-key"));

        var personalProvider = new StubPersonalOpenAiProvider();
        var cloudProvider = new SkiliteCloudProvider(gateway);
        var catalog = new AiModelCatalogService([personalProvider, cloudProvider], aiConfig, aiCreds, currentUser, memCache, NullLogger<AiModelCatalogService>.Instance);
        var usage = new AiUsageAndPolicyService(scope.ContextFactory, currentUser, new SkiliteScholar.Infrastructure.Workspaces.WorkspaceService(
            scope.ContextFactory, currentUser, wsContext, new WorkspaceStorageService(scope.Paths, NullLogger<WorkspaceStorageService>.Instance),
            auth, memCache, diskCache, clock, NullLogger<SkiliteScholar.Infrastructure.Workspaces.WorkspaceService>.Instance), clock);
        var exec = new AiExecutionService([personalProvider, cloudProvider], aiConfig, catalog, aiCreds, usage, usage, currentUser, clock, NullLogger<AiExecutionService>.Instance);

        Assert.Equal(AiProviderKind.OpenAi, await aiConfig.GetActiveProviderKindAsync());
        var personalResp = await exec.GenerateTextAsync("Sys", "Hello personal");
        Assert.True(personalResp.Succeeded);
        Assert.Equal(1, personalProvider.GenerationCalls);
        Assert.Equal(0, gateway.GenerationCalls);

        // Explicitly switch to Skilite Cloud AI -> routes through SkiliteCloudProvider
        await aiConfig.SetActiveProviderKindAsync(AiProviderKind.SkiliteCloud);
        var cloudResp = await exec.GenerateTextAsync("Sys", "Hello cloud");
        Assert.True(cloudResp.Succeeded);
        Assert.Equal(1, gateway.GenerationCalls);

        // 5. Researcher B isolation: Researcher B sees Disconnected and cannot read Researcher A's cloud token
        await auth.LogoutAsync();
        var checkB = await auth.CheckPhoneForRegistrationAsync("GH", "0549500002");
        var pendB = enrollment.StartRegistrationEnrollment(checkB.NormalizedPhoneNumber!, checkB.CountryIsoCode, checkB.CountryDialCode);
        var secretB = totp.FromBase32(pendB.ManualSetupKey);
        enrollment.VerifyEnrollmentCode(pendB.EnrollmentId, totp.ComputeCode(secretB, clock.GetUtcNow().UtcDateTime));
        Assert.True((await auth.CompleteRegistrationAsync(pendB.EnrollmentId, false)).Succeeded);

        var statusB = await cloudConn.GetStatusAsync(refreshFromServer: false);
        Assert.Equal(CloudConnectionState.Disconnected, statusB.State);
        Assert.False(statusB.IsLinked);
    }
}
