using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Application.Analysis;

/// <summary>
/// Lightweight navigation state bridge allowing Questionnaires &amp; Data ("Analyse Dataset")
/// to open the dedicated Research Analysis workspace with the chosen dataset preselected.
/// </summary>
public interface IResearchAnalysisNavigationContext
{
    Guid? PendingQuestionnaireId { get; set; }
    Guid? ConsumePendingQuestionnaireId();
    void PrepareManagerRequest(ResearchAnalysisManagerRequest request) => PendingQuestionnaireId = request.QuestionnaireId;
    ResearchAnalysisManagerRequest? ConsumeManagerRequest() => null;
    void PrepareWriterQuestionnaireHandoff(WriterQuestionnaireHandoff request) { }
    WriterQuestionnaireHandoff? ConsumeQuestionnaireHandoff(Guid workspace, Guid researcher) => null;
    WriterQuestionnaireHandoff? GetWriterReturnTarget(Guid workspace, Guid researcher) => null;
    void PrepareWriterReturn(WriterQuestionnaireHandoff request) { }
    WriterQuestionnaireHandoff? ConsumeWriterReturn(Guid workspace, Guid researcher) => null;
}

/// <summary>One-use navigation identity only. Manuscript text and private responses never enter this bridge.</summary>
public sealed record WriterQuestionnaireHandoff(Guid Id, Guid WorkspaceId, Guid ResearcherId,
    Guid WriterSectionId, int WriterSectionVersion, Guid? QuestionnaireId, bool Analyse, bool IncludeSimulated = false);

/// <summary>One-use, workspace/researcher-bound handoff to existing review/export controls.</summary>
public sealed record ResearchAnalysisManagerRequest(Guid WorkspaceId, Guid ResearcherId, Guid QuestionnaireId,
    QuestionnaireAnalysisScope Scope = QuestionnaireAnalysisScope.EntireQuestionnaire, bool IncludeSimulated = false,
    Guid? SavedRunId = null, StatisticalAnalysisResultDto? CalculatedResult = null, bool OpenAdvancedSettings = false);

public sealed record VariableValidationSummaryDto(
    Guid QuestionId,
    string VariableCode,
    string QuestionText,
    string? SectionTitle,
    QuestionnaireQuestionType QuestionType,
    VariableMeasurementLevel MeasurementLevel,
    int TotalCount,
    int ValidCount,
    int MissingCount,
    int InvalidCount,
    int DistinctValueCount,
    bool IsPotentialPiiOrIdentifier,
    bool IsEligibleForNumericStats,
    IReadOnlyList<string> RecommendedMethods,
    IReadOnlyList<string> Notes)
{
    public int NonApplicableCount { get; init; }
}

public sealed record DatasetValidationReportDto(
    Guid WorkspaceId,
    Guid QuestionnaireId,
    string QuestionnaireTitle,
    DatasetSourceType SourceType,
    int DatasetRevision,
    int TotalRespondents,
    int DuplicateFlaggedRespondents,
    int ExcludedRespondents,
    int TotalVariables,
    int EligibleAnalyticalVariables,
    int PiiOrIdentifierVariables,
    int OpenEndedVariables,
    string ValidationStatusLabel,
    IReadOnlyList<string> DatasetWarnings,
    IReadOnlyList<VariableValidationSummaryDto> Variables,
    IReadOnlyList<string> RecommendedIntents);

public sealed record RunStatisticalAnalysisRequest(
    Guid WorkspaceId,
    Guid QuestionnaireId,
    AnalysisMethodKind Method,
    IReadOnlyList<Guid> SelectedQuestionIds,
    Guid? GroupingQuestionId = null,
    Guid? SecondaryQuestionId = null,
    bool ExcludePotentialDuplicates = false,
    double ConfidenceLevel = 0.95);

public sealed record StatisticalTableDto(
    string Title,
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    string? Footnote = null);

