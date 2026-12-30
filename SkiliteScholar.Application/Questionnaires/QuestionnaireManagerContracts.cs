using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Application.Questionnaires;

/// <summary>Read-only manager data contains no respondent identifiers, raw answers or credentials.</summary>
public interface IQuestionnaireManagerService
{
    Task<QuestionnaireManagerSnapshot> LoadAsync(Guid workspaceId, bool includeSimulated = false, CancellationToken cancellationToken = default);
}

public sealed record QuestionnaireManagerSnapshot(Guid WorkspaceId, Guid ResearcherId,
    IReadOnlyList<QuestionnaireManagerItem> Questionnaires)
{
    public int Total => Questionnaires.Count;
    public int Approved => Questionnaires.Count(q => q.IsApproved);
    public int Published => Questionnaires.Count(q => q.IsPublished);
    public int ImportedSubmissions => Questionnaires.Sum(q => q.Responses.Imported);
    public int AwaitingAnalysis => Questionnaires.Count(q => q.Summary.Status != QuestionnaireStatus.Archived && q.Responses.AvailableForAnalysis > 0 && q.CurrentFindingCount == 0);
    public int AvailableFindings => Questionnaires.Sum(q => q.CurrentFindingCount);
    public int RequiringAttention => Questionnaires.Count(q => q.AttentionReasons.Count > 0);
}

/// <summary>Eligibility uses the existing validation engine; simulation is an explicit view/analysis option.</summary>
public sealed record QuestionnaireManagerResponseCounts(int Recorded, int Imported, int Eligible,
    int Excluded, int Simulated, int AvailableForAnalysis, int EligibleBeforeSimulation)
{
    public string Description => $"{Imported} imported · {Recorded} recorded · {Eligible} currently eligible · {Excluded} excluded · {Simulated} simulated · {AvailableForAnalysis} available for analysis. Item-specific valid counts may differ.";
}

public sealed record QuestionnaireManagerRelationships(IReadOnlyList<string> Objectives,
    IReadOnlyList<string> ResearchQuestions, IReadOnlyList<string> Constructs, IReadOnlyList<string> ReportSections,
    int ApprovedItems, int SuggestedItems, int RequiresReview, int UnlinkedItems, bool HasInstrumentPlan)
{
    public string ObjectivesDescription => Objectives.Count == 0 ? "No reviewed objectives linked; optional for basic summaries" : string.Join(" · ", Objectives);
    public string ResearchQuestionsDescription => ResearchQuestions.Count == 0 ? "No reviewed research questions linked" : string.Join(" · ", ResearchQuestions);
    public string ConstructsDescription => Constructs.Count == 0 ? "No constructs documented" : string.Join(" · ", Constructs);
    public string ReportSectionsDescription => ReportSections.Count == 0 ? "No report sections linked" : string.Join(" · ", ReportSections);
    public string Status => RequiresReview > 0 ? $"{RequiresReview} item(s) need relationship review"
        : ApprovedItems > 0 ? $"{ApprovedItems} item(s) have reviewed research relationships"
        : "No reviewed relationships yet; basic descriptive analysis remains available";
}

public sealed record QuestionnaireManagerFinding(Guid Id, Guid QuestionnaireId, string Title,
    string StatusLabel, bool IsCurrent, bool IsApproved, bool IsSimulated, bool HasResult,
    IReadOnlyList<string> Categories, DateTime UpdatedUtc);

public sealed record QuestionnaireManagerItem(QuestionnaireSummaryDto Summary, string Stage,
    QuestionnaireManagerResponseCounts Responses, bool IsPublished, string PublicationLabel,
    string CollectionLabel, string SynchronizationLabel, QuestionnaireManagerRelationships Relationships,
    IReadOnlyList<QuestionnaireManagerFinding> Findings, IReadOnlyList<string> AttentionReasons)
{
    public Guid Id => Summary.Id;
    public string Title => Summary.Title;
    public string Source => QuestionnairePresentationLabels.Source(Summary.SourceType);
    public string Purpose => string.IsNullOrWhiteSpace(Summary.ResearchPurpose) ? "Research purpose not documented" : Summary.ResearchPurpose;
    public string Population => string.IsNullOrWhiteSpace(Summary.TargetPopulation) ? "Target population not documented" : Summary.TargetPopulation;
    public bool IsApproved => Summary.InstrumentReviewState is "Approved" or "ReadyForCollection";
    public bool IsArchived => Summary.Status == QuestionnaireStatus.Archived;
    public bool HasResponses => Responses.Recorded > 0;
    public bool HasFindings => Findings.Count > 0;
    public bool CanSynchronize => Summary.HasGoogleCollection || Summary.SourceType is DatasetSourceType.GoogleForms or DatasetSourceType.GoogleSheets;
    public int CurrentFindingCount => Findings.Count(f => f.IsCurrent && f.HasResult);
    public int ApprovedFindingCount => Findings.Count(f => f.IsCurrent && f.IsApproved && f.HasResult && !f.IsSimulated);
    public string AnalysisLabel => Findings.Any(f => !f.IsCurrent) ? $"{CurrentFindingCount} current result(s); older findings require review"
        : CurrentFindingCount > 0 ? $"{CurrentFindingCount} saved analysis result(s)" : Responses.Recorded > 0 ? "Awaiting analysis" : "Collect responses before analysis";
    public string PrimaryAction => IsArchived ? "View questionnaire" : Responses.Recorded > 0 ? "View Responses" : IsApproved ? "Publish" : "Edit";
    public string Attention => AttentionReasons.Count == 0 ? "No outstanding manager notices" : string.Join(" · ", AttentionReasons);
}

/// <summary>Presentation labels never change canonical classifications, mappings or statistical methods.</summary>
public static class QuestionnairePresentationLabels
{
    public static string Source(DatasetSourceType value) => value switch
    {
        DatasetSourceType.ManualEntry => "Created manually", DatasetSourceType.ExcelImport => "Excel import",
        DatasetSourceType.CsvImport => "CSV import", DatasetSourceType.GoogleForms => "Google Forms",
        DatasetSourceType.GoogleSheets => "Google Sheets", DatasetSourceType.DocumentExtracted => "Imported document",
        _ => "Source information unavailable"
    };
    public static string Role(QuestionnaireFieldRole value) => value switch
    {
        QuestionnaireFieldRole.ResearchItem => "Research item", QuestionnaireFieldRole.Demographic => "Respondent characteristic",
        QuestionnaireFieldRole.Administrative => "Administrative field", QuestionnaireFieldRole.ScreeningReview => "Participation / screening",
        QuestionnaireFieldRole.Excluded => "Excluded field", _ => "Classification needs review"
    };
    public static string Mapping(QuestionnaireMappingStatus value) => value switch
    {
        QuestionnaireMappingStatus.Approved => "Approved relationship", QuestionnaireMappingStatus.Manual => "Researcher-confirmed relationship",
        QuestionnaireMappingStatus.Suggested => "Suggestion awaiting review", QuestionnaireMappingStatus.RequiresReview => "Review required",
        _ => "Not linked (optional for basic summaries)"
    };
    public static string Finding(AnalysisFindingStatus value) => value switch
    {
        AnalysisFindingStatus.ApprovedFinding => "Approved finding", AnalysisFindingStatus.ReviewedFinding => "Reviewed finding",
        AnalysisFindingStatus.DraftInterpretation => "Interpretation awaiting review", AnalysisFindingStatus.Completed => "Analysis completed; review findings",
        _ => "Recommendation; analysis not completed"
    };
}
