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
    IReadOnlyList<ResearchCustomFieldOptionDto> Options);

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
    ResearchStarterReadiness Readiness);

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
    IReadOnlyList<ResearchCustomFieldDto> CustomFields);

public sealed record ContextCustomFieldEntry(
    Guid FieldId,
    string Name,
    CustomFieldType FieldType,
    string? Value,
    bool IsMissing);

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
    DateTime GeneratedUtc);

public interface IResearchStarterService
{
    Task<ResearchStarterDto?> GetForWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    Task<ResearchStarterDto> CreateOrGetDraftAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    Task<ResearchStarterDto> SaveDraftAsync(Guid workspaceId, SaveResearchStarterRequest request, CancellationToken cancellationToken = default);

    Task<ResearchStarterDto> MarkReadyAsync(Guid workspaceId, SaveResearchStarterRequest request, CancellationToken cancellationToken = default);

    Task<ResearchStarterDto> ReopenAsDraftAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    Task<ResearchStarterStatus> GetStatusAsync(Guid workspaceId, CancellationToken cancellationToken = default);
}

public interface IResearchStarterContextService
{
    Task<ResearchStarterContextSnapshot?> BuildSnapshotAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    string FormatAsReadableText(ResearchStarterContextSnapshot snapshot);

    string FormatAsJson(ResearchStarterContextSnapshot snapshot);
}
