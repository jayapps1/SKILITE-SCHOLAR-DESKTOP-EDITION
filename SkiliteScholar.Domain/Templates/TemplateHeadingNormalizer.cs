using System.Text.RegularExpressions;

namespace SkiliteScholar.Domain.Templates;

/// <summary>
/// Institution-independent, offline heading normalizer and multi-marker line splitter for PDF and DOCX
/// research templates. Separates concise canonical academic section titles from institutional writing
/// instructions and preserves original extracted source text for full traceability.
/// </summary>
public static partial class TemplateHeadingNormalizer
{
    public sealed record NormalizedHeadingResult(
        string DisplayTitle,
        string OriginalExtractedText,
        string? ExtractedGuidance,
        string? OriginalMarker,
        SectionClassification Classification,
        bool RequiresReview = false);

    // Matches inline lettered markers appearing mid-line after sentence punctuation or whitespace:
    // e.g. "(a) Background (overview). (b) Problem Statement (describe gap)"
    [GeneratedRegex(@"(?<=[\.\;\)\:\s])\s*(?=\([a-z]\)\s+[A-Z])", RegexOptions.Compiled)]
    private static partial Regex InlineParenthesizedLetterSplitRegex();

    // Matches inline numbered subsection markers appearing mid-line (e.g. "1.1 Background 1.2 Statement of the Problem").
    [GeneratedRegex(@"(?<=[\.\;\)\s])\s+(?=\d+\.\d+(?:\.\d+)?\.?\s+[A-Z])", RegexOptions.Compiled)]
    private static partial Regex InlineNumberedSplitRegex();

    // Leading lettered marker: "(a) ...", "a. ...", "a) ..."
    [GeneratedRegex(@"^(?<marker>\([a-zA-Z]\)|[a-zA-Z][\.\)])\s+(?<rest>.+)$", RegexOptions.Compiled)]
    private static partial Regex LeadingLetterMarkerRegex();

    // Leading numeric marker: "1.1 ...", "3.1.2 ...", "1. ..."
    [GeneratedRegex(@"^(?<marker>\d+(?:\.\d+){0,4})\.?\s+(?<rest>.+)$", RegexOptions.Compiled)]
    private static partial Regex LeadingNumericMarkerRegex();

    // Parenthetical instruction right after a concise title: "Background (general description/overview...)"
    [GeneratedRegex(@"^(?<head>[^(\n]{2,80}?)\s*\((?<inst>[^)]+)\)?(?<tail>.*)$", RegexOptions.Compiled)]
    private static partial Regex ParentheticalInstructionRegex();

    // Colon or em-dash separator where right side is instructional prose: "Statement of the Problem: describe the gap..."
    [GeneratedRegex(@"^(?<head>[^:\-–—]{2,70}?)\s*(?::|\s+[–—\-]\s+)\s*(?<inst>.+)$", RegexOptions.Compiled)]
    private static partial Regex DelimitedInstructionRegex();

    /// <summary>
    /// Splits a single extracted PDF/DOCX line when multiple subsection markers appear on the same line
    /// (for example, when one subsection instruction ends and the next "(b) ..." or "1.2 ..." begins).
    /// </summary>
    public static IReadOnlyList<string> SplitMultiMarkerLine(string rawLine)
    {
        if (string.IsNullOrWhiteSpace(rawLine)) return [];
        var trimmed = rawLine.Trim();

        var firstPass = InlineParenthesizedLetterSplitRegex().Split(trimmed);
        var result = new List<string>();
        foreach (var part in firstPass)
        {
            if (string.IsNullOrWhiteSpace(part)) continue;
            var secondPass = InlineNumberedSplitRegex().Split(part.Trim());
            foreach (var sub in secondPass)
            {
                var clean = sub.Trim();
                if (!string.IsNullOrWhiteSpace(clean))
                {
                    result.Add(clean);
                }
            }
        }

        return result.Count > 0 ? result : [trimmed];
    }

