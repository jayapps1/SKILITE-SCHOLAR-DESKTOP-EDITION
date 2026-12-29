namespace SkiliteScholar.Domain.Questionnaires;

/// <summary>
/// Durable paid-operation boundary. A pending receipt blocks automatic replay after a crash;
/// completed output can be recovered without another provider call. Failed work needs an explicit retry identity.
/// </summary>
public sealed class QuestionnaireGenerationReceipt
{
    public string Id { get; set; } = string.Empty;
    public Guid WorkspaceId { get; set; }
    public Guid ResearcherId { get; set; }
    public Guid? RetryAttemptId { get; set; }
    public string State { get; set; } = "Pending";
    public string? DraftJson { get; set; }
    public string? FailureMessage { get; set; }
    public int Version { get; set; } = 1;
    public DateTime UpdatedUtc { get; set; }
}
