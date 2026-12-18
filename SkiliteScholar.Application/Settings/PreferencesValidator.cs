using SkiliteScholar.Domain.Settings;

namespace SkiliteScholar.Application.Settings;

/// <summary>
/// Validates <see cref="UserPreferences"/> before they are persisted.
/// </summary>
public static class PreferencesValidator
{
    public static SettingsValidationResult Validate(UserPreferences? preferences)
    {
        if (preferences is null)
        {
            return new SettingsValidationResult(["Preferences are required."]);
        }

        var errors = new List<string>();

        if (!Enum.IsDefined(preferences.Theme))
        {
            errors.Add("The selected theme is not supported.");
        }

        if (!Enum.IsDefined(preferences.InterfaceTextSize))
        {
            errors.Add("The selected interface text size is not supported.");
        }

        ValidateFontFamily(preferences.InterfaceFontFamily, "Interface font", errors);
        ValidateFontFamily(preferences.DocumentFontFamily, "Document font", errors);

        if (double.IsNaN(preferences.DocumentFontSize)
            || preferences.DocumentFontSize < ApplicationSettings.MinDocumentFontSize
            || preferences.DocumentFontSize > ApplicationSettings.MaxDocumentFontSize)
        {
            errors.Add($"Document font size must be between {ApplicationSettings.MinDocumentFontSize:0} and {ApplicationSettings.MaxDocumentFontSize:0} points.");
        }

        if (double.IsNaN(preferences.DocumentLineSpacing)
            || preferences.DocumentLineSpacing < ApplicationSettings.MinDocumentLineSpacing
            || preferences.DocumentLineSpacing > ApplicationSettings.MaxDocumentLineSpacing)
        {
            errors.Add($"Line spacing must be between {ApplicationSettings.MinDocumentLineSpacing:0.0} and {ApplicationSettings.MaxDocumentLineSpacing:0.0}.");
        }

        if (!Enum.IsDefined(preferences.DocumentPaperAppearance))
        {
            errors.Add("The selected document paper appearance is not supported.");
        }

        if (preferences.MemoryCacheExpirationMinutes < ApplicationSettings.MinMemoryCacheExpirationMinutes
            || preferences.MemoryCacheExpirationMinutes > ApplicationSettings.MaxMemoryCacheExpirationMinutes)
        {
            errors.Add($"Memory cache expiration must be between {ApplicationSettings.MinMemoryCacheExpirationMinutes} and {ApplicationSettings.MaxMemoryCacheExpirationMinutes} minutes.");
        }

        if (preferences.MaxDiskCacheSizeMb < ApplicationSettings.MinMaxDiskCacheSizeMb
            || preferences.MaxDiskCacheSizeMb > ApplicationSettings.MaxMaxDiskCacheSizeMb)
        {
            errors.Add($"Maximum disk cache size must be between {ApplicationSettings.MinMaxDiskCacheSizeMb} and {ApplicationSettings.MaxMaxDiskCacheSizeMb} MB.");
        }

        if (preferences.DiskCacheRetentionDays < ApplicationSettings.MinDiskCacheRetentionDays
            || preferences.DiskCacheRetentionDays > ApplicationSettings.MaxDiskCacheRetentionDays)
        {
            errors.Add($"Disk cache retention must be between {ApplicationSettings.MinDiskCacheRetentionDays} and {ApplicationSettings.MaxDiskCacheRetentionDays} days.");
        }

        if (preferences.CacheCleanupIntervalMinutes < ApplicationSettings.MinCacheCleanupIntervalMinutes
            || preferences.CacheCleanupIntervalMinutes > ApplicationSettings.MaxCacheCleanupIntervalMinutes)
        {
            errors.Add($"Cache cleanup interval must be between {ApplicationSettings.MinCacheCleanupIntervalMinutes} and {ApplicationSettings.MaxCacheCleanupIntervalMinutes} minutes.");
        }

        return new SettingsValidationResult(errors);
    }

    private static void ValidateFontFamily(string? value, string label, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            errors.Add($"{label} is required.");
            return;
        }

        if (value.Trim().Length > ApplicationSettings.MaxFontFamilyLength)
        {
            errors.Add($"{label} name must not exceed {ApplicationSettings.MaxFontFamilyLength} characters.");
        }

        if (value.Any(char.IsControl))
        {
            errors.Add($"{label} name contains invalid characters.");
        }
    }
}

public sealed class SettingsValidationResult(IReadOnlyList<string> errors)
{
    public IReadOnlyList<string> Errors { get; } = errors;

    public bool IsValid => Errors.Count == 0;
}

/// <summary>
/// Thrown when attempting to persist invalid preferences.
/// </summary>
public sealed class SettingsValidationException(IReadOnlyList<string> errors)
    : Exception("The preferences are invalid: " + string.Join(" ", errors))
{
    public IReadOnlyList<string> Errors { get; } = errors;
}
