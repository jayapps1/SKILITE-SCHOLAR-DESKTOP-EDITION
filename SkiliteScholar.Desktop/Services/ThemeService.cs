using System.Windows;
using System.Windows.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using SkiliteScholar.Application.Settings;
using SkiliteScholar.Domain.Settings;

namespace SkiliteScholar.Desktop.Services;

public enum AppTheme
{
    Light,
    Dark
}

/// <summary>
/// Applies the colour theme and interface font preferences to the application resources.
/// </summary>
public interface IThemeService
{
    AppTheme ActiveTheme { get; }

    EffectiveTheme EffectiveTheme { get; }

    ThemePreference Preference { get; }

    event EventHandler? ThemeChanged;

    /// <summary>Applies preferences immediately and starts tracking preference/system changes.</summary>
    void Initialize(UserPreferences preferences);

    void Apply(UserPreferences preferences);
}

public sealed class ThemeService : IThemeService, IDisposable
{
    private const string ThemeFolder = "Resources/Themes/";
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private static readonly IReadOnlyDictionary<string, double> BaseFontSizes = new Dictionary<string, double>
    {
        ["FontSize.Caption"] = 12,
        ["FontSize.Body"] = 14,
        ["FontSize.BodyLarge"] = 15,
        ["FontSize.Subtitle"] = 16,
        ["FontSize.Title"] = 20,
        ["FontSize.PageTitle"] = 24,
        ["FontSize.Display"] = 30
    };

    private readonly ISettingsService _settingsService;
    private readonly ILogger<ThemeService> _logger;
    private bool _initialized;

    public ThemeService(ISettingsService settingsService, ILogger<ThemeService> logger)
    {
        _settingsService = settingsService;
        _logger = logger;
    }

    public AppTheme ActiveTheme { get; private set; } = AppTheme.Light;

    public EffectiveTheme EffectiveTheme => ActiveTheme == AppTheme.Dark ? EffectiveTheme.Dark : EffectiveTheme.Light;

    public ThemePreference Preference { get; private set; } = ThemePreference.System;

    public event EventHandler? ThemeChanged;

    public void Initialize(UserPreferences preferences)
    {
        Apply(preferences);
        if (_initialized)
        {
            return;
        }

        _settingsService.PreferencesChanged += OnPreferencesChanged;
        SystemEvents.UserPreferenceChanged += OnSystemPreferenceChanged;
        _initialized = true;
    }

    public void Apply(UserPreferences preferences)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        Preference = preferences.Theme;
        ApplyTheme(ResolveTheme(preferences.Theme));
        ApplyFonts(preferences.InterfaceFontFamily, preferences.InterfaceTextSize);
    }

    public void Dispose()
    {
        if (_initialized)
        {
            _settingsService.PreferencesChanged -= OnPreferencesChanged;
            SystemEvents.UserPreferenceChanged -= OnSystemPreferenceChanged;
        }
    }

    private void OnPreferencesChanged(object? sender, UserPreferences preferences) =>
        RunOnUiThread(() => Apply(preferences));

    private void OnSystemPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category != UserPreferenceCategory.General || Preference != ThemePreference.System)
        {
            return;
        }

        RunOnUiThread(() => ApplyTheme(ResolveTheme(ThemePreference.System)));
    }

    private static void RunOnUiThread(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            return;
        }

        if (dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.BeginInvoke(action);
        }
    }

    private AppTheme ResolveTheme(ThemePreference preference)
    {
        var effective = ThemeResolver.Resolve(preference, DetectSystemPrefersDark());
        return effective == EffectiveTheme.Dark ? AppTheme.Dark : AppTheme.Light;
    }

    private bool DetectSystemPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            _logger.LogWarning(ex, "Unable to read the Windows theme preference; using the light theme");
            return false;
        }
    }

    private void ApplyTheme(AppTheme theme)
    {
        var resources = System.Windows.Application.Current.Resources;
        var dictionaries = resources.MergedDictionaries;
        var uri = new Uri($"pack://application:,,,/SkiliteScholar.Desktop;component/{ThemeFolder}{theme}.xaml", UriKind.Absolute);

        var existing = dictionaries.FirstOrDefault(d =>
            d.Source is not null && d.Source.OriginalString.Contains(ThemeFolder, StringComparison.OrdinalIgnoreCase));

        if (existing?.Source is not null
            && existing.Source.OriginalString.EndsWith($"/{theme}.xaml", StringComparison.OrdinalIgnoreCase))
        {
            ActiveTheme = theme;
            return;
        }

        var replacement = new ResourceDictionary { Source = uri };
        if (existing is null)
        {
            dictionaries.Insert(0, replacement);
        }
        else
        {
            dictionaries[dictionaries.IndexOf(existing)] = replacement;
        }

        ActiveTheme = theme;
        _logger.LogInformation("Applied {Theme} theme (preference: {Preference})", theme, Preference);
        ThemeChanged?.Invoke(this, EventArgs.Empty);
    }

    private static void ApplyFonts(string fontFamily, InterfaceTextSize textSize)
    {
        var resources = System.Windows.Application.Current.Resources;
        resources["Font.Ui"] = new FontFamily(string.IsNullOrWhiteSpace(fontFamily)
            ? ApplicationSettings.DefaultInterfaceFontFamily
            : $"{fontFamily}, {ApplicationSettings.DefaultInterfaceFontFamily}");

        var scale = textSize switch
        {
            InterfaceTextSize.Compact => 0.92,
            InterfaceTextSize.Large => 1.14,
            _ => 1.0
        };

        foreach (var (key, size) in BaseFontSizes)
        {
            resources[key] = Math.Round(size * scale, 1);
        }
    }
}
