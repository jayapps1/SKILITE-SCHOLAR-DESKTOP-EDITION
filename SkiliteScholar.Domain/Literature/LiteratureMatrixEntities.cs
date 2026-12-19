namespace SkiliteScholar.Domain.Literature;

public enum LiteratureMatrixKind
{
    LiteratureReview = 0,
    ComparativeSystemAnalysis = 1
}

public enum MatrixEntryReviewStatus
{
    PendingReview = 0,
    RequiresReview = 1,
    Reviewed = 2,
    Archived = 3
}

public enum EvidenceVerificationKind
{
    VerifiedSourceContent = 0,
    ResearcherObservation = 1,
    Assumption = 2,
    NotFound = 3
}

public enum ResearchGapCategory
{
    Technological = 0,
    Methodological = 1,
    Geographic = 2,
    Functional = 3,
    Accessibility = 4,
    Security = 5,
    Knowledge = 6,
    Implementation = 7
}

public enum ResearchGapStatus
{
    AiRecommended = 0,
    ConfirmedByResearcher = 1,
    Addressed = 2,
    Dismissed = 3
}

/// <summary>
/// Workspace-scoped persistent literature review matrix or comparative system analysis matrix.
/// Supports dynamic user-defined columns alongside standard academic columns.
/// </summary>
public sealed class LiteratureMatrix
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public LiteratureMatrixKind Kind { get; set; } = LiteratureMatrixKind.LiteratureReview;
    public string ColumnsJson { get; set; } = "[]";
    public int CurrentRevisionNumber { get; set; } = 1;
    public int ConcurrencyVersion { get; set; } = 1;
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public List<LiteratureMatrixRow> Rows { get; set; } = [];
}

/// <summary>
/// A single study or existing system entry within a <see cref="LiteratureMatrix"/>.
/// Optionally linked to a canonical workspace <c>AcademicSource</c> via <see cref="ReferenceId"/>.
/// </summary>
public sealed class LiteratureMatrixRow
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid LiteratureMatrixId { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid? ReferenceId { get; set; }
    public int RowOrder { get; set; }
    public string TitleOrSystemName { get; set; } = string.Empty;
    public string AuthorAndYear { get; set; } = string.Empty;
    public string CellsJson { get; set; } = "{}";
    public string LinkedObjectiveIdsJson { get; set; } = "[]";
    public string SupportingEvidenceSummary { get; set; } = string.Empty;
    public string ResearcherNotes { get; set; } = string.Empty;
    public MatrixEntryReviewStatus ReviewStatus { get; set; } = MatrixEntryReviewStatus.PendingReview;
    public bool IsAiExtracted { get; set; }
    public bool HasVerifiedSourceContent { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Workspace-scoped research gap linked to supporting references and Research Starter objectives.
/// AI-suggested gaps are stored as <see cref="ResearchGapStatus.AiRecommended"/> until confirmed by the researcher.
/// </summary>
public sealed class ResearchGapRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public string Title { get; set; } = string.Empty;
    public ResearchGapCategory Category { get; set; } = ResearchGapCategory.Technological;
    public string Description { get; set; } = string.Empty;
    public string SupportingReferenceIdsJson { get; set; } = "[]";
    public string LinkedObjectiveIdsJson { get; set; } = "[]";
    public ResearchGapStatus Status { get; set; } = ResearchGapStatus.ConfirmedByResearcher;
    public bool IsAiSuggested { get; set; }
    public string EvidenceNotes { get; set; } = string.Empty;
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Persistent anchor linking an academic table inserted into a <c>ResearchDocumentSection</c>
/// back to a <see cref="LiteratureMatrix"/> (or standalone editable table) for dynamic Table numbering,
/// cross-references, List of Tables generation, and outdated-table sync detection.
/// </summary>
public sealed class DocumentTableAnchor
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid ResearchDocumentId { get; set; }
    public Guid ResearchDocumentSectionId { get; set; }
    public Guid? LiteratureMatrixId { get; set; }
    public int SyncedMatrixRevision { get; set; }
    public int PositionOrder { get; set; }
    public string CrossReferenceKey { get; set; } = string.Empty;
    public string Caption { get; set; } = string.Empty;
    public string SourceAttribution { get; set; } = string.Empty;
    public Guid? SupportingReferenceId { get; set; }
    public string HeadersJson { get; set; } = "[]";
    public string RowsJson { get; set; } = "[]";
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
}
