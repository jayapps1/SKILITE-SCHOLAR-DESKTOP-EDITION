using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Retrieval;

namespace SkiliteScholar.Application.Writer;

/// <summary>
/// Persisted partial/interrupted AI draft checkpoint stored per (WorkspaceId, SectionId)
/// so received content and request-scoped evidence mappings survive interruptions or application restarts.
/// </summary>
public sealed record DraftGenerationCheckpointDto(
    Guid CheckpointId,
    Guid WorkspaceId,
    Guid SectionId,
    string SectionHeading,
    SectionDraftAction Action,
    string AccumulatedContent,
    IReadOnlyList<EvidenceReferenceDto> RetrievedEvidence,
    string? ModelUsed,
    string? ProviderDisplayName,
    AiCompletionStatus CompletionStatus,
    string? ProviderFinishReason,
    string? InterruptionReason,
    bool StreamingUsed,
    int ReceivedChunkCount,
    bool IsTerminalEventReceived,
    int SectionConcurrencyVersionAtGeneration,
    DateTime CapturedUtc,
    DateTime LastUpdatedUtc,
    Guid ResearcherId = default,
    int? InputTokens = null,
    int? OutputTokens = null,
    decimal? EstimatedCostUsd = null,
    int ContinuationAttemptsUsed = 0,
    string? ContextRevisionHash = null,
    SectionAiDraftRequest? GenerationRequest = null,
    SkiliteScholar.Domain.AI.AiUsageMeasurementKind UsageMeasurementKind = SkiliteScholar.Domain.AI.AiUsageMeasurementKind.Unavailable);

/// <summary>
/// Durable workspace-scoped checkpoint store for interrupted or incomplete AI section drafts.
/// </summary>
public interface IDraftGenerationCheckpointStore
{
    Task SaveCheckpointAsync(DraftGenerationCheckpointDto checkpoint, CancellationToken cancellationToken = default);
    Task<DraftGenerationCheckpointDto?> GetLatestCheckpointAsync(Guid workspaceId, Guid sectionId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DraftGenerationCheckpointDto>> ListWorkspaceCheckpointsAsync(Guid workspaceId, CancellationToken cancellationToken = default);
    Task ClearCheckpointAsync(Guid workspaceId, Guid sectionId, CancellationToken cancellationToken = default);
}
