using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Infrastructure.AI.Adapters;

namespace SkiliteScholar.Infrastructure.AI;

/// <summary>
/// OpenAI native image generation adapter (POST /images/generations).
/// Strictly separated from vision input and Mermaid diagram generation.
/// </summary>
public sealed class OpenAiImageGenerationAdapter(
    TimeProvider timeProvider,
    Func<TimeSpan, HttpClient>? httpFactory = null) : IAiImageGenerationAdapter
{
    public AiAdapterKind AdapterKind => AiAdapterKind.OpenAiNative;
    public bool SupportsNativeImageGeneration => true;

    public async Task<AiImageGenerationResult> GenerateImageAsync(
        AiProviderProfileDto profile,
        string? credential,
        string modelId,
        AiImageGenerationRequest request,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var (okUrl, baseUrl, err) = EndpointSecurityValidator.ValidateBaseUrl(profile.BaseUrl, profile.AllowInsecureLocalHttp);
        if (!okUrl) return Fail(modelId, profile.ProviderDisplayName, utcNow, AiErrorCategory.InvalidParameters, err ?? "Invalid endpoint URL.");

        try
        {
            using var http = httpFactory is not null ? httpFactory(timeout) : EndpointSecurityValidator.CreateSafeHttpClient(timeout);
            var body = new Dictionary<string, object?>
            {
                ["model"] = modelId,
                ["prompt"] = request.Prompt,
                ["n"] = 1,
                ["size"] = string.IsNullOrWhiteSpace(request.Size) ? "1024x1024" : request.Size,
                ["response_format"] = "b64_json"
            };
            using var httpReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/images/generations")
            {
                Content = JsonContent.Create(body)
            };
            if (!string.IsNullOrWhiteSpace(credential))
                httpReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential.Trim());

            using var resp = await http.SendAsync(httpReq, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return Fail(modelId, profile.ProviderDisplayName, utcNow,
                    (int)resp.StatusCode == 400 ? AiErrorCategory.InvalidParameters : AiErrorCategory.ProviderError,
                    $"OpenAI image generation returned HTTP {(int)resp.StatusCode} for model \"{modelId}\".");
            }

            using var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cancellationToken).ConfigureAwait(false);
            var b64 = doc?.RootElement.TryGetProperty("data", out var data) == true &&
                      data.ValueKind == JsonValueKind.Array && data.GetArrayLength() > 0 &&
                      data[0].TryGetProperty("b64_json", out var b64El)
                ? b64El.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(b64))
            {
                return Fail(modelId, profile.ProviderDisplayName, utcNow, AiErrorCategory.InvalidResponse,
                    "Provider did not return image data (b64_json).");
            }

            var bytes = Convert.FromBase64String(b64);
            return new AiImageGenerationResult(
                true, null, "image/png", bytes, profile.ProviderDisplayName, modelId, utcNow,
                IsAiGeneratedIllustration: true,
                AcademicIntegrityNotice: "Proposed AI-generated illustration — review before inclusion; never represent as empirical evidence or an observed screenshot.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Fail(modelId, profile.ProviderDisplayName, utcNow, AiErrorCategory.Cancelled, "Image generation cancelled.");
        }
        catch (Exception ex)
        {
            return Fail(modelId, profile.ProviderDisplayName, utcNow, AiErrorCategory.NetworkUnavailable, ex.Message);
        }
    }

    private static AiImageGenerationResult Fail(string modelId, string provider, DateTime utcNow, AiErrorCategory cat, string msg) =>
        new(false, null, null, null, provider, modelId, utcNow, true,
            "Proposed AI-generated illustration — not generated.", cat, msg);
}

