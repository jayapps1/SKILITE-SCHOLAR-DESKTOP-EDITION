using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Retrieval;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Assistant;
using SkiliteScholar.Domain.Retrieval;
using SkiliteScholar.Domain.Workspaces;

namespace SkiliteScholar.Application.Assistant;

public sealed record ConversationHistoryTurn(ResearchMessageRole Role, string Content);

public sealed record BuildResearchContextRequest(
    Guid WorkspaceId,
    string UserPrompt,
    ResearchContextMode Mode = ResearchContextMode.SourceGroundedResearch,
    ResearchRequestType RequestType = ResearchRequestType.SourceGroundedQuestion,
    Guid? SelectedSectionId = null,
    Guid? ConversationId = null,
    RetrievalMode RetrievalMode = RetrievalMode.Hybrid,
    int TopK = 5,
    bool IncludeResearchStarter = true,
    bool IncludeActiveTemplate = true,
    bool IncludeAcademicRetrieval = true,
    bool IncludeProjectEvidence = false,
    IReadOnlyList<Guid>? SelectedSourceIds = null,
    IReadOnlyList<Guid>? SelectedProjectEvidenceIds = null,
    int MaxInputTokenBudget = 6000,
    bool IncludeResearchNotes = true,
    Guid? ProviderProfileIdOverride = null,
    string? ModelIdOverride = null,
    Guid? WriterDocumentSectionId = null,
    bool IncludeApprovedQuestionnaireFindings = true,
    bool IncludeRelatedWriting = true,
    string? SelectedTextExcerpt = null,
    IReadOnlyList<Guid>? ExcludedProjectEvidenceIds = null);

/// <summary>Bounded canonical manuscript excerpt for continuity, never an authority for empirical claims.</summary>
public sealed record RelatedWritingContext(Guid SectionId, string Heading, int Version, string Excerpt);

public sealed record AssembledResearchContext(
    Guid WorkspaceId,
    string WorkspaceTitle,
    ResearchContextMode Mode,
    ResearchRequestType RequestType,
    string UserPrompt,
    string ConstructedRetrievalQuery,
    ResearchStarterContextSnapshot? StarterContext,
    TemplateSectionContextSnapshot? SectionContext,
    IReadOnlyList<EvidenceReferenceDto> RetrievedAcademicEvidence,
    IReadOnlyList<RagProjectEvidenceRecord> SelectedProjectEvidence,
    IReadOnlyList<ConversationHistoryTurn> RecentHistory,
    IReadOnlyList<string> MissingInformationWarnings,
    IReadOnlyList<string> ExcludedContextNotes,
    int EstimatedInputTokens,
    int MaxInputTokenBudget,
    bool WasTrimmedForBudget,
    AiProviderKind ConfiguredProvider,
    string ConfiguredModelId,
    bool HasApiKeyConfigured,
    RetrievalMode? RetrievalModeExecuted,
    bool UsedKeywordFallback,
    string? RetrievalNotice,
    DateTime AssembledUtc,
    string? ActiveProviderDisplayName = null,
    string? ActiveProviderModeLabel = null,
    string? ProviderReadinessMessage = null,
    Guid? ActiveProviderProfileId = null,
    ResearchDocumentType DocumentType = ResearchDocumentType.FinalYearProjectReport,
    IReadOnlyList<QuestionnaireContextSummaryDto>? QuestionnaireContextSummaries = null,
    IReadOnlyList<StatisticalFindingContextSummaryDto>? StatisticalFindingSummaries = null,
    string? ApprovedAlignmentContext = null,
    IReadOnlyList<RelatedWritingContext>? RelatedWriting = null,
    string? SelectedTextExcerpt = null);

public sealed record ResearchPromptBundle(
    string SystemPrompt,
    string UserPrompt,
    int EstimatedTokens);

public sealed record ValidatedCitationItem(
    Guid EvidenceRefId,
    Guid SourceId,
    Guid SourceRevisionId,
    Guid ChunkId,
    string SourceTitle,
    string LocationLabel,
    int? PageNumber,
    string? ClaimExcerpt,
    EvidenceReviewStatus ReviewStatus);

public sealed record CitationValidationReport(
    IReadOnlyList<ValidatedCitationItem> ValidCitations,
    IReadOnlyList<string> RejectedCitationIds,
    IReadOnlyList<string> Warnings);

