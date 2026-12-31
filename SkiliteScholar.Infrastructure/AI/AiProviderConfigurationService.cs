using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.AI;

/// <summary>
/// Manages per-researcher AI provider configuration (models, limits, connection state) in SQLite
/// while delegating secret API key storage exclusively to Windows-protected <see cref="IAiCredentialService"/>.
/// </summary>
public sealed class AiProviderConfigurationService(
    IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser,
    IAiCredentialService credentialService,
    IMemoryCacheService memoryCache,
    TimeProvider timeProvider,
    ILogger<AiProviderConfigurationService> logger) : IAiProviderConfigurationService
{
    private static readonly IReadOnlyList<AiProviderDescriptor> SupportedProviders =
    [
        new(AiProviderKind.OpenAi, "openai", "OpenAI (Personal API)", true, "Official OpenAI API for text generation and embeddings."),
        new(AiProviderKind.GoogleGemini, "gemini", "Google Gemini (Personal API)", true, "Official Google Gemini API for generation, vision, and embeddings."),
        new(AiProviderKind.AnthropicClaude, "anthropic", "Anthropic Claude (Personal API)", true, "Official Anthropic Messages API for generation and vision."),
        new(AiProviderKind.Ollama, "ollama", "Ollama (Local AI)", true, "Local open-weight generation and embedding models via Ollama."),
        new(AiProviderKind.SkiliteCloud, "skilite-cloud", "Skilite Cloud AI (Managed Gateway)", true, "Server-managed AI gateway requiring a linked Skilite Cloud account and server entitlement.")
    ];

    public IReadOnlyList<AiProviderDescriptor> GetSupportedProviders() => SupportedProviders;

    public async Task<AiProviderConfigurationDto> GetForCurrentResearcherAsync(
        AiProviderKind providerKind = AiProviderKind.OpenAi,
        CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await context.AiProviderConfigurations
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.ResearcherId == researcherId && c.ProviderKind == providerKind, cancellationToken)
            .ConfigureAwait(false);

        var hasKey = await credentialService.HasProviderApiKeyAsync(researcherId, GetProviderKey(providerKind), cancellationToken).ConfigureAwait(false);
        var masked = hasKey ? await BuildMaskedHintAsync(researcherId, providerKind, cancellationToken).ConfigureAwait(false) : null;

        if (entity is null)
        {
            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            entity = new AiProviderConfiguration
            {
                Id = Guid.NewGuid(),
                ResearcherId = researcherId,
                ProviderKind = providerKind,
                LastConnectionStatus = hasKey ? AiConnectionStatus.ConfiguredNotTested : AiConnectionStatus.NotConfigured,
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow
            };
        }

        return MapDto(entity, hasKey, masked);
    }

    public async Task<AiProviderConfigurationDto> SaveForCurrentResearcherAsync(
        SaveAiConfigurationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var researcherId = EnsureAuthenticatedResearcher();

        if (request.ProviderKind != AiProviderKind.OpenAi && request.ProviderKind != AiProviderKind.SkiliteCloud)
        {
            throw new NotSupportedException($"Provider \"{request.ProviderKind}\" is not implemented in this release. Select OpenAI or Skilite Cloud AI.");
        }

        if (string.IsNullOrWhiteSpace(request.GenerationModelId))
        {
            throw new ArgumentException("Generation model identifier is required.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.EmbeddingModelId))
        {
            throw new ArgumentException("Embedding model identifier is required.", nameof(request));
        }

        if (request.RequestTimeoutSeconds is < AiProviderConfiguration.MinTimeoutSeconds or > AiProviderConfiguration.MaxTimeoutSeconds)
        {
            throw new ArgumentOutOfRangeException(nameof(request), $"Request timeout must be between {AiProviderConfiguration.MinTimeoutSeconds} and {AiProviderConfiguration.MaxTimeoutSeconds} seconds.");
        }

        if (request.MaxRequestTokens is < AiProviderConfiguration.MinMaxRequestTokens or > AiProviderConfiguration.MaxAllowedRequestTokens)
        {
            throw new ArgumentOutOfRangeException(nameof(request), $"Maximum tokens per request must be between {AiProviderConfiguration.MinMaxRequestTokens} and {AiProviderConfiguration.MaxAllowedRequestTokens}.");
        }

        if (request.MaxConcurrentRequests is < 1 or > AiProviderConfiguration.MaxAllowedConcurrentRequests)
        {
            throw new ArgumentOutOfRangeException(nameof(request), $"Maximum concurrent requests must be between 1 and {AiProviderConfiguration.MaxAllowedConcurrentRequests}.");
        }

        var providerKey = GetProviderKey(request.ProviderKind);
        var keyUpdated = false;
        if (!string.IsNullOrWhiteSpace(request.NewApiKey))
        {
            await credentialService.SaveProviderApiKeyAsync(researcherId, providerKey, request.NewApiKey.Trim(), cancellationToken).ConfigureAwait(false);
            keyUpdated = true;
        }

        var hasKey = await credentialService.HasProviderApiKeyAsync(researcherId, providerKey, cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await context.AiProviderConfigurations
            .FirstOrDefaultAsync(c => c.ResearcherId == researcherId && c.ProviderKind == request.ProviderKind, cancellationToken)
            .ConfigureAwait(false);

        var isNew = entity is null;
        if (entity is null)
        {
            entity = new AiProviderConfiguration
            {
                Id = Guid.NewGuid(),
                ResearcherId = researcherId,
                ProviderKind = request.ProviderKind,
                CreatedUtc = utcNow
            };
            context.AiProviderConfigurations.Add(entity);
        }

        var genModel = request.GenerationModelId.Trim();
        var embModel = request.EmbeddingModelId.Trim();
        var embChanged = !isNew && (!string.Equals(entity.EmbeddingModelId, embModel, StringComparison.OrdinalIgnoreCase)
                                    || entity.EmbeddingDimensions != request.EmbeddingDimensions);
        var modelsChanged = !isNew && (!string.Equals(entity.GenerationModelId, genModel, StringComparison.OrdinalIgnoreCase) || embChanged);

        entity.GenerationModelId = genModel;
        entity.EmbeddingModelId = embModel;
        entity.EmbeddingDimensions = request.EmbeddingDimensions;
        if (embChanged)
        {
            entity.EmbeddingModelRevision++;
        }

        entity.RequestTimeoutSeconds = request.RequestTimeoutSeconds;
        entity.MaxRequestTokens = request.MaxRequestTokens;
        entity.MaxConcurrentRequests = request.MaxConcurrentRequests;
        entity.DailyRequestLimit = request.DailyRequestLimit is > 0 ? request.DailyRequestLimit : null;
        entity.MonthlyEstimatedSpendLimitUsd = request.MonthlyEstimatedSpendLimitUsd is > 0 ? request.MonthlyEstimatedSpendLimitUsd : null;
        entity.EnforceLocalLimits = request.EnforceLocalLimits;

        // Never claim ConnectionSuccessful merely because a key or model was saved!
        if (!hasKey)
        {
            entity.LastConnectionStatus = AiConnectionStatus.NotConfigured;
            entity.LastConnectionMessage = "No API key configured.";
        }
        else if (keyUpdated || modelsChanged || entity.LastConnectionStatus == AiConnectionStatus.NotConfigured)
        {
            entity.LastConnectionStatus = AiConnectionStatus.ConfiguredNotTested;
            entity.LastConnectionMessage = "Credentials saved. Run a connection test to verify connectivity.";
        }

        entity.UpdatedUtc = utcNow;
        entity.ConcurrencyVersion++;

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        memoryCache.InvalidateResearcher(researcherId);

        logger.LogInformation("Saved AI provider configuration ({Provider}, keyUpdated: {KeyUpdated}, embRev: {EmbRev}) for researcher {ResearcherId}",
            request.ProviderKind, keyUpdated, entity.EmbeddingModelRevision, researcherId);

        var masked = hasKey ? await BuildMaskedHintAsync(researcherId, request.ProviderKind, cancellationToken).ConfigureAwait(false) : null;
        return MapDto(entity, hasKey, masked);
    }

    public async Task<AiProviderConfigurationDto> RemoveCredentialsForCurrentResearcherAsync(
        AiProviderKind providerKind = AiProviderKind.OpenAi,
        CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        await credentialService.DeleteProviderApiKeyAsync(researcherId, GetProviderKey(providerKind), cancellationToken).ConfigureAwait(false);

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await context.AiProviderConfigurations
            .FirstOrDefaultAsync(c => c.ResearcherId == researcherId && c.ProviderKind == providerKind, cancellationToken)
            .ConfigureAwait(false);

        if (entity is not null)
        {
            entity.LastConnectionStatus = AiConnectionStatus.NotConfigured;
            entity.LastConnectionMessage = "API credentials removed.";
            entity.LastTestedUtc = null;
            entity.UpdatedUtc = utcNow;
            entity.ConcurrencyVersion++;
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        memoryCache.InvalidateResearcher(researcherId);
        logger.LogInformation("Removed AI credentials ({Provider}) for researcher {ResearcherId}", providerKind, researcherId);
        return await GetForCurrentResearcherAsync(providerKind, cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateConnectionStatusAsync(
        Guid researcherId,
        AiProviderKind providerKind,
        AiConnectionStatus status,
        string message,
        CancellationToken cancellationToken = default)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await context.AiProviderConfigurations
            .FirstOrDefaultAsync(c => c.ResearcherId == researcherId && c.ProviderKind == providerKind, cancellationToken)
            .ConfigureAwait(false);

        if (entity is null)
        {
            entity = new AiProviderConfiguration
            {
                Id = Guid.NewGuid(),
                ResearcherId = researcherId,
                ProviderKind = providerKind,
                CreatedUtc = utcNow
            };
            context.AiProviderConfigurations.Add(entity);
        }

        entity.LastConnectionStatus = status;
        entity.LastConnectionMessage = message.Length > 500 ? message[..500] : message;
        entity.LastTestedUtc = utcNow;
        entity.UpdatedUtc = utcNow;
        entity.ConcurrencyVersion++;

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<EmbeddingModelCompatibilityDescriptor> GetEmbeddingCompatibilityAsync(
        AiProviderKind providerKind = AiProviderKind.OpenAi,
        CancellationToken cancellationToken = default)
    {
        var cfg = await GetForCurrentResearcherAsync(providerKind, cancellationToken).ConfigureAwait(false);
        return new EmbeddingModelCompatibilityDescriptor(cfg.ProviderKind, cfg.EmbeddingModelId, cfg.EmbeddingDimensions, cfg.EmbeddingModelRevision);
    }

    public async Task<AiProviderKind> GetActiveProviderKindAsync(CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        var raw = await credentialService.GetProviderApiKeyAsync(researcherId, "active-provider-choice", cancellationToken).ConfigureAwait(false);
        if (Enum.TryParse<AiProviderKind>(raw, ignoreCase: true, out var parsed) &&
            (parsed == AiProviderKind.OpenAi || parsed == AiProviderKind.SkiliteCloud))
        {
            return parsed;
        }

        // Default to Personal API (OpenAI) and never silently switch providers.
        return AiProviderKind.OpenAi;
    }

    public async Task SetActiveProviderKindAsync(AiProviderKind providerKind, CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        if (providerKind != AiProviderKind.OpenAi && providerKind != AiProviderKind.SkiliteCloud)
        {
            throw new NotSupportedException($"Provider \"{providerKind}\" is not implemented in this release.");
        }

        await credentialService.SaveProviderApiKeyAsync(researcherId, "active-provider-choice", providerKind.ToString(), cancellationToken).ConfigureAwait(false);
    }

    private async Task<string?> BuildMaskedHintAsync(Guid researcherId, AiProviderKind providerKind, CancellationToken cancellationToken)
    {
        var key = await credentialService.GetProviderApiKeyAsync(researcherId, GetProviderKey(providerKind), cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(key)) return null;
        if (key.Length <= 8) return "••••••••";
        return $"{key[..3]}••••••••{key[^4..]}";
    }

    private Guid EnsureAuthenticatedResearcher()
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required for AI configuration.");
        }

        return currentUser.ResearcherId.Value;
    }

    public static string GetProviderKey(AiProviderKind kind) => kind switch
    {
        AiProviderKind.OpenAi => "openai",
        AiProviderKind.GoogleGemini => "gemini",
        AiProviderKind.AnthropicClaude => "anthropic",
        AiProviderKind.Ollama => "ollama",
        AiProviderKind.SkiliteCloud => "skilite-cloud",
        _ => "openai"
    };

    private static AiProviderConfigurationDto MapDto(AiProviderConfiguration e, bool hasKey, string? maskedHint) => new(
        e.Id, e.ResearcherId, e.ProviderKind, hasKey, maskedHint,
        e.GenerationModelId, e.EmbeddingModelId, e.EmbeddingDimensions, e.EmbeddingModelRevision,
        hasKey ? e.LastConnectionStatus : AiConnectionStatus.NotConfigured,
        e.LastConnectionMessage, e.LastTestedUtc,
        e.RequestTimeoutSeconds, e.MaxRequestTokens, e.MaxConcurrentRequests,
        e.DailyRequestLimit, e.MonthlyEstimatedSpendLimitUsd, e.EnforceLocalLimits,
        e.ConcurrencyVersion, e.UpdatedUtc);
}
