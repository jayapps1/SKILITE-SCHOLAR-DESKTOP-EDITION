using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace SkiliteScholar.Infrastructure.Persistence;

/// <summary>
/// Central SQLite configuration shared by runtime, design-time and test contexts.
/// </summary>
public static class ScholarDatabase
{
    public static string BuildConnectionString(string databaseFilePath, bool pooling = true)
    {
        if (string.IsNullOrWhiteSpace(databaseFilePath))
        {
            throw new ArgumentException("A database file path is required.", nameof(databaseFilePath));
        }

        return new SqliteConnectionStringBuilder
        {
            DataSource = databaseFilePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true,
            Pooling = pooling
        }.ToString();
    }

    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder builder, string databaseFilePath)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.UseSqlite(
            BuildConnectionString(databaseFilePath),
            sqlite => sqlite.MigrationsAssembly(typeof(ScholarDbContext).Assembly.GetName().Name));
    }

    public static DbContextOptions<ScholarDbContext> CreateOptions(string databaseFilePath)
    {
        var builder = new DbContextOptionsBuilder<ScholarDbContext>();
        Configure(builder, databaseFilePath);
        return builder.Options;
    }
}
