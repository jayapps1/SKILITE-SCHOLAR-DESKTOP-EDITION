using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Cloud;
using SkiliteScholar.Domain.AI;

namespace SkiliteScholar.Infrastructure.Cloud;

/// <summary>
/// Managed Skilite Cloud AI provider implementing the existing provider-independent <see cref="IAiProvider"/> contract.
/// Routes requests through <see cref="ICloudAiGatewayClient"/> using the researcher's revocable device session token.
/// Never receives, stores, or touches any upstream vendor API key.
/// </summary>
public sealed class SkiliteCloudProvider(ICloudAiGatewayClient gatewayClient) : IAiProvider
{
    public AiProviderKind ProviderKind => AiProviderKind.SkiliteCloud;
    public string ProviderKey => "skilite-cloud";

    public Task<IReadOnlyList<AiModelDescriptor>> ListModelsAsync(
        string apiKey,
        TimeSpan timeout,
        CancellationToken cancellationToken = default) =>
        gatewayClient.GetManagedModelsAsync(apiKey, cancellationToken);

    public Task<AiGenerationResponse> GenerateTextAsync(
        string apiKey,
        AiGenerationRequest request,
        TimeSpan timeout,
        CancellationToken cancellationToken = default) =>
        gatewayClient.GenerateTextAsync(apiKey, request, timeout, cancellationToken);

    public Task<AiEmbeddingResponse> GenerateEmbeddingsAsync(
        string apiKey,
        AiEmbeddingRequest request,
        TimeSpan timeout,
        CancellationToken cancellationToken = default) =>
        gatewayClient.GenerateEmbeddingsAsync(apiKey, request, timeout, cancellationToken);
}
