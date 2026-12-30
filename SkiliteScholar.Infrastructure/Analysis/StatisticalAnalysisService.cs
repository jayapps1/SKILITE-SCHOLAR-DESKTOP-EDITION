using SkiliteScholar.Infrastructure.Questionnaires;
using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Analysis;

public sealed class ResearchAnalysisNavigationContext : IResearchAnalysisNavigationContext
{
    private ResearchAnalysisManagerRequest? _managerRequest;
    private WriterQuestionnaireHandoff? _questionnaireHandoff, _writerTarget, _writerReturn;
    public void PrepareWriterQuestionnaireHandoff(WriterQuestionnaireHandoff request)
    { _questionnaireHandoff = request; _writerTarget = null; _writerReturn = null; }
    public WriterQuestionnaireHandoff? ConsumeQuestionnaireHandoff(Guid workspace, Guid researcher)
    {
        var request = _questionnaireHandoff; _questionnaireHandoff = null;
        _writerTarget = request?.WorkspaceId == workspace && request.ResearcherId == researcher ? request : null;
        return _writerTarget;
    }
    public WriterQuestionnaireHandoff? GetWriterReturnTarget(Guid workspace, Guid researcher) =>
        _writerTarget?.WorkspaceId == workspace && _writerTarget.ResearcherId == researcher ? _writerTarget : null;
    public void PrepareWriterReturn(WriterQuestionnaireHandoff request)
    {
        if (_writerTarget?.Id != request.Id) throw new InvalidOperationException("The Writer return context changed.");
        _writerReturn = request; _writerTarget = null;
    }
    public WriterQuestionnaireHandoff? ConsumeWriterReturn(Guid workspace, Guid researcher)
    {
        var request = _writerReturn; _writerReturn = null;
        return request?.WorkspaceId == workspace && request.ResearcherId == researcher ? request : null;
    }
    public Guid? PendingQuestionnaireId { get; set; }
    public void PrepareManagerRequest(ResearchAnalysisManagerRequest request)
    { _managerRequest = request; PendingQuestionnaireId = request.QuestionnaireId; }
    public ResearchAnalysisManagerRequest? ConsumeManagerRequest()
    { var request = _managerRequest; _managerRequest = null; return request; }

    public Guid? ConsumePendingQuestionnaireId()
    {
        var id = PendingQuestionnaireId;
        PendingQuestionnaireId = null;
        return id;
    }
}

