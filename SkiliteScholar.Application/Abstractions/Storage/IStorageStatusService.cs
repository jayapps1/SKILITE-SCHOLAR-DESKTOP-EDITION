namespace SkiliteScholar.Application.Abstractions.Storage;

/// <summary>
/// Reports the health of local storage (data folder, database file and free disk space).
/// </summary>
public interface IStorageStatusService
{
    Task<StorageStatus> GetStatusAsync(CancellationToken cancellationToken = default);
}

public sealed record StorageStatus(
    string DataDirectory,
    string DatabaseFilePath,
    bool IsDatabaseAvailable,
    long DatabaseSizeBytes,
    int AppliedMigrationCount,
    string? LatestMigration,
    long? AvailableDiskBytes,
    string? ErrorMessage);
