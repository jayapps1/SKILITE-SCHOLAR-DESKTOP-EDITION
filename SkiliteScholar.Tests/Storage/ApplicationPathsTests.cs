using SkiliteScholar.Infrastructure.Storage;

namespace SkiliteScholar.Tests.Storage;

public sealed class ApplicationPathsTests
{
    [Fact]
    public void Constructor_ResolvesAllExpectedSubdirectoriesAndDatabasePath()
    {
        var root = Path.Combine(Path.GetTempPath(), "SkiliteScholarPathTest", Guid.NewGuid().ToString("N"));
        var paths = new ApplicationPaths(root);

        Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), paths.RootDirectory);
        Assert.Equal(Path.Combine(paths.RootDirectory, "Database"), paths.DatabaseDirectory);
        Assert.Equal(Path.Combine(paths.RootDirectory, "Profiles"), paths.ProfilesDirectory);
        Assert.Equal(Path.Combine(paths.RootDirectory, "Workspaces"), paths.WorkspacesDirectory);
        Assert.Equal(Path.Combine(paths.RootDirectory, "Cache"), paths.CacheDirectory);
        Assert.Equal(Path.Combine(paths.CacheDirectory, "Documents"), paths.CacheDocumentsDirectory);
        Assert.Equal(Path.Combine(paths.CacheDirectory, "Thumbnails"), paths.CacheThumbnailsDirectory);
        Assert.Equal(Path.Combine(paths.CacheDirectory, "Diagrams"), paths.CacheDiagramsDirectory);
        Assert.Equal(Path.Combine(paths.CacheDirectory, "Previews"), paths.CachePreviewsDirectory);
        Assert.Equal(Path.Combine(paths.CacheDirectory, "Temporary"), paths.CacheTemporaryDirectory);
        Assert.Equal(Path.Combine(paths.CacheDirectory, "WebView2"), paths.CacheWebView2Directory);
        Assert.Equal(Path.Combine(paths.RootDirectory, "Backups"), paths.BackupsDirectory);
        Assert.Equal(Path.Combine(paths.RootDirectory, "Logs"), paths.LogsDirectory);
        Assert.Equal(Path.Combine(paths.RootDirectory, "Settings"), paths.SettingsDirectory);
        Assert.Equal(Path.Combine(paths.DatabaseDirectory, "scholar.db"), paths.DatabaseFilePath);
        Assert.Equal(14, paths.RequiredDirectories.Count);
    }

    [Fact]
    public void GetDefaultRootDirectory_UsesLocalApplicationDataWithoutHardcodedUserName()
    {
        var localAppData = Environment.GetFolderPath(
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);

        var defaultRoot = ApplicationPaths.GetDefaultRootDirectory();

        Assert.Equal(Path.Combine(localAppData, ApplicationPaths.ApplicationFolderName), defaultRoot);
        Assert.EndsWith("SkiliteScholar", defaultRoot, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("relative/path")]
    public void Constructor_RejectsEmptyOrRelativeRoot(string invalidRoot)
    {
        Assert.Throws<ArgumentException>(() => new ApplicationPaths(invalidRoot));
    }
}
