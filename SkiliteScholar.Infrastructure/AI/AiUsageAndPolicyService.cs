using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.AI;

/// <summary>
/// Persists researcher-scoped AI usage records and enforces local pre-dispatch usage limits
/// (token cap, daily request cap, monthly estimated spend cap, and per-researcher concurrency cap).
/// </summary>
public sealed class AiUsageAndPolicyService(
    IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser,
    IWorkspaceService workspaceService,
    TimeProvider timeProvider) : IAiUsageService, IAiRequestPolicy
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _researcherSemaphores = new();
    private readonly ConcurrentDictionary<Guid, int> _semaphoreCaps = new();

    public async Task RecordUsageAsync(AiUsageRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (record.Id == Guid.Empty) record.Id = Guid.NewGuid();
        if (record.CreatedUtc == default) record.CreatedUtc = timeProvider.GetUtcNow().UtcDateTime;

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        context.AiUsageRecords.Add(record);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<AiUsageSummaryDto> GetSummaryForCurrentResearcherAsync(
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        Guid? workspaceId = null,
        CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        if (workspaceId.HasValue)
        {
            await workspaceService.EnsureAuthorizedOwnerAsync(workspaceId.Value, cancellationToken).ConfigureAwait(false);
        }

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = context.AiUsageRecords
            .AsNoTracking()
            .Where(r => r.ResearcherId == researcherId);

        if (workspaceId.HasValue) query = query.Where(r => r.WorkspaceId == workspaceId.Value);
        if (fromUtc.HasValue) query = query.Where(r => r.CreatedUtc >= fromUtc.Value);
        if (toUtc.HasValue) query = query.Where(r => r.CreatedUtc <= toUtc.Value);

        var rows = await query.ToListAsync(cancellationToken).ConfigureAwait(false);

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var todayStart = now.Date;
        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);

        // Compute daily and monthly counters directly from the researcher's full month history.
        var monthRows = await context.AiUsageRecords
            .AsNoTracking()
            .Where(r => r.ResearcherId == researcherId && r.CreatedUtc >= monthStart)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var todayCount = monthRows.Count(r => r.CreatedUtc >= todayStart);
        var monthCount = monthRows.Count;
        var monthSpend = monthRows.Where(r => r.EstimatedCostUsd.HasValue).Sum(r => r.EstimatedCostUsd!.Value);
        var hasUnpriced = rows.Any(r => r.Succeeded && !r.EstimatedCostUsd.HasValue && (r.InputTokens > 0 || r.OutputTokens > 0 || r.EmbeddingTokens > 0));

        var byModel = rows
            .GroupBy(r => string.IsNullOrWhiteSpace(r.ReturnedModelId) ? r.RequestedModelId : r.ReturnedModelId)
            .Select(g => new AiModelUsageBreakdown(
                ModelId: g.Key,
                RequestCount: g.Count(),
                InputTokens: g.Sum(x => x.InputTokens),
                OutputTokens: g.Sum(x => x.OutputTokens),
                EmbeddingTokens: g.Sum(x => x.EmbeddingTokens),
                EstimatedCostUsd: g.Any(x => x.EstimatedCostUsd.HasValue)
                    ? Math.Round(g.Where(x => x.EstimatedCostUsd.HasValue).Sum(x => x.EstimatedCostUsd!.Value), 6)
                    : null))
            .OrderByDescending(m => m.RequestCount)
            .ToList();

        return new AiUsageSummaryDto(
            TotalRequests: rows.Count,
            SuccessfulRequests: rows.Count(r => r.Succeeded),
            FailedRequests: rows.Count(r => !r.Succeeded),
            TotalInputTokens: rows.Sum(r => r.InputTokens),
            TotalOutputTokens: rows.Sum(r => r.OutputTokens),
            TotalEmbeddingTokens: rows.Sum(r => r.EmbeddingTokens),
            TodayRequests: todayCount,
            MonthRequests: monthCount,
            MonthEstimatedCostUsd: monthRows.Any(r => r.EstimatedCostUsd.HasValue) ? Math.Round(monthSpend, 6) : null,
            HasUnpricedModels: hasUnpriced,
            ByModel: byModel);
    }

    public async Task<IReadOnlyList<AiUsageRecordDto>> GetRecentRecordsAsync(
        int take = 50,
        DateTime? fromUtc = null,
        DateTime? toUtc = null,
        Guid? workspaceId = null,
        CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        if (workspaceId.HasValue)
        {
            await workspaceService.EnsureAuthorizedOwnerAsync(workspaceId.Value, cancellationToken).ConfigureAwait(false);
        }

        var limit = Math.Clamp(take, 1, 200);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = context.AiUsageRecords
            .AsNoTracking()
            .Where(r => r.ResearcherId == researcherId);

        if (workspaceId.HasValue) query = query.Where(r => r.WorkspaceId == workspaceId.Value);
        if (fromUtc.HasValue) query = query.Where(r => r.CreatedUtc >= fromUtc.Value);
        if (toUtc.HasValue) query = query.Where(r => r.CreatedUtc <= toUtc.Value);

        var rows = await query
            .OrderByDescending(r => r.CreatedUtc)
            .Take(limit)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return rows.Select(r => new AiUsageRecordDto(
            r.Id, r.WorkspaceId, r.OperationType,
            string.IsNullOrWhiteSpace(r.ReturnedModelId) ? r.RequestedModelId : r.ReturnedModelId,
            r.InputTokens, r.OutputTokens, r.EmbeddingTokens, r.EstimatedCostUsd,
            r.DurationMs, r.Succeeded, r.ErrorCategory, r.ErrorSummary, r.CreatedUtc)).ToList();
    }

    public async Task<AiPolicyCheckResult> EvaluateBeforeDispatchAsync(
        Guid researcherId,
        Guid? workspaceId,
        AiProviderConfigurationDto config,
        int requestedMaxTokens,
        CancellationToken cancellationToken = default)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || currentUser.ResearcherId != researcherId)
        {
            return new AiPolicyCheckResult(false, AiErrorCategory.UnauthorizedSession,
                "An authenticated, unlocked session is required before sending AI requests.");
        }

        if (!config.HasApiKeyConfigured)
        {
            return new AiPolicyCheckResult(false, AiErrorCategory.NotConfigured,
                "No personal API key is configured. Add your OpenAI API key in Settings → AI Configuration.");
        }

        if (workspaceId.HasValue)
        {
            await workspaceService.EnsureAuthorizedOwnerAsync(workspaceId.Value, cancellationToken).ConfigureAwait(false);
        }

        // Technical upper safety bound applies even if optional user limits are disabled.
        if (requestedMaxTokens > AiProviderConfiguration.MaxAllowedRequestTokens)
        {
            return new AiPolicyCheckResult(false, AiErrorCategory.LimitExceeded,
                $"Requested token count ({requestedMaxTokens}) exceeds the technical maximum ({AiProviderConfiguration.MaxAllowedRequestTokens}).");
        }

        if (!config.EnforceLocalLimits)
        {
            return new AiPolicyCheckResult(true, AiErrorCategory.None, null);
        }

        if (requestedMaxTokens > config.MaxRequestTokens)
        {
            return new AiPolicyCheckResult(false, AiErrorCategory.LimitExceeded,
                $"Requested max tokens ({requestedMaxTokens}) exceeds your configured per-request limit ({config.MaxRequestTokens}).");
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var todayStart = now.Date;
        var monthStart = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        if (config.DailyRequestLimit.HasValue && config.DailyRequestLimit.Value > 0)
        {
            var todayCount = await context.AiUsageRecords
                .AsNoTracking()
                .CountAsync(r => r.ResearcherId == researcherId && r.CreatedUtc >= todayStart, cancellationToken)
                .ConfigureAwait(false);

            if (todayCount >= config.DailyRequestLimit.Value)
            {
                return new AiPolicyCheckResult(false, AiErrorCategory.LimitExceeded,
                    $"Daily local request limit ({config.DailyRequestLimit.Value}) reached. Adjust your local limits in Settings if needed.");
            }
        }

        if (config.MonthlyEstimatedSpendLimitUsd.HasValue && config.MonthlyEstimatedSpendLimitUsd.Value > 0)
        {
            var monthCosts = await context.AiUsageRecords
                .AsNoTracking()
                .Where(r => r.ResearcherId == researcherId && r.CreatedUtc >= monthStart && r.EstimatedCostUsd.HasValue)
                .Select(r => r.EstimatedCostUsd!.Value)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var currentSpend = monthCosts.Sum();
            if (currentSpend >= config.MonthlyEstimatedSpendLimitUsd.Value)
            {
                return new AiPolicyCheckResult(false, AiErrorCategory.LimitExceeded,
                    $"Monthly local estimated spending limit (${config.MonthlyEstimatedSpendLimitUsd.Value:F2}) reached (estimated ${currentSpend:F4} this month).");
            }
        }

        return new AiPolicyCheckResult(true, AiErrorCategory.None, null);
    }

    public async Task<IDisposable> AcquireConcurrencySlotAsync(
        Guid researcherId,
        int maxConcurrent,
        CancellationToken cancellationToken = default)
    {
        var cap = Math.Clamp(maxConcurrent, 1, AiProviderConfiguration.MaxAllowedConcurrentRequests);
        var sem = _researcherSemaphores.GetOrAdd(researcherId, _ =>
        {
            _semaphoreCaps[researcherId] = cap;
            return new SemaphoreSlim(cap, AiProviderConfiguration.MaxAllowedConcurrentRequests);
        });

        await sem.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new SemaphoreLease(sem);
    }

    private Guid EnsureAuthenticatedResearcher()
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        }

        return currentUser.ResearcherId.Value;
    }

    private sealed class SemaphoreLease(SemaphoreSlim semaphore) : IDisposable
    {
        private int _released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                semaphore.Release();
            }
        }
    }
}
