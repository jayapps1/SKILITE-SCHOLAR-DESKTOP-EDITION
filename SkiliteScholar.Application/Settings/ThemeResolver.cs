using SkiliteScholar.Domain.Settings;

namespace SkiliteScholar.Application.Settings;

/// <summary>
/// Resolved visual theme currently rendered by the application.
/// </summary>
public enum EffectiveTheme
{
    Light = 0,
    Dark = 1
}

/// <summary>
/// Pure theme selection and toggle logic shared by the desktop theme service and automated tests.
/// </summary>
public static class ThemeResolver
{
    /// <summary>
    /// Resolves a stored <see cref="ThemePreference"/> into a concrete <see cref="EffectiveTheme"/>.
    /// </summary>
    public static EffectiveTheme Resolve(ThemePreference preference, bool systemPrefersDark) => preference switch
    {
        ThemePreference.Light => EffectiveTheme.Light,
        ThemePreference.Dark => EffectiveTheme.Dark,
        _ => systemPrefersDark ? EffectiveTheme.Dark : EffectiveTheme.Light
    };

    /// <summary>
    /// Returns the explicit preference to persist when the user clicks the single-click toolbar toggle.
    /// Switching from Light selects explicit Dark; switching from Dark selects explicit Light.
    /// </summary>
    public static ThemePreference GetToggledPreference(EffectiveTheme currentEffectiveTheme) =>
        currentEffectiveTheme == EffectiveTheme.Dark ? ThemePreference.Light : ThemePreference.Dark;
}
