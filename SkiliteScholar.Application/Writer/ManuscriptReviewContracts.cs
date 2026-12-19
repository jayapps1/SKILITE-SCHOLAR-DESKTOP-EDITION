using SkiliteScholar.Domain.Writer;

namespace SkiliteScholar.Application.Writer;

// ---- Document Version History Contracts ----

public sealed record DocumentVersionSummaryDto(
    Guid Id,
    Guid WorkspaceId,
    Guid ResearchDocumentId,
    Guid? SectionId,
    string? SectionHeading,
    DocumentVersionScope Scope,
    DocumentVersionReason Reason,
    string Label,
    string? ChangeDescription,
    bool IsProtected,
    int WordCount,
    DateTime CreatedUtc);

public sealed record CreateDocumentVersionRequest(
    Guid WorkspaceId,
    Guid? SectionId,
    DocumentVersionScope Scope,
    DocumentVersionReason Reason,
    string Label,
    string? ChangeDescription = null,
    bool IsProtected = false);

public sealed record VersionDiffLineDto(
    string Kind, // "Unchanged" | "Added" | "Removed"
    string Text);

public sealed record VersionComparisonResultDto(
    Guid VersionId,
    string VersionLabel,
    int VersionWordCount,
    int CurrentWordCount,
    int AddedLinesCount,
    int RemovedLinesCount,
    IReadOnlyList<VersionDiffLineDto> DiffLines);

public sealed record RestoreVersionResultDto(
    bool Succeeded,
    Guid NewRestoredVersionId,
    Guid PreRestoreBackupVersionId,
    int RestoredCitationAnchorsCount,
    int UnresolvedHistoricalCitationsCount,
    IReadOnlyList<string> Warnings,
    string? ErrorMessage = null);

public interface IDocumentVersionService
{
    Task<DocumentVersionSummaryDto> CreateCheckpointAsync(CreateDocumentVersionRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DocumentVersionSummaryDto>> ListVersionsAsync(Guid workspaceId, Guid? sectionId = null, CancellationToken cancellationToken = default);
    Task<VersionComparisonResultDto> CompareWithCurrentAsync(Guid workspaceId, Guid versionId, CancellationToken cancellationToken = default);
    Task<RestoreVersionResultDto> RestoreSectionVersionAsync(Guid workspaceId, Guid versionId, CancellationToken cancellationToken = default);
    Task<RestoreVersionResultDto> RestoreDocumentVersionAsync(Guid workspaceId, Guid versionId, CancellationToken cancellationToken = default);
    Task<DocumentVersionSummaryDto> UpdateVersionMetadataAsync(Guid workspaceId, Guid versionId, string label, bool isProtected, CancellationToken cancellationToken = default);
    Task<int> ApplyRetentionPolicyAsync(Guid workspaceId, int maxUnprotectedVersionsToKeep = 30, CancellationToken cancellationToken = default);
}

// ---- Manuscript Review & Consistency Contracts ----

public enum ManuscriptReviewScope
{
    Section = 0,
    Chapter = 1,
    FullManuscript = 2
}

public sealed record ManuscriptReviewFindingDto(
    Guid Id,
    Guid WorkspaceId,
    Guid ResearchDocumentId,
    Guid? SectionId,
    string SectionHeading,
    string Category,
    ReviewSeverity Severity,
    ReviewDetectionMethod DetectionMethod,
    ReviewFindingStatus Status,
    string Explanation,
    string? SupportingEvidence,
    string RecommendedCorrection,
    string? DismissalReason,
    bool IsPotentiallyOutdated,
    DateTime CreatedUtc,
    DateTime UpdatedUtc);

public sealed record ManuscriptReviewSummaryDto(
    Guid WorkspaceId,
    ManuscriptReviewScope Scope,
    int ErrorCount,
    int WarningCount,
    int InfoCount,
    int OpenCount,
    int ResolvedCount,
    int DismissedCount,
    int OutdatedCount,
    IReadOnlyList<ManuscriptReviewFindingDto> Findings,
    DateTime ReviewedUtc);

public sealed record RunAiManuscriptReviewRequest(
    Guid WorkspaceId,
    Guid? SectionId,
    ManuscriptReviewScope Scope,
    bool UserAuthorizedExternalTransmission,
    Guid? PreferredProviderProfileId = null,
    string? ModelOverride = null,
    string? FocusAreas = null);

public interface IManuscriptReviewService
{
    /// <summary>Deterministic offline manuscript &amp; academic consistency review (0 AI credits; available to Guest/Starter/Paid).</summary>
    Task<ManuscriptReviewSummaryDto> RunOfflineReviewAsync(
        Guid workspaceId,
        ManuscriptReviewScope scope = ManuscriptReviewScope.FullManuscript,
        Guid? targetSectionId = null,
        CancellationToken cancellationToken = default);

