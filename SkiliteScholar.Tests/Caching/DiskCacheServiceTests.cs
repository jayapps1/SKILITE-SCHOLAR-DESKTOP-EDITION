using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Caching;

public sealed class DiskCacheServiceTests
{
    private sealed class MutableTimeProvider(DateTimeOffset initialUtc) : TimeProvider
    {
        private DateTimeOffset _now = initialUtc;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
        public override DateTimeOffset GetUtcNow() => _now;
    }

    private static async Task<(DiskCacheService Disk, SettingsService Settings, ApplicationDirectoryInitializer DirInit)> CreateAsync(
        IsolatedStorageScope scope,
        TimeProvider? timeProvider = null)
    {
        var clock = timeProvider ?? TimeProvider.System;
        var dirInit = new ApplicationDirectoryInitializer(scope.Paths, NullLogger<ApplicationDirectoryInitializer>.Instance);
        dirInit.EnsureDirectories();

        var dbInit = new DatabaseInitializer(scope.Paths, scope.ContextFactory, clock, NullLogger<DatabaseInitializer>.Instance);
        await dbInit.InitializeAsync();

        var settings = new SettingsService(scope.ContextFactory, clock, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();

        var disk = new DiskCacheService(scope.Paths, settings, clock, NullLogger<DiskCacheService>.Instance);
        return (disk, settings, dirInit);
    }

    [Fact]
    public async Task SetAndTryGetBytesAsync_WritesAtomicallyAndCalculatesSizeByCategory()
    {
        using var scope = new IsolatedStorageScope();
        var (disk, settings, _) = await CreateAsync(scope);
        using var _ = settings;

        var payload = Encoding.UTF8.GetBytes("rendered-diagram-svg");
        var wsId = Guid.NewGuid();

        var meta = await disk.SetBytesAsync(CacheCategory.Diagrams, "arch-v1", payload, wsId);
        Assert.Equal(payload.Length, meta.SizeBytes);
        Assert.True(File.Exists(meta.FilePath));

        var loaded = await disk.TryGetBytesAsync(CacheCategory.Diagrams, "arch-v1", wsId);
        Assert.Equal(payload, loaded);

        var stats = await disk.GetStatisticsAsync();
        Assert.Equal(1, stats.TotalFiles);
        Assert.True(stats.TotalBytes >= payload.Length);
        var diagramStats = stats.ByCategory.Single(c => c.Category == CacheCategory.Diagrams);
        Assert.Equal(1, diagramStats.FileCount);
    }

    [Fact]
    public async Task Expiration_ClearExpiredAsyncRemovesExpiredEntriesAndPreservesFreshOnes()
    {
        using var scope = new IsolatedStorageScope();
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero));
        var (disk, settings, _) = await CreateAsync(scope, clock);
        using var _ = settings;

        await disk.SetBytesAsync(CacheCategory.Previews, "old-preview", new byte[64], retention: TimeSpan.FromMinutes(10));
        await disk.SetBytesAsync(CacheCategory.Previews, "fresh-preview", new byte[64], retention: TimeSpan.FromHours(5));

        clock.Advance(TimeSpan.FromMinutes(30));

        var cleanup = await disk.ClearExpiredAsync();
        Assert.Equal(1, cleanup.FilesRemoved);
        Assert.True(cleanup.BytesReclaimed >= 64);

