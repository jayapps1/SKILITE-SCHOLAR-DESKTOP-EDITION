using SkiliteScholar.Domain.AI;

namespace SkiliteScholar.Application.AI;

public sealed record AiImageGenerationRequest(
    Guid ResearcherId,
    Guid WorkspaceId,
    string Prompt,
    string? Size = "1024x1024",
    string? ModelIdOverride = null,
    Guid? ProviderProfileIdOverride = null,
    bool ResearcherAuthorizedExternalTransmission = false);

public sealed record AiImageGenerationResult(
    bool Succeeded,
    string? AssetRelativePath,
    string? MimeType,
    byte[]? ImageBytes,
    string? ProviderDisplayName,
    string? ModelId,
    DateTime GeneratedUtc,
    bool IsAiGeneratedIllustration,
    string AcademicIntegrityNotice,
    AiErrorCategory ErrorCategory = AiErrorCategory.None,
    string? ErrorMessage = null);

/// <summary>
/// Provider-specific native raster image generation contract.
/// Strictly separate from vision/image input and from structured Mermaid diagram generation.
/// </summary>
public interface IAiImageGenerationAdapter
{
    AiAdapterKind AdapterKind { get; }
    bool SupportsNativeImageGeneration { get; }

    Task<AiImageGenerationResult> GenerateImageAsync(
        AiProviderProfileDto profile,
        string? credential,
        string modelId,
        AiImageGenerationRequest request,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Authoritative workspace-scoped native image generation service with capability validation,
/// explicit provenance, and academic integrity labelling.
/// </summary>
public interface IAiImageGenerationService
{
    Task<AiImageGenerationResult> GenerateIllustrationAsync(
        AiImageGenerationRequest request,
        CancellationToken cancellationToken = default);
}
