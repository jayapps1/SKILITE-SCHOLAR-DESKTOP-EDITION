namespace SkiliteScholar.Domain.AI;

public enum AiAdapterKind
{
    OpenAiNative = 0,
    GeminiNative = 1,
    AnthropicNative = 2,
    OpenAiCompatible = 3,
    OllamaLocal = 4,
    SkiliteCloudManaged = 5
}

public enum AiAuthMethod
{
    BearerApiKey = 0,
    GoogleApiKeyHeader = 1,
    AnthropicApiKeyHeader = 2,
    NoneLocal = 3,
    SkiliteCloudSession = 4
}

public enum AiTaskRole
{
    ResearchAssistant = 0,
    AiDraftGeneration = 1,
    WritingImprovement = 2,
    RagEmbeddings = 3,
    DiagramGeneration = 4,
    MultimodalAnalysis = 5,
    LiteratureReview = 6,
    ResearchMethodology = 7,
    TechnicalDocumentation = 8,
    ManuscriptReview = 9,
    ImageGeneration = 10,
    GeneralGenerationDefault = 11,
    GeneralEmbeddingDefault = 12,
    ResearchPlanning = 13,
    QuestionnaireGeneration = 14,
    ResearchAnalysisAssistance = 15,
    DiagramRefinement = 16,
    QuestionnaireMappingAssistance = 17,
    CitationAssistance = 18
}

/// <summary>
/// Persistent researcher-owned AI provider connection profile.
/// Supports multiple independent connections per provider (e.g. Personal OpenAI, University OpenAI, OpenRouter, Ollama).
/// Secret API keys are NEVER stored in this table; they live exclusively in Windows DPAPI keyed by (ResearcherId, ProfileId).
/// </summary>
public sealed class AiProviderProfile
{
    public const int DefaultTimeoutSeconds = 60;
    public const int DefaultMaxRequestTokens = 4096;
    public const int DefaultMaxConcurrentRequests = 2;

    public Guid Id { get; set; }
    public Guid ResearcherId { get; set; }
    public string ConnectionName { get; set; } = string.Empty;
    public string ProviderPresetId { get; set; } = "openai";
    public AiAdapterKind AdapterKind { get; set; } = AiAdapterKind.OpenAiNative;
    public AiAuthMethod AuthMethod { get; set; } = AiAuthMethod.BearerApiKey;
    public string BaseUrl { get; set; } = "https://api.openai.com/v1";
    public bool AllowInsecureLocalHttp { get; set; }

    public int TimeoutSeconds { get; set; } = DefaultTimeoutSeconds;
    public int MaxRequestTokens { get; set; } = DefaultMaxRequestTokens;
    public int MaxConcurrentRequests { get; set; } = DefaultMaxConcurrentRequests;
    public int? DailyRequestLimit { get; set; } = 200;
    public decimal? MonthlyEstimatedSpendLimitUsd { get; set; } = 25m;
    public bool EnforceLocalLimits { get; set; } = true;

    public bool IsEnabled { get; set; } = true;
    public bool IsDefaultGeneration { get; set; }
    public bool IsDefaultEmbedding { get; set; }

    public AiConnectionStatus LastConnectionStatus { get; set; } = AiConnectionStatus.NotConfigured;
    public string? LastConnectionMessage { get; set; }
    public DateTime? LastTestedUtc { get; set; }

    public int ConfigurationRevision { get; set; } = 1;
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public List<AiModelDefinition> Models { get; set; } = [];
}

/// <summary>
/// Discovered or manually registered model belonging to an <see cref="AiProviderProfile"/>.
/// Capabilities remain explicitly marked unknown (<see cref="CapabilitiesKnown"/> = false) until verified.
/// </summary>
public sealed class AiModelDefinition
{
    public Guid Id { get; set; }
    public Guid ProviderProfileId { get; set; }
    public string ModelId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public bool IsManuallyAdded { get; set; }
    public bool CapabilitiesKnown { get; set; }

    public bool SupportsTextGeneration { get; set; }
    public bool SupportsEmbeddings { get; set; }
    public bool SupportsStreaming { get; set; }
    public bool SupportsImageInput { get; set; }
    public bool SupportsStructuredOutput { get; set; }
    public bool SupportsToolCalling { get; set; }

    public int? MaxContextTokens { get; set; }
    public int? MaxOutputTokens { get; set; }
    public int? EmbeddingDimensions { get; set; }

    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public AiProviderProfile? ProviderProfile { get; set; }
}

/// <summary>
/// Independent routing assignment for each AI task role (account-level default when WorkspaceId is null,
/// or workspace-level override when WorkspaceId is set).
/// </summary>
public sealed class AiModelAssignment
{
    public Guid Id { get; set; }
    public Guid ResearcherId { get; set; }
    public Guid? WorkspaceId { get; set; }
    public AiTaskRole TaskRole { get; set; }
    public Guid ProviderProfileId { get; set; }
    public string ModelId { get; set; } = string.Empty;
    public int ProviderConfigurationRevision { get; set; } = 1;
    public DateTime UpdatedUtc { get; set; }

    public AiProviderProfile? ProviderProfile { get; set; }
}
