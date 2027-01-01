using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Cloud;
using SkiliteScholar.Domain.AI;

namespace SkiliteScholar.Infrastructure.AI.Adapters;

/// <summary>
/// Real OpenAI and OpenAI-Compatible REST adapter supporting OpenAI, DeepSeek, OpenRouter, Groq,
/// Mistral AI, and any user-configured OpenAI-compatible endpoint.
/// Never forwards personal API requests through Skilite Cloud.
/// </summary>
public sealed class OpenAiCompatibleAdapter(
    AiAdapterKind adapterKind,
    TimeProvider timeProvider,
    Func<TimeSpan, HttpClient>? httpFactory = null) : IAiProviderAdapter
{
    public AiAdapterKind AdapterKind => adapterKind;

    public async Task<IReadOnlyList<AiModelDefinitionDto>> DiscoverModelsAsync(
        AiProviderProfileDto profile, string? credential, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var (okUrl, baseUrl, err) = EndpointSecurityValidator.ValidateBaseUrl(profile.BaseUrl, profile.AllowInsecureLocalHttp);
        if (!okUrl) throw new InvalidOperationException(err);

        using var http = CreateClient(timeout);
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/models");
        ApplyAuth(req, profile.AuthMethod, credential);

        using var resp = await http.SendAsync(req, cancellationToken).ConfigureAwait(false);
        EnsureNoUnsafeRedirect(resp);
        resp.EnsureSuccessStatusCode();

        using var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cancellationToken).ConfigureAwait(false);
        var list = new List<AiModelDefinitionDto>();
        if (doc?.RootElement.TryGetProperty("data", out var data) == true && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in data.EnumerateArray())
            {
                var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(id)) continue;

                var isEmb = id.Contains("embed", StringComparison.OrdinalIgnoreCase);
                var isText = !isEmb && !id.Contains("whisper", StringComparison.OrdinalIgnoreCase) &&
                             !id.Contains("tts", StringComparison.OrdinalIgnoreCase) &&
                             !id.Contains("dall-e", StringComparison.OrdinalIgnoreCase);

                list.Add(new AiModelDefinitionDto(
                    Guid.NewGuid(), profile.Id, id, id, false, CapabilitiesKnown: true,
                    SupportsTextGeneration: isText,
                    SupportsEmbeddings: isEmb,
                    SupportsStreaming: isText,
                    SupportsImageInput: id.Contains("4o", StringComparison.OrdinalIgnoreCase) || id.Contains("vision", StringComparison.OrdinalIgnoreCase),
                    SupportsStructuredOutput: isText,
                    SupportsToolCalling: isText,
                    MaxContextTokens: null,
                    MaxOutputTokens: null,
                    EmbeddingDimensions: isEmb && id.Contains("3-small", StringComparison.OrdinalIgnoreCase) ? 1536 : (isEmb && id.Contains("3-large", StringComparison.OrdinalIgnoreCase) ? 3072 : null)));
            }
        }

        return list.OrderBy(m => m.ModelId, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<AiGenerationResponse> GenerateTextAsync(
        AiProviderProfileDto profile, string? credential, AiGenerationRequest request, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var (okUrl, baseUrl, err) = EndpointSecurityValidator.ValidateBaseUrl(profile.BaseUrl, profile.AllowInsecureLocalHttp);
        if (!okUrl) return FailGen(request, sw, AiErrorCategory.InvalidParameters, err ?? "Invalid endpoint URL.");

        var modelId = request.ModelId ?? "gpt-4o-mini";
        var messages = new List<object>();
        if (!string.IsNullOrWhiteSpace(request.SystemInstruction))
            messages.Add(new { role = "system", content = request.SystemInstruction });

        if (request.ImageAttachments is { Count: > 0 })
        {
            var contentParts = new List<object> { new { type = "text", text = request.UserPrompt } };
            foreach (var img in request.ImageAttachments)
            {
                contentParts.Add(new
                {
                    type = "image_url",
                    image_url = new { url = $"data:{img.MimeType};base64,{img.Base64Data}" }
                });
            }
            messages.Add(new { role = "user", content = contentParts });
        }
        else
        {
            messages.Add(new { role = "user", content = request.UserPrompt });
        }

        var body = new Dictionary<string, object?>
        {
            ["model"] = modelId,
            ["messages"] = messages
        };
        if (request.MaxOutputTokens is > 0) body["max_tokens"] = request.MaxOutputTokens.Value;
        if (request.Temperature.HasValue) body["temperature"] = request.Temperature.Value;
        if (request.ExpectJsonObject) body["response_format"] = new { type = "json_object" };

        try
        {
            using var http = CreateClient(timeout);
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/chat/completions")
            {
                Content = JsonContent.Create(body)
            };
            ApplyAuth(req, profile.AuthMethod, credential);

            using var resp = await http.SendAsync(req, cancellationToken).ConfigureAwait(false);
            sw.Stop();
            EnsureNoUnsafeRedirect(resp);

            if (!resp.IsSuccessStatusCode)
            {
                return FailGen(request, sw, MapHttpStatus(resp.StatusCode), $"Provider returned HTTP {(int)resp.StatusCode}.");
            }

            using var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cancellationToken).ConfigureAwait(false);
            var root = doc!.RootElement;
            var choice0 = root.GetProperty("choices")[0];
            var content = choice0.GetProperty("message").GetProperty("content").GetString() ?? string.Empty;
            var finishReason = choice0.TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String ? fr.GetString() : null;
            var (completionStatus, incompleteReason) = AiCompletionStatusMapper.MapProviderFinishReason(
                finishReason, succeeded: true, AiErrorCategory.None, content);
            var returnedModel = root.TryGetProperty("model", out var m) ? m.GetString() : modelId;
            var reqId = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;

            var hasUsage = root.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object;
            var inTok = hasUsage && u.TryGetProperty("prompt_tokens", out var pt) ? pt.GetInt32() : 0;
            var outTok = hasUsage && u.TryGetProperty("completion_tokens", out var ctEl) ? ctEl.GetInt32() : 0;

            return new AiGenerationResponse(
                true, request.RequestId, content, reqId, returnedModel, inTok, outTok,
                hasUsage ? AiUsageMeasurementKind.Measured : AiUsageMeasurementKind.Unavailable,
                null, "Personal provider usage (does not consume Skilite Cloud credits).",
                sw.ElapsedMilliseconds, AiErrorCategory.None, null, timeProvider.GetUtcNow().UtcDateTime,
                completionStatus, finishReason, incompleteReason, request.MaxOutputTokens);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return FailGen(request, sw, AiErrorCategory.Cancelled, "Request cancelled.");
        }
        catch (OperationCanceledException)
        {
            return FailGen(request, sw, AiErrorCategory.Timeout, "Provider request timed out.");
        }
        catch (Exception ex)
        {
            return FailGen(request, sw, AiErrorCategory.NetworkUnavailable, ex.Message);
        }
    }

    /// <summary>
    /// Incremental OpenAI-compatible SSE streaming implementation. Parses <c>data: {...}</c> delta chunks,
    /// detects terminal <c>[DONE]</c> events, falls back gracefully when a proxy returns unary JSON, and
    /// preserves any received partial text on cancellation, timeout, or mid-stream network interruption.
    /// </summary>
    public async Task<AiGenerationResponse> GenerateTextStreamingAsync(
        AiProviderProfileDto profile, string? credential, AiGenerationRequest request, TimeSpan timeout,
        Func<string, CancellationToken, Task>? onDelta, CancellationToken cancellationToken = default)
    {
        if (onDelta is null)
        {
            return await GenerateTextAsync(profile, credential, request, timeout, cancellationToken).ConfigureAwait(false);
        }

        var sw = Stopwatch.StartNew();
        var (okUrl, baseUrl, err) = EndpointSecurityValidator.ValidateBaseUrl(profile.BaseUrl, profile.AllowInsecureLocalHttp);
        if (!okUrl) return FailGen(request, sw, AiErrorCategory.InvalidParameters, err ?? "Invalid endpoint URL.");

        var modelId = request.ModelId ?? "gpt-4o-mini";
        var messages = new List<object>();
        if (!string.IsNullOrWhiteSpace(request.SystemInstruction))
            messages.Add(new { role = "system", content = request.SystemInstruction });
        messages.Add(new { role = "user", content = request.UserPrompt });

        var body = new Dictionary<string, object?>
        {
            ["model"] = modelId,
            ["messages"] = messages,
            ["stream"] = true,
            ["stream_options"] = new { include_usage = true }
        };
        if (request.MaxOutputTokens is > 0) body["max_tokens"] = request.MaxOutputTokens.Value;
        if (request.Temperature.HasValue) body["temperature"] = request.Temperature.Value;
        if (request.ExpectJsonObject) body["response_format"] = new { type = "json_object" };

        var accumulated = new System.Text.StringBuilder();
        string? finishReason = null;
        string? returnedModel = modelId;
        string? reqId = null;
        int inTok = 0, outTok = 0;
        var hasUsage = false;
        var sawDone = false;

        try
        {
            using var http = CreateClient(timeout);
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/chat/completions")
            {
                Content = JsonContent.Create(body)
            };
            ApplyAuth(req, profile.AuthMethod, credential);

            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            EnsureNoUnsafeRedirect(resp);
            if (!resp.IsSuccessStatusCode)
            {
                sw.Stop();
                return FailGen(request, sw, MapHttpStatus(resp.StatusCode), $"Provider returned HTTP {(int)resp.StatusCode}.");
            }

            var mediaType = resp.Content.Headers.ContentType?.MediaType ?? string.Empty;
            if (mediaType.Contains("application/json", StringComparison.OrdinalIgnoreCase))
            {
                using var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cancellationToken).ConfigureAwait(false);
                sw.Stop();
                var root = doc!.RootElement;
                var choice0 = root.GetProperty("choices")[0];
                var content = choice0.GetProperty("message").GetProperty("content").GetString() ?? string.Empty;
                if (!string.IsNullOrEmpty(content)) await onDelta(content, cancellationToken).ConfigureAwait(false);
                finishReason = choice0.TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String ? fr.GetString() : null;
                var (st, inc) = AiCompletionStatusMapper.MapProviderFinishReason(finishReason, succeeded: true, AiErrorCategory.None, content);
                return new AiGenerationResponse(
                    true, request.RequestId, content,
                    root.TryGetProperty("id", out var idEl) ? idEl.GetString() : null,
                    root.TryGetProperty("model", out var mEl) ? mEl.GetString() : modelId,
                    0, 0, AiUsageMeasurementKind.Unavailable, null, "Personal provider usage (does not consume Skilite Cloud credits).",
                    sw.ElapsedMilliseconds, AiErrorCategory.None, null, timeProvider.GetUtcNow().UtcDateTime,
                    st, finishReason, inc, request.MaxOutputTokens);
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var reader = new StreamReader(stream);
            while (true)
            {
                var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null) break;
                if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
                var payload = line[5..].Trim();
                if (string.Equals(payload, "[DONE]", StringComparison.OrdinalIgnoreCase))
                {
                    sawDone = true;
                    break;
                }

                try
                {
                    using var chunkDoc = JsonDocument.Parse(payload);
                    var root = chunkDoc.RootElement;
                    if (reqId is null && root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
                        reqId = idEl.GetString();
                    if (root.TryGetProperty("model", out var mEl) && mEl.ValueKind == JsonValueKind.String)
                        returnedModel = mEl.GetString();
                    if (root.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object)
                    {
                        hasUsage = true;
                        if (u.TryGetProperty("prompt_tokens", out var pt)) inTok = pt.GetInt32();
                        if (u.TryGetProperty("completion_tokens", out var ctEl)) outTok = ctEl.GetInt32();
                    }
                    if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
                    {
                        var c0 = choices[0];
                        if (c0.TryGetProperty("delta", out var delta) && delta.TryGetProperty("content", out var dContent) && dContent.ValueKind == JsonValueKind.String)
                        {
                            var piece = dContent.GetString();
                            if (!string.IsNullOrEmpty(piece))
                            {
                                accumulated.Append(piece);
                                await onDelta(piece, cancellationToken).ConfigureAwait(false);
                            }
                        }
                        if (c0.TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(fr.GetString()))
                        {
                            finishReason = fr.GetString();
                        }
                    }
                }
                catch (JsonException)
                {
                    // Skip malformed SSE keepalive/comment frames safely
                }
            }

            sw.Stop();
            var finalContent = accumulated.ToString();
            var (completionStatus, incompleteReason) = AiCompletionStatusMapper.MapProviderFinishReason(
                finishReason, succeeded: true, AiErrorCategory.None, finalContent, streamCompleted: sawDone || !string.IsNullOrWhiteSpace(finishReason));

            return new AiGenerationResponse(
                true, request.RequestId, finalContent, reqId, returnedModel, inTok, outTok,
                hasUsage ? AiUsageMeasurementKind.Measured : AiUsageMeasurementKind.Unavailable,
                null, "Personal provider usage (does not consume Skilite Cloud credits).",
                sw.ElapsedMilliseconds, AiErrorCategory.None, null, timeProvider.GetUtcNow().UtcDateTime,
                completionStatus, finishReason, incompleteReason, request.MaxOutputTokens);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            var partial = accumulated.ToString();
            return new AiGenerationResponse(
                !string.IsNullOrWhiteSpace(partial), request.RequestId, partial, reqId, returnedModel, inTok, outTok,
                hasUsage ? AiUsageMeasurementKind.Measured : AiUsageMeasurementKind.Unavailable,
                null, "Personal provider usage (cancelled mid-stream).",
                sw.ElapsedMilliseconds, AiErrorCategory.Cancelled, "Request cancelled.",
                timeProvider.GetUtcNow().UtcDateTime,
                AiCompletionStatus.Cancelled, finishReason, "Generation cancelled by researcher.", request.MaxOutputTokens);
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            var partial = accumulated.ToString();
            return new AiGenerationResponse(
                !string.IsNullOrWhiteSpace(partial), request.RequestId, partial, reqId, returnedModel, inTok, outTok,
                hasUsage ? AiUsageMeasurementKind.Measured : AiUsageMeasurementKind.Unavailable,
                null, "Personal provider usage (timed out mid-stream).",
                sw.ElapsedMilliseconds, AiErrorCategory.Timeout, "Provider request timed out.",
                timeProvider.GetUtcNow().UtcDateTime,
                AiCompletionStatus.TimedOut, finishReason, "Stream timed out before completion.", request.MaxOutputTokens);
        }
        catch (Exception ex)
        {
            sw.Stop();
            var partial = accumulated.ToString();
            return new AiGenerationResponse(
                !string.IsNullOrWhiteSpace(partial), request.RequestId, partial, reqId, returnedModel, inTok, outTok,
                hasUsage ? AiUsageMeasurementKind.Measured : AiUsageMeasurementKind.Unavailable,
                null, "Personal provider usage (interrupted mid-stream).",
                sw.ElapsedMilliseconds, AiErrorCategory.NetworkUnavailable, ex.Message,
                timeProvider.GetUtcNow().UtcDateTime,
                AiCompletionStatus.Interrupted, finishReason, $"Stream interrupted: {ex.Message}", request.MaxOutputTokens);
        }
    }

    public async Task<AiEmbeddingResponse> GenerateEmbeddingsAsync(
        AiProviderProfileDto profile, string? credential, AiEmbeddingRequest request, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var (okUrl, baseUrl, err) = EndpointSecurityValidator.ValidateBaseUrl(profile.BaseUrl, profile.AllowInsecureLocalHttp);
        if (!okUrl) return FailEmb(request, sw, AiErrorCategory.InvalidParameters, err ?? "Invalid endpoint URL.");

        var modelId = request.ModelId ?? "text-embedding-3-small";
        var body = new Dictionary<string, object?> { ["model"] = modelId, ["input"] = request.Inputs };
        if (request.Dimensions is > 0) body["dimensions"] = request.Dimensions.Value;

        try
        {
            using var http = CreateClient(timeout);
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/embeddings")
            {
                Content = JsonContent.Create(body)
            };
            ApplyAuth(req, profile.AuthMethod, credential);

            using var resp = await http.SendAsync(req, cancellationToken).ConfigureAwait(false);
            sw.Stop();
            EnsureNoUnsafeRedirect(resp);

            if (!resp.IsSuccessStatusCode)
            {
                return FailEmb(request, sw, MapHttpStatus(resp.StatusCode), $"Provider returned HTTP {(int)resp.StatusCode}.");
            }

            using var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cancellationToken).ConfigureAwait(false);
            var root = doc!.RootElement;
            var vectors = new List<ReadOnlyMemory<float>>();
            foreach (var item in root.GetProperty("data").EnumerateArray())
            {
                var arr = item.GetProperty("embedding").EnumerateArray().Select(e => e.GetSingle()).ToArray();
                vectors.Add(arr);
            }

            var dims = vectors.Count > 0 ? vectors[0].Length : 0;
            var hasUsage = root.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object;
            var tok = hasUsage && u.TryGetProperty("total_tokens", out var tt) ? tt.GetInt32() : 0;

            return new AiEmbeddingResponse(
                true, request.RequestId, vectors, dims, null, modelId, tok,
                hasUsage ? AiUsageMeasurementKind.Measured : AiUsageMeasurementKind.Unavailable,
                null, "Personal provider embedding usage.", sw.ElapsedMilliseconds, AiErrorCategory.None, null,
                timeProvider.GetUtcNow().UtcDateTime);
        }
        catch (Exception ex)
        {
            return FailEmb(request, sw, AiErrorCategory.NetworkUnavailable, ex.Message);
        }
    }

    private HttpClient CreateClient(TimeSpan timeout) =>
        httpFactory is not null ? httpFactory(timeout) : EndpointSecurityValidator.CreateSafeHttpClient(timeout);

    private static void ApplyAuth(HttpRequestMessage req, AiAuthMethod auth, string? credential)
    {
        if (auth == AiAuthMethod.BearerApiKey && !string.IsNullOrWhiteSpace(credential))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential.Trim());
        }
    }

    private static void EnsureNoUnsafeRedirect(HttpResponseMessage resp)
    {
        if ((int)resp.StatusCode is >= 300 and < 400)
        {
            throw new InvalidOperationException($"Rejected HTTP {(int)resp.StatusCode} redirect from AI endpoint to protect API credentials.");
        }
    }

    private AiGenerationResponse FailGen(AiGenerationRequest r, Stopwatch sw, AiErrorCategory cat, string msg)
    {
        var (st, reason) = AiCompletionStatusMapper.MapProviderFinishReason(null, false, cat, null);
        return new(false, r.RequestId, string.Empty, null, r.ModelId, 0, 0, AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, cat, msg, timeProvider.GetUtcNow().UtcDateTime, st, null, reason, r.MaxOutputTokens);
    }

    private AiEmbeddingResponse FailEmb(AiEmbeddingRequest r, Stopwatch sw, AiErrorCategory cat, string msg) =>
        new(false, r.RequestId, [], 0, null, r.ModelId, 0, AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, cat, msg, timeProvider.GetUtcNow().UtcDateTime);

    private static AiErrorCategory MapHttpStatus(HttpStatusCode code) => code switch
    {
        HttpStatusCode.Unauthorized => AiErrorCategory.AuthenticationFailed,
        HttpStatusCode.Forbidden => AiErrorCategory.InsufficientAccess,
        HttpStatusCode.TooManyRequests => AiErrorCategory.RateLimited,
        HttpStatusCode.NotFound => AiErrorCategory.ModelUnavailable,
        HttpStatusCode.BadRequest => AiErrorCategory.InvalidParameters,
        _ => AiErrorCategory.ProviderError
    };
}

