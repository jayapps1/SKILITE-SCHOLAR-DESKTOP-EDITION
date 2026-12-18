using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Workspaces;

/// <summary>
/// Transactionally reassigns isolated Guest Mode workspaces to a newly registered researcher profile.
/// Keeps guest and researcher storage strictly isolated and never exposes registered researchers' workspaces to Guest Mode.
/// </summary>
public sealed class GuestWorkspaceTransferService(
    IDbContextFactory<ScholarDbContext> dbContextFactory,
    TimeProvider timeProvider,
    ILogger<GuestWorkspaceTransferService> logger) : IGuestWorkspaceTransferService
{
    public async Task EnsureGuestOwnerAccountAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var exists = await db.ResearcherAccounts.AsNoTracking()
            .AnyAsync(r => r.Id == GuestIdentity.GuestOwnerId, cancellationToken)
            .ConfigureAwait(false);
        if (exists) return;

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        db.ResearcherAccounts.Add(new ResearcherAccount
        {
            Id = GuestIdentity.GuestOwnerId,
            NormalizedPhoneNumber = "guest-local-only",
            CountryIsoCode = "GH",
            CountryDialCode = "+233",
            Status = AccountStatus.Deleted, // Cannot ever be signed into via TOTP or recovery
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> GetGuestWorkspaceCountAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await db.Workspaces
            .AsNoTracking()
            .CountAsync(w => w.OwnerResearcherId == GuestIdentity.GuestOwnerId, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<GuestWorkspaceTransferResult> TransferGuestWorkspacesToResearcherAsync(
        Guid targetResearcherId,
        CancellationToken cancellationToken = default)
    {
        if (targetResearcherId == Guid.Empty || targetResearcherId == GuestIdentity.GuestOwnerId)
        {
            return new GuestWorkspaceTransferResult(false, 0, "A valid registered researcher profile is required to receive guest workspaces.");
        }

        await using var db = await dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var researcherExists = await db.ResearcherAccounts
                .AsNoTracking()
                .AnyAsync(r => r.Id == targetResearcherId, cancellationToken)
                .ConfigureAwait(false);
            if (!researcherExists)
            {
                return new GuestWorkspaceTransferResult(false, 0, "Target researcher profile was not found.");
            }

            var guestWorkspaces = await db.Workspaces
                .Where(w => w.OwnerResearcherId == GuestIdentity.GuestOwnerId)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            if (guestWorkspaces.Count == 0)
            {
                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new GuestWorkspaceTransferResult(true, 0, "No guest workspaces needed to be transferred.");
            }

            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            foreach (var ws in guestWorkspaces)
            {
                ws.OwnerResearcherId = targetResearcherId;
                ws.UpdatedUtc = utcNow;
            }

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            logger.LogInformation(
                "Transferred {Count} guest workspace(s) transactionally to researcher {ResearcherId}.",
                guestWorkspaces.Count,
                targetResearcherId);

            return new GuestWorkspaceTransferResult(
                true,
                guestWorkspaces.Count,
                $"Transferred {guestWorkspaces.Count} guest research {(guestWorkspaces.Count == 1 ? "workspace" : "workspaces")} into your new Starter account.");
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
            logger.LogError(ex, "Failed to transfer guest workspaces to researcher {ResearcherId}; transaction rolled back.", targetResearcherId);
            return new GuestWorkspaceTransferResult(false, 0, "Could not transfer guest workspaces right now. Your guest research remains safely intact.");
        }
    }
}
