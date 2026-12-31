using System.Globalization;
using System.Text.RegularExpressions;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Infrastructure.Templates;

/// <summary>Bounded offline interpretation of declared formatting instructions, retaining conflicting evidence for review.</summary>
public static class InstitutionalFormattingExtractor
{
    public static TemplateFormattingDto Extract(TemplateFormattingDto observed,
        IEnumerable<(string Text, string Location)> sourceLines, ICollection<string> warnings,
        IReadOnlySet<string>? observedFields = null)
    {
        var requirements = new List<FormattingRequirementDto>();
        void Add(string field, string value, string location, string text, bool ambiguous = false) =>
            requirements.Add(new(field, value, ambiguous ? FormattingRequirementOrigin.Ambiguous : FormattingRequirementOrigin.ExplicitInstruction,
                location, text.Length > 1000 ? text[..1000] : text));
        foreach (var (raw, location) in sourceLines.Take(20_000))
        {
            if (string.IsNullOrWhiteSpace(raw) || raw.Length > 10_000) continue;
            var text = Regex.Replace(raw, @"\s+", " ").Trim();
            if (!Regex.IsMatch(text, @"\b(font|typeface|spacing|margin|paper|format|style|referencing|citation|references|must|shall|should|use)\b", RegexOptions.IgnoreCase)) continue;
            var font = Regex.Match(text, @"\b(Times New Roman|Arial|Calibri|Cambria|Georgia|Garamond)\b", RegexOptions.IgnoreCase);
            if (font.Success) Add(nameof(observed.FontFamily), font.Value, location, text);
            var size = Regex.Match(text, @"\b(?<size>\d{1,2}(?:\.\d)?)\s*[- ]?(?:pt|point[s]?)\b", RegexOptions.IgnoreCase);
            if (size.Success && double.TryParse(size.Groups["size"].Value, CultureInfo.InvariantCulture, out var points) && points is >= 8 and <= 32)
            {
                var field = Regex.IsMatch(text, @"\b(?:chapter|heading\s*1|main heading)\b", RegexOptions.IgnoreCase)
                    ? nameof(observed.Heading1FontSizePt) : nameof(observed.BodyFontSizePt);
                Add(field, points.ToString(CultureInfo.InvariantCulture), location, text);
            }
            if (Regex.IsMatch(text, @"\b(?:double[- ]spac(?:ed|ing)|double\s+line\s+spacing)\b", RegexOptions.IgnoreCase))
                Add(nameof(observed.LineSpacing), "2", location, text);
            else if (Regex.IsMatch(text, @"\b(?:single[- ]spac(?:ed|ing)|single\s+line\s+spacing)\b", RegexOptions.IgnoreCase))
                Add(nameof(observed.LineSpacing), "1", location, text);
            foreach (Match spacing in Regex.Matches(text, @"\b(?<value>1(?:\.5)?|2(?:\.0)?)\s*(?:line\s*)?spacing\b", RegexOptions.IgnoreCase))
                Add(nameof(observed.LineSpacing), spacing.Groups["value"].Value, location, text);
            foreach (Match margin in Regex.Matches(text, @"\b(?<side>top|bottom|left|right|all)\s+margins?\s*(?:of|:|=|is|shall be|should be)?\s*(?<value>\d(?:\.\d+)?)\s*(?<unit>cm|centimet(?:er|re)s?|inches|inch|in\b)", RegexOptions.IgnoreCase))
            {
                var cm = double.Parse(margin.Groups["value"].Value, CultureInfo.InvariantCulture);
                if (margin.Groups["unit"].Value.StartsWith("in", StringComparison.OrdinalIgnoreCase)) cm *= 2.54;
                if (cm is < 0.5 or > 6) continue;
                var side = margin.Groups["side"].Value.ToLowerInvariant();
                foreach (var name in new[] { "Top", "Bottom", "Left", "Right" }.Where(s => side == "all" || s.Equals(side, StringComparison.OrdinalIgnoreCase)))
                    Add($"Margin{name}Cm", cm.ToString("0.###", CultureInfo.InvariantCulture), location, text);
            }
            if (Regex.IsMatch(text, @"\bA4\b", RegexOptions.IgnoreCase)) Add(nameof(observed.PageSize), "A4", location, text);
            if (Regex.IsMatch(text, @"\bletter(?:[- ]size| paper)\b", RegexOptions.IgnoreCase)) Add(nameof(observed.PageSize), "Letter", location, text);
            if (Regex.IsMatch(text, @"\blandscape\b", RegexOptions.IgnoreCase)) Add(nameof(observed.PageOrientation), "Landscape", location, text);
            if (Regex.IsMatch(text, @"\bportrait\b", RegexOptions.IgnoreCase)) Add(nameof(observed.PageOrientation), "Portrait", location, text);
            if (Regex.IsMatch(text, @"\bAPA\b", RegexOptions.IgnoreCase))
            {
                var supported = Regex.IsMatch(text, @"\bAPA[\s,(]*(?:style\s*)?(?:7(?:th)?|seventh)\b|\b(?:7th|seventh)\s+edition\s+(?:of\s+)?APA\b", RegexOptions.IgnoreCase);
                Add(nameof(observed.CitationStyle), supported ? "APA" : "APA — edition requires review", location, text, !supported);
            }
            if (Regex.IsMatch(text, @"\bHarvard\b", RegexOptions.IgnoreCase))
                Add(nameof(observed.CitationStyle), text.Contains("Cite Them Right", StringComparison.OrdinalIgnoreCase) ? "Harvard" : "Harvard — variant requires review",
                    location, text, !text.Contains("Cite Them Right", StringComparison.OrdinalIgnoreCase));
            if (Regex.IsMatch(text, @"\bIEEE\b", RegexOptions.IgnoreCase)) Add(nameof(observed.CitationStyle), "IEEE", location, text);
            if (Regex.IsMatch(text, @"\bVancouver\b", RegexOptions.IgnoreCase)) Add(nameof(observed.CitationStyle), "Vancouver", location, text);
            if (Regex.IsMatch(text, @"\bChicago\b", RegexOptions.IgnoreCase))
                Add(nameof(observed.CitationStyle), Regex.IsMatch(text, @"author[- ]date", RegexOptions.IgnoreCase) ? "Chicago" : "Chicago — system requires review",
                    location, text, !Regex.IsMatch(text, @"author[- ]date", RegexOptions.IgnoreCase));
        }

        var result = observed;
        foreach (var group in requirements.GroupBy(r => r.Field))
        {
            var conflicting = group.Select(r => r.Value).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1 || group.Any(r => r.Origin == FormattingRequirementOrigin.Ambiguous);
            if (conflicting)
            {
                warnings.Add($"Formatting requirement '{group.Key}' needs review: conflicting or unspecified instructions were retained; no value was automatically selected.");
                if (group.Key == nameof(observed.CitationStyle)) result = result with { CitationStyle = TemplateFormattingDto.Default.CitationStyle };
                continue;
            }
            var value = group.First().Value;
            double Number() => double.Parse(value, CultureInfo.InvariantCulture);
            result = group.Key switch
            {
                nameof(observed.FontFamily) => result with { FontFamily = value },
                nameof(observed.BodyFontSizePt) => result with { BodyFontSizePt = Number() },
                nameof(observed.Heading1FontSizePt) => result with { Heading1FontSizePt = Number() },
                nameof(observed.LineSpacing) => result with { LineSpacing = Number() },
                nameof(observed.MarginTopCm) => result with { MarginTopCm = Number() },
                nameof(observed.MarginBottomCm) => result with { MarginBottomCm = Number() },
                nameof(observed.MarginLeftCm) => result with { MarginLeftCm = Number() },
                nameof(observed.MarginRightCm) => result with { MarginRightCm = Number() },
                nameof(observed.PageSize) => result with { PageSize = Enum.Parse<PageSizeOption>(value) },
                nameof(observed.PageOrientation) => result with { PageOrientation = Enum.Parse<PageOrientationOption>(value) },
                nameof(observed.CitationStyle) => result with { CitationStyle = Enum.Parse<CitationStyleOption>(value) },
                _ => result
            };
        }
        var conflicts = requirements.GroupBy(r => r.Field).Where(g => g.Select(r => r.Value).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
            .Select(g => g.Key).ToHashSet();
        foreach (var property in typeof(TemplateFormattingDto).GetProperties().Where(p => p.CanRead &&
                     p.Name is not (nameof(TemplateFormattingDto.Default) or nameof(TemplateFormattingDto.Requirements))))
        {
            if (requirements.Any(r => r.Field == property.Name)) continue;
            var value = property.GetValue(observed);
            var display = value is IFormattable formattable ? formattable.ToString(null, CultureInfo.InvariantCulture) : value?.ToString() ?? string.Empty;
            var inferred = observedFields?.Contains(property.Name) == true;
            requirements.Add(new(property.Name, display, inferred ? FormattingRequirementOrigin.InferredFromLayout : FormattingRequirementOrigin.ApplicationDefault,
                inferred ? "Imported document styles/page layout" : "Application defaults", inferred ? "Observed layout; not a declared institutional rule." : "No explicit requirement was extracted."));
        }
        return result with { Requirements = requirements.Select(r => conflicts.Contains(r.Field)
            ? r with { Origin = FormattingRequirementOrigin.Ambiguous } : r).ToArray() };
    }
}
