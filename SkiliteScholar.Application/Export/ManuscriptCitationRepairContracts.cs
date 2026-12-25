namespace SkiliteScholar.Application.Export;

/// <summary>
/// Represents a single unresolved internal evidence marker (e.g. [E1], [E2]) discovered in an
/// existing manuscript section, along with its surrounding sentence and any saved generation provenance.
/// </summary>
public sealed record UnresolvedManuscriptCitationDto(
    Guid SectionId,
    string SectionHeading,
    string Marker,
    int EvidenceOrdinal,
    string SurroundingExcerpt,
    string? ProvenanceHint);

public sealed record ApprovedCitationRepairItem(
    Guid SectionId,
    int EvidenceOrdinal,
    Guid TargetReferenceId);

public sealed record ApplyCitationRepairsRequest(
    Guid WorkspaceId,
    IReadOnlyList<ApprovedCitationRepairItem> ApprovedRepairs);

public sealed record ApplyCitationRepairsResult(
    bool Succeeded,
    int RepairedMarkersCount,
    int SectionsUpdatedCount,
    int RemainingUnresolvedCount,
    string SummaryMessage);

public interface IManuscriptCitationRepairService
{
    Task<IReadOnlyList<UnresolvedManuscriptCitationDto>> ScanUnresolvedCitationsAsync(
        Guid workspaceId,
        CancellationToken ct = default);

    Task<ApplyCitationRepairsResult> ApplyApprovedRepairsAsync(
        ApplyCitationRepairsRequest request,
        CancellationToken ct = default);
}
