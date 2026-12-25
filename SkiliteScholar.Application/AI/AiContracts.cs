using SkiliteScholar.Domain.AI;

namespace SkiliteScholar.Application.AI;

public sealed record AiProviderDescriptor(
    AiProviderKind Kind,
    string ProviderKey,
    string DisplayName,
    bool IsImplementedInCurrentRelease,
    string Description);

public sealed record AiModelDescriptor(
    string ModelId,
    AiModelCapability Capability,
    string? OwnedBy,
    int? DefaultEmbeddingDimensions = null);

/// <summary>
/// Phase 6B compatibility descriptor used to detect embedding model/dimension changes before vector search.
/// </summary>
public sealed record EmbeddingModelCompatibilityDescriptor(
    AiProviderKind ProviderKind,
    string EmbeddingModelId,
    int? Dimensions,
    int EmbeddingModelRevision);

public sealed record AiProviderConfigurationDto(
    Guid Id,
    Guid ResearcherId,
    AiProviderKind ProviderKind,
    bool HasApiKeyConfigured,
    string? MaskedKeyHint,
    string GenerationModelId,
    string EmbeddingModelId,
    int? EmbeddingDimensions,
    int EmbeddingModelRevision,
    AiConnectionStatus LastConnectionStatus,
    string? LastConnectionMessage,
    DateTime? LastTestedUtc,
    int RequestTimeoutSeconds,
    int MaxRequestTokens,
    int MaxConcurrentRequests,
    int? DailyRequestLimit,
    decimal? MonthlyEstimatedSpendLimitUsd,
    bool EnforceLocalLimits,
    int ConcurrencyVersion,
    DateTime UpdatedUtc);

public sealed record SaveAiConfigurationRequest(
    AiProviderKind ProviderKind,
    string GenerationModelId,
    string EmbeddingModelId,
    int? EmbeddingDimensions,
    int RequestTimeoutSeconds,
    int MaxRequestTokens,
    int MaxConcurrentRequests,
    int? DailyRequestLimit,
    decimal? MonthlyEstimatedSpendLimitUsd,
    bool EnforceLocalLimits,
    string? NewApiKey = null);

/// <summary>
/// Validated multimodal image payload attached to an <see cref="AiGenerationRequest"/>.
/// Contains base64-encoded image bytes and MIME type only (never local absolute paths or credentials).
/// </summary>
public sealed record AiImageAttachment(
    string AttachmentId,
    string FileName,
    string MimeType,
    string Base64Data,
    string? Label = null);

public sealed record AiGenerationRequest(
    Guid ResearcherId,
    Guid? WorkspaceId,
    Guid RequestId,
    AiOperationType OperationType,
    string? ModelId,
    string SystemInstruction,
    string UserPrompt,
    int? MaxOutputTokens = null,
    float? Temperature = null,
    bool ExpectJsonObject = false,
    IReadOnlyList<AiImageAttachment>? ImageAttachments = null);

public sealed record AiGenerationResponse(
    bool Succeeded,
    Guid RequestId,
    string Content,
    string? ProviderRequestId,
    string? ReturnedModelId,
    int InputTokens,
    int OutputTokens,
    AiUsageMeasurementKind MeasurementKind,
    decimal? EstimatedCostUsd,
    string? PricingNote,
    long DurationMs,
    AiErrorCategory ErrorCategory,
    string? ErrorMessage,
    DateTime CompletedUtc);

public sealed record AiEmbeddingRequest(
    Guid ResearcherId,
    Guid? WorkspaceId,
    Guid RequestId,
    AiOperationType OperationType,
    string? ModelId,
    IReadOnlyList<string> Inputs,
    int? Dimensions = null);

