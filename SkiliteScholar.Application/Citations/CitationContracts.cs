using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Application.Citations;

public sealed record ReferenceAuthorInput(
    string DisplayName,
    string? FamilyName = null,
    string? GivenName = null,
    bool IsOrganization = false,
    bool IsEditor = false);

public sealed record ReferenceAuthorDto(
    Guid Id,
    string DisplayName,
    string? FamilyName,
    string? GivenName,
    bool IsOrganization,
    bool IsEditor,
    int DisplayOrder);

public sealed record ReferenceMetadataCompletenessDto(
    int ScorePercent,
    IReadOnlyList<string> MissingFields,
    bool IsComplete);

/// <summary>
/// Canonical workspace-scoped reference record backed directly by AcademicSource so the
/// Source Library, RAG Knowledge Base, Reference Library, and Research Writer stay 100% synchronized.
/// </summary>
public sealed record WorkspaceReferenceDto(
    Guid Id,
    Guid WorkspaceId,
    string Title,
    AcademicSourceType SourceType,
    int? PublicationYear,
    string? PublicationDate,
    string? JournalOrConference,
    string? Publisher,
    string? Edition,
    string? Volume,
    string? Issue,
    string? PageRange,
    string? Doi,
    string? Isbn,
    string? Issn,
    string? Url,
    string? AccessDate,
    string? Abstract,
    string? Keywords,
    string? Language,
    string? Institution,
    MetadataProvenance MetadataProvenance,
    EvidenceVerificationStatus VerificationStatus,
    DocumentProcessingStatus ProcessingStatus,
    SemanticIndexingStatus SemanticIndexingStatus,
    bool HasAttachedDocument,
    bool IsEligibleForRagEvidence,
    int CitationUsageCount,
    ReferenceMetadataCompletenessDto Completeness,
    IReadOnlyList<ReferenceAuthorDto> Authors,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    string? OriginalFileName = null,
    string CitationKey = "",
    bool GroundsResearchDesign = true,
    bool ActiveInReportCitations = true,
    ReferenceRelevanceStatus ProjectRelevance = ReferenceRelevanceStatus.Unreviewed,
    CitationReadinessStatus CitationReadinessStatus = CitationReadinessStatus.Incomplete)
{
    public string OriginalFileNameDisplay => string.IsNullOrWhiteSpace(OriginalFileName) ? "Metadata only (no paper attached)" : OriginalFileName;
    public string CitationKeyDisplay => string.IsNullOrWhiteSpace(CitationKey) ? "—" : $"@{CitationKey}";
    public string AuthorsDisplay => Authors.Count == 0
        ? "Unknown author"
        : string.Join(", ", Authors.OrderBy(a => a.DisplayOrder).Select(a => a.DisplayName));

    public string YearDisplay => PublicationYear.HasValue ? PublicationYear.Value.ToString() : "n.d.";

    public string AttachmentBadge => HasAttachedDocument ? "PDF/Doc Attached" : "Metadata Only";

    public string RagEligibilityBadge => IsEligibleForRagEvidence
        ? (SemanticIndexingStatus == SemanticIndexingStatus.Indexed ? "RAG Indexed" : "Text Extracted")
        : "No Full-Text RAG";

    public string RelevanceBadge => ProjectRelevance switch
    {
        ReferenceRelevanceStatus.Relevant => "Relevant",
        ReferenceRelevanceStatus.PartiallyRelevant => "Partially Relevant",
        ReferenceRelevanceStatus.Irrelevant => "Irrelevant",
        _ => "Unreviewed"
    };

    public string ReadinessBadge => CitationReadinessStatus switch
    {
        CitationReadinessStatus.Verified => "Verified",
        CitationReadinessStatus.Resolved => "Citation Ready",
        CitationReadinessStatus.NeedsReview => "Needs Review",
        CitationReadinessStatus.Invalid => "Invalid Metadata",
        _ => "Incomplete Metadata"
    };

    public bool RequiresMetadataReview => !Completeness.IsComplete || CitationReadinessStatus is not (CitationReadinessStatus.Resolved or CitationReadinessStatus.Verified);
}

public sealed record SaveReferenceRequest(
    Guid WorkspaceId,
    Guid? ReferenceId,
    string Title,
    AcademicSourceType SourceType,
    IReadOnlyList<ReferenceAuthorInput> Authors,
    int? PublicationYear = null,
    string? PublicationDate = null,
    string? JournalOrConference = null,
    string? Publisher = null,
    string? Edition = null,
    string? Volume = null,
    string? Issue = null,
    string? PageRange = null,
    string? Doi = null,
    string? Isbn = null,
    string? Issn = null,
    string? Url = null,
    string? AccessDate = null,
    string? Abstract = null,
    string? Keywords = null,
    string? Language = null,
    string? Institution = null,
    EvidenceVerificationStatus VerificationStatus = EvidenceVerificationStatus.Unverified,
    MetadataProvenance? ProvenanceOverride = null,
    string? CitationKey = null,
    bool? GroundsResearchDesign = null,
    bool? ActiveInReportCitations = null,
    ReferenceRelevanceStatus? ProjectRelevance = null);