public sealed record ChartDataSeriesDto(
    string SeriesName,
    IReadOnlyList<string> Categories,
    IReadOnlyList<double> Values,
    IReadOnlyList<double>? SecondaryValues = null);

public sealed record ChartMatrixDataDto(
    IReadOnlyList<string> RowLabels,
    IReadOnlyList<string> ColumnLabels,
    double[][] MatrixValues,
    double MinScale,
    double MaxScale,
    string ValueFormat = "F2");

public sealed record StatisticalAnalysisResultDto(
    bool Succeeded,
    Guid WorkspaceId,
    Guid QuestionnaireId,
    string QuestionnaireTitle,
    int DatasetRevision,
    AnalysisMethodKind Method,
    string MethodDisplayName,
    string VariableSummaryTitle,
    int SampleSize,
    int ValidCount,
    int MissingCount,
    int ExcludedCount,
    string? PrimaryStatisticLabel,
    double? PrimaryStatisticValue,
    double? DegreesOfFreedom,
    double? PValue,
    double? EffectSizeValue,
    string? EffectSizeLabel,
    string? ConfidenceIntervalText,
    IReadOnlyList<StatisticalTableDto> Tables,
    IReadOnlyList<string> AssumptionsAndLimitations,
    IReadOnlyList<string> AlternativeRecommendations,
    StatisticalChartType RecommendedChartType,
    IReadOnlyList<StatisticalChartType> EligibleChartTypes,
    IReadOnlyList<ChartDataSeriesDto> ChartSeries,
    ChartMatrixDataDto? MatrixData,
    string ProvenanceSummary,
    DateTime ComputedUtc,
    string? ErrorMessage = null)
{
    public IReadOnlyList<Guid> QuestionIds { get; init; } = [];
    public IReadOnlyList<StatisticalAnalysisResultDto> ItemResults { get; init; } = [];
    public bool IsSimulated { get; init; }
    public string? TargetPopulation { get; init; }
    public string? ResearchPurpose { get; init; }
    public string? ParametersJson { get; init; }
    public int NonApplicableCellCount { get; init; }
}

public sealed record ChartCustomizationOptions(
    StatisticalChartType ChartType,
    string? Title = null,
    string? XAxisLabel = null,
    string? YAxisLabel = null,
    bool ShowLegend = true,
    bool ShowDataLabels = true,
    bool DisplayPercentages = false,
    bool SortByValueDescending = false,
    int DecimalPlaces = 1,
    string ColorPalette = "AcademicBlue",
    int FontSize = 12,
    int Width = 960,
    int Height = 560,
    string? AcademicCaption = null);

public sealed record RenderedStatisticalChart(
    string SvgMarkup,
    byte[] PngBytes,
    int Width,
    int Height,
    string Caption);

public sealed record SavedAnalysisRunDto(
    Guid Id,
    Guid WorkspaceId,
    Guid QuestionnaireId,
    string QuestionnaireTitle,
    int DatasetRevisionAtRun,
    int CurrentDatasetRevision,
    bool IsPotentiallyStale,
    string Title,
    AnalysisMethodKind Method,
    AnalysisFindingStatus Status,
    StatisticalAnalysisResultDto? Result,
    ChartCustomizationOptions? ChartOptions,
    string? AcademicInterpretation,
    IReadOnlyList<Guid> LinkedObjectiveIds,
    IReadOnlyList<Guid> LinkedResearchQuestionIds,
    DateTime CreatedUtc,
    DateTime UpdatedUtc)
{
    public bool IsWholeQuestionnaireAggregate { get; init; }
}

public sealed record SaveAnalysisRunRequest(
    Guid WorkspaceId,
    Guid QuestionnaireId,
    string Title,
    StatisticalAnalysisResultDto Result,
    ChartCustomizationOptions? ChartOptions = null,
    string? AcademicInterpretation = null,
    AnalysisFindingStatus Status = AnalysisFindingStatus.Completed,
    IReadOnlyList<Guid>? LinkedObjectiveIds = null,
    IReadOnlyList<Guid>? LinkedResearchQuestionIds = null);

