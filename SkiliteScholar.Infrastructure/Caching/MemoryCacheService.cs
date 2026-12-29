using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Settings;
using AppCacheEntryOptions = SkiliteScholar.Application.Abstractions.Caching.MemoryCacheEntryOptions;
using AppCacheStatistics = SkiliteScholar.Application.Abstractions.Caching.MemoryCacheStatistics;

namespace SkiliteScholar.Infrastructure.Caching;

/// <summary>
/// Thread-safe, bounded in-memory cache backed by <see cref="MemoryCache"/>.
/// Supports workspace isolation, single-flight async population, expiration and statistics.
/// </summary>
public sealed class MemoryCacheService : IMemoryCacheService, IDisposable
{
    public const long DefaultSizeLimitUnits = 10_000;

    private readonly MemoryCache _cache;
    private readonly ISettingsService _settingsService;
    private readonly ILogger<MemoryCacheService> _logger;
    private readonly long _sizeLimitUnits;

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _keyLocks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _workspaceTokens = new();
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _researcherTokens = new();
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _metadataTokens = new();
    private readonly ConcurrentDictionary<(Guid WorkspaceId, Guid ReferenceId), CancellationTokenSource> _referenceTokens = new();
    private CancellationTokenSource _globalResetToken = new();
    private readonly object _resetGate = new();

    private long _hitCount;
    private long _missCount;
    private bool _disposed;

