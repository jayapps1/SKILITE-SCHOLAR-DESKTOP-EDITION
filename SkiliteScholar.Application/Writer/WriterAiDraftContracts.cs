using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Retrieval;
using SkiliteScholar.Domain.Retrieval;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Writer;

namespace SkiliteScholar.Application.Writer;

public enum SectionDraftAction
{
    GeneratePreview = 0,
    GenerateAndSave = 1,
    AppendAndSave = 2,
    Regenerate = 3,
    Expand = 4,
    Shorten = 5,
    Rewrite = 6,
    ImproveAcademicTone = 7,
    ImproveClarity = 8,
    ImproveParagraphTransitions = 9,
    GenerateIntroduction = 10,
    GenerateSectionSummary = 11,
    GenerateSubsections = 12
}

public enum AcademicWritingStyle
{
    NaturalAcademic = 0,
    FormalAcademic = 1,
    TechnicalDocumentation = 2,
    CriticalAnalysis = 3,
    ConciseAcademic = 4,
    ExtendedAcademic = 5,
    SimpleAndClear = 6
}

public enum AcademicWritingDepth
{
    Concise = 0,
    Balanced = 1,
    Comprehensive = 2,
    DeepTechnical = 3
}

public enum DraftSourceScope
{
    AllEligibleSources = 0,
    SelectedSourcesOnly = 1,
    CurrentSectionRelevant = 2,
    ProjectEvidenceOnly = 3,
    NoSources = 4
}

/// <summary>
/// Describes an academic quick command (e.g. /cite, /table, /matrix) or a prepared Phase 8 diagram command.
/// Only commands with IsAvailable == true are advertised to users.
/// </summary>
public sealed record AcademicQuickCommandDescriptor(
    string Command,
    string Label,
    string Description,
    string Category,
    bool IsAvailable,
    string? UnavailableReason = null);

public interface IAcademicQuickCommandExecutor
{
    string Command { get; }
    AcademicQuickCommandDescriptor Descriptor { get; }
    string BuildCommandDirective(SectionAiDraftRequest request, ResearchContextSnapshot context);
}

public interface IAcademicQuickCommandRegistry
{
    /// <summary>Returns only commands backed by a functioning executor in the current release.</summary>
    IReadOnlyList<AcademicQuickCommandDescriptor> GetAvailableCommands();

    /// <summary>Returns all registered descriptors including prepared Phase 8 diagram extension points.</summary>
    IReadOnlyList<AcademicQuickCommandDescriptor> GetAllRegisteredCommands();

    IAcademicQuickCommandExecutor? ResolveExecutor(string? command);
}

public sealed record SectionAiDraftRequest(
    Guid WorkspaceId,
    Guid SectionId,
    SectionDraftAction Action = SectionDraftAction.GeneratePreview,
    AcademicWritingStyle WritingStyle = AcademicWritingStyle.NaturalAcademic,
    AcademicWritingDepth WritingDepth = AcademicWritingDepth.Balanced,
    int? TargetWordCount = null,
    DraftSourceScope SourceScope = DraftSourceScope.CurrentSectionRelevant,
    RetrievalMode RetrievalMode = RetrievalMode.Hybrid,
    IReadOnlyList<Guid>? SelectedSourceIds = null,
    bool IncludeProjectEvidence = true,
    bool IncludeRelatedSections = true,
    bool RequireCitations = true,
    string? TemporaryInstructions = null,
    string? QuickCommand = null,
    Guid? PreferredProviderProfileId = null,
    string? ModelOverride = null,
    bool UserAuthorizedExternalTransmission = false,
    string? SelectedTextExcerpt = null,
    IReadOnlyList<DraftVisualAttachmentDto>? VisualAttachments = null);

