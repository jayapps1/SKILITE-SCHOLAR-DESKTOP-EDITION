using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Settings;
using SkiliteScholar.Infrastructure.Caching;

namespace SkiliteScholar.Tests.Caching;

public sealed class MemoryCacheServiceTests
{
    private static MemoryCacheService CreateService(long sizeLimit = 1000) =>
        new(new StubSettingsService(), NullLogger<MemoryCacheService>.Instance, sizeLimit);

    [Fact]
    public void SetAndTryGetValue_StoresRetrievesAndTracksHitMissStats()
    {
        using var cache = CreateService();

        Assert.False(cache.TryGetValue<string>("missing", out _));

        cache.Set("greeting", "hello", new MemoryCacheEntryOptions { Size = 1 });

        Assert.True(cache.TryGetValue<string>("greeting", out var value));
        Assert.Equal("hello", value);

        var stats = cache.GetStatistics();
        Assert.Equal(1, stats.EntryCount);
        Assert.Equal(1, stats.HitCount);
        Assert.Equal(1, stats.MissCount);
    }

    [Fact]
    public async Task AbsoluteExpiration_EvictsExpiredEntry()
    {
        using var cache = CreateService();
        cache.Set("short-lived", 42, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMilliseconds(40),
            Size = 1
        });

        Assert.True(cache.TryGetValue<int>("short-lived", out var initial));
        Assert.Equal(42, initial);

        await Task.Delay(100);

        Assert.False(cache.TryGetValue<int>("short-lived", out _));
    }

    [Fact]
    public void RemoveAndClear_InvalidateEntries()
    {
        using var cache = CreateService();
        cache.Set("a", "1");
        cache.Set("b", "2");

        cache.Remove("a");
        Assert.False(cache.TryGetValue<string>("a", out _));
        Assert.True(cache.TryGetValue<string>("b", out _));

        cache.Clear();
        Assert.False(cache.TryGetValue<string>("b", out _));
        Assert.Equal(0, cache.GetStatistics().EntryCount);
    }

    [Fact]
    public void SizeLimitEnforcement_DoesNotStoreEntriesExceedingLimit()
    {
        using var cache = CreateService(sizeLimit: 5);

        cache.Set("small", "ok", new MemoryCacheEntryOptions { Size = 3 });
        cache.Set("oversized", "too-big", new MemoryCacheEntryOptions { Size = 10 });

        Assert.True(cache.TryGetValue<string>("small", out _));
        Assert.False(cache.TryGetValue<string>("oversized", out _));
    }

    [Fact]
    public async Task GetOrCreateAsync_ProtectsAgainstDuplicateConcurrentPopulation()
    {
        using var cache = CreateService();
        var factoryCalls = 0;

        var tasks = Enumerable.Range(0, 12).Select(_ =>
            cache.GetOrCreateAsync("shared-key", async ct =>
            {
                Interlocked.Increment(ref factoryCalls);
                await Task.Delay(50, ct);
                return "computed-once";
            }));

        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, factoryCalls);
        Assert.All(results, r => Assert.Equal("computed-once", r));
    }

    [Fact]
    public void WorkspaceIsolation_SeparatesKeysAndInvalidatesOnlyTargetWorkspace()
    {
        using var cache = CreateService();
        var wsA = Guid.NewGuid();
        var wsB = Guid.NewGuid();

        cache.Set("summary", "A-data", new MemoryCacheEntryOptions { WorkspaceId = wsA });
        cache.Set("summary", "B-data", new MemoryCacheEntryOptions { WorkspaceId = wsB });

        Assert.True(cache.TryGetValue<string>("summary", out var aVal, wsA));
        Assert.True(cache.TryGetValue<string>("summary", out var bVal, wsB));
        Assert.Equal("A-data", aVal);
        Assert.Equal("B-data", bVal);

        cache.InvalidateWorkspace(wsA);

        Assert.False(cache.TryGetValue<string>("summary", out _, wsA));
        Assert.True(cache.TryGetValue<string>("summary", out var bStillThere, wsB));
        Assert.Equal("B-data", bStillThere);
    }

    private sealed class StubSettingsService : ISettingsService
    {
        public UserPreferences Current => UserPreferences.Default;
        public DateTime? LastCacheCleanupUtc => null;
        public event EventHandler<UserPreferences>? PreferencesChanged { add { } remove { } }
        public Task<UserPreferences> LoadAsync(CancellationToken ct = default) => Task.FromResult(Current);
        public Task<UserPreferences> SaveAsync(UserPreferences p, CancellationToken ct = default) => Task.FromResult(p);
        public Task<UserPreferences> UpdateAsync(Func<UserPreferences, UserPreferences> u, CancellationToken ct = default) => Task.FromResult(u(Current));
        public Task<UserPreferences> RestoreDefaultsAsync(CancellationToken ct = default) => Task.FromResult(Current);
        public Task RecordCacheCleanupAsync(DateTime completedUtc, CancellationToken ct = default) => Task.CompletedTask;
    }
}
