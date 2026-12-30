using SkiliteScholar.Domain.ResearchStarter;

namespace SkiliteScholar.Application.ResearchStarter;

public enum ResearchPlanningMode { Manual, Assisted, ExistingProject }
public enum ResearchPlanningTask { CheckAlignment, CompletePlan, Aim, Objectives, Questions, ObjectivesAndQuestions, ImproveObjective, ImproveQuestion, Methodology, Populations, Instruments, Questionnaires }
public sealed record PlanningChoice<T>(T Value, string Label);
public sealed record AlignmentComponent(Guid Id, AlignmentComponentKind Kind, string Text, Guid? ParentId = null,
    string? Population = null, string? Purpose = null, string? Stage = null, bool IsSimulated = false,
    IReadOnlyList<Guid>? RelatedIds = null)
{
    /// <summary>Presentation order is not part of semantic identity or relationship fingerprints.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int DisplayOrder { get; init; }
}
public sealed record ResearchAlignmentInput(Guid WorkspaceId, Guid ResearcherId, string Fingerprint, int StarterVersion,
    string Title, string? Description, string? Scope, string? ProjectType, bool DataCollectionStarted,
    IReadOnlyList<AlignmentComponent> Components, string? DocumentStage = null, string? ImplementationStage = null,
    string? Discipline = null);
public sealed record InstrumentPlan(string InstrumentType, string Population, string Purpose, string Stage,
    IReadOnlyList<Guid> ObjectiveIds, IReadOnlyList<Guid> QuestionIds, IReadOnlyList<string> Constructs,
    string Limitations, Guid? QuestionnaireId = null);
public sealed record AlignmentSuggestion(AlignmentComponentKind Kind, string Text, string Explanation,
    AlignmentConfidence Confidence = AlignmentConfidence.Possible, Guid? SourceId = null, Guid? TargetId = null,
    InstrumentPlan? Instrument = null, IReadOnlyList<Guid>? RelatedIds = null)
{
    public ObjectiveSupportReview? ObjectiveSupport { get; init; }
}
public sealed record AlignmentEntryDto(Guid Id, AlignmentSuggestion Suggestion, AlignmentReviewStatus Status,
    int Version, string InputFingerprint, string Method)
{
    public string KindLabel => Suggestion.Kind switch
    {
        AlignmentComponentKind.Question => "Research question", AlignmentComponentKind.Instrument => "Instrument plan",
        AlignmentComponentKind.Relationship => "Proposed relationship", AlignmentComponentKind.Evidence => "Evidence requirement",
        _ => Suggestion.Kind.ToString()
    };
    public string ReviewLabel => Status switch { AlignmentReviewStatus.RequiresReview => "Review required", _ => Status.ToString() };
    public string ConfidenceLabel => Suggestion.Confidence switch
    { AlignmentConfidence.ContextRequired => "More context needed", AlignmentConfidence.Possible => "Possible alignment — review meaning", _ => "Supported by documented context — review required" };
}
public sealed record AlignmentIssue(string Severity, string Message, Guid? ComponentId = null, string Destination = "Research Starter");
public sealed record AlignmentImpact(string Fingerprint, Guid ComponentId, IReadOnlyList<Guid> Questions,
    IReadOnlyList<Guid> Questionnaires, IReadOnlyList<Guid> Mappings, IReadOnlyList<Guid> Findings,
    IReadOnlyList<Guid> Sections, IReadOnlyList<Guid> InstrumentPlans, bool DataCollectionStarted);
public sealed record AlignmentReview(ResearchAlignmentInput Input, IReadOnlyList<AlignmentEntryDto> Entries, IReadOnlyList<AlignmentIssue> Issues);
public sealed record AlignmentGenerationRequest(Guid WorkspaceId, string ExpectedFingerprint, ResearchPlanningTask Task,
    bool UseAi = false, bool ExternalTransmissionApproved = false, Guid? SelectedComponentId = null,
    Guid? ProviderProfileId = null, string? ModelId = null);
public sealed record AlignmentDecisionRequest(Guid WorkspaceId, Guid EntryId, int ExpectedVersion, string ExpectedFingerprint,
    AlignmentReviewStatus Decision, string? EditedText = null, bool ApproveProtectedReplacement = false,
    bool ImpactReviewed = false, string? AmendmentReason = null, InstrumentPlan? EditedInstrument = null);
public interface IResearchAlignmentService
{
    Task<AlignmentReview> ReviewAsync(Guid workspaceId, CancellationToken cancellationToken = default);
    Task<AlignmentReview> RecommendAsync(AlignmentGenerationRequest request, CancellationToken cancellationToken = default);
    Task<AlignmentImpact> PreviewImpactAsync(Guid workspaceId, Guid componentId, CancellationToken cancellationToken = default);
    Task<AlignmentEntryDto> DecideAsync(AlignmentDecisionRequest request, CancellationToken cancellationToken = default);
    Task<AlignmentEntryDto> ProposeInstrumentAsync(Guid workspaceId, string expectedFingerprint, InstrumentPlan plan, CancellationToken cancellationToken = default);
    Task<AlignmentEntryDto> CombineInstrumentPlansAsync(Guid workspaceId, string expectedFingerprint, Guid firstEntryId, Guid secondEntryId, CancellationToken cancellationToken = default);
    Task<string> ApprovedWriterContextAsync(Guid workspaceId, CancellationToken cancellationToken = default);
}
