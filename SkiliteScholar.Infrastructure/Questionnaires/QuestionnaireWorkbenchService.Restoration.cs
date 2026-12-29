using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Infrastructure.Questionnaires;

public sealed partial class QuestionnaireWorkbenchService
{
    /// <summary>
    /// Restores structure only when no respondent rows exist. The previous draft is snapshotted in
    /// the same transaction, identity stays stable, and historical approval never becomes current approval.
    /// </summary>
    public async Task<QuestionnaireDetailDto> RestoreInstrumentRevisionAsync(Guid workspaceId, Guid questionnaireId, Guid revisionId,
        int expectedRevision, string reason, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("Describe why this draft revision should be restored.");
        var (actor, _) = await EnsureAuthorizedAsync(workspaceId, true, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var q = await LoadGraphAsync(db, workspaceId, actor, questionnaireId, false, cancellationToken).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
        if (q.DatasetRevision != expectedRevision) throw new InvalidOperationException("Refresh the current draft before restoring a historical revision.");
        if (q.Status == QuestionnaireStatus.Archived || q.Respondents.Count > 0 || !string.IsNullOrWhiteSpace(q.ExternalResourceId))
            throw new InvalidOperationException("Restoration is limited to active local drafts without collected responses or an external collection connection. Historical responses and external instruments were preserved.");
        var revision = await db.QuestionnaireInstrumentRevisions.AsNoTracking().SingleOrDefaultAsync(r => r.Id == revisionId && r.QuestionnaireId == q.Id && r.ResearcherId == actor, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("This instrument revision is not available in the authorized questionnaire.");
        var snapshot = JsonSerializer.Deserialize<InstrumentSnapshot>(revision.SnapshotJson) ?? throw new InvalidOperationException("The saved instrument revision could not be read.");
        if (snapshot.Id != q.Id || snapshot.Questions.Select(i => i.Id).Distinct().Count() != snapshot.Questions.Count)
            throw new InvalidOperationException("The saved revision contains inconsistent instrument identities.");
        await ValidateDesignReferencesAsync(workspaceId, snapshot.Design, cancellationToken).ConfigureAwait(false);
        foreach (var item in snapshot.Questions)
            await ValidateMappingTargetsAsync(db, workspaceId, item.Mappings.Where(m => m.ResearchObjectiveId.HasValue).Select(m => m.ResearchObjectiveId!.Value).ToArray(),
                item.Mappings.Where(m => m.ResearchQuestionId.HasValue).Select(m => m.ResearchQuestionId!.Value).ToArray(), null, cancellationToken).ConfigureAwait(false);
        foreach (var section in snapshot.Questions.SelectMany(i => i.Mappings).Where(m => m.TemplateSectionId.HasValue).Select(m => m.TemplateSectionId).Distinct())
            await ValidateMappingTargetsAsync(db, workspaceId, [], [], section, cancellationToken).ConfigureAwait(false);
        var ids = snapshot.Questions.Select(i => i.Id).ToArray();
        if (await db.QuestionnaireQuestions.AnyAsync(i => ids.Contains(i.Id) && i.QuestionnaireId != q.Id, cancellationToken).ConfigureAwait(false))
            throw new UnauthorizedAccessException("A historical item identity is now assigned to another instrument.");
        PreserveInstrument(db, q, actor, $"Before restoring instrument revision {revision.RevisionNumber}: {reason.Trim()}");
        db.QuestionnaireQuestions.RemoveRange(q.Questions);
        q.Questions.Clear();
        // Deletion is committed only inside this explicit transaction. It detaches old children
        // before the same stable item GUIDs are reintroduced; any later error rolls everything back.
        CheckAuthoringActor(actor);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        foreach (var item in snapshot.Questions.OrderBy(i => i.DisplayOrder))
        {
            var restored = new QuestionnaireQuestion
            {
                Id = item.Id, QuestionnaireId = q.Id, VariableCode = item.VariableCode, QuestionText = item.QuestionText,
                QuestionType = item.QuestionType, SectionTitle = item.SectionTitle, IsRequired = item.IsRequired, DisplayOrder = item.DisplayOrder,
                ScaleMin = item.ScaleMin, ScaleMax = item.ScaleMax, ScaleMinLabel = item.ScaleMinLabel, ScaleMaxLabel = item.ScaleMaxLabel,
                OriginalColumnHeader = item.OriginalColumnHeader, FieldRole = item.FieldRole, ClassificationConfirmed = item.ClassificationConfirmed,
                ClassificationConfidence = item.ClassificationConfidence, IsPotentialPiiField = item.IsPotentialPiiField,
                IsUnsupportedExternalType = item.IsUnsupportedExternalType, UnsupportedTypeNote = item.UnsupportedTypeNote,
                MappingStatus = item.Mappings.Count > 0 ? QuestionnaireMappingStatus.RequiresReview : QuestionnaireMappingStatus.Unmapped,
                CreatedUtc = item.CreatedUtc == default ? now : item.CreatedUtc, UpdatedUtc = now
            };
            foreach (var option in item.Options)
                restored.Options.Add(new() { Id = Guid.NewGuid(), QuestionId = restored.Id, Label = option.Label, NumericValue = option.NumericValue, DisplayOrder = option.DisplayOrder });
            foreach (var mapping in item.Mappings)
                restored.Mappings.Add(new() { Id = Guid.NewGuid(), QuestionId = restored.Id, ResearchObjectiveId = mapping.ResearchObjectiveId,
                    ResearchQuestionId = mapping.ResearchQuestionId, TemplateSectionId = mapping.TemplateSectionId, MappingNotes = mapping.MappingNotes, CreatedUtc = now });
            q.Questions.Add(restored);
            db.QuestionnaireQuestions.Add(restored);
        }
        q.Title = snapshot.Title; q.Description = snapshot.Description; q.TargetPopulation = snapshot.TargetPopulation; q.ResearchPurpose = snapshot.ResearchPurpose;
        q.IsSimulated |= snapshot.IsSimulated;
        q.InstrumentDesignJson = JsonSerializer.Serialize(snapshot.Design with { GenerationOperationKey = q.GenerationOperationKey });
        q.InstrumentApprovalState = InstrumentApprovalState.Draft.ToString();
        q.DatasetRevision++; q.UpdatedUtc = now;
        var structural = QuestionnaireBranching.Validate(MapDetail(q, false), snapshot.Design);
        if (structural.Count > 0) throw new InvalidOperationException("The historical draft has structural errors and cannot be restored automatically.");
        CheckAuthoringActor(actor);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        memoryCache.InvalidateWorkspace(workspaceId);
        return MapDetail(q, false);
    }

    private sealed class InstrumentSnapshot
    {
        public Guid Id { get; set; }
        public string Title { get; set; } = "";
        public string? Description { get; set; }
        public string? TargetPopulation { get; set; }
        public string? ResearchPurpose { get; set; }
        public bool IsSimulated { get; set; }
        public QuestionnaireInstrumentDesign Design { get; set; } = QuestionnaireInstrumentDesign.Empty;
        public List<InstrumentSnapshotQuestion> Questions { get; set; } = [];
    }
    private sealed class InstrumentSnapshotQuestion
    {
        public Guid Id { get; set; }
        public string VariableCode { get; set; } = "";
        public string QuestionText { get; set; } = "";
        public QuestionnaireQuestionType QuestionType { get; set; }
        public string? SectionTitle { get; set; }
        public bool IsRequired { get; set; }
        public int DisplayOrder { get; set; }
        public int? ScaleMin { get; set; }
        public int? ScaleMax { get; set; }
        public string? ScaleMinLabel { get; set; }
        public string? ScaleMaxLabel { get; set; }
        public string? OriginalColumnHeader { get; set; }
        public QuestionnaireFieldRole FieldRole { get; set; }
        public bool ClassificationConfirmed { get; set; }
        public double ClassificationConfidence { get; set; }
        public bool IsPotentialPiiField { get; set; }
        public bool IsUnsupportedExternalType { get; set; }
        public string? UnsupportedTypeNote { get; set; }
        public DateTime CreatedUtc { get; set; }
        public List<InstrumentSnapshotOption> Options { get; set; } = [];
        public List<InstrumentSnapshotMapping> Mappings { get; set; } = [];
    }
    private sealed record InstrumentSnapshotOption(string Label, double? NumericValue, int DisplayOrder);
    private sealed record InstrumentSnapshotMapping(Guid? ResearchObjectiveId, Guid? ResearchQuestionId, Guid? TemplateSectionId, string? MappingNotes);
}
