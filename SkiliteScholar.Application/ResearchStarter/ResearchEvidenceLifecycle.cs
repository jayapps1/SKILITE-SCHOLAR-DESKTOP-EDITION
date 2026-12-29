namespace SkiliteScholar.Application.ResearchStarter;

/// <summary>Objective support is a researcher decision, separate from evidence availability and instrument approval.</summary>
public enum ObjectiveSupportDecisionKind { InsufficientEvidence, PartiallySupported, Supported, NotSupported, ReviewRequired, SimulationOnly }

/// <summary>References an authorized existing asset/result without exposing managed paths or respondent records.</summary>
public sealed record ResearchEvidenceReference(Guid Id, Guid SourceId, string Title, string Kind, IReadOnlyList<Guid> ObjectiveIds,
    bool Available, bool Reviewed, bool IsSimulated, bool IsNonQuestionnaire, bool AllowWriterContext, string VersionFingerprint);

/// <summary>Durable review metadata lives in the existing alignment entry/history store.</summary>
public sealed record ObjectiveSupportReview(ObjectiveSupportDecisionKind Decision, IReadOnlyList<Guid> EvidenceIds,
    string Justification, string EvidenceFingerprint);

public sealed record ObjectiveEvidenceLifecycle(Guid ObjectiveId, string Objective, bool EvidenceRequired, bool EvidencePlanned,
    bool InstrumentPrepared, bool DataCollected, bool DataAnalysed, int ApprovedFindingsCount, IReadOnlyList<Guid> EvidenceIds,
    ObjectiveSupportReview? SupportReview, bool RequiresReview)
{
    public string SupportLabel => RequiresReview ? "Evidence/support decision requires renewed review" : SupportReview?.Decision switch
    {
        ObjectiveSupportDecisionKind.Supported => "Supported — researcher-reviewed decision",
        ObjectiveSupportDecisionKind.PartiallySupported => "Partially supported — researcher-reviewed decision",
        ObjectiveSupportDecisionKind.NotSupported => "Not supported — researcher-reviewed decision",
        ObjectiveSupportDecisionKind.SimulationOnly => "Simulation reviewed; no genuine empirical achievement established",
        ObjectiveSupportDecisionKind.InsufficientEvidence => "Insufficient evidence — researcher review recorded",
        _ => "Objective achievement has not been decided"
    };
    public string LifecycleDescription => string.Join("; ", new[] { "Objective defined", EvidenceRequired ? "Evidence requirement recorded" : "Evidence requirement needs review",
        EvidencePlanned ? "Evidence planned" : "Evidence planning incomplete", InstrumentPrepared ? "Instrument prepared" : "Instrument preparation not established",
        DataCollected ? "Linked genuine evidence available" : "Genuine collected evidence not established", DataAnalysed ? "Linked analysis available" : "Analysis not established",
        $"Current approved findings: {ApprovedFindingsCount}", SupportLabel });
}

public sealed record ResearchEvidenceLifecycleSnapshot(string Fingerprint, IReadOnlyList<ObjectiveEvidenceLifecycle> Objectives,
    IReadOnlyList<ResearchEvidenceReference> Evidence)
{
    public string Summary => $"Objectives: {Objectives.Count}; planned evidence: {Objectives.Count(o => o.EvidencePlanned)}; "
        + $"collected genuine evidence: {Objectives.Count(o => o.DataCollected)}; current approved findings: {Objectives.Count(o => o.ApprovedFindingsCount > 0)}; "
        + $"requiring review: {Objectives.Count(o => o.RequiresReview)}. Availability is separate from objective achievement.";
}

public sealed record ReviewObjectiveSupportRequest(Guid WorkspaceId, Guid ObjectiveId, string ExpectedFingerprint,
    ObjectiveSupportDecisionKind Decision, IReadOnlyList<Guid> EvidenceIds, string Justification, bool ResearcherReviewedEvidence);

public interface IResearchEvidenceLifecycleService
{
    Task<ResearchEvidenceLifecycleSnapshot> ReadAsync(Guid workspaceId, CancellationToken cancellationToken = default);
    Task<ResearchEvidenceLifecycleSnapshot> RecordSupportAsync(ReviewObjectiveSupportRequest request, CancellationToken cancellationToken = default);
    Task<string> ApprovedWriterContextAsync(Guid workspaceId, CancellationToken cancellationToken = default);
}
