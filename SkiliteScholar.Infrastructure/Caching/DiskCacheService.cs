using System.Text.Json;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Abstractions.Storage;
using SkiliteScholar.Application.Settings;

namespace SkiliteScholar.Infrastructure.Caching;

/// <summary>
/// Application-managed persistent disk cache under <c>%LOCALAPPDATA%\SkiliteScholar\Cache</c>.
/// Never modifies <c>WebView2</c> user data or any permanent research directory.
/// </summary>
public sealed class DiskCacheService(
    IApplicationPaths paths,
    ISettingsService settingsService,
    TimeProvider timeProvider,
    ILogger<DiskCacheService> logger) : IDiskCacheService
{
    private const string DataExtension = ".cache";
    private const string MetaExtension = ".meta.json";
    private const string TempExtension = ".tmp";

    private static readonly CacheCategory[] ManagedCategories = Enum.GetValues<CacheCategory>();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false
    };

    public async Task<DiskCacheEntryMetadata> SetBytesAsync(
        CacheCategory category,
        string key,
        ReadOnlyMemory<byte> content,
        Guid? workspaceId = null,
        TimeSpan? retention = null,
        CancellationToken cancellationToken = default,
        Guid? researcherId = null)
    {
        DiskCachePathValidator.ValidateKey(key);

        var (dataPath, metaPath, entryDirectory) = ResolveEntryPaths(category, key, workspaceId, researcherId);
        Directory.CreateDirectory(entryDirectory);

        // Re-validate after directory creation in case of race with a reparse point.
        DiskCachePathValidator.ValidatePathWithinRoot(paths.CacheDirectory, dataPath);
        DiskCachePathValidator.ValidatePathWithinRoot(paths.CacheDirectory, metaPath);

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var effectiveRetention = retention ?? TimeSpan.FromDays(Math.Max(1, settingsService.Current.DiskCacheRetentionDays));
        var expiresUtc = utcNow.Add(effectiveRetention);

        var metadata = new StoredCacheMetadata(
            Key: key.Trim(),
            Category: category,
            WorkspaceId: workspaceId is { } id && id != Guid.Empty ? id : null,
            SizeBytes: content.Length,
            CreatedUtc: utcNow,
            LastAccessedUtc: utcNow,
            ExpiresUtc: expiresUtc);

        await WriteAtomicAsync(dataPath, content, cancellationToken).ConfigureAwait(false);

        var metaBytes = JsonSerializer.SerializeToUtf8Bytes(metadata, JsonOptions);
        await WriteAtomicAsync(metaPath, metaBytes, cancellationToken).ConfigureAwait(false);

        return metadata.ToPublic(dataPath);
    }

    public async Task<byte[]?> TryGetBytesAsync(
        CacheCategory category,
        string key,
        Guid? workspaceId = null,
        CancellationToken cancellationToken = default,
        Guid? researcherId = null)
    {
        DiskCachePathValidator.ValidateKey(key);

        var (dataPath, metaPath, _) = ResolveEntryPaths(category, key, workspaceId, researcherId);
        DiskCachePathValidator.ValidatePathWithinRoot(paths.CacheDirectory, dataPath);
        DiskCachePathValidator.ValidatePathWithinRoot(paths.CacheDirectory, metaPath);

        if (!File.Exists(dataPath) || !File.Exists(metaPath))
        {
            return null;
        }

        try
        {
            var stored = await ReadMetadataAsync(metaPath, cancellationToken).ConfigureAwait(false);
            if (stored is null)
            {
                return null;
            }

            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            if (stored.ExpiresUtc <= utcNow)
            {
                TryDeletePair(dataPath, metaPath, out _, out _, out _);
                return null;
            }

            var payload = await File.ReadAllBytesAsync(dataPath, cancellationToken).ConfigureAwait(false);

            // Best-effort last-access timestamp update for accurate LRU eviction.
            try
            {
                var updated = stored with { LastAccessedUtc = utcNow };
                var updatedBytes = JsonSerializer.SerializeToUtf8Bytes(updated, JsonOptions);
                await WriteAtomicAsync(metaPath, updatedBytes, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogDebug(ex, "Skipped updating last-access timestamp for cached entry");
            }

            return payload;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(ex, "Unable to read disk cache entry in category {Category}", category);
            return null;
        }
    }

    public Task<bool> RemoveAsync(
        CacheCategory category,
        string key,
        Guid? workspaceId = null,
        CancellationToken cancellationToken = default,
        Guid? researcherId = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        DiskCachePathValidator.ValidateKey(key);

        var (dataPath, metaPath, _) = ResolveEntryPaths(category, key, workspaceId, researcherId);
        DiskCachePathValidator.ValidatePathWithinRoot(paths.CacheDirectory, dataPath);
        DiskCachePathValidator.ValidatePathWithinRoot(paths.CacheDirectory, metaPath);

        var existed = File.Exists(dataPath) || File.Exists(metaPath);
        if (!existed)
        {
            return Task.FromResult(false);
        }

        TryDeletePair(dataPath, metaPath, out var removed, out _, out _);
        return Task.FromResult(removed > 0);
    }

    public Task<CacheCleanupResult> InvalidateCategoryAsync(CacheCategory category, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var categoryDir = GetCategoryDirectory(category);
            var (removed, reclaimed, skipped) = DeleteFilesInDirectory(categoryDir, cancellationToken);
            return new CacheCleanupResult(removed, reclaimed, skipped, timeProvider.GetUtcNow().UtcDateTime);
        }, cancellationToken);
    }

    public Task<CacheCleanupResult> InvalidateWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        if (workspaceId == Guid.Empty)
        {
            return Task.FromResult(CacheCleanupResult.Empty(timeProvider.GetUtcNow().UtcDateTime));
        }

        return Task.Run(() =>
        {
            int totalRemoved = 0, totalSkipped = 0;
            long totalReclaimed = 0;
            var folderName = $"ws_{workspaceId:N}";

            foreach (var category in ManagedCategories)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var workspaceCacheDir = Path.Combine(GetCategoryDirectory(category), folderName);
                if (!Directory.Exists(workspaceCacheDir))
                {
                    continue;
                }

                var (removed, reclaimed, skipped) = DeleteFilesInDirectory(workspaceCacheDir, cancellationToken);
                totalRemoved += removed;
                totalReclaimed += reclaimed;
                totalSkipped += skipped;
            }

            return new CacheCleanupResult(totalRemoved, totalReclaimed, totalSkipped, timeProvider.GetUtcNow().UtcDateTime);
        }, cancellationToken);
    }

    public Task<CacheCleanupResult> InvalidateResearcherAsync(Guid researcherId, CancellationToken cancellationToken = default)
    {
        if (researcherId == Guid.Empty)
        {
            return Task.FromResult(CacheCleanupResult.Empty(timeProvider.GetUtcNow().UtcDateTime));
        }

        return Task.Run(() =>
        {
            int totalRemoved = 0, totalSkipped = 0;
            long totalReclaimed = 0;
            var folderName = $"r_{researcherId:N}";

            foreach (var category in ManagedCategories)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var researcherCacheDir = Path.Combine(GetCategoryDirectory(category), folderName);
                if (!Directory.Exists(researcherCacheDir))
                {
                    continue;
                }

                var (removed, reclaimed, skipped) = DeleteFilesInDirectory(researcherCacheDir, cancellationToken);
                totalRemoved += removed;
                totalReclaimed += reclaimed;
                totalSkipped += skipped;
            }

            return new CacheCleanupResult(totalRemoved, totalReclaimed, totalSkipped, timeProvider.GetUtcNow().UtcDateTime);
        }, cancellationToken);
    }

    public Task<CacheCleanupResult> ClearExpiredAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(async () =>
        {
            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            var defaultRetention = TimeSpan.FromDays(Math.Max(1, settingsService.Current.DiskCacheRetentionDays));
            int totalRemoved = 0, totalSkipped = 0;
            long totalReclaimed = 0;

            foreach (var category in ManagedCategories)
            {
                var categoryDir = GetCategoryDirectory(category);
                foreach (var file in EnumerateSafeFiles(categoryDir, cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (file.EndsWith(TempExtension, StringComparison.OrdinalIgnoreCase))
                    {
                        if (GetLastWriteUtcSafe(file) <= utcNow.AddHours(-1))
                        {
                            TryDeleteSingleFile(file, ref totalRemoved, ref totalReclaimed, ref totalSkipped);
                        }

                        continue;
                    }

                    if (!file.EndsWith(DataExtension, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var metaPath = GetMetaPathForDataFile(file);
                    var isExpired = false;

                    if (File.Exists(metaPath))
                    {
                        var meta = await ReadMetadataAsync(metaPath, cancellationToken).ConfigureAwait(false);
                        isExpired = meta is null || meta.ExpiresUtc <= utcNow;
                    }
                    else
                    {
                        isExpired = GetLastWriteUtcSafe(file).Add(defaultRetention) <= utcNow;
                    }

                    if (isExpired)
                    {
                        TryDeletePair(file, metaPath, out var removed, out var reclaimed, out var skipped);
                        totalRemoved += removed;
                        totalReclaimed += reclaimed;
                        totalSkipped += skipped;
                    }
                }
            }

            return new CacheCleanupResult(totalRemoved, totalReclaimed, totalSkipped, utcNow);
        }, cancellationToken);
    }

    public Task<CacheCleanupResult> EnforceSizeLimitAsync(long maxBytes, CancellationToken cancellationToken = default)
    {
        if (maxBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxBytes), "Maximum cache size cannot be negative.");
        }

        return Task.Run(async () =>
        {
            var entries = new List<EvictionCandidate>();
            long totalBytes = 0;

            foreach (var category in ManagedCategories)
            {
                var categoryDir = GetCategoryDirectory(category);
                foreach (var file in EnumerateSafeFiles(categoryDir, cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!file.EndsWith(DataExtension, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var metaPath = GetMetaPathForDataFile(file);
                    var size = GetFileSizeSafe(file) + (File.Exists(metaPath) ? GetFileSizeSafe(metaPath) : 0);
                    totalBytes += size;

                    var lastAccessed = GetLastWriteUtcSafe(file);
                    if (File.Exists(metaPath))
                    {
                        var meta = await ReadMetadataAsync(metaPath, cancellationToken).ConfigureAwait(false);
                        if (meta is not null)
                        {
                            lastAccessed = meta.LastAccessedUtc;
                        }
                    }

                    entries.Add(new EvictionCandidate(file, metaPath, size, lastAccessed));
                }
            }

            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            if (totalBytes <= maxBytes)
            {
                return CacheCleanupResult.Empty(utcNow);
            }

            // Evict least-recently-used entries first until within the configured limit.
            entries.Sort((a, b) => a.LastAccessedUtc.CompareTo(b.LastAccessedUtc));

            int totalRemoved = 0, totalSkipped = 0;
            long totalReclaimed = 0;

            foreach (var candidate in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (totalBytes <= maxBytes)
                {
                    break;
                }

                TryDeletePair(candidate.DataPath, candidate.MetaPath, out var removed, out var reclaimed, out var skipped);
                totalRemoved += removed;
                totalReclaimed += reclaimed;
                totalSkipped += skipped;
                totalBytes -= reclaimed;
            }

            return new CacheCleanupResult(totalRemoved, totalReclaimed, totalSkipped, utcNow);
        }, cancellationToken);
    }

    public Task<CacheCleanupResult> ClearAllManagedAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            int totalRemoved = 0, totalSkipped = 0;
            long totalReclaimed = 0;

            foreach (var category in ManagedCategories)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (removed, reclaimed, skipped) = DeleteFilesInDirectory(GetCategoryDirectory(category), cancellationToken);
                totalRemoved += removed;
                totalReclaimed += reclaimed;
                totalSkipped += skipped;
            }

            return new CacheCleanupResult(totalRemoved, totalReclaimed, totalSkipped, timeProvider.GetUtcNow().UtcDateTime);
        }, cancellationToken);
    }

    public Task<DiskCacheStatistics> GetStatisticsAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var categoryUsages = new List<DiskCacheCategoryUsage>(ManagedCategories.Length);
            long totalBytes = 0;
            int totalFiles = 0;

            foreach (var category in ManagedCategories)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long catBytes = 0;
                int catFiles = 0;

                foreach (var file in EnumerateSafeFiles(GetCategoryDirectory(category), cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var size = GetFileSizeSafe(file);
                    catBytes += size;
                    if (!file.EndsWith(MetaExtension, StringComparison.OrdinalIgnoreCase))
                    {
                        catFiles++;
                    }
                }

                categoryUsages.Add(new DiskCacheCategoryUsage(category, catFiles, catBytes));
                totalBytes += catBytes;
                totalFiles += catFiles;
            }

            long webView2Bytes = 0;
            foreach (var file in EnumerateSafeFiles(paths.CacheWebView2Directory, cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();
                webView2Bytes += GetFileSizeSafe(file);
            }

            return new DiskCacheStatistics(totalBytes, totalFiles, webView2Bytes, categoryUsages);
        }, cancellationToken);
    }

    private (string DataPath, string MetaPath, string EntryDirectory) ResolveEntryPaths(
        CacheCategory category,
        string key,
        Guid? workspaceId,
        Guid? researcherId)
    {
        var categoryDir = GetCategoryDirectory(category);
        var baseDir = researcherId is { } rId && rId != Guid.Empty
            ? Path.Combine(categoryDir, $"r_{rId:N}")
            : categoryDir;

        var scopeDir = workspaceId is { } id && id != Guid.Empty
            ? Path.Combine(baseDir, $"ws_{id:N}")
            : Path.Combine(baseDir, "global");

        var stem = DiskCachePathValidator.ToSafeFileStem(key);
        var dataPath = Path.Combine(scopeDir, stem + DataExtension);
        var metaPath = Path.Combine(scopeDir, stem + MetaExtension);
        return (dataPath, metaPath, scopeDir);
    }

    private string GetCategoryDirectory(CacheCategory category) => category switch
    {
        CacheCategory.Documents => paths.CacheDocumentsDirectory,
        CacheCategory.Thumbnails => paths.CacheThumbnailsDirectory,
        CacheCategory.Diagrams => paths.CacheDiagramsDirectory,
        CacheCategory.Previews => paths.CachePreviewsDirectory,
        CacheCategory.Temporary => paths.CacheTemporaryDirectory,
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, "Unsupported cache category.")
    };

    private static string GetMetaPathForDataFile(string dataFilePath) =>
        dataFilePath[..^DataExtension.Length] + MetaExtension;

    private async Task WriteAtomicAsync(string targetPath, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        var dir = Path.GetDirectoryName(targetPath)!;
        var tempPath = Path.Combine(dir, $"{Guid.NewGuid():N}{TempExtension}");
        DiskCachePathValidator.ValidatePathWithinRoot(paths.CacheDirectory, tempPath);

        try
        {
            await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await stream.WriteAsync(data, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (IOException)
            {
                // Best-effort cleanup of temp file.
            }

            throw;
        }
    }

    private async Task<StoredCacheMetadata?> ReadMetadataAsync(string metaPath, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = new FileStream(metaPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, useAsync: true);
            return await JsonSerializer.DeserializeAsync<StoredCacheMetadata>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogDebug(ex, "Unable to read cache metadata file");
            return null;
        }
    }

    private (int Removed, long Reclaimed, int Skipped) DeleteFilesInDirectory(string rootDir, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(rootDir) || DiskCachePathValidator.IsReparsePoint(rootDir))
        {
            return (0, 0, 0);
        }

        DiskCachePathValidator.ValidatePathWithinRoot(paths.CacheDirectory, rootDir);

        int removed = 0, skipped = 0;
        long reclaimed = 0;

        foreach (var file in EnumerateSafeFiles(rootDir, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            TryDeleteSingleFile(file, ref removed, ref reclaimed, ref skipped);
        }

        // Remove empty subdirectories inside the managed category (never deleting the category root itself).
        TryDeleteEmptySubdirectories(rootDir, cancellationToken);

        return (removed, reclaimed, skipped);
    }

    private void TryDeletePair(string dataPath, string metaPath, out int removed, out long reclaimed, out int skipped)
    {
        removed = 0;
        reclaimed = 0;
        skipped = 0;

        var dataDeleted = TryDeleteSingleFile(dataPath, ref removed, ref reclaimed, ref skipped);
        if (dataDeleted && File.Exists(metaPath))
        {
            // Delete companion metadata without inflating the user-facing removed file count if data was already counted.
            if (TryDeleteFileSilently(metaPath, out var metaSize))
            {
                reclaimed += metaSize;
            }
        }
    }

    private bool TryDeleteSingleFile(string filePath, ref int removed, ref long reclaimed, ref int skipped)
    {
        if (!File.Exists(filePath))
        {
            return true;
        }

        try
        {
            DiskCachePathValidator.ValidatePathWithinRoot(paths.CacheDirectory, filePath);
            var size = GetFileSizeSafe(filePath);
            File.Delete(filePath);
            if (!filePath.EndsWith(MetaExtension, StringComparison.OrdinalIgnoreCase))
            {
                removed++;
            }

            reclaimed += size;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            skipped++;
            logger.LogDebug(ex, "Skipped locked or inaccessible cache file during cleanup");
            return false;
        }
    }

    private bool TryDeleteFileSilently(string filePath, out long size)
    {
        size = 0;
        try
        {
            DiskCachePathValidator.ValidatePathWithinRoot(paths.CacheDirectory, filePath);
            size = GetFileSizeSafe(filePath);
            File.Delete(filePath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private IEnumerable<string> EnumerateSafeFiles(string startDirectory, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(startDirectory) || DiskCachePathValidator.IsReparsePoint(startDirectory))
        {
            yield break;
        }

        var pending = new Stack<string>();
        pending.Push(startDirectory);

        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = pending.Pop();

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(current);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogDebug(ex, "Skipped inaccessible cache directory during scan");
                continue;
            }

            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!DiskCachePathValidator.IsReparsePoint(file))
                {
                    yield return file;
                }
            }

            IEnumerable<string> subdirs;
            try
            {
                subdirs = Directory.EnumerateDirectories(current);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var subdir in subdirs)
            {
                // Never follow symbolic links or junctions into external directories.
                if (!DiskCachePathValidator.IsReparsePoint(subdir))
                {
                    pending.Push(subdir);
                }
            }
        }
    }

    private void TryDeleteEmptySubdirectories(string rootDir, CancellationToken cancellationToken)
    {
        try
        {
            foreach (var subdir in Directory.EnumerateDirectories(rootDir))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (DiskCachePathValidator.IsReparsePoint(subdir))
                {
                    continue;
                }

                TryDeleteEmptySubdirectories(subdir, cancellationToken);
                if (!Directory.EnumerateFileSystemEntries(subdir).Any())
                {
                    Directory.Delete(subdir, recursive: false);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Ignore empty-directory cleanup races.
        }
    }

    private static long GetFileSizeSafe(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static DateTime GetLastWriteUtcSafe(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DateTime.UtcNow;
        }
    }

    private sealed record StoredCacheMetadata(
        string Key,
        CacheCategory Category,
        Guid? WorkspaceId,
        long SizeBytes,
        DateTime CreatedUtc,
        DateTime LastAccessedUtc,
        DateTime ExpiresUtc)
    {
        public DiskCacheEntryMetadata ToPublic(string filePath) =>
            new(Key, Category, WorkspaceId, SizeBytes, CreatedUtc, LastAccessedUtc, ExpiresUtc, filePath);
    }

    private sealed record EvictionCandidate(string DataPath, string MetaPath, long SizeBytes, DateTime LastAccessedUtc);
}
