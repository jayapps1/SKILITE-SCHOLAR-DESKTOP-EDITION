using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Questionnaires;

/// <summary>
/// Projects existing owned instruments, validation and saved findings without generating,
/// classifying, approving, synchronizing or modifying any research data. No AI dependency.
/// </summary>
public sealed class QuestionnaireManagerService(IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser, IWorkspaceService workspaces, IQuestionnaireWorkbenchService workbench,
    IStatisticalAnalysisService analysis) : IQuestionnaireManagerService
{
    public async Task<QuestionnaireManagerSnapshot> LoadAsync(Guid workspaceId, bool includeSimulated = false,
        CancellationToken cancellationToken = default)
    {
        var actor = CurrentActor();
        await workspaces.EnsureAuthorizedOwnerAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        CheckActor(actor, cancellationToken);
        var summaries = await workbench.ListAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var runs = await analysis.ListSavedRunsAsync(workspaceId, cancellationToken: cancellationToken).ConfigureAwait(false);
        runs = runs.Where(r => !r.IsWholeQuestionnaireAggregate).ToArray();
        CheckActor(actor, cancellationToken);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var definitions = await db.ResearchQuestionnaires.AsNoTracking().Include(q => q.Questions)
            .Where(q => q.WorkspaceId == workspaceId && q.ResearcherId == actor).ToDictionaryAsync(q => q.Id, cancellationToken).ConfigureAwait(false);
        var objectives = await db.ResearchObjectives.AsNoTracking().Where(o => db.ResearchStarters.Any(s => s.Id == o.ResearchStarterId && s.WorkspaceId == workspaceId))
            .ToDictionaryAsync(o => o.Id, o => o.Statement, cancellationToken).ConfigureAwait(false);
        var researchQuestions = await db.ResearchQuestions.AsNoTracking().Where(o => db.ResearchStarters.Any(s => s.Id == o.ResearchStarterId && s.WorkspaceId == workspaceId))
            .ToDictionaryAsync(o => o.Id, o => o.QuestionText, cancellationToken).ConfigureAwait(false);
        var archived = await SkiliteScholar.Infrastructure.ResearchStarter.CanonicalResearchLifecycle.ArchivedAsync(db, workspaceId, cancellationToken).ConfigureAwait(false);
        foreach (var entry in archived)
        { if (entry.Kind == AlignmentComponentKind.Objective) objectives.Remove(entry.Id); else if (entry.Kind == AlignmentComponentKind.Question) researchQuestions.Remove(entry.Id); }
        var sections = await db.ResearchTemplateSections.AsNoTracking().Where(s => db.ResearchTemplates.Any(t => t.Id == s.ResearchTemplateId && t.WorkspaceId == workspaceId && t.Status == TemplateStatus.Active))
            .ToDictionaryAsync(s => s.Id, s => s.Title, cancellationToken).ConfigureAwait(false);
        var publications = await db.GoogleQuestionnairePublications.AsNoTracking().Where(p => p.WorkspaceId == workspaceId && p.ResearcherId == actor)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var items = new List<QuestionnaireManagerItem>();
        foreach (var original in summaries)
        {
            CheckActor(actor, cancellationToken);
            if (!definitions.TryGetValue(original.Id, out var definition)) throw Changed();
            var detail = await workbench.GetByIdAsync(workspaceId, original.Id, cancellationToken).ConfigureAwait(false) ?? throw Changed();
            var validation = await analysis.ValidateDatasetAsync(workspaceId, original.Id, cancellationToken).ConfigureAwait(false);
            CheckActor(actor, cancellationToken);
            if (detail.WorkspaceId != workspaceId || detail.DatasetRevision != original.DatasetRevision || validation.DatasetRevision != detail.DatasetRevision)
                throw Changed();
            var simulated = QuestionnaireClassification.IsSimulated(definition);
            var summary = original with { IsSimulated = simulated };
            var design = QuestionnaireWorkbenchService.ReadDesign(definition);
            var beforeSimulation = Math.Max(0, validation.TotalRespondents - validation.ExcludedRespondents);
            var eligible = simulated && !includeSimulated ? 0 : beforeSimulation;
            var counts = new QuestionnaireManagerResponseCounts(validation.TotalRespondents,
                detail.Respondents.Count(r => !string.IsNullOrWhiteSpace(r.ExternalResponseId) || r.SourceRowNumber.HasValue),
                eligible, validation.TotalRespondents - eligible, simulated ? validation.TotalRespondents : 0, eligible, beforeSimulation);
            var reviewed = detail.Questions.Where(q => q.MappingStatus is QuestionnaireMappingStatus.Approved or QuestionnaireMappingStatus.Manual).ToArray();
            var links = reviewed.SelectMany(q => q.Mappings).ToArray();
            var missingTargets = links.Any(m => m.ResearchObjectiveId.HasValue && !objectives.ContainsKey(m.ResearchObjectiveId.Value)
                || m.ResearchQuestionId.HasValue && !researchQuestions.ContainsKey(m.ResearchQuestionId.Value)
                || m.TemplateSectionId.HasValue && !sections.ContainsKey(m.TemplateSectionId.Value));
            var relationships = new QuestionnaireManagerRelationships(
                links.Where(m => m.ResearchObjectiveId.HasValue && objectives.ContainsKey(m.ResearchObjectiveId.Value)).Select(m => objectives[m.ResearchObjectiveId!.Value]).Distinct().ToArray(),
                links.Where(m => m.ResearchQuestionId.HasValue && researchQuestions.ContainsKey(m.ResearchQuestionId.Value)).Select(m => researchQuestions[m.ResearchQuestionId!.Value]).Distinct().ToArray(),
                design.Items.Select(i => i.Construct).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c!).Distinct().ToArray(),
                links.Where(m => m.TemplateSectionId.HasValue && sections.ContainsKey(m.TemplateSectionId.Value)).Select(m => sections[m.TemplateSectionId!.Value]).Distinct().ToArray(),
                reviewed.Count(q => q.Mappings.Count > 0), detail.Questions.Count(q => q.MappingStatus == QuestionnaireMappingStatus.Suggested),
                detail.Questions.Count(q => q.MappingStatus == QuestionnaireMappingStatus.RequiresReview),
                detail.Questions.Count(q => q.FieldRole == QuestionnaireFieldRole.ResearchItem && q.MappingStatus == QuestionnaireMappingStatus.Unmapped), design.InstrumentPlanId.HasValue);
            var ownPublications = publications.Where(p => p.QuestionnaireId == summary.Id).ToArray();
            var current = ownPublications.OrderByDescending(p => p.IsCurrent).ThenByDescending(p => p.PublishedUtc).ThenByDescending(p => p.UpdatedUtc).FirstOrDefault();
            var state = current is null ? null : PublicationState(current);
            var findings = runs.Where(r => r.QuestionnaireId == summary.Id).Select(r => Finding(r, detail, simulated)).ToArray();
            var attention = new List<string>();
            if (relationships.RequiresReview > 0) attention.Add($"{relationships.RequiresReview} relationship review(s)");
            if (missingTargets) attention.Add("A saved relationship target is unavailable; review its history");
            if (detail.Questions.Count == 0) attention.Add("Add questionnaire items");
            if (findings.Any(f => !f.IsCurrent)) attention.Add("Saved findings need a freshness review");
            if (detail.Validation.InvalidValueCellCount > 0) attention.Add("Some response values need review");
            if (ownPublications.Any(p => p.PublicationState == GooglePublicationState.ReconciliationRequired || p.SynchronizationState is GoogleSynchronizationState.Conflict or GoogleSynchronizationState.Failed or GoogleSynchronizationState.AuthorizationRequired))
                attention.Add("Google collection needs attention");
            items.Add(new(summary, string.IsNullOrWhiteSpace(design.CollectionStage) || design.CollectionStage == "Undocumented" ? "Research stage not documented" : design.CollectionStage,
                counts, ownPublications.Any(p => p.PublicationState == GooglePublicationState.Published),
                state?.PublicationLabel ?? (summary.SourceType == DatasetSourceType.GoogleForms ? "Imported form; publication not verified locally" : "Not published through this application"),
                state?.CollectionLabel ?? (detail.Respondents.Count == 0 ? "No responses recorded" : "Responses recorded; collection state not verified"),
                state?.SynchronizationLabel ?? (detail.LastSyncedUtc.HasValue ? $"Last synchronized {detail.LastSyncedUtc.Value.ToLocalTime():g}" : "No synchronization recorded"),
                relationships, findings, attention));
        }
        // Reject a mixed-revision dashboard rather than combine counts from different source versions.
        var latest = await workbench.ListAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        CheckActor(actor, cancellationToken);
        if (!summaries.OrderBy(q => q.Id).Select(q => (q.Id, q.DatasetRevision)).SequenceEqual(latest.OrderBy(q => q.Id).Select(q => (q.Id, q.DatasetRevision)))) throw Changed();
        return new(workspaceId, actor, items);
    }

    private Guid CurrentActor() => currentUser.IsAuthenticated && !currentUser.IsLocked && currentUser.ResearcherId.HasValue
        ? currentUser.ResearcherId.Value : throw new UnauthorizedAccessException("An unlocked researcher session is required.");
    private void CheckActor(Guid actor, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (CurrentActor() != actor) throw new UnauthorizedAccessException("The researcher changed. Reload the intended workspace.");
    }
    private static InvalidOperationException Changed() => new("Questionnaires changed while the manager was loading. Refresh to read consistent current information.");
    private static GooglePublicationDto PublicationState(GoogleQuestionnairePublication p) => new(p.Id, p.QuestionnaireId, p.PublishedLocalRevision,
        p.ExternalFormId, p.ResponderUri, p.EditorUri, p.DestinationAccount, p.IsSimulated, p.PublicationState, p.CollectionState,
        p.SynchronizationState, p.SpreadsheetMode, p.SpreadsheetId, p.PublishedUtc, p.LastSuccessfulSyncUtc, p.Version);

    private static QuestionnaireManagerFinding Finding(SavedAnalysisRunDto run, QuestionnaireDetailDto detail, bool simulated)
    {
        var current = !run.IsPotentiallyStale && run.DatasetRevisionAtRun == detail.DatasetRevision;
        var hasResult = run.Result?.Succeeded == true && run.Status != AnalysisFindingStatus.Recommendation;
        var categories = new List<string>();
        if (run.Result?.QuestionIds.Any(id => detail.Questions.Any(q => q.Id == id && q.FieldRole == QuestionnaireFieldRole.Demographic)) == true) categories.Add("Respondent demographics");
        if (run.Result?.QuestionIds.Count > 0) categories.Add("Question-by-question analysis");
        if (run.Result is { } result && (result.Tables.Count > 0 || result.ChartSeries.Count > 0)) categories.Add("Tables and charts");
        if (run.LinkedObjectiveIds.Count > 0) categories.Add("Research objective findings");
        if (run.LinkedResearchQuestionIds.Count > 0) categories.Add("Research question findings");
        if (run.Method == AnalysisMethodKind.QualitativeThematicSummary) categories.Add("Qualitative findings");
        if (run.Result?.AssumptionsAndLimitations.Count > 0 || !hasResult || !current) categories.Add("Data quality and limitations");
        if (run.Status is AnalysisFindingStatus.Completed or AnalysisFindingStatus.DraftInterpretation or AnalysisFindingStatus.Recommendation) categories.Add("Findings awaiting review");
        if (run.Status == AnalysisFindingStatus.ApprovedFinding) categories.Add("Approved findings");
        if (current && hasResult && run.Status == AnalysisFindingStatus.ApprovedFinding && !simulated && run.Result?.IsSimulated != true) categories.Add("Report readiness");
        return new(run.Id, run.QuestionnaireId, run.Title, QuestionnairePresentationLabels.Finding(run.Status)
            + (current ? "" : " — source changed; review required"), current, run.Status == AnalysisFindingStatus.ApprovedFinding,
            simulated || run.Result?.IsSimulated == true, hasResult, categories, run.UpdatedUtc);
    }
}
