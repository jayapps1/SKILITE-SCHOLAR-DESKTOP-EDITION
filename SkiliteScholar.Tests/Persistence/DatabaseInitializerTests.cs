using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Domain.Settings;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Persistence;

public sealed class DatabaseInitializerTests
{
    [Fact]
    public async Task InitializeAsync_CreatesDatabaseAppliesMigrationsAndSeedsDefaultSettings()
    {
        using var scope = new IsolatedStorageScope();
        var initializer = new DatabaseInitializer(
            scope.Paths,
            scope.ContextFactory,
            TimeProvider.System,
            NullLogger<DatabaseInitializer>.Instance);

        var result = await initializer.InitializeAsync();

        Assert.False(result.DatabaseExisted);
        Assert.NotEmpty(result.AppliedMigrations);
        Assert.Null(result.BackupFilePath);
        Assert.True(File.Exists(scope.Paths.DatabaseFilePath));

        await using var context = await scope.ContextFactory.CreateDbContextAsync();
        var applied = (await context.Database.GetAppliedMigrationsAsync()).ToList();
        Assert.Equal(result.AppliedMigrations.Count, applied.Count);

        var settings = await context.ApplicationSettings.SingleAsync();
        Assert.Equal(ApplicationSettings.SingletonId, settings.Id);
        Assert.Equal(ThemePreference.System, settings.Theme);
    }

    [Fact]
    public async Task InitializeAsync_IsRepeatableAndPreservesExistingUserSettings()
    {
        using var scope = new IsolatedStorageScope();
        var initializer = new DatabaseInitializer(
            scope.Paths,
            scope.ContextFactory,
            TimeProvider.System,
            NullLogger<DatabaseInitializer>.Instance);

        await initializer.InitializeAsync();

        // Simulate user modifying preferences.
        await using (var context = await scope.ContextFactory.CreateDbContextAsync())
        {
            var settings = await context.ApplicationSettings.SingleAsync();
            settings.Theme = ThemePreference.Dark;
            settings.InterfaceFontFamily = "Calibri";
            await context.SaveChangesAsync();
        }

        // Re-running initialization must not drop or reset existing user data.
        var secondRun = await initializer.InitializeAsync();

        Assert.True(secondRun.DatabaseExisted);
        Assert.Empty(secondRun.AppliedMigrations);
        Assert.Null(secondRun.BackupFilePath);

        await using (var context = await scope.ContextFactory.CreateDbContextAsync())
        {
            var settings = await context.ApplicationSettings.SingleAsync();
            Assert.Equal(ThemePreference.Dark, settings.Theme);
            Assert.Equal("Calibri", settings.InterfaceFontFamily);
        }
    }
}