/// <summary>
/// Real Google Gemini REST API v1beta native adapter using official x-goog-api-key header authentication.
/// Supports /models discovery, :generateContent, and :embedContent.
/// </summary>
public sealed class GeminiNativeAdapter(
    TimeProvider timeProvider,
    Func<TimeSpan, HttpClient>? httpFactory = null) : IAiProviderAdapter
{
    public AiAdapterKind AdapterKind => AiAdapterKind.GeminiNative;

    public async Task<IReadOnlyList<AiModelDefinitionDto>> DiscoverModelsAsync(
        AiProviderProfileDto profile, string? credential, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var (okUrl, baseUrl, err) = EndpointSecurityValidator.ValidateBaseUrl(profile.BaseUrl, profile.AllowInsecureLocalHttp);
        if (!okUrl) throw new InvalidOperationException(err);

        using var http = httpFactory is not null ? httpFactory(timeout) : EndpointSecurityValidator.CreateSafeHttpClient(timeout);
        var list = new List<AiModelDefinitionDto>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? pageToken = null;

        for (var page = 0; page < 10; page++)
        {
            var url = string.IsNullOrWhiteSpace(pageToken)
                ? $"{baseUrl}/models"
                : $"{baseUrl}/models?pageToken={Uri.EscapeDataString(pageToken)}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (!string.IsNullOrWhiteSpace(credential)) req.Headers.TryAddWithoutValidation("x-goog-api-key", credential.Trim());

            using var resp = await http.SendAsync(req, cancellationToken).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            using var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cancellationToken).ConfigureAwait(false);
            if (doc?.RootElement.TryGetProperty("models", out var arr) == true && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in arr.EnumerateArray())
                {
                    var rawName = item.TryGetProperty("name", out var n) ? n.GetString() : null;
                    if (string.IsNullOrWhiteSpace(rawName)) continue;
                    var modelId = rawName.StartsWith("models/", StringComparison.OrdinalIgnoreCase) ? rawName["models/".Length..] : rawName;
                    if (!seen.Add(modelId)) continue;
                    var display = item.TryGetProperty("displayName", out var dn) ? dn.GetString() ?? modelId : modelId;

                    var methods = item.TryGetProperty("supportedGenerationMethods", out var sm) && sm.ValueKind == JsonValueKind.Array
                        ? sm.EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToHashSet(StringComparer.OrdinalIgnoreCase)
                        : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    var supportsGen = methods.Contains("generateContent") &&
                        !AiModelRecommendationPolicy.IsNonAcademicGenerationModel(modelId);
                    var supportsEmb = methods.Contains("embedContent");
                    var inLimit = item.TryGetProperty("inputTokenLimit", out var itl) ? itl.GetInt32() : (int?)null;
                    var outLimit = item.TryGetProperty("outputTokenLimit", out var otl) ? otl.GetInt32() : (int?)null;

                    list.Add(new AiModelDefinitionDto(
                        Guid.NewGuid(), profile.Id, modelId, display, false, CapabilitiesKnown: true,
                        SupportsTextGeneration: supportsGen, SupportsEmbeddings: supportsEmb,
                        SupportsStreaming: supportsGen, SupportsImageInput: supportsGen,
                        SupportsStructuredOutput: supportsGen, SupportsToolCalling: supportsGen,
                        MaxContextTokens: inLimit, MaxOutputTokens: outLimit, EmbeddingDimensions: supportsEmb ? 768 : null));
                }
            }

            pageToken = doc?.RootElement.TryGetProperty("nextPageToken", out var nextEl) == true && nextEl.ValueKind == JsonValueKind.String
                ? nextEl.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(pageToken)) break;
        }

        return list;
    }

    public async Task<AiGenerationResponse> GenerateTextAsync(
        AiProviderProfileDto profile, string? credential, AiGenerationRequest request, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var (okUrl, baseUrl, err) = EndpointSecurityValidator.ValidateBaseUrl(profile.BaseUrl, profile.AllowInsecureLocalHttp);
        if (!okUrl) return new AiGenerationResponse(false, request.RequestId, string.Empty, null, request.ModelId, 0, 0, AiUsageMeasurementKind.Unavailable, null, null, 0, AiErrorCategory.InvalidParameters, err, timeProvider.GetUtcNow().UtcDateTime);

        var rawModelId = string.IsNullOrWhiteSpace(request.ModelId) ? "gemini-2.5-flash" : request.ModelId.Trim();
        var modelId = rawModelId.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
            ? rawModelId["models/".Length..]
            : rawModelId;

        var isGemmaModel = modelId.StartsWith("gemma-", StringComparison.OrdinalIgnoreCase);
        var effectiveUserPrompt = isGemmaModel && !string.IsNullOrWhiteSpace(request.SystemInstruction)
            ? $"{request.SystemInstruction}\n\n{request.UserPrompt}"
            : request.UserPrompt;

        var userParts = new List<object> { new { text = effectiveUserPrompt } };
        if (request.ImageAttachments is { Count: > 0 })
        {
            foreach (var img in request.ImageAttachments)
            {
                userParts.Add(new { inlineData = new { mimeType = img.MimeType, data = img.Base64Data } });
            }
        }
        var payload = new Dictionary<string, object?>
        {
            ["contents"] = new[] { new { role = "user", parts = userParts } }
        };
        if (!isGemmaModel && !string.IsNullOrWhiteSpace(request.SystemInstruction))
        {
            payload["systemInstruction"] = new { parts = new[] { new { text = request.SystemInstruction } } };
        }
        var genCfg = new Dictionary<string, object?>();
        if (request.MaxOutputTokens is > 0)
        {
            var modelOutCap = profile.Models.FirstOrDefault(m => string.Equals(m.ModelId, modelId, StringComparison.OrdinalIgnoreCase))?.MaxOutputTokens;
            genCfg["maxOutputTokens"] = modelOutCap is > 0 ? Math.Min(request.MaxOutputTokens.Value, modelOutCap.Value) : request.MaxOutputTokens.Value;
        }
        if (request.Temperature.HasValue) genCfg["temperature"] = request.Temperature.Value;
        if (request.ExpectJsonObject && !isGemmaModel) genCfg["responseMimeType"] = "application/json";
        if (genCfg.Count > 0) payload["generationConfig"] = genCfg;

        try
        {
            using var http = httpFactory is not null ? httpFactory(timeout) : EndpointSecurityValidator.CreateSafeHttpClient(timeout);
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/models/{Uri.EscapeDataString(modelId)}:generateContent")
            {
                Content = JsonContent.Create(payload)
            };
            if (!string.IsNullOrWhiteSpace(credential)) req.Headers.TryAddWithoutValidation("x-goog-api-key", credential.Trim());

            using var resp = await http.SendAsync(req, cancellationToken).ConfigureAwait(false);
            sw.Stop();
            if (!resp.IsSuccessStatusCode)
            {
                var detail = await TryReadRedactedGeminiErrorAsync(resp, cancellationToken).ConfigureAwait(false);
                var cat = MapGeminiHttpStatus(resp.StatusCode);
                var msg = string.IsNullOrWhiteSpace(detail)
                    ? $"Gemini API HTTP {(int)resp.StatusCode} for model \"{modelId}\". Verify the selected generation model and credentials in AI Providers."
                    : $"Gemini API HTTP {(int)resp.StatusCode} ({modelId}): {detail}";
                return new AiGenerationResponse(false, request.RequestId, string.Empty, null, modelId, 0, 0, AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, cat, msg, timeProvider.GetUtcNow().UtcDateTime);
            }

            using var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cancellationToken).ConfigureAwait(false);
            var root = doc!.RootElement;
            var cand0 = root.GetProperty("candidates")[0];
            var text = cand0.GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString() ?? string.Empty;
            var finishReason = cand0.TryGetProperty("finishReason", out var fr) && fr.ValueKind == JsonValueKind.String ? fr.GetString() : null;
            var (completionStatus, incompleteReason) = AiCompletionStatusMapper.MapProviderFinishReason(
                finishReason, succeeded: true, AiErrorCategory.None, text);
            var hasUsage = root.TryGetProperty("usageMetadata", out var um);
            var inTok = hasUsage && um.TryGetProperty("promptTokenCount", out var p) ? p.GetInt32() : 0;
            var outTok = hasUsage && um.TryGetProperty("candidatesTokenCount", out var c) ? c.GetInt32() : 0;

            return new AiGenerationResponse(true, request.RequestId, text, null, modelId, inTok, outTok,
                hasUsage ? AiUsageMeasurementKind.Measured : AiUsageMeasurementKind.Unavailable,
                null, "Google Gemini personal API usage.", sw.ElapsedMilliseconds, AiErrorCategory.None, null, timeProvider.GetUtcNow().UtcDateTime,
                completionStatus, finishReason, incompleteReason, request.MaxOutputTokens);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            return new AiGenerationResponse(false, request.RequestId, string.Empty, null, modelId, 0, 0, AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, AiErrorCategory.Cancelled, "Request cancelled.", timeProvider.GetUtcNow().UtcDateTime);
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            return new AiGenerationResponse(false, request.RequestId, string.Empty, null, modelId, 0, 0, AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, AiErrorCategory.Timeout, "Gemini request timed out.", timeProvider.GetUtcNow().UtcDateTime);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new AiGenerationResponse(false, request.RequestId, string.Empty, null, modelId, 0, 0, AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, AiErrorCategory.NetworkUnavailable, ex.Message, timeProvider.GetUtcNow().UtcDateTime);
        }
    }

    private static AiErrorCategory MapGeminiHttpStatus(HttpStatusCode code) => code switch
    {
        HttpStatusCode.BadRequest => AiErrorCategory.InvalidParameters,
        HttpStatusCode.Unauthorized => AiErrorCategory.AuthenticationFailed,
        HttpStatusCode.Forbidden => AiErrorCategory.InsufficientAccess,
        HttpStatusCode.NotFound => AiErrorCategory.ModelUnavailable,
        HttpStatusCode.TooManyRequests => AiErrorCategory.RateLimited,
        _ => AiErrorCategory.ProviderError
    };

    private static async Task<string?> TryReadRedactedGeminiErrorAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        try
        {
            var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string? msg = null;
            try
            {
                using var doc = JsonDocument.Parse(raw);
                if (doc.RootElement.TryGetProperty("error", out var errObj) &&
                    errObj.TryGetProperty("message", out var msgEl) &&
                    msgEl.ValueKind == JsonValueKind.String)
                {
                    msg = msgEl.GetString();
                }
            }
            catch (JsonException) { }
            msg ??= raw.Length > 240 ? raw[..240] : raw;
            msg = System.Text.RegularExpressions.Regex.Replace(msg, @"AIza[0-9A-Za-z\-_]{20,}", "[REDACTED_KEY]");
            return msg.Trim();
        }
        catch
        {
            return null;
        }
    }

    public async Task<AiEmbeddingResponse> GenerateEmbeddingsAsync(
        AiProviderProfileDto profile, string? credential, AiEmbeddingRequest request, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var (okUrl, baseUrl, err) = EndpointSecurityValidator.ValidateBaseUrl(profile.BaseUrl, profile.AllowInsecureLocalHttp);
        if (!okUrl) return new AiEmbeddingResponse(false, request.RequestId, [], 0, null, request.ModelId, 0, AiUsageMeasurementKind.Unavailable, null, null, 0, AiErrorCategory.InvalidParameters, err, timeProvider.GetUtcNow().UtcDateTime);

        var rawModelId = string.IsNullOrWhiteSpace(request.ModelId) ? "text-embedding-004" : request.ModelId.Trim();
        var modelId = rawModelId.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
            ? rawModelId["models/".Length..]
            : rawModelId;
        var vectors = new List<ReadOnlyMemory<float>>();

        try
        {
            using var http = httpFactory is not null ? httpFactory(timeout) : EndpointSecurityValidator.CreateSafeHttpClient(timeout);
            foreach (var input in request.Inputs)
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/models/{Uri.EscapeDataString(modelId)}:embedContent")
                {
                    Content = JsonContent.Create(new { content = new { parts = new[] { new { text = input } } } })
                };
                if (!string.IsNullOrWhiteSpace(credential)) req.Headers.TryAddWithoutValidation("x-goog-api-key", credential.Trim());

                using var resp = await http.SendAsync(req, cancellationToken).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    sw.Stop();
                    return new AiEmbeddingResponse(false, request.RequestId, [], 0, null, modelId, 0, AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, AiErrorCategory.ProviderError, $"Gemini embedContent HTTP {(int)resp.StatusCode}", timeProvider.GetUtcNow().UtcDateTime);
                }

                using var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cancellationToken).ConfigureAwait(false);
                var vals = doc!.RootElement.GetProperty("embedding").GetProperty("values").EnumerateArray().Select(x => x.GetSingle()).ToArray();
                vectors.Add(vals);
            }

            sw.Stop();
            return new AiEmbeddingResponse(true, request.RequestId, vectors, vectors.Count > 0 ? vectors[0].Length : 0, null, modelId, 0,
                AiUsageMeasurementKind.Unavailable, null, "Google Gemini personal embedding usage.", sw.ElapsedMilliseconds, AiErrorCategory.None, null, timeProvider.GetUtcNow().UtcDateTime);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new AiEmbeddingResponse(false, request.RequestId, [], 0, null, modelId, 0, AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, AiErrorCategory.NetworkUnavailable, ex.Message, timeProvider.GetUtcNow().UtcDateTime);
        }
    }
}

