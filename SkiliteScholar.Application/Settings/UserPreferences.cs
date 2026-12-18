using SkiliteScholar.Domain.Settings;

namespace SkiliteScholar.Application.Settings;

/// <summary>
/// Immutable snapshot of the researcher's application preferences.
/// </summary>
public sealed record UserPreferences(
    ThemePreference Theme,
    string InterfaceFontFamily,
    InterfaceTextSize InterfaceTextSize,
    string DocumentFontFamily,
    double DocumentFontSize,
    double DocumentLineSpacing,
    bool IsSidebarCollapsed,
    DocumentPaperAppearance DocumentPaperAppearance = DocumentPaperAppearance.LightPaper,
    int MemoryCacheExpirationMinutes = ApplicationSettings.DefaultMemoryCacheExpirationMinutes,
    int MaxDiskCacheSizeMb = ApplicationSettings.DefaultMaxDiskCacheSizeMb,
    int DiskCacheRetentionDays = ApplicationSettings.DefaultDiskCacheRetentionDays,
    bool AutomaticCacheCleanupEnabled = ApplicationSettings.DefaultAutomaticCacheCleanupEnabled,
    int CacheCleanupIntervalMinutes = ApplicationSettings.DefaultCacheCleanupIntervalMinutes,
    bool StartupCacheCleanupEnabled = ApplicationSettings.DefaultStartupCacheCleanupEnabled)
{
    public static UserPreferences Default { get; } = new(
        ThemePreference.System,
        ApplicationSettings.DefaultInterfaceFontFamily,
        InterfaceTextSize.Standard,
        ApplicationSettings.DefaultDocumentFontFamily,
        ApplicationSettings.DefaultDocumentFontSize,
        ApplicationSettings.DefaultDocumentLineSpacing,
        IsSidebarCollapsed: false,
        DocumentPaperAppearance.LightPaper,
        ApplicationSettings.DefaultMemoryCacheExpirationMinutes,
        ApplicationSettings.DefaultMaxDiskCacheSizeMb,
        ApplicationSettings.DefaultDiskCacheRetentionDays,
        ApplicationSettings.DefaultAutomaticCacheCleanupEnabled,
        ApplicationSettings.DefaultCacheCleanupIntervalMinutes,
        ApplicationSettings.DefaultStartupCacheCleanupEnabled);

    public static UserPreferences FromEntity(ApplicationSettings entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return new UserPreferences(
            entity.Theme,
            entity.InterfaceFontFamily,
            entity.InterfaceTextSize,
            entity.DocumentFontFamily,
            entity.DocumentFontSize,
            entity.DocumentLineSpacing,
            entity.IsSidebarCollapsed,
            entity.DocumentPaperAppearance,
            entity.MemoryCacheExpirationMinutes,
            entity.MaxDiskCacheSizeMb,
            entity.DiskCacheRetentionDays,
            entity.AutomaticCacheCleanupEnabled,
            entity.CacheCleanupIntervalMinutes,
            entity.StartupCacheCleanupEnabled);
    }

    public void ApplyTo(ApplicationSettings entity, DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(entity);
        entity.Theme = Theme;
        entity.InterfaceFontFamily = InterfaceFontFamily.Trim();
        entity.InterfaceTextSize = InterfaceTextSize;
        entity.DocumentFontFamily = DocumentFontFamily.Trim();
        entity.DocumentFontSize = DocumentFontSize;
        entity.DocumentLineSpacing = DocumentLineSpacing;
        entity.DocumentPaperAppearance = DocumentPaperAppearance;
        entity.IsSidebarCollapsed = IsSidebarCollapsed;
        entity.MemoryCacheExpirationMinutes = MemoryCacheExpirationMinutes;
        entity.MaxDiskCacheSizeMb = MaxDiskCacheSizeMb;
        entity.DiskCacheRetentionDays = DiskCacheRetentionDays;
        entity.AutomaticCacheCleanupEnabled = AutomaticCacheCleanupEnabled;
        entity.CacheCleanupIntervalMinutes = CacheCleanupIntervalMinutes;
        entity.StartupCacheCleanupEnabled = StartupCacheCleanupEnabled;
        entity.UpdatedUtc = utcNow;
    }
}
