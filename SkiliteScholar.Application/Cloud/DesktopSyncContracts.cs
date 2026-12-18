using SkiliteScholar.Domain.Sync;

namespace SkiliteScholar.Application.Cloud;

public sealed record DesktopStorageQuotaDto(
    string PlanTier,
    bool CloudStorageEnabled,
    bool IsInGraceRecoveryPeriod,
    bool IsOverQuota,
    long AllocatedBytes,
    long ActiveFilesBytes,
    long RetainedRevisionsBytes,
    long BackupBytes,
    long ReservedBytes,
    long TotalUsedBytes,
    long AvailableBytes,
    double UsagePercent,
    string UnitNote,
    string StatusNotice);

public sealed record DesktopCloudWorkspaceDto(
    Guid CloudWorkspaceId,
    Guid OriginLocalWorkspaceId,
    string Title,
    string? ShortDescription,
    string ResearchMode,
    int Revision,
    int FileCount,
    long TotalFileBytes,
    int UnresolvedConflicts,
    DateTime UpdatedUtc);

public sealed record DesktopCloudBackupDto(
    Guid BackupId,
    Guid CloudWorkspaceId,
    string SchemaVersion,
    string WorkspaceTitleSnapshot,
    string Status,
    long TotalSizeBytes,
    int FileCount,
    int RetentionDays,
    DateTime ExpiresUtc,
    DateTime CreatedUtc);

public sealed record DesktopSyncHistoryDto(
    Guid Id,
    Guid? CloudWorkspaceId,
    string Direction,
    int UploadedCount,
    int DownloadedCount,
    int ConflictCount,
    bool Succeeded,
    string? ErrorSummary,
    DateTime CompletedUtc);

public sealed record DesktopStorageDashboardDto(
    DesktopStorageQuotaDto Quota,
    IReadOnlyList<DesktopCloudWorkspaceDto> CloudWorkspaces,
    IReadOnlyList<DesktopCloudBackupDto> Backups,
    IReadOnlyList<DesktopSyncHistoryDto> RecentSyncHistory,
    string MalwareScannerDisclosure,
    string TransportEncryptionDisclosure);

public sealed record WorkspaceSyncStateDto(
    Guid WorkspaceId,
    Guid? CloudWorkspaceId,
    bool IsSyncEnabled,
    LocalWorkspaceSyncStatus Status,
    int LastSyncedRevision,
    DateTime? LastSyncedUtc,
    string? LastErrorMessage)
{
    public string StatusLabel => Status switch
    {
        LocalWorkspaceSyncStatus.Synchronized => "Cloud synchronized",
        LocalWorkspaceSyncStatus.PendingSync => "Sync pending",
        LocalWorkspaceSyncStatus.Synchronizing => "Synchronizing…",
        LocalWorkspaceSyncStatus.ConflictDetected => "Conflict detected",
        LocalWorkspaceSyncStatus.Offline => "Offline",
        LocalWorkspaceSyncStatus.StorageLimitReached => "Storage limit reached",
        LocalWorkspaceSyncStatus.Failed => "Sync failed",
        _ => "Local only"
    };
}

public sealed record DesktopSyncOutcome(
    bool Succeeded,
    bool ConflictDetected,
    bool SkippedBecausePaused,
    Guid WorkspaceId,
    Guid? CloudWorkspaceId,
    int UploadedItems,
    int DownloadedItems,
    LocalWorkspaceSyncStatus ResultingStatus,
    string Message);

public interface IDesktopWorkspaceSyncService
{
    bool IsSyncPaused { get; }
    void PauseSync();
    void ResumeSync();

    Task<DesktopStorageDashboardDto?> GetStorageDashboardAsync(CancellationToken cancellationToken = default);
    Task<WorkspaceSyncStateDto> GetWorkspaceSyncStateAsync(Guid localWorkspaceId, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<Guid, WorkspaceSyncStateDto>> GetWorkspaceSyncStatesAsync(IEnumerable<Guid> localWorkspaceIds, CancellationToken cancellationToken = default);

    Task<WorkspaceSyncStateDto> EnableWorkspaceSyncAsync(Guid localWorkspaceId, CancellationToken cancellationToken = default);
    Task<WorkspaceSyncStateDto> DisableWorkspaceSyncAsync(Guid localWorkspaceId, CancellationToken cancellationToken = default);

    Task<DesktopSyncOutcome> SyncWorkspaceNowAsync(Guid localWorkspaceId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DesktopSyncOutcome>> SyncAllEnabledWorkspacesAsync(CancellationToken cancellationToken = default);

    Task<Guid?> DownloadCloudWorkspaceAsLocalAsync(Guid cloudWorkspaceId, CancellationToken cancellationToken = default);
    Task<DesktopCloudBackupDto?> CreateCloudBackupAsync(Guid localWorkspaceId, CancellationToken cancellationToken = default);
    Task<DesktopCloudWorkspaceDto?> RestoreBackupAsNewCloudWorkspaceAsync(Guid backupId, CancellationToken cancellationToken = default);
}
