using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Analysis;

public sealed partial class QuestionnaireWorkflowService
{
    public async Task<QuestionnaireWorkflowSnapshot?> LoadLatestAnalysisAsync(Guid workspaceId, Guid questionnaireId,
        bool includeSimulated = false, CancellationToken cancellationToken = default)
    {
        var actor = Actor(); await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var q = await LoadAsync(db, workspaceId, questionnaireId, actor, false, cancellationToken).ConfigureAwait(false);
        var runs = await OwnedRunsAsync(db, q, actor, cancellationToken).ConfigureAwait(false);
        var candidates = runs.Where(r => QuestionnaireWorkflowRecords.Read(r.ParametersJson) is { Kind: "WholeQuestionnaireRun" } metadata
            && metadata.IncludeSimulated == includeSimulated).OrderByDescending(r => r.DatasetRevisionAtRun).ThenByDescending(r => r.CreatedUtc).ToArray();
        ResearchAnalysisRun? aggregate = null;
        // Prefer the exact current source/context identity even when a test clock or rapid writes
        // produce identical timestamps. Older immutable runs remain available as historical evidence.
        foreach (var candidate in candidates)
        {
            var metadata = QuestionnaireWorkflowRecords.Read(candidate.ParametersJson)!;
            var calculation = CalculationFingerprint(q, metadata.IncludeSimulated, metadata.ExcludePotentialDuplicates);
            if (candidate.DatasetRevisionAtRun == q.DatasetRevision && metadata.CalculationFingerprint == calculation
                && metadata.ReviewFingerprint == await ReviewFingerprintAsync(db, q, calculation, cancellationToken).ConfigureAwait(false))
            { aggregate = candidate; break; }
        }
        aggregate ??= candidates.FirstOrDefault();
        if (aggregate is null) return null;
        return await SnapshotAsync(db, q, aggregate, runs, actor, true, null, cancellationToken).ConfigureAwait(false);
    }

    private async Task<QuestionnaireWorkflowSnapshot> SnapshotAsync(ScholarDbContext db, ResearchQuestionnaire q,
        ResearchAnalysisRun aggregate, IReadOnlyList<ResearchAnalysisRun> runs, Guid actor, bool reused,
        IReadOnlyList<QuestionnaireMappingSuggestionDto>? suggestions, CancellationToken ct)
    {
        var metadata = QuestionnaireWorkflowRecords.Read(aggregate.ParametersJson)
            ?? throw new InvalidOperationException("The saved analysis metadata requires recovery review.");
        var dataset = metadata.Dataset ?? throw new InvalidOperationException("The complete saved analysis is unavailable; preserve this record and refresh analysis.");
        var calculation = CalculationFingerprint(q, metadata.IncludeSimulated, metadata.ExcludePotentialDuplicates);
        var review = await ReviewFingerprintAsync(db, q, calculation, ct).ConfigureAwait(false);
        var current = review == metadata.ReviewFingerprint && calculation == metadata.CalculationFingerprint && aggregate.DatasetRevisionAtRun == q.DatasetRevision;
        var findings = new List<QuestionnaireWorkflowFinding>();
        foreach (var run in runs)
        {
            var child = QuestionnaireWorkflowRecords.Read(run.ParametersJson);
            if (child is not { Kind: "WholeQuestionnaireFinding", QuestionId: { } itemId } || child.GroupId != aggregate.Id) continue;
            var result = JsonSerializer.Deserialize<StatisticalAnalysisResultDto>(run.ResultsJson, Json);
            if (result is null) continue;
            var item = q.Questions.FirstOrDefault(i => i.Id == itemId);
            var category = item is not null && QuestionnaireClassification.Role(item) == QuestionnaireFieldRole.Demographic ? "Respondent characteristics"
                : result.Method == AnalysisMethodKind.QualitativeThematicSummary ? "Written-response review" : "Question-by-question results";
            findings.Add(new(run.Id, itemId, child.QuestionTextAtRun ?? run.Title, category, result,
                run.AcademicInterpretation ?? Describe(result), run.Status, child.IncludedInReport,
                ReadIds(run.LinkedObjectiveIdsJson), ReadIds(run.LinkedResearchQuestionIdsJson)));
        }
        var order = q.Questions.ToDictionary(i => i.Id, i => i.DisplayOrder);
        var warnings = dataset.Results.SelectMany(r => r.AssumptionsAndLimitations).Distinct().ToList();
        warnings.Add("Counts are submissions, not necessarily unique participants. Each item retains its own valid and missing denominator.");
        if (!current) warnings.Add("This saved analysis is outdated or its research relationships changed. Calculated values are retained for review; refresh before approving current findings.");
        if (dataset.IsSimulated || QuestionnaireClassification.IsSimulated(q))
        { warnings.Add(QuestionnaireClassification.SimulatedLabel); warnings.Add(QuestionnaireWorkflowLabels.SimulationWarning); }
        if (dataset.Results.Any(r => !r.Succeeded)) warnings.Add("Some items require data or measurement review. Their unsupported outcomes are preserved and cannot be approved as findings.");
        suggestions ??= q.Questions.Where(i => i.SuggestedMappingJson is not null).Select(i =>
        {
            try { return JsonSerializer.Deserialize<QuestionnaireMappingSuggestionDto>(i.SuggestedMappingJson!, Json); }
            catch (JsonException) { return null; }
        }).Where(s => s is not null).Cast<QuestionnaireMappingSuggestionDto>().ToArray();
        CheckActor(actor);
        return new(aggregate.Id, q.WorkspaceId, q.Id, q.Title, aggregate.DatasetRevisionAtRun, q.DatasetRevision, current,
            dataset.IsSimulated || QuestionnaireClassification.IsSimulated(q), reused, metadata.ReusedFromRunId.HasValue,
            review, dataset, findings.OrderBy(f => order.GetValueOrDefault(f.QuestionId, int.MaxValue)).ToArray(), suggestions,
            warnings.Distinct().ToArray(), aggregate.CreatedUtc);
    }

