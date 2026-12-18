using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Auth;

/// <summary>
/// Persists researcher-specific appearance, typography and inactivity-lock preferences in SQLite.
/// Enforces ownership against <see cref="ICurrentUserContext"/> so one researcher cannot read or
/// modify another researcher's settings.
/// </summary>
public sealed class ResearcherPreferencesService(
    IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser,
    TimeProvider timeProvider) : IResearcherPreferencesService
{
    public ResearcherPreferenceSnapshot Current { get; private set; } = ResearcherPreferenceSnapshot.Default;

    public async Task<ResearcherPreferenceSnapshot> LoadForCurrentResearcherAsync(CancellationToken cancellationToken = default)
    {
        var researcherId = RequireAuthorizedResearcherId();
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await context.ResearcherPreferences
            .SingleOrDefaultAsync(p => p.ResearcherId == researcherId, cancellationToken)
            .ConfigureAwait(false);

        if (entity is null)
        {
            entity = ResearcherPreferences.CreateDefault(researcherId, timeProvider.GetUtcNow().UtcDateTime);
            context.ResearcherPreferences.Add(entity);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        Current = ToSnapshot(entity);
        return Current;
    }

    public async Task<ResearcherPreferenceSnapshot> UpdateInactivityLockMinutesAsync(int minutes, CancellationToken cancellationToken = default)
    {
        if (!ResearcherPreferences.AllowedInactivityLockMinutes.Contains(minutes))
        {
            throw new ArgumentOutOfRangeException(nameof(minutes), "Unsupported inactivity lock duration.");
        }

        var current = await LoadForCurrentResearcherAsync(cancellationToken).ConfigureAwait(false);
        return await SaveForCurrentResearcherAsync(current with { InactivityLockMinutes = minutes }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ResearcherPreferenceSnapshot> SaveForCurrentResearcherAsync(
        ResearcherPreferenceSnapshot preferences,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        if (!ResearcherPreferences.AllowedInactivityLockMinutes.Contains(preferences.InactivityLockMinutes))
        {
            throw new ArgumentOutOfRangeException(nameof(preferences), "Unsupported inactivity lock duration.");
        }

        var researcherId = RequireAuthorizedResearcherId();
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await context.ResearcherPreferences
            .SingleOrDefaultAsync(p => p.ResearcherId == researcherId, cancellationToken)
            .ConfigureAwait(false);

        if (entity is null)
        {
            entity = ResearcherPreferences.CreateDefault(researcherId, utcNow);
            context.ResearcherPreferences.Add(entity);
        }

        entity.Theme = preferences.Theme;
        entity.InterfaceFontFamily = preferences.InterfaceFontFamily.Trim();
        entity.InterfaceTextSize = preferences.InterfaceTextSize;
        entity.DocumentFontFamily = preferences.DocumentFontFamily.Trim();
        entity.DocumentFontSize = preferences.DocumentFontSize;
        entity.DocumentLineSpacing = preferences.DocumentLineSpacing;
        entity.DocumentPaperAppearance = preferences.DocumentPaperAppearance;
        entity.IsSidebarCollapsed = preferences.IsSidebarCollapsed;
        entity.InactivityLockMinutes = preferences.InactivityLockMinutes;
        entity.UpdatedUtc = utcNow;

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        Current = ToSnapshot(entity);
        return Current;
    }

    public void ResetToPreAuthentication()
    {
        Current = ResearcherPreferenceSnapshot.Default;
    }

    private Guid RequireAuthorizedResearcherId()
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        }

        return currentUser.ResearcherId.Value;
    }

    private static ResearcherPreferenceSnapshot ToSnapshot(ResearcherPreferences entity) => new(
        entity.Theme,
        entity.InterfaceFontFamily,
        entity.InterfaceTextSize,
        entity.DocumentFontFamily,
        entity.DocumentFontSize,
        entity.DocumentLineSpacing,
        entity.DocumentPaperAppearance,
        entity.IsSidebarCollapsed,
        entity.InactivityLockMinutes);
}
