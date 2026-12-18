namespace SkiliteScholar.Domain.Templates;

public class ResearchTemplateSection
{
    public const int MaxTitleLength = 200;
    public const int MaxNestingDepth = 4;

    public Guid Id { get; set; }

    public Guid ResearchTemplateId { get; set; }

    public Guid? ParentSectionId { get; set; }

    public string Title { get; set; } = string.Empty;

    public SectionClassification Classification { get; set; } = SectionClassification.Custom;

    public int DisplayOrder { get; set; }

    public int NestingLevel { get; set; }

    public bool IsOptional { get; set; }

    public bool IsNumbered { get; set; } = true;

    public string? CustomNumberingPrefix { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    public TemplateSectionGuidance Guidance { get; set; } = new();

    public ResearchTemplate? Template { get; set; }

    public ICollection<SectionCustomField> CustomFields { get; set; } = [];
}

public class TemplateRevision
{
    public Guid Id { get; set; }

    public Guid ResearchTemplateId { get; set; }

    public int RevisionNumber { get; set; }

    public string Summary { get; set; } = string.Empty;

    public int SectionCount { get; set; }

    public DateTime CreatedUtc { get; set; }

    public ResearchTemplate? Template { get; set; }
}
