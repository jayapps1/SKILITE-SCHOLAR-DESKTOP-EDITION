using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Settings;

namespace SkiliteScholar.Infrastructure.Caching;

/// <summary>
/// Coordinates non-overlapping cache cleanup operations and records completion telemetry.
/// </summary>
public sealed class CacheCleanupService(
    IDiskCacheService diskCacheService,
    ISettingsService settingsService,
    TimeProvider timeProvider,
    ILogger<CacheCleanupService> logger) : ICacheCleanupService, IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public bool IsRunning => _gate.CurrentCount == 0;

    public DateTime? LastCleanupUtc => settingsService.LastCacheCleanupUtc;

    public event EventHandler<CacheCleanupResult>? CleanupCompleted;

    public async Task<CacheCleanupResult> RunCleanupAsync(CacheCleanupReason reason, CancellationToken cancellationToken = default)
    {
        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            logger.LogInformation("Skipped {Reason} cache cleanup because another cleanup is already running", reason);
            return CacheCleanupResult.Busy(timeProvider.GetUtcNow().UtcDateTime);
        }

        try
        {
            logger.LogInformation("Starting cache cleanup (reason: {Reason})", reason);

            CacheCleanupResult result;
            switch (reason)
            {
                case CacheCleanupReason.ManualExpired:
                    result = await diskCacheService.ClearExpiredAsync(cancellationToken).ConfigureAwait(false);
                    break;

                case CacheCleanupReason.ManualTemporary:
                    result = await diskCacheService.InvalidateCategoryAsync(CacheCategory.Temporary, cancellationToken).ConfigureAwait(false);
                    break;

                case CacheCleanupReason.ManualAll:
                    result = await diskCacheService.ClearAllManagedAsync(cancellationToken).ConfigureAwait(false);
                    break;

                case CacheCleanupReason.Startup:
                case CacheCleanupReason.Scheduled:
                case CacheCleanupReason.SizeLimitExceeded:
                default:
                    var expired = await diskCacheService.ClearExpiredAsync(cancellationToken).ConfigureAwait(false);
                    var maxBytes = Math.Max(1L, settingsService.Current.MaxDiskCacheSizeMb) * 1024L * 1024L;
                    var evicted = await diskCacheService.EnforceSizeLimitAsync(maxBytes, cancellationToken).ConfigureAwait(false);
                    result = new CacheCleanupResult(
                        FilesRemoved: expired.FilesRemoved + evicted.FilesRemoved,
                        BytesReclaimed: expired.BytesReclaimed + evicted.BytesReclaimed,
                        FilesSkipped: expired.FilesSkipped + evicted.FilesSkipped,
                        CompletedUtc: timeProvider.GetUtcNow().UtcDateTime);
                    break;
            }

            await settingsService.RecordCacheCleanupAsync(result.CompletedUtc, cancellationToken).ConfigureAwait(false);

            logger.LogInformation(
                "Cache cleanup completed (reason: {Reason}, removed: {Removed} files, reclaimed: {Bytes} bytes, skipped: {Skipped} files)",
                reason,
                result.FilesRemoved,
                result.BytesReclaimed,
                result.FilesSkipped);

            CleanupCompleted?.Invoke(this, result);
            return result;
        }
        catch (OperationCanceledException)
        {
            logger.LogInformation("Cache cleanup cancelled (reason: {Reason})", reason);
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Cache cleanup failed (reason: {Reason})", reason);
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();
}
