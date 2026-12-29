using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Infrastructure.Analysis;

public sealed partial class StatisticalAnalysisService
{
    /// <summary>Removes structurally inapplicable rows before existing calculators compute valid/missing denominators.</summary>
    private static List<QuestionnaireRespondent> FilterApplicableRespondents(List<QuestionnaireRespondent> respondents,
        IEnumerable<Guid> questionIds, ref int excluded)
    {
        var selected = questionIds.ToHashSet();
        var applicable = respondents.Where(r => !r.Values.Any(v => selected.Contains(v.QuestionId)
            && v.Disposition != QuestionnaireResponseDisposition.Applicable)).ToList();
        excluded += respondents.Count - applicable.Count;
        return applicable;
    }

    private static StatisticalAnalysisResultDto NoApplicableResult(ResearchQuestionnaire questionnaire, AnalysisMethodKind method,
        int excluded, DateTime time) => FailResult(questionnaire, method, excluded, time,
            "No responses apply to this current item structure. Routed skips and incompatible historical instrument versions require separate review; they are not ordinary missing responses.")
            with { SampleSize = 0, MissingCount = 0 };
}
