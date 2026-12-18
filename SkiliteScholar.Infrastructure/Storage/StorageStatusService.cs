using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Storage;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Storage;

public sealed class StorageStatusService(
    IApplicationPaths paths,
    IDbContextFactory<ScholarDbContext> contextFactory,
    ILogger<StorageStatusService> logger) : IStorageStatusService
{
    public async Task<StorageStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var databaseFile = new FileInfo(paths.DatabaseFilePath);
        var size = databaseFile.Exists ? databaseFile.Length : 0;
        var available = false;
        var appliedCount = 0;
        string? latest = null;
        string? error = null;

        if (!databaseFile.Exists)
        {
            // Never probe a missing file: opening a SQLite connection would silently create it.
            error = "The local database has not been initialised.";
        }
        else
        {
            try
            {
                await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
                var applied = (await context.Database.GetAppliedMigrationsAsync(cancellationToken).ConfigureAwait(false)).ToList();
                appliedCount = applied.Count;
                latest = applied.LastOrDefault();
                available = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Unable to read local database status");
                error = "The local database could not be opened.";
            }
        }

        return new StorageStatus(
            paths.RootDirectory,
            paths.DatabaseFilePath,
            available,
            size,
            appliedCount,
            latest,
            GetAvailableDiskSpace(),
            error);
    }

    private long? GetAvailableDiskSpace()
    {
        try
        {
            var root = Path.GetPathRoot(paths.RootDirectory);
            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            logger.LogDebug(ex, "Unable to determine available disk space");
            return null;
        }
    }
}
