using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Application.ResearchStarter;

[Flags]
public enum ResearchComponentScope { Unconfirmed = 0, Aim = 1, Objectives = 2, Questions = 4, Combined = 7 }
public enum ResearchComponentDecision { ReviewLater, KeepApproved, ApproveNew, ApproveRevision, Reject }
public enum ResearchComponentGenerationIntent { UseApproved, ImprovePresentation, ProposeRevisions, AddSuggestions }

/// <summary>Provider-independent candidates, never approved facts. Every supplied identity is validated locally.</summary>
public sealed record ResearchComponentProposal(AlignmentComponentKind Kind, string Text, Guid? ExistingId = null,
    IReadOnlyList<Guid>? RelatedObjectiveIds = null, Guid? OriginatingQuestionId = null, string? Rationale = null);
public sealed record ResearchComponentCandidate(Guid Id, ResearchComponentProposal Proposal, Guid? ExactMatchId,
    string? ApprovedWording, string ReviewMessage, AlignmentImpact? Impact = null);
public sealed record ResearchSynchronizationReview(Guid Id, Guid WorkspaceId, Guid ResearcherId, Guid SectionId,
    int SectionVersion, int Version, string InputFingerprint, string ContentHash, bool IsGeneratedPreview,
    ResearchComponentScope Scope, IReadOnlyList<ResearchComponentCandidate> Candidates, IReadOnlyList<string> Notices,
    string Status = "Pending review", IReadOnlyList<Guid>? ApprovedComponentIds = null)
{
    public IReadOnlyList<ResearchComponentApproval> Decisions { get; init; } = [];
    /// <summary>Private local manuscript source retained for an owned retry; never log or transmit implicitly.</summary>
    public string SourceText { get; init; } = "";
}
public sealed record ReviewResearchComponentsRequest(Guid WorkspaceId, Guid SectionId, Guid OperationId,
    int ExpectedSectionVersion, ResearchComponentScope ConfirmedScope = ResearchComponentScope.Unconfirmed,
    string? GeneratedText = null, IReadOnlyList<ResearchComponentProposal>? StructuredCandidates = null,
    string? GenerationResearchFingerprint = null);
public sealed record ResearchComponentApproval(Guid CandidateId, ResearchComponentDecision Decision,
    string? EditedText = null, Guid? RevisionTargetId = null, IReadOnlyList<Guid>? RelatedObjectiveIds = null);
public sealed record ApproveResearchComponentsRequest(Guid WorkspaceId, Guid ReviewId, int ExpectedReviewVersion,
    IReadOnlyList<ResearchComponentApproval> Decisions, bool ImpactReviewed = false, string? AmendmentReason = null);
public sealed record CanonicalResearchStructure(ResearchAlignmentInput Context, IReadOnlyList<AlignmentComponent> Archived,
    IReadOnlyList<AlignmentIssue> Issues);
public sealed record ResearchComponentLifecycleRequest(Guid WorkspaceId, Guid ComponentId, AlignmentComponentKind Kind,
    string ExpectedFingerprint, bool ImpactReviewed, string Reason);

/// <summary>Deterministic synchronization and review; optional generation stays in the existing authorized AI pipeline.</summary>
public interface IResearchComponentSynchronizationService
{
    Task<CanonicalResearchStructure> GetCanonicalStructureAsync(Guid workspaceId, CancellationToken cancellationToken = default);
    Task<ResearchSynchronizationReview> ReviewSectionComponentsAsync(ReviewResearchComponentsRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ResearchSynchronizationReview>> ListComponentReviewsAsync(Guid workspaceId, Guid? sectionId = null, CancellationToken cancellationToken = default);
    Task<ResearchSynchronizationReview> ApproveSectionComponentsAsync(ApproveResearchComponentsRequest request, CancellationToken cancellationToken = default);
    Task SetComponentArchivedAsync(ResearchComponentLifecycleRequest request, bool archived, CancellationToken cancellationToken = default);
    Task<SkiliteScholar.Application.Writer.SectionAiDraftPreviewDto?> RecoverLatestComponentGenerationAsync(Guid workspaceId, Guid sectionId, CancellationToken cancellationToken = default);
}

/// <summary>Commit-only notification. Contains no manuscript text, answers, credentials or cache keys.</summary>
public sealed record ResearchContextChanged(Guid WorkspaceId, Guid ResearcherId, int Revision);
public interface IResearchContextChanges
{
    event EventHandler<ResearchContextChanged>? Changed;
    void Publish(ResearchContextChanged change);
}

public sealed class ResearchContextChanges : IResearchContextChanges
{
    public event EventHandler<ResearchContextChanged>? Changed;
    public void Publish(ResearchContextChanged change)
    {
        // A failing view must not turn an already committed research operation into an apparent persistence failure.
        foreach (EventHandler<ResearchContextChanged> handler in Changed?.GetInvocationList() ?? [])
            try { handler(this, change); } catch { /* Consumers own refresh/error recovery; committed data remains authoritative. */ }
    }
}
