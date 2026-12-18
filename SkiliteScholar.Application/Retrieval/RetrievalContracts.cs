using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Retrieval;
using SkiliteScholar.Domain.Sources;

namespace SkiliteScholar.Application.Retrieval;

public sealed record IndexingAuthorizationPreview(
    Guid WorkspaceId,
    string WorkspaceTitle,
    int EligibleSourceCount,
    int TotalEligibleChunks,
    int ReusableChunkCount,
    int ChunksToEmbedCount,
    int EstimatedNewTokens,
    AiProviderKind ProviderKind,
    string EmbeddingModelId,
    int EmbeddingModelRevision,
    bool HasApiKeyConfigured,
    decimal? EstimatedCostUsd,
    string PricingNote,
    string PrivacyDisclosure);

public sealed record IndexingProgressUpdate(
    int ProcessedDocuments,
    int TotalDocuments,
    int ChunksEmbedded,
    int ChunksReused,
    int FailedChunks,
    string CurrentStage);

public sealed record EmbeddingIndexJobDto(
    Guid Id,
    Guid WorkspaceId,
    AiProviderKind ProviderKind,
    string EmbeddingModelId,
    int EmbeddingModelRevision,
    EmbeddingIndexJobStatus Status,
    int TotalDocuments,
    int ProcessedDocuments,
    int TotalChunks,
    int ChunksEmbedded,
    int ChunksReused,
    int FailedChunks,
    int TotalTokensUsed,
    string? ErrorSummary,
    DateTime StartedUtc,
    DateTime? CompletedUtc);

public sealed record WorkspaceKnowledgeBaseStatusDto(
    Guid WorkspaceId,
    int EligibleSources,
    int IndexedSources,
    int UnindexedSources,
    int MetadataOnlySources,
    int SourcesRequiringReindex,
    int TotalActiveEmbeddings,
    int FailedJobsCount,
    long VectorStorageBytes,
    AiProviderKind ConfiguredProvider,
    string ConfiguredEmbeddingModel,
    int ConfiguredEmbeddingRevision,
    bool RequiresReindexDueToModelChange,
    DateTime? LastIndexedUtc);

public sealed record IndexSourcesRequest(
    Guid WorkspaceId,
    bool UserAuthorizedExternalTransmission,
    IReadOnlyList<Guid>? SourceIds = null,
    int BatchSize = 16);

public sealed record RetrievalRequest(
    Guid WorkspaceId,
    string Query,
    RetrievalMode Mode = RetrievalMode.Hybrid,
    int TopK = 5,
    double? MinSimilarity = null,
    int MaxPassagesPerSource = 2,
    IReadOnlyList<Guid>? SelectedSourceIds = null,
    AcademicSourceType? SourceTypeFilter = null,
    int? MinPublicationYear = null,
    int? MaxPublicationYear = null);

/// <summary>
/// Stable provenance-carrying evidence reference returned to Phase 6B UI and Phase 6C Research Context Engine.
/// Does NOT assign final bibliography numbers ([1], [2]); references stable source &amp; revision IDs instead.
/// </summary>
public sealed record EvidenceReferenceDto(
    Guid EvidenceRefId,
    Guid SourceId,
    Guid SourceRevisionId,
    Guid ChunkId,
    string SourceTitle,
    IReadOnlyList<string> OrderedAuthors,
    int? PublicationYear,
    string? Doi,
    int? PageNumber,
    string LocationLabel,
    string? RelevantHeading,
    string RetrievedPassage,
    double? CosineSimilarity,
    double RankingScore,
    string RetrievalMethodLabel,
    string ModelIdentity,
    string? ManagedFileFullPath);

public sealed record RetrievalResponseDto(
    Guid WorkspaceId,
    string Query,
    RetrievalMode RequestedMode,
    RetrievalMode ExecutedMode,
    bool UsedKeywordFallback,
    string? Notice,
    string ModelIdentity,
    long DurationMs,
    IReadOnlyList<EvidenceReferenceDto> Results);

public sealed record EmbeddingCompatibilityReport(
    bool IsCompatible,
    int CompatibleVectorCount,
    int IncompatibleVectorCount,
    string ActiveModelIdentity,
    string? Explanation);

public interface IEmbeddingCompatibilityService
{
    Task<EmbeddingCompatibilityReport> CheckWorkspaceCompatibilityAsync(Guid workspaceId, CancellationToken cancellationToken = default);
}

public interface IEmbeddingIndexService
{
    Task<IndexingAuthorizationPreview> PreviewIndexingAsync(
        Guid workspaceId,
        IReadOnlyList<Guid>? sourceIds = null,
        CancellationToken cancellationToken = default);

    Task<EmbeddingIndexJobDto> IndexSourcesAsync(
        IndexSourcesRequest request,
        IProgress<IndexingProgressUpdate>? progress = null,
        CancellationToken cancellationToken = default);

    Task<WorkspaceKnowledgeBaseStatusDto> GetKnowledgeBaseStatusAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<EmbeddingIndexJobDto>> GetRecentJobsAsync(Guid workspaceId, int take = 10, CancellationToken cancellationToken = default);

    Task<int> RecoverInterruptedJobsAsync(CancellationToken cancellationToken = default);
}

public interface ISemanticRetrievalService
{
    Task<RetrievalResponseDto> RetrieveAsync(RetrievalRequest request, CancellationToken cancellationToken = default);
}