        Assert.Null(await disk.TryGetBytesAsync(CacheCategory.Previews, "old-preview"));
        Assert.NotNull(await disk.TryGetBytesAsync(CacheCategory.Previews, "fresh-preview"));
    }

    [Fact]
    public async Task LruEviction_RemovesLeastRecentlyAccessedEntriesFirst()
    {
        using var scope = new IsolatedStorageScope();
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero));
        var (disk, settings, _) = await CreateAsync(scope, clock);
        using var _ = settings;

        // Write entry A (oldest), then B, then C.
        await disk.SetBytesAsync(CacheCategory.Documents, "entry-a", new byte[2048]);
        clock.Advance(TimeSpan.FromMinutes(1));
        await disk.SetBytesAsync(CacheCategory.Documents, "entry-b", new byte[2048]);
        clock.Advance(TimeSpan.FromMinutes(1));
        await disk.SetBytesAsync(CacheCategory.Documents, "entry-c", new byte[2048]);

        // Access entry A so entry B becomes the least-recently-used entry.
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.NotNull(await disk.TryGetBytesAsync(CacheCategory.Documents, "entry-a"));

        // Enforce a limit that can hold ~2 entries (~5 KB) so only entry B should be evicted.
        var eviction = await disk.EnforceSizeLimitAsync(5000);
        Assert.True(eviction.FilesRemoved >= 1);

        Assert.Null(await disk.TryGetBytesAsync(CacheCategory.Documents, "entry-b"));
        Assert.NotNull(await disk.TryGetBytesAsync(CacheCategory.Documents, "entry-a"));
        Assert.NotNull(await disk.TryGetBytesAsync(CacheCategory.Documents, "entry-c"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("../escape")]
    [InlineData("..\\escape")]
    [InlineData("nested/key")]
    [InlineData("nested\\key")]
    [InlineData("C:\\Windows\\System32\\cmd.exe")]
    public async Task InvalidKeysAndPathTraversal_AreRejected(string maliciousKey)
    {
        using var scope = new IsolatedStorageScope();
        var (disk, settings, _) = await CreateAsync(scope);
        using var _ = settings;

        await Assert.ThrowsAsync<ArgumentException>(() =>
            disk.SetBytesAsync(CacheCategory.Temporary, maliciousKey, new byte[4]));
    }

    [Fact]
    public void PathValidator_RejectsPathsOutsideCacheRoot()
    {
        using var scope = new IsolatedStorageScope();
        var dirInit = new ApplicationDirectoryInitializer(scope.Paths, NullLogger<ApplicationDirectoryInitializer>.Instance);
        dirInit.EnsureDirectories();

        var traversalTarget = Path.Combine(scope.Paths.CacheDirectory, "..", "Database", "scholar.db");
        Assert.Throws<UnauthorizedAccessException>(() =>
            DiskCachePathValidator.ValidatePathWithinRoot(scope.Paths.CacheDirectory, traversalTarget));

        Assert.Throws<UnauthorizedAccessException>(() =>
            DiskCachePathValidator.ValidatePathWithinRoot(scope.Paths.CacheDirectory, scope.Paths.WorkspacesDirectory));
    }

    [Fact]
    public async Task ClearAllManagedAsync_ProtectsPermanentResearchDataAndWebView2()
    {
        using var scope = new IsolatedStorageScope();
        var (disk, settings, _) = await CreateAsync(scope);
        using var _ = settings;

        // Create permanent research files and WebView2 data alongside managed cache entries.
        var workspaceFile = Path.Combine(scope.Paths.WorkspacesDirectory, "thesis-workspace.json");
        var backupFile = Path.Combine(scope.Paths.BackupsDirectory, "backup.db");
        var webView2File = Path.Combine(scope.Paths.CacheWebView2Directory, "EBWebView-state.dat");
        await File.WriteAllTextAsync(workspaceFile, "permanent-workspace");
        await File.WriteAllTextAsync(backupFile, "permanent-backup");
        await File.WriteAllTextAsync(webView2File, "webview2-profile");

        await disk.SetBytesAsync(CacheCategory.Documents, "temp-doc", new byte[128]);
        await disk.SetBytesAsync(CacheCategory.Temporary, "scratch", new byte[128]);

        var result = await disk.ClearAllManagedAsync();
        Assert.Equal(2, result.FilesRemoved);

        // Permanent data and WebView2 must remain untouched.
        Assert.True(File.Exists(scope.Paths.DatabaseFilePath));
        Assert.True(File.Exists(workspaceFile));
        Assert.True(File.Exists(backupFile));
        Assert.True(File.Exists(webView2File));
    }

    [Fact]
    public async Task LockedFile_IsSkippedGracefullyWhileUnlockedFilesAreCleaned()
    {
        using var scope = new IsolatedStorageScope();
        var (disk, settings, _) = await CreateAsync(scope);
        using var _ = settings;

        var lockedEntry = await disk.SetBytesAsync(CacheCategory.Temporary, "locked-item", new byte[64]);
        var unlockedEntry = await disk.SetBytesAsync(CacheCategory.Temporary, "unlocked-item", new byte[64]);

        await using (new FileStream(lockedEntry.FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var cleanup = await disk.InvalidateCategoryAsync(CacheCategory.Temporary);

            Assert.Equal(1, cleanup.FilesRemoved);
            Assert.True(cleanup.FilesSkipped >= 1);
            Assert.False(File.Exists(unlockedEntry.FilePath));
            Assert.True(File.Exists(lockedEntry.FilePath));
        }
    }

    [Fact]
    public async Task CacheCleanupService_RecordsLastCleanupTimestampAndIsolatesWorkspaces()
    {
        using var scope = new IsolatedStorageScope();
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero));
        var (disk, settings, _) = await CreateAsync(scope, clock);
        using var _ = settings;
        using var cleanupService = new CacheCleanupService(disk, settings, clock, NullLogger<CacheCleanupService>.Instance);

        var ws1 = Guid.NewGuid();
        var ws2 = Guid.NewGuid();
        await disk.SetBytesAsync(CacheCategory.Documents, "doc", new byte[32], ws1);
        await disk.SetBytesAsync(CacheCategory.Documents, "doc", new byte[32], ws2);

        var wsCleanup = await disk.InvalidateWorkspaceAsync(ws1);
        Assert.Equal(1, wsCleanup.FilesRemoved);
        Assert.Null(await disk.TryGetBytesAsync(CacheCategory.Documents, "doc", ws1));
        Assert.NotNull(await disk.TryGetBytesAsync(CacheCategory.Documents, "doc", ws2));

        var result = await cleanupService.RunCleanupAsync(CacheCleanupReason.ManualAll);
        Assert.Equal(1, result.FilesRemoved);
        Assert.Equal(clock.GetUtcNow().UtcDateTime, cleanupService.LastCleanupUtc);
    }

    [Fact]
    public void CacheKeyBuilder_BuildsWorkspaceIsolatedRagAndDiagramKeys()
    {
        var ws1 = Guid.NewGuid();
        var ws2 = Guid.NewGuid();
        var hash = CacheKeyBuilder.ComputeContentHash("flowchart TD; A-->B;");

        var k1 = CacheKeyBuilder.ForRagRetrieval(ws1, sourceRevision: 2, researchContextRevision: 3, "text-embedding-3-small", "top5", hash);
        var k2 = CacheKeyBuilder.ForRagRetrieval(ws2, sourceRevision: 2, researchContextRevision: 3, "text-embedding-3-small", "top5", hash);

        Assert.NotEqual(k1, k2);
        Assert.Contains(ws1.ToString("N"), k1);
        Assert.Throws<ArgumentException>(() => CacheKeyBuilder.ForDiagramRender(Guid.Empty, hash));
    }
}