/// <summary>
/// Real Anthropic Messages API native adapter using x-api-key and anthropic-version headers.
/// Explicitly reports that Anthropic does not provide a native embeddings endpoint.
/// </summary>
public sealed class AnthropicNativeAdapter(
    TimeProvider timeProvider,
    Func<TimeSpan, HttpClient>? httpFactory = null) : IAiProviderAdapter
{
    public const string AnthropicApiVersion = "2023-06-01";
    public AiAdapterKind AdapterKind => AiAdapterKind.AnthropicNative;

    public async Task<IReadOnlyList<AiModelDefinitionDto>> DiscoverModelsAsync(
        AiProviderProfileDto profile, string? credential, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var (okUrl, baseUrl, err) = EndpointSecurityValidator.ValidateBaseUrl(profile.BaseUrl, profile.AllowInsecureLocalHttp);
        if (!okUrl) throw new InvalidOperationException(err);

        using var http = httpFactory is not null ? httpFactory(timeout) : EndpointSecurityValidator.CreateSafeHttpClient(timeout);
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/models");
        if (!string.IsNullOrWhiteSpace(credential)) req.Headers.TryAddWithoutValidation("x-api-key", credential.Trim());
        req.Headers.TryAddWithoutValidation("anthropic-version", AnthropicApiVersion);

        using var resp = await http.SendAsync(req, cancellationToken).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        using var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cancellationToken).ConfigureAwait(false);
        var list = new List<AiModelDefinitionDto>();
        if (doc?.RootElement.TryGetProperty("data", out var arr) == true)
        {
            foreach (var item in arr.EnumerateArray())
            {
                var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(id)) continue;
                var display = item.TryGetProperty("display_name", out var dn) ? dn.GetString() ?? id : id;

                list.Add(new AiModelDefinitionDto(
                    Guid.NewGuid(), profile.Id, id, display, false, CapabilitiesKnown: true,
                    SupportsTextGeneration: true, SupportsEmbeddings: false,
                    SupportsStreaming: true, SupportsImageInput: true,
                    SupportsStructuredOutput: true, SupportsToolCalling: true,
                    MaxContextTokens: 200_000, MaxOutputTokens: 8192, EmbeddingDimensions: null));
            }
        }
        return list;
    }

    public async Task<AiGenerationResponse> GenerateTextAsync(
        AiProviderProfileDto profile, string? credential, AiGenerationRequest request, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var (okUrl, baseUrl, err) = EndpointSecurityValidator.ValidateBaseUrl(profile.BaseUrl, profile.AllowInsecureLocalHttp);
        if (!okUrl) return new AiGenerationResponse(false, request.RequestId, string.Empty, null, request.ModelId, 0, 0, AiUsageMeasurementKind.Unavailable, null, null, 0, AiErrorCategory.InvalidParameters, err, timeProvider.GetUtcNow().UtcDateTime);

        var modelId = request.ModelId ?? "claude-sonnet-4-5";
        object userContent;
        if (request.ImageAttachments is { Count: > 0 })
        {
            var blocks = new List<object>();
            foreach (var img in request.ImageAttachments)
            {
                blocks.Add(new
                {
                    type = "image",
                    source = new { type = "base64", media_type = img.MimeType, data = img.Base64Data }
                });
            }
            blocks.Add(new { type = "text", text = request.UserPrompt });
            userContent = blocks;
        }
        else
        {
            userContent = request.UserPrompt;
        }

        var payload = new Dictionary<string, object?>
        {
            ["model"] = modelId,
            ["max_tokens"] = request.MaxOutputTokens ?? 2048,
            ["messages"] = new[] { new { role = "user", content = userContent } }
        };
        if (!string.IsNullOrWhiteSpace(request.SystemInstruction)) payload["system"] = request.SystemInstruction;
        if (request.Temperature.HasValue) payload["temperature"] = request.Temperature.Value;

        try
        {
            using var http = httpFactory is not null ? httpFactory(timeout) : EndpointSecurityValidator.CreateSafeHttpClient(timeout);
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/messages")
            {
                Content = JsonContent.Create(payload)
            };
            if (!string.IsNullOrWhiteSpace(credential)) req.Headers.TryAddWithoutValidation("x-api-key", credential.Trim());
            req.Headers.TryAddWithoutValidation("anthropic-version", AnthropicApiVersion);

            using var resp = await http.SendAsync(req, cancellationToken).ConfigureAwait(false);
            sw.Stop();
            if (!resp.IsSuccessStatusCode)
            {
                return new AiGenerationResponse(false, request.RequestId, string.Empty, null, modelId, 0, 0, AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, AiErrorCategory.ProviderError, $"Anthropic API HTTP {(int)resp.StatusCode}", timeProvider.GetUtcNow().UtcDateTime);
            }

            using var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cancellationToken).ConfigureAwait(false);
            var root = doc!.RootElement;
            var texts = root.GetProperty("content").EnumerateArray()
                .Where(p => p.TryGetProperty("type", out var t) && t.GetString() == "text")
                .Select(p => p.GetProperty("text").GetString() ?? string.Empty);
            var text = string.Concat(texts);
            var stopReason = root.TryGetProperty("stop_reason", out var sr) && sr.ValueKind == JsonValueKind.String ? sr.GetString() : null;
            var (completionStatus, incompleteReason) = AiCompletionStatusMapper.MapProviderFinishReason(
                stopReason, succeeded: true, AiErrorCategory.None, text);
            var reqId = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
            var hasUsage = root.TryGetProperty("usage", out var u);
            var inTok = hasUsage && u.TryGetProperty("input_tokens", out var it) ? it.GetInt32() : 0;
            var outTok = hasUsage && u.TryGetProperty("output_tokens", out var ot) ? ot.GetInt32() : 0;

            return new AiGenerationResponse(true, request.RequestId, text, reqId, modelId, inTok, outTok,
                hasUsage ? AiUsageMeasurementKind.Measured : AiUsageMeasurementKind.Unavailable,
                null, "Anthropic personal API usage.", sw.ElapsedMilliseconds, AiErrorCategory.None, null, timeProvider.GetUtcNow().UtcDateTime,
                completionStatus, stopReason, incompleteReason, request.MaxOutputTokens);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new AiGenerationResponse(false, request.RequestId, string.Empty, null, modelId, 0, 0, AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, AiErrorCategory.NetworkUnavailable, ex.Message, timeProvider.GetUtcNow().UtcDateTime);
        }
    }

    public Task<AiEmbeddingResponse> GenerateEmbeddingsAsync(
        AiProviderProfileDto profile, string? credential, AiEmbeddingRequest request, TimeSpan timeout, CancellationToken cancellationToken = default) =>
        Task.FromResult(new AiEmbeddingResponse(
            false, request.RequestId, [], 0, null, request.ModelId, 0, AiUsageMeasurementKind.Unavailable, null, null, 0,
            AiErrorCategory.InvalidParameters,
            "Anthropic Claude does not expose a native embeddings endpoint. Assign an embedding-capable provider (OpenAI, Google Gemini, Ollama, or Skilite Cloud) for RAG Embeddings.",
            timeProvider.GetUtcNow().UtcDateTime));
}

