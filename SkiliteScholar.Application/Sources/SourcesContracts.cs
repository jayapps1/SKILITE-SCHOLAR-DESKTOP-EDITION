using SkiliteScholar.Domain.Sources;

namespace SkiliteScholar.Application.Sources;

public sealed class SourceConcurrencyException(string message) : Exception(message);

public sealed record AcademicAuthorDto(
    Guid Id,
    string DisplayName,
    string? FamilyName,
    string? GivenName,
    bool IsOrganization,
    int DisplayOrder,
    bool IsEditor = false);

public sealed record SourceAttachmentDto(
    Guid Id,
    Guid SourceRevisionId,
    string OriginalFileName,
    string StoredFileName,
    string FileExtension,
    string MimeType,
    long SizeBytes,
    string ContentHash,
    bool IsCurrent,
    DateTime UploadedUtc);

public sealed record SourceRevisionDto(
    Guid Id,
    int RevisionNumber,
    string ContentHash,
    string OriginalFileName,
    string StoredFileName,
    string? ChangeSummary,
    DateTime CreatedUtc);

public sealed record DocumentLocationEntry(
    string Label,
    int? PageNumber,
    string? Heading,
    int CharacterOffset);

public sealed record ExtractedDocumentDto(
    Guid Id,
    Guid SourceRevisionId,
    string ExtractorName,
    string FullText,
    int PageCount,
    int CharacterCount,
    int EstimatedTokenCount,
    bool HasReadableText,
    IReadOnlyList<DocumentLocationEntry> Locations,
    string? WarningsSummary,
    DateTime ExtractedUtc);

public sealed record DocumentChunkDto(
    Guid Id,
    Guid AcademicSourceId,
    Guid SourceRevisionId,
    int ChunkOrder,
    string Text,
    int? PageNumber,
    string LocationLabel,
    string? RelevantHeading,
    string ContentHash,
    int EstimatedTokenCount,
    string ChunkingConfigVersion);

public sealed record AcademicSourceSummaryDto(
    Guid Id,
    Guid WorkspaceId,
    string Title,
    string AuthorsDisplay,
    int? PublicationYear,
    AcademicSourceType SourceType,
    string? JournalOrConference,
    string? Doi,
    MetadataProvenance MetadataProvenance,
    DocumentProcessingStatus ProcessingStatus,
    SemanticIndexingStatus SemanticIndexingStatus,
    SourceLifecycleStatus LifecycleStatus,
    bool HasAttachment,
    string? OriginalFileName,
    int ChunkCount,
    IReadOnlyList<string> Tags,
    DateTime CreatedUtc,
    DateTime UpdatedUtc);

public sealed record AcademicSourceDetailDto(
    Guid Id,
    Guid WorkspaceId,
    string Title,
    int? PublicationYear,
    string? PublicationDate,
    AcademicSourceType SourceType,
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
    string? Abstract,
    string? Keywords,
    string? Language,
    string? Institution,
    string? AccessDate,
    string? UserNotes,
    MetadataProvenance MetadataProvenance,
    DocumentProcessingStatus ProcessingStatus,
    string? ProcessingError,
    SemanticIndexingStatus SemanticIndexingStatus,
    SourceLifecycleStatus LifecycleStatus,
    Guid? CurrentRevisionId,
    bool IsCitedInDocuments,
    bool IsWorkspaceArchived,
    int ConcurrencyVersion,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    string? ManagedFileFullPath,
    IReadOnlyList<AcademicAuthorDto> Authors,
    IReadOnlyList<string> Tags,
    IReadOnlyList<SourceAttachmentDto> Attachments,
    IReadOnlyList<SourceRevisionDto> Revisions,
    ExtractedDocumentDto? CurrentExtractedDocument,
    int CurrentChunkCount);

public sealed record SaveAcademicSourceMetadataRequest(
    string Title,
    int? PublicationYear,
    string? PublicationDate,
    AcademicSourceType SourceType,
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
    string? Abstract,
    string? Keywords,
    string? Language,
    string? Institution,
    string? AccessDate,
    string? UserNotes,
    MetadataProvenance MetadataProvenance,
    IReadOnlyList<AcademicAuthorDto> Authors,
    IReadOnlyList<string> Tags,
    int ExpectedConcurrencyVersion = 0,
    string? ArticleNumber = null);