public sealed record AiEmbeddingResponse(
    bool Succeeded,
    Guid RequestId,
    IReadOnlyList<ReadOnlyMemory<float>> Embeddings,
    int Dimensions,
    string? ProviderRequestId,
    string? ReturnedModelId,
    int EmbeddingTokens,
    AiUsageMeasurementKind MeasurementKind,
    decimal? EstimatedCostUsd,
    string? PricingNote,
    long DurationMs,
    AiErrorCategory ErrorCategory,
    string? ErrorMessage,
    DateTime CompletedUtc);

public sealed record AiConnectionTestResult(
    bool Succeeded,
    AiConnectionStatus Status,
    string SummaryMessage,
    string? ModelUsed,
    int? TokensUsed,
    long DurationMs,
    AiErrorCategory ErrorCategory,
    DateTime TestedUtc);

public sealed record AiModelUsageBreakdown(
    string ModelId,
    int RequestCount,
    int InputTokens,
    int OutputTokens,
    int EmbeddingTokens,
    decimal? EstimatedCostUsd);

public sealed record AiUsageSummaryDto(
    int TotalRequests,
    int SuccessfulRequests,
    int FailedRequests,
    int TotalInputTokens,
    int TotalOutputTokens,
    int TotalEmbeddingTokens,
    int TodayRequests,
    int MonthRequests,
    decimal? MonthEstimatedCostUsd,
    bool HasUnpricedModels,
    IReadOnlyList<AiModelUsageBreakdown> ByModel);

public sealed record AiUsageRecordDto(
    Guid Id,
    Guid? WorkspaceId,
    AiOperationType OperationType,
    string ModelId,
    int InputTokens,
    int OutputTokens,
    int EmbeddingTokens,
    decimal? EstimatedCostUsd,
    long DurationMs,
    bool Succeeded,
    AiErrorCategory ErrorCategory,
    string? ErrorSummary,
    DateTime CreatedUtc);

public sealed record AiPolicyCheckResult(bool Allowed, AiErrorCategory ErrorCategory, string? Reason);

/// <summary>
/// Vendor-independent provider contract implemented per AI vendor inside Infrastructure.
/// </summary>
public interface IAiProvider
{
    AiProviderKind ProviderKind { get; }
    string ProviderKey { get; }

    Task<IReadOnlyList<AiModelDescriptor>> ListModelsAsync(string apiKey, TimeSpan timeout, CancellationToken cancellationToken = default);

    Task<AiGenerationResponse> GenerateTextAsync(
        string apiKey,
        AiGenerationRequest request,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);

    Task<AiEmbeddingResponse> GenerateEmbeddingsAsync(
        string apiKey,
        AiEmbeddingRequest request,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);
}

public interface IAiProviderConfigurationService
{
    IReadOnlyList<AiProviderDescriptor> GetSupportedProviders();
    Task<AiProviderConfigurationDto> GetForCurrentResearcherAsync(AiProviderKind providerKind = AiProviderKind.OpenAi, CancellationToken cancellationToken = default);
    Task<AiProviderConfigurationDto> SaveForCurrentResearcherAsync(SaveAiConfigurationRequest request, CancellationToken cancellationToken = default);
    Task<AiProviderConfigurationDto> RemoveCredentialsForCurrentResearcherAsync(AiProviderKind providerKind = AiProviderKind.OpenAi, CancellationToken cancellationToken = default);
    Task UpdateConnectionStatusAsync(Guid researcherId, AiProviderKind providerKind, AiConnectionStatus status, string message, CancellationToken cancellationToken = default);
    Task<EmbeddingModelCompatibilityDescriptor> GetEmbeddingCompatibilityAsync(AiProviderKind providerKind = AiProviderKind.OpenAi, CancellationToken cancellationToken = default);
    Task<AiProviderKind> GetActiveProviderKindAsync(CancellationToken cancellationToken = default);
    Task SetActiveProviderKindAsync(AiProviderKind providerKind, CancellationToken cancellationToken = default);
}

