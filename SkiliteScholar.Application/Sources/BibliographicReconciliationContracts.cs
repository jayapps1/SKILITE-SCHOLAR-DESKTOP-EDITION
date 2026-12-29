using SkiliteScholar.Application.Citations;
using SkiliteScholar.Domain.Sources;

namespace SkiliteScholar.Application.Sources;

public sealed record DoiCandidateDto(
    string RawDoi,
    string NormalizedDoi,
    DoiCandidateLocation Location,
    string ContextSnippet,
    bool IsEligibleForAutoProposal);

public sealed record ExtractedBibliographicMetadataDto(
    string? Title,
    MetadataFieldOrigin TitleOrigin,
    IReadOnlyList<ReferenceAuthorInput> Authors,
    MetadataFieldOrigin AuthorsOrigin,
    IReadOnlyList<string> RejectedSuspiciousAuthors,
    int? PublicationYear,
    MetadataFieldOrigin YearOrigin,
    string? JournalOrConference,
    string? Publisher,
    string? Volume,
    string? Issue,
    string? PageRange,
    string? Abstract,
    IReadOnlyList<DoiCandidateDto> DoiCandidates,
    IReadOnlyList<string> Warnings,
    AcademicSourceType InferredSourceType = AcademicSourceType.Other,
    string? Isbn = null,
    string? Issn = null);

public sealed record MetadataQualityIssueDto(
    string Field,
    string Code,
    string Message,
    string Severity); // "MISSING" | "INVALID" | "REVIEW"

public sealed record MetadataQualityAssessmentDto(
    CitationReadinessStatus Status,
    bool IsCitationReady,
    IReadOnlyList<MetadataQualityIssueDto> Issues,
    IReadOnlyList<string> SuspiciousAuthorFlags);

public sealed record BibliographicIdentityComparisonDto(
    PublicationIdentityRelationship Relationship,
    double TitleSimilarity,
    bool AuthorsCompatible,
    bool YearCompatible,
    bool HasConflictingDoi,
    bool RequiresResearcherConfirmation,
    string Explanation);

public sealed record ReconciliationCandidateDto(
    Guid ExistingReferenceId,
    string ExistingTitle,
    string ExistingAuthors,
    int? ExistingYear,
    string? ExistingDoi,
    bool ExistingHasAttachedPaper,
    CitationReadinessStatus ExistingCitationStatus,
    BibliographicIdentityComparisonDto Comparison);

public sealed record CombinedPaperUploadRequest(
    Guid WorkspaceId,
    string PaperFilePath,
    string? OptionalCitationMetadataFilePath = null,
    string? OptionalInlineCitationMetadataText = null,
    string? OptionalDoiOverride = null,
    string? OptionalUrlOverride = null,
    Guid? ExplicitTargetReferenceId = null);

public sealed record CombinedPaperUploadResultDto(
    bool Succeeded,
    bool RequiresReconciliationConfirmation,
    Guid? ReconciledReferenceId,
    ExtractedBibliographicMetadataDto? ExtractedMetadata,
    IReadOnlyList<ReconciliationCandidateDto> CandidateMatches,
    string SummaryMessage,
    string? ErrorMessage = null);

public sealed record MetadataFieldDiffDto(
    string FieldName,
    string DisplayLabel,
    string? CurrentValue,
    MetadataFieldOrigin CurrentOrigin,
    string? ProposedValue,
    MetadataFieldOrigin ProposedOrigin,
    bool IsProtectedByStrongerProvenance,
    bool IsConflicting,
    bool RecommendedToApply);

public sealed record MetadataReviewProposalDto(
    Guid ProposalId,
    Guid WorkspaceId,
    Guid ReferenceId,
    int ExpectedConcurrencyVersion,
    string ProposalSourceLabel,
    BibliographicIdentityComparisonDto IdentityComparison,
    MetadataQualityAssessmentDto CurrentAssessment,
    MetadataQualityAssessmentDto ProposedAssessment,
    IReadOnlyList<MetadataFieldDiffDto> FieldDiffs,
    IReadOnlyList<DoiCandidateDto> DoiCandidates,
    IReadOnlyList<string> RejectedDois,
    DateTimeOffset CreatedUtc,
    IReadOnlyList<ReferenceAuthorInput>? ProposedAuthors = null);

public sealed record ApplyMetadataReviewRequest(
    Guid WorkspaceId,
    Guid ReferenceId,
    int ExpectedConcurrencyVersion,
    IReadOnlyDictionary<string, string?> SelectedFieldValues,
    IReadOnlyList<ReferenceAuthorInput>? ProposedAuthors,
    MetadataFieldOrigin AppliedOrigin,
    bool MarkAsResearcherConfirmed = true,
    bool AllowReplaceProtectedMetadata = false,
    Guid? OperationId = null,
    string? EvidenceProvider = null,
    BibliographicIdentitySnapshot? EvidenceIdentity = null,
    Guid? RollbackOfRevisionId = null);

public sealed record ReferenceMetadataRevisionDto(Guid Id, Guid ReferenceId, int Revision,
    IReadOnlyDictionary<string, string?> PreviousValues, IReadOnlyDictionary<string, string?> CurrentValues,
    string Origin, string? EvidenceProvider, DateTime CreatedUtc, Guid? RollbackOfRevisionId);

public interface IBibliographicMetadataExtractor
{
    Task<ExtractedBibliographicMetadataDto> ExtractFromFileAsync(
        string filePath,
        IReadOnlyCollection<string>? rejectedNormalizedDois = null,
        CancellationToken ct = default);

