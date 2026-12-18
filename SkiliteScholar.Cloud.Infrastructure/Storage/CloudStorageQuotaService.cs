using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkiliteScholar.Cloud.Application.Storage;
using SkiliteScholar.Cloud.Domain;
using SkiliteScholar.Cloud.Domain.Billing;
using SkiliteScholar.Cloud.Domain.Storage;
using SkiliteScholar.Cloud.Infrastructure.Persistence;

namespace SkiliteScholar.Cloud.Infrastructure.Storage;

/// <summary>
/// Server-authoritative storage quota enforcement with database-backed optimistic concurrency
/// (<see cref="CloudStorageAccountState.ConcurrencyStamp"/>), suitable for multi-instance cloud backends.
/// Clearly uses SI decimal gigabytes (1 GB = 1,000,000,000 bytes) vs binary GiB (1,073,741,824 bytes).
/// </summary>
public sealed class CloudStorageQuotaService(
    CloudDbContext db,
    IOptions<CloudStorageOptions> options,
    TimeProvider timeProvider) : ICloudStorageQuotaService
{
    private const int MaxConcurrencyRetries = 6;

    public async Task<CloudStorageQuotaDto> GetQuotaAsync(Guid cloudAccountId, CancellationToken cancellationToken = default)
    {
        var (state, tier, enabled, inGrace) = await EnsureAndSyncStateAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);
        return MapQuota(state, tier, enabled, inGrace);
    }

    public async Task<bool> CanDownloadDuringActiveOrGraceAsync(Guid cloudAccountId, CancellationToken cancellationToken = default)
    {
        var (state, _, enabled, inGrace) = await EnsureAndSyncStateAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);
        // Existing cloud files remain downloadable when active, in grace recovery, or even over-quota after downgrade!
        return enabled || inGrace || state.TotalUsedBytes > 0;
    }

    public async Task<StorageReservationHandle> ReserveBytesAsync(
        Guid cloudAccountId,
        string reservationKey,
        long requestedBytes,
        CancellationToken cancellationToken = default)
    {
        if (requestedBytes < 0)
        {
            return new StorageReservationHandle(false, Guid.Empty, reservationKey, 0, "INVALID_SIZE", "Requested bytes cannot be negative.");
        }

        if (requestedBytes > options.Value.MaxSingleFileBytes)
        {
            return new StorageReservationHandle(false, Guid.Empty, reservationKey, 0, "FILE_TOO_LARGE",
                $"File exceeds maximum single-file upload limit ({options.Value.MaxSingleFileBytes / 1_000_000:N0} MB).");
        }

        for (var attempt = 0; attempt < MaxConcurrencyRetries; attempt++)
        {
            var utcNow = timeProvider.GetUtcNow().UtcDateTime;

            // Idempotent reservation check
            var existing = await db.StorageQuotaReservations.AsNoTracking()
                .FirstOrDefaultAsync(r => r.CloudAccountId == cloudAccountId && r.ReservationKey == reservationKey, cancellationToken)
                .ConfigureAwait(false);
            if (existing is { Status: StorageReservationStatus.Reserved })
            {
                return new StorageReservationHandle(true, existing.Id, existing.ReservationKey, existing.RequestedBytes, null, null);
            }

            var (state, tier, enabled, inGrace) = await EnsureAndSyncStateAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);
            if (!enabled)
            {
                var msg = inGrace
                    ? "Your paid subscription has expired. New cloud uploads are paused during the recovery grace period; you may still download existing cloud data."
                    : $"Cloud storage is not included on the {tier} plan. Upgrade to Companion (10 GB) or Platinum (50 GB) for cloud sync and backups.";
                return new StorageReservationHandle(false, Guid.Empty, reservationKey, 0, "STORAGE_NOT_ENTITLED", msg);
            }

            if (state.TotalCommittedAndReservedBytes + requestedBytes > state.AllocatedBytes)
            {
                var isOverAfterDowngrade = state.TotalUsedBytes > state.AllocatedBytes;
                var msg = isOverAfterDowngrade
                    ? "Your account exceeds its current plan storage quota (e.g. after downgrade). Existing files are preserved; download or remove files to free space before uploading."
                    : $"Insufficient cloud storage quota ({state.AvailableBytes:N0} bytes available, {requestedBytes:N0} bytes required).";
                return new StorageReservationHandle(false, Guid.Empty, reservationKey, 0, "STORAGE_QUOTA_EXCEEDED", msg);
            }

            state.ReservedBytes += requestedBytes;
            state.ConcurrencyStamp = Guid.NewGuid();
            state.UpdatedUtc = utcNow;

            var reservation = new StorageQuotaReservation
            {
                Id = Guid.NewGuid(),
                CloudAccountId = cloudAccountId,
                ReservationKey = reservationKey,
                RequestedBytes = requestedBytes,
                Status = StorageReservationStatus.Reserved,
                CreatedUtc = utcNow,
                ExpiresUtc = utcNow.AddMinutes(30)
            };
            db.StorageQuotaReservations.Add(reservation);

            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return new StorageReservationHandle(true, reservation.Id, reservation.ReservationKey, requestedBytes, null, null);
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
            }
            catch (DbUpdateException) when (attempt < MaxConcurrencyRetries - 1)
            {
                db.ChangeTracker.Clear();
            }
        }

        return new StorageReservationHandle(false, Guid.Empty, reservationKey, 0, "CONCURRENCY_CONFLICT", "Concurrent storage update conflict; please retry.");
    }

    public async Task CommitReservationAsync(
        Guid cloudAccountId,
        Guid reservationId,
        long actualBytes,
        bool isBackup,
        long retainedRevisionDeltaBytes = 0,
        CancellationToken cancellationToken = default)
    {
        for (var attempt = 0; attempt < MaxConcurrencyRetries; attempt++)
        {
            var res = await db.StorageQuotaReservations
                .FirstOrDefaultAsync(r => r.Id == reservationId && r.CloudAccountId == cloudAccountId, cancellationToken)
                .ConfigureAwait(false);
            if (res is null || res.Status != StorageReservationStatus.Reserved) return;

            var state = await db.CloudStorageAccountStates
                .FirstAsync(s => s.CloudAccountId == cloudAccountId, cancellationToken)
                .ConfigureAwait(false);

            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            state.ReservedBytes = Math.Max(0, state.ReservedBytes - res.RequestedBytes);
            if (isBackup)
            {
                state.BackupBytes += Math.Max(0, actualBytes);
            }
            else
            {
                state.ActiveFilesBytes += Math.Max(0, actualBytes);
                state.RetainedRevisionsBytes = Math.Max(0, state.RetainedRevisionsBytes + retainedRevisionDeltaBytes);
            }

            state.ConcurrencyStamp = Guid.NewGuid();
            state.UpdatedUtc = utcNow;

            res.CommittedBytes = actualBytes;
            res.Status = StorageReservationStatus.Committed;
            res.ResolvedUtc = utcNow;

            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    public async Task ReleaseReservationAsync(Guid cloudAccountId, Guid reservationId, CancellationToken cancellationToken = default)
    {
        for (var attempt = 0; attempt < MaxConcurrencyRetries; attempt++)
        {
            var res = await db.StorageQuotaReservations
                .FirstOrDefaultAsync(r => r.Id == reservationId && r.CloudAccountId == cloudAccountId, cancellationToken)
                .ConfigureAwait(false);
            if (res is null || res.Status != StorageReservationStatus.Reserved) return;

            var state = await db.CloudStorageAccountStates
                .FirstOrDefaultAsync(s => s.CloudAccountId == cloudAccountId, cancellationToken)
                .ConfigureAwait(false);

            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            if (state is not null)
            {
                state.ReservedBytes = Math.Max(0, state.ReservedBytes - res.RequestedBytes);
                state.ConcurrencyStamp = Guid.NewGuid();
                state.UpdatedUtc = utcNow;
            }

            res.Status = StorageReservationStatus.Released;
            res.ResolvedUtc = utcNow;

            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    public async Task RecordDeletionReclaimedBytesAsync(Guid cloudAccountId, long reclaimedActiveBytes, long reclaimedBackupBytes, CancellationToken cancellationToken = default)
    {
        for (var attempt = 0; attempt < MaxConcurrencyRetries; attempt++)
        {
            var state = await db.CloudStorageAccountStates
                .FirstOrDefaultAsync(s => s.CloudAccountId == cloudAccountId, cancellationToken)
                .ConfigureAwait(false);
            if (state is null) return;

            state.ActiveFilesBytes = Math.Max(0, state.ActiveFilesBytes - Math.Max(0, reclaimedActiveBytes));
            state.BackupBytes = Math.Max(0, state.BackupBytes - Math.Max(0, reclaimedBackupBytes));
            state.ConcurrencyStamp = Guid.NewGuid();
            state.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;

            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (DbUpdateConcurrencyException)
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    private async Task<(CloudStorageAccountState State, CloudPlanTier Tier, bool StorageEnabled, bool InGrace)> EnsureAndSyncStateAsync(Guid cloudAccountId, CancellationToken ct)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var account = await db.CloudAccounts.AsNoTracking()
            .Include(a => a.Entitlement)
            .FirstOrDefaultAsync(a => a.Id == cloudAccountId, ct)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Cloud account not found.");

        var sub = await db.AccountSubscriptions.AsNoTracking()
            .Include(s => s.PlanDefinition)
            .FirstOrDefaultAsync(s => s.CloudAccountId == cloudAccountId, ct)
            .ConfigureAwait(false);

        var tier = sub?.PlanTier ?? account.PlanTier;
        var isActivePaid = sub is not null
            ? (sub.PlanTier != CloudPlanTier.Starter && sub.Status is SubscriptionStatus.Active or SubscriptionStatus.CancelAtPeriodEnd)
            : (account.Entitlement?.CloudStorageEligible == true && account.PlanTier != CloudPlanTier.Starter);

        var inGrace = !isActivePaid &&
                      sub is { Status: SubscriptionStatus.Expired or SubscriptionStatus.Cancelled or SubscriptionStatus.PastDue } &&
                      sub.FutureStorageGraceEndsUtc.HasValue && sub.FutureStorageGraceEndsUtc.Value >= utcNow;

        long allocatedBytes = 0;
        if (isActivePaid)
        {
            var gb = sub?.PlanDefinition?.FutureCloudStorageGb
                ?? (tier == CloudPlanTier.Platinum ? options.Value.PlatinumStorageGb : options.Value.CompanionStorageGb);
            allocatedBytes = gb * CloudStorageAccountState.BytesPerGb;
        }

        var state = await db.CloudStorageAccountStates
            .FirstOrDefaultAsync(s => s.CloudAccountId == cloudAccountId, ct)
            .ConfigureAwait(false);

        if (state is null)
        {
            state = new CloudStorageAccountState
            {
                Id = Guid.NewGuid(),
                CloudAccountId = cloudAccountId,
                AllocatedBytes = allocatedBytes,
                ConcurrencyStamp = Guid.NewGuid(),
                UpdatedUtc = utcNow
            };
            db.CloudStorageAccountStates.Add(state);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        else if (state.AllocatedBytes != allocatedBytes)
        {
            state.AllocatedBytes = allocatedBytes;
            state.ConcurrencyStamp = Guid.NewGuid();
            state.UpdatedUtc = utcNow;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return (state, tier, isActivePaid && allocatedBytes > 0, inGrace);
    }

    private static CloudStorageQuotaDto MapQuota(CloudStorageAccountState s, CloudPlanTier tier, bool enabled, bool inGrace)
    {
        var isOver = s.AllocatedBytes > 0 && s.TotalUsedBytes > s.AllocatedBytes;
        var pct = s.AllocatedBytes > 0 ? Math.Min(100.0, (double)s.TotalUsedBytes / s.AllocatedBytes * 100.0) : 0.0;
        var notice = !enabled
            ? (inGrace
                ? "Subscription expired — grace recovery window active. Existing cloud files remain downloadable; new uploads are paused."
                : "Cloud storage is unavailable on the Starter plan. Local workspaces and Personal API remain fully functional.")
            : isOver
                ? "Storage quota exceeded (e.g. after plan downgrade). Existing files are preserved; free space or upgrade before uploading."
                : $"Cloud storage active ({tier} plan).";

        return new CloudStorageQuotaDto(
            s.CloudAccountId, tier, enabled, inGrace, isOver,
            s.AllocatedBytes, s.ActiveFilesBytes, s.RetainedRevisionsBytes, s.BackupBytes, s.ReservedBytes,
            s.TotalUsedBytes, s.AvailableBytes, Math.Round(pct, 2),
            "Storage quotas use SI decimal gigabytes (1 GB = 1,000,000,000 bytes; 1 GiB = 1,073,741,824 bytes).",
            notice);
    }
}
