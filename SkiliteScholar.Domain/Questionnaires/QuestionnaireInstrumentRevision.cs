namespace SkiliteScholar.Domain.Questionnaires;

/// <summary>
/// Append-only instrument structure history. Snapshots exclude respondent identities and answers;
/// responses retain the snapshot identity present when their instrument was materially amended.
/// </summary>
public sealed class QuestionnaireInstrumentRevision
{
    public Guid Id { get; set; }
    public Guid QuestionnaireId { get; set; }
    public Guid ResearcherId { get; set; }
    public int RevisionNumber { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string SnapshotJson { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }
    public ResearchQuestionnaire? Questionnaire { get; set; }
}
