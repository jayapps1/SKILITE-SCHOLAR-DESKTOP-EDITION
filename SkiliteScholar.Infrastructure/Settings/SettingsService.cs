using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Settings;
using SkiliteScholar.Domain.Settings;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Settings;

/// <summary>
/// Persists <see cref="UserPreferences"/> in the local SQLite database. Each operation uses its own
/// short-lived <see cref="ScholarDbContext"/>.
/// </summary>
public sealed class SettingsService(
    IDbContextFactory<ScholarDbContext> contextFactory,
    TimeProvider timeProvider,
    ILogger<SettingsService> logger) : ISettingsService, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public UserPreferences Current { get; private set; } = UserPreferences.Default;

    public DateTime? LastCacheCleanupUtc { get; private set; }

    public event EventHandler<UserPreferences>? PreferencesChanged;

    public async Task<UserPreferences> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var entity = await GetOrCreateAsync(context, cancellationToken).ConfigureAwait(false);
            Current = UserPreferences.FromEntity(entity);
            LastCacheCleanupUtc = entity.LastCacheCleanupUtc;
            return Current;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<UserPreferences> SaveAsync(UserPreferences preferences, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        return await UpdateAsync(_ => preferences, cancellationToken).ConfigureAwait(false);
    }

    public async Task<UserPreferences> UpdateAsync(Func<UserPreferences, UserPreferences> update, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);

        UserPreferences saved;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var entity = await GetOrCreateAsync(context, cancellationToken).ConfigureAwait(false);
            var preferences = update(UserPreferences.FromEntity(entity));

            var validation = PreferencesValidator.Validate(preferences);
            if (!validation.IsValid)
            {
                logger.LogWarning("Rejected invalid preferences: {Errors}", string.Join(" ", validation.Errors));
                throw new SettingsValidationException(validation.Errors);
            }

            preferences.ApplyTo(entity, timeProvider.GetUtcNow().UtcDateTime);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            saved = Current = UserPreferences.FromEntity(entity);
        }
        finally
        {
            _gate.Release();
        }

        logger.LogInformation("Preferences saved (theme: {Theme}, text size: {TextSize})", saved.Theme, saved.InterfaceTextSize);
        PreferencesChanged?.Invoke(this, saved);
        return saved;
    }

    public async Task<UserPreferences> RestoreDefaultsAsync(CancellationToken cancellationToken = default)
    {
        UserPreferences restored;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var entity = await GetOrCreateAsync(context, cancellationToken).ConfigureAwait(false);
            entity.RestoreDefaults(timeProvider.GetUtcNow().UtcDateTime);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            restored = Current = UserPreferences.FromEntity(entity);
        }
        finally
        {
            _gate.Release();
        }

        logger.LogInformation("Preferences restored to defaults");
        PreferencesChanged?.Invoke(this, restored);
        return restored;
    }

    public async Task RecordCacheCleanupAsync(DateTime completedUtc, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var entity = await GetOrCreateAsync(context, cancellationToken).ConfigureAwait(false);
            entity.LastCacheCleanupUtc = completedUtc;
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            LastCacheCleanupUtc = completedUtc;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private async Task<ApplicationSettings> GetOrCreateAsync(ScholarDbContext context, CancellationToken cancellationToken)
    {
        var entity = await context.ApplicationSettings
            .SingleOrDefaultAsync(s => s.Id == ApplicationSettings.SingletonId, cancellationToken)
            .ConfigureAwait(false);

        if (entity is not null)
        {
            return entity;
        }

        entity = ApplicationSettings.CreateDefault(timeProvider.GetUtcNow().UtcDateTime);
        context.ApplicationSettings.Add(entity);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("Default application settings created");
        return entity;
    }
}
