using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Abstractions.Persistence;
using SkiliteScholar.Application.Settings;

namespace SkiliteScholar.Infrastructure.Caching;

/// <summary>
/// Lightweight background worker that runs startup and periodic cache cleanup without blocking the UI thread.
/// </summary>
public sealed class BackgroundCacheCleanupHostedService(
    ICacheCleanupService cleanupService,
    ISettingsService settingsService,
    IDatabaseInitializer databaseInitializer,
    ILogger<BackgroundCacheCleanupHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Cleanup records telemetry in SQLite. A timer cannot establish schema readiness,
            // especially on first run or a slow migration. Read persisted opt-out settings too.
            await databaseInitializer.WaitForInitializationAsync(stoppingToken).ConfigureAwait(false);
            await settingsService.LoadAsync(stoppingToken).ConfigureAwait(false);

            if (settingsService.Current.StartupCacheCleanupEnabled)
            {
                await RunSafeAsync(CacheCleanupReason.Startup, stoppingToken).ConfigureAwait(false);
            }

            while (!stoppingToken.IsCancellationRequested)
            {
                var intervalMinutes = Math.Clamp(
                    settingsService.Current.CacheCleanupIntervalMinutes,
                    Domain.Settings.ApplicationSettings.MinCacheCleanupIntervalMinutes,
                    Domain.Settings.ApplicationSettings.MaxCacheCleanupIntervalMinutes);

                await Task.Delay(TimeSpan.FromMinutes(intervalMinutes), stoppingToken).ConfigureAwait(false);

                if (settingsService.Current.AutomaticCacheCleanupEnabled)
                {
                    await RunSafeAsync(CacheCleanupReason.Scheduled, stoppingToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal application shutdown.
        }
    }

    private async Task RunSafeAsync(CacheCleanupReason reason, CancellationToken stoppingToken)
    {
        try
        {
            await cleanupService.RunCleanupAsync(reason, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Background cache cleanup encountered an error (reason: {Reason})", reason);
        }
    }
}
