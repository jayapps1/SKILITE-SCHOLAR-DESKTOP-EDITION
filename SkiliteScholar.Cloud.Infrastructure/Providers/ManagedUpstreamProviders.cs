using System.ClientModel;
using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using OpenAI;
using OpenAI.Chat;
using OpenAI.Embeddings;
using SkiliteScholar.Cloud.Application;

namespace SkiliteScholar.Cloud.Infrastructure.Providers;

/// <summary>
/// Deterministic fake upstream AI provider for isolated local development and automated tests.
/// Guarantees zero live paid API calls while exercising the full gateway authorization,
/// allowlist, idempotency, reservation, and usage ledger pipeline.
/// </summary>
public sealed class FakeManagedUpstreamAiProvider : IManagedUpstreamAiProvider
{
    public string ProviderName => "FakeManagedUpstream";
    public bool IsConfigured => true;

    public Task<ManagedGenerationResponse> GenerateTextAsync(
        ManagedGenerationRequest request,
        string correlationId,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var inputTokens = Math.Max(12, (request.SystemInstruction.Length + request.UserPrompt.Length) / 4);
        var content = request.ExpectJsonObject
            ? $"{{\"responseText\":\"[Skilite Cloud Dev/Test Managed Response for model {request.ModelId}] Grounded research assistance completed.\",\"referencedEvidenceIds\":[],\"missingInformationWarnings\":[],\"unsupportedClaims\":[],\"followUpSuggestions\":[]}}"
            : $"[Skilite Cloud Dev/Test Managed Response for model {request.ModelId}] Grounded academic response prepared.";
        var outputTokens = Math.Max(10, content.Length / 4);

        return Task.FromResult(new ManagedGenerationResponse(
            Succeeded: true,
            RequestId: correlationId,
            Content: content,
            ExecutedModelId: request.ModelId,
            InputTokens: inputTokens,
            OutputTokens: outputTokens,
            TotalTokens: inputTokens + outputTokens,
            EstimatedProviderCostUsd: 0m,
            DurationMs: 12,
            WasIdempotentReplay: false,
            ErrorCode: null,
            ErrorMessage: null));
    }

    public Task<ManagedEmbeddingResponse> GenerateEmbeddingsAsync(
        ManagedEmbeddingRequest request,
        string correlationId,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var dims = request.Dimensions is > 0 and <= 3072 ? request.Dimensions.Value : 8;
        var vectors = new List<float[]>(request.Inputs.Count);
        var totalTokens = 0;

        foreach (var text in request.Inputs)
        {
            totalTokens += Math.Max(4, text.Length / 4);
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
            var v = new float[dims];
            var norm = 0f;
            for (var i = 0; i < dims; i++)
            {
                v[i] = (hash[i % hash.Length] / 255f) * 2f - 1f;
                norm += v[i] * v[i];
            }
            norm = MathF.Sqrt(norm);
            if (norm > 0f)
            {
                for (var i = 0; i < dims; i++) v[i] /= norm;
            }
            vectors.Add(v);
        }

        return Task.FromResult(new ManagedEmbeddingResponse(
            Succeeded: true,
            RequestId: correlationId,
            Embeddings: vectors,
            Dimensions: dims,
            ExecutedModelId: request.ModelId,
            EmbeddingTokens: totalTokens,
            EstimatedProviderCostUsd: 0m,
            DurationMs: 8,
            WasIdempotentReplay: false,
            ErrorCode: null,
            ErrorMessage: null));
    }
}

/// <summary>
/// Server-side OpenAI upstream provider.
/// Loads credentials exclusively from protected server configuration (<see cref="CloudGatewayOptions.OpenAiApiKey"/>).
/// Never exposes credentials to desktop clients and never accepts client-supplied upstream URLs.
/// </summary>
public sealed class ManagedOpenAiUpstreamProvider(IOptions<CloudGatewayOptions> options) : IManagedUpstreamAiProvider
{
    public string ProviderName => "OpenAI";
    public bool IsConfigured => !string.IsNullOrWhiteSpace(options.Value.OpenAiApiKey);

    public async Task<ManagedGenerationResponse> GenerateTextAsync(
        ManagedGenerationRequest request,
        string correlationId,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var apiKey = options.Value.OpenAiApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new ManagedGenerationResponse(
                false, correlationId, string.Empty, request.ModelId, 0, 0, 0, null, 0, false,
                "UPSTREAM_NOT_CONFIGURED", "Managed upstream AI provider is not configured on this server.");
        }

