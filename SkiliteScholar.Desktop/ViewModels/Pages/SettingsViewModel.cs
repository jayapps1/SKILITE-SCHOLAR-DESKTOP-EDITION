using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.About;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Abstractions.Platform;
using SkiliteScholar.Application.Abstractions.Storage;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Cloud;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.Settings;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Domain.Settings;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed record CategoryCacheUsageItem(string CategoryName, int FileCount, string SizeText);

/// <summary>
/// Settings page. Changes are validated and saved immediately, and theme/font changes apply live.
/// </summary>
public sealed partial class SettingsViewModel : PageViewModel
{
    private readonly ISettingsService _settingsService;
    private readonly IMemoryCacheService _memoryCacheService;
    private readonly IDiskCacheService _diskCacheService;
    private readonly ICacheCleanupService _cacheCleanupService;
    private readonly IAiProviderConfigurationService _aiConfigService;
    private readonly IAiModelCatalogService _aiModelCatalogService;
    private readonly IAiConnectionTestService _aiConnectionTestService;
    private readonly IAiUsageService _aiUsageService;
    private readonly ICloudConnectionService _cloudConnectionService;
    private readonly ICloudAccountService _cloudAccountService;
    private readonly ICloudEntitlementService _cloudEntitlementService;
    private readonly ICloudUsageService _cloudUsageService;
    private readonly ICloudBillingService _cloudBillingService;
    private readonly IDesktopWorkspaceSyncService _desktopSyncService;
    private readonly IGoogleOAuthService? _googleOAuthService;
    private readonly IJavaPlatformLinkService? _javaPlatformLinkService;
    private readonly IAiProviderProfileService? _aiProfileService;
    private readonly IAiProviderHealthService? _aiHealthService;
    private readonly IAiModelRoutingService? _aiRoutingService;
    private readonly IAiConfigurationChangeNotifier? _aiConfigChangeNotifier;
    private readonly INavigationService _navigationService;
    private readonly IFolderLauncher _folderLauncher;
    private readonly IDialogService _dialogService;
    private readonly INotificationService _notifications;
    private readonly IApplicationPaths _paths;
    private readonly ILogger<SettingsViewModel> _logger;
    private bool _isApplying;

    public SettingsViewModel(
        ISettingsService settingsService,
        IMemoryCacheService memoryCacheService,
        IDiskCacheService diskCacheService,
        ICacheCleanupService cacheCleanupService,
        IAiProviderConfigurationService aiConfigService,
        IAiModelCatalogService aiModelCatalogService,
        IAiConnectionTestService aiConnectionTestService,
        IAiUsageService aiUsageService,
        ICloudConnectionService cloudConnectionService,
        ICloudAccountService cloudAccountService,
        ICloudEntitlementService cloudEntitlementService,
        ICloudUsageService cloudUsageService,
        ICloudBillingService cloudBillingService,
        IDesktopWorkspaceSyncService desktopSyncService,
        INavigationService navigationService,
        IFolderLauncher folderLauncher,
        IDialogService dialogService,
        INotificationService notifications,
        IApplicationPaths paths,
        ApplicationInfo applicationInfo,
        ILogger<SettingsViewModel> logger,
        IGoogleOAuthService? googleOAuthService = null,
        IJavaPlatformLinkService? javaPlatformLinkService = null,
        IAiProviderProfileService? aiProfileService = null,
        IAiProviderHealthService? aiHealthService = null,
        IAiModelRoutingService? aiRoutingService = null,
        IAiConfigurationChangeNotifier? aiConfigChangeNotifier = null)
        : base(AppRoutes.Settings)
    {
        _googleOAuthService = googleOAuthService;
        _javaPlatformLinkService = javaPlatformLinkService;
        _aiProfileService = aiProfileService;
        _aiHealthService = aiHealthService;
        _aiRoutingService = aiRoutingService;
        _aiConfigChangeNotifier = aiConfigChangeNotifier;
        if (_aiConfigChangeNotifier is not null)
        {
            _aiConfigChangeNotifier.Changed += (_, _) => _ = LoadAiSettingsAndUsageAsync();
        }
        _settingsService = settingsService;
        _memoryCacheService = memoryCacheService;
        _diskCacheService = diskCacheService;
        _cacheCleanupService = cacheCleanupService;
        _aiConfigService = aiConfigService;
        _aiModelCatalogService = aiModelCatalogService;
        _aiConnectionTestService = aiConnectionTestService;
        _aiUsageService = aiUsageService;
        _cloudConnectionService = cloudConnectionService;
        _cloudAccountService = cloudAccountService;
        _cloudEntitlementService = cloudEntitlementService;
        _cloudUsageService = cloudUsageService;
        _cloudBillingService = cloudBillingService;
        _desktopSyncService = desktopSyncService;
        _navigationService = navigationService;
        _folderLauncher = folderLauncher;
        _dialogService = dialogService;
        _notifications = notifications;
        _paths = paths;
        _logger = logger;
        ApplicationInfo = applicationInfo;

        InterfaceFonts = [.. FontCatalog.InterfaceFonts];
        DocumentFonts = [.. FontCatalog.DocumentFonts];
        DocumentFontSizes = [.. FontCatalog.DocumentFontSizes];
        LineSpacings = [.. FontCatalog.DocumentLineSpacings];

        MaxCacheSizeOptionsMb = [100, 250, 500, 1024, 2048, 4096];
        RetentionDayOptions = [7, 14, 30, 60, 90, 180];
        MemoryExpirationMinuteOptions = [5, 10, 15, 30, 60, 120];
        CleanupIntervalMinuteOptions = [15, 30, 60, 120, 240];

        ApplyToProperties(settingsService.Current);
        InitializeAiDefaults();
    }