/// <summary>
/// Real Ollama local AI adapter using /api/tags, /api/chat, and /api/embed on an explicitly authorized local endpoint.
/// </summary>
public sealed class OllamaLocalAdapter(
    TimeProvider timeProvider,
    Func<TimeSpan, HttpClient>? httpFactory = null) : IAiProviderAdapter
{
    public AiAdapterKind AdapterKind => AiAdapterKind.OllamaLocal;

    public async Task<IReadOnlyList<AiModelDefinitionDto>> DiscoverModelsAsync(
        AiProviderProfileDto profile, string? credential, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var (okUrl, baseUrl, err) = EndpointSecurityValidator.ValidateBaseUrl(profile.BaseUrl, profile.AllowInsecureLocalHttp);
        if (!okUrl) throw new InvalidOperationException(err);

        using var http = httpFactory is not null ? httpFactory(timeout) : EndpointSecurityValidator.CreateSafeHttpClient(timeout);
        using var resp = await http.GetAsync($"{baseUrl}/api/tags", cancellationToken).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        using var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cancellationToken).ConfigureAwait(false);
        var list = new List<AiModelDefinitionDto>();
        if (doc?.RootElement.TryGetProperty("models", out var arr) == true)
        {
            foreach (var item in arr.EnumerateArray())
            {
                var name = item.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (string.IsNullOrWhiteSpace(name)) continue;
                var isEmb = name.Contains("embed", StringComparison.OrdinalIgnoreCase) || name.Contains("nomic", StringComparison.OrdinalIgnoreCase) || name.Contains("bge", StringComparison.OrdinalIgnoreCase);

                list.Add(new AiModelDefinitionDto(
                    Guid.NewGuid(), profile.Id, name, name, false, CapabilitiesKnown: true,
                    SupportsTextGeneration: !isEmb, SupportsEmbeddings: isEmb,
                    SupportsStreaming: !isEmb, SupportsImageInput: name.Contains("llava", StringComparison.OrdinalIgnoreCase) || name.Contains("vision", StringComparison.OrdinalIgnoreCase),
                    SupportsStructuredOutput: !isEmb, SupportsToolCalling: false,
                    MaxContextTokens: null, MaxOutputTokens: null, EmbeddingDimensions: null));
            }
        }
        return list;
    }

    public async Task<AiGenerationResponse> GenerateTextAsync(
        AiProviderProfileDto profile, string? credential, AiGenerationRequest request, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var (okUrl, baseUrl, err) = EndpointSecurityValidator.ValidateBaseUrl(profile.BaseUrl, profile.AllowInsecureLocalHttp);
        if (!okUrl) return new AiGenerationResponse(false, request.RequestId, string.Empty, null, request.ModelId, 0, 0, AiUsageMeasurementKind.Unavailable, null, null, 0, AiErrorCategory.InvalidParameters, err, timeProvider.GetUtcNow().UtcDateTime);

        var modelId = request.ModelId ?? "llama3.1";
        var messages = new List<object>();
        if (!string.IsNullOrWhiteSpace(request.SystemInstruction)) messages.Add(new { role = "system", content = request.SystemInstruction });
        if (request.ImageAttachments is { Count: > 0 })
        {
            messages.Add(new
            {
                role = "user",
                content = request.UserPrompt,
                images = request.ImageAttachments.Select(i => i.Base64Data).ToArray()
            });
        }
        else
        {
            messages.Add(new { role = "user", content = request.UserPrompt });
        }

        try
        {
            using var http = httpFactory is not null ? httpFactory(timeout) : EndpointSecurityValidator.CreateSafeHttpClient(timeout);
            using var resp = await http.PostAsJsonAsync($"{baseUrl}/api/chat", new { model = modelId, messages, stream = false }, cancellationToken).ConfigureAwait(false);
            sw.Stop();
            if (!resp.IsSuccessStatusCode)
            {
                return new AiGenerationResponse(false, request.RequestId, string.Empty, null, modelId, 0, 0, AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, AiErrorCategory.ProviderError, $"Ollama HTTP {(int)resp.StatusCode}", timeProvider.GetUtcNow().UtcDateTime);
            }

            using var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cancellationToken).ConfigureAwait(false);
            var root = doc!.RootElement;
            var text = root.GetProperty("message").GetProperty("content").GetString() ?? string.Empty;
            var done = !root.TryGetProperty("done", out var doneEl) || doneEl.ValueKind != JsonValueKind.False;
            var doneReason = root.TryGetProperty("done_reason", out var dr) && dr.ValueKind == JsonValueKind.String ? dr.GetString() : (done ? "stop" : "incomplete");
            var (completionStatus, incompleteReason) = AiCompletionStatusMapper.MapProviderFinishReason(
                doneReason, succeeded: true, AiErrorCategory.None, text, streamCompleted: done);
            var inTok = root.TryGetProperty("prompt_eval_count", out var p) ? p.GetInt32() : 0;
            var outTok = root.TryGetProperty("eval_count", out var e) ? e.GetInt32() : 0;

            return new AiGenerationResponse(true, request.RequestId, text, null, modelId, inTok, outTok,
                inTok > 0 || outTok > 0 ? AiUsageMeasurementKind.Measured : AiUsageMeasurementKind.Unavailable,
                0m, "Local Ollama execution (zero API cost).", sw.ElapsedMilliseconds, AiErrorCategory.None, null, timeProvider.GetUtcNow().UtcDateTime,
                completionStatus, doneReason, incompleteReason, request.MaxOutputTokens);
        }
        catch (HttpRequestException)
        {
            sw.Stop();
            return new AiGenerationResponse(false, request.RequestId, string.Empty, null, modelId, 0, 0, AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, AiErrorCategory.NetworkUnavailable,
                $"Local Ollama runtime is not reachable at {baseUrl}. Start Ollama (https://ollama.com), ensure a model is installed (e.g. 'ollama pull {modelId}'), and retry. Manual offline research remains available.",
                timeProvider.GetUtcNow().UtcDateTime);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            return new AiGenerationResponse(false, request.RequestId, string.Empty, null, modelId, 0, 0, AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, AiErrorCategory.Cancelled, "Local Ollama request cancelled.", timeProvider.GetUtcNow().UtcDateTime);
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            return new AiGenerationResponse(false, request.RequestId, string.Empty, null, modelId, 0, 0, AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, AiErrorCategory.Timeout, "Local Ollama request timed out. Consider a smaller local model or increasing timeout in Advanced Configuration.", timeProvider.GetUtcNow().UtcDateTime);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new AiGenerationResponse(false, request.RequestId, string.Empty, null, modelId, 0, 0, AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, AiErrorCategory.NetworkUnavailable, ex.Message, timeProvider.GetUtcNow().UtcDateTime);
        }
    }

    /// <summary>
    /// Incremental Ollama NDJSON streaming implementation (<c>stream: true</c>), preserving partial text
    /// on interruption and reading final <c>done</c>, <c>done_reason</c>, and token counts cleanly.
    /// </summary>
    public async Task<AiGenerationResponse> GenerateTextStreamingAsync(
        AiProviderProfileDto profile, string? credential, AiGenerationRequest request, TimeSpan timeout,
        Func<string, CancellationToken, Task>? onDelta, CancellationToken cancellationToken = default)
    {
        if (onDelta is null)
        {
            return await GenerateTextAsync(profile, credential, request, timeout, cancellationToken).ConfigureAwait(false);
        }

        var sw = Stopwatch.StartNew();
        var (okUrl, baseUrl, err) = EndpointSecurityValidator.ValidateBaseUrl(profile.BaseUrl, profile.AllowInsecureLocalHttp);
        if (!okUrl) return new AiGenerationResponse(false, request.RequestId, string.Empty, null, request.ModelId, 0, 0, AiUsageMeasurementKind.Unavailable, null, null, 0, AiErrorCategory.InvalidParameters, err, timeProvider.GetUtcNow().UtcDateTime);

        var modelId = request.ModelId ?? "llama3.1:8b";
        var accumulated = new System.Text.StringBuilder();
        var sawDone = false;
        string? doneReason = null;
        int inTok = 0, outTok = 0;

        try
        {
            using var http = httpFactory is not null ? httpFactory(timeout) : EndpointSecurityValidator.CreateSafeHttpClient(timeout);
            var payload = new
            {
                model = modelId,
                stream = true,
                messages = new object[]
                {
                    new { role = "system", content = request.SystemInstruction },
                    new { role = "user", content = request.UserPrompt }
                },
                options = new
                {
                    temperature = request.Temperature ?? 0.3f,
                    num_predict = request.MaxOutputTokens ?? 2048
                }
            };
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/chat") { Content = JsonContent.Create(payload) };
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                sw.Stop();
                return new AiGenerationResponse(false, request.RequestId, string.Empty, null, modelId, 0, 0, AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, AiErrorCategory.ProviderError, $"Ollama HTTP {(int)resp.StatusCode}", timeProvider.GetUtcNow().UtcDateTime);
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var reader = new StreamReader(stream);
            while (true)
            {
                var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("message", out var msg) && msg.TryGetProperty("content", out var mc) && mc.ValueKind == JsonValueKind.String)
                    {
                        var piece = mc.GetString();
                        if (!string.IsNullOrEmpty(piece))
                        {
                            accumulated.Append(piece);
                            await onDelta(piece, cancellationToken).ConfigureAwait(false);
                        }
                    }
                    if (root.TryGetProperty("done", out var dEl) && dEl.ValueKind == JsonValueKind.True)
                    {
                        sawDone = true;
                        if (root.TryGetProperty("done_reason", out var dr) && dr.ValueKind == JsonValueKind.String) doneReason = dr.GetString();
                        if (root.TryGetProperty("prompt_eval_count", out var p)) inTok = p.GetInt32();
                        if (root.TryGetProperty("eval_count", out var e)) outTok = e.GetInt32();
                        break;
                    }
                }
                catch (JsonException) { }
            }

            sw.Stop();
            var finalText = accumulated.ToString();
            doneReason ??= sawDone ? "stop" : "incomplete";
            var (completionStatus, incompleteReason) = AiCompletionStatusMapper.MapProviderFinishReason(
                doneReason, succeeded: true, AiErrorCategory.None, finalText, streamCompleted: sawDone);

            return new AiGenerationResponse(true, request.RequestId, finalText, null, modelId, inTok, outTok,
                inTok > 0 || outTok > 0 ? AiUsageMeasurementKind.Measured : AiUsageMeasurementKind.Unavailable,
                0m, "Local Ollama streaming execution (zero API cost).", sw.ElapsedMilliseconds, AiErrorCategory.None, null,
                timeProvider.GetUtcNow().UtcDateTime, completionStatus, doneReason, incompleteReason, request.MaxOutputTokens);
        }
        catch (Exception ex)
        {
            sw.Stop();
            var partial = accumulated.ToString();
            var isCancel = ex is OperationCanceledException && cancellationToken.IsCancellationRequested;
            return new AiGenerationResponse(
                !string.IsNullOrWhiteSpace(partial), request.RequestId, partial, null, modelId, inTok, outTok,
                AiUsageMeasurementKind.Unavailable, 0m, "Local Ollama stream interrupted.", sw.ElapsedMilliseconds,
                isCancel ? AiErrorCategory.Cancelled : AiErrorCategory.NetworkUnavailable, ex.Message,
                timeProvider.GetUtcNow().UtcDateTime,
                isCancel ? AiCompletionStatus.Cancelled : AiCompletionStatus.Interrupted, doneReason, ex.Message, request.MaxOutputTokens);
        }
    }

    public async Task<AiEmbeddingResponse> GenerateEmbeddingsAsync(
        AiProviderProfileDto profile, string? credential, AiEmbeddingRequest request, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var (okUrl, baseUrl, err) = EndpointSecurityValidator.ValidateBaseUrl(profile.BaseUrl, profile.AllowInsecureLocalHttp);
        if (!okUrl) return new AiEmbeddingResponse(false, request.RequestId, [], 0, null, request.ModelId, 0, AiUsageMeasurementKind.Unavailable, null, null, 0, AiErrorCategory.InvalidParameters, err, timeProvider.GetUtcNow().UtcDateTime);

        var modelId = request.ModelId ?? "nomic-embed-text";
        try
        {
            using var http = httpFactory is not null ? httpFactory(timeout) : EndpointSecurityValidator.CreateSafeHttpClient(timeout);
            using var resp = await http.PostAsJsonAsync($"{baseUrl}/api/embed", new { model = modelId, input = request.Inputs }, cancellationToken).ConfigureAwait(false);
            sw.Stop();
            if (!resp.IsSuccessStatusCode)
            {
                return new AiEmbeddingResponse(false, request.RequestId, [], 0, null, modelId, 0, AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, AiErrorCategory.ProviderError, $"Ollama /api/embed HTTP {(int)resp.StatusCode}", timeProvider.GetUtcNow().UtcDateTime);
            }

            using var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cancellationToken).ConfigureAwait(false);
            var vectors = doc!.RootElement.GetProperty("embeddings").EnumerateArray()
                .Select(arr => (ReadOnlyMemory<float>)arr.EnumerateArray().Select(x => x.GetSingle()).ToArray())
                .ToList();

            return new AiEmbeddingResponse(true, request.RequestId, vectors, vectors.Count > 0 ? vectors[0].Length : 0, null, modelId, 0,
                AiUsageMeasurementKind.Unavailable, 0m, "Local Ollama embeddings (zero API cost).", sw.ElapsedMilliseconds, AiErrorCategory.None, null, timeProvider.GetUtcNow().UtcDateTime);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new AiEmbeddingResponse(false, request.RequestId, [], 0, null, modelId, 0, AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, AiErrorCategory.NetworkUnavailable, ex.Message, timeProvider.GetUtcNow().UtcDateTime);
        }
    }
}