    private static IReadOnlyList<Guid> ReadIds(string json)
    {
        try { return JsonSerializer.Deserialize<Guid[]>(json, Json) ?? []; }
        catch (JsonException) { return []; }
    }

    public async Task<QuestionnaireWorkflowSnapshot> ReviewFindingsAsync(ReviewQuestionnaireWorkflowRequest request,
        CancellationToken cancellationToken = default)
    {
        var actor = Actor();
        if (request.Decisions.Any(d => d.Decision == QuestionnaireFindingDecisionKind.Approve) && !request.LimitationsReviewed)
            throw new InvalidOperationException("Review selected findings, item denominators and limitations before confirming approval.");
        if (request.Decisions.Select(d => d.FindingId).Distinct().Count() != request.Decisions.Count
            || request.Decisions.Any(d => !Enum.IsDefined(d.Decision))) throw new ArgumentException("Review decisions must identify distinct supported findings.");
        await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var q = await LoadAsync(db, request.WorkspaceId, request.QuestionnaireId, actor, true, cancellationToken).ConfigureAwait(false);
        var runs = await db.ResearchAnalysisRuns.Where(r => r.WorkspaceId == request.WorkspaceId && r.QuestionnaireId == q.Id && r.ResearcherId == actor)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var aggregate = runs.SingleOrDefault(r => r.Id == request.AnalysisId && QuestionnaireWorkflowRecords.IsAggregate(r.ParametersJson))
            ?? throw new UnauthorizedAccessException("This complete analysis does not belong to the selected instrument.");
        var metadata = QuestionnaireWorkflowRecords.Read(aggregate.ParametersJson)!;
        var calculation = CalculationFingerprint(q, metadata.IncludeSimulated, metadata.ExcludePotentialDuplicates);
        var review = await ReviewFingerprintAsync(db, q, calculation, cancellationToken).ConfigureAwait(false);
        if (review != request.ExpectedReviewFingerprint || review != metadata.ReviewFingerprint || calculation != metadata.CalculationFingerprint)
            throw new InvalidOperationException("Responses or research relationships changed. Refresh and review current findings before approval.");
        foreach (var decision in request.Decisions)
        {
            var row = runs.SingleOrDefault(r => r.Id == decision.FindingId);
            var child = row is null ? null : QuestionnaireWorkflowRecords.Read(row.ParametersJson);
            if (row is null || child is not { Kind: "WholeQuestionnaireFinding" } || child.GroupId != aggregate.Id)
                throw new UnauthorizedAccessException("A selected finding is outside this complete analysis.");
            var result = JsonSerializer.Deserialize<StatisticalAnalysisResultDto>(row.ResultsJson, Json);
            if (decision.Decision == QuestionnaireFindingDecisionKind.Approve && (result is not { Succeeded: true, ValidCount: > 0 }
                || result.WorkspaceId != q.WorkspaceId || result.QuestionnaireId != q.Id || result.DatasetRevision != q.DatasetRevision))
                throw new InvalidOperationException("Unsupported, invalid or outdated results cannot be approved. Exclude the item or correct its source data.");
            var interpretation = decision.EditedInterpretation?.Trim();
            if (interpretation?.Length > 12000) throw new ArgumentException("Keep each reviewed interpretation within 12,000 characters; no text was truncated.");
            row.AcademicInterpretation = interpretation ?? row.AcademicInterpretation;
            row.Status = decision.Decision == QuestionnaireFindingDecisionKind.Approve ? AnalysisFindingStatus.ApprovedFinding : AnalysisFindingStatus.DraftInterpretation;
            row.ParametersJson = JsonSerializer.Serialize(child with { IncludedInReport = decision.Decision != QuestionnaireFindingDecisionKind.Exclude }, Json);
            row.UpdatedUtc = clock.GetUtcNow().UtcDateTime;
        }
        CheckActor(actor); await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false); CheckActor(actor);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        var saved = await OwnedRunsAsync(db, q, actor, cancellationToken).ConfigureAwait(false);
        return await SnapshotAsync(db, q, saved.Single(r => r.Id == aggregate.Id), saved, actor, true, null, cancellationToken).ConfigureAwait(false);
    }
}
