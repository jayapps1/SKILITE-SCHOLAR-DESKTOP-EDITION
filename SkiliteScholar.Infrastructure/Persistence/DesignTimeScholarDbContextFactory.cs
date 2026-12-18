using Microsoft.EntityFrameworkCore.Design;
using SkiliteScholar.Infrastructure.Storage;

namespace SkiliteScholar.Infrastructure.Persistence;

/// <summary>
/// Used only by the EF Core CLI (<c>dotnet ef</c>) to create a context at design time.
/// </summary>
/// <remarks>
/// The target database defaults to the per-user application database. Set the
/// <c>SKILITE_SCHOLAR_DESIGN_DB</c> environment variable to point the tools at another file.
/// Creating migrations does not open or modify any database.
/// </remarks>
public sealed class DesignTimeScholarDbContextFactory : IDesignTimeDbContextFactory<ScholarDbContext>
{
    public const string DatabasePathVariable = "SKILITE_SCHOLAR_DESIGN_DB";

    public ScholarDbContext CreateDbContext(string[] args)
    {
        var databasePath = Environment.GetEnvironmentVariable(DatabasePathVariable);
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            databasePath = ApplicationPaths.CreateDefault().DatabaseFilePath;
        }

        return new ScholarDbContext(ScholarDatabase.CreateOptions(databasePath));
    }
}
