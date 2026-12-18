using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Abstractions.Storage;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Auth;

/// <summary>
/// Manages local researcher sessions with 256-bit cryptographically secure tokens.
/// Only SHA-256 token hashes are stored in SQLite; remembered device tokens are DPAPI-protected
/// with a strict bounded lifetime (default maximum 7 days).
/// </summary>
public sealed class SessionService(
    IDbContextFactory<ScholarDbContext> contextFactory,
    ISecureCredentialStore credentialStore,
    IApplicationPaths paths,
    ICurrentUserContext currentUser,
    TimeProvider timeProvider) : ISessionService
{
    public const int RememberedSessionMaxDays = ResearcherSession.DefaultRememberedDays;
    public const int StandardSessionHours = 12;

    public async Task<SessionInfo> CreateSessionAsync(Guid researcherId, bool rememberDevice, CancellationToken cancellationToken = default)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var tokenBytes = RandomNumberGenerator.GetBytes(32);
        var rawToken = Convert.ToBase64String(tokenBytes);
        var tokenHash = HashToken(rawToken);
        var expiresUtc = rememberDevice
            ? utcNow.AddDays(RememberedSessionMaxDays)
            : utcNow.AddHours(StandardSessionHours);

        var session = new ResearcherSession
        {
            Id = Guid.NewGuid(),
            ResearcherId = researcherId,
            TokenHash = tokenHash,
            IsRemembered = rememberDevice,
            CreatedUtc = utcNow,
            ExpiresUtc = expiresUtc,
            LastActivityUtc = utcNow
        };

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        context.ResearcherSessions.Add(session);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        if (rememberDevice)
        {
            await credentialStore.SaveRememberedSessionTokenAsync(rawToken, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await credentialStore.ClearRememberedSessionTokenAsync(cancellationToken).ConfigureAwait(false);
        }

        return new SessionInfo(session.Id, researcherId, rememberDevice, expiresUtc);
    }

    public async Task<SessionValidationResult?> TryRestoreRememberedSessionAsync(CancellationToken cancellationToken = default)
    {
        var rawToken = await credentialStore.TryReadRememberedSessionTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return null;
        }

        var tokenHash = HashToken(rawToken);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var session = await context.ResearcherSessions
            .Include(s => s.Account!)
            .ThenInclude(a => a.Profile)
            .SingleOrDefaultAsync(s => s.TokenHash == tokenHash, cancellationToken)
            .ConfigureAwait(false);

        if (session is null
            || !session.IsRemembered
            || !session.IsActiveAt(utcNow)
            || session.Account is null
            || session.Account.Status != AccountStatus.Active)
        {
            await credentialStore.ClearRememberedSessionTokenAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        session.LastActivityUtc = utcNow;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var account = session.Account;
        var profile = account.Profile;
        var displayName = profile?.GetDisplayName(account.NormalizedPhoneNumber) ?? account.NormalizedPhoneNumber;
        var initials = profile?.GetInitials(account.NormalizedPhoneNumber) ?? "RS";
        string? avatarPath = null;
        if (!string.IsNullOrWhiteSpace(profile?.AvatarFileName))
        {
            var candidate = Path.Combine(paths.GetResearcherAvatarDirectory(account.Id), profile.AvatarFileName);
            if (File.Exists(candidate))
            {
                avatarPath = candidate;
            }
        }

        return new SessionValidationResult(session.Id, account.Id, account.NormalizedPhoneNumber, displayName, initials, avatarPath);
    }

    public async Task RevokeSessionAsync(Guid sessionId, CancellationToken cancellationToken = default)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var session = await context.ResearcherSessions.SingleOrDefaultAsync(s => s.Id == sessionId, cancellationToken).ConfigureAwait(false);
        if (session is null || session.RevokedUtc is not null)
        {
            return;
        }

        session.RevokedUtc = utcNow;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        if (currentUser.ActiveSessionId == sessionId || session.IsRemembered)
        {
            await credentialStore.ClearRememberedSessionTokenAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task RevokeAllSessionsAsync(Guid researcherId, CancellationToken cancellationToken = default)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var sessions = await context.ResearcherSessions
            .Where(s => s.ResearcherId == researcherId && s.RevokedUtc == null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (var session in sessions)
        {
            session.RevokedUtc = utcNow;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await credentialStore.ClearRememberedSessionTokenAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<SessionSummary>> GetActiveSessionsAsync(Guid researcherId, CancellationToken cancellationToken = default)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var sessions = await context.ResearcherSessions
            .AsNoTracking()
            .Where(s => s.ResearcherId == researcherId && s.RevokedUtc == null && s.ExpiresUtc > utcNow)
            .OrderByDescending(s => s.LastActivityUtc)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return sessions
            .Select(s => new SessionSummary(
                s.Id,
                s.IsRemembered,
                IsCurrent: currentUser.ActiveSessionId == s.Id,
                s.CreatedUtc,
                s.ExpiresUtc,
                s.LastActivityUtc))
            .ToList();
    }

    private static string HashToken(string rawToken)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(rawToken));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
