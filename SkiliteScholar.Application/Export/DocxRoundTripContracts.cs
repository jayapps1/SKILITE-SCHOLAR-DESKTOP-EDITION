using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Application.Export;

/// <summary>
/// Explicit confidence classification for every section or structural relationship recovered during DOCX reimport.
/// </summary>
public enum ImportConfidenceLevel
{
    ExactIdentityMatch = 0,
    ReliableStructuralMatch = 1,
    SuggestedContentMatch = 2,
    AmbiguousMatch = 3,
    UnmappedContent = 4,
    MissingMetadata = 5,
    UnsupportedContent = 6
}

/// <summary>
/// Explicit researcher choice for how Microsoft Word tracked changes (w:ins / w:del) are represented during reimport.
/// </summary>
public enum TrackedChangeImportMode
{
    /// <summary>Import the final visible text (include w:ins, exclude w:del).</summary>
    AcceptFinalVisible = 0,
    /// <summary>Import the original text prior to tracked edits (exclude w:ins, include w:del).</summary>
    KeepOriginalText = 1
}

/// <summary>
/// Explicit non-destructive import destination chosen by the researcher after reviewing the Import Preview.
/// </summary>
public enum DocxImportActionMode
{
    /// <summary>Capture a pre-import version checkpoint, update mapped manuscript sections, and create a post-import version.</summary>
    ImportAsNewRevision = 0,
    /// <summary>Capture a pre-import version checkpoint and update only researcher-selected chapters/sections.</summary>
    ImportSelectedSections = 1,
    /// <summary>Save the imported manuscript text as a Saved Research Draft without modifying the active manuscript.</summary>
    ImportAsNewDraft = 2
}

public enum DocxCitationKind
{
    SkiliteAnchor = 0,
    WordBuiltInField = 1,
    EndNoteOrExternalField = 2,
    PlainTextReference = 3
}

/// <summary>
/// Minimal, non-sensitive round-trip metadata manifest embedded inside Editable Research Document (.docx) exports
/// via an Open XML Custom XML Part (skilite-roundtrip-v1.xml).
/// Never contains API keys, OAuth credentials, tokens, TOTP secrets, recovery codes, billing data, respondent PII,
/// or absolute local filesystem paths.
/// </summary>
public sealed record DocxRoundTripManifest(
    string SchemaVersion,
    Guid ExportSnapshotId,
    Guid WorkspaceId,
    Guid ResearchDocumentId,
    int DocumentRevision,
    Guid? ActiveTemplateId,
    int ActiveTemplateRevision,
    CitationStyleOption CitationStyle,
    ExportScopeKind ExportScope,
    DateTimeOffset ExportedUtc,
    IReadOnlyList<DocxManifestSectionEntry> Sections,
    IReadOnlyList<DocxManifestCitationEntry> Citations,
    IReadOnlyList<DocxManifestFigureEntry> Figures,
    IReadOnlyList<DocxManifestTableEntry> Tables);

public sealed record DocxManifestSectionEntry(
    Guid SectionId,
    Guid? ParentSectionId,
    string BookmarkName,
    string DisplayNumber,
    string Title,
    string FullHeading,
    int NestingLevel,
    int WordCount,
    string ContentSha256,
    IReadOnlyList<string> ParagraphHashes);

public sealed record DocxManifestCitationEntry(
    Guid AnchorId,
    Guid SectionId,
    Guid? ReferenceId,
    string CitationGroupKey,
    string? Locator,
    bool IsNarrative,
    string FormattedLabel);

public sealed record DocxManifestFigureEntry(
    Guid FigureAnchorId,
    Guid SectionId,
    string FormattedLabel,
    string Caption,
    string? ImageSha256);

public sealed record DocxManifestTableEntry(
    Guid TableAnchorId,
    Guid SectionId,
    string FormattedLabel,
    string Caption,
    bool IsStatisticalOrAnalysisTable,
    string TableContentSha256,
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows);

public sealed record DocxPackageValidationResult(
    bool IsValid,
    long FileSizeBytes,
    long DecompressedBytesEstimate,
    string FileSha256,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings);

public sealed record WordCommentSummaryDto(
    string CommentId,
    string Author,
    DateTimeOffset? DateUtc,
    string Text,
    string TargetSectionHeading,
    string ParagraphExcerpt);

public sealed record TrackedChangeSummaryDto(
    string ChangeKind, // "Insertion" | "Deletion"
    string Author,
    DateTimeOffset? DateUtc,
    string Text,
    string TargetSectionHeading);

public sealed record StatisticalDiscrepancyDto(
    Guid TableAnchorId,
    Guid SectionId,
    string SectionHeading,
    string TableCaption,
    int RowIndex,
    string ColumnHeader,
    string ExpectedValue,
    string ImportedValue,
    string WarningMessage);

public sealed record DetectedCitationDto(
    Guid? AnchorId,
    Guid? ReferenceId,
    string RawDisplayText,
    DocxCitationKind Kind,
    string SectionHeading,
    string Status, // "Preserved" | "Moved" | "Removed" | "ExternalUnlinked" | "Unresolved"
    string? WarningMessage);

