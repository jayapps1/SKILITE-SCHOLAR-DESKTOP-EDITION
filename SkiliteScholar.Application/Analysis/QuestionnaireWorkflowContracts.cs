using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Analysis;

namespace SkiliteScholar.Application.Analysis;

public static class QuestionnaireWorkflowLabels
{
    public const string SimulationWarning = "SIMULATED TEST DATA — NOT FOR EMPIRICAL SUBMISSION.";
}

/// <summary>Ordinary descriptive analysis has no mandatory mapping, variable or method selection.</summary>
public sealed record QuestionnaireWorkflowRequest(Guid WorkspaceId, Guid QuestionnaireId,
    bool IncludeSimulated = false, bool ExcludePotentialDuplicates = false);

public sealed record QuestionnaireWorkflowFinding(Guid Id, Guid QuestionId, string Question, string Category,
    StatisticalAnalysisResultDto Result, string Interpretation, AnalysisFindingStatus Status, bool IncludedInReport,
    IReadOnlyList<Guid> ObjectiveIds, IReadOnlyList<Guid> ResearchQuestionIds)
{
    /// <summary>Original instrument section for consolidated review; independent of the analytical category.</summary>
    public string? SectionTitle { get; init; }
    public bool CanApprove => Result.Succeeded && Result.ValidCount > 0;
    public bool IsApproved => Status == AnalysisFindingStatus.ApprovedFinding && IncludedInReport;
}

/// <summary>A complete saved instrument run; counts never pool independent questionnaires.</summary>
public sealed record QuestionnaireWorkflowSnapshot(Guid Id, Guid WorkspaceId, Guid QuestionnaireId,
    string QuestionnaireTitle, int DatasetRevisionAtRun, int CurrentDatasetRevision, bool IsCurrent,
    bool IsSimulated, bool ReusedExistingAnalysis, bool ReusedCalculations, string ReviewFingerprint,
    QuestionnaireDatasetAnalysisDto Dataset, IReadOnlyList<QuestionnaireWorkflowFinding> Findings,
    IReadOnlyList<QuestionnaireMappingSuggestionDto> RelationshipSuggestions, IReadOnlyList<string> Warnings,
    DateTime SavedUtc);

public enum QuestionnaireFindingDecisionKind { KeepDraft, Approve, Exclude }
public sealed record QuestionnaireFindingDecision(Guid FindingId, QuestionnaireFindingDecisionKind Decision,
    string? EditedInterpretation = null);
public sealed record ReviewQuestionnaireWorkflowRequest(Guid WorkspaceId, Guid QuestionnaireId, Guid AnalysisId,
    string ExpectedReviewFingerprint, IReadOnlyList<QuestionnaireFindingDecision> Decisions, bool LimitationsReviewed);

public enum QuestionnaireEvidenceReadinessState
{ Unnecessary, Unavailable, NotAnalysed, NeedsReview, ApprovedCurrent, Outdated, Simulated, Conflicting }
public sealed record QuestionnaireEvidenceInstrument(Guid Id, string Title, int ImportedSubmissions,
    bool IsSimulated, bool HasCurrentAnalysis, int ApprovedFindings);
public sealed record QuestionnaireEvidenceReadiness(Guid WorkspaceId, Guid SectionId,
    QuestionnaireEvidenceReadinessState State, bool RequiresEvidence, string Message,
    IReadOnlyList<QuestionnaireEvidenceInstrument> Instruments, IReadOnlyList<Guid> ApprovedRunIds,
    IReadOnlyList<string> Limitations);

/// <summary>Coordinates existing calculators, saved runs and evidence services; never generates AI content.</summary>
public interface IQuestionnaireWorkflowService
{
    Task<QuestionnaireWorkflowSnapshot> AnalyseEntireQuestionnaireAsync(QuestionnaireWorkflowRequest request,
        IProgress<QuestionnaireAnalysisProgress>? progress = null, CancellationToken cancellationToken = default);
    Task<QuestionnaireWorkflowSnapshot?> LoadLatestAnalysisAsync(Guid workspaceId, Guid questionnaireId,
        bool includeSimulated = false, CancellationToken cancellationToken = default);
    Task<QuestionnaireWorkflowSnapshot> ReviewFindingsAsync(ReviewQuestionnaireWorkflowRequest request,
        CancellationToken cancellationToken = default);
    Task<QuestionnaireEvidenceReadiness> GetEvidenceReadinessAsync(Guid workspaceId, Guid sectionId,
        CancellationToken cancellationToken = default);
}
