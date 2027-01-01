using SkiliteScholar.Domain.AI;

namespace SkiliteScholar.Application.AI;

/// <summary>
/// Explicit compatibility tier for general academic text-generation models.
/// Prevents unverified experimental/preview models or non-text models from being
/// advertised as confirmed compatible defaults.
/// </summary>
public enum AiModelCompatibilityTier
{
    ConfirmedCompatible = 0,
    RequiresVerification = 1,
    Unsupported = 2
}

/// <summary>
/// Traceable provenance of a model catalogue entry.
/// Development fixtures are strictly confined to test assemblies and never appear here.
/// </summary>
public enum AiModelProvenance
{
    LiveProviderDiscovery = 0,
    OfficialPresetMetadata = 1,
    ManualConfiguration = 2
}

/// <summary>
/// Provider-aware model capability classification, compatibility gating, ranking, and recommended defaults.
/// Ensures general text-generation selectors only advertise confirmed compatible models with established
/// system/developer instruction contracts, and strictly separates native image generation from vision input.
/// </summary>
public static class AiModelRecommendationPolicy
{
    public sealed record RecommendedProviderDefaults(
        int TimeoutSeconds,
        int MaxRequestTokens,
        int MaxConcurrentRequests,
        int? DailyRequestLimit,
        decimal? MonthlyEstimatedSpendLimitUsd,
        bool EnforceLocalLimits);

    public static RecommendedProviderDefaults GetRecommendedDefaults(AiAdapterKind adapterKind) => adapterKind switch
    {
        AiAdapterKind.OllamaLocal => new RecommendedProviderDefaults(120, 8192, 1, null, null, false),
        AiAdapterKind.GeminiNative => new RecommendedProviderDefaults(90, 8192, 2, 250, 25m, true),
        AiAdapterKind.AnthropicNative => new RecommendedProviderDefaults(90, 8192, 2, 200, 25m, true),
        AiAdapterKind.SkiliteCloudManaged => new RecommendedProviderDefaults(90, 4096, 2, null, null, false),
        _ => new RecommendedProviderDefaults(60, 8192, 2, 200, 25m, true)
    };

    /// <summary>
    /// Returns true if the model is confirmed to support native raster image output
    /// (distinct from vision/image input and distinct from Mermaid text diagram generation).
    /// </summary>
    public static bool SupportsNativeImageGeneration(AiAdapterKind adapterKind, AiModelDefinitionDto model)
    {
        if (model is null || string.IsNullOrWhiteSpace(model.ModelId)) return false;
        return SupportsNativeImageGeneration(adapterKind, model.ModelId);
    }

