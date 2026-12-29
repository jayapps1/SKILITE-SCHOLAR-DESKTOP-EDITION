using SkiliteScholar.Domain.Analysis;

namespace SkiliteScholar.Application.Analysis;

public enum EvidenceMappingStatus
{
    Missing = 0,
    Suggested = 1,
    Partial = 2,
    Confirmed = 3,
    Conflicting = 4,
    Outdated = 5
}

public enum CitationVerificationStatus
{
    Verified = 0,
    MissingMetadata = 1,
    MissingAttachment = 2,
    UnresolvedReference = 3,
    UnsupportedClaim = 4,
    IncorrectLocator = 5,
    AmbiguousMatch = 6,
    TemporaryFailure = 7
}

/// <summary>
/// A formal academic research question suggested from actual uploaded/imported questionnaire items
/// without conflating individual survey questions with formal research questions.
/// Requires explicit researcher approval before modifying Research Starter questions.
/// </summary>
public sealed record QuestionnaireGroundedRqSuggestionDto(
    string ProposedResearchQuestion,
    bool IsExactItemPromotion,
    string Rationale,
    string SourceQuestionnaireTitle,
    string? SectionTheme,
    IReadOnlyList<Guid> SupportingQuestionIds,
    IReadOnlyList<string> SupportingQuestionnaireItems,
    Guid? RelatedObjectiveId,
    string? RelatedObjectiveStatement);

/// <summary>
/// End-to-end traceability record for a single Research Starter objective across questionnaires,
/// deterministic statistical runs, qualitative themes, scholarly sources, software/project evidence,
/// and manuscript report sections. Never claims an objective is achieved solely because evidence exists.
/// </summary>
public sealed record ComprehensiveObjectiveTraceabilityDto(
    Guid ObjectiveId,
    string ObjectiveStatement,
    EvidenceMappingStatus Status,
    string StatusExplanation,
    bool HasStaleStatisticalEvidence,
    IReadOnlyList<string> LinkedResearchQuestions,
    IReadOnlyList<string> SupportingQuestionnaireItems,
    IReadOnlyList<string> SupportingStatisticalRuns,
    IReadOnlyList<string> SupportingQualitativeThemes,
    IReadOnlyList<string> SupportingAcademicSources,
    IReadOnlyList<string> SupportingProjectEvidence,
    IReadOnlyList<string> LinkedReportSections,
    IReadOnlyList<string> RecommendedNextActions);

/// <summary>
/// Detailed citation verification diagnostic distinguishing bibliographic completeness from
/// source attachment and claim-support verification, with actionable recovery guidance.
/// </summary>
public sealed record CitationVerificationDiagnosticDto(
    Guid AnchorId,
    Guid SectionId,
    string SectionTitle,
    Guid? ReferenceId,
    string CitationLabel,
    string? SourceTitle,
    CitationVerificationStatus Status,
    string DiagnosticMessage,
    IReadOnlyList<string> RecommendedRecoveryActions);

public sealed record StatisticalFindingContextSummaryDto(
    Guid RunId,
    string Title,
    string QuestionnaireTitle,
    int DatasetRevisionAtRun,
    bool IsPotentiallyStale,
    AnalysisMethodKind Method,
    AnalysisFindingStatus Status,
    int ValidSampleSize,
    int MissingCount,
    string KeyMetricSummary,
    string? ApprovedInterpretationExcerpt)
{
    public Guid QuestionnaireId { get; init; }
    public bool IsSimulated { get; init; }
    public string? Population { get; init; }
    public string? Purpose { get; init; }
    public string? EvidenceSummary { get; init; }
}

public interface IResearchIntelligenceService
{
    Task<IReadOnlyList<QuestionnaireGroundedRqSuggestionDto>> SuggestQuestionnaireGroundedResearchQuestionsAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default);

    Task<int> ApproveResearchQuestionSuggestionsAsync(
        Guid workspaceId,
        IReadOnlyList<string> approvedQuestions,
        bool replaceExisting = false,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ComprehensiveObjectiveTraceabilityDto>> BuildComprehensiveTraceabilityAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CitationVerificationDiagnosticDto>> VerifyManuscriptCitationsAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<StatisticalFindingContextSummaryDto>> BuildStatisticalContextSummariesAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default);
}
