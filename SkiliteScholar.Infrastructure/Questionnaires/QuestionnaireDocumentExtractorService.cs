using System.Text.RegularExpressions;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Infrastructure.Questionnaires;

/// <summary>
/// Intelligently extracts questionnaire sections, questions, question types, and answer options
/// from uploaded PDF, DOCX, structured spreadsheet (.xlsx/.csv), or pasted text documents,
/// and suggests column-to-question mappings when team members supply separate response files.
/// </summary>
public sealed partial class QuestionnaireDocumentExtractorService(
    IDocumentTextExtractor textExtractor,
    ITabularDatasetImportService tabularImportService) : IQuestionnaireDocumentExtractorService
{
    [GeneratedRegex(@"^(?:SECTION|PART)\s+[A-Z0-9]+[\.\:\-\s]*(.*)$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SectionHeaderRegex();

    [GeneratedRegex(@"^(?:Q?\d+[\.\)]\s+)(.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex NumberedQuestionRegex();

    [GeneratedRegex(@"^(?:[\(\[]?[a-fA-F][\.\)\]]|[\[\(]\s*[\]\)]|[•●▪◦\-])\s+(.+)$", RegexOptions.Compiled)]
    private static partial Regex ChoiceOptionLineRegex();

    public async Task<QuestionnaireDocumentExtractionResult> ExtractFromFileAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new QuestionnaireDocumentExtractionResult(false, null, null, [], [], "Selected questionnaire file was not found.");
        }

        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        var fileName = Path.GetFileName(filePath);
        var defaultTitle = Path.GetFileNameWithoutExtension(fileName);

        if (ext is ".xlsx" or ".csv")
        {
            var preview = await tabularImportService.InspectFileAsync(filePath, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (!preview.Succeeded)
            {
                return new QuestionnaireDocumentExtractionResult(false, defaultTitle, fileName, [], preview.Warnings, preview.ErrorMessage);
            }

            var cols = preview.Columns
                .Where(c => !c.IsMetadataOrTimestampColumn)
                .Select(c => new ExtractedQuestionCandidateDto(
                    "Imported Variables",
                    c.NormalizedHeader,
                    c.SuggestedQuestionType,
                    false,
                    c.DetectedDistinctOptions))
                .ToList();

            return new QuestionnaireDocumentExtractionResult(true, defaultTitle, fileName, cols, preview.Warnings, null);
        }

        if (ext is ".pdf" or ".docx" or ".txt")
        {
            string rawText;
            var warnings = new List<string>();
            if (ext == ".txt")
            {
                rawText = await File.ReadAllTextAsync(filePath, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var extracted = await textExtractor.ExtractAsync(filePath, cancellationToken).ConfigureAwait(false);
                if (!extracted.Succeeded || !extracted.HasReadableText)
                {
                    return new QuestionnaireDocumentExtractionResult(false, defaultTitle, fileName, [], extracted.Warnings,
                        extracted.ErrorMessage ?? "The uploaded questionnaire document has no machine-readable text.");
                }
                rawText = extracted.FullText ?? string.Empty;
                warnings.AddRange(extracted.Warnings);
            }

            var parsed = ExtractFromText(rawText, defaultTitle);
            return parsed with { SourceFileName = fileName, Warnings = [.. warnings, .. parsed.Warnings] };
        }

        return new QuestionnaireDocumentExtractionResult(false, defaultTitle, fileName, [], [],
            $"Unsupported questionnaire file type '{ext}'. Upload a PDF, DOCX, TXT, XLSX, or CSV file.");
    }

    public QuestionnaireDocumentExtractionResult ExtractFromText(string rawText, string? suggestedTitle = null)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return new QuestionnaireDocumentExtractionResult(false, suggestedTitle, null, [], [], "No questionnaire text was provided.");
        }

        var lines = rawText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var currentSection = "Section A";
        var candidates = new List<(string Section, string Text, bool Required, List<string> Options)>();
        var warnings = new List<string>();

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line)) continue;

            if (SectionHeaderRegex().IsMatch(line) && line.Length <= 120)
            {
                currentSection = line.TrimEnd(':');
                continue;
            }

            var qMatch = NumberedQuestionRegex().Match(line);
            if (qMatch.Success)
            {
                var qBody = qMatch.Groups[1].Value.Trim();
                var isReq = qBody.EndsWith('*') || qBody.Contains("(required)", StringComparison.OrdinalIgnoreCase);
                qBody = qBody.TrimEnd('*').Replace("(required)", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();

                var inlineOpts = ExtractInlineOptions(ref qBody);
                candidates.Add((currentSection, qBody, isReq, inlineOpts));
                continue;
            }

            var optMatch = ChoiceOptionLineRegex().Match(line);
            if (optMatch.Success && candidates.Count > 0)
            {
                var opt = optMatch.Groups[1].Value.Trim();
                if (!string.IsNullOrWhiteSpace(opt) && opt.Length <= 160)
                {
                    candidates[^1].Options.Add(opt);
                }
                continue;
            }

            // Standalone question line ending with '?'
            if (line.EndsWith('?') && line.Length is >= 8 and <= 300)
            {
                candidates.Add((currentSection, line, false, []));
            }
        }

        if (candidates.Count == 0)
        {
            warnings.Add("No numbered or question-marked items were detected automatically. You can add or paste questions manually.");
        }

        var results = candidates.Select(c =>
        {
            var qType = InferQuestionTypeFromTextAndOptions(c.Text, c.Options);
            var opts = c.Options.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (qType == QuestionnaireQuestionType.YesNo && opts.Count == 0) opts = ["Yes", "No"];
            if (qType == QuestionnaireQuestionType.LikertScale && opts.Count == 0)
                opts = ["1 - Strongly Disagree", "2 - Disagree", "3 - Neutral", "4 - Agree", "5 - Strongly Agree"];

            return new ExtractedQuestionCandidateDto(c.Section, c.Text, qType, c.Required, opts);
        }).ToList();

        return new QuestionnaireDocumentExtractionResult(
            results.Count > 0,
            string.IsNullOrWhiteSpace(suggestedTitle) ? "Extracted Research Questionnaire" : suggestedTitle.Trim(),
            null,
            results,
            warnings,
            results.Count == 0 ? "No questionnaire items could be extracted from the supplied text." : null);
    }

    public IReadOnlyList<TabularColumnSuggestionDto> SuggestColumnMappings(
        IReadOnlyList<TabularColumnSuggestionDto> columns,
        IReadOnlyList<QuestionnaireQuestionDto> existingQuestions)
    {
        if (existingQuestions.Count == 0) return columns;

        var usedQuestionIds = new HashSet<Guid>();
        var result = new List<TabularColumnSuggestionDto>(columns.Count);

        foreach (var col in columns)
        {
            if (col.IsMetadataOrTimestampColumn)
            {
                result.Add(col);
                continue;
            }

            if (col.SuggestedExistingQuestionId.HasValue && usedQuestionIds.Add(col.SuggestedExistingQuestionId.Value))
            {
                result.Add(col);
                continue;
            }

            var colTokens = Tokenize(col.RawHeader);
            Guid? bestId = null;
            var bestScore = 0.0;

            foreach (var q in existingQuestions)
            {
                if (usedQuestionIds.Contains(q.Id)) continue;

                // Exact variable code match (e.g. "Q1", "Q2")
                if (col.RawHeader.Equals(q.VariableCode, StringComparison.OrdinalIgnoreCase))
                {
                    bestId = q.Id;
                    bestScore = 1.0;
                    break;
                }

                var qTokens = Tokenize(q.QuestionText);
                if (colTokens.Count == 0 || qTokens.Count == 0) continue;

                var overlap = colTokens.Count(qTokens.Contains);
                var jaccard = overlap / (double)(colTokens.Count + qTokens.Count - overlap);
                if (jaccard > bestScore && jaccard >= 0.35)
                {
                    bestScore = jaccard;
                    bestId = q.Id;
                }
            }

            if (bestId.HasValue)
            {
                usedQuestionIds.Add(bestId.Value);
                result.Add(col with { SuggestedExistingQuestionId = bestId.Value });
            }
            else
            {
                result.Add(col);
            }
        }

        return result;
    }

    private static List<string> ExtractInlineOptions(ref string qBody)
    {
        var opts = new List<string>();
        var m = Regex.Match(qBody, @"\((Yes\s*/\s*No)\)\s*$", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            qBody = qBody[..m.Index].Trim();
            opts.AddRange(["Yes", "No"]);
        }
        return opts;
    }

    private static QuestionnaireQuestionType InferQuestionTypeFromTextAndOptions(string text, List<string> options)
    {
        var lower = text.ToLowerInvariant();
        if (options.Count == 2 &&
            options.Any(o => o.Equals("Yes", StringComparison.OrdinalIgnoreCase)) &&
            options.Any(o => o.Equals("No", StringComparison.OrdinalIgnoreCase)))
        {
            return QuestionnaireQuestionType.YesNo;
        }

        if (lower.Contains("select all that apply") || lower.Contains("check all") || lower.Contains("tick all"))
            return QuestionnaireQuestionType.MultipleChoice;

        if (lower.Contains("likert") || lower.Contains("strongly agree") || lower.Contains("scale of 1") || lower.Contains("rate your"))
            return QuestionnaireQuestionType.LikertScale;

        if (options.Count >= 2) return QuestionnaireQuestionType.SingleChoice;

        if (lower.Contains("how many") || lower.Contains("age in years") || lower.Contains("average") || lower.Contains("number of"))
            return QuestionnaireQuestionType.Numeric;

        if (lower.Contains("date of") || lower.StartsWith("when did"))
            return QuestionnaireQuestionType.Date;

        return QuestionnaireQuestionType.OpenEndedText;
    }

    private static HashSet<string> Tokenize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        return text
            .Split([' ', '\t', ',', '.', '?', '!', ':', ';', '(', ')', '-', '_', '/'], StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.ToLowerInvariant())
            .Where(t => t.Length >= 3)
            .ToHashSet(StringComparer.Ordinal);
    }
}
