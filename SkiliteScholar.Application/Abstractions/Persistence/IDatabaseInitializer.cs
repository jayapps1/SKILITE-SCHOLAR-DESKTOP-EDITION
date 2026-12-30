namespace SkiliteScholar.Application.Abstractions.Persistence;

/// <summary>
/// Brings the local database schema up to date using migrations. Repeatable and non-destructive.
/// </summary>
public interface IDatabaseInitializer
{
    Task<DatabaseInitializationResult> InitializeAsync(CancellationToken cancellationToken = default);

    /// <summary>Waits until migrations and required seed records have completed successfully.
    /// Cancelling a waiter does not cancel initialization or advertise a failed attempt as ready.</summary>
    Task WaitForInitializationAsync(CancellationToken cancellationToken = default);
}

/// <param name="DatabaseExisted">Whether the database file existed before initialization.</param>
/// <param name="AppliedMigrations">Migrations applied during this initialization run.</param>
/// <param name="BackupFilePath">Safety backup created before migrating an existing database, if any.</param>
public sealed record DatabaseInitializationResult(
    bool DatabaseExisted,
    IReadOnlyList<string> AppliedMigrations,
    string? BackupFilePath);