public sealed record ObjectivePopulationEvidenceDto(
    Guid QuestionnaireId,
    string QuestionnaireTitle,
    DatasetSourceType SourceType,
    int RespondentCount,
    int LinkedVariableCount,
    IReadOnlyList<string> KeyVariableSummaries)
{
    public string? Population { get; init; }
    public string? Purpose { get; init; }
    public bool IsSimulated { get; init; }
    public IReadOnlyList<string> ApprovedFindings { get; init; } = [];
}

public sealed record MultiQuestionnaireObjectiveSynthesisDto(
    Guid ObjectiveId,
    string ObjectiveStatement,
    IReadOnlyList<ObjectivePopulationEvidenceDto> Populations,
    IReadOnlyList<string> CompatibilityWarnings);

public sealed record QualitativeResponseItemDto(
    Guid RespondentId,
    string RespondentCode,
    string ResponseText,
    DateTime? SubmittedUtc);

public sealed record QualitativeThemeCodeDto(
    Guid Id,
    Guid QuestionnaireId,
    Guid QuestionId,
    string ThemeName,
    string? Description,
    bool IsAiSuggested,
    bool IsApproved,
    int MentionCount,
    IReadOnlyList<string> SupportingQuotes,
    IReadOnlyList<Guid> LinkedObjectiveIds,
    DateTime UpdatedUtc);

public sealed record SaveQualitativeThemeRequest(
    Guid WorkspaceId,
    Guid QuestionnaireId,
    Guid QuestionId,
    string ThemeName,
    string? Description,
    bool IsAiSuggested,
    bool IsApproved,
    IReadOnlyList<Guid> SupportingRespondentIds,
    IReadOnlyList<string> SupportingQuotes,
    IReadOnlyList<Guid>? LinkedObjectiveIds = null);