public sealed record ReferenceImportCandidatePreviewDto(
    Guid TempId,
    string Title,
    AcademicSourceType SourceType,
    IReadOnlyList<ReferenceAuthorInput> Authors,
    int? PublicationYear,
    string? JournalOrConference,
    string? Publisher,
    string? Volume,
    string? Issue,
    string? PageRange,
    string? Doi,
    string? Isbn,
    string? Issn,
    string? Url,
    string? Abstract,
    string? Keywords,
    string? Institution,
    string? Edition,
    string? AccessDate,
    bool IsValid,
    bool IsPotentialDuplicate,
    bool AlreadyInWorkspace,
    Guid? MatchingExistingReferenceId,
    bool HasIncompleteMetadata,
    IReadOnlyList<string> Warnings);

public sealed record WorkspaceReferenceImportPreviewDto(
    bool Succeeded,
    string DetectedFormat,
    string FileName,
    int TotalDetected,
    int ValidCount,
    int PotentialDuplicateCount,
    int IncompleteMetadataCount,
    int AlreadyInWorkspaceCount,
    IReadOnlyList<ReferenceImportCandidatePreviewDto> Candidates,
    IReadOnlyList<string> FileWarnings,
    string? ErrorMessage = null);

public sealed record DuplicateReferenceGroupDto(
    string MatchReason,
    IReadOnlyList<WorkspaceReferenceDto> References);

public sealed record MergeReferencesPreviewDto(
    WorkspaceReferenceDto PrimaryReference,
    IReadOnlyList<WorkspaceReferenceDto> SecondaryReferences,
    int PreservedCitationsCount,
    int PreservedAttachmentsCount,
    int PreservedNotesCount,
    int PreservedChunksCount,
    IReadOnlyList<string> MergeNotes);

public sealed record MergeReferencesResult(
    bool Succeeded,
    Guid PrimaryReferenceId,
    int MergedCount,
    int ReassignedCitationsCount,
    string? ErrorMessage = null);

public sealed record ScholarlyMetadataCandidateDto(
    string ProviderName,
    string Title,
    AcademicSourceType SourceType,
    IReadOnlyList<ReferenceAuthorInput> Authors,
    int? PublicationYear,
    string? JournalOrConference,
    string? Publisher,
    string? Volume,
    string? Issue,
    string? PageRange,
    string? Doi,
    string? Isbn,
    string? Issn,
    string? Url,
    string? Abstract,
    double MatchConfidence);

public sealed record DocumentCitationAnchorDto(
    Guid Id,
    Guid WorkspaceId,
    Guid ResearchDocumentId,
    Guid ResearchDocumentSectionId,
    string SectionHeading,
    Guid? ReferenceId,
    string? ReferenceTitle,
    string CitationGroupKey,
    string? Locator,
    bool IsNarrative,
    int PositionOrder,
    Guid? EvidenceRefId,
    string? ClaimExcerpt,
    bool IsAiGenerated,
    string FormattedInTextLabel,
    bool IsBroken);

public sealed record InsertDocumentCitationRequest(
    Guid WorkspaceId,
    Guid SectionId,
    IReadOnlyList<Guid> ReferenceIds,
    string? Locator = null,
    bool IsNarrative = false,
    int? PositionOrder = null,
    Guid? EvidenceRefId = null,
    string? ClaimExcerpt = null,
    bool IsAiGenerated = false);

public sealed record UpdateDocumentCitationRequest(
    Guid WorkspaceId,
    Guid AnchorId,
    string? Locator,
    bool IsNarrative);

public sealed record FormattedBibliographyEntryDto(
    Guid ReferenceId,
    int? AssignedNumber,
    string? YearSuffix,
    string FormattedEntry,
    string InTextSample,
    int CitationCount,
    bool HasAttachedEvidence,
    bool HasIncompleteMetadata,
    EvidenceVerificationStatus VerificationStatus);

public sealed record DocumentBibliographyReportDto(
    Guid WorkspaceId,
    Guid DocumentId,
    CitationStyleOption CitationStyle,
    IReadOnlyList<FormattedBibliographyEntryDto> CitedReferences,
    IReadOnlyList<WorkspaceReferenceDto> UncitedReferences,
    IReadOnlyList<FormattedBibliographyEntryDto> WorksConsulted,
    IReadOnlyList<WorkspaceReferenceDto> MissingMetadataReferences,
    IReadOnlyList<WorkspaceReferenceDto> MissingSourceEvidenceReferences,
    IReadOnlyList<DocumentCitationAnchorDto> BrokenCitationAnchors,
    IReadOnlyList<DuplicateReferenceGroupDto> DuplicateGroups,
    IReadOnlyList<WorkspaceReferenceDto> ReferencesRequiringReview,
    string FormattedBibliographyText);

/// <summary>
/// Deterministic citation and bibliography formatting engine supporting IEEE, APA 7th Edition,
/// Harvard (Cite Them Right UK variant), and Vancouver.
/// </summary>
public interface ICitationFormattingEngine
{
    string SupportedHarvardVariantNote { get; }

