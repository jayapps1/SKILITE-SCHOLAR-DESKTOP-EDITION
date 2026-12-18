using System.Globalization;
using System.Text.Json;

namespace SkiliteScholar.Domain.ResearchStarter;

public sealed record CustomFieldValidationResult(bool IsValid, string? NormalizedValue, string? ErrorMessage);

public sealed record CustomFieldTypeConversionResult(
    bool IsCompatible,
    string? ConvertedValue,
    bool RequiresConfirmation,
    string? WarningMessage);

/// <summary>
/// Validates and safely converts dynamic custom field values according to their declared <see cref="CustomFieldType"/>.
/// </summary>
public static class CustomFieldValueValidator
{
    public const int MaxSingleLineLength = 300;
    public const int MaxMultilineLength = 4000;
    public const int MaxListItems = 50;

    public static CustomFieldValidationResult ValidateAndNormalize(
        CustomFieldType fieldType,
        string? rawValue,
        bool isRequired,
        IReadOnlyList<string>? choiceOptions = null)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            return isRequired
                ? new CustomFieldValidationResult(false, null, "This required field must have a value.")
                : new CustomFieldValidationResult(true, null, null);
        }

        var trimmed = rawValue.Trim();

        switch (fieldType)
        {
            case CustomFieldType.SingleLineText:
                if (trimmed.Contains('\n') || trimmed.Contains('\r'))
                {
                    trimmed = trimmed.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\n', ' ').Replace('\r', ' ');
                }

                return trimmed.Length > MaxSingleLineLength
                    ? new CustomFieldValidationResult(false, null, $"Text must not exceed {MaxSingleLineLength} characters.")
                    : new CustomFieldValidationResult(true, trimmed, null);

            case CustomFieldType.MultilineText:
                return trimmed.Length > MaxMultilineLength
                    ? new CustomFieldValidationResult(false, null, $"Text must not exceed {MaxMultilineLength} characters.")
                    : new CustomFieldValidationResult(true, trimmed, null);

            case CustomFieldType.Integer:
                return long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intVal)
                    ? new CustomFieldValidationResult(true, intVal.ToString(CultureInfo.InvariantCulture), null)
                    : new CustomFieldValidationResult(false, null, "Enter a valid whole number.");

            case CustomFieldType.Decimal:
                return decimal.TryParse(trimmed, NumberStyles.Number, CultureInfo.InvariantCulture, out var decVal)
                    ? new CustomFieldValidationResult(true, decVal.ToString(CultureInfo.InvariantCulture), null)
                    : new CustomFieldValidationResult(false, null, "Enter a valid decimal number.");

            case CustomFieldType.Date:
                return DateOnly.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dateVal)
                    ? new CustomFieldValidationResult(true, dateVal.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), null)
                    : new CustomFieldValidationResult(false, null, "Enter a valid date (YYYY-MM-DD).");

            case CustomFieldType.Boolean:
                if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase) || string.Equals(trimmed, "yes", StringComparison.OrdinalIgnoreCase))
                {
                    return new CustomFieldValidationResult(true, "true", null);
                }

                if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase) || string.Equals(trimmed, "no", StringComparison.OrdinalIgnoreCase))
                {
                    return new CustomFieldValidationResult(true, "false", null);
                }

                return new CustomFieldValidationResult(false, null, "Value must be Yes/No (true/false).");

            case CustomFieldType.SingleChoice:
                if (choiceOptions is null || choiceOptions.Count == 0)
                {
                    return new CustomFieldValidationResult(false, null, "Single-choice field requires at least one defined option.");
                }

                var match = choiceOptions.FirstOrDefault(o => string.Equals(o.Trim(), trimmed, StringComparison.OrdinalIgnoreCase));
                return match is null
                    ? new CustomFieldValidationResult(false, null, $"'{trimmed}' is not one of the allowed options.")
                    : new CustomFieldValidationResult(true, match.Trim(), null);

            case CustomFieldType.MultipleChoice:
                if (choiceOptions is null || choiceOptions.Count == 0)
                {
                    return new CustomFieldValidationResult(false, null, "Multiple-choice field requires at least one defined option.");
                }

                var selected = ParseListItems(trimmed);
                if (selected.Count == 0)
                {
                    return isRequired
                        ? new CustomFieldValidationResult(false, null, "Select at least one option.")
                        : new CustomFieldValidationResult(true, null, null);
                }

                var matchedOptions = new List<string>();
                foreach (var item in selected)
                {
                    var opt = choiceOptions.FirstOrDefault(o => string.Equals(o.Trim(), item, StringComparison.OrdinalIgnoreCase));
                    if (opt is null)
                    {
                        return new CustomFieldValidationResult(false, null, $"'{item}' is not one of the allowed options.");
                    }

                    if (!matchedOptions.Contains(opt.Trim(), StringComparer.OrdinalIgnoreCase))
                    {
                        matchedOptions.Add(opt.Trim());
                    }
                }

                return new CustomFieldValidationResult(true, JsonSerializer.Serialize(matchedOptions), null);

            case CustomFieldType.List:
                var items = ParseListItems(trimmed);
                if (items.Count == 0)
                {
                    return isRequired
                        ? new CustomFieldValidationResult(false, null, "Enter at least one list item.")
                        : new CustomFieldValidationResult(true, null, null);
                }

                if (items.Count > MaxListItems)
                {
                    return new CustomFieldValidationResult(false, null, $"List must not exceed {MaxListItems} items.");
                }

                return new CustomFieldValidationResult(true, JsonSerializer.Serialize(items), null);

            default:
                return new CustomFieldValidationResult(false, null, "Unsupported custom field type.");
        }
    }

    /// <summary>
    /// Evaluates whether an existing value can be safely migrated when changing field types.
    /// Never silently drops incompatible data without signalling <see cref="CustomFieldTypeConversionResult.RequiresConfirmation"/>.
    /// </summary>
    public static CustomFieldTypeConversionResult EvaluateTypeConversion(
        CustomFieldType fromType,
        CustomFieldType toType,
        string? existingValue,
        IReadOnlyList<string>? targetOptions = null)
    {
        if (fromType == toType || string.IsNullOrWhiteSpace(existingValue))
        {
            return new CustomFieldTypeConversionResult(true, existingValue, RequiresConfirmation: false, null);
        }

        // Convert JSON list/multi-choice into readable text if moving to text types.
        var candidate = existingValue;
        if (fromType is CustomFieldType.MultipleChoice or CustomFieldType.List
            && toType is CustomFieldType.SingleLineText or CustomFieldType.MultilineText)
        {
            var items = ParseListItems(existingValue);
            candidate = toType == CustomFieldType.MultilineText
                ? string.Join(Environment.NewLine, items)
                : string.Join(", ", items);
        }

        var check = ValidateAndNormalize(toType, candidate, isRequired: false, targetOptions);
        if (check.IsValid)
        {
            return new CustomFieldTypeConversionResult(true, check.NormalizedValue, RequiresConfirmation: false, null);
        }

        return new CustomFieldTypeConversionResult(
            IsCompatible: false,
            ConvertedValue: null,
            RequiresConfirmation: true,
            WarningMessage: $"Existing value cannot be converted from {fromType} to {toType} ({check.ErrorMessage}). Changing the type will clear the current value.");
    }

    public static List<string> ParseListItems(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith('['))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<List<string>>(trimmed);
                if (parsed is not null)
                {
                    return parsed.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                }
            }
            catch (JsonException)
            {
                // Fall back to delimited parsing below.
            }
        }

        var separators = trimmed.Contains('\n') ? new[] { '\r', '\n' } : new[] { ',', ';' };
        return trimmed
            .Split(separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
