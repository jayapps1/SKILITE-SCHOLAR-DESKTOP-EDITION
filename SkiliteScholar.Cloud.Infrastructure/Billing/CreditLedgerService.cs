using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Cloud.Application.Billing;
using SkiliteScholar.Cloud.Domain;
using SkiliteScholar.Cloud.Domain.Billing;
using SkiliteScholar.Cloud.Domain.Storage;
using SkiliteScholar.Cloud.Infrastructure.Persistence;

namespace SkiliteScholar.Cloud.Infrastructure.Billing;

/// <summary>
/// Authoritative, append-only server-side AI credit ledger with per-account concurrency protection.
/// Separates monthly subscription credits (expiring at period end) from purchased credit buckets,
/// and enforces reserve -> execute -> reconcile / release semantics to prevent overspending.
/// </summary>
public sealed class CreditLedgerService(
    CloudDbContext db,
    TimeProvider timeProvider) : ICreditLedgerService
{
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> AccountLocks = new();

    public async Task<CreditBalanceDto> GetBalanceAsync(Guid cloudAccountId, CancellationToken cancellationToken = default)
    {
        await ExpireElapsedSubscriptionCreditsAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);
        return await ComputeBalanceCoreAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);
    }

    public async Task AllocateSubscriptionCreditsAsync(
        Guid cloudAccountId,
        int credits,
        string periodReferenceKey,
        DateTime periodEndUtc,
        CancellationToken cancellationToken = default)
    {
        if (credits <= 0) return;

        var gate = AccountLocks.GetOrAdd(cloudAccountId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var exists = await db.CreditLedgerEntries.AsNoTracking()
                .AnyAsync(e => e.CloudAccountId == cloudAccountId &&
                               e.EntryType == CreditLedgerEntryType.SubscriptionAllocation &&
                               e.ReferenceKey == periodReferenceKey, cancellationToken)
                .ConfigureAwait(false);
            if (exists) return; // Idempotent: repeated webhooks/renewals never double-allocate!

            db.CreditLedgerEntries.Add(new CreditLedgerEntry
            {
                Id = Guid.NewGuid(),
                CloudAccountId = cloudAccountId,
                Bucket = CreditBucketKind.Subscription,
                EntryType = CreditLedgerEntryType.SubscriptionAllocation,
                DeltaCredits = credits,
                ReferenceKey = periodReferenceKey,
                Description = $"Monthly subscription credit allocation ({credits:N0} credits).",
                ExpiresUtc = periodEndUtc,
                CreatedUtc = timeProvider.GetUtcNow().UtcDateTime
            });
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task AllocatePurchasedCreditsAsync(
        Guid cloudAccountId,
        int credits,
        string paymentReference,
        DateTime? expiresUtc,
        CancellationToken cancellationToken = default)
    {
        if (credits <= 0) return;

        var gate = AccountLocks.GetOrAdd(cloudAccountId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var exists = await db.CreditLedgerEntries.AsNoTracking()
                .AnyAsync(e => e.CloudAccountId == cloudAccountId &&
                               e.EntryType == CreditLedgerEntryType.PurchasedAllocation &&
                               e.ReferenceKey == paymentReference, cancellationToken)
                .ConfigureAwait(false);
            if (exists) return; // Exactly one credit allocation per verified payment!

            db.CreditLedgerEntries.Add(new CreditLedgerEntry
            {
                Id = Guid.NewGuid(),
                CloudAccountId = cloudAccountId,
                Bucket = CreditBucketKind.Purchased,
                EntryType = CreditLedgerEntryType.PurchasedAllocation,
                DeltaCredits = credits,
                ReferenceKey = paymentReference,
                Description = $"Purchased AI credit package ({credits:N0} credits).",
                ExpiresUtc = expiresUtc,
                CreatedUtc = timeProvider.GetUtcNow().UtcDateTime
            });
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<int> ExpireElapsedSubscriptionCreditsAsync(Guid cloudAccountId, CancellationToken cancellationToken = default)
    {
        var gate = AccountLocks.GetOrAdd(cloudAccountId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            var entries = await db.CreditLedgerEntries
                .AsNoTracking()
                .Where(e => e.CloudAccountId == cloudAccountId && e.Bucket == CreditBucketKind.Subscription)
                .OrderBy(e => e.CreatedUtc)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var expiredAllocations = entries
                .Where(e => e.EntryType == CreditLedgerEntryType.SubscriptionAllocation && e.ExpiresUtc.HasValue && e.ExpiresUtc.Value <= utcNow)
                .ToList();

            var totalExpired = 0;
            foreach (var alloc in expiredAllocations)
            {
                var expRef = $"expire:{alloc.ReferenceKey}";
                if (entries.Any(e => e.EntryType == CreditLedgerEntryType.Expiration && e.ReferenceKey == expRef))
                {
                    continue;
                }

                // Determine remaining unconsumed subscription balance up to this point.
                var currentSubBalance = entries.Sum(e => e.DeltaCredits) - totalExpired;
                var toExpire = Math.Min(alloc.DeltaCredits, Math.Max(0, currentSubBalance));
                if (toExpire <= 0) continue;

                db.CreditLedgerEntries.Add(new CreditLedgerEntry
                {
                    Id = Guid.NewGuid(),
                    CloudAccountId = cloudAccountId,
                    Bucket = CreditBucketKind.Subscription,
                    EntryType = CreditLedgerEntryType.Expiration,
                    DeltaCredits = -toExpire,
                    ReferenceKey = expRef,
                    Description = $"Expired unused monthly subscription credits for period {alloc.ReferenceKey}.",
                    CreatedUtc = utcNow
                });
                totalExpired += toExpire;
            }

            if (totalExpired > 0)
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }

            return totalExpired;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<int> EstimateRequiredCreditsAsync(
        string modelId,
        ManagedAiOperationType op,
        int estimatedInputTokens,
        int estimatedOutputTokens,
        CancellationToken cancellationToken = default)
    {
        var rate = await db.ModelCreditRates
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.IsActive && r.ModelId == modelId && r.OperationType == op, cancellationToken)
            .ConfigureAwait(false)
            ?? await db.ModelCreditRates
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.IsActive && r.ModelId == modelId, cancellationToken)
                .ConfigureAwait(false);

        var inRate = rate?.CreditsPer1KInputTokens ?? 1.0m;
        var outRate = rate?.CreditsPer1KOutputTokens ?? 2.0m;
        var minCredits = rate?.MinimumCreditsPerRequest ?? 1;

        var computed = (estimatedInputTokens / 1000m) * inRate + (estimatedOutputTokens / 1000m) * outRate;
        return Math.Max(minCredits, (int)Math.Ceiling(computed));
    }

    public async Task<CreditReservationHandle> ReserveForRequestAsync(
        Guid cloudAccountId,
        string requestIdempotencyKey,
        int conservativeCredits,
        CancellationToken cancellationToken = default)
    {
        var required = Math.Max(1, conservativeCredits);
        var gate = AccountLocks.GetOrAdd(cloudAccountId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Phase 6F Section 14: Database-backed optimistic concurrency retry loop suitable for multi-instance backends.
            for (var attempt = 0; attempt < 6; attempt++)
            {
                var bal = await ComputeBalanceCoreAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);
                if (bal.TotalAvailableCredits < required)
                {
                    return new CreditReservationHandle(
                        false, requestIdempotencyKey, 0, CreditBucketKind.Subscription,
                        "INSUFFICIENT_CREDITS",
                        $"Insufficient AI credits ({bal.TotalAvailableCredits:N0} available, {required:N0} required). Purchase additional credits or use your Personal API key.");
                }

                // Increment per-account DB-backed concurrency anchor so concurrent instances cannot overspend!
                var anchor = await db.CloudStorageAccountStates
                    .FirstOrDefaultAsync(s => s.CloudAccountId == cloudAccountId, cancellationToken)
                    .ConfigureAwait(false);
                var utcNow = timeProvider.GetUtcNow().UtcDateTime;
                if (anchor is null)
                {
                    anchor = new CloudStorageAccountState
                    {
                        Id = Guid.NewGuid(),
                        CloudAccountId = cloudAccountId,
                        CreditBalanceVersion = 1,
                        ConcurrencyStamp = Guid.NewGuid(),
                        UpdatedUtc = utcNow
                    };
                    db.CloudStorageAccountStates.Add(anchor);
                }
                else
                {
                    anchor.CreditBalanceVersion++;
                    anchor.ConcurrencyStamp = Guid.NewGuid();
                    anchor.UpdatedUtc = utcNow;
                }

                // Consume subscription credits before purchased credits.
                var bucket = bal.SubscriptionRemainingCredits >= required ? CreditBucketKind.Subscription : CreditBucketKind.Purchased;
                var resKey = $"res:{requestIdempotencyKey}";

                db.CreditLedgerEntries.Add(new CreditLedgerEntry
                {
                    Id = Guid.NewGuid(),
                    CloudAccountId = cloudAccountId,
                    Bucket = bucket,
                    EntryType = CreditLedgerEntryType.Reservation,
                    DeltaCredits = -required,
                    ReferenceKey = resKey,
                    Description = $"Conservative credit reservation for request {requestIdempotencyKey}.",
                    CreatedUtc = utcNow
                });

                try
                {
                    await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    return new CreditReservationHandle(true, resKey, required, bucket, null, null);
                }
                catch (DbUpdateConcurrencyException) when (attempt < 5)
                {
                    db.ChangeTracker.Clear();
                }
            }

            return new CreditReservationHandle(false, requestIdempotencyKey, 0, CreditBucketKind.Subscription,
                "CONCURRENCY_CONFLICT", "Concurrent credit balance update; please retry.");
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task ReconcileUsageAsync(
        Guid cloudAccountId,
        CreditReservationHandle handle,
        string modelId,
        ManagedAiOperationType op,
        int actualInputTokens,
        int actualOutputTokens,
        CancellationToken cancellationToken = default)
    {
        if (!handle.Allowed || handle.ReservedCredits <= 0) return;

        var actualCredits = await EstimateRequiredCreditsAsync(modelId, op, actualInputTokens, actualOutputTokens, cancellationToken).ConfigureAwait(false);
        var gate = AccountLocks.GetOrAdd(cloudAccountId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            var releaseKey = $"rel:{handle.ReservationReferenceKey}";
            var settleKey = $"settle:{handle.ReservationReferenceKey}";

            // 1. Release original reservation
            db.CreditLedgerEntries.Add(new CreditLedgerEntry
            {
                Id = Guid.NewGuid(),
                CloudAccountId = cloudAccountId,
                Bucket = handle.PrimaryBucket,
                EntryType = CreditLedgerEntryType.ReservationRelease,
                DeltaCredits = handle.ReservedCredits,
                ReferenceKey = releaseKey,
                Description = $"Released reservation {handle.ReservationReferenceKey} for final settlement.",
                CreatedUtc = utcNow
            });

            // 2. Record settled usage
            db.CreditLedgerEntries.Add(new CreditLedgerEntry
            {
                Id = Guid.NewGuid(),
                CloudAccountId = cloudAccountId,
                Bucket = handle.PrimaryBucket,
                EntryType = CreditLedgerEntryType.SettledUsage,
                DeltaCredits = -actualCredits,
                ReferenceKey = settleKey,
                Description = $"Settled {actualCredits:N0} credit(s) for {modelId} ({actualInputTokens:N0} in / {actualOutputTokens:N0} out tokens).",
                CreatedUtc = utcNow
            });

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task ReleaseReservationAsync(Guid cloudAccountId, CreditReservationHandle handle, CancellationToken cancellationToken = default)
    {
        if (!handle.Allowed || handle.ReservedCredits <= 0) return;

        var gate = AccountLocks.GetOrAdd(cloudAccountId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var releaseKey = $"rel:{handle.ReservationReferenceKey}";
            var alreadyReleased = await db.CreditLedgerEntries.AsNoTracking()
                .AnyAsync(e => e.CloudAccountId == cloudAccountId && e.ReferenceKey == releaseKey, cancellationToken)
                .ConfigureAwait(false);
            if (alreadyReleased) return;

            db.CreditLedgerEntries.Add(new CreditLedgerEntry
            {
                Id = Guid.NewGuid(),
                CloudAccountId = cloudAccountId,
                Bucket = handle.PrimaryBucket,
                EntryType = CreditLedgerEntryType.ReservationRelease,
                DeltaCredits = handle.ReservedCredits,
                ReferenceKey = releaseKey,
                Description = $"Released unused reservation {handle.ReservationReferenceKey} after failed/cancelled request.",
                CreatedUtc = timeProvider.GetUtcNow().UtcDateTime
            });
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task ReverseCreditsForRefundAsync(
        Guid cloudAccountId,
        int creditsToDeduct,
        string refundReferenceKey,
        string reason,
        CancellationToken cancellationToken = default)
    {
        if (creditsToDeduct <= 0) return;

        var gate = AccountLocks.GetOrAdd(cloudAccountId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var exists = await db.CreditLedgerEntries.AsNoTracking()
                .AnyAsync(e => e.CloudAccountId == cloudAccountId &&
                               e.EntryType == CreditLedgerEntryType.RefundAdjustment &&
                               e.ReferenceKey == refundReferenceKey, cancellationToken)
                .ConfigureAwait(false);
            if (exists) return;

            db.CreditLedgerEntries.Add(new CreditLedgerEntry
            {
                Id = Guid.NewGuid(),
                CloudAccountId = cloudAccountId,
                Bucket = CreditBucketKind.Purchased,
                EntryType = CreditLedgerEntryType.RefundAdjustment,
                DeltaCredits = -creditsToDeduct,
                ReferenceKey = refundReferenceKey,
                Description = $"Refund/reversal adjustment: {reason}",
                CreatedUtc = timeProvider.GetUtcNow().UtcDateTime
            });
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<CreditBalanceDto> ComputeBalanceCoreAsync(Guid cloudAccountId, CancellationToken ct)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var entries = await db.CreditLedgerEntries.AsNoTracking()
            .Where(e => e.CloudAccountId == cloudAccountId)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var subEntries = entries.Where(e => e.Bucket == CreditBucketKind.Subscription).ToList();
        var purEntries = entries.Where(e => e.Bucket == CreditBucketKind.Purchased).ToList();

        var latestAlloc = subEntries
            .Where(e => e.EntryType == CreditLedgerEntryType.SubscriptionAllocation)
            .OrderByDescending(e => e.CreatedUtc)
            .FirstOrDefault();

        var subAllocated = latestAlloc?.DeltaCredits ?? 0;
        var subRemaining = Math.Max(0, subEntries.Sum(e => e.DeltaCredits));
        var subConsumed = Math.Max(0, -subEntries.Where(e => e.EntryType == CreditLedgerEntryType.SettledUsage).Sum(e => e.DeltaCredits));
        var purRemaining = Math.Max(0, purEntries.Sum(e => e.DeltaCredits));

        var reservedNet = Math.Max(0,
            -entries.Where(e => e.EntryType == CreditLedgerEntryType.Reservation).Sum(e => e.DeltaCredits)
            - entries.Where(e => e.EntryType == CreditLedgerEntryType.ReservationRelease).Sum(e => e.DeltaCredits));

        var sub = await db.AccountSubscriptions.AsNoTracking()
            .FirstOrDefaultAsync(s => s.CloudAccountId == cloudAccountId, ct)
            .ConfigureAwait(false);

        var nextReset = sub?.CurrentPeriodEndUtc;
        var countdown = "No active paid billing cycle";
        if (nextReset.HasValue)
        {
            var diff = nextReset.Value - utcNow;
            countdown = diff <= TimeSpan.Zero
                ? "Reset pending"
                : $"{(int)diff.TotalDays}d {diff.Hours}h {diff.Minutes}m until reset";
        }

        return new CreditBalanceDto(
            CloudAccountId: cloudAccountId,
            SubscriptionAllocatedCredits: subAllocated,
            SubscriptionConsumedCredits: subConsumed,
            SubscriptionRemainingCredits: subRemaining,
            PurchasedRemainingCredits: purRemaining,
            ReservedCredits: reservedNet,
            TotalAvailableCredits: subRemaining + purRemaining,
            NextResetUtc: nextReset,
            ResetCountdownText: countdown,
            PolicyNote: "Monthly subscription credits expire at the end of each billing period (no automatic rollover). Purchased credits are tracked in a separate bucket.");
    }
}
