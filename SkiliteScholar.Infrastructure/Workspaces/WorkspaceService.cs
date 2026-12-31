using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Workspaces;

/// <summary>
/// Ownership-enforced workspace lifecycle service backed by SQLite, researcher-scoped filesystem
/// storage and bounded researcher-isolated memory caching.
/// </summary>
public sealed class WorkspaceService(
    IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser,
    IWorkspaceContext workspaceContext,
    IWorkspaceStorageService storageService,
    IAuthenticationService authenticationService,
    IMemoryCacheService memoryCache,
    IDiskCacheService diskCache,
    TimeProvider timeProvider,
    ILogger<WorkspaceService> logger) : IWorkspaceService
{
    private const string WorkspaceListCacheKey = "workspaces:all";
    private static readonly ConcurrentDictionary<Guid, byte> ActiveDeletions = new();

    public async Task<WorkspaceDeletionImpactDto?> GetDeletionImpactAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var ownerId = RequireAuthorizedResearcherId();
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await context.Workspaces
            .AsNoTracking()
            .SingleOrDefaultAsync(w => w.Id == workspaceId && w.OwnerResearcherId == ownerId, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null) return null;

        var docIds = await context.ResearchDocuments.AsNoTracking()
            .Where(d => d.WorkspaceId == workspaceId)
            .Select(d => d.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var sectionCount = docIds.Count == 0
            ? 0
            : await context.ResearchDocumentSections.AsNoTracking()
                .CountAsync(s => docIds.Contains(s.ResearchDocumentId), cancellationToken)
                .ConfigureAwait(false);
        var wordCount = await context.ResearchDocuments.AsNoTracking()
            .Where(d => d.WorkspaceId == workspaceId)
            .SumAsync(d => (int?)d.TotalWordCount, cancellationToken)
            .ConfigureAwait(false) ?? 0;
        var sourceCount = await context.AcademicSources.AsNoTracking()
            .CountAsync(s => s.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false);
        var questionnaireIds = await context.ResearchQuestionnaires.AsNoTracking()
            .Where(q => q.WorkspaceId == workspaceId)
            .Select(q => q.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var respondentCount = questionnaireIds.Count == 0
            ? 0
            : await context.QuestionnaireRespondents.AsNoTracking()
                .CountAsync(r => questionnaireIds.Contains(r.QuestionnaireId), cancellationToken)
                .ConfigureAwait(false);
        var figureCount = await context.DocumentFigureAnchors.AsNoTracking()
            .CountAsync(f => f.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false);
        var tableCount = await context.DocumentTableAnchors.AsNoTracking()
            .CountAsync(t => t.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false);
        var versionCount = await context.ResearchDocumentVersions.AsNoTracking()
            .CountAsync(v => v.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false);
        var isCloudSynced = await context.WorkspaceSyncMappings.AsNoTracking()
            .AnyAsync(m => m.WorkspaceId == workspaceId && m.IsSyncEnabled, cancellationToken)
            .ConfigureAwait(false);
        var bytes = await storageService.CalculateStorageBytesAsync(ownerId, workspaceId, cancellationToken).ConfigureAwait(false);

        EnsureStillSameAuthorizedResearcher(ownerId);
        return new WorkspaceDeletionImpactDto(
            entity.Id,
            entity.Title,
            sectionCount,
            wordCount,
            sourceCount,
            questionnaireIds.Count,
            respondentCount,
            figureCount,
            tableCount,
            versionCount,
            bytes,
            isCloudSynced);
    }

    public async Task<WorkspaceDto> CreateAsync(CreateWorkspaceRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var ownerId = RequireAuthorizedResearcherId();
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        var workspace = Workspace.Create(ownerId, request.Title, request.ShortDescription, request.ResearchMode, utcNow, request.DocumentType, request.ResearchDiscipline);

        await using (var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        {
            if (currentUser.IsGuest && !await context.ResearcherAccounts.AnyAsync(a => a.Id == ownerId, cancellationToken).ConfigureAwait(false))
            {
                context.ResearcherAccounts.Add(new Domain.Auth.ResearcherAccount
                {
                    Id = ownerId,
                    NormalizedPhoneNumber = "GUEST-LOCAL",
                    CountryIsoCode = "GH",
                    CountryDialCode = "+233",
                    Status = Domain.Auth.AccountStatus.Active,
                    CreatedUtc = utcNow,
                    UpdatedUtc = utcNow
                });
            }

            context.Workspaces.Add(workspace);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        // Create workspace directories with compensation rollback if filesystem setup fails.
        string storagePath;
        try
        {
            storagePath = await storageService.EnsureWorkspaceDirectoriesAsync(ownerId, workspace.Id, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Workspace directory creation failed for {WorkspaceId}; compensating database record", workspace.Id);
            await CompensateDatabaseInsertAsync(workspace.Id).ConfigureAwait(false);
            throw;
        }

        EnsureStillSameAuthorizedResearcher(ownerId);
        InvalidateResearcherWorkspaceCache(ownerId, workspace.Id);

        await SyncWorkspaceContextAsync(restoreLastOpened: false, cancellationToken).ConfigureAwait(false);
        workspaceContext.Select(workspace.Id);

        logger.LogInformation("Created workspace {WorkspaceId} for researcher {ResearcherId} (mode: {Mode})",
            workspace.Id, ownerId, workspace.ResearchMode);

        return ToDto(workspace, storagePath, storageBytes: 0);
    }

    public async Task<WorkspaceDto?> GetByIdAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var ownerId = RequireAuthorizedResearcherId();
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await context.Workspaces
            .AsNoTracking()
            .SingleOrDefaultAsync(w => w.Id == workspaceId && w.OwnerResearcherId == ownerId, cancellationToken)
            .ConfigureAwait(false);

        EnsureStillSameAuthorizedResearcher(ownerId);
        if (entity is null)
        {
            return null;
        }

        var path = storageService.GetWorkspaceRootPath(ownerId, entity.Id);
        var bytes = await storageService.CalculateStorageBytesAsync(ownerId, entity.Id, cancellationToken).ConfigureAwait(false);
        EnsureStillSameAuthorizedResearcher(ownerId);

        return ToDto(entity, path, bytes);
    }

    public async Task<IReadOnlyList<WorkspaceDto>> ListAsync(WorkspaceQuery? query = null, CancellationToken cancellationToken = default)
    {
        var ownerId = RequireAuthorizedResearcherId();
        var effectiveQuery = query ?? new WorkspaceQuery();

        var allOwned = await memoryCache.GetOrCreateAsync(
            WorkspaceListCacheKey,
            async ct =>
            {
                await using var context = await contextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
                var entities = await context.Workspaces
                    .AsNoTracking()
                    .Where(w => w.OwnerResearcherId == ownerId)
                    .ToListAsync(ct)
                    .ConfigureAwait(false);

                var dtos = new List<WorkspaceDto>(entities.Count);
                foreach (var entity in entities)
                {
                    var path = storageService.GetWorkspaceRootPath(ownerId, entity.Id);
                    var bytes = await storageService.CalculateStorageBytesAsync(ownerId, entity.Id, ct).ConfigureAwait(false);
                    dtos.Add(ToDto(entity, path, bytes));
                }

                return (IReadOnlyList<WorkspaceDto>)dtos;
            },
            new MemoryCacheEntryOptions
            {
                ResearcherId = ownerId,
                AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5),
                Size = 2
            },
            cancellationToken).ConfigureAwait(false);

        EnsureStillSameAuthorizedResearcher(ownerId);

        IEnumerable<WorkspaceDto> filtered = allOwned;

        if (effectiveQuery.StatusFilter is { } status)
        {
            filtered = filtered.Where(w => w.Status == status);
        }

        if (effectiveQuery.ModeFilter is { } mode)
        {
            filtered = filtered.Where(w => w.ResearchMode == mode);
        }

        if (effectiveQuery.DocumentTypeFilter is { } docType)
        {
            filtered = filtered.Where(w => w.DocumentType == docType);
        }

        if (!string.IsNullOrWhiteSpace(effectiveQuery.SearchText))
        {
            var term = effectiveQuery.SearchText.Trim();
            filtered = filtered.Where(w =>
                w.Title.Contains(term, StringComparison.OrdinalIgnoreCase)
                || (w.ShortDescription?.Contains(term, StringComparison.OrdinalIgnoreCase) == true));
        }

        filtered = effectiveQuery.SortBy switch
        {
            WorkspaceSortBy.TitleAsc => filtered.OrderBy(w => w.Title, StringComparer.OrdinalIgnoreCase),
            WorkspaceSortBy.CreatedDesc => filtered.OrderByDescending(w => w.CreatedUtc),
            WorkspaceSortBy.UpdatedDesc => filtered.OrderByDescending(w => w.UpdatedUtc),
            _ => filtered.OrderByDescending(w => w.LastOpenedUtc ?? w.CreatedUtc)
        };

        return filtered.ToList();
    }

    public async Task<WorkspaceDto> UpdateAsync(Guid workspaceId, UpdateWorkspaceRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var ownerId = RequireAuthorizedResearcherId();
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await context.Workspaces
            .SingleOrDefaultAsync(w => w.Id == workspaceId && w.OwnerResearcherId == ownerId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Workspace not found or not owned by the active researcher.");

        entity.UpdateDetails(request.Title, request.ShortDescription, request.ResearchMode, utcNow, request.DocumentType);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        EnsureStillSameAuthorizedResearcher(ownerId);
        InvalidateResearcherWorkspaceCache(ownerId, workspaceId);
        await SyncWorkspaceContextAsync(restoreLastOpened: false, cancellationToken).ConfigureAwait(false);

        var path = storageService.GetWorkspaceRootPath(ownerId, entity.Id);
        var bytes = await storageService.CalculateStorageBytesAsync(ownerId, entity.Id, cancellationToken).ConfigureAwait(false);
        return ToDto(entity, path, bytes);
    }

    public async Task<WorkspaceDto> OpenAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var ownerId = RequireAuthorizedResearcherId();
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await context.Workspaces
            .SingleOrDefaultAsync(w => w.Id == workspaceId && w.OwnerResearcherId == ownerId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Workspace not found or not owned by the active researcher.");

        entity.MarkOpened(utcNow);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var path = await storageService.EnsureWorkspaceDirectoriesAsync(ownerId, entity.Id, cancellationToken).ConfigureAwait(false);
        EnsureStillSameAuthorizedResearcher(ownerId);

        InvalidateResearcherWorkspaceCache(ownerId, workspaceId);
        await SyncWorkspaceContextAsync(restoreLastOpened: false, cancellationToken).ConfigureAwait(false);
        workspaceContext.Select(entity.Id);

        var bytes = await storageService.CalculateStorageBytesAsync(ownerId, entity.Id, cancellationToken).ConfigureAwait(false);
        return ToDto(entity, path, bytes);
    }

    public Task CloseActiveAsync(CancellationToken cancellationToken = default)
    {
        RequireAuthorizedResearcherId();
        workspaceContext.Select(null);
        return Task.CompletedTask;
    }

    public async Task<WorkspaceDto> ArchiveAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var ownerId = RequireAuthorizedResearcherId();
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await context.Workspaces
            .SingleOrDefaultAsync(w => w.Id == workspaceId && w.OwnerResearcherId == ownerId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Workspace not found or not owned by the active researcher.");

        entity.Archive(utcNow);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        EnsureStillSameAuthorizedResearcher(ownerId);
        if (workspaceContext.Current?.Id == workspaceId)
        {
            workspaceContext.Select(null);
        }

        InvalidateResearcherWorkspaceCache(ownerId, workspaceId);
        await SyncWorkspaceContextAsync(restoreLastOpened: false, cancellationToken).ConfigureAwait(false);

        logger.LogInformation("Archived workspace {WorkspaceId} for researcher {ResearcherId}", workspaceId, ownerId);

        var path = storageService.GetWorkspaceRootPath(ownerId, entity.Id);
        var bytes = await storageService.CalculateStorageBytesAsync(ownerId, entity.Id, cancellationToken).ConfigureAwait(false);
        return ToDto(entity, path, bytes);
    }

    public async Task<WorkspaceDto> RestoreAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var ownerId = RequireAuthorizedResearcherId();
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await context.Workspaces
            .SingleOrDefaultAsync(w => w.Id == workspaceId && w.OwnerResearcherId == ownerId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Workspace not found or not owned by the active researcher.");

        entity.Restore(utcNow);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        EnsureStillSameAuthorizedResearcher(ownerId);
        InvalidateResearcherWorkspaceCache(ownerId, workspaceId);
        await SyncWorkspaceContextAsync(restoreLastOpened: false, cancellationToken).ConfigureAwait(false);

        logger.LogInformation("Restored workspace {WorkspaceId} for researcher {ResearcherId}", workspaceId, ownerId);

        var path = storageService.GetWorkspaceRootPath(ownerId, entity.Id);
        var bytes = await storageService.CalculateStorageBytesAsync(ownerId, entity.Id, cancellationToken).ConfigureAwait(false);
        return ToDto(entity, path, bytes);
    }

    public async Task<WorkspaceDeletionResult> DeletePermanentlyAsync(
        Guid workspaceId,
        string freshTotpCode,
        bool keepWorkspaceFiles = false,
        CancellationToken cancellationToken = default)
    {
        var ownerId = RequireAuthorizedResearcherId();
        var sessionId = currentUser.ActiveSessionId;
        cancellationToken.ThrowIfCancellationRequested();

        if (!ActiveDeletions.TryAdd(workspaceId, 0))
        {
            return new WorkspaceDeletionResult(false, false, keepWorkspaceFiles, false, 0,
                "Deletion is already in progress for this workspace. Wait for the current operation to finish.");
        }

        try
        {
            // Guest workspaces do not have a registered TOTP credential; require explicit text confirmation instead.
            if (currentUser.IsGuest)
            {
                var confirm = freshTotpCode?.Trim() ?? string.Empty;
                if (!string.Equals(confirm, "DELETE", StringComparison.OrdinalIgnoreCase))
                {
                    return new WorkspaceDeletionResult(false, false, keepWorkspaceFiles, false, 0,
                        "Type DELETE to confirm permanent removal of this Guest workspace.");
                }
            }
            else
            {
                var cleanedCode = (freshTotpCode ?? string.Empty).Replace(" ", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal).Trim();
                if (cleanedCode.Length != 6 || !cleanedCode.All(char.IsAsciiDigit))
                {
                    return new WorkspaceDeletionResult(false, false, keepWorkspaceFiles, false, 0,
                        "Enter a valid 6-digit code from your authenticator app.");
                }

                // Require fresh local TOTP verification before permanent deletion (preserving replay protection & lockout).
                var reauth = await authenticationService.VerifyCurrentUserTotpAsync(cleanedCode, cancellationToken).ConfigureAwait(false);
                if (!reauth.Succeeded)
                {
                    return new WorkspaceDeletionResult(false, false, keepWorkspaceFiles, false, 0,
                        reauth.ErrorMessage ?? "Fresh 6-digit authenticator verification is required to delete a workspace.");
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            bool wasCloudLinked;
            try
            {
                await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
                await using var tx = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

                var entity = await context.Workspaces
                    .SingleOrDefaultAsync(w => w.Id == workspaceId && w.OwnerResearcherId == ownerId, cancellationToken)
                    .ConfigureAwait(false);

                if (entity is null)
                {
                    await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                    return new WorkspaceDeletionResult(false, false, keepWorkspaceFiles, false, 0,
                        "Workspace not found or not owned by the active researcher.");
                }

                // 1. Delete leaf Restrict-FK dependents in deterministic leaf-to-root order while keeping
                //    PRAGMA foreign_keys = ON. Never deletes remote cloud backups or another researcher's data.
                var googleRespRevs = await context.GoogleResponseRevisions
                    .Where(x => x.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (googleRespRevs.Count > 0) context.GoogleResponseRevisions.RemoveRange(googleRespRevs);

                var googleConflicts = await context.GoogleCollectionConflicts
                    .Where(x => x.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (googleConflicts.Count > 0) context.GoogleCollectionConflicts.RemoveRange(googleConflicts);

                var googleOps = await context.GoogleCollectionOperations
                    .Where(x => x.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (googleOps.Count > 0) context.GoogleCollectionOperations.RemoveRange(googleOps);

                var googlePubs = await context.GoogleQuestionnairePublications
                    .Where(x => x.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (googlePubs.Count > 0) context.GoogleQuestionnairePublications.RemoveRange(googlePubs);

                var googleBatches = await context.GooglePublicationBatchReceipts
                    .Where(x => x.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (googleBatches.Count > 0) context.GooglePublicationBatchReceipts.RemoveRange(googleBatches);

                var syncReceipts = await context.ResearchSynchronizationReceipts
                    .Where(x => x.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (syncReceipts.Count > 0) context.ResearchSynchronizationReceipts.RemoveRange(syncReceipts);

                // Flush Restrict-FK leaf removals before cascading parent rows so SQLite FK checks stay satisfied.
                if (googleRespRevs.Count + googleConflicts.Count + googleOps.Count + googlePubs.Count + googleBatches.Count + syncReceipts.Count > 0)
                {
                    await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                }

                // 2. Clean up local workspace-scoped records that do not carry a cascading FK to Workspaces.
                var syncStates = await context.WorkspaceSyncMappings
                    .Where(s => s.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                wasCloudLinked = syncStates.Any(s => s.IsSyncEnabled);
                if (syncStates.Count > 0) context.WorkspaceSyncMappings.RemoveRange(syncStates);

                var syncItems = await context.LocalSyncedItemStates
                    .Where(s => s.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (syncItems.Count > 0) context.LocalSyncedItemStates.RemoveRange(syncItems);

                var taskAssignments = await context.AiModelAssignments
                    .Where(a => a.ResearcherId == ownerId && a.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (taskAssignments.Count > 0) context.AiModelAssignments.RemoveRange(taskAssignments);

                var genReceipts = await context.QuestionnaireGenerationReceipts
                    .Where(x => x.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (genReceipts.Count > 0) context.QuestionnaireGenerationReceipts.RemoveRange(genReceipts);

                var alignEntries = await context.ResearchAlignmentEntries
                    .Where(x => x.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (alignEntries.Count > 0) context.ResearchAlignmentEntries.RemoveRange(alignEntries);

                var alignRevs = await context.ResearchAlignmentRevisions
                    .Where(x => x.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (alignRevs.Count > 0) context.ResearchAlignmentRevisions.RemoveRange(alignRevs);

                var refMetaRevs = await context.ReferenceMetadataRevisions
                    .Where(x => x.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (refMetaRevs.Count > 0) context.ReferenceMetadataRevisions.RemoveRange(refMetaRevs);

                var supFeedback = await context.SupervisorFeedbackRecords
                    .Where(x => x.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (supFeedback.Count > 0) context.SupervisorFeedbackRecords.RemoveRange(supFeedback);

                var mergeHistory = await context.DocumentMergeHistoryRecords
                    .Where(x => x.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (mergeHistory.Count > 0) context.DocumentMergeHistoryRecords.RemoveRange(mergeHistory);

                var compareSessions = await context.DocumentComparisonSessions
                    .Where(x => x.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (compareSessions.Count > 0) context.DocumentComparisonSessions.RemoveRange(compareSessions);

                var roundTripImports = await context.DocumentRoundTripImportRecords
                    .Where(x => x.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (roundTripImports.Count > 0) context.DocumentRoundTripImportRecords.RemoveRange(roundTripImports);

                var exportSnapshots = await context.DocumentExportSnapshots
                    .Where(x => x.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (exportSnapshots.Count > 0) context.DocumentExportSnapshots.RemoveRange(exportSnapshots);

                var exportHistory = await context.DocumentExportHistoryRecords
                    .Where(x => x.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (exportHistory.Count > 0) context.DocumentExportHistoryRecords.RemoveRange(exportHistory);

                var exportProfiles = await context.DocumentExportProfiles
                    .Where(x => x.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (exportProfiles.Count > 0) context.DocumentExportProfiles.RemoveRange(exportProfiles);

                var traceLinks = await context.ResearchTraceabilityLinks
                    .Where(x => x.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (traceLinks.Count > 0) context.ResearchTraceabilityLinks.RemoveRange(traceLinks);

                var reviewFindings = await context.ManuscriptReviewFindings
                    .Where(x => x.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (reviewFindings.Count > 0) context.ManuscriptReviewFindings.RemoveRange(reviewFindings);

                var docVersions = await context.ResearchDocumentVersions
                    .Where(x => x.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (docVersions.Count > 0) context.ResearchDocumentVersions.RemoveRange(docVersions);

                var docIds = await context.ResearchDocuments
                    .Where(d => d.WorkspaceId == workspaceId).Select(d => d.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (docIds.Count > 0)
                {
                    var recoverySnaps = await context.ResearchDocumentRecoverySnapshots
                        .Where(x => docIds.Contains(x.ResearchDocumentId)).ToListAsync(cancellationToken).ConfigureAwait(false);
                    if (recoverySnaps.Count > 0) context.ResearchDocumentRecoverySnapshots.RemoveRange(recoverySnaps);
                }

                var citAnchors = await context.DocumentCitationAnchors
                    .Where(x => x.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (citAnchors.Count > 0) context.DocumentCitationAnchors.RemoveRange(citAnchors);

                var figAnchors = await context.DocumentFigureAnchors
                    .Where(x => x.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (figAnchors.Count > 0) context.DocumentFigureAnchors.RemoveRange(figAnchors);

                var tblAnchors = await context.DocumentTableAnchors
                    .Where(x => x.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                if (tblAnchors.Count > 0) context.DocumentTableAnchors.RemoveRange(tblAnchors);

                // 3. Remove workspace root (cascading remaining owned subtrees) and re-validate session before commit.
                context.Workspaces.Remove(entity);
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

                EnsureStillSameAuthorizedResearcher(ownerId);
                if (currentUser.ActiveSessionId != sessionId)
                {
                    await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    throw new UnauthorizedAccessException("The researcher session changed during deletion. Workspace deletion was cancelled and all data was preserved.");
                }

                await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (UnauthorizedAccessException)
            {
                throw;
            }
            catch (DbUpdateException ex)
            {
                var diagId = $"WSDEL-{Guid.NewGuid():N}"[..14];
                logger.LogError(ex, "Workspace permanent deletion rolled back due to database dependency constraint. WorkspaceId={WorkspaceId}, DiagnosticRef={DiagnosticRef}", workspaceId, diagId);
                return new WorkspaceDeletionResult(
                    Succeeded: false,
                    DatabaseRecordDeleted: false,
                    FilesPreservedByUser: keepWorkspaceFiles,
                    FilesDeletedCompletely: false,
                    RemainingLockedFiles: 0,
                    ErrorMessage: $"Workspace deletion could not complete because a linked local record prevented safe removal. Your workspace and files were preserved intact. You can archive the workspace instead or retry after closing open workspace tools. (Ref: {diagId})",
                    DiagnosticReferenceId: diagId);
            }

            if (workspaceContext.Current?.Id == workspaceId)
            {
                workspaceContext.Select(null);
            }

            InvalidateResearcherWorkspaceCache(ownerId, workspaceId);
            await diskCache.InvalidateWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
            await SyncWorkspaceContextAsync(restoreLastOpened: false, cancellationToken).ConfigureAwait(false);

            var cloudNote = wasCloudLinked
                ? " Local cloud sync tracking was disconnected; remote cloud backups and other devices were not deleted."
                : string.Empty;

            if (keepWorkspaceFiles)
            {
                logger.LogInformation("Permanently deleted workspace {WorkspaceId} record (files preserved by user)", workspaceId);
                return new WorkspaceDeletionResult(true, true, FilesPreservedByUser: true, FilesDeletedCompletely: false, 0,
                    string.IsNullOrEmpty(cloudNote) ? null : cloudNote.Trim());
            }

            var cleanup = await storageService.DeleteWorkspaceDirectoryAsync(ownerId, workspaceId, cancellationToken).ConfigureAwait(false);
            logger.LogInformation("Permanently deleted workspace {WorkspaceId} (files removed completely: {Complete}, locked: {Locked})",
                workspaceId, cleanup.Succeeded, cleanup.RemainingLockedFiles);

            var combinedMsg = !cleanup.Succeeded
                ? $"{cleanup.ErrorMessage}{cloudNote}"
                : (string.IsNullOrEmpty(cloudNote) ? null : cloudNote.Trim());

            return new WorkspaceDeletionResult(
                Succeeded: true,
                DatabaseRecordDeleted: true,
                FilesPreservedByUser: false,
                FilesDeletedCompletely: cleanup.Succeeded,
                RemainingLockedFiles: cleanup.RemainingLockedFiles,
                ErrorMessage: combinedMsg);
        }
        finally
        {
            ActiveDeletions.TryRemove(workspaceId, out _);
        }
    }

    public async Task SyncWorkspaceContextAsync(bool restoreLastOpened = false, CancellationToken cancellationToken = default)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            workspaceContext.Clear();
            return;
        }

        var ownerId = currentUser.ResearcherId.Value;
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var activeWorkspaces = await context.Workspaces
            .AsNoTracking()
            .Where(w => w.OwnerResearcherId == ownerId && w.Status == WorkspaceStatus.Active)
            .OrderByDescending(w => w.LastOpenedUtc ?? w.CreatedUtc)
            .Select(w => new WorkspaceReference(w.Id, w.Title, w.OwnerResearcherId))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (!currentUser.IsAuthenticated || currentUser.ResearcherId != ownerId)
        {
            workspaceContext.Clear();
            return;
        }

        workspaceContext.SetAvailableForResearcher(ownerId, activeWorkspaces);

        if (restoreLastOpened && !workspaceContext.HasWorkspace && activeWorkspaces.Count > 0)
        {
            workspaceContext.Select(activeWorkspaces[0].Id);
        }
    }

    public async Task EnsureAuthorizedOwnerAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var ownerId = RequireAuthorizedResearcherId();
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var owned = await context.Workspaces
            .AsNoTracking()
            .AnyAsync(w => w.Id == workspaceId && w.OwnerResearcherId == ownerId, cancellationToken)
            .ConfigureAwait(false);

        if (!owned)
        {
            throw new UnauthorizedAccessException("The requested workspace does not belong to the authenticated researcher.");
        }
    }

    private Guid RequireAuthorizedResearcherId()
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        }

        return currentUser.ResearcherId.Value;
    }

    private void EnsureStillSameAuthorizedResearcher(Guid expectedResearcherId)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || currentUser.ResearcherId != expectedResearcherId)
        {
            throw new UnauthorizedAccessException("Researcher session changed or locked before the operation completed.");
        }
    }

    private void InvalidateResearcherWorkspaceCache(Guid ownerId, Guid workspaceId)
    {
        memoryCache.Remove(WorkspaceListCacheKey, researcherId: ownerId);
        memoryCache.InvalidateWorkspace(workspaceId);
    }

    private async Task CompensateDatabaseInsertAsync(Guid workspaceId)
    {
        try
        {
            await using var context = await contextFactory.CreateDbContextAsync().ConfigureAwait(false);
            var orphan = await context.Workspaces.SingleOrDefaultAsync(w => w.Id == workspaceId).ConfigureAwait(false);
            if (orphan is not null)
            {
                context.Workspaces.Remove(orphan);
                await context.SaveChangesAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Compensation delete failed for workspace {WorkspaceId}", workspaceId);
        }
    }

    private static WorkspaceDto ToDto(Workspace entity, string storagePath, long storageBytes) => new(
        entity.Id,
        entity.OwnerResearcherId,
        entity.Title,
        entity.ShortDescription,
        entity.ResearchDiscipline,
        entity.ResearchMode,
        entity.Status,
        entity.CreatedUtc,
        entity.UpdatedUtc,
        entity.LastOpenedUtc,
        entity.ArchivedUtc,
        storagePath,
        storageBytes,
        entity.DocumentType);
}
