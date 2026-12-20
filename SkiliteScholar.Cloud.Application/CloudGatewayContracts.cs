using SkiliteScholar.Cloud.Domain;

namespace SkiliteScholar.Cloud.Application;

public sealed class CloudGatewayOptions
{
    public const string SectionName = "CloudGateway";

    /// <summary>
    /// Upstream provider mode: "Fake" (Development/Test only), "Multi"/"Auto", "OpenAi", "DeepSeek", "Gemini", or "Anthropic".
    /// Production environments automatically prevent accidental Fake upstream usage unless explicitly overridden.
    /// </summary>
    public string UpstreamProvider { get; set; } = "Fake";

    /// <summary>
    /// Server-side only managed provider API keys loaded from protected host secrets/environment.
    /// Never exposed to desktop clients or logged.
    /// </summary>
    public string? OpenAiApiKey { get; set; }
    public string? DeepSeekApiKey { get; set; }
    public string DeepSeekEndpoint { get; set; } = "https://api.deepseek.com/v1";
    public string? GeminiApiKey { get; set; }
    public string? AnthropicApiKey { get; set; }

    public bool IsProductionEnvironment { get; set; }
    public bool AllowFakeUpstreamInProduction { get; set; }

    /// <summary>
    /// Operator-configurable task-specific research agent routing policy.
    /// Maps a task key (e.g. AcademicWriting, LiteratureReview, ResearchMethodology, DiagramDesign,
    /// TechnicalDocumentation, ManuscriptReview, ResearchAssistant) to plan-specific models and credit multipliers.
    /// </summary>
    public Dictionary<string, ManagedTaskRouteRule> TaskRoutes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Optional per-model credit rate multipliers (e.g. deepseek-chat = 0.5, gpt-4o-mini = 1.0, claude-sonnet-4-5 = 2.0).
    /// </summary>
    public Dictionary<string, double> ModelCreditMultipliers { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Server-controlled allowlist of generation and embedding models.
    /// Requests for models outside this list are rejected.
    /// </summary>
    public List<string> AllowedGenerationModels { get; set; } = ["gpt-4o-mini", "gpt-4.1-mini"];
    public List<string> AllowedEmbeddingModels { get; set; } = ["text-embedding-3-small"];

    public int MaxRequestCharacters { get; set; } = 48_000;
    public int MaxEmbeddingBatchSize { get; set; } = 32;
    public int UpstreamTimeoutSeconds { get; set; } = 60;
    public int DeviceSessionLifetimeDays { get; set; } = 30;
    public int RateLimitRequestsPerMinute { get; set; } = 60;

    /// <summary>
    /// When true (only for isolated Development/Test with Fake provider), newly provisioned
    /// accounts receive a test Companion entitlement so gateway workflows can be exercised without billing.
    /// Production must keep this false so Starter accounts are denied managed AI by default.
    /// </summary>
    public bool GrantDevTestManagedAiEntitlement { get; set; }
}

public sealed record VerifiedOnlineIdentity(
    string Issuer,
    string SubjectId,
    string? Email,
    string? DisplayName,
    string? PhoneNumber = null,
    bool PhoneNumberVerified = false,
    string? FirstName = null,
    string? LastName = null);

public sealed record CloudAccountProfileDto(
    Guid CloudAccountId,
    string? Email,
    string? DisplayName,
    CloudPlanTier PlanTier,
    CloudAccountStatus Status,
    DateTime CreatedUtc,
    string? NormalizedPhoneNumber = null,
    bool PhoneVerified = false);

public sealed record CloudEntitlementDto(
    Guid CloudAccountId,
    CloudPlanTier PlanTier,
    CloudAccountStatus AccountStatus,
    bool ManagedAiEnabled,
    IReadOnlyList<string> AllowedModels,
    int DailyRequestLimit,
    int TodayRequestCount,
    int MaxTokensPerRequest,
    bool CloudStorageEligible,
    int? CreditsAvailable,
    string EntitlementNotice);

public sealed record CloudDeviceConnectionDto(
    Guid ConnectionId,
    string DeviceName,
    DeviceConnectionStatus Status,
    DateTime IssuedUtc,
    DateTime ExpiresUtc,
    DateTime? LastUsedUtc,
    DateTime? RevokedUtc);

public sealed record LinkDesktopDeviceRequest(
    string DeviceName,
    string DeviceFingerprint);

public sealed record LinkDesktopDeviceResponse(
    Guid ConnectionId,
    string DeviceSessionToken,
    DateTime ExpiresUtc,
    CloudAccountProfileDto Account,
    CloudEntitlementDto Entitlement);

public sealed record ManagedModelDto(
    string ModelId,
    string Capability,
    string Provider,
    int? DefaultEmbeddingDimensions = null);

public sealed class ManagedTaskRouteRule
{
    public string DisplayName { get; set; } = string.Empty;
    public string Provider { get; set; } = "OpenAI";
    public string CompanionModelId { get; set; } = "gpt-4o-mini";
    public string PlatinumModelId { get; set; } = "gpt-4.1-mini";
    public double CreditMultiplier { get; set; } = 1.0;
}

public sealed record ManagedTaskRouteDto(
    string TaskKey,
    string DisplayName,
    string Provider,
    string AssignedModelId,
    CloudPlanTier PlanTier,
    double CreditMultiplier);

public sealed record ManagedGenerationRequest(
    string IdempotencyKey,
    string ModelId,
    ManagedAiOperationType OperationType,
    string SystemInstruction,
    string UserPrompt,
    int? MaxOutputTokens = null,
    float? Temperature = null,
    bool ExpectJsonObject = false,
    string? TaskKey = null);

public sealed record ManagedGenerationResponse(
    bool Succeeded,
    string RequestId,
    string Content,
    string ExecutedModelId,
    int InputTokens,
    int OutputTokens,
    int TotalTokens,
    decimal? EstimatedProviderCostUsd,
    long DurationMs,
    bool WasIdempotentReplay,
    string? ErrorCode,
    string? ErrorMessage);

public sealed record ManagedEmbeddingRequest(
    string IdempotencyKey,
    string ModelId,
    IReadOnlyList<string> Inputs,
    int? Dimensions = null);

public sealed record ManagedEmbeddingResponse(
    bool Succeeded,
    string RequestId,
    IReadOnlyList<float[]> Embeddings,
    int Dimensions,
    string ExecutedModelId,
    int EmbeddingTokens,
    decimal? EstimatedProviderCostUsd,
    long DurationMs,
    bool WasIdempotentReplay,
    string? ErrorCode,
    string? ErrorMessage);

public sealed record CloudConnectionTestResponse(
    bool Succeeded,
    string Status,
    string Message,
    CloudPlanTier PlanTier,
    bool ManagedAiEnabled,
    int AvailableModelsCount,
    DateTime TestedUtc);

public sealed record CloudUsageSummaryDto(
    Guid CloudAccountId,
    CloudPlanTier PlanTier,
    int TotalRequests,
    int SuccessfulRequests,
    int DeniedOrFailedRequests,
    int TodayRequests,
    int TotalInputTokens,
    int TotalOutputTokens,
    int TotalEmbeddingTokens,
    decimal? TotalEstimatedProviderCostUsd,
    string AccountingNotice);

public sealed record SubscriptionPlanDescriptionDto(
    CloudPlanTier Tier,
    string Name,
    string Tagline,
    bool IncludesManagedAi,
    bool IncludesCloudStorage,
    bool AllowsPersonalApiKey,
    bool CheckoutAvailable,
    string AvailabilityNote,
    IReadOnlyList<string> Highlights);

public sealed record CloudApiErrorResponse(
    int StatusCode,
    string ErrorCode,
    string Message,
    string CorrelationId,
    DateTime TimestampUtc);

public sealed record ValidatedDeviceSession(
    Guid CloudAccountId,
    Guid DeviceConnectionId,
    string? Email,
    string? DisplayName,
    CloudPlanTier PlanTier);

public interface IManagedUpstreamAiProvider
{
    string ProviderName { get; }
    bool IsConfigured { get; }

