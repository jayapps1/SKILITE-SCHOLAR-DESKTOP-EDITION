using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Abstractions.Persistence;
using SkiliteScholar.Application.Settings;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Persistence;

public sealed class Batch2PersistenceRegressionTests
{
    [Fact]
    public async Task ShutdownCancelsWaitingCleanupWithoutInitializingOrTouchingDatabase()
    {
        using var scope = new IsolatedStorageScope();
        using var settings = new SettingsService(scope.ContextFactory, TimeProvider.System, NullLogger<SettingsService>.Instance);
        var cleanup = new CleanupProbe();
        using var worker = new BackgroundCacheCleanupHostedService(cleanup, settings, Initializer(scope), NullLogger<BackgroundCacheCleanupHostedService>.Instance);
        await worker.StartAsync(CancellationToken.None);
        await worker.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(cleanup.Called.Task.IsCompleted);
        Assert.False(File.Exists(scope.Paths.DatabaseFilePath));
    }

    [Fact]
    public async Task WorkerLoadsPersistedStartupOptOutBeforeDecidingToClean()
    {
        using var scope = new IsolatedStorageScope();
        var initializer = Initializer(scope); await initializer.InitializeAsync();
        using (var existingSettings = new SettingsService(scope.ContextFactory, TimeProvider.System, NullLogger<SettingsService>.Instance))
            await existingSettings.SaveAsync(UserPreferences.Default with { StartupCacheCleanupEnabled = false });
        using var restartedSettings = new SettingsService(scope.ContextFactory, TimeProvider.System, NullLogger<SettingsService>.Instance);
        var cleanup = new CleanupProbe();
        using var worker = new BackgroundCacheCleanupHostedService(cleanup, restartedSettings, initializer, NullLogger<BackgroundCacheCleanupHostedService>.Instance);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (restartedSettings.Current.StartupCacheCleanupEnabled) await Task.Delay(10, limit.Token);
            Assert.False(cleanup.Called.Task.IsCompleted);
        }
        finally { await worker.StopAsync(CancellationToken.None); }
    }

    [Fact]
    public async Task CancelledReadinessWaitDoesNotReleaseOtherWaitersOrPreventRetry()
    {
        using var scope = new IsolatedStorageScope();
        var initializer = Initializer(scope);
        using var cancelled = new CancellationTokenSource();
        var cancelledWait = initializer.WaitForInitializationAsync(cancelled.Token);
        var survivingWait = initializer.WaitForInitializationAsync();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelledWait);
        Assert.False(survivingWait.IsCompleted);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => initializer.InitializeAsync(cancelled.Token));
        Assert.False(survivingWait.IsCompleted);
        var runs = await Task.WhenAll(initializer.InitializeAsync(), initializer.InitializeAsync());
        await survivingWait.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Single(runs, r => r.AppliedMigrations.Count > 0);
        await using var db = scope.ContextFactory.CreateDbContext();
        Assert.Single(await db.ApplicationSettings.ToListAsync());
    }

    [Fact]
    public async Task ExplicitFalseCleanupFlagsSurviveFirstInsertAndInitialization()
    {
        using var scope = new IsolatedStorageScope();
        Directory.CreateDirectory(scope.Paths.DatabaseDirectory);
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            await db.Database.MigrateAsync();
            var preferences = Domain.Settings.ApplicationSettings.CreateDefault(DateTime.UtcNow);
            preferences.StartupCacheCleanupEnabled = false;
            preferences.AutomaticCacheCleanupEnabled = false;
            db.ApplicationSettings.Add(preferences);
            await db.SaveChangesAsync();
        }
        await Initializer(scope).InitializeAsync();
        await using var reopened = scope.ContextFactory.CreateDbContext();
        var saved = await reopened.ApplicationSettings.SingleAsync();
        Assert.False(saved.StartupCacheCleanupEnabled);
        Assert.False(saved.AutomaticCacheCleanupEnabled);
    }

    [Theory]
    [InlineData(ExplanationDepthPreference.Concise)]
    [InlineData(ExplanationDepthPreference.Balanced)]
    [InlineData(ExplanationDepthPreference.Comprehensive)]
    public async Task ExplicitDepthSurvivesInsertUpdateAndNewContext(ExplanationDepthPreference depth)
    {
        using var scope = new IsolatedStorageScope();
        await Initializer(scope).InitializeAsync();
        var owner = Guid.NewGuid();
        var workspace = Workspace.Create(owner, "Synthetic preference fixture", null, ResearchMode.Manual, DateTime.UtcNow);
        var starter = Domain.ResearchStarter.ResearchStarter.SeedFromWorkspace(workspace, DateTime.UtcNow);
        starter.WritingPreferences.ExplanationDepth = depth;
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            db.ResearcherAccounts.Add(new ResearcherAccount { Id = owner, NormalizedPhoneNumber = "+233500000000" });
            db.Workspaces.Add(workspace);
            db.ResearchStarters.Add(starter);
            await db.SaveChangesAsync();
        }
        await using (var reopened = scope.ContextFactory.CreateDbContext())
        {
            var saved = await reopened.ResearchStarters.SingleAsync();
            Assert.Equal(depth, saved.WritingPreferences.ExplanationDepth);
            saved.WritingPreferences.ExplanationDepth = ExplanationDepthPreference.Comprehensive;
            await reopened.SaveChangesAsync();
        }
        await using (var updated = scope.ContextFactory.CreateDbContext())
        {
            var saved = await updated.ResearchStarters.SingleAsync();
            saved.WritingPreferences.ExplanationDepth = depth;
            await updated.SaveChangesAsync();
        }
        await using var final = scope.ContextFactory.CreateDbContext();
        Assert.Equal(depth, (await final.ResearchStarters.SingleAsync()).WritingPreferences.ExplanationDepth);
    }

    [Fact]
    public async Task StartupCleanupWaitsForDatabaseRatherThanElapsedTime()
    {
        using var scope = new IsolatedStorageScope();
        var initializer = Initializer(scope);
        using var settings = new SettingsService(scope.ContextFactory, TimeProvider.System, NullLogger<SettingsService>.Instance);
        var cleanup = new CleanupProbe();
        using var provider = new ServiceCollection().AddSingleton<IDatabaseInitializer>(initializer)
            .AddSingleton<ISettingsService>(settings).AddSingleton<ICacheCleanupService>(cleanup)
            .AddSingleton<Microsoft.Extensions.Logging.ILogger<BackgroundCacheCleanupHostedService>>(NullLogger<BackgroundCacheCleanupHostedService>.Instance)
            .BuildServiceProvider();
        using var worker = ActivatorUtilities.CreateInstance<BackgroundCacheCleanupHostedService>(provider);
        await worker.StartAsync(CancellationToken.None);
        try
        {
            // Deliberately exceed the old four-second timer while no database exists.
            await Task.Delay(TimeSpan.FromSeconds(5));
            Assert.False(cleanup.Called.Task.IsCompleted);
            await initializer.InitializeAsync();
            await cleanup.Called.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(CacheCleanupReason.Startup, await cleanup.Called.Task);
        }
        finally { await worker.StopAsync(CancellationToken.None); }
    }

    private static DatabaseInitializer Initializer(IsolatedStorageScope scope) => new(scope.Paths, scope.ContextFactory,
        TimeProvider.System, NullLogger<DatabaseInitializer>.Instance);

    private sealed class CleanupProbe : ICacheCleanupService
    {
        public TaskCompletionSource<CacheCleanupReason> Called { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsRunning => false;
        public DateTime? LastCleanupUtc => null;
        public event EventHandler<CacheCleanupResult>? CleanupCompleted { add { } remove { } }
        public Task<CacheCleanupResult> RunCleanupAsync(CacheCleanupReason reason, CancellationToken cancellationToken = default)
        {
            Called.TrySetResult(reason);
            return Task.FromResult<CacheCleanupResult>(null!);
        }
    }
}