    /// <summary>
    /// Extracts a concise canonical DisplayTitle, the complete OriginalExtractedText, and any
    /// inline institutional writing guidance without ever turning an instructional paragraph into a heading.
    /// </summary>
    public static NormalizedHeadingResult Normalize(string rawText, bool isChapterOrTopLevel = false)
    {
        var original = rawText.Trim();
        if (string.IsNullOrEmpty(original))
        {
            return new NormalizedHeadingResult("Untitled Section", string.Empty, null, null, SectionClassification.Custom);
        }

        if (isChapterOrTopLevel)
        {
            var topTitle = original.TrimEnd(':').Trim();
            return new NormalizedHeadingResult(
                DisplayTitle: topTitle,
                OriginalExtractedText: original,
                ExtractedGuidance: null,
                OriginalMarker: null,
                Classification: TemplateHierarchyEngine.InferClassification(topTitle));
        }

        string? marker = null;
        var body = original;

        var letterMatch = LeadingLetterMarkerRegex().Match(body);
        if (letterMatch.Success)
        {
            marker = letterMatch.Groups["marker"].Value.Trim();
            body = letterMatch.Groups["rest"].Value.Trim();
        }
        else
        {
            var numMatch = LeadingNumericMarkerRegex().Match(body);
            if (numMatch.Success)
            {
                marker = numMatch.Groups["marker"].Value.Trim();
                body = numMatch.Groups["rest"].Value.Trim();
            }
        }

        string candidateTitle = body;
        string? guidance = null;

        // 1. Parenthetical institutional instruction: "Background (general description/overview...)"
        var parenMatch = ParentheticalInstructionRegex().Match(body);
        if (parenMatch.Success)
        {
            var head = parenMatch.Groups["head"].Value.Trim().TrimEnd(':', '-', '–', '—').Trim();
            var inst = parenMatch.Groups["inst"].Value.Trim();
            var tail = parenMatch.Groups["tail"].Value.Trim();

            // Treat parenthetical text as guidance if it is descriptive (> 12 chars or contains words/slashes).
            if (head.Length >= 2 && (inst.Length >= 12 || inst.Contains(' ') || inst.Contains('/')))
            {
                candidateTitle = head;
                guidance = string.IsNullOrWhiteSpace(tail) ? inst : $"{inst} {tail}".Trim();
            }
        }
        else
        {
            // 2. Colon or dash-delimited instruction: "Limitations: state constraints affecting the study..."
            var delimMatch = DelimitedInstructionRegex().Match(body);
            if (delimMatch.Success)
            {
                var head = delimMatch.Groups["head"].Value.Trim();
                var inst = delimMatch.Groups["inst"].Value.Trim();
                if (head.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 8 &&
                    (inst.Length >= 25 || LooksLikeInstructionalProse(inst)))
                {
                    candidateTitle = head;
                    guidance = inst;
                }
            }
        }

        // 3. If the remaining title is still a long instructional sentence, derive a concise academic heading.
        if (candidateTitle.Length > 75 || LooksLikeInstructionalProse(candidateTitle))
        {
            guidance = string.IsNullOrWhiteSpace(guidance) ? body : $"{candidateTitle}. {guidance}";
            candidateTitle = DeriveConciseHeadingFromMeaning(body);
        }

        candidateTitle = CanonicalizeShortAcademicHeading(candidateTitle);
        var classification = TemplateHierarchyEngine.InferClassification(candidateTitle);
        var requiresReview = candidateTitle == "Section requires review";
        if (!requiresReview && classification == SectionClassification.Custom && !string.IsNullOrWhiteSpace(guidance))
        {
            classification = TemplateHierarchyEngine.InferClassification(guidance);
        }

        return new NormalizedHeadingResult(
            DisplayTitle: candidateTitle,
            OriginalExtractedText: original,
            ExtractedGuidance: string.IsNullOrWhiteSpace(guidance) ? null : guidance.Trim(),
            OriginalMarker: marker,
            Classification: classification, RequiresReview: requiresReview);
    }

