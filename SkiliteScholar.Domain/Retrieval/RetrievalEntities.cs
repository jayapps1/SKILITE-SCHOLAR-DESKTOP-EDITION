using SkiliteScholar.Domain.AI;

namespace SkiliteScholar.Domain.Retrieval;

/// <summary>
/// Permanent local SQLite vector record for a single academic document chunk.
/// Vectors are stored in compact little-endian float32 binary format (4 bytes/dimension).
/// Never treated as disposable cache.
/// </summary>
public sealed class DocumentEmbedding
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid AcademicSourceId { get; set; }
    public Guid SourceRevisionId { get; set; }
    public Guid DocumentChunkId { get; set; }

    public string ChunkContentHash { get; set; } = string.Empty;
    public string ChunkingConfigVersion { get; set; } = string.Empty;

    public AiProviderKind ProviderKind { get; set; } = AiProviderKind.OpenAi;
    public string EmbeddingModelId { get; set; } = AiProviderConfiguration.DefaultEmbeddingModel;
    public int VectorDimensions { get; set; }
    public int EmbeddingModelRevision { get; set; } = 1;

    /// <summary>Compact IEEE-754 float32 little-endian binary payload.</summary>
    public byte[] VectorBytes { get; set; } = [];

    public bool IsActive { get; set; } = true;
    public DateTime CreatedUtc { get; set; }
}

/// <summary>
/// Persistent record of a workspace semantic indexing job, enabling honest progress reporting,
/// partial-failure diagnostics, and safe recovery if the application closes mid-indexing.
/// </summary>
public sealed class EmbeddingIndexJob
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ResearcherId { get; set; }

    public AiProviderKind ProviderKind { get; set; } = AiProviderKind.OpenAi;
    public string EmbeddingModelId { get; set; } = string.Empty;
    public int EmbeddingModelRevision { get; set; } = 1;

    public EmbeddingIndexJobStatus Status { get; set; } = EmbeddingIndexJobStatus.Pending;
    public int TotalDocuments { get; set; }
    public int ProcessedDocuments { get; set; }
    public int TotalChunks { get; set; }
    public int ChunksEmbedded { get; set; }
    public int ChunksReused { get; set; }
    public int FailedChunks { get; set; }
    public int TotalTokensUsed { get; set; }

    public string? ErrorSummary { get; set; }
    public DateTime StartedUtc { get; set; }
    public DateTime? CompletedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}
