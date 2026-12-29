namespace SkiliteScholar.Application.ResearchStarter;

/// <summary>Alternative relationship views change presentation only; they never pool response datasets.</summary>
public enum ResearchAlignmentMatrixView { Objective, ResearchQuestion, Questionnaire, Instrument, Population, MissingEvidence, UnresolvedIssues }

public sealed record ResearchAlignmentMatrixGroup(string Label, IReadOnlyList<ResearchAlignmentMatrixRow> Rows, Guid? QuestionnaireId = null)
{
    public int ObjectiveCount => Rows.Select(r => r.ObjectiveId).Distinct().Count();
    public string Summary => $"{ObjectiveCount} linked objective(s). Relationship details may include other instruments; no respondent samples are pooled.";
    public bool CanOpenQuestionnaire => QuestionnaireId.HasValue;
}

public static class ResearchAlignmentMatrixViews
{
    /// <summary>Uses canonical IDs for questionnaire/question/instrument grouping, retaining repeated names independently.</summary>
    public static IReadOnlyList<ResearchAlignmentMatrixGroup> Group(IReadOnlyList<ResearchAlignmentMatrixRow> rows, ResearchAlignmentMatrixView view,
        IReadOnlyDictionary<Guid, string> questions, IReadOnlyDictionary<Guid, string> questionnaires,
        IReadOnlyDictionary<Guid, string> instruments, IReadOnlyDictionary<Guid, Guid?> instrumentQuestionnaires)
    {
        return view switch
        {
            ResearchAlignmentMatrixView.ResearchQuestion => ById(rows.SelectMany(r => r.ResearchQuestionIds.Select(id => (id, r))), questions, null),
            ResearchAlignmentMatrixView.Questionnaire => ById(rows.SelectMany(r => r.QuestionnaireIds.Select(id => (id, r))), questionnaires, questionnaires.Keys.ToDictionary(id => id, id => (Guid?)id)),
            ResearchAlignmentMatrixView.Instrument => ById(rows.SelectMany(r => r.InstrumentIds.Select(id => (id, r))), instruments, instrumentQuestionnaires),
            ResearchAlignmentMatrixView.Population => rows.SelectMany(r => r.Populations.Select(population => (population, r))).GroupBy(x => x.population, StringComparer.OrdinalIgnoreCase)
                .Select(g => new ResearchAlignmentMatrixGroup(g.Key, g.Select(x => x.r).DistinctBy(r => r.ObjectiveId).ToArray())).ToArray(),
            ResearchAlignmentMatrixView.MissingEvidence => [new("Objectives without collected evidence", rows.Where(r => !r.DataCollected && r.ApprovedFindings.Count == 0).ToArray())],
            ResearchAlignmentMatrixView.UnresolvedIssues => [new("Objectives requiring review", rows.Where(r => r.RequiresReview).ToArray())],
            _ => [new("Research objectives", rows)]
        };
    }

    private static IReadOnlyList<ResearchAlignmentMatrixGroup> ById(IEnumerable<(Guid id, ResearchAlignmentMatrixRow row)> links,
        IReadOnlyDictionary<Guid, string> labels, IReadOnlyDictionary<Guid, Guid?>? targets) => links.GroupBy(x => x.id)
        .Select(g => new ResearchAlignmentMatrixGroup(labels.GetValueOrDefault(g.Key, "Component requires refreshed review"),
            g.Select(x => x.row).DistinctBy(r => r.ObjectiveId).ToArray(), targets?.GetValueOrDefault(g.Key))).ToArray();
}
