namespace SkiliteScholar.Domain.Assistant;

/// <summary>
/// Workspace- and researcher-owned AI research conversation.
/// </summary>
public sealed class ResearchConversation
{
    public const int MaxTitleLength = 200;

    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ResearcherId { get; set; }
    public string Title { get; set; } = "New Research Conversation";
    public ResearchContextMode DefaultMode { get; set; } = ResearchContextMode.SourceGroundedResearch;
    public Guid? SelectedSectionId { get; set; }
    public ConversationLifecycleStatus LifecycleStatus { get; set; } = ConversationLifecycleStatus.Active;
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public List<ResearchMessage> Messages { get; set; } = [];
}

/// <summary>
/// Persistent message inside a research conversation with provenance references
/// (Starter revision, Template revision, Section ID, Retrieval mode, and Token usage)
/// so historical responses remain explainable even when sources or templates change later.
/// </summary>
public sealed class ResearchMessage
{
    public Guid Id { get; set; }
    public Guid ConversationId { get; set; }
    public ResearchMessageRole Role { get; set; }
    public string Content { get; set; } = string.Empty;

    public ResearchRequestType RequestType { get; set; } = ResearchRequestType.SourceGroundedQuestion;
    public ResearchContextMode ContextMode { get; set; } = ResearchContextMode.SourceGroundedResearch;
    public GenerationResponseStatus ResponseStatus { get; set; } = GenerationResponseStatus.Completed;

    public string? ModelUsed { get; set; }
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public decimal? EstimatedCostUsd { get; set; }
    public long DurationMs { get; set; }

    public string? MissingInfoWarningsSummary { get; set; }
    public string? UnsupportedClaimsSummary { get; set; }
    public string? FollowUpSuggestionsSummary { get; set; }

    // Context provenance snapshot references (non-sensitive identifiers only).
    public int? StarterContextRevision { get; set; }
    public Guid? ActiveTemplateId { get; set; }
    public int? ActiveTemplateRevision { get; set; }
    public Guid? SelectedSectionId { get; set; }
    public string? RetrievalModeUsed { get; set; }
    public bool UsedKeywordFallback { get; set; }

    public DateTime CreatedUtc { get; set; }

    public List<CitationAnchor> Citations { get; set; } = [];
    public List<ResearchMessageEvidence> EvidenceLinks { get; set; } = [];
}

/// <summary>
/// Structured citation anchor tied to stable SourceId / SourceRevisionId / ChunkId / EvidenceRefId
/// independently of rendered bibliography numbering ([1], [2]).
/// </summary>
public sealed class CitationAnchor
{
    public Guid Id { get; set; }
    public Guid ResearchMessageId { get; set; }
    public Guid EvidenceRefId { get; set; }
    public Guid SourceId { get; set; }
    public Guid SourceRevisionId { get; set; }
    public Guid ChunkId { get; set; }

    public string SourceTitle { get; set; } = string.Empty;
    public string LocationLabel { get; set; } = string.Empty;
    public int? PageNumber { get; set; }
    public string? ClaimExcerpt { get; set; }
    public EvidenceReviewStatus ReviewStatus { get; set; } = EvidenceReviewStatus.RequiresEvidenceReview;
    public int DisplayOrder { get; set; }
}

/// <summary>
/// Snapshot of retrieved academic evidence supplied to a specific assistant response.
/// </summary>
public sealed class ResearchMessageEvidence
{
    public Guid Id { get; set; }
    public Guid ResearchMessageId { get; set; }
    public Guid EvidenceRefId { get; set; }
    public Guid SourceId { get; set; }
    public Guid SourceRevisionId { get; set; }
    public Guid ChunkId { get; set; }
    public string SourceTitle { get; set; } = string.Empty;
    public string LocationLabel { get; set; } = string.Empty;
    public double? CosineSimilarity { get; set; }
    public string PassageExcerpt { get; set; } = string.Empty;
}

/// <summary>
/// Reusable AI-generated research draft explicitly saved by the researcher for later editing
/// in the Phase 7 Research Writer. Never overwrites researcher-authored chapters automatically.
/// </summary>
public sealed class SavedResearchDraft
{
    public const int MaxTitleLength = 250;

    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ResearcherId { get; set; }
    public Guid? SourceConversationId { get; set; }
    public Guid? SourceMessageId { get; set; }
    public Guid? TargetTemplateSectionId { get; set; }

    public string Title { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public ResearchContextMode ContextMode { get; set; } = ResearchContextMode.AiDraftPreparation;
    public string? ModelUsed { get; set; }
    public int? StarterContextRevision { get; set; }
    public int? ActiveTemplateRevision { get; set; }
    public string? ProvisionalCitationsSummary { get; set; }

    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}
