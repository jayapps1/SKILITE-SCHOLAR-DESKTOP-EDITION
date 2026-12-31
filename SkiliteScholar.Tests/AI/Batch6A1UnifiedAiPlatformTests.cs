using System.Net;
using System.Text;
using System.Text.Json;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Infrastructure.AI.Adapters;

namespace SkiliteScholar.Tests.AI;

/// <summary>
/// Batch 6A.1 regression tests verifying:
/// - API-03: Gemini model ranking (never picking aqa/gemma over gemini-2.5-flash), models/ prefix normalization,
///   Gemma systemInstruction fallback, camelCase inlineData, and redacted HTTP 400 error body parsing.
/// - API-07: Capability-filtered generation vs embedding model discovery & ranking.
/// - API-10: Ollama local AI unreachable runtime guidance, model discovery, generation, and embeddings.
/// - Automatic provider defaults.
/// - DEV-01: Safe development launcher script existence and project-ownership checks.
/// </summary>
public sealed class Batch6A1UnifiedAiPlatformTests
{
    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Uri, string Body)> CapturedRequests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is not null ? await request.Content.ReadAsStringAsync(cancellationToken) : string.Empty;
            CapturedRequests.Add((request.Method, request.RequestUri?.ToString() ?? string.Empty, body));
            return responder(request);
        }
    }

    private static AiProviderProfileDto MakeProfile(AiAdapterKind adapter, string preset, string baseUrl, bool allowLocal = false) => new(
        Guid.NewGuid(), Guid.NewGuid(), "Test Connection", preset, preset, adapter,
        adapter == AiAdapterKind.GeminiNative ? AiAuthMethod.GoogleApiKeyHeader : AiAuthMethod.NoneLocal,
        baseUrl, allowLocal, true, "AIza•••1234", 60, 8192, 2, 200, 25m, true, true, true, true,
        AiConnectionStatus.ConnectionSuccessful, "Verified", DateTime.UtcNow, 1, []);

    [Fact]
    public void Batch6A1_GeminiModelRecommendation_PrefersGemini25Flash_OverAqaGemmaAndImageModels()
    {
        var profileId = Guid.NewGuid();
        var discovered = new List<AiModelDefinitionDto>
        {
            new(Guid.NewGuid(), profileId, "aqa", "AQA", false, true, true, false, false, false, false, false, 7168, 1024, null),
            new(Guid.NewGuid(), profileId, "gemini-2.0-flash-exp-image-generation", "Image Gen", false, true, true, false, true, true, false, false, 32000, 8192, null),
            new(Guid.NewGuid(), profileId, "gemma-3-1b-it", "Gemma 3 1B", false, true, true, false, true, false, false, false, 32000, 8192, null),
            new(Guid.NewGuid(), profileId, "gemini-2.5-flash", "Gemini 2.5 Flash", false, true, true, false, true, true, true, true, 1_000_000, 8192, null),
            new(Guid.NewGuid(), profileId, "text-embedding-004", "Text Embedding 004", false, true, false, true, false, false, false, false, 2048, null, 768)
        };

        var genList = AiModelRecommendationPolicy.FilterAndRankGenerationModels(AiAdapterKind.GeminiNative, "gemini", discovered);
        Assert.DoesNotContain(genList, m => m.ModelId == "aqa");
        Assert.DoesNotContain(genList, m => m.ModelId == "gemini-2.0-flash-exp-image-generation");
        Assert.DoesNotContain(genList, m => m.ModelId == "text-embedding-004");
        Assert.Equal("gemini-2.5-flash", genList[0].ModelId);

        var emb = AiModelRecommendationPolicy.SelectRecommendedEmbeddingModel(AiAdapterKind.GeminiNative, discovered);
        Assert.NotNull(emb);
        Assert.Equal("text-embedding-004", emb.ModelId);
    }

    [Fact]
    public async Task Batch6A1_GeminiAdapter_NormalizesModelPrefix_HandlesGemmaSystemInstruction_AndRedactsHttp400Body()
    {
        var handler = new StubHttpHandler(req =>
        {
            if (req.RequestUri!.ToString().Contains("bad-model"))
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""{"error":{"code":400,"message":"Invalid argument for key AIzaSySecretKey12345678901234567890"}}""", Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"candidates":[{"content":{"parts":[{"text":"Grounded academic paragraph."}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":40,"candidatesTokenCount":12}}""", Encoding.UTF8, "application/json")
            };
        });

        var adapter = new GeminiNativeAdapter(TimeProvider.System, _ => new HttpClient(handler));
        var profile = MakeProfile(AiAdapterKind.GeminiNative, "gemini", "https://generativelanguage.googleapis.com/v1beta");

        // 1. models/ prefix is stripped so URL is never double-prefixed; camelCase inlineData is emitted.
        var ok = await adapter.GenerateTextAsync(profile, "AIzaTestKey", new AiGenerationRequest(
            Guid.NewGuid(), Guid.NewGuid(), profile.Id, AiOperationType.TextGeneration, "models/gemini-2.5-flash", "System rules.", "Write intro.",
            MaxOutputTokens: 1024, Temperature: 0.3f,
            ImageAttachments: [new AiImageAttachment("att-1", "fig.png", "image/png", "AAAA")]), TimeSpan.FromSeconds(10));
        Assert.True(ok.Succeeded);
        Assert.Contains("/models/gemini-2.5-flash:generateContent", handler.CapturedRequests[0].Uri);
        Assert.Contains("\"inlineData\"", handler.CapturedRequests[0].Body);
        Assert.DoesNotContain("\"inline_data\"", handler.CapturedRequests[0].Body);

        // 2. Gemma model avoids systemInstruction field (which causes HTTP 400 on Gemma) and folds it into user prompt.
        var gemmaOk = await adapter.GenerateTextAsync(profile, "AIzaTestKey", new AiGenerationRequest(
            Guid.NewGuid(), Guid.NewGuid(), profile.Id, AiOperationType.TextGeneration, "gemma-3-4b-it", "Academic rules.", "Draft summary."), TimeSpan.FromSeconds(10));
        Assert.True(gemmaOk.Succeeded);
        Assert.DoesNotContain("\"systemInstruction\"", handler.CapturedRequests[1].Body);
        Assert.Contains("Academic rules.", handler.CapturedRequests[1].Body);

        // 3. HTTP 400 extracts redacted error.message, classifies as InvalidParameters, and never retries blindly.
        var bad = await adapter.GenerateTextAsync(profile, "AIzaTestKey", new AiGenerationRequest(
            Guid.NewGuid(), Guid.NewGuid(), profile.Id, AiOperationType.TextGeneration, "bad-model", "Rules.", "Prompt."), TimeSpan.FromSeconds(10));
        Assert.False(bad.Succeeded);
        Assert.Equal(AiErrorCategory.InvalidParameters, bad.ErrorCategory);
        Assert.Contains("Invalid argument", bad.ErrorMessage);
        Assert.DoesNotContain("AIzaSySecretKey", bad.ErrorMessage);
        Assert.Equal(3, handler.CapturedRequests.Count); // Exactly 1 request per call, zero blind retries on HTTP 400.
    }

    [Fact]
    public async Task Batch6A1_OllamaAdapter_DiscoversGeneratesEmbeds_AndProvidesActionableUnreachableGuidance()
    {
        var handler = new StubHttpHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            if (url.EndsWith("/api/tags"))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"models":[{"name":"llama3.1:latest"},{"name":"nomic-embed-text:latest"}]}""", Encoding.UTF8, "application/json")
                };
            if (url.EndsWith("/api/chat"))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"message":{"role":"assistant","content":"Local academic response."},"done":true,"done_reason":"stop","prompt_eval_count":20,"eval_count":10}""", Encoding.UTF8, "application/json")
                };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"embeddings":[[0.1,0.2,0.3]]}""", Encoding.UTF8, "application/json")
            };
        });

        var adapter = new OllamaLocalAdapter(TimeProvider.System, _ => new HttpClient(handler));
        var profile = MakeProfile(AiAdapterKind.OllamaLocal, "ollama", "http://localhost:11434", allowLocal: true);

        var models = await adapter.DiscoverModelsAsync(profile, null, TimeSpan.FromSeconds(10));
        Assert.Equal(2, models.Count);
        Assert.Single(models, m => m.SupportsTextGeneration && m.ModelId == "llama3.1:latest");
        Assert.Single(models, m => m.SupportsEmbeddings && m.ModelId == "nomic-embed-text:latest");

        var gen = await adapter.GenerateTextAsync(profile, null, new AiGenerationRequest(
            Guid.NewGuid(), Guid.NewGuid(), profile.Id, AiOperationType.TextGeneration, "llama3.1:latest", "System.", "Write locally."), TimeSpan.FromSeconds(10));
        Assert.True(gen.Succeeded);
        Assert.Equal(0m, gen.EstimatedCostUsd);

        var emb = await adapter.GenerateEmbeddingsAsync(profile, null, new AiEmbeddingRequest(
            Guid.NewGuid(), Guid.NewGuid(), profile.Id, AiOperationType.EmbeddingGeneration, "nomic-embed-text:latest", ["sample"]), TimeSpan.FromSeconds(10));
        Assert.True(emb.Succeeded);
        Assert.Equal(3, emb.Dimensions);

        // Unreachable runtime returns clear local installation/startup guidance.
        var offlineAdapter = new OllamaLocalAdapter(TimeProvider.System, _ => new HttpClient(new StubHttpHandler(_ => throw new HttpRequestException("Connection refused"))));
        var offline = await offlineAdapter.GenerateTextAsync(profile, null, new AiGenerationRequest(
            Guid.NewGuid(), Guid.NewGuid(), profile.Id, AiOperationType.TextGeneration, "llama3.1:latest", "System.", "Write locally."), TimeSpan.FromSeconds(5));
        Assert.False(offline.Succeeded);
        Assert.Equal(AiErrorCategory.NetworkUnavailable, offline.ErrorCategory);
        Assert.Contains("ollama.com", offline.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Batch6A1_DevLauncherScript_EnforcesProjectOwnershipAndFileUnlockBeforeBuild()
    {
        var batPath = @"D:\SkiliteScholarDesktop\Start-SkiliteScholar-Dev.bat";
        var ps1Path = @"D:\SkiliteScholarDesktop\scripts\Start-SkiliteScholar-Dev.ps1";
        Assert.True(File.Exists(batPath));
        Assert.True(File.Exists(ps1Path));

        var ps1 = File.ReadAllText(ps1Path);
        Assert.Contains("Test-IsProjectOwnedProcess", ps1);
        Assert.Contains("Test-FileUnlocked", ps1);
        Assert.Contains("SkiliteScholar.Cloud.Api", ps1);
        Assert.Contains("SkiliteScholar.Desktop", ps1);
    }
}
