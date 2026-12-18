using System.Collections.Concurrent;
using System.Net.Http;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.AI;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.AI;

public sealed class AiFoundationTests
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

    /// <summary>
    /// Deterministic fake provider so automated tests never make paid live OpenAI calls.
    /// </summary>
    private sealed class FakeAiProvider(TimeProvider clock) : IAiProvider
    {
        public AiProviderKind ProviderKind => AiProviderKind.OpenAi;
        public string ProviderKey => "openai";
        public int GenerationCalls { get; private set; }
        public int EmbeddingCalls { get; private set; }
        public Func<Task>? OnBeforeGenerate { get; set; }
        public bool FailAuth { get; set; }

        public Task<IReadOnlyList<AiModelDescriptor>> ListModelsAsync(string apiKey, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            if (FailAuth || apiKey == "sk-invalid")
            {
                throw new System.ClientModel.ClientResultException("Unauthorized", null);
            }

            IReadOnlyList<AiModelDescriptor> list =
            [
                new("gpt-4o-mini", AiModelCapability.TextGeneration, "openai"),
                new("text-embedding-3-small", AiModelCapability.Embedding, "openai", 1536)
            ];
            return Task.FromResult(list);
        }

        public async Task<AiGenerationResponse> GenerateTextAsync(string apiKey, AiGenerationRequest request, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            GenerationCalls++;
            if (OnBeforeGenerate is not null) await OnBeforeGenerate();
            cancellationToken.ThrowIfCancellationRequested();

            if (FailAuth || apiKey == "sk-invalid")
            {
                return new AiGenerationResponse(false, request.RequestId, string.Empty, null, null, 0, 0,
                    AiUsageMeasurementKind.Unavailable, null, null, 12,
                    AiErrorCategory.AuthenticationFailed, "Invalid API key.", clock.GetUtcNow().UtcDateTime);
            }

            var model = request.ModelId ?? AiProviderConfiguration.DefaultGenerationModel;
            var (cost, note) = AiPricingCatalog.EstimateCost(model, 120, 40, 0);
            return new AiGenerationResponse(true, request.RequestId, "OK", "req_fake_001", model, 120, 40,
                AiUsageMeasurementKind.Measured, cost, note, 25, AiErrorCategory.None, null, clock.GetUtcNow().UtcDateTime);
        }

        public Task<AiEmbeddingResponse> GenerateEmbeddingsAsync(string apiKey, AiEmbeddingRequest request, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            EmbeddingCalls++;
            cancellationToken.ThrowIfCancellationRequested();

            var model = request.ModelId ?? AiProviderConfiguration.DefaultEmbeddingModel;
            var dims = request.Dimensions ?? 1536;
            var vectors = request.Inputs.Select(_ => (ReadOnlyMemory<float>)new float[dims]).ToList();
            var (cost, note) = AiPricingCatalog.EstimateCost(model, 0, 0, 15);
            return Task.FromResult(new AiEmbeddingResponse(true, request.RequestId, vectors, dims, null, model, 15,
                AiUsageMeasurementKind.Measured, cost, note, 18, AiErrorCategory.None, null, clock.GetUtcNow().UtcDateTime));
        }
    }

    private sealed class AiHarness : IDisposable
    {
        public IsolatedStorageScope Scope { get; } = new();
        public ControllableClock Clock { get; } = new(new DateTimeOffset(2026, 12, 18, 15, 0, 0, TimeSpan.Zero));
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
        public AiCredentialService AiCreds { get; }
        public FakeAiProvider FakeProvider { get; }
        public AiProviderConfigurationService Config { get; }
        public AiModelCatalogService Models { get; }
        public AiUsageAndPolicyService UsageAndPolicy { get; }
        public AiExecutionService Execution { get; }

        public AiHarness()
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

            AiCreds = new AiCredentialService(CurrentUser, CredStore);
            FakeProvider = new FakeAiProvider(Clock);
            Config = new AiProviderConfigurationService(
                Scope.ContextFactory, CurrentUser, AiCreds, MemoryCache, Clock, NullLogger<AiProviderConfigurationService>.Instance);
            Models = new AiModelCatalogService(
                [FakeProvider], Config, AiCreds, CurrentUser, MemoryCache, NullLogger<AiModelCatalogService>.Instance);
            UsageAndPolicy = new AiUsageAndPolicyService(Scope.ContextFactory, CurrentUser, Workspaces, Clock);
            Execution = new AiExecutionService(
                [FakeProvider], Config, Models, AiCreds, UsageAndPolicy, UsageAndPolicy, CurrentUser, Clock,
                NullLogger<AiExecutionService>.Instance);
        }

        public async Task<(Guid ResearcherId, byte[] Secret)> RegisterAndSignInAsync(string phone)
        {
            var check = await Auth.CheckPhoneForRegistrationAsync("GH", phone);
            var pending = Enrollment.StartRegistrationEnrollment(check.NormalizedPhoneNumber!, check.CountryIsoCode, check.CountryDialCode);
            var secret = Totp.FromBase32(pending.ManualSetupKey);
            Enrollment.VerifyEnrollmentCode(pending.EnrollmentId, Totp.ComputeCode(secret, Clock.GetUtcNow().UtcDateTime));
            var completed = await Auth.CompleteRegistrationAsync(pending.EnrollmentId, false);
            return (completed.ResearcherId!.Value, secret);
        }

        public void Dispose()
        {
            MemoryCache.Dispose();
            Settings.Dispose();
            Scope.Dispose();
        }
    }

    [Fact]
    public async Task AiConfiguration_PersistsPerResearcherIncrementsEmbeddingRevisionAndIsolatesCredentials()
    {
        using var h = new AiHarness();
        await h.RegisterAndSignInAsync("0549000001");

        var initial = await h.Config.GetForCurrentResearcherAsync();
        Assert.False(initial.HasApiKeyConfigured);
        Assert.Equal(AiConnectionStatus.NotConfigured, initial.LastConnectionStatus);

        // Save key -> status must be ConfiguredNotTested (never ConnectionSuccessful before testing!)
        var saved = await h.Config.SaveForCurrentResearcherAsync(new SaveAiConfigurationRequest(
            AiProviderKind.OpenAi, "gpt-4o-mini", "text-embedding-3-small", 1536, 60, 4096, 2, 100, 10m, true,
            NewApiKey: "sk-test-fake-key-1234567890"));
        Assert.True(saved.HasApiKeyConfigured);
        Assert.Equal(AiConnectionStatus.ConfiguredNotTested, saved.LastConnectionStatus);
        Assert.Equal(1, saved.EmbeddingModelRevision);
        Assert.DoesNotContain("1234567890", saved.MaskedKeyHint ?? string.Empty);

        // Changing embedding model increments EmbeddingModelRevision for Phase 6B reindexing detection
        var updated = await h.Config.SaveForCurrentResearcherAsync(new SaveAiConfigurationRequest(
            AiProviderKind.OpenAi, "gpt-4o-mini", "text-embedding-3-large", 3072, 60, 4096, 2, 100, 10m, true));
        Assert.Equal(2, updated.EmbeddingModelRevision);

        // Researcher B must NOT see Researcher A's API key or configuration!
        await h.Auth.LogoutAsync();
        await h.RegisterAndSignInAsync("0549000002");
        var otherCfg = await h.Config.GetForCurrentResearcherAsync();
        Assert.False(otherCfg.HasApiKeyConfigured);
        Assert.Equal(AiConnectionStatus.NotConfigured, otherCfg.LastConnectionStatus);
    }

    [Fact]
    public async Task ConnectionTests_UsageRecordingAndLocalLimits_WorkDeterministically()
    {
        using var h = new AiHarness();
        await h.RegisterAndSignInAsync("0549000003");

        await h.Config.SaveForCurrentResearcherAsync(new SaveAiConfigurationRequest(
            AiProviderKind.OpenAi, "gpt-4o-mini", "text-embedding-3-small", 1536, 60, 500, 2, DailyRequestLimit: 3, 25m, EnforceLocalLimits: true,
            NewApiKey: "sk-test-valid-0001"));

        // 1. Model listing succeeds but keeps status ConfiguredNotTested until operation tests pass
        var listTest = await h.Execution.TestCredentialAndModelsAsync();
        Assert.True(listTest.Succeeded);
        Assert.Equal(AiConnectionStatus.ConfiguredNotTested, listTest.Status);

        // 2. Generation test succeeds -> ConnectionSuccessful + usage recorded
        var genTest = await h.Execution.TestGenerationAsync();
        Assert.True(genTest.Succeeded);
        Assert.Equal(AiConnectionStatus.ConnectionSuccessful, genTest.Status);

        // 3. Embedding test succeeds -> 1536 dims + usage recorded
        var embTest = await h.Execution.TestEmbeddingAsync();
        Assert.True(embTest.Succeeded);
        Assert.Equal(AiConnectionStatus.ConnectionSuccessful, embTest.Status);

        // 4. Daily limit (3 requests) is now reached -> next request is blocked BEFORE calling provider!
        var callsBefore = h.FakeProvider.GenerationCalls;
        var blocked = await h.Execution.GenerateTextAsync("sys", "hello", maxOutputTokens: 100);
        Assert.False(blocked.Succeeded);
        Assert.Equal(AiErrorCategory.LimitExceeded, blocked.ErrorCategory);
        Assert.Equal(callsBefore, h.FakeProvider.GenerationCalls);

        // 5. Usage summary reflects exact recorded counts
        var summary = await h.UsageAndPolicy.GetSummaryForCurrentResearcherAsync();
        Assert.Equal(3, summary.TotalRequests);
        Assert.Equal(3, summary.SuccessfulRequests);
        Assert.Equal(120, summary.TotalInputTokens);
        Assert.Equal(40, summary.TotalOutputTokens);
        Assert.Equal(15, summary.TotalEmbeddingTokens);

        // 6. Unknown model pricing returns null cost honestly instead of fabricating a bill
        var (unknownCost, note) = AiPricingCatalog.EstimateCost("unlisted-model-v9", 1000, 500, 0);
        Assert.Null(unknownCost);
        Assert.Contains("unavailable", note, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Security_RejectsUnauthorizedWorkspaceAndStaleResponseOnLogout()
    {
        using var h = new AiHarness();
        await h.RegisterAndSignInAsync("0549000004");
        var wsA = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("WS A", null, ResearchMode.Hybrid));

        await h.Config.SaveForCurrentResearcherAsync(new SaveAiConfigurationRequest(
            AiProviderKind.OpenAi, "gpt-4o-mini", "text-embedding-3-small", 1536, 60, 4096, 2, 50, 25m, true,
            NewApiKey: "sk-test-valid-0002"));

        // Simulate logout mid-flight -> stale response must be rejected with UnauthorizedAccessException!
        h.FakeProvider.OnBeforeGenerate = async () => await h.Auth.LogoutAsync();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            h.Execution.GenerateTextAsync("sys", "prompt", workspaceId: wsA.Id, maxOutputTokens: 100));

        // Researcher B cannot invoke AI scoped to Researcher A's workspace
        h.FakeProvider.OnBeforeGenerate = null;
        await h.RegisterAndSignInAsync("0549000005");
        await h.Config.SaveForCurrentResearcherAsync(new SaveAiConfigurationRequest(
            AiProviderKind.OpenAi, "gpt-4o-mini", "text-embedding-3-small", 1536, 60, 4096, 2, 50, 25m, true,
            NewApiKey: "sk-test-valid-0003"));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            h.Execution.GenerateTextAsync("sys", "prompt", workspaceId: wsA.Id, maxOutputTokens: 100));
    }

    [Fact]
    public void OpenAiErrorClassification_DistinguishesCancellationTimeoutAndTransientNetwork()
    {
        using var callerCts = new CancellationTokenSource();
        callerCts.Cancel();

        var (cancelledCat, _, cancelledRetry) = OpenAiProvider.ClassifyException(new OperationCanceledException(), callerCts.Token);
        Assert.Equal(AiErrorCategory.Cancelled, cancelledCat);
        Assert.False(cancelledRetry);

        var (timeoutCat, _, timeoutRetry) = OpenAiProvider.ClassifyException(new OperationCanceledException(), CancellationToken.None);
        Assert.Equal(AiErrorCategory.Timeout, timeoutCat);
        Assert.False(timeoutRetry);

        var (netCat, _, netRetry) = OpenAiProvider.ClassifyException(new HttpRequestException("offline"), CancellationToken.None);
        Assert.Equal(AiErrorCategory.NetworkUnavailable, netCat);
        Assert.True(netRetry);
    }
}
