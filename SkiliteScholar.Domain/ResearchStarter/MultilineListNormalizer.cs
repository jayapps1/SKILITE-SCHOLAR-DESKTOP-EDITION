using System.Text.RegularExpressions;

namespace SkiliteScholar.Domain.ResearchStarter;

/// <summary>
/// Deterministic normalizer for multiline, bulleted, numbered, comma-separated, and semicolon-separated
/// academic input (stakeholders, objectives, research questions, technologies, and questionnaire questions).
/// Trims empty entries, removes case-insensitive duplicates while preserving original casing and order,
/// and never silently truncates valid pasted lines.
/// </summary>
public static partial class MultilineListNormalizer
{
    [GeneratedRegex(@"^(?:[•●▪◦‣–—\-\*]+|\(?\d+[\.\)]|\(?[a-zA-Z][\.\)])\s+", RegexOptions.Compiled)]
    private static partial Regex LeadingListMarkerRegex();

    public sealed record NormalizationResult(
        IReadOnlyList<string> Items,
        int EmptyEntriesRemoved,
        int DuplicatesRemoved,
        string FormattedMultiline);

    /// <summary>
    /// Parses pasted or typed text into clean distinct entries.
    /// When the input spans multiple lines, splits primarily on line breaks (and semicolons);
    /// when single-line, also splits on commas and semicolons (e.g. "Farmers, Buyers, Extension Officers").
    /// </summary>
    public static NormalizationResult ParseEntries(
        string? rawText,
        bool splitSingleLineOnCommas = true,
        bool splitOnSemicolons = true)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return new NormalizationResult([], 0, 0, string.Empty);
        }

        var normalizedNewlines = rawText.Replace("\r\n", "\n").Replace('\r', '\n');
        var rawLines = normalizedNewlines.Split('\n');
        var isMultiline = rawLines.Length > 1;

        var rawTokens = new List<string>();
        foreach (var rawLine in rawLines)
        {
            var trimmedLine = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(trimmedLine))
            {
                rawTokens.Add(string.Empty);
                continue;
            }

            if (splitOnSemicolons && trimmedLine.Contains(';', StringComparison.Ordinal))
            {
                rawTokens.AddRange(trimmedLine.Split(';'));
            }
            else if (!isMultiline && splitSingleLineOnCommas && trimmedLine.Contains(',', StringComparison.Ordinal))
            {
                rawTokens.AddRange(trimmedLine.Split(','));
            }
            else
            {
                rawTokens.Add(trimmedLine);
            }
        }

        var items = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var emptyRemoved = 0;
        var duplicatesRemoved = 0;

        foreach (var token in rawTokens)
        {
            var cleaned = StripLeadingMarker(token);
            if (string.IsNullOrWhiteSpace(cleaned))
            {
                emptyRemoved++;
                continue;
            }

            // Collapse internal runs of spaces/tabs without losing punctuation.
            cleaned = string.Join(' ', cleaned.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries));
            if (seen.Add(cleaned))
            {
                items.Add(cleaned);
            }
            else
            {
                duplicatesRemoved++;
            }
        }

        return new NormalizationResult(
            items,
            emptyRemoved,
            duplicatesRemoved,
            string.Join(Environment.NewLine, items));
    }

    /// <summary>
    /// Non-destructively merges a legacy secondary text field (e.g. AffectedStakeholders)
    /// into a consolidated primary field (e.g. TargetUsers) without discarding distinct entries.
    /// </summary>
    public static string? ConsolidateNonDestructively(string? primary, string? legacySecondary)
    {
        var primaryParsed = ParseEntries(primary, splitSingleLineOnCommas: true, splitOnSemicolons: true);
        var secondaryParsed = ParseEntries(legacySecondary, splitSingleLineOnCommas: true, splitOnSemicolons: true);

        if (secondaryParsed.Items.Count == 0)
        {
            return primaryParsed.Items.Count == 0 ? null : primaryParsed.FormattedMultiline;
        }

        if (primaryParsed.Items.Count == 0)
        {
            return secondaryParsed.FormattedMultiline;
        }

        var merged = new List<string>(primaryParsed.Items);
        var seen = new HashSet<string>(primaryParsed.Items, StringComparer.OrdinalIgnoreCase);
        foreach (var item in secondaryParsed.Items)
        {
            if (seen.Add(item))
            {
                merged.Add(item);
            }
        }

        return string.Join(Environment.NewLine, merged);
    }

    private static string StripLeadingMarker(string raw)
    {
        var trimmed = raw.Trim();
        if (string.IsNullOrEmpty(trimmed)) return string.Empty;
        return LeadingListMarkerRegex().Replace(trimmed, string.Empty).Trim();
    }
}