/// <summary>
/// Workspace-isolated, deterministic Research Analysis service supporting dataset validation,
/// descriptive &amp; inferential statistics, multi-questionnaire objective synthesis, saved analysis
/// runs with staleness detection, and qualitative open-ended response coding — all fully offline.
/// </summary>
public sealed partial class StatisticalAnalysisService(
    IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser,
    IWorkspaceService workspaceService,
    TimeProvider timeProvider,
    ILogger<StatisticalAnalysisService> logger) : IStatisticalAnalysisService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private static readonly string[] PiiOrIdentifierKeywords =
    [
        "phone", "telephone", "mobile", "whatsapp", "email", "e-mail", "full name", "your name",
        "surname", "student id", "index number", "respondent id", "matric", "national id", "ghana card"
    ];

    public async Task<DatasetValidationReportDto> ValidateDatasetAsync(
        Guid workspaceId,
        Guid questionnaireId,
        CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var q = await LoadQuestionnaireAsync(db, workspaceId, researcherId, questionnaireId, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Questionnaire not found or unauthorized.");

        var warnings = new List<string>();
        var totalResp = q.Respondents.Count;
        var dupCount = q.Respondents.Count(r => r.IsPotentialDuplicate);
        var excludedCount = q.Respondents.Count(r => !QuestionnaireClassification.Eligible(q, r, false));

        if (totalResp == 0) warnings.Add("This dataset has 0 recorded responses. Collect or import responses before running statistical analysis.");
        else if (totalResp < 10) warnings.Add($"Small sample size (n = {totalResp}). Inferential tests have very low power; avoid generalizing beyond this sample.");
        if (dupCount > 0) warnings.Add($"{dupCount} respondent(s) are flagged as potential duplicates. Review or exclude duplicates before inferential testing.");
        if (excludedCount > 0) warnings.Add($"{excludedCount} local respondent(s) are flagged as remotely deleted and pending review.");

        var vars = new List<VariableValidationSummaryDto>();
        foreach (var item in q.Questions.OrderBy(x => x.DisplayOrder))
        {
            vars.Add(ClassifyVariable(item, q.Respondents));
        }
        var invalidCellCount = vars.Sum(v => v.InvalidCount);
        if (invalidCellCount > 0) warnings.Add($"{invalidCellCount} invalid response value(s) require review. Other eligible variables can still be analysed independently.");

        var eligibleVars = vars.Count(v => !v.IsPotentialPiiOrIdentifier && v.ValidCount > 0);
        var piiVars = vars.Count(v => v.IsPotentialPiiOrIdentifier);
        var openVars = vars.Count(v => v.MeasurementLevel == VariableMeasurementLevel.OpenEndedText);

        var intents = new List<string> { "Summarize questionnaire responses" };
        if (vars.Any(v => v.MeasurementLevel is VariableMeasurementLevel.Nominal or VariableMeasurementLevel.Ordinal))
            intents.Add("Analyse respondent characteristics");
        if (vars.Any(v => v.MeasurementLevel is VariableMeasurementLevel.Nominal or VariableMeasurementLevel.Ordinal) &&
            vars.Any(v => v.IsEligibleForNumericStats))
            intents.Add("Compare respondent groups");
        if (vars.Count(v => v.IsEligibleForNumericStats) >= 2)
            intents.Add("Explore relationships");
        if (openVars > 0)
            intents.Add("Analyse written responses");
        intents.Add("Evaluate research objectives");
        intents.Add("Perform advanced statistical analysis");

        var statusLabel = totalResp == 0
            ? "No responses yet"
            : warnings.Count == 0
                ? "Validated — Ready for analysis"
                : $"Ready with {warnings.Count} caution(s)";

        return new DatasetValidationReportDto(
            workspaceId, q.Id, q.Title, q.SourceType, q.DatasetRevision,
            totalResp, dupCount, excludedCount, vars.Count, eligibleVars, piiVars, openVars,
            statusLabel, warnings, vars, intents);
    }

    public async Task<StatisticalAnalysisResultDto> RunAnalysisAsync(
        RunStatisticalAnalysisRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var researcherId = await EnsureAuthorizedWorkspaceAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var q = await LoadQuestionnaireAsync(db, request.WorkspaceId, researcherId, request.QuestionnaireId, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Questionnaire not found or unauthorized.");

        var activeRespondents = q.Respondents.Where(r => QuestionnaireClassification.Eligible(q, r, request.ExcludePotentialDuplicates)).ToList();
        if (request.SelectedQuestionIds.Any(id => q.Questions.All(i => i.Id != id)))
            throw new UnauthorizedAccessException("Selected variables must belong to this questionnaire.");
        var excludedCount = q.Respondents.Count - activeRespondents.Count;

        if (activeRespondents.Count == 0)
        {
            return FailResult(q, request.Method, excludedCount, utcNow,
                "No eligible respondents remain in this dataset. Import or enter responses before running analysis.");
        }

        var questionById = q.Questions.ToDictionary(x => x.Id);
        foreach (var otherId in new[] { request.SecondaryQuestionId, request.GroupingQuestionId }.Where(id => id.HasValue))
            if (!questionById.TryGetValue(otherId!.Value, out var other) || !QuestionnaireClassification.IsAnalytical(other))
                throw new UnauthorizedAccessException("Secondary and grouping variables must be eligible items in this questionnaire.");
        var selectedQs = request.SelectedQuestionIds
            .Distinct()
            .Where(id => questionById.ContainsKey(id))
            .Select(id => questionById[id])
            .ToList();
        if (selectedQs.Count == 0)
        {
            if (request.Method is not (AnalysisMethodKind.DescriptiveSummary or AnalysisMethodKind.FrequencyDistribution or AnalysisMethodKind.QualitativeThematicSummary))
                return FailResult(q, request.Method, excludedCount, utcNow, "Select the required variables and confirm the study design. No inferential items are chosen automatically.");
            selectedQs = q.Questions.Where(QuestionnaireClassification.IsAnalytical).OrderBy(x => x.DisplayOrder).ToList();
        }
        if (selectedQs.Count == 0)
        {
            return FailResult(q, request.Method, excludedCount, utcNow, "This questionnaire contains no questions to analyse.");
        }
        if (request.Method is not (AnalysisMethodKind.DescriptiveSummary or AnalysisMethodKind.FrequencyDistribution or AnalysisMethodKind.MultipleResponseSummary or AnalysisMethodKind.CronbachAlpha or AnalysisMethodKind.QualitativeThematicSummary)
            && selectedQs.Count > 2)
            return FailResult(q, request.Method, excludedCount, utcNow, "This installed calculator supports one outcome and one secondary variable. Select a supported configuration; extra variables are never silently ignored.");

        if (selectedQs.Concat(new[] { request.SecondaryQuestionId, request.GroupingQuestionId }
                .Where(id => id.HasValue && questionById.ContainsKey(id.Value)).Select(id => questionById[id!.Value]))
            .Any(item => QuestionnaireQuestionTypes.AnalysisType(item.QuestionType) is null))
            return FailResult(q, request.Method, excludedCount, utcNow, "Ranking and grid structures are retained, but the installed scalar calculators do not support their analysis.");

        // Existing inferential calculators receive only rows applicable to every selected variable.
        // The arithmetic is unchanged; routing and incompatible historical measurements are exclusions.
        if (request.Method is not (AnalysisMethodKind.DescriptiveSummary or AnalysisMethodKind.FrequencyDistribution or AnalysisMethodKind.MultipleResponseSummary or AnalysisMethodKind.QualitativeThematicSummary))
        {
            var requiredIds = selectedQs.Select(i => i.Id).Concat(new[] { request.SecondaryQuestionId, request.GroupingQuestionId }.Where(id => id.HasValue).Select(id => id!.Value));
            activeRespondents = FilterApplicableRespondents(activeRespondents, requiredIds, ref excludedCount);
            if (activeRespondents.Count == 0) return NoApplicableResult(q, request.Method, excludedCount, utcNow);
        }
        try
        {
            if (selectedQs.Any(item => !QuestionnaireClassification.IsAnalytical(item)))
                return FailResult(q, request.Method, excludedCount, utcNow, "Administrative, excluded and screening-review fields require classification review before analysis.");
            if (request.Method is not (AnalysisMethodKind.DescriptiveSummary or AnalysisMethodKind.FrequencyDistribution or AnalysisMethodKind.MultipleResponseSummary or AnalysisMethodKind.QualitativeThematicSummary)
                && selectedQs.Concat(new[] { request.SecondaryQuestionId, request.GroupingQuestionId }.Where(id => id.HasValue).Select(id => questionById[id!.Value]))
                .Any(item => ClassifyVariable(item, activeRespondents).InvalidCount > 0))
                return FailResult(q, request.Method, excludedCount, utcNow, "Selected variables contain invalid response values. Review those cells or analyse other questions independently.");
            if (request.ConfidenceLevel != .95)
                return FailResult(q, request.Method, excludedCount, utcNow, "The installed inferential calculators currently support 95% confidence. Other confidence levels are not supported.");
            var result = request.Method switch
            {
                AnalysisMethodKind.DescriptiveSummary => RunDescriptiveSummary(q, selectedQs, activeRespondents, excludedCount, utcNow),
                AnalysisMethodKind.FrequencyDistribution => CombineItemResults(q, selectedQs.Select(item => RunFrequencyDistribution(q, item, activeRespondents, excludedCount, utcNow) with { QuestionIds = [item.Id] }).ToArray(), request.Method, utcNow),
                AnalysisMethodKind.MultipleResponseSummary => CombineItemResults(q, selectedQs.Select(item => RunMultipleResponse(q, item, activeRespondents, excludedCount, utcNow) with { QuestionIds = [item.Id] }).ToArray(), request.Method, utcNow),
                AnalysisMethodKind.CrossTabChiSquare or AnalysisMethodKind.FisherExactTest =>
                    RunCrossTab(q, selectedQs[0], ResolveSecondary(questionById, selectedQs, request.SecondaryQuestionId ?? request.GroupingQuestionId), request.Method, activeRespondents, excludedCount, utcNow),
                AnalysisMethodKind.PearsonCorrelation or AnalysisMethodKind.SpearmanCorrelation =>
                    RunCorrelation(q, selectedQs[0], ResolveSecondary(questionById, selectedQs, request.SecondaryQuestionId), request.Method, activeRespondents, excludedCount, utcNow),
                AnalysisMethodKind.IndependentTTest or AnalysisMethodKind.MannWhitneyU =>
                    RunTwoGroupComparison(q, selectedQs[0], ResolveSecondary(questionById, selectedQs, request.GroupingQuestionId ?? request.SecondaryQuestionId), request.Method, activeRespondents, excludedCount, utcNow),
                AnalysisMethodKind.PairedTTest =>
                    RunPairedComparison(q, selectedQs[0], ResolveSecondary(questionById, selectedQs, request.SecondaryQuestionId), activeRespondents, excludedCount, utcNow),
                AnalysisMethodKind.OneWayAnova or AnalysisMethodKind.KruskalWallis =>
                    RunMultiGroupComparison(q, selectedQs[0], ResolveSecondary(questionById, selectedQs, request.GroupingQuestionId ?? request.SecondaryQuestionId), request.Method, activeRespondents, excludedCount, utcNow),
                AnalysisMethodKind.LinearRegression =>
                    RunRegression(q, selectedQs[0], ResolveSecondary(questionById, selectedQs, request.SecondaryQuestionId), activeRespondents, excludedCount, utcNow),
                AnalysisMethodKind.CronbachAlpha =>
                    RunCronbachAlpha(q, selectedQs, activeRespondents, excludedCount, utcNow),
                AnalysisMethodKind.QualitativeThematicSummary => CombineItemResults(q, selectedQs.Select(item => RunWrittenResponseSummary(q, item, activeRespondents, excludedCount, utcNow)).ToArray(), request.Method, utcNow),
                _ => FailResult(q, request.Method, excludedCount, utcNow, "Use the dedicated objective synthesis workflow for approved findings.")
            };
            return TraceResult(result, q, selectedQs.Select(i => i.Id).Concat(new[] { request.SecondaryQuestionId, request.GroupingQuestionId }.Where(i => i.HasValue).Select(i => i!.Value)).Distinct().ToArray(), JsonSerializer.Serialize(request, JsonOpts));
        }
        catch (InvalidOperationException ex)
        {
            return FailResult(q, request.Method, excludedCount, utcNow, ex.Message);
        }
    }

    public async Task<IReadOnlyList<MultiQuestionnaireObjectiveSynthesisDto>> SynthesizeObjectivesAcrossQuestionnairesAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var objectives = await db.ResearchObjectives.AsNoTracking()
            .Where(o => db.ResearchStarters.Any(s => s.Id == o.ResearchStarterId && s.WorkspaceId == workspaceId))
            .OrderBy(o => o.DisplayOrder)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var archived = await SkiliteScholar.Infrastructure.ResearchStarter.CanonicalResearchLifecycle.ArchivedAsync(db, workspaceId, cancellationToken).ConfigureAwait(false);
        objectives.RemoveAll(o => archived.Contains((SkiliteScholar.Domain.ResearchStarter.AlignmentComponentKind.Objective, o.Id)));

        var questionnaires = await db.ResearchQuestionnaires.AsNoTracking()
            .Include(q => q.Questions).ThenInclude(qn => qn.Mappings)
            .Include(q => q.Respondents)
            .AsSplitQuery()
            .Where(q => q.WorkspaceId == workspaceId && q.ResearcherId == researcherId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var results = new List<MultiQuestionnaireObjectiveSynthesisDto>();
        var approvedRuns = await db.ResearchAnalysisRuns.AsNoTracking().Where(r => r.WorkspaceId == workspaceId
            && r.ResearcherId == researcherId && r.Status == AnalysisFindingStatus.ApprovedFinding).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var obj in objectives)
        {
            var pops = new List<ObjectivePopulationEvidenceDto>();
            var warnings = new List<string>();
            foreach (var q in questionnaires)
            {
                if (q.Status == QuestionnaireStatus.Archived) continue;
                var linkedQs = q.Questions.Where(qn => qn.MappingStatus != QuestionnaireMappingStatus.RequiresReview && qn.Mappings.Any(m => m.ResearchObjectiveId == obj.Id)).ToList();
                if (linkedQs.Count == 0) continue;
                var findings = approvedRuns.Where(r => r.QuestionnaireId == q.Id && r.DatasetRevisionAtRun == q.DatasetRevision)
                    .Where(r => DeserializeIds(r.LinkedObjectiveIdsJson).Contains(obj.Id)).Select(r =>
                        (QuestionnaireClassification.IsSimulated(q) ? QuestionnaireClassification.SimulatedLabel + " | " : "") + r.Title + " | " + (r.AcademicInterpretation ?? "Approved calculated result; interpretation pending.")).ToArray();
                pops.Add(new ObjectivePopulationEvidenceDto(
                    q.Id, q.Title, q.SourceType, q.Respondents.Count, linkedQs.Count,
                    linkedQs.Select(x => $"{x.VariableCode}: {x.QuestionText}").ToList())
                { Population = q.TargetPopulation, Purpose = q.ResearchPurpose, IsSimulated = QuestionnaireClassification.IsSimulated(q), ApprovedFindings = findings });
                if (findings.Length == 0) warnings.Add($"{q.Title}: insufficient current approved findings. A mapping alone is not empirical evidence.");
            }

            if (pops.Count > 1)
            {
                warnings.Add("Multiple distinct questionnaire populations contribute to this objective. Keep population-specific denominators separate; do not pool raw responses without validating identical scales and sampling design.");
                warnings.Add("Agreement, disagreement and causal conclusions require explicit compatible item comparisons and review of study purposes, sampling designs and participant overlap. No relationship is inferred from shared objective mappings.");
            }
            else if (pops.Count == 0)
            {
                warnings.Add("No questionnaire variables are mapped to this research objective yet. Use Research Mapping in Questionnaires & Data to link variables.");
            }

            results.Add(new MultiQuestionnaireObjectiveSynthesisDto(obj.Id, obj.Statement, pops, warnings));
        }

        return results;
    }

    public async Task<SavedAnalysisRunDto> SaveAnalysisRunAsync(SaveAnalysisRunRequest request, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedWorkspaceAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var q = await db.ResearchQuestionnaires.AsNoTracking().Include(q => q.Questions).ThenInclude(i => i.Mappings)
            .FirstOrDefaultAsync(x => x.Id == request.QuestionnaireId && x.WorkspaceId == request.WorkspaceId && x.ResearcherId == researcherId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Questionnaire not found or unauthorized.");

        if (!request.Result.Succeeded || request.Result.WorkspaceId != request.WorkspaceId || request.Result.QuestionnaireId != q.Id || request.Result.DatasetRevision != q.DatasetRevision)
            throw new InvalidOperationException("Save only a successful current result from the selected questionnaire.");
        if (request.Result.QuestionIds.Any(id => q.Questions.All(i => i.Id != id)))
            throw new UnauthorizedAccessException("Result items must belong to the selected questionnaire.");
        var mappings = q.Questions.Where(i => request.Result.QuestionIds.Contains(i.Id) && i.MappingStatus != QuestionnaireMappingStatus.RequiresReview).SelectMany(i => i.Mappings).ToArray();
        request = request with
        {
            Result = TraceResult(request.Result, q, request.Result.QuestionIds, request.Result.ParametersJson),
            LinkedObjectiveIds = request.LinkedObjectiveIds ?? mappings.Where(m => m.ResearchObjectiveId.HasValue).Select(m => m.ResearchObjectiveId!.Value).Distinct().ToArray(),
            LinkedResearchQuestionIds = request.LinkedResearchQuestionIds ?? mappings.Where(m => m.ResearchQuestionId.HasValue).Select(m => m.ResearchQuestionId!.Value).Distinct().ToArray()
        };
        var entity = new ResearchAnalysisRun
        {
            Id = Guid.NewGuid(),
            WorkspaceId = request.WorkspaceId,
            ResearcherId = researcherId,
            QuestionnaireId = request.QuestionnaireId,
            DatasetRevisionAtRun = request.Result.DatasetRevision,
            Title = string.IsNullOrWhiteSpace(request.Title) ? $"{request.Result.MethodDisplayName} — {q.Title}" : request.Title.Trim(),
            Method = request.Result.Method,
            Status = request.Status,
            SelectedVariablesJson = JsonSerializer.Serialize(request.Result.QuestionIds, JsonOpts),
            ParametersJson = request.Result.ParametersJson ?? JsonSerializer.Serialize(new { request.Result.SampleSize, request.Result.ExcludedCount }, JsonOpts),
            ResultsJson = JsonSerializer.Serialize(request.Result, JsonOpts),
            ChartConfigJson = JsonSerializer.Serialize(request.ChartOptions ?? new ChartCustomizationOptions(request.Result.RecommendedChartType), JsonOpts),
            AcademicInterpretation = request.AcademicInterpretation,
            LinkedObjectiveIdsJson = JsonSerializer.Serialize(request.LinkedObjectiveIds ?? [], JsonOpts),
            LinkedResearchQuestionIdsJson = JsonSerializer.Serialize(request.LinkedResearchQuestionIds ?? [], JsonOpts),
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        };

        db.ResearchAnalysisRuns.Add(entity);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("Saved statistical analysis run {RunId} ({Method}) for workspace {WorkspaceId}", entity.Id, entity.Method, request.WorkspaceId);

        return MapSavedRun(entity, q.Title, q.DatasetRevision);
    }

    public async Task<IReadOnlyList<SavedAnalysisRunDto>> ListSavedRunsAsync(
        Guid workspaceId,
        Guid? questionnaireId = null,
        CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var qLookup = await db.ResearchQuestionnaires.AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.ResearcherId == researcherId)
            .ToDictionaryAsync(x => x.Id, x => (x.Title, x.DatasetRevision), cancellationToken)
            .ConfigureAwait(false);

        var query = db.ResearchAnalysisRuns.AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.ResearcherId == researcherId);
        if (questionnaireId.HasValue)
            query = query.Where(x => x.QuestionnaireId == questionnaireId.Value);

        var runs = await query.OrderByDescending(x => x.UpdatedUtc).ToListAsync(cancellationToken).ConfigureAwait(false);
        return runs.Select(r =>
        {
            var meta = qLookup.TryGetValue(r.QuestionnaireId, out var m) ? m : ("Deleted Questionnaire", r.DatasetRevisionAtRun);
            return MapSavedRun(r, meta.Item1, meta.Item2);
        }).ToList();
    }

    public async Task<SavedAnalysisRunDto> UpdateRunStatusAndInterpretationAsync(
        Guid workspaceId,
        Guid runId,
        AnalysisFindingStatus status,
        string? academicInterpretation,
        CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await db.ResearchAnalysisRuns
            .FirstOrDefaultAsync(x => x.Id == runId && x.WorkspaceId == workspaceId && x.ResearcherId == researcherId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Saved analysis run not found or unauthorized.");

        if (status == AnalysisFindingStatus.ApprovedFinding && QuestionnaireWorkflowRecords.IsAggregate(entity.ParametersJson))
            throw new InvalidOperationException("Review and approve individual selected findings in the consolidated workflow; saving a complete analysis does not approve every item.");

        entity.Status = status;
        entity.AcademicInterpretation = academicInterpretation;
        entity.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var q = await db.ResearchQuestionnaires.AsNoTracking().FirstOrDefaultAsync(x => x.Id == entity.QuestionnaireId, cancellationToken).ConfigureAwait(false);
        return MapSavedRun(entity, q?.Title ?? "Questionnaire", q?.DatasetRevision ?? entity.DatasetRevisionAtRun);
    }

    public async Task DeleteSavedRunAsync(Guid workspaceId, Guid runId, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await db.ResearchAnalysisRuns
            .FirstOrDefaultAsync(x => x.Id == runId && x.WorkspaceId == workspaceId && x.ResearcherId == researcherId, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null) return;

        db.ResearchAnalysisRuns.Remove(entity);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    // ==================== QUALITATIVE OPEN-ENDED CODING ====================

    public async Task<IReadOnlyList<QualitativeResponseItemDto>> GetOpenEndedResponsesAsync(
        Guid workspaceId,
        Guid questionnaireId,
        Guid questionId,
        string? searchQuery = null,
        CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var q = await LoadQuestionnaireAsync(db, workspaceId, researcherId, questionnaireId, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Questionnaire not found or unauthorized.");

        var list = new List<QualitativeResponseItemDto>();
        foreach (var r in q.Respondents.Where(r => QuestionnaireClassification.Eligible(q, r, false)).OrderBy(x => x.RespondentCode))
        {
            var val = r.Values.FirstOrDefault(v => v.QuestionId == questionId);
            var text = GetEffectiveValue(val);
            if (string.IsNullOrWhiteSpace(text)) continue;
            if (!string.IsNullOrWhiteSpace(searchQuery) && !text.Contains(searchQuery.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            list.Add(new QualitativeResponseItemDto(r.Id, r.RespondentCode, text, r.SubmittedTimestampUtc));
        }
        return list;
    }

    public async Task<IReadOnlyList<QualitativeThemeCodeDto>> ListQualitativeThemesAsync(
        Guid workspaceId,
        Guid questionnaireId,
        Guid? questionId = null,
        CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var query = db.QualitativeThemeCodes.AsNoTracking()
            .Where(x => x.WorkspaceId == workspaceId && x.ResearcherId == researcherId && x.QuestionnaireId == questionnaireId);
        if (questionId.HasValue) query = query.Where(x => x.QuestionId == questionId.Value);

        var items = await query.OrderByDescending(x => x.UpdatedUtc).ToListAsync(cancellationToken).ConfigureAwait(false);
        return items.Select(MapTheme).ToList();
    }

    public async Task<QualitativeThemeCodeDto> SaveQualitativeThemeAsync(SaveQualitativeThemeRequest request, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedWorkspaceAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(request.ThemeName))
            throw new InvalidOperationException("Theme name is required.");

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var questionnaire = await LoadQuestionnaireAsync(db, request.WorkspaceId, researcherId, request.QuestionnaireId, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Questionnaire not found in the active workspace.");
        if (!questionnaire.Questions.Any(q => q.Id == request.QuestionId && QuestionnaireQuestionTypes.AnalysisType(q.QuestionType) == QuestionnaireQuestionType.OpenEndedText && QuestionnaireClassification.IsAnalytical(q)))
            throw new InvalidOperationException("Themes require an eligible written-response field in this questionnaire.");
        var supporting = questionnaire.Respondents.Where(r => request.SupportingRespondentIds.Contains(r.Id)
            && QuestionnaireClassification.Eligible(questionnaire, r, false)).ToArray();
        if (supporting.Length != request.SupportingRespondentIds.Distinct().Count()) throw new UnauthorizedAccessException("Supporting responses must belong to this eligible dataset.");
        var actualText = supporting.Select(r => GetEffectiveValue(r.Values.FirstOrDefault(v => v.QuestionId == request.QuestionId))).Where(t => !string.IsNullOrWhiteSpace(t)).ToArray();
        if (request.SupportingQuotes.Any(quote => string.IsNullOrWhiteSpace(quote) || !actualText.Any(text => text!.Contains(quote, StringComparison.Ordinal))))
            throw new InvalidOperationException("Each supporting quotation must occur verbatim in a selected response. Fabricated quotations cannot be saved.");
        var entity = new QualitativeThemeCode
        {
            Id = Guid.NewGuid(),
            WorkspaceId = request.WorkspaceId,
            ResearcherId = researcherId,
            QuestionnaireId = request.QuestionnaireId,
            QuestionId = request.QuestionId,
            ThemeName = request.ThemeName.Trim(),
            Description = request.Description?.Trim(),
            IsAiSuggested = request.IsAiSuggested,
            IsApproved = request.IsApproved,
            SupportingRespondentIdsJson = JsonSerializer.Serialize(request.SupportingRespondentIds, JsonOpts),
            SupportingQuotesJson = JsonSerializer.Serialize(request.SupportingQuotes, JsonOpts),
            LinkedObjectiveIdsJson = JsonSerializer.Serialize(request.LinkedObjectiveIds ?? [], JsonOpts),
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        };
        db.QualitativeThemeCodes.Add(entity);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return MapTheme(entity);
    }

    public async Task<QualitativeThemeCodeDto> SetQualitativeThemeApprovalAsync(Guid workspaceId, Guid themeId, bool isApproved, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await db.QualitativeThemeCodes
            .FirstOrDefaultAsync(x => x.Id == themeId && x.WorkspaceId == workspaceId && x.ResearcherId == researcherId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Qualitative theme not found.");

        entity.IsApproved = isApproved;
        entity.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return MapTheme(entity);
    }

    public async Task DeleteQualitativeThemeAsync(Guid workspaceId, Guid themeId, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await db.QualitativeThemeCodes
            .FirstOrDefaultAsync(x => x.Id == themeId && x.WorkspaceId == workspaceId && x.ResearcherId == researcherId, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null) return;
        db.QualitativeThemeCodes.Remove(entity);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    // ==================== ANALYSIS IMPLEMENTATIONS ====================

    private StatisticalAnalysisResultDto RunDescriptiveSummary(
        ResearchQuestionnaire q,
        List<QuestionnaireQuestion> selectedQs,
        List<QuestionnaireRespondent> respondents,
        int excludedCount,
        DateTime utcNow)
    {
        if (selectedQs.Count > 1)
            return CombineItemResults(q, selectedQs.Select(item => RunDescriptiveSummary(q, [item], respondents, excludedCount, utcNow) with { QuestionIds = [item.Id] }).ToArray(), AnalysisMethodKind.DescriptiveSummary, utcNow);
        var first = selectedQs[0];
        // The guided whole-questionnaire path calls this shared routine directly, so the
        // structured-type boundary must also live here rather than only in RunAnalysisAsync.
        if (QuestionnaireQuestionTypes.AnalysisType(first.QuestionType) is null)
            return FailResult(q, AnalysisMethodKind.DescriptiveSummary, excludedCount, utcNow,
                "Ranking and grid structures are retained, but the installed scalar calculators do not support their analysis.");
        respondents = FilterApplicableRespondents(respondents, [first.Id], ref excludedCount);
        if (respondents.Count == 0) return NoApplicableResult(q, AnalysisMethodKind.DescriptiveSummary, excludedCount, utcNow);
        if (ClassifyVariable(first, respondents).InvalidCount > 0)
            return FailResult(q, AnalysisMethodKind.DescriptiveSummary, excludedCount, utcNow, "This item contains invalid response values. Review its cells before analysis.");
        if (QuestionnaireQuestionTypes.AnalysisType(first.QuestionType) == QuestionnaireQuestionType.OpenEndedText)
            return RunWrittenResponseSummary(q, first, respondents, excludedCount, utcNow);
        if (QuestionnaireQuestionTypes.AnalysisType(first.QuestionType) == QuestionnaireQuestionType.LikertScale)
            return RunFrequencyDistribution(q, first, respondents, excludedCount, utcNow);
        var cls = ClassifyVariable(first, respondents);

        // Enforce measurement-level discipline: nominal/PII variables route to frequency tables (never arbitrary means!)
        if (cls.IsPotentialPiiOrIdentifier)
        {
            return FailResult(q, AnalysisMethodKind.DescriptiveSummary, excludedCount, utcNow,
                $"\"{first.QuestionText}\" appears to be an identifier or personal information field (e.g. phone/email/ID) and must not be analysed as a numerical measurement.");
        }

        if (cls.MeasurementLevel == VariableMeasurementLevel.MultipleResponse)
        {
            return RunMultipleResponse(q, first, respondents, excludedCount, utcNow);
        }

        if (!cls.IsEligibleForNumericStats)
        {
            return RunFrequencyDistribution(q, first, respondents, excludedCount, utcNow);
        }

        var nums = ExtractNumericValues(first, respondents, out var missingCount);
        if (nums.Count == 0)
            return FailResult(q, AnalysisMethodKind.DescriptiveSummary, excludedCount, utcNow, $"No valid numerical values found for \"{first.QuestionText}\".");

        var summary = StatisticalMathEngine.ComputeNumericSummary(nums);
        var table = new StatisticalTableDto(
            $"Descriptive Statistics — {first.VariableCode}: {first.QuestionText}",
            ["Metric", "Value"],
            [
                ["Valid N", summary.ValidCount.ToString(CultureInfo.InvariantCulture)],
                ["Missing", missingCount.ToString(CultureInfo.InvariantCulture)],
                ["Mean", summary.Mean.ToString("F2", CultureInfo.InvariantCulture)],
                ["Median", summary.Median.ToString("F2", CultureInfo.InvariantCulture)],
                ["Mode", summary.Mode.ToString("F2", CultureInfo.InvariantCulture)],
                ["Std. Deviation (s)", summary.StandardDeviation.ToString("F2", CultureInfo.InvariantCulture)],
                ["Variance (s²)", summary.Variance.ToString("F2", CultureInfo.InvariantCulture)],
                ["Minimum", summary.Min.ToString("F2", CultureInfo.InvariantCulture)],
                ["Maximum", summary.Max.ToString("F2", CultureInfo.InvariantCulture)],
                ["Range", summary.Range.ToString("F2", CultureInfo.InvariantCulture)],
                ["Q1 (25th) / Q3 (75th)", $"{summary.Q1:F2} / {summary.Q3:F2}"],
                ["Interquartile Range (IQR)", summary.Iqr.ToString("F2", CultureInfo.InvariantCulture)]
            ],
            $"Computed deterministically from {q.Title} (Rev {q.DatasetRevision}).");

        // Build histogram / frequency bins for visualization
        var freqResult = BuildFrequencySeries(first, respondents, out _);
        var chartType = cls.MeasurementLevel == VariableMeasurementLevel.LikertScale
            ? StatisticalChartType.DivergingLikert
            : StatisticalChartType.Histogram;

        var notes = new List<string>();
        if (cls.MeasurementLevel == VariableMeasurementLevel.LikertScale)
            notes.Add("Likert-scale responses are ordinal; report both Median/IQR and Mean/SD with appropriate methodological caution.");
        if (summary.ValidCount < 30)
            notes.Add($"Sample size (n = {summary.ValidCount}) is below 30; interpret parametric summaries cautiously.");

        return new StatisticalAnalysisResultDto(
            true, q.WorkspaceId, q.Id, q.Title, q.DatasetRevision,
            AnalysisMethodKind.DescriptiveSummary, "Descriptive Statistics",
            $"{first.VariableCode}: {first.QuestionText}",
            respondents.Count, summary.ValidCount, missingCount, excludedCount,
            "Mean (SD)", summary.Mean, null, null, null, null, null,
            [table], notes, [],
            chartType,
            [chartType, StatisticalChartType.VerticalBar, StatisticalChartType.BoxPlot, StatisticalChartType.HorizontalBar],
            [freqResult], null,
            $"{q.Title} · Rev {q.DatasetRevision} · {q.SourceType}", utcNow);
    }

    private StatisticalAnalysisResultDto RunFrequencyDistribution(
        ResearchQuestionnaire q,
        QuestionnaireQuestion question,
        List<QuestionnaireRespondent> respondents,
        int excludedCount,
        DateTime utcNow)
    {
        respondents = FilterApplicableRespondents(respondents, [question.Id], ref excludedCount);
        if (respondents.Count == 0) return NoApplicableResult(q, AnalysisMethodKind.FrequencyDistribution, excludedCount, utcNow);
        var cls = ClassifyVariable(question, respondents);
        if (cls.InvalidCount > 0) return FailResult(q, AnalysisMethodKind.FrequencyDistribution, excludedCount, utcNow, "This item contains invalid response values. Review its cells before analysis.");
        if (cls.IsPotentialPiiOrIdentifier)
        {
            return FailResult(q, AnalysisMethodKind.FrequencyDistribution, excludedCount, utcNow,
                $"\"{question.QuestionText}\" appears to be a personal-information or identifier field and is excluded from aggregate frequency reporting.");
        }

        var series = BuildFrequencySeries(question, respondents, out var missingCount);
        var validTotal = (int)series.Values.Sum();
        var isOrdered = cls.MeasurementLevel is VariableMeasurementLevel.Ordinal or VariableMeasurementLevel.LikertScale;

        var rows = new List<IReadOnlyList<string>>();
        double cumPct = 0;
        for (var i = 0; i < series.Categories.Count; i++)
        {
            var count = (int)series.Values[i];
            var totalPct = respondents.Count > 0 ? 100.0 * count / respondents.Count : 0;
            var validPct = validTotal > 0 ? 100.0 * count / validTotal : 0;
            cumPct += validPct;
            rows.Add(isOrdered
                ? [series.Categories[i], count.ToString(CultureInfo.InvariantCulture), $"{totalPct:F1}%", $"{validPct:F1}%", $"{cumPct:F1}%"]
                : [series.Categories[i], count.ToString(CultureInfo.InvariantCulture), $"{totalPct:F1}%", $"{validPct:F1}%"]);
        }

        var headers = isOrdered
            ? new[] { "Category", "Frequency", "% of Total", "Valid %", "Cumulative %" }
            : new[] { "Category", "Frequency", "% of Total", "Valid %" };

        var modeCat = series.Categories.Count > 0
            ? series.Categories[Array.IndexOf(series.Values.ToArray(), series.Values.Max())]
            : "N/A";

        var table = new StatisticalTableDto(
            $"Frequency Distribution — {question.VariableCode}: {question.QuestionText}",
            headers, rows,
            $"Valid N = {validTotal}, Missing = {missingCount}, Mode = \"{modeCat}\".");

        var recChart = isOrdered
            ? (cls.MeasurementLevel == VariableMeasurementLevel.LikertScale ? StatisticalChartType.DivergingLikert : StatisticalChartType.VerticalBar)
            : (series.Categories.Any(label => label.Length > 24) ? StatisticalChartType.HorizontalBar : StatisticalChartType.VerticalBar);
        var tables = new List<StatisticalTableDto> { table };
        if (QuestionnaireQuestionTypes.AnalysisType(question.QuestionType) == QuestionnaireQuestionType.LikertScale)
        {
            var values = ExtractNumericValues(question, respondents, out _);
            if (values.Count > 0)
            {
                var summary = StatisticalMathEngine.ComputeNumericSummary(values);
                tables.Add(new("Ordinal response summary", ["Metric", "Value"],
                    [["Median", summary.Median.ToString("F2", CultureInfo.InvariantCulture)], ["Mode", modeCat]],
                    "Individual Likert items are ordinal. These items are not automatically combined into a measurement construct."));
            }
        }

        return new StatisticalAnalysisResultDto(
            true, q.WorkspaceId, q.Id, q.Title, q.DatasetRevision,
            AnalysisMethodKind.FrequencyDistribution, "Frequency Distribution",
            $"{question.VariableCode}: {question.QuestionText}",
            respondents.Count, validTotal, missingCount, excludedCount,
            "Mode Frequency", series.Values.Count > 0 ? series.Values.Max() : 0, null, null, null, null, null,
            tables,
            ["Means and standard deviations are intentionally omitted for nominal categorical variables."],
            [],
            recChart,
            [StatisticalChartType.VerticalBar, StatisticalChartType.HorizontalBar, StatisticalChartType.Pie, StatisticalChartType.Doughnut, StatisticalChartType.DivergingLikert],
            [series], null,
            $"{q.Title} · Rev {q.DatasetRevision} · {q.SourceType}", utcNow);
    }

    private StatisticalAnalysisResultDto RunMultipleResponse(
        ResearchQuestionnaire q,
        QuestionnaireQuestion question,
        List<QuestionnaireRespondent> respondents,
        int excludedCount,
        DateTime utcNow)
    {
        respondents = FilterApplicableRespondents(respondents, [question.Id], ref excludedCount);
        if (respondents.Count == 0) return NoApplicableResult(q, AnalysisMethodKind.MultipleResponseSummary, excludedCount, utcNow);
        if (QuestionnaireQuestionTypes.AnalysisType(question.QuestionType) != QuestionnaireQuestionType.MultipleChoice || ClassifyVariable(question, respondents).InvalidCount > 0)
            return FailResult(q, AnalysisMethodKind.MultipleResponseSummary, excludedCount, utcNow, "Select a multiple-response item with valid configured response options.");
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var validRespondents = 0;
        var totalSelections = 0;

        foreach (var r in respondents)
        {
            var raw = GetEffectiveValue(r.Values.FirstOrDefault(v => v.QuestionId == question.Id));
            var tokens = SplitMultipleResponseTokens(raw);
            if (tokens.Count == 0) continue;
            validRespondents++;
            foreach (var t in tokens.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                counts[t] = counts.GetValueOrDefault(t) + 1;
                totalSelections++;
            }
        }

        var missing = respondents.Count - validRespondents;
        var ordered = counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).ToList();
        var rows = ordered.Select(kv => (IReadOnlyList<string>)
        [
            kv.Key,
            kv.Value.ToString(CultureInfo.InvariantCulture),
            validRespondents > 0 ? $"{100.0 * kv.Value / validRespondents:F1}%" : "0.0%",
            totalSelections > 0 ? $"{100.0 * kv.Value / totalSelections:F1}%" : "0.0%"
        ]).ToList();

        var table = new StatisticalTableDto(
            $"Multiple-Response Analysis — {question.VariableCode}: {question.QuestionText}",
            ["Selected Option", "Count", "% of Respondents", "% of Selections"],
            rows,
            $"Valid Respondents = {validRespondents}, Total Selections = {totalSelections}. Note: % of Respondents may exceed 100% because respondents can choose multiple options.");

        var series = new ChartDataSeriesDto(
            question.VariableCode,
            ordered.Select(x => x.Key).ToList(),
            ordered.Select(x => (double)x.Value).ToList(),
            ordered.Select(x => validRespondents > 0 ? 100.0 * x.Value / validRespondents : 0).ToList());

        return new StatisticalAnalysisResultDto(
            true, q.WorkspaceId, q.Id, q.Title, q.DatasetRevision,
            AnalysisMethodKind.MultipleResponseSummary, "Multiple-Response Summary",
            $"{question.VariableCode}: {question.QuestionText}",
            respondents.Count, validRespondents, missing, excludedCount,
            "Total Selections", totalSelections, null, null, null, null, null,
            [table],
            ["Multiple-response questions are summarized using both % of Respondents and % of Total Selections rather than assuming mutually exclusive categories."],
            [],
            StatisticalChartType.HorizontalBar,
            [StatisticalChartType.HorizontalBar, StatisticalChartType.VerticalBar],
            [series], null,
            $"{q.Title} · Rev {q.DatasetRevision} · {q.SourceType}", utcNow);
    }

    private StatisticalAnalysisResultDto RunCrossTab(
        ResearchQuestionnaire q,
        QuestionnaireQuestion rowQ,
        QuestionnaireQuestion? colQ,
        AnalysisMethodKind method,
        List<QuestionnaireRespondent> respondents,
        int excludedCount,
        DateTime utcNow)
    {
        if (colQ is null || colQ.Id == rowQ.Id)
            return FailResult(q, method, excludedCount, utcNow, "Select two distinct categorical variables for cross-tabulation / chi-square analysis.");

        var pairs = new List<(string R, string C)>();
        foreach (var r in respondents)
        {
            var rv = GetEffectiveValue(r.Values.FirstOrDefault(v => v.QuestionId == rowQ.Id));
            var cv = GetEffectiveValue(r.Values.FirstOrDefault(v => v.QuestionId == colQ.Id));
            if (string.IsNullOrWhiteSpace(rv) || string.IsNullOrWhiteSpace(cv)) continue;
            pairs.Add((rv.Trim(), cv.Trim()));
        }

        var rowCats = pairs.Select(p => p.R).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
        var colCats = pairs.Select(p => p.C).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
        if (rowCats.Count < 2 || colCats.Count < 2)
            return FailResult(q, method, excludedCount, utcNow, "Both selected variables must have at least 2 distinct categories with valid responses.");

        var obs = new int[rowCats.Count, colCats.Count];
        foreach (var (rVal, cVal) in pairs)
        {
            var ri = rowCats.FindIndex(x => x.Equals(rVal, StringComparison.OrdinalIgnoreCase));
            var ci = colCats.FindIndex(x => x.Equals(cVal, StringComparison.OrdinalIgnoreCase));
            obs[ri, ci]++;
        }

        var (chiSq, df, pVal, cramersV, lowExp, fisherP) = StatisticalMathEngine.ChiSquareContingency(obs);
        var headers = new List<string> { rowQ.VariableCode };
        headers.AddRange(colCats);
        headers.Add("Row Total");

        var rows = new List<IReadOnlyList<string>>();
        var matrixVals = new double[rowCats.Count][];
        double maxCell = 1;
        for (var r = 0; r < rowCats.Count; r++)
        {
            var row = new List<string> { rowCats[r] };
            matrixVals[r] = new double[colCats.Count];
            var rSum = 0;
            for (var c = 0; c < colCats.Count; c++)
            {
                row.Add(obs[r, c].ToString(CultureInfo.InvariantCulture));
                matrixVals[r][c] = obs[r, c];
                rSum += obs[r, c];
                if (obs[r, c] > maxCell) maxCell = obs[r, c];
            }
            row.Add(rSum.ToString(CultureInfo.InvariantCulture));
            rows.Add(row);
        }

        var effectiveP = method == AnalysisMethodKind.FisherExactTest && fisherP.HasValue ? fisherP.Value : pVal;
        var notes = new List<string>();
        var alts = new List<string>();
        if (lowExp > 0)
        {
            notes.Add($"{lowExp} cell(s) have expected count < 5, which violates the standard asymptotic chi-square assumption.");
            if (fisherP.HasValue)
                notes.Add($"Exact 2×2 Fisher's exact test two-tailed p = {fisherP.Value:F4}.");
            else
                alts.Add("Consider collapsing sparse categories or collecting additional observations.");
        }

        var table = new StatisticalTableDto(
            $"Cross-Tabulation: {rowQ.VariableCode} × {colQ.VariableCode}",
            headers, rows,
            $"χ²({df}) = {chiSq:F3}, p = {effectiveP:F4}, Cramér's V = {cramersV:F3} (Valid N = {pairs.Count}).");

        var groupedSeries = colCats.Select((cc, ci) => new ChartDataSeriesDto(
            cc, rowCats, Enumerable.Range(0, rowCats.Count).Select(ri => (double)obs[ri, ci]).ToList())).ToList();

        return new StatisticalAnalysisResultDto(
            true, q.WorkspaceId, q.Id, q.Title, q.DatasetRevision,
            method, method == AnalysisMethodKind.FisherExactTest ? "Fisher's Exact Test & Cross-Tabulation" : "Cross-Tabulation & Chi-Square Test",
            $"{rowQ.VariableCode} × {colQ.VariableCode}",
            respondents.Count, pairs.Count, respondents.Count - pairs.Count, excludedCount,
            "Chi-Square (χ²)", chiSq, df, effectiveP, cramersV, "Cramér's V", null,
            [table], notes, alts,
            StatisticalChartType.CrossTabHeatmap,
            [StatisticalChartType.CrossTabHeatmap, StatisticalChartType.GroupedBar, StatisticalChartType.StackedBar],
            groupedSeries,
            new ChartMatrixDataDto(rowCats, colCats, matrixVals, 0, maxCell, "F0"),
            $"{q.Title} · Rev {q.DatasetRevision} · {q.SourceType}", utcNow);
    }

    private StatisticalAnalysisResultDto RunCorrelation(
        ResearchQuestionnaire q,
        QuestionnaireQuestion xQ,
        QuestionnaireQuestion? yQ,
        AnalysisMethodKind method,
        List<QuestionnaireRespondent> respondents,
        int excludedCount,
        DateTime utcNow)
    {
        if (yQ is null || yQ.Id == xQ.Id)
            return FailResult(q, method, excludedCount, utcNow, "Select two distinct numerical or Likert variables for correlation analysis.");

        var xCls = ClassifyVariable(xQ, respondents);
        var yCls = ClassifyVariable(yQ, respondents);
        if (!xCls.IsEligibleForNumericStats || !yCls.IsEligibleForNumericStats)
            return FailResult(q, method, excludedCount, utcNow, "Correlation requires numerical or ordinal/Likert variables. Use Cross-Tabulation / Chi-Square for nominal categories.");

        var xs = new List<double>();
        var ys = new List<double>();
        foreach (var r in respondents)
        {
            if (TryExtractNumeric(xQ, r, out var xv) && TryExtractNumeric(yQ, r, out var yv))
            {
                xs.Add(xv);
                ys.Add(yv);
            }
        }

        double stat, tStat, pVal;
        int df;
        string? ciText = null;
        if (method == AnalysisMethodKind.PearsonCorrelation)
        {
            var res = StatisticalMathEngine.PearsonCorrelation(xs, ys);
            stat = res.R; tStat = res.TStat; df = res.Df; pVal = res.PValue;
            ciText = $"95% CI [{res.CiLow:F3}, {res.CiHigh:F3}]";
        }
        else
        {
            var res = StatisticalMathEngine.SpearmanCorrelation(xs, ys);
            stat = res.Rho; tStat = res.TStat; df = res.Df; pVal = res.PValue;
        }

        var notes = new List<string> { "Correlation measures linear/monotonic association and does NOT establish causation." };
        if (xs.Count < 15) notes.Add($"Small paired sample (n = {xs.Count}); confidence intervals are wide.");

        var table = new StatisticalTableDto(
            $"{(method == AnalysisMethodKind.PearsonCorrelation ? "Pearson" : "Spearman")} Correlation: {xQ.VariableCode} vs {yQ.VariableCode}",
            ["Metric", "Value"],
            [
                ["Valid Pairs (n)", xs.Count.ToString(CultureInfo.InvariantCulture)],
                [method == AnalysisMethodKind.PearsonCorrelation ? "Pearson r" : "Spearman ρ", stat.ToString("F4", CultureInfo.InvariantCulture)],
                ["t-statistic", tStat.ToString("F3", CultureInfo.InvariantCulture)],
                ["df", df.ToString(CultureInfo.InvariantCulture)],
                ["Two-tailed p-value", pVal.ToString("F4", CultureInfo.InvariantCulture)],
                ["Shared Variance (r²)", (stat * stat).ToString("F4", CultureInfo.InvariantCulture)]
            ],
            ciText);

        var scatter = new ChartDataSeriesDto($"{xQ.VariableCode} vs {yQ.VariableCode}",
            xs.Select(v => v.ToString("G4", CultureInfo.InvariantCulture)).ToList(), xs, ys);
        var corrMatrix = new ChartMatrixDataDto(
            [xQ.VariableCode, yQ.VariableCode], [xQ.VariableCode, yQ.VariableCode],
            [[1.0, stat], [stat, 1.0]], -1.0, 1.0, "F2");

        return new StatisticalAnalysisResultDto(
            true, q.WorkspaceId, q.Id, q.Title, q.DatasetRevision,
            method, method == AnalysisMethodKind.PearsonCorrelation ? "Pearson Correlation" : "Spearman Rank Correlation",
            $"{xQ.VariableCode} vs {yQ.VariableCode}",
            respondents.Count, xs.Count, respondents.Count - xs.Count, excludedCount,
            method == AnalysisMethodKind.PearsonCorrelation ? "Pearson r" : "Spearman ρ",
            stat, df, pVal, stat * stat, "r²", ciText,
            [table], notes, [],
            StatisticalChartType.ScatterPlot,
            [StatisticalChartType.ScatterPlot, StatisticalChartType.CorrelationHeatmap],
            [scatter], corrMatrix,
            $"{q.Title} · Rev {q.DatasetRevision} · {q.SourceType}", utcNow);
    }

    private StatisticalAnalysisResultDto RunTwoGroupComparison(
        ResearchQuestionnaire q,
        QuestionnaireQuestion outcomeQ,
        QuestionnaireQuestion? groupQ,
        AnalysisMethodKind method,
        List<QuestionnaireRespondent> respondents,
        int excludedCount,
        DateTime utcNow)
    {
        if (groupQ is null || groupQ.Id == outcomeQ.Id)
            return FailResult(q, method, excludedCount, utcNow, "Select a numerical/Likert outcome variable and a distinct 2-group categorical variable.");

        var groups = GroupNumericByCategory(outcomeQ, groupQ, respondents, out var validCount);
        if (groups.Count != 2)
            return FailResult(q, method, excludedCount, utcNow,
                $"Two-group comparison requires exactly 2 non-empty groups (found {groups.Count}). Use One-Way ANOVA or Kruskal-Wallis H for 3+ groups.");

        var g1 = groups[0];
        var g2 = groups[1];
        var s1 = StatisticalMathEngine.ComputeNumericSummary(g1.Values);
        var s2 = StatisticalMathEngine.ComputeNumericSummary(g2.Values);

        if (method == AnalysisMethodKind.IndependentTTest)
        {
            var res = StatisticalMathEngine.WelchIndependentTTest(g1.Values, g2.Values);
            var table = new StatisticalTableDto(
                $"Independent-Samples Welch's t-Test: {outcomeQ.VariableCode} by {groupQ.VariableCode}",
                ["Group", "n", "Mean", "SD", "Median", "IQR"],
                [
                    [g1.Label, g1.Values.Count.ToString(CultureInfo.InvariantCulture), $"{s1.Mean:F2}", $"{s1.StandardDeviation:F2}", $"{s1.Median:F2}", $"{s1.Iqr:F2}"],
                    [g2.Label, g2.Values.Count.ToString(CultureInfo.InvariantCulture), $"{s2.Mean:F2}", $"{s2.StandardDeviation:F2}", $"{s2.Median:F2}", $"{s2.Iqr:F2}"]
                ],
                $"t({res.Df:F1}) = {res.TStat:F3}, p = {res.PValue:F4}, Cohen's d = {res.CohensD:F3}, 95% CI [{res.CiLow:F2}, {res.CiHigh:F2}].");

            var series = new ChartDataSeriesDto(outcomeQ.VariableCode, [g1.Label, g2.Label], [s1.Mean, s2.Mean], [s1.StandardDeviation, s2.StandardDeviation]);
            return new StatisticalAnalysisResultDto(
                true, q.WorkspaceId, q.Id, q.Title, q.DatasetRevision,
                method, "Independent-Samples t-Test (Welch)", $"{outcomeQ.VariableCode} by {groupQ.VariableCode}",
                respondents.Count, validCount, respondents.Count - validCount, excludedCount,
                "Welch's t", res.TStat, res.Df, res.PValue, res.CohensD, "Cohen's d", $"95% CI [{res.CiLow:F2}, {res.CiHigh:F2}]",
                [table],
                ["Welch's t-test does not assume equal variances. For heavily skewed or small ordinal samples, confirm with Mann-Whitney U."],
                ["Mann-Whitney U test (non-parametric alternative)"],
                StatisticalChartType.GroupedBar,
                [StatisticalChartType.GroupedBar, StatisticalChartType.BoxPlot, StatisticalChartType.VerticalBar],
                [series], null,
                $"{q.Title} · Rev {q.DatasetRevision} · {q.SourceType}", utcNow);
        }
        else
        {
            var res = StatisticalMathEngine.MannWhitneyU(g1.Values, g2.Values);
            var table = new StatisticalTableDto(
                $"Mann-Whitney U Test: {outcomeQ.VariableCode} by {groupQ.VariableCode}",
                ["Group", "n", "Median", "IQR", "Mean"],
                [
                    [g1.Label, g1.Values.Count.ToString(CultureInfo.InvariantCulture), $"{s1.Median:F2}", $"{s1.Iqr:F2}", $"{s1.Mean:F2}"],
                    [g2.Label, g2.Values.Count.ToString(CultureInfo.InvariantCulture), $"{s2.Median:F2}", $"{s2.Iqr:F2}", $"{s2.Mean:F2}"]
                ],
                $"U = {res.UStat:F1}, z = {res.ZStat:F3}, p = {res.PValue:F4}, rank-biserial r = {res.RankBiserialR:F3}.");

            var series = new ChartDataSeriesDto(outcomeQ.VariableCode, [g1.Label, g2.Label], [s1.Median, s2.Median]);
            return new StatisticalAnalysisResultDto(
                true, q.WorkspaceId, q.Id, q.Title, q.DatasetRevision,
                method, "Mann-Whitney U Test", $"{outcomeQ.VariableCode} by {groupQ.VariableCode}",
                respondents.Count, validCount, respondents.Count - validCount, excludedCount,
                "Mann-Whitney U", res.UStat, null, res.PValue, res.RankBiserialR, "Rank-biserial r", null,
                [table],
                ["Non-parametric rank comparison suitable for ordinal/Likert or non-normal distributions."],
                [],
                StatisticalChartType.BoxPlot,
                [StatisticalChartType.BoxPlot, StatisticalChartType.GroupedBar],
                [series], null,
                $"{q.Title} · Rev {q.DatasetRevision} · {q.SourceType}", utcNow);
        }
    }

    private StatisticalAnalysisResultDto RunPairedComparison(
        ResearchQuestionnaire q,
        QuestionnaireQuestion q1,
        QuestionnaireQuestion? q2,
        List<QuestionnaireRespondent> respondents,
        int excludedCount,
        DateTime utcNow)
    {
        if (q2 is null || q2.Id == q1.Id)
            return FailResult(q, AnalysisMethodKind.PairedTTest, excludedCount, utcNow, "Select two paired numerical/Likert variables.");

        var a = new List<double>();
        var b = new List<double>();
        foreach (var r in respondents)
        {
            if (TryExtractNumeric(q1, r, out var v1) && TryExtractNumeric(q2, r, out var v2)) { a.Add(v1); b.Add(v2); }
        }

        var res = StatisticalMathEngine.PairedTTest(a, b);
        var s1 = StatisticalMathEngine.ComputeNumericSummary(a);
        var s2 = StatisticalMathEngine.ComputeNumericSummary(b);
        var table = new StatisticalTableDto(
            $"Paired-Samples t-Test: {q1.VariableCode} vs {q2.VariableCode}",
            ["Measure", "n", "Mean", "SD", "Median"],
            [
                [q1.VariableCode, a.Count.ToString(CultureInfo.InvariantCulture), $"{s1.Mean:F2}", $"{s1.StandardDeviation:F2}", $"{s1.Median:F2}"],
                [q2.VariableCode, b.Count.ToString(CultureInfo.InvariantCulture), $"{s2.Mean:F2}", $"{s2.StandardDeviation:F2}", $"{s2.Median:F2}"]
            ],
            $"Mean diff = {res.MeanDiff:F2}, t({res.Df}) = {res.TStat:F3}, p = {res.PValue:F4}, Cohen's d = {res.CohensD:F3}, 95% CI [{res.CiLow:F2}, {res.CiHigh:F2}].");

        return new StatisticalAnalysisResultDto(
            true, q.WorkspaceId, q.Id, q.Title, q.DatasetRevision,
            AnalysisMethodKind.PairedTTest, "Paired-Samples t-Test", $"{q1.VariableCode} vs {q2.VariableCode}",
            respondents.Count, a.Count, respondents.Count - a.Count, excludedCount,
            "Paired t", res.TStat, res.Df, res.PValue, res.CohensD, "Cohen's d", $"95% CI [{res.CiLow:F2}, {res.CiHigh:F2}]",
            [table], ["Assumes approximately normal distribution of paired differences."], [],
            StatisticalChartType.Line, [StatisticalChartType.Line, StatisticalChartType.VerticalBar],
            [new ChartDataSeriesDto("Paired Means", [q1.VariableCode, q2.VariableCode], [s1.Mean, s2.Mean])], null,
            $"{q.Title} · Rev {q.DatasetRevision} · {q.SourceType}", utcNow);
    }

    private StatisticalAnalysisResultDto RunMultiGroupComparison(
        ResearchQuestionnaire q,
        QuestionnaireQuestion outcomeQ,
        QuestionnaireQuestion? groupQ,
        AnalysisMethodKind method,
        List<QuestionnaireRespondent> respondents,
        int excludedCount,
        DateTime utcNow)
    {
        if (groupQ is null || groupQ.Id == outcomeQ.Id)
            return FailResult(q, method, excludedCount, utcNow, "Select an outcome variable and a categorical grouping variable.");

        var groups = GroupNumericByCategory(outcomeQ, groupQ, respondents, out var validCount);
        if (groups.Count < 2)
            return FailResult(q, method, excludedCount, utcNow, "At least 2 non-empty groups are required.");

        var rows = groups.Select(g =>
        {
            var s = StatisticalMathEngine.ComputeNumericSummary(g.Values);
            return (IReadOnlyList<string>)[g.Label, g.Values.Count.ToString(CultureInfo.InvariantCulture), $"{s.Mean:F2}", $"{s.StandardDeviation:F2}", $"{s.Median:F2}", $"{s.Iqr:F2}"];
        }).ToList();

        if (method == AnalysisMethodKind.OneWayAnova)
        {
            var res = StatisticalMathEngine.OneWayAnova(groups.Select(g => (IReadOnlyList<double>)g.Values).ToList());
            var table = new StatisticalTableDto(
                $"One-Way ANOVA: {outcomeQ.VariableCode} by {groupQ.VariableCode}",
                ["Group", "n", "Mean", "SD", "Median", "IQR"], rows,
                $"F({res.DfBetween}, {res.DfWithin}) = {res.FStat:F3}, p = {res.PValue:F4}, η² = {res.EtaSquared:F3}.");

            return new StatisticalAnalysisResultDto(
                true, q.WorkspaceId, q.Id, q.Title, q.DatasetRevision,
                method, "One-Way ANOVA", $"{outcomeQ.VariableCode} by {groupQ.VariableCode}",
                respondents.Count, validCount, respondents.Count - validCount, excludedCount,
                "F-statistic", res.FStat, res.DfBetween, res.PValue, res.EtaSquared, "Eta-squared (η²)", null,
                [table], ["One-way ANOVA assumes independent groups, approximate normality, and homogeneity of variance."],
                ["Kruskal-Wallis H test (non-parametric alternative)"],
                StatisticalChartType.GroupedBar, [StatisticalChartType.GroupedBar, StatisticalChartType.BoxPlot],
                [new ChartDataSeriesDto(outcomeQ.VariableCode, groups.Select(g => g.Label).ToList(), groups.Select(g => g.Values.Average()).ToList())], null,
                $"{q.Title} · Rev {q.DatasetRevision} · {q.SourceType}", utcNow);
        }
        else
        {
            var res = StatisticalMathEngine.KruskalWallis(groups.Select(g => (IReadOnlyList<double>)g.Values).ToList());
            var table = new StatisticalTableDto(
                $"Kruskal-Wallis H Test: {outcomeQ.VariableCode} by {groupQ.VariableCode}",
                ["Group", "n", "Mean", "SD", "Median", "IQR"], rows,
                $"H({res.Df}) = {res.HStat:F3}, p = {res.PValue:F4}, ε² = {res.EpsilonSquared:F3}.");

            return new StatisticalAnalysisResultDto(
                true, q.WorkspaceId, q.Id, q.Title, q.DatasetRevision,
                method, "Kruskal-Wallis H Test", $"{outcomeQ.VariableCode} by {groupQ.VariableCode}",
                respondents.Count, validCount, respondents.Count - validCount, excludedCount,
                "Kruskal-Wallis H", res.HStat, res.Df, res.PValue, res.EpsilonSquared, "Epsilon-squared (ε²)", null,
                [table], ["Non-parametric multi-group rank comparison."], [],
                StatisticalChartType.BoxPlot, [StatisticalChartType.BoxPlot, StatisticalChartType.GroupedBar],
                [new ChartDataSeriesDto(outcomeQ.VariableCode, groups.Select(g => g.Label).ToList(), groups.Select(g => StatisticalMathEngine.ComputeNumericSummary(g.Values).Median).ToList())], null,
                $"{q.Title} · Rev {q.DatasetRevision} · {q.SourceType}", utcNow);
        }
    }

    private StatisticalAnalysisResultDto RunRegression(
        ResearchQuestionnaire q,
        QuestionnaireQuestion xQ,
        QuestionnaireQuestion? yQ,
        List<QuestionnaireRespondent> respondents,
        int excludedCount,
        DateTime utcNow)
    {
        if (yQ is null || yQ.Id == xQ.Id)
            return FailResult(q, AnalysisMethodKind.LinearRegression, excludedCount, utcNow, "Select a predictor (X) and an outcome (Y) numerical variable.");

        var xs = new List<double>();
        var ys = new List<double>();
        foreach (var r in respondents)
        {
            if (TryExtractNumeric(xQ, r, out var xv) && TryExtractNumeric(yQ, r, out var yv)) { xs.Add(xv); ys.Add(yv); }
        }

        var res = StatisticalMathEngine.SimpleLinearRegression(xs, ys);
        var table = new StatisticalTableDto(
            $"Simple Linear Regression: {yQ.VariableCode} ~ {xQ.VariableCode}",
            ["Parameter", "Estimate"],
            [
                ["Valid Pairs (n)", xs.Count.ToString(CultureInfo.InvariantCulture)],
                ["Intercept (β₀)", res.Intercept.ToString("F4", CultureInfo.InvariantCulture)],
                ["Slope (β₁)", res.Slope.ToString("F4", CultureInfo.InvariantCulture)],
                ["R²", res.RSquared.ToString("F4", CultureInfo.InvariantCulture)],
                ["Adjusted R²", res.AdjRSquared.ToString("F4", CultureInfo.InvariantCulture)],
                ["F-statistic", res.FStat.ToString("F3", CultureInfo.InvariantCulture)],
                ["Slope t-statistic (df)", $"{res.TSlope:F3} ({res.Df})"],
                ["p-value", res.PValue.ToString("F4", CultureInfo.InvariantCulture)],
                ["Residual Std. Error", res.StdError.ToString("F4", CultureInfo.InvariantCulture)]
            ]);

        return new StatisticalAnalysisResultDto(
            true, q.WorkspaceId, q.Id, q.Title, q.DatasetRevision,
            AnalysisMethodKind.LinearRegression, "Simple Linear Regression", $"{yQ.VariableCode} predicted by {xQ.VariableCode}",
            respondents.Count, xs.Count, respondents.Count - xs.Count, excludedCount,
            "R²", res.RSquared, res.Df, res.PValue, res.RSquared, "R²", null,
            [table], ["Regression estimates linear association and does not prove causal effect without experimental control."], [],
            StatisticalChartType.ScatterPlot, [StatisticalChartType.ScatterPlot, StatisticalChartType.Line],
            [new ChartDataSeriesDto($"{yQ.VariableCode} ~ {xQ.VariableCode}", xs.Select(v => v.ToString("G4", CultureInfo.InvariantCulture)).ToList(), xs, ys)], null,
            $"{q.Title} · Rev {q.DatasetRevision} · {q.SourceType}", utcNow);
    }

    private StatisticalAnalysisResultDto RunCronbachAlpha(
        ResearchQuestionnaire q,
        List<QuestionnaireQuestion> items,
        List<QuestionnaireRespondent> respondents,
        int excludedCount,
        DateTime utcNow)
    {
        var eligible = items.Where(i => ClassifyVariable(i, respondents).IsEligibleForNumericStats).ToList();
        if (eligible.Count != items.Count)
            return FailResult(q, AnalysisMethodKind.CronbachAlpha, excludedCount, utcNow, "Every selected construct item must be an eligible numeric or Likert item. Unrelated items are never added automatically.");
        if (eligible.Count < 2)
            return FailResult(q, AnalysisMethodKind.CronbachAlpha, excludedCount, utcNow, "Cronbach's alpha requires at least 2 numeric or Likert-scale items.");

        var matrix = new List<double[]>();
        foreach (var r in respondents)
        {
            var row = new double[eligible.Count];
            var allOk = true;
            for (var j = 0; j < eligible.Count; j++)
            {
                if (!TryExtractNumeric(eligible[j], r, out row[j])) { allOk = false; break; }
            }
            if (allOk) matrix.Add(row);
        }

        var (alpha, k, n, totalVar) = StatisticalMathEngine.CronbachAlpha(matrix);
        var interpretation = alpha >= 0.9 ? "Excellent internal consistency"
            : alpha >= 0.8 ? "Good internal consistency"
            : alpha >= 0.7 ? "Acceptable internal consistency"
            : alpha >= 0.6 ? "Questionable internal consistency"
            : "Poor internal consistency";

        var itemRows = eligible.Select((it, idx) =>
        {
            var s = StatisticalMathEngine.ComputeNumericSummary(matrix.Select(m => m[idx]).ToArray());
            return (IReadOnlyList<string>)[it.VariableCode, it.QuestionText, $"{s.Mean:F2}", $"{s.StandardDeviation:F2}"];
        }).ToList();

        var summaryTable = new StatisticalTableDto(
            $"Cronbach's Alpha Reliability ({k} items)",
            ["Metric", "Value"],
            [
                ["Cronbach's α", alpha.ToString("F4", CultureInfo.InvariantCulture)],
                ["Scale Items (k)", k.ToString(CultureInfo.InvariantCulture)],
                ["Complete Cases (n)", n.ToString(CultureInfo.InvariantCulture)],
                ["Total Scale Variance", totalVar.ToString("F3", CultureInfo.InvariantCulture)],
                ["Conventional Threshold", interpretation]
            ]);

        var itemTable = new StatisticalTableDto("Item-Level Summary", ["Code", "Item", "Mean", "SD"], itemRows);

        return new StatisticalAnalysisResultDto(
            true, q.WorkspaceId, q.Id, q.Title, q.DatasetRevision,
            AnalysisMethodKind.CronbachAlpha, "Reliability Analysis (Cronbach's Alpha)",
            $"{k} multi-item scale variables",
            respondents.Count, n, respondents.Count - n, excludedCount,
            "Cronbach's α", alpha, null, null, alpha, "Internal Consistency (α)", null,
            [summaryTable, itemTable],
            ["Cronbach's alpha assumes items measure a single unidimensional construct and are coded in the same direction (reverse-coded items must be recoded first)."],
            [],
            StatisticalChartType.VerticalBar, [StatisticalChartType.VerticalBar, StatisticalChartType.HorizontalBar],
            [new ChartDataSeriesDto("Item Means", eligible.Select(e => e.VariableCode).ToList(), eligible.Select((_, idx) => matrix.Select(m => m[idx]).Average()).ToList())], null,
            $"{q.Title} · Rev {q.DatasetRevision} · {q.SourceType}", utcNow);
    }

    // ==================== HELPERS ====================

    private static VariableValidationSummaryDto ClassifyVariable(QuestionnaireQuestion q, ICollection<QuestionnaireRespondent> respondents)
    {
        var lower = q.QuestionText.ToLowerInvariant();
        var isPii = !QuestionnaireClassification.IsAnalytical(q);
        var valid = 0;
        var missing = 0;
        var unavailable = 0;
        var numericCount = 0;
        var invalid = 0;
        var distinct = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var r in respondents)
        {
            var cell = r.Values.FirstOrDefault(v => v.QuestionId == q.Id);
            if (cell is not null && cell.Disposition != QuestionnaireResponseDisposition.Applicable) { unavailable++; continue; }
            var val = GetEffectiveValue(cell);
            if (string.IsNullOrWhiteSpace(val)) { missing++; continue; }
            if ((!string.IsNullOrWhiteSpace(cell?.ValidationWarning) && cell?.IsMissing != true)
                || (QuestionnaireQuestionTypes.AnalysisType(q.QuestionType) is QuestionnaireQuestionType.Numeric or QuestionnaireQuestionType.LikertScale && !TryParseLikertOrNumeric(q, val, out _)))
            { invalid++; continue; }
            valid++;
            distinct.Add(val.Trim());
            if (TryParseLikertOrNumeric(q, val, out _)) numericCount++;
        }

        var level = isPii ? VariableMeasurementLevel.IdentifierOrPii
            : QuestionnaireQuestionTypes.AnalysisType(q.QuestionType) switch
            {
                QuestionnaireQuestionType.MultipleChoice => VariableMeasurementLevel.MultipleResponse,
                QuestionnaireQuestionType.LikertScale => VariableMeasurementLevel.LikertScale,
                QuestionnaireQuestionType.Numeric => VariableMeasurementLevel.ContinuousNumeric,
                QuestionnaireQuestionType.Date => VariableMeasurementLevel.DateOrTime,
                QuestionnaireQuestionType.OpenEndedText => VariableMeasurementLevel.OpenEndedText,
                QuestionnaireQuestionType.YesNo => VariableMeasurementLevel.Nominal,
                null => VariableMeasurementLevel.UnsupportedStructure,
                _ => VariableMeasurementLevel.Nominal
            };

        var eligibleNumeric = !isPii &&
                              level is VariableMeasurementLevel.ContinuousNumeric or VariableMeasurementLevel.LikertScale &&
                              numericCount > 0;

        var recs = level switch
        {
            VariableMeasurementLevel.UnsupportedStructure => new[] { "Structure retained; installed scalar analysis unavailable" },
            VariableMeasurementLevel.IdentifierOrPii => new[] { "Excluded (Identifier / PII)" },
            VariableMeasurementLevel.MultipleResponse => new[] { "Multiple-Response Summary" },
            VariableMeasurementLevel.ContinuousNumeric => new[] { "Descriptive Statistics", "Pearson Correlation", "t-Test / ANOVA", "Linear Regression" },
            VariableMeasurementLevel.LikertScale => new[] { "Descriptive Statistics", "Frequency Distribution", "Spearman Correlation", "Mann-Whitney U / Kruskal-Wallis", "Cronbach's Alpha" },
            VariableMeasurementLevel.OpenEndedText => new[] { "Qualitative Thematic Coding" },
            _ => new[] { "Frequency Distribution", "Cross-Tabulation & Chi-Square" }
        };

        var notes = new List<string>();
        if (isPii) notes.Add("Flagged as identifier/PII; excluded from numeric statistics.");
        if (unavailable > 0) notes.Add($"{unavailable} routed or historically non-applicable response(s) are excluded, not counted as ordinary missing values.");
        if (missing > 0) notes.Add($"{missing} missing response(s) (distinct from 0/false).");
        if (invalid > 0) notes.Add($"{invalid} invalid response value(s) require review and are distinct from missing values.");

        var originalCode = QuestionnaireClassification.OriginalCode(q.OriginalColumnHeader ?? q.QuestionText, q.DisplayOrder);
        return new VariableValidationSummaryDto(
            q.Id, originalCode.StartsWith("Field", StringComparison.Ordinal) ? q.VariableCode : originalCode, q.OriginalColumnHeader ?? q.QuestionText, q.SectionTitle, q.QuestionType, level,
            respondents.Count, valid, missing, invalid, distinct.Count, isPii, eligibleNumeric, recs, notes) { NonApplicableCount = unavailable };
    }

    private static ChartDataSeriesDto BuildFrequencySeries(QuestionnaireQuestion q, List<QuestionnaireRespondent> respondents, out int missingCount)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var opt in q.Options.OrderBy(o => o.DisplayOrder)) counts[opt.Label] = 0;

        missingCount = 0;
        foreach (var r in respondents)
        {
            var val = GetEffectiveValue(r.Values.FirstOrDefault(v => v.QuestionId == q.Id));
            if (string.IsNullOrWhiteSpace(val)) { missingCount++; continue; }
            var key = val.Trim();
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }

        var ordered = q.Options.Count > 0
            ? counts.ToList()
            : counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).ToList();

        return new ChartDataSeriesDto(q.VariableCode, ordered.Select(x => x.Key).ToList(), ordered.Select(x => (double)x.Value).ToList());
    }

    private static List<double> ExtractNumericValues(QuestionnaireQuestion q, List<QuestionnaireRespondent> respondents, out int missingCount)
    {
        var list = new List<double>();
        missingCount = 0;
        foreach (var r in respondents)
        {
            if (TryExtractNumeric(q, r, out var d)) list.Add(d);
            else missingCount++;
        }
        return list;
    }

    private static bool TryExtractNumeric(QuestionnaireQuestion q, QuestionnaireRespondent r, out double value)
    {
        var raw = GetEffectiveValue(r.Values.FirstOrDefault(v => v.QuestionId == q.Id));
        return TryParseLikertOrNumeric(q, raw, out value);
    }

    private static bool TryParseLikertOrNumeric(QuestionnaireQuestion q, string? raw, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var trimmed = raw.Trim();
        if (double.TryParse(trimmed, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out value))
            return true;

        if (QuestionnaireQuestionTypes.AnalysisType(q.QuestionType) == QuestionnaireQuestionType.LikertScale && q.Options.Count > 0)
        {
            var match = q.Options.FirstOrDefault(o => o.Label.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                value = match.NumericValue ?? (q.ScaleMin ?? 1) + match.DisplayOrder;
                return true;
            }
        }
        return false;
    }

    private static List<(string Label, List<double> Values)> GroupNumericByCategory(
        QuestionnaireQuestion outcomeQ,
        QuestionnaireQuestion groupQ,
        List<QuestionnaireRespondent> respondents,
        out int validCount)
    {
        var dict = new Dictionary<string, List<double>>(StringComparer.OrdinalIgnoreCase);
        validCount = 0;
        foreach (var r in respondents)
        {
            var grp = GetEffectiveValue(r.Values.FirstOrDefault(v => v.QuestionId == groupQ.Id));
            if (string.IsNullOrWhiteSpace(grp)) continue;
            if (!TryExtractNumeric(outcomeQ, r, out var val)) continue;
            var key = grp.Trim();
            if (!dict.TryGetValue(key, out var list)) { list = []; dict[key] = list; }
            list.Add(val);
            validCount++;
        }
        return dict.OrderBy(kv => kv.Key).Select(kv => (kv.Key, kv.Value)).ToList();
    }

    private static List<string> SplitMultipleResponseTokens(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];
        var trimmed = raw.Trim();
        if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
        {
            try
            {
                var arr = JsonSerializer.Deserialize<string[]>(trimmed);
                if (arr is not null) return arr.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();
            }
            catch { /* fall through */ }
        }
        return trimmed.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    }

    private static string? GetEffectiveValue(QuestionnaireResponseValue? val) =>
        val is null || val.Disposition != QuestionnaireResponseDisposition.Applicable ? null : (!string.IsNullOrWhiteSpace(val.CleanedValue) ? val.CleanedValue : val.RawValue);

    private static QuestionnaireQuestion? ResolveSecondary(
        Dictionary<Guid, QuestionnaireQuestion> byId,
        List<QuestionnaireQuestion> selectedQs,
        Guid? explicitId)
    {
        if (explicitId.HasValue && byId.TryGetValue(explicitId.Value, out var q)) return q;
        return selectedQs.Count > 1 ? selectedQs[1] : null;
    }

    private static StatisticalAnalysisResultDto FailResult(
        ResearchQuestionnaire q, AnalysisMethodKind method, int excludedCount, DateTime utcNow, string error) =>
        new(false, q.WorkspaceId, q.Id, q.Title, q.DatasetRevision, method, method.ToString(),
            q.Title, q.Respondents.Count, 0, q.Respondents.Count, excludedCount,
            null, null, null, null, null, null, null, [], [], [],
            StatisticalChartType.VerticalBar, [StatisticalChartType.VerticalBar], [], null,
            $"{q.Title} · Rev {q.DatasetRevision}", utcNow, error);

    private static SavedAnalysisRunDto MapSavedRun(ResearchAnalysisRun e, string qTitle, int currentRev)
    {
        StatisticalAnalysisResultDto? res = null;
        ChartCustomizationOptions? chart = null;
        IReadOnlyList<Guid> objIds = [];
        IReadOnlyList<Guid> rqIds = [];
        try { res = JsonSerializer.Deserialize<StatisticalAnalysisResultDto>(e.ResultsJson, JsonOpts); } catch { }
        try { chart = JsonSerializer.Deserialize<ChartCustomizationOptions>(e.ChartConfigJson, JsonOpts); } catch { }
        try { objIds = JsonSerializer.Deserialize<List<Guid>>(e.LinkedObjectiveIdsJson, JsonOpts) ?? []; } catch { }
        try { rqIds = JsonSerializer.Deserialize<List<Guid>>(e.LinkedResearchQuestionIdsJson, JsonOpts) ?? []; } catch { }

        return new SavedAnalysisRunDto(
            e.Id, e.WorkspaceId, e.QuestionnaireId, qTitle,
            e.DatasetRevisionAtRun, currentRev, currentRev != e.DatasetRevisionAtRun,
            e.Title, e.Method, e.Status, res, chart, e.AcademicInterpretation,
            objIds, rqIds, e.CreatedUtc, e.UpdatedUtc)
        { IsWholeQuestionnaireAggregate = QuestionnaireWorkflowRecords.IsAggregate(e.ParametersJson) };
    }

    private static QualitativeThemeCodeDto MapTheme(QualitativeThemeCode e)
    {
        var respIds = JsonSerializer.Deserialize<List<Guid>>(e.SupportingRespondentIdsJson, JsonOpts) ?? [];
        var quotes = JsonSerializer.Deserialize<List<string>>(e.SupportingQuotesJson, JsonOpts) ?? [];
        var objIds = JsonSerializer.Deserialize<List<Guid>>(e.LinkedObjectiveIdsJson, JsonOpts) ?? [];
        return new QualitativeThemeCodeDto(e.Id, e.QuestionnaireId, e.QuestionId, e.ThemeName, e.Description,
            e.IsAiSuggested, e.IsApproved, Math.Max(respIds.Count, quotes.Count), quotes, objIds, e.UpdatedUtc);
    }

    private async Task<Guid> EnsureAuthorizedWorkspaceAsync(Guid workspaceId, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        await workspaceService.EnsureAuthorizedOwnerAsync(workspaceId, ct).ConfigureAwait(false);
        return currentUser.ResearcherId.Value;
    }

    internal static async Task<ResearchQuestionnaire?> LoadQuestionnaireAsync(
        ScholarDbContext db, Guid workspaceId, Guid researcherId, Guid questionnaireId, CancellationToken ct)
    {
        var questionnaire = await db.ResearchQuestionnaires.AsNoTracking()
            .Include(q => q.Questions).ThenInclude(qn => qn.Options)
            .Include(q => q.Questions).ThenInclude(qn => qn.Mappings)
            .Include(q => q.Respondents).ThenInclude(r => r.Values)
            .AsSplitQuery()
            .FirstOrDefaultAsync(q => q.Id == questionnaireId && q.WorkspaceId == workspaceId && q.ResearcherId == researcherId, ct).ConfigureAwait(false);
        if (questionnaire is not null)
        {
            var versions = questionnaire.Respondents.Where(r => r.InstrumentRevisionId.HasValue).Select(r => r.InstrumentRevisionId!.Value).Distinct().ToArray();
            if (versions.Length > 0)
                questionnaire.InstrumentRevisions = await db.QuestionnaireInstrumentRevisions.AsNoTracking()
                    .Where(r => r.QuestionnaireId == questionnaireId && r.ResearcherId == researcherId && versions.Contains(r.Id)).ToListAsync(ct).ConfigureAwait(false);
            // This graph is untracked. Derived historical exclusions never rewrite stored answers.
            InstrumentResponseAvailability.ApplyToReadOnlyGraph(questionnaire);
        }
        return questionnaire;
    }
}