        var sw = Stopwatch.StartNew();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        try
        {
            var client = new OpenAIClient(new ApiKeyCredential(apiKey));
            var chatClient = client.GetChatClient(request.ModelId);
            var messages = new List<ChatMessage>();
            if (!string.IsNullOrWhiteSpace(request.SystemInstruction))
            {
                messages.Add(new SystemChatMessage(request.SystemInstruction));
            }
            messages.Add(new UserChatMessage(request.UserPrompt));

            var chatOptions = new ChatCompletionOptions();
            if (request.MaxOutputTokens is > 0) chatOptions.MaxOutputTokenCount = request.MaxOutputTokens.Value;
            if (request.Temperature.HasValue) chatOptions.Temperature = request.Temperature.Value;
            if (request.ExpectJsonObject) chatOptions.ResponseFormat = ChatResponseFormat.CreateJsonObjectFormat();

            var result = await chatClient.CompleteChatAsync(messages, chatOptions, timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();

            var completion = result.Value;
            var content = string.Concat(completion.Content.Select(p => p.Text));
            var inTok = completion.Usage?.InputTokenCount ?? 0;
            var outTok = completion.Usage?.OutputTokenCount ?? 0;

            return new ManagedGenerationResponse(
                true, correlationId, content, completion.Model ?? request.ModelId,
                inTok, outTok, inTok + outTok, null, sw.ElapsedMilliseconds, false, null, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            return new ManagedGenerationResponse(false, correlationId, string.Empty, request.ModelId, 0, 0, 0, null, sw.ElapsedMilliseconds, false, "UPSTREAM_TIMEOUT", "Managed AI upstream request timed out.");
        }
        catch (Exception)
        {
            sw.Stop();
            return new ManagedGenerationResponse(false, correlationId, string.Empty, request.ModelId, 0, 0, 0, null, sw.ElapsedMilliseconds, false, "UPSTREAM_ERROR", "Managed AI upstream provider failed to process the request.");
        }
    }

    public async Task<ManagedEmbeddingResponse> GenerateEmbeddingsAsync(
        ManagedEmbeddingRequest request,
        string correlationId,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var apiKey = options.Value.OpenAiApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new ManagedEmbeddingResponse(
                false, correlationId, [], 0, request.ModelId, 0, null, 0, false,
                "UPSTREAM_NOT_CONFIGURED", "Managed upstream AI provider is not configured on this server.");
        }

        var sw = Stopwatch.StartNew();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        try
        {
            var client = new OpenAIClient(new ApiKeyCredential(apiKey));
            var embClient = client.GetEmbeddingClient(request.ModelId);
            var embOptions = new EmbeddingGenerationOptions();
            if (request.Dimensions is > 0) embOptions.Dimensions = request.Dimensions.Value;

            var result = await embClient.GenerateEmbeddingsAsync(request.Inputs, embOptions, timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();

            var vectors = result.Value.OrderBy(e => e.Index).Select(e => e.ToFloats().ToArray()).ToList();
            var dims = vectors.Count > 0 ? vectors[0].Length : 0;
            var tokens = result.Value.Usage?.InputTokenCount ?? 0;

            return new ManagedEmbeddingResponse(
                true, correlationId, vectors, dims, result.Value.Model ?? request.ModelId,
                tokens, null, sw.ElapsedMilliseconds, false, null, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            return new ManagedEmbeddingResponse(false, correlationId, [], 0, request.ModelId, 0, null, sw.ElapsedMilliseconds, false, "UPSTREAM_TIMEOUT", "Managed embedding request timed out.");
        }
        catch (Exception)
        {
            sw.Stop();
            return new ManagedEmbeddingResponse(false, correlationId, [], 0, request.ModelId, 0, null, sw.ElapsedMilliseconds, false, "UPSTREAM_ERROR", "Managed embedding upstream provider failed.");
        }
    }
}

/// <summary>
/// Server-side Google Gemini managed upstream provider (x-goog-api-key).
/// Credentials are loaded exclusively from protected server configuration and never sent to desktop clients.
/// </summary>
public sealed class ManagedGeminiUpstreamProvider(IOptions<CloudGatewayOptions> options) : IManagedUpstreamAiProvider
{
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(60) };
    public string ProviderName => "GoogleGemini";
    public bool IsConfigured => !string.IsNullOrWhiteSpace(options.Value.GeminiApiKey);

    public async Task<ManagedGenerationResponse> GenerateTextAsync(
        ManagedGenerationRequest request, string correlationId, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var apiKey = options.Value.GeminiApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new ManagedGenerationResponse(false, correlationId, string.Empty, request.ModelId, 0, 0, 0, null, 0, false,
                "UPSTREAM_NOT_CONFIGURED", "Managed Google Gemini provider is not configured on this server.");
        }

        var sw = Stopwatch.StartNew();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);

