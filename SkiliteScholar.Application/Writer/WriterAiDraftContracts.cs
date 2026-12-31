using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Retrieval;
using SkiliteScholar.Application.ResearchStarter;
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
    IReadOnlyList<DraftVisualAttachmentDto>? VisualAttachments = null,
    bool AutoContinueOnOutputLimit = false,
    int MaxAutoContinuationAttempts = 2,
    AcademicVisualPreference VisualPreference = AcademicVisualPreference.Automatic,
    IReadOnlyList<AcademicArtefactKind>? CustomArtefacts = null,
    AcademicSectionPurpose? PurposeOverride = null,
    ResearchComponentGenerationIntent ResearchComponentIntent = ResearchComponentGenerationIntent.UseApproved,
    ResearchComponentScope? ResearchComponentPurpose = null,
    Guid? ResearchGenerationOperationId = null,
    bool IncludeApprovedQuestionnaireFindings = true,
    int MaxInputTokenBudget = 7000,
    int? MaxCumulativeOutputTokens = null,
    IReadOnlyList<Guid>? ExcludedVisualEvidenceIds = null);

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
    IReadOnlyList<ProposedFigureInsertionDto>? ProposedFigures = null,
    SkiliteScholar.Application.AI.AiCompletionStatus CompletionStatus = SkiliteScholar.Application.AI.AiCompletionStatus.Completed,
    string? ProviderFinishReason = null,
    int? ConfiguredMaxOutputTokens = null,
    AcademicCompletenessAssessmentDto? CompletenessAssessment = null,
    int ContinuationAttemptsUsed = 0,
    ContinuationMergeResultDto? LastContinuationMerge = null,
    AcademicContentPlanDto? ContentPlan = null,
    AcademicQualityReportDto? QualityReport = null,
    IReadOnlyList<ProposedDiagramDraftDto>? ProposedDiagrams = null,
    SectionEvidenceSufficiencyDto? EvidenceSufficiency = null,
    IReadOnlyList<DecisionConflictFindingDto>? DecisionConflicts = null,
    bool SkippedDueToDisabledChapterHeading = false)
{
    public IReadOnlyList<ResearchComponentProposal>? ResearchComponents { get; init; }
    public string? ResearchStructureFingerprint { get; init; }
    public bool ReusedGenerationReceipt { get; init; }
    /// <summary>Captured request binds selected-text acceptance and restart recovery to the original scope.</summary>
    public SectionAiDraftRequest? GenerationRequest { get; init; }
    public Guid OriginatingResearcherId { get; init; }
    public int CurrentOperationContinuationAttempts { get; init; }
    public SkiliteScholar.Domain.AI.AiUsageMeasurementKind UsageMeasurementKind { get; init; } = SkiliteScholar.Domain.AI.AiUsageMeasurementKind.Unavailable;
    public bool? RecoveryDraftSaved { get; init; }
    public bool IsIncompleteOrTruncated =>
        CompletionStatus is SkiliteScholar.Application.AI.AiCompletionStatus.OutputLimitReached
            or SkiliteScholar.Application.AI.AiCompletionStatus.Interrupted
            or SkiliteScholar.Application.AI.AiCompletionStatus.TimedOut
            or SkiliteScholar.Application.AI.AiCompletionStatus.IncompleteContent
            or SkiliteScholar.Application.AI.AiCompletionStatus.UnknownTermination
            or SkiliteScholar.Application.AI.AiCompletionStatus.Cancelled
            or SkiliteScholar.Application.AI.AiCompletionStatus.ProviderError
            or SkiliteScholar.Application.AI.AiCompletionStatus.InvalidResponse
        || CompletenessAssessment is { IsComplete: false };

    public bool HasMissingPromisedArtefacts =>
        QualityReport is { MissingArtefacts.Count: > 0 };

    public bool CanContinueWriting =>
        Succeeded
        && !string.IsNullOrWhiteSpace(GeneratedContent)
        && CompletionStatus != SkiliteScholar.Application.AI.AiCompletionStatus.ContentFiltered
        && IsIncompleteOrTruncated;
}

public sealed record ContinueSectionDraftRequest(
    Guid WorkspaceId,
    Guid SectionId,
    SectionAiDraftPreviewDto ExistingPreview,
    SectionAiDraftRequest OriginalRequest,
    string? AdditionalContinuationInstructions = null,
    int ContinuationsInCurrentOperation = 0);

public enum DraftBlockDecisionState
{
    Pending = 0,
    Accepted = 1,
    Rejected = 2,
    Edited = 3
}

public enum DraftBlockKind
{
    Paragraph = 0,
    Heading = 1,
    List = 2,
    Table = 3,
    ProposedDiagram = 4,
    ProposedFigure = 5,
    StatisticalChart = 6
}

