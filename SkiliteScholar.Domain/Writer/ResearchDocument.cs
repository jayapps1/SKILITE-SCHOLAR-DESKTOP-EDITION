using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Domain.Writer;

/// <summary>
/// Workspace-owned persistent research manuscript initialized from the workspace's active template.
/// Contains zero WPF-specific types; rich-text content is stored per section as versioned structured JSON.
/// </summary>
public sealed class ResearchDocument
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Subtitle { get; set; }
    public Guid? ActiveTemplateId { get; set; }
    public int ActiveTemplateRevision { get; set; }
    public string FormattingJson { get; set; } = "{}";
    public int TotalWordCount { get; set; }
    public int TotalCharacterCount { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public DateTime? LastSavedUtc { get; set; }
    public int ConcurrencyVersion { get; set; } = 1;

    public List<ResearchDocumentSection> Sections { get; set; } = [];
}

/// <summary>
/// Individual chapter or nested section inside a ResearchDocument.
/// Retains a stable Id and optional TemplateSectionId so template renames/reorders preserve written content.
/// </summary>
public sealed class ResearchDocumentSection
{
    public Guid Id { get; set; }
    public Guid ResearchDocumentId { get; set; }
    public Guid? TemplateSectionId { get; set; }
    public Guid? ParentSectionId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string DisplayNumber { get; set; } = string.Empty;
    public SectionClassification Classification { get; set; } = SectionClassification.Custom;
    public int DisplayOrder { get; set; }
    public int NestingLevel { get; set; }

    /// <summary>
    /// Versioned structured JSON content schema (v1: blocks, inline formatting runs, lists, tables, validated images).
    /// Never stores untrusted executable XAML.
    /// </summary>
    public int ContentFormatVersion { get; set; } = 1;
    public string StructuredContentJson { get; set; } = "{}";
    public string PlainTextSnapshot { get; set; } = string.Empty;

    public int WordCount { get; set; }
    public int CharacterCount { get; set; }
    public SectionCompletionStatus CompletionStatus { get; set; } = SectionCompletionStatus.NotStarted;
    public bool IsArchivedByTemplateSync { get; set; }
    public string CitationProvenanceJson { get; set; } = "[]";

    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public DateTime? LastSavedUtc { get; set; }
    public int ConcurrencyVersion { get; set; } = 1;

    public ResearchDocument? ResearchDocument { get; set; }
}

/// <summary>
/// Crash/interrupted-edit recovery snapshot captured during active editing and cleared on successful save.
/// </summary>
public sealed class ResearchDocumentRecoverySnapshot
{
    public Guid Id { get; set; }
    public Guid ResearchDocumentId { get; set; }
    public Guid SectionId { get; set; }
    public string StructuredContentJson { get; set; } = "{}";
    public string PlainTextSnapshot { get; set; } = string.Empty;
    public int WordCount { get; set; }
    public DateTime CapturedUtc { get; set; }
}
