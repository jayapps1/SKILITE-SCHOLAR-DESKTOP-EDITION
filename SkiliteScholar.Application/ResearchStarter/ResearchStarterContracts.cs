using SkiliteScholar.Application.Auth;
using SkiliteScholar.Domain.ResearchStarter;

namespace SkiliteScholar.Application.ResearchStarter;

public sealed class ResearchStarterConcurrencyException(string message) : Exception(message);

public sealed record ResearchObjectiveDto(
    Guid Id,
    string Statement,
    string? Category,
    int DisplayOrder);

public sealed record ResearchQuestionDto(
    Guid Id,
    string QuestionText,
    int DisplayOrder,
    IReadOnlyList<Guid> RelatedObjectiveIds);

public sealed record ResearchCustomFieldOptionDto(
    Guid Id,
    string Label,
    int DisplayOrder);

public sealed record ResearchCustomFieldDto(
    Guid Id,
    string Name,
    string? Description,
    CustomFieldType FieldType,
    string? SerializedValue,
    string? DefaultValue,
    bool IsRequired,
    int DisplayOrder,
    bool IncludeInAiContext,
    CustomFieldStatus Status,
    IReadOnlyList<ResearchCustomFieldOptionDto> Options,
    Guid? TargetTemplateSectionId = null);

/// <summary>
/// Expanded structured research, methodology, software engineering, implementation status,
/// and project-specific academic metadata persisted alongside the core Research Starter.
/// </summary>
public sealed record ResearchStarterExtendedProfileDto(
    string? BackgroundOfStudy = null,
    string? Delimitations = null,
    string? StudyArea = null,
    string? TargetPopulation = null,
    string? ResearchMethodology = null,
    string? DataCollectionMethods = null,
    string? SoftwareDevelopmentMethodology = null,
    string? TechnologyStack = null,
    string? SystemArchitecture = null,
    string? FunctionalRequirementsSummary = null,
    string? NonFunctionalRequirementsSummary = null,
    ProjectImplementationStatus ImplementationStatus = ProjectImplementationStatus.Proposed,
    string? ImplementationEvaluationNotes = null,
    string? ProjectInstitution = null,
    string? ProjectDepartment = null,
    string? ProjectProgramme = null,
    string? ProjectAcademicLevel = null,
    string? PreferredCitationStyle = null,
    IReadOnlyList<SkiliteScholar.Application.Writer.ResearchDecisionRecordDto>? GovernedDecisions = null)
{
    public static ResearchStarterExtendedProfileDto Empty { get; } = new();
}

public sealed record WritingPreferencesDto(
    string PreferredLanguage,
    WritingStylePreference WritingStyle,
    EnglishSpellingConvention SpellingConvention,
    ExplanationDepthPreference ExplanationDepth,
    string? AdditionalInstructions)
{
    public static WritingPreferencesDto Default { get; } = new(
        "English",
        WritingStylePreference.NaturalAcademic,
        EnglishSpellingConvention.British,
        ExplanationDepthPreference.Balanced,
        null);
}

public sealed record ResearchStarterDto(
    Guid Id,
    Guid WorkspaceId,
    string ProjectTitle,
    string? ProjectDescription,
    string? ProjectType,
    string? TargetUsers,
    string? ProposedSolution,
    string? ProblemDescription,
    string? ExistingSituation,
    string? CurrentChallenges,
    string? AffectedStakeholders,
    string? ProposedImprovement,
    string? Significance,
    string? ResearchAim,
    string? Scope,
    string? Limitations,
    string? Assumptions,
    string? ExpectedOutcomes,
    int LastCompletedStep,
    ResearchStarterStatus Status,
    int ContextRevision,
    int ConcurrencyVersion,
    bool IsWorkspaceArchived,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    WritingPreferencesDto WritingPreferences,
    IReadOnlyList<ResearchObjectiveDto> Objectives,
    IReadOnlyList<ResearchQuestionDto> Questions,
    IReadOnlyList<ResearchCustomFieldDto> CustomFields,
    ResearchStarterReadiness Readiness,
    ResearchStarterExtendedProfileDto? ExtendedProfile = null,
    SkiliteScholar.Domain.Workspaces.ResearchDiscipline? WorkspaceDiscipline = null);

