using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Cloud;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Infrastructure.AI;
using SkiliteScholar.Infrastructure.AI.Adapters;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.AI;

public sealed class MultiProviderAndBillingTests
{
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

    private sealed class MockHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(responder(request));
        }
    }

    private sealed class NoOpCloudConnection : ICloudConnectionService
    {
        public Task<CloudConnectionStatusDto> GetStatusAsync(bool refreshFromServer = false, CancellationToken ct = default) =>
            Task.FromResult(new CloudConnectionStatusDto(CloudConnectionState.Disconnected, false, null, null, null, null, "Starter", false, null, "http://localhost:5280", "Offline", DateTime.UtcNow));
        public Task<CloudLinkOutcome> ConnectWithBrowserAsync(string code, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<CloudLinkOutcome> LinkWithVerifiedOidcTokenAsync(string code, string token, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<CloudConnectionStatusDto> DisconnectAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<CloudConnectionTestOutcome> TestConnectionAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<string?> TryGetProtectedSessionTokenAsync(Guid researcherId, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task ClearLocalConnectionForResearcherAsync(Guid researcherId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static AiProviderProfileDto MakeProfile(AiAdapterKind kind, AiAuthMethod auth, string url, bool allowLocal = false) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "Test Conn", "test", "Test", kind, auth, url, allowLocal,
            true, "sk-••••", 30, 2048, 2, 100, 10m, true, true, false, false, AiConnectionStatus.ConfiguredNotTested, null, null, 1, []);

    [Fact]
    public void EndpointSecurityValidator_EnforcesHttpsRemote_ExplicitLocalHttp_AndBlocksUrlCredentials()
    {
        Assert.True(EndpointSecurityValidator.ValidateBaseUrl("https://api.deepseek.com/v1", false).IsValid);
        Assert.False(EndpointSecurityValidator.ValidateBaseUrl("http://api.deepseek.com/v1", true).IsValid);
        Assert.False(EndpointSecurityValidator.ValidateBaseUrl("http://localhost:11434", allowExplicitLocalHttp: false).IsValid);
        Assert.True(EndpointSecurityValidator.ValidateBaseUrl("http://localhost:11434", allowExplicitLocalHttp: true).IsValid);
        Assert.False(EndpointSecurityValidator.ValidateBaseUrl("https://user:pass@api.example.com/v1", false).IsValid);
    }

    [Fact]
    public async Task NativeAndCompatibleAdapters_MapOpenAiGeminiAnthropicOllamaAndRejectRedirects()
    {
        var clock = TimeProvider.System;
        var genReq = new AiGenerationRequest(Guid.NewGuid(), null, Guid.NewGuid(), AiOperationType.TextGeneration, "test-model", "System", "Prompt", 256);

        // 1. OpenAI-Compatible (Bearer + JSON parsing)
        var openAiHandler = new MockHttpHandler(req =>
        {
            Assert.Equal("Bearer", req.Headers.Authorization?.Scheme);
            Assert.Equal("sk-compat-123", req.Headers.Authorization?.Parameter);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"id\":\"chatcmpl-1\",\"model\":\"deepseek-chat\",\"choices\":[{\"message\":{\"content\":\"DeepSeek reply\"}}],\"usage\":{\"prompt_tokens\":14,\"completion_tokens\":9}}", Encoding.UTF8, "application/json")
            };
        });
        var compatAdapter = new OpenAiCompatibleAdapter(AiAdapterKind.OpenAiCompatible, clock, t => new HttpClient(openAiHandler) { Timeout = t });
        var compatRes = await compatAdapter.GenerateTextAsync(MakeProfile(AiAdapterKind.OpenAiCompatible, AiAuthMethod.BearerApiKey, "https://api.deepseek.com/v1"), "sk-compat-123", genReq, TimeSpan.FromSeconds(10));
        Assert.True(compatRes.Succeeded);
        Assert.Equal("DeepSeek reply", compatRes.Content);
        Assert.Equal(14, compatRes.InputTokens);

        // Reject 302 redirect to protect credentials
        var redirectHandler = new MockHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.Found));
        var redirectAdapter = new OpenAiCompatibleAdapter(AiAdapterKind.OpenAiCompatible, clock, t => new HttpClient(redirectHandler) { Timeout = t });
        var redirectRes = await redirectAdapter.GenerateTextAsync(MakeProfile(AiAdapterKind.OpenAiCompatible, AiAuthMethod.BearerApiKey, "https://api.example.com/v1"), "sk-secret", genReq, TimeSpan.FromSeconds(10));
        Assert.False(redirectRes.Succeeded);

        // 2. Google Gemini Native (x-goog-api-key header, :generateContent, :embedContent)
        var geminiHandler = new MockHttpHandler(req =>
        {
            Assert.Equal("gm-key-123", req.Headers.GetValues("x-goog-api-key").Single());
            if (req.RequestUri!.AbsoluteUri.Contains(":embedContent"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"embedding\":{\"values\":[0.5,0.25,0.75]}}", Encoding.UTF8, "application/json") };
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"Gemini reply\"}]}}],\"usageMetadata\":{\"promptTokenCount\":11,\"candidatesTokenCount\":7}}", Encoding.UTF8, "application/json") };
        });
        var gemini = new GeminiNativeAdapter(clock, t => new HttpClient(geminiHandler) { Timeout = t });
        var gemProfile = MakeProfile(AiAdapterKind.GeminiNative, AiAuthMethod.GoogleApiKeyHeader, "https://generativelanguage.googleapis.com/v1beta");
        var gemGen = await gemini.GenerateTextAsync(gemProfile, "gm-key-123", genReq, TimeSpan.FromSeconds(10));
        Assert.True(gemGen.Succeeded);
        Assert.Equal("Gemini reply", gemGen.Content);
        var gemEmb = await gemini.GenerateEmbeddingsAsync(gemProfile, "gm-key-123", new AiEmbeddingRequest(Guid.NewGuid(), null, Guid.NewGuid(), AiOperationType.EmbeddingGeneration, "text-embedding-004", ["hello"]), TimeSpan.FromSeconds(10));
        Assert.True(gemEmb.Succeeded);
        Assert.Equal(3, gemEmb.Dimensions);

        // 3. Anthropic Native (x-api-key + anthropic-version, explicit embedding rejection)
        var anthHandler = new MockHttpHandler(req =>
        {
            Assert.Equal("anth-key-123", req.Headers.GetValues("x-api-key").Single());
            Assert.Equal(AnthropicNativeAdapter.AnthropicApiVersion, req.Headers.GetValues("anthropic-version").Single());
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"id\":\"msg_1\",\"content\":[{\"type\":\"text\",\"text\":\"Claude reply\"}],\"usage\":{\"input_tokens\":19,\"output_tokens\":12}}", Encoding.UTF8, "application/json") };
        });
        var anth = new AnthropicNativeAdapter(clock, t => new HttpClient(anthHandler) { Timeout = t });
        var anthProfile = MakeProfile(AiAdapterKind.AnthropicNative, AiAuthMethod.AnthropicApiKeyHeader, "https://api.anthropic.com/v1");
        var anthGen = await anth.GenerateTextAsync(anthProfile, "anth-key-123", genReq, TimeSpan.FromSeconds(10));
        Assert.True(anthGen.Succeeded);
        Assert.Equal("Claude reply", anthGen.Content);
        var anthEmb = await anth.GenerateEmbeddingsAsync(anthProfile, "anth-key-123", new AiEmbeddingRequest(Guid.NewGuid(), null, Guid.NewGuid(), AiOperationType.EmbeddingGeneration, "claude", ["hello"]), TimeSpan.FromSeconds(10));
        Assert.False(anthEmb.Succeeded);
        Assert.Equal(AiErrorCategory.InvalidParameters, anthEmb.ErrorCategory);

        // 4. Ollama Local (/api/tags, /api/chat, /api/embed)
        var ollamaHandler = new MockHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/api/tags"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"models\":[{\"name\":\"llama3.1\"},{\"name\":\"nomic-embed-text\"}]}", Encoding.UTF8, "application/json") };
            if (req.RequestUri!.AbsolutePath.EndsWith("/api/embed"))
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"embeddings\":[[0.1,0.2,0.3,0.4]]}", Encoding.UTF8, "application/json") };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"message\":{\"content\":\"Ollama local reply\"},\"prompt_eval_count\":8,\"eval_count\":6}", Encoding.UTF8, "application/json") };
        });
        var ollama = new OllamaLocalAdapter(clock, t => new HttpClient(ollamaHandler) { Timeout = t });
        var ollamaProfile = MakeProfile(AiAdapterKind.OllamaLocal, AiAuthMethod.NoneLocal, "http://localhost:11434", allowLocal: true);
        var tags = await ollama.DiscoverModelsAsync(ollamaProfile, null, TimeSpan.FromSeconds(10));
        Assert.Equal(2, tags.Count);
        Assert.True(tags.First(m => m.ModelId == "nomic-embed-text").SupportsEmbeddings);
        var olGen = await ollama.GenerateTextAsync(ollamaProfile, null, genReq, TimeSpan.FromSeconds(10));
        Assert.True(olGen.Succeeded);
        Assert.Equal("Ollama local reply", olGen.Content);
    }

    [Fact]
    public async Task MultiProviderRegistry_MigratesLegacyOpenAi_RoutesIndependently_AndIsolatesCredentials()
    {
        using var scope = new IsolatedStorageScope();
        var clock = TimeProvider.System;
        new ApplicationDirectoryInitializer(scope.Paths, NullLogger<ApplicationDirectoryInitializer>.Instance).EnsureDirectories();
        await new DatabaseInitializer(scope.Paths, scope.ContextFactory, clock, NullLogger<DatabaseInitializer>.Instance).InitializeAsync();

        using var settings = new SettingsService(scope.ContextFactory, clock, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        using var mem = new MemoryCacheService(settings, NullLogger<MemoryCacheService>.Instance);
        var disk = new DiskCacheService(scope.Paths, settings, clock, NullLogger<DiskCacheService>.Instance);
        var creds = new InMemoryCredentialStore();
        var totp = new TotpService();
        var enr = new TotpEnrollmentService(totp, clock);
        var user = new CurrentUserContext();
        var wsCtx = new SkiliteScholar.Application.Workspaces.WorkspaceContext();
        var sessions = new SessionService(scope.ContextFactory, creds, scope.Paths, user, clock);
        var audit = new AuthenticationAuditService(scope.ContextFactory, user, clock, NullLogger<AuthenticationAuditService>.Instance);
        var prefs = new ResearcherPreferencesService(scope.ContextFactory, user, clock);
        var auth = new AuthenticationService(scope.ContextFactory, new PhoneNumberNormalizer(), totp, enr, new RecoveryCodeService(), creds, sessions, audit, user, wsCtx, prefs, mem, disk, scope.Paths, clock);

        // Register Researcher A & save legacy Phase 6A OpenAI key
        var checkA = await auth.CheckPhoneForRegistrationAsync("GH", "0549700001");
        var pendA = enr.StartRegistrationEnrollment(checkA.NormalizedPhoneNumber!, checkA.CountryIsoCode, checkA.CountryDialCode);
        var secretA = totp.FromBase32(pendA.ManualSetupKey);
        enr.VerifyEnrollmentCode(pendA.EnrollmentId, totp.ComputeCode(secretA, clock.GetUtcNow().UtcDateTime));
        var regA = await auth.CompleteRegistrationAsync(pendA.EnrollmentId, false);
        Assert.True(regA.Succeeded);

        var legacyCreds = new AiCredentialService(user, creds);
        await legacyCreds.SaveProviderApiKeyAsync(regA.ResearcherId!.Value, "openai", "sk-legacy-preserved-key");

        var registry = new AiProviderRegistry();
        var validator = new AiCapabilityValidator();
        var factory = new AiProviderFactory([new OpenAiCompatibleAdapter(AiAdapterKind.OpenAiNative, clock), new AnthropicNativeAdapter(clock), new OllamaLocalAdapter(clock)]);
        var svc = new AiProviderProfileAndRoutingService(scope.ContextFactory, user, creds, legacyCreds, new NoOpCloudConnection(), registry, factory, validator, clock, NullLogger<AiProviderProfileAndRoutingService>.Instance);

        // 1. Safe migration of existing OpenAI config preserves API key!
        var migratedList = await svc.ListForCurrentResearcherAsync();
        Assert.Single(migratedList);
        Assert.Equal("Personal OpenAI", migratedList[0].ConnectionName);
        Assert.True(migratedList[0].HasCredentialConfigured);
        Assert.Equal("sk-legacy-preserved-key", await svc.TryReadProfileCredentialAsync(regA.ResearcherId.Value, migratedList[0].Id, AiAdapterKind.OpenAiNative));

        // 2. Multiple connections per provider + Anthropic + Local Ollama
        var uniOpenAi = await svc.SaveProfileAsync(new SaveAiProviderProfileRequest(null, "University OpenAI", "openai", AiAdapterKind.OpenAiNative, AiAuthMethod.BearerApiKey, "https://api.openai.com/v1", false, "sk-uni-key"));
        var claude = await svc.SaveProfileAsync(new SaveAiProviderProfileRequest(null, "Research Claude", "anthropic", AiAdapterKind.AnthropicNative, AiAuthMethod.AnthropicApiKeyHeader, "https://api.anthropic.com/v1", false, "sk-ant-key"));
        var ollama = await svc.SaveProfileAsync(new SaveAiProviderProfileRequest(null, "Local Ollama", "ollama", AiAdapterKind.OllamaLocal, AiAuthMethod.NoneLocal, "http://localhost:11434", true, null));

        // Manual model registration
        await svc.RegisterManualModelAsync(new RegisterManualModelRequest(ollama.Id, "bge-m3", "BGE M3 Local", false, true, EmbeddingDimensions: 1024));

        // 3. Independent routing: Claude for ResearchAssistant, Ollama for RAG Embeddings
        await svc.SetAssignmentAsync(new SetAiModelAssignmentRequest(AiTaskRole.ResearchAssistant, claude.Id, "claude-sonnet-4-5"));
        await svc.SetAssignmentAsync(new SetAiModelAssignmentRequest(AiTaskRole.RagEmbeddings, ollama.Id, "bge-m3"));

        // Capability validator rejects assigning Anthropic to RAG Embeddings
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            svc.SetAssignmentAsync(new SetAiModelAssignmentRequest(AiTaskRole.RagEmbeddings, claude.Id, "claude-sonnet-4-5")));

        var genRoute = await svc.ResolveRouteAsync(AiTaskRole.ResearchAssistant);
        var embRoute = await svc.ResolveRouteAsync(AiTaskRole.RagEmbeddings);
        Assert.Equal(claude.Id, genRoute!.Value.Profile.Id);
        Assert.Equal(ollama.Id, embRoute!.Value.Profile.Id);
        Assert.Equal("bge-m3", embRoute.Value.ModelId);

        // Embedding compatibility detects provider/model/dimension mismatch
        var compat1 = await svc.GetActiveEmbeddingCompatibilityAsync();
        Assert.NotNull(compat1);
        Assert.Equal(1024, compat1!.Dimensions);
        var different = compat1 with { ProviderProfileId = uniOpenAi.Id, EmbeddingModelId = "text-embedding-3-small", Dimensions = 1536 };
        Assert.False(validator.AreEmbeddingsCompatible(compat1, different));

        // 4. Cross-researcher isolation
        await auth.LogoutAsync();
        var checkB = await auth.CheckPhoneForRegistrationAsync("GH", "0549700002");
        var pendB = enr.StartRegistrationEnrollment(checkB.NormalizedPhoneNumber!, checkB.CountryIsoCode, checkB.CountryDialCode);
        var secretB = totp.FromBase32(pendB.ManualSetupKey);
        enr.VerifyEnrollmentCode(pendB.EnrollmentId, totp.ComputeCode(secretB, clock.GetUtcNow().UtcDateTime));
        Assert.True((await auth.CompleteRegistrationAsync(pendB.EnrollmentId, false)).Succeeded);

        Assert.Empty(await svc.ListForCurrentResearcherAsync());
    }

    [Fact]
    public void NavigationCatalogAndRegistry_ExposeDedicatedPagesAndAccurateProviderFlags()
    {
        Assert.NotNull(NavigationCatalog.Find(AppRoutes.PlansBilling));
        Assert.NotNull(NavigationCatalog.Find(AppRoutes.AiProviders));

        var registry = new AiProviderRegistry();
        var cloud = registry.FindByPresetId("skilite-cloud")!;
        Assert.True(cloud.IsManagedCloudProvider);
        Assert.False(cloud.RequiresApiKey);
        Assert.False(cloud.AllowsCustomBaseUrl);

        var ollama = registry.FindByPresetId("ollama")!;
        Assert.True(ollama.IsLocalProvider);
        Assert.False(ollama.RequiresApiKey);

        var anthropic = registry.FindByPresetId("anthropic")!;
        Assert.False(anthropic.DefaultCapabilities.SupportsEmbeddings);
    }
}