    /// <summary>Optional AI-powered review returning non-destructive recommendations (respects Guest/Starter/Paid &amp; external consent).</summary>
    Task<ManuscriptReviewSummaryDto> RunAiReviewAsync(
        RunAiManuscriptReviewRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ManuscriptReviewFindingDto>> ListFindingsAsync(
        Guid workspaceId,
        bool includeResolvedAndDismissed = false,
        CancellationToken cancellationToken = default);

    Task<ManuscriptReviewFindingDto> MarkFindingResolvedAsync(Guid workspaceId, Guid findingId, CancellationToken cancellationToken = default);
    Task<ManuscriptReviewFindingDto> DismissFindingAsync(Guid workspaceId, Guid findingId, string reason, CancellationToken cancellationToken = default);
}

// ---- Research Traceability Matrix & Progress Dashboard Contracts ----

public sealed record TraceabilityLinkDto(
    Guid Id,
    Guid WorkspaceId,
    Guid ObjectiveId,
    string ObjectiveStatement,
    Guid? ResearchQuestionId,
    string? ResearchQuestionText,
    Guid? SectionId,
    string? SectionHeading,
    Guid? ReferenceId,
    string? ReferenceTitle,
    Guid? ProjectEvidenceId,
    string? ProjectEvidenceTitle,
    string? RequirementLabel,
    string? FindingOrConclusionSummary,
    Guid? DiagramArtifactId,
    Guid? TestEvidenceArtifactId,
    bool IsConfirmedByResearcher,
    string? Notes,
    DateTime UpdatedUtc);

public sealed record SaveTraceabilityLinkRequest(
    Guid WorkspaceId,
    Guid? LinkId,
    Guid ObjectiveId,
    Guid? ResearchQuestionId = null,
    Guid? SectionId = null,
    Guid? ReferenceId = null,
    Guid? ProjectEvidenceId = null,
    string? RequirementLabel = null,
    string? FindingOrConclusionSummary = null,
    bool IsConfirmedByResearcher = true,
    string? Notes = null);

/// <summary>
/// Real persisted manuscript progress metrics for Workspace Overview (zero fabricated completion percentages or quality scores).
/// Optional template sections are tracked separately so they never distort required section progress.
/// </summary>
public sealed record WorkspaceDocumentProgressDto(
    Guid WorkspaceId,
    int RequiredSectionsCount,
    int CompletedRequiredSectionsCount,
    int SectionsRequiringReviewCount,
    int EmptyRequiredSectionsCount,
    int OptionalSectionsCount,
    int TotalWordCount,
    int CitedReferencesCount,
    int UnresolvedCitationsCount,
    int OpenReviewIssuesCount,
    int TotalObjectivesCount,
    int CoveredObjectivesCount,
    DateTime? LastDocumentModifiedUtc);

public interface IResearchTraceabilityService
{
    Task<IReadOnlyList<TraceabilityLinkDto>> ListMatrixAsync(Guid workspaceId, CancellationToken cancellationToken = default);
    Task<TraceabilityLinkDto> SaveLinkAsync(SaveTraceabilityLinkRequest request, CancellationToken cancellationToken = default);
    Task DeleteLinkAsync(Guid workspaceId, Guid linkId, CancellationToken cancellationToken = default);
    Task<WorkspaceDocumentProgressDto> GetDocumentProgressAsync(Guid workspaceId, CancellationToken cancellationToken = default);
}
