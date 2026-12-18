using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Storage;

namespace SkiliteScholar.Tests.Helpers;

/// <summary>
/// Provides an isolated temporary storage root and DbContextFactory for file/database tests.
/// Never touches the user's real %LOCALAPPDATA%\SkiliteScholar directory.
/// </summary>
internal sealed class IsolatedStorageScope : IDisposable
{
    public IsolatedStorageScope()
    {
        RootDirectory = Path.Combine(Path.GetTempPath(), "SkiliteScholarTests", Guid.NewGuid().ToString("N"));
        Paths = new ApplicationPaths(RootDirectory);
        ContextFactory = new TestDbContextFactory(Paths.DatabaseFilePath);
    }

    public string RootDirectory { get; }

    public ApplicationPaths Paths { get; }

    public IDbContextFactory<ScholarDbContext> ContextFactory { get; }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(RootDirectory))
        {
            try
            {
                Directory.Delete(RootDirectory, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort cleanup in temp directory.
            }
        }
    }

    private sealed class TestDbContextFactory(string databaseFilePath) : IDbContextFactory<ScholarDbContext>
    {
        private readonly DbContextOptions<ScholarDbContext> _options = ScholarDatabase.CreateOptions(databaseFilePath);

        public ScholarDbContext CreateDbContext() => new(_options);
    }
}