    string FormatInTextCitationGroup(
        CitationStyleOption style,
        IReadOnlyList<(WorkspaceReferenceDto Reference, int? AssignedNumber, string? YearSuffix, string? Locator)> items,
        bool isNarrative = false);

    string FormatBibliographyEntry(
        CitationStyleOption style,
        WorkspaceReferenceDto reference,
        int? assignedNumber = null,
        string? yearSuffix = null);

    /// <summary>
    /// Computes deterministic same-author-same-year suffixes ("a", "b", "c") for author-date styles (APA 7th / Harvard).
    /// </summary>
    IReadOnlyDictionary<Guid, string> ComputeAuthorYearDisambiguationSuffixes(
        IReadOnlyList<WorkspaceReferenceDto> citedReferences);
}

public interface IScholarlyMetadataEnrichmentService
{
    Task<IReadOnlyList<ScholarlyMetadataCandidateDto>> SearchAsync(
        string query,
        CancellationToken cancellationToken = default);
}

public interface IUnifiedReferenceLibraryService
{
    Task<IReadOnlyList<WorkspaceReferenceDto>> ListForWorkspaceAsync(
        Guid workspaceId,
        string? searchQuery = null,
        AcademicSourceType? typeFilter = null,
        CancellationToken cancellationToken = default);

    Task<WorkspaceReferenceDto?> GetByIdAsync(Guid workspaceId, Guid referenceId, CancellationToken cancellationToken = default);

    Task<WorkspaceReferenceDto> SaveReferenceAsync(SaveReferenceRequest request, CancellationToken cancellationToken = default);

    /// <summary>Deletes a reference ONLY if it is uncited or explicitly confirmed; never silently deletes cited references.</summary>
    Task DeleteReferenceAsync(Guid workspaceId, Guid referenceId, bool forceDeleteCited = false, CancellationToken cancellationToken = default);

    Task<WorkspaceReferenceImportPreviewDto> PreviewImportFileAsync(Guid workspaceId, string filePath, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<WorkspaceReferenceDto>> CommitImportAsync(
        Guid workspaceId,
        IReadOnlyList<ReferenceImportCandidatePreviewDto> selectedCandidates,
        string detectedFormat,
        CancellationToken cancellationToken = default);

    Task<string> ExportBibTeXAsync(Guid workspaceId, IReadOnlyList<Guid>? referenceIds = null, CancellationToken cancellationToken = default);

    Task<string> ExportRisAsync(Guid workspaceId, IReadOnlyList<Guid>? referenceIds = null, CancellationToken cancellationToken = default);

    Task<string> ExportEndNoteXmlAsync(Guid workspaceId, IReadOnlyList<Guid>? referenceIds = null, CancellationToken cancellationToken = default);

    Task<WorkspaceReferenceDto> UpdateReferenceScopesAsync(
        Guid workspaceId,
        Guid referenceId,
        bool groundsResearchDesign,
        bool activeInReportCitations,
        ReferenceRelevanceStatus relevance,
        string? citationKey = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DuplicateReferenceGroupDto>> DetectDuplicatesAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    Task<MergeReferencesPreviewDto> PreviewMergeAsync(Guid workspaceId, Guid primaryReferenceId, IReadOnlyList<Guid> secondaryReferenceIds, CancellationToken cancellationToken = default);

    Task<MergeReferencesResult> MergeReferencesAsync(Guid workspaceId, Guid primaryReferenceId, IReadOnlyList<Guid> secondaryReferenceIds, CancellationToken cancellationToken = default);

    Task<WorkspaceReferenceDto> ApplyEnrichmentCandidateAsync(
        Guid workspaceId,
        Guid referenceId,
        ScholarlyMetadataCandidateDto candidate,
        bool overwriteNonEmptyFields = false,
        CancellationToken cancellationToken = default);

    ReferenceMetadataCompletenessDto EvaluateCompleteness(AcademicSource source);
}

public interface IDocumentCitationService
{
    Task<CitationStyleOption> GetDocumentCitationStyleAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    Task<DocumentBibliographyReportDto> SetDocumentCitationStyleAsync(Guid workspaceId, CitationStyleOption style, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DocumentCitationAnchorDto>> ListSectionCitationsAsync(Guid workspaceId, Guid sectionId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DocumentCitationAnchorDto>> InsertCitationGroupAsync(InsertDocumentCitationRequest request, CancellationToken cancellationToken = default);

    Task<DocumentCitationAnchorDto> UpdateCitationAsync(UpdateDocumentCitationRequest request, CancellationToken cancellationToken = default);

    Task RemoveCitationAsync(Guid workspaceId, Guid anchorId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves dynamic numbering (first-occurrence across assembled document order) or author-date labels
    /// and generates the complete bibliography &amp; diagnostic report.
    /// </summary>
    Task<DocumentBibliographyReportDto> BuildBibliographyReportAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Synchronizes all inline structured citation runs (StructuredInlineRun.CitationAnchorId) across every
    /// document section with their latest dynamically formatted labels without rewriting unrelated prose.
    /// </summary>
    Task<int> RefreshInlineCitationsAsync(Guid workspaceId, CancellationToken cancellationToken = default);
}
