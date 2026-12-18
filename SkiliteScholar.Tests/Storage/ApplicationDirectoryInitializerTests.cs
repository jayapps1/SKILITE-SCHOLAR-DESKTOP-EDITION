using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Storage;

public sealed class ApplicationDirectoryInitializerTests
{
    [Fact]
    public void EnsureDirectories_CreatesAllRequiredDirectoriesAndIsRepeatable()
    {
        using var scope = new IsolatedStorageScope();
        var initializer = new ApplicationDirectoryInitializer(scope.Paths, NullLogger<ApplicationDirectoryInitializer>.Instance);

        var firstRun = initializer.EnsureDirectories();

        Assert.Equal(scope.Paths.RequiredDirectories.Count, firstRun.CreatedDirectories.Count);
        Assert.Empty(firstRun.ExistingDirectories);
        Assert.All(scope.Paths.RequiredDirectories, dir => Assert.True(Directory.Exists(dir)));

        // Write a marker file to verify re-running never deletes existing user data.
        var markerFile = Path.Combine(scope.Paths.WorkspacesDirectory, "keep-me.txt");
        File.WriteAllText(markerFile, "research-data");

        var secondRun = initializer.EnsureDirectories();

        Assert.Empty(secondRun.CreatedDirectories);
        Assert.Equal(scope.Paths.RequiredDirectories.Count, secondRun.ExistingDirectories.Count);
        Assert.True(File.Exists(markerFile));
        Assert.Equal("research-data", File.ReadAllText(markerFile));
    }
}
