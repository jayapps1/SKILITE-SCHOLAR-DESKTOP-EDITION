using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Infrastructure.Analysis;

public sealed partial class StatisticalAnalysisService
{
    public async Task<QuestionnaireBatchAnalysisDto> CompareQuestionnaireItemsAsync(QuestionnaireItemComparisonRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = await EnsureAuthorizedWorkspaceAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        if (request.PoolRespondentSamples) throw new InvalidOperationException("Sample pooling is not supported. Compare independent questionnaire results with their own denominators.");
        if (!request.QuestionsAndScalesReviewed || !request.PopulationsAndSamplingReviewed || string.IsNullOrWhiteSpace(request.ResearchIntention))
            throw new InvalidOperationException("Review question meaning, measurement scales, populations, sampling designs and research intention before comparing items.");
        var items = request.Items.Distinct().ToArray();
        if (items.Length < 2) throw new InvalidOperationException("Choose at least two compatible questionnaire items.");
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var selectedQuestions = new List<QuestionnaireQuestion>();
        foreach (var item in items)
        {
            var q = await LoadQuestionnaireAsync(db, request.WorkspaceId, actor, item.QuestionnaireId, cancellationToken).ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("Comparison questionnaires must belong to this workspace.");
            var question = q.Questions.SingleOrDefault(i => i.Id == item.QuestionId && QuestionnaireClassification.IsAnalytical(i));
            if (question is null || q.Status == QuestionnaireStatus.Archived) throw new InvalidOperationException("Select active, eligible comparison items.");
            selectedQuestions.Add(question);
        }
        var first = selectedQuestions[0];
        if (QuestionnaireQuestionTypes.AnalysisType(first.QuestionType) is QuestionnaireQuestionType.OpenEndedText or QuestionnaireQuestionType.Date
            || selectedQuestions.Any(q => q.QuestionType != first.QuestionType || q.ScaleMin != first.ScaleMin || q.ScaleMax != first.ScaleMax
                || !q.Options.OrderBy(o => o.DisplayOrder).Select(o => (o.Label, o.NumericValue)).SequenceEqual(first.Options.OrderBy(o => o.DisplayOrder).Select(o => (o.Label, o.NumericValue)))))
            throw new InvalidOperationException("Selected item types, response categories and measurement scales are incompatible. Review each questionnaire independently.");
        var result = await AnalyseQuestionnairesAsync(new(request.WorkspaceId, items.Select(i => i.QuestionnaireId).Distinct().ToArray(),
            QuestionnaireAnalysisScope.SelectedQuestions, items.Select(i => i.QuestionId).ToArray(), IncludeSimulated: request.IncludeSimulated), cancellationToken: cancellationToken).ConfigureAwait(false);
        var parameters = JsonSerializer.Serialize(request, JsonOpts);
        return result with
        {
            Questionnaires = result.Questionnaires.Select(q => q with { Results = q.Results.Select(r => r with { ParametersJson = parameters }).ToArray() }).ToArray(),
            Warnings = result.Warnings.Concat(new[] { "Side-by-side descriptive comparison only. No pooled estimate, statistical significance, causal relationship or unique-participant count is inferred. Research intention: " + request.ResearchIntention.Trim() }).ToArray()
        };
    }
    private static IReadOnlyList<Guid> DeserializeIds(string json)
    {
        try { return JsonSerializer.Deserialize<Guid[]>(json, JsonOpts) ?? []; }
        catch (JsonException) { return []; }
    }
    private static StatisticalAnalysisResultDto TraceResult(StatisticalAnalysisResultDto result, ResearchQuestionnaire q, IReadOnlyList<Guid> ids, string? parameters = null)
    {
        string DisplayTitle(string title)
        {
            foreach (var item in q.Questions.Where(i => ids.Contains(i.Id)))
                title = title.Replace(item.VariableCode + ": " + item.QuestionText, item.OriginalColumnHeader ?? item.QuestionText, StringComparison.Ordinal);
            return title;
        }
        var label = QuestionnaireClassification.IsSimulated(q) ? QuestionnaireClassification.SimulatedLabel + " | " : "";
        var nonApplicable = q.Respondents.Sum(r => r.Values.Count(v => ids.Contains(v.QuestionId) && v.Disposition != QuestionnaireResponseDisposition.Applicable));
        return result with { QuestionIds = ids, TargetPopulation = q.TargetPopulation, ResearchPurpose = q.ResearchPurpose,
            NonApplicableCellCount = nonApplicable,
            AssumptionsAndLimitations = result.AssumptionsAndLimitations.Concat(nonApplicable == 0 ? []
                : new[] { $"Source records contain {nonApplicable} routed or historically non-applicable cells. They are excluded from current item denominators rather than treated as ordinary missing values." }).Distinct().ToArray(),
            VariableSummaryTitle = DisplayTitle(result.VariableSummaryTitle),
            IsSimulated = QuestionnaireClassification.IsSimulated(q), ParametersJson = parameters,
            ProvenanceSummary = label + q.Title + $" | Dataset {q.Id} revision {q.DatasetRevision} | Population: {q.TargetPopulation ?? "not specified"} | Purpose: {q.ResearchPurpose ?? "not specified"}",
            Tables = result.Tables.Select(t => t with
            {
                Title = DisplayTitle(t.Title.StartsWith(q.Title + " — ", StringComparison.Ordinal) ? t.Title : q.Title + " — " + t.Title),
                Footnote = !string.IsNullOrEmpty(label) && t.Footnote?.StartsWith(label, StringComparison.Ordinal) == true ? t.Footnote : label + (t.Footnote ?? "")
            }).ToArray(),
            ItemResults = result.ItemResults.Select(item => TraceResult(item, q, item.QuestionIds, parameters)).ToArray() };
    }
    private static StatisticalAnalysisResultDto CombineItemResults(ResearchQuestionnaire q, IReadOnlyList<StatisticalAnalysisResultDto> results, AnalysisMethodKind method, DateTime time)
    {
        if (results.Count == 1) return results[0];
        var first = results.FirstOrDefault();
        if (first is null) return FailResult(q, method, 0, time, "No eligible variables selected.");
        // Counts belong to individual variables. No pooled respondent/measurement denominator is invented.
        return first with { Succeeded = results.Any(r => r.Succeeded), Method = method, MethodDisplayName = "Summarise Selected Questions",
            VariableSummaryTitle = $"{results.Count} independent question summaries", PrimaryStatisticLabel = null, PrimaryStatisticValue = null, PValue = null,
            Tables = results.SelectMany(r => r.Tables).ToArray(), ItemResults = results, ChartSeries = [],
            AssumptionsAndLimitations = new[] { "Use each question's own valid/missing denominator; these results are not a combined measurement scale." }
                .Concat(results.Where(r => !r.Succeeded).Select(r => r.ErrorMessage ?? "An item requires review.")).ToArray(),
            QuestionIds = results.SelectMany(r => r.QuestionIds).Distinct().ToArray() };
    }
    private static StatisticalAnalysisResultDto RunWrittenResponseSummary(ResearchQuestionnaire q, QuestionnaireQuestion item,
        List<QuestionnaireRespondent> respondents, int excluded, DateTime time)
    {
        respondents = FilterApplicableRespondents(respondents, [item.Id], ref excluded);
        if (respondents.Count == 0) return NoApplicableResult(q, AnalysisMethodKind.QualitativeThematicSummary, excluded, time);
        if (QuestionnaireQuestionTypes.AnalysisType(item.QuestionType) != QuestionnaireQuestionType.OpenEndedText)
            return FailResult(q, AnalysisMethodKind.QualitativeThematicSummary, excluded, time, "Select written-response fields for qualitative review.");
        var count = respondents.Count(r => !string.IsNullOrWhiteSpace(GetEffectiveValue(r.Values.FirstOrDefault(v => v.QuestionId == item.Id))));
        return new StatisticalAnalysisResultDto(true, q.WorkspaceId, q.Id, q.Title, q.DatasetRevision,
            AnalysisMethodKind.QualitativeThematicSummary, "Review Written Responses", item.OriginalColumnHeader ?? item.QuestionText,
            respondents.Count, count, respondents.Count - count, excluded, "Valid written responses", count, null, null, null, null, null,
            [new("Written responses available for researcher review", ["Valid responses", "Missing responses"], [[count.ToString(), (respondents.Count - count).ToString()]], "No themes or quotations have been inferred. Review actual responses and approve themes separately.")],
            ["Response counts do not establish themes, sentiment or empirical conclusions."], [], StatisticalChartType.VerticalBar, [], [], null, q.Title, time)
            { QuestionIds = [item.Id] };
    }
    public async Task<QuestionnaireBatchAnalysisDto> AnalyseQuestionnairesAsync(QuestionnaireBatchAnalysisRequest request,
        IProgress<QuestionnaireAnalysisProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var actor = await EnsureAuthorizedWorkspaceAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var ids = request.QuestionnaireIds.Distinct().ToArray();
        var selected = await db.ResearchQuestionnaires.AsNoTracking().Where(q => q.WorkspaceId == request.WorkspaceId && q.ResearcherId == actor
            && q.Status != QuestionnaireStatus.Archived && (ids.Length == 0 || ids.Contains(q.Id)))
            .Select(q => q.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (ids.Any(id => !selected.Contains(id))) throw new UnauthorizedAccessException("A questionnaire is missing, archived or outside the active workspace.");
        if (!Enum.IsDefined(request.Scope)) throw new ArgumentException("Unknown analysis scope.");
        if (request.Scope == QuestionnaireAnalysisScope.SelectedQuestions && request.QuestionIds?.Count is not > 0)
            throw new InvalidOperationException("Select at least one questionnaire item.");
        if (request.Scope == QuestionnaireAnalysisScope.Objective && !request.ObjectiveId.HasValue
            || request.Scope == QuestionnaireAnalysisScope.ResearchQuestion && !request.ResearchQuestionId.HasValue)
            throw new InvalidOperationException("Select the objective or research question to analyse.");
        if (request.Scope == QuestionnaireAnalysisScope.Sections && request.SectionTitles?.Count is not > 0)
            throw new InvalidOperationException("Select at least one questionnaire section.");
        var ownedQuestions = await db.QuestionnaireQuestions.AsNoTracking().Where(i => selected.Contains(i.QuestionnaireId))
            .Select(i => i.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (request.QuestionIds?.Any(id => !ownedQuestions.Contains(id)) == true)
            throw new UnauthorizedAccessException("Selected questions must belong to the selected questionnaires.");
        var outputs = new List<QuestionnaireDatasetAnalysisDto>(); var warnings = new List<string>();
        bool? simulation = null;
        foreach (var id in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var q = (await LoadQuestionnaireAsync(db, request.WorkspaceId, actor, id, cancellationToken).ConfigureAwait(false))!;
            if (request.Population is not null && !string.Equals(q.TargetPopulation, request.Population, StringComparison.OrdinalIgnoreCase)) continue;
            if (QuestionnaireClassification.IsSimulated(q) && !request.IncludeSimulated) { warnings.Add($"{q.Title}: simulated dataset excluded. Explicitly include simulated test data to analyse it."); continue; }
            if (simulation.HasValue && simulation != QuestionnaireClassification.IsSimulated(q)) throw new InvalidOperationException("Analyse simulated and genuine datasets in separate batches. Their evidence must remain separate.");
            simulation = QuestionnaireClassification.IsSimulated(q);
            var eligible = q.Respondents.Where(r => QuestionnaireClassification.Eligible(q, r, request.ExcludePotentialDuplicates)).ToList();
            var items = q.Questions.Where(QuestionnaireClassification.IsAnalytical).Where(i => request.Scope switch
            {
                QuestionnaireAnalysisScope.SelectedQuestions => request.QuestionIds?.Contains(i.Id) == true,
                QuestionnaireAnalysisScope.Demographics => QuestionnaireClassification.Role(i) == QuestionnaireFieldRole.Demographic,
                QuestionnaireAnalysisScope.Objective => i.MappingStatus is not QuestionnaireMappingStatus.RequiresReview && i.Mappings.Any(m => m.ResearchObjectiveId == request.ObjectiveId && request.ObjectiveId.HasValue),
                QuestionnaireAnalysisScope.ResearchQuestion => i.MappingStatus is not QuestionnaireMappingStatus.RequiresReview && i.Mappings.Any(m => m.ResearchQuestionId == request.ResearchQuestionId && request.ResearchQuestionId.HasValue),
                QuestionnaireAnalysisScope.Sections => request.SectionTitles?.Contains(i.SectionTitle ?? "") == true,
                QuestionnaireAnalysisScope.WrittenResponses => QuestionnaireQuestionTypes.AnalysisType(i.QuestionType) == QuestionnaireQuestionType.OpenEndedText,
                _ => true
            }).OrderBy(i => i.DisplayOrder).ToArray();
            var results = await Task.Run(() =>
            {
                var list = new List<StatisticalAnalysisResultDto>();
                for (var index = 0; index < items.Length; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested(); var item = items[index];
                    progress?.Report(new(q.Id, q.Title, index, items.Length, $"Analysing question {index + 1} of {items.Length}: {item.OriginalColumnHeader ?? item.QuestionText}"));
                    StatisticalAnalysisResultDto result;
                    try
                    {
                        result = ClassifyVariable(item, eligible).InvalidCount > 0
                            ? FailResult(q, AnalysisMethodKind.DescriptiveSummary, q.Respondents.Count - eligible.Count, timeProvider.GetUtcNow().UtcDateTime, "This item contains invalid response values. Review its cells; other item results remain available.")
                            : RunDescriptiveSummary(q, [item], eligible, q.Respondents.Count - eligible.Count, timeProvider.GetUtcNow().UtcDateTime);
                    }
                    catch (InvalidOperationException ex) { result = FailResult(q, AnalysisMethodKind.DescriptiveSummary, q.Respondents.Count - eligible.Count, timeProvider.GetUtcNow().UtcDateTime, ex.Message); }
                    list.Add(TraceResult(result, q, [item.Id], JsonSerializer.Serialize(request, JsonOpts)));
                }
                return list;
            }, cancellationToken).ConfigureAwait(false);
            outputs.Add(new(q.Id, q.Title, q.DatasetRevision, q.TargetPopulation, q.ResearchPurpose, QuestionnaireClassification.IsSimulated(q), q.Respondents.Count,
                eligible.Count, q.Respondents.Count(r => r.IsPotentialDuplicate), q.Respondents.Count - eligible.Count,
                q.Questions.Count(i => !QuestionnaireClassification.IsAnalytical(i)), q.Questions.Count(i => QuestionnaireClassification.Role(i) == QuestionnaireFieldRole.Demographic), results));
            progress?.Report(new(q.Id, q.Title, items.Length, items.Length, "Analysis completed. Review results before approving findings."));
        }
        return new(outputs, outputs.Sum(q => q.ImportedResponses), "Total submissions are not unique participants. Participant overlap across questionnaires is unknown; retain each questionnaire's own sample size.", warnings);
    }
}