        try
        {
            var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(request.ModelId)}:generateContent";
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.Add("x-goog-api-key", apiKey);
            req.Content = JsonContent.Create(new
            {
                system_instruction = string.IsNullOrWhiteSpace(request.SystemInstruction) ? null : new { parts = new[] { new { text = request.SystemInstruction } } },
                contents = new[] { new { role = "user", parts = new[] { new { text = request.UserPrompt } } } }
            });

            using var resp = await SharedHttp.SendAsync(req, cts.Token).ConfigureAwait(false);
            sw.Stop();
            if (!resp.IsSuccessStatusCode)
            {
                return new ManagedGenerationResponse(false, correlationId, string.Empty, request.ModelId, 0, 0, 0, null, sw.ElapsedMilliseconds, false,
                    "UPSTREAM_ERROR", $"Managed Gemini provider returned HTTP {(int)resp.StatusCode}.");
            }

            using var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cts.Token).ConfigureAwait(false);
            var text = doc?.RootElement.TryGetProperty("candidates", out var cands) == true && cands.GetArrayLength() > 0
                ? cands[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString() ?? string.Empty
                : string.Empty;
            var inTok = doc?.RootElement.TryGetProperty("usageMetadata", out var um) == true && um.TryGetProperty("promptTokenCount", out var pt) ? pt.GetInt32() : 0;
            var outTok = doc?.RootElement.TryGetProperty("usageMetadata", out var um2) == true && um2.TryGetProperty("candidatesTokenCount", out var ct) ? ct.GetInt32() : 0;

            return new ManagedGenerationResponse(true, correlationId, text, request.ModelId, inTok, outTok, inTok + outTok, null, sw.ElapsedMilliseconds, false, null, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            return new ManagedGenerationResponse(false, correlationId, string.Empty, request.ModelId, 0, 0, 0, null, sw.ElapsedMilliseconds, false, "UPSTREAM_TIMEOUT", "Managed Gemini request timed out.");
        }
        catch (Exception)
        {
            sw.Stop();
            return new ManagedGenerationResponse(false, correlationId, string.Empty, request.ModelId, 0, 0, 0, null, sw.ElapsedMilliseconds, false, "UPSTREAM_ERROR", "Managed Gemini provider failed.");
        }
    }

    public Task<ManagedEmbeddingResponse> GenerateEmbeddingsAsync(
        ManagedEmbeddingRequest request, string correlationId, TimeSpan timeout, CancellationToken cancellationToken = default) =>
        Task.FromResult(new ManagedEmbeddingResponse(false, correlationId, [], 0, request.ModelId, 0, null, 0, false,
            "UNSUPPORTED_OPERATION", "Managed Gemini embeddings are not enabled on this server."));
}

