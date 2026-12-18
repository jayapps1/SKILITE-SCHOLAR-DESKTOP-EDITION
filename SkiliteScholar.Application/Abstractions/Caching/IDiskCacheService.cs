namespace SkiliteScholar.Application.Abstractions.Caching;

public sealed record DiskCacheEntryMetadata(
    string Key,
    CacheCategory Category,
    Guid? WorkspaceId,
    long SizeBytes,
    DateTime CreatedUtc,
    DateTime LastAccessedUtc,
    DateTime ExpiresUtc,
    string FilePath);

public sealed record DiskCacheCategoryUsage(
    CacheCategory Category,
    int FileCount,
    long TotalBytes);

public sealed record DiskCacheStatistics(
    long TotalBytes,
    int TotalFiles,
    long WebView2Bytes,
    IReadOnlyList<DiskCacheCategoryUsage> ByCategory);

public sealed record CacheCleanupResult(
    int FilesRemoved,
    long BytesReclaimed,
    int FilesSkipped,
    DateTime CompletedUtc,
    bool WasSkippedBecauseBusy = false)
{
    public static CacheCleanupResult Busy(DateTime utcNow) =>
        new(0, 0, 0, utcNow, WasSkippedBecauseBusy: true);

    public static CacheCleanupResult Empty(DateTime utcNow) =>
        new(0, 0, 0, utcNow, WasSkippedBecauseBusy: false);
}

/// <summary>
/// Persistent, application-managed disk cache under <c>%LOCALAPPDATA%\SkiliteScholar\Cache</c>.
/// Enforces strict path validation, atomic writes, expiration, LRU eviction and protection against
/// path traversal and symbolic links.
/// </summary>
public interface IDiskCacheService
{
    Task<DiskCacheEntryMetadata> SetBytesAsync(
        CacheCategory category,
        string key,
        ReadOnlyMemory<byte> content,
        Guid? workspaceId = null,
        TimeSpan? retention = null,
        CancellationToken cancellationToken = default,
        Guid? researcherId = null);

    Task<byte[]?> TryGetBytesAsync(
        CacheCategory category,
        string key,
        Guid? workspaceId = null,
        CancellationToken cancellationToken = default,
        Guid? researcherId = null);

    Task<bool> RemoveAsync(
        CacheCategory category,
        string key,
        Guid? workspaceId = null,
        CancellationToken cancellationToken = default,
        Guid? researcherId = null);

    Task<CacheCleanupResult> InvalidateCategoryAsync(CacheCategory category, CancellationToken cancellationToken = default);

    Task<CacheCleanupResult> InvalidateWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    Task<CacheCleanupResult> InvalidateResearcherAsync(Guid researcherId, CancellationToken cancellationToken = default);

    Task<CacheCleanupResult> ClearExpiredAsync(CancellationToken cancellationToken = default);

    Task<CacheCleanupResult> EnforceSizeLimitAsync(long maxBytes, CancellationToken cancellationToken = default);

    Task<CacheCleanupResult> ClearAllManagedAsync(CancellationToken cancellationToken = default);

    Task<DiskCacheStatistics> GetStatisticsAsync(CancellationToken cancellationToken = default);
}
