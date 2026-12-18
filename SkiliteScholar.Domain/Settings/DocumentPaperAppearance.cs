namespace SkiliteScholar.Domain.Settings;

/// <summary>
/// Independent paper appearance preference for the future Research Writer.
/// Exported academic documents always use standard document formatting regardless of UI theme.
/// </summary>
public enum DocumentPaperAppearance
{
    /// <summary>Always render the research editor page as crisp white academic paper.</summary>
    LightPaper = 0,

    /// <summary>Match the active application theme inside the editor surface.</summary>
    MatchApplicationTheme = 1
}