/// <summary>
/// Google Gemini / Imagen native image generation adapter.
/// Uses :predict for Imagen models and :generateContent with responseModalities=["IMAGE"] for Gemini Image models.
/// </summary>
public sealed class GeminiImageGenerationAdapter(
    TimeProvider timeProvider,
    Func<TimeSpan, HttpClient>? httpFactory = null) : IAiImageGenerationAdapter
{
    public AiAdapterKind AdapterKind => AiAdapterKind.GeminiNative;
    public bool SupportsNativeImageGeneration => true;

    public async Task<AiImageGenerationResult> GenerateImageAsync(
        AiProviderProfileDto profile,
        string? credential,
        string modelId,
        AiImageGenerationRequest request,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var (okUrl, baseUrl, err) = EndpointSecurityValidator.ValidateBaseUrl(profile.BaseUrl, profile.AllowInsecureLocalHttp);
        if (!okUrl) return Fail(modelId, profile.ProviderDisplayName, utcNow, AiErrorCategory.InvalidParameters, err ?? "Invalid endpoint URL.");

        var cleanModel = modelId.StartsWith("models/", StringComparison.OrdinalIgnoreCase) ? modelId["models/".Length..] : modelId;
        var isImagen = cleanModel.StartsWith("imagen-", StringComparison.OrdinalIgnoreCase);

        try
        {
            using var http = httpFactory is not null ? httpFactory(timeout) : EndpointSecurityValidator.CreateSafeHttpClient(timeout);
            var endpoint = isImagen
                ? $"{baseUrl}/models/{Uri.EscapeDataString(cleanModel)}:predict"
                : $"{baseUrl}/models/{Uri.EscapeDataString(cleanModel)}:generateContent";

            object payload = isImagen
                ? new { instances = new[] { new { prompt = request.Prompt } }, parameters = new { sampleCount = 1 } }
                : new
                {
                    contents = new[] { new { role = "user", parts = new[] { new { text = request.Prompt } } } },
                    generationConfig = new { responseModalities = new[] { "IMAGE" } }
                };

            using var httpReq = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = JsonContent.Create(payload) };
            if (!string.IsNullOrWhiteSpace(credential))
                httpReq.Headers.TryAddWithoutValidation("x-goog-api-key", credential.Trim());

            using var resp = await http.SendAsync(httpReq, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return Fail(cleanModel, profile.ProviderDisplayName, utcNow,
                    (int)resp.StatusCode == 400 ? AiErrorCategory.InvalidParameters : AiErrorCategory.ProviderError,
                    $"Gemini image generation returned HTTP {(int)resp.StatusCode} for model \"{cleanModel}\".");
            }

            using var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cancellationToken).ConfigureAwait(false);
            string? b64 = null;
            var mime = "image/png";

            if (isImagen && doc?.RootElement.TryGetProperty("predictions", out var preds) == true &&
                preds.ValueKind == JsonValueKind.Array && preds.GetArrayLength() > 0)
            {
                if (preds[0].TryGetProperty("bytesBase64Encoded", out var b)) b64 = b.GetString();
                if (preds[0].TryGetProperty("mimeType", out var m) && !string.IsNullOrWhiteSpace(m.GetString())) mime = m.GetString()!;
            }
            else if (doc?.RootElement.TryGetProperty("candidates", out var cands) == true &&
                     cands.ValueKind == JsonValueKind.Array && cands.GetArrayLength() > 0 &&
                     cands[0].TryGetProperty("content", out var content) &&
                     content.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
            {
                foreach (var part in parts.EnumerateArray())
                {
                    if (part.TryGetProperty("inlineData", out var inline) && inline.TryGetProperty("data", out var d))
                    {
                        b64 = d.GetString();
                        if (inline.TryGetProperty("mimeType", out var m) && !string.IsNullOrWhiteSpace(m.GetString())) mime = m.GetString()!;
                        break;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(b64))
            {
                return Fail(cleanModel, profile.ProviderDisplayName, utcNow, AiErrorCategory.InvalidResponse,
                    "Gemini image endpoint did not return inline image data.");
            }

            var bytes = Convert.FromBase64String(b64);
            return new AiImageGenerationResult(
                true, null, mime, bytes, profile.ProviderDisplayName, cleanModel, utcNow,
                IsAiGeneratedIllustration: true,
                AcademicIntegrityNotice: "Proposed AI-generated illustration — review before inclusion; never represent as empirical evidence or an observed screenshot.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Fail(cleanModel, profile.ProviderDisplayName, utcNow, AiErrorCategory.Cancelled, "Image generation cancelled.");
        }
        catch (Exception ex)
        {
            return Fail(cleanModel, profile.ProviderDisplayName, utcNow, AiErrorCategory.NetworkUnavailable, ex.Message);
        }
    }

    private static AiImageGenerationResult Fail(string modelId, string provider, DateTime utcNow, AiErrorCategory cat, string msg) =>
        new(false, null, null, null, provider, modelId, utcNow, true,
            "Proposed AI-generated illustration — not generated.", cat, msg);
}

/// <summary>
/// Authoritative native image-generation orchestrator with strict capability separation,
/// consent enforcement, workspace-owned file persistence, provenance, and usage accounting.
/// </summary>
public sealed class AiImageGenerationService(
    ICurrentUserContext currentUser,
    IAiModelRoutingService routingService,
    IAiProviderProfileService profileService,
    IEnumerable<IAiImageGenerationAdapter> adapters,
    IWorkspaceStorageService workspaceStorage,
    IAiUsageService usageService,
    TimeProvider timeProvider,
    ILogger<AiImageGenerationService> logger) : IAiImageGenerationService
{
    public async Task<AiImageGenerationResult> GenerateIllustrationAsync(
        AiImageGenerationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue || currentUser.ResearcherId.Value != request.ResearcherId)
        {
            return Fail(utcNow, AiErrorCategory.UnauthorizedSession, "An authenticated researcher session matching the workspace owner is required.");
        }

        if (string.IsNullOrWhiteSpace(request.Prompt))
        {
            return Fail(utcNow, AiErrorCategory.InvalidParameters, "An illustration description prompt is required.");
        }

        if (!request.ResearcherAuthorizedExternalTransmission)
        {
            return Fail(utcNow, AiErrorCategory.InvalidParameters, "Explicit researcher authorization is required before transmitting an image generation prompt to an external AI provider.");
        }

        AiProviderProfileDto? profile;
        string? modelId;
        if (request.ProviderProfileIdOverride.HasValue)
        {
            profile = await profileService.GetByIdAsync(request.ProviderProfileIdOverride.Value, cancellationToken).ConfigureAwait(false);
            modelId = request.ModelIdOverride?.Trim()
                ?? (profile is null ? null : AiModelRecommendationPolicy.FilterNativeImageGenerationModels(profile.AdapterKind, profile.Models).FirstOrDefault()?.ModelId);
        }
        else
        {
            var route = await routingService.ResolveEffectiveRouteAsync(AiTaskRole.ImageGeneration, request.WorkspaceId, cancellationToken).ConfigureAwait(false);
            profile = route?.Profile;
            modelId = string.IsNullOrWhiteSpace(request.ModelIdOverride) ? route?.ModelId : request.ModelIdOverride.Trim();
        }

        if (profile is null || string.IsNullOrWhiteSpace(modelId))
        {
            return Fail(utcNow, AiErrorCategory.NotConfigured,
                "No native image-generation model is configured. Open AI Providers -> Independent Task Routing -> Visual Intelligence -> Image Generation to assign a compatible model.");
        }

        if (!AiModelRecommendationPolicy.SupportsNativeImageGeneration(profile.AdapterKind, modelId))
        {
            return Fail(utcNow, AiErrorCategory.InvalidParameters,
                $"Model \"{modelId}\" does not support native image generation. Vision or text-only models cannot generate raster images.");
        }

        var adapter = adapters.FirstOrDefault(a => a.AdapterKind == profile.AdapterKind && a.SupportsNativeImageGeneration);
        if (adapter is null)
        {
            return Fail(utcNow, AiErrorCategory.InvalidParameters,
                $"Provider \"{profile.ProviderDisplayName}\" does not currently support native image generation in Skilite Scholar.");
        }

        var credential = await profileService.TryReadProfileCredentialAsync(request.ResearcherId, profile.Id, profile.AdapterKind, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(credential))
        {
            return Fail(utcNow, AiErrorCategory.NotConfigured, $"No API key saved for \"{profile.ConnectionName}\".");
        }

        var timeout = TimeSpan.FromSeconds(Math.Clamp(profile.TimeoutSeconds, 15, 180));
        var result = await adapter.GenerateImageAsync(profile, credential, modelId, request, timeout, cancellationToken).ConfigureAwait(false);

        string? relativePath = null;
        if (result.Succeeded && result.ImageBytes is { Length: > 0 })
        {
            var ext = string.Equals(result.MimeType, "image/jpeg", StringComparison.OrdinalIgnoreCase) ? ".jpg" : ".png";
            var root = workspaceStorage.GetWorkspaceRootPath(request.ResearcherId, request.WorkspaceId);
            var folder = Path.Combine(root, "visuals", "generated");
            Directory.CreateDirectory(folder);
            var fileName = $"illustration_{utcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}"[..36] + ext;
            var fullPath = Path.Combine(folder, fileName);
            await File.WriteAllBytesAsync(fullPath, result.ImageBytes, cancellationToken).ConfigureAwait(false);
            relativePath = Path.Combine("visuals", "generated", fileName).Replace('\\', '/');
        }

        var mappedKind = profile.AdapterKind switch
        {
            AiAdapterKind.GeminiNative => AiProviderKind.GoogleGemini,
            AiAdapterKind.AnthropicNative => AiProviderKind.AnthropicClaude,
            AiAdapterKind.OllamaLocal => AiProviderKind.Ollama,
            AiAdapterKind.SkiliteCloudManaged => AiProviderKind.SkiliteCloud,
            _ => AiProviderKind.OpenAi
        };

        await usageService.RecordUsageAsync(new AiUsageRecord
        {
            Id = Guid.NewGuid(),
            ResearcherId = request.ResearcherId,
            WorkspaceId = request.WorkspaceId,
            RequestId = Guid.NewGuid(),
            ProviderKind = mappedKind,
            OperationType = AiOperationType.ImageGeneration,
            RequestedModelId = modelId,
            ReturnedModelId = result.ModelId ?? modelId,
            MeasurementKind = AiUsageMeasurementKind.Measured,
            Succeeded = result.Succeeded,
            ErrorCategory = result.ErrorCategory,
            ErrorSummary = result.ErrorMessage,
            CreatedUtc = utcNow
        }, cancellationToken).ConfigureAwait(false);

        logger.LogInformation("Native image generation completed: Succeeded={Succeeded}, Provider={Provider}, Model={Model}",
            result.Succeeded, profile.ProviderDisplayName, modelId);

        return result with { AssetRelativePath = relativePath };
    }

    private static AiImageGenerationResult Fail(DateTime utcNow, AiErrorCategory cat, string msg) =>
        new(false, null, null, null, null, null, utcNow, true,
            "Proposed AI-generated illustration — not generated.", cat, msg);
}