public sealed record SectionAiDraftPreviewDto(
    Guid PreviewId,
    Guid WorkspaceId,
    Guid SectionId,
    string SectionHeading,
    SectionDraftAction Action,
    bool Succeeded,
    string GeneratedContent,
    StructuredSectionContent StructuredContent,
    int WordCount,
    string ContextRevisionHash,
    int SectionConcurrencyVersionAtGeneration,
    CitationValidationReport? CitationValidation,
    IReadOnlyList<EvidenceReferenceDto> RetrievedEvidence,
    IReadOnlyList<string> MissingInformationWarnings,
    IReadOnlyList<string> UnsupportedClaimWarnings,
    string? ModelUsed,
    string? ProviderDisplayName,
    int InputTokens,
    int OutputTokens,
    decimal? EstimatedCostUsd,
    string? CostLabel,
    decimal? ManagedCreditsConsumed,
    bool RequiresCreditTopUp,
    string? ErrorMessage,
    DateTime GeneratedUtc,
    IReadOnlyList<ProposedFigureInsertionDto>? ProposedFigures = null);

public sealed record ApplyDraftPreviewRequest(
    Guid WorkspaceId,
    Guid SectionId,
    SectionAiDraftPreviewDto Preview,
    DraftInsertionMode Mode,
    bool ConfirmedReplaceOverwrite = false,
    bool AlsoSaveToSavedDrafts = false,
    string? OriginalSelectedTextToReplace = null);

public sealed record SubsectionDraftItemResult(
    Guid SectionId,
    string SectionHeading,
    bool Succeeded,
    SectionAiDraftPreviewDto? Preview,
    string? ErrorMessage);

public sealed record GenerateSubsectionsOutcome(
    Guid ParentSectionId,
    IReadOnlyList<SubsectionDraftItemResult> Results,
    int SucceededCount,
    int FailedCount,
    bool WasCancelled);

public sealed record SectionContextReadinessDto(
    Guid SectionId,
    string SectionHeading,
    SectionClassification Classification,
    bool HasResearchStarter,
    bool HasActiveTemplate,
    int AvailableAcademicSourcesCount,
    int AvailableProjectEvidenceCount,
    int ChildSectionsCount,
    bool IsArchivedWorkspace,
    IReadOnlyList<string> SuggestedInstructions,
    IReadOnlyList<string> ReadinessNotes);

/// <summary>
/// Section-specific AI Draft Assistant service integrated with the Phase 7A Research Writer.
/// Reuses IResearchWriterAiExtensionPoint, IResearchContextService, IAiGenerationService,
/// ICitationValidationService, IFeatureAccessPolicy, and IResearchDocumentService.
/// </summary>
public interface ISectionAiDraftService
{
    Task<SectionContextReadinessDto> InspectSectionReadinessAsync(
        Guid workspaceId,
        Guid sectionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves supporting evidence before external AI transmission so the researcher can inspect it.
    /// </summary>
    Task<IReadOnlyList<EvidenceReferenceDto>> PreviewRetrievedEvidenceAsync(
        SectionAiDraftRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Generates a non-destructive preview draft (never modifies the saved ResearchDocumentSection).
    /// </summary>
    Task<SectionAiDraftPreviewDto> GenerateDraftPreviewAsync(
        SectionAiDraftRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies an already-generated preview to the target section without consuming any additional AI credits.
    /// Replacing existing content requires ConfirmedReplaceOverwrite = true and captures a recovery snapshot first.
    /// </summary>
    Task<ResearchDocumentSectionDetailDto> ApplyPreviewToSectionAsync(
        ApplyDraftPreviewRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Independently generates previews for eligible child sections of a chapter/parent section.
    /// Preserves succeeded drafts if another subsection fails or cancellation is requested.
    /// </summary>
    Task<GenerateSubsectionsOutcome> GenerateSubsectionsAsync(
        Guid workspaceId,
        Guid parentSectionId,
        SectionAiDraftRequest baseRequest,
        IProgress<SubsectionDraftItemResult>? progress = null,
        CancellationToken cancellationToken = default);

    IReadOnlyList<string> GetSuggestedInstructionsForClassification(SectionClassification classification);
}
