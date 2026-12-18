namespace SkiliteScholar.Domain.ResearchStarter;

/// <summary>
/// A persistent, ordered research objective prepared for downstream links to questions,
/// methodology, system requirements, implementation evidence, tests and conclusions.
/// </summary>
public class ResearchObjective
{
    public const int MaxStatementLength = 500;
    public const int MaxCategoryLength = 80;

    public Guid Id { get; set; }

    public Guid ResearchStarterId { get; set; }

    public string Statement { get; set; } = string.Empty;

    public string? Category { get; set; }

    public int DisplayOrder { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    public ResearchStarter? ResearchStarter { get; set; }
}
