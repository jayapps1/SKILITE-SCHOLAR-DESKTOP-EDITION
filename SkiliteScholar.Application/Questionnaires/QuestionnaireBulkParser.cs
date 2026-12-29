using System.Text.RegularExpressions;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Application.Questionnaires;

/// <summary>Identifies an input error without discarding the researcher's original line.</summary>
public sealed record QuestionnaireParseIssue(int LineNumber, string OriginalLine, string Correction);

/// <summary>A non-persisting preview. Errors prevent the entire append operation.</summary>
public sealed record QuestionnaireBulkPreview(IReadOnlyList<SaveQuestionnaireQuestionRequest> Questions,
    IReadOnlyList<QuestionnaireParseIssue> Issues)
{
    public bool CanApply => Questions.Count > 0 && Issues.Count == 0;
}

/// <summary>
/// Parses plain question lines, structured SECTION/TYPE/OPTIONS/REQUIRED blocks, or tab-separated
/// code, wording, type and options. Parsing never overwrites an existing instrument.
/// </summary>
public static partial class QuestionnaireBulkParser
{
    [GeneratedRegex(@"^(?:Q\s*)?(\d+)[.)\-:]\s*(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex NumberedQuestion();

    /// <summary>Creates stable draft identities once for each preview, retaining every malformed line.</summary>
    public static QuestionnaireBulkPreview Parse(string text, string? section = null,
        QuestionnaireQuestionType defaultType = QuestionnaireQuestionType.OpenEndedText)
    {
        var questions = new List<SaveQuestionnaireQuestionRequest>();
        var sourceLines = new Dictionary<Guid, int>();
        var issues = new List<QuestionnaireParseIssue>();
        var fields = new HashSet<(Guid QuestionId, string Field)>();
        int? currentIndex = null;
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var original = lines[index];
            var line = original.Trim(' ', '\r');
            if (string.IsNullOrWhiteSpace(line)) continue;
            void Error(string correction) => issues.Add(new(index + 1, original, correction));
            if (line.StartsWith("SECTION:", StringComparison.OrdinalIgnoreCase))
            {
                section = line[8..].Trim();
                currentIndex = null;
                if (section.Length == 0) Error("Enter a section title after SECTION:.");
                if (section.Length > QuestionnaireQuestion.MaxSectionTitleLength) Error("Keep section headings within 160 characters.");
                continue;
            }
            var colon = line.IndexOf(':');
            var field = colon < 0 ? "" : line[..colon].Trim().ToUpperInvariant();
            if (field is "TYPE" or "OPTIONS" or "REQUIRED" or "ROWS" or "COLUMNS")
            {
                if (!currentIndex.HasValue) { Error("Place question wording before its metadata in this section."); continue; }
                var current = questions[currentIndex.Value];
                if (!fields.Add((current.Id, field))) { Error($"Use only one {field}: entry for this question."); continue; }
                var value = line[(colon + 1)..].Trim();
                if (field == "TYPE")
                {
                    if (TryType(value, out var type)) questions[currentIndex.Value] = current with { QuestionType = type };
                    else Error("Choose a supported authoring type, such as Short Text, Dropdown, Ranking or Checkbox Grid.");
                }
                else if (field is "OPTIONS" or "ROWS" or "COLUMNS")
                {
                    var options = value.Split('|', StringSplitOptions.TrimEntries);
                    if (options.Any(string.IsNullOrWhiteSpace)) Error("Separate non-empty response options with |.");
                    else if (options.Any(o => o.Length > QuestionnaireQuestionOption.MaxLabelLength)) Error("Keep each response option within 200 characters.");
                    else if (options.Distinct(StringComparer.OrdinalIgnoreCase).Count() != options.Length) Error("Remove duplicate response options.");
                    else if (field == "OPTIONS") questions[currentIndex.Value] = current with { OptionLabels = options };
                    else
                    {
                        var design = current.Design ?? new QuestionnaireItemDesign(current.Id, null, QuestionnaireItemOrigin.ResearcherCreated);
                        questions[currentIndex.Value] = current with { Design = field == "ROWS" ? design with { GridRows = options } : design with { GridColumns = options } };
                    }
                }
                else if (bool.TryParse(value, out var required)) questions[currentIndex.Value] = current with { IsRequired = required };
                else Error("Use REQUIRED: true or REQUIRED: false.");
                continue;
            }
            string? code = null;
            var wording = line;
            var itemType = defaultType;
            IReadOnlyList<string> itemOptions = [];
            if (line.Contains('\t'))
            {
                var cells = line.Split('\t', StringSplitOptions.TrimEntries);
                if (cells.Length is < 2 or > 4) { Error("Use tab-separated code, wording, optional type and optional pipe-separated options."); continue; }
                code = cells[0]; wording = cells[1];
                if (string.IsNullOrWhiteSpace(code) || code.Length > QuestionnaireQuestion.MaxVariableCodeLength) { Error("Enter a question identifier of 1 to 40 characters in the first column."); continue; }
                if (cells.Length >= 3 && !string.IsNullOrWhiteSpace(cells[2]) && !TryType(cells[2], out itemType)) { Error("Choose a supported question type."); continue; }
                if (cells.Length == 4 && !string.IsNullOrWhiteSpace(cells[3])) itemOptions = cells[3].Split('|', StringSplitOptions.TrimEntries);
            }
            else
            {
                var match = NumberedQuestion().Match(line);
                if (field == "QUESTION")
                {
                    var parts = line[(colon + 1)..].Split('|', 2, StringSplitOptions.TrimEntries);
                    if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[0]) || parts[0].Length > QuestionnaireQuestion.MaxVariableCodeLength)
                    { Error("Use QUESTION: identifier | wording, with an identifier of 1 to 40 characters."); continue; }
                    code = parts[0]; wording = parts[1];
                }
                else if (match.Success) { code = "Q" + match.Groups[1].Value; wording = match.Groups[2].Value.Trim(); }
                else if (colon >= 0 && !line.EndsWith('?')) { Error("Unknown metadata. Use SECTION:, TYPE:, OPTIONS:, ROWS:, COLUMNS: or REQUIRED:; number question lines containing a colon."); continue; }
            }
            if (string.IsNullOrWhiteSpace(wording)) { Error("Enter question wording after the identifier."); continue; }
            if (wording.Length > QuestionnaireQuestion.MaxQuestionTextLength) { Error("Shorten question wording to 1,000 characters or fewer."); continue; }
            questions.Add(new(Guid.NewGuid(), section, code, wording, itemType, false, questions.Count, itemOptions));
            currentIndex = questions.Count - 1;
            sourceLines[questions[^1].Id] = index + 1;
        }
        // Structural checks apply to both structured blocks and spreadsheet rows.
        foreach (var q in questions)
        {
            if (q.OptionLabels.Any(string.IsNullOrWhiteSpace) || q.OptionLabels.Distinct(StringComparer.OrdinalIgnoreCase).Count() != q.OptionLabels.Count)
                issues.Add(new(FindLine(q), lines[FindLine(q) - 1], "Use distinct, non-empty response options."));
            if (q.OptionLabels.Any(o => o.Length > QuestionnaireQuestionOption.MaxLabelLength))
                issues.Add(new(FindLine(q), lines[FindLine(q) - 1], "Keep each response option within 200 characters."));
            if ((QuestionnaireQuestionTypes.AnalysisType(q.QuestionType) is QuestionnaireQuestionType.SingleChoice or QuestionnaireQuestionType.MultipleChoice || q.QuestionType == QuestionnaireQuestionType.Ranking) && q.OptionLabels.Count < 2)
                issues.Add(new(FindLine(q), lines[FindLine(q) - 1], "Provide at least two response options using OPTIONS:."));
        }
        foreach (var q in questions.Where(q => QuestionnaireQuestionTypes.IsGrid(q.QuestionType)))
            if (q.Design?.GridRows.Count < 1 || q.Design?.GridColumns.Count < 2 || q.Design is null)
                issues.Add(new(FindLine(q), lines[FindLine(q) - 1], "Provide ROWS: and COLUMNS: with pipe-separated grid labels."));
        foreach (var group in questions.Where(q => q.VariableCode is not null).GroupBy(q => q.VariableCode!, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            foreach (var q in group) issues.Add(new(FindLine(q), lines[FindLine(q) - 1], $"Use a unique identifier instead of {group.Key}."));
        return new(questions, issues);

        int FindLine(SaveQuestionnaireQuestionRequest q) => sourceLines[q.Id];
    }

    /// <summary>Accepts friendly labels without converting unsupported structures into numeric variables.</summary>
    private static bool TryType(string value, out QuestionnaireQuestionType type)
    {
        var normalized = value.Replace(" ", "").Replace("/", "").Replace("-", "").ToLowerInvariant();
        type = normalized switch
        {
            "shorttext" => QuestionnaireQuestionType.ShortText,
            "longtext" => QuestionnaireQuestionType.LongText,
            "text" or "openendedtext" => QuestionnaireQuestionType.OpenEndedText,
            "singlechoice" => QuestionnaireQuestionType.SingleChoice,
            "multiplechoice" => QuestionnaireQuestionType.MultipleChoice,
            "checkboxes" => QuestionnaireQuestionType.Checkboxes,
            "dropdown" => QuestionnaireQuestionType.Dropdown,
            "ratingscale" => QuestionnaireQuestionType.RatingScale,
            "agreementscale" => QuestionnaireQuestionType.AgreementScale,
            "frequencyscale" => QuestionnaireQuestionType.FrequencyScale,
            "satisfactionscale" => QuestionnaireQuestionType.SatisfactionScale,
            "ranking" => QuestionnaireQuestionType.Ranking,
            "multiplechoicegrid" => QuestionnaireQuestionType.MultipleChoiceGrid,
            "checkboxgrid" => QuestionnaireQuestionType.CheckboxGrid,
            "yesno" => QuestionnaireQuestionType.YesNo,
            "likert" or "likertscale" => QuestionnaireQuestionType.LikertScale,
            "numeric" or "numericalresponse" or "number" => QuestionnaireQuestionType.Numeric,
            "date" => QuestionnaireQuestionType.Date,
            _ => (QuestionnaireQuestionType)(-1)
        };
        return Enum.IsDefined(type);
    }
}
