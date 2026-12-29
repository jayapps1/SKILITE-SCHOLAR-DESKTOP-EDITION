namespace SkiliteScholar.Application.Export;

public enum RecoveryFindingSeverity
{
    Info = 0,
    Warning = 1,
    Critical = 2
}

public enum RecoveryConfidence
{
    /// <summary>Deterministic structural or ghost-anchor cleanup that never fabricates citations or deletes authored prose.</summary>
    DeterministicSafe = 0,
    /// <summary>Ambiguous or scholarly judgment item that requires explicit researcher review and confirmation.</summary>
    RequiresResearcherReview = 1
}

public enum RecoveryActionKind
{
    PruneGhostCitationAnchor = 0,
    StripDuplicateLeadingHeading = 1,
    NormalizeSiblingDisplayOrder = 2,
    FlagRawEvidenceMarker = 3,
    FlagBrokenReferenceAnchor = 4,
    FlagInactiveCitedReference = 5,
    FlagMissingFigureAsset = 6,
    FlagIncompleteCitedMetadata = 7,
    FlagHierarchyDefect = 8,
    FlagIncompleteContent = 9,
    FlagMissingArtefact = 10,
    FlagPlaceholderSection = 11,
    FlagCrossSectionRepetition = 12,
    FlagUnconfirmedDecisionConflict = 13,
    FlagEvidenceSufficiencyGap = 14,
    FlagStaleStatisticalResult = 15,
    FlagUnsupportedClaim = 16,
    FlagMissingTable = 17,
    FlagMissingDiagram = 18,
    FlagPublicationIdentityConflict = 19,
    FlagPublicationIdentityUnverified = 20,
    FlagPublicationMetadataQuality = 21,
    FlagNarrativeMetadataReview = 22
}

public sealed record ManuscriptRecoveryFindingDto(
    Guid FindingId,
    RecoveryActionKind ActionKind,
    RecoveryFindingSeverity Severity,
    RecoveryConfidence Confidence,
    Guid? SectionId,
    string SectionHeading,
    string ExistingPreview,
    string ProposedPreview,
    string Reason,
    Guid? TargetEntityId,
    bool CanAutoApply,
    bool RequiresConfirmation);

public sealed record ManuscriptHealthReportDto(
    Guid WorkspaceId,
    Guid ResearchDocumentId,
    int DocumentRevision,
    bool IsHealthy,
    int CriticalCount,
    int WarningCount,
    int AutoFixableCount,
    int ManualReviewCount,
    IReadOnlyList<ManuscriptRecoveryFindingDto> Findings,
    DateTimeOffset AssessedUtc,
    SkiliteScholar.Application.Writer.AcademicIntegrityOverviewDto? IntegrityOverview = null);

public sealed record ApplyManuscriptRecoveryRequest(
    Guid WorkspaceId,
    IReadOnlyList<Guid>? SelectedFindingIds = null,
    bool ApplyAllSafeFixes = false,
    int? ExpectedDocumentRevision = null);

public sealed record ApplyManuscriptRecoveryResultDto(
    bool Succeeded,
    Guid? BackupVersionId,
    int AppliedFixCount,
    int RemainingManualReviewCount,
    int PrunedGhostAnchors,
    int StrippedDuplicateHeadings,
    int NormalizedSiblingOrders,
    string Summary,
    string? ErrorMessage = null);

/// <summary>
/// Non-destructive, revision-aware existing document health assessment and atomic recovery service.
/// Reuses existing ResearchDocument, DocumentVersionService, DocumentHierarchyHelper,
/// DocumentCitationService, and UnifiedReferenceLibraryService without creating parallel engines.
/// </summary>
public interface IManuscriptRecoveryService
{
    Task<ManuscriptHealthReportDto> AssessHealthAndPreviewRecoveryAsync(
        Guid workspaceId,
        CancellationToken ct = default);

    Task<ApplyManuscriptRecoveryResultDto> ApplyRecoveryAsync(
        ApplyManuscriptRecoveryRequest request,
        CancellationToken ct = default);
}
