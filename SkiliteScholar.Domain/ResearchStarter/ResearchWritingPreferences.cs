namespace SkiliteScholar.Domain.ResearchStarter;

/// <summary>
/// Workspace-level writing and generation preferences prepared for future section-level overrides.
/// Defaults to natural academic writing.
/// </summary>
public class ResearchWritingPreferences
{
    public const int MaxLanguageLength = 60;
    public const int MaxInstructionsLength = 1000;

    public string PreferredLanguage { get; set; } = "English";

    public WritingStylePreference WritingStyle { get; set; } = WritingStylePreference.NaturalAcademic;

    public EnglishSpellingConvention SpellingConvention { get; set; } = EnglishSpellingConvention.British;

    public ExplanationDepthPreference ExplanationDepth { get; set; } = ExplanationDepthPreference.Balanced;

    public string? AdditionalInstructions { get; set; }

    public static ResearchWritingPreferences CreateDefault() => new();
}
