using System.Globalization;
using System.Windows;
using System.Windows.Data;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Desktop.Converters;

/// <summary>Displays ordinary question-type names while preserving the existing typed binding values.</summary>
public sealed class QuestionnaireTypeLabelConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        QuestionnaireQuestionType.OpenEndedText => "Written response", QuestionnaireQuestionType.YesNo => "Yes / No",
        QuestionnaireQuestionType.SingleChoice => "Single choice", QuestionnaireQuestionType.MultipleChoice => "Multiple selections",
        QuestionnaireQuestionType.LikertScale => "Likert scale", QuestionnaireQuestionType.Numeric => "Numerical response",
        QuestionnaireQuestionType.ShortText => "Short text", QuestionnaireQuestionType.LongText => "Long text",
        QuestionnaireQuestionType.Dropdown => "Dropdown", QuestionnaireQuestionType.Checkboxes => "Checkboxes",
        QuestionnaireQuestionType.RatingScale => "Rating scale", QuestionnaireQuestionType.AgreementScale => "Agreement scale",
        QuestionnaireQuestionType.FrequencyScale => "Frequency scale", QuestionnaireQuestionType.SatisfactionScale => "Satisfaction scale",
        QuestionnaireQuestionType.Ranking => "Ranking (analysis unavailable)",
        QuestionnaireQuestionType.MultipleChoiceGrid => "Multiple choice grid (analysis unavailable)",
        QuestionnaireQuestionType.CheckboxGrid => "Checkbox grid (analysis unavailable)",
        QuestionnaireQuestionType.Date => "Date", _ => "Review unsupported type"
    };
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => DependencyProperty.UnsetValue;
}
