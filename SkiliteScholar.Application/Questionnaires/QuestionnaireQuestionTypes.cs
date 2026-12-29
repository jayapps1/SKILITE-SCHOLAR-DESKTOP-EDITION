using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Application.Questionnaires;

/// <summary>Preserves authoring types while routing compatible values to existing analysis methods.</summary>
public static class QuestionnaireQuestionTypes
{
    /// <summary>Null means the response structure must remain unanalysed by the installed scalar calculators.</summary>
    public static QuestionnaireQuestionType? AnalysisType(QuestionnaireQuestionType type) => type switch
    {
        QuestionnaireQuestionType.OpenEndedText or QuestionnaireQuestionType.ShortText or QuestionnaireQuestionType.LongText => QuestionnaireQuestionType.OpenEndedText,
        QuestionnaireQuestionType.SingleChoice or QuestionnaireQuestionType.Dropdown => QuestionnaireQuestionType.SingleChoice,
        QuestionnaireQuestionType.MultipleChoice or QuestionnaireQuestionType.Checkboxes => QuestionnaireQuestionType.MultipleChoice,
        QuestionnaireQuestionType.LikertScale or QuestionnaireQuestionType.RatingScale or QuestionnaireQuestionType.AgreementScale
            or QuestionnaireQuestionType.FrequencyScale or QuestionnaireQuestionType.SatisfactionScale => QuestionnaireQuestionType.LikertScale,
        QuestionnaireQuestionType.YesNo => QuestionnaireQuestionType.YesNo,
        QuestionnaireQuestionType.Numeric => QuestionnaireQuestionType.Numeric,
        QuestionnaireQuestionType.Date => QuestionnaireQuestionType.Date,
        _ => null
    };

    public static bool IsGrid(QuestionnaireQuestionType type) => type is QuestionnaireQuestionType.MultipleChoiceGrid or QuestionnaireQuestionType.CheckboxGrid;
    public static string AnalysisAvailability(QuestionnaireQuestionType type) => AnalysisType(type) is null
        ? "Structure retained. Ranking/grid statistical analysis is not available in the installed scalar calculators."
        : "Compatible existing analysis methods remain available; measurement assumptions still require review.";

    /// <summary>Defaults are editable instrument scaffolding and never a claim of a validated measurement scale.</summary>
    public static IReadOnlyList<string> DefaultOptions(QuestionnaireQuestionType type) => type switch
    {
        QuestionnaireQuestionType.YesNo => ["Yes", "No"],
        QuestionnaireQuestionType.FrequencyScale => ["Never", "Rarely", "Sometimes", "Often", "Always"],
        QuestionnaireQuestionType.SatisfactionScale => ["Very dissatisfied", "Dissatisfied", "Neither satisfied nor dissatisfied", "Satisfied", "Very satisfied"],
        QuestionnaireQuestionType.RatingScale => ["1", "2", "3", "4", "5"],
        QuestionnaireQuestionType.AgreementScale or QuestionnaireQuestionType.LikertScale => ["1 - Strongly Disagree", "2 - Disagree", "3 - Neutral", "4 - Agree", "5 - Strongly Agree"],
        _ => []
    };
}
