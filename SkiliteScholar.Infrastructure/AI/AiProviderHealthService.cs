using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Cloud;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.AI;

/// <summary>
/// Central AI provider health, official balance/quota visibility, and warning evaluation service.
/// Uses strictly lightweight, non-billable verification endpoints and never transmits research data.
/// </summary>
public sealed class AiProviderHealthService(
    IDbContextFactory<ScholarDbContext> dbFactory,
    ICurrentUserContext currentUser,
    IAiProviderProfileService profileService,
    IAiProviderConfigurationService configService,
    ICloudConnectionService cloudConnectionService,
    ICloudEntitlementService cloudEntitlementService,
    TimeProvider timeProvider,
    ILogger<AiProviderHealthService> logger,
    HttpClient? httpClient = null,
    IAiModelRoutingService? routingService = null) : IAiProviderHealthService
{
    private static readonly HttpClient SharedHealthClient = new() { Timeout = TimeSpan.FromSeconds(10) };
    private HttpClient Client => httpClient ?? SharedHealthClient;
    private readonly ConcurrentDictionary<(Guid ResearcherId, Guid ProfileId), AiProviderBalanceSnapshotDto> _balanceCache = new();
    private readonly ConcurrentDictionary<(Guid ResearcherId, Guid ProfileId), long> _latencyCache = new();

    private static readonly TimeSpan BalanceCacheTtl = TimeSpan.FromMinutes(10);

    public async Task<AiHealthDashboardSnapshotDto> GetDashboardAsync(
        bool refreshProviderBalances = false,
        AiWarningThresholdOptions? thresholds = null,
        CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        var effectiveThresholds = thresholds ?? new AiWarningThresholdOptions();
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        var activeKind = await configService.GetActiveProviderKindAsync(cancellationToken).ConfigureAwait(false);
        var isUsingCloud = activeKind == AiProviderKind.SkiliteCloud;

        var profiles = await profileService.ListForCurrentResearcherAsync(cancellationToken).ConfigureAwait(false);
        var personalProfiles = profiles.Where(p => p.AdapterKind != AiAdapterKind.SkiliteCloudManaged).ToList();

        var usageByProvider = await LoadLocalUsageSummariesAsync(researcherId, utcNow, cancellationToken).ConfigureAwait(false);
        var generalGenRoute = routingService is not null
            ? await routingService.ResolveEffectiveRouteAsync(AiTaskRole.GeneralGenerationDefault, null, cancellationToken).ConfigureAwait(false)
            : null;
        var generalEmbRoute = routingService is not null
            ? await routingService.ResolveEffectiveRouteAsync(AiTaskRole.GeneralEmbeddingDefault, null, cancellationToken).ConfigureAwait(false)
            : null;

        var snapshots = new List<AiProviderHealthSnapshotDto>(personalProfiles.Count);
        foreach (var profile in personalProfiles)
        {
            var balance = await GetOrFetchBalanceAsync(researcherId, profile, refreshProviderBalances, utcNow, cancellationToken).ConfigureAwait(false);
            var selectedGenForProfile = generalGenRoute?.Profile.Id == profile.Id ? generalGenRoute.ModelId : null;
            var selectedEmbForProfile = generalEmbRoute?.Profile.Id == profile.Id ? generalEmbRoute.ModelId : null;
            var snapshot = BuildProviderSnapshot(researcherId, profile, usageByProvider, balance, effectiveThresholds, selectedGenForProfile, selectedEmbForProfile);
            snapshots.Add(snapshot);
        }

        // Load Skilite Cloud status independently — connected Cloud never implies active Managed AI.
        var cloudConnected = false;
        var cloudPlan = "Starter (Local)";
        var cloudManagedEnabled = false;
        var cloudToday = 0;
        var cloudDailyLimit = 0;
        var cloudMsg = "Not connected to Skilite Cloud. Personal API and offline research remain available.";
        var allWarnings = snapshots.SelectMany(s => s.Warnings).ToList();

        try
        {
            var cloudStatus = await cloudConnectionService.GetStatusAsync(refreshFromServer: false, cancellationToken).ConfigureAwait(false);
            cloudConnected = cloudStatus.IsLinked && cloudStatus.State == CloudConnectionState.Connected;
            cloudPlan = CloudPlanNameFormatter.Format(cloudStatus.PlanTier);
            cloudManagedEnabled = cloudStatus.ManagedAiEnabled;
            cloudMsg = cloudStatus.StatusMessage;

            if (cloudConnected)
            {
                var ent = await cloudEntitlementService.GetCurrentEntitlementAsync(cancellationToken).ConfigureAwait(false);
                if (ent is not null)
                {
                    cloudPlan = CloudPlanNameFormatter.Format(ent.PlanTier);
                    cloudManagedEnabled = ent.ManagedAiEnabled;
                    cloudToday = ent.TodayRequestCount;
                    cloudDailyLimit = ent.DailyRequestLimit;
                    cloudMsg = ent.ManagedAiEnabled
                        ? $"Managed AI enabled ({cloudPlan} · {cloudToday}/{cloudDailyLimit} daily requests used)"
                        : ent.EntitlementNotice;

                    if (isUsingCloud && cloudDailyLimit > 0)
                    {
                        var pct = cloudToday * 100.0 / cloudDailyLimit;
                        var sev = ClassifyPercent(pct, effectiveThresholds);
                        if (sev != AiWarningSeverity.None)
                        {
                            allWarnings.Add(new AiAllowanceWarningDto(
                                sev,
                                "Skilite Cloud daily quota",
                                Math.Round(pct, 1),
                                $"Skilite Cloud daily requests at {pct:F0}% ({cloudToday}/{cloudDailyLimit}, server-verified).",
                                IsProviderReported: true,
                                RequiresAction: sev >= AiWarningSeverity.Critical));
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not query Skilite Cloud status for health dashboard (offline mode preserved).");
        }

        var defaultGen = (generalGenRoute is not null ? snapshots.FirstOrDefault(p => p.ProfileId == generalGenRoute.Profile.Id) : null)
            ?? snapshots.FirstOrDefault(p => p.IsEnabled && p.IsDefaultGeneration)
            ?? snapshots.FirstOrDefault(p => p.IsEnabled && p.HasCredentials);
        var defaultEmb = (generalEmbRoute is not null ? snapshots.FirstOrDefault(p => p.ProfileId == generalEmbRoute.Profile.Id) : null)
            ?? snapshots.FirstOrDefault(p => p.IsEnabled && p.IsDefaultEmbedding)
            ?? defaultGen;

        var isUsingLocalAi = activeKind == AiProviderKind.Ollama;
        var accessLabel = isUsingCloud
            ? "Skilite Cloud AI (Managed Gateway)"
            : isUsingLocalAi
                ? "Local AI (Ollama)"
                : defaultGen is not null
                    ? $"Personal API ({defaultGen.ProviderDisplayName})"
                    : "Personal API (Not configured)";

        // Batch 6A.2 (API-17): Always report capability-specific readiness (GenerationReadiness / EmbeddingReadiness),
        // NEVER connection HealthState, so a failed generation or untested embedding never displays "(Healthy)".
        var genSummary = isUsingCloud
            ? (cloudManagedEnabled ? $"Skilite Cloud AI ({cloudPlan})" : "Skilite Cloud AI (Entitlement required)")
            : defaultGen is not null
                ? $"{defaultGen.ProviderDisplayName} · {defaultGen.SelectedGenerationModel ?? "No model selected"} ({defaultGen.GenerationReadiness})"
                : "No enabled personal generation provider configured";

        var embSummary = isUsingCloud
            ? (cloudManagedEnabled ? $"Skilite Cloud AI Embeddings ({cloudPlan})" : "Skilite Cloud AI Embeddings (Entitlement required)")
            : defaultEmb is not null
                ? $"{defaultEmb.ProviderDisplayName} · {defaultEmb.SelectedEmbeddingModel ?? "No embedding model selected"} ({defaultEmb.EmbeddingReadiness})"
                : "No enabled personal embedding provider configured";

        return new AiHealthDashboardSnapshotDto(
            IsUsingSkiliteCloudAi: isUsingCloud,
            ActiveAccessMethodLabel: accessLabel,
            ActiveGenerationSummary: genSummary,
            ActiveEmbeddingSummary: embSummary,
            PersonalProviders: snapshots,
            CloudConnected: cloudConnected,
            CloudPlanDisplayName: cloudPlan,
            CloudManagedAiEnabled: cloudManagedEnabled,
            CloudTodayRequests: cloudToday,
            CloudDailyRequestLimit: cloudDailyLimit,
            CloudStatusMessage: cloudMsg,
            ActiveWarnings: allWarnings,
            CapturedUtc: utcNow);
    }

    public async Task<AiProviderHealthSnapshotDto> RefreshConnectionHealthAsync(
        Guid profileId,
        bool checkBalance = true,
        AiWarningThresholdOptions? thresholds = null,
        CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        var effectiveThresholds = thresholds ?? new AiWarningThresholdOptions();
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        var testResult = await profileService.TestConnectionAsync(profileId, cancellationToken).ConfigureAwait(false);
        _latencyCache[(researcherId, profileId)] = testResult.DurationMs;

        var refreshedProfile = await profileService.GetByIdAsync(profileId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Provider connection not found.");

        var balance = await GetOrFetchBalanceAsync(researcherId, refreshedProfile, forceRefresh: checkBalance, utcNow, cancellationToken).ConfigureAwait(false);
        var usageByProvider = await LoadLocalUsageSummariesAsync(researcherId, utcNow, cancellationToken).ConfigureAwait(false);

        return BuildProviderSnapshot(researcherId, refreshedProfile, usageByProvider, balance, effectiveThresholds);
    }

    public IReadOnlyList<AiAllowanceWarningDto> EvaluateWarnings(
        AiProviderHealthSnapshotDto provider,
        AiWarningThresholdOptions? thresholds = null)
    {
        var opt = thresholds ?? new AiWarningThresholdOptions();
        var warnings = new List<AiAllowanceWarningDto>();
        if (!provider.IsEnabled) return warnings;

        // 1. Provider-reported monetary balance warning (only when genuinely reported by provider).
        if (provider.Balance.IsAvailableFromProvider && provider.Balance.MonetaryBalance is { } balance)
        {
            var currency = provider.Balance.CurrencyCode ?? "USD";
            if (balance <= 0m)
            {
                warnings.Add(new AiAllowanceWarningDto(
                    AiWarningSeverity.Exhausted,
                    $"{provider.ConnectionName} provider balance",
                    100.0,
                    $"{provider.ConnectionName} reports {balance:F2} {currency} remaining (provider-reported balance exhausted).",
                    IsProviderReported: true,
                    RequiresAction: true));
            }
            else if (balance <= opt.LowBalanceThresholdAmount)
            {
                warnings.Add(new AiAllowanceWarningDto(
                    AiWarningSeverity.Critical,
                    $"{provider.ConnectionName} provider balance",
                    null,
                    $"{provider.ConnectionName} reports low balance: {balance:F2} {currency} (below {opt.LowBalanceThresholdAmount:F2} {currency} threshold).",
                    IsProviderReported: true,
                    RequiresAction: true));
            }
        }

        // 2. Provider-reported quota limit warning (e.g., OpenRouter key limit).
        if (provider.Balance.IsAvailableFromProvider &&
            provider.Balance.QuotaLimitUnits is > 0m and var limit &&
            provider.Balance.RemainingQuotaUnits is { } remaining)
        {
            var used = Math.Max(0m, limit - remaining);
            var pct = (double)(used * 100m / limit);
            var sev = ClassifyPercent(pct, opt);
            if (sev != AiWarningSeverity.None)
            {
                warnings.Add(new AiAllowanceWarningDto(
                    sev,
                    $"{provider.ConnectionName} provider quota",
                    Math.Round(pct, 1),
                    $"{provider.ConnectionName} provider-reported quota at {pct:F0}% ({remaining:F2} remaining of {limit:F2}).",
                    IsProviderReported: true,
                    RequiresAction: sev >= AiWarningSeverity.Critical));
            }
        }

        // 3. Skilite Scholar local daily request limit (explicitly labelled local limit).
        if (provider.LocalDailyRequestLimit is > 0 and var dailyLimit)
        {
            var pct = provider.LocalTodayRequests * 100.0 / dailyLimit;
            var sev = ClassifyPercent(pct, opt);
            if (sev != AiWarningSeverity.None)
            {
                warnings.Add(new AiAllowanceWarningDto(
                    sev,
                    $"{provider.ConnectionName} local daily limit",
                    Math.Round(pct, 1),
                    $"{provider.ConnectionName} local daily requests at {pct:F0}% ({provider.LocalTodayRequests}/{dailyLimit}; local Skilite Scholar limit, not provider billing).",
                    IsProviderReported: false,
                    RequiresAction: sev >= AiWarningSeverity.Critical));
            }
        }

        // 4. Skilite Scholar local monthly estimated spend limit (explicitly labelled local estimate).
        if (provider.LocalMonthlySpendLimitUsd is > 0m and var monthlyLimit &&
            provider.LocalMonthEstimatedSpendUsd is > 0m and var spent)
        {
            var pct = (double)(spent * 100m / monthlyLimit);
            var sev = ClassifyPercent(pct, opt);
            if (sev != AiWarningSeverity.None)
            {
                warnings.Add(new AiAllowanceWarningDto(
                    sev,
                    $"{provider.ConnectionName} local spend estimate",
                    Math.Round(pct, 1),
                    $"{provider.ConnectionName} local estimated monthly spend at {pct:F0}% (${spent:F2} / ${monthlyLimit:F2} USD; local estimate only).",
                    IsProviderReported: false,
                    RequiresAction: sev >= AiWarningSeverity.Critical));
            }
        }

        return warnings;
    }

    private AiProviderHealthSnapshotDto BuildProviderSnapshot(
        Guid researcherId,
        AiProviderProfileDto profile,
        Dictionary<AiProviderKind, LocalUsageBucket> usageByProvider,
        AiProviderBalanceSnapshotDto balance,
        AiWarningThresholdOptions thresholds,
        string? explicitSelectedGenModel = null,
        string? explicitSelectedEmbModel = null)
    {
        var kind = MapAdapterToProviderKind(profile.AdapterKind);
        usageByProvider.TryGetValue(kind, out var usage);

        var healthState = ResolveHealthState(profile, usage);
        var isVerified = profile.IsEnabled &&
            (profile.LastConnectionStatus == AiConnectionStatus.ConnectionSuccessful ||
             (usage?.LastSuccessUtc is not null && profile.LastConnectionStatus != AiConnectionStatus.AuthenticationFailed));

        var genModel = !string.IsNullOrWhiteSpace(explicitSelectedGenModel)
            ? explicitSelectedGenModel
            : AiModelRecommendationPolicy.SelectRecommendedGenerationModel(profile.AdapterKind, profile.ProviderPresetId, profile.Models)?.ModelId;
        var embModel = !string.IsNullOrWhiteSpace(explicitSelectedEmbModel)
            ? explicitSelectedEmbModel
            : AiModelRecommendationPolicy.SelectRecommendedEmbeddingModel(profile.AdapterKind, profile.Models)?.ModelId;
        var latency = _latencyCache.TryGetValue((researcherId, profile.Id), out var ms) ? ms : (long?)null;

        var connectionReadiness = !profile.IsEnabled ? "Disabled"
            : profile.LastConnectionStatus == AiConnectionStatus.ConnectionSuccessful ? "Connected"
            : profile.LastConnectionStatus is AiConnectionStatus.AuthenticationFailed or AiConnectionStatus.InsufficientAccess
                or AiConnectionStatus.NetworkUnavailable or AiConnectionStatus.ModelUnavailable
                or AiConnectionStatus.RateLimited ? "Connection Failed"
            : "Not Connected";

        // Model-scoped generation readiness: changing selected model never inherits an unrelated model's status!
        var modelGenStats = (!string.IsNullOrWhiteSpace(genModel) && usage?.ByModel.TryGetValue(genModel, out var msRec) == true) ? msRec : null;
        var generationReadiness = !profile.IsEnabled ? "Unavailable"
            : string.IsNullOrWhiteSpace(genModel) ? "Action Required"
            : !AiModelRecommendationPolicy.SupportsSystemInstructions(profile.AdapterKind, genModel) ? "Action Required (Incompatible model)"
            : modelGenStats?.LastFailureUtc is { } failUtc && (modelGenStats.LastSuccessUtc is null || failUtc > modelGenStats.LastSuccessUtc.Value)
                ? $"Action Required ({modelGenStats.RecentFailure})"
            : modelGenStats?.LastSuccessUtc is not null ? "Ready"
            : "Not Tested";

        var embeddingReadiness = !profile.IsEnabled ? "Unavailable"
            : profile.AdapterKind == AiAdapterKind.AnthropicNative ? "Unavailable"
            : string.IsNullOrWhiteSpace(embModel) ? "Action Required"
            : usage?.LastEmbeddingFailureUtc is { } embFail && (usage.LastEmbeddingSuccessUtc is null || embFail > usage.LastEmbeddingSuccessUtc.Value)
                ? "Action Required"
            : usage?.LastEmbeddingSuccessUtc is not null ? "Ready"
            : "Not Tested";

        var hasNativeImgModels = AiModelRecommendationPolicy.FilterNativeImageGenerationModels(profile.AdapterKind, profile.Models).Count > 0;
        var imageGenReadiness = !profile.IsEnabled ? "Unavailable"
            : !hasNativeImgModels ? "Unavailable"
            : usage?.LastImageSuccessUtc is not null ? "Ready"
            : "Not Tested";

        var hasVisionModels = profile.Models.Any(m => m.SupportsImageInput);
        var visionReadiness = !profile.IsEnabled ? "Unavailable"
            : !hasVisionModels ? "Unavailable"
            : "Ready (model-dependent)";

        var statusMsg = !profile.IsEnabled
            ? "Provider connection is disabled."
            : !profile.HasCredentialConfigured && profile.AdapterKind is not (AiAdapterKind.OllamaLocal or AiAdapterKind.SkiliteCloudManaged)
                ? "No API key saved for this connection."
                : !string.IsNullOrWhiteSpace(profile.LastConnectionMessage)
                    ? profile.LastConnectionMessage
                    : healthState == AiProviderHealthState.Untested
                        ? "Saved locally (untested). Run Test Connection to verify availability."
                        : healthState.ToString();

        var draft = new AiProviderHealthSnapshotDto(
            ProfileId: profile.Id,
            ConnectionName: profile.ConnectionName,
            ProviderPresetId: profile.ProviderPresetId,
            ProviderDisplayName: profile.ProviderDisplayName,
            AdapterKind: profile.AdapterKind,
            IsEnabled: profile.IsEnabled,
            HasCredentials: profile.HasCredentialConfigured,
            IsDefaultGeneration: profile.IsDefaultGeneration,
            IsDefaultEmbedding: profile.IsDefaultEmbedding,
            SelectedGenerationModel: genModel,
            SelectedEmbeddingModel: embModel,
            HealthState: healthState,
            StatusMessage: statusMsg,
            IsVerified: isVerified,
            LastHealthCheckUtc: profile.LastTestedUtc,
            LastSuccessfulConnectionUtc: profile.LastConnectionStatus == AiConnectionStatus.ConnectionSuccessful ? profile.LastTestedUtc : null,
            LastSuccessfulGenerationUtc: modelGenStats?.LastSuccessUtc ?? usage?.LastSuccessUtc,
            LastLatencyMs: latency,
            RecentFailureCategory: modelGenStats?.RecentFailure ?? usage?.RecentFailure ?? AiErrorCategory.None,
            Balance: balance,
            LocalTodayRequests: usage?.TodayRequests ?? 0,
            LocalDailyRequestLimit: profile.DailyRequestLimit,
            LocalMonthEstimatedSpendUsd: usage?.MonthEstimatedSpendUsd,
            LocalMonthlySpendLimitUsd: profile.MonthlyEstimatedSpendLimitUsd,
            LocalMonthInputTokens: usage?.MonthInputTokens ?? 0,
            LocalMonthOutputTokens: usage?.MonthOutputTokens ?? 0,
            Warnings: [],
            ConnectionReadiness: connectionReadiness,
            GenerationReadiness: generationReadiness,
            EmbeddingReadiness: embeddingReadiness,
            ImageGenerationReadiness: imageGenReadiness,
            VisionReadiness: visionReadiness,
            LastUsedModelId: usage?.LastUsedModelId,
            TotalRequests: usage?.TotalRequests ?? 0,
            SuccessfulRequests: usage?.SuccessfulRequests ?? 0,
            FailedRequests: usage?.FailedRequests ?? 0,
            ImageOperationsCount: usage?.ImageOperationsCount ?? 0,
            CatalogLastRefreshedUtc: profile.LastTestedUtc);

        return draft with { Warnings = EvaluateWarnings(draft, thresholds) };
    }

    private async Task<AiProviderBalanceSnapshotDto> GetOrFetchBalanceAsync(
        Guid researcherId,
        AiProviderProfileDto profile,
        bool forceRefresh,
        DateTime utcNow,
        CancellationToken ct)
    {
        var billingUrl = GetOfficialBillingUrl(profile.ProviderPresetId);
        if (profile.AdapterKind == AiAdapterKind.OllamaLocal)
        {
            return new AiProviderBalanceSnapshotDto(false, "Local runtime (no provider billing)", null, null, null, null, null, utcNow, "Runs locally via Ollama.");
        }

        if (!SupportsOfficialBalanceEndpoint(profile.ProviderPresetId))
        {
            return new AiProviderBalanceSnapshotDto(
                IsAvailableFromProvider: false,
                DisplayText: "Balance unavailable from provider.",
                MonetaryBalance: null,
                CurrencyCode: null,
                RemainingQuotaUnits: null,
                QuotaLimitUnits: null,
                BillingDashboardUrl: billingUrl,
                RetrievedUtc: null,
                SourceNote: "This provider does not expose account balance via a standard generation API key.");
        }

        if (!forceRefresh &&
            _balanceCache.TryGetValue((researcherId, profile.Id), out var cached) &&
            cached.RetrievedUtc.HasValue &&
            utcNow - cached.RetrievedUtc.Value < BalanceCacheTtl)
        {
            return cached;
        }

        if (!profile.IsEnabled || !profile.HasCredentialConfigured)
        {
            return new AiProviderBalanceSnapshotDto(false, "Balance unavailable from provider.", null, null, null, null, billingUrl, null,
                "Enable this provider and save credentials to query provider balance.");
        }

        var apiKey = await profileService.TryReadProfileCredentialAsync(researcherId, profile.Id, profile.AdapterKind, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new AiProviderBalanceSnapshotDto(false, "Balance unavailable from provider.", null, null, null, null, billingUrl, null,
                "No saved credential available.");
        }

        try
        {
            var fetched = string.Equals(profile.ProviderPresetId, "deepseek", StringComparison.OrdinalIgnoreCase)
                ? await QueryDeepSeekBalanceAsync(profile.BaseUrl, apiKey, billingUrl, utcNow, ct).ConfigureAwait(false)
                : await QueryOpenRouterKeyQuotaAsync(profile.BaseUrl, apiKey, billingUrl, utcNow, ct).ConfigureAwait(false);
            _balanceCache[(researcherId, profile.Id)] = fetched;
            return fetched;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Provider balance lookup unavailable for preset {Preset}", profile.ProviderPresetId);
            return new AiProviderBalanceSnapshotDto(false, "Balance unavailable from provider.", null, null, null, null, billingUrl, utcNow,
                "Balance endpoint could not be reached; check your provider billing dashboard.");
        }
    }

    private async Task<AiProviderBalanceSnapshotDto> QueryDeepSeekBalanceAsync(
        string baseUrl, string apiKey, string? billingUrl, DateTime utcNow, CancellationToken ct)
    {
        var root = baseUrl.TrimEnd('/');
        if (root.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) root = root[..^3];
        var endpoint = $"{root}/user/balance";

        using var req = new HttpRequestMessage(HttpMethod.Get, endpoint);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        using var resp = await Client.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            return new AiProviderBalanceSnapshotDto(false, "Balance unavailable from provider.", null, null, null, null, billingUrl, utcNow,
                $"Provider balance endpoint returned HTTP {(int)resp.StatusCode}.");
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        if (doc.RootElement.TryGetProperty("balance_infos", out var infos) && infos.ValueKind == JsonValueKind.Array && infos.GetArrayLength() > 0)
        {
            var first = infos[0];
            var currency = first.TryGetProperty("currency", out var cProp) ? cProp.GetString() ?? "USD" : "USD";
            var rawBal = first.TryGetProperty("total_balance", out var bProp) ? bProp.GetString() : null;
            if (decimal.TryParse(rawBal, NumberStyles.Any, CultureInfo.InvariantCulture, out var bal))
            {
                return new AiProviderBalanceSnapshotDto(
                    IsAvailableFromProvider: true,
                    DisplayText: $"{bal:F2} {currency} (Provider-reported)",
                    MonetaryBalance: bal,
                    CurrencyCode: currency,
                    RemainingQuotaUnits: null,
                    QuotaLimitUnits: null,
                    BillingDashboardUrl: billingUrl,
                    RetrievedUtc: utcNow,
                    SourceNote: "Verified from DeepSeek /user/balance.");
            }
        }

        return new AiProviderBalanceSnapshotDto(false, "Balance unavailable from provider.", null, null, null, null, billingUrl, utcNow,
            "Provider response did not include balance_infos.");
    }

    private async Task<AiProviderBalanceSnapshotDto> QueryOpenRouterKeyQuotaAsync(
        string baseUrl, string apiKey, string? billingUrl, DateTime utcNow, CancellationToken ct)
    {
        var endpoint = $"{baseUrl.TrimEnd('/')}/auth/key";

        using var req = new HttpRequestMessage(HttpMethod.Get, endpoint);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        using var resp = await Client.SendAsync(req, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            return new AiProviderBalanceSnapshotDto(false, "Balance unavailable from provider.", null, null, null, null, billingUrl, utcNow,
                $"Provider quota endpoint returned HTTP {(int)resp.StatusCode}.");
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            decimal? limit = data.TryGetProperty("limit", out var lProp) && lProp.ValueKind == JsonValueKind.Number ? lProp.GetDecimal() : null;
            decimal? usage = data.TryGetProperty("usage", out var uProp) && uProp.ValueKind == JsonValueKind.Number ? uProp.GetDecimal() : null;
            if (limit.HasValue && usage.HasValue)
            {
                var remaining = Math.Max(0m, limit.Value - usage.Value);
                return new AiProviderBalanceSnapshotDto(
                    IsAvailableFromProvider: true,
                    DisplayText: $"${remaining:F2} remaining of ${limit.Value:F2} USD (Provider-reported)",
                    MonetaryBalance: remaining,
                    CurrencyCode: "USD",
                    RemainingQuotaUnits: remaining,
                    QuotaLimitUnits: limit.Value,
                    BillingDashboardUrl: billingUrl,
                    RetrievedUtc: utcNow,
                    SourceNote: "Verified from OpenRouter /auth/key.");
            }
        }

        return new AiProviderBalanceSnapshotDto(false, "Balance unavailable from provider.", null, null, null, null, billingUrl, utcNow,
            "No credit limit configured on this OpenRouter key.");
    }

    private sealed record ModelUsageStats(
        DateTime? LastSuccessUtc,
        DateTime? LastFailureUtc,
        AiErrorCategory RecentFailure);

    private sealed record LocalUsageBucket(
        int TodayRequests,
        int TotalRequests,
        int SuccessfulRequests,
        int FailedRequests,
        int ImageOperationsCount,
        int MonthInputTokens,
        int MonthOutputTokens,
        decimal? MonthEstimatedSpendUsd,
        DateTime? LastSuccessUtc,
        DateTime? LastFailureUtc,
        DateTime? LastEmbeddingSuccessUtc,
        DateTime? LastEmbeddingFailureUtc,
        DateTime? LastImageSuccessUtc,
        string? LastUsedModelId,
        AiErrorCategory RecentFailure,
        Dictionary<string, ModelUsageStats> ByModel);

    private async Task<Dictionary<AiProviderKind, LocalUsageBucket>> LoadLocalUsageSummariesAsync(
        Guid researcherId, DateTime utcNow, CancellationToken ct)
    {
        var todayStart = utcNow.Date;
        var monthStart = new DateTime(utcNow.Year, utcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc);

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var records = await db.AiUsageRecords.AsNoTracking()
            .Where(r => r.ResearcherId == researcherId && r.CreatedUtc >= monthStart)
            .OrderByDescending(r => r.CreatedUtc)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var result = new Dictionary<AiProviderKind, LocalUsageBucket>();
        foreach (var group in records.GroupBy(r => r.ProviderKind))
        {
            var today = group.Count(r => r.CreatedUtc >= todayStart);
            var total = group.Count();
            var okCount = group.Count(r => r.Succeeded);
            var failCount = total - okCount;
            var imgCount = group.Count(r => r.OperationType == AiOperationType.ImageGeneration);
            var inTok = group.Sum(r => r.InputTokens);
            var outTok = group.Sum(r => r.OutputTokens);
            var spendRecords = group.Where(r => r.EstimatedCostUsd.HasValue).ToList();
            decimal? spend = spendRecords.Count > 0 ? spendRecords.Sum(r => r.EstimatedCostUsd!.Value) : null;
            var lastSuccess = group.FirstOrDefault(r => r.Succeeded && r.OperationType == AiOperationType.TextGeneration)?.CreatedUtc;
            var lastFailureRec = group.FirstOrDefault(r => !r.Succeeded && r.OperationType == AiOperationType.TextGeneration);
            var lastEmbSuccess = group.FirstOrDefault(r => r.Succeeded && r.OperationType == AiOperationType.EmbeddingGeneration)?.CreatedUtc;
            var lastEmbFail = group.FirstOrDefault(r => !r.Succeeded && r.OperationType == AiOperationType.EmbeddingGeneration)?.CreatedUtc;
            var lastImgSuccess = group.FirstOrDefault(r => r.Succeeded && r.OperationType == AiOperationType.ImageGeneration)?.CreatedUtc;
            var lastUsedModel = group.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.ReturnedModelId ?? r.RequestedModelId)) is { } lastRec
                ? (lastRec.ReturnedModelId ?? lastRec.RequestedModelId)
                : null;
            var recentFailure = lastFailureRec?.ErrorCategory ?? group.FirstOrDefault(r => !r.Succeeded)?.ErrorCategory ?? AiErrorCategory.None;

            var byModel = new Dictionary<string, ModelUsageStats>(StringComparer.OrdinalIgnoreCase);
            foreach (var mg in group.Where(r => r.OperationType == AiOperationType.TextGeneration && !string.IsNullOrWhiteSpace(r.RequestedModelId))
                                    .GroupBy(r => r.RequestedModelId!, StringComparer.OrdinalIgnoreCase))
            {
                var mSucc = mg.FirstOrDefault(r => r.Succeeded)?.CreatedUtc;
                var mFail = mg.FirstOrDefault(r => !r.Succeeded);
                byModel[mg.Key] = new ModelUsageStats(mSucc, mFail?.CreatedUtc, mFail?.ErrorCategory ?? AiErrorCategory.None);
            }

            result[group.Key] = new LocalUsageBucket(
                today, total, okCount, failCount, imgCount, inTok, outTok, spend,
                lastSuccess, lastFailureRec?.CreatedUtc, lastEmbSuccess, lastEmbFail, lastImgSuccess,
                lastUsedModel, recentFailure, byModel);
        }

        return result;
    }

    private static AiProviderHealthState ResolveHealthState(AiProviderProfileDto profile, LocalUsageBucket? usage)
    {
        if (!profile.IsEnabled) return AiProviderHealthState.Disabled;
        if (!profile.HasCredentialConfigured && profile.AdapterKind is not (AiAdapterKind.OllamaLocal or AiAdapterKind.SkiliteCloudManaged))
            return AiProviderHealthState.Untested;

        return profile.LastConnectionStatus switch
        {
            AiConnectionStatus.ConnectionSuccessful => usage?.RecentFailure == AiErrorCategory.RateLimited
                ? AiProviderHealthState.RateLimited
                : AiProviderHealthState.Healthy,
            AiConnectionStatus.AuthenticationFailed or AiConnectionStatus.InsufficientAccess => AiProviderHealthState.AuthFailed,
            AiConnectionStatus.RateLimited => AiProviderHealthState.RateLimited,
            AiConnectionStatus.NetworkUnavailable or AiConnectionStatus.ModelUnavailable => AiProviderHealthState.Unavailable,
            AiConnectionStatus.ConfiguredNotTested or AiConnectionStatus.NotConfigured => AiProviderHealthState.Untested,
            _ => AiProviderHealthState.Degraded
        };
    }

    private static AiWarningSeverity ClassifyPercent(double percent, AiWarningThresholdOptions opt)
    {
        if (percent >= opt.ExhaustedPercent) return AiWarningSeverity.Exhausted;
        if (percent >= opt.CriticalPercent) return AiWarningSeverity.Critical;
        if (percent >= opt.LowPercent) return AiWarningSeverity.Low;
        if (percent >= opt.ApproachingPercent) return AiWarningSeverity.Approaching;
        return AiWarningSeverity.None;
    }

    private static bool SupportsOfficialBalanceEndpoint(string presetId) =>
        string.Equals(presetId, "deepseek", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(presetId, "openrouter", StringComparison.OrdinalIgnoreCase);

    private static string? GetOfficialBillingUrl(string presetId) => presetId.ToLowerInvariant() switch
    {
        "openai" => "https://platform.openai.com/settings/organization/billing/overview",
        "gemini" => "https://aistudio.google.com/apikey",
        "anthropic" => "https://console.anthropic.com/settings/billing",
        "deepseek" => "https://platform.deepseek.com/usage",
        "openrouter" => "https://openrouter.ai/credits",
        "groq" => "https://console.groq.com/settings/billing",
        "mistral" => "https://console.mistral.ai/billing/",
        _ => null
    };

    private static AiProviderKind MapAdapterToProviderKind(AiAdapterKind adapter) => adapter switch
    {
        AiAdapterKind.GeminiNative => AiProviderKind.GoogleGemini,
        AiAdapterKind.AnthropicNative => AiProviderKind.AnthropicClaude,
        AiAdapterKind.OllamaLocal => AiProviderKind.Ollama,
        AiAdapterKind.SkiliteCloudManaged => AiProviderKind.SkiliteCloud,
        _ => AiProviderKind.OpenAi
    };

    private Guid EnsureAuthenticatedResearcher()
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        return currentUser.ResearcherId.Value;
    }
}
