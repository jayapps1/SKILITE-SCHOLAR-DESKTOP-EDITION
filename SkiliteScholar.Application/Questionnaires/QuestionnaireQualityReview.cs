using SkiliteScholar.Domain.Questionnaires;
using System.Text.RegularExpressions;

namespace SkiliteScholar.Application.Questionnaires;

/// <summary>Separates structural blockers from advisory wording checks; neither establishes validity.</summary>
public enum QuestionnaireQualitySeverity { Information, Recommendation, ReviewRequired, BlockingStructuralError }

/// <summary>Locates a finding using stable identities rather than mutable display numbering.</summary>
public sealed record QuestionnaireQualityFinding(Guid QuestionnaireId, Guid? QuestionId, string? Section,
    QuestionnaireQualitySeverity Severity, string Reason, string CorrectiveAction)
{
    public string SeverityLabel => Severity switch
    {
        QuestionnaireQualitySeverity.BlockingStructuralError => "Blocking structural error",
        QuestionnaireQualitySeverity.ReviewRequired => "Review required",
        QuestionnaireQualitySeverity.Recommendation => "Recommendation", _ => "Information"
    };
}

/// <summary>
/// Offline, deterministic instrument checks. Wording flags require researcher judgement and never
/// rewrite questions or assert scientific reliability, validity or ethical approval.
/// </summary>
public static class QuestionnaireQualityReview
{
    /// <summary>Reviews the saved structure without inspecting or transmitting respondent answers.</summary>
    public static IReadOnlyList<QuestionnaireQualityFinding> Check(QuestionnaireDetailDto questionnaire)
    {
        var findings = new List<QuestionnaireQualityFinding>();
        foreach (var group in questionnaire.Questions.GroupBy(q => q.VariableCode.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            foreach (var q in group) Add(q, QuestionnaireQualitySeverity.BlockingStructuralError, "Duplicate question identifier.", "Assign a unique display identifier within this questionnaire.");
        foreach (var group in questionnaire.Questions.GroupBy(q => Normalize(q.QuestionText)).Where(g => g.Count() > 1))
            foreach (var q in group) Add(q, QuestionnaireQualitySeverity.ReviewRequired, "Exact duplicate question wording.", "Review whether repetition serves a documented measurement purpose.");
        // Lexical proximity is an advisory cue, never a claim of semantic equivalence.
        var substantive = questionnaire.Questions.Where(q => q.FieldRole == QuestionnaireFieldRole.ResearchItem).ToArray();
        for (var first = 0; first < substantive.Length; first++)
            for (var second = first + 1; second < substantive.Length; second++)
            {
                var a = substantive[first]; var b = substantive[second];
                if (Normalize(a.QuestionText) == Normalize(b.QuestionText)) continue;
                var left = Tokens(a.QuestionText); var right = Tokens(b.QuestionText);
                var union = left.Union(right).Count();
                if (left.Intersect(right).Count() >= 4 && union > 0 && (double)left.Intersect(right).Count() / union >= .75)
                    Add(b, QuestionnaireQualitySeverity.Recommendation, $"Potential wording overlap with {a.VariableCode}.", "Compare the constructs and decide whether both questions are necessary; lexical similarity is not proof of duplication.");
                if (left.Except(["not", "never"]).ToHashSet().SetEquals(right.Except(["not", "never"])) && left.Overlaps(["not", "never"]) != right.Overlaps(["not", "never"]))
                    Add(b, QuestionnaireQualitySeverity.ReviewRequired, $"Potential opposing wording relative to {a.VariableCode}.", "Confirm whether reverse wording is intentional and document scale direction before analysis.");
            }
        foreach (var q in questionnaire.Questions)
        {
            var text = q.QuestionText.ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(q.VariableCode) || q.VariableCode.Length > QuestionnaireQuestion.MaxVariableCodeLength)
                Add(q, QuestionnaireQualitySeverity.BlockingStructuralError, "Question identifier is empty or too long.", "Enter a unique display identifier of 40 characters or fewer.");
            if (q.Options.Any(o => o.Label.Length > QuestionnaireQuestionOption.MaxLabelLength))
                Add(q, QuestionnaireQualitySeverity.BlockingStructuralError, "A response option is too long.", "Keep each response option within 200 characters.");
            if (string.IsNullOrWhiteSpace(q.QuestionText)) Add(q, QuestionnaireQualitySeverity.BlockingStructuralError, "Question wording is missing.", "Enter respondent-facing wording.");
            if (!Enum.IsDefined(q.QuestionType)) Add(q, QuestionnaireQualitySeverity.BlockingStructuralError, "Unknown question type.", "Select a supported type without changing the intended measurement.");
            if ((QuestionnaireQuestionTypes.AnalysisType(q.QuestionType) is QuestionnaireQuestionType.SingleChoice or QuestionnaireQuestionType.MultipleChoice || q.QuestionType == QuestionnaireQuestionType.Ranking) && q.Options.Count < 2)
                Add(q, QuestionnaireQualitySeverity.BlockingStructuralError, "Choice question has fewer than two options.", "Provide coherent, distinct response options.");
            if (q.Options.Any(o => string.IsNullOrWhiteSpace(o.Label)) || q.Options.GroupBy(o => Normalize(o.Label)).Any(g => g.Count() > 1))
                Add(q, QuestionnaireQualitySeverity.BlockingStructuralError, "Response options are empty or repeated.", "Provide distinct non-empty response labels.");
            var ranges = q.Options.Select(o => Regex.Match(o.Label, @"^\s*(\d+(?:\.\d+)?)\s*[-–]\s*(\d+(?:\.\d+)?)\s*$"))
                .Where(m => m.Success).Select(m => (Minimum: double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture),
                    Maximum: double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture))).OrderBy(r => r.Minimum).ToArray();
            if (ranges.Any(r => r.Minimum > r.Maximum) || ranges.Zip(ranges.Skip(1)).Any(pair => pair.First.Maximum >= pair.Second.Minimum))
                Add(q, QuestionnaireQualitySeverity.ReviewRequired, "Numerical response categories may overlap or have reversed bounds.", "Make intervals mutually exclusive and clarify boundary values.");
            if (q.ScaleMin.HasValue && q.ScaleMax.HasValue && q.ScaleMin >= q.ScaleMax)
                Add(q, QuestionnaireQualitySeverity.BlockingStructuralError, "Invalid scale range.", "Set the minimum below the maximum.");
            if (QuestionnaireQuestionTypes.AnalysisType(q.QuestionType) == QuestionnaireQuestionType.LikertScale && (string.IsNullOrWhiteSpace(q.ScaleMinLabel) || string.IsNullOrWhiteSpace(q.ScaleMaxLabel)))
                Add(q, QuestionnaireQualitySeverity.ReviewRequired, "Scale endpoint labels are missing.", "State the meaning and direction of the scale endpoints.");
            if (new[] { "don't you agree", "obviously", "surely", "everyone knows", "how excellent" }.Any(text.Contains))
                Add(q, QuestionnaireQualitySeverity.ReviewRequired, "Potential leading or loaded wording.", "Use neutral wording and permit an unfavourable answer.");
            if (text.Contains(" and ") && (text.Contains("satisfied") || text.Contains("rate") || text.Contains("effective")))
                Add(q, QuestionnaireQualitySeverity.Recommendation, "Possibly asks respondents to judge two things at once.", "Review whether separate questions would allow different answers.");
            if (new[] { "frequently", "regularly", "recently" }.Any(text.Contains) && !text.Contains("past ") && !text.Contains("last "))
                Add(q, QuestionnaireQualitySeverity.Recommendation, "Time frame may be ambiguous.", "Consider defining the relevant recall period.");
            if (new[] { "password", "national identity", "bank account", "phone number", "email address" }.Any(text.Contains))
                Add(q, QuestionnaireQualitySeverity.ReviewRequired, "Potentially sensitive personal information.", "Document necessity, consent and appropriate protection, or remove this item.");
            if (q.FieldRole == QuestionnaireFieldRole.ResearchItem && q.Mappings.Count == 0)
                Add(q, QuestionnaireQualitySeverity.ReviewRequired, "Substantive item has no research relationship.", "Review suggested objective or academic-question mappings; do not map administrative items merely to fill coverage.");
            if (q.MappingStatus == QuestionnaireMappingStatus.RequiresReview)
                Add(q, QuestionnaireQualitySeverity.ReviewRequired, "An existing relationship needs renewed review.", "Inspect current wording and the linked research component before approving the mapping.");
        }
        return findings;

        void Add(QuestionnaireQuestionDto q, QuestionnaireQualitySeverity severity, string reason, string action) =>
            findings.Add(new(questionnaire.Id, q.Id, q.SectionTitle, severity, reason, action));
    }

    private static string Normalize(string value) => string.Join(' ', value.Trim().ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    private static HashSet<string> Tokens(string value) => Regex.Matches(value.ToLowerInvariant(), @"[\p{L}\p{N}]+")
        .Select(m => m.Value).Where(w => w.Length > 2 && w is not ("the" or "and" or "your" or "you" or "how" or "what")).ToHashSet();
}
