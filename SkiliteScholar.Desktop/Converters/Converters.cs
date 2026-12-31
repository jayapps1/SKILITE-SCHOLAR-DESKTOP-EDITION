using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace SkiliteScholar.Desktop.Converters;

/// <summary>
/// Visible when the bound value is <c>true</c>; set <see cref="Invert"/> to reverse.
/// </summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var flag = value is true;
        return flag ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Visibility visibility && (visibility == Visibility.Visible) ^ Invert;
}

/// <summary>
/// Visible when the bound value is non-null (and, for strings, non-empty); set <see cref="Invert"/> to reverse.
/// </summary>
public sealed class NullToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var hasValue = value is string text ? !string.IsNullOrWhiteSpace(text) : value is not null;
        return hasValue ^ Invert ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Two-way converter between an enum value and a boolean, used for radio-button groups.
/// The converter parameter is the enum member name.
/// </summary>
public sealed class EnumEqualsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is null || parameter is not string name)
        {
            return false;
        }

        return string.Equals(value.ToString(), name, StringComparison.OrdinalIgnoreCase);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is true && parameter is string name)
        {
            var enumType = Nullable.GetUnderlyingType(targetType) ?? targetType;
            if (enumType.IsEnum && Enum.TryParse(enumType, name, ignoreCase: true, out var result))
            {
                return result!;
            }
        }

        return Binding.DoNothing;
    }
}

/// <summary>
/// Converts PascalCase enum identifiers into natural, user-friendly labels
/// (e.g., <c>NaturalAcademic</c> → "Natural Academic", <c>GeneratePreview</c> → "Generate Preview",
/// <c>SelectedSourcesOnly</c> → "Selected Sources Only") while preserving underlying enum values.
/// </summary>
public sealed class EnumDisplayConverter : IValueConverter
{
    public static string Humanize(object? value)
    {
        if (value is null) return string.Empty;
        if (value is SkiliteScholar.Domain.Templates.CitationStyleOption citationStyle)
            return SkiliteScholar.Domain.Templates.CitationStyleCatalog.GetDisplayName(citationStyle);
        var raw = value.ToString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;

        return raw switch
        {
            "FinalYearProjectReport" => "Final-Year Project Report",
            "AiAssisted" => "AI-Assisted",
            "AiDraftGeneration" => "AI Draft Generation",
            "AiDraftPreparation" => "AI Draft Preparation",
            "RagEmbeddings" => "RAG Embeddings",
            "LocalKeyword" => "Offline Keyword",
            "Ieee" or "IEEE" => "IEEE",
            "Apa7" or "APA" => "APA 7th Edition",
            "HarvardUk" or "Harvard" => "Harvard",
            "Chicago" => "Chicago Author-Date",
            "MLA" => "MLA 9",
            "Vancouver" => "Vancouver",
            "Numbered" => "Numeric + APA Bibliography",
            "Docx" => "Word Document (.docx)",
            "Pdf" => "PDF Document (.pdf)",
            "EditableResearchDocument" => "Editable Research Document",
            "AcademicSubmission" => "Academic Submission",
            "CompleteProject" => "Entire Project Report",
            "SelectedChapters" => "Selected Content",
            "IndividualChapter" => "Single Chapter",
            "IndividualSection" => "Single Section",
            "PreserveCompleteDocumentNumbering" => "Preserve Complete Report Numbering",
            "RenumberWithinSelection" => "Renumber Selected Content Independently",
            _ => SplitPascalCase(raw)
        };
    }

    private static string SplitPascalCase(string raw)
    {
        var sb = new System.Text.StringBuilder(raw.Length + 8);
        for (var i = 0; i < raw.Length; i++)
        {
            var c = raw[i];
            if (i > 0 && char.IsUpper(c) && (char.IsLower(raw[i - 1]) || (i + 1 < raw.Length && char.IsLower(raw[i + 1]))))
            {
                sb.Append(' ');
            }
            sb.Append(c);
        }

        return sb.ToString()
            .Replace("Ai ", "AI ", StringComparison.Ordinal)
            .Replace(" Ai", " AI", StringComparison.Ordinal)
            .Replace("Pdf", "PDF", StringComparison.Ordinal)
            .Replace("Docx", "DOCX", StringComparison.Ordinal);
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Humanize(value);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
