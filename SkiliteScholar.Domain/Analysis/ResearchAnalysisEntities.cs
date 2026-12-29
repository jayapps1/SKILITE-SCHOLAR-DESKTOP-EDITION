namespace SkiliteScholar.Domain.Analysis;

public enum AnalysisMethodKind
{
    DescriptiveSummary = 0,
    FrequencyDistribution = 1,
    MultipleResponseSummary = 2,
    CrossTabChiSquare = 3,
    FisherExactTest = 4,
    PearsonCorrelation = 5,
    SpearmanCorrelation = 6,
    IndependentTTest = 7,
    PairedTTest = 8,
    OneWayAnova = 9,
    MannWhitneyU = 10,
    KruskalWallis = 11,
    LinearRegression = 12,
    CronbachAlpha = 13,
    QualitativeThematicSummary = 14,
    ObjectiveMultiQuestionnaireSynthesis = 15
}

public enum AnalysisFindingStatus
{
    Recommendation = 0,
    Completed = 1,
    DraftInterpretation = 2,
    ReviewedFinding = 3,
    ApprovedFinding = 4
}

public enum StatisticalChartType
{
    VerticalBar = 0,
    HorizontalBar = 1,
    Pie = 2,
    Doughnut = 3,
    GroupedBar = 4,
    StackedBar = 5,
    DivergingLikert = 6,
    Histogram = 7,
    BoxPlot = 8,
    ScatterPlot = 9,
    Line = 10,
    CrossTabHeatmap = 11,
    CorrelationHeatmap = 12
}

public enum VariableMeasurementLevel
{
    Nominal = 0,
    Ordinal = 1,
    LikertScale = 2,
    ContinuousNumeric = 3,
    MultipleResponse = 4,
    OpenEndedText = 5,
    DateOrTime = 6,
    IdentifierOrPii = 7,
    UnsupportedStructure,
}

/// <summary>
/// Persisted, reproducible statistical analysis run scoped strictly to one researcher's workspace
/// and bound to a specific questionnaire dataset revision so stale runs are detected automatically.
/// </summary>
public sealed class ResearchAnalysisRun
{
    public const int MaxTitleLength = 260;

    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ResearcherId { get; set; }
    public Guid QuestionnaireId { get; set; }
    public int DatasetRevisionAtRun { get; set; }
    public string Title { get; set; } = string.Empty;
    public AnalysisMethodKind Method { get; set; }
    public AnalysisFindingStatus Status { get; set; } = AnalysisFindingStatus.Completed;
    public string SelectedVariablesJson { get; set; } = "[]";
    public string ParametersJson { get; set; } = "{}";
    public string ResultsJson { get; set; } = "{}";
    public string ChartConfigJson { get; set; } = "{}";
    public string? AcademicInterpretation { get; set; }
    public string LinkedObjectiveIdsJson { get; set; } = "[]";
    public string LinkedResearchQuestionIdsJson { get; set; } = "[]";
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>
/// Researcher-managed (or AI-suggested &amp; explicitly approved) qualitative theme code
/// anchored to actual open-ended questionnaire responses and respondent identifiers.
/// </summary>
public sealed class QualitativeThemeCode
{
    public const int MaxThemeNameLength = 180;

    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ResearcherId { get; set; }
    public Guid QuestionnaireId { get; set; }
    public Guid QuestionId { get; set; }
    public string ThemeName { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsAiSuggested { get; set; }
    public bool IsApproved { get; set; }
    public string SupportingRespondentIdsJson { get; set; } = "[]";
    public string SupportingQuotesJson { get; set; } = "[]";
    public string LinkedObjectiveIdsJson { get; set; } = "[]";
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}
