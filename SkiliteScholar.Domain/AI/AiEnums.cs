namespace SkiliteScholar.Domain.AI;

public enum AiProviderKind
{
    OpenAi = 0,
    GoogleGemini = 1,
    AnthropicClaude = 2,
    Ollama = 3,
    SkiliteCloud = 4
}

public enum AiConnectionStatus
{
    NotConfigured = 0,
    ConfiguredNotTested = 1,
    ConnectionSuccessful = 2,
    AuthenticationFailed = 3,
    InsufficientAccess = 4,
    RateLimited = 5,
    NetworkUnavailable = 6,
    ModelUnavailable = 7
}

public enum AiOperationType
{
    TextGeneration = 0,
    EmbeddingGeneration = 1,
    ModelListing = 2,
    ConnectionTestGeneration = 3,
    ConnectionTestEmbedding = 4,
    ImageGeneration = 5
}

public enum AiErrorCategory
{
    None = 0,
    NotConfigured = 1,
    AuthenticationFailed = 2,
    InsufficientAccess = 3,
    InsufficientQuota = 4,
    RateLimited = 5,
    NetworkUnavailable = 6,
    Timeout = 7,
    ModelUnavailable = 8,
    InvalidParameters = 9,
    LimitExceeded = 10,
    ProviderError = 11,
    Cancelled = 12,
    UnauthorizedSession = 13,
    InvalidResponse = 14
}

public enum AiUsageMeasurementKind
{
    Measured = 0,
    Estimated = 1,
    Unavailable = 2
}

public enum AiModelCapability
{
    TextGeneration = 0,
    Embedding = 1,
    Other = 2,
    ImageGeneration = 3
}