public sealed record CitationAnchorDto(
    Guid Id,
    Guid EvidenceRefId,
    Guid SourceId,
    Guid SourceRevisionId,
    Guid ChunkId,
    string SourceTitle,
    string LocationLabel,
    int? PageNumber,
    string? ClaimExcerpt,
    EvidenceReviewStatus ReviewStatus,
    bool IsPotentiallyOutdated);

public sealed record ResearchMessageEvidenceDto(
    Guid EvidenceRefId,
    Guid SourceId,
    Guid SourceRevisionId,
    Guid ChunkId,
    string SourceTitle,
    string LocationLabel,
    double? CosineSimilarity,
    string PassageExcerpt);

public sealed record ResearchMessageDto(
    Guid Id,
    Guid ConversationId,
    ResearchMessageRole Role,
    string Content,
    ResearchRequestType RequestType,
    ResearchContextMode ContextMode,
    GenerationResponseStatus ResponseStatus,
    string? ModelUsed,
    int InputTokens,
    int OutputTokens,
    decimal? EstimatedCostUsd,
    long DurationMs,
    string? MissingInfoWarningsSummary,
    string? UnsupportedClaimsSummary,
    string? FollowUpSuggestionsSummary,
    int? StarterContextRevision,
    Guid? ActiveTemplateId,
    int? ActiveTemplateRevision,
    Guid? SelectedSectionId,
    string? RetrievalModeUsed,
    bool UsedKeywordFallback,
    bool IsContextPotentiallyOutdated,
    DateTime CreatedUtc,
    IReadOnlyList<CitationAnchorDto> Citations,
    IReadOnlyList<ResearchMessageEvidenceDto> EvidenceLinks);

public sealed record ResearchConversationSummaryDto(
    Guid Id,
    Guid WorkspaceId,
    string Title,
    ResearchContextMode DefaultMode,
    Guid? SelectedSectionId,
    ConversationLifecycleStatus LifecycleStatus,
    int MessageCount,
    DateTime CreatedUtc,
    DateTime UpdatedUtc);

public sealed record ResearchConversationDetailDto(
    Guid Id,
    Guid WorkspaceId,
    string Title,
    ResearchContextMode DefaultMode,
    Guid? SelectedSectionId,
    ConversationLifecycleStatus LifecycleStatus,
    bool IsWorkspaceArchived,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    IReadOnlyList<ResearchMessageDto> Messages);

public sealed record SendResearchMessageRequest(
    Guid ConversationId,
    Guid WorkspaceId,
    string UserPrompt,
    ResearchContextMode Mode,
    ResearchRequestType RequestType,
    bool UserAuthorizedExternalTransmission,
    Guid? SelectedSectionId = null,
    RetrievalMode RetrievalMode = RetrievalMode.Hybrid,
    int TopK = 5,
    bool IncludeResearchStarter = true,
    bool IncludeActiveTemplate = true,
    bool IncludeAcademicRetrieval = true,
    bool IncludeProjectEvidence = false,
    IReadOnlyList<Guid>? SelectedSourceIds = null,
    IReadOnlyList<Guid>? SelectedProjectEvidenceIds = null,
    Guid? ProviderProfileIdOverride = null,
    string? ModelIdOverride = null,
    bool IncludeResearchNotes = true,
    bool IncludeApprovedQuestionnaireFindings = true,
    bool IncludeRelatedWriting = true,
    string? SelectedTextExcerpt = null,
    int MaxInputTokenBudget = 6000);

public sealed record ResearchGenerationOutcome(
    bool Succeeded,
    ResearchMessageDto? UserMessage,
    ResearchMessageDto? AssistantMessage,
    AssembledResearchContext? ContextUsed,
    CitationValidationReport? CitationValidation,
    string? ErrorMessage);

public interface IContextBudgetService
{
    int EstimateTokens(string? text);

    (IReadOnlyList<EvidenceReferenceDto> KeptEvidence,
     IReadOnlyList<RagProjectEvidenceRecord> KeptProjectEvidence,
     IReadOnlyList<ConversationHistoryTurn> KeptHistory,
     int EstimatedTokens,
     bool WasTrimmed,
     IReadOnlyList<string> ExcludedNotes)
        ApplyBudget(
            int maxInputTokens,
            int reservedCoreTokens,
            IReadOnlyList<EvidenceReferenceDto> academicEvidence,
            IReadOnlyList<RagProjectEvidenceRecord> projectEvidence,
            IReadOnlyList<ConversationHistoryTurn> history);
}

