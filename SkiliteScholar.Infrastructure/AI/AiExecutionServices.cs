using System.Diagnostics;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Domain.AI;

namespace SkiliteScholar.Infrastructure.AI;

/// <summary>
/// Authoritative AI execution pipeline for researcher-authorized text generation, embedding generation,
/// and connectivity tests. Routes dynamically through <see cref="IAiModelRoutingService"/>,
/// <see cref="IAiProviderProfileService"/>, and <see cref="IAiProviderFactory"/> so every AI feature
/// (Research Assistant, Research Writer, Section Drafts, Manuscript Review, Diagram Studio,
/// Literature Matrix, and Semantic Retrieval) honors explicit overrides, workspace assignments,
/// researcher task assignments, and default provider profiles without hardcoded OpenAI assumptions.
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
    ILogger<AiExecutionService> logger,
    IAiModelRoutingService? routingService = null,
    IAiProviderProfileService? profileService = null,
    IAiProviderFactory? providerFactory = null) : IAiGenerationService, IAiEmbeddingService, IAiConnectionTestService
{
    public Task<AiGenerationResponse> GenerateTextAsync(
        string systemInstruction,
        string userPrompt,
        Guid? workspaceId = null,
        string? modelOverride = null,
        int? maxOutputTokens = null,
        float? temperature = null,
        bool expectJsonObject = false,
        CancellationToken cancellationToken = default) =>
        GenerateTextAsync(
            routeOverride: string.IsNullOrWhiteSpace(modelOverride)
                ? null
                : new AiExecutionRouteOverride(null, modelOverride.Trim(), AiTaskRole.ResearchAssistant),
            systemInstruction,
            userPrompt,
            workspaceId,
            maxOutputTokens,
            temperature,
            expectJsonObject,
            cancellationToken);

    public Task<AiGenerationResponse> GenerateTextAsync(
        AiExecutionRouteOverride? routeOverride,
        string systemInstruction,
        string userPrompt,
        Guid? workspaceId = null,
        int? maxOutputTokens = null,
        float? temperature = null,
        bool expectJsonObject = false,
        CancellationToken cancellationToken = default) =>
        GenerateTextAsync(
            routeOverride,
            systemInstruction,
            userPrompt,
            imageAttachments: null,
            workspaceId,
            maxOutputTokens,
            temperature,
            expectJsonObject,
            cancellationToken);

    public async Task<AiGenerationResponse> GenerateTextAsync(
        AiExecutionRouteOverride? routeOverride,
        string systemInstruction,
        string userPrompt,
        IReadOnlyList<AiImageAttachment>? imageAttachments,
        Guid? workspaceId = null,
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
                routeOverride?.ModelId,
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

        if (routingService is not null && profileService is not null && providerFactory is not null)
        {
            var dynamicResult = await TryExecuteDynamicGenerationAsync(
                routeOverride,
                AiOperationType.TextGeneration,
                systemInstruction,
                userPrompt,
                imageAttachments,
                workspaceId,
                maxOutputTokens,
                temperature,
                expectJsonObject,
                cancellationToken).ConfigureAwait(false);

            if (dynamicResult is not null)
            {
                return dynamicResult;
            }
        }

        if (imageAttachments is { Count: > 0 })
        {
            return new AiGenerationResponse(
                false, Guid.NewGuid(), string.Empty, null, routeOverride?.ModelId, 0, 0,
                AiUsageMeasurementKind.Unavailable, null, null, 0, AiErrorCategory.InvalidParameters,
                "Visual attachments require a configured vision-capable provider profile in AI Providers. Add a vision-capable model, provide a manual description, or insert the figure without AI analysis.",
                timeProvider.GetUtcNow().UtcDateTime);
        }

        var activeProvider = await configService.GetActiveProviderKindAsync(cancellationToken).ConfigureAwait(false);
        return await ExecuteGenerationCoreAsync(
            activeProvider,
            AiOperationType.TextGeneration,
            systemInstruction,
            userPrompt,
            workspaceId,
            routeOverride?.ModelId,
            maxOutputTokens,
            temperature,
            expectJsonObject,
            cancellationToken).ConfigureAwait(false);
    }

    public Task<AiGenerationResponse> GenerateTextStreamingAsync(
        AiExecutionRouteOverride? routeOverride,
        string systemInstruction,
        string userPrompt,
        IReadOnlyList<AiImageAttachment>? imageAttachments,
        Func<string, CancellationToken, Task>? onDelta,
        Guid? workspaceId = null,
        int? maxOutputTokens = null,
        float? temperature = null,
        bool expectJsonObject = false,
        CancellationToken cancellationToken = default) =>
        GenerateTextCoreWithOptionalStreamingAsync(
            routeOverride, systemInstruction, userPrompt, imageAttachments, onDelta,
            workspaceId, maxOutputTokens, temperature, expectJsonObject, cancellationToken);

    private async Task<AiGenerationResponse> GenerateTextCoreWithOptionalStreamingAsync(
        AiExecutionRouteOverride? routeOverride,
        string systemInstruction,
        string userPrompt,
        IReadOnlyList<AiImageAttachment>? imageAttachments,
        Func<string, CancellationToken, Task>? onDelta,
        Guid? workspaceId,
        int? maxOutputTokens,
        float? temperature,
        bool expectJsonObject,
        CancellationToken cancellationToken)
    {
        if (routingService is not null && profileService is not null && providerFactory is not null)
        {
            var dynamicResult = await TryExecuteDynamicGenerationAsync(
                routeOverride,
                AiOperationType.TextGeneration,
                systemInstruction,
                userPrompt,
                imageAttachments,
                workspaceId,
                maxOutputTokens,
                temperature,
                expectJsonObject,
                cancellationToken,
                onDelta).ConfigureAwait(false);

            if (dynamicResult is not null)
            {
                return dynamicResult;
            }
        }

        return await GenerateTextAsync(
            routeOverride, systemInstruction, userPrompt, imageAttachments,
            workspaceId, maxOutputTokens, temperature, expectJsonObject, cancellationToken).ConfigureAwait(false);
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

        if (routingService is not null && profileService is not null && providerFactory is not null)
        {
            var dynamicResult = await TryExecuteDynamicEmbeddingAsync(
                AiOperationType.EmbeddingGeneration,
                inputs,
                workspaceId,
                modelOverride,
                dimensionsOverride,
                cancellationToken).ConfigureAwait(false);

            if (dynamicResult is not null)
            {
                return dynamicResult;
            }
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
        CancellationToken cancellationToken,
        Func<string, CancellationToken, Task>? onDelta = null)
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

    private async Task<AiGenerationResponse?> TryExecuteDynamicGenerationAsync(
        AiExecutionRouteOverride? routeOverride,
        AiOperationType operationType,
        string systemInstruction,
        string userPrompt,
        IReadOnlyList<AiImageAttachment>? imageAttachments,
        Guid? workspaceId,
        int? maxOutputTokens,
        float? temperature,
        bool expectJsonObject,
        CancellationToken cancellationToken,
        Func<string, CancellationToken, Task>? onDelta = null)
    {
        var originatingResearcherId = EnsureAuthenticatedResearcher();
        var requestId = Guid.NewGuid();
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        AiProviderProfileDto? profile = null;
        string? resolvedModelId = null;

        // 1. Explicit operation-level provider selection: invalid selection returns a clear error (never silently switches).
        if (routeOverride?.ProviderProfileId is { } explicitProfileId)
        {
            profile = await profileService!.GetByIdAsync(explicitProfileId, cancellationToken).ConfigureAwait(false);
            if (profile is null)
            {
                return new AiGenerationResponse(false, requestId, string.Empty, null, null, 0, 0,
                    AiUsageMeasurementKind.Unavailable, null, null, 0, AiErrorCategory.InvalidParameters,
                    "The selected AI provider connection could not be found for your account. Choose a valid provider in AI Providers.",
                    utcNow);
            }

            if (!profile.IsEnabled)
            {
                return new AiGenerationResponse(false, requestId, string.Empty, null, null, 0, 0,
                    AiUsageMeasurementKind.Unavailable, null, null, 0, AiErrorCategory.NotConfigured,
                    $"AI provider \"{profile.ConnectionName}\" is currently disabled. Enable it in AI Providers or choose another provider.",
                    utcNow);
            }

            if (!string.IsNullOrWhiteSpace(routeOverride.ModelId))
            {
                resolvedModelId = routeOverride.ModelId.Trim();
            }
            else
            {
                // Batch 6A.2 (API-11): Never fall back to alphabetical FirstOrDefault on profile.Models!
                // Consult the authoritative effective-model resolver first so General Generation Default
                // and Independent Task Assignments always govern requests even when a caller supplies ProviderProfileId.
                var resolvedForProfile = routingService is not null
                    ? await routingService.ResolveEffectiveRouteAsync(routeOverride.TaskRole, workspaceId, cancellationToken).ConfigureAwait(false)
                    : null;
                if (resolvedForProfile is not null && resolvedForProfile.Profile.Id == profile.Id)
                {
                    resolvedModelId = resolvedForProfile.ModelId;
                }
                else
                {
                    resolvedModelId = AiModelRecommendationPolicy.SelectRecommendedGenerationModel(
                        profile.AdapterKind, profile.ProviderPresetId, profile.Models)?.ModelId;
                }
            }

            if (string.IsNullOrWhiteSpace(resolvedModelId))
            {
                return new AiGenerationResponse(false, requestId, string.Empty, null, null, 0, 0,
                    AiUsageMeasurementKind.Unavailable, null, null, 0, AiErrorCategory.InvalidParameters,
                    $"No compatible text generation model is configured for \"{profile.ConnectionName}\". Open AI Providers -> General Configuration to select a confirmed compatible model.",
                    utcNow);
            }
        }
        else
        {
            // 2–4. Workspace assignment -> Researcher task assignment -> Default generation provider.
            var taskRole = routeOverride?.TaskRole ?? AiTaskRole.ResearchAssistant;
            var route = await routingService!.ResolveRouteAsync(taskRole, workspaceId, cancellationToken).ConfigureAwait(false);
            if (route is null)
            {
                var allProfiles = await profileService!.ListForCurrentResearcherAsync(cancellationToken).ConfigureAwait(false);
                if (allProfiles.Count == 0)
                {
                    // No dynamic profiles exist yet (e.g. legacy tests without profile seeding) -> allow legacy fallback.
                    return null;
                }

                return new AiGenerationResponse(false, requestId, string.Empty, null, null, 0, 0,
                    AiUsageMeasurementKind.Unavailable, null, null, 0, AiErrorCategory.NotConfigured,
                    "No enabled default generation AI provider is selected. Open AI Providers and set a default generation provider.",
                    utcNow);
            }

            profile = route.Value.Profile;
            resolvedModelId = !string.IsNullOrWhiteSpace(routeOverride?.ModelId)
                ? routeOverride.ModelId.Trim()
                : route.Value.ModelId;
        }

        // Enforce local policy caps using the resolved profile's own limits.
        var mappedKind = MapAdapterToProviderKind(profile.AdapterKind);
        var syntheticCfg = ProjectProfileToPolicyConfig(profile, resolvedModelId, string.Empty);
        var requestedTokens = maxOutputTokens ?? profile.MaxRequestTokens;
        var policy = await requestPolicy.EvaluateBeforeDispatchAsync(originatingResearcherId, workspaceId, syntheticCfg, requestedTokens, cancellationToken).ConfigureAwait(false);
        if (!policy.Allowed)
        {
            return new AiGenerationResponse(false, requestId, string.Empty, null, null, 0, 0,
                AiUsageMeasurementKind.Unavailable, null, null, 0, policy.ErrorCategory, policy.Reason, utcNow);
        }

        // Read credentials scoped strictly to (ResearcherId, ProfileId) — never requires an OpenAI key for DeepSeek/Ollama/etc.
        var credential = await profileService!.TryReadProfileCredentialAsync(originatingResearcherId, profile.Id, profile.AdapterKind, cancellationToken).ConfigureAwait(false);
        if (profile.AdapterKind == AiAdapterKind.SkiliteCloudManaged && string.IsNullOrWhiteSpace(credential))
        {
            return new AiGenerationResponse(false, requestId, string.Empty, null, null, 0, 0,
                AiUsageMeasurementKind.Unavailable, null, null, 0, AiErrorCategory.AuthenticationFailed,
                "Skilite Cloud AI requires a linked Skilite Cloud account with an active Companion or Platinum plan. Link your account in Plans & Billing or switch to a personal AI provider.",
                utcNow);
        }

        if (profile.AdapterKind is not AiAdapterKind.OllamaLocal and not AiAdapterKind.SkiliteCloudManaged && string.IsNullOrWhiteSpace(credential))
        {
            return new AiGenerationResponse(false, requestId, string.Empty, null, null, 0, 0,
                AiUsageMeasurementKind.Unavailable, null, null, 0, AiErrorCategory.NotConfigured,
                $"No API key is saved for \"{profile.ConnectionName}\" ({profile.ProviderDisplayName}). Open AI Providers to add your key.",
                utcNow);
        }

        // Batch 6A.2 (API-13): Reject models known not to support required system/developer instructions
        // BEFORE sending a guaranteed HTTP 400 request; never silently substitute another model.
        if (!string.IsNullOrWhiteSpace(systemInstruction) &&
            !AiModelRecommendationPolicy.SupportsSystemInstructions(profile.AdapterKind, resolvedModelId))
        {
            var suggested = AiModelRecommendationPolicy.FilterConfirmedGenerationModels(profile.AdapterKind, profile.ProviderPresetId, profile.Models)
                .Take(3)
                .Select(m => m.ModelId)
                .ToList();
            var hint = suggested.Count > 0
                ? $" Recommended confirmed compatible models on \"{profile.ConnectionName}\": {string.Join(", ", suggested)}."
                : string.Empty;
            return new AiGenerationResponse(
                false, requestId, string.Empty, null, resolvedModelId, 0, 0,
                AiUsageMeasurementKind.Unavailable, null, null, 0, AiErrorCategory.InvalidParameters,
                $"Model \"{resolvedModelId}\" on \"{profile.ConnectionName}\" does not support required academic system/developer instructions. Open AI Providers -> General Configuration (or Independent Task Routing) to select a confirmed compatible model.{hint}",
                utcNow);
        }

        if (imageAttachments is { Count: > 0 })
        {
            var modelDef = profile.Models.FirstOrDefault(m => string.Equals(m.ModelId, resolvedModelId, StringComparison.OrdinalIgnoreCase));
            if (modelDef is { CapabilitiesKnown: true, SupportsImageInput: false })
            {
                return new AiGenerationResponse(
                    false, requestId, string.Empty, null, resolvedModelId, 0, 0,
                    AiUsageMeasurementKind.Unavailable, null, null, 0, AiErrorCategory.InvalidParameters,
                    $"The selected model \"{resolvedModelId}\" on \"{profile.ConnectionName}\" does not support image understanding. Select a vision-capable model, provide a manual image description, or insert the figure without AI analysis.",
                    utcNow);
            }
        }

        var adapter = providerFactory!.GetAdapter(profile.AdapterKind);
        var req = new AiGenerationRequest(originatingResearcherId, workspaceId, requestId, operationType, resolvedModelId, systemInstruction, userPrompt, requestedTokens, temperature, expectJsonObject, imageAttachments);
        var timeout = TimeSpan.FromSeconds(Math.Clamp(profile.TimeoutSeconds, AiProviderConfiguration.MinTimeoutSeconds, AiProviderConfiguration.MaxTimeoutSeconds));

        using var lease = await requestPolicy.AcquireConcurrencySlotAsync(originatingResearcherId, profile.MaxConcurrentRequests, cancellationToken).ConfigureAwait(false);
        var response = onDelta is not null
            ? await adapter.GenerateTextStreamingAsync(profile, credential, req, timeout, onDelta, cancellationToken).ConfigureAwait(false)
            : await adapter.GenerateTextAsync(profile, credential, req, timeout, cancellationToken).ConfigureAwait(false);

        await usageService.RecordUsageAsync(new AiUsageRecord
        {
            Id = Guid.NewGuid(),
            ResearcherId = originatingResearcherId,
            WorkspaceId = workspaceId,
            RequestId = requestId,
            ProviderKind = mappedKind,
            OperationType = operationType,
            RequestedModelId = resolvedModelId,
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

        if (!currentUser.IsAuthenticated || currentUser.IsLocked || currentUser.ResearcherId != originatingResearcherId)
        {
            logger.LogWarning("Rejected stale dynamic AI generation response for researcher {OriginatingId} because active session changed.", originatingResearcherId);
            throw new UnauthorizedAccessException("The active researcher session changed while the AI request was in progress; the response was discarded.");
        }

        return response;
    }

    private async Task<AiEmbeddingResponse?> TryExecuteDynamicEmbeddingAsync(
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
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        var route = await routingService!.ResolveRouteAsync(AiTaskRole.RagEmbeddings, workspaceId, cancellationToken).ConfigureAwait(false);
        if (route is null)
        {
            var allProfiles = await profileService!.ListForCurrentResearcherAsync(cancellationToken).ConfigureAwait(false);
            if (allProfiles.Count == 0)
            {
                return null; // Allow legacy fallback only when no dynamic profiles exist.
            }

            return new AiEmbeddingResponse(false, requestId, [], 0, null, null, 0,
                AiUsageMeasurementKind.Unavailable, null, null, 0, AiErrorCategory.NotConfigured,
                "No embedding-capable AI provider is configured. Configure an embedding provider (such as OpenAI, Google Gemini, local Ollama, or Skilite Cloud) in AI Providers, or use local keyword search.",
                utcNow);
        }

        var (profile, routeModelId) = route.Value;
        var modelId = string.IsNullOrWhiteSpace(modelOverride) ? routeModelId : modelOverride.Trim();
        var mappedKind = MapAdapterToProviderKind(profile.AdapterKind);
        var syntheticCfg = ProjectProfileToPolicyConfig(profile, string.Empty, modelId);
        var estTokens = Math.Max(1, inputs.Sum(s => (s?.Length ?? 0) / 4));

        var policy = await requestPolicy.EvaluateBeforeDispatchAsync(originatingResearcherId, workspaceId, syntheticCfg, estTokens, cancellationToken).ConfigureAwait(false);
        if (!policy.Allowed)
        {
            return new AiEmbeddingResponse(false, requestId, [], 0, null, null, 0,
                AiUsageMeasurementKind.Unavailable, null, null, 0, policy.ErrorCategory, policy.Reason, utcNow);
        }

        var credential = await profileService!.TryReadProfileCredentialAsync(originatingResearcherId, profile.Id, profile.AdapterKind, cancellationToken).ConfigureAwait(false);
        if (profile.AdapterKind == AiAdapterKind.SkiliteCloudManaged && string.IsNullOrWhiteSpace(credential))
        {
            return new AiEmbeddingResponse(false, requestId, [], 0, null, null, 0,
                AiUsageMeasurementKind.Unavailable, null, null, 0, AiErrorCategory.AuthenticationFailed,
                "Skilite Cloud embeddings require a linked Skilite Cloud account with an active paid plan.",
                utcNow);
        }

        if (profile.AdapterKind is not AiAdapterKind.OllamaLocal and not AiAdapterKind.SkiliteCloudManaged && string.IsNullOrWhiteSpace(credential))
        {
            return new AiEmbeddingResponse(false, requestId, [], 0, null, null, 0,
                AiUsageMeasurementKind.Unavailable, null, null, 0, AiErrorCategory.NotConfigured,
                $"No API key is saved for embedding provider \"{profile.ConnectionName}\". Open AI Providers to add your key.",
                utcNow);
        }

        var modelMeta = profile.Models.FirstOrDefault(m => string.Equals(m.ModelId, modelId, StringComparison.OrdinalIgnoreCase));
        var dims = dimensionsOverride ?? modelMeta?.EmbeddingDimensions;
        var adapter = providerFactory!.GetAdapter(profile.AdapterKind);
        var req = new AiEmbeddingRequest(originatingResearcherId, workspaceId, requestId, operationType, modelId, inputs, dims);
        var timeout = TimeSpan.FromSeconds(Math.Clamp(profile.TimeoutSeconds, AiProviderConfiguration.MinTimeoutSeconds, AiProviderConfiguration.MaxTimeoutSeconds));

        using var lease = await requestPolicy.AcquireConcurrencySlotAsync(originatingResearcherId, profile.MaxConcurrentRequests, cancellationToken).ConfigureAwait(false);
        var response = await adapter.GenerateEmbeddingsAsync(profile, credential, req, timeout, cancellationToken).ConfigureAwait(false);

        await usageService.RecordUsageAsync(new AiUsageRecord
        {
            Id = Guid.NewGuid(),
            ResearcherId = originatingResearcherId,
            WorkspaceId = workspaceId,
            RequestId = requestId,
            ProviderKind = mappedKind,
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
            logger.LogWarning("Rejected stale dynamic AI embedding response for researcher {OriginatingId} because active session changed.", originatingResearcherId);
            throw new UnauthorizedAccessException("The active researcher session changed while the AI embedding request was in progress; the response was discarded.");
        }

        return response;
    }

    private static AiProviderKind MapAdapterToProviderKind(AiAdapterKind adapterKind) => adapterKind switch
    {
        AiAdapterKind.GeminiNative => AiProviderKind.GoogleGemini,
        AiAdapterKind.AnthropicNative => AiProviderKind.AnthropicClaude,
        AiAdapterKind.OllamaLocal => AiProviderKind.Ollama,
        AiAdapterKind.SkiliteCloudManaged => AiProviderKind.SkiliteCloud,
        _ => AiProviderKind.OpenAi
    };

    private static AiProviderConfigurationDto ProjectProfileToPolicyConfig(
        AiProviderProfileDto profile,
        string generationModelId,
        string embeddingModelId) => new(
        Id: profile.Id,
        ResearcherId: profile.ResearcherId,
        ProviderKind: MapAdapterToProviderKind(profile.AdapterKind),
        HasApiKeyConfigured: profile.HasCredentialConfigured || profile.AdapterKind == AiAdapterKind.OllamaLocal,
        MaskedKeyHint: profile.MaskedCredentialHint,
        GenerationModelId: generationModelId,
        EmbeddingModelId: embeddingModelId,
        EmbeddingDimensions: null,
        EmbeddingModelRevision: profile.ConfigurationRevision,
        LastConnectionStatus: profile.LastConnectionStatus,
        LastConnectionMessage: profile.LastConnectionMessage,
        LastTestedUtc: profile.LastTestedUtc,
        RequestTimeoutSeconds: profile.TimeoutSeconds,
        MaxRequestTokens: profile.MaxRequestTokens,
        MaxConcurrentRequests: profile.MaxConcurrentRequests,
        DailyRequestLimit: profile.DailyRequestLimit,
        MonthlyEstimatedSpendLimitUsd: profile.MonthlyEstimatedSpendLimitUsd,
        EnforceLocalLimits: profile.EnforceLocalLimits,
        ConcurrencyVersion: profile.ConfigurationRevision,
        UpdatedUtc: profile.LastTestedUtc ?? DateTime.UtcNow);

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
