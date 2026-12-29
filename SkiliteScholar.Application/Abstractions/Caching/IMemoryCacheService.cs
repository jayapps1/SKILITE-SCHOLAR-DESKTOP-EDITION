namespace SkiliteScholar.Application.Abstractions.Caching;

/// <summary>
/// Options controlling expiration, size accounting and workspace isolation for an in-memory cache entry.
/// </summary>
public sealed record MemoryCacheEntryOptions
{
    public TimeSpan? AbsoluteExpirationRelativeToNow { get; init; }

    public TimeSpan? SlidingExpiration { get; init; }

    /// <summary>Relative memory cost unit for bounded cache enforcement (minimum 1).</summary>
    public long Size { get; init; } = 1;

    /// <summary>Optional workspace ID to isolate the entry and support workspace-wide invalidation.</summary>
    public Guid? WorkspaceId { get; init; }

    /// <summary>Optional researcher ID to isolate the entry and support researcher-wide invalidation on logout/switch.</summary>
    public Guid? ResearcherId { get; init; }

    /// <summary>Invalidated by bibliographic edits without expiring document vectors or unrelated workspace data.</summary>
    public bool DependsOnReferenceMetadata { get; init; }
    public Guid? ReferenceId { get; init; }
}

public sealed record MemoryCacheStatistics(
    long EntryCount,
    long HitCount,
    long MissCount,
    long SizeLimitUnits);

/// <summary>
/// Thread-safe, bounded in-memory cache for immutable snapshots and DTOs.
/// Never store EF Core DbContext instances, tracked entities, API keys or credentials.
/// </summary>
public interface IMemoryCacheService
{
    bool TryGetValue<T>(string key, out T? value, Guid? workspaceId = null, Guid? researcherId = null);

    void Set<T>(string key, T value, MemoryCacheEntryOptions? options = null);

    /// <summary>
    /// Returns a cached value or invokes <paramref name="factory"/> once for concurrent callers on the same key.
    /// </summary>
    Task<T> GetOrCreateAsync<T>(
        string key,
        Func<CancellationToken, Task<T>> factory,
        MemoryCacheEntryOptions? options = null,
        CancellationToken cancellationToken = default);

    void Remove(string key, Guid? workspaceId = null, Guid? researcherId = null);

    void InvalidateWorkspace(Guid workspaceId);

    void InvalidateReferenceMetadata(Guid workspaceId, Guid? referenceId = null) => InvalidateWorkspace(workspaceId);

    void InvalidateResearcher(Guid researcherId);

    void Clear();

    MemoryCacheStatistics GetStatistics();
}
