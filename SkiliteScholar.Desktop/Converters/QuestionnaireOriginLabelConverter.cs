using System.Globalization;
using System.Windows;
using System.Windows.Data;
using SkiliteScholar.Application.Questionnaires;

namespace SkiliteScholar.Desktop.Converters;

/// <summary>Shows authorship choices without implying that draft material is a validated instrument.</summary>
public sealed class QuestionnaireOriginLabelConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        QuestionnaireItemOrigin.ResearcherCreated => "Researcher created",
        QuestionnaireItemOrigin.AiGenerated => "AI generated draft",
        QuestionnaireItemOrigin.Imported => "Imported instrument",
        QuestionnaireItemOrigin.AdaptedPublishedInstrument => "Adapted published instrument (attribution required)",
        _ => "Review authorship"
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => DependencyProperty.UnsetValue;
}
