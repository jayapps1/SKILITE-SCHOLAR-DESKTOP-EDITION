namespace SkiliteScholar.Domain.Sources;

/// <summary>Bibliographic history is separate from attachment/content revisions.</summary>
public sealed class ReferenceMetadataRevision
{
    public Guid Id { get; set; }
    public Guid ReferenceId { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ResearcherId { get; set; }
    public int Revision { get; set; }
    public Guid? OperationId { get; set; }
    public string RequestJson { get; set; } = "{}";
    public string BeforeJson { get; set; } = "{}";
    public string AfterJson { get; set; } = "{}";
    public string Origin { get; set; } = "";
    public string? EvidenceProvider { get; set; }
    public Guid? RollbackOfRevisionId { get; set; }
    public DateTime CreatedUtc { get; set; }
}
