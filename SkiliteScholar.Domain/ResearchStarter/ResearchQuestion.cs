namespace SkiliteScholar.Domain.ResearchStarter;

/// <summary>
/// A persistent, ordered research question that may optionally reference zero, one or multiple
/// research objectives via <see cref="RelatedObjectiveIdsCsv"/>.
/// </summary>
public class ResearchQuestion
{
    public const int MaxQuestionLength = 500;

    public Guid Id { get; set; }

    public Guid ResearchStarterId { get; set; }

    public string QuestionText { get; set; } = string.Empty;

    public int DisplayOrder { get; set; }

    /// <summary>Comma-separated GUIDs of related <see cref="ResearchObjective"/> records.</summary>
    public string? RelatedObjectiveIdsCsv { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    public ResearchStarter? ResearchStarter { get; set; }

    public IReadOnlyList<Guid> GetRelatedObjectiveIds()
    {
        if (string.IsNullOrWhiteSpace(RelatedObjectiveIdsCsv))
        {
            return [];
        }

        return RelatedObjectiveIdsCsv
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => Guid.TryParse(s, out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList();
    }

    public void SetRelatedObjectiveIds(IEnumerable<Guid>? ids)
    {
        if (ids is null)
        {
            RelatedObjectiveIdsCsv = null;
            return;
        }

        var valid = ids.Where(id => id != Guid.Empty).Distinct().Select(id => id.ToString("N")).ToList();
        RelatedObjectiveIdsCsv = valid.Count == 0 ? null : string.Join(',', valid);
    }
}
