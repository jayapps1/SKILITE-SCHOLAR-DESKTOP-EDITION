using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.ResearchStarter;

/// <summary>Record the prior plan and flag affected relationships without rewriting findings or respondent data.</summary>
internal static class AlignmentPlanChangeTracker
{
    public static async Task BeforeSaveAsync(ScholarDbContext db, Domain.ResearchStarter.ResearchStarter starter,
        SaveResearchStarterRequest request, Guid actor, DateTime now, CancellationToken ct)
    {
        var archived = await CanonicalResearchLifecycle.ArchivedAsync(db, starter.WorkspaceId, ct).ConfigureAwait(false);
        var changed = starter.Objectives.Where(o => !archived.Contains((AlignmentComponentKind.Objective, o.Id))
                && request.Objectives.All(n => n.Id != o.Id || n.Statement.Trim() != o.Statement.Trim())).Select(o => o.Id)
            .Concat(starter.Questions.Where(q => !archived.Contains((AlignmentComponentKind.Question, q.Id))
                && request.Questions.All(n => n.Id != q.Id || n.QuestionText.Trim() != q.QuestionText.Trim() || !n.RelatedObjectiveIds.Order().SequenceEqual(q.GetRelatedObjectiveIds().Order()))).Select(q => q.Id)).ToHashSet();
        var disciplineChanged = request.WorkspaceDiscipline.HasValue && starter.Workspace?.ResearchDiscipline != request.WorkspaceDiscipline.Value;
        var scalarChanged = disciplineChanged || starter.ProjectType != request.ProjectType
            || !archived.Contains((AlignmentComponentKind.Aim, starter.Id)) && starter.ResearchAim != request.ResearchAim
            || starter.ProblemDescription != request.ProblemDescription || request.ExtendedProfile is { } ext && starter.ResearchMethodology != ext.ResearchMethodology;
        if (changed.Count == 0 && !scalarChanged) return;
        if (scalarChanged) changed.Add(starter.Id);
        if (disciplineChanged)
        {
            // All existing instrument relationships require review after a disciplinary change;
            // retain their identities and calculations rather than rebuilding questionnaires.
            changed.UnionWith(starter.Objectives.Select(o => o.Id));
            changed.UnionWith(starter.Questions.Select(q => q.Id));
        }
        var managedApproval = await db.ResearchAlignmentEntries.AnyAsync(e => e.WorkspaceId == starter.WorkspaceId && e.ResearcherId == actor
            && (e.Status == AlignmentReviewStatus.Approved || e.Status == AlignmentReviewStatus.Manual), ct).ConfigureAwait(false);
        var collected = await db.QuestionnaireRespondents.AnyAsync(r => db.ResearchQuestionnaires.Any(q => q.Id == r.QuestionnaireId && q.WorkspaceId == starter.WorkspaceId && q.ResearcherId == actor), ct).ConfigureAwait(false);
        if (managedApproval || collected && starter.Status == ResearchStarterStatus.Ready)
        {
            var current = await ResearchAlignmentService.InputAsync(db, starter.WorkspaceId, actor, ct).ConfigureAwait(false);
            if (!request.ApproveAlignmentAmendment || request.AlignmentImpactFingerprint != current.Fingerprint)
                throw new ResearchStarterConcurrencyException("Preview the affected research components and explicitly approve the amendment before saving protected research content.");
            if (collected && string.IsNullOrWhiteSpace(request.AlignmentAmendmentReason))
                throw new InvalidOperationException("Describe whether this collected-data amendment is prospective, corrective or exploratory.");
        }
        db.ResearchAlignmentRevisions.Add(new() { Id = Guid.NewGuid(), WorkspaceId = starter.WorkspaceId, ResearcherId = actor,
            Reason = "Research Starter manual edit: prior canonical plan", CreatedUtc = now,
            SnapshotJson = JsonSerializer.Serialize(new { starter.Id, starter.ContextRevision, starter.ResearchAim, starter.ProblemDescription, starter.ResearchMethodology, starter.ProjectType, starter.Workspace!.ResearchDiscipline,
                Objectives = starter.Objectives.Select(o => new { o.Id, o.Statement, o.DisplayOrder }), Questions = starter.Questions.Select(q => new { q.Id, q.QuestionText, q.RelatedObjectiveIdsCsv, q.DisplayOrder }) }) });
        await InvalidateAsync(db, starter.WorkspaceId, actor, changed, now, ct).ConfigureAwait(false);
    }

    internal static async Task InvalidateAsync(ScholarDbContext db, Guid workspaceId, Guid actor, HashSet<Guid> changed, DateTime now, CancellationToken ct)
    {
        var entries = await db.ResearchAlignmentEntries.Where(e => e.WorkspaceId == workspaceId && e.ResearcherId == actor && e.Method != CanonicalResearchLifecycle.Method
            && (e.Status == AlignmentReviewStatus.Approved || e.Status == AlignmentReviewStatus.Manual)).ToListAsync(ct).ConfigureAwait(false);
        foreach (var entry in entries.Where(e => changed.Any(id => e.DetailsJson.Contains(id.ToString(), StringComparison.OrdinalIgnoreCase))))
        {
            db.ResearchAlignmentRevisions.Add(new() { Id = Guid.NewGuid(), WorkspaceId = entry.WorkspaceId, ResearcherId = actor, EntryId = entry.Id, Reason = "Dependency changed: prior approved relationship", SnapshotJson = JsonSerializer.Serialize(entry), CreatedUtc = now });
            entry.Status = AlignmentReviewStatus.RequiresReview; entry.Version++; entry.UpdatedUtc = now;
        }
        var mappings = await db.QuestionnaireQuestionMappings.Where(m => db.QuestionnaireQuestions.Any(i => i.Id == m.QuestionId && db.ResearchQuestionnaires.Any(q => q.Id == i.QuestionnaireId && q.WorkspaceId == workspaceId && q.ResearcherId == actor)))
            .ToListAsync(ct).ConfigureAwait(false);
        var affected = mappings.Where(m => m.ResearchObjectiveId.HasValue && changed.Contains(m.ResearchObjectiveId.Value) || m.ResearchQuestionId.HasValue && changed.Contains(m.ResearchQuestionId.Value)).Select(m => m.QuestionId).ToArray();
        var items = await db.QuestionnaireQuestions.Where(i => affected.Contains(i.Id)).ToListAsync(ct).ConfigureAwait(false);
        foreach (var item in items) item.MappingStatus = QuestionnaireMappingStatus.RequiresReview;
        // Existing revision-based stale-finding handling remains authoritative. Only affected questionnaires advance.
        var questionnaireIds = items.Select(i => i.QuestionnaireId).Distinct().ToArray();
        foreach (var questionnaire in await db.ResearchQuestionnaires.Where(q => questionnaireIds.Contains(q.Id)).ToListAsync(ct).ConfigureAwait(false))
        {
            db.QuestionnaireDatasetRevisions.Add(new() { Id = Guid.NewGuid(), QuestionnaireId = questionnaire.Id, RevisionNumber = questionnaire.DatasetRevision, SourceType = questionnaire.SourceType,
                Summary = "Prior dataset revision retained before research mapping review; respondent data unchanged.", CreatedUtc = now });
            questionnaire.DatasetRevision++; questionnaire.UpdatedUtc = now;
        }
    }
}