/// <summary>
/// Managed Skilite Cloud AI adapter delegating to existing server-authorized <see cref="ICloudAiGatewayClient"/>.
/// </summary>
public sealed class SkiliteCloudManagedAdapter(ICloudAiGatewayClient gatewayClient) : IAiProviderAdapter
{
    public AiAdapterKind AdapterKind => AiAdapterKind.SkiliteCloudManaged;

    public async Task<IReadOnlyList<AiModelDefinitionDto>> DiscoverModelsAsync(
        AiProviderProfileDto profile, string? credential, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(credential)) return [];
        var models = await gatewayClient.GetManagedModelsAsync(credential, cancellationToken).ConfigureAwait(false);
        return models.Select(m => new AiModelDefinitionDto(
            Guid.NewGuid(), profile.Id, m.ModelId, m.ModelId, false, CapabilitiesKnown: true,
            SupportsTextGeneration: m.Capability == AiModelCapability.TextGeneration,
            SupportsEmbeddings: m.Capability == AiModelCapability.Embedding,
            SupportsStreaming: false, SupportsImageInput: false,
            SupportsStructuredOutput: m.Capability == AiModelCapability.TextGeneration,
            SupportsToolCalling: false, null, null, m.DefaultEmbeddingDimensions)).ToList();
    }

    public Task<AiGenerationResponse> GenerateTextAsync(
        AiProviderProfileDto profile, string? credential, AiGenerationRequest request, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(credential))
        {
            return Task.FromResult(new AiGenerationResponse(false, request.RequestId, string.Empty, null, request.ModelId, 0, 0, AiUsageMeasurementKind.Unavailable, null, null, 0, AiErrorCategory.NotConfigured, "Connect Skilite Cloud in Settings before using Managed Cloud AI.", DateTime.UtcNow));
        }
        if (request.ImageAttachments is { Count: > 0 })
        {
            return Task.FromResult(new AiGenerationResponse(false, request.RequestId, string.Empty, null, request.ModelId, 0, 0, AiUsageMeasurementKind.Unavailable, null, null, 0, AiErrorCategory.InvalidParameters,
                "Managed Skilite Cloud AI does not currently support image attachments. Select a vision-capable personal or local provider (OpenAI, Gemini, Anthropic, or Ollama vision), provide a manual image description, or insert the figure without AI analysis.",
                DateTime.UtcNow));
        }
        return gatewayClient.GenerateTextAsync(credential, request, timeout, cancellationToken);
    }

    public Task<AiEmbeddingResponse> GenerateEmbeddingsAsync(
        AiProviderProfileDto profile, string? credential, AiEmbeddingRequest request, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(credential))
        {
            return Task.FromResult(new AiEmbeddingResponse(false, request.RequestId, [], 0, null, request.ModelId, 0, AiUsageMeasurementKind.Unavailable, null, null, 0, AiErrorCategory.NotConfigured, "Connect Skilite Cloud in Settings before using Managed Cloud AI.", DateTime.UtcNow));
        }
        return gatewayClient.GenerateEmbeddingsAsync(credential, request, timeout, cancellationToken);
    }
}
