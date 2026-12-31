namespace SkiliteScholar.Domain.Sources;

public sealed class ResearchNote
{
    public const int MaxTitleLength = 250;
    public const int MaxContentLength = 20000;

    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid? AcademicSourceId { get; set; }

    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public ResearchNoteKind NoteKind { get; set; } = ResearchNoteKind.Commentary;
    public string? QuotedPassage { get; set; }
    public string? PageOrLocation { get; set; }
    public string? AttributionText { get; set; }

    public Guid? LinkedObjectiveId { get; set; }
    public Guid? LinkedTemplateSectionId { get; set; }

    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public sealed class ProjectEvidence
{
    public const int MaxTitleLength = 250;
    public const int MaxDescriptionLength = 4000;

    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }

    public string Title { get; set; } = string.Empty;
    public ProjectEvidenceCategory Category { get; set; } = ProjectEvidenceCategory.Other;
    public string? Description { get; set; }
    public string? TagsCsv { get; set; }

    public string OriginalFileName { get; set; } = string.Empty;
    public string StoredFileName { get; set; } = string.Empty;
    public string FileExtension { get; set; } = string.Empty;
    public string MimeType { get; set; } = "application/octet-stream";
    public long SizeBytes { get; set; }
    public string ContentHash { get; set; } = string.Empty;

    public DateTime? CaptureOrCreationDate { get; set; }
    public Guid? LinkedObjectiveId { get; set; }
    public Guid? LinkedTemplateSectionId { get; set; }

    public EvidenceVerificationStatus VerificationStatus { get; set; } = EvidenceVerificationStatus.Unverified;
    public string? VerificationNotes { get; set; }

    /// <summary>
    /// Allows researchers to keep sensitive code/config files local-only and excluded from future AI context.
    /// </summary>
    public bool IncludeInAiContext { get; set; } = true;
    public bool ContainsLikelySecrets { get; set; }
    public string? SecretWarningSummary { get; set; }

    public string? ExtractedTextPreview { get; set; }
    /// <summary>Optional versioned visual provenance and stable document-section associations.
    /// Original bytes remain in managed storage; this is metadata on the existing evidence identity.</summary>
    public string? VisualMetadataJson { get; set; }
    public int? ImageWidth { get; set; }
    public int? ImageHeight { get; set; }

    public SourceLifecycleStatus LifecycleStatus { get; set; } = SourceLifecycleStatus.Active;
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public int ConcurrencyVersion { get; set; } = 1;
}
