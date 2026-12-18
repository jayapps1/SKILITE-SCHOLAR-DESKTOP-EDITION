using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Storage;

namespace SkiliteScholar.Infrastructure.Storage;

/// <summary>
/// Creates any missing application directories. Existing directories and files are left untouched.
/// </summary>
public sealed class ApplicationDirectoryInitializer(
    IApplicationPaths paths,
    ILogger<ApplicationDirectoryInitializer> logger) : IApplicationDirectoryInitializer
{
    public DirectoryInitializationResult EnsureDirectories()
    {
        var created = new List<string>();
        var existing = new List<string>();

        foreach (var directory in paths.RequiredDirectories)
        {
            if (Directory.Exists(directory))
            {
                existing.Add(directory);
                continue;
            }

            Directory.CreateDirectory(directory);
            created.Add(directory);
        }

        if (created.Count > 0)
        {
            logger.LogInformation("Created {Count} application directories under {Root}", created.Count, paths.RootDirectory);
        }

        return new DirectoryInitializationResult(created, existing);
    }
}
