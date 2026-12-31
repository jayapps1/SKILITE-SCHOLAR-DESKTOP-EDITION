using SkiliteScholar.Domain.AI;

namespace SkiliteScholar.Application.AI;

public sealed record RecommendedProviderDefaults(
    int TimeoutSeconds,
    int MaxRequestTokens,
    int MaxConcurrentRequests,
    int? DailyRequestLimit,
    decimal? MonthlyEstimatedSpendLimitUsd,
    bool EnforceLocalLimits);

/// <summary>
/// Capability-aware recommended model ranking and automatic provider defaults (Batch 6A.1).
/// Prevents alphabetical model selection from choosing specialized/incompatible models
/// (such as Gemini <c>aqa</c>, <c>gemma-*</c>, or image/TTS models) for academic writing.
/// </summary>
public static class AiModelRecommendationPolicy
{
    public static RecommendedProviderDefaults GetRecommendedDefaults(AiAdapterKind adapterKind) => adapterKind switch
    {
        AiAdapterKind.OllamaLocal => new(TimeoutSeconds: 120, MaxRequestTokens: 8192, MaxConcurrentRequests: 1, DailyRequestLimit: null, MonthlyEstimatedSpendLimitUsd: null, EnforceLocalLimits: false),
        AiAdapterKind.SkiliteCloudManaged => new(TimeoutSeconds: 60, MaxRequestTokens: 4096, MaxConcurrentRequests: 2, DailyRequestLimit: null, MonthlyEstimatedSpendLimitUsd: null, EnforceLocalLimits: false),
        _ => new(TimeoutSeconds: 60, MaxRequestTokens: 8192, MaxConcurrentRequests: 2, DailyRequestLimit: 200, MonthlyEstimatedSpendLimitUsd: 25.00m, EnforceLocalLimits: true)
    };

    public static IReadOnlyList<AiModelDefinitionDto> FilterAndRankGenerationModels(
        AiAdapterKind adapterKind,
        string? presetId,
        IEnumerable<AiModelDefinitionDto> models) =>
        models
            .Where(m => m.SupportsTextGeneration && !IsNonAcademicGenerationModel(adapterKind, m.ModelId))
            .OrderByDescending(m => ScoreGenerationModel(adapterKind, presetId, m.ModelId))
            .ThenBy(m => m.ModelId, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static IReadOnlyList<AiModelDefinitionDto> FilterAndRankEmbeddingModels(
        AiAdapterKind adapterKind,
        IEnumerable<AiModelDefinitionDto> models) =>
        models
            .Where(m => m.SupportsEmbeddings)
            .OrderByDescending(m => ScoreEmbeddingModel(adapterKind, m.ModelId))
            .ThenBy(m => m.ModelId, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static AiModelDefinitionDto? SelectRecommendedGenerationModel(
        AiAdapterKind adapterKind,
        string? presetId,
        IEnumerable<AiModelDefinitionDto> models) =>
        FilterAndRankGenerationModels(adapterKind, presetId, models).FirstOrDefault()
        ?? models.FirstOrDefault(m => m.SupportsTextGeneration);

    public static AiModelDefinitionDto? SelectRecommendedEmbeddingModel(
        AiAdapterKind adapterKind,
        IEnumerable<AiModelDefinitionDto> models) =>
        FilterAndRankEmbeddingModels(adapterKind, models).FirstOrDefault();

    public static bool IsNonAcademicGenerationModel(AiAdapterKind adapterKind, string modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId)) return true;
        var id = modelId.Trim().ToLowerInvariant();
        if (id.Contains("embedding", StringComparison.Ordinal) ||
            id.Contains("imagen", StringComparison.Ordinal) ||
            id.Contains("veo", StringComparison.Ordinal) ||
            id.Contains("-tts", StringComparison.Ordinal) ||
            id.Contains("audio", StringComparison.Ordinal) ||
            id.Contains("realtime", StringComparison.Ordinal) ||
            id.Contains("whisper", StringComparison.Ordinal) ||
            id.Contains("moderation", StringComparison.Ordinal))
        {
            return true;
        }

        if (adapterKind == AiAdapterKind.GeminiNative)
        {
            if (id == "aqa" || id.StartsWith("models/aqa", StringComparison.Ordinal) ||
                id.Contains("image-generation", StringComparison.Ordinal) ||
                id.Contains("robotics", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static int ScoreGenerationModel(AiAdapterKind adapterKind, string? presetId, string modelId)
    {
        var id = modelId.Trim().ToLowerInvariant();
        if (adapterKind == AiAdapterKind.GeminiNative)
        {
            if (id == "gemini-2.5-flash") return 100;
            if (id == "gemini-2.5-pro") return 95;
            if (id == "gemini-2.0-flash") return 90;
            if (id.StartsWith("gemini-2.5-flash", StringComparison.Ordinal) && !id.Contains("lite", StringComparison.Ordinal)) return 85;
            if (id.StartsWith("gemini-2.5-pro", StringComparison.Ordinal)) return 82;
            if (id.StartsWith("gemini-2.0-flash", StringComparison.Ordinal)) return 78;
            if (id.StartsWith("gemini-1.5-pro", StringComparison.Ordinal)) return 72;
            if (id.StartsWith("gemini-1.5-flash", StringComparison.Ordinal)) return 70;
            if (id.StartsWith("gemini-", StringComparison.Ordinal)) return 60;
            if (id.StartsWith("gemma-", StringComparison.Ordinal)) return 10; // Gemma models lack native systemInstruction support
            return 20;
        }

        if (string.Equals(presetId, "deepseek", StringComparison.OrdinalIgnoreCase))
        {
            if (id == "deepseek-chat") return 100;
            if (id == "deepseek-reasoner") return 90;
            return 50;
        }

        if (adapterKind == AiAdapterKind.AnthropicNative)
        {
            if (id.Contains("sonnet-4", StringComparison.Ordinal)) return 100;
            if (id.Contains("sonnet", StringComparison.Ordinal)) return 90;
            if (id.Contains("haiku", StringComparison.Ordinal)) return 80;
            return 50;
        }

        if (adapterKind == AiAdapterKind.OllamaLocal)
        {
            if (id.StartsWith("llama3", StringComparison.Ordinal)) return 95;
            if (id.StartsWith("qwen2.5", StringComparison.Ordinal) || id.StartsWith("qwen3", StringComparison.Ordinal)) return 90;
            if (id.StartsWith("mistral", StringComparison.Ordinal)) return 85;
            return 60;
        }

        // OpenAI & compatible
        if (id == "gpt-4o-mini") return 100;
        if (id == "gpt-4.1-mini") return 96;
        if (id == "gpt-4o") return 92;
        if (id == "gpt-4.1") return 90;
        if (id.StartsWith("gpt-4", StringComparison.Ordinal)) return 80;
        return 50;
    }

    private static int ScoreEmbeddingModel(AiAdapterKind adapterKind, string modelId)
    {
        var id = modelId.Trim().ToLowerInvariant();
        if (adapterKind == AiAdapterKind.GeminiNative)
        {
            if (id == "text-embedding-004") return 100;
            if (id == "gemini-embedding-001") return 95;
            if (id.Contains("embedding", StringComparison.Ordinal)) return 80;
        }
        if (adapterKind == AiAdapterKind.OllamaLocal)
        {
            if (id.StartsWith("nomic-embed-text", StringComparison.Ordinal)) return 100;
            if (id.Contains("bge", StringComparison.Ordinal)) return 90;
        }
        if (id == "text-embedding-3-small") return 100;
        if (id == "text-embedding-3-large") return 95;
        if (id == "mistral-embed") return 95;
        return 50;
    }
}
