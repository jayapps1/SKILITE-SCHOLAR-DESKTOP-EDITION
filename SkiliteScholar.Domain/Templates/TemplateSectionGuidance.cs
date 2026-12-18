using SkiliteScholar.Domain.ResearchStarter;

namespace SkiliteScholar.Domain.Templates;

/// <summary>
/// Section-specific generation configuration prepared as structured data for future AI writing.
/// Null overrides inherit workspace-level <see cref="ResearchWritingPreferences"/>.
/// </summary>
public class TemplateSectionGuidance
{
    public string? Purpose { get; set; }

    public string? Description { get; set; }

    public string? RequiredTopics { get; set; }

    public string? IncludeInformation { get; set; }

    public string? AvoidInformation { get; set; }

    public int? TargetWordCount { get; set; }

    public int? MinWordCount { get; set; }

    public int? MaxWordCount { get; set; }

    public WritingStylePreference? WritingStyleOverride { get; set; }

    public ExplanationDepthPreference? ExplanationDepthOverride { get; set; }

    public bool RequireCitations { get; set; }

    public bool RequireAcademicSources { get; set; }

    public bool RequireProjectEvidence { get; set; }

    public bool IncludeResearchStarterContext { get; set; } = true;

    public string? DiagramOrTableExpectations { get; set; }

    public string? AdditionalInstructions { get; set; }

    public string? LinkedObjectiveIdsCsv { get; set; }

    public string? LinkedQuestionIdsCsv { get; set; }

    public IReadOnlyList<Guid> GetLinkedObjectiveIds() => ParseGuids(LinkedObjectiveIdsCsv);

    public IReadOnlyList<Guid> GetLinkedQuestionIds() => ParseGuids(LinkedQuestionIdsCsv);

    public void SetLinkedObjectiveIds(IEnumerable<Guid>? ids) => LinkedObjectiveIdsCsv = FormatGuids(ids);

    public void SetLinkedQuestionIds(IEnumerable<Guid>? ids) => LinkedQuestionIdsCsv = FormatGuids(ids);

    private static IReadOnlyList<Guid> ParseGuids(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv)) return [];
        return csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => Guid.TryParse(s, out var g) ? g : Guid.Empty)
            .Where(g => g != Guid.Empty)
            .Distinct()
            .ToList();
    }

    private static string? FormatGuids(IEnumerable<Guid>? ids)
    {
        if (ids is null) return null;
        var valid = ids.Where(g => g != Guid.Empty).Distinct().Select(g => g.ToString("N")).ToList();
        return valid.Count == 0 ? null : string.Join(',', valid);
    }
}