    Task<ManagedGenerationResponse> GenerateTextAsync(
        ManagedGenerationRequest request,
        string correlationId,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);

    Task<ManagedEmbeddingResponse> GenerateEmbeddingsAsync(
        ManagedEmbeddingRequest request,
        string correlationId,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);
}

public interface ICloudIdentityService
{
    Task<CloudAccountProfileDto> EnsureAccountForVerifiedIdentityAsync(VerifiedOnlineIdentity identity, CancellationToken cancellationToken = default);
    Task<CloudAccountProfileDto?> GetProfileAsync(Guid cloudAccountId, CancellationToken cancellationToken = default);
}

public interface ICloudEntitlementEvaluator
{
    Task<CloudEntitlementDto> GetEntitlementAsync(Guid cloudAccountId, CancellationToken cancellationToken = default);
    Task<(bool Allowed, string? ErrorCode, string? Message, CloudEntitlementDto Entitlement)> EvaluateManagedAiAccessAsync(
        Guid cloudAccountId,
        string requestedModelId,
        bool isEmbedding,
        int? requestedMaxTokens,
        CancellationToken cancellationToken = default);
}

public interface ICloudDeviceConnectionService
{
    Task<LinkDesktopDeviceResponse> LinkDeviceAsync(VerifiedOnlineIdentity identity, LinkDesktopDeviceRequest request, CancellationToken cancellationToken = default);
    Task<ValidatedDeviceSession?> ValidateSessionTokenAsync(string rawSessionToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CloudDeviceConnectionDto>> ListConnectionsAsync(Guid cloudAccountId, CancellationToken cancellationToken = default);
    Task<bool> RevokeConnectionAsync(Guid cloudAccountId, Guid connectionId, CancellationToken cancellationToken = default);
}

public interface IUsageReservationService
{
    Task<Guid> ReserveAsync(Guid cloudAccountId, string idempotencyKey, int estimatedTokens, CancellationToken cancellationToken = default);
    Task ReconcileAsync(Guid reservationId, int actualTokens, CancellationToken cancellationToken = default);
    Task ReleaseAsync(Guid reservationId, CancellationToken cancellationToken = default);
}

public interface ICloudUsageLedgerService
{
    Task<CloudUsageSummaryDto> GetSummaryAsync(Guid cloudAccountId, CancellationToken cancellationToken = default);
}

public interface IManagedAiGatewayService
{
    Task<IReadOnlyList<ManagedModelDto>> GetAllowedModelsAsync(Guid cloudAccountId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ManagedTaskRouteDto>> GetTaskRoutesAsync(Guid cloudAccountId, CancellationToken cancellationToken = default);
    Task<CloudConnectionTestResponse> TestConnectionAsync(Guid cloudAccountId, Guid? deviceConnectionId, string correlationId, CancellationToken cancellationToken = default);
    Task<ManagedGenerationResponse> GenerateTextAsync(Guid cloudAccountId, Guid? deviceConnectionId, ManagedGenerationRequest request, string correlationId, CancellationToken cancellationToken = default);
    Task<ManagedEmbeddingResponse> GenerateEmbeddingsAsync(Guid cloudAccountId, Guid? deviceConnectionId, ManagedEmbeddingRequest request, string correlationId, CancellationToken cancellationToken = default);
}
