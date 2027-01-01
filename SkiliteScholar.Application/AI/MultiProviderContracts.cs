using SkiliteScholar.Domain.AI;

namespace SkiliteScholar.Application.AI;

public sealed record AiProviderCapabilities(
    bool SupportsTextGeneration,
    bool SupportsEmbeddings,
    bool SupportsStreaming,
    bool SupportsImageInput,
    bool SupportsStructuredOutput,
    bool SupportsToolCalling,
    bool SupportsModelDiscovery,
    int? DefaultContextTokens = null,
    int? DefaultMaxOutputTokens = null);

public sealed record AiProviderDefinition(
    string PresetId,
    string DisplayName,
    AiAdapterKind AdapterKind,
    AiAuthMethod DefaultAuthMethod,
    string DefaultBaseUrl,
    bool RequiresApiKey,
    bool AllowsCustomBaseUrl,
    bool IsLocalProvider,
    bool IsManagedCloudProvider,
    string Description,
    AiProviderCapabilities DefaultCapabilities,
    IReadOnlyList<string> SuggestedGenerationModels,
    IReadOnlyList<string> SuggestedEmbeddingModels);

public sealed record AiModelDefinitionDto(
    Guid Id,
    Guid ProviderProfileId,
    string ModelId,
    string DisplayName,
    bool IsManuallyAdded,
    bool CapabilitiesKnown,
    bool SupportsTextGeneration,
    bool SupportsEmbeddings,
    bool SupportsStreaming,
    bool SupportsImageInput,
    bool SupportsStructuredOutput,
    bool SupportsToolCalling,
    int? MaxContextTokens,
    int? MaxOutputTokens,
    int? EmbeddingDimensions)
{
    public string CapabilitySummary
    {
        get
        {
            if (!CapabilitiesKnown) return "Capabilities unverified";
            var tags = new List<string>();
            if (SupportsTextGeneration) tags.Add("Text");
            if (SupportsEmbeddings) tags.Add("Embeddings");
            if (SupportsStructuredOutput) tags.Add("JSON");
            if (SupportsImageInput) tags.Add("Vision");
            if (SupportsToolCalling) tags.Add("Tools");
            return tags.Count == 0 ? "Unclassified" : string.Join(" · ", tags);
        }
    }
}

public sealed record AiProviderProfileDto(
    Guid Id,
    Guid ResearcherId,
    string ConnectionName,
    string ProviderPresetId,
    string ProviderDisplayName,
    AiAdapterKind AdapterKind,
    AiAuthMethod AuthMethod,
    string BaseUrl,
    bool AllowInsecureLocalHttp,
    bool HasCredentialConfigured,
    string? MaskedCredentialHint,
    int TimeoutSeconds,
    int MaxRequestTokens,
    int MaxConcurrentRequests,
    int? DailyRequestLimit,
    decimal? MonthlyEstimatedSpendLimitUsd,
    bool EnforceLocalLimits,
    bool IsEnabled,
    bool IsDefaultGeneration,
    bool IsDefaultEmbedding,
    AiConnectionStatus LastConnectionStatus,
    string? LastConnectionMessage,
    DateTime? LastTestedUtc,
    int ConfigurationRevision,
    IReadOnlyList<AiModelDefinitionDto> Models)
{
    public string StatusBadgeText => !IsEnabled
        ? "Disabled"
        : LastConnectionStatus switch
        {
            AiConnectionStatus.ConnectionSuccessful => "Connected",
            AiConnectionStatus.ConfiguredNotTested => "Not Connected",
            AiConnectionStatus.AuthenticationFailed or AiConnectionStatus.InsufficientAccess
                or AiConnectionStatus.NetworkUnavailable or AiConnectionStatus.ModelUnavailable
                or AiConnectionStatus.RateLimited => "Connection Failed",
            _ => "Not Connected"
        };

    public string RoleSummaryText => IsDefaultGeneration
        ? (IsDefaultEmbedding ? "General default (Generation & Embeddings)" : "General default")
        : IsDefaultEmbedding
            ? "Default for Embeddings"
            : "Available for custom tasks";

    public string DefaultBadgeText => (IsDefaultGeneration, IsDefaultEmbedding) switch
    {
        (true, true) => "Default Generation & Embeddings",
        (true, false) => "Default Generation",
        (false, true) => "Default Embeddings",
        _ => string.Empty
    };
}