public enum DuplicateMatchKind
{
    None = 0,
    ExactFileHash = 1,
    ExactDoi = 2,
    ExactIsbn = 3,
    ProbableMetadata = 4
}

public sealed record DuplicateMatchInfo(
    DuplicateMatchKind MatchKind,
    Guid ExistingSourceId,
    string ExistingTitle,
    int? ExistingYear,
    bool ExistingHasAttachment,
    string Reason);

public sealed record SourceImportItemResult(
    string SourceFilePath,
    bool Succeeded,
    bool SkippedAsDuplicate,
    Guid? AcademicSourceId,
    DocumentProcessingStatus Status,
    DuplicateMatchInfo? DuplicateMatch,
    string? ErrorMessage);

public sealed record SourceImportProgress(
    int CompletedCount,
    int TotalCount,
    string CurrentFileName,
    string StageMessage);

public sealed record SourceSearchFilter(
    string? Query = null,
    AcademicSourceType? SourceType = null,
    int? PublicationYear = null,
    DocumentProcessingStatus? ProcessingStatus = null,
    string? Tag = null,
    bool IncludeArchived = false,
    string SortBy = "UpdatedDesc");

// Reference Import (BibTeX & RIS)
public sealed record ParsedReferenceCandidate(
    Guid TempId,
    string RawFormat,
    string? CitationKey,
    SaveAcademicSourceMetadataRequest Metadata,
    bool IsValid,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> MissingFields,
    DuplicateMatchInfo? DuplicateMatch,
    bool IsSelected = true);

public sealed record ReferenceImportPreviewResult(
    bool Succeeded,
    string FormatName,
    string FileName,
    IReadOnlyList<ParsedReferenceCandidate> Candidates,
    IReadOnlyList<string> FileWarnings,
    string? ErrorMessage);

// Document extraction contract
public sealed record DocumentExtractionResult(
    bool Succeeded,
    bool HasReadableText,
    string ExtractorName,
    string FullText,
    int PageCount,
    IReadOnlyList<ExtractedTextSegment> Segments,
    IReadOnlyList<DocumentLocationEntry> Locations,
    string? InferredTitle,
    string? InferredAuthor,
    int? InferredYear,
    IReadOnlyList<string> Warnings,
    string? ErrorMessage);

// Research Notes
public sealed record ResearchNoteDto(
    Guid Id,
    Guid WorkspaceId,
    Guid? AcademicSourceId,
    string? SourceTitle,
    string Title,
    string Content,
    ResearchNoteKind NoteKind,
    string? QuotedPassage,
    string? PageOrLocation,
    string? AttributionText,
    Guid? LinkedObjectiveId,
    Guid? LinkedTemplateSectionId,
    DateTime CreatedUtc,
    DateTime UpdatedUtc);

public sealed record SaveResearchNoteRequest(
    Guid? AcademicSourceId,
    string Title,
    string Content,
    ResearchNoteKind NoteKind,
    string? QuotedPassage,
    string? PageOrLocation,
    string? AttributionText,
    Guid? LinkedObjectiveId,
    Guid? LinkedTemplateSectionId);

// Project Evidence
public sealed record ProjectEvidenceDto(
    Guid Id,
    Guid WorkspaceId,
    string Title,
    ProjectEvidenceCategory Category,
    string? Description,
    IReadOnlyList<string> Tags,
    string OriginalFileName,
    string StoredFileName,
    string FileExtension,
    string MimeType,
    long SizeBytes,
    string ContentHash,
    DateTime? CaptureOrCreationDate,
    Guid? LinkedObjectiveId,
    Guid? LinkedTemplateSectionId,
    EvidenceVerificationStatus VerificationStatus,
    string? VerificationNotes,
    bool IncludeInAiContext,
    bool ContainsLikelySecrets,
    string? SecretWarningSummary,
    string? ExtractedTextPreview,
    int? ImageWidth,
    int? ImageHeight,
    SourceLifecycleStatus LifecycleStatus,
    bool IsWorkspaceArchived,
    string ManagedFileFullPath,
    int ConcurrencyVersion,
    DateTime CreatedUtc,
    DateTime UpdatedUtc);

public sealed record ImportProjectEvidenceRequest(
    string SourceFilePath,
    string? Title,
    ProjectEvidenceCategory Category,
    string? Description,
    IReadOnlyList<string> Tags,
    DateTime? CaptureOrCreationDate,
    Guid? LinkedObjectiveId,
    Guid? LinkedTemplateSectionId,
    bool IncludeInAiContext = true,
    string? ExpectedContentHash = null);