public sealed record SaveResearchStarterRequest(
    string ProjectTitle,
    string? ProjectDescription,
    string? ProjectType,
    string? TargetUsers,
    string? ProposedSolution,
    string? ProblemDescription,
    string? ExistingSituation,
    string? CurrentChallenges,
    string? AffectedStakeholders,
    string? ProposedImprovement,
    string? Significance,
    string? ResearchAim,
    string? Scope,
    string? Limitations,
    string? Assumptions,
    string? ExpectedOutcomes,
    int LastCompletedStep,
    int ExpectedConcurrencyVersion,
    WritingPreferencesDto WritingPreferences,
    IReadOnlyList<ResearchObjectiveDto> Objectives,
    IReadOnlyList<ResearchQuestionDto> Questions,
    IReadOnlyList<ResearchCustomFieldDto> CustomFields,
    ResearchStarterExtendedProfileDto? ExtendedProfile = null,
    string? AlignmentImpactFingerprint = null,
    bool ApproveAlignmentAmendment = false,
    string? AlignmentAmendmentReason = null,
    SkiliteScholar.Domain.Workspaces.ResearchDiscipline? WorkspaceDiscipline = null);

public sealed record ContextCustomFieldEntry(
    Guid FieldId,
    string Name,
    CustomFieldType FieldType,
    string? Value,
    bool IsMissing,
    Guid? TargetTemplateSectionId = null);

/// <summary>
/// Immutable, read-only local project context snapshot prepared for future AI and template modules.
/// Never includes personal identifiers, phone numbers, email addresses, index numbers, or credentials.
/// </summary>
public sealed record ResearchStarterContextSnapshot(
    Guid WorkspaceId,
    int ContextRevision,
    ResearchStarterStatus StarterStatus,
    string ResearchDiscipline,
    string ProjectTitle,
    string? ProjectDescription,
    string? ProjectType,
    string? TargetUsers,
    string? ProposedSolution,
    string? ProblemDescription,
    string? ExistingSituation,
    string? CurrentChallenges,
    string? AffectedStakeholders,
    string? ProposedImprovement,
    string? Significance,
    string? ResearchAim,
    IReadOnlyList<ResearchObjectiveDto> Objectives,
    IReadOnlyList<ResearchQuestionDto> Questions,
    string? Scope,
    string? Limitations,
    string? Assumptions,
    string? ExpectedOutcomes,
    AcademicContextSnapshot AcademicContext,
    IReadOnlyList<ContextCustomFieldEntry> IncludedCustomFields,
    WritingPreferencesDto WritingPreferences,
    IReadOnlyList<string> MissingInformationWarnings,
    DateTime GeneratedUtc,
    ResearchStarterExtendedProfileDto? ExtendedProfile = null,
    SkiliteScholar.Domain.Workspaces.ResearchDiscipline? WorkspaceDiscipline = null);

public interface IResearchStarterService
{
    Task<ResearchStarterDto?> GetForWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    Task<ResearchStarterDto> CreateOrGetDraftAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    Task<ResearchStarterDto> SaveDraftAsync(Guid workspaceId, SaveResearchStarterRequest request, CancellationToken cancellationToken = default);

    Task<ResearchStarterDto> MarkReadyAsync(Guid workspaceId, SaveResearchStarterRequest request, CancellationToken cancellationToken = default);

    Task<ResearchStarterDto> ReopenAsDraftAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    Task<ResearchStarterStatus> GetStatusAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SkiliteScholar.Application.Writer.ResearchDecisionRecordDto>> GetGovernedDecisionsAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SkiliteScholar.Application.Writer.ResearchDecisionRecordDto>> SaveGovernedDecisionsAsync(
        Guid workspaceId,
        IReadOnlyList<SkiliteScholar.Application.Writer.ResearchDecisionRecordDto> decisions,
        CancellationToken cancellationToken = default);

    Task<SkiliteScholar.Application.Writer.DecisionImpactAssessmentDto> AssessDecisionChangeImpactAsync(
        Guid workspaceId,
        SkiliteScholar.Application.Writer.ResearchDecisionRecordDto existingDecision,
        string newValue,
        string? reasoning = null,
        CancellationToken cancellationToken = default);
}

public interface IResearchStarterContextService
{
    Task<ResearchStarterContextSnapshot?> BuildSnapshotAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    string FormatAsReadableText(ResearchStarterContextSnapshot snapshot);

    string FormatAsJson(ResearchStarterContextSnapshot snapshot);
}
