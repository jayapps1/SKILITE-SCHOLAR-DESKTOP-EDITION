namespace SkiliteScholar.Domain.Retrieval;

public enum EmbeddingIndexJobStatus
{
    Pending = 0,
    Running = 1,
    Completed = 2,
    PartiallyCompleted = 3,
    Failed = 4,
    Cancelled = 5,
    ReindexRequired = 6
}

public enum RetrievalMode
{
    LocalKeyword = 0,
    Semantic = 1,
    Hybrid = 2
}
