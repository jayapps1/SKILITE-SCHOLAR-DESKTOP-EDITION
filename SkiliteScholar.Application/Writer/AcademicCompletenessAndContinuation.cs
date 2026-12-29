using System.Text.RegularExpressions;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Export;

namespace SkiliteScholar.Application.Writer;

public enum AcademicCompletenessSeverity
{
    Complete = 0,
    AdvisoryWarning = 1,
    Incomplete = 2,
    TechnicallyTruncated = 3
}

public sealed record IncompleteContentFindingDto(
    string Code,
    string SectionOrSubheading,
    string Excerpt,
    string Reason,
    bool IsCritical,
    string SuggestedAction);

public sealed record AcademicCompletenessAssessmentDto(
    bool IsComplete,
    bool IsTechnicallyTruncated,
    bool IsGrammaticallyIncomplete,
    AcademicCompletenessSeverity Severity,
    string Summary,
    IReadOnlyList<IncompleteContentFindingDto> Findings,
    string? LastIncompleteExcerpt,
    int WordCount,
    string? WordCountAdvisoryNote);

public sealed record ContinuationMergeResultDto(
    string CombinedContent,
    string OriginalEndingExcerpt,
    string ContinuationStartExcerpt,
    bool OverlapDetected,
    string? OverlapSummary,
    bool HasAmbiguousOverlap,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Deterministic, zero-AI academic completeness analyzer shared across AI Draft generation,
/// Manuscript Recovery health scanning, and Pre-Export validation.
/// Differentiates technically truncated responses, grammatically unfinished prose, and advisory
/// word-count shortfalls while avoiding false positives on headings, short objectives, research
/// questions, bullet lists, equations, captions, abbreviations, and bibliography entries.
/// </summary>
public static partial class AcademicCompletenessAnalyzer
{
    private static readonly HashSet<string> DanglingTailWords = new(StringComparer.OrdinalIgnoreCase)
    {
        // Modal / auxiliary verbs that cannot validly terminate a declarative academic sentence
        "will", "would", "shall", "should", "can", "could", "may", "might", "must",
        "is", "are", "was", "were", "am", "be", "being", "been",
        "has", "have", "had", "does", "do", "did",
        // Prepositions, subordinators, conjunctions, and determiners
        "that", "which", "who", "whom", "whose", "where", "when", "while", "whereas",
        "although", "though", "because", "since", "unless", "until", "whether",
        "using", "via", "through", "with", "without", "within", "for", "from", "into",
        "onto", "upon", "about", "among", "between", "during", "towards", "toward",
        "of", "to", "in", "on", "at", "by", "as", "and", "or", "but", "nor", "yet",
        "the", "a", "an", "this", "these", "those", "their", "its", "our", "his", "her",
        "including", "such", "regarding", "concerning", "comprising", "involving",
        "analysed", "analyzed", "collected", "evaluated", "implemented", "designed"
    };

    [GeneratedRegex(@"^(?:#{1,6}\s+|\d+(?:\.\d+){1,4}\s+[A-Z])", RegexOptions.Compiled)]
    private static partial Regex HeadingLikeLineRegex();

    [GeneratedRegex(@"^(?:[-*•]\s+|\d+[\.\)]\s+|[a-zA-Z][\.\)]\s+)", RegexOptions.Compiled)]
    private static partial Regex ListItemLineRegex();

    [GeneratedRegex(@"^(?:Figure|Fig\.|Table|Equation|Eq\.|Algorithm|Listing)\s+\d+", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex CaptionLineRegex();

    [GeneratedRegex(@"(?:^|\s)(?:\$[^$]+\$|\\\[|\\begin\{|[=≈≠≤≥∑∫√±×÷])", RegexOptions.Compiled)]
    private static partial Regex EquationLikeRegex();

    [GeneratedRegex(@"\b(?:doi:\s*10\.|https?://|pp?\.\s*\d+|vol\.\s*\d+|et\s+al\.|eds?\.)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex BibliographyLikeRegex();

    [GeneratedRegex(@"\b(?:e\.g\.|i\.e\.|etc\.|vs\.|et\s+al\.|Dr\.|Prof\.|Fig\.|Eq\.|No\.|Vol\.)$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex TrailingAbbreviationRegex();

    [GeneratedRegex(@"\[E\d+\]", RegexOptions.Compiled)]
    private static partial Regex RawEvidenceMarkerRegex();

    public static AcademicCompletenessAssessmentDto AssessDraft(
        string? content,
        AiCompletionStatus providerStatus,
        string? finishReason,
        int? targetWordCount = null,
        string sectionLabel = "Current Section")
    {
        var findings = new List<IncompleteContentFindingDto>();
        var text = (content ?? string.Empty).Trim();
        var wordCount = CountWords(text);

        var isTechnicallyTruncated = providerStatus is
            AiCompletionStatus.OutputLimitReached or
            AiCompletionStatus.Interrupted or
            AiCompletionStatus.TimedOut or
            AiCompletionStatus.Cancelled or
            AiCompletionStatus.ContentFiltered or
            AiCompletionStatus.InvalidResponse or
            AiCompletionStatus.UnknownTermination;

        if (providerStatus == AiCompletionStatus.OutputLimitReached)
        {
            findings.Add(new(
                "AI_OUTPUT_LIMIT_REACHED",
                sectionLabel,
                ExtractTailExcerpt(text),
                $"AI provider stopped because the output token limit was reached (finish reason: {finishReason ?? "length"}).",
                IsCritical: true,
                "Use Continue Writing to complete the section naturally without losing existing prose."));
        }
        else if (providerStatus is AiCompletionStatus.Interrupted or AiCompletionStatus.TimedOut)
        {
            findings.Add(new(
                "AI_GENERATION_INTERRUPTED",
                sectionLabel,
                ExtractTailExcerpt(text),
                $"AI generation ended prematurely ({providerStatus}).",
                IsCritical: true,
                "Keep the partial draft and use Continue Writing or Retry Generation."));
        }
        else if (providerStatus == AiCompletionStatus.ContentFiltered)
        {
            findings.Add(new(
                "AI_CONTENT_FILTERED",
                sectionLabel,
                ExtractTailExcerpt(text),
                $"AI provider terminated due to content safety filtering ({finishReason ?? "content_filter"}).",
                IsCritical: true,
                "Review and revise your prompt or section instructions manually."));
        }
        else if (providerStatus == AiCompletionStatus.UnknownTermination)
        {
            findings.Add(new(
                "AI_UNKNOWN_TERMINATION",
                sectionLabel,
                ExtractTailExcerpt(text),
                "Provider did not report an explicit completion reason; verify the final paragraph carefully.",
                IsCritical: false,
                "Review the ending and use Continue Writing if the thought is unfinished."));
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            findings.Add(new(
                "AI_EMPTY_RESPONSE",
                sectionLabel,
                "(empty)",
                "AI returned no academic content.",
                IsCritical: true,
                "Retry generation or check provider configuration."));
        }
        else
        {
            InspectMarkdownOrPlainText(text, sectionLabel, findings);
        }

        // Advisory word-count assessment (NEVER marks a complete short objective as incomplete purely by word count!)
        string? wordCountAdvisory = null;
        if (targetWordCount is > 0 && wordCount > 0)
        {
            var ratio = (double)wordCount / targetWordCount.Value;
            if (ratio < 0.60)
            {
                wordCountAdvisory = $"Draft has {wordCount:N0} words vs target {targetWordCount.Value:N0} words. Consider expanding if additional academic depth is required.";
            }
            else if (ratio > 1.35)
            {
                wordCountAdvisory = $"Draft has {wordCount:N0} words vs target {targetWordCount.Value:N0} words. Use Shorten or manual editing if an institutional limit applies (sentences are never auto-cut).";
            }
        }

        var isGrammaticallyIncomplete = findings.Any(f =>
            f.IsCritical && f.Code is "INCOMPLETE_SENTENCE_ENDING" or "DANGLING_INTRO_COLON" or "UNCLOSED_STRUCTURE" or "INCOMPLETE_TABLE" or "UNCLOSED_CODE_FENCE");

        var severity = isTechnicallyTruncated
            ? AcademicCompletenessSeverity.TechnicallyTruncated
            : findings.Any(f => f.IsCritical)
                ? AcademicCompletenessSeverity.Incomplete
                : (findings.Count > 0 || !string.IsNullOrWhiteSpace(wordCountAdvisory))
                    ? AcademicCompletenessSeverity.AdvisoryWarning
                    : AcademicCompletenessSeverity.Complete;

        var isComplete = severity is AcademicCompletenessSeverity.Complete or AcademicCompletenessSeverity.AdvisoryWarning;
        var summary = severity switch
        {
            AcademicCompletenessSeverity.TechnicallyTruncated =>
                "Generation ended before this section was completed. Your existing draft has been preserved.",
            AcademicCompletenessSeverity.Incomplete =>
                "This draft appears to end with an incomplete sentence or unfinished structure. Review or use Continue Writing before accepting.",
            AcademicCompletenessSeverity.AdvisoryWarning =>
                wordCountAdvisory ?? "Content appears complete with minor advisory warnings.",
            _ => "Content appears complete and ready for researcher review."
        };

        return new AcademicCompletenessAssessmentDto(
            IsComplete: isComplete,
            IsTechnicallyTruncated: isTechnicallyTruncated,
            IsGrammaticallyIncomplete: isGrammaticallyIncomplete,
            Severity: severity,
            Summary: summary,
            Findings: findings,
            LastIncompleteExcerpt: isComplete ? null : ExtractTailExcerpt(text),
            WordCount: wordCount,
            WordCountAdvisoryNote: wordCountAdvisory);
    }

    /// <summary>
    /// Scans persisted structured blocks of a manuscript section (including AI-generated internal subheadings
    /// such as "3.2.4 Sampling, Instrument Validation and Data Management") for unfinished sentences or
    /// abrupt endings without modifying any manuscript content or consuming AI credits.
    /// </summary>
    public static IReadOnlyList<IncompleteContentFindingDto> AssessStructuredBlocks(
        IReadOnlyList<StructuredBlock> blocks,
        string sectionHeading)
    {
        var findings = new List<IncompleteContentFindingDto>();
        if (blocks is null || blocks.Count == 0) return findings;

        var currentSubheading = sectionHeading;
        for (var i = 0; i < blocks.Count; i++)
        {
            var b = blocks[i];
            if (b.BlockType is "heading1" or "heading2" or "heading3" or "heading4")
            {
                var headingText = ExtractBlockPlainText(b);
                if (!string.IsNullOrWhiteSpace(headingText))
                {
                    currentSubheading = $"{sectionHeading} > {headingText}";
                }
                continue;
            }

            if (b.BlockType is "figure" or "image" or "table")
            {
                continue;
            }

            var isLastBlock = i == blocks.Count - 1;

            if (b.BlockType is "bullet_list" or "numbered_list")
            {
                if (b.ListItems is { Count: > 0 })
                {
                    foreach (var itemRuns in b.ListItems)
                    {
                        var itemText = string.Concat(itemRuns.Select(r => r.Text)).Trim();
                        if (CountWords(itemText) >= 4 && EndsWithDanglingTailWord(itemText))
                        {
                            InspectParagraphEnding(itemText, currentSubheading, isLastBlock, findings);
                        }
                    }
                }
                continue;
            }

            var paraText = ExtractBlockPlainText(b);
            if (string.IsNullOrWhiteSpace(paraText)) continue;

            // Inspect EVERY prose paragraph (including historical mid-section paragraphs followed by
            // newly appended paragraphs, lists, tables, or figures) so retained truncated sentences
            // such as "Interview transcripts will" never escape manuscript-level validation.
            InspectParagraphEnding(paraText, currentSubheading, isLastBlock, findings);
        }

        return findings;
    }

    private static bool EndsWithDanglingTailWord(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var trimmed = text.TrimEnd();
        if (trimmed.EndsWith('.') || trimmed.EndsWith('?') || trimmed.EndsWith('!') || trimmed.EndsWith(':') || trimmed.EndsWith(';'))
            return false;
        var lastToken = Regex.Match(trimmed, @"([A-Za-z]+)$").Groups[1].Value;
        return !string.IsNullOrWhiteSpace(lastToken) && DanglingTailWords.Contains(lastToken);
    }

    private static void InspectMarkdownOrPlainText(
        string text,
        string sectionLabel,
        List<IncompleteContentFindingDto> findings)
    {
        // 1. Unclosed fenced code block
        var fenceCount = Regex.Matches(text, @"(?:^|\n)\s*```").Count;
        if (fenceCount % 2 != 0)
        {
            findings.Add(new(
                "UNCLOSED_CODE_FENCE",
                sectionLabel,
                ExtractTailExcerpt(text),
                "An opened Markdown code block (```) was never closed.",
                IsCritical: true,
                "Use Continue Writing or close the code block manually."));
        }

        // 2. Unclosed double quotes or parentheses in the final paragraph
        var paragraphs = text.Replace("\r\n", "\n")
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();

        if (paragraphs.Count == 0) return;

        var activeSubheading = sectionLabel;
        for (var i = 0; i < paragraphs.Count; i++)
        {
            var para = paragraphs[i];
            if (HeadingLikeLineRegex().IsMatch(para) && !para.Contains('\n'))
            {
                activeSubheading = $"{sectionLabel} > {para.TrimStart('#', ' ')}";
                continue;
            }

            var isLast = i == paragraphs.Count - 1;
            InspectParagraphEnding(para, activeSubheading, isLast, findings);
        }
    }

    private static void InspectParagraphEnding(
        string paragraph,
        string scopeLabel,
        bool isLastInSection,
        List<IncompleteContentFindingDto> findings)
    {
        var lines = paragraph.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .ToList();
        if (lines.Count == 0) return;

        var lastLine = lines[^1];

        // Skip legitimate non-prose blocks (headings, list items, captions, equations, bibliography entries, markdown tables)
        if (HeadingLikeLineRegex().IsMatch(lastLine)) return;
        if (CaptionLineRegex().IsMatch(lastLine)) return;
        if (EquationLikeRegex().IsMatch(lastLine) && lastLine.Length < 120) return;
        if (BibliographyLikeRegex().IsMatch(lastLine) && Regex.IsMatch(lastLine, @"\(\d{4}[a-z]?\)")) return;

        // Check Markdown pipe table completeness
        if (lastLine.StartsWith('|'))
        {
            if (!lastLine.EndsWith('|'))
            {
                findings.Add(new(
                    "INCOMPLETE_TABLE",
                    scopeLabel,
                    ExtractTailExcerpt(lastLine),
                    "Markdown table row ends abruptly without a closing pipe delimiter.",
                    IsCritical: true,
                    "Use Continue Writing to finish the table."));
            }
            return;
        }

        // Skip short list items (e.g. concise objectives or research questions) unless they end with a dangling modal/preposition
        var isListLine = ListItemLineRegex().IsMatch(lastLine);

        // Strip trailing citation brackets like [1], (Author, 2024), [E1] when checking sentence terminal punctuation
        var cleanedForPunctuation = Regex.Replace(lastLine, @"\s*(?:\[\d+(?:\s*[-–,]\s*\d+)*\]|\[E\d+\]|\([A-Z][^\)]{1,45}\d{4}[a-z]?\))\s*$", string.Empty).Trim();
        var checkLine = string.IsNullOrWhiteSpace(cleanedForPunctuation) ? lastLine : cleanedForPunctuation;

        // Check dangling colon at the end of a section (e.g., "The following procedures include:")
        if (isLastInSection && checkLine.EndsWith(':'))
        {
            findings.Add(new(
                "DANGLING_INTRO_COLON",
                scopeLabel,
                ExtractTailExcerpt(lastLine),
                "Section ends with an introductory colon (':') with no following list or explanation.",
                IsCritical: true,
                "Use Continue Writing to complete the introduced items."));
            return;
        }

        // Check unclosed double quotes or parentheses
        var openParens = lastLine.Count(c => c == '(');
        var closeParens = lastLine.Count(c => c == ')');
        var straightQuotes = lastLine.Count(c => c == '"');
        if (openParens > closeParens || straightQuotes % 2 != 0)
        {
            findings.Add(new(
                "UNCLOSED_STRUCTURE",
                scopeLabel,
                ExtractTailExcerpt(lastLine),
                "Final paragraph contains an unclosed parenthesis or quotation mark.",
                IsCritical: true,
                "Use Continue Writing or close the unfinished clause manually."));
            return;
        }

        // Legitimate terminal punctuation (. ! ? ” " ') -> complete!
        var lastChar = checkLine[^1];
        if (lastChar is '.' or '!' or '?' or '”' or '’' or ')' or ']')
        {
            // Even if ending with a period, ignore abbreviations like "et al." — wait, those ARE complete if followed by period,
            // only flag if no terminal punctuation!
            return;
        }

        // Extract final word token
        var wordMatch = Regex.Match(checkLine, @"([A-Za-z]+(?:[-'][A-Za-z]+)?)\s*[,;—–-]?$");
        var lastWord = wordMatch.Success ? wordMatch.Groups[1].Value : string.Empty;

        // Strong indicator: ends with dangling auxiliary/modal/preposition/conjunction (e.g. "Interview transcripts will", "...indicate that", "...analysed using")
        if (!string.IsNullOrEmpty(lastWord) && DanglingTailWords.Contains(lastWord))
        {
            findings.Add(new(
                "INCOMPLETE_SENTENCE_ENDING",
                scopeLabel,
                ExtractTailExcerpt(lastLine),
                $"Paragraph ends abruptly with an unfinished clause (\"...{ExtractTailExcerpt(lastLine, 60)}\").",
                IsCritical: true,
                "Use Continue Writing to complete the unfinished sentence naturally."));
            return;
        }

        // Ends with comma, semicolon, or em-dash
        if (lastChar is ',' or ';' or '—' or '–' or '-')
        {
            findings.Add(new(
                "INCOMPLETE_SENTENCE_ENDING",
                scopeLabel,
                ExtractTailExcerpt(lastLine),
                $"Paragraph ends abruptly on mid-sentence punctuation ('{lastChar}').",
                IsCritical: true,
                "Use Continue Writing to finish the sentence."));
            return;
        }

        // If it's a multi-word prose paragraph (>= 8 words, not a list item/heading/objective) lacking terminal punctuation
        if (!isListLine && CountWords(checkLine) >= 8 && !TrailingAbbreviationRegex().IsMatch(checkLine))
        {
            findings.Add(new(
                "INCOMPLETE_SENTENCE_ENDING",
                scopeLabel,
                ExtractTailExcerpt(lastLine),
                $"Prose paragraph ends without terminal punctuation (\"...{ExtractTailExcerpt(lastLine, 60)}\").",
                IsCritical: true,
                "Review the ending and use Continue Writing if generation stopped prematurely."));
        }
    }

    private static string ExtractBlockPlainText(StructuredBlock block)
    {
        if (block.Runs is { Count: > 0 })
        {
            return string.Concat(block.Runs.Select(r => r.Text)).Trim();
        }
        return string.Empty;
    }

    private static string ExtractTailExcerpt(string text, int maxChars = 110)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var clean = Regex.Replace(text.Trim(), @"\s+", " ");
        return clean.Length <= maxChars ? clean : "…" + clean[^maxChars..].TrimStart();
    }

    private static int CountWords(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        return Regex.Matches(text, @"\b[\p{L}\p{N}'-]+\b").Count;
    }
}

/// <summary>
/// Deterministic, overlap-aware continuation merger that joins an existing partial draft with a
/// newly generated continuation without duplicating headings, trailing sentences, or completed paragraphs,
/// while preserving legitimate repeated academic terminology.
/// </summary>
public static class ContinuationMergeEngine
{
    public static ContinuationMergeResultDto Merge(string existingContent, string continuationContent)
    {
        var existing = (existingContent ?? string.Empty).TrimEnd();
        var continuation = (continuationContent ?? string.Empty).Trim();
        var warnings = new List<string>();

        if (string.IsNullOrWhiteSpace(existing))
        {
            return new ContinuationMergeResultDto(continuation, string.Empty, Tail(continuation, 100), false, null, false, warnings);
        }

        if (string.IsNullOrWhiteSpace(continuation))
        {
            warnings.Add("Continuation response was empty; existing draft was preserved unchanged.");
            return new ContinuationMergeResultDto(existing, Tail(existing, 100), string.Empty, false, null, false, warnings);
        }

        var originalEnding = Tail(existing, 120);
        var continuationStart = Head(continuation, 120);
        var overlapDetected = false;
        var hasAmbiguousOverlap = false;
        string? overlapSummary = null;

        // 1. Strip duplicated leading heading if continuation repeated the last heading from existing content
        var existingHeadings = existing.Replace("\r\n", "\n").Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.StartsWith('#') || Regex.IsMatch(l, @"^\d+(?:\.\d+){1,4}\s+[A-Z]"))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var contLines = continuation.Replace("\r\n", "\n").Split('\n').ToList();
        while (contLines.Count > 0 && string.IsNullOrWhiteSpace(contLines[0])) contLines.RemoveAt(0);
        if (contLines.Count > 0 && existingHeadings.Contains(contLines[0].Trim()))
        {
            var removedHeading = contLines[0].Trim();
            contLines.RemoveAt(0);
            while (contLines.Count > 0 && string.IsNullOrWhiteSpace(contLines[0])) contLines.RemoveAt(0);
            continuation = string.Join("\n", contLines).Trim();
            overlapDetected = true;
            overlapSummary = $"Removed duplicated leading heading \"{removedHeading}\".";
        }

        // 2. Strip exact duplicated full paragraphs at the start of continuation
        var existingParas = existing.Replace("\r\n", "\n")
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(NormalizeForExactCompare)
            .Where(p => p.Length >= 40)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var contParas = continuation.Replace("\r\n", "\n")
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .ToList();

        var removedParas = 0;
        while (contParas.Count > 0 && existingParas.Contains(NormalizeForExactCompare(contParas[0])))
        {
            contParas.RemoveAt(0);
            removedParas++;
        }
        if (removedParas > 0)
        {
            continuation = string.Join("\n\n", contParas).Trim();
            overlapDetected = true;
            overlapSummary = (overlapSummary is null ? string.Empty : overlapSummary + " ") +
                $"Removed {removedParas} duplicated paragraph(s) repeated from existing draft.";
        }

        if (string.IsNullOrWhiteSpace(continuation))
        {
            warnings.Add("Continuation only repeated existing paragraphs; no new text was appended.");
            return new ContinuationMergeResultDto(existing, originalEnding, continuationStart, true, overlapSummary, false, warnings);
        }

        // 3. Detect exact suffix-to-prefix overlap (e.g. existing ends with "Interview transcripts will"
        //    and continuation starts with "Interview transcripts will be transcribed verbatim...")
        var maxOverlapChars = Math.Min(existing.Length, Math.Min(continuation.Length, 240));
        var bestOverlapLen = 0;
        for (var len = maxOverlapChars; len >= 12; len--)
        {
            var suffix = existing[^len..];
            var prefix = continuation[..len];
            if (string.Equals(suffix, prefix, StringComparison.OrdinalIgnoreCase))
            {
                bestOverlapLen = len;
                break;
            }
        }

        if (bestOverlapLen > 0)
        {
            var matchedText = continuation[..bestOverlapLen].Trim();
            continuation = continuation[bestOverlapLen..].TrimStart();
            overlapDetected = true;
            overlapSummary = (overlapSummary is null ? string.Empty : overlapSummary + " ") +
                $"Merged overlapping boundary (\"{matchedText}\").";
        }
        else
        {
            // Check word-level overlap on the final 2..12 words (handles minor whitespace/punctuation differences)
            var existingWords = Regex.Matches(Tail(existing, 180), @"\S+").Select(m => m.Value).ToList();
            var contWords = Regex.Matches(Head(continuation, 180), @"\S+").Select(m => m.Value).ToList();
            var maxWords = Math.Min(existingWords.Count, Math.Min(contWords.Count, 12));
            var matchedWords = 0;
            for (var k = maxWords; k >= 3; k--)
            {
                var match = true;
                for (var j = 0; j < k; j++)
                {
                    if (!string.Equals(existingWords[existingWords.Count - k + j], contWords[j], StringComparison.OrdinalIgnoreCase))
                    {
                        match = false;
                        break;
                    }
                }
                if (match)
                {
                    matchedWords = k;
                    break;
                }
            }

            if (matchedWords >= 3)
            {
                var trimmedPrefix = string.Join(" ", contWords.Take(matchedWords));
                var cutIdx = FindWordCutoffIndex(continuation, matchedWords);
                if (cutIdx > 0 && cutIdx <= continuation.Length)
                {
                    continuation = continuation[cutIdx..].TrimStart();
                    overlapDetected = true;
                    overlapSummary = (overlapSummary is null ? string.Empty : overlapSummary + " ") +
                        $"Merged {matchedWords}-word boundary overlap (\"{trimmedPrefix}\").";
                }
            }
        }

        // 4. Join cleanly: mid-sentence continuation gets a single space; complete paragraph gets a paragraph break
        string combined;
        var existingLastChar = existing.Length > 0 ? existing[^1] : '.';
        var contStartsLowerOrPunct = continuation.Length > 0 && (char.IsLower(continuation[0]) || continuation[0] is ',' or ';' or '.' or ')');
        var existingEndsMidSentence = existingLastChar is not ('.' or '!' or '?' or ':' or '\n') && !existing.EndsWith("```", StringComparison.Ordinal);

        if (existingEndsMidSentence || contStartsLowerOrPunct)
        {
            var spacer = continuation.Length > 0 && continuation[0] is ',' or ';' or '.' or ')' ? string.Empty : " ";
            combined = existing + spacer + continuation;
        }
        else
        {
            combined = existing + "\n\n" + continuation;
        }

        return new ContinuationMergeResultDto(
            CombinedContent: combined.Trim(),
            OriginalEndingExcerpt: originalEnding,
            ContinuationStartExcerpt: continuationStart,
            OverlapDetected: overlapDetected,
            OverlapSummary: overlapSummary,
            HasAmbiguousOverlap: hasAmbiguousOverlap,
            Warnings: warnings);
    }

    private static string NormalizeForExactCompare(string text) =>
        Regex.Replace(text.Trim(), @"\s+", " ");

    private static int FindWordCutoffIndex(string text, int wordCount)
    {
        var matches = Regex.Matches(text, @"\S+");
        if (matches.Count < wordCount) return 0;
        var last = matches[wordCount - 1];
        return last.Index + last.Length;
    }

    private static string Tail(string text, int max) =>
        text.Length <= max ? text : text[^max..];

    private static string Head(string text, int max) =>
        text.Length <= max ? text : text[..max];
}
