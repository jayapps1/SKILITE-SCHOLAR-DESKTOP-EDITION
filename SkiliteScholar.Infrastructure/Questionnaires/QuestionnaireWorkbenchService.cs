using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Questionnaires;

/// <summary>
/// Workspace-scoped, researcher-isolated service for Phase 1 of the Questionnaire and Data Analysis Workbench.
/// Manages questionnaire definitions, stable-ID questions, manual/spreadsheet respondent entry,
/// raw vs. cleaned value separation, validation, objective mappings, and PII-free AI context summaries.
/// </summary>
public sealed partial class QuestionnaireWorkbenchService(
    IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser,
    IWorkspaceService workspaceService,
    IMemoryCacheService memoryCache,
    TimeProvider timeProvider,
    ILogger<QuestionnaireWorkbenchService> logger) : IQuestionnaireWorkbenchService
{
    public async Task<IReadOnlyList<QuestionnaireSummaryDto>> ListAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var (researcherId, _) = await EnsureAuthorizedAsync(workspaceId, requireEditable: false, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        return await db.ResearchQuestionnaires
            .AsNoTracking()
            .Where(q => q.WorkspaceId == workspaceId && q.ResearcherId == researcherId)
            .OrderByDescending(q => q.UpdatedUtc)
            .Select(q => new QuestionnaireSummaryDto(
                q.Id,
                q.WorkspaceId,
                q.Title,
                q.Description,
                q.Status,
                q.SourceType,
                q.DatasetRevision,
                q.Questions.Count,
                q.Respondents.Count,
                q.Questions.Count(qn => qn.Mappings.Any()),
                q.OriginalSourceFileName,
                q.CreatedUtc,
                q.UpdatedUtc) { TargetPopulation = q.TargetPopulation, ResearchPurpose = q.ResearchPurpose, IsSimulated = q.IsSimulated })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<QuestionnaireDetailDto?> GetByIdAsync(Guid workspaceId, Guid questionnaireId, CancellationToken cancellationToken = default)
    {
        var (researcherId, isArchived) = await EnsureAuthorizedAsync(workspaceId, requireEditable: false, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await LoadGraphAsync(db, workspaceId, researcherId, questionnaireId, asNoTracking: true, cancellationToken).ConfigureAwait(false);
        return entity is null ? null : MapDetail(entity, isArchived);
    }

    public async Task<QuestionnaireDetailDto> CreateAsync(Guid workspaceId, CreateQuestionnaireRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Title))
        {
            throw new ArgumentException("Questionnaire title is required.", nameof(request));
        }

        var (researcherId, _) = await EnsureAuthorizedAsync(workspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        var entity = new ResearchQuestionnaire
        {
            Id = Guid.NewGuid(),
            WorkspaceId = workspaceId,
            ResearcherId = researcherId,
            Title = Clean(request.Title, ResearchQuestionnaire.MaxTitleLength)!,
            Description = Clean(request.Description, ResearchQuestionnaire.MaxDescriptionLength),
            Status = QuestionnaireStatus.Draft,
            SourceType = request.SourceType,
            DatasetRevision = 1,
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        };

        entity.Revisions.Add(new QuestionnaireDatasetRevision
        {
            Id = Guid.NewGuid(),
            QuestionnaireId = entity.Id,
            RevisionNumber = 1,
            SourceType = request.SourceType,
            ImportedRowCount = 0,
            Summary = "Questionnaire created.",
            CreatedUtc = utcNow
        });

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        db.ResearchQuestionnaires.Add(entity);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        memoryCache.InvalidateWorkspace(workspaceId);
        logger.LogInformation("Created questionnaire {QuestionnaireId} in workspace {WorkspaceId}", entity.Id, workspaceId);
        return MapDetail(entity, isArchived: false);
    }

    public async Task<QuestionnaireDetailDto> UpdateMetadataAsync(
        Guid workspaceId,
        Guid questionnaireId,
        string title,
        string? description,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            throw new ArgumentException("Questionnaire title is required.", nameof(title));
        }

        var (researcherId, _) = await EnsureAuthorizedAsync(workspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await LoadGraphAsync(db, workspaceId, researcherId, questionnaireId, asNoTracking: false, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Questionnaire not found or unauthorized.");

        entity.Title = Clean(title, ResearchQuestionnaire.MaxTitleLength)!;
        entity.Description = Clean(description, ResearchQuestionnaire.MaxDescriptionLength);
        entity.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        memoryCache.InvalidateWorkspace(workspaceId);
        return MapDetail(entity, isArchived: false);
    }

    public async Task DeleteAsync(Guid workspaceId, Guid questionnaireId, CancellationToken cancellationToken = default)
    {
        var (researcherId, _) = await EnsureAuthorizedAsync(workspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await db.ResearchQuestionnaires
            .FirstOrDefaultAsync(q => q.Id == questionnaireId && q.WorkspaceId == workspaceId && q.ResearcherId == researcherId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Questionnaire not found or unauthorized.");

        db.ResearchQuestionnaires.Remove(entity);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        memoryCache.InvalidateWorkspace(workspaceId);
    }

    public async Task<QuestionnaireDetailDto> SaveQuestionsAsync(
        Guid workspaceId,
        Guid questionnaireId,
        IReadOnlyList<SaveQuestionnaireQuestionRequest> questions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(questions);
        var (researcherId, _) = await EnsureAuthorizedAsync(workspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await LoadGraphAsync(db, workspaceId, researcherId, questionnaireId, asNoTracking: false, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Questionnaire not found or unauthorized.");

        var existingById = entity.Questions.ToDictionary(q => q.Id);
        // Retain instrument wording and relationships before a structural edit. Never copy respondent answers into planning history.
        db.ResearchAlignmentRevisions.Add(new SkiliteScholar.Domain.ResearchStarter.ResearchAlignmentRevision
        {
            Id = Guid.NewGuid(), WorkspaceId = workspaceId, ResearcherId = researcherId, CreatedUtc = utcNow,
            Reason = "Questionnaire structure before edit",
            SnapshotJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                entity.Id, entity.Title, entity.DatasetRevision, entity.TargetPopulation, entity.ResearchPurpose, entity.IsSimulated,
                Questions = entity.Questions.Select(q => new
                {
                    q.Id, q.VariableCode, q.OriginalColumnHeader, q.QuestionText, q.SectionTitle, q.QuestionType,
                    q.FieldRole, q.ClassificationConfirmed, q.MappingStatus, q.ScaleMin, q.ScaleMax,
                    Options = q.Options.OrderBy(o => o.DisplayOrder).Select(o => new { o.Id, o.Label, o.NumericValue }),
                    Mappings = q.Mappings.Select(m => new { m.Id, m.ResearchObjectiveId, m.ResearchQuestionId, m.TemplateSectionId })
                })
            })
        });
        var keepIds = questions.Select(q => q.Id).Where(id => id != Guid.Empty).ToHashSet();

        foreach (var toRemove in entity.Questions.Where(q => !keepIds.Contains(q.Id)).ToList())
        {
            entity.Questions.Remove(toRemove);
            db.QuestionnaireQuestions.Remove(toRemove);
        }

        for (var i = 0; i < questions.Count; i++)
        {
            var req = questions[i];
            if (string.IsNullOrWhiteSpace(req.QuestionText))
            {
                throw new ArgumentException($"Question #{i + 1} must have question text.");
            }

            var variableCode = string.IsNullOrWhiteSpace(req.VariableCode) ? $"Q{i + 1}" : Clean(req.VariableCode, QuestionnaireQuestion.MaxVariableCodeLength)!;
            var optionLabels = (req.OptionLabels ?? [])
                .Where(o => !string.IsNullOrWhiteSpace(o))
                .Select(o => o.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (req.QuestionType == QuestionnaireQuestionType.YesNo && optionLabels.Count == 0)
            {
                optionLabels = ["Yes", "No"];
            }
            else if (req.QuestionType == QuestionnaireQuestionType.LikertScale && optionLabels.Count == 0)
            {
                optionLabels = ["1 - Strongly Disagree", "2 - Disagree", "3 - Neutral", "4 - Agree", "5 - Strongly Agree"];
            }

            QuestionnaireQuestion qEntity;
            if (req.Id != Guid.Empty && existingById.TryGetValue(req.Id, out var existing))
            {
                qEntity = existing;
                if (existing.QuestionText != req.QuestionText || existing.QuestionType != req.QuestionType
                    || existing.ScaleMin != (req.ScaleMin ?? (req.QuestionType == QuestionnaireQuestionType.LikertScale ? 1 : null))
                    || existing.ScaleMax != (req.ScaleMax ?? (req.QuestionType == QuestionnaireQuestionType.LikertScale ? 5 : null))
                    || existing.ScaleMinLabel != Clean(req.ScaleMinLabel, 120) || existing.ScaleMaxLabel != Clean(req.ScaleMaxLabel, 120)
                    || !existing.Options.OrderBy(o => o.DisplayOrder).Select(o => o.Label).SequenceEqual(optionLabels))
                    if (existing.Mappings.Count > 0) existing.MappingStatus = QuestionnaireMappingStatus.RequiresReview;
                qEntity.SectionTitle = Clean(req.SectionTitle, QuestionnaireQuestion.MaxSectionTitleLength);
                qEntity.VariableCode = variableCode;
                qEntity.QuestionText = Clean(req.QuestionText, QuestionnaireQuestion.MaxQuestionTextLength)!;
                qEntity.QuestionType = req.QuestionType;
                qEntity.IsRequired = req.IsRequired;
                qEntity.DisplayOrder = i;
                qEntity.ScaleMin = req.ScaleMin ?? (req.QuestionType == QuestionnaireQuestionType.LikertScale ? 1 : null);
                qEntity.ScaleMax = req.ScaleMax ?? (req.QuestionType == QuestionnaireQuestionType.LikertScale ? 5 : null);
                qEntity.ScaleMinLabel = Clean(req.ScaleMinLabel, 120);
                qEntity.ScaleMaxLabel = Clean(req.ScaleMaxLabel, 120);
                qEntity.OriginalColumnHeader = Clean(req.OriginalColumnHeader, 300) ?? qEntity.OriginalColumnHeader;
                qEntity.UpdatedUtc = utcNow;

                foreach (var oldOpt in qEntity.Options.ToList())
                {
                    qEntity.Options.Remove(oldOpt);
                    db.QuestionnaireQuestionOptions.Remove(oldOpt);
                }
            }
            else
            {
                qEntity = new QuestionnaireQuestion
                {
                    Id = req.Id == Guid.Empty ? Guid.NewGuid() : req.Id,
                    QuestionnaireId = entity.Id,
                    SectionTitle = Clean(req.SectionTitle, QuestionnaireQuestion.MaxSectionTitleLength),
                    VariableCode = variableCode,
                    QuestionText = Clean(req.QuestionText, QuestionnaireQuestion.MaxQuestionTextLength)!,
                    QuestionType = req.QuestionType,
                    IsRequired = req.IsRequired,
                    DisplayOrder = i,
                    ScaleMin = req.ScaleMin ?? (req.QuestionType == QuestionnaireQuestionType.LikertScale ? 1 : null),
                    ScaleMax = req.ScaleMax ?? (req.QuestionType == QuestionnaireQuestionType.LikertScale ? 5 : null),
                    ScaleMinLabel = Clean(req.ScaleMinLabel, 120),
                    ScaleMaxLabel = Clean(req.ScaleMaxLabel, 120),
                    OriginalColumnHeader = Clean(req.OriginalColumnHeader, 300),
                    CreatedUtc = utcNow,
                    UpdatedUtc = utcNow
                };
                entity.Questions.Add(qEntity);
                db.QuestionnaireQuestions.Add(qEntity);
            }

            QuestionnaireClassification.Apply(qEntity);
            for (var j = 0; j < optionLabels.Count; j++)
            {
                var opt = new QuestionnaireQuestionOption
                {
                    Id = Guid.NewGuid(),
                    QuestionId = qEntity.Id,
                    Label = Clean(optionLabels[j], QuestionnaireQuestionOption.MaxLabelLength)!,
                    NumericValue = req.QuestionType == QuestionnaireQuestionType.LikertScale ? j + 1 : null,
                    DisplayOrder = j
                };
                qEntity.Options.Add(opt);
                db.QuestionnaireQuestionOptions.Add(opt);
            }
        }

        entity.DatasetRevision++;
        entity.UpdatedUtc = utcNow;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        memoryCache.InvalidateWorkspace(workspaceId);

        return MapDetail(entity, isArchived: false);
    }

    public async Task<QuestionnaireDetailDto> BulkAddQuestionsAsync(
        Guid workspaceId,
        Guid questionnaireId,
        string rawMultilineQuestions,
        string? sectionTitle = null,
        QuestionnaireQuestionType defaultType = QuestionnaireQuestionType.OpenEndedText,
        CancellationToken cancellationToken = default)
    {
        var parsed = MultilineListNormalizer.ParseEntries(rawMultilineQuestions, splitSingleLineOnCommas: false, splitOnSemicolons: false);
        if (parsed.Items.Count == 0)
        {
            throw new ArgumentException("Paste at least one non-empty questionnaire question.");
        }

        var existing = await GetByIdAsync(workspaceId, questionnaireId, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Questionnaire not found or unauthorized.");

        var list = existing.Questions.Select(q => new SaveQuestionnaireQuestionRequest(
            q.Id, q.SectionTitle, q.VariableCode, q.QuestionText, q.QuestionType, q.IsRequired, q.DisplayOrder,
            q.Options.Select(o => o.Label).ToList(), q.ScaleMin, q.ScaleMax, q.ScaleMinLabel, q.ScaleMaxLabel, q.OriginalColumnHeader)).ToList();

        var existingTextSet = list.Select(q => q.QuestionText.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var nextIdx = list.Count;
        foreach (var item in parsed.Items)
        {
            if (!existingTextSet.Add(item)) continue;
            list.Add(new SaveQuestionnaireQuestionRequest(
                Id: Guid.NewGuid(),
                SectionTitle: sectionTitle,
                VariableCode: $"Q{nextIdx + 1}",
                QuestionText: item,
                QuestionType: defaultType,
                IsRequired: false,
                DisplayOrder: nextIdx,
                OptionLabels: []));
            nextIdx++;
        }

        return await SaveQuestionsAsync(workspaceId, questionnaireId, list, cancellationToken).ConfigureAwait(false);
    }

    public Task<QuestionnaireDetailDto> SaveRespondentAsync(
        Guid workspaceId,
        Guid questionnaireId,
        SaveRespondentRequest request,
        CancellationToken cancellationToken = default) =>
        BulkSaveRespondentsAsync(workspaceId, questionnaireId, [request], cancellationToken);

    public async Task<QuestionnaireDetailDto> BulkSaveRespondentsAsync(
        Guid workspaceId,
        Guid questionnaireId,
        IReadOnlyList<SaveRespondentRequest> respondents,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(respondents);
        var (researcherId, _) = await EnsureAuthorizedAsync(workspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await LoadGraphAsync(db, workspaceId, researcherId, questionnaireId, asNoTracking: false, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Questionnaire not found or unauthorized.");

        var questionsById = entity.Questions.ToDictionary(q => q.Id);
        var existingById = entity.Respondents.ToDictionary(r => r.Id);
        var usedCodes = entity.Respondents.Select(r => r.RespondentCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var nextSeq = entity.Respondents.Count + 1;

        foreach (var req in respondents)
        {
            QuestionnaireRespondent respondent;
            if (req.RespondentId.HasValue && req.RespondentId.Value != Guid.Empty && existingById.TryGetValue(req.RespondentId.Value, out var existing))
            {
                respondent = existing;
                if (!string.IsNullOrWhiteSpace(req.RespondentCode))
                {
                    var newCode = Clean(req.RespondentCode, QuestionnaireRespondent.MaxRespondentCodeLength)!;
                    if (!string.Equals(newCode, respondent.RespondentCode, StringComparison.OrdinalIgnoreCase) && usedCodes.Contains(newCode))
                    {
                        throw new ArgumentException($"Respondent ID '{newCode}' already exists in this dataset.");
                    }
                    usedCodes.Remove(respondent.RespondentCode);
                    respondent.RespondentCode = newCode;
                    usedCodes.Add(newCode);
                }
                respondent.SubmittedTimestampUtc = req.SubmittedTimestampUtc ?? respondent.SubmittedTimestampUtc;
                respondent.UpdatedUtc = utcNow;
            }
            else
            {
                string code;
                if (string.IsNullOrWhiteSpace(req.RespondentCode))
                {
                    code = GenerateUniqueCode(usedCodes, ref nextSeq);
                }
                else
                {
                    code = Clean(req.RespondentCode, QuestionnaireRespondent.MaxRespondentCodeLength)!;
                    if (!usedCodes.Add(code))
                    {
                        code = GenerateUniqueCode(usedCodes, ref nextSeq);
                    }
                }

                respondent = new QuestionnaireRespondent
                {
                    Id = req.RespondentId is { } rid && rid != Guid.Empty ? rid : Guid.NewGuid(),
                    QuestionnaireId = entity.Id,
                    RespondentCode = code,
                    SubmittedTimestampUtc = req.SubmittedTimestampUtc ?? utcNow,
                    CreatedUtc = utcNow,
                    UpdatedUtc = utcNow
                };
                entity.Respondents.Add(respondent);
                db.QuestionnaireRespondents.Add(respondent);
            }

            var existingValsByQ = respondent.Values.ToDictionary(v => v.QuestionId);
            foreach (var ans in req.Answers)
            {
                if (!questionsById.TryGetValue(ans.QuestionId, out var question)) continue;

                var raw = Clean(ans.RawValue, QuestionnaireResponseValue.MaxValueLength);
                var (cleaned, isMissing, warning) = ValidateAndCleanValue(question, raw, ans.CleanedValue);

                if (existingValsByQ.TryGetValue(ans.QuestionId, out var existingVal))
                {
                    existingVal.RawValue = raw;
                    existingVal.CleanedValue = cleaned;
                    existingVal.IsMissing = isMissing;
                    existingVal.ValidationWarning = warning;
                    if (!string.IsNullOrWhiteSpace(ans.CleanedValue) && !string.Equals(ans.CleanedValue.Trim(), raw, StringComparison.Ordinal))
                    {
                        existingVal.HasUserCleanedOverride = true;
                    }
                    existingVal.UpdatedUtc = utcNow;
                }
                else
                {
                    var val = new QuestionnaireResponseValue
                    {
                        Id = Guid.NewGuid(),
                        RespondentId = respondent.Id,
                        QuestionId = ans.QuestionId,
                        RawValue = raw,
                        CleanedValue = cleaned,
                        IsMissing = isMissing,
                        ValidationWarning = warning,
                        HasUserCleanedOverride = !string.IsNullOrWhiteSpace(ans.CleanedValue) && !string.Equals(ans.CleanedValue.Trim(), raw, StringComparison.Ordinal),
                        UpdatedUtc = utcNow
                    };
                    respondent.Values.Add(val);
                    db.QuestionnaireResponseValues.Add(val);
                }
            }
        }

        FlagPotentialDuplicateRespondents(entity);
        entity.DatasetRevision++;
        entity.UpdatedUtc = utcNow;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        memoryCache.InvalidateWorkspace(workspaceId);

        return MapDetail(entity, isArchived: false);
    }

    public async Task<QuestionnaireDetailDto> DeleteRespondentAsync(
        Guid workspaceId,
        Guid questionnaireId,
        Guid respondentId,
        CancellationToken cancellationToken = default)
    {
        var (researcherId, _) = await EnsureAuthorizedAsync(workspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await LoadGraphAsync(db, workspaceId, researcherId, questionnaireId, asNoTracking: false, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Questionnaire not found or unauthorized.");

        var target = entity.Respondents.FirstOrDefault(r => r.Id == respondentId);
        if (target is not null)
        {
            entity.Respondents.Remove(target);
            db.QuestionnaireRespondents.Remove(target);
            FlagPotentialDuplicateRespondents(entity);
            entity.DatasetRevision++;
            entity.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            memoryCache.InvalidateWorkspace(workspaceId);
        }

        return MapDetail(entity, isArchived: false);
    }

    public async Task<QuestionnaireDetailDto> SaveQuestionMappingsAsync(
        Guid workspaceId,
        Guid questionnaireId,
        Guid questionId,
        SaveQuestionMappingsRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (researcherId, _) = await EnsureAuthorizedAsync(workspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await LoadGraphAsync(db, workspaceId, researcherId, questionnaireId, asNoTracking: false, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Questionnaire not found or unauthorized.");

        var question = entity.Questions.FirstOrDefault(q => q.Id == questionId)
            ?? throw new InvalidOperationException("Target questionnaire question was not found.");

        foreach (var old in question.Mappings.ToList())
        {
            question.Mappings.Remove(old);
            db.QuestionnaireQuestionMappings.Remove(old);
        }

        var objIds = (request.ResearchObjectiveIds ?? []).Where(id => id != Guid.Empty).Distinct().ToList();
        var rqIds = (request.ResearchQuestionIds ?? []).Where(id => id != Guid.Empty).Distinct().ToList();
        await ValidateMappingTargetsAsync(db, workspaceId, objIds, rqIds, request.TemplateSectionId, cancellationToken).ConfigureAwait(false);
        question.MappingStatus = QuestionnaireMappingStatus.Manual;
        question.MappingQuestionFingerprint = QuestionFingerprint(question);
        var notes = Clean(request.MappingNotes, 600);

        // Store one mapping record per objective/research-question association, or a single template-section mapping if neither is set.
        if (objIds.Count == 0 && rqIds.Count == 0 && request.TemplateSectionId.HasValue)
        {
            var m = new QuestionnaireQuestionMapping
            {
                Id = Guid.NewGuid(),
                QuestionId = question.Id,
                TemplateSectionId = request.TemplateSectionId,
                MappingNotes = notes,
                CreatedUtc = utcNow
            };
            question.Mappings.Add(m);
            db.QuestionnaireQuestionMappings.Add(m);
        }
        else
        {
            foreach (var objId in objIds)
            {
                var m = new QuestionnaireQuestionMapping
                {
                    Id = Guid.NewGuid(),
                    QuestionId = question.Id,
                    ResearchObjectiveId = objId,
                    TemplateSectionId = request.TemplateSectionId,
                    MappingNotes = notes,
                    CreatedUtc = utcNow
                };
                question.Mappings.Add(m);
                db.QuestionnaireQuestionMappings.Add(m);
            }

            foreach (var rqId in rqIds)
            {
                var m = new QuestionnaireQuestionMapping
                {
                    Id = Guid.NewGuid(),
                    QuestionId = question.Id,
                    ResearchQuestionId = rqId,
                    TemplateSectionId = request.TemplateSectionId,
                    MappingNotes = notes,
                    CreatedUtc = utcNow
                };
                question.Mappings.Add(m);
                db.QuestionnaireQuestionMappings.Add(m);
            }
        }

        entity.DatasetRevision++;
        entity.UpdatedUtc = utcNow;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        memoryCache.InvalidateWorkspace(workspaceId);

        return MapDetail(entity, isArchived: false);
    }

    public async Task<IReadOnlyList<QuestionnaireContextSummaryDto>> BuildContextSummariesAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default)
    {
        var (researcherId, _) = await EnsureAuthorizedAsync(workspaceId, requireEditable: false, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        // Explicitly project ONLY PII-free aggregate metadata & mappings — NEVER load raw respondent answers!
        var questionnaires = await db.ResearchQuestionnaires
            .AsNoTracking()
            .Where(q => q.WorkspaceId == workspaceId && q.ResearcherId == researcherId)
            .Include(q => q.Questions)
                .ThenInclude(qn => qn.Mappings)
            .OrderByDescending(q => q.UpdatedUtc)
            .AsSplitQuery()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var respCounts = await db.QuestionnaireRespondents
            .AsNoTracking()
            .Where(r => r.Questionnaire!.WorkspaceId == workspaceId && r.Questionnaire.ResearcherId == researcherId)
            .GroupBy(r => r.QuestionnaireId)
            .Select(g => new { QuestionnaireId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.QuestionnaireId, x => x.Count, cancellationToken)
            .ConfigureAwait(false);

        return questionnaires.Select(q => new QuestionnaireContextSummaryDto(
            QuestionnaireId: q.Id,
            Title: q.Title,
            DatasetRevision: q.DatasetRevision,
            SourceType: q.SourceType,
            QuestionCount: q.Questions.Count,
            RespondentCount: respCounts.GetValueOrDefault(q.Id),
            Variables: q.Questions
                .OrderBy(qn => qn.DisplayOrder)
                .Select(qn => new QuestionnaireVariableContextDto(
                    qn.VariableCode,
                    qn.QuestionText,
                    qn.QuestionType,
                    qn.Mappings.Where(m => m.ResearchObjectiveId.HasValue).Select(m => m.ResearchObjectiveId!.Value).Distinct().ToList(),
                    qn.Mappings.Where(m => m.ResearchQuestionId.HasValue).Select(m => m.ResearchQuestionId!.Value).Distinct().ToList(),
                    qn.Mappings.FirstOrDefault(m => m.TemplateSectionId.HasValue)?.TemplateSectionId))
                .ToList(),
            LastSyncedUtc: q.LastSyncedUtc,
            SyncStatus: q.LastSyncStatus) { IsSimulated = QuestionnaireClassification.IsSimulated(q), Population = q.TargetPopulation, Purpose = q.ResearchPurpose }).ToList();
    }

    internal static (string? CleanedValue, bool IsMissing, string? Warning) ValidateAndCleanValue(
        QuestionnaireQuestion question,
        string? rawValue,
        string? explicitCleanedValue)
    {
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            var reqWarn = question.IsRequired ? $"Missing required response for {question.VariableCode}." : null;
            return (null, true, reqWarn);
        }

        var trimmed = (explicitCleanedValue ?? rawValue).Trim();
        switch (question.QuestionType)
        {
            case QuestionnaireQuestionType.YesNo:
                if (trimmed.Equals("yes", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("true", StringComparison.OrdinalIgnoreCase) || trimmed == "1" || trimmed.Equals("y", StringComparison.OrdinalIgnoreCase))
                    return ("Yes", false, null);
                if (trimmed.Equals("no", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("false", StringComparison.OrdinalIgnoreCase) || trimmed == "0" || trimmed.Equals("n", StringComparison.OrdinalIgnoreCase))
                    return ("No", false, null);
                return (trimmed, false, $"Expected Yes or No for {question.VariableCode}, got '{trimmed}'.");

            case QuestionnaireQuestionType.Numeric:
                if (double.TryParse(trimmed, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var num))
                    return (num.ToString(CultureInfo.InvariantCulture), false, null);
                return (trimmed, false, $"Expected numeric value for {question.VariableCode}, got '{trimmed}'.");

            case QuestionnaireQuestionType.Date:
                if (DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt))
                    return (dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), false, null);
                return (trimmed, false, $"Expected valid date for {question.VariableCode}, got '{trimmed}'.");

            case QuestionnaireQuestionType.LikertScale:
                var min = question.ScaleMin ?? 1;
                var max = question.ScaleMax ?? 5;
                if (int.TryParse(trimmed, out var score) && score >= min && score <= max)
                    return (score.ToString(CultureInfo.InvariantCulture), false, null);
                var matchedLikert = question.Options.FirstOrDefault(o =>
                    o.Label.Equals(trimmed, StringComparison.OrdinalIgnoreCase) ||
                    o.Label.StartsWith(trimmed + " ", StringComparison.OrdinalIgnoreCase));
                if (matchedLikert is not null)
                    return (matchedLikert.Label, false, null);
                return (trimmed, false, $"Value '{trimmed}' does not match configured Likert scale ({min}-{max}) for {question.VariableCode}.");

            case QuestionnaireQuestionType.SingleChoice:
                if (question.Options.Count > 0)
                {
                    var match = question.Options.FirstOrDefault(o => o.Label.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
                    if (match is not null) return (match.Label, false, null);
                    return (trimmed, false, $"Value '{trimmed}' is not among configured options for {question.VariableCode}.");
                }
                return (trimmed, false, null);

            case QuestionnaireQuestionType.MultipleChoice:
                var parts = trimmed.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (question.Options.Count > 0)
                {
                    var optSet = question.Options.Select(o => o.Label).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var invalid = parts.Where(p => !optSet.Contains(p)).ToList();
                    if (invalid.Count > 0)
                    {
                        return (string.Join("; ", parts), false, $"Unrecognized option(s) for {question.VariableCode}: {string.Join(", ", invalid)}.");
                    }
                }
                return (string.Join("; ", parts), false, null);

            default:
                return (trimmed, false, null);
        }
    }

    internal static void FlagPotentialDuplicateRespondents(ResearchQuestionnaire entity)
    {
        var orderedQuestionIds = entity.Questions.OrderBy(q => q.DisplayOrder).Select(q => q.Id).ToList();
        var signatureCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var signatures = new Dictionary<Guid, string>();

        foreach (var r in entity.Respondents)
        {
            var valMap = r.Values.ToDictionary(v => v.QuestionId, v => (v.CleanedValue ?? v.RawValue ?? string.Empty).Trim());
            var nonEmpty = orderedQuestionIds.Count(id => valMap.TryGetValue(id, out var v) && !string.IsNullOrWhiteSpace(v));
            if (nonEmpty == 0)
            {
                r.IsPotentialDuplicate = false;
                continue;
            }

            var sig = string.Join("|", orderedQuestionIds.Select(id => valMap.GetValueOrDefault(id, string.Empty)));
            signatures[r.Id] = sig;
            signatureCounts[sig] = signatureCounts.GetValueOrDefault(sig) + 1;
        }

        foreach (var r in entity.Respondents)
        {
            r.IsPotentialDuplicate = signatures.TryGetValue(r.Id, out var sig) && signatureCounts[sig] > 1;
        }
    }

    private static string GenerateUniqueCode(HashSet<string> usedCodes, ref int seq)
    {
        while (true)
        {
            var candidate = $"R-{seq:D3}";
            seq++;
            if (usedCodes.Add(candidate))
            {
                return candidate;
            }
        }
    }

    private async Task<(Guid ResearcherId, bool IsArchived)> EnsureAuthorizedAsync(
        Guid workspaceId,
        bool requireEditable,
        CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        }

        await workspaceService.EnsureAuthorizedOwnerAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var status = await db.Workspaces
            .AsNoTracking()
            .Where(w => w.Id == workspaceId)
            .Select(w => w.Status)
            .FirstAsync(cancellationToken)
            .ConfigureAwait(false);

        if (requireEditable && status == WorkspaceStatus.Archived)
        {
            throw new InvalidOperationException("Archived workspaces are read-only. Restore the workspace before modifying questionnaires or datasets.");
        }

        return (currentUser.ResearcherId.Value, status == WorkspaceStatus.Archived);
    }

    private static async Task<ResearchQuestionnaire?> LoadGraphAsync(
        ScholarDbContext db,
        Guid workspaceId,
        Guid researcherId,
        Guid questionnaireId,
        bool asNoTracking,
        CancellationToken cancellationToken)
    {
        IQueryable<ResearchQuestionnaire> query = db.ResearchQuestionnaires
            .Include(q => q.Questions)
                .ThenInclude(qn => qn.Options)
            .Include(q => q.Questions)
                .ThenInclude(qn => qn.Mappings)
            .Include(q => q.Respondents)
                .ThenInclude(r => r.Values)
            .Include(q => q.Revisions)
            .AsSplitQuery();

        if (asNoTracking) query = query.AsNoTracking();

        return await query.FirstOrDefaultAsync(
            q => q.Id == questionnaireId && q.WorkspaceId == workspaceId && q.ResearcherId == researcherId,
            cancellationToken).ConfigureAwait(false);
    }

    internal static QuestionnaireDetailDto MapDetail(ResearchQuestionnaire entity, bool isArchived)
    {
        var questions = entity.Questions
            .OrderBy(q => q.DisplayOrder)
            .Select(q => new QuestionnaireQuestionDto(
                q.Id, q.SectionTitle, q.VariableCode, q.QuestionText, q.QuestionType,
                q.IsRequired, q.DisplayOrder, q.ScaleMin, q.ScaleMax, q.ScaleMinLabel, q.ScaleMaxLabel,
                q.OriginalColumnHeader,
                q.Options.OrderBy(o => o.DisplayOrder).Select(o => new QuestionnaireQuestionOptionDto(o.Id, o.Label, o.NumericValue, o.DisplayOrder)).ToList(),
                q.Mappings.Select(m => new QuestionnaireMappingDto(m.Id, m.QuestionId, m.ResearchObjectiveId, m.ResearchQuestionId, m.TemplateSectionId, m.MappingNotes)).ToList())
            { FieldRole = QuestionnaireClassification.Role(q), ClassificationConfidence = q.ClassificationConfidence > 0 ? q.ClassificationConfidence : QuestionnaireClassification.Suggest(q.QuestionText).Confidence,
              ClassificationConfirmed = q.ClassificationConfirmed, MappingStatus = q.MappingStatus, MappingConfidence = q.MappingConfidence })
            .ToList();

        var respondents = entity.Respondents
            .OrderBy(r => r.SourceRowNumber ?? int.MaxValue)
            .ThenBy(r => r.CreatedUtc)
            .ThenBy(r => r.RespondentCode, StringComparer.Ordinal)
            .Select(r => new QuestionnaireRespondentDto(
                r.Id, r.RespondentCode, r.SubmittedTimestampUtc, r.SourceRowNumber, r.IsPotentialDuplicate,
                r.Values.Select(v => new QuestionnaireResponseValueDto(v.Id, v.QuestionId, v.RawValue, v.CleanedValue, v.IsMissing, v.ValidationWarning, v.HasUserCleanedOverride, v.SyncConflictNote)).ToList(),
                r.CreatedUtc, r.UpdatedUtc, r.ExternalResponseId, r.ContributorLabel, r.IsRemoteDeletedPendingReview))
            .ToList();

        var revisions = entity.Revisions
            .OrderByDescending(rev => rev.RevisionNumber)
            .Select(rev => new DatasetRevisionDto(rev.Id, rev.RevisionNumber, rev.SourceType, rev.OriginalFileName, rev.FileContentHash, rev.WorksheetName, rev.ImportedRowCount, rev.Summary, rev.CreatedUtc, rev.ContributorLabel, rev.ExternalResourceId))
            .ToList();

        var requiredQIds = questions.Where(q => q.IsRequired).Select(q => q.Id).ToHashSet();
        var missingReq = 0;
        var invalidCells = 0;
        var warnings = new List<string>();

        foreach (var r in respondents)
        {
            var valByQ = r.Values.ToDictionary(v => v.QuestionId);
            foreach (var qId in requiredQIds)
            {
                if (!valByQ.TryGetValue(qId, out var val) || val.IsMissing) missingReq++;
            }
            foreach (var v in r.Values)
            {
                if (!string.IsNullOrWhiteSpace(v.ValidationWarning) && !v.IsMissing) invalidCells++;
            }
        }

        var dupCount = respondents.Count(r => r.IsPotentialDuplicate);
        if (missingReq > 0) warnings.Add($"{missingReq} required response cell(s) are missing.");
        if (invalidCells > 0) warnings.Add($"{invalidCells} response cell(s) have type or option validation warnings.");
        if (dupCount > 0) warnings.Add($"{dupCount} respondent row(s) are flagged as potential duplicates.");

        var validation = new DatasetValidationSummaryDto(
            respondents.Count, questions.Count, missingReq, invalidCells, dupCount, warnings);

        return new QuestionnaireDetailDto(
            entity.Id, entity.WorkspaceId, entity.Title, entity.Description, entity.Status,
            entity.SourceType, entity.DatasetRevision, entity.OriginalSourceFileName, entity.OriginalSourceFileHash,
            entity.SourceWorksheetName, isArchived, questions, respondents, revisions, validation,
            entity.CreatedUtc, entity.UpdatedUtc,
            entity.ExternalResourceId, entity.LastSyncedUtc, entity.LastSyncStatus, entity.LastSyncError,
            entity.IsSharedExternalResource, entity.ConnectedGoogleAccountEmail, entity.ExternalRowIdentityColumn) { TargetPopulation = entity.TargetPopulation, ResearchPurpose = entity.ResearchPurpose, IsSimulated = QuestionnaireClassification.IsSimulated(entity) };
    }

    private static string? Clean(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var t = value.Trim();
        return t.Length > maxLength ? t[..maxLength] : t;
    }
}
