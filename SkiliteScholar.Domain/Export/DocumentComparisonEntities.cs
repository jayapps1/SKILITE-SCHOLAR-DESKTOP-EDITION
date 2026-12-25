namespace SkiliteScholar.Domain.Export;

public enum DocumentComparisonMode
{
    TwoWay = 0,
    ThreeWay = 1
}

public enum ThreeWayChangeKind
{
    Unchanged = 0,
    CurrentChanged = 1,
    ExternalChanged = 2,
    BothChangedIdentically = 3,
    BothChangedIndependently = 4,
    ConflictingModification = 5,
    DeletedInCurrent = 6,
    DeletedInExternal = 7,
    DeleteVsModifyConflict = 8,
    StructuralConflict = 9,
    AmbiguousIdentityMatch = 10,
    CitationConflict = 11,
    StatisticalDiscrepancy = 12,
    FigureConflict = 13,
    TableConflict = 14
}

public enum MergeDecisionKind
{
    Pending = 0,
    KeepCurrent = 1,
    AcceptExternal = 2,
    CombineCompatible = 3,
    ManualResolution = 4,
    Defer = 5
}

public enum SupervisorFeedbackStatus
{
    Pending = 0,
    UnderReview = 1,
    Addressed = 2,
    RejectedWithReason = 3,
    RequiresClarification = 4
}

public enum ComparisonSessionStatus
{
    InProgress = 0,
    Committed = 1,
    Cancelled = 2,
    Stale = 3
}

/// <summary>
/// Persists an unfinished or completed document comparison and merge review session so researchers
/// can pause, resume, and validate against concurrent manuscript edits before committing.
/// </summary>
public sealed class DocumentComparisonSession
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid ResearcherId { get; set; }
    public Guid ResearchDocumentId { get; set; }
    public string SessionTitle { get; set; } = string.Empty;
    public DocumentComparisonMode ComparisonMode { get; set; } = DocumentComparisonMode.TwoWay;
    public Guid? BaselineExportSnapshotId { get; set; }
    public Guid? BaselineVersionId { get; set; }
    public string ExternalFilePath { get; set; } = string.Empty;
    public string ExternalFileName { get; set; } = string.Empty;
    public string ExternalFileSha256 { get; set; } = string.Empty;
    public int DocumentConcurrencyVersionAtComparison { get; set; }
    public ComparisonSessionStatus Status { get; set; } = ComparisonSessionStatus.InProgress;
    public string DecisionsJson { get; set; } = "[]";
    public string SummaryJson { get; set; } = "{}";
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Tracks supervisor comments imported from Word or researcher review notes, preserving author/date
/// metadata without fabrication and linking corrections to manuscript sections and objectives.
/// </summary>
public sealed class SupervisorFeedbackRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid ResearchDocumentId { get; set; }
    public Guid? ComparisonSessionId { get; set; }
    public Guid? TargetSectionId { get; set; }
    public Guid? LinkedObjectiveId { get; set; }
    public string ExternalCommentId { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public DateTimeOffset? CommentDateUtc { get; set; }
    public string SectionHeading { get; set; } = string.Empty;
    public string ParagraphExcerpt { get; set; } = string.Empty;
    public string CommentText { get; set; } = string.Empty;
    public bool IsImportedSupervisorComment { get; set; } = true;
    public SupervisorFeedbackStatus Status { get; set; } = SupervisorFeedbackStatus.Pending;
    public string ResolutionNotes { get; set; } = string.Empty;
    public string? LinkedChangeKey { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Auditable record of every committed document merge, linking baseline, current, external,
/// pre-merge backup version, and post-merge revision without duplicating large binary files.
/// </summary>
public sealed class DocumentMergeHistoryRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid ResearcherId { get; set; }
    public Guid ResearchDocumentId { get; set; }
    public Guid? ComparisonSessionId { get; set; }
    public Guid? BaselineExportSnapshotId { get; set; }
    public DocumentComparisonMode ComparisonMode { get; set; }
    public string ExternalFileName { get; set; } = string.Empty;
    public string ExternalFileSha256 { get; set; } = string.Empty;
    public int PreMergeDocumentRevision { get; set; }
    public int PostMergeDocumentRevision { get; set; }
    public Guid? PreMergeVersionId { get; set; }
    public Guid? PostMergeVersionId { get; set; }
    public int AcceptedCount { get; set; }
    public int RejectedCount { get; set; }
    public int ManualResolutionCount { get; set; }
    public int DeferredCount { get; set; }
    public int StatisticalWarningCount { get; set; }
    public int CitationWarningCount { get; set; }
    public string AuditSummaryJson { get; set; } = "{}";
    public DateTimeOffset MergedUtc { get; set; } = DateTimeOffset.UtcNow;
}
