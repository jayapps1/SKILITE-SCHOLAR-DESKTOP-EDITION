using SkiliteScholar.Domain.AI;

namespace SkiliteScholar.Application.AI;

public enum AiProviderHealthState
{
    Untested = 0,
    Healthy = 1,
    Degraded = 2,
    AuthFailed = 3,
    RateLimited = 4,
    Unavailable = 5,
    Disabled = 6
}

public enum AiWarningSeverity
{
    None = 0,
    Approaching = 1,
    Low = 2,
    Critical = 3,
    Exhausted = 4
}

public sealed record AiWarningThresholdOptions(
    double ApproachingPercent = 70.0,
    double LowPercent = 85.0,
    double CriticalPercent = 95.0,
    double ExhaustedPercent = 100.0,
    decimal LowBalanceThresholdAmount = 2.00m);

public sealed record AiAllowanceWarningDto(
    AiWarningSeverity Severity,
    string SourceLabel,
    double? PercentConsumed,
    string Message,
    bool IsProviderReported,
    bool RequiresAction);

public sealed record AiProviderBalanceSnapshotDto(
    bool IsAvailableFromProvider,
    string DisplayText,
    decimal? MonetaryBalance,
    string? CurrencyCode,
    decimal? RemainingQuotaUnits,
    decimal? QuotaLimitUnits,
    string? BillingDashboardUrl,
    DateTime? RetrievedUtc,
    string SourceNote);

public sealed record AiProviderHealthSnapshotDto(
    Guid ProfileId,
    string ConnectionName,
    string ProviderPresetId,
    string ProviderDisplayName,
    AiAdapterKind AdapterKind,
    bool IsEnabled,
    bool HasCredentials,
    bool IsDefaultGeneration,
    bool IsDefaultEmbedding,
    string? SelectedGenerationModel,
    string? SelectedEmbeddingModel,
    AiProviderHealthState HealthState,
    string StatusMessage,
    bool IsVerified,
    DateTime? LastHealthCheckUtc,
    DateTime? LastSuccessfulConnectionUtc,
    DateTime? LastSuccessfulGenerationUtc,
    long? LastLatencyMs,
    AiErrorCategory RecentFailureCategory,
    AiProviderBalanceSnapshotDto Balance,
    int LocalTodayRequests,
    int? LocalDailyRequestLimit,
    decimal? LocalMonthEstimatedSpendUsd,
    decimal? LocalMonthlySpendLimitUsd,
    int LocalMonthInputTokens,
    int LocalMonthOutputTokens,
    IReadOnlyList<AiAllowanceWarningDto> Warnings,
    string ConnectionReadiness = "Not tested",
    string GenerationReadiness = "Not verified",
    string EmbeddingReadiness = "Not verified",
    string ImageGenerationReadiness = "Not configured",
    string VisionReadiness = "Not verified",
    string? LastUsedModelId = null,
    int TotalRequests = 0,
    int SuccessfulRequests = 0,
    int FailedRequests = 0,
    int ImageOperationsCount = 0,
    DateTime? CatalogLastRefreshedUtc = null);

public sealed record AiHealthDashboardSnapshotDto(
    bool IsUsingSkiliteCloudAi,
    string ActiveAccessMethodLabel,
    string ActiveGenerationSummary,
    string ActiveEmbeddingSummary,
    IReadOnlyList<AiProviderHealthSnapshotDto> PersonalProviders,
    bool CloudConnected,
    string CloudPlanDisplayName,
    bool CloudManagedAiEnabled,
    int CloudTodayRequests,
    int CloudDailyRequestLimit,
    string CloudStatusMessage,
    IReadOnlyList<AiAllowanceWarningDto> ActiveWarnings,
    DateTime CapturedUtc);

/// <summary>
/// Central AI provider health, balance/quota visibility, and configurable allowance warning service.
/// Never sends research content or billable generation prompts during health checks.
/// </summary>
public interface IAiProviderHealthService
{
    Task<AiHealthDashboardSnapshotDto> GetDashboardAsync(
        bool refreshProviderBalances = false,
        AiWarningThresholdOptions? thresholds = null,
        CancellationToken cancellationToken = default);

    Task<AiProviderHealthSnapshotDto> RefreshConnectionHealthAsync(
        Guid profileId,
        bool checkBalance = true,
        AiWarningThresholdOptions? thresholds = null,
        CancellationToken cancellationToken = default);

    IReadOnlyList<AiAllowanceWarningDto> EvaluateWarnings(
        AiProviderHealthSnapshotDto provider,
        AiWarningThresholdOptions? thresholds = null);
}

/// <summary>
/// Normalizes server-verified Skilite Cloud subscription plan identifiers so raw numeric enum
/// values are never displayed to researchers.
/// </summary>
public static class CloudPlanNameFormatter
{
    public static string Format(string? rawPlanTier)
    {
        if (string.IsNullOrWhiteSpace(rawPlanTier))
        {
            return "Starter (Local)";
        }

        var trimmed = rawPlanTier.Trim();
        return trimmed switch
        {
            "0" => "Starter (Local)",
            "1" => "Companion",
            "2" => "Platinum",
            _ when string.Equals(trimmed, "Starter", StringComparison.OrdinalIgnoreCase) => "Starter (Local)",
            _ when string.Equals(trimmed, "Companion", StringComparison.OrdinalIgnoreCase) => "Companion",
            _ when string.Equals(trimmed, "Platinum", StringComparison.OrdinalIgnoreCase) => "Platinum",
            _ => trimmed
        };
    }
}
