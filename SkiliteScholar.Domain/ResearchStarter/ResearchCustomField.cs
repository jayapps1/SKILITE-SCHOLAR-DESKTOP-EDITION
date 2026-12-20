namespace SkiliteScholar.Domain.ResearchStarter;

/// <summary>
/// A user-defined dynamic project field belonging to a <see cref="ResearchStarter"/>.
/// Kept distinct from future section-specific template fields (Phase 4).
/// </summary>
public class ResearchCustomField
{
    public const int MaxFieldsPerStarter = 60;
    public const int MaxNameLength = 100;
    public const int MaxDescriptionLength = 400;
    public const int MaxSerializedValueLength = 8000;
    public const int MaxOptionsPerField = 40;

    public Guid Id { get; set; }

    public Guid ResearchStarterId { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>Trimmed uppercase name used to enforce uniqueness within a starter.</summary>
    public string NormalizedName { get; set; } = string.Empty;

    public string? Description { get; set; }

    public CustomFieldType FieldType { get; set; } = CustomFieldType.SingleLineText;

    /// <summary>Canonical typed representation validated by <see cref="CustomFieldValueValidator"/>.</summary>
    public string? SerializedValue { get; set; }

    public string? DefaultValue { get; set; }

    public bool IsRequired { get; set; }

    public int DisplayOrder { get; set; }

    public bool IncludeInAiContext { get; set; } = true;

    /// <summary>
    /// Optional stable template section identifier for subsection-specific custom fields.
    /// Null indicates a workspace-level custom field.
    /// </summary>
    public Guid? TargetTemplateSectionId { get; set; }

    public CustomFieldStatus Status { get; set; } = CustomFieldStatus.Active;

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    public ResearchStarter? ResearchStarter { get; set; }

    public ICollection<ResearchCustomFieldOption> Options { get; set; } = [];

    public static string NormalizeFieldName(string name) =>
        string.Join(' ', name.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
}

public class ResearchCustomFieldOption
{
    public const int MaxLabelLength = 120;

    public Guid Id { get; set; }

    public Guid CustomFieldId { get; set; }

    public string Label { get; set; } = string.Empty;

    public int DisplayOrder { get; set; }

    public ResearchCustomField? CustomField { get; set; }
}
