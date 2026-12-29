using System.Globalization;
using System.Text.Json;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Application.Questionnaires;

/// <summary>Checks authored limits without changing raw answers or inventing numeric encodings.</summary>
public static class QuestionnaireResponseRules
{
    /// <summary>Returns a correction for a nonempty answer. Missing and required handling remains canonical.</summary>
    public static string? Validate(QuestionnaireQuestionType type, string? raw, string? cleaned,
        QuestionnaireItemDesign? rules, IReadOnlyList<string> options)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var value = (cleaned ?? raw).Trim();
        if (QuestionnaireQuestionTypes.AnalysisType(type) == QuestionnaireQuestionType.Numeric
            && double.TryParse(value, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var number)
            && (!double.IsFinite(number) || number < rules?.MinimumNumericValue || number > rules?.MaximumNumericValue))
            return "Response is outside the configured finite numeric bounds.";
        if (QuestionnaireQuestionTypes.AnalysisType(type) == QuestionnaireQuestionType.OpenEndedText
            && (value.Length < rules?.MinimumTextLength || value.Length > rules?.MaximumTextLength))
            return "Response length is outside the configured text limits.";
        if (QuestionnaireQuestionTypes.AnalysisType(type) == QuestionnaireQuestionType.MultipleChoice)
        {
            var selected = value.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (selected.Distinct(StringComparer.OrdinalIgnoreCase).Count() != selected.Length
                || selected.Length < rules?.MinimumSelections || selected.Length > rules?.MaximumSelections)
                return "Selections are repeated or outside the configured selection limits.";
        }
        if (type == QuestionnaireQuestionType.Ranking)
        {
            var ranked = raw.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (ranked.Length != options.Count || ranked.Distinct(StringComparer.OrdinalIgnoreCase).Count() != ranked.Length
                || ranked.Any(label => !options.Contains(label, StringComparer.OrdinalIgnoreCase)))
                return "Rank every configured option once, in order, separated by semicolons. Scalar analysis is unavailable.";
        }
        if (QuestionnaireQuestionTypes.IsGrid(type))
        {
            try
            {
                using var json = JsonDocument.Parse(raw);
                if (rules is null || json.RootElement.ValueKind != JsonValueKind.Object) return GridCorrection;
                var rows = json.RootElement.EnumerateObject().ToArray();
                if (rows.Length != rules.GridRows.Count || rows.Select(r => r.Name).Distinct().Count() != rows.Length
                    || rows.Any(r => !rules.GridRows.Contains(r.Name, StringComparer.Ordinal))) return GridCorrection;
                foreach (var row in rows)
                {
                    var cells = type == QuestionnaireQuestionType.MultipleChoiceGrid
                        ? row.Value.ValueKind == JsonValueKind.String ? new[] { row.Value.GetString()! } : null
                        : row.Value.ValueKind == JsonValueKind.Array && row.Value.EnumerateArray().All(c => c.ValueKind == JsonValueKind.String)
                            ? row.Value.EnumerateArray().Select(c => c.GetString()!).ToArray() : null;
                    if (cells is null || cells.Any(c => !rules.GridColumns.Contains(c, StringComparer.Ordinal))
                        || cells.Distinct(StringComparer.Ordinal).Count() != cells.Length
                        || cells.Length < rules.MinimumSelections || cells.Length > rules.MaximumSelections) return GridCorrection;
                }
            }
            catch (JsonException) { return GridCorrection; }
        }
        return null;
    }

    /// <summary>Free text is explicit after the configured other-option label; a blank other answer is not valid.</summary>
    public static bool IsOtherAnswer(string value, QuestionnaireItemDesign? rules) => rules?.AllowOtherOption == true
        && value.StartsWith(rules.OtherOptionLabel + ":", StringComparison.OrdinalIgnoreCase)
        && !string.IsNullOrWhiteSpace(value[(rules.OtherOptionLabel.Length + 1)..]);

    /// <summary>Only measurement-affecting rules participate; mapping notes and authorship do not reinterpret answers.</summary>
    public static string Signature(QuestionnaireItemDesign? rules) => JsonSerializer.Serialize(new
    {
        Rows = rules?.GridRows ?? [], Columns = rules?.GridColumns ?? [], rules?.MinimumSelections, rules?.MaximumSelections,
        rules?.MinimumTextLength, rules?.MaximumTextLength, rules?.MinimumNumericValue, rules?.MaximumNumericValue,
        AllowOtherOption = rules?.AllowOtherOption ?? false, OtherOptionLabel = rules?.AllowOtherOption == true ? rules.OtherOptionLabel : null
    });

    private const string GridCorrection = "Use a JSON object with each configured row once and configured column labels as answers (one string per single-choice row, an array per checkbox row). Scalar analysis is unavailable.";
}
