namespace SkiliteScholar.Application.Settings;

/// <summary>
/// Loads, validates and persists local application preferences.
/// </summary>
public interface ISettingsService
{
    /// <summary>The most recently loaded or saved preferences.</summary>
    UserPreferences Current { get; }

    /// <summary>UTC timestamp of the last successful cache cleanup, if any.</summary>
    DateTime? LastCacheCleanupUtc { get; }

    /// <summary>Raised after preferences have been saved or restored.</summary>
    event EventHandler<UserPreferences>? PreferencesChanged;

    /// <summary>Loads preferences from storage, creating the default record if none exists.</summary>
    Task<UserPreferences> LoadAsync(CancellationToken cancellationToken = default);

    /// <exception cref="SettingsValidationException">The preferences are invalid.</exception>
    Task<UserPreferences> SaveAsync(UserPreferences preferences, CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically applies <paramref name="update"/> to the latest stored preferences and saves the result,
    /// so concurrent edits from different parts of the UI never overwrite each other.
    /// </summary>
    /// <exception cref="SettingsValidationException">The resulting preferences are invalid.</exception>
    Task<UserPreferences> UpdateAsync(Func<UserPreferences, UserPreferences> update, CancellationToken cancellationToken = default);

    Task<UserPreferences> RestoreDefaultsAsync(CancellationToken cancellationToken = default);

    /// <summary>Records the UTC timestamp of the last successful cache cleanup without altering user preferences.</summary>
    Task RecordCacheCleanupAsync(DateTime completedUtc, CancellationToken cancellationToken = default);
}
