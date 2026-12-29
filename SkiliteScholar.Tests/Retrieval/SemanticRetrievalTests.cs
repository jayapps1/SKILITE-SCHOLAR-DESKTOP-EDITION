using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Retrieval;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Retrieval;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.AI;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Retrieval;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Sources;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Retrieval;

public sealed class SemanticRetrievalTests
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
    /// Deterministic topic-hashed fake embedding provider (8-dim vectors) for unit tests and
    /// reproducible synthetic retrieval evaluation without making live paid OpenAI calls.
    /// </summary>
    private sealed class DeterministicEmbeddingProvider(TimeProvider clock) : IAiProvider
    {
        private static readonly string[] TopicAnchors =
            ["sqlite", "architecture", "security", "testing", "caching", "retrieval", "template", "authentication"];

        public AiProviderKind ProviderKind => AiProviderKind.OpenAi;
        public string ProviderKey => "openai";
        public int EmbeddingBatchCalls { get; private set; }

        public Task<IReadOnlyList<AiModelDescriptor>> ListModelsAsync(string apiKey, TimeSpan timeout, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AiModelDescriptor>>([new("text-embedding-3-small", AiModelCapability.Embedding, "openai", 8)]);

        public Task<AiGenerationResponse> GenerateTextAsync(string apiKey, AiGenerationRequest request, TimeSpan timeout, CancellationToken ct = default) =>
            Task.FromResult(new AiGenerationResponse(true, request.RequestId, "OK", "fake", request.ModelId, 10, 2,
                AiUsageMeasurementKind.Measured, 0m, "fake", 1, AiErrorCategory.None, null, clock.GetUtcNow().UtcDateTime));

        public Task<AiEmbeddingResponse> GenerateEmbeddingsAsync(string apiKey, AiEmbeddingRequest request, TimeSpan timeout, CancellationToken ct = default)
        {
            EmbeddingBatchCalls++;
            var dims = TopicAnchors.Length;
            var vectors = new List<ReadOnlyMemory<float>>(request.Inputs.Count);

            foreach (var input in request.Inputs)
            {
                var vec = new float[dims];
                var lower = (input ?? string.Empty).ToLowerInvariant();
                for (var i = 0; i < dims; i++)
                {
                    if (lower.Contains(TopicAnchors[i], StringComparison.Ordinal))
                    {
                        vec[i] += 1.0f;
                    }
                }
                // Small baseline component so every non-empty text has a non-zero finite norm.
                vec[0] += 0.05f;
                vectors.Add(vec);
            }

            return Task.FromResult(new AiEmbeddingResponse(
                Succeeded: true,
                RequestId: request.RequestId,
                Embeddings: vectors,
                Dimensions: dims,
                ProviderRequestId: null,
                ReturnedModelId: request.ModelId ?? AiProviderConfiguration.DefaultEmbeddingModel,
                EmbeddingTokens: request.Inputs.Count * 20,
                MeasurementKind: AiUsageMeasurementKind.Measured,
                EstimatedCostUsd: 0.00001m,
                PricingNote: "Deterministic test estimate",
                DurationMs: 5,
                ErrorCategory: AiErrorCategory.None,
                ErrorMessage: null,
                CompletedUtc: clock.GetUtcNow().UtcDateTime));
        }
    }

    private sealed class RetrievalHarness : IDisposable
    {
        public IsolatedStorageScope Scope { get; } = new();
        public ControllableClock Clock { get; } = new(new DateTimeOffset(2026, 12, 18, 16, 0, 0, TimeSpan.Zero));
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
        public AcademicSourceService Sources { get; }
        public DeterministicEmbeddingProvider FakeProvider { get; }
        public AiProviderConfigurationService AiConfig { get; }
        public AiUsageAndPolicyService UsageAndPolicy { get; }
        public AiExecutionService AiExec { get; }
        public EmbeddingIndexService Indexer { get; }
        public SemanticRetrievalService Retrieval { get; }
        public string FixturesDir { get; }

        public RetrievalHarness()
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

            var extractor = new DocumentTextExtractor(NullLogger<DocumentTextExtractor>.Instance);
            Sources = new AcademicSourceService(
                Scope.ContextFactory, CurrentUser, Workspaces, wsStorage, extractor, new ReferenceMetadataParser(),
                MemoryCache, Clock, NullLogger<AcademicSourceService>.Instance);

            var aiCreds = new AiCredentialService(CurrentUser, CredStore);
            FakeProvider = new DeterministicEmbeddingProvider(Clock);
            AiConfig = new AiProviderConfigurationService(
                Scope.ContextFactory, CurrentUser, aiCreds, MemoryCache, Clock, NullLogger<AiProviderConfigurationService>.Instance);
            var modelCatalog = new AiModelCatalogService(
                [FakeProvider], AiConfig, aiCreds, CurrentUser, MemoryCache, NullLogger<AiModelCatalogService>.Instance);
            UsageAndPolicy = new AiUsageAndPolicyService(Scope.ContextFactory, CurrentUser, Workspaces, Clock);
            AiExec = new AiExecutionService(
                [FakeProvider], AiConfig, modelCatalog, aiCreds, UsageAndPolicy, UsageAndPolicy, CurrentUser, Clock,
                NullLogger<AiExecutionService>.Instance);

            Indexer = new EmbeddingIndexService(
                Scope.ContextFactory, CurrentUser, Workspaces, Sources, AiConfig, AiExec, MemoryCache, Clock,
                NullLogger<EmbeddingIndexService>.Instance);
            Retrieval = new SemanticRetrievalService(
                Scope.ContextFactory, CurrentUser, Workspaces, wsStorage, AiConfig, AiExec, MemoryCache);

            FixturesDir = Path.Combine(Scope.RootDirectory, "RagFixtures");
            Directory.CreateDirectory(FixturesDir);
        }

        public async Task RegisterSignInAndConfigureAiAsync(string phone)
        {
            var check = await Auth.CheckPhoneForRegistrationAsync("GH", phone);
            var pending = Enrollment.StartRegistrationEnrollment(check.NormalizedPhoneNumber!, check.CountryIsoCode, check.CountryDialCode);
            var secret = Totp.FromBase32(pending.ManualSetupKey);
            Enrollment.VerifyEnrollmentCode(pending.EnrollmentId, Totp.ComputeCode(secret, Clock.GetUtcNow().UtcDateTime));
            Assert.True((await Auth.CompleteRegistrationAsync(pending.EnrollmentId, false)).Succeeded);

            await AiConfig.SaveForCurrentResearcherAsync(new SaveAiConfigurationRequest(
                AiProviderKind.OpenAi, "gpt-4o-mini", "text-embedding-3-small", 8, 60, 4096, 2, 500, 50m, true,
                NewApiKey: "sk-test-rag-key-0001"));
        }

        public async Task<Guid> ImportTextSourceAsync(Guid workspaceId, string fileName, string content)
        {
            var path = Path.Combine(FixturesDir, fileName);
            await File.WriteAllTextAsync(path, content);
            var res = await Sources.ImportFilesAsync(workspaceId, [path]);
            Assert.True(res[0].Succeeded);
            return res[0].AcademicSourceId!.Value;
        }

        public void Dispose()
        {
            MemoryCache.Dispose();
            Settings.Dispose();
            Scope.Dispose();
        }
    }

    [Fact]
    public void VectorMath_SerializesComputesExactCosineAndRejectsInvalidVectors()
    {
        float[] a = [1f, 0f, 0f, 0f];
        float[] b = [1f, 0f, 0f, 0f];
        float[] ortho = [0f, 1f, 0f, 0f];
        float[] opp = [-1f, 0f, 0f, 0f];

        var bytes = VectorMath.SerializeFloat32(a);
        Assert.Equal(16, bytes.Length);
        var roundTrip = VectorMath.DeserializeFloat32(bytes, 4);
        Assert.Equal(a, roundTrip);

        Assert.True(VectorMath.TryCosineSimilarity(a, b, out var simSame));
        Assert.Equal(1.0, simSame, precision: 6);

        Assert.True(VectorMath.TryCosineSimilarity(a, ortho, out var simOrtho));
        Assert.Equal(0.0, simOrtho, precision: 6);

        Assert.True(VectorMath.TryCosineSimilarity(a, opp, out var simOpp));
        Assert.Equal(-1.0, simOpp, precision: 6);

        // Invalid vectors rejected gracefully
        Assert.False(VectorMath.TryValidateVector([0f, 0f, 0f, 0f], 4, out _));
        Assert.False(VectorMath.TryValidateVector([float.NaN, 1f, 0f, 0f], 4, out _));
        Assert.False(VectorMath.TryValidateVector([1f, 2f], 4, out _));
        Assert.False(VectorMath.TryCosineSimilarity([1f, 2f], [1f, 2f, 3f], out _));

        // RRF combines ranks cleanly
        var topBoth = VectorMath.ReciprocalRankFusion(1, 1);
        var topOne = VectorMath.ReciprocalRankFusion(1, null);
        Assert.True(topBoth > topOne);
    }

    [Fact]
    public async Task Indexing_EnforcesConsentReusesEmbeddingsDetectsModelChangeAndRecoversCrashedJobs()
    {
        using var h = new RetrievalHarness();
        await h.RegisterSignInAndConfigureAiAsync("0549100001");
        var ws = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Indexing WS", null, ResearchMode.Hybrid));

        var srcId = await h.ImportTextSourceAsync(ws.Id, "sqlite-study.txt", "SQLite persistence enables reliable offline vector storage.");
        // Metadata-only reference must be excluded from indexing
        await h.Sources.CreateManualReferenceAsync(ws.Id, new SaveAcademicSourceMetadataRequest(
            "Metadata Only Book", 2025, null, AcademicSourceType.Book, null, null, null, null, null, null,
            null, null, null, null, null, null, null, null, null, null, MetadataProvenance.Manual, [], []));

        // 1. Missing explicit consent -> rejected with zero API calls!
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            h.Indexer.IndexSourcesAsync(new IndexSourcesRequest(ws.Id, UserAuthorizedExternalTransmission: false)));
        Assert.Equal(0, h.FakeProvider.EmbeddingBatchCalls);

        // 2. Authorized indexing embeds eligible chunks and persists vectors
        var job1 = await h.Indexer.IndexSourcesAsync(new IndexSourcesRequest(ws.Id, UserAuthorizedExternalTransmission: true));
        Assert.Equal(EmbeddingIndexJobStatus.Completed, job1.Status);
        Assert.Equal(1, job1.TotalDocuments); // Metadata-only excluded
        Assert.True(job1.ChunksEmbedded >= 1);
        Assert.Equal(0, job1.ChunksReused);
        var callsAfterFirst = h.FakeProvider.EmbeddingBatchCalls;

        // An explicitly saved bibliographic correction must survive reindexing without changing document vectors.
        var detail = (await h.Sources.GetByIdAsync(ws.Id, srcId))!;
        int usageBeforeCorrection;
        await using (var metadataDb = h.Scope.ContextFactory.CreateDbContext())
            usageBeforeCorrection = await metadataDb.AiUsageRecords.CountAsync();
        await h.Sources.UpdateMetadataAsync(ws.Id, srcId, new SaveAcademicSourceMetadataRequest(
            detail.Title, detail.PublicationYear, detail.PublicationDate, detail.SourceType, detail.JournalOrConference,
            detail.Publisher, detail.Edition, detail.Volume, detail.Issue, detail.PageRange, "10.1000/approved-indexing",
            detail.Isbn, detail.Issn, detail.Url, detail.Abstract, detail.Keywords, detail.Language, detail.Institution,
            detail.AccessDate, detail.UserNotes, MetadataProvenance.Manual, detail.Authors, detail.Tags, detail.ConcurrencyVersion));
        await using (var metadataDb = h.Scope.ContextFactory.CreateDbContext())
            Assert.Equal(usageBeforeCorrection, await metadataDb.AiUsageRecords.CountAsync());

        // 3. Re-indexing unchanged source reuses 100% of vectors with ZERO extra API calls!
        var job2 = await h.Indexer.IndexSourcesAsync(new IndexSourcesRequest(ws.Id, UserAuthorizedExternalTransmission: true));
        Assert.Equal(0, job2.ChunksEmbedded);
        Assert.Equal(job1.ChunksEmbedded, job2.ChunksReused);
        Assert.Equal(callsAfterFirst, h.FakeProvider.EmbeddingBatchCalls);
        var metadataAfterIndexing = (await h.Sources.GetByIdAsync(ws.Id, srcId))!;
        Assert.Equal("10.1000/approved-indexing", metadataAfterIndexing.Doi);
        Assert.Equal(detail.CurrentRevisionId, metadataAfterIndexing.CurrentRevisionId);

        // 4. Changing embedding model marks existing vectors incompatible (no mixing!)
        await h.AiConfig.SaveForCurrentResearcherAsync(new SaveAiConfigurationRequest(
            AiProviderKind.OpenAi, "gpt-4o-mini", "text-embedding-3-large", 8, 60, 4096, 2, 500, 50m, true));
        var compat = await h.Indexer.CheckWorkspaceCompatibilityAsync(ws.Id);
        Assert.False(compat.IsCompatible);
        Assert.True(compat.IncompatibleVectorCount > 0);

        // 5. Simulate an interrupted crash job and confirm recovery
        await using (var ctx = await h.Scope.ContextFactory.CreateDbContextAsync())
        {
            ctx.EmbeddingIndexJobs.Add(new EmbeddingIndexJob
            {
                Id = Guid.NewGuid(),
                WorkspaceId = ws.Id,
                ResearcherId = h.CurrentUser.ResearcherId!.Value,
                ProviderKind = AiProviderKind.OpenAi,
                EmbeddingModelId = "text-embedding-3-large",
                Status = EmbeddingIndexJobStatus.Running,
                ChunksEmbedded = 2,
                StartedUtc = h.Clock.GetUtcNow().UtcDateTime,
                UpdatedUtc = h.Clock.GetUtcNow().UtcDateTime
            });
            await ctx.SaveChangesAsync();
        }

        var recovered = await h.Indexer.RecoverInterruptedJobsAsync();
        Assert.Equal(1, recovered);
        var jobs = await h.Indexer.GetRecentJobsAsync(ws.Id);
        Assert.Equal(EmbeddingIndexJobStatus.PartiallyCompleted, jobs[0].Status);
        _ = srcId;
    }

    [Fact]
    public async Task Retrieval_RanksAccuratelySupportsFallbackAndEnforcesIsolationAndEvaluationMetrics()
    {
        using var h = new RetrievalHarness();
        await h.RegisterSignInAndConfigureAiAsync("0549100002");
        var ws1 = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Eval WS 1", null, ResearchMode.Hybrid));
        var ws2 = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Eval WS 2", null, ResearchMode.Manual));

        // Synthetic reproducible evaluation corpus (5 distinct software-engineering topics)
        var sSqlite = await h.ImportTextSourceAsync(ws1.Id, "p1-sqlite.txt", "SQLite embedded databases provide transactional durability for desktop software.");
        var sArch = await h.ImportTextSourceAsync(ws1.Id, "p2-arch.txt", "Clean architecture separates domain logic from infrastructure and user interfaces.");
        var sSec = await h.ImportTextSourceAsync(ws1.Id, "p3-security.txt", "Application security requires passwordless authentication and DPAPI credential protection.");
        var sTest = await h.ImportTextSourceAsync(ws1.Id, "p4-testing.txt", "Automated unit testing prevents regressions in software engineering workflows.");
        var sCache = await h.ImportTextSourceAsync(ws1.Id, "p5-caching.txt", "Bounded LRU caching improves desktop responsiveness while protecting storage.");

        await h.Indexer.IndexSourcesAsync(new IndexSourcesRequest(ws1.Id, UserAuthorizedExternalTransmission: true));

        // Reproducible synthetic retrieval evaluation (deterministic fake embeddings; NOT live OpenAI accuracy)
        var evalCases = new (string Query, Guid ExpectedSourceId)[]
        {
            ("How does SQLite provide durability?", sSqlite),
            ("Explain clean architecture separation", sArch),
            ("Why is automated testing important?", sTest)
        };

        var sw = Stopwatch.StartNew();
        var recallAt3Hits = 0;
        var precisionAt1Hits = 0;
        double mrrSum = 0;

        foreach (var (query, expectedId) in evalCases)
        {
            var resp = await h.Retrieval.RetrieveAsync(new RetrievalRequest(ws1.Id, query, RetrievalMode.Semantic, TopK: 3));
            Assert.Equal(RetrievalMode.Semantic, resp.ExecutedMode);
            Assert.NotEmpty(resp.Results);

            var rank = resp.Results.ToList().FindIndex(r => r.SourceId == expectedId) + 1;
            if (rank > 0 && rank <= 3) recallAt3Hits++;
            if (rank == 1) precisionAt1Hits++;
            if (rank > 0) mrrSum += 1.0 / rank;
        }
        sw.Stop();

        var recallAt3 = (double)recallAt3Hits / evalCases.Length;
        var precisionAt1 = (double)precisionAt1Hits / evalCases.Length;
        var mrr = mrrSum / evalCases.Length;
        Assert.Equal(1.0, recallAt3);
        Assert.Equal(1.0, precisionAt1);
        Assert.Equal(1.0, mrr);

        // Hybrid mode also returns provenance with stable EvidenceRefId
        var hybrid = await h.Retrieval.RetrieveAsync(new RetrievalRequest(ws1.Id, "DPAPI security authentication", RetrievalMode.Hybrid, TopK: 3));
        Assert.Equal(RetrievalMode.Hybrid, hybrid.ExecutedMode);
        Assert.Equal(sSec, hybrid.Results[0].SourceId);
        Assert.NotEqual(Guid.Empty, hybrid.Results[0].EvidenceRefId);

        // Workspace isolation: ws2 returns zero passages
        var ws2Resp = await h.Retrieval.RetrieveAsync(new RetrievalRequest(ws2.Id, "SQLite", RetrievalMode.Hybrid));
        Assert.Empty(ws2Resp.Results);

        // Removing API key: Semantic honestly reports unavailable; Hybrid falls back transparently to LocalKeyword!
        await h.AiConfig.RemoveCredentialsForCurrentResearcherAsync();
        var semNoKey = await h.Retrieval.RetrieveAsync(new RetrievalRequest(ws1.Id, "caching", RetrievalMode.Semantic));
        Assert.Empty(semNoKey.Results);
        Assert.Contains("unavailable", semNoKey.Notice!, StringComparison.OrdinalIgnoreCase);

        var hybFallback = await h.Retrieval.RetrieveAsync(new RetrievalRequest(ws1.Id, "caching", RetrievalMode.Hybrid));
        Assert.True(hybFallback.UsedKeywordFallback);
        Assert.Equal(RetrievalMode.LocalKeyword, hybFallback.ExecutedMode);
        Assert.Contains(hybFallback.Results, r => r.SourceId == sCache);

        // Cross-researcher isolation: Researcher B is denied access to ws1 retrieval
        await h.Auth.LogoutAsync();
        await h.RegisterSignInAndConfigureAiAsync("0549100003");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            h.Retrieval.RetrieveAsync(new RetrievalRequest(ws1.Id, "SQLite", RetrievalMode.LocalKeyword)));
    }
}