/// <summary>
/// Server-side Anthropic Claude managed upstream provider (x-api-key).
/// Credentials are loaded exclusively from protected server configuration and never sent to desktop clients.
/// </summary>
public sealed class ManagedAnthropicUpstreamProvider(IOptions<CloudGatewayOptions> options) : IManagedUpstreamAiProvider
{
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(60) };
    public string ProviderName => "AnthropicClaude";
    public bool IsConfigured => !string.IsNullOrWhiteSpace(options.Value.AnthropicApiKey);

    public async Task<ManagedGenerationResponse> GenerateTextAsync(
        ManagedGenerationRequest request, string correlationId, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var apiKey = options.Value.AnthropicApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new ManagedGenerationResponse(false, correlationId, string.Empty, request.ModelId, 0, 0, 0, null, 0, false,
                "UPSTREAM_NOT_CONFIGURED", "Managed Anthropic Claude provider is not configured on this server.");
        }

        var sw = Stopwatch.StartNew();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
            req.Headers.Add("x-api-key", apiKey);
            req.Headers.Add("anthropic-version", "2023-06-01");
            req.Content = JsonContent.Create(new
            {
                model = request.ModelId,
                max_tokens = request.MaxOutputTokens is > 0 ? request.MaxOutputTokens.Value : 1024,
                system = string.IsNullOrWhiteSpace(request.SystemInstruction) ? null : request.SystemInstruction,
                messages = new[] { new { role = "user", content = request.UserPrompt } }
            });

            using var resp = await SharedHttp.SendAsync(req, cts.Token).ConfigureAwait(false);
            sw.Stop();
            if (!resp.IsSuccessStatusCode)
            {
                return new ManagedGenerationResponse(false, correlationId, string.Empty, request.ModelId, 0, 0, 0, null, sw.ElapsedMilliseconds, false,
                    "UPSTREAM_ERROR", $"Managed Anthropic provider returned HTTP {(int)resp.StatusCode}.");
            }

            using var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cts.Token).ConfigureAwait(false);
            var text = doc?.RootElement.TryGetProperty("content", out var blocks) == true && blocks.GetArrayLength() > 0
                ? blocks[0].GetProperty("text").GetString() ?? string.Empty
                : string.Empty;
            var inTok = doc?.RootElement.TryGetProperty("usage", out var u) == true && u.TryGetProperty("input_tokens", out var it) ? it.GetInt32() : 0;
            var outTok = doc?.RootElement.TryGetProperty("usage", out var u2) == true && u2.TryGetProperty("output_tokens", out var ot) ? ot.GetInt32() : 0;

            return new ManagedGenerationResponse(true, correlationId, text, request.ModelId, inTok, outTok, inTok + outTok, null, sw.ElapsedMilliseconds, false, null, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            return new ManagedGenerationResponse(false, correlationId, string.Empty, request.ModelId, 0, 0, 0, null, sw.ElapsedMilliseconds, false, "UPSTREAM_TIMEOUT", "Managed Anthropic request timed out.");
        }
        catch (Exception)
        {
            sw.Stop();
            return new ManagedGenerationResponse(false, correlationId, string.Empty, request.ModelId, 0, 0, 0, null, sw.ElapsedMilliseconds, false, "UPSTREAM_ERROR", "Managed Anthropic provider failed.");
        }
    }

    public Task<ManagedEmbeddingResponse> GenerateEmbeddingsAsync(
        ManagedEmbeddingRequest request, string correlationId, TimeSpan timeout, CancellationToken cancellationToken = default) =>
        Task.FromResult(new ManagedEmbeddingResponse(false, correlationId, [], 0, request.ModelId, 0, null, 0, false,
            "UNSUPPORTED_OPERATION", "Anthropic Claude does not provide embedding models."));
}

/// <summary>
/// Routes managed AI requests to the appropriate configured server-side provider (OpenAI, Gemini, or Anthropic)
/// based on the allowlisted model identifier. Reports honest availability when unconfigured.
/// </summary>
public sealed class CompositeManagedUpstreamAiProvider(
    ManagedOpenAiUpstreamProvider openAi,
    ManagedGeminiUpstreamProvider gemini,
    ManagedAnthropicUpstreamProvider anthropic) : IManagedUpstreamAiProvider
{
    public string ProviderName => "ManagedMultiProvider";
    public bool IsConfigured => openAi.IsConfigured || gemini.IsConfigured || anthropic.IsConfigured;

    public Task<ManagedGenerationResponse> GenerateTextAsync(
        ManagedGenerationRequest request, string correlationId, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var adapter = ResolveAdapter(request.ModelId);
        return adapter.GenerateTextAsync(request, correlationId, timeout, cancellationToken);
    }

    public Task<ManagedEmbeddingResponse> GenerateEmbeddingsAsync(
        ManagedEmbeddingRequest request, string correlationId, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var adapter = ResolveAdapter(request.ModelId);
        return adapter.GenerateEmbeddingsAsync(request, correlationId, timeout, cancellationToken);
    }

    private IManagedUpstreamAiProvider ResolveAdapter(string modelId)
    {
        if (modelId.StartsWith("gemini", StringComparison.OrdinalIgnoreCase)) return gemini;
        if (modelId.StartsWith("claude", StringComparison.OrdinalIgnoreCase)) return anthropic;
        return openAi;
    }
}