public sealed record SaveAiProviderProfileRequest(
    Guid? ProfileId,
    string ConnectionName,
    string ProviderPresetId,
    AiAdapterKind AdapterKind,
    AiAuthMethod AuthMethod,
    string BaseUrl,
    bool AllowInsecureLocalHttp,
    string? NewApiKey,
    int TimeoutSeconds = 60,
    int MaxRequestTokens = 4096,
    int MaxConcurrentRequests = 2,
    int? DailyRequestLimit = 200,
    decimal? MonthlyEstimatedSpendLimitUsd = 25m,
    bool EnforceLocalLimits = true,
    bool IsEnabled = true);

public sealed record RegisterManualModelRequest(
    Guid ProviderProfileId,
    string ModelId,
    string? DisplayName,
    bool SupportsTextGeneration,
    bool SupportsEmbeddings,
    bool SupportsStreaming = false,
    bool SupportsImageInput = false,
    bool SupportsStructuredOutput = false,
    bool SupportsToolCalling = false,
    int? MaxContextTokens = null,
    int? MaxOutputTokens = null,
    int? EmbeddingDimensions = null);

public sealed record AiModelAssignmentDto(
    Guid Id,
    AiTaskRole TaskRole,
    Guid? WorkspaceId,
    Guid ProviderProfileId,
    string ConnectionName,
    string ProviderDisplayName,
    AiAdapterKind AdapterKind,
    string ModelId,
    int ProviderConfigurationRevision,
    DateTime UpdatedUtc);

public sealed record SetAiModelAssignmentRequest(
    AiTaskRole TaskRole,
    Guid ProviderProfileId,
    string ModelId,
    Guid? WorkspaceId = null);

/// <summary>
/// Extended RAG embedding compatibility descriptor including provider profile &amp; endpoint identity
/// so incompatible embedding vectors are never silently mixed.
/// </summary>
public sealed record ExtendedEmbeddingCompatibilityDescriptor(
    Guid ProviderProfileId,
    string EndpointIdentity,
    AiAdapterKind AdapterKind,
    string EmbeddingModelId,
    int? Dimensions,
    int ProviderConfigurationRevision);

public sealed record CapabilityValidationResult(bool IsValid, string? WarningOrError);

public sealed record ProfileConnectionTestResult(
    bool Succeeded,
    AiConnectionStatus Status,
    string Message,
    int DiscoveredModelCount,
    long DurationMs,
    DateTime TestedUtc);

/// <summary>
/// Protocol adapter interface implemented by OpenAI, Gemini, Anthropic, OpenAI-Compatible, Ollama, and Skilite Cloud adapters.
/// </summary>
public interface IAiProviderAdapter
{
    AiAdapterKind AdapterKind { get; }

    Task<IReadOnlyList<AiModelDefinitionDto>> DiscoverModelsAsync(
        AiProviderProfileDto profile,
        string? credential,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);

