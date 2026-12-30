using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Questionnaires;

public sealed partial class QuestionnaireWorkbenchService
{
    private static string QuestionFingerprint(QuestionnaireQuestion q) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        q.QuestionText.Trim() + "|" + q.QuestionType + "|" + q.ScaleMin + "|" + q.ScaleMax + "|" + q.ScaleMinLabel + "|" + q.ScaleMaxLabel + "|" + string.Join("|", q.Options.OrderBy(o => o.DisplayOrder).Select(o => o.Label)) )));
    private static HashSet<string> Words(string text) => Regex.Matches(text.ToLowerInvariant(), @"[\p{L}\p{N}]+")
        .Select(m => m.Value).Where(w => w.Length > 3 && !new[] { "what", "which", "research", "study", "your", "with", "that", "this", "have", "does", "investigate", "identify", "examine", "assess" }.Contains(w))
        .Select(w => w.EndsWith('s') ? w[..^1] : w).ToHashSet();
    private static double Match(string question, string target)
    {
        var q = Words(question); var t = Words(target); var n = q.Intersect(t).Count();
        return n < 2 ? 0 : Math.Min(.98, (double)n / Math.Max(2, Math.Min(q.Count, t.Count)));
    }
    public async Task<QuestionnaireDetailDto> ConfigureStudyAsync(Guid workspaceId, Guid questionnaireId, int expectedRevision,
        string? population, string? purpose, bool simulated, CancellationToken cancellationToken = default)
    {
        var (actor, _) = await EnsureAuthorizedAsync(workspaceId, true, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var q = await LoadGraphAsync(db, workspaceId, actor, questionnaireId, false, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException();
        if (q.Status == QuestionnaireStatus.Archived) throw new InvalidOperationException("Restore the questionnaire before changing its study context.");
        if (q.DatasetRevision != expectedRevision) throw new InvalidOperationException("The dataset changed. Reload before saving study details.");
        // Marking a dataset simulated is sticky: removing that designation requires a new independently verified dataset.
        if (QuestionnaireClassification.IsSimulated(q) && !simulated) throw new InvalidOperationException("A simulated dataset cannot be relabelled as genuine. Import a separately verified genuine dataset.");
        var nextPopulation = Clean(population, 200); var nextPurpose = Clean(purpose, 300);
        var contextChanged = q.TargetPopulation != nextPopulation || q.ResearchPurpose != nextPurpose;
        // Initial legacy annotation cannot reconstruct an undocumented collection context. Once a
        // context or explicit instrument approval exists, revisions must preserve that declaration.
        var declaredContext = !string.IsNullOrWhiteSpace(q.TargetPopulation) || !string.IsNullOrWhiteSpace(q.ResearchPurpose)
            || q.InstrumentApprovalState is "Approved" or "ReadyForCollection";
        if (contextChanged && declaredContext)
        {
            PreserveInstrument(db, q, actor, "Previously documented study population/purpose before researcher update");
            q.InstrumentApprovalState = InstrumentApprovalState.Draft.ToString();
        }
        if (q.IsSimulated != simulated) q.InstrumentApprovalState = InstrumentApprovalState.Draft.ToString();
        q.TargetPopulation = nextPopulation; q.ResearchPurpose = nextPurpose; q.IsSimulated = simulated;
        q.DatasetRevision++; q.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        CheckAuthoringActor(actor);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false); memoryCache.InvalidateWorkspace(workspaceId);
        return MapDetail(q, false);
    }
    public async Task<QuestionnaireDetailDto> SetClassificationAsync(Guid workspaceId, Guid questionnaireId, Guid questionId,
        int expectedRevision, QuestionnaireFieldRole role, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(role)) throw new ArgumentException("Unknown field classification.");
        var (actor, _) = await EnsureAuthorizedAsync(workspaceId, true, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var q = await LoadGraphAsync(db, workspaceId, actor, questionnaireId, false, cancellationToken).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
        if (q.DatasetRevision != expectedRevision) throw new InvalidOperationException("The dataset changed. Reload classifications.");
        var item = q.Questions.Single(i => i.Id == questionId); item.FieldRole = role; item.ClassificationConfidence = 1; item.ClassificationConfirmed = true;
        q.DatasetRevision++; await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false); memoryCache.InvalidateWorkspace(workspaceId);
        return MapDetail(q, false);
    }
    public async Task<IReadOnlyList<QuestionnaireMappingSuggestionDto>> SuggestMappingsAsync(Guid workspaceId, Guid questionnaireId,
        CancellationToken cancellationToken = default)
    {
        var (actor, _) = await EnsureAuthorizedAsync(workspaceId, true, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var q = await LoadGraphAsync(db, workspaceId, actor, questionnaireId, false, cancellationToken).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
        var objectives = await db.ResearchObjectives.AsNoTracking().Where(o => db.ResearchStarters.Any(s => s.Id == o.ResearchStarterId && s.WorkspaceId == workspaceId)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var questions = await db.ResearchQuestions.AsNoTracking().Where(o => db.ResearchStarters.Any(s => s.Id == o.ResearchStarterId && s.WorkspaceId == workspaceId)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var archived = await SkiliteScholar.Infrastructure.ResearchStarter.CanonicalResearchLifecycle.ArchivedAsync(db, workspaceId, cancellationToken).ConfigureAwait(false);
        objectives.RemoveAll(o => archived.Contains((SkiliteScholar.Domain.ResearchStarter.AlignmentComponentKind.Objective, o.Id)));
        questions.RemoveAll(qn => archived.Contains((SkiliteScholar.Domain.ResearchStarter.AlignmentComponentKind.Question, qn.Id)));
        var sections = await db.ResearchTemplateSections.AsNoTracking().Where(s => db.ResearchTemplates.Any(t => t.Id == s.ResearchTemplateId && t.WorkspaceId == workspaceId && t.Status == TemplateStatus.Active)).ToListAsync(cancellationToken).ConfigureAwait(false);
        var result = new List<QuestionnaireMappingSuggestionDto>();
        foreach (var item in q.Questions.OrderBy(i => i.DisplayOrder))
        {
            cancellationToken.ThrowIfCancellationRequested(); QuestionnaireClassification.Apply(item);
            var fingerprint = QuestionFingerprint(item);
            var changed = item.MappingQuestionFingerprint is not null && item.MappingQuestionFingerprint != fingerprint;
            if (changed) item.MappingStatus = QuestionnaireMappingStatus.RequiresReview;
            var protectedMapping = item.Mappings.Count > 0 || item.MappingStatus is QuestionnaireMappingStatus.Approved or QuestionnaireMappingStatus.Manual;
            if (item.Mappings.Count > 0 && item.MappingStatus == QuestionnaireMappingStatus.Unmapped)
                item.MappingStatus = QuestionnaireMappingStatus.Manual;
            var obj = objectives.Where(o => Match(item.QuestionText, o.Statement) >= .45).ToArray();
            var rq = questions.Where(o => Match(item.QuestionText, o.QuestionText) >= .45).ToArray();
            var section = sections.OrderByDescending(s => Match(item.SectionTitle ?? item.QuestionText, s.Title)).FirstOrDefault(s => Match(item.SectionTitle ?? item.QuestionText, s.Title) >= .75);
            var confidence = obj.Select(o => Match(item.QuestionText, o.Statement)).Concat(rq.Select(o => Match(item.QuestionText, o.QuestionText))).DefaultIfEmpty(0).Max();
            if (!QuestionnaireClassification.IsAnalytical(item)) { obj = []; rq = []; section = null; confidence = 0; }
            var status = changed ? QuestionnaireMappingStatus.RequiresReview : protectedMapping ? item.MappingStatus : confidence >= .75 ? QuestionnaireMappingStatus.Suggested : confidence > 0 ? QuestionnaireMappingStatus.RequiresReview : QuestionnaireMappingStatus.Unmapped;
            var dto = new QuestionnaireMappingSuggestionDto(item.Id, item.OriginalColumnHeader ?? item.QuestionText, QuestionnaireClassification.Role(item),
                protectedMapping ? item.Mappings.Where(m => m.ResearchObjectiveId.HasValue).Select(m => m.ResearchObjectiveId!.Value).Distinct().ToArray() : obj.Select(o => o.Id).ToArray(),
                protectedMapping ? item.Mappings.Where(m => m.ResearchQuestionId.HasValue).Select(m => m.ResearchQuestionId!.Value).Distinct().ToArray() : rq.Select(o => o.Id).ToArray(),
                protectedMapping ? item.Mappings.FirstOrDefault()?.TemplateSectionId : section?.Id, confidence,
                protectedMapping ? "Existing researcher mapping retained; wording/type changes require review." : confidence > 0 ? "Local wording overlap; review purpose, population and study design before approval." : "No direct evidence match. This item may be demographic, contextual or require another evidence source.",
                status, fingerprint, q.DatasetRevision, string.Join("; ", obj.Select(o => o.Statement)), string.Join("; ", rq.Select(o => o.QuestionText)), section?.Title);
            if (!protectedMapping) { item.SuggestedMappingJson = JsonSerializer.Serialize(dto); item.MappingConfidence = confidence; item.MappingStatus = status; }
            result.Add(dto);
        }
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }
    public async Task<QuestionnaireDetailDto> ApplyMappingReviewAsync(BulkQuestionnaireMappingRequest request, CancellationToken cancellationToken = default)
    {
        var (actor, _) = await EnsureAuthorizedAsync(request.WorkspaceId, true, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var q = await LoadGraphAsync(db, request.WorkspaceId, actor, request.QuestionnaireId, false, cancellationToken).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
        if (!Enum.IsDefined(request.Action)) throw new ArgumentException("Unknown mapping review action.");
        if (q.DatasetRevision != request.ExpectedRevision) throw new InvalidOperationException("The dataset changed. Review fresh mappings before approval.");
        var selected = request.QuestionIds.Distinct().Select(id => q.Questions.SingleOrDefault(i => i.Id == id) ?? throw new InvalidOperationException("A selected item is not in this questionnaire.")).ToArray();
        foreach (var item in selected)
        {
            if (request.Action == MappingReviewAction.Reset)
            {
                db.QuestionnaireQuestionMappings.RemoveRange(item.Mappings); item.Mappings.Clear(); item.MappingStatus = QuestionnaireMappingStatus.Unmapped; item.SuggestedMappingJson = null; item.MappingQuestionFingerprint = null; item.MappingConfidence = 0; continue;
            }
            if (request.Action == MappingReviewAction.ClearSuggestion) { item.SuggestedMappingJson = null; if (item.Mappings.Count == 0 && item.MappingStatus is not (QuestionnaireMappingStatus.Approved or QuestionnaireMappingStatus.Manual)) item.MappingStatus = QuestionnaireMappingStatus.Unmapped; continue; }
            // Bulk approval never silently replaces a manual/approved relationship.
            if (item.Mappings.Count > 0 || item.MappingStatus is QuestionnaireMappingStatus.Approved or QuestionnaireMappingStatus.Manual) continue;
            var suggestion = item.SuggestedMappingJson is null ? null : JsonSerializer.Deserialize<QuestionnaireMappingSuggestionDto>(item.SuggestedMappingJson);
            if (suggestion is null || (request.HighConfidenceOnly && suggestion.Confidence < .75)
                || !QuestionnaireClassification.IsAnalytical(item)
                || (suggestion.ObjectiveIds.Count == 0 && suggestion.ResearchQuestionIds.Count == 0 && !suggestion.TemplateSectionId.HasValue)) continue;
            if (suggestion.Fingerprint != QuestionFingerprint(item)) throw new InvalidOperationException("Question wording or response scale changed. Review this mapping again.");
            await ValidateMappingTargetsAsync(db, request.WorkspaceId, suggestion.ObjectiveIds, suggestion.ResearchQuestionIds, suggestion.TemplateSectionId, cancellationToken).ConfigureAwait(false);
            foreach (var id in suggestion.ObjectiveIds)
            {
                var mapping = new QuestionnaireQuestionMapping { Id = Guid.NewGuid(), QuestionId = item.Id, ResearchObjectiveId = id, TemplateSectionId = suggestion.TemplateSectionId, CreatedUtc = timeProvider.GetUtcNow().UtcDateTime };
                item.Mappings.Add(mapping); db.QuestionnaireQuestionMappings.Add(mapping);
            }
            foreach (var id in suggestion.ResearchQuestionIds)
            {
                var mapping = new QuestionnaireQuestionMapping { Id = Guid.NewGuid(), QuestionId = item.Id, ResearchQuestionId = id, TemplateSectionId = suggestion.TemplateSectionId, CreatedUtc = timeProvider.GetUtcNow().UtcDateTime };
                item.Mappings.Add(mapping); db.QuestionnaireQuestionMappings.Add(mapping);
            }
            item.MappingStatus = QuestionnaireMappingStatus.Approved; item.MappingQuestionFingerprint = suggestion.Fingerprint;
        }
        db.ChangeTracker.DetectChanges();
        if (!db.ChangeTracker.HasChanges()) return MapDetail(q, false);
        q.DatasetRevision++; q.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false); memoryCache.InvalidateWorkspace(request.WorkspaceId);
        return MapDetail(q, false);
    }
    private static async Task ValidateMappingTargetsAsync(ScholarDbContext db, Guid workspaceId, IReadOnlyList<Guid> objectives, IReadOnlyList<Guid> questions, Guid? section, CancellationToken ct)
    {
        var archived = await SkiliteScholar.Infrastructure.ResearchStarter.CanonicalResearchLifecycle.ArchivedAsync(db, workspaceId, ct).ConfigureAwait(false);
        if (objectives.Any(id => archived.Contains((SkiliteScholar.Domain.ResearchStarter.AlignmentComponentKind.Objective, id)))
            || questions.Any(id => archived.Contains((SkiliteScholar.Domain.ResearchStarter.AlignmentComponentKind.Question, id))))
            throw new InvalidOperationException("Archived research components cannot receive new active mappings. Restore or revise the shared research structure first.");
        if (await db.ResearchObjectives.CountAsync(o => objectives.Contains(o.Id) && db.ResearchStarters.Any(s => s.Id == o.ResearchStarterId && s.WorkspaceId == workspaceId), ct).ConfigureAwait(false) != objectives.Distinct().Count()
            || await db.ResearchQuestions.CountAsync(o => questions.Contains(o.Id) && db.ResearchStarters.Any(s => s.Id == o.ResearchStarterId && s.WorkspaceId == workspaceId), ct).ConfigureAwait(false) != questions.Distinct().Count()
            || (section.HasValue && !await db.ResearchTemplateSections.AnyAsync(s => s.Id == section && db.ResearchTemplates.Any(t => t.Id == s.ResearchTemplateId && t.WorkspaceId == workspaceId), ct).ConfigureAwait(false)))
            throw new UnauthorizedAccessException("Mapping targets must belong to the active workspace.");
    }
    public async Task<QuestionnaireDetailDto> ArchiveQuestionnaireAsync(Guid workspaceId, Guid questionnaireId, bool archive, CancellationToken cancellationToken = default)
    {
        var (actor, _) = await EnsureAuthorizedAsync(workspaceId, true, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var q = await LoadGraphAsync(db, workspaceId, actor, questionnaireId, false, cancellationToken).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
        q.Status = archive ? QuestionnaireStatus.Archived : QuestionnaireStatus.Active;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false); memoryCache.InvalidateWorkspace(workspaceId);
        return MapDetail(q, false);
    }
}
