using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Domain.AI;

namespace SkiliteScholar.Infrastructure.AI;

/// <summary>
/// Retrieves and briefly caches non-sensitive provider model catalogs per researcher.
/// Never caches API keys, prompts, or responses.
/// </summary>
public sealed class AiModelCatalogService(
    IEnumerable<IAiProvider> providers,
    IAiProviderConfigurationService configService,
    IAiCredentialService credentialService,
    ICurrentUserContext currentUser,
    IMemoryCacheService memoryCache,
    ILogger<AiModelCatalogService> logger) : IAiModelCatalogService
{
    private static readonly IReadOnlyList<AiModelDescriptor> OpenAiFallbackModels =
    [
        new("gpt-4o-mini", AiModelCapability.TextGeneration, "openai"),
        new("gpt-4.1-mini", AiModelCapability.TextGeneration, "openai"),
        new("gpt-4.1-nano", AiModelCapability.TextGeneration, "openai"),
        new("gpt-4o", AiModelCapability.TextGeneration, "openai"),
        new("gpt-4.1", AiModelCapability.TextGeneration, "openai"),
        new("text-embedding-3-small", AiModelCapability.Embedding, "openai", 1536),
        new("text-embedding-3-large", AiModelCapability.Embedding, "openai", 3072)
    ];

    public IReadOnlyList<AiModelDescriptor> GetKnownFallbackModels(AiProviderKind providerKind = AiProviderKind.OpenAi) =>
        providerKind == AiProviderKind.OpenAi ? OpenAiFallbackModels : [];

    public async Task<IReadOnlyList<AiModelDescriptor>> GetModelsAsync(
        bool forceRefresh = false,
        AiProviderKind providerKind = AiProviderKind.OpenAi,
        CancellationToken cancellationToken = default)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked session is required to query AI models.");
        }

        var researcherId = currentUser.ResearcherId.Value;
        var provider = providers.FirstOrDefault(p => p.ProviderKind == providerKind)
            ?? throw new NotSupportedException($"AI provider \"{providerKind}\" is not implemented in this release.");

        var cacheKey = $"ai:models:{researcherId:N}:{providerKind}";
        if (forceRefresh)
        {
            memoryCache.Remove(cacheKey);
        }

        var apiKey = await credentialService.GetProviderApiKeyAsync(researcherId, provider.ProviderKey, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return GetKnownFallbackModels(providerKind);
        }

        var cfg = await configService.GetForCurrentResearcherAsync(providerKind, cancellationToken).ConfigureAwait(false);
        var timeout = TimeSpan.FromSeconds(Math.Clamp(cfg.RequestTimeoutSeconds, AiProviderConfiguration.MinTimeoutSeconds, AiProviderConfiguration.MaxTimeoutSeconds));

        return await memoryCache.GetOrCreateAsync(
            cacheKey,
            async ct =>
            {
                var live = await provider.ListModelsAsync(apiKey, timeout, ct).ConfigureAwait(false);
                logger.LogInformation("Loaded {Count} models from {Provider} for researcher {ResearcherId}", live.Count, providerKind, researcherId);
                return live.Count > 0 ? live : GetKnownFallbackModels(providerKind);
            },
            new MemoryCacheEntryOptions
            {
                ResearcherId = researcherId,
                AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(15),
                Size = 2
            },
            cancellationToken).ConfigureAwait(false);
    }
}
