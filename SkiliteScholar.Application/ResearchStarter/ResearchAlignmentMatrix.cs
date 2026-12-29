using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.ResearchStarter;

namespace SkiliteScholar.Application.ResearchStarter;

/// <summary>An objective-centred projection of actual stored relationships, never inferred achievement.</summary>
public sealed record ResearchAlignmentMatrixRow(Guid ObjectiveId, string Objective, IReadOnlyList<string> ResearchQuestions,
    IReadOnlyList<string> Instruments, IReadOnlyList<string> Populations, IReadOnlyList<string> Items,
    IReadOnlyList<string> EvidenceRequirements, IReadOnlyList<string> ApprovedFindings,
    IReadOnlyList<Guid> QuestionnaireIds, bool EvidencePlanned, bool DataCollected, bool RequiresReview)
{
    public IReadOnlyList<Guid> ResearchQuestionIds { get; init; } = [];
    public IReadOnlyList<Guid> InstrumentIds { get; init; } = [];
    public string? EvidenceLifecycleDetail { get; init; }
    public string? ResearcherSupportStatus { get; init; }
    public IReadOnlyList<string> AdditionalEvidenceNames { get; init; } = [];
    public string CoverageStatus => ResearcherSupportStatus ?? (ApprovedFindings.Count > 0 ? "Approved findings available; support decision requires researcher review"
        : DataCollected ? "Data collected; interpretation requires review"
        : EvidencePlanned ? "Evidence planned; collection not established" : "Evidence planning required");
    public string Detail => string.Join("\n", new[]
    {
        "Research questions: " + string.Join("; ", ResearchQuestions), "Instruments: " + string.Join("; ", Instruments),
        "Populations: " + string.Join("; ", Populations), "Items: " + string.Join("; ", Items),
        "Evidence requirements: " + string.Join("; ", EvidenceRequirements), "Approved findings: " + string.Join("; ", ApprovedFindings),
        "Other linked evidence: " + string.Join("; ", AdditionalEvidenceNames), EvidenceLifecycleDetail ?? ""
    });
}

/// <summary>Counts are based on objective links, not on the mere existence of questionnaires or responses.</summary>
public sealed record ResearchAlignmentMatrix(IReadOnlyList<ResearchAlignmentMatrixRow> Rows)
{
    public string Summary => $"Objectives: {Rows.Count}. With planned evidence: {Rows.Count(r => r.EvidencePlanned)}. "
        + $"With collected questionnaire evidence: {Rows.Count(r => r.DataCollected)}. With approved findings: {Rows.Count(r => r.ApprovedFindings.Count > 0)}. "
        + $"Requiring review: {Rows.Count(r => r.RequiresReview)}. Availability does not establish objective achievement.";
}

/// <summary>Projects canonical objective, questionnaire and approved-plan relationships without pooling samples.</summary>
public static class ResearchAlignmentMatrixBuilder
{
    /// <summary>Uses current review states supplied by Part A to exclude stale plans from planned coverage.</summary>
    public static ResearchAlignmentMatrix Build(AlignmentReview review, IReadOnlyList<QuestionnaireDetailDto> questionnaires)
    {
        var rows = new List<ResearchAlignmentMatrixRow>();
        foreach (var objective in review.Input.Components.Where(c => c.Kind == AlignmentComponentKind.Objective))
        {
            var linked = questionnaires.Where(q => q.Status != QuestionnaireStatus.Archived)
                .Select(q => new { Questionnaire = q, Items = q.Questions.Where(i => i.Mappings.Any(m => m.ResearchObjectiveId == objective.Id)).ToArray() })
                .Where(q => q.Items.Length > 0).ToArray();
            var plans = review.Entries.Where(e => e.Status is AlignmentReviewStatus.Approved or AlignmentReviewStatus.Manual)
                .Where(e => e.Suggestion.Instrument?.ObjectiveIds.Contains(objective.Id) == true).ToArray();
            var evidence = review.Entries.Where(e => e.Status is AlignmentReviewStatus.Approved or AlignmentReviewStatus.Manual)
                .Where(e => e.Suggestion.Kind == AlignmentComponentKind.Evidence && (e.Suggestion.SourceId == objective.Id || e.Suggestion.TargetId == objective.Id)).ToArray();
            var findings = review.Input.Components.Where(c => c.Kind == AlignmentComponentKind.Finding && !c.IsSimulated && c.RelatedIds?.Contains(objective.Id) == true).ToArray();
            rows.Add(new(objective.Id, objective.Text,
                review.Input.Components.Where(c => c.Kind == AlignmentComponentKind.Question && c.RelatedIds?.Contains(objective.Id) == true).Select(c => c.Text).ToArray(),
                linked.Select(q => q.Questionnaire.Title).Concat(plans.Select(p => p.Suggestion.Text)).Distinct().ToArray(),
                linked.Select(q => q.Questionnaire.TargetPopulation ?? "Undocumented").Concat(plans.Select(p => p.Suggestion.Instrument!.Population)).Distinct().ToArray(),
                linked.SelectMany(q => q.Items.Select(i => $"{q.Questionnaire.Title} / {i.VariableCode}: {i.QuestionText}" )).ToArray(),
                evidence.Select(e => e.Suggestion.Text).ToArray(), findings.Select(f => f.Text).ToArray(),
                linked.Select(q => q.Questionnaire.Id).ToArray(), plans.Length > 0 || evidence.Length > 0,
                linked.Any(q => !q.Questionnaire.IsSimulated && q.Items.Any(i => i.MappingStatus is QuestionnaireMappingStatus.Approved or QuestionnaireMappingStatus.Manual
                    && q.Questionnaire.Respondents.Any(r => r.Values.Any(v => v.QuestionId == i.Id && v.Disposition == QuestionnaireResponseDisposition.Applicable && !v.IsMissing && !string.IsNullOrWhiteSpace(v.CleanedValue ?? v.RawValue))))),
                linked.Any(q => q.Items.Any(i => i.MappingStatus == QuestionnaireMappingStatus.RequiresReview))
                    || review.Issues.Any(i => i.ComponentId == objective.Id)
                    || review.Entries.Any(e => e.Status is AlignmentReviewStatus.RequiresReview or AlignmentReviewStatus.Outdated
                        && (e.Suggestion.SourceId == objective.Id || e.Suggestion.TargetId == objective.Id || e.Suggestion.Instrument?.ObjectiveIds.Contains(objective.Id) == true)))
            {
                ResearchQuestionIds = review.Input.Components.Where(c => c.Kind == AlignmentComponentKind.Question && c.RelatedIds?.Contains(objective.Id) == true).Select(c => c.Id).ToArray(),
                InstrumentIds = linked.Select(q => q.Questionnaire.Id).Concat(plans.Select(p => p.Id)).Distinct().ToArray()
            });
        }
        return new(rows);
    }
}