/// <summary>
/// Identifies a prose block that still references a rejected table, diagram, or figure
/// so the researcher can revise or clean up broken academic references before accepting.
/// </summary>
public sealed record DraftArtefactDependencyDto(
    int ProseBlockIndex,
    string MatchedReferencePhrase,
    string RejectedArtefactKind,
    string RejectedArtefactLabel,
    string ProseExcerpt,
    string SuggestedCleanedProse,
    string Explanation);

public sealed record RegenerateDraftBlockRequest(
    Guid WorkspaceId,
    Guid SectionId,
    SectionAiDraftPreviewDto ExistingPreview,
    SectionAiDraftRequest OriginalRequest,
    int TargetBlockIndex,
    string? BlockRevisionInstructions = null);

public sealed record RegenerateDraftBlockResult(
    bool Succeeded,
    StructuredBlock? RegeneratedBlock,
    string? RegeneratedPlainText,
    string? ErrorMessage = null);

/// <summary>
/// Deterministic helper for structured draft block inspection, rejected-artefact prose dependency
/// detection, and safe cleanup of dangling references when a researcher rejects a table or figure.
/// </summary>
public static class StructuredDraftBlockReviewHelper
{
    private static readonly System.Text.RegularExpressions.Regex TableRefSentenceRegex = new(
        @"(?<phrase>\b(?:as\s+(?:shown|presented|summarized|illustrated|outlined|detailed)\s+in\s+(?:Table\s*\d*(?:\.\d+)?|the\s+(?:following|below|above)\s+table|the\s+table\s+(?:below|above))|Table\s+\d+(?:\.\d+)?\s+(?:presents|summarizes|shows|compares|outlines)|the\s+table\s+below\s+(?:presents|summarizes|shows|compares|outlines))[^.!?]*[.!?]?)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex FigureRefSentenceRegex = new(
        @"(?<phrase>\b(?:as\s+(?:shown|illustrated|depicted|presented)\s+in\s+(?:Figure\s*\d*(?:\.\d+)?|the\s+(?:following|below|above)\s+(?:figure|diagram|architecture|framework|chart|gantt\s+chart))|Figure\s+\d+(?:\.\d+)?\s+(?:illustrates|depicts|shows|presents)|the\s+(?:diagram|figure|conceptual\s+framework|architecture\s+diagram|gantt\s+chart)\s+below\s+(?:illustrates|depicts|shows|presents))[^.!?]*[.!?]?)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    public static IReadOnlyList<DraftArtefactDependencyDto> DetectRejectedArtefactDependencies(
        IReadOnlyList<StructuredBlock> acceptedBlocks,
        bool rejectedAnyTable,
        bool rejectedAnyDiagramOrFigure,
        IReadOnlyList<string>? rejectedTableLabels = null,
        IReadOnlyList<string>? rejectedDiagramOrFigureLabels = null)
    {
        if (acceptedBlocks is null || acceptedBlocks.Count == 0 || (!rejectedAnyTable && !rejectedAnyDiagramOrFigure))
        {
            return [];
        }

        var hasRemainingTable = acceptedBlocks.Any(b => b.BlockType == "table" && b.TableRows is { Count: > 0 });
        var hasRemainingImage = acceptedBlocks.Any(b => b.BlockType == "image" && b.Image is not null);
        var findings = new List<DraftArtefactDependencyDto>();

        for (var i = 0; i < acceptedBlocks.Count; i++)
        {
            var blk = acceptedBlocks[i];
            if (blk.BlockType is not ("paragraph" or "bullet_list" or "numbered_list"))
            {
                continue;
            }

            var text = ExtractBlockPlainText(blk);
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            if (rejectedAnyTable && !hasRemainingTable)
            {
                var m = TableRefSentenceRegex.Match(text);
                if (m.Success)
                {
                    var label = rejectedTableLabels is { Count: > 0 } ? string.Join(", ", rejectedTableLabels) : "Rejected Table";
                    var cleaned = CleanDanglingSentence(text, m.Value);
                    findings.Add(new DraftArtefactDependencyDto(
                        ProseBlockIndex: i,
                        MatchedReferencePhrase: m.Value.Trim(),
                        RejectedArtefactKind: "Table",
                        RejectedArtefactLabel: label,
                        ProseExcerpt: text.Length > 220 ? text[..220] + "..." : text,
                        SuggestedCleanedProse: cleaned,
                        Explanation: $"Paragraph {i + 1} references a table ('{m.Value.Trim()}'), but the proposed table was rejected."));
                }
            }

            if (rejectedAnyDiagramOrFigure && !hasRemainingImage)
            {
                var m = FigureRefSentenceRegex.Match(text);
                if (m.Success)
                {
                    var label = rejectedDiagramOrFigureLabels is { Count: > 0 } ? string.Join(", ", rejectedDiagramOrFigureLabels) : "Rejected Figure/Diagram";
                    var cleaned = CleanDanglingSentence(text, m.Value);
                    findings.Add(new DraftArtefactDependencyDto(
                        ProseBlockIndex: i,
                        MatchedReferencePhrase: m.Value.Trim(),
                        RejectedArtefactKind: "Figure/Diagram",
                        RejectedArtefactLabel: label,
                        ProseExcerpt: text.Length > 220 ? text[..220] + "..." : text,
                        SuggestedCleanedProse: cleaned,
                        Explanation: $"Paragraph {i + 1} references a figure/diagram ('{m.Value.Trim()}'), but the proposed visual was rejected."));
                }
            }
        }

        return findings;
    }

