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
    public CitationStyleOption CitationStyle { get; set; } = CitationStyleOption.IEEE;
    public int TotalWordCount { get; set; }
    public int TotalCharacterCount { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public DateTime? LastSavedUtc { get; set; }
    public int ConcurrencyVersion { get; set; } = 1;

    public List<ResearchDocumentSection> Sections { get; set; } = [];
    public List<DocumentCitationAnchor> CitationAnchors { get; set; } = [];
}

/// <summary>
/// Structured in-document citation anchor linking a research document section to a canonical
/// AcademicSource reference record. Survives autosave, restart, template sync, section reordering,
/// and recovery snapshots independently of displayed numbering or author-date labels.
/// </summary>
public sealed class DocumentCitationAnchor
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ResearchDocumentId { get; set; }
    public Guid ResearchDocumentSectionId { get; set; }
    public Guid? ReferenceId { get; set; }

    /// <summary>Groups multiple references cited together (e.g. [1, 2] or (Smith, 2023; Doe, 2024)).</summary>
    public string CitationGroupKey { get; set; } = string.Empty;

    /// <summary>Optional locator such as "p. 42", "pp. 12-15", "ch. 3", or "sec. 2.1".</summary>
    public string? Locator { get; set; }

    /// <summary>True for narrative citations such as "Smith (2024)"; false for parenthetical "(Smith, 2024)".</summary>
    public bool IsNarrative { get; set; }

    /// <summary>Relative order within the section for deterministic first-occurrence numbering.</summary>
    public int PositionOrder { get; set; }

    public Guid? EvidenceRefId { get; set; }
    public string? ClaimExcerpt { get; set; }
    public bool IsAiGenerated { get; set; }

    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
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
    /// <summary>Groups an explicitly removed outline subtree for safe restoration. Routine template sync preserves this tombstone.</summary>
    public Guid? OutlineRemovalId { get; set; }
    /// <summary>Optional field mask for explicit researcher overrides: 1 = title, 2 = placement. Routine same-template sync preserves them.</summary>
    public int? OutlineOverrides { get; set; }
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