public sealed record UpdateProjectEvidenceRequest(
    string Title,
    ProjectEvidenceCategory Category,
    string? Description,
    IReadOnlyList<string> Tags,
    DateTime? CaptureOrCreationDate,
    Guid? LinkedObjectiveId,
    Guid? LinkedTemplateSectionId,
    EvidenceVerificationStatus VerificationStatus,
    string? VerificationNotes,
    bool IncludeInAiContext,
    int ExpectedConcurrencyVersion = 0);

public sealed record CsvPreviewTable(
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    int TotalRowsInspected,
    bool WasTruncated);

// Workspace Library Statistics (for Dashboard & Workspace Overview)
public sealed record WorkspaceLibraryStatsDto(
    int TotalSources,
    int FullTextSources,
    int MetadataOnlySources,
    int ProcessedSources,
    int FailedSources,
    int TextUnavailableSources,
    int TotalChunks,
    int TotalNotes,
    int TotalEvidence,
    long SourcesStorageBytes,
    long EvidenceStorageBytes);

// Future RAG Preparation Contracts (Phase 6 consumes these; no embeddings/OpenAI in Phase 5)
public sealed record RagSourceChunkRecord(
    Guid WorkspaceId,
    Guid SourceId,
    Guid SourceRevisionId,
    string SourceTitle,
    string AuthorsDisplay,
    int? PublicationYear,
    string? Doi,
    Guid ChunkId,
    int ChunkOrder,
    string ExtractedPassage,
    int? PageNumber,
    string LocationLabel,
    string? RelevantHeading,
    string ContentHash,
    int EstimatedTokenCount,
    DocumentProcessingStatus ProcessingStatus,
    SemanticIndexingStatus SemanticIndexingStatus);

public sealed record RagProjectEvidenceRecord(
    Guid WorkspaceId,
    Guid EvidenceId,
    string Title,
    ProjectEvidenceCategory Category,
    string? Description,
    string OriginalFileName,
    string? ExtractedTextPreview,
    Guid? LinkedObjectiveId,
    Guid? LinkedTemplateSectionId,
    bool ContainsLikelySecrets,
    bool IsVisualEvidence = false,
    IReadOnlyList<Guid>? AssociatedDocumentSectionIds = null,
    string? VisualContextSummary = null,
    string? AssetRevisionHash = null);

public interface IDocumentTextExtractor
{
    bool CanHandleExtension(string extension);
    Task<DocumentExtractionResult> ExtractAsync(string filePath, CancellationToken cancellationToken = default);
}

public interface IReferenceMetadataParser
{
    Task<ReferenceImportPreviewResult> ParseFileAsync(string filePath, CancellationToken cancellationToken = default);
    Task<ReferenceImportPreviewResult> ParseTextAsync(string rawContent, string? formatHint = null, CancellationToken cancellationToken = default);
}