    public static bool SupportsNativeImageGeneration(AiAdapterKind adapterKind, string modelId)
    {
        var id = NormalizeModelId(modelId);
        if (string.IsNullOrWhiteSpace(id)) return false;

        if (id.StartsWith("gpt-image-", StringComparison.Ordinal) ||
            id.StartsWith("dall-e-", StringComparison.Ordinal) ||
            id.StartsWith("imagen-", StringComparison.Ordinal) ||
            id.Contains("image-generation", StringComparison.Ordinal) ||
            id.Contains("-image", StringComparison.Ordinal) ||
            id.Contains("nano-banana", StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// Returns false for models known not to support privileged system/developer instructions
    /// (e.g. Gemma open-weight endpoints, antigravity preview endpoints, AQA).
    /// </summary>
    public static bool SupportsSystemInstructions(AiAdapterKind adapterKind, string modelId)
    {
        var id = NormalizeModelId(modelId);
        if (string.IsNullOrWhiteSpace(id)) return false;

        if (adapterKind == AiAdapterKind.GeminiNative)
        {
            if (id.StartsWith("gemma", StringComparison.Ordinal) ||
                id.StartsWith("antigravity", StringComparison.Ordinal) ||
                id.Equals("aqa", StringComparison.Ordinal) ||
                id.StartsWith("aqa-", StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Classifies whether a model is confirmed compatible for general academic text generation,
    /// requires verification (experimental/preview/unknown), or is unsupported (image-only, embedding-only, audio/video).
    /// </summary>
    public static AiModelCompatibilityTier ClassifyGeneralGenerationCompatibility(
        AiAdapterKind adapterKind,
        string? providerPresetId,
        AiModelDefinitionDto model)
    {
        if (model is null || string.IsNullOrWhiteSpace(model.ModelId))
            return AiModelCompatibilityTier.Unsupported;

        var id = NormalizeModelId(model.ModelId);

        if (IsNonAcademicGenerationModel(id) || SupportsNativeImageGeneration(adapterKind, id))
            return AiModelCompatibilityTier.Unsupported;

        if (model.CapabilitiesKnown && !model.SupportsTextGeneration)
            return AiModelCompatibilityTier.Unsupported;

        if (!SupportsSystemInstructions(adapterKind, id))
            return AiModelCompatibilityTier.RequiresVerification;

        if (!model.CapabilitiesKnown)
            return AiModelCompatibilityTier.RequiresVerification;

        if (adapterKind == AiAdapterKind.GeminiNative)
        {
            // Experimental / unverified Gemini preview codenames discovered from live v1beta/models
            // must not be advertised as confirmed compatible general defaults until verified.
            if (id.StartsWith("antigravity", StringComparison.Ordinal) ||
                id.StartsWith("gemini-4-", StringComparison.Ordinal) ||
                id.Contains("helium", StringComparison.Ordinal) ||
                id.Contains("omni", StringComparison.Ordinal) ||
                id.Contains("robotics", StringComparison.Ordinal) ||
                id.Contains("computer-use", StringComparison.Ordinal) ||
                id.Contains("deep-research", StringComparison.Ordinal) ||
                id.Contains("exp-", StringComparison.Ordinal) ||
                id.EndsWith("-exp", StringComparison.Ordinal))
            {
                return AiModelCompatibilityTier.RequiresVerification;
            }

            if (id.StartsWith("gemini-2.5-", StringComparison.Ordinal) ||
                id.StartsWith("gemini-2.0-", StringComparison.Ordinal) ||
                id.StartsWith("gemini-1.5-", StringComparison.Ordinal) ||
                id.StartsWith("gemini-flash-", StringComparison.Ordinal) ||
                id.StartsWith("gemini-pro-", StringComparison.Ordinal))
            {
                return AiModelCompatibilityTier.ConfirmedCompatible;
            }

            return AiModelCompatibilityTier.RequiresVerification;
        }

        if (adapterKind == AiAdapterKind.OpenAiCompatible &&
            string.Equals(providerPresetId, "custom-openai-compatible", StringComparison.OrdinalIgnoreCase) &&
            !model.IsManuallyAdded)
        {
            return AiModelCompatibilityTier.RequiresVerification;
        }

        return AiModelCompatibilityTier.ConfirmedCompatible;
    }

    public static AiModelProvenance InferProvenance(AiModelDefinitionDto model, DateTime? profileLastTestedUtc)
    {
        if (model.IsManuallyAdded) return AiModelProvenance.ManualConfiguration;
        return profileLastTestedUtc.HasValue ? AiModelProvenance.LiveProviderDiscovery : AiModelProvenance.OfficialPresetMetadata;
    }

    public static bool IsNonAcademicGenerationModel(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId)) return true;
        var id = NormalizeModelId(modelId);
        return id == "aqa"
            || id.StartsWith("aqa-", StringComparison.Ordinal)
            || id.Contains("embedding", StringComparison.Ordinal)
            || id.Contains("embed-", StringComparison.Ordinal)
            || id.EndsWith("-embed", StringComparison.Ordinal)
            || id.Contains("imagen", StringComparison.Ordinal)
            || id.Contains("image-generation", StringComparison.Ordinal)
            || id.Contains("gpt-image", StringComparison.Ordinal)
            || id.Contains("dall-e", StringComparison.Ordinal)
            || id.Contains("nano-banana", StringComparison.Ordinal)
            || id.Contains("veo-", StringComparison.Ordinal)
            || id.Contains("tts", StringComparison.Ordinal)
            || id.Contains("whisper", StringComparison.Ordinal)
            || id.Contains("audio", StringComparison.Ordinal)
            || id.Contains("moderation", StringComparison.Ordinal)
            || id.Contains("realtime", StringComparison.Ordinal)
            || id.Contains("transcribe", StringComparison.Ordinal)
            || id.Contains("speech", StringComparison.Ordinal);
    }

    /// <summary>
    /// Returns ONLY ConfirmedCompatible general text-generation models, ranked sensibly.
    /// Used to populate the standard Default Generation Model selector.
    /// </summary>
    public static IReadOnlyList<AiModelDefinitionDto> FilterConfirmedGenerationModels(
        AiAdapterKind adapterKind,
        string? providerPresetId,
        IEnumerable<AiModelDefinitionDto> models)
    {
        return models
            .Where(m => ClassifyGeneralGenerationCompatibility(adapterKind, providerPresetId, m) == AiModelCompatibilityTier.ConfirmedCompatible)
            .OrderBy(m => ScoreGenerationModel(adapterKind, providerPresetId, m.ModelId))
            .ThenBy(m => m.ModelId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Returns models that require verification (experimental/preview/custom) separately from confirmed defaults.
    /// </summary>
    public static IReadOnlyList<AiModelDefinitionDto> FilterUnverifiedGenerationModels(
        AiAdapterKind adapterKind,
        string? providerPresetId,
        IEnumerable<AiModelDefinitionDto> models)
    {
        return models
            .Where(m => ClassifyGeneralGenerationCompatibility(adapterKind, providerPresetId, m) == AiModelCompatibilityTier.RequiresVerification)
            .OrderBy(m => m.ModelId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Backward-compatible helper returning confirmed compatible models first (or verified fallback if none).
    /// </summary>
    public static IReadOnlyList<AiModelDefinitionDto> FilterAndRankGenerationModels(
        AiAdapterKind adapterKind,
        string? providerPresetId,
        IEnumerable<AiModelDefinitionDto> models)
    {
        var list = models.ToList();
        var confirmed = FilterConfirmedGenerationModels(adapterKind, providerPresetId, list);
        if (confirmed.Count > 0) return confirmed;

        return list
            .Where(m => ClassifyGeneralGenerationCompatibility(adapterKind, providerPresetId, m) != AiModelCompatibilityTier.Unsupported)
            .OrderBy(m => ScoreGenerationModel(adapterKind, providerPresetId, m.ModelId))
            .ThenBy(m => m.ModelId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static IReadOnlyList<AiModelDefinitionDto> FilterAndRankEmbeddingModels(
        AiAdapterKind adapterKind,
        IEnumerable<AiModelDefinitionDto> models)
    {
        if (adapterKind == AiAdapterKind.AnthropicNative) return [];

        return models
            .Where(m => m.SupportsEmbeddings ||
                        m.ModelId.Contains("embed", StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => ScoreEmbeddingModel(adapterKind, m.ModelId))
            .ThenBy(m => m.ModelId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static IReadOnlyList<AiModelDefinitionDto> FilterNativeImageGenerationModels(
        AiAdapterKind adapterKind,
        IEnumerable<AiModelDefinitionDto> models)
    {
        return models
            .Where(m => SupportsNativeImageGeneration(adapterKind, m))
            .OrderBy(m => m.ModelId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static AiModelDefinitionDto? SelectRecommendedGenerationModel(
        AiAdapterKind adapterKind,
        string? providerPresetId,
        IEnumerable<AiModelDefinitionDto> models) =>
        FilterConfirmedGenerationModels(adapterKind, providerPresetId, models).FirstOrDefault()
        ?? FilterAndRankGenerationModels(adapterKind, providerPresetId, models).FirstOrDefault();

    public static AiModelDefinitionDto? SelectRecommendedEmbeddingModel(
        AiAdapterKind adapterKind,
        IEnumerable<AiModelDefinitionDto> models) =>
        FilterAndRankEmbeddingModels(adapterKind, models).FirstOrDefault();

    private static string NormalizeModelId(string modelId)
    {
        var id = modelId.Trim().ToLowerInvariant();
        return id.StartsWith("models/", StringComparison.Ordinal) ? id[7..] : id;
    }

    private static int ScoreGenerationModel(AiAdapterKind adapterKind, string? presetId, string modelId)
    {
        var id = NormalizeModelId(modelId);

        if (adapterKind == AiAdapterKind.GeminiNative)
        {
            if (id == "gemini-2.5-flash") return 1;
            if (id.StartsWith("gemini-2.5-flash", StringComparison.Ordinal) && !id.Contains("lite", StringComparison.Ordinal)) return 2;
            if (id == "gemini-2.5-pro") return 3;
            if (id.StartsWith("gemini-2.5-pro", StringComparison.Ordinal)) return 4;
            if (id == "gemini-2.0-flash") return 5;
            if (id.StartsWith("gemini-2.0-flash", StringComparison.Ordinal)) return 6;
            if (id.StartsWith("gemini-2.5-flash-lite", StringComparison.Ordinal)) return 7;
            if (id.StartsWith("gemini-1.5-pro", StringComparison.Ordinal)) return 8;
            if (id.StartsWith("gemini-1.5-flash", StringComparison.Ordinal)) return 9;
            if (id.StartsWith("gemini-", StringComparison.Ordinal)) return 20;
            return 80;
        }

        if (adapterKind == AiAdapterKind.OpenAiNative || string.Equals(presetId, "openai", StringComparison.OrdinalIgnoreCase))
        {
            if (id == "gpt-4.1-mini") return 1;
            if (id == "gpt-4o-mini") return 2;
            if (id == "gpt-4.1") return 3;
            if (id == "gpt-4o") return 4;
            return 20;
        }

        if (adapterKind == AiAdapterKind.AnthropicNative)
        {
            if (id.Contains("sonnet", StringComparison.Ordinal)) return 1;
            if (id.Contains("haiku", StringComparison.Ordinal)) return 2;
            if (id.Contains("opus", StringComparison.Ordinal)) return 3;
            return 20;
        }

        if (string.Equals(presetId, "deepseek", StringComparison.OrdinalIgnoreCase))
        {
            if (id == "deepseek-chat") return 1;
            if (id == "deepseek-reasoner") return 2;
            return 20;
        }

        if (adapterKind == AiAdapterKind.OllamaLocal)
        {
            if (id.StartsWith("llama3", StringComparison.Ordinal)) return 1;
            if (id.StartsWith("qwen", StringComparison.Ordinal)) return 2;
            if (id.StartsWith("mistral", StringComparison.Ordinal)) return 3;
            return 20;
        }

        return 30;
    }

    private static int ScoreEmbeddingModel(AiAdapterKind adapterKind, string modelId)
    {
        var id = NormalizeModelId(modelId);
        if (adapterKind == AiAdapterKind.GeminiNative)
        {
            if (id == "text-embedding-004") return 1;
            if (id == "gemini-embedding-001") return 2;
            if (id.Contains("embedding", StringComparison.Ordinal)) return 10;
        }
        if (id == "text-embedding-3-small") return 1;
        if (id == "text-embedding-3-large") return 2;
        if (id.StartsWith("nomic-embed", StringComparison.Ordinal)) return 1;
        if (id.StartsWith("mxbai-embed", StringComparison.Ordinal)) return 2;
        if (id == "mistral-embed") return 1;
        return 20;
    }
}