public interface IAiModelCatalogService
{
    Task<IReadOnlyList<AiModelDescriptor>> GetModelsAsync(bool forceRefresh = false, AiProviderKind providerKind = AiProviderKind.OpenAi, CancellationToken cancellationToken = default);
    IReadOnlyList<AiModelDescriptor> GetKnownFallbackModels(AiProviderKind providerKind = AiProviderKind.OpenAi);
}

public interface IAiRequestPolicy
{
    Task<AiPolicyCheckResult> EvaluateBeforeDispatchAsync(
        Guid researcherId,
        Guid? workspaceId,
        AiProviderConfigurationDto config,
        int requestedMaxTokens,
        CancellationToken cancellationToken = default);

    Task<IDisposable> AcquireConcurrencySlotAsync(Guid researcherId, int maxConcurrent, CancellationToken cancellationToken = default);
}

public interface IAiUsageService
{
    Task RecordUsageAsync(AiUsageRecord record, CancellationToken cancellationToken = default);
    Task<AiUsageSummaryDto> GetSummaryForCurrentResearcherAsync(DateTime? fromUtc = null, DateTime? toUtc = null, Guid? workspaceId = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AiUsageRecordDto>> GetRecentRecordsAsync(int take = 50, DateTime? fromUtc = null, DateTime? toUtc = null, Guid? workspaceId = null, CancellationToken cancellationToken = default);
}

public sealed record AiExecutionRouteOverride(
    Guid? ProviderProfileId = null,
    string? ModelId = null,
    AiTaskRole TaskRole = AiTaskRole.ResearchAssistant);

public interface IAiGenerationService
{
    Task<AiGenerationResponse> GenerateTextAsync(
        string systemInstruction,
        string userPrompt,
        Guid? workspaceId = null,
        string? modelOverride = null,
        int? maxOutputTokens = null,
        float? temperature = null,
        bool expectJsonObject = false,
        CancellationToken cancellationToken = default);

    Task<AiGenerationResponse> GenerateTextAsync(
        AiExecutionRouteOverride? routeOverride,
        string systemInstruction,
        string userPrompt,
        Guid? workspaceId = null,
        int? maxOutputTokens = null,
        float? temperature = null,
        bool expectJsonObject = false,
        CancellationToken cancellationToken = default) =>
        GenerateTextAsync(
            systemInstruction,
            userPrompt,
            workspaceId,
            routeOverride?.ModelId,
            maxOutputTokens,
            temperature,
            expectJsonObject,
            cancellationToken);

    Task<AiGenerationResponse> GenerateTextAsync(
        AiExecutionRouteOverride? routeOverride,
        string systemInstruction,
        string userPrompt,
        IReadOnlyList<AiImageAttachment>? imageAttachments,
        Guid? workspaceId = null,
        int? maxOutputTokens = null,
        float? temperature = null,
        bool expectJsonObject = false,
        CancellationToken cancellationToken = default) =>
        GenerateTextAsync(
            routeOverride,
            systemInstruction,
            userPrompt,
            workspaceId,
            maxOutputTokens,
            temperature,
            expectJsonObject,
            cancellationToken);
}

public interface IAiEmbeddingService
{
    Task<AiEmbeddingResponse> GenerateEmbeddingsAsync(
        IReadOnlyList<string> inputs,
        Guid? workspaceId = null,
        string? modelOverride = null,
        int? dimensionsOverride = null,
        CancellationToken cancellationToken = default);
}

public interface IAiConnectionTestService
{
    Task<AiConnectionTestResult> TestCredentialAndModelsAsync(AiProviderKind providerKind = AiProviderKind.OpenAi, CancellationToken cancellationToken = default);
    Task<AiConnectionTestResult> TestGenerationAsync(AiProviderKind providerKind = AiProviderKind.OpenAi, CancellationToken cancellationToken = default);
    Task<AiConnectionTestResult> TestEmbeddingAsync(AiProviderKind providerKind = AiProviderKind.OpenAi, CancellationToken cancellationToken = default);
}
