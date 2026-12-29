using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Application.Questionnaires;

/// <summary>Limits paid work to the explicitly requested part of an instrument.</summary>
public enum QuestionnaireGenerationOperation { CompleteInstrument, Section, AdditionalItems, AlternativeWording, ResponseOptions, QualitySuggestions }

/// <summary>A researcher-reviewed generation configuration. Count and scope are editable rather than fixed by discipline.</summary>
public sealed record QuestionnaireGenerationRequest(Guid WorkspaceId, string ExpectedPlanFingerprint,
    string Title, string Population, string Purpose, string CollectionStage, int QuestionCount,
    string Language, string Instructions, QuestionnaireGenerationOperation Operation = QuestionnaireGenerationOperation.CompleteInstrument,
    Guid? InstrumentPlanId = null, Guid? ExistingQuestionnaireId = null, Guid? SelectedQuestionId = null,
    string? SectionTitle = null, Guid? ProviderProfileId = null, string? ModelId = null,
    bool ExternalTransmissionApproved = false)
{
    /// <summary>New researcher-initiated retry identity; repeated delivery of the same failed attempt is not billed again.</summary>
    public Guid? RetryAttemptId { get; init; }
    public int? ExpectedInstrumentRevision { get; init; }
}

/// <summary>Suggested relationships remain separate from approved canonical mappings.</summary>
public sealed record GeneratedQuestionnaireItem(string Code, string Wording, QuestionnaireQuestionType Type,
    string? Section, bool Required, IReadOnlyList<string> Options, IReadOnlyList<Guid> ObjectiveIds,
    IReadOnlyList<Guid> ResearchQuestionIds, string Construct, string AnalysisMethod, string Explanation)
{
    /// <summary>Structured grids retain human row/column labels; scalar analysis is unavailable.</summary>
    public IReadOnlyList<string> GridRows { get; init; } = [];
    public IReadOnlyList<string> GridColumns { get; init; } = [];
}

/// <summary>Editable provider output is a draft, never a published or scientifically validated instrument.</summary>
public sealed record GeneratedQuestionnaireDraft(string Introduction, string Instructions, string Consent,
    string Closing, IReadOnlyList<GeneratedQuestionnaireItem> Items);

public interface IQuestionnaireDraftGenerationService
{
    /// <summary>Uses the existing billed provider abstraction after explicit transmission consent.</summary>
    Task<GeneratedQuestionnaireDraft> GenerateAsync(QuestionnaireGenerationRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Records independent successes and failures so retry does not discard completed instruments.</summary>
public sealed record QuestionnaireBatchGenerationResult(IReadOnlyList<QuestionnaireSummaryDto> Completed, IReadOnlyList<string> Errors);

public interface IQuestionnaireBatchGenerationService
{
    /// <summary>Creates separate editable drafts for selected approved plans and reuses already saved batch results.</summary>
    Task<QuestionnaireBatchGenerationResult> GenerateAsync(Guid operationId, IReadOnlyList<QuestionnaireGenerationRequest> requests,
        CancellationToken cancellationToken = default);
}
