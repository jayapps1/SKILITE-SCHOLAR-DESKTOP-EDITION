using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Analysis;

internal sealed record QuestionnaireWorkflowMetadata(string Kind, string CalculationFingerprint,
    string ReviewFingerprint, Guid GroupId, Guid? QuestionId, Guid? ReusedFromRunId,
    bool IncludedInReport, QuestionnaireDatasetAnalysisDto? Dataset = null,
    bool IncludeSimulated = false, bool ExcludePotentialDuplicates = false, int? CanonicalRevisionAtRun = null,
    string? QuestionTextAtRun = null, string? SectionTitleAtRun = null);

internal static class QuestionnaireWorkflowRecords
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static QuestionnaireWorkflowMetadata? Read(string json)
    {
        try
        {
            var value = JsonSerializer.Deserialize<QuestionnaireWorkflowMetadata>(json, Json);
            return value?.Kind is "WholeQuestionnaireRun" or "WholeQuestionnaireFinding" ? value : null;
        }
        catch (JsonException) { return null; }
    }
    internal static bool IsAggregate(string json) => Read(json)?.Kind == "WholeQuestionnaireRun";
}

/// <summary>
/// Coordinates the existing deterministic calculator and ResearchAnalysisRun store. The aggregate
/// preserves all item outcomes; separate source-bound finding rows permit explicit selective review.
/// Automatic saving never grants academic approval and never creates a competing research context.
/// </summary>
public sealed partial class QuestionnaireWorkflowService(IDbContextFactory<ScholarDbContext> factory,
    ICurrentUserContext user, IQuestionnaireWorkbenchService workbench, IStatisticalAnalysisService statistics,
    TimeProvider clock) : IQuestionnaireWorkflowService
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new();
    private static JsonSerializerOptions Json => QuestionnaireWorkflowRecords.Json;
    private static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, Json))));
    private static Guid Identity(string value) => new(SHA256.HashData(Encoding.UTF8.GetBytes(value))[..16]);
    private Guid Actor()
    {
        if (!user.IsAuthenticated || user.IsLocked || user.ResearcherId is not { } actor) throw new UnauthorizedAccessException("Unlock the owning researcher profile.");
        return actor;
    }
    private void CheckActor(Guid actor) { if (Actor() != actor) throw new UnauthorizedAccessException("The researcher changed during analysis."); }

    private static async Task<ResearchQuestionnaire> LoadAsync(ScholarDbContext db, Guid workspace, Guid questionnaire,
        Guid actor, bool writable, CancellationToken ct)
    {
        var owned = await db.Workspaces.AsNoTracking().SingleOrDefaultAsync(w => w.Id == workspace && w.OwnerResearcherId == actor, ct).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("The workspace is unavailable to this researcher.");
        if (writable && owned.Status != WorkspaceStatus.Active) throw new InvalidOperationException("Restore the workspace before saving analysis.");
        var instrument = await StatisticalAnalysisService.LoadQuestionnaireAsync(db, workspace, actor, questionnaire, ct).ConfigureAwait(false);
        return instrument is { Status: not QuestionnaireStatus.Archived } ? instrument
            : throw new UnauthorizedAccessException("Select an active questionnaire owned by this workspace.");
    }

    /// <summary>Only statistical inputs enter this local hash. Academic mapping edits do not rerun unchanged calculations.</summary>
    private static string CalculationFingerprint(ResearchQuestionnaire q, bool simulation, bool excludeDuplicates) => Hash(new
    {
        Algorithm = "existing-descriptive-pipeline-v1", q.Id, IncludeSimulated = simulation, ExcludeDuplicates = excludeDuplicates,
        Simulation = QuestionnaireClassification.IsSimulated(q),
        Items = q.Questions.OrderBy(i => i.DisplayOrder).ThenBy(i => i.Id).Select(i => new
        {
            i.Id, i.QuestionText, i.VariableCode, i.OriginalColumnHeader, i.SectionTitle, i.QuestionType, i.IsRequired, i.DisplayOrder, i.ScaleMin, i.ScaleMax, i.ScaleMinLabel, i.ScaleMaxLabel,
            Role = QuestionnaireClassification.Role(i), i.IsPotentialPiiField, i.IsUnsupportedExternalType,
            Options = i.Options.OrderBy(o => o.DisplayOrder).Select(o => new { o.Label, o.NumericValue })
        }),
        Records = q.Respondents.OrderBy(r => r.Id).Select(r => new
        {
            r.Id, Eligible = QuestionnaireClassification.Eligible(q, r, excludeDuplicates), r.IsPotentialDuplicate,
            Values = r.Values.OrderBy(v => v.QuestionId).Select(v => new { v.QuestionId, v.RawValue, v.CleanedValue, v.HasUserCleanedOverride, v.IsMissing, v.Disposition })
        })
    });

    private static async Task<string> ReviewFingerprintAsync(ScholarDbContext db, ResearchQuestionnaire q, string calculation, CancellationToken ct)
    {
        var revision = await db.ResearchStarters.AsNoTracking().Where(s => s.WorkspaceId == q.WorkspaceId)
            .Select(s => (int?)s.ContextRevision).SingleOrDefaultAsync(ct).ConfigureAwait(false);
        return Hash(new { q.Id, q.DatasetRevision, q.Title, q.TargetPopulation, q.ResearchPurpose, calculation, revision,
            Relationships = q.Questions.OrderBy(i => i.Id).Select(i => new { i.Id, i.MappingStatus,
                Links = i.Mappings.OrderBy(m => m.Id).Select(m => new { m.ResearchObjectiveId, m.ResearchQuestionId, m.TemplateSectionId }) }) });
    }

    /// <summary>
    /// Revalidates a complete run against the fully loaded local instrument graph. Revision numbers
    /// alone cannot establish freshness for restored/legacy data or changed review relationships.
    /// Raw responses contribute only to local fingerprints and never enter provider summaries.
    /// </summary>
    internal static async Task<bool> IsCurrentAsync(ScholarDbContext db, ResearchQuestionnaire q,
        ResearchAnalysisRun aggregate, CancellationToken ct)
    {
        var metadata = QuestionnaireWorkflowRecords.Read(aggregate.ParametersJson);
        if (metadata is not { Kind: "WholeQuestionnaireRun" } || metadata.GroupId != aggregate.Id || aggregate.QuestionnaireId != q.Id
            || aggregate.WorkspaceId != q.WorkspaceId || aggregate.ResearcherId != q.ResearcherId
            || aggregate.DatasetRevisionAtRun != q.DatasetRevision) return false;
        var calculation = CalculationFingerprint(q, metadata.IncludeSimulated, metadata.ExcludePotentialDuplicates);
        return metadata.CalculationFingerprint == calculation
            && metadata.ReviewFingerprint == await ReviewFingerprintAsync(db, q, calculation, ct).ConfigureAwait(false);
    }

    public async Task<QuestionnaireWorkflowSnapshot> AnalyseEntireQuestionnaireAsync(QuestionnaireWorkflowRequest request,
        IProgress<QuestionnaireAnalysisProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var actor = Actor(); var gate = _gates.GetOrAdd(request.QuestionnaireId, _ => new(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            void Stage(string message) => progress?.Report(new(request.QuestionnaireId, "Questionnaire", 0, 0, message));
            Stage("Checking responses");
            await using var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var q = await LoadAsync(db, request.WorkspaceId, request.QuestionnaireId, actor, true, cancellationToken).ConfigureAwait(false);
            if (QuestionnaireClassification.IsSimulated(q) && !request.IncludeSimulated)
                throw new InvalidOperationException("Simulated responses are excluded. Choose Analyse Simulated Test Data explicitly.");
            if (q.Respondents.Count == 0) throw new InvalidOperationException("Import, synchronise or enter responses before analysis.");
            Stage("Identifying research relationships");
            // Existing deterministic suggestions retain manual approvals; this operation never approves academic links.
            var suggestions = await workbench.SuggestMappingsAsync(request.WorkspaceId, request.QuestionnaireId, cancellationToken).ConfigureAwait(false);
            q = await LoadAsync(db, request.WorkspaceId, request.QuestionnaireId, actor, true, cancellationToken).ConfigureAwait(false);
            var calculation = CalculationFingerprint(q, request.IncludeSimulated, request.ExcludePotentialDuplicates);
            var review = await ReviewFingerprintAsync(db, q, calculation, cancellationToken).ConfigureAwait(false);
            var id = Identity($"whole|{actor:N}|{q.WorkspaceId:N}|{q.Id:N}|{review}");
            var runs = await OwnedRunsAsync(db, q, actor, cancellationToken).ConfigureAwait(false);
            if (runs.FirstOrDefault(r => r.Id == id) is { } current)
                return await SnapshotAsync(db, q, current, runs, actor, true, suggestions, cancellationToken).ConfigureAwait(false);

            Stage("Preparing questionnaire data");
            var prior = runs.FirstOrDefault(r => QuestionnaireWorkflowRecords.Read(r.ParametersJson) is { Kind: "WholeQuestionnaireRun" } meta
                && meta.CalculationFingerprint == calculation);
            QuestionnaireDatasetAnalysisDto dataset;
            if (prior is not null)
            {
                var retained = QuestionnaireWorkflowRecords.Read(prior.ParametersJson)!.Dataset!;
                dataset = retained with { DatasetRevision = q.DatasetRevision, QuestionnaireTitle = q.Title, Population = q.TargetPopulation, Purpose = q.ResearchPurpose,
                    Results = retained.Results.Select(r => r with { DatasetRevision = q.DatasetRevision, QuestionnaireTitle = q.Title,
                        TargetPopulation = q.TargetPopulation, ResearchPurpose = q.ResearchPurpose,
                        ProvenanceSummary = r.ProvenanceSummary + $" | Calculations retained from analysis {prior.Id}; unchanged statistical inputs revalidated at dataset revision {q.DatasetRevision}." }).ToArray() };
            }
            else
            {
                Stage("Calculating results");
                var output = await statistics.AnalyseQuestionnairesAsync(new(request.WorkspaceId, [q.Id],
                    IncludeSimulated: request.IncludeSimulated, ExcludePotentialDuplicates: request.ExcludePotentialDuplicates), progress, cancellationToken).ConfigureAwait(false);
                dataset = output.Questionnaires.SingleOrDefault() ?? throw new InvalidOperationException("No eligible questionnaire dataset is available.");
            }
            Stage("Preparing tables and charts");
            if (dataset.IsSimulated)
                dataset = dataset with { Results = dataset.Results.Select(MarkSimulatedResult).ToArray() };
            if (dataset.Results.Count == 0) throw new InvalidOperationException("No analysable items were found. Review classification in Advanced Research Tools; raw responses are preserved.");
            // Save every outcome, including unsupported items. Only successful valid findings can later be approved.
            var now = clock.GetUtcNow().UtcDateTime;
            var aggregateResult = dataset.Results[0] with { Method = AnalysisMethodKind.DescriptiveSummary, MethodDisplayName = "Entire questionnaire",
                VariableSummaryTitle = q.Title, ItemResults = dataset.Results, QuestionIds = dataset.Results.SelectMany(r => r.QuestionIds).Distinct().ToArray(),
                Tables = [], ChartSeries = [], MatrixData = null, PrimaryStatisticLabel = null, PrimaryStatisticValue = null,
                Succeeded = dataset.Results.Any(r => r.Succeeded), ParametersJson = null };
            var metadata = new QuestionnaireWorkflowMetadata("WholeQuestionnaireRun", calculation, review, id, null, prior?.Id, false, dataset,
                request.IncludeSimulated, request.ExcludePotentialDuplicates,
                await db.ResearchStarters.AsNoTracking().Where(s => s.WorkspaceId == q.WorkspaceId).Select(s => (int?)s.ContextRevision).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false));
            Stage("Saving analysis");
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var latest = await LoadAsync(db, request.WorkspaceId, q.Id, actor, true, cancellationToken).ConfigureAwait(false);
            if (CalculationFingerprint(latest, request.IncludeSimulated, request.ExcludePotentialDuplicates) != calculation
                || await ReviewFingerprintAsync(db, latest, calculation, cancellationToken).ConfigureAwait(false) != review)
                throw new InvalidOperationException("Responses or research context changed during analysis. Previous saved results are preserved; retry against the current dataset.");
            // Deterministic primary keys and one transaction also protect retries across service instances.
            if (await db.ResearchAnalysisRuns.AnyAsync(r => r.Id == id, cancellationToken).ConfigureAwait(false))
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                var existing = await OwnedRunsAsync(db, latest, actor, cancellationToken).ConfigureAwait(false);
                return await SnapshotAsync(db, latest, existing.Single(r => r.Id == id), existing, actor, true, suggestions, cancellationToken).ConfigureAwait(false);
            }
            db.ResearchAnalysisRuns.Add(CreateRun(q, actor, id, "Entire questionnaire — " + q.Title, aggregateResult, metadata, now));
            foreach (var result in dataset.Results)
            {
                var questionId = result.QuestionIds.Single(); var item = q.Questions.Single(i => i.Id == questionId);
                var childId = Identity($"finding|{id:N}|{questionId:N}");
                var child = CreateRun(q, actor, childId, item.QuestionText, result,
                    metadata with { Kind = "WholeQuestionnaireFinding", QuestionId = questionId, IncludedInReport = true, Dataset = null,
                        QuestionTextAtRun = item.QuestionText, SectionTitleAtRun = item.SectionTitle ?? string.Empty }, now);
                child.AcademicInterpretation = Describe(result);
                var links = item.MappingStatus is QuestionnaireMappingStatus.Approved or QuestionnaireMappingStatus.Manual ? item.Mappings : [];
                child.LinkedObjectiveIdsJson = JsonSerializer.Serialize(links.Where(m => m.ResearchObjectiveId.HasValue).Select(m => m.ResearchObjectiveId!.Value).Distinct(), Json);
                child.LinkedResearchQuestionIdsJson = JsonSerializer.Serialize(links.Where(m => m.ResearchQuestionId.HasValue).Select(m => m.ResearchQuestionId!.Value).Distinct(), Json);
                db.ResearchAnalysisRuns.Add(child);
            }
            CheckActor(actor); await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false); CheckActor(actor);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            var saved = await OwnedRunsAsync(db, q, actor, cancellationToken).ConfigureAwait(false);
            Stage("Analysis completed");
            return await SnapshotAsync(db, q, saved.Single(r => r.Id == id), saved, actor, false, suggestions, cancellationToken).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    private static ResearchAnalysisRun CreateRun(ResearchQuestionnaire q, Guid actor, Guid id, string title,
        StatisticalAnalysisResultDto result, QuestionnaireWorkflowMetadata metadata, DateTime now) => new()
    {
        Id = id, WorkspaceId = q.WorkspaceId, ResearcherId = actor, QuestionnaireId = q.Id,
        DatasetRevisionAtRun = q.DatasetRevision, Title = title.Length > ResearchAnalysisRun.MaxTitleLength ? title[..ResearchAnalysisRun.MaxTitleLength] : title,
        Method = result.Method, Status = AnalysisFindingStatus.Completed, ResultsJson = JsonSerializer.Serialize(result, Json),
        ParametersJson = JsonSerializer.Serialize(metadata, Json), SelectedVariablesJson = JsonSerializer.Serialize(result.QuestionIds, Json),
        ChartConfigJson = JsonSerializer.Serialize(new ChartCustomizationOptions(result.RecommendedChartType,
            AcademicCaption: result.IsSimulated ? QuestionnaireWorkflowLabels.SimulationWarning + " " + result.VariableSummaryTitle : null), Json), CreatedUtc = now, UpdatedUtc = now
    };

    private static StatisticalAnalysisResultDto MarkSimulatedResult(StatisticalAnalysisResultDto result) => result with
    {
        IsSimulated = true,
        ProvenanceSummary = result.ProvenanceSummary.Contains(QuestionnaireWorkflowLabels.SimulationWarning, StringComparison.Ordinal)
            ? result.ProvenanceSummary : QuestionnaireWorkflowLabels.SimulationWarning + " | " + result.ProvenanceSummary,
        AssumptionsAndLimitations = result.AssumptionsAndLimitations.Append(QuestionnaireWorkflowLabels.SimulationWarning).Distinct().ToArray(),
        Tables = result.Tables.Select(t => t with { Footnote = t.Footnote?.Contains(QuestionnaireWorkflowLabels.SimulationWarning, StringComparison.Ordinal) == true
            ? t.Footnote : QuestionnaireWorkflowLabels.SimulationWarning + " | " + t.Footnote }).ToArray()
    };

    private static string Describe(StatisticalAnalysisResultDto result)
    {
        if (!result.Succeeded) return result.ErrorMessage ?? "This item requires data or measurement review; no statistic is asserted.";
        var details = string.Join("; ", result.Tables.Take(1).SelectMany(t => t.Rows.Take(8).Select(row => string.Join(", ", t.Headers.Zip(row, (h, v) => h + ": " + v)))));
        return $"{result.ValidCount} valid, {result.MissingCount} missing and {result.ExcludedCount} excluded observations for this item. "
            + details + " Descriptive results do not establish causality, population representativeness, statistical significance or objective achievement."
            + (result.IsSimulated ? " " + QuestionnaireClassification.SimulatedLabel : "");
    }

    private static Task<List<ResearchAnalysisRun>> OwnedRunsAsync(ScholarDbContext db, ResearchQuestionnaire q, Guid actor, CancellationToken ct) =>
        db.ResearchAnalysisRuns.AsNoTracking().Where(r => r.WorkspaceId == q.WorkspaceId && r.QuestionnaireId == q.Id && r.ResearcherId == actor)
            .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).ToListAsync(ct);
}
