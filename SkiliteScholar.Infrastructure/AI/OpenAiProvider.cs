using System.ClientModel;
using System.Diagnostics;
using System.Net.Http;
using Microsoft.Extensions.Logging;
using OpenAI;
using OpenAI.Chat;
using OpenAI.Embeddings;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Domain.AI;

namespace SkiliteScholar.Infrastructure.AI;

/// <summary>
/// Official OpenAI .NET SDK (2.x) implementation of <see cref="IAiProvider"/>.
/// Keeps all vendor SDK types strictly inside the Infrastructure layer, applies bounded retries
/// only on transient errors (never on invalid credentials or quota failures), and never logs
/// API keys, prompts, or generated text.
/// </summary>
public sealed class OpenAiProvider(
    TimeProvider timeProvider,
    ILogger<OpenAiProvider> logger) : IAiProvider
{
    private const int MaxTransientRetries = 2;

    public AiProviderKind ProviderKind => AiProviderKind.OpenAi;
    public string ProviderKey => "openai";

    public async Task<IReadOnlyList<AiModelDescriptor>> ListModelsAsync(
        string apiKey,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        using var timeoutCts = CreateLinkedTimeoutCts(timeout, cancellationToken);
        var client = new OpenAIClient(new ApiKeyCredential(apiKey));
        var modelClient = client.GetOpenAIModelClient();

        var result = await modelClient.GetModelsAsync(timeoutCts.Token).ConfigureAwait(false);
        var models = new List<AiModelDescriptor>();

        foreach (var m in result.Value)
        {
            if (string.IsNullOrWhiteSpace(m.Id)) continue;
            var cap = ClassifyModel(m.Id);
            if (cap == AiModelCapability.Other) continue;

            int? dims = m.Id.StartsWith("text-embedding-3-small", StringComparison.OrdinalIgnoreCase) ? 1536
                : m.Id.StartsWith("text-embedding-3-large", StringComparison.OrdinalIgnoreCase) ? 3072
                : null;

            models.Add(new AiModelDescriptor(m.Id, cap, m.OwnedBy, dims));
        }

        return models
            .OrderBy(m => m.Capability)
            .ThenBy(m => m.ModelId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<AiGenerationResponse> GenerateTextAsync(
        string apiKey,
        AiGenerationRequest request,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var modelId = string.IsNullOrWhiteSpace(request.ModelId)
            ? AiProviderConfiguration.DefaultGenerationModel
            : request.ModelId.Trim();

        var sw = Stopwatch.StartNew();
        for (var attempt = 0; attempt <= MaxTransientRetries; attempt++)
        {
            using var timeoutCts = CreateLinkedTimeoutCts(timeout, cancellationToken);
            try
            {
                var client = new OpenAIClient(new ApiKeyCredential(apiKey));
                var chatClient = client.GetChatClient(modelId);

                var messages = new List<ChatMessage>();
                if (!string.IsNullOrWhiteSpace(request.SystemInstruction))
                {
                    messages.Add(new SystemChatMessage(request.SystemInstruction));
                }
                messages.Add(new UserChatMessage(request.UserPrompt));

                var options = new ChatCompletionOptions();
                if (request.MaxOutputTokens.HasValue && request.MaxOutputTokens.Value > 0)
                {
                    options.MaxOutputTokenCount = request.MaxOutputTokens.Value;
                }
                if (request.Temperature.HasValue)
                {
                    options.Temperature = request.Temperature.Value;
                }
                if (request.ExpectJsonObject)
                {
                    options.ResponseFormat = ChatResponseFormat.CreateJsonObjectFormat();
                }

                var result = await chatClient.CompleteChatAsync(messages, options, timeoutCts.Token).ConfigureAwait(false);
                var completion = result.Value;
                sw.Stop();

                var text = completion.Content.Count > 0 ? completion.Content[0].Text ?? string.Empty : string.Empty;
                var finishReasonRaw = completion.FinishReason switch
                {
                    ChatFinishReason.Stop => "stop",
                    ChatFinishReason.Length => "length",
                    ChatFinishReason.ContentFilter => "content_filter",
                    ChatFinishReason.ToolCalls => "tool_calls",
                    ChatFinishReason.FunctionCall => "function_call",
                    _ => completion.FinishReason.ToString()
                };
                var (completionStatus, incompleteReason) = AiCompletionStatusMapper.MapProviderFinishReason(
                    finishReasonRaw, succeeded: true, AiErrorCategory.None, text);
                var inputTokens = completion.Usage?.InputTokenCount ?? 0;
                var outputTokens = completion.Usage?.OutputTokenCount ?? 0;
                var measurement = completion.Usage is not null ? AiUsageMeasurementKind.Measured : AiUsageMeasurementKind.Unavailable;
                var returnedModel = string.IsNullOrWhiteSpace(completion.Model) ? modelId : completion.Model;
                var (cost, pricingNote) = AiPricingCatalog.EstimateCost(returnedModel, inputTokens, outputTokens, 0);

                return new AiGenerationResponse(
                    Succeeded: true,
                    RequestId: request.RequestId,
                    Content: text,
                    ProviderRequestId: completion.Id,
                    ReturnedModelId: returnedModel,
                    InputTokens: inputTokens,
                    OutputTokens: outputTokens,
                    MeasurementKind: measurement,
                    EstimatedCostUsd: cost,
                    PricingNote: pricingNote,
                    DurationMs: sw.ElapsedMilliseconds,
                    ErrorCategory: AiErrorCategory.None,
                    ErrorMessage: null,
                    CompletedUtc: timeProvider.GetUtcNow().UtcDateTime,
                    CompletionStatus: completionStatus,
                    FinishReason: finishReasonRaw,
                    IncompleteReason: incompleteReason,
                    ConfiguredMaxOutputTokens: request.MaxOutputTokens);
            }
            catch (Exception ex)
            {
                var (cat, msg, retryable) = ClassifyException(ex, cancellationToken);
                if (retryable && attempt < MaxTransientRetries)
                {
                    logger.LogWarning("Transient OpenAI generation failure ({Category}), retrying attempt {Attempt}", cat, attempt + 1);
                    await Task.Delay(TimeSpan.FromMilliseconds(500 * (attempt + 1)), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                sw.Stop();
                logger.LogWarning("OpenAI generation failed with {Category} (model: {Model}, elapsed: {ElapsedMs}ms)", cat, modelId, sw.ElapsedMilliseconds);
                var (errStatus, errIncomplete) = AiCompletionStatusMapper.MapProviderFinishReason(null, false, cat, null);
                return new AiGenerationResponse(
                    Succeeded: false,
                    RequestId: request.RequestId,
                    Content: string.Empty,
                    ProviderRequestId: null,
                    ReturnedModelId: null,
                    InputTokens: 0,
                    OutputTokens: 0,
                    MeasurementKind: AiUsageMeasurementKind.Unavailable,
                    EstimatedCostUsd: null,
                    PricingNote: null,
                    DurationMs: sw.ElapsedMilliseconds,
                    ErrorCategory: cat,
                    ErrorMessage: msg,
                    CompletedUtc: timeProvider.GetUtcNow().UtcDateTime,
                    CompletionStatus: errStatus,
                    FinishReason: null,
                    IncompleteReason: errIncomplete,
                    ConfiguredMaxOutputTokens: request.MaxOutputTokens);
            }
        }

        sw.Stop();
        return new AiGenerationResponse(false, request.RequestId, string.Empty, null, null, 0, 0,
            AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds,
            AiErrorCategory.ProviderError, "OpenAI request failed after retries.", timeProvider.GetUtcNow().UtcDateTime);
    }

    public async Task<AiEmbeddingResponse> GenerateEmbeddingsAsync(
        string apiKey,
        AiEmbeddingRequest request,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var modelId = string.IsNullOrWhiteSpace(request.ModelId)
            ? AiProviderConfiguration.DefaultEmbeddingModel
            : request.ModelId.Trim();

        var sw = Stopwatch.StartNew();
        for (var attempt = 0; attempt <= MaxTransientRetries; attempt++)
        {
            using var timeoutCts = CreateLinkedTimeoutCts(timeout, cancellationToken);
            try
            {
                var client = new OpenAIClient(new ApiKeyCredential(apiKey));
                var embClient = client.GetEmbeddingClient(modelId);

                var options = new EmbeddingGenerationOptions();
                if (request.Dimensions.HasValue && request.Dimensions.Value > 0)
                {
                    options.Dimensions = request.Dimensions.Value;
                }

                var result = await embClient.GenerateEmbeddingsAsync(request.Inputs, options, timeoutCts.Token).ConfigureAwait(false);
                var collection = result.Value;
                sw.Stop();

                var vectors = collection
                    .OrderBy(e => e.Index)
                    .Select(e => e.ToFloats())
                    .ToList();

                var dims = vectors.Count > 0 ? vectors[0].Length : (request.Dimensions ?? 0);
                var tokens = collection.Usage?.InputTokenCount ?? 0;
                var measurement = collection.Usage is not null ? AiUsageMeasurementKind.Measured : AiUsageMeasurementKind.Unavailable;
                var returnedModel = string.IsNullOrWhiteSpace(collection.Model) ? modelId : collection.Model;
                var (cost, pricingNote) = AiPricingCatalog.EstimateCost(returnedModel, 0, 0, tokens);

                return new AiEmbeddingResponse(
                    Succeeded: true,
                    RequestId: request.RequestId,
                    Embeddings: vectors,
                    Dimensions: dims,
                    ProviderRequestId: null,
                    ReturnedModelId: returnedModel,
                    EmbeddingTokens: tokens,
                    MeasurementKind: measurement,
                    EstimatedCostUsd: cost,
                    PricingNote: pricingNote,
                    DurationMs: sw.ElapsedMilliseconds,
                    ErrorCategory: AiErrorCategory.None,
                    ErrorMessage: null,
                    CompletedUtc: timeProvider.GetUtcNow().UtcDateTime);
            }
            catch (Exception ex)
            {
                var (cat, msg, retryable) = ClassifyException(ex, cancellationToken);
                if (retryable && attempt < MaxTransientRetries)
                {
                    logger.LogWarning("Transient OpenAI embedding failure ({Category}), retrying attempt {Attempt}", cat, attempt + 1);
                    await Task.Delay(TimeSpan.FromMilliseconds(500 * (attempt + 1)), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                sw.Stop();
                logger.LogWarning("OpenAI embedding failed with {Category} (model: {Model}, elapsed: {ElapsedMs}ms)", cat, modelId, sw.ElapsedMilliseconds);
                return new AiEmbeddingResponse(
                    Succeeded: false,
                    RequestId: request.RequestId,
                    Embeddings: [],
                    Dimensions: 0,
                    ProviderRequestId: null,
                    ReturnedModelId: null,
                    EmbeddingTokens: 0,
                    MeasurementKind: AiUsageMeasurementKind.Unavailable,
                    EstimatedCostUsd: null,
                    PricingNote: null,
                    DurationMs: sw.ElapsedMilliseconds,
                    ErrorCategory: cat,
                    ErrorMessage: msg,
                    CompletedUtc: timeProvider.GetUtcNow().UtcDateTime);
            }
        }

        sw.Stop();
        return new AiEmbeddingResponse(false, request.RequestId, [], 0, null, null, 0,
            AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds,
            AiErrorCategory.ProviderError, "OpenAI embedding request failed after retries.", timeProvider.GetUtcNow().UtcDateTime);
    }

    public static AiModelCapability ClassifyModel(string modelId)
    {
        if (modelId.Contains("embedding", StringComparison.OrdinalIgnoreCase))
        {
            return AiModelCapability.Embedding;
        }

        if (modelId.StartsWith("gpt-", StringComparison.OrdinalIgnoreCase)
            || modelId.StartsWith("o1", StringComparison.OrdinalIgnoreCase)
            || modelId.StartsWith("o3", StringComparison.OrdinalIgnoreCase)
            || modelId.StartsWith("o4", StringComparison.OrdinalIgnoreCase)
            || modelId.StartsWith("chatgpt-", StringComparison.OrdinalIgnoreCase))
        {
            // Exclude realtime, audio, tts, transcribe, image, and moderation specialized variants from text generation.
            if (modelId.Contains("audio", StringComparison.OrdinalIgnoreCase)
                || modelId.Contains("realtime", StringComparison.OrdinalIgnoreCase)
                || modelId.Contains("tts", StringComparison.OrdinalIgnoreCase)
                || modelId.Contains("transcribe", StringComparison.OrdinalIgnoreCase)
                || modelId.Contains("image", StringComparison.OrdinalIgnoreCase)
                || modelId.Contains("whisper", StringComparison.OrdinalIgnoreCase))
            {
                return AiModelCapability.Other;
            }

            return AiModelCapability.TextGeneration;
        }

        return AiModelCapability.Other;
    }

    public static (AiErrorCategory Category, string Message, bool Retryable) ClassifyException(
        Exception ex,
        CancellationToken callerToken)
    {
        if (ex is OperationCanceledException)
        {
            return callerToken.IsCancellationRequested
                ? (AiErrorCategory.Cancelled, "The AI request was cancelled.", false)
                : (AiErrorCategory.Timeout, "The AI request timed out before the provider responded. You can increase the timeout in Settings.", false);
        }

        if (ex is ClientResultException cre)
        {
            var body = cre.Message ?? string.Empty;
            return cre.Status switch
            {
                401 => (AiErrorCategory.AuthenticationFailed, "Authentication failed. Check that your OpenAI API key is valid and active.", false),
                403 => (AiErrorCategory.InsufficientAccess, "Your OpenAI account does not have permission to access this model or operation.", false),
                404 => (AiErrorCategory.ModelUnavailable, "The selected model was not found or is unavailable for your OpenAI account.", false),
                400 => (AiErrorCategory.InvalidParameters, "The provider rejected the request parameters for this model.", false),
                429 when body.Contains("insufficient_quota", StringComparison.OrdinalIgnoreCase)
                    => (AiErrorCategory.InsufficientQuota, "Your OpenAI account has insufficient quota or billing credits. Check your OpenAI billing dashboard.", false),
                429 => (AiErrorCategory.RateLimited, "Rate limit reached on OpenAI. Wait briefly and try again.", true),
                >= 500 and < 600 => (AiErrorCategory.ProviderError, $"OpenAI returned a temporary server error (HTTP {cre.Status}).", true),
                _ => (AiErrorCategory.ProviderError, $"OpenAI request failed (HTTP {cre.Status}).", false)
            };
        }

        if (ex is HttpRequestException)
        {
            return (AiErrorCategory.NetworkUnavailable, "Could not reach the OpenAI API. Check your internet connection or firewall settings.", true);
        }

        return (AiErrorCategory.ProviderError, "An unexpected error occurred while communicating with OpenAI.", false);
    }

    private static CancellationTokenSource CreateLinkedTimeoutCts(TimeSpan timeout, CancellationToken callerToken)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(callerToken);
        cts.CancelAfter(timeout);
        return cts;
    }
}
