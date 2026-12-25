using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Export;

namespace SkiliteScholar.Application.Export;

/// <summary>
/// Full baseline section text and paragraphs retained locally in DocumentExportSnapshot.BaselineFullContentJson
/// so genuine three-way comparison can reconstruct the common ancestor accurately.
/// </summary>
public sealed record ExportBaselineSectionRecord(
    Guid SectionId,
    Guid? ParentSectionId,
    string DisplayNumber,
    string Title,
    string FullHeading,
    int NestingLevel,
    int DisplayOrder,
    string PlainText,
    IReadOnlyList<string> Paragraphs,
    IReadOnlyList<StructuredBlock> Blocks);

public sealed record WordDiffTokenDto(
    string Kind, // "Unchanged" | "Added" | "Removed"
    string Text);

public sealed record ParagraphComparisonItemDto(
    string ChangeKey,
    Guid? TargetSectionId,
    string SectionHeading,
    int ParagraphIndex,
    ThreeWayChangeKind ChangeKind,
    bool IsFormattingOnly,
    bool IsMovedParagraph,
    bool IsWordTrackedRevision,
    string? BaselineText,
    string? CurrentText,
    string? ExternalText,
    string? ProposedMergedText,
    MergeDecisionKind ProposedDecision,
    bool IsBlockedFromBulkAccept,
    string? BlockReason,
    IReadOnlyList<WordDiffTokenDto> WordDiffTokens);

public sealed record StructuralChangeItemDto(
    string ChangeKey,
    string ChangeType, // "AddedSection" | "RemovedSection" | "RenamedSection" | "ReorderedSection" | "HierarchyChanged"
    Guid? TargetSectionId,
    string? BaselineHeading,
    string? CurrentHeading,
    string? ExternalHeading,
    ImportConfidenceLevel Confidence,
    string Explanation);

public sealed record TableComparisonItemDto(
    string ChangeKey,
    Guid? TableAnchorId,
    string SectionHeading,
    string TableCaption,
    bool IsStatisticalTable,
    string ChangeSummary,
    int AddedRows,
    int RemovedRows,
    int ModifiedCells,
    bool HasHeaderChanges,
    IReadOnlyList<StatisticalDiscrepancyDto> StatisticalDiscrepancies);

public sealed record FigureComparisonItemDto(
    string ChangeKey,
    Guid? FigureAnchorId,
    string SectionHeading,
    string Caption,
    string Status, // "Unchanged" | "ReplacedImage" | "AddedImage" | "RemovedImage" | "CaptionChanged"
    string Explanation);

public sealed record CitationComparisonItemDto(
    string ChangeKey,
    Guid? AnchorId,
    Guid? ReferenceId,
    string SectionHeading,
    string DisplayText,
    DocxCitationKind Kind,
    string ChangeStatus, // "Unchanged" | "Added" | "Removed" | "Moved" | "ExternalUnlinked" | "Conflict"
    string? WarningMessage);

public sealed record SectionComparisonDto(
    int SectionOrder,
    Guid? TargetSectionId,
    string? BaselineHeading,
    string? CurrentHeading,
    string? ExternalHeading,
    ImportConfidenceLevel MatchConfidence,
    ThreeWayChangeKind OverallChangeKind,
    bool IsNewInExternal,
    bool IsMissingInExternal,
    bool IsReordered,
    bool IsRenamed,
    IReadOnlyList<ParagraphComparisonItemDto> Paragraphs);

public sealed record CompareExternalDocxRequest(
    Guid WorkspaceId,
    string ExternalFilePath,
    TrackedChangeImportMode TrackedChangeMode = TrackedChangeImportMode.AcceptFinalVisible,
    Guid? ExplicitBaselineSnapshotId = null);

public sealed record CompareRevisionsRequest(
    Guid WorkspaceId,
    Guid LeftVersionId,
    Guid? RightVersionId = null); // null => compare against current active manuscript

