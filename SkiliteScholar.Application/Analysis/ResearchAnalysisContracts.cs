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
}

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
    IReadOnlyList<string> Notes);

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
    string? ErrorMessage = null);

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
    DateTime UpdatedUtc);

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
    IReadOnlyList<string> KeyVariableSummaries);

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
}
