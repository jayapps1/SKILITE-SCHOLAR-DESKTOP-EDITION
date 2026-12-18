using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Auth;

/// <summary>
/// Persists sanitized security audit events and logs them via Serilog without ever logging secrets,
/// TOTP codes, recovery codes, session tokens or API keys.
/// </summary>
public sealed class AuthenticationAuditService(
    IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser,
    TimeProvider timeProvider,
    ILogger<AuthenticationAuditService> logger) : IAuthenticationAuditService
{
    public async Task RecordAsync(
        Guid? researcherId,
        AuthenticationEventType eventType,
        bool succeeded,
        string summary,
        CancellationToken cancellationToken = default)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var entry = new AuthenticationEvent
        {
            Id = Guid.NewGuid(),
            ResearcherId = researcherId,
            EventType = eventType,
            Succeeded = succeeded,
            Summary = summary.Length > 300 ? summary[..300] : summary,
            OccurredUtc = utcNow
        };

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        context.AuthenticationEvents.Add(entry);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        logger.LogInformation(
            "Security event {EventType} (succeeded: {Succeeded}, researcher: {ResearcherId}): {Summary}",
            eventType,
            succeeded,
            researcherId,
            entry.Summary);
    }

    public async Task<IReadOnlyList<SecurityActivityItem>> GetRecentEventsForCurrentUserAsync(
        int limit = 25,
        CancellationToken cancellationToken = default)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            return [];
        }

        var researcherId = currentUser.ResearcherId.Value;
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        return await context.AuthenticationEvents
            .AsNoTracking()
            .Where(e => e.ResearcherId == researcherId)
            .OrderByDescending(e => e.OccurredUtc)
            .Take(Math.Clamp(limit, 1, 100))
            .Select(e => new SecurityActivityItem(e.EventType, e.Succeeded, e.Summary, e.OccurredUtc))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }
}