    Task<AiGenerationResponse> GenerateTextAsync(
        AiProviderProfileDto profile,
        string? credential,
        AiGenerationRequest request,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Optional incremental streaming generation hook. Providers that support streaming (e.g., OpenAI-compatible SSE,
    /// Ollama NDJSON) invoke <paramref name="onDelta"/> as content arrives and preserve received partial text on
    /// interruption. Non-streaming providers cleanly fall back to <see cref="GenerateTextAsync"/>.
    /// </summary>
    Task<AiGenerationResponse> GenerateTextStreamingAsync(
        AiProviderProfileDto profile,
        string? credential,
        AiGenerationRequest request,
        TimeSpan timeout,
        Func<string, CancellationToken, Task>? onDelta,
        CancellationToken cancellationToken = default) =>
        GenerateTextAsync(profile, credential, request, timeout, cancellationToken);

    Task<AiEmbeddingResponse> GenerateEmbeddingsAsync(
        AiProviderProfileDto profile,
        string? credential,
        AiEmbeddingRequest request,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);
}

public interface IAiProviderRegistry
{
    IReadOnlyList<AiProviderDefinition> GetDefinitions();
    AiProviderDefinition? FindByPresetId(string presetId);
}

public interface IAiProviderFactory
{
    IAiProviderAdapter GetAdapter(AiAdapterKind adapterKind);
}

public interface IAiProviderProfileService
{
    Task<IReadOnlyList<AiProviderProfileDto>> ListForCurrentResearcherAsync(CancellationToken cancellationToken = default);
    Task<AiProviderProfileDto?> GetByIdAsync(Guid profileId, CancellationToken cancellationToken = default);
    Task<AiProviderProfileDto> SaveProfileAsync(SaveAiProviderProfileRequest request, CancellationToken cancellationToken = default);
    Task DeleteProfileAsync(Guid profileId, CancellationToken cancellationToken = default);
    Task SetEnabledAsync(Guid profileId, bool enabled, CancellationToken cancellationToken = default);
    Task SetDefaultAsync(Guid profileId, bool forGeneration, bool forEmbeddings, CancellationToken cancellationToken = default);
    Task<AiModelDefinitionDto> RegisterManualModelAsync(RegisterManualModelRequest request, CancellationToken cancellationToken = default);
    Task RemoveModelAsync(Guid profileId, Guid modelRecordId, CancellationToken cancellationToken = default);
    Task<ProfileConnectionTestResult> TestConnectionAsync(Guid profileId, CancellationToken cancellationToken = default);
    Task EnsureLegacyOpenAiMigratedAsync(CancellationToken cancellationToken = default);
    Task<string?> TryReadProfileCredentialAsync(Guid researcherId, Guid profileId, AiAdapterKind adapterKind, CancellationToken cancellationToken = default);
}

public interface IAiModelDiscoveryService
{
    Task<IReadOnlyList<AiModelDefinitionDto>> DiscoverAndSyncModelsAsync(Guid profileId, CancellationToken cancellationToken = default);
}

public interface IAiCapabilityValidator
{
    CapabilityValidationResult ValidateForTask(AiProviderProfileDto profile, AiModelDefinitionDto? model, AiTaskRole taskRole);
    bool AreEmbeddingsCompatible(ExtendedEmbeddingCompatibilityDescriptor existing, ExtendedEmbeddingCompatibilityDescriptor target);
}

public sealed record ResolvedAiRouteDto(
    AiProviderProfileDto Profile,
    string ModelId,
    bool IsIndependentAssignment,
    string RoutingSourceLabel,
    AiModelCompatibilityTier CompatibilityTier,
    string? CompatibilityWarning = null);

public sealed record AiConfigurationChangedEventArgs(string Reason, DateTime ChangedUtc);

/// <summary>
/// Lightweight application-wide change notifier so General Settings, Research Writer,
/// AI Providers, and Health &amp; Usage synchronize automatically whenever AI configuration changes.
/// </summary>
public interface IAiConfigurationChangeNotifier
{
    event EventHandler<AiConfigurationChangedEventArgs>? Changed;
    void NotifyChanged(string reason);
}

public sealed class AiConfigurationChangeNotifier : IAiConfigurationChangeNotifier
{
    public event EventHandler<AiConfigurationChangedEventArgs>? Changed;

    public void NotifyChanged(string reason) =>
        Changed?.Invoke(this, new AiConfigurationChangedEventArgs(reason, DateTime.UtcNow));
}

public interface IAiModelRoutingService
{
    Task<IReadOnlyList<AiModelAssignmentDto>> ListAssignmentsAsync(Guid? workspaceId = null, CancellationToken cancellationToken = default);
    Task<AiModelAssignmentDto> SetAssignmentAsync(SetAiModelAssignmentRequest request, CancellationToken cancellationToken = default);
    Task<(AiProviderProfileDto Profile, string ModelId)?> ResolveRouteAsync(AiTaskRole taskRole, Guid? workspaceId = null, CancellationToken cancellationToken = default);
    Task<ExtendedEmbeddingCompatibilityDescriptor?> GetActiveEmbeddingCompatibilityAsync(Guid? workspaceId = null, CancellationToken cancellationToken = default);

    Task DeleteAssignmentAsync(AiTaskRole taskRole, Guid? workspaceId = null, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    Task<int> ResetAllIndependentAssignmentsAsync(Guid? workspaceId = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(0);

    async Task<ResolvedAiRouteDto?> ResolveEffectiveRouteAsync(AiTaskRole taskRole, Guid? workspaceId = null, CancellationToken cancellationToken = default)
    {
        var route = await ResolveRouteAsync(taskRole, workspaceId, cancellationToken).ConfigureAwait(false);
        if (route is null) return null;
        var model = route.Value.Profile.Models.FirstOrDefault(m => string.Equals(m.ModelId, route.Value.ModelId, StringComparison.OrdinalIgnoreCase));
        var tier = model is null
            ? AiModelCompatibilityTier.RequiresVerification
            : AiModelRecommendationPolicy.ClassifyGeneralGenerationCompatibility(route.Value.Profile.AdapterKind, route.Value.Profile.ProviderPresetId, model);
        return new ResolvedAiRouteDto(route.Value.Profile, route.Value.ModelId, false, "General Default", tier);
    }
}