    public ApplicationInfo ApplicationInfo { get; }

    public List<string> InterfaceFonts { get; }

    public List<string> DocumentFonts { get; }

    public List<double> DocumentFontSizes { get; }

    public List<double> LineSpacings { get; }

    public List<int> MaxCacheSizeOptionsMb { get; }

    public List<int> RetentionDayOptions { get; }

    public List<int> MemoryExpirationMinuteOptions { get; }

    public List<int> CleanupIntervalMinuteOptions { get; }

    public ObservableCollection<CategoryCacheUsageItem> CategoryUsages { get; } = [];

    public string DataDirectory => _paths.RootDirectory;

    public string DatabaseFile => _paths.DatabaseFilePath;

    public string CacheDirectory => _paths.CacheDirectory;

    public string LogsDirectory => _paths.LogsDirectory;

    [ObservableProperty]
    public partial ThemePreference SelectedTheme { get; set; }

    [ObservableProperty]
    public partial string InterfaceFontFamily { get; set; } = ApplicationSettings.DefaultInterfaceFontFamily;

    [ObservableProperty]
    public partial InterfaceTextSize InterfaceTextSize { get; set; }

    [ObservableProperty]
    public partial string DocumentFontFamily { get; set; } = ApplicationSettings.DefaultDocumentFontFamily;

    [ObservableProperty]
    public partial double DocumentFontSize { get; set; }

    [ObservableProperty]
    public partial double DocumentLineSpacing { get; set; }

    [ObservableProperty]
    public partial DocumentPaperAppearance DocumentPaperAppearance { get; set; }

