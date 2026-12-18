using SkiliteScholar.Domain.ResearchStarter;

namespace SkiliteScholar.Domain.Templates;

/// <summary>
/// Section-scoped dynamic custom field, distinct from project-level Research Starter fields,
/// with optional mapping to an existing Research Starter field or structured property.
/// </summary>
public class SectionCustomField
{
    public const int MaxFieldsPerSection = 30;

    public Guid Id { get; set; }

    public Guid TemplateSectionId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string NormalizedName { get; set; } = string.Empty;

    public string? Description { get; set; }

    public CustomFieldType FieldType { get; set; } = CustomFieldType.SingleLineText;

    public string? SerializedValue { get; set; }

    public string? DefaultValue { get; set; }

    public bool IsRequired { get; set; }

    public bool IncludeInAiContext { get; set; } = true;

    public int DisplayOrder { get; set; }

    public CustomFieldStatus Status { get; set; } = CustomFieldStatus.Active;

    /// <summary>Optional mapping to a project-level <see cref="ResearchCustomField.Id"/>.</summary>
    public Guid? MappedStarterFieldId { get; set; }

    /// <summary>Optional mapping to a structured Research Starter property name (e.g. ProblemDescription, Scope).</summary>
    public string? MappedStarterPropertyName { get; set; }

    /// <summary>When false and mapped, the section inherits the Research Starter value; when true, uses local SerializedValue.</summary>
    public bool OverrideMappedValue { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    public ResearchTemplateSection? Section { get; set; }

    public ICollection<SectionCustomFieldOption> Options { get; set; } = [];
}

public class SectionCustomFieldOption
{
    public Guid Id { get; set; }

    public Guid SectionCustomFieldId { get; set; }

    public string Label { get; set; } = string.Empty;

    public int DisplayOrder { get; set; }

    public SectionCustomField? SectionCustomField { get; set; }
}
