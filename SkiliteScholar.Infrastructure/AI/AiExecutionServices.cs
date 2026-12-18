using System.Diagnostics;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Domain.AI;

namespace SkiliteScholar.Infrastructure.AI;

/// <summary>
/// Orchestrates researcher-authorized AI text generation, embedding generation, and explicit
/// connectivity tests: enforces session/workspace ownership, local limits, concurrency slots,
/// usage accounting, and stale-response rejection on logout or researcher switch.
/// </summary>
public sealed class AiExecutionService(
    IEnumerable<IAiProvider> providers,
    IAiProviderConfigurationService configService,
    IAiModelCatalogService modelCatalogService,
    IAiCredentialService credentialService,
    IAiRequestPolicy requestPolicy,
    IAiUsageService usageService,
    ICurrentUserContext currentUser,
    TimeProvider timeProvider,
    ILogger<AiExecutionService> logger) : IAiGenerationService, IAiEmbeddingService, IAiConnectionTestService
{
    public async Task<AiGenerationResponse> GenerateTextAsync(
        string systemInstruction,
        string userPrompt,
        Guid? workspaceId = null,
        string? modelOverride = null,
        int? maxOutputTokens = null,
        float? temperature = null,
        bool expectJsonObject = false,
        CancellationToken cancellationToken = default)
    {
        if (currentUser.IsGuest)
        {
            return new AiGenerationResponse(
                false,
                Guid.NewGuid(),
                string.Empty,
                modelOverride,
                null,
                0,
                0,
                AiUsageMeasurementKind.Unavailable,
                null,
                null,
                0,
                AiErrorCategory.UnauthorizedSession,
                FeatureAccessPolicy.GuestAiRestrictionMessage,
                timeProvider.GetUtcNow().UtcDateTime);
        }

        var activeProvider = await configService.GetActiveProviderKindAsync(cancellationToken).ConfigureAwait(false);
        return await ExecuteGenerationCoreAsync(
            activeProvider,
            AiOperationType.TextGeneration,
            systemInstruction,
            userPrompt,
            workspaceId,
            modelOverride,
            maxOutputTokens,
            temperature,
            expectJsonObject,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<AiEmbeddingResponse> GenerateEmbeddingsAsync(
        IReadOnlyList<string> inputs,
        Guid? workspaceId = null,
        string? modelOverride = null,
        int? dimensionsOverride = null,
        CancellationToken cancellationToken = default)
    {
        if (currentUser.IsGuest)
        {
            return new AiEmbeddingResponse(
                false,
                Guid.NewGuid(),
                [],
                0,
                modelOverride,
                null,
                0,
                AiUsageMeasurementKind.Unavailable,
                null,
                null,
                0,
                AiErrorCategory.UnauthorizedSession,
                FeatureAccessPolicy.GuestAiRestrictionMessage,
                timeProvider.GetUtcNow().UtcDateTime);
        }

        var activeProvider = await configService.GetActiveProviderKindAsync(cancellationToken).ConfigureAwait(false);
        return await ExecuteEmbeddingCoreAsync(
            activeProvider,
            AiOperationType.EmbeddingGeneration,
            inputs,
            workspaceId,
            modelOverride,
            dimensionsOverride,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<AiConnectionTestResult> TestCredentialAndModelsAsync(
        AiProviderKind providerKind = AiProviderKind.OpenAi,
        CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        var sw = Stopwatch.StartNew();
        var testedUtc = timeProvider.GetUtcNow().UtcDateTime;

        var cfg = await configService.GetForCurrentResearcherAsync(providerKind, cancellationToken).ConfigureAwait(false);
        if (!cfg.HasApiKeyConfigured)
        {
            return new AiConnectionTestResult(false, AiConnectionStatus.NotConfigured,
                "No API key is saved. Enter and save your OpenAI API key first.", null, null, 0, AiErrorCategory.NotConfigured, testedUtc);
        }

        try
        {
            var models = await modelCatalogService.GetModelsAsync(forceRefresh: true, providerKind, cancellationToken).ConfigureAwait(false);
            sw.Stop();

            await usageService.RecordUsageAsync(new AiUsageRecord
            {
                Id = Guid.NewGuid(),
                ResearcherId = researcherId,
                RequestId = Guid.NewGuid(),
                ProviderKind = providerKind,
                OperationType = AiOperationType.ModelListing,
                RequestedModelId = "models.list",
                DurationMs = sw.ElapsedMilliseconds,
                Succeeded = true,
                ErrorCategory = AiErrorCategory.None,
                CreatedUtc = testedUtc
            }, CancellationToken.None).ConfigureAwait(false);

            var genCount = models.Count(m => m.Capability == AiModelCapability.TextGeneration);
            var embCount = models.Count(m => m.Capability == AiModelCapability.Embedding);
            var msg = $"Credentials accepted ({genCount} generation and {embCount} embedding models visible). Run Generation and Embedding tests to verify operation billing/access.";
            await configService.UpdateConnectionStatusAsync(researcherId, providerKind, AiConnectionStatus.ConfiguredNotTested, msg, CancellationToken.None).ConfigureAwait(false);

            return new AiConnectionTestResult(true, AiConnectionStatus.ConfiguredNotTested, msg, null, 0, sw.ElapsedMilliseconds, AiErrorCategory.None, testedUtc);
        }
        catch (Exception ex)
        {
            sw.Stop();
            var (cat, msg, _) = OpenAiProvider.ClassifyException(ex, cancellationToken);
            var status = MapErrorToConnectionStatus(cat);
            await configService.UpdateConnectionStatusAsync(researcherId, providerKind, status, msg, CancellationToken.None).ConfigureAwait(false);

            await usageService.RecordUsageAsync(new AiUsageRecord
            {
                Id = Guid.NewGuid(),
                ResearcherId = researcherId,
                RequestId = Guid.NewGuid(),
                ProviderKind = providerKind,
                OperationType = AiOperationType.ModelListing,
                RequestedModelId = "models.list",
                DurationMs = sw.ElapsedMilliseconds,
                Succeeded = false,
                ErrorCategory = cat,
                ErrorSummary = msg,
                CreatedUtc = testedUtc
            }, CancellationToken.None).ConfigureAwait(false);

            return new AiConnectionTestResult(false, status, msg, null, null, sw.ElapsedMilliseconds, cat, testedUtc);
        }
    }

    public async Task<AiConnectionTestResult> TestGenerationAsync(
        AiProviderKind providerKind = AiProviderKind.OpenAi,
        CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        // Minimal synthetic prompt — never transmits private academic documents or project evidence.
        var res = await ExecuteGenerationCoreAsync(
            providerKind,
            AiOperationType.ConnectionTestGeneration,
            systemInstruction: "Connectivity test. Respond concisely.",
            userPrompt: "Reply with OK.",
            workspaceId: null,
            modelOverride: null,
            maxOutputTokens: 16,
            temperature: 0f,
            expectJsonObject: false,
            cancellationToken).ConfigureAwait(false);

        var status = res.Succeeded ? AiConnectionStatus.ConnectionSuccessful : MapErrorToConnectionStatus(res.ErrorCategory);
        var summary = res.Succeeded
            ? $"Generation test succeeded using {res.ReturnedModelId} ({res.InputTokens + res.OutputTokens} tokens, {res.DurationMs} ms)."
            : (res.ErrorMessage ?? "Generation connectivity test failed.");

        await configService.UpdateConnectionStatusAsync(researcherId, providerKind, status, summary, CancellationToken.None).ConfigureAwait(false);
        return new AiConnectionTestResult(res.Succeeded, status, summary, res.ReturnedModelId, res.InputTokens + res.OutputTokens, res.DurationMs, res.ErrorCategory, res.CompletedUtc);
    }

    public async Task<AiConnectionTestResult> TestEmbeddingAsync(
        AiProviderKind providerKind = AiProviderKind.OpenAi,
        CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        // Minimal synthetic input — never transmits private academic documents or project evidence.
        var res = await ExecuteEmbeddingCoreAsync(
            providerKind,
            AiOperationType.ConnectionTestEmbedding,
            inputs: ["Skilite Scholar connectivity check"],
            workspaceId: null,
            modelOverride: null,
            dimensionsOverride: null,
            cancellationToken).ConfigureAwait(false);

        var status = res.Succeeded ? AiConnectionStatus.ConnectionSuccessful : MapErrorToConnectionStatus(res.ErrorCategory);
        var summary = res.Succeeded
            ? $"Embedding test succeeded using {res.ReturnedModelId} ({res.Dimensions} dimensions, {res.EmbeddingTokens} tokens, {res.DurationMs} ms)."
            : (res.ErrorMessage ?? "Embedding connectivity test failed.");

        await configService.UpdateConnectionStatusAsync(researcherId, providerKind, status, summary, CancellationToken.None).ConfigureAwait(false);
        return new AiConnectionTestResult(res.Succeeded, status, summary, res.ReturnedModelId, res.EmbeddingTokens, res.DurationMs, res.ErrorCategory, res.CompletedUtc);
    }

    private async Task<AiGenerationResponse> ExecuteGenerationCoreAsync(
        AiProviderKind providerKind,
        AiOperationType operationType,
        string systemInstruction,
        string userPrompt,
        Guid? workspaceId,
        string? modelOverride,
        int? maxOutputTokens,
        float? temperature,
        bool expectJsonObject,
        CancellationToken cancellationToken)
    {
        var originatingResearcherId = EnsureAuthenticatedResearcher();
        var requestId = Guid.NewGuid();
        var provider = ResolveProvider(providerKind);
        var cfg = await configService.GetForCurrentResearcherAsync(providerKind, cancellationToken).ConfigureAwait(false);

        var requestedTokens = maxOutputTokens ?? cfg.MaxRequestTokens;
        var policy = await requestPolicy.EvaluateBeforeDispatchAsync(originatingResearcherId, workspaceId, cfg, requestedTokens, cancellationToken).ConfigureAwait(false);
        if (!policy.Allowed)
        {
            return new AiGenerationResponse(false, requestId, string.Empty, null, null, 0, 0,
                AiUsageMeasurementKind.Unavailable, null, null, 0, policy.ErrorCategory, policy.Reason, timeProvider.GetUtcNow().UtcDateTime);
        }

        var apiKey = await credentialService.GetProviderApiKeyAsync(originatingResearcherId, provider.ProviderKey, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new AiGenerationResponse(false, requestId, string.Empty, null, null, 0, 0,
                AiUsageMeasurementKind.Unavailable, null, null, 0, AiErrorCategory.NotConfigured, "API key is not configured.", timeProvider.GetUtcNow().UtcDateTime);
        }

        var modelId = string.IsNullOrWhiteSpace(modelOverride) ? cfg.GenerationModelId : modelOverride.Trim();
        var req = new AiGenerationRequest(originatingResearcherId, workspaceId, requestId, operationType, modelId, systemInstruction, userPrompt, requestedTokens, temperature, expectJsonObject);
        var timeout = TimeSpan.FromSeconds(Math.Clamp(cfg.RequestTimeoutSeconds, AiProviderConfiguration.MinTimeoutSeconds, AiProviderConfiguration.MaxTimeoutSeconds));

        using var lease = await requestPolicy.AcquireConcurrencySlotAsync(originatingResearcherId, cfg.MaxConcurrentRequests, cancellationToken).ConfigureAwait(false);
        var response = await provider.GenerateTextAsync(apiKey, req, timeout, cancellationToken).ConfigureAwait(false);

        // Preserve accurate usage accounting for the originating researcher even if they logged out mid-flight!
        await usageService.RecordUsageAsync(new AiUsageRecord
        {
            Id = Guid.NewGuid(),
            ResearcherId = originatingResearcherId,
            WorkspaceId = workspaceId,
            RequestId = requestId,
            ProviderKind = providerKind,
            OperationType = operationType,
            RequestedModelId = modelId,
            ReturnedModelId = response.ReturnedModelId,
            ProviderRequestId = response.ProviderRequestId,
            InputTokens = response.InputTokens,
            OutputTokens = response.OutputTokens,
            EmbeddingTokens = 0,
            MeasurementKind = response.MeasurementKind,
            EstimatedCostUsd = response.EstimatedCostUsd,
            PricingNote = response.PricingNote,
            DurationMs = response.DurationMs,
            Succeeded = response.Succeeded,
            ErrorCategory = response.ErrorCategory,
            ErrorSummary = response.ErrorMessage,
            CreatedUtc = response.CompletedUtc
        }, CancellationToken.None).ConfigureAwait(false);

        // Reject stale response if the researcher logged out, locked the app, or switched accounts while waiting!
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || currentUser.ResearcherId != originatingResearcherId)
        {
            logger.LogWarning("Rejected stale AI generation response for researcher {OriginatingId} because active session changed.", originatingResearcherId);
            throw new UnauthorizedAccessException("The active researcher session changed while the AI request was in progress; the response was discarded.");
        }

        return response;
    }

    private async Task<AiEmbeddingResponse> ExecuteEmbeddingCoreAsync(
        AiProviderKind providerKind,
        AiOperationType operationType,
        IReadOnlyList<string> inputs,
        Guid? workspaceId,
        string? modelOverride,
        int? dimensionsOverride,
        CancellationToken cancellationToken)
    {
        if (inputs is null || inputs.Count == 0)
        {
            throw new ArgumentException("At least one input text is required for embeddings.", nameof(inputs));
        }

        var originatingResearcherId = EnsureAuthenticatedResearcher();
        var requestId = Guid.NewGuid();
        var provider = ResolveProvider(providerKind);
        var cfg = await configService.GetForCurrentResearcherAsync(providerKind, cancellationToken).ConfigureAwait(false);

        var estTokens = Math.Max(1, inputs.Sum(s => (s?.Length ?? 0) / 4));
        var policy = await requestPolicy.EvaluateBeforeDispatchAsync(originatingResearcherId, workspaceId, cfg, estTokens, cancellationToken).ConfigureAwait(false);
        if (!policy.Allowed)
        {
            return new AiEmbeddingResponse(false, requestId, [], 0, null, null, 0,
                AiUsageMeasurementKind.Unavailable, null, null, 0, policy.ErrorCategory, policy.Reason, timeProvider.GetUtcNow().UtcDateTime);
        }

        var apiKey = await credentialService.GetProviderApiKeyAsync(originatingResearcherId, provider.ProviderKey, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new AiEmbeddingResponse(false, requestId, [], 0, null, null, 0,
                AiUsageMeasurementKind.Unavailable, null, null, 0, AiErrorCategory.NotConfigured, "API key is not configured.", timeProvider.GetUtcNow().UtcDateTime);
        }

        var modelId = string.IsNullOrWhiteSpace(modelOverride) ? cfg.EmbeddingModelId : modelOverride.Trim();
        var dims = dimensionsOverride ?? cfg.EmbeddingDimensions;
        var req = new AiEmbeddingRequest(originatingResearcherId, workspaceId, requestId, operationType, modelId, inputs, dims);
        var timeout = TimeSpan.FromSeconds(Math.Clamp(cfg.RequestTimeoutSeconds, AiProviderConfiguration.MinTimeoutSeconds, AiProviderConfiguration.MaxTimeoutSeconds));

        using var lease = await requestPolicy.AcquireConcurrencySlotAsync(originatingResearcherId, cfg.MaxConcurrentRequests, cancellationToken).ConfigureAwait(false);
        var response = await provider.GenerateEmbeddingsAsync(apiKey, req, timeout, cancellationToken).ConfigureAwait(false);

        await usageService.RecordUsageAsync(new AiUsageRecord
        {
            Id = Guid.NewGuid(),
            ResearcherId = originatingResearcherId,
            WorkspaceId = workspaceId,
            RequestId = requestId,
            ProviderKind = providerKind,
            OperationType = operationType,
            RequestedModelId = modelId,
            ReturnedModelId = response.ReturnedModelId,
            ProviderRequestId = response.ProviderRequestId,
            InputTokens = 0,
            OutputTokens = 0,
            EmbeddingTokens = response.EmbeddingTokens,
            MeasurementKind = response.MeasurementKind,
            EstimatedCostUsd = response.EstimatedCostUsd,
            PricingNote = response.PricingNote,
            DurationMs = response.DurationMs,
            Succeeded = response.Succeeded,
            ErrorCategory = response.ErrorCategory,
            ErrorSummary = response.ErrorMessage,
            CreatedUtc = response.CompletedUtc
        }, CancellationToken.None).ConfigureAwait(false);

        if (!currentUser.IsAuthenticated || currentUser.IsLocked || currentUser.ResearcherId != originatingResearcherId)
        {
            logger.LogWarning("Rejected stale AI embedding response for researcher {OriginatingId} because active session changed.", originatingResearcherId);
            throw new UnauthorizedAccessException("The active researcher session changed while the AI embedding request was in progress; the response was discarded.");
        }

        return response;
    }

    private IAiProvider ResolveProvider(AiProviderKind kind) =>
        providers.FirstOrDefault(p => p.ProviderKind == kind)
        ?? throw new NotSupportedException($"AI provider \"{kind}\" is not configured. Manage providers in AI Providers.");

    private Guid EnsureAuthenticatedResearcher()
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        }

        return currentUser.ResearcherId.Value;
    }

    private static AiConnectionStatus MapErrorToConnectionStatus(AiErrorCategory cat) => cat switch
    {
        AiErrorCategory.NotConfigured => AiConnectionStatus.NotConfigured,
        AiErrorCategory.AuthenticationFailed => AiConnectionStatus.AuthenticationFailed,
        AiErrorCategory.InsufficientAccess or AiErrorCategory.InsufficientQuota => AiConnectionStatus.InsufficientAccess,
        AiErrorCategory.RateLimited => AiConnectionStatus.RateLimited,
        AiErrorCategory.NetworkUnavailable or AiErrorCategory.Timeout => AiConnectionStatus.NetworkUnavailable,
        AiErrorCategory.ModelUnavailable => AiConnectionStatus.ModelUnavailable,
        _ => AiConnectionStatus.ConfiguredNotTested
    };
}
