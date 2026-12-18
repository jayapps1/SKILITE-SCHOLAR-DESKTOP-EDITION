using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Settings;
using SkiliteScholar.Domain.Settings;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Settings;

public sealed class CacheAndThemeSettingsTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(241)]
    public void Validate_InvalidMemoryCacheExpiration_Fails(int minutes)
    {
        var prefs = UserPreferences.Default with { MemoryCacheExpirationMinutes = minutes };
        var result = PreferencesValidator.Validate(prefs);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("Memory cache expiration", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(49)]
    [InlineData(10241)]
    public void Validate_InvalidMaxDiskCacheSize_Fails(int maxMb)
    {
        var prefs = UserPreferences.Default with { MaxDiskCacheSizeMb = maxMb };
        var result = PreferencesValidator.Validate(prefs);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("Maximum disk cache size", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(366)]
    public void Validate_InvalidDiskCacheRetention_Fails(int days)
    {
        var prefs = UserPreferences.Default with { DiskCacheRetentionDays = days };
        var result = PreferencesValidator.Validate(prefs);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("Disk cache retention", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(1441)]
    public void Validate_InvalidCleanupInterval_Fails(int minutes)
    {
        var prefs = UserPreferences.Default with { CacheCleanupIntervalMinutes = minutes };
        var result = PreferencesValidator.Validate(prefs);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("Cache cleanup interval", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CacheAndThemePreferences_PersistAcrossServiceRestarts()
    {
        using var scope = new IsolatedStorageScope();
        var dbInit = new DatabaseInitializer(scope.Paths, scope.ContextFactory, TimeProvider.System, NullLogger<DatabaseInitializer>.Instance);
        await dbInit.InitializeAsync();

        var custom = UserPreferences.Default with
        {
            Theme = ThemePreference.Light,
            DocumentPaperAppearance = DocumentPaperAppearance.MatchApplicationTheme,
            MemoryCacheExpirationMinutes = 30,
            MaxDiskCacheSizeMb = 1024,
            DiskCacheRetentionDays = 60,
            AutomaticCacheCleanupEnabled = false,
            CacheCleanupIntervalMinutes = 120,
            StartupCacheCleanupEnabled = false
        };

        using (var writer = new SettingsService(scope.ContextFactory, TimeProvider.System, NullLogger<SettingsService>.Instance))
        {
            await writer.SaveAsync(custom);
        }

        using var reader = new SettingsService(scope.ContextFactory, TimeProvider.System, NullLogger<SettingsService>.Instance);
        var reloaded = await reader.LoadAsync();

        Assert.Equal(custom, reloaded);
    }

    [Theory]
    [InlineData(ThemePreference.Light, false, EffectiveTheme.Light)]
    [InlineData(ThemePreference.Light, true, EffectiveTheme.Light)]
    [InlineData(ThemePreference.Dark, false, EffectiveTheme.Dark)]
    [InlineData(ThemePreference.Dark, true, EffectiveTheme.Dark)]
    [InlineData(ThemePreference.System, false, EffectiveTheme.Light)]
    [InlineData(ThemePreference.System, true, EffectiveTheme.Dark)]
    public void ThemeResolver_ResolvesExpectedEffectiveTheme(
        ThemePreference preference,
        bool systemPrefersDark,
        EffectiveTheme expected)
    {
        Assert.Equal(expected, ThemeResolver.Resolve(preference, systemPrefersDark));
    }

    [Fact]
    public void ThemeResolver_SingleClickToggleSwitchesToExplicitOppositePreference()
    {
        Assert.Equal(ThemePreference.Dark, ThemeResolver.GetToggledPreference(EffectiveTheme.Light));
        Assert.Equal(ThemePreference.Light, ThemeResolver.GetToggledPreference(EffectiveTheme.Dark));
    }

    [Fact]
    public void RepeatableCacheDirectoryInitialization_CreatesAllSixCacheSubdirectories()
    {
        using var scope = new IsolatedStorageScope();
        var initializer = new ApplicationDirectoryInitializer(scope.Paths, NullLogger<ApplicationDirectoryInitializer>.Instance);

        var first = initializer.EnsureDirectories();
        var second = initializer.EnsureDirectories();

        Assert.Equal(14, first.CreatedDirectories.Count);
        Assert.Empty(second.CreatedDirectories);
        Assert.Equal(14, second.ExistingDirectories.Count);
        Assert.True(Directory.Exists(scope.Paths.ProfilesDirectory));
        Assert.True(Directory.Exists(scope.Paths.CacheDocumentsDirectory));
        Assert.True(Directory.Exists(scope.Paths.CacheThumbnailsDirectory));
        Assert.True(Directory.Exists(scope.Paths.CacheDiagramsDirectory));
        Assert.True(Directory.Exists(scope.Paths.CachePreviewsDirectory));
        Assert.True(Directory.Exists(scope.Paths.CacheTemporaryDirectory));
        Assert.True(Directory.Exists(scope.Paths.CacheWebView2Directory));
    }
}