    // Cache & performance preferences
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MaxDiskCacheSizeText), nameof(CacheUsagePercent))]
    public partial int MaxDiskCacheSizeMb { get; set; } = ApplicationSettings.DefaultMaxDiskCacheSizeMb;

    [ObservableProperty]
    public partial int DiskCacheRetentionDays { get; set; } = ApplicationSettings.DefaultDiskCacheRetentionDays;

    [ObservableProperty]
    public partial int MemoryCacheExpirationMinutes { get; set; } = ApplicationSettings.DefaultMemoryCacheExpirationMinutes;

    [ObservableProperty]
    public partial bool AutomaticCacheCleanupEnabled { get; set; } = ApplicationSettings.DefaultAutomaticCacheCleanupEnabled;

    [ObservableProperty]
    public partial int CacheCleanupIntervalMinutes { get; set; } = ApplicationSettings.DefaultCacheCleanupIntervalMinutes;

    [ObservableProperty]
    public partial bool StartupCacheCleanupEnabled { get; set; } = ApplicationSettings.DefaultStartupCacheCleanupEnabled;

    // Live measured cache statistics
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TotalDiskCacheSizeText), nameof(CacheUsagePercent))]
    public partial long TotalDiskCacheBytes { get; set; }

    [ObservableProperty]
    public partial int TotalDiskCacheFiles { get; set; }

    [ObservableProperty]
    public partial string WebView2CacheSizeText { get; set; } = "0 bytes";

    [ObservableProperty]
    public partial long MemoryCacheEntryCount { get; set; }

    [ObservableProperty]
    public partial long MemoryCacheHitCount { get; set; }

    [ObservableProperty]
    public partial long MemoryCacheMissCount { get; set; }

    [ObservableProperty]
    public partial string LastCleanupText { get; set; } = "Never";

    [ObservableProperty]
    public partial bool IsCacheBusy { get; set; }

    [ObservableProperty]
    public partial string SaveStatus { get; set; } = "Changes are saved automatically.";

    public string TotalDiskCacheSizeText => DashboardViewModel.FormatBytes(TotalDiskCacheBytes);

    public string MaxDiskCacheSizeText => $"{MaxDiskCacheSizeMb:N0} MB";

    public double CacheUsagePercent
    {
        get
        {
            var maxBytes = Math.Max(1L, MaxDiskCacheSizeMb) * 1024.0 * 1024.0;
            return Math.Clamp((TotalDiskCacheBytes / maxBytes) * 100.0, 0.0, 100.0);
        }
    }

    partial void OnSelectedThemeChanged(ThemePreference value) => QueueSave();

    partial void OnInterfaceFontFamilyChanged(string value) => QueueSave();

    partial void OnInterfaceTextSizeChanged(InterfaceTextSize value) => QueueSave();

    partial void OnDocumentFontFamilyChanged(string value) => QueueSave();

    partial void OnDocumentFontSizeChanged(double value) => QueueSave();

    partial void OnDocumentLineSpacingChanged(double value) => QueueSave();

    partial void OnDocumentPaperAppearanceChanged(DocumentPaperAppearance value) => QueueSave();

    partial void OnMaxDiskCacheSizeMbChanged(int value) => QueueSave();

    partial void OnDiskCacheRetentionDaysChanged(int value) => QueueSave();

    partial void OnMemoryCacheExpirationMinutesChanged(int value) => QueueSave();

    partial void OnAutomaticCacheCleanupEnabledChanged(bool value) => QueueSave();

    partial void OnCacheCleanupIntervalMinutesChanged(int value) => QueueSave();

    partial void OnStartupCacheCleanupEnabledChanged(bool value) => QueueSave();

    protected override async Task OnNavigatedToAsync()
    {
        _settingsService.PreferencesChanged += OnPreferencesChanged;
        _cacheCleanupService.CleanupCompleted += OnCleanupCompleted;
        ApplyToProperties(_settingsService.Current);
        await RefreshCacheStatsAsync();
        await LoadAiSettingsAndUsageAsync();
        await LoadCloudStateAsync();
        await LoadBillingDashboardAsync();
        await LoadCloudStorageDashboardAsync();
        await LoadGoogleIntegrationStateAsync();
    }

    public override void OnNavigatedFrom()
    {
        _googleSettingsCts?.Cancel();
        _settingsService.PreferencesChanged -= OnPreferencesChanged;
        _cacheCleanupService.CleanupCompleted -= OnCleanupCompleted;
        ClearPendingApiKeyInput();
        ClearPendingCloudInputs();
    }

    [RelayCommand]
    private void OpenPlansBilling() => _navigationService.NavigateTo(AppRoutes.PlansBilling);

    [RelayCommand]
    private void OpenAiProviders() => _navigationService.NavigateTo(AppRoutes.AiProviders);

    [RelayCommand]
    private void OpenDataFolder() => OpenFolder(_paths.RootDirectory);

    [RelayCommand]
    private void OpenCacheFolder() => OpenFolder(_paths.CacheDirectory);

    [RelayCommand]
    private void OpenLogsFolder() => OpenFolder(_paths.LogsDirectory);

    [RelayCommand]
    private async Task RefreshCacheStatsAsync()
    {
        if (IsCacheBusy)
        {
            return;
        }

        IsCacheBusy = true;
        try
        {
            var diskStats = await _diskCacheService.GetStatisticsAsync();
            var memStats = _memoryCacheService.GetStatistics();

            TotalDiskCacheBytes = diskStats.TotalBytes;
            TotalDiskCacheFiles = diskStats.TotalFiles;
            WebView2CacheSizeText = DashboardViewModel.FormatBytes(diskStats.WebView2Bytes);

            CategoryUsages.Clear();
            foreach (var usage in diskStats.ByCategory)
            {
                CategoryUsages.Add(new CategoryCacheUsageItem(
                    usage.Category.ToString(),
                    usage.FileCount,
                    DashboardViewModel.FormatBytes(usage.TotalBytes)));
            }

            MemoryCacheEntryCount = memStats.EntryCount;
            MemoryCacheHitCount = memStats.HitCount;
            MemoryCacheMissCount = memStats.MissCount;

            UpdateLastCleanupText();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Unable to refresh cache statistics");
            _notifications.ShowWarning("Cache statistics", "Could not read all cache statistics. Some files may be in use.");
        }
        finally
        {
            IsCacheBusy = false;
        }
    }

    [RelayCommand]
    private Task ClearExpiredCacheAsync() =>
        RunDiskCleanupAsync(CacheCleanupReason.ManualExpired, "Clearing expired cache…", "Expired cache cleared");

    [RelayCommand]
    private Task ClearTemporaryCacheAsync() =>
        RunDiskCleanupAsync(CacheCleanupReason.ManualTemporary, "Clearing temporary cache…", "Temporary cache cleared");

    [RelayCommand]
    private async Task ClearMemoryCacheAsync()
    {
        _memoryCacheService.Clear();
        await RefreshCacheStatsAsync();
        _notifications.ShowSuccess("Memory cache cleared", "All in-memory cached entries have been removed.");
    }

    [RelayCommand]
    private async Task ClearAllCacheAsync()
    {
        var confirmed = await _dialogService.ConfirmAsync(
            "Clear all application-managed cache?",
            "This removes cached documents, thumbnails, diagram renders, previews and temporary files. Your workspaces, databases, sources, backups and WebView2 data are not affected.",
            "Clear cache",
            isDestructive: true);

        if (!confirmed)
        {
            return;
        }

        await RunDiskCleanupAsync(CacheCleanupReason.ManualAll, "Clearing application-managed cache…", "Cache cleared");
    }

    [RelayCommand]
    private async Task RestoreDefaultsAsync()
    {
        var confirmed = await _dialogService.ConfirmAsync(
            "Restore default preferences?",
            "Theme, typography and cache preferences will return to their defaults. Your research data is not affected.",
            "Restore defaults");

        if (!confirmed)
        {
            return;
        }

        var restored = await RunBusyAsync(
            () => _settingsService.RestoreDefaultsAsync(),
            "Restoring default preferences…",
            "Default preferences could not be restored. Check the log file for details.",
            _logger);

        if (restored)
        {
            ApplyToProperties(_settingsService.Current);
            SaveStatus = "Default preferences restored.";
            _notifications.ShowSuccess("Preferences restored", "Default preferences have been applied.");
        }
    }

    private async Task RunDiskCleanupAsync(CacheCleanupReason reason, string busyMessage, string successTitle)
    {
        CacheCleanupResult? result = null;
        IsCacheBusy = true;
        try
        {
            var ok = await RunBusyAsync(
                async () => result = await _cacheCleanupService.RunCleanupAsync(reason),
                busyMessage,
                "Cache cleanup could not be completed. Check the log file for details.",
                _logger);

            if (!ok || result is null)
            {
                return;
            }

            if (result.WasSkippedBecauseBusy)
            {
                _notifications.ShowWarning("Cleanup already in progress", "Another cache cleanup operation is currently running. Please wait a moment and try again.");
                return;
            }

            var summary = BuildCleanupSummary(result);
            if (result.FilesSkipped > 0)
            {
                _notifications.ShowWarning(successTitle, summary);
            }
            else
            {
                _notifications.ShowSuccess(successTitle, summary);
            }
        }
        finally
        {
            IsCacheBusy = false;
        }

        await RefreshCacheStatsAsync();
    }

    private static string BuildCleanupSummary(CacheCleanupResult result)
    {
        var reclaimed = DashboardViewModel.FormatBytes(result.BytesReclaimed);
        var baseText = $"Removed {result.FilesRemoved:N0} file(s) and reclaimed {reclaimed}.";
        return result.FilesSkipped > 0
            ? $"{baseText} Skipped {result.FilesSkipped:N0} locked or inaccessible file(s)."
            : baseText;
    }

    private void UpdateLastCleanupText()
    {
        LastCleanupText = _cacheCleanupService.LastCleanupUtc is { } utc
            ? utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture)
            : "Never";
    }

    private void OpenFolder(string path)
    {
        if (!_folderLauncher.TryOpenFolder(path, out var error))
        {
            _notifications.ShowError("Unable to open folder", error ?? string.Empty);
        }
    }

    private void OnPreferencesChanged(object? sender, UserPreferences preferences)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        dispatcher?.BeginInvoke(() => ApplyToProperties(preferences));
    }

    private void OnCleanupCompleted(object? sender, CacheCleanupResult e)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        dispatcher?.BeginInvoke(async () =>
        {
            UpdateLastCleanupText();
            if (!IsCacheBusy)
            {
                await RefreshCacheStatsAsync();
            }
        });
    }

    private void ApplyToProperties(UserPreferences preferences)
    {
        _isApplying = true;
        try
        {
            EnsureOption(InterfaceFonts, preferences.InterfaceFontFamily);
            EnsureOption(DocumentFonts, preferences.DocumentFontFamily);
            EnsureOption(DocumentFontSizes, preferences.DocumentFontSize);
            EnsureOption(LineSpacings, preferences.DocumentLineSpacing);
            EnsureOption(MaxCacheSizeOptionsMb, preferences.MaxDiskCacheSizeMb);
            EnsureOption(RetentionDayOptions, preferences.DiskCacheRetentionDays);
            EnsureOption(MemoryExpirationMinuteOptions, preferences.MemoryCacheExpirationMinutes);
            EnsureOption(CleanupIntervalMinuteOptions, preferences.CacheCleanupIntervalMinutes);

            SelectedTheme = preferences.Theme;
            InterfaceFontFamily = preferences.InterfaceFontFamily;
            InterfaceTextSize = preferences.InterfaceTextSize;
            DocumentFontFamily = preferences.DocumentFontFamily;
            DocumentFontSize = preferences.DocumentFontSize;
            DocumentLineSpacing = preferences.DocumentLineSpacing;
            DocumentPaperAppearance = preferences.DocumentPaperAppearance;

            MaxDiskCacheSizeMb = preferences.MaxDiskCacheSizeMb;
            DiskCacheRetentionDays = preferences.DiskCacheRetentionDays;
            MemoryCacheExpirationMinutes = preferences.MemoryCacheExpirationMinutes;
            AutomaticCacheCleanupEnabled = preferences.AutomaticCacheCleanupEnabled;
            CacheCleanupIntervalMinutes = preferences.CacheCleanupIntervalMinutes;
            StartupCacheCleanupEnabled = preferences.StartupCacheCleanupEnabled;
        }
        finally
        {
            _isApplying = false;
        }
    }

    private static void EnsureOption<T>(List<T> options, T value)
    {
        if (!options.Contains(value))
        {
            options.Add(value);
        }
    }

    private async void QueueSave()
    {
        if (_isApplying)
        {
            return;
        }

        var theme = SelectedTheme;
        var interfaceFont = InterfaceFontFamily;
        var textSize = InterfaceTextSize;
        var documentFont = DocumentFontFamily;
        var documentSize = DocumentFontSize;
        var lineSpacing = DocumentLineSpacing;
        var paperAppearance = DocumentPaperAppearance;
        var maxDiskMb = MaxDiskCacheSizeMb;
        var retentionDays = DiskCacheRetentionDays;
        var memExpMin = MemoryCacheExpirationMinutes;
        var autoCleanup = AutomaticCacheCleanupEnabled;
        var cleanupInterval = CacheCleanupIntervalMinutes;
        var startupCleanup = StartupCacheCleanupEnabled;

        SaveStatus = "Saving…";
        try
        {
            await _settingsService.UpdateAsync(current => current with
            {
                Theme = theme,
                InterfaceFontFamily = interfaceFont,
                InterfaceTextSize = textSize,
                DocumentFontFamily = documentFont,
                DocumentFontSize = documentSize,
                DocumentLineSpacing = lineSpacing,
                DocumentPaperAppearance = paperAppearance,
                MaxDiskCacheSizeMb = maxDiskMb,
                DiskCacheRetentionDays = retentionDays,
                MemoryCacheExpirationMinutes = memExpMin,
                AutomaticCacheCleanupEnabled = autoCleanup,
                CacheCleanupIntervalMinutes = cleanupInterval,
                StartupCacheCleanupEnabled = startupCleanup
            });
            SaveStatus = "All changes saved.";
        }
        catch (SettingsValidationException ex)
        {
            SaveStatus = "Some preferences are invalid and were not saved.";
            _notifications.ShowWarning("Preferences not saved", string.Join(" ", ex.Errors));
            ApplyToProperties(_settingsService.Current);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to save preferences");
            SaveStatus = "Preferences could not be saved.";
            _notifications.ShowError("Preferences not saved", "Your preferences could not be saved. Check the log file for details.");
        }
    }
}