    public MemoryCacheService(
        ISettingsService settingsService,
        ILogger<MemoryCacheService> logger,
        long sizeLimitUnits = DefaultSizeLimitUnits)
    {
        ArgumentNullException.ThrowIfNull(settingsService);
        ArgumentNullException.ThrowIfNull(logger);
        if (sizeLimitUnits <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sizeLimitUnits), "Size limit must be positive.");
        }

        _settingsService = settingsService;
        _logger = logger;
        _sizeLimitUnits = sizeLimitUnits;
        _cache = new MemoryCache(new MemoryCacheOptions
        {
            SizeLimit = sizeLimitUnits,
            TrackStatistics = true
        });
    }

    public bool TryGetValue<T>(string key, out T? value, Guid? workspaceId = null, Guid? researcherId = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var compositeKey = BuildCompositeKey(key, workspaceId, researcherId);

        if (_cache.TryGetValue(compositeKey, out var raw) && raw is T typed)
        {
            Interlocked.Increment(ref _hitCount);
            value = typed;
            return true;
        }

        Interlocked.Increment(ref _missCount);
        value = default;
        return false;
    }

    public void Set<T>(string key, T value, AppCacheEntryOptions? options = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var compositeKey = BuildCompositeKey(key, options?.WorkspaceId, options?.ResearcherId);
        var entryOptions = CreateEntryOptions(options);
        _cache.Set(compositeKey, value, entryOptions);
    }

    public async Task<T> GetOrCreateAsync<T>(
        string key,
        Func<CancellationToken, Task<T>> factory,
        AppCacheEntryOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(factory);

        var compositeKey = BuildCompositeKey(key, options?.WorkspaceId, options?.ResearcherId);

        if (_cache.TryGetValue(compositeKey, out var existing) && existing is T cachedValue)
        {
            Interlocked.Increment(ref _hitCount);
            return cachedValue;
        }

        var keyLock = _keyLocks.GetOrAdd(compositeKey, static _ => new SemaphoreSlim(1, 1));
        await keyLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Double-check after acquiring the per-key lock to avoid duplicate concurrent population.
            if (_cache.TryGetValue(compositeKey, out var populated) && populated is T populatedValue)
            {
                Interlocked.Increment(ref _hitCount);
                return populatedValue;
            }

            Interlocked.Increment(ref _missCount);
            var entryOptions = CreateEntryOptions(options);
            // Capture dependencies before population: an edit during the awaited read must expire that snapshot.
            var created = await factory(cancellationToken).ConfigureAwait(false);
            _cache.Set(compositeKey, created, entryOptions);
            return created;
        }
        finally
        {
            keyLock.Release();
        }
    }

    public void Remove(string key, Guid? workspaceId = null, Guid? researcherId = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var compositeKey = BuildCompositeKey(key, workspaceId, researcherId);
        _cache.Remove(compositeKey);
    }

    public void InvalidateResearcher(Guid researcherId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (researcherId == Guid.Empty)
        {
            return;
        }

        if (_researcherTokens.TryRemove(researcherId, out var cts))
        {
            try
            {
                cts.Cancel();
            }
            finally
            {
                cts.Dispose();
            }

            _logger.LogInformation("Invalidated in-memory cache entries for researcher {ResearcherId}", researcherId);
        }
    }

    public void InvalidateWorkspace(Guid workspaceId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (workspaceId == Guid.Empty)
        {
            return;
        }

        if (_workspaceTokens.TryRemove(workspaceId, out var cts))
        {
            try
            {
                cts.Cancel();
            }
            finally
            {
                cts.Dispose();
            }

            _logger.LogInformation("Invalidated in-memory cache entries for workspace {WorkspaceId}", workspaceId);
        }
    }

    public void InvalidateReferenceMetadata(Guid workspaceId, Guid? referenceId = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_metadataTokens.TryRemove(workspaceId, out var token))
        {
            token.Cancel();
            token.Dispose();
        }
        foreach (var key in _referenceTokens.Keys.Where(key => key.WorkspaceId == workspaceId
            && (!referenceId.HasValue || key.ReferenceId == referenceId.Value)))
            if (_referenceTokens.TryRemove(key, out var referenceToken))
            { referenceToken.Cancel(); referenceToken.Dispose(); }
    }

    public void Clear()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        CancellationTokenSource oldGlobal;
        lock (_resetGate)
        {
            oldGlobal = _globalResetToken;
            _globalResetToken = new CancellationTokenSource();
        }

        try
        {
            oldGlobal.Cancel();
        }
        finally
        {
            oldGlobal.Dispose();
        }

        foreach (var workspaceId in _workspaceTokens.Keys.ToList())
        {
            if (_workspaceTokens.TryRemove(workspaceId, out var cts))
            {
                try
                {
                    cts.Cancel();
                }
                finally
                {
                    cts.Dispose();
                }
            }
        }

        _cache.Compact(1.0);
        _logger.LogInformation("Cleared all in-memory cache entries");
    }

    public AppCacheStatistics GetStatistics()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var stats = _cache.GetCurrentStatistics();
        var count = stats?.CurrentEntryCount ?? _cache.Count;

        return new AppCacheStatistics(
            EntryCount: count,
            HitCount: Interlocked.Read(ref _hitCount),
            MissCount: Interlocked.Read(ref _missCount),
            SizeLimitUnits: _sizeLimitUnits);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cache.Dispose();

        lock (_resetGate)
        {
            _globalResetToken.Dispose();
        }

        foreach (var cts in _workspaceTokens.Values)
        {
            cts.Dispose();
        }

        _workspaceTokens.Clear();

        foreach (var cts in _researcherTokens.Values)
        {
            cts.Dispose();
        }

        _researcherTokens.Clear();

        foreach (var token in _metadataTokens.Values) token.Dispose();
        _metadataTokens.Clear();
        foreach (var token in _referenceTokens.Values) token.Dispose();
        _referenceTokens.Clear();

        foreach (var sem in _keyLocks.Values)
        {
            sem.Dispose();
        }

        _keyLocks.Clear();
    }

    private Microsoft.Extensions.Caching.Memory.MemoryCacheEntryOptions CreateEntryOptions(AppCacheEntryOptions? options)
    {
        var size = Math.Max(1L, options?.Size ?? 1L);
        var defaultExpiration = TimeSpan.FromMinutes(Math.Max(1, _settingsService.Current.MemoryCacheExpirationMinutes));

        var entryOptions = new Microsoft.Extensions.Caching.Memory.MemoryCacheEntryOptions
        {
            Size = size
        };

        if (options?.AbsoluteExpirationRelativeToNow is { } absolute)
        {
            entryOptions.AbsoluteExpirationRelativeToNow = absolute;
        }

        if (options?.SlidingExpiration is { } sliding)
        {
            entryOptions.SlidingExpiration = sliding;
        }

        if (entryOptions.AbsoluteExpirationRelativeToNow is null && entryOptions.SlidingExpiration is null)
        {
            entryOptions.AbsoluteExpirationRelativeToNow = defaultExpiration;
        }

        CancellationToken globalToken;
        lock (_resetGate)
        {
            globalToken = _globalResetToken.Token;
        }

        entryOptions.AddExpirationToken(new CancellationChangeToken(globalToken));

        if (options?.WorkspaceId is { } workspaceId && workspaceId != Guid.Empty)
        {
            var workspaceCts = _workspaceTokens.GetOrAdd(workspaceId, static _ => new CancellationTokenSource());
            entryOptions.AddExpirationToken(new CancellationChangeToken(workspaceCts.Token));
            if (options.DependsOnReferenceMetadata)
            {
                var metadataToken = options.ReferenceId is { } referenceId
                    ? _referenceTokens.GetOrAdd((workspaceId, referenceId), static _ => new CancellationTokenSource())
                    : _metadataTokens.GetOrAdd(workspaceId, static _ => new CancellationTokenSource());
                entryOptions.AddExpirationToken(new CancellationChangeToken(metadataToken.Token));
            }
        }

        if (options?.ResearcherId is { } researcherId && researcherId != Guid.Empty)
        {
            var researcherCts = _researcherTokens.GetOrAdd(researcherId, static _ => new CancellationTokenSource());
            entryOptions.AddExpirationToken(new CancellationChangeToken(researcherCts.Token));
        }

        return entryOptions;
    }

    private static string BuildCompositeKey(string key, Guid? workspaceId, Guid? researcherId)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new ArgumentException("Cache key must not be empty.", nameof(key));
        }

        var rPart = researcherId is { } rId && rId != Guid.Empty ? $"r:{rId:N}" : "r:global";
        var wPart = workspaceId is { } wId && wId != Guid.Empty ? $"ws:{wId:N}" : "ws:none";
        return $"{rPart}::{wPart}::{key.Trim()}";
    }
}
