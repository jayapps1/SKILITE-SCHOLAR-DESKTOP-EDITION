using System.Diagnostics;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Cloud;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Infrastructure.AI.Adapters;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.AI;

/// <summary>
/// Authoritative catalog of genuinely implemented AI providers and OpenAI-compatible presets.
/// Every entry corresponds to a verified, working protocol adapter.
/// </summary>
public sealed class AiProviderRegistry : IAiProviderRegistry
{
    private static readonly IReadOnlyList<AiProviderDefinition> Definitions =
    [
        new("openai", "OpenAI", AiAdapterKind.OpenAiNative, AiAuthMethod.BearerApiKey,
            "https://api.openai.com/v1", true, true, false, false,
            "Official OpenAI API for text generation and embeddings using your personal or institutional API key.",
            new(true, true, true, true, true, true, true, 128_000, 16_384),
            ["gpt-4o-mini", "gpt-4.1-mini", "gpt-4o", "gpt-4.1"],
            ["text-embedding-3-small", "text-embedding-3-large"]),

        new("gemini", "Google Gemini", AiAdapterKind.GeminiNative, AiAuthMethod.GoogleApiKeyHeader,
            "https://generativelanguage.googleapis.com/v1beta", true, true, false, false,
            "Official Google Gemini REST API (x-goog-api-key) for generation, multimodal input, and embeddings.",
            new(true, true, true, true, true, true, true, 1_000_000, 8192),
            ["gemini-2.5-flash", "gemini-2.5-pro"],
            ["text-embedding-004"]),

        new("anthropic", "Anthropic Claude", AiAdapterKind.AnthropicNative, AiAuthMethod.AnthropicApiKeyHeader,
            "https://api.anthropic.com/v1", true, true, false, false,
            "Official Anthropic Messages API (x-api-key). Supports generation and vision; pair with another provider for RAG embeddings.",
            new(true, false, true, true, true, true, true, 200_000, 8192),
            ["claude-sonnet-4-5", "claude-3-5-haiku-latest"],
            []),

        new("deepseek", "DeepSeek (OpenAI-Compatible)", AiAdapterKind.OpenAiCompatible, AiAuthMethod.BearerApiKey,
            "https://api.deepseek.com/v1", true, true, false, false,
            "DeepSeek API via OpenAI-compatible chat completions protocol.",
            new(true, false, true, false, true, true, true, 64_000, 8192),
            ["deepseek-chat", "deepseek-reasoner"],
            []),

        new("openrouter", "OpenRouter (OpenAI-Compatible)", AiAdapterKind.OpenAiCompatible, AiAuthMethod.BearerApiKey,
            "https://openrouter.ai/api/v1", true, true, false, false,
            "OpenRouter multi-model gateway via OpenAI-compatible protocol.",
            new(true, false, true, true, true, true, true, null, null),
            ["openai/gpt-4o-mini", "anthropic/claude-3.5-sonnet"],
            []),

        new("groq", "Groq (OpenAI-Compatible)", AiAdapterKind.OpenAiCompatible, AiAuthMethod.BearerApiKey,
            "https://api.groq.com/openai/v1", true, true, false, false,
            "High-speed Groq inference via OpenAI-compatible protocol.",
            new(true, false, true, false, true, true, true, 128_000, 8192),
            ["llama-3.3-70b-versatile", "llama-3.1-8b-instant"],
            []),

        new("mistral", "Mistral AI (OpenAI-Compatible)", AiAdapterKind.OpenAiCompatible, AiAuthMethod.BearerApiKey,
            "https://api.mistral.ai/v1", true, true, false, false,
            "Mistral AI generation and embedding models via OpenAI-compatible protocol.",
            new(true, true, true, false, true, true, true, 128_000, 8192),
            ["mistral-small-latest", "mistral-large-latest"],
            ["mistral-embed"]),

        new("custom-openai-compatible", "Custom OpenAI-Compatible Endpoint", AiAdapterKind.OpenAiCompatible, AiAuthMethod.BearerApiKey,
            "https://api.example.com/v1", false, true, false, false,
            "Connect any HTTPS OpenAI-compatible server (or explicitly authorized local HTTP server).",
            new(true, true, true, false, true, false, true, null, null),
            [],
            []),

        new("ollama", "Ollama (Local AI)", AiAdapterKind.OllamaLocal, AiAuthMethod.NoneLocal,
            "http://localhost:11434", false, true, true, false,
            "Run open-weight generation and embedding models locally via Ollama with zero external transmission.",
            new(true, true, true, true, true, false, true, null, null),
            ["llama3.1", "qwen2.5"],
            ["nomic-embed-text"]),

        new("skilite-cloud", "Skilite Cloud AI (Managed)", AiAdapterKind.SkiliteCloudManaged, AiAuthMethod.SkiliteCloudSession,
            "managed://skilite-cloud", false, false, false, true,
            "Managed Skilite Cloud AI gateway authenticated via your linked online account and server subscription entitlement.",
            new(true, true, false, false, true, false, true, 128_000, 4096),
            ["gpt-4o-mini", "gpt-4.1-mini"],
            ["text-embedding-3-small"])
    ];

    public IReadOnlyList<AiProviderDefinition> GetDefinitions() => Definitions;

    public AiProviderDefinition? FindByPresetId(string presetId) =>
        Definitions.FirstOrDefault(d => string.Equals(d.PresetId, presetId, StringComparison.OrdinalIgnoreCase));
}

