namespace SkiliteScholar.Domain.AI;

/// <summary>
/// Non-secret, per-researcher AI provider configuration, model selections, and local safety limits.
/// Protected API keys are NEVER stored in this entity; they live exclusively in Windows DPAPI via IAiCredentialService.
/// </summary>
public sealed class AiProviderConfiguration
{
    public const string DefaultGenerationModel = "gpt-4o-mini";
    public const string DefaultEmbeddingModel = "text-embedding-3-small";
    public const int DefaultEmbeddingDimensions = 1536;
    public const int DefaultTimeoutSeconds = 60;
    public const int MinTimeoutSeconds = 10;
    public const int MaxTimeoutSeconds = 300;
    public const int DefaultMaxRequestTokens = 4096;
    public const int MinMaxRequestTokens = 128;
    public const int MaxAllowedRequestTokens = 32768;
    public const int DefaultMaxConcurrentRequests = 2;
    public const int MaxAllowedConcurrentRequests = 5;

    public Guid Id { get; set; }
    public Guid ResearcherId { get; set; }
    public AiProviderKind ProviderKind { get; set; } = AiProviderKind.OpenAi;

    public string GenerationModelId { get; set; } = DefaultGenerationModel;
    public string EmbeddingModelId { get; set; } = DefaultEmbeddingModel;
    public int? EmbeddingDimensions { get; set; } = DefaultEmbeddingDimensions;

    /// <summary>
    /// Incremented whenever the embedding model or dimensions change so Phase 6B can detect
    /// incompatible vector indexes and require reindexing rather than mixing vectors.
    /// </summary>
    public int EmbeddingModelRevision { get; set; } = 1;

    public AiConnectionStatus LastConnectionStatus { get; set; } = AiConnectionStatus.NotConfigured;
    public string? LastConnectionMessage { get; set; }
    public DateTime? LastTestedUtc { get; set; }

    // Local application safety limits (complementary to, not a replacement for, provider billing controls).
    public int RequestTimeoutSeconds { get; set; } = DefaultTimeoutSeconds;
    public int MaxRequestTokens { get; set; } = DefaultMaxRequestTokens;
    public int MaxConcurrentRequests { get; set; } = DefaultMaxConcurrentRequests;
    public int? DailyRequestLimit { get; set; } = 200;
    public decimal? MonthlyEstimatedSpendLimitUsd { get; set; } = 25.00m;
    public bool EnforceLocalLimits { get; set; } = true;

    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public int ConcurrencyVersion { get; set; } = 1;
}

/// <summary>
/// Persistent researcher-scoped AI request usage record. Never stores API keys, prompts, or generated text.
/// </summary>
public sealed class AiUsageRecord
{
    public Guid Id { get; set; }
    public Guid ResearcherId { get; set; }
    public Guid? WorkspaceId { get; set; }
    public Guid RequestId { get; set; }

    public AiProviderKind ProviderKind { get; set; } = AiProviderKind.OpenAi;
    public AiOperationType OperationType { get; set; }
    public string RequestedModelId { get; set; } = string.Empty;
    public string? ReturnedModelId { get; set; }
    public string? ProviderRequestId { get; set; }

    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public int EmbeddingTokens { get; set; }
    public AiUsageMeasurementKind MeasurementKind { get; set; } = AiUsageMeasurementKind.Unavailable;

    public decimal? EstimatedCostUsd { get; set; }
    public string? PricingNote { get; set; }

    public long DurationMs { get; set; }
    public bool Succeeded { get; set; }
    public AiErrorCategory ErrorCategory { get; set; } = AiErrorCategory.None;
    public string? ErrorSummary { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed record ModelPricingRate(decimal InputPerMillionUsd, decimal OutputPerMillionUsd, string EffectiveNote);

/// <summary>
/// Reference pricing table for local cost estimation only. Estimates are never presented as official provider billing.
/// Models absent from this table intentionally return null cost with an explicit notice.
/// </summary>
public static class AiPricingCatalog
{
    private static readonly Dictionary<string, ModelPricingRate> KnownRates = new(StringComparer.OrdinalIgnoreCase)
    {
        ["gpt-4o-mini"] = new(0.15m, 0.60m, "Reference estimate (verify current OpenAI pricing)"),
        ["gpt-4o"] = new(2.50m, 10.00m, "Reference estimate (verify current OpenAI pricing)"),
        ["gpt-4.1-mini"] = new(0.40m, 1.60m, "Reference estimate (verify current OpenAI pricing)"),
        ["gpt-4.1-nano"] = new(0.10m, 0.40m, "Reference estimate (verify current OpenAI pricing)"),
        ["gpt-4.1"] = new(2.00m, 8.00m, "Reference estimate (verify current OpenAI pricing)"),
        ["text-embedding-3-small"] = new(0.02m, 0.00m, "Reference estimate (verify current OpenAI pricing)"),
        ["text-embedding-3-large"] = new(0.13m, 0.00m, "Reference estimate (verify current OpenAI pricing)")
    };

    public static (decimal? EstimatedCostUsd, string Note) EstimateCost(
        string? modelId,
        int inputTokens,
        int outputTokens,
        int embeddingTokens)
    {
        if (string.IsNullOrWhiteSpace(modelId))
        {
            return (null, "Pricing unavailable for unspecified model.");
        }

        var normalized = modelId.Trim();
        // Match exact model or versioned snapshot prefix (e.g. "gpt-4o-mini-2024-07-18").
        ModelPricingRate? rate = null;
        if (!KnownRates.TryGetValue(normalized, out rate))
        {
            var matchedKey = KnownRates.Keys
                .OrderByDescending(k => k.Length)
                .FirstOrDefault(k => normalized.StartsWith(k + "-", StringComparison.OrdinalIgnoreCase));
            if (matchedKey is not null)
            {
                rate = KnownRates[matchedKey];
            }
        }

        if (rate is null)
        {
            return (null, $"Local pricing unavailable for \"{normalized}\"; check your provider billing dashboard.");
        }

        var inputSide = (inputTokens + embeddingTokens) / 1_000_000m * rate.InputPerMillionUsd;
        var outputSide = outputTokens / 1_000_000m * rate.OutputPerMillionUsd;
        return (Math.Round(inputSide + outputSide, 6), rate.EffectiveNote);
    }
}

/// <summary>
/// Reusable AI privacy and consent guardrails shared with Phase 6B and subsequent phases.
/// </summary>
public static class AiPrivacyPolicy
{
    public const string LocalOnlyNotice =
        "Skilite Scholar never transmits your academic sources, research starter, or project evidence automatically simply because an API key is saved. " +
        "Manual offline research remains fully functional without any AI provider.";

    public const string PersonalDataExclusionNotice =
        "Phone numbers, student index numbers, TOTP secrets, recovery codes, session tokens, API keys, and excluded project evidence are never sent in AI requests.";

    public const string DpapiLimitationNotice =
        "Your personal OpenAI API key is encrypted at rest using Windows DPAPI (CurrentUser scope). " +
        "It is never stored in SQLite, appsettings.json, caches, or logs. Note that Windows user-scoped DPAPI protects against other Windows user accounts " +
        "but does not provide the same cryptographic isolation as a dedicated remote server between local profiles sharing one Windows login.";
}