    Task<string> ExtractFrontMatterExcerptAsync(
        string filePath,
        int maxChars = 2500,
        CancellationToken ct = default);

    bool IsSuspiciousAuthorValue(string? authorName);
}

public interface IBibliographicIdentityService
{
    PublicationDoiIdentityValidationDto ValidatePublicationDoiIdentity(
        BibliographicIdentitySnapshot record,
        BibliographicIdentitySnapshot? resolvedDoiRegistryMetadata = null,
        BibliographicIdentitySnapshot? pdfFrontMatterMetadata = null,
        IReadOnlyList<BibliographicIdentitySnapshot>? otherWorkspaceRecords = null);

    BibliographicIdentityComparisonDto Compare(
        string? leftTitle, IReadOnlyList<string> leftAuthors, int? leftYear, string? leftDoi, string? leftVenue, string? leftPublisher, AcademicSourceType leftType,
        string? rightTitle, IReadOnlyList<string> rightAuthors, int? rightYear, string? rightDoi, string? rightVenue, string? rightPublisher, AcademicSourceType rightType);

    MetadataQualityAssessmentDto AssessQuality(
        string? title,
        IReadOnlyList<ReferenceAuthorInput> authors,
        int? year,
        string? journalOrConference,
        string? publisher,
        string? doi,
        string? url,
        string? pageRange,
        AcademicSourceType sourceType,
        IReadOnlyDictionary<string, MetadataFieldOrigin> fieldOrigins);

    int GetOriginRank(MetadataFieldOrigin origin);
}

public interface IReferenceReconciliationService
{
    Task<IReadOnlyList<ReferenceMetadataRevisionDto>> GetMetadataHistoryAsync(Guid workspaceId, Guid referenceId,
        CancellationToken ct = default) => throw new NotSupportedException();

    Task<WorkspaceReferenceDto> RollbackMetadataRevisionAsync(Guid workspaceId, Guid referenceId, Guid revisionId,
        int expectedConcurrencyVersion, CancellationToken ct = default) => throw new NotSupportedException();

    Task<CombinedPaperUploadResultDto> UploadPaperWithReconciliationAsync(
        CombinedPaperUploadRequest request,
        CancellationToken ct = default);

    Task<WorkspaceReferenceDto> AttachPaperToExistingReferenceAsync(
        Guid workspaceId,
        Guid targetReferenceId,
        string paperFilePath,
        CancellationToken ct = default);

    Task<MetadataReviewProposalDto> BuildRescanReviewProposalAsync(
        Guid workspaceId,
        Guid referenceId,
        CancellationToken ct = default);

    Task<MetadataReviewProposalDto> BuildCitationImportReviewProposalAsync(
        Guid workspaceId,
        Guid referenceId,
        string rawCitationText,
        string sourceLabel,
        MetadataFieldOrigin importOrigin,
        CancellationToken ct = default);

    Task<ReferenceImportPreviewResult> ParseCitationFileForSelectedReferenceAsync(
        string filePath,
        CancellationToken ct = default);

    Task<MetadataReviewProposalDto> BuildCitationImportReviewProposalForCandidateAsync(
        Guid workspaceId,
        Guid referenceId,
        ParsedReferenceCandidate candidate,
        string sourceLabel,
        MetadataFieldOrigin importOrigin,
        CancellationToken ct = default);

    Task<WorkspaceReferenceDto> ApplyMetadataReviewAsync(
        ApplyMetadataReviewRequest request,
        CancellationToken ct = default);

    Task<WorkspaceReferenceDto> RemoveOrReplaceDoiAsync(
        Guid workspaceId,
        Guid referenceId,
        int expectedConcurrencyVersion,
        string? replacementDoi,
        CancellationToken ct = default);

    Task<MetadataReviewProposalDto> BuildPublisherUrlReviewProposalAsync(
        Guid workspaceId,
        Guid referenceId,
        string publisherUrl,
        CancellationToken ct = default);

    Task<MetadataReviewProposalDto> BuildScholarlyCandidateReviewProposalAsync(
        Guid workspaceId,
        Guid referenceId,
        ScholarlyMetadataCandidateDto candidate,
        CancellationToken ct = default);

    Task<string?> ResolveOriginalPaperFullPathAsync(
        Guid workspaceId,
        Guid referenceId,
        CancellationToken ct = default);
}

public sealed record BibliographicIdentitySnapshot(
    string? Title,
    IReadOnlyList<ReferenceAuthorInput> Authors,
    int? PublicationYear,
    string? JournalOrConference,
    string? Publisher,
    string? Doi,
    AcademicSourceType SourceType = AcademicSourceType.JournalArticle);

public enum PublicationDoiValidationStatus
{
    NoDoi = 0,
    VerifiedMatch = 1,
    UnverifiedOffline = 2,
    SuspectedMismatch = 3,
    ConfirmedMismatch = 4
}

public sealed record PublicationDoiIdentityValidationDto(
    PublicationDoiValidationStatus Status,
    bool IsIdentityConflict,
    bool IsExchangedDoiSuspected,
    IReadOnlyList<string> Issues);

/// <summary>The transaction committed; retrying UI refresh must not submit the correction again.</summary>
public sealed class ReferenceMetadataSavedRefreshException(Guid referenceId, int revision, Exception innerException)
    : InvalidOperationException("Metadata was saved. Reopen the reference to refresh its details.", innerException)
{
    public Guid ReferenceId { get; } = referenceId;
    public int Revision { get; } = revision;
}
