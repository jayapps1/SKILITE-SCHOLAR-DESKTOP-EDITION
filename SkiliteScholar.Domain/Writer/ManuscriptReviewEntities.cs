namespace SkiliteScholar.Domain.Writer;

public enum DocumentVersionScope
{
    Section = 0,
    FullDocument = 1
}

public enum DocumentVersionReason
{
    ManualCheckpoint = 0,
    AiDraftAccepted = 1,
    SignificantEdit = 2,
    TemplateSync = 3,
    SectionReplacement = 4,
    PreRestoreBackup = 5,
    RestoredVersion = 6,
    WordReimport = 7,
    ThreeWayMerge = 8
}

public enum ReviewSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2
}

public enum ReviewDetectionMethod
{
    DeterministicOffline = 0,
    AiRecommendation = 1
}

public enum ReviewFindingStatus
{
    Open = 0,
    Resolved = 1,
    Dismissed = 2,
    Outdated = 3
}

/// <summary>
/// Persistent version checkpoint for an individual ResearchDocumentSection or the entire ResearchDocument.
/// Retains structured JSON content and citation anchor snapshots so restoration is lossless and non-destructive.
/// </summary>
public sealed class ResearchDocumentVersion
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ResearchDocumentId { get; set; }
    public Guid? SectionId { get; set; }
    public string? SectionHeading { get; set; }

    public DocumentVersionScope Scope { get; set; } = DocumentVersionScope.Section;
    public DocumentVersionReason Reason { get; set; } = DocumentVersionReason.ManualCheckpoint;

    public string Label { get; set; } = string.Empty;
    public string? ChangeDescription { get; set; }
    public bool IsProtected { get; set; }

    public int WordCount { get; set; }
    public string ContentSnapshotJson { get; set; } = "{}";
    public string PlainTextSnapshot { get; set; } = string.Empty;
    public string CitationAnchorsSnapshotJson { get; set; } = "[]";
    /// <summary>Optional versioned document/template state; null on legacy content-only checkpoints.</summary>
    public string? DocumentStateSnapshotJson { get; set; }

    public DateTime CreatedUtc { get; set; }
}

/// <summary>
/// Persisted manuscript review finding (deterministic offline check or optional AI recommendation).
/// Tracks section concurrency version so historical findings are flagged Outdated when content changes.
/// </summary>
public sealed class ManuscriptReviewFinding
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ResearchDocumentId { get; set; }
    public Guid? SectionId { get; set; }
    public string SectionHeading { get; set; } = string.Empty;

    public string Category { get; set; } = string.Empty;
    public ReviewSeverity Severity { get; set; } = ReviewSeverity.Warning;
    public ReviewDetectionMethod DetectionMethod { get; set; } = ReviewDetectionMethod.DeterministicOffline;
    public ReviewFindingStatus Status { get; set; } = ReviewFindingStatus.Open;

    public string Explanation { get; set; } = string.Empty;
    public string? SupportingEvidence { get; set; }
    public string RecommendedCorrection { get; set; } = string.Empty;
    public string? DismissalReason { get; set; }

    public int? SectionConcurrencyVersionAtDetection { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>
/// Researcher-confirmed project traceability link connecting Research Starter objectives and questions
/// to written manuscript sections, supporting references, project evidence, requirements, findings,
/// and prepared Phase 8 diagram / testing evidence identifiers.
/// </summary>
public sealed class ResearchTraceabilityLink
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ObjectiveId { get; set; }
    public Guid? ResearchQuestionId { get; set; }
    public Guid? SectionId { get; set; }
    public Guid? ReferenceId { get; set; }
    public Guid? ProjectEvidenceId { get; set; }

    public string? RequirementLabel { get; set; }
    public string? FindingOrConclusionSummary { get; set; }

    // Prepared extension points for Phase 8 (Diagram Studio) and future software testing evidence
    public Guid? DiagramArtifactId { get; set; }
    public Guid? TestEvidenceArtifactId { get; set; }

    public bool IsConfirmedByResearcher { get; set; } = true;
    public string? Notes { get; set; }

    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}