public sealed class AiProviderFactory(IEnumerable<IAiProviderAdapter> adapters) : IAiProviderFactory
{
    public IAiProviderAdapter GetAdapter(AiAdapterKind adapterKind) =>
        adapters.FirstOrDefault(a => a.AdapterKind == adapterKind)
        ?? throw new NotSupportedException($"No AI protocol adapter registered for {adapterKind}.");
}

public sealed class AiCapabilityValidator : IAiCapabilityValidator
{
    public CapabilityValidationResult ValidateForTask(AiProviderProfileDto profile, AiModelDefinitionDto? model, AiTaskRole taskRole)
    {
        if (!profile.IsEnabled)
        {
            return new CapabilityValidationResult(false, $"Connection \"{profile.ConnectionName}\" is currently disabled.");
        }

        if (taskRole == AiTaskRole.RagEmbeddings)
        {
            if (profile.AdapterKind == AiAdapterKind.AnthropicNative)
            {
                return new CapabilityValidationResult(false, "Anthropic Claude does not provide a native embeddings API. Select OpenAI, Gemini, Ollama, or Skilite Cloud for RAG Embeddings.");
            }
            if (model is { CapabilitiesKnown: true, SupportsEmbeddings: false })
            {
                return new CapabilityValidationResult(false, $"Model \"{model.ModelId}\" is marked as not supporting embeddings.");
            }
        }
        else if (taskRole == AiTaskRole.ImageGeneration)
        {
            if (model is not null && !AiModelRecommendationPolicy.SupportsNativeImageGeneration(profile.AdapterKind, model))
            {
                return new CapabilityValidationResult(false, $"Model \"{model.ModelId}\" does not support native image generation. Select an image-generation model (e.g. gpt-image-1, dall-e-3, imagen-3.0) instead of a text or vision-only model.");
            }
        }
        else if (taskRole == AiTaskRole.MultimodalAnalysis)
        {
            if (model is { CapabilitiesKnown: true, SupportsImageInput: false })
            {
                return new CapabilityValidationResult(false, $"Model \"{model.ModelId}\" does not report image/multimodal input capability.");
            }
        }
        else
        {
            if (model is not null && AiModelRecommendationPolicy.ClassifyGeneralGenerationCompatibility(profile.AdapterKind, profile.ProviderPresetId, model) == AiModelCompatibilityTier.Unsupported)
            {
                return new CapabilityValidationResult(false, $"Model \"{model.ModelId}\" is not a compatible text-generation model.");
            }
            if (model is { CapabilitiesKnown: true, SupportsTextGeneration: false })
            {
                return new CapabilityValidationResult(false, $"Model \"{model.ModelId}\" is marked as not supporting text generation.");
            }
        }

        if (model is { CapabilitiesKnown: false })
        {
            return new CapabilityValidationResult(true, $"Capabilities for \"{model.ModelId}\" are unverified; test the connection to confirm.");
        }

        return new CapabilityValidationResult(true, null);
    }

