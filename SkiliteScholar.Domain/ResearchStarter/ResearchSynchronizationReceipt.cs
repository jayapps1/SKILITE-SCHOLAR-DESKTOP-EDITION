namespace SkiliteScholar.Domain.ResearchStarter;

/// <summary>Owned durable review/acceptance receipt; canonical content remains in ResearchStarter and its existing children.</summary>
public sealed class ResearchSynchronizationReceipt
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ResearcherId { get; set; }
    public Guid SectionId { get; set; }
    public string OperationPurpose { get; set; } = "ComponentReview";
    public int SectionVersion { get; set; }
    public string InputFingerprint { get; set; } = "";
    public string ContentHash { get; set; } = "";
    public string PayloadJson { get; set; } = "{}";
    public string DecisionHash { get; set; } = "";
    public string Status { get; set; } = "Pending review";
    public int Version { get; set; } = 1;
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}