public interface IAcademicSourceService
{
    Task<IReadOnlyList<AcademicSourceSummaryDto>> SearchAsync(Guid workspaceId, SourceSearchFilter? filter = null, CancellationToken cancellationToken = default);
    Task<AcademicSourceDetailDto?> GetByIdAsync(Guid workspaceId, Guid sourceId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DocumentChunkDto>> GetCurrentChunksAsync(Guid workspaceId, Guid sourceId, CancellationToken cancellationToken = default);
    Task<AcademicSourceDetailDto> CreateManualReferenceAsync(Guid workspaceId, SaveAcademicSourceMetadataRequest request, CancellationToken cancellationToken = default);
    Task<AcademicSourceDetailDto> UpdateMetadataAsync(Guid workspaceId, Guid sourceId, SaveAcademicSourceMetadataRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SourceImportItemResult>> ImportFilesAsync(
        Guid workspaceId,
        IReadOnlyList<string> filePaths,
        bool allowDuplicateImport = false,
        IProgress<SourceImportProgress>? progress = null,
        CancellationToken cancellationToken = default);
    Task<SourceImportItemResult> ImportFileWithOriginalNameAsync(
        Guid workspaceId,
        string filePath,
        string? originalFileNameOverride = null,
        bool allowDuplicateImport = false,
        CancellationToken cancellationToken = default);
    Task<AcademicSourceDetailDto> AttachOrReplaceDocumentAsync(
        Guid workspaceId,
        Guid sourceId,
        string filePath,
        string? changeSummary = null,
        CancellationToken cancellationToken = default);
    Task<AcademicSourceDetailDto> ReprocessSourceAsync(Guid workspaceId, Guid sourceId, CancellationToken cancellationToken = default);
    Task<AcademicSourceDetailDto> ReExtractMetadataAsync(Guid workspaceId, Guid sourceId, bool preserveManualOverrides = true, CancellationToken cancellationToken = default);
    Task<ReferenceImportPreviewResult> PreviewReferenceFileAsync(Guid workspaceId, string filePath, CancellationToken cancellationToken = default);
    Task<ReferenceImportPreviewResult> PreviewReferenceTextAsync(Guid workspaceId, string rawContent, string? formatHint = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AcademicSourceSummaryDto>> CommitReferenceImportAsync(Guid workspaceId, IReadOnlyList<ParsedReferenceCandidate> selectedCandidates, CancellationToken cancellationToken = default);
    Task<AcademicSourceDetailDto> ArchiveSourceAsync(Guid workspaceId, Guid sourceId, CancellationToken cancellationToken = default);
    Task<AcademicSourceDetailDto> RestoreSourceAsync(Guid workspaceId, Guid sourceId, CancellationToken cancellationToken = default);
    Task<string?> DeleteSourcePermanentlyAsync(Guid workspaceId, Guid sourceId, CancellationToken cancellationToken = default);
    Task<WorkspaceLibraryStatsDto> GetWorkspaceStatsAsync(Guid workspaceId, CancellationToken cancellationToken = default);
}

public interface IResearchNoteService
{
    Task<IReadOnlyList<ResearchNoteDto>> ListAsync(Guid workspaceId, Guid? academicSourceId = null, string? query = null, CancellationToken cancellationToken = default);
    Task<ResearchNoteDto> CreateAsync(Guid workspaceId, SaveResearchNoteRequest request, CancellationToken cancellationToken = default);
    Task<ResearchNoteDto> UpdateAsync(Guid workspaceId, Guid noteId, SaveResearchNoteRequest request, CancellationToken cancellationToken = default);
    Task DeleteAsync(Guid workspaceId, Guid noteId, CancellationToken cancellationToken = default);
}

public interface IProjectEvidenceService
{
    Task<IReadOnlyList<ProjectEvidenceDto>> SearchAsync(
        Guid workspaceId,
        string? query = null,
        ProjectEvidenceCategory? category = null,
        bool includeArchived = false,
        CancellationToken cancellationToken = default);
    Task<ProjectEvidenceDto?> GetByIdAsync(Guid workspaceId, Guid evidenceId, CancellationToken cancellationToken = default);
    Task<ProjectEvidenceDto> ImportAsync(Guid workspaceId, ImportProjectEvidenceRequest request, CancellationToken cancellationToken = default);
    Task<ProjectEvidenceDto> UpdateAsync(Guid workspaceId, Guid evidenceId, UpdateProjectEvidenceRequest request, CancellationToken cancellationToken = default);
    Task<ProjectEvidenceDto> ArchiveAsync(Guid workspaceId, Guid evidenceId, CancellationToken cancellationToken = default);
    Task<ProjectEvidenceDto> RestoreAsync(Guid workspaceId, Guid evidenceId, CancellationToken cancellationToken = default);
    Task<string?> DeletePermanentlyAsync(Guid workspaceId, Guid evidenceId, CancellationToken cancellationToken = default);
    Task<CsvPreviewTable?> TryReadCsvPreviewAsync(Guid workspaceId, Guid evidenceId, int maxRows = 100, CancellationToken cancellationToken = default);
}

/// <summary>
/// Read-only RAG preparation service consumed by Phase 6 (Embeddings &amp; Retrieval).
/// Keeps academic literature chunks strictly separated from project implementation evidence.
/// </summary>
public interface IRagPreparationService
{
    Task<IReadOnlyList<RagSourceChunkRecord>> GetReadyAcademicChunksAsync(Guid workspaceId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<RagProjectEvidenceRecord>> GetAiEligibleProjectEvidenceAsync(Guid workspaceId, CancellationToken cancellationToken = default);
}