    public bool AreEmbeddingsCompatible(ExtendedEmbeddingCompatibilityDescriptor existing, ExtendedEmbeddingCompatibilityDescriptor target) =>
        existing.ProviderProfileId == target.ProviderProfileId &&
        existing.AdapterKind == target.AdapterKind &&
        string.Equals(existing.EndpointIdentity, target.EndpointIdentity, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(existing.EmbeddingModelId, target.EmbeddingModelId, StringComparison.OrdinalIgnoreCase) &&
        existing.Dimensions == target.Dimensions &&
        existing.ProviderConfigurationRevision == target.ProviderConfigurationRevision;
}

/// <summary>
/// Manages persistent multi-provider connections, Windows DPAPI credentials scoped per (ResearcherId, ProfileId),
/// safe migration of legacy OpenAI configurations, model discovery, manual model registration, and independent routing.
/// </summary>
public sealed class AiProviderProfileAndRoutingService(
    IDbContextFactory<ScholarDbContext> dbFactory,
    ICurrentUserContext currentUser,
    ISecureCredentialStore credentialStore,
    IAiCredentialService legacyCredentialService,
    ICloudConnectionService cloudConnection,
    IAiProviderRegistry registry,
    IAiProviderFactory adapterFactory,
    IAiCapabilityValidator capabilityValidator,
    TimeProvider timeProvider,
    ILogger<AiProviderProfileAndRoutingService> logger,
    IAiProviderConfigurationService? legacyConfigService = null,
    IAiConfigurationChangeNotifier? configChangeNotifier = null)
    : IAiProviderProfileService, IAiModelDiscoveryService, IAiModelRoutingService
{
    public async Task<IReadOnlyList<AiProviderProfileDto>> ListForCurrentResearcherAsync(CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        await EnsureLegacyOpenAiMigratedAsync(cancellationToken).ConfigureAwait(false);

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var profiles = await db.AiProviderProfiles.AsNoTracking()
            .Include(p => p.Models)
            .Where(p => p.ResearcherId == researcherId)
            .OrderByDescending(p => p.IsDefaultGeneration)
            .ThenBy(p => p.ConnectionName)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var result = new List<AiProviderProfileDto>(profiles.Count);
        foreach (var p in profiles)
        {
            result.Add(await MapProfileDtoAsync(researcherId, p, cancellationToken).ConfigureAwait(false));
        }
        return result;
    }

    public async Task<AiProviderProfileDto?> GetByIdAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var p = await db.AiProviderProfiles.AsNoTracking()
            .Include(x => x.Models)
            .FirstOrDefaultAsync(x => x.Id == profileId && x.ResearcherId == researcherId, cancellationToken)
            .ConfigureAwait(false);
        return p is null ? null : await MapProfileDtoAsync(researcherId, p, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AiProviderProfileDto> SaveProfileAsync(SaveAiProviderProfileRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var researcherId = EnsureAuthenticatedResearcher();

        if (string.IsNullOrWhiteSpace(request.ConnectionName))
        {
            throw new ArgumentException("Connection name is required.", nameof(request));
        }

        var allowLocalHttp = request.AllowInsecureLocalHttp || request.AdapterKind == AiAdapterKind.OllamaLocal;
        var normalizedUrl = request.BaseUrl?.Trim() ?? string.Empty;
        if (request.AdapterKind != AiAdapterKind.SkiliteCloudManaged)
        {
            var (okUrl, clean, err) = EndpointSecurityValidator.ValidateBaseUrl(normalizedUrl, allowLocalHttp);
            if (!okUrl) throw new ArgumentException(err, nameof(request));
            normalizedUrl = clean;
        }
        else
        {
            normalizedUrl = "managed://skilite-cloud";
        }

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        AiProviderProfile? entity = null;
        if (request.ProfileId.HasValue)
        {
            entity = await db.AiProviderProfiles.Include(x => x.Models)
                .FirstOrDefaultAsync(x => x.Id == request.ProfileId.Value && x.ResearcherId == researcherId, cancellationToken)
                .ConfigureAwait(false);
        }

        var isNew = entity is null;
        if (entity is null)
        {
            entity = new AiProviderProfile
            {
                Id = Guid.NewGuid(),
                ResearcherId = researcherId,
                CreatedUtc = utcNow
            };
            db.AiProviderProfiles.Add(entity);
        }

        var endpointChanged = !isNew && !string.Equals(entity.BaseUrl, normalizedUrl, StringComparison.OrdinalIgnoreCase);
        entity.ConnectionName = request.ConnectionName.Trim();
        entity.ProviderPresetId = request.ProviderPresetId.Trim().ToLowerInvariant();
        entity.AdapterKind = request.AdapterKind;
        entity.AuthMethod = request.AuthMethod;
        entity.BaseUrl = normalizedUrl;
        entity.AllowInsecureLocalHttp = allowLocalHttp;
        entity.TimeoutSeconds = Math.Clamp(request.TimeoutSeconds, 10, 300);
        entity.MaxRequestTokens = Math.Clamp(request.MaxRequestTokens, 256, 200_000);
        entity.MaxConcurrentRequests = Math.Clamp(request.MaxConcurrentRequests, 1, 10);
        entity.DailyRequestLimit = request.DailyRequestLimit;
        entity.MonthlyEstimatedSpendLimitUsd = request.MonthlyEstimatedSpendLimitUsd;
        entity.EnforceLocalLimits = request.EnforceLocalLimits;
        entity.IsEnabled = request.IsEnabled;
        entity.UpdatedUtc = utcNow;
        if (endpointChanged) entity.ConfigurationRevision++;

        // Save protected API key strictly per (ResearcherId, ProfileId) via Windows DPAPI.
        if (request.AdapterKind != AiAdapterKind.SkiliteCloudManaged && !string.IsNullOrWhiteSpace(request.NewApiKey))
        {
            var bytes = Encoding.UTF8.GetBytes(request.NewApiKey.Trim());
            try
            {
                await credentialStore.SaveSecretAsync(researcherId, BuildProfileSecretKey(entity.Id), bytes, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Array.Clear(bytes);
            }
            entity.LastConnectionStatus = AiConnectionStatus.ConfiguredNotTested;
            entity.LastConnectionMessage = "Credentials saved locally (DPAPI). Run Test Connection to verify.";
        }
        else if (isNew)
        {
            entity.LastConnectionStatus = request.AdapterKind is AiAdapterKind.OllamaLocal or AiAdapterKind.SkiliteCloudManaged
                ? AiConnectionStatus.ConfiguredNotTested
                : AiConnectionStatus.NotConfigured;
        }

        // Seed suggested models on brand-new profiles (marked unverified until discovered or tested).
        if (isNew && registry.FindByPresetId(entity.ProviderPresetId) is { } def)
        {
            foreach (var gm in def.SuggestedGenerationModels)
            {
                entity.Models.Add(new AiModelDefinition
                {
                    Id = Guid.NewGuid(), ProviderProfileId = entity.Id, ModelId = gm, DisplayName = gm,
                    IsManuallyAdded = false, CapabilitiesKnown = true, SupportsTextGeneration = true,
                    SupportsStructuredOutput = def.DefaultCapabilities.SupportsStructuredOutput,
                    SupportsImageInput = def.DefaultCapabilities.SupportsImageInput,
                    SupportsStreaming = def.DefaultCapabilities.SupportsStreaming,
                    CreatedUtc = utcNow, UpdatedUtc = utcNow
                });
            }
            foreach (var em in def.SuggestedEmbeddingModels)
            {
                entity.Models.Add(new AiModelDefinition
                {
                    Id = Guid.NewGuid(), ProviderProfileId = entity.Id, ModelId = em, DisplayName = em,
                    IsManuallyAdded = false, CapabilitiesKnown = true, SupportsEmbeddings = true,
                    EmbeddingDimensions = em.Contains("3-small", StringComparison.OrdinalIgnoreCase) ? 1536 : (em.Contains("3-large", StringComparison.OrdinalIgnoreCase) ? 3072 : null),
                    CreatedUtc = utcNow, UpdatedUtc = utcNow
                });
            }
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return await MapProfileDtoAsync(researcherId, entity, cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteProfileAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var p = await db.AiProviderProfiles
            .FirstOrDefaultAsync(x => x.Id == profileId && x.ResearcherId == researcherId, cancellationToken)
            .ConfigureAwait(false);
        if (p is null) return;

        db.AiProviderProfiles.Remove(p);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await credentialStore.DeleteSecretAsync(researcherId, BuildProfileSecretKey(profileId), cancellationToken).ConfigureAwait(false);
    }

    public async Task SetEnabledAsync(Guid profileId, bool enabled, CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var p = await db.AiProviderProfiles
            .FirstOrDefaultAsync(x => x.Id == profileId && x.ResearcherId == researcherId, cancellationToken)
            .ConfigureAwait(false) ?? throw new InvalidOperationException("Provider connection not found.");
        p.IsEnabled = enabled;
        p.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SetDefaultAsync(Guid profileId, bool forGeneration, bool forEmbeddings, CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var all = await db.AiProviderProfiles
            .Where(x => x.ResearcherId == researcherId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var target = all.FirstOrDefault(x => x.Id == profileId) ?? throw new InvalidOperationException("Provider connection not found.");
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        if (forGeneration)
        {
            foreach (var p in all) { p.IsDefaultGeneration = p.Id == profileId; p.UpdatedUtc = utcNow; }
        }
        if (forEmbeddings)
        {
            if (target.AdapterKind == AiAdapterKind.AnthropicNative)
            {
                throw new InvalidOperationException("Anthropic Claude does not support native embeddings and cannot be set as the default embedding provider.");
            }
            foreach (var p in all) { p.IsDefaultEmbedding = p.Id == profileId; p.UpdatedUtc = utcNow; }
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<AiModelDefinitionDto> RegisterManualModelAsync(RegisterManualModelRequest request, CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        if (string.IsNullOrWhiteSpace(request.ModelId)) throw new ArgumentException("Model ID is required.");

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var owns = await db.AiProviderProfiles.AsNoTracking()
            .AnyAsync(p => p.Id == request.ProviderProfileId && p.ResearcherId == researcherId, cancellationToken)
            .ConfigureAwait(false);
        if (!owns) throw new UnauthorizedAccessException("Provider connection does not belong to this researcher.");

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var existing = await db.AiModelDefinitions
            .FirstOrDefaultAsync(m => m.ProviderProfileId == request.ProviderProfileId && m.ModelId == request.ModelId.Trim(), cancellationToken)
            .ConfigureAwait(false);

        if (existing is null)
        {
            existing = new AiModelDefinition
            {
                Id = Guid.NewGuid(),
                ProviderProfileId = request.ProviderProfileId,
                ModelId = request.ModelId.Trim(),
                CreatedUtc = utcNow
            };
            db.AiModelDefinitions.Add(existing);
        }

        existing.DisplayName = string.IsNullOrWhiteSpace(request.DisplayName) ? request.ModelId.Trim() : request.DisplayName.Trim();
        existing.IsManuallyAdded = true;
        existing.CapabilitiesKnown = true;
        existing.SupportsTextGeneration = request.SupportsTextGeneration;
        existing.SupportsEmbeddings = request.SupportsEmbeddings;
        existing.SupportsStreaming = request.SupportsStreaming;
        existing.SupportsImageInput = request.SupportsImageInput;
        existing.SupportsStructuredOutput = request.SupportsStructuredOutput;
        existing.SupportsToolCalling = request.SupportsToolCalling;
        existing.MaxContextTokens = request.MaxContextTokens;
        existing.MaxOutputTokens = request.MaxOutputTokens;
        existing.EmbeddingDimensions = request.EmbeddingDimensions;
        existing.UpdatedUtc = utcNow;

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return MapModelDto(existing);
    }

    public async Task RemoveModelAsync(Guid profileId, Guid modelRecordId, CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var owns = await db.AiProviderProfiles.AsNoTracking()
            .AnyAsync(p => p.Id == profileId && p.ResearcherId == researcherId, cancellationToken)
            .ConfigureAwait(false);
        if (!owns) throw new UnauthorizedAccessException("Provider connection does not belong to this researcher.");

        var m = await db.AiModelDefinitions.FirstOrDefaultAsync(x => x.Id == modelRecordId && x.ProviderProfileId == profileId, cancellationToken).ConfigureAwait(false);
        if (m is null) return;
        db.AiModelDefinitions.Remove(m);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AiModelDefinitionDto>> DiscoverAndSyncModelsAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        var profile = await GetByIdAsync(profileId, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Provider connection not found.");

        var cred = await TryReadProfileCredentialAsync(researcherId, profileId, profile.AdapterKind, cancellationToken).ConfigureAwait(false);
        var adapter = adapterFactory.GetAdapter(profile.AdapterKind);
        var discovered = await adapter.DiscoverModelsAsync(profile, cred, TimeSpan.FromSeconds(profile.TimeoutSeconds), cancellationToken).ConfigureAwait(false);

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await db.AiModelDefinitions.Where(m => m.ProviderProfileId == profileId).ToListAsync(cancellationToken).ConfigureAwait(false);

        foreach (var d in discovered)
        {
            var match = existing.FirstOrDefault(e => string.Equals(e.ModelId, d.ModelId, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                db.AiModelDefinitions.Add(new AiModelDefinition
                {
                    Id = Guid.NewGuid(),
                    ProviderProfileId = profileId,
                    ModelId = d.ModelId,
                    DisplayName = d.DisplayName,
                    IsManuallyAdded = false,
                    CapabilitiesKnown = d.CapabilitiesKnown,
                    SupportsTextGeneration = d.SupportsTextGeneration,
                    SupportsEmbeddings = d.SupportsEmbeddings,
                    SupportsStreaming = d.SupportsStreaming,
                    SupportsImageInput = d.SupportsImageInput,
                    SupportsStructuredOutput = d.SupportsStructuredOutput,
                    SupportsToolCalling = d.SupportsToolCalling,
                    MaxContextTokens = d.MaxContextTokens,
                    MaxOutputTokens = d.MaxOutputTokens,
                    EmbeddingDimensions = d.EmbeddingDimensions,
                    CreatedUtc = utcNow,
                    UpdatedUtc = utcNow
                });
            }
            else if (!match.IsManuallyAdded)
            {
                match.DisplayName = d.DisplayName;
                match.CapabilitiesKnown = d.CapabilitiesKnown;
                match.SupportsTextGeneration = d.SupportsTextGeneration;
                match.SupportsEmbeddings = d.SupportsEmbeddings;
                match.UpdatedUtc = utcNow;
            }
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return (await db.AiModelDefinitions.AsNoTracking().Where(m => m.ProviderProfileId == profileId).OrderBy(m => m.ModelId).ToListAsync(cancellationToken).ConfigureAwait(false))
            .Select(MapModelDto).ToList();
    }

    public async Task<ProfileConnectionTestResult> TestConnectionAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        var sw = Stopwatch.StartNew();
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        try
        {
            var models = await DiscoverAndSyncModelsAsync(profileId, cancellationToken).ConfigureAwait(false);
            sw.Stop();

            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var p = await db.AiProviderProfiles.FirstAsync(x => x.Id == profileId && x.ResearcherId == researcherId, cancellationToken).ConfigureAwait(false);
            p.LastConnectionStatus = AiConnectionStatus.ConnectionSuccessful;
            p.LastConnectionMessage = $"Connection verified ({models.Count} model(s) discovered in {sw.ElapsedMilliseconds} ms).";
            p.LastTestedUtc = utcNow;
            p.UpdatedUtc = utcNow;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            return new ProfileConnectionTestResult(true, AiConnectionStatus.ConnectionSuccessful, p.LastConnectionMessage, models.Count, sw.ElapsedMilliseconds, utcNow);
        }
        catch (Exception ex)
        {
            sw.Stop();
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var p = await db.AiProviderProfiles.FirstOrDefaultAsync(x => x.Id == profileId && x.ResearcherId == researcherId, cancellationToken).ConfigureAwait(false);
            var status = ex.Message.Contains("401", StringComparison.Ordinal) ? AiConnectionStatus.AuthenticationFailed : AiConnectionStatus.NetworkUnavailable;
            if (p is not null)
            {
                p.LastConnectionStatus = status;
                p.LastConnectionMessage = ex.Message.Length > 400 ? ex.Message[..400] : ex.Message;
                p.LastTestedUtc = utcNow;
                p.UpdatedUtc = utcNow;
                await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            }

            return new ProfileConnectionTestResult(false, status, ex.Message, 0, sw.ElapsedMilliseconds, utcNow);
        }
    }

    public async Task EnsureLegacyOpenAiMigratedAsync(CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        if (await db.AiProviderProfiles.AsNoTracking().AnyAsync(p => p.ResearcherId == researcherId, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        var legacy = await db.AiProviderConfigurations.AsNoTracking()
            .FirstOrDefaultAsync(c => c.ResearcherId == researcherId && c.ProviderKind == AiProviderKind.OpenAi, cancellationToken)
            .ConfigureAwait(false);
        var legacyKey = await legacyCredentialService.GetProviderApiKeyAsync(researcherId, "openai", cancellationToken).ConfigureAwait(false);

        if (legacy is null && string.IsNullOrWhiteSpace(legacyKey))
        {
            return;
        }

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var profile = new AiProviderProfile
        {
            Id = Guid.NewGuid(),
            ResearcherId = researcherId,
            ConnectionName = "Personal OpenAI",
            ProviderPresetId = "openai",
            AdapterKind = AiAdapterKind.OpenAiNative,
            AuthMethod = AiAuthMethod.BearerApiKey,
            BaseUrl = "https://api.openai.com/v1",
            TimeoutSeconds = legacy?.RequestTimeoutSeconds ?? 60,
            MaxRequestTokens = legacy?.MaxRequestTokens ?? 4096,
            MaxConcurrentRequests = legacy?.MaxConcurrentRequests ?? 2,
            DailyRequestLimit = legacy?.DailyRequestLimit ?? 200,
            MonthlyEstimatedSpendLimitUsd = legacy?.MonthlyEstimatedSpendLimitUsd ?? 25m,
            EnforceLocalLimits = legacy?.EnforceLocalLimits ?? true,
            IsEnabled = true,
            IsDefaultGeneration = true,
            IsDefaultEmbedding = true,
            LastConnectionStatus = legacy?.LastConnectionStatus ?? (!string.IsNullOrWhiteSpace(legacyKey) ? AiConnectionStatus.ConfiguredNotTested : AiConnectionStatus.NotConfigured),
            LastConnectionMessage = legacy?.LastConnectionMessage ?? "Migrated from existing OpenAI configuration.",
            LastTestedUtc = legacy?.LastTestedUtc,
            ConfigurationRevision = 1,
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        };

        var genModel = legacy?.GenerationModelId ?? AiProviderConfiguration.DefaultGenerationModel;
        var embModel = legacy?.EmbeddingModelId ?? AiProviderConfiguration.DefaultEmbeddingModel;

        profile.Models.Add(new AiModelDefinition
        {
            Id = Guid.NewGuid(), ProviderProfileId = profile.Id, ModelId = genModel, DisplayName = genModel,
            CapabilitiesKnown = true, SupportsTextGeneration = true, SupportsStreaming = true, SupportsStructuredOutput = true,
            CreatedUtc = utcNow, UpdatedUtc = utcNow
        });
        profile.Models.Add(new AiModelDefinition
        {
            Id = Guid.NewGuid(), ProviderProfileId = profile.Id, ModelId = embModel, DisplayName = embModel,
            CapabilitiesKnown = true, SupportsEmbeddings = true, EmbeddingDimensions = legacy?.EmbeddingDimensions ?? 1536,
            CreatedUtc = utcNow, UpdatedUtc = utcNow
        });

        db.AiProviderProfiles.Add(profile);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(legacyKey))
        {
            var bytes = Encoding.UTF8.GetBytes(legacyKey);
            try
            {
                await credentialStore.SaveSecretAsync(researcherId, BuildProfileSecretKey(profile.Id), bytes, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Array.Clear(bytes);
            }
        }

        logger.LogInformation("Safely migrated legacy OpenAI configuration for researcher {ResearcherId} into profile {ProfileId}.", researcherId, profile.Id);
    }

    public async Task<string?> TryReadProfileCredentialAsync(Guid researcherId, Guid profileId, AiAdapterKind adapterKind, CancellationToken cancellationToken = default)
    {
        if (adapterKind == AiAdapterKind.SkiliteCloudManaged)
        {
            return await cloudConnection.TryGetProtectedSessionTokenAsync(researcherId, cancellationToken).ConfigureAwait(false);
        }

        if (adapterKind == AiAdapterKind.OllamaLocal)
        {
            return null;
        }

        var bytes = await credentialStore.TryReadSecretAsync(researcherId, BuildProfileSecretKey(profileId), cancellationToken).ConfigureAwait(false);
        if (bytes is null || bytes.Length == 0) return null;
        try { return Encoding.UTF8.GetString(bytes); }
        finally { Array.Clear(bytes); }
    }

    public async Task<IReadOnlyList<AiModelAssignmentDto>> ListAssignmentsAsync(Guid? workspaceId = null, CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var rows = await db.AiModelAssignments.AsNoTracking()
            .Include(a => a.ProviderProfile)
            .Where(a => a.ResearcherId == researcherId && a.WorkspaceId == workspaceId)
            .OrderBy(a => a.TaskRole)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return rows.Where(r => r.ProviderProfile is not null).Select(r =>
        {
            var p = r.ProviderProfile!;
            var disp = registry.FindByPresetId(p.ProviderPresetId)?.DisplayName ?? p.ProviderPresetId;
            return new AiModelAssignmentDto(r.Id, r.TaskRole, r.WorkspaceId, p.Id, p.ConnectionName, disp, p.AdapterKind, r.ModelId, r.ProviderConfigurationRevision, r.UpdatedUtc);
        }).ToList();
    }

    public async Task<AiModelAssignmentDto> SetAssignmentAsync(SetAiModelAssignmentRequest request, CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        if (string.IsNullOrWhiteSpace(request.ModelId)) throw new ArgumentException("Model ID is required.");

        var profile = await GetByIdAsync(request.ProviderProfileId, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Provider connection not found.");

        var model = profile.Models.FirstOrDefault(m => string.Equals(m.ModelId, request.ModelId.Trim(), StringComparison.OrdinalIgnoreCase));
        var validation = capabilityValidator.ValidateForTask(profile, model, request.TaskRole);
        if (!validation.IsValid)
        {
            throw new InvalidOperationException(validation.WarningOrError);
        }

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await db.AiModelAssignments
            .FirstOrDefaultAsync(a => a.ResearcherId == researcherId && a.WorkspaceId == request.WorkspaceId && a.TaskRole == request.TaskRole, cancellationToken)
            .ConfigureAwait(false);

        if (existing is null)
        {
            existing = new AiModelAssignment
            {
                Id = Guid.NewGuid(),
                ResearcherId = researcherId,
                WorkspaceId = request.WorkspaceId,
                TaskRole = request.TaskRole
            };
            db.AiModelAssignments.Add(existing);
        }

        existing.ProviderProfileId = profile.Id;
        existing.ModelId = request.ModelId.Trim();
        existing.ProviderConfigurationRevision = profile.ConfigurationRevision;
        existing.UpdatedUtc = utcNow;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        configChangeNotifier?.NotifyChanged($"Updated assignment for {AiTaskRoleCatalog.GetDisplayName(request.TaskRole)}");

        return new AiModelAssignmentDto(existing.Id, existing.TaskRole, existing.WorkspaceId, profile.Id, profile.ConnectionName, profile.ProviderDisplayName, profile.AdapterKind, existing.ModelId, existing.ProviderConfigurationRevision, utcNow);
    }

    public async Task DeleteAssignmentAsync(AiTaskRole taskRole, Guid? workspaceId = null, CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await db.AiModelAssignments
            .Where(a => a.ResearcherId == researcherId && a.WorkspaceId == workspaceId && a.TaskRole == taskRole)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (existing.Count > 0)
        {
            db.AiModelAssignments.RemoveRange(existing);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            configChangeNotifier?.NotifyChanged($"Reset {AiTaskRoleCatalog.GetDisplayName(taskRole)} to General Default");
        }
    }

    public async Task<int> ResetAllIndependentAssignmentsAsync(Guid? workspaceId = null, CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var rows = await db.AiModelAssignments
            .Where(a => a.ResearcherId == researcherId &&
                        a.WorkspaceId == workspaceId &&
                        a.TaskRole != AiTaskRole.GeneralGenerationDefault &&
                        a.TaskRole != AiTaskRole.GeneralEmbeddingDefault)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (rows.Count == 0) return 0;

        db.AiModelAssignments.RemoveRange(rows);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        configChangeNotifier?.NotifyChanged($"Reset {rows.Count} independent task assignment(s) to General Defaults");
        return rows.Count;
    }

    public async Task<(AiProviderProfileDto Profile, string ModelId)?> ResolveRouteAsync(AiTaskRole taskRole, Guid? workspaceId = null, CancellationToken cancellationToken = default)
    {
        var effective = await ResolveEffectiveRouteAsync(taskRole, workspaceId, cancellationToken).ConfigureAwait(false);
        return effective is null ? null : (effective.Profile, effective.ModelId);
    }

    public async Task<ResolvedAiRouteDto?> ResolveEffectiveRouteAsync(AiTaskRole taskRole, Guid? workspaceId = null, CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        var activeKind = legacyConfigService is not null
            ? await legacyConfigService.GetActiveProviderKindAsync(cancellationToken).ConfigureAwait(false)
            : AiProviderKind.OpenAi;
        var requireManagedCloud = activeKind == AiProviderKind.SkiliteCloud;
        var requireLocalOllama = activeKind == AiProviderKind.Ollama;

        bool MatchesAccessMethod(AiProviderProfileDto p) =>
            requireManagedCloud ? p.AdapterKind == AiAdapterKind.SkiliteCloudManaged :
            requireLocalOllama ? p.AdapterKind == AiAdapterKind.OllamaLocal :
            p.AdapterKind != AiAdapterKind.SkiliteCloudManaged;

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        // 1. Check explicit independent task assignment (workspace-scoped, then account-scoped).
        AiModelAssignment? assignment = null;
        if (!AiTaskRoleCatalog.IsGeneralDefaultSlot(taskRole))
        {
            if (workspaceId.HasValue)
            {
                assignment = await db.AiModelAssignments.AsNoTracking()
                    .FirstOrDefaultAsync(a => a.ResearcherId == researcherId && a.WorkspaceId == workspaceId && a.TaskRole == taskRole, cancellationToken)
                    .ConfigureAwait(false);
            }

            assignment ??= await db.AiModelAssignments.AsNoTracking()
                .FirstOrDefaultAsync(a => a.ResearcherId == researcherId && a.WorkspaceId == null && a.TaskRole == taskRole, cancellationToken)
                .ConfigureAwait(false);

            if (assignment is not null)
            {
                var p = await GetByIdAsync(assignment.ProviderProfileId, cancellationToken).ConfigureAwait(false);
                if (p is { IsEnabled: true } && MatchesAccessMethod(p))
                {
                    var isTextGenTask = taskRole is not AiTaskRole.RagEmbeddings and not AiTaskRole.ImageGeneration;
                    var supportsSysInstr = !isTextGenTask || AiModelRecommendationPolicy.SupportsSystemInstructions(p.AdapterKind, assignment.ModelId);
                    if (supportsSysInstr)
                    {
                        var m = p.Models.FirstOrDefault(x => string.Equals(x.ModelId, assignment.ModelId, StringComparison.OrdinalIgnoreCase));
                        var tier = m is null
                            ? AiModelCompatibilityTier.RequiresVerification
                            : AiModelRecommendationPolicy.ClassifyGeneralGenerationCompatibility(p.AdapterKind, p.ProviderPresetId, m);
                        return new ResolvedAiRouteDto(p, assignment.ModelId, true, "Independent Assignment", tier);
                    }

                    // Batch 6A.3 (API-19): Safely reconcile obsolete legacy incompatible task assignment
                    // (e.g. historical antigravity-preview-05-2026 row) so it inherits GeneralGenerationDefault.
                    logger.LogInformation(
                        "Reconciling incompatible legacy assignment {ModelId} for task {TaskRole}; falling back to General Default.",
                        assignment.ModelId, taskRole);
                }
            }
        }

        // 2. Check authoritative General Default slot (GeneralEmbeddingDefault vs GeneralGenerationDefault).
        if (taskRole != AiTaskRole.ImageGeneration)
        {
            var generalSlot = taskRole is AiTaskRole.RagEmbeddings or AiTaskRole.GeneralEmbeddingDefault
                ? AiTaskRole.GeneralEmbeddingDefault
                : AiTaskRole.GeneralGenerationDefault;

            var generalAssignment = await db.AiModelAssignments.AsNoTracking()
                .FirstOrDefaultAsync(a => a.ResearcherId == researcherId && a.WorkspaceId == null && a.TaskRole == generalSlot, cancellationToken)
                .ConfigureAwait(false);

            if (generalAssignment is not null)
            {
                var gp = await GetByIdAsync(generalAssignment.ProviderProfileId, cancellationToken).ConfigureAwait(false);
                if (gp is { IsEnabled: true } && MatchesAccessMethod(gp))
                {
                    var gm = gp.Models.FirstOrDefault(x => string.Equals(x.ModelId, generalAssignment.ModelId, StringComparison.OrdinalIgnoreCase));
                    var tier = gm is null
                        ? AiModelCompatibilityTier.RequiresVerification
                        : AiModelRecommendationPolicy.ClassifyGeneralGenerationCompatibility(gp.AdapterKind, gp.ProviderPresetId, gm);
                    return new ResolvedAiRouteDto(gp, generalAssignment.ModelId, false, "General Default", tier);
                }
            }
        }

        // 3. Fall back to explicit default profile strictly within the active access method
        //    using capability-aware confirmed recommendation (never alphabetical FirstOrDefault).
        var profiles = await ListForCurrentResearcherAsync(cancellationToken).ConfigureAwait(false);
        var scopedProfiles = profiles
            .Where(p => p.IsEnabled && MatchesAccessMethod(p))
            .ToList();

        if (taskRole == AiTaskRole.ImageGeneration)
        {
            foreach (var imgProfile in scopedProfiles.OrderByDescending(p => p.IsDefaultGeneration))
            {
                var imgModel = AiModelRecommendationPolicy.FilterNativeImageGenerationModels(imgProfile.AdapterKind, imgProfile.Models).FirstOrDefault();
                if (imgModel is not null)
                {
                    return new ResolvedAiRouteDto(imgProfile, imgModel.ModelId, false, "General Default (Image)", AiModelCompatibilityTier.ConfirmedCompatible);
                }
            }
            return null;
        }

        var def = taskRole is AiTaskRole.RagEmbeddings or AiTaskRole.GeneralEmbeddingDefault
            ? scopedProfiles.FirstOrDefault(p => p.IsDefaultEmbedding)
            : scopedProfiles.FirstOrDefault(p => p.IsDefaultGeneration);
        if (def is null) return null;

        var selectedModel = taskRole is AiTaskRole.RagEmbeddings or AiTaskRole.GeneralEmbeddingDefault
            ? AiModelRecommendationPolicy.SelectRecommendedEmbeddingModel(def.AdapterKind, def.Models)
            : AiModelRecommendationPolicy.SelectRecommendedGenerationModel(def.AdapterKind, def.ProviderPresetId, def.Models);

        if (selectedModel is null || string.IsNullOrWhiteSpace(selectedModel.ModelId)) return null;

        var resolvedTier = taskRole is AiTaskRole.RagEmbeddings or AiTaskRole.GeneralEmbeddingDefault
            ? AiModelCompatibilityTier.ConfirmedCompatible
            : AiModelRecommendationPolicy.ClassifyGeneralGenerationCompatibility(def.AdapterKind, def.ProviderPresetId, selectedModel);

        return new ResolvedAiRouteDto(def, selectedModel.ModelId, false, "General Default", resolvedTier);
    }

    public async Task<ExtendedEmbeddingCompatibilityDescriptor?> GetActiveEmbeddingCompatibilityAsync(Guid? workspaceId = null, CancellationToken cancellationToken = default)
    {
        var route = await ResolveRouteAsync(AiTaskRole.RagEmbeddings, workspaceId, cancellationToken).ConfigureAwait(false);
        if (route is null) return null;

        var (profile, modelId) = route.Value;
        var model = profile.Models.FirstOrDefault(m => string.Equals(m.ModelId, modelId, StringComparison.OrdinalIgnoreCase));
        return new ExtendedEmbeddingCompatibilityDescriptor(
            profile.Id, profile.BaseUrl, profile.AdapterKind, modelId, model?.EmbeddingDimensions, profile.ConfigurationRevision);
    }

    private async Task<AiProviderProfileDto> MapProfileDtoAsync(Guid researcherId, AiProviderProfile p, CancellationToken ct)
    {
        var cred = await TryReadProfileCredentialAsync(researcherId, p.Id, p.AdapterKind, ct).ConfigureAwait(false);
        var hasCred = !string.IsNullOrWhiteSpace(cred);
        string? masked = hasCred ? (cred!.Length <= 8 ? "••••••••" : $"{cred[..3]}••••••••{cred[^4..]}") : null;
        var disp = registry.FindByPresetId(p.ProviderPresetId)?.DisplayName ?? p.ProviderPresetId;

        return new AiProviderProfileDto(
            p.Id, p.ResearcherId, p.ConnectionName, p.ProviderPresetId, disp,
            p.AdapterKind, p.AuthMethod, p.BaseUrl, p.AllowInsecureLocalHttp,
            hasCred, masked, p.TimeoutSeconds, p.MaxRequestTokens, p.MaxConcurrentRequests,
            p.DailyRequestLimit, p.MonthlyEstimatedSpendLimitUsd, p.EnforceLocalLimits,
            p.IsEnabled, p.IsDefaultGeneration, p.IsDefaultEmbedding,
            p.LastConnectionStatus, p.LastConnectionMessage, p.LastTestedUtc,
            p.ConfigurationRevision,
            p.Models.OrderBy(m => m.ModelId, StringComparer.OrdinalIgnoreCase).Select(MapModelDto).ToList());
    }

    private static AiModelDefinitionDto MapModelDto(AiModelDefinition m) => new(
        m.Id, m.ProviderProfileId, m.ModelId, m.DisplayName, m.IsManuallyAdded, m.CapabilitiesKnown,
        m.SupportsTextGeneration, m.SupportsEmbeddings, m.SupportsStreaming, m.SupportsImageInput,
        m.SupportsStructuredOutput, m.SupportsToolCalling, m.MaxContextTokens, m.MaxOutputTokens, m.EmbeddingDimensions);

    private Guid EnsureAuthenticatedResearcher()
    {
        if (currentUser.IsGuest)
        {
            throw new UnauthorizedAccessException(FeatureAccessPolicy.GuestAiRestrictionMessage);
        }

        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        }
        return currentUser.ResearcherId.Value;
    }

    private static string BuildProfileSecretKey(Guid profileId) => $"ai-profile-{profileId:N}";
}
