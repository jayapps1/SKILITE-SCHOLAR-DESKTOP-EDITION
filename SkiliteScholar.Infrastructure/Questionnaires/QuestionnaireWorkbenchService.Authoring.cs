using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Questionnaires;

public sealed partial class QuestionnaireWorkbenchService
{
    /// <summary>Creates all draft structure in one transaction; no dataset or finding is manufactured.</summary>
    public async Task<QuestionnaireDetailDto> CreateAuthoredAsync(Guid workspaceId, CreateAuthoredQuestionnaireRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Design.GenerationOperationKey?.Length > 100) throw new ArgumentException("The generation operation identity is too long.");
        if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Length > ResearchQuestionnaire.MaxTitleLength)
            throw new ArgumentException("Enter a questionnaire title of 200 characters or fewer.");
        var (actor, _) = await EnsureAuthorizedAsync(workspaceId, true, cancellationToken).ConfigureAwait(false);
        await ValidateDesignReferencesAsync(workspaceId, request.Design, cancellationToken).ConfigureAwait(false);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var q = new ResearchQuestionnaire
        {
            Id = Guid.NewGuid(), WorkspaceId = workspaceId, ResearcherId = actor, Title = request.Title.Trim(), Description = request.Description,
            TargetPopulation = request.Population, ResearchPurpose = request.Purpose, InstrumentDesignJson = JsonSerializer.Serialize(request.Design),
            GenerationOperationKey = request.Design.GenerationOperationKey,
            CreatedUtc = now, UpdatedUtc = now
        };
        foreach (var item in request.Questions)
        {
            if (string.IsNullOrWhiteSpace(item.QuestionText) || item.QuestionText.Length > QuestionnaireQuestion.MaxQuestionTextLength)
                throw new ArgumentException("Question wording must contain 1 to 1,000 characters.");
            var question = new QuestionnaireQuestion
            {
                Id = item.Id == Guid.Empty ? Guid.NewGuid() : item.Id, QuestionnaireId = q.Id, SectionTitle = item.SectionTitle,
                VariableCode = item.VariableCode ?? $"Q{q.Questions.Count + 1}", QuestionText = item.QuestionText, QuestionType = item.QuestionType,
                IsRequired = item.IsRequired, DisplayOrder = q.Questions.Count, ScaleMin = item.ScaleMin ?? (QuestionnaireQuestionTypes.AnalysisType(item.QuestionType) == QuestionnaireQuestionType.LikertScale ? 1 : null), ScaleMax = item.ScaleMax ?? (QuestionnaireQuestionTypes.AnalysisType(item.QuestionType) == QuestionnaireQuestionType.LikertScale ? 5 : null),
                ScaleMinLabel = item.ScaleMinLabel, ScaleMaxLabel = item.ScaleMaxLabel, CreatedUtc = now, UpdatedUtc = now
            };
            QuestionnaireClassification.Apply(question);
            foreach (var label in item.OptionLabels.Count > 0 ? item.OptionLabels : QuestionnaireQuestionTypes.DefaultOptions(item.QuestionType))
                question.Options.Add(new() { Id = Guid.NewGuid(), QuestionId = question.Id, Label = label, NumericValue = QuestionnaireQuestionTypes.AnalysisType(item.QuestionType) == QuestionnaireQuestionType.LikertScale ? (question.ScaleMin ?? 1) + question.Options.Count : null, DisplayOrder = question.Options.Count });
            q.Questions.Add(question);
        }
        if (q.Questions.Select(i => i.Id).Distinct().Count() != q.Questions.Count) throw new ArgumentException("Each question must have its own stable identity.");
        q.InstrumentDesignJson = JsonSerializer.Serialize(NormalizeSections(request.Design with { Items = request.Design.Items.Where(i => !request.Questions.Any(r => r.Id == i.QuestionId && r.Design is not null))
            .Concat(request.Questions.Where(r => r.Design is not null).Select(r => r.Design! with { QuestionId = r.Id })).ToArray() }, q));
        var initialDesign = ReadDesign(q);
        q.InstrumentDesignJson = JsonSerializer.Serialize(initialDesign with { Items = initialDesign.Items.Select(i => PreserveContentDecision(i, null, true)).ToArray() });
        var detail = MapDetail(q, false);
        var blockers = QuestionnaireQualityReview.Check(detail).Concat(QuestionnaireBranching.Validate(detail, ReadDesign(q)))
            .Where(f => f.Severity == QuestionnaireQualitySeverity.BlockingStructuralError).ToArray();
        if (blockers.Length > 0) throw new ArgumentException(string.Join(" ", blockers.Select(f => f.Reason)));
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (q.GenerationOperationKey is not null)
        {
            var previous = await LoadGraphByGenerationKeyAsync(db, workspaceId, actor, q.GenerationOperationKey, cancellationToken).ConfigureAwait(false);
            if (previous is not null) { CheckAuthoringActor(actor); return MapDetail(previous, false); }
        }
        // Caller-supplied draft identities must not refer to an item belonging to any existing questionnaire.
        var ids = q.Questions.Select(i => i.Id).ToArray();
        if (await db.QuestionnaireQuestions.AnyAsync(i => ids.Contains(i.Id), cancellationToken).ConfigureAwait(false)) throw new UnauthorizedAccessException("Draft question identity is already in use.");
        db.ResearchQuestionnaires.Add(q);
        q.Revisions.Add(new() { Id = Guid.NewGuid(), QuestionnaireId = q.Id, RevisionNumber = 1, SourceType = DatasetSourceType.ManualEntry,
            ImportedRowCount = 0, Summary = "Authored questionnaire draft created without responses.", CreatedUtc = now });
        CheckAuthoringActor(actor);
        try { await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false); }
        catch (DbUpdateException) when (q.GenerationOperationKey is not null)
        {
            db.ChangeTracker.Clear();
            var previous = await LoadGraphByGenerationKeyAsync(db, workspaceId, actor, q.GenerationOperationKey, cancellationToken).ConfigureAwait(false);
            if (previous is null) throw;
            CheckAuthoringActor(actor);
            return MapDetail(previous, false);
        }
        memoryCache.InvalidateWorkspace(workspaceId);
        return MapDetail(q, false);
    }

    private static async Task<ResearchQuestionnaire?> LoadGraphByGenerationKeyAsync(ScholarDbContext db, Guid workspaceId,
        Guid actor, string key, CancellationToken cancellationToken)
    {
        var id = await db.ResearchQuestionnaires.AsNoTracking().Where(q => q.WorkspaceId == workspaceId && q.ResearcherId == actor && q.GenerationOperationKey == key)
            .Select(q => (Guid?)q.Id).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return id.HasValue ? await LoadGraphAsync(db, workspaceId, actor, id.Value, true, cancellationToken).ConfigureAwait(false) : null;
    }

    /// <summary>Reads only canonical authoring metadata; raw respondent records are not needed.</summary>
    public async Task<QuestionnaireInstrumentDesign> GetInstrumentDesignAsync(Guid workspaceId, Guid questionnaireId, CancellationToken cancellationToken = default)
    {
        var (actor, _) = await EnsureAuthorizedAsync(workspaceId, false, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var q = await db.ResearchQuestionnaires.AsNoTracking().SingleOrDefaultAsync(q => q.Id == questionnaireId && q.WorkspaceId == workspaceId && q.ResearcherId == actor, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException();
        return ReadDesign(q);
    }

    /// <summary>Validates both instrument-plan staleness and unapproved endpoint identities against Part A's owner-scoped projection.</summary>
    private async Task ValidateDesignReferencesAsync(Guid workspaceId, QuestionnaireInstrumentDesign design, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(design);
        ArgumentNullException.ThrowIfNull(design.Items);
        ArgumentNullException.ThrowIfNull(design.Sections);
        ArgumentNullException.ThrowIfNull(design.Branches);
        if (!design.InstrumentPlanId.HasValue && !design.Items.Any(i => i.SuggestedObjectiveIds.Count > 0 || i.SuggestedResearchQuestionIds.Count > 0)) return;
        var alignment = new SkiliteScholar.Infrastructure.ResearchStarter.ResearchAlignmentService(contextFactory, currentUser, workspaceService, memoryCache, timeProvider);
        var review = await alignment.ReviewAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        if (design.InstrumentPlanId.HasValue && !review.Entries.Any(e => e.Id == design.InstrumentPlanId && e.Suggestion.Kind == AlignmentComponentKind.Instrument
            && e.Status is AlignmentReviewStatus.Approved or AlignmentReviewStatus.Manual))
            throw new ArgumentException("Choose a current approved instrument plan from this workspace.");
        var objectives = review.Input.Components.Where(c => c.Kind == AlignmentComponentKind.Objective).Select(c => c.Id).ToHashSet();
        var questions = review.Input.Components.Where(c => c.Kind == AlignmentComponentKind.Question).Select(c => c.Id).ToHashSet();
        if (design.Items.Any(i => i.SuggestedObjectiveIds.Any(id => !objectives.Contains(id)) || i.SuggestedResearchQuestionIds.Any(id => !questions.Contains(id))))
            throw new UnauthorizedAccessException("Suggested research relationships must refer to this workspace's current objectives and questions.");
    }

    internal static QuestionnaireInstrumentDesign ReadDesign(ResearchQuestionnaire q) =>
        q.InstrumentDesignJson is null ? QuestionnaireInstrumentDesign.Empty : JsonSerializer.Deserialize<QuestionnaireInstrumentDesign>(q.InstrumentDesignJson)
            ?? throw new InvalidOperationException("Saved instrument design could not be read. Preserve its history before repairing it.");

    /// <summary>Promotes canonical section headings to stable design identities without changing question identities.</summary>
    private static QuestionnaireInstrumentDesign NormalizeSections(QuestionnaireInstrumentDesign design, ResearchQuestionnaire questionnaire, bool canonicalHeadings = false)
    {
        var sections = design.Sections.ToList();
        var items = new List<QuestionnaireItemDesign>();
        foreach (var question in questionnaire.Questions.OrderBy(q => q.DisplayOrder))
        {
            var metadata = design.Items.SingleOrDefault(i => i.QuestionId == question.Id)
                ?? new QuestionnaireItemDesign(question.Id, null, QuestionnaireItemOrigin.ResearcherCreated);
            if (canonicalHeadings && metadata.SectionId.HasValue && sections.SingleOrDefault(s => s.Id == metadata.SectionId)?.Title != question.SectionTitle)
                metadata = metadata with { SectionId = null };
            if (metadata.SectionId.HasValue && sections.Any(s => s.Id == metadata.SectionId))
                question.SectionTitle = sections.Single(s => s.Id == metadata.SectionId).Title;
            else if (!string.IsNullOrWhiteSpace(question.SectionTitle))
            {
                var section = sections.FirstOrDefault(s => s.Title == question.SectionTitle);
                if (section is null)
                {
                    section = new(Guid.NewGuid(), question.SectionTitle, null, sections.Count);
                    sections.Add(section);
                }
                metadata = metadata with { SectionId = section.Id };
            }
            items.Add(metadata);
        }
        return design with { Sections = sections, Items = items };
    }

    /// <summary>Changes design transactionally, retaining the previous structure for existing response rows.</summary>
    public async Task<QuestionnaireDetailDto> SaveInstrumentDesignAsync(Guid workspaceId, Guid questionnaireId, int expectedRevision,
        QuestionnaireInstrumentDesign design, string amendmentReason, bool impactReviewed = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(design);
        if (string.IsNullOrWhiteSpace(amendmentReason)) throw new ArgumentException("Describe this instrument revision.");
        var (actor, _) = await EnsureAuthorizedAsync(workspaceId, true, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var q = await LoadGraphAsync(db, workspaceId, actor, questionnaireId, false, cancellationToken).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
        if (q.Status == QuestionnaireStatus.Archived) throw new InvalidOperationException("Restore this questionnaire before editing its design.");
        if (q.DatasetRevision != expectedRevision) throw new InvalidOperationException("The instrument changed. Refresh and review the current revision.");
        if (q.Respondents.Count > 0 && !impactReviewed) throw new InvalidOperationException("Review collected-response impact before changing this instrument.");
        await ValidateDesignReferencesAsync(workspaceId, design, cancellationToken).ConfigureAwait(false);
        var structural = QuestionnaireBranching.Validate(MapDetail(q, false), design);
        if (structural.Count != 0) throw new ArgumentException(string.Join(" ", structural.Select(i => i.Reason)));
        PreserveInstrument(db, q, actor, amendmentReason);
        var previousDesign = ReadDesign(q);
        design = design with { Items = design.Items.Select(item => PreserveContentDecision(item,
            previousDesign.Items.SingleOrDefault(i => i.QuestionId == item.QuestionId),
            QuestionnaireResponseRules.Signature(previousDesign.Items.SingleOrDefault(i => i.QuestionId == item.QuestionId)) != QuestionnaireResponseRules.Signature(item)
                || previousDesign.Items.SingleOrDefault(i => i.QuestionId == item.QuestionId)?.IsConsent != item.IsConsent)).ToArray() };
        // The successful batch identity is immutable even when a researcher edits other design fields.
        design = design with { GenerationOperationKey = q.GenerationOperationKey };
        design = design with { QualityDecisions = ReadDesign(q).QualityDecisions };
        foreach (var item in design.Items.Where(i => i.SectionId.HasValue))
            q.Questions.Single(i => i.Id == item.QuestionId).SectionTitle = design.Sections.Single(s => s.Id == item.SectionId).Title;
        q.InstrumentDesignJson = JsonSerializer.Serialize(design);
        q.InstrumentApprovalState = InstrumentApprovalState.Draft.ToString();
        q.DatasetRevision++;
        q.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        CheckAuthoringActor(actor);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        memoryCache.InvalidateWorkspace(workspaceId);
        return MapDetail(q, false);
    }

    /// <summary>Approves a current saved instrument only; this does not assert administration or ethics approval.</summary>
    public async Task<QuestionnaireDetailDto> SetInstrumentApprovalAsync(Guid workspaceId, Guid questionnaireId, int expectedRevision,
        InstrumentApprovalState state, CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(state)) throw new ArgumentException("Unknown instrument state.");
        var (actor, _) = await EnsureAuthorizedAsync(workspaceId, true, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var q = await LoadGraphAsync(db, workspaceId, actor, questionnaireId, false, cancellationToken).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
        if (q.DatasetRevision != expectedRevision) throw new InvalidOperationException("The instrument changed. Refresh before approval.");
        if (q.Status == QuestionnaireStatus.Archived) throw new InvalidOperationException("Restore this questionnaire before approval.");
        var detail = MapDetail(q, false);
        if (state is InstrumentApprovalState.Approved or InstrumentApprovalState.ReadyForCollection)
        {
            if (q.Questions.Count == 0) throw new InvalidOperationException("Add questions before approving this instrument.");
            if (ReadDesign(q).Items.Any(i => i.ContentReview == QuestionnaireContentReviewState.Rejected))
                throw new InvalidOperationException("Resolve rejected questionnaire items before approving the instrument. Review them again or remove response-free draft items explicitly.");
            var issues = QuestionnaireQualityReview.Check(detail).Concat(QuestionnaireBranching.Validate(detail, ReadDesign(q)));
            if (issues.Any(i => i.Severity == QuestionnaireQualitySeverity.BlockingStructuralError))
                throw new InvalidOperationException("Resolve structural errors before approving this instrument.");
        }
        PreserveInstrument(db, q, actor, $"Local instrument state changed to {state}");
        if (state is InstrumentApprovalState.Approved or InstrumentApprovalState.ReadyForCollection)
        {
            var reviewed = NormalizeSections(ReadDesign(q), q);
            q.InstrumentDesignJson = JsonSerializer.Serialize(reviewed with { Items = reviewed.Items.Select(i => i with
                { ContentReview = QuestionnaireContentReviewState.Approved, ContentReviewedRevision = q.DatasetRevision + 1,
                  ContentReviewedUtc = timeProvider.GetUtcNow().UtcDateTime, ContentReviewReason = "Explicit whole-instrument approval" }).ToArray() });
        }
        q.InstrumentApprovalState = state.ToString();
        q.DatasetRevision++;
        q.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        CheckAuthoringActor(actor);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        memoryCache.InvalidateWorkspace(workspaceId);
        return MapDetail(q, false);
    }

    /// <summary>Returns immutable history through the same owner gate as the canonical questionnaire.</summary>
    public async Task<IReadOnlyList<QuestionnaireInstrumentRevisionDto>> GetInstrumentHistoryAsync(Guid workspaceId, Guid questionnaireId, CancellationToken cancellationToken = default)
    {
        var (actor, _) = await EnsureAuthorizedAsync(workspaceId, false, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        if (!await db.ResearchQuestionnaires.AnyAsync(q => q.Id == questionnaireId && q.WorkspaceId == workspaceId && q.ResearcherId == actor, cancellationToken).ConfigureAwait(false)) throw new UnauthorizedAccessException();
        return await db.QuestionnaireInstrumentRevisions.AsNoTracking().Where(r => r.QuestionnaireId == questionnaireId && r.ResearcherId == actor)
            .OrderByDescending(r => r.RevisionNumber).Select(r => new QuestionnaireInstrumentRevisionDto(r.Id, r.RevisionNumber, r.Reason, r.CreatedUtc, r.SnapshotJson)).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    private void CheckAuthoringActor(Guid actor)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || currentUser.ResearcherId != actor)
            throw new UnauthorizedAccessException("The active researcher changed during instrument editing.");
    }

    /// <summary>Persists a reasoned quality decision against the exact current revision; structural approval rules remain in force.</summary>
    public async Task<QuestionnaireDetailDto> ReviewQualityFindingAsync(ReviewQuestionnaireQualityRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Justification)) throw new ArgumentException("Record a reason for the quality review decision.");
        var (actor, _) = await EnsureAuthorizedAsync(request.WorkspaceId, true, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var q = await LoadGraphAsync(db, request.WorkspaceId, actor, request.QuestionnaireId, false, cancellationToken).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
        if (q.Status == QuestionnaireStatus.Archived) throw new InvalidOperationException("Restore this questionnaire before recording review decisions.");
        if (q.DatasetRevision != request.ExpectedRevision) throw new InvalidOperationException("The instrument changed. Recheck question quality before recording this decision.");
        var findings = QuestionnaireQualityReview.Check(MapDetail(q, false)).Concat(QuestionnaireBranching.Validate(MapDetail(q, false), ReadDesign(q)));
        if (!findings.Any(f => f.QuestionId == request.QuestionId && f.Reason == request.Reason)) throw new InvalidOperationException("The finding is no longer current. Recheck the instrument.");
        PreserveInstrument(db, q, actor, "Questionnaire quality review decision");
        var design = ReadDesign(q);
        var decision = new QuestionnaireQualityDecision(request.QuestionId, request.Reason, request.AcceptedForCorrection,
            request.Justification.Trim(), request.ExpectedRevision, timeProvider.GetUtcNow().UtcDateTime);
        q.InstrumentDesignJson = JsonSerializer.Serialize(design with { QualityDecisions = design.QualityDecisions.Append(decision).ToArray() });
        q.DatasetRevision++;
        q.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        CheckAuthoringActor(actor);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        memoryCache.InvalidateWorkspace(request.WorkspaceId);
        return MapDetail(q, false);
    }

    /// <summary>Pins legacy responses once, so later amendments never reassign their original instrument structure.</summary>
    private void PreserveInstrument(ScholarDbContext db, ResearchQuestionnaire q, Guid actor, string reason)
    {
        var revision = db.QuestionnaireInstrumentRevisions.Local.FirstOrDefault(r => r.QuestionnaireId == q.Id && r.RevisionNumber == q.DatasetRevision)
            ?? db.QuestionnaireInstrumentRevisions.FirstOrDefault(r => r.QuestionnaireId == q.Id && r.RevisionNumber == q.DatasetRevision);
        if (revision is null)
        {
            revision = CaptureInstrument(q, actor, reason, timeProvider.GetUtcNow().UtcDateTime);
            db.QuestionnaireInstrumentRevisions.Add(revision);
        }
        foreach (var respondent in q.Respondents.Where(r => !r.InstrumentRevisionId.HasValue)) respondent.InstrumentRevisionId = revision.Id;
    }

    /// <summary>Captures structure only; publishing must never rebind existing response rows.</summary>
    internal static QuestionnaireInstrumentRevision CaptureInstrument(ResearchQuestionnaire q, Guid actor, string reason, DateTime utcNow, int? revisionNumber = null)
        => new()
        {
            Id = Guid.NewGuid(), QuestionnaireId = q.Id, ResearcherId = actor, RevisionNumber = revisionNumber ?? q.DatasetRevision,
            Reason = reason, CreatedUtc = utcNow,
            SnapshotJson = JsonSerializer.Serialize(new
            {
                q.Id, q.Title, q.Description, q.TargetPopulation, q.ResearchPurpose, q.IsSimulated, DatasetRevision = revisionNumber ?? q.DatasetRevision,
                q.InstrumentApprovalState, Design = ReadDesign(q),
                Questions = q.Questions.OrderBy(i => i.DisplayOrder).Select(i => new
                {
                    i.Id, i.VariableCode, i.QuestionText, i.QuestionType, i.SectionTitle, i.IsRequired, i.DisplayOrder,
                    i.ScaleMin, i.ScaleMax, i.ScaleMinLabel, i.ScaleMaxLabel, i.FieldRole, i.MappingStatus,
                    i.OriginalColumnHeader, i.ClassificationConfirmed, i.ClassificationConfidence, i.MappingConfidence,
                    i.IsPotentialPiiField, i.IsUnsupportedExternalType, i.UnsupportedTypeNote, i.CreatedUtc, i.UpdatedUtc,
                    Options = i.Options.OrderBy(o => o.DisplayOrder).Select(o => new { o.Id, o.Label, o.NumericValue, o.DisplayOrder }),
                    Mappings = i.Mappings.Select(m => new { m.Id, m.ResearchObjectiveId, m.ResearchQuestionId, m.TemplateSectionId, m.MappingNotes })
                })
            })
        };
}
