using System.Globalization;
using System.Windows;
using System.Windows.Data;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Desktop.Converters;

/// <summary>Readable labels leave the original enum-valued classification selection intact.</summary>
public sealed class QuestionnaireFieldRoleLabelConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is QuestionnaireFieldRole role ? QuestionnairePresentationLabels.Role(role) : "Review classification";
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => DependencyProperty.UnsetValue;
}
