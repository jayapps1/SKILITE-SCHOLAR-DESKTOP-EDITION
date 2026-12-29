using System.IO;
using SkiliteScholar.Desktop.Hosting;
using SkiliteScholar.Infrastructure.Storage;

namespace SkiliteScholar.Desktop.Tests;

public sealed class StartupPathsTests
{
    [Fact]
    public void DefaultLaunchRetainsNormalProfile()
    {
        Assert.Equal(ApplicationPaths.GetDefaultRootDirectory(), StartupPaths.Resolve([]).RootDirectory);
    }

    [Fact]
    public void ExplicitRootContainsDatabaseAndProfilePaths()
    {
        var root = Path.Combine(Path.GetTempPath(), "SkiliteAcceptance", Guid.NewGuid().ToString("N"));
        var paths = StartupPaths.Resolve(["--data-root", root]);
        Assert.Equal(root, paths.RootDirectory);
        Assert.Equal(Path.Combine(root, "Database", "scholar.db"), paths.DatabaseFilePath);
        Assert.All(paths.RequiredDirectories, path => Assert.StartsWith(root, path));
        Assert.StartsWith(root, paths.GetResearcherProfileDirectory(Guid.NewGuid()));
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void InvalidOverrideNeverFallsBackToNormalProfile()
    {
        string[][] invalidArguments =
        [
            ["--data-root"],
            ["--data-root", ""],
            ["--data-root", "relative-folder"],
            ["--data-root", "--other-option"],
            ["--data-root", "C:\\One", "--data-root", "C:\\Two"]
        ];
        foreach (var args in invalidArguments)
            Assert.Throws<ArgumentException>(() => StartupPaths.Resolve(args));
    }
}
