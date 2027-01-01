using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Infrastructure;
using SkiliteScholar.Infrastructure.AI;
using SkiliteScholar.Infrastructure.AI.Adapters;
using SkiliteScholar.Tests.Helpers;
using Xunit;

namespace SkiliteScholar.Tests.AI;

public sealed class Batch6A2AuthoritativeRoutingAndPlatformTests
{
    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<(string Uri, string? Body)> Captured { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Captured.Add((request.RequestUri?.ToString() ?? string.Empty, body));
            return responder(request);
        }
    }

    private static async Task<(ServiceProvider Host, Guid ResearcherId)> CreateRealDiHarnessAsync(IsolatedStorageScope scope)
    {
        Directory.CreateDirectory(scope.RootDirectory);
        Directory.CreateDirectory(scope.Paths.DatabaseDirectory);
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            await db.Database.MigrateAsync();
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructure(scope.Paths);
        var host = services.BuildServiceProvider();

        var user = (CurrentUserContext)host.GetRequiredService<ICurrentUserContext>();
        var researcherId = Guid.NewGuid();
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            db.ResearcherAccounts.Add(new Domain.Auth.ResearcherAccount
            {
                Id = researcherId,
                NormalizedPhoneNumber = $"+23320{Random.Shared.Next(1000000, 9999999)}",
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }
        user.SetAuthenticated(researcherId, "Batch6A2 Researcher", "B2", "+233200000062", null, Guid.NewGuid());
        return (host, researcherId);
    }

    private static AiModelDefinitionDto MakeModel(string id, bool gen = true, bool emb = false, bool vision = false) =>
        new(Guid.NewGuid(), Guid.NewGuid(), id, id, false, true, gen, emb, gen, vision, gen, gen, 1_000_000, 8192, emb ? 768 : null);

    [Fact]
    public void Batch6A2_CompatibilityPolicy_SeparatesConfirmed_UnverifiedExperimental_AndUnsupported()
    {
        var models = new[]
        {
            MakeModel("antigravity-preview-05-2026"),
            MakeModel("gemma-3-4b-it"),
            MakeModel("gemini-4-hydrogen"),
            MakeModel("gemini-helium"),
            MakeModel("gemini-omni-preview"),
            MakeModel("imagen-3.0-generate-002"),
            MakeModel("gemini-2.5-flash"),
            MakeModel("gemini-2.5-pro"),
            MakeModel("text-embedding-004", gen: false, emb: true)
        };

        var confirmed = AiModelRecommendationPolicy.FilterConfirmedGenerationModels(AiAdapterKind.GeminiNative, "gemini", models);
        var unverified = AiModelRecommendationPolicy.FilterUnverifiedGenerationModels(AiAdapterKind.GeminiNative, "gemini", models);
        var imageGen = AiModelRecommendationPolicy.FilterNativeImageGenerationModels(AiAdapterKind.GeminiNative, models);

        Assert.Equal(["gemini-2.5-flash", "gemini-2.5-pro"], confirmed.Select(m => m.ModelId).ToArray());
        Assert.Contains(unverified, m => m.ModelId == "antigravity-preview-05-2026");
        Assert.Contains(unverified, m => m.ModelId == "gemma-3-4b-it");
        Assert.Contains(unverified, m => m.ModelId == "gemini-4-hydrogen");
        Assert.DoesNotContain(confirmed, m => m.ModelId == "antigravity-preview-05-2026");
        Assert.DoesNotContain(confirmed, m => m.ModelId == "imagen-3.0-generate-002");
        Assert.Single(imageGen, m => m.ModelId == "imagen-3.0-generate-002");

        Assert.False(AiModelRecommendationPolicy.SupportsSystemInstructions(AiAdapterKind.GeminiNative, "antigravity-preview-05-2026"));
        Assert.True(AiModelRecommendationPolicy.SupportsSystemInstructions(AiAdapterKind.GeminiNative, "gemini-2.5-pro"));
    }

    [Fact]
    public void Batch6A2_TaskRoleCatalog_ProvidesHumanReadableNamesWithoutRawEnums()
    {
        var tasks = AiTaskRoleCatalog.GetConfigurableTasks();
        Assert.NotEmpty(tasks);
        Assert.Equal("Academic Writing", AiTaskRoleCatalog.GetDisplayName(AiTaskRole.AiDraftGeneration));
        Assert.Equal("Source Indexing and Embeddings", AiTaskRoleCatalog.GetDisplayName(AiTaskRole.RagEmbeddings));
        Assert.Equal("Image and Document Interpretation", AiTaskRoleCatalog.GetDisplayName(AiTaskRole.MultimodalAnalysis));
        Assert.Equal("Image Generation", AiTaskRoleCatalog.GetDisplayName(AiTaskRole.ImageGeneration));
        Assert.DoesNotContain(tasks, t => t.Role is AiTaskRole.GeneralGenerationDefault or AiTaskRole.GeneralEmbeddingDefault);
        Assert.All(tasks, t => Assert.False(string.IsNullOrWhiteSpace(t.Category)));
    }

    [Fact]
    public async Task Batch6A2_GeneralDefaultPropagates_PreservesIndependentAssignments_AndResetsCleanly()
    {
        using var scope = new IsolatedStorageScope();
        var (host, _) = await CreateRealDiHarnessAsync(scope);
        using var _ = host;

        var profiles = host.GetRequiredService<IAiProviderProfileService>();
        var routing = host.GetRequiredService<IAiModelRoutingService>();
        var notifier = host.GetRequiredService<IAiConfigurationChangeNotifier>();
        var notifications = new List<string>();
        notifier.Changed += (_, e) => notifications.Add(e.Reason);

        var gemini = await profiles.SaveProfileAsync(new SaveAiProviderProfileRequest(
            null, "My Gemini", "gemini", AiAdapterKind.GeminiNative, AiAuthMethod.GoogleApiKeyHeader,
            "https://generativelanguage.googleapis.com/v1beta", false, "AIzaFakeKey1234567890",
            90, 8192, 2, 200, 25m, true, true));
        await profiles.SetDefaultAsync(gemini.Id, forGeneration: true, forEmbeddings: true);

        var deepseek = await profiles.SaveProfileAsync(new SaveAiProviderProfileRequest(
            null, "My DeepSeek", "deepseek", AiAdapterKind.OpenAiCompatible, AiAuthMethod.BearerApiKey,
            "https://api.deepseek.com/v1", false, "sk-fake-deepseek-1234567890",
            60, 8192, 2, 200, 25m, true, true));

        // 1. Save GeneralGenerationDefault = gemini-2.5-pro
        await routing.SetAssignmentAsync(new SetAiModelAssignmentRequest(AiTaskRole.GeneralGenerationDefault, gemini.Id, "gemini-2.5-pro"));
        // 2. Save independent assignment: LiteratureReview = deepseek-chat
        await routing.SetAssignmentAsync(new SetAiModelAssignmentRequest(AiTaskRole.LiteratureReview, deepseek.Id, "deepseek-chat"));

        var writerRoute = await routing.ResolveEffectiveRouteAsync(AiTaskRole.AiDraftGeneration);
        var assistantRoute = await routing.ResolveEffectiveRouteAsync(AiTaskRole.ResearchAssistant);
        var litRoute = await routing.ResolveEffectiveRouteAsync(AiTaskRole.LiteratureReview);

        Assert.Equal("gemini-2.5-pro", writerRoute?.ModelId);
        Assert.False(writerRoute?.IsIndependentAssignment);
        Assert.Equal("gemini-2.5-pro", assistantRoute?.ModelId);
        Assert.Equal("deepseek-chat", litRoute?.ModelId);
        Assert.True(litRoute?.IsIndependentAssignment);

        // 3. Switch GeneralGenerationDefault to gemini-2.5-flash -> inheriting tasks update, LiteratureReview preserved!
        await routing.SetAssignmentAsync(new SetAiModelAssignmentRequest(AiTaskRole.GeneralGenerationDefault, gemini.Id, "gemini-2.5-flash"));
        Assert.Equal("gemini-2.5-flash", (await routing.ResolveEffectiveRouteAsync(AiTaskRole.AiDraftGeneration))?.ModelId);
        Assert.Equal("deepseek-chat", (await routing.ResolveEffectiveRouteAsync(AiTaskRole.LiteratureReview))?.ModelId);

        // 4. ResetAllIndependentAssignments clears LiteratureReview while keeping GeneralGenerationDefault!
        var resetCount = await routing.ResetAllIndependentAssignmentsAsync();
        Assert.Equal(1, resetCount);
        var litAfterReset = await routing.ResolveEffectiveRouteAsync(AiTaskRole.LiteratureReview);
        Assert.Equal("gemini-2.5-flash", litAfterReset?.ModelId);
        Assert.False(litAfterReset?.IsIndependentAssignment);
        Assert.NotEmpty(notifications);
    }

    [Fact]
    public async Task Batch6A2_GeminiPaginatedDiscovery_AndNativeImageAdapters_WorkPerContract()
    {
        var handler = new StubHttpHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("/models?"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"models":[{"name":"models/gemini-2.5-pro","displayName":"Gemini 2.5 Pro","supportedGenerationMethods":["generateContent"]}]}""", Encoding.UTF8, "application/json")
                };
            }
            if (url.EndsWith("/models"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"models":[{"name":"models/gemini-2.5-flash","displayName":"Gemini 2.5 Flash","supportedGenerationMethods":["generateContent"]}],"nextPageToken":"page2"}""", Encoding.UTF8, "application/json")
                };
            }
            if (url.Contains(":predict"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"predictions":[{"bytesBase64Encoded":"iVBORw0KGgo=","mimeType":"image/png"}]}""", Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"data":[{"b64_json":"iVBORw0KGgo="}]}""", Encoding.UTF8, "application/json")
            };
        });

        var gemProfile = new AiProviderProfileDto(
            Guid.NewGuid(), Guid.NewGuid(), "Gemini", "gemini", "Google Gemini",
            AiAdapterKind.GeminiNative, AiAuthMethod.GoogleApiKeyHeader,
            "https://generativelanguage.googleapis.com/v1beta", false, true, "AIz***",
            90, 8192, 2, 200, 25m, true, true, true, false,
            AiConnectionStatus.ConnectionSuccessful, null, DateTime.UtcNow, 1, []);

        var gemAdapter = new GeminiNativeAdapter(TimeProvider.System, _ => new HttpClient(handler));
        var discovered = await gemAdapter.DiscoverModelsAsync(gemProfile, "AIzaFakeKey", TimeSpan.FromSeconds(10));
        Assert.Equal(2, discovered.Count);
        Assert.Contains(discovered, m => m.ModelId == "gemini-2.5-flash");
        Assert.Contains(discovered, m => m.ModelId == "gemini-2.5-pro");

        var gemImgAdapter = new GeminiImageGenerationAdapter(TimeProvider.System, _ => new HttpClient(handler));
        var imgRes = await gemImgAdapter.GenerateImageAsync(gemProfile, "AIzaFakeKey", "imagen-3.0-generate-002",
            new AiImageGenerationRequest(Guid.NewGuid(), Guid.NewGuid(), "Conceptual flowchart illustration", ResearcherAuthorizedExternalTransmission: true),
            TimeSpan.FromSeconds(10));
        Assert.True(imgRes.Succeeded);
        Assert.True(imgRes.IsAiGeneratedIllustration);
        Assert.Contains("empirical evidence", imgRes.AcademicIntegrityNotice, StringComparison.OrdinalIgnoreCase);

        var oaProfile = gemProfile with { AdapterKind = AiAdapterKind.OpenAiNative, BaseUrl = "https://api.openai.com/v1", ProviderDisplayName = "OpenAI" };
        var oaImgAdapter = new OpenAiImageGenerationAdapter(TimeProvider.System, _ => new HttpClient(handler));
        var oaImgRes = await oaImgAdapter.GenerateImageAsync(oaProfile, "sk-fake", "gpt-image-1",
            new AiImageGenerationRequest(Guid.NewGuid(), Guid.NewGuid(), "Conceptual diagram", ResearcherAuthorizedExternalTransmission: true),
            TimeSpan.FromSeconds(10));
        Assert.True(oaImgRes.Succeeded);
        Assert.True(oaImgRes.IsAiGeneratedIllustration);
    }

    [Fact]
    public async Task Batch6A2_HealthSummary_IsCapabilityAndModelScoped_NeverShowsHealthyOnFailedGenOrUntestedEmbeddings()
    {
        using var scope = new IsolatedStorageScope();
        var (host, researcherId) = await CreateRealDiHarnessAsync(scope);
        using var _ = host;

        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            db.AiUsageRecords.Add(new AiUsageRecord
            {
                Id = Guid.NewGuid(),
                ResearcherId = researcherId,
                RequestId = Guid.NewGuid(),
                ProviderKind = AiProviderKind.GoogleGemini,
                OperationType = AiOperationType.TextGeneration,
                RequestedModelId = "gemini-2.5-flash",
                Succeeded = false,
                ErrorCategory = AiErrorCategory.InvalidParameters,
                ErrorSummary = "HTTP 400",
                CreatedUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var profiles = host.GetRequiredService<IAiProviderProfileService>();
        var routing = host.GetRequiredService<IAiModelRoutingService>();
        var health = host.GetRequiredService<IAiProviderHealthService>();

        var gemini = await profiles.SaveProfileAsync(new SaveAiProviderProfileRequest(
            null, "Gemini", "gemini", AiAdapterKind.GeminiNative, AiAuthMethod.GoogleApiKeyHeader,
            "https://generativelanguage.googleapis.com/v1beta", false, "AIzaFakeKey1234567890",
            90, 8192, 2, 200, 25m, true, true));
        await profiles.SetDefaultAsync(gemini.Id, forGeneration: true, forEmbeddings: true);
        await routing.SetAssignmentAsync(new SetAiModelAssignmentRequest(AiTaskRole.GeneralGenerationDefault, gemini.Id, "gemini-2.5-flash"));

        var dash = await health.GetDashboardAsync(refreshProviderBalances: false);
        Assert.Contains("Action Required", dash.ActiveGenerationSummary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("(Healthy)", dash.ActiveGenerationSummary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Not Tested", dash.ActiveEmbeddingSummary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("(Healthy)", dash.ActiveEmbeddingSummary, StringComparison.OrdinalIgnoreCase);

        // Switch GeneralGenerationDefault to gemini-2.5-pro -> must NOT inherit gemini-2.5-flash's failure!
        await routing.SetAssignmentAsync(new SetAiModelAssignmentRequest(AiTaskRole.GeneralGenerationDefault, gemini.Id, "gemini-2.5-pro"));
        var dashAfterSwitch = await health.GetDashboardAsync(refreshProviderBalances: false);
        Assert.Contains("gemini-2.5-pro", dashAfterSwitch.ActiveGenerationSummary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Not Tested", dashAfterSwitch.ActiveGenerationSummary, StringComparison.OrdinalIgnoreCase);
    }
}
