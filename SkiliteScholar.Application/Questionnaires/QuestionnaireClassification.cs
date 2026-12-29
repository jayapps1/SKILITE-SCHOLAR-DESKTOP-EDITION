using System.Text.RegularExpressions;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Application.Questionnaires;

/// <summary>Conservative local suggestions. Original headers and values remain untouched; researcher confirmation wins.</summary>
public static class QuestionnaireClassification
{
    public const string SimulatedLabel = "SIMULATED TEST DATA - NOT FOR EMPIRICAL SUBMISSION";
    public static bool IsSimulated(ResearchQuestionnaire questionnaire) => questionnaire.IsSimulated
        || questionnaire.Questions.Any(q => Label(q.OriginalColumnHeader ?? q.QuestionText) == "test data acknowledgement");
    public static string Label(string text) => Regex.Replace(text.Trim(), @"^Q\d+\s*[.:-]?\s*", "", RegexOptions.IgnoreCase).Trim().ToLowerInvariant();
    public static string OriginalCode(string text, int order) => Regex.Match(text, @"^\s*(Q\d+)(?=[. :\-]|$)", RegexOptions.IgnoreCase) is { Success: true } match
        ? match.Groups[1].Value : $"Field{order + 1}";
    public static (QuestionnaireFieldRole Role, double Confidence) Suggest(string text)
    {
        var label = Label(text);
        // Recognize ordinary respondent-facing forms without classifying broader substantive
        // phrases such as "experience using the service" as a demographic experience field.
        label = Regex.Replace(label, @"^(what is|what are|please specify|select|state|indicate)\s+(your\s+)?", "").TrimEnd('?', '.', ' ');
        if (new[] { "timestamp", "submission id", "response id", "respondent id", "email", "email address", "your email address", "phone", "phone number", "your phone number", "telephone", "mobile number", "full name", "your name", "student id", "index number", "test data acknowledgement", "simulated respondent identifier", "system id", "import tracking" }.Contains(label))
            return (QuestionnaireFieldRole.Administrative, .99);
        if (label is "consent" or "consent acknowledgement" or "i consent to participate" or "do you consent to participate" or "do you consent to participate?")
            return (QuestionnaireFieldRole.ScreeningReview, .98);
        if (new[] { "age", "age group", "gender", "educational level", "occupation", "role", "respondent role", "department", "programme", "program", "experience", "years of experience" }.Contains(label))
            return (QuestionnaireFieldRole.Demographic, .95);
        if (label.Contains("eligibility") || label.Contains("consent")) return (QuestionnaireFieldRole.ScreeningReview, .55);
        return (QuestionnaireFieldRole.ResearchItem, .7);
    }
    public static QuestionnaireFieldRole Role(QuestionnaireQuestion q) => q.ClassificationConfirmed ? q.FieldRole : Suggest(q.OriginalColumnHeader ?? q.QuestionText).Role;
    public static bool IsAnalytical(QuestionnaireQuestion q) => Role(q) is QuestionnaireFieldRole.ResearchItem or QuestionnaireFieldRole.Demographic;
    public static void Apply(QuestionnaireQuestion q)
    {
        if (q.ClassificationConfirmed) return;
        (q.FieldRole, q.ClassificationConfidence) = Suggest(q.OriginalColumnHeader ?? q.QuestionText);
    }
    public static bool Eligible(ResearchQuestionnaire questionnaire, QuestionnaireRespondent respondent, bool excludeDuplicates)
    {
        if (respondent.IsRemoteDeletedPendingReview || (excludeDuplicates && respondent.IsPotentialDuplicate)) return false;
        if (respondent.ParticipationState is QuestionnaireParticipationState.Refused
            or QuestionnaireParticipationState.AwaitingConsent or QuestionnaireParticipationState.ExcludedByResearcher
            or QuestionnaireParticipationState.AwaitingDataReview or QuestionnaireParticipationState.HistoricalCollectionReviewRequired) return false;
        if (respondent.ParticipationState == QuestionnaireParticipationState.Accepted) return true;
        // Only explicit participation-consent fields act as gates. Other screening items require researcher review.
        foreach (var q in questionnaire.Questions.Where(q => Label(q.OriginalColumnHeader ?? q.QuestionText) is "consent" or "consent acknowledgement" or "i consent to participate" or "do you consent to participate?"))
        {
            var value = respondent.Values.FirstOrDefault(v => v.QuestionId == q.Id);
            var text = (value?.CleanedValue ?? value?.RawValue)?.Trim().ToLowerInvariant();
            if (text is not ("yes" or "true" or "1" or "agree" or "i agree")) return false;
        }
        return true;
    }
}