public interface IResearchContextEngine
{
    Task<AssembledResearchContext> BuildContextAsync(BuildResearchContextRequest request, CancellationToken cancellationToken = default);
}

public interface IResearchPromptBuilder
{
    ResearchPromptBundle BuildPrompt(AssembledResearchContext context);
}

public interface ICitationValidationService
{
    CitationValidationReport ValidateCitations(
        string rawAssistantContent,
        IReadOnlyList<string> claimedEvidenceRefIds,
        IReadOnlyList<EvidenceReferenceDto> authorizedEvidence);
}

public interface IResearchConversationService
{
    Task<IReadOnlyList<ResearchConversationSummaryDto>> ListAsync(Guid workspaceId, string? search = null, bool includeArchived = false, CancellationToken cancellationToken = default);
    Task<ResearchConversationDetailDto?> GetByIdAsync(Guid workspaceId, Guid conversationId, CancellationToken cancellationToken = default);
    Task<ResearchConversationDetailDto> CreateAsync(Guid workspaceId, string? title = null, ResearchContextMode defaultMode = ResearchContextMode.SourceGroundedResearch, Guid? selectedSectionId = null, CancellationToken cancellationToken = default);
    Task<ResearchConversationDetailDto> RenameAsync(Guid workspaceId, Guid conversationId, string newTitle, CancellationToken cancellationToken = default);
    Task ArchiveAsync(Guid workspaceId, Guid conversationId, CancellationToken cancellationToken = default);
    Task DeleteAsync(Guid workspaceId, Guid conversationId, CancellationToken cancellationToken = default);
}

public sealed record ResearchContextSnapshot(
    string ContextRevisionHash,
    AssembledResearchContext Context,
    IReadOnlyList<ResearchNoteDto> IncludedNotes);

public sealed record SavedResearchDraftDto(
    Guid Id,
    Guid WorkspaceId,
    Guid? SourceConversationId,
    Guid? SourceMessageId,
    Guid? TargetTemplateSectionId,
    string Title,
    string Content,
    ResearchContextMode ContextMode,
    string? ModelUsed,
    int? StarterContextRevision,
    int? ActiveTemplateRevision,
    string? ProvisionalCitationsSummary,
    DateTime CreatedUtc,
    DateTime UpdatedUtc);

public sealed record SaveResearchDraftRequest(
    Guid WorkspaceId,
    string Title,
    string Content,
    ResearchContextMode ContextMode,
    Guid? SourceConversationId = null,
    Guid? SourceMessageId = null,
    Guid? TargetTemplateSectionId = null,
    string? ModelUsed = null,
    int? StarterContextRevision = null,
    int? ActiveTemplateRevision = null,
    string? ProvisionalCitationsSummary = null);

public enum WritingTransformAction
{
    Expand = 0,
    Shorten = 1,
    ImproveAcademicTone = 2
}

/// <summary>
/// Centralized Research Context Engine contract shared with Phase 6C Assistant,
/// Phase 7A/7B Research Writer, Phase 8 Diagram Studio, and Phase 9 Citations/Export.
/// </summary>
public interface IResearchContextService
{
    Task<ResearchContextSnapshot> BuildSnapshotAsync(BuildResearchContextRequest request, CancellationToken cancellationToken = default);
    string FormatReadablePreview(ResearchContextSnapshot snapshot);
}

public interface ISavedResearchDraftService
{
    Task<IReadOnlyList<SavedResearchDraftDto>> ListAsync(Guid workspaceId, CancellationToken cancellationToken = default);
    Task<SavedResearchDraftDto> SaveAsync(SaveResearchDraftRequest request, CancellationToken cancellationToken = default);
    Task DeleteAsync(Guid workspaceId, Guid draftId, CancellationToken cancellationToken = default);
}

public interface IResearchGenerationService
{
    Task<ResearchGenerationOutcome> SendMessageAsync(SendResearchMessageRequest request, CancellationToken cancellationToken = default);
    Task<ResearchGenerationOutcome> RegenerateLastResponseAsync(Guid workspaceId, Guid conversationId, bool userAuthorizedExternalTransmission, CancellationToken cancellationToken = default);
    Task<ResearchGenerationOutcome> TransformMessageAsync(Guid workspaceId, Guid conversationId, Guid messageId, WritingTransformAction action, bool userAuthorizedExternalTransmission, CancellationToken cancellationToken = default);
}