public interface IStatisticalAnalysisService
{
    Task<QuestionnaireBatchAnalysisDto> CompareQuestionnaireItemsAsync(QuestionnaireItemComparisonRequest request,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();
    Task<QuestionnaireBatchAnalysisDto> AnalyseQuestionnairesAsync(QuestionnaireBatchAnalysisRequest request,
        IProgress<QuestionnaireAnalysisProgress>? progress = null, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();
    Task<DatasetValidationReportDto> ValidateDatasetAsync(
        Guid workspaceId,
        Guid questionnaireId,
        CancellationToken cancellationToken = default);

    Task<StatisticalAnalysisResultDto> RunAnalysisAsync(
        RunStatisticalAnalysisRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MultiQuestionnaireObjectiveSynthesisDto>> SynthesizeObjectivesAcrossQuestionnairesAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default);

    Task<SavedAnalysisRunDto> SaveAnalysisRunAsync(
        SaveAnalysisRunRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SavedAnalysisRunDto>> ListSavedRunsAsync(
        Guid workspaceId,
        Guid? questionnaireId = null,
        CancellationToken cancellationToken = default);

    Task<SavedAnalysisRunDto> UpdateRunStatusAndInterpretationAsync(
        Guid workspaceId,
        Guid runId,
        AnalysisFindingStatus status,
        string? academicInterpretation,
        CancellationToken cancellationToken = default);

    Task DeleteSavedRunAsync(
        Guid workspaceId,
        Guid runId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<QualitativeResponseItemDto>> GetOpenEndedResponsesAsync(
        Guid workspaceId,
        Guid questionnaireId,
        Guid questionId,
        string? searchQuery = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<QualitativeThemeCodeDto>> ListQualitativeThemesAsync(
        Guid workspaceId,
        Guid questionnaireId,
        Guid? questionId = null,
        CancellationToken cancellationToken = default);

    Task<QualitativeThemeCodeDto> SaveQualitativeThemeAsync(
        SaveQualitativeThemeRequest request,
        CancellationToken cancellationToken = default);

    Task<QualitativeThemeCodeDto> SetQualitativeThemeApprovalAsync(
        Guid workspaceId,
        Guid themeId,
        bool isApproved,
        CancellationToken cancellationToken = default);

    Task DeleteQualitativeThemeAsync(
        Guid workspaceId,
        Guid themeId,
        CancellationToken cancellationToken = default);
}

public interface IStatisticalChartRenderer
{
    RenderedStatisticalChart RenderChart(
        StatisticalAnalysisResultDto result,
        ChartCustomizationOptions options);

    string ExportResultsCsv(StatisticalAnalysisResultDto result);
}

public interface IResearchAnalysisReportService
{
    Task<(bool Succeeded, string Message)> InsertQuestionnaireAppendixAsync(Guid workspaceId, Guid questionnaireId,
        Guid targetSectionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    Task<(bool Succeeded, string Content, string? ModelUsed, string? ErrorMessage)> GenerateAcademicInterpretationAsync(
        Guid workspaceId,
        StatisticalAnalysisResultDto result,
        string interpretationMode,
        CancellationToken cancellationToken = default);

    Task<(bool Succeeded, string Message)> InsertResultIntoReportAsync(
        Guid workspaceId,
        Guid targetSectionId,
        StatisticalAnalysisResultDto result,
        ChartCustomizationOptions? chartOptions,
        string? academicInterpretation,
        bool includeChart,
        bool includeTable,
        bool includeInterpretation,
        CancellationToken cancellationToken = default);

    Task<(bool Succeeded, string Message)> InsertSavedAnalysisRunIntoReportAsync(
        Guid workspaceId,
        Guid targetSectionId,
        Guid analysisRunId,
        bool includeChart,
        bool includeTable,
        bool includeInterpretation,
        bool allowStaleOverride = false,
        CancellationToken cancellationToken = default);
}

public enum QuestionnaireAnalysisScope { EntireQuestionnaire, SelectedQuestions, Demographics, Objective, ResearchQuestion, Sections, WrittenResponses }
public sealed record QuestionnaireBatchAnalysisRequest(Guid WorkspaceId, IReadOnlyList<Guid> QuestionnaireIds,
    QuestionnaireAnalysisScope Scope = QuestionnaireAnalysisScope.EntireQuestionnaire,
    IReadOnlyList<Guid>? QuestionIds = null, Guid? ObjectiveId = null, Guid? ResearchQuestionId = null,
    IReadOnlyList<string>? SectionTitles = null, bool ExcludePotentialDuplicates = false,
    string? Population = null, bool IncludeSimulated = false);
public sealed record QuestionnaireAnalysisProgress(Guid QuestionnaireId, string QuestionnaireTitle, int CompletedItems, int TotalItems, string Message);
public sealed record QuestionnaireDatasetAnalysisDto(Guid QuestionnaireId, string QuestionnaireTitle, int DatasetRevision,
    string? Population, string? Purpose, bool IsSimulated, int ImportedResponses, int EligibleResponses,
    int DuplicateFlaggedResponses, int ExcludedResponses, int AdministrativeFields, int DemographicFields,
    IReadOnlyList<StatisticalAnalysisResultDto> Results);
public sealed record QuestionnaireBatchAnalysisDto(IReadOnlyList<QuestionnaireDatasetAnalysisDto> Questionnaires,
    int TotalSubmissions, string ParticipantCountNote, IReadOnlyList<string> Warnings);
public sealed record QuestionnaireItemSelection(Guid QuestionnaireId, Guid QuestionId);
public sealed record QuestionnaireItemComparisonRequest(Guid WorkspaceId, IReadOnlyList<QuestionnaireItemSelection> Items,
    bool QuestionsAndScalesReviewed, bool PopulationsAndSamplingReviewed, string ResearchIntention,
    bool IncludeSimulated = false, bool PoolRespondentSamples = false);
