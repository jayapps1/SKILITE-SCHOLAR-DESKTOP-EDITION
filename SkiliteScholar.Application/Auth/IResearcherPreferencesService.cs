using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Settings;

namespace SkiliteScholar.Application.Auth;

public sealed record ResearcherPreferenceSnapshot(
    ThemePreference Theme,
    string InterfaceFontFamily,
    InterfaceTextSize InterfaceTextSize,
    string DocumentFontFamily,
    double DocumentFontSize,
    double DocumentLineSpacing,
    DocumentPaperAppearance DocumentPaperAppearance,
    bool IsSidebarCollapsed,
    int InactivityLockMinutes)
{
    public static ResearcherPreferenceSnapshot Default { get; } = new(
        ThemePreference.System,
        ApplicationSettings.DefaultInterfaceFontFamily,
        InterfaceTextSize.Standard,
        ApplicationSettings.DefaultDocumentFontFamily,
        ApplicationSettings.DefaultDocumentFontSize,
        ApplicationSettings.DefaultDocumentLineSpacing,
        DocumentPaperAppearance.LightPaper,
        IsSidebarCollapsed: false,
        ResearcherPreferences.DefaultInactivityLockMinutes);
}

/// <summary>
/// Manages per-researcher appearance, typography and inactivity-lock preferences.
/// Enforces ownership against <see cref="ICurrentUserContext"/>.
/// </summary>
public interface IResearcherPreferencesService
{
    ResearcherPreferenceSnapshot Current { get; }

    Task<ResearcherPreferenceSnapshot> LoadForCurrentResearcherAsync(CancellationToken cancellationToken = default);

    Task<ResearcherPreferenceSnapshot> UpdateInactivityLockMinutesAsync(int minutes, CancellationToken cancellationToken = default);

    Task<ResearcherPreferenceSnapshot> SaveForCurrentResearcherAsync(ResearcherPreferenceSnapshot preferences, CancellationToken cancellationToken = default);

    void ResetToPreAuthentication();
}
