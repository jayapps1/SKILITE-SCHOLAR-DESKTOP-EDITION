using SkiliteScholar.Application.Sources;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Application.Citations;

public enum CitationInvestigationMode
{
    /// <summary>Deterministic DOI/ISBN/title/author verification using zero AI credits.</summary>
    StandardVerification = 0,

    /// <summary>Hybrid local extraction + structured AI front-matter analysis + deterministic registry verification.</summary>
    AiAssistedVerification = 1,

    /// <summary>Bounded multi-query Crossref/DataCite/OpenAlex + publisher URL + AI-assisted deep investigation.</summary>
    DeepInvestigation = 2,

    /// <summary>Reviewable batch investigation across a workspace queue (never auto-applies changes).</summary>
    BatchVerification = 3
}

public enum CitationMatchClassification
{
    StronglyCorroboratedMatch = 0,
    ProbableMatchRequiresReview = 1,
    ConflictingMetadata = 2,
    InsufficientEvidence = 3,
    UnresolvedIdentity = 4,
    NoMatchingPublicationFound = 5
}

public enum BatchCitationInvestigationScope
{
    SelectedReferences = 0,
    NeedsMetadataReview = 1,
    ConflictingDoi = 2,
    AllWorkspaceReferences = 3
}

public sealed record AiPublicationAnalysisDto(
    bool IsValidSchema,
    string? ProposedTitle,
    IReadOnlyList<string> CandidateAuthors,
    string? PublicationType,
    int? PublicationYear,
    IReadOnlyList<string> EvidenceBackedDois,
    IReadOnlyList<string> EvidenceBackedIsbns,
    IReadOnlyList<string> SearchQueries,
    IReadOnlyList<string> ConflictingFields,
    IReadOnlyList<string> UncertaintyIndicators,
    string? ReasoningSummary,
    IReadOnlyList<string> RejectedHallucinatedIdentifiers,
    string? ValidationError = null);

public sealed record ScholarlyEvidenceCandidateDto(
    string ProviderName,
    DateTime RetrievedUtc,
    string? SourceUrl,
    string RequestedQueryOrIdentifier,
    string? ReturnedDoi,
    string? ReturnedIsbn,
    ScholarlyMetadataCandidateDto Candidate,
    BibliographicIdentityComparisonDto IdentityComparison,
    CitationMatchClassification Classification,
    string Explanation,
    IReadOnlyList<string> DiscrepancyNotes)
{
    public string ClassificationLabel => Classification switch
    {
        CitationMatchClassification.StronglyCorroboratedMatch => "Strongly Corroborated Match",
        CitationMatchClassification.ProbableMatchRequiresReview => "Probable Match (Review Required)",
        CitationMatchClassification.ConflictingMetadata => "Conflicting Metadata",
        CitationMatchClassification.InsufficientEvidence => "Insufficient Evidence",
        CitationMatchClassification.UnresolvedIdentity => "Unresolved Identity",
        _ => "No Matching Publication Found"
    };

    public string AuthorsSummary => Candidate.Authors.Count == 0
        ? "Unknown author"
        : string.Join(", ", Candidate.Authors.Select(a => a.DisplayName));
}

public sealed record CitationInvestigationRequest(
    Guid WorkspaceId,
    Guid ReferenceId,
    CitationInvestigationMode Mode = CitationInvestigationMode.StandardVerification,
    string? OptionalUserHint = null,
    CitationStyleOption PreferredCitationStyle = CitationStyleOption.APA);