public sealed record DocumentComparisonResultDto(
    bool Succeeded,
    DocumentComparisonMode EffectiveMode,
    string ModeExplanation,
    Guid WorkspaceId,
    Guid ResearchDocumentId,
    int CurrentDocumentConcurrencyVersion,
    Guid? BaselineExportSnapshotId,
    int? BaselineDocumentRevision,
    string ExternalSourceLabel,
    string ExternalFileSha256,
    bool HasCrossWorkspaceMetadata,
    int TotalChanges,
    int SubstantiveChangeCount,
    int FormattingOnlyChangeCount,
    int ConflictCount,
    int StatisticalDiscrepancyCount,
    int CitationWarningCount,
    IReadOnlyList<StructuralChangeItemDto> StructuralChanges,
    IReadOnlyList<SectionComparisonDto> Sections,
    IReadOnlyList<TableComparisonItemDto> TableChanges,
    IReadOnlyList<FigureComparisonItemDto> FigureChanges,
    IReadOnlyList<CitationComparisonItemDto> CitationChanges,
    IReadOnlyList<WordCommentSummaryDto> SupervisorComments,
    IReadOnlyList<TrackedChangeSummaryDto> TrackedChanges,
    IReadOnlyList<string> Warnings,
    string? ErrorMessage = null);

public sealed record MergeChangeDecisionDto(
    string ChangeKey,
    MergeDecisionKind Decision,
    string? ManualResolvedText = null,
    string? DecisionNote = null);

public sealed record MergePreviewRequest(
    Guid WorkspaceId,
    string ExternalFilePath,
    TrackedChangeImportMode TrackedChangeMode,
    IReadOnlyList<MergeChangeDecisionDto> Decisions,
    bool BulkAcceptSafeNonConflicting = false);

public sealed record MergePreviewDto(
    bool CanCommit,
    DocumentComparisonMode EffectiveMode,
    int CurrentDocumentConcurrencyVersion,
    Guid? BaselineExportSnapshotId,
    string ExternalSourceLabel,
    int AcceptedCount,
    int RejectedCount,
    int CombinedCount,
    int ManualResolutionCount,
    int DeferredCount,
    int UnresolvedConflictCount,
    int StatisticalWarningCount,
    int CitationWarningCount,
    IReadOnlyList<string> BlockingErrors,
    IReadOnlyList<string> AcademicConsistencyWarnings,
    IReadOnlyList<string> ProposedSectionSummaries);

public sealed record CommitDocumentMergeRequest(
    Guid WorkspaceId,
    string ExternalFilePath,
    int ExpectedDocumentConcurrencyVersion,
    TrackedChangeImportMode TrackedChangeMode,
    IReadOnlyList<MergeChangeDecisionDto> Decisions,
    bool BulkAcceptSafeNonConflicting = false,
    string? RevisionLabel = null,
    Guid? ComparisonSessionId = null,
    bool ConfirmProceedWithWarnings = false);

public sealed record CommitDocumentMergeResultDto(
    bool Succeeded,
    Guid? MergeHistoryId,
    Guid? PreMergeVersionId,
    Guid? PostMergeVersionId,
    int UpdatedSectionCount,
    int AddedSectionCount,
    int AcceptedCount,
    int RejectedCount,
    int ManualResolutionCount,
    int DeferredCount,
    int FlaggedTraceabilityCount,
    IReadOnlyList<string> Warnings,
    string? ErrorMessage = null);

public sealed record SaveComparisonSessionRequest(
    Guid WorkspaceId,
    Guid? ExistingSessionId,
    string SessionTitle,
    DocumentComparisonMode ComparisonMode,
    Guid? BaselineExportSnapshotId,
    string ExternalFilePath,
    string ExternalFileName,
    string ExternalFileSha256,
    int DocumentConcurrencyVersionAtComparison,
    IReadOnlyList<MergeChangeDecisionDto> Decisions);

public sealed record ComparisonSessionSummaryDto(
    Guid Id,
    Guid WorkspaceId,
    string SessionTitle,
    DocumentComparisonMode ComparisonMode,
    string ExternalFileName,
    int DocumentConcurrencyVersionAtComparison,
    bool IsStaleAgainstCurrentManuscript,
    ComparisonSessionStatus Status,
    int DecisionCount,
    DateTimeOffset UpdatedUtc);

public sealed record LoadedComparisonSessionDto(
    ComparisonSessionSummaryDto Summary,
    string ExternalFilePath,
    Guid? BaselineExportSnapshotId,
    IReadOnlyList<MergeChangeDecisionDto> Decisions);

