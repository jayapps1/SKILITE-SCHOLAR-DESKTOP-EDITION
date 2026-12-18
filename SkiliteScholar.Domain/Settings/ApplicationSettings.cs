namespace SkiliteScholar.Domain.Settings;

/// <summary>
/// Local, single-researcher application preferences.
/// </summary>
/// <remarks>
/// Exactly one row exists (identified by <see cref="SingletonId"/>). This entity never stores
/// credentials, API keys or document content; those concerns belong to dedicated secure stores
/// introduced in later phases.
/// </remarks>
public class ApplicationSettings
{
    public const int SingletonId = 1;

    public const string DefaultInterfaceFontFamily = "Segoe UI";
    public const string DefaultDocumentFontFamily = "Times New Roman";
    public const double DefaultDocumentFontSize = 12;
    public const double DefaultDocumentLineSpacing = 1.5;

    public const double MinDocumentFontSize = 8;
    public const double MaxDocumentFontSize = 28;
    public const double MinDocumentLineSpacing = 1.0;
    public const double MaxDocumentLineSpacing = 3.0;
    public const int MaxFontFamilyLength = 100;

    // Cache & performance defaults and bounds
    public const int DefaultMemoryCacheExpirationMinutes = 15;
    public const int MinMemoryCacheExpirationMinutes = 1;
    public const int MaxMemoryCacheExpirationMinutes = 240;

    public const int DefaultMaxDiskCacheSizeMb = 500;
    public const int MinMaxDiskCacheSizeMb = 50;
    public const int MaxMaxDiskCacheSizeMb = 10240;

    public const int DefaultDiskCacheRetentionDays = 30;
    public const int MinDiskCacheRetentionDays = 1;
    public const int MaxDiskCacheRetentionDays = 365;

    public const bool DefaultAutomaticCacheCleanupEnabled = true;

    public const int DefaultCacheCleanupIntervalMinutes = 60;
    public const int MinCacheCleanupIntervalMinutes = 5;
    public const int MaxCacheCleanupIntervalMinutes = 1440;

    public const bool DefaultStartupCacheCleanupEnabled = true;

    public int Id { get; set; } = SingletonId;

    public ThemePreference Theme { get; set; } = ThemePreference.System;

    public string InterfaceFontFamily { get; set; } = DefaultInterfaceFontFamily;

    public InterfaceTextSize InterfaceTextSize { get; set; } = InterfaceTextSize.Standard;

    /// <summary>Default font for research documents written and exported in later phases.</summary>
    public string DocumentFontFamily { get; set; } = DefaultDocumentFontFamily;

    /// <summary>Default document font size, in points.</summary>
    public double DocumentFontSize { get; set; } = DefaultDocumentFontSize;

    public double DocumentLineSpacing { get; set; } = DefaultDocumentLineSpacing;

    public DocumentPaperAppearance DocumentPaperAppearance { get; set; } = DocumentPaperAppearance.LightPaper;

    public bool IsSidebarCollapsed { get; set; }

    public int MemoryCacheExpirationMinutes { get; set; } = DefaultMemoryCacheExpirationMinutes;

    public int MaxDiskCacheSizeMb { get; set; } = DefaultMaxDiskCacheSizeMb;

    public int DiskCacheRetentionDays { get; set; } = DefaultDiskCacheRetentionDays;

    public bool AutomaticCacheCleanupEnabled { get; set; } = DefaultAutomaticCacheCleanupEnabled;

    public int CacheCleanupIntervalMinutes { get; set; } = DefaultCacheCleanupIntervalMinutes;

    public bool StartupCacheCleanupEnabled { get; set; } = DefaultStartupCacheCleanupEnabled;

    public DateTime? LastCacheCleanupUtc { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    /// <summary>
    /// Creates a settings instance populated with the application defaults.
    /// </summary>
    public static ApplicationSettings CreateDefault(DateTime utcNow) => new()
    {
        Id = SingletonId,
        CreatedUtc = utcNow,
        UpdatedUtc = utcNow
    };

    /// <summary>
    /// Restores every preference to its default value while keeping identity and creation time.
    /// </summary>
    public void RestoreDefaults(DateTime utcNow)
    {
        Theme = ThemePreference.System;
        InterfaceFontFamily = DefaultInterfaceFontFamily;
        InterfaceTextSize = InterfaceTextSize.Standard;
        DocumentFontFamily = DefaultDocumentFontFamily;
        DocumentFontSize = DefaultDocumentFontSize;
        DocumentLineSpacing = DefaultDocumentLineSpacing;
        DocumentPaperAppearance = DocumentPaperAppearance.LightPaper;
        IsSidebarCollapsed = false;
        MemoryCacheExpirationMinutes = DefaultMemoryCacheExpirationMinutes;
        MaxDiskCacheSizeMb = DefaultMaxDiskCacheSizeMb;
        DiskCacheRetentionDays = DefaultDiskCacheRetentionDays;
        AutomaticCacheCleanupEnabled = DefaultAutomaticCacheCleanupEnabled;
        CacheCleanupIntervalMinutes = DefaultCacheCleanupIntervalMinutes;
        StartupCacheCleanupEnabled = DefaultStartupCacheCleanupEnabled;
        UpdatedUtc = utcNow;
    }
}
