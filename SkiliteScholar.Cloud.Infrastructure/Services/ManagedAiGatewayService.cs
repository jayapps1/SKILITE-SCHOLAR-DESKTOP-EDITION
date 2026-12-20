using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SkiliteScholar.Cloud.Application;
using SkiliteScholar.Cloud.Application.Billing;
using SkiliteScholar.Cloud.Domain;
using SkiliteScholar.Cloud.Domain.Billing;
using SkiliteScholar.Cloud.Infrastructure.Persistence;

namespace SkiliteScholar.Cloud.Infrastructure.Services;

/// <summary>
/// Server-authoritative Managed Cloud AI Gateway.
/// Enforces entitlement checks, server-controlled model allowlists, request size limits,
/// idempotency protection against duplicate retries, usage reservation/reconciliation,
/// and non-sensitive structured logging.
/// </summary>
public sealed class ManagedAiGatewayService(
    CloudDbContext db,
    ICloudEntitlementEvaluator entitlements,
    IUsageReservationService reservations,
    ICreditLedgerService creditLedger,
    IManagedUpstreamAiProvider upstreamProvider,
    IOptions<CloudGatewayOptions> options,
    TimeProvider timeProvider,
    ILogger<ManagedAiGatewayService> logger) : IManagedAiGatewayService
{
    public async Task<IReadOnlyList<ManagedModelDto>> GetAllowedModelsAsync(Guid cloudAccountId, CancellationToken cancellationToken = default)
    {
        var ent = await entitlements.GetEntitlementAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);
        var opts = options.Value;
        var models = new List<ManagedModelDto>();

        foreach (var m in opts.AllowedGenerationModels)
        {
            if (ent.ManagedAiEnabled && ent.AllowedModels.Contains(m, StringComparer.OrdinalIgnoreCase))
            {
                var prov = string.Equals(upstreamProvider.ProviderName, "ManagedMultiProvider", StringComparison.OrdinalIgnoreCase)
                    ? Providers.CompositeManagedUpstreamAiProvider.InferProviderNameForModel(m)
                    : upstreamProvider.ProviderName;
                models.Add(new ManagedModelDto(m, "TextGeneration", prov));
            }
        }

        foreach (var m in opts.AllowedEmbeddingModels)
        {
            if (ent.ManagedAiEnabled && ent.AllowedModels.Contains(m, StringComparer.OrdinalIgnoreCase))
            {
                var prov = string.Equals(upstreamProvider.ProviderName, "ManagedMultiProvider", StringComparison.OrdinalIgnoreCase)
                    ? Providers.CompositeManagedUpstreamAiProvider.InferProviderNameForModel(m)
                    : upstreamProvider.ProviderName;
                models.Add(new ManagedModelDto(m, "Embedding", prov, m.Contains("small", StringComparison.OrdinalIgnoreCase) ? 1536 : null));
            }
        }

        return models;
    }

    public async Task<IReadOnlyList<ManagedTaskRouteDto>> GetTaskRoutesAsync(Guid cloudAccountId, CancellationToken cancellationToken = default)
    {
        var ent = await entitlements.GetEntitlementAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);
        var opts = options.Value;
        var routes = BuildEffectiveTaskRoutes(opts);
        var result = new List<ManagedTaskRouteDto>(routes.Count);

        foreach (var (taskKey, rule) in routes)
        {
            var assignedModel = ent.PlanTier == CloudPlanTier.Platinum && !string.IsNullOrWhiteSpace(rule.PlatinumModelId)
                ? rule.PlatinumModelId
                : rule.CompanionModelId;
            var multiplier = opts.ModelCreditMultipliers.TryGetValue(assignedModel, out var customMult)
                ? customMult
                : rule.CreditMultiplier;
            result.Add(new ManagedTaskRouteDto(
                taskKey,
                string.IsNullOrWhiteSpace(rule.DisplayName) ? taskKey : rule.DisplayName,
                rule.Provider,
                assignedModel,
                ent.PlanTier,
                Math.Max(0.1, multiplier)));
        }

        return result;
    }

    public async Task<CloudConnectionTestResponse> TestConnectionAsync(
        Guid cloudAccountId,
        Guid? deviceConnectionId,
        string correlationId,
        CancellationToken cancellationToken = default)
    {
        var ent = await entitlements.GetEntitlementAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);
        var models = await GetAllowedModelsAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        if (!ent.ManagedAiEnabled)
        {
            return new CloudConnectionTestResponse(
                Succeeded: true,
                Status: "Connected — Managed AI Not Entitled",
                Message: ent.EntitlementNotice,
                PlanTier: ent.PlanTier,
                ManagedAiEnabled: false,
                AvailableModelsCount: 0,
                TestedUtc: utcNow);
        }

        if (!upstreamProvider.IsConfigured)
        {
            return new CloudConnectionTestResponse(
                Succeeded: false,
                Status: "Gateway Upstream Not Configured",
                Message: "Cloud account is linked and entitled, but the server upstream AI provider is not configured.",
                PlanTier: ent.PlanTier,
                ManagedAiEnabled: true,
                AvailableModelsCount: models.Count,
                TestedUtc: utcNow);
        }

        return new CloudConnectionTestResponse(
            Succeeded: true,
            Status: "Connected",
            Message: $"Skilite Cloud gateway ready ({ent.PlanTier} plan · {models.Count} managed model(s) available · provider: {upstreamProvider.ProviderName}).",
            PlanTier: ent.PlanTier,
            ManagedAiEnabled: true,
            AvailableModelsCount: models.Count,
            TestedUtc: utcNow);
    }

    public async Task<ManagedGenerationResponse> GenerateTextAsync(
        Guid cloudAccountId,
        Guid? deviceConnectionId,
        ManagedGenerationRequest request,
        string correlationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? correlationId : request.IdempotencyKey.Trim();
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        // 1. Idempotency check: prevent duplicate upstream dispatch or double usage attribution on retry.
        var existing = await db.ManagedAiUsageRecords.AsNoTracking()
            .FirstOrDefaultAsync(u => u.CloudAccountId == cloudAccountId && u.IdempotencyKey == idempotencyKey, cancellationToken)
            .ConfigureAwait(false);

        if (existing is not null)
        {
            logger.LogInformation("Duplicate managed generation idempotency key {IdempotencyKey} rejected/replayed for account {AccountId}", idempotencyKey, cloudAccountId);
            return new ManagedGenerationResponse(
                Succeeded: false,
                RequestId: existing.CorrelationId,
                Content: string.Empty,
                ExecutedModelId: existing.ExecutedModelId ?? existing.RequestedModelId,
                InputTokens: existing.InputTokens,
                OutputTokens: existing.OutputTokens,
                TotalTokens: existing.TotalTokens,
                EstimatedProviderCostUsd: existing.EstimatedProviderCostUsd,
                DurationMs: existing.DurationMs,
                WasIdempotentReplay: true,
                ErrorCode: "DUPLICATE_REQUEST",
                ErrorMessage: "A request with this IdempotencyKey was already processed. Use a new IdempotencyKey for a fresh generation.");
        }

        // 2. Request size validation.
        var totalChars = (request.SystemInstruction?.Length ?? 0) + (request.UserPrompt?.Length ?? 0);
        if (totalChars == 0 || totalChars > options.Value.MaxRequestCharacters)
        {
            return await RecordDeniedGenerationAsync(cloudAccountId, deviceConnectionId, idempotencyKey, correlationId, request,
                "REQUEST_SIZE_INVALID", $"Request size must be between 1 and {options.Value.MaxRequestCharacters:N0} characters.", utcNow, cancellationToken).ConfigureAwait(false);
        }

        // 2b. Resolve operator-configured task-specific model if caller requested "auto" or omitted ModelId.
        var effectiveModelId = request.ModelId;
        if (string.IsNullOrWhiteSpace(effectiveModelId) || string.Equals(effectiveModelId, "auto", StringComparison.OrdinalIgnoreCase))
        {
            var entForRoute = await entitlements.GetEntitlementAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);
            var routes = BuildEffectiveTaskRoutes(options.Value);
            var lookupKey = !string.IsNullOrWhiteSpace(request.TaskKey)
                ? request.TaskKey.Trim()
                : request.OperationType.ToString();
            if (routes.TryGetValue(lookupKey, out var rule) || routes.TryGetValue("ResearchAssistant", out rule))
            {
                effectiveModelId = entForRoute.PlanTier == CloudPlanTier.Platinum && !string.IsNullOrWhiteSpace(rule.PlatinumModelId)
                    ? rule.PlatinumModelId
                    : rule.CompanionModelId;
            }
            else
            {
                effectiveModelId = options.Value.AllowedGenerationModels.FirstOrDefault() ?? "gpt-4o-mini";
            }

            request = request with { ModelId = effectiveModelId };
        }

        // 3. Server-authoritative entitlement & model allowlist check.
        var (allowed, errCode, errMsg, _) = await entitlements.EvaluateManagedAiAccessAsync(
            cloudAccountId, request.ModelId, isEmbedding: false, request.MaxOutputTokens, cancellationToken).ConfigureAwait(false);

        if (!allowed)
        {
            return await RecordDeniedGenerationAsync(cloudAccountId, deviceConnectionId, idempotencyKey, correlationId, request,
                errCode ?? "FORBIDDEN", errMsg ?? "Managed AI request denied.", utcNow, cancellationToken).ConfigureAwait(false);
        }

        // 4. Usage & Credit reservation (enforces Phase 6E credit ledger whenever the account has a paid subscription or credit ledger).
        var enforceCredits = await ShouldEnforceCreditLedgerAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);
        CreditReservationHandle? creditReservation = null;
        if (enforceCredits)
        {
            var estIn = Math.Max(32, totalChars / 4);
            var estOut = Math.Min(request.MaxOutputTokens ?? 512, 2048);
            var conservative = await creditLedger.EstimateRequiredCreditsAsync(request.ModelId, request.OperationType, estIn, estOut, cancellationToken).ConfigureAwait(false);
            creditReservation = await creditLedger.ReserveForRequestAsync(cloudAccountId, idempotencyKey, conservative, cancellationToken).ConfigureAwait(false);
            if (!creditReservation.Allowed)
            {
                return await RecordDeniedGenerationAsync(cloudAccountId, deviceConnectionId, idempotencyKey, correlationId, request,
                    creditReservation.ErrorCode ?? "INSUFFICIENT_CREDITS", creditReservation.ErrorMessage ?? "Insufficient AI credits.", utcNow, cancellationToken).ConfigureAwait(false);
            }
        }

        var reservationId = await reservations.ReserveAsync(cloudAccountId, idempotencyKey, Math.Max(64, totalChars / 4), cancellationToken).ConfigureAwait(false);

        // 5. Dispatch to server-side upstream provider with bounded timeout.
        var timeout = TimeSpan.FromSeconds(Math.Clamp(options.Value.UpstreamTimeoutSeconds, 5, 180));
        var result = await upstreamProvider.GenerateTextAsync(request, correlationId, timeout, cancellationToken).ConfigureAwait(false);

        if (result.Succeeded)
        {
            await reservations.ReconcileAsync(reservationId, result.TotalTokens, CancellationToken.None).ConfigureAwait(false);
            if (creditReservation is not null)
            {
                await creditLedger.ReconcileUsageAsync(cloudAccountId, creditReservation, request.ModelId, request.OperationType, result.InputTokens, result.OutputTokens, CancellationToken.None).ConfigureAwait(false);
            }
        }
        else
        {
            await reservations.ReleaseAsync(reservationId, CancellationToken.None).ConfigureAwait(false);
            if (creditReservation is not null)
            {
                await creditLedger.ReleaseReservationAsync(cloudAccountId, creditReservation, CancellationToken.None).ConfigureAwait(false);
            }
        }

        db.ManagedAiUsageRecords.Add(new ManagedAiUsageRecord
        {
            Id = Guid.NewGuid(),
            CloudAccountId = cloudAccountId,
            DeviceConnectionId = deviceConnectionId,
            IdempotencyKey = idempotencyKey,
            CorrelationId = correlationId,
            UpstreamProvider = upstreamProvider.ProviderName,
            RequestedModelId = request.ModelId,
            ExecutedModelId = result.ExecutedModelId,
            OperationType = request.OperationType,
            InputTokens = result.InputTokens,
            OutputTokens = result.OutputTokens,
            EmbeddingTokens = 0,
            TotalTokens = result.TotalTokens,
            Status = result.Succeeded ? ManagedAiRequestStatus.Succeeded : ManagedAiRequestStatus.Failed,
            EstimatedProviderCostUsd = result.EstimatedProviderCostUsd,
            DurationMs = result.DurationMs,
            ErrorCode = result.ErrorCode,
            CreatedUtc = utcNow
        });
        await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);

        logger.LogInformation("Managed AI generation completed for account {AccountId} model {Model} status {Status} tokens {Tokens}",
            cloudAccountId, request.ModelId, result.Succeeded ? "Succeeded" : result.ErrorCode, result.TotalTokens);

        return result;
    }

    public async Task<ManagedEmbeddingResponse> GenerateEmbeddingsAsync(
        Guid cloudAccountId,
        Guid? deviceConnectionId,
        ManagedEmbeddingRequest request,
        string correlationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? correlationId : request.IdempotencyKey.Trim();
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        var existing = await db.ManagedAiUsageRecords.AsNoTracking()
            .FirstOrDefaultAsync(u => u.CloudAccountId == cloudAccountId && u.IdempotencyKey == idempotencyKey, cancellationToken)
            .ConfigureAwait(false);

        if (existing is not null)
        {
            return new ManagedEmbeddingResponse(
                false, existing.CorrelationId, [], 0, existing.ExecutedModelId ?? existing.RequestedModelId,
                existing.EmbeddingTokens, existing.EstimatedProviderCostUsd, existing.DurationMs, true,
                "DUPLICATE_REQUEST", "A request with this IdempotencyKey was already processed.");
        }

        if (request.Inputs is null || request.Inputs.Count == 0 || request.Inputs.Count > options.Value.MaxEmbeddingBatchSize)
        {
            return await RecordDeniedEmbeddingAsync(cloudAccountId, deviceConnectionId, idempotencyKey, correlationId, request,
                "BATCH_SIZE_INVALID", $"Embedding batch must contain between 1 and {options.Value.MaxEmbeddingBatchSize} items.", utcNow, cancellationToken).ConfigureAwait(false);
        }

        var totalChars = request.Inputs.Sum(i => i?.Length ?? 0);
        if (totalChars > options.Value.MaxRequestCharacters)
        {
            return await RecordDeniedEmbeddingAsync(cloudAccountId, deviceConnectionId, idempotencyKey, correlationId, request,
                "REQUEST_SIZE_INVALID", $"Total embedding input exceeds {options.Value.MaxRequestCharacters:N0} characters.", utcNow, cancellationToken).ConfigureAwait(false);
        }

        var (allowed, errCode, errMsg, _) = await entitlements.EvaluateManagedAiAccessAsync(
            cloudAccountId, request.ModelId, isEmbedding: true, requestedMaxTokens: null, cancellationToken).ConfigureAwait(false);

        if (!allowed)
        {
            return await RecordDeniedEmbeddingAsync(cloudAccountId, deviceConnectionId, idempotencyKey, correlationId, request,
                errCode ?? "FORBIDDEN", errMsg ?? "Managed embedding request denied.", utcNow, cancellationToken).ConfigureAwait(false);
        }

        var reservationId = await reservations.ReserveAsync(cloudAccountId, idempotencyKey, Math.Max(16, totalChars / 4), cancellationToken).ConfigureAwait(false);
        var timeout = TimeSpan.FromSeconds(Math.Clamp(options.Value.UpstreamTimeoutSeconds, 5, 180));
        var result = await upstreamProvider.GenerateEmbeddingsAsync(request, correlationId, timeout, cancellationToken).ConfigureAwait(false);

        if (result.Succeeded)
        {
            await reservations.ReconcileAsync(reservationId, result.EmbeddingTokens, CancellationToken.None).ConfigureAwait(false);
        }
        else
        {
            await reservations.ReleaseAsync(reservationId, CancellationToken.None).ConfigureAwait(false);
        }

        db.ManagedAiUsageRecords.Add(new ManagedAiUsageRecord
        {
            Id = Guid.NewGuid(),
            CloudAccountId = cloudAccountId,
            DeviceConnectionId = deviceConnectionId,
            IdempotencyKey = idempotencyKey,
            CorrelationId = correlationId,
            UpstreamProvider = upstreamProvider.ProviderName,
            RequestedModelId = request.ModelId,
            ExecutedModelId = result.ExecutedModelId,
            OperationType = ManagedAiOperationType.EmbeddingGeneration,
            InputTokens = 0,
            OutputTokens = 0,
            EmbeddingTokens = result.EmbeddingTokens,
            TotalTokens = result.EmbeddingTokens,
            Status = result.Succeeded ? ManagedAiRequestStatus.Succeeded : ManagedAiRequestStatus.Failed,
            EstimatedProviderCostUsd = result.EstimatedProviderCostUsd,
            DurationMs = result.DurationMs,
            ErrorCode = result.ErrorCode,
            CreatedUtc = utcNow
        });
        await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);

        return result;
    }

    private async Task<ManagedGenerationResponse> RecordDeniedGenerationAsync(
        Guid cloudAccountId, Guid? deviceConnectionId, string idempotencyKey, string correlationId,
        ManagedGenerationRequest request, string errorCode, string message, DateTime utcNow, CancellationToken ct)
    {
        db.ManagedAiUsageRecords.Add(new ManagedAiUsageRecord
        {
            Id = Guid.NewGuid(),
            CloudAccountId = cloudAccountId,
            DeviceConnectionId = deviceConnectionId,
            IdempotencyKey = idempotencyKey,
            CorrelationId = correlationId,
            UpstreamProvider = upstreamProvider.ProviderName,
            RequestedModelId = request.ModelId,
            OperationType = request.OperationType,
            Status = ManagedAiRequestStatus.Denied,
            ErrorCode = errorCode,
            CreatedUtc = utcNow
        });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        return new ManagedGenerationResponse(false, correlationId, string.Empty, request.ModelId, 0, 0, 0, null, 0, false, errorCode, message);
    }

    private async Task<ManagedEmbeddingResponse> RecordDeniedEmbeddingAsync(
        Guid cloudAccountId, Guid? deviceConnectionId, string idempotencyKey, string correlationId,
        ManagedEmbeddingRequest request, string errorCode, string message, DateTime utcNow, CancellationToken ct)
    {
        db.ManagedAiUsageRecords.Add(new ManagedAiUsageRecord
        {
            Id = Guid.NewGuid(),
            CloudAccountId = cloudAccountId,
            DeviceConnectionId = deviceConnectionId,
            IdempotencyKey = idempotencyKey,
            CorrelationId = correlationId,
            UpstreamProvider = upstreamProvider.ProviderName,
            RequestedModelId = request.ModelId,
            OperationType = ManagedAiOperationType.EmbeddingGeneration,
            Status = ManagedAiRequestStatus.Denied,
            ErrorCode = errorCode,
            CreatedUtc = utcNow
        });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        return new ManagedEmbeddingResponse(false, correlationId, [], 0, request.ModelId, 0, null, 0, false, errorCode, message);
    }

    private static Dictionary<string, ManagedTaskRouteRule> BuildEffectiveTaskRoutes(CloudGatewayOptions opts)
    {
        var defaultCompanion = opts.AllowedGenerationModels.FirstOrDefault() ?? "gpt-4o-mini";
        var defaultPlatinum = opts.AllowedGenerationModels.Count > 1 ? opts.AllowedGenerationModels[1] : defaultCompanion;
        var defaultProvider = Providers.CompositeManagedUpstreamAiProvider.InferProviderNameForModel(defaultCompanion);

        var defaults = new Dictionary<string, ManagedTaskRouteRule>(StringComparer.OrdinalIgnoreCase)
        {
            ["ResearchAssistant"] = new() { DisplayName = "Research Assistant", Provider = defaultProvider, CompanionModelId = defaultCompanion, PlatinumModelId = defaultPlatinum, CreditMultiplier = 1.0 },
            ["AcademicWriting"] = new() { DisplayName = "Academic Writing Agent", Provider = defaultProvider, CompanionModelId = defaultCompanion, PlatinumModelId = defaultPlatinum, CreditMultiplier = 1.0 },
            ["LiteratureReview"] = new() { DisplayName = "Literature Review Agent", Provider = defaultProvider, CompanionModelId = defaultCompanion, PlatinumModelId = defaultPlatinum, CreditMultiplier = 1.0 },
            ["ResearchMethodology"] = new() { DisplayName = "Research Methodology Agent", Provider = defaultProvider, CompanionModelId = defaultCompanion, PlatinumModelId = defaultPlatinum, CreditMultiplier = 1.0 },
            ["DiagramDesign"] = new() { DisplayName = "Diagram Design Agent", Provider = defaultProvider, CompanionModelId = defaultCompanion, PlatinumModelId = defaultPlatinum, CreditMultiplier = 1.0 },
            ["TechnicalDocumentation"] = new() { DisplayName = "Technical Documentation Agent", Provider = defaultProvider, CompanionModelId = defaultCompanion, PlatinumModelId = defaultPlatinum, CreditMultiplier = 1.0 },
            ["ManuscriptReview"] = new() { DisplayName = "Manuscript Review Agent", Provider = defaultProvider, CompanionModelId = defaultCompanion, PlatinumModelId = defaultPlatinum, CreditMultiplier = 1.0 }
        };

        foreach (var kv in opts.TaskRoutes)
        {
            if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value is not null)
            {
                defaults[kv.Key] = kv.Value;
            }
        }

        return defaults;
    }

    private async Task<bool> ShouldEnforceCreditLedgerAsync(Guid cloudAccountId, CancellationToken ct)
    {
        var hasPaidSub = await db.AccountSubscriptions.AsNoTracking()
            .AnyAsync(s => s.CloudAccountId == cloudAccountId && s.PlanTier != CloudPlanTier.Starter, ct)
            .ConfigureAwait(false);
        if (hasPaidSub) return true;

        return await db.CreditLedgerEntries.AsNoTracking()
            .AnyAsync(e => e.CloudAccountId == cloudAccountId, ct)
            .ConfigureAwait(false);
    }
}