public sealed record SupervisorFeedbackDto(
    Guid Id,
    Guid WorkspaceId,
    Guid? TargetSectionId,
    Guid? LinkedObjectiveId,
    string ExternalCommentId,
    string Author,
    DateTimeOffset? CommentDateUtc,
    string SectionHeading,
    string ParagraphExcerpt,
    string CommentText,
    bool IsImportedSupervisorComment,
    SupervisorFeedbackStatus Status,
    string ResolutionNotes,
    string? LinkedChangeKey,
    DateTimeOffset UpdatedUtc);

public sealed record UpdateSupervisorFeedbackRequest(
    Guid WorkspaceId,
    Guid FeedbackId,
    SupervisorFeedbackStatus Status,
    string ResolutionNotes,
    Guid? LinkedObjectiveId = null,
    string? LinkedChangeKey = null);

public sealed record DocumentMergeHistorySummaryDto(
    Guid Id,
    Guid WorkspaceId,
    DocumentComparisonMode ComparisonMode,
    string ExternalFileName,
    int PreMergeDocumentRevision,
    int PostMergeDocumentRevision,
    Guid? PreMergeVersionId,
    Guid? PostMergeVersionId,
    int AcceptedCount,
    int RejectedCount,
    int ManualResolutionCount,
    int DeferredCount,
    int StatisticalWarningCount,
    int CitationWarningCount,
    DateTimeOffset MergedUtc);

public sealed record AiReconciliationSuggestionRequest(
    Guid WorkspaceId,
    string SectionHeading,
    string? BaselineText,
    string CurrentText,
    string ExternalText,
    string? SupervisorComment = null);

public sealed record AiReconciliationSuggestionResult(
    bool Succeeded,
    string? SuggestedText,
    string? Rationale,
    string? ModelUsed,
    string? ErrorMessage = null);

/// <summary>
/// Phase 6 deterministic document comparison, three-way merging, conflict resolution,
/// supervisor feedback management, and auditable merge history service.
/// All deterministic comparison, merging, and history operations run 100% offline.
/// </summary>
public interface IDocumentComparisonService
{
    Task<DocumentComparisonResultDto> CompareWithExternalDocxAsync(
        CompareExternalDocxRequest request,
        CancellationToken ct = default);

    Task<DocumentComparisonResultDto> CompareRevisionsAsync(
        CompareRevisionsRequest request,
        CancellationToken ct = default);

    IReadOnlyList<WordDiffTokenDto> ComputeWordDiff(string leftText, string rightText);

    Task<MergePreviewDto> BuildMergePreviewAsync(
        MergePreviewRequest request,
        CancellationToken ct = default);

    Task<CommitDocumentMergeResultDto> CommitMergeAsync(
        CommitDocumentMergeRequest request,
        CancellationToken ct = default);

    Task<ComparisonSessionSummaryDto> SaveComparisonSessionAsync(
        SaveComparisonSessionRequest request,
        CancellationToken ct = default);

    Task<IReadOnlyList<ComparisonSessionSummaryDto>> ListComparisonSessionsAsync(
        Guid workspaceId,
        CancellationToken ct = default);

    Task<LoadedComparisonSessionDto?> LoadComparisonSessionAsync(
        Guid workspaceId,
        Guid sessionId,
        CancellationToken ct = default);

    Task<IReadOnlyList<SupervisorFeedbackDto>> SyncAndListSupervisorFeedbackAsync(
        Guid workspaceId,
        IReadOnlyList<WordCommentSummaryDto>? importedComments = null,
        Guid? comparisonSessionId = null,
        CancellationToken ct = default);

    Task<SupervisorFeedbackDto> UpdateSupervisorFeedbackAsync(
        UpdateSupervisorFeedbackRequest request,
        CancellationToken ct = default);

    Task<string> GenerateSupervisorCorrectionSummaryAsync(
        Guid workspaceId,
        CancellationToken ct = default);

    Task<IReadOnlyList<DocumentMergeHistorySummaryDto>> ListMergeHistoryAsync(
        Guid workspaceId,
        CancellationToken ct = default);

    Task<AiReconciliationSuggestionResult> SuggestAiReconciliationAsync(
        AiReconciliationSuggestionRequest request,
        CancellationToken ct = default);
}
