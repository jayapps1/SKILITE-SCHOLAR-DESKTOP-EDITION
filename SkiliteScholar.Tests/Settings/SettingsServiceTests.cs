using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Settings;
using SkiliteScholar.Domain.Settings;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Settings;

public sealed class SettingsServiceTests
{
    [Fact]
    public async Task SaveAndReload_PersistsPreferencesAcrossServiceInstances()
    {
        using var scope = new IsolatedStorageScope();
        var dbInitializer = new DatabaseInitializer(
            scope.Paths, scope.ContextFactory, TimeProvider.System, NullLogger<DatabaseInitializer>.Instance);
        await dbInitializer.InitializeAsync();

        using var service1 = new SettingsService(
            scope.ContextFactory, TimeProvider.System, NullLogger<SettingsService>.Instance);

        UserPreferences? notified = null;
        service1.PreferencesChanged += (_, prefs) => notified = prefs;

        var desired = new UserPreferences(
            Theme: ThemePreference.Dark,
            InterfaceFontFamily: "Calibri",
            InterfaceTextSize: InterfaceTextSize.Large,
            DocumentFontFamily: "Cambria",
            DocumentFontSize: 13,
            DocumentLineSpacing: 2.0,
            IsSidebarCollapsed: true);

        var saved = await service1.SaveAsync(desired);
        Assert.Equal(desired, saved);
        Assert.Equal(desired, notified);

        // New service instance simulates application restart.
        using var service2 = new SettingsService(
            scope.ContextFactory, TimeProvider.System, NullLogger<SettingsService>.Instance);
        var reloaded = await service2.LoadAsync();

        Assert.Equal(desired, reloaded);
    }

    [Fact]
    public async Task RestoreDefaultsAsync_ResetsPersistedPreferences()
    {
        using var scope = new IsolatedStorageScope();
        var dbInitializer = new DatabaseInitializer(
            scope.Paths, scope.ContextFactory, TimeProvider.System, NullLogger<DatabaseInitializer>.Instance);
        await dbInitializer.InitializeAsync();

        using var service = new SettingsService(
            scope.ContextFactory, TimeProvider.System, NullLogger<SettingsService>.Instance);

        await service.SaveAsync(UserPreferences.Default with
        {
            Theme = ThemePreference.Dark,
            IsSidebarCollapsed = true,
            DocumentFontSize = 14
        });

        var restored = await service.RestoreDefaultsAsync();

        Assert.Equal(UserPreferences.Default, restored);
        Assert.Equal(UserPreferences.Default, await service.LoadAsync());
    }

    [Fact]
    public async Task SaveAsync_InvalidPreferences_ThrowsValidationExceptionAndDoesNotOverwriteStoredData()
    {
        using var scope = new IsolatedStorageScope();
        var dbInitializer = new DatabaseInitializer(
            scope.Paths, scope.ContextFactory, TimeProvider.System, NullLogger<DatabaseInitializer>.Instance);
        await dbInitializer.InitializeAsync();

        using var service = new SettingsService(
            scope.ContextFactory, TimeProvider.System, NullLogger<SettingsService>.Instance);

        await service.SaveAsync(UserPreferences.Default with { Theme = ThemePreference.Light });

        var invalid = UserPreferences.Default with { DocumentFontSize = 100 };
        await Assert.ThrowsAsync<SettingsValidationException>(() => service.SaveAsync(invalid));

        var reloaded = await service.LoadAsync();
        Assert.Equal(ThemePreference.Light, reloaded.Theme);
        Assert.Equal(ApplicationSettings.DefaultDocumentFontSize, reloaded.DocumentFontSize);
    }
}