    public static bool TryExtractLetterIndex(string? marker, out int zeroBasedIndex)
    {
        zeroBasedIndex = -1;
        if (string.IsNullOrWhiteSpace(marker)) return false;
        var clean = marker.Trim().Trim('(', ')', '.', ' ');
        if (clean.Length == 1 && char.IsLetter(clean[0]))
        {
            zeroBasedIndex = char.ToLowerInvariant(clean[0]) - 'a';
            return zeroBasedIndex is >= 0 and <= 25;
        }
        return false;
    }

    private static bool LooksLikeInstructionalProse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.Trim();
        if (t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 10) return true;
        return Regex.IsMatch(t,
            @"^(?:explain|describe|discuss|state|provide|list|outline|present|briefly|give\s+a|students?\s+should|the\s+researcher\s+should|general\s+description|this\s+section\s+should)\b",
            RegexOptions.IgnoreCase);
    }

    private static string DeriveConciseHeadingFromMeaning(string text)
    {
        var lower = text.ToLowerInvariant();
        if (lower.Contains("background") || lower.Contains("overview of the topic") || lower.Contains("community in which"))
            return "Background of the Study";
        // A literature/methodology instruction can mention gaps or challenges without being
        // the problem-statement section. Prefer its explicit academic context to generic words.
        if (lower.Contains("literature") || lower.Contains("related work") || lower.Contains("theoretical framework"))
            return "Literature Review";
        if (lower.Contains("methodology") || lower.Contains("research design") || lower.Contains("data collection"))
            return "Research Methodology";
        if (lower.Contains("problem") || lower.Contains("gap") || lower.Contains("challenges"))
            return "Statement of the Problem";
        if (lower.Contains("research question"))
            return "Research Questions";
        if (lower.Contains("aim") && lower.Contains("objective"))
            return "Aim and Objectives";
        if (lower.Contains("objective"))
            return "Objectives of the Study";
        if (lower.Contains("significance") || lower.Contains("justification") || lower.Contains("benefits") || lower.Contains("importance"))
            return "Significance of the Study";
        if (lower.Contains("delimitation"))
            return "Delimitations";
        if (lower.Contains("limitation"))
            return "Limitations";
        if (lower.Contains("scope"))
            return "Scope of the Study";
        if (lower.Contains("organisation") || lower.Contains("organization") || lower.Contains("structure of the report"))
            return "Organisation of the Study";
        if (lower.Contains("architecture") || lower.Contains("system design"))
            return "System Design and Architecture";
        if (lower.Contains("database") || lower.Contains("schema") || lower.Contains("erd"))
            return "Database Design";
        if (lower.Contains("implementation") || lower.Contains("development"))
            return "System Implementation";
        if (lower.Contains("testing") || lower.Contains("evaluation"))
            return "Testing and Evaluation";
        if (lower.Contains("result") || lower.Contains("finding") || lower.Contains("discussion"))
            return "Results and Discussion";
        if (lower.Contains("recommendation"))
            return "Recommendations";
        if (lower.Contains("conclusion"))
            return "Conclusion";

        return "Section requires review";
    }

    private static string CanonicalizeShortAcademicHeading(string title)
    {
        var clean = title.Trim().TrimEnd('.', ':', '-', '–', '—').Trim();
        if (string.Equals(clean, "Background", StringComparison.OrdinalIgnoreCase))
            return "Background of the Study";
        if (string.Equals(clean, "Problem Statement", StringComparison.OrdinalIgnoreCase))
            return "Statement of the Problem";
        if (string.Equals(clean, "Significance", StringComparison.OrdinalIgnoreCase))
            return "Significance of the Study";
        if (string.Equals(clean, "Scope", StringComparison.OrdinalIgnoreCase))
            return "Scope of the Study";
        if (string.Equals(clean, "Organisation", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(clean, "Organization", StringComparison.OrdinalIgnoreCase))
            return "Organisation of the Study";
        return clean;
    }
}
