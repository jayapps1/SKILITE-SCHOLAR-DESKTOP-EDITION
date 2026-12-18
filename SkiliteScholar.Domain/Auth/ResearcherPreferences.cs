using SkiliteScholar.Domain.Settings;

namespace SkiliteScholar.Domain.Auth;

/// <summary>
/// Researcher-specific appearance, typography and security lock preferences.
/// </summary>
public class ResearcherPreferences
{
    public const int DefaultInactivityLockMinutes = 15;
    public static readonly int[] AllowedInactivityLockMinutes = [0, 5, 10, 15, 30, 60];

    public Guid ResearcherId { get; set; }

    public ThemePreference Theme { get; set; } = ThemePreference.System;

    public string InterfaceFontFamily { get; set; } = ApplicationSettings.DefaultInterfaceFontFamily;

    public InterfaceTextSize InterfaceTextSize { get; set; } = InterfaceTextSize.Standard;

    public string DocumentFontFamily { get; set; } = ApplicationSettings.DefaultDocumentFontFamily;

    public double DocumentFontSize { get; set; } = ApplicationSettings.DefaultDocumentFontSize;

    public double DocumentLineSpacing { get; set; } = ApplicationSettings.DefaultDocumentLineSpacing;

    public DocumentPaperAppearance DocumentPaperAppearance { get; set; } = DocumentPaperAppearance.LightPaper;

    public bool IsSidebarCollapsed { get; set; }

    /// <summary>Minutes of inactivity before automatic lock (0 = Disabled).</summary>
    public int InactivityLockMinutes { get; set; } = DefaultInactivityLockMinutes;

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    public ResearcherAccount? Account { get; set; }

    public static ResearcherPreferences CreateDefault(Guid researcherId, DateTime utcNow) => new()
    {
        ResearcherId = researcherId,
        CreatedUtc = utcNow,
        UpdatedUtc = utcNow
    };
}