    public static string ExtractBlockPlainText(StructuredBlock blk)
    {
        if (blk.Runs is { Count: > 0 })
        {
            return string.Concat(blk.Runs.Select(r => r.Text));
        }

        if (blk.ListItems is { Count: > 0 })
        {
            return string.Join(" ", blk.ListItems.Select(li => string.Concat(li.Select(r => r.Text))));
        }

        if (blk.TableRows is { Count: > 0 })
        {
            return string.Join("\n", blk.TableRows.Select(r => string.Join(" | ", r.VisibleCells)));
        }

        return string.Empty;
    }

    private static string CleanDanglingSentence(string text, string matchedPhrase)
    {
        var replaced = text.Replace(matchedPhrase, string.Empty, StringComparison.OrdinalIgnoreCase);
        replaced = System.Text.RegularExpressions.Regex.Replace(replaced, @"\s{2,}", " ").Trim();
        return replaced;
    }
}

public sealed record ApplyDraftPreviewRequest(
    Guid WorkspaceId,
    Guid SectionId,
    SectionAiDraftPreviewDto Preview,
    DraftInsertionMode Mode,
    bool ConfirmedReplaceOverwrite = false,
    bool AlsoSaveToSavedDrafts = false,
    string? OriginalSelectedTextToReplace = null,
    bool ExplicitAcceptIncompleteDraft = false,
    IReadOnlyList<StructuredBlock>? CuratedBlocks = null,
    IReadOnlyList<Guid>? ApprovedDiagramProposalIds = null,
    IReadOnlyList<Guid>? ApprovedFigureAttachmentIds = null,
    bool AllowDanglingRejectedArtefactReferences = false,
    Guid? IdempotencyKey = null,
    ApproveResearchComponentsRequest? ResearchComponentApproval = null);

public sealed record BulkGenerationSectionPlanItemDto(
    Guid SectionId,
    string SectionHeading,
    bool IsMainChapterHeading,
    bool IsEligibleForAiGeneration,
    bool IsSkippedDisabledMainChapter,
    bool HasExistingContent,
    int ExistingWordCount,
    bool RequiresResearcherReview,
    string ProposedOperation,
    string Reason);

public sealed record BulkGenerationPlanDto(
    Guid WorkspaceId,
    IReadOnlyList<BulkGenerationSectionPlanItemDto> Items,
    int EligibleCount,
    int DisabledMainChapterCount,
    int ExistingContentCount,
    int EmptyEligibleCount,
    int RequiresReviewCount,
    int EstimatedAiCalls);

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
    /// Continues an incomplete or truncated AI draft preview using a fresh request-scoped evidence mapping,
    /// overlap-aware deterministic merging, and completeness re-assessment without overwriting accepted content.
    /// </summary>
    Task<SectionAiDraftPreviewDto> ContinueDraftPreviewAsync(
        ContinueSectionDraftRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies an already-generated preview to the target section without consuming any additional AI credits.
    /// Replacing existing content requires ConfirmedReplaceOverwrite = true and captures a recovery snapshot first.
    /// </summary>
    Task<ResearchDocumentSectionDetailDto> ApplyPreviewToSectionAsync(
        ApplyDraftPreviewRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Regenerates a single selected structured block (paragraph, heading, list, or table) within an
    /// existing preview without discarding the researcher's other accepted or edited blocks.
    /// </summary>
    Task<RegenerateDraftBlockResult> RegenerateDraftBlockAsync(
        RegenerateDraftBlockRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Recovers the latest persisted interrupted/incomplete draft checkpoint for a section (including
    /// its request-scoped evidence mapping) after an interruption or application restart. Zero AI credits.
    /// </summary>
    Task<SectionAiDraftPreviewDto?> RecoverInterruptedDraftCheckpointAsync(
        Guid workspaceId,
        Guid sectionId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Discards any persisted interrupted draft checkpoint for the specified section.
    /// </summary>
    Task DiscardInterruptedDraftCheckpointAsync(
        Guid workspaceId,
        Guid sectionId,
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

    /// <summary>
    /// Builds a reviewable bulk generation plan showing eligible sections, disabled main chapters,
    /// sections with existing content, empty sections, and estimated AI call counts. Zero AI credits.
    /// </summary>
    Task<BulkGenerationPlanDto> BuildBulkGenerationPlanAsync(
        Guid workspaceId,
        IReadOnlyList<Guid>? targetSectionIds = null,
        CancellationToken cancellationToken = default);

    IReadOnlyList<string> GetSuggestedInstructionsForClassification(SectionClassification classification);
}
