namespace SkiliteScholar.Domain.Settings;

/// <summary>
/// The colour theme requested by the researcher.
/// </summary>
public enum ThemePreference
{
    /// <summary>Follow the Windows "app mode" (light or dark) setting.</summary>
    System = 0,

    /// <summary>Always use the light theme.</summary>
    Light = 1,

    /// <summary>Always use the dark theme.</summary>
    Dark = 2
}
