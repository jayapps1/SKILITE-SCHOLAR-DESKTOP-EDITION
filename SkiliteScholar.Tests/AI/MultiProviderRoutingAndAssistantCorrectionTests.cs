using System.Collections.Concurrent;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Cloud;
using SkiliteScholar.Application.Retrieval;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Assistant;
using SkiliteScholar.Domain.Retrieval;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.AI;
using SkiliteScholar.Infrastructure.Assistant;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.ResearchStarter;
using SkiliteScholar.Infrastructure.Retrieval;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Sources;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Infrastructure.Templates;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Tests.Helpers;
using Xunit;

namespace SkiliteScholar.Tests.AI;

public sealed class MultiProviderRoutingAndAssistantCorrectionTests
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

    private sealed class StubCloudConnectionService : ICloudConnectionService
    {
        public string? SessionToken { get; set; }
        public Task<CloudConnectionStatusDto> GetStatusAsync(bool refreshFromServer = false, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CloudConnectionStatusDto(
                string.IsNullOrWhiteSpace(SessionToken) ? CloudConnectionState.Disconnected : CloudConnectionState.Connected,
                !string.IsNullOrWhiteSpace(SessionToken), null, null, null, null, "Starter", false, null, "https://localhost:7142", "Local Starter", DateTime.UtcNow));
        public Task<CloudLinkOutcome> ConnectWithBrowserAsync(string freshTotpCode, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CloudLinkOutcome> LinkWithVerifiedOidcTokenAsync(string freshTotpCode, string oidcAccessToken, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<CloudConnectionStatusDto> DisconnectAsync(CancellationToken cancellationToken = default) => GetStatusAsync(false, cancellationToken);
        public Task<CloudConnectionTestOutcome> TestConnectionAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<string?> TryGetProtectedSessionTokenAsync(Guid researcherId, CancellationToken cancellationToken = default) => Task.FromResult(SessionToken);
        public Task ClearLocalConnectionForResearcherAsync(Guid researcherId, CancellationToken cancellationToken = default) { SessionToken = null; return Task.CompletedTask; }
    }

    private sealed class RecordingAdapter(AiAdapterKind kind, TimeProvider clock) : IAiProviderAdapter
    {
        public AiAdapterKind AdapterKind => kind;
        public List<(Guid ProfileId, string BaseUrl, string? ModelId, string? Credential)> GenerationCalls { get; } = [];
        public List<(Guid ProfileId, string BaseUrl, string? ModelId, string? Credential)> EmbeddingCalls { get; } = [];
        public int DiscoveryCalls { get; private set; }

        public Task<IReadOnlyList<AiModelDefinitionDto>> DiscoverModelsAsync(
            AiProviderProfileDto profile, string? credential, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            DiscoveryCalls++;
            IReadOnlyList<AiModelDefinitionDto> list = kind switch
            {
                AiAdapterKind.OllamaLocal =>
                [
                    new(Guid.NewGuid(), profile.Id, "nomic-embed-text", "nomic-embed-text", false, true, false, true, false, false, false, false, null, null, 768),
                    new(Guid.NewGuid(), profile.Id, "llama3.1", "llama3.1", false, true, true, false, true, false, true, false, null, null, null)
                ],
                _ =>
                [
                    new(Guid.NewGuid(), profile.Id, "deepseek-chat", "deepseek-chat", false, true, true, false, true, false, true, true, 64000, 8192, null),
                    new(Guid.NewGuid(), profile.Id, "deepseek-reasoner", "deepseek-reasoner", false, true, true, false, true, false, true, true, 64000, 8192, null)
                ]
            };
            return Task.FromResult(list);
        }

        public Task<AiGenerationResponse> GenerateTextAsync(
            AiProviderProfileDto profile, string? credential, AiGenerationRequest request, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            GenerationCalls.Add((profile.Id, profile.BaseUrl, request.ModelId, credential));
            var content = request.ExpectJsonObject
                ? $"{{\"responseText\":\"Generated via {profile.ConnectionName} ({request.ModelId})\",\"referencedEvidenceIds\":[],\"missingInformationWarnings\":[],\"unsupportedClaims\":[],\"followUpSuggestions\":[]}}"
                : $"Generated via {profile.ConnectionName} ({request.ModelId})";
            return Task.FromResult(new AiGenerationResponse(
                true, request.RequestId, content, $"req-{kind}", request.ModelId, 100, 45,
                AiUsageMeasurementKind.Measured, null, null, 12, AiErrorCategory.None, null, clock.GetUtcNow().UtcDateTime));
        }

        public Task<AiEmbeddingResponse> GenerateEmbeddingsAsync(
            AiProviderProfileDto profile, string? credential, AiEmbeddingRequest request, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            EmbeddingCalls.Add((profile.Id, profile.BaseUrl, request.ModelId, credential));
            IReadOnlyList<ReadOnlyMemory<float>> vecs = request.Inputs.Select(_ => new ReadOnlyMemory<float>([0.5f, 0.5f, 0.5f, 0.5f])).ToList();
            return Task.FromResult(new AiEmbeddingResponse(
                true, request.RequestId, vecs, 4, $"emb-{kind}", request.ModelId, 20,
                AiUsageMeasurementKind.Measured, null, null, 8, AiErrorCategory.None, null, clock.GetUtcNow().UtcDateTime));
        }
    }

    private sealed class TestHarness : IDisposable
    {
        public IsolatedStorageScope Scope { get; } = new();
        public CurrentUserContext CurrentUser { get; } = new();
        public WorkspaceContext WorkspaceContext { get; } = new();
        public InMemoryCredentialStore CredStore { get; } = new();
        public StubCloudConnectionService CloudConn { get; } = new();
        public TotpService Totp { get; } = new();
        public TotpEnrollmentService Enrollment { get; }
        public AuthenticationService Auth { get; }
        public RecordingAdapter OpenAiCompatibleAdapter { get; }
        public RecordingAdapter OllamaAdapter { get; }
        public RecordingAdapter OpenAiNativeAdapter { get; }
        public RecordingAdapter ManagedCloudAdapter { get; }
        public AiProviderProfileAndRoutingService RoutingAndProfiles { get; }
        public AiExecutionService Execution { get; }
        public WorkspaceService Workspaces { get; }
        public ResearchContextEngine ContextEngine { get; }
        public SemanticRetrievalService Retrieval { get; }
        public AcademicSourceService Sources { get; }

        public TestHarness()
        {
            var clock = TimeProvider.System;
            new ApplicationDirectoryInitializer(Scope.Paths, NullLogger<ApplicationDirectoryInitializer>.Instance).EnsureDirectories();
            new DatabaseInitializer(Scope.Paths, Scope.ContextFactory, clock, NullLogger<DatabaseInitializer>.Instance)
                .InitializeAsync().GetAwaiter().GetResult();

            var settings = new SettingsService(Scope.ContextFactory, clock, NullLogger<SettingsService>.Instance);
            settings.LoadAsync().GetAwaiter().GetResult();
            var memCache = new MemoryCacheService(settings, NullLogger<MemoryCacheService>.Instance);
            var diskCache = new DiskCacheService(Scope.Paths, settings, clock, NullLogger<DiskCacheService>.Instance);
            Enrollment = new TotpEnrollmentService(Totp, clock);
            var sessions = new SessionService(Scope.ContextFactory, CredStore, Scope.Paths, CurrentUser, clock);
            var audit = new AuthenticationAuditService(Scope.ContextFactory, CurrentUser, clock, NullLogger<AuthenticationAuditService>.Instance);
            var rPrefs = new ResearcherPreferencesService(Scope.ContextFactory, CurrentUser, clock);
            var wsStorage = new WorkspaceStorageService(Scope.Paths, NullLogger<WorkspaceStorageService>.Instance);

            Auth = new AuthenticationService(
                Scope.ContextFactory, new PhoneNumberNormalizer(), Totp, Enrollment, new RecoveryCodeService(),
                CredStore, sessions, audit, CurrentUser, WorkspaceContext, rPrefs, memCache, diskCache, Scope.Paths, clock);
            var profiles = new UserProfileService(Scope.ContextFactory, CurrentUser, Scope.Paths, clock, memCache);
            Workspaces = new WorkspaceService(
                Scope.ContextFactory, CurrentUser, WorkspaceContext, wsStorage, Auth, memCache, diskCache, clock,
                NullLogger<WorkspaceService>.Instance);

            var legacyCreds = new AiCredentialService(CurrentUser, CredStore);
            var legacyConfig = new AiProviderConfigurationService(Scope.ContextFactory, CurrentUser, legacyCreds, memCache, clock, NullLogger<AiProviderConfigurationService>.Instance);
            var usage = new AiUsageAndPolicyService(Scope.ContextFactory, CurrentUser, Workspaces, clock);

            OpenAiCompatibleAdapter = new RecordingAdapter(AiAdapterKind.OpenAiCompatible, clock);
            OllamaAdapter = new RecordingAdapter(AiAdapterKind.OllamaLocal, clock);
            OpenAiNativeAdapter = new RecordingAdapter(AiAdapterKind.OpenAiNative, clock);
            ManagedCloudAdapter = new RecordingAdapter(AiAdapterKind.SkiliteCloudManaged, clock);
            var factory = new AiProviderFactory([OpenAiCompatibleAdapter, OllamaAdapter, OpenAiNativeAdapter, ManagedCloudAdapter]);

            RoutingAndProfiles = new AiProviderProfileAndRoutingService(
                Scope.ContextFactory, CurrentUser, CredStore, legacyCreds, CloudConn,
                new AiProviderRegistry(), factory, new AiCapabilityValidator(), clock,
                NullLogger<AiProviderProfileAndRoutingService>.Instance);

            var catalog = new AiModelCatalogService([], legacyConfig, legacyCreds, CurrentUser, memCache, NullLogger<AiModelCatalogService>.Instance);
            Execution = new AiExecutionService(
                [], legacyConfig, catalog, legacyCreds, usage, usage, CurrentUser, clock,
                NullLogger<AiExecutionService>.Instance,
                RoutingAndProfiles, RoutingAndProfiles, factory);

            Retrieval = new SemanticRetrievalService(
                Scope.ContextFactory, CurrentUser, Workspaces, wsStorage, legacyConfig, Execution, memCache,
                RoutingAndProfiles, RoutingAndProfiles);

            var extractor = new DocumentTextExtractor(NullLogger<DocumentTextExtractor>.Instance);
            Sources = new AcademicSourceService(
                Scope.ContextFactory, CurrentUser, Workspaces, wsStorage, extractor, new ReferenceMetadataParser(),
                memCache, clock, NullLogger<AcademicSourceService>.Instance);

            var starterSvc = new ResearchStarterService(Scope.ContextFactory, CurrentUser, Workspaces, memCache, clock, NullLogger<ResearchStarterService>.Instance);
            var starterCtx = new ResearchStarterContextService(starterSvc, profiles, CurrentUser, memCache, clock);
            var tplSvc = new ResearchTemplateService(Scope.ContextFactory, CurrentUser, Workspaces, wsStorage, memCache, clock, NullLogger<ResearchTemplateService>.Instance);
            var tplCtx = new ResearchTemplateContextService(tplSvc, starterSvc, CurrentUser, memCache, clock);

            ContextEngine = new ResearchContextEngine(
                Scope.ContextFactory, CurrentUser, Workspaces, starterCtx, tplCtx, Retrieval, Sources,
                legacyConfig, new ContextBudgetService(), clock, RoutingAndProfiles, RoutingAndProfiles);
        }

        public async Task<Guid> RegisterAndSignInAsync(string phone = "0201234567")
        {
            var check = await Auth.CheckPhoneForRegistrationAsync("GH", phone);
            var pending = Enrollment.StartRegistrationEnrollment(check.NormalizedPhoneNumber!, check.CountryIsoCode, check.CountryDialCode);
            var secret = Totp.FromBase32(pending.ManualSetupKey);
            Enrollment.VerifyEnrollmentCode(pending.EnrollmentId, Totp.ComputeCode(secret, DateTime.UtcNow));
            var res = await Auth.CompleteRegistrationAsync(pending.EnrollmentId, false);
            Assert.True(res.Succeeded, res.ErrorMessage);
            return CurrentUser.ResearcherId!.Value;
        }

        public void Dispose() => Scope.Dispose();
    }

    [Fact]
    public async Task StarterWithDeepSeekAndNoOpenAiKey_TestsAndGeneratesThroughSameAdapter_AndContextEngineReportsReady()
    {
        using var h = new TestHarness();
        await h.RegisterAndSignInAsync();
        var ws = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Microservices Fault Tolerance Study", "Distributed systems thesis", ResearchMode.Hybrid));

        // Configure DeepSeek ONLY (zero OpenAI key configured!)
        var deepseek = await h.RoutingAndProfiles.SaveProfileAsync(new SaveAiProviderProfileRequest(
            null, "Personal DeepSeek", "deepseek", AiAdapterKind.OpenAiCompatible, AiAuthMethod.BearerApiKey,
            "https://api.deepseek.com/v1", false, "sk-deepseek-test-key"));
        await h.RoutingAndProfiles.SetDefaultAsync(deepseek.Id, forGeneration: true, forEmbeddings: false);

        // 1. Test connection uses OpenAiCompatibleAdapter
        var testRes = await h.RoutingAndProfiles.TestConnectionAsync(deepseek.Id);
        Assert.True(testRes.Succeeded);
        Assert.Equal(1, h.OpenAiCompatibleAdapter.DiscoveryCalls);

        // 2. ResearchContextEngine must report HasApiKeyConfigured == true with DeepSeek (not legacy OpenAI!)
        var ctx = await h.ContextEngine.BuildContextAsync(new BuildResearchContextRequest(ws.Id, "Explain fault tolerance patterns"));
        Assert.True(ctx.HasApiKeyConfigured);
        Assert.Equal("Personal DeepSeek", ctx.ActiveProviderDisplayName);
        Assert.Equal("Personal API", ctx.ActiveProviderModeLabel);
        Assert.Equal("deepseek-chat", ctx.ConfiguredModelId);

        // 3. AiExecutionService dispatches through the exact same OpenAiCompatibleAdapter with DeepSeek's key
        var genRes = await h.Execution.GenerateTextAsync("System", "Draft problem statement", ws.Id);
        Assert.True(genRes.Succeeded);
        Assert.Single(h.OpenAiCompatibleAdapter.GenerationCalls);
        Assert.Empty(h.OpenAiNativeAdapter.GenerationCalls);
        Assert.Equal("sk-deepseek-test-key", h.OpenAiCompatibleAdapter.GenerationCalls[0].Credential);
        Assert.Equal("https://api.deepseek.com/v1", h.OpenAiCompatibleAdapter.GenerationCalls[0].BaseUrl);
    }

    [Fact]
    public async Task InvalidExplicitProviderOverride_ReturnsExplicitError_NeverSilentlySwitches()
    {
        using var h = new TestHarness();
        await h.RegisterAndSignInAsync("0201234568");
        var ws = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Workspace A", null, ResearchMode.Hybrid));

        var deepseek = await h.RoutingAndProfiles.SaveProfileAsync(new SaveAiProviderProfileRequest(
            null, "DeepSeek", "deepseek", AiAdapterKind.OpenAiCompatible, AiAuthMethod.BearerApiKey,
            "https://api.deepseek.com/v1", false, "sk-ds-1"));
        await h.RoutingAndProfiles.SetDefaultAsync(deepseek.Id, true, false);

        // Pass a non-existent profile ID explicitly
        var badRes = await h.Execution.GenerateTextAsync(
            new AiExecutionRouteOverride(Guid.NewGuid(), "deepseek-chat", AiTaskRole.ResearchAssistant),
            "Sys", "Prompt", ws.Id);

        Assert.False(badRes.Succeeded);
        Assert.Equal(AiErrorCategory.InvalidParameters, badRes.ErrorCategory);
        Assert.Empty(h.OpenAiCompatibleAdapter.GenerationCalls);
    }

    [Fact]
    public async Task WorkspaceSpecificTaskAgents_And_SeparateGenerationAndEmbeddingProviders_WithKeywordFallback()
    {
        using var h = new TestHarness();
        await h.RegisterAndSignInAsync("0201234569");
        var ws1 = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Workspace One", null, ResearchMode.Hybrid));
        var ws2 = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Workspace Two", null, ResearchMode.Hybrid));

        // Add a local academic text source to ws1 so keyword fallback can retrieve it
        var txtPath = Path.Combine(h.Scope.RootDirectory, "paper1.txt");
        await File.WriteAllTextAsync(txtPath, "Microservices resilience patterns use circuit breakers and bulkheads to isolate cascading failures in cloud software engineering.");
        await h.Sources.ImportFilesAsync(ws1.Id, [txtPath]);

        var deepseek = await h.RoutingAndProfiles.SaveProfileAsync(new SaveAiProviderProfileRequest(
            null, "Personal DeepSeek", "deepseek", AiAdapterKind.OpenAiCompatible, AiAuthMethod.BearerApiKey,
            "https://api.deepseek.com/v1", false, "sk-ds-key"));
        await h.RoutingAndProfiles.SetDefaultAsync(deepseek.Id, forGeneration: true, forEmbeddings: false);

        // With NO embedding provider configured, Hybrid retrieval falls back transparently to LocalKeyword!
        var fallbackRet = await h.Retrieval.RetrieveAsync(new RetrievalRequest(ws1.Id, "circuit breakers resilience", RetrievalMode.Hybrid, 5));
        Assert.True(fallbackRet.UsedKeywordFallback);
        Assert.Equal(RetrievalMode.LocalKeyword, fallbackRet.ExecutedMode);
        Assert.NotEmpty(fallbackRet.Results);

        // Now add Ollama separately for embeddings & workspace-specific LiteratureReview agent
        var ollama = await h.RoutingAndProfiles.SaveProfileAsync(new SaveAiProviderProfileRequest(
            null, "Local Ollama", "ollama", AiAdapterKind.OllamaLocal, AiAuthMethod.NoneLocal,
            "http://localhost:11434", true, null));
        await h.RoutingAndProfiles.SetDefaultAsync(ollama.Id, forGeneration: false, forEmbeddings: true);

        // Assign Ollama specifically to LiteratureReview in ws1, while ws2 keeps default DeepSeek
        await h.RoutingAndProfiles.SetAssignmentAsync(new SetAiModelAssignmentRequest(
            AiTaskRole.LiteratureReview, ollama.Id, "llama3.1", ws1.Id));

        var ws1Lit = await h.Execution.GenerateTextAsync(new AiExecutionRouteOverride(null, null, AiTaskRole.LiteratureReview), "Sys", "Synthesize", ws1.Id);
        var ws2Lit = await h.Execution.GenerateTextAsync(new AiExecutionRouteOverride(null, null, AiTaskRole.LiteratureReview), "Sys", "Synthesize", ws2.Id);
        var embRes = await h.Execution.GenerateEmbeddingsAsync(["circuit breaker"], ws1.Id);

        Assert.True(ws1Lit.Succeeded);
        Assert.True(ws2Lit.Succeeded);
        Assert.True(embRes.Succeeded);
        Assert.Single(h.OllamaAdapter.GenerationCalls); // ws1 LiteratureReview -> Ollama
        Assert.Single(h.OpenAiCompatibleAdapter.GenerationCalls); // ws2 LiteratureReview -> DeepSeek
        Assert.Single(h.OllamaAdapter.EmbeddingCalls); // Embeddings -> Ollama
    }

    [Fact]
    public async Task GuestAndLockedSessions_And_CrossResearcherIsolation_AreStrictlyEnforced()
    {
        using var h = new TestHarness();
        await h.RegisterAndSignInAsync("0201111111");
        var ds1 = await h.RoutingAndProfiles.SaveProfileAsync(new SaveAiProviderProfileRequest(
            null, "R1 DeepSeek", "deepseek", AiAdapterKind.OpenAiCompatible, AiAuthMethod.BearerApiKey,
            "https://api.deepseek.com/v1", false, "sk-r1-secret"));
        await h.RoutingAndProfiles.SetDefaultAsync(ds1.Id, true, false);

        // Lock session -> blocked
        h.CurrentUser.SetLocked(true);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.Execution.GenerateTextAsync("Sys", "Hello"));

        // Guest session -> blocked with friendly Starter message
        h.CurrentUser.EnterGuestMode();
        var guestRes = await h.Execution.GenerateTextAsync("Sys", "Hello");
        Assert.False(guestRes.Succeeded);
        Assert.Equal(AiErrorCategory.UnauthorizedSession, guestRes.ErrorCategory);
        Assert.Contains("Starter", guestRes.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // Researcher 2 cannot read or use Researcher 1's DeepSeek profile
        await h.RegisterAndSignInAsync("0202222222");
        var r2Attempt = await h.Execution.GenerateTextAsync(new AiExecutionRouteOverride(ds1.Id, "deepseek-chat", AiTaskRole.ResearchAssistant), "Sys", "Steal");
        Assert.False(r2Attempt.Succeeded);
        Assert.Empty(h.OpenAiCompatibleAdapter.GenerationCalls);
    }

    [Fact]
    public async Task ProviderSwitching_KeyReplacement_And_PersistenceAfterRestart()
    {
        using var h = new TestHarness();
        var r1 = await h.RegisterAndSignInAsync("0203333333");

        var ds = await h.RoutingAndProfiles.SaveProfileAsync(new SaveAiProviderProfileRequest(
            null, "DeepSeek", "deepseek", AiAdapterKind.OpenAiCompatible, AiAuthMethod.BearerApiKey,
            "https://api.deepseek.com/v1", false, "sk-old-key"));
        await h.RoutingAndProfiles.SetDefaultAsync(ds.Id, true, false);

        // Replace key
        await h.RoutingAndProfiles.SaveProfileAsync(new SaveAiProviderProfileRequest(
            ds.Id, "DeepSeek", "deepseek", AiAdapterKind.OpenAiCompatible, AiAuthMethod.BearerApiKey,
            "https://api.deepseek.com/v1", false, "sk-new-key"));

        // Simulate restart with fresh service instance over same SQLite DB & credential store
        var factory = new AiProviderFactory([h.OpenAiCompatibleAdapter, h.OllamaAdapter, h.OpenAiNativeAdapter, h.ManagedCloudAdapter]);
        var legacyCreds = new AiCredentialService(h.CurrentUser, h.CredStore);
        var restarted = new AiProviderProfileAndRoutingService(
            h.Scope.ContextFactory, h.CurrentUser, h.CredStore, legacyCreds, h.CloudConn,
            new AiProviderRegistry(), factory, new AiCapabilityValidator(), TimeProvider.System,
            NullLogger<AiProviderProfileAndRoutingService>.Instance);

        var route = await restarted.ResolveRouteAsync(AiTaskRole.ResearchAssistant);
        Assert.NotNull(route);
        Assert.Equal(ds.Id, route.Value.Profile.Id);
        var persistedKey = await restarted.TryReadProfileCredentialAsync(r1, ds.Id, AiAdapterKind.OpenAiCompatible);
        Assert.Equal("sk-new-key", persistedKey);
    }

    [Fact]
    public void RedesignedAiAssistantView_HasDedicatedGridComposer_ProviderSelector_And_ThemeSafeConverters()
    {
        var xamlPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "SkiliteScholar.Desktop", "Views", "Pages", "AiAssistantView.xaml"));
        var xaml = File.ReadAllText(xamlPath);

        Assert.Contains("AvailableProviderProfiles", xaml);
        Assert.Contains("AvailableModelsForSelectedProvider", xaml);
        Assert.Contains("IsLeftSidebarExpanded", xaml);
        Assert.Contains("GridSplitter", xaml);
        Assert.Contains("ContextModeOptions", xaml);
        Assert.Contains("KeyBinding Key=\"Return\" Modifiers=\"Control\"", xaml);
        Assert.DoesNotContain("BooleanToVisibilityConverter", xaml);
        Assert.Matches(new Regex(@"<RowDefinition\s+Height=""\*""\s*/>"), xaml);
    }
}
