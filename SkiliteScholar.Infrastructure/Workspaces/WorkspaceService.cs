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

        bool wasCloudLinked;
        await using (var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
        await using (var tx = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
        {
            var entity = await context.Workspaces
                .SingleOrDefaultAsync(w => w.Id == workspaceId && w.OwnerResearcherId == ownerId, cancellationToken)
                .ConfigureAwait(false);

            if (entity is null)
            {
                await tx.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return new WorkspaceDeletionResult(false, false, keepWorkspaceFiles, false, 0,
                    "Workspace not found or not owned by the active researcher.");
            }

            // Clean up local workspace-scoped records that do not carry a cascading FK to Workspaces.
            // Never deletes remote cloud backups or another device's synced data.
            var syncStates = await context.WorkspaceSyncMappings
                .Where(s => s.WorkspaceId == workspaceId)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            wasCloudLinked = syncStates.Any(s => s.IsSyncEnabled);
            if (syncStates.Count > 0) context.WorkspaceSyncMappings.RemoveRange(syncStates);

            var syncItems = await context.LocalSyncedItemStates
                .Where(s => s.WorkspaceId == workspaceId)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            if (syncItems.Count > 0) context.LocalSyncedItemStates.RemoveRange(syncItems);

            var taskAssignments = await context.AiModelAssignments
                .Where(a => a.ResearcherId == ownerId && a.WorkspaceId == workspaceId)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            if (taskAssignments.Count > 0) context.AiModelAssignments.RemoveRange(taskAssignments);

            context.Workspaces.Remove(entity);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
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
