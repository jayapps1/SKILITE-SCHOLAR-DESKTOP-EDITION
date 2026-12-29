namespace SkiliteScholar.Domain.ResearchStarter;

public enum AlignmentComponentKind { Aim, Problem, Objective, Question, Methodology, Population, Questionnaire, Item, Section, Finding, Instrument, Evidence, Relationship, ObjectiveSupport }
public enum AlignmentReviewStatus { Suggested, Approved, Manual, Rejected, RequiresReview, Outdated, Superseded }
public enum AlignmentConfidence { ContextRequired, Possible, Supported }

/// <summary>A proposal or approved planning relationship, never a second canonical research plan.</summary>
public class ResearchAlignmentEntry
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ResearcherId { get; set; }
    public AlignmentComponentKind Kind { get; set; }
    public Guid? SourceId { get; set; }
    public Guid? TargetId { get; set; }
    public string Text { get; set; } = "";
    public string DetailsJson { get; set; } = "{}";
    public string Explanation { get; set; } = "";
    public string Method { get; set; } = "Local construct rules";
    public AlignmentConfidence Confidence { get; set; }
    public AlignmentReviewStatus Status { get; set; }
    public string InputFingerprint { get; set; } = "";
    public string DecisionKey { get; set; } = "";
    public string DependencyFingerprint { get; set; } = "";
    public int Version { get; set; } = 1;
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>Append-only snapshots record decisions and canonical plan changes in the same transaction.</summary>
public class ResearchAlignmentRevision
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ResearcherId { get; set; }
    public Guid? EntryId { get; set; }
    public string Reason { get; set; } = "";
    public string SnapshotJson { get; set; } = "{}";
    public DateTime CreatedUtc { get; set; }
}
