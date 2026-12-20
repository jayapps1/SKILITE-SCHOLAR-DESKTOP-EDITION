using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.ResearchStarter;

/// <summary>
/// Persists Research Starter drafts, objectives, questions, dynamic custom fields and writing preferences
/// with strict researcher ownership checks, per-workspace save serialization, optimistic concurrency,
/// workspace title synchronization, and cache invalidation.
/// </summary>
public sealed class ResearchStarterService(
    IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser,
    IWorkspaceService workspaceService,
    IMemoryCacheService memoryCache,
    TimeProvider timeProvider,
    ILogger<ResearchStarterService> logger) : IResearchStarterService
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _workspaceSaveLocks = new();

    public async Task<ResearchStarterDto?> GetForWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var cacheKey = BuildStarterCacheKey(workspaceId);

        var cached = await memoryCache.GetOrCreateAsync(
            cacheKey,
            async ct =>
            {
                await using var context = await contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
                var workspace = await context.Workspaces
                    .AsNoTracking()
                    .SingleOrDefaultAsync(w => w.Id == workspaceId && w.OwnerResearcherId == researcherId, ct)
                    .ConfigureAwait(false);

                if (workspace is null)
                {
                    return (ResearchStarterDto?)null;
                }

                var starter = await LoadGraphAsync(context, workspaceId, asNoTracking: true, ct).ConfigureAwait(false);
                return starter is null ? null : ToDto(starter, workspace.Status == WorkspaceStatus.Archived);
            },
            new MemoryCacheEntryOptions
            {
                ResearcherId = researcherId,
                WorkspaceId = workspaceId,
                AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10),
                Size = 3
            },
            cancellationToken).ConfigureAwait(false);

        EnsureStillSameResearcher(researcherId);
        return cached;
    }

    public async Task<ResearchStarterDto> CreateOrGetDraftAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var gate = _workspaceSaveLocks.GetOrAdd(workspaceId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureStillSameResearcher(researcherId);
            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

            var workspace = await context.Workspaces
                .SingleOrDefaultAsync(w => w.Id == workspaceId && w.OwnerResearcherId == researcherId, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("Workspace not found or not owned by the active researcher.");

            var existing = await LoadGraphAsync(context, workspaceId, asNoTracking: true, cancellationToken).ConfigureAwait(false);
            if (existing is not null)
            {
                return ToDto(existing, workspace.Status == WorkspaceStatus.Archived);
            }

            if (workspace.Status == WorkspaceStatus.Archived)
            {
                throw new InvalidOperationException("Cannot start a new Research Starter in an archived workspace. Restore the workspace first.");
            }

            var starter = Domain.ResearchStarter.ResearchStarter.SeedFromWorkspace(workspace, timeProvider.GetUtcNow().UtcDateTime);
            context.ResearchStarters.Add(starter);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            EnsureStillSameResearcher(researcherId);
            InvalidateStarterCaches(researcherId, workspaceId);
            logger.LogInformation("Created Research Starter {StarterId} for workspace {WorkspaceId}", starter.Id, workspaceId);
            return ToDto(starter, isWorkspaceArchived: false);
        }
        finally
        {
            gate.Release();
        }
    }

    public Task<ResearchStarterDto> SaveDraftAsync(
        Guid workspaceId,
        SaveResearchStarterRequest request,
        CancellationToken cancellationToken = default) =>
        SaveInternalAsync(workspaceId, request, markReady: false, cancellationToken);

    public Task<ResearchStarterDto> MarkReadyAsync(
        Guid workspaceId,
        SaveResearchStarterRequest request,
        CancellationToken cancellationToken = default) =>
        SaveInternalAsync(workspaceId, request, markReady: true, cancellationToken);

    public async Task<ResearchStarterDto> ReopenAsDraftAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var gate = _workspaceSaveLocks.GetOrAdd(workspaceId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureStillSameResearcher(researcherId);
            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

            var workspace = await context.Workspaces
                .SingleAsync(w => w.Id == workspaceId && w.OwnerResearcherId == researcherId, cancellationToken)
                .ConfigureAwait(false);

            if (workspace.Status == WorkspaceStatus.Archived)
            {
                throw new InvalidOperationException("Archived workspaces are read-only. Restore the workspace before editing.");
            }

            var starter = await LoadGraphAsync(context, workspaceId, asNoTracking: false, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Research Starter has not been created for this workspace.");

            starter.Status = ResearchStarterStatus.Draft;
            starter.ConcurrencyVersion++;
            starter.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            EnsureStillSameResearcher(researcherId);
            InvalidateStarterCaches(researcherId, workspaceId);
            return ToDto(starter, isWorkspaceArchived: false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<ResearchStarterStatus> GetStatusAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var status = await context.ResearchStarters
            .AsNoTracking()
            .Where(s => s.WorkspaceId == workspaceId && s.Workspace!.OwnerResearcherId == researcherId)
            .Select(s => (ResearchStarterStatus?)s.Status)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        return status ?? ResearchStarterStatus.NotStarted;
    }

    private async Task<ResearchStarterDto> SaveInternalAsync(
        Guid workspaceId,
        SaveResearchStarterRequest request,
        bool markReady,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var researcherId = await EnsureAuthorizedWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);

        ValidateCustomFieldDefinitionsAndValues(request.CustomFields, enforceRequiredValues: markReady);

        var gate = _workspaceSaveLocks.GetOrAdd(workspaceId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureStillSameResearcher(researcherId);
            var utcNow = timeProvider.GetUtcNow().UtcDateTime;

            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            await using var tx = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            var workspace = await context.Workspaces
                .SingleOrDefaultAsync(w => w.Id == workspaceId && w.OwnerResearcherId == researcherId, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("Workspace not found or not owned by the active researcher.");

            if (workspace.Status == WorkspaceStatus.Archived)
            {
                throw new InvalidOperationException("Archived workspaces are read-only. Restore the workspace before editing the Research Starter.");
            }

            var starter = await LoadGraphAsync(context, workspaceId, asNoTracking: false, cancellationToken).ConfigureAwait(false);
            if (starter is null)
            {
                starter = Domain.ResearchStarter.ResearchStarter.SeedFromWorkspace(workspace, utcNow);
                context.ResearchStarters.Add(starter);
            }
            else if (request.ExpectedConcurrencyVersion > 0 && starter.ConcurrencyVersion != request.ExpectedConcurrencyVersion)
            {
                throw new ResearchStarterConcurrencyException(
                    "The Research Starter was updated by another operation. Reload the latest draft before saving.");
            }

            var validatedTitle = Workspace.ValidateTitle(request.ProjectTitle);
            var titleChanged = !string.Equals(workspace.Title, validatedTitle, StringComparison.Ordinal);

            starter.ProjectTitle = validatedTitle;
            starter.ProjectDescription = Clean(request.ProjectDescription, 4000);
            starter.ProjectType = Clean(request.ProjectType, 120);
            starter.TargetUsers = Clean(request.TargetUsers, 1000);
            starter.ProposedSolution = Clean(request.ProposedSolution, 4000);

            starter.ProblemDescription = Clean(request.ProblemDescription, 4000);
            starter.ExistingSituation = Clean(request.ExistingSituation, 3000);
            starter.CurrentChallenges = Clean(request.CurrentChallenges, 3000);
            starter.AffectedStakeholders = Clean(request.AffectedStakeholders, 1000);
            starter.ProposedImprovement = Clean(request.ProposedImprovement, 3000);
            starter.Significance = Clean(request.Significance, 3000);

            starter.ResearchAim = Clean(request.ResearchAim, 2000);
            starter.Scope = Clean(request.Scope, 3000);
            starter.Limitations = Clean(request.Limitations, 3000);
            starter.Assumptions = Clean(request.Assumptions, 3000);
            starter.ExpectedOutcomes = Clean(request.ExpectedOutcomes, 3000);

            starter.LastCompletedStep = Math.Clamp(request.LastCompletedStep, 1, 6);

            if (request.ExtendedProfile is { } ext)
            {
                starter.BackgroundOfStudy = Clean(ext.BackgroundOfStudy, 4000);
                starter.Delimitations = Clean(ext.Delimitations, 2500);
                starter.StudyArea = Clean(ext.StudyArea, 600);
                starter.TargetPopulation = Clean(ext.TargetPopulation, 600);
                starter.ResearchMethodology = Clean(ext.ResearchMethodology, 2500);
                starter.DataCollectionMethods = Clean(ext.DataCollectionMethods, 2000);
                starter.SoftwareDevelopmentMethodology = Clean(ext.SoftwareDevelopmentMethodology, 1500);
                starter.TechnologyStack = Clean(ext.TechnologyStack, 1500);
                starter.SystemArchitecture = Clean(ext.SystemArchitecture, 2500);
                starter.FunctionalRequirementsSummary = Clean(ext.FunctionalRequirementsSummary, 3000);
                starter.NonFunctionalRequirementsSummary = Clean(ext.NonFunctionalRequirementsSummary, 3000);
                starter.ImplementationStatus = Enum.IsDefined(ext.ImplementationStatus) ? ext.ImplementationStatus : ProjectImplementationStatus.Proposed;
                starter.ImplementationEvaluationNotes = Clean(ext.ImplementationEvaluationNotes, 3000);
                starter.ProjectInstitution = Clean(ext.ProjectInstitution, 240);
                starter.ProjectDepartment = Clean(ext.ProjectDepartment, 240);
                starter.ProjectProgramme = Clean(ext.ProjectProgramme, 240);
                starter.ProjectAcademicLevel = Clean(ext.ProjectAcademicLevel, 120);
                starter.PreferredCitationStyle = Clean(ext.PreferredCitationStyle, 60);
            }

            var wp = request.WritingPreferences ?? WritingPreferencesDto.Default;
            starter.WritingPreferences.PreferredLanguage = string.IsNullOrWhiteSpace(wp.PreferredLanguage)
                ? "English"
                : Clean(wp.PreferredLanguage, ResearchWritingPreferences.MaxLanguageLength)!;
            starter.WritingPreferences.WritingStyle = Enum.IsDefined(wp.WritingStyle)
                ? wp.WritingStyle
                : WritingStylePreference.NaturalAcademic;
            starter.WritingPreferences.SpellingConvention = Enum.IsDefined(wp.SpellingConvention)
                ? wp.SpellingConvention
                : EnglishSpellingConvention.British;
            starter.WritingPreferences.ExplanationDepth = Enum.IsDefined(wp.ExplanationDepth)
                ? wp.ExplanationDepth
                : ExplanationDepthPreference.Balanced;
            starter.WritingPreferences.AdditionalInstructions = Clean(wp.AdditionalInstructions, ResearchWritingPreferences.MaxInstructionsLength);

            // Replace child collections inside the transaction while preserving stable GUIDs.
            SyncObjectives(context, starter, request.Objectives, utcNow);
            SyncQuestions(context, starter, request.Questions, utcNow);
            SyncCustomFields(context, starter, request.CustomFields, utcNow);

            if (markReady)
            {
                var readiness = starter.EvaluateReadiness();
                if (!readiness.IsReady)
                {
                    throw new InvalidOperationException(
                        "Research Starter cannot be marked Ready yet. Missing: " + string.Join(" ", readiness.MissingRequirements));
                }

                starter.Status = ResearchStarterStatus.Ready;
            }
            else if (starter.Status == ResearchStarterStatus.Ready && !starter.EvaluateReadiness().IsReady)
            {
                // Keep status honest if a previously Ready starter drops a required core item.
                starter.Status = ResearchStarterStatus.Draft;
            }

            // Synchronize workspace title atomically so the workspace and starter never hold contradictory titles.
            if (titleChanged)
            {
                workspace.UpdateDetails(validatedTitle, workspace.ShortDescription, workspace.ResearchMode, utcNow);
            }

            starter.ContextRevision++;
            starter.ConcurrencyVersion++;
            starter.UpdatedUtc = utcNow;

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            EnsureStillSameResearcher(researcherId);
            InvalidateStarterCaches(researcherId, workspaceId);

            if (titleChanged)
            {
                memoryCache.Remove("workspaces:all", researcherId: researcherId);
                await workspaceService.SyncWorkspaceContextAsync(restoreLastOpened: false, cancellationToken).ConfigureAwait(false);
            }

            logger.LogInformation(
                "Saved Research Starter for workspace {WorkspaceId} (status: {Status}, revision: {Revision})",
                workspaceId, starter.Status, starter.ContextRevision);

            return ToDto(starter, isWorkspaceArchived: false);
        }
        finally
        {
            gate.Release();
        }
    }

    private static void SyncObjectives(
        ScholarDbContext context,
        Domain.ResearchStarter.ResearchStarter starter,
        IReadOnlyList<ResearchObjectiveDto> incoming,
        DateTime utcNow)
    {
        var existingById = starter.Objectives.ToDictionary(o => o.Id);
        var incomingClean = incoming
            .Where(o => !string.IsNullOrWhiteSpace(o.Statement))
            .Select((o, idx) => new { Dto = o, Order = idx })
            .ToList();

        var keepIds = incomingClean.Select(x => x.Dto.Id).Where(id => id != Guid.Empty).ToHashSet();
        foreach (var toRemove in starter.Objectives.Where(o => !keepIds.Contains(o.Id)).ToList())
        {
            starter.Objectives.Remove(toRemove);
            context.ResearchObjectives.Remove(toRemove);
        }

        foreach (var item in incomingClean)
        {
            var statement = Clean(item.Dto.Statement, ResearchObjective.MaxStatementLength)!;
            var category = Clean(item.Dto.Category, ResearchObjective.MaxCategoryLength);

            if (item.Dto.Id != Guid.Empty && existingById.TryGetValue(item.Dto.Id, out var existing))
            {
                existing.Statement = statement;
                existing.Category = category;
                existing.DisplayOrder = item.Order;
                existing.UpdatedUtc = utcNow;
            }
            else
            {
                var created = new ResearchObjective
                {
                    Id = item.Dto.Id == Guid.Empty ? Guid.NewGuid() : item.Dto.Id,
                    ResearchStarterId = starter.Id,
                    Statement = statement,
                    Category = category,
                    DisplayOrder = item.Order,
                    CreatedUtc = utcNow,
                    UpdatedUtc = utcNow
                };
                starter.Objectives.Add(created);
                context.ResearchObjectives.Add(created);
            }
        }
    }

    private static void SyncQuestions(
        ScholarDbContext context,
        Domain.ResearchStarter.ResearchStarter starter,
        IReadOnlyList<ResearchQuestionDto> incoming,
        DateTime utcNow)
    {
        var validObjectiveIds = starter.Objectives.Select(o => o.Id).ToHashSet();
        var existingById = starter.Questions.ToDictionary(q => q.Id);
        var incomingClean = incoming
            .Where(q => !string.IsNullOrWhiteSpace(q.QuestionText))
            .Select((q, idx) => new { Dto = q, Order = idx })
            .ToList();

        var keepIds = incomingClean.Select(x => x.Dto.Id).Where(id => id != Guid.Empty).ToHashSet();
        foreach (var toRemove in starter.Questions.Where(q => !keepIds.Contains(q.Id)).ToList())
        {
            starter.Questions.Remove(toRemove);
            context.ResearchQuestions.Remove(toRemove);
        }

        foreach (var item in incomingClean)
        {
            var text = Clean(item.Dto.QuestionText, ResearchQuestion.MaxQuestionLength)!;
            var linked = (item.Dto.RelatedObjectiveIds ?? []).Where(validObjectiveIds.Contains).ToList();

            if (item.Dto.Id != Guid.Empty && existingById.TryGetValue(item.Dto.Id, out var existing))
            {
                existing.QuestionText = text;
                existing.DisplayOrder = item.Order;
                existing.SetRelatedObjectiveIds(linked);
                existing.UpdatedUtc = utcNow;
            }
            else
            {
                var created = new ResearchQuestion
                {
                    Id = item.Dto.Id == Guid.Empty ? Guid.NewGuid() : item.Dto.Id,
                    ResearchStarterId = starter.Id,
                    QuestionText = text,
                    DisplayOrder = item.Order,
                    CreatedUtc = utcNow,
                    UpdatedUtc = utcNow
                };
                created.SetRelatedObjectiveIds(linked);
                starter.Questions.Add(created);
                context.ResearchQuestions.Add(created);
            }
        }
    }

    private static void SyncCustomFields(
        ScholarDbContext context,
        Domain.ResearchStarter.ResearchStarter starter,
        IReadOnlyList<ResearchCustomFieldDto> incoming,
        DateTime utcNow)
    {
        var existingById = starter.CustomFields.ToDictionary(f => f.Id);
        var keepIds = incoming.Select(f => f.Id).Where(id => id != Guid.Empty).ToHashSet();

        foreach (var toRemove in starter.CustomFields.Where(f => !keepIds.Contains(f.Id)).ToList())
        {
            starter.CustomFields.Remove(toRemove);
            context.ResearchCustomFields.Remove(toRemove);
        }

        for (var i = 0; i < incoming.Count; i++)
        {
            var dto = incoming[i];
            var name = Clean(dto.Name, ResearchCustomField.MaxNameLength)!;
            var normalized = ResearchCustomField.NormalizeFieldName(name);
            var optionLabels = dto.Options
                .Where(o => !string.IsNullOrWhiteSpace(o.Label))
                .Select(o => o.Label.Trim())
                .ToList();

            var valueValidation = CustomFieldValueValidator.ValidateAndNormalize(
                dto.FieldType, dto.SerializedValue, isRequired: false, optionLabels);

            ResearchCustomField entity;
            if (dto.Id != Guid.Empty && existingById.TryGetValue(dto.Id, out var existing))
            {
                entity = existing;
                entity.Name = name;
                entity.NormalizedName = normalized;
                entity.Description = Clean(dto.Description, ResearchCustomField.MaxDescriptionLength);
                entity.FieldType = dto.FieldType;
                entity.SerializedValue = valueValidation.NormalizedValue;
                entity.DefaultValue = Clean(dto.DefaultValue, ResearchCustomField.MaxSerializedValueLength);
                entity.IsRequired = dto.IsRequired;
                entity.DisplayOrder = i;
                entity.IncludeInAiContext = dto.IncludeInAiContext;
                entity.TargetTemplateSectionId = dto.TargetTemplateSectionId;
                entity.Status = dto.Status;
                entity.UpdatedUtc = utcNow;

                foreach (var oldOpt in entity.Options.ToList())
                {
                    entity.Options.Remove(oldOpt);
                    context.ResearchCustomFieldOptions.Remove(oldOpt);
                }
            }
            else
            {
                entity = new ResearchCustomField
                {
                    Id = dto.Id == Guid.Empty ? Guid.NewGuid() : dto.Id,
                    ResearchStarterId = starter.Id,
                    Name = name,
                    NormalizedName = normalized,
                    Description = Clean(dto.Description, ResearchCustomField.MaxDescriptionLength),
                    FieldType = dto.FieldType,
                    SerializedValue = valueValidation.NormalizedValue,
                    DefaultValue = Clean(dto.DefaultValue, ResearchCustomField.MaxSerializedValueLength),
                    IsRequired = dto.IsRequired,
                    DisplayOrder = i,
                    IncludeInAiContext = dto.IncludeInAiContext,
                    TargetTemplateSectionId = dto.TargetTemplateSectionId,
                    Status = dto.Status,
                    CreatedUtc = utcNow,
                    UpdatedUtc = utcNow
                };
                starter.CustomFields.Add(entity);
                context.ResearchCustomFields.Add(entity);
            }

            for (var j = 0; j < optionLabels.Count; j++)
            {
                var opt = new ResearchCustomFieldOption
                {
                    Id = Guid.NewGuid(),
                    CustomFieldId = entity.Id,
                    Label = Clean(optionLabels[j], ResearchCustomFieldOption.MaxLabelLength)!,
                    DisplayOrder = j
                };
                entity.Options.Add(opt);
                context.ResearchCustomFieldOptions.Add(opt);
            }
        }
    }

    private static void ValidateCustomFieldDefinitionsAndValues(IReadOnlyList<ResearchCustomFieldDto> fields, bool enforceRequiredValues)
    {
        if (fields.Count > ResearchCustomField.MaxFieldsPerStarter)
        {
            throw new ArgumentException($"A Research Starter can have at most {ResearchCustomField.MaxFieldsPerStarter} custom fields.");
        }

        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            if (string.IsNullOrWhiteSpace(field.Name))
            {
                throw new ArgumentException("Every custom field must have a name.");
            }

            var normalized = ResearchCustomField.NormalizeFieldName(field.Name);
            if (!seenNames.Add(normalized))
            {
                throw new ArgumentException($"Duplicate custom field name \"{field.Name.Trim()}\". Field names must be unique within a Research Starter.");
            }

            if (!Enum.IsDefined(field.FieldType))
            {
                throw new ArgumentException($"Unsupported field type for \"{field.Name}\".");
            }

            var options = field.Options.Where(o => !string.IsNullOrWhiteSpace(o.Label)).Select(o => o.Label.Trim()).ToList();
            if (options.Count > ResearchCustomField.MaxOptionsPerField)
            {
                throw new ArgumentException($"Custom field \"{field.Name}\" exceeds the maximum of {ResearchCustomField.MaxOptionsPerField} options.");
            }

            if (field.FieldType is CustomFieldType.SingleChoice or CustomFieldType.MultipleChoice && options.Count == 0)
            {
                throw new ArgumentException($"Choice field \"{field.Name}\" must define at least one option.");
            }

            var check = CustomFieldValueValidator.ValidateAndNormalize(
                field.FieldType,
                field.SerializedValue,
                isRequired: enforceRequiredValues && field.IsRequired && field.Status == CustomFieldStatus.Active,
                options);

            if (!check.IsValid)
            {
                throw new ArgumentException($"Custom field \"{field.Name}\": {check.ErrorMessage}");
            }
        }
    }

    private async Task<Guid> EnsureAuthorizedWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        }

        await workspaceService.EnsureAuthorizedOwnerAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        return currentUser.ResearcherId.Value;
    }

    private void EnsureStillSameResearcher(Guid expectedResearcherId)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || currentUser.ResearcherId != expectedResearcherId)
        {
            throw new UnauthorizedAccessException("Researcher session changed or locked before the operation completed.");
        }
    }

    private void InvalidateStarterCaches(Guid researcherId, Guid workspaceId)
    {
        memoryCache.Remove(BuildStarterCacheKey(workspaceId), workspaceId: workspaceId, researcherId: researcherId);
        memoryCache.InvalidateWorkspace(workspaceId);
    }

    private static string BuildStarterCacheKey(Guid workspaceId) => $"research-starter:{workspaceId:N}";

    private static async Task<Domain.ResearchStarter.ResearchStarter?> LoadGraphAsync(
        ScholarDbContext context,
        Guid workspaceId,
        bool asNoTracking,
        CancellationToken cancellationToken)
    {
        IQueryable<Domain.ResearchStarter.ResearchStarter> query = context.ResearchStarters
            .Include(s => s.Objectives)
            .Include(s => s.Questions)
            .Include(s => s.CustomFields)
                .ThenInclude(f => f.Options)
            .AsSplitQuery();

        if (asNoTracking)
        {
            query = query.AsNoTracking();
        }

        return await query.SingleOrDefaultAsync(s => s.WorkspaceId == workspaceId, cancellationToken).ConfigureAwait(false);
    }

    private static ResearchStarterDto ToDto(Domain.ResearchStarter.ResearchStarter entity, bool isWorkspaceArchived)
    {
        var objectives = entity.Objectives
            .OrderBy(o => o.DisplayOrder)
            .Select(o => new ResearchObjectiveDto(o.Id, o.Statement, o.Category, o.DisplayOrder))
            .ToList();

        var questions = entity.Questions
            .OrderBy(q => q.DisplayOrder)
            .Select(q => new ResearchQuestionDto(q.Id, q.QuestionText, q.DisplayOrder, q.GetRelatedObjectiveIds()))
            .ToList();

        var fields = entity.CustomFields
            .OrderBy(f => f.DisplayOrder)
            .Select(f => new ResearchCustomFieldDto(
                f.Id,
                f.Name,
                f.Description,
                f.FieldType,
                f.SerializedValue,
                f.DefaultValue,
                f.IsRequired,
                f.DisplayOrder,
                f.IncludeInAiContext,
                f.Status,
                f.Options.OrderBy(o => o.DisplayOrder)
                    .Select(o => new ResearchCustomFieldOptionDto(o.Id, o.Label, o.DisplayOrder))
                    .ToList(),
                f.TargetTemplateSectionId))
            .ToList();

        var wp = entity.WritingPreferences ?? ResearchWritingPreferences.CreateDefault();
        var writingDto = new WritingPreferencesDto(
            wp.PreferredLanguage,
            wp.WritingStyle,
            wp.SpellingConvention,
            wp.ExplanationDepth,
            wp.AdditionalInstructions);

        return new ResearchStarterDto(
            entity.Id,
            entity.WorkspaceId,
            entity.ProjectTitle,
            entity.ProjectDescription,
            entity.ProjectType,
            entity.TargetUsers,
            entity.ProposedSolution,
            entity.ProblemDescription,
            entity.ExistingSituation,
            entity.CurrentChallenges,
            entity.AffectedStakeholders,
            entity.ProposedImprovement,
            entity.Significance,
            entity.ResearchAim,
            entity.Scope,
            entity.Limitations,
            entity.Assumptions,
            entity.ExpectedOutcomes,
            entity.LastCompletedStep,
            entity.Status,
            entity.ContextRevision,
            entity.ConcurrencyVersion,
            isWorkspaceArchived,
            entity.CreatedUtc,
            entity.UpdatedUtc,
            writingDto,
            objectives,
            questions,
            fields,
            entity.EvaluateReadiness(),
            new ResearchStarterExtendedProfileDto(
                entity.BackgroundOfStudy,
                entity.Delimitations,
                entity.StudyArea,
                entity.TargetPopulation,
                entity.ResearchMethodology,
                entity.DataCollectionMethods,
                entity.SoftwareDevelopmentMethodology,
                entity.TechnologyStack,
                entity.SystemArchitecture,
                entity.FunctionalRequirementsSummary,
                entity.NonFunctionalRequirementsSummary,
                entity.ImplementationStatus,
                entity.ImplementationEvaluationNotes,
                entity.ProjectInstitution,
                entity.ProjectDepartment,
                entity.ProjectProgramme,
                entity.ProjectAcademicLevel,
                entity.PreferredCitationStyle));
    }

    private static string? Clean(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length > maxLength ? trimmed[..maxLength] : trimmed;
    }
}