public sealed record DetectedFigureChangeDto(
    Guid? FigureAnchorId,
    string SectionHeading,
    string Caption,
    string Status, // "Unchanged" | "ReplacedImage" | "AddedImage" | "MissingImage"
    int WidthPx,
    int HeightPx);

public sealed record DocxRecoveredSectionDto(
    int RecoveredIndex,
    string ImportedHeading,
    string ImportedDisplayNumber,
    int NestingLevel,
    Guid? TargetSectionId,
    string? TargetSectionHeading,
    ImportConfidenceLevel Confidence,
    string MatchReason,
    bool IsSelectedForImport,
    bool IsNewSection,
    bool HasContentChanges,
    int WordCount,
    IReadOnlyList<StructuredBlock> Blocks,
    string PlainText,
    IReadOnlyList<string> Warnings);

public sealed record DocxImportPreviewDto(
    DocxPackageValidationResult Validation,
    string SourceFilePath,
    string SourceFileName,
    string SourceFileSha256,
    bool HasSkiliteMetadata,
    Guid? MatchedExportSnapshotId,
    int? MatchedExportRevision,
    bool IsExternalDocument,
    bool HasCrossWorkspaceMetadata,
    bool IsDuplicateImport,
    DateTimeOffset? PreviousImportUtc,
    TrackedChangeImportMode TrackedChangeMode,
    IReadOnlyList<DocxRecoveredSectionDto> RecoveredSections,
    IReadOnlyList<string> MissingWorkspaceSections,
    IReadOnlyList<WordCommentSummaryDto> Comments,
    IReadOnlyList<TrackedChangeSummaryDto> TrackedChanges,
    IReadOnlyList<DetectedCitationDto> DetectedCitations,
    IReadOnlyList<StatisticalDiscrepancyDto> StatisticalDiscrepancies,
    IReadOnlyList<DetectedFigureChangeDto> FigureChanges,
    IReadOnlyList<string> UnsupportedElements,
    IReadOnlyList<string> Warnings);

public sealed record SectionImportMappingOverride(
    int RecoveredIndex,
    Guid? TargetSectionId,
    bool Include = true,
    bool CreateAsNewSection = false);

public sealed record CommitDocxReimportRequest(
    Guid WorkspaceId,
    string SourceFilePath,
    DocxImportActionMode ActionMode = DocxImportActionMode.ImportAsNewRevision,
    TrackedChangeImportMode TrackedChangeMode = TrackedChangeImportMode.AcceptFinalVisible,
    IReadOnlyList<SectionImportMappingOverride>? SectionOverrides = null,
    string? RevisionLabel = null,
    bool ConfirmProceedWithWarnings = false);

public sealed record CommitDocxReimportResult(
    bool Succeeded,
    Guid? ImportRecordId,
    Guid? PreImportVersionId,
    Guid? PostImportVersionId,
    Guid? CreatedDraftId,
    int UpdatedSectionCount,
    int AddedSectionCount,
    int FlaggedTraceabilityCount,
    IReadOnlyList<string> Warnings,
    string? ErrorMessage = null);

public sealed record DocumentExportSnapshotSummaryDto(
    Guid Id,
    Guid WorkspaceId,
    Guid ResearchDocumentId,
    int DocumentRevision,
    DocxExportMode ExportMode,
    ExportScopeKind ExportScope,
    CitationStyleOption CitationStyle,
    string ExportedFileName,
    string ExportedFileSha256,
    DateTimeOffset CreatedUtc);

public sealed record DocumentRoundTripImportSummaryDto(
    Guid Id,
    Guid WorkspaceId,
    Guid ResearchDocumentId,
    Guid? MatchedExportSnapshotId,
    string SourceFileName,
    string SourceFileSha256,
    bool IsExternalDocument,
    bool HadCrossWorkspaceMetadata,
    string ImportAction,
    Guid? PreImportVersionId,
    Guid? PostImportVersionId,
    int UpdatedSectionCount,
    int AddedSectionCount,
    int CommentsDetectedCount,
    int TrackedChangesDetectedCount,
    int StatisticalDiscrepancyCount,
    DateTimeOffset ImportedUtc);

/// <summary>
/// Phase 5 Round-Trip Integrity service:
/// validates external/editable DOCX packages securely, recovers structure &amp; academic entities
/// with explicit confidence classification, previews changes non-destructively, and commits
/// versioned imports without losing workspace isolation or research integrity.
/// </summary>
public interface IDocxRoundTripService
{
    Task<DocxPackageValidationResult> ValidateDocxPackageAsync(
        string filePath,
        CancellationToken ct = default);

    Task<DocxImportPreviewDto> AnalyzeForImportAsync(
        Guid workspaceId,
        string filePath,
        TrackedChangeImportMode trackedChangeMode = TrackedChangeImportMode.AcceptFinalVisible,
        CancellationToken ct = default);

    Task<CommitDocxReimportResult> CommitReimportAsync(
        CommitDocxReimportRequest request,
        CancellationToken ct = default);

    Task<IReadOnlyList<DocumentExportSnapshotSummaryDto>> ListExportSnapshotsAsync(
        Guid workspaceId,
        CancellationToken ct = default);

    Task<IReadOnlyList<DocumentRoundTripImportSummaryDto>> ListImportHistoryAsync(
        Guid workspaceId,
        CancellationToken ct = default);
}
