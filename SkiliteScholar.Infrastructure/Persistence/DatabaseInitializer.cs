using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Persistence;
using SkiliteScholar.Application.Abstractions.Storage;
using SkiliteScholar.Domain.Settings;

namespace SkiliteScholar.Infrastructure.Persistence;

/// <summary>
/// Applies pending EF Core migrations and seeds required default records.
/// </summary>
/// <remarks>
/// Initialization is repeatable: it never drops or recreates the database, and
/// <c>EnsureCreated</c> is intentionally not used so that migrations remain the only schema
/// management mechanism. Before an existing database is migrated, a safety backup is written to
/// the Backups directory.
/// </remarks>
public sealed class DatabaseInitializer(
    IApplicationPaths paths,
    IDbContextFactory<ScholarDbContext> contextFactory,
    TimeProvider timeProvider,
    ILogger<DatabaseInitializer> logger) : IDatabaseInitializer
{
    private readonly SemaphoreSlim _initializationGate = new(1, 1);
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task WaitForInitializationAsync(CancellationToken cancellationToken = default) =>
        _ready.Task.WaitAsync(cancellationToken);

    public async Task<DatabaseInitializationResult> InitializeAsync(CancellationToken cancellationToken = default)
    {
        // Serialize migration/seed attempts, but retain repeat-run results and allow a failed
        // attempt to be retried. Workers must never observe a partially initialized schema.
        await _initializationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var result = await InitializeCoreAsync(cancellationToken).ConfigureAwait(false);
            _ready.TrySetResult();
            return result;
        }
        finally { _initializationGate.Release(); }
    }

    private async Task<DatabaseInitializationResult> InitializeCoreAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(paths.DatabaseDirectory);
        var databaseExisted = File.Exists(paths.DatabaseFilePath);

        logger.LogInformation("Initialising local database (existing database: {Existed})", databaseExisted);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var pending = (await context.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false)).ToList();
        string? backupPath = null;

        if (pending.Count > 0)
        {
            if (databaseExisted)
            {
                backupPath = CreateBackup();
            }

            logger.LogInformation("Applying {Count} database migration(s): {Migrations}", pending.Count, string.Join(", ", pending));
            await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            logger.LogInformation("Database schema is up to date");
        }

        await EnsureDefaultSettingsAsync(context, cancellationToken).ConfigureAwait(false);

        logger.LogInformation("Local database initialisation completed");
        return new DatabaseInitializationResult(databaseExisted, pending, backupPath);
    }

    private async Task EnsureDefaultSettingsAsync(ScholarDbContext context, CancellationToken cancellationToken)
    {
        var exists = await context.ApplicationSettings
            .AnyAsync(s => s.Id == ApplicationSettings.SingletonId, cancellationToken)
            .ConfigureAwait(false);

        if (exists)
        {
            return;
        }

        context.ApplicationSettings.Add(ApplicationSettings.CreateDefault(timeProvider.GetUtcNow().UtcDateTime));
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("Default application settings created");
    }

    private string CreateBackup()
    {
        Directory.CreateDirectory(paths.BackupsDirectory);
        var timestamp = timeProvider.GetUtcNow().UtcDateTime.ToString("yyyyMMdd-HHmmss");
        var backupPath = Path.Combine(paths.BackupsDirectory, $"scholar-premigration-{timestamp}.db");

        // SQLite's online backup API produces a consistent copy even if the file is open elsewhere.
        using (var source = new SqliteConnection(ScholarDatabase.BuildConnectionString(paths.DatabaseFilePath, pooling: false)))
        using (var destination = new SqliteConnection(ScholarDatabase.BuildConnectionString(backupPath, pooling: false)))
        {
            source.Open();
            destination.Open();
            source.BackupDatabase(destination);
        }

        logger.LogInformation("Pre-migration database backup written to {BackupPath}", backupPath);
        return backupPath;
    }
}