public sealed record CitationInvestigationResultDto(
    bool Succeeded,
    Guid WorkspaceId,
    Guid ReferenceId,
    int ExpectedConcurrencyVersion,
    CitationInvestigationMode Mode,
    CitationMatchClassification Classification,
    bool UsedAi,
    string? AiModelUsed,
    int AiInputTokens,
    int AiOutputTokens,
    bool ExistingDoiConflict,
    string? ExistingDoiConflictExplanation,
    bool LocalDocumentExcerptUsed,
    ExtractedBibliographicMetadataDto? LocalExtractedMetadata,
    AiPublicationAnalysisDto? AiAnalysis,
    IReadOnlyList<ScholarlyEvidenceCandidateDto> EvidenceCandidates,
    ScholarlyEvidenceCandidateDto? RecommendedCandidate,
    MetadataReviewProposalDto? RecommendedProposal,
    string FormattedCitationPreview,
    string BibTeXPreview,
    string RisPreview,
    IReadOnlyList<string> Diagnostics,
    IReadOnlyList<string> DiscrepancyNotes,
    DateTime CompletedUtc,
    string? ErrorMessage = null)
{
    public string ClassificationLabel => Classification switch
    {
        CitationMatchClassification.StronglyCorroboratedMatch => "Strongly Corroborated Match",
        CitationMatchClassification.ProbableMatchRequiresReview => "Probable Match — Review Required",
        CitationMatchClassification.ConflictingMetadata => "Conflicting Metadata Detected",
        CitationMatchClassification.InsufficientEvidence => "Insufficient Evidence",
        CitationMatchClassification.UnresolvedIdentity => "Unresolved Publication Identity",
        _ => "No Matching Publication Found"
    };
}

public sealed record BatchCitationInvestigationProgressDto(
    int CompletedCount,
    int TotalCount,
    Guid CurrentReferenceId,
    string CurrentReferenceTitle,
    string StatusMessage);

public sealed record BatchCitationInvestigationItemDto(
    Guid ReferenceId,
    string CurrentTitle,
    string CurrentDoi,
    CitationMatchClassification Classification,
    bool ExistingDoiConflict,
    bool HasActionableProposal,
    string Summary,
    CitationInvestigationResultDto Result);

public sealed record BatchCitationInvestigationResultDto(
    Guid WorkspaceId,
    BatchCitationInvestigationScope Scope,
    CitationInvestigationMode Mode,
    int TotalEvaluated,
    int CorroboratedCount,
    int ReviewRequiredCount,
    int ConflictCount,
    int UnresolvedCount,
    bool WasCancelled,
    int TotalAiInputTokens,
    int TotalAiOutputTokens,
    IReadOnlyList<BatchCitationInvestigationItemDto> Items,
    DateTime CompletedUtc);

/// <summary>
/// Hybrid scholarly citation discovery, verification, and recovery orchestrator.
/// Reuses the existing Reference Library, BibliographicMetadataExtractor, ScholarlyMetadataEnrichmentService,
/// BibliographicIdentityService, ReferenceReconciliationService, CitationFormattingEngine, and IAiGenerationService
/// without introducing a parallel reference engine or auto-modifying researcher records.
/// </summary>
public interface IScholarlyCitationFinderService
{
    Task<CitationInvestigationResultDto> InvestigateReferenceAsync(
        CitationInvestigationRequest request,
        CancellationToken ct = default);

    Task<BatchCitationInvestigationResultDto> InvestigateBatchAsync(
        Guid workspaceId,
        BatchCitationInvestigationScope scope,
        CitationInvestigationMode mode = CitationInvestigationMode.StandardVerification,
        IReadOnlyList<Guid>? selectedReferenceIds = null,
        IProgress<BatchCitationInvestigationProgressDto>? progress = null,
        CancellationToken ct = default);

    Task<WorkspaceReferenceDto> ApplyInvestigationProposalAsync(
        ApplyMetadataReviewRequest request,
        CancellationToken ct = default);

    string GenerateBibTeXPreview(
        WorkspaceReferenceDto reference,
        MetadataReviewProposalDto? proposal = null,
        IReadOnlyDictionary<string, string?>? selectedFieldOverrides = null,
        IReadOnlyList<ReferenceAuthorInput>? selectedAuthors = null);

    string GenerateRisPreview(
        WorkspaceReferenceDto reference,
        MetadataReviewProposalDto? proposal = null,
        IReadOnlyDictionary<string, string?>? selectedFieldOverrides = null,
        IReadOnlyList<ReferenceAuthorInput>? selectedAuthors = null);
}
