namespace SkiliteScholar.Domain.Sync;

public enum LocalWorkspaceSyncStatus
{
    LocalOnly = 0,
    Synchronized = 1,
    PendingSync = 2,
    Synchronizing = 3,
    ConflictDetected = 4,
    Offline = 5,
    StorageLimitReached = 6,
    Failed = 7
}

/// <summary>
/// Durable local synchronization mapping for a researcher-owned workspace.
/// Prevents repeated uploads across application restarts and preserves offline pending state.
/// </summary>
public sealed class WorkspaceSyncMapping
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid? CloudWorkspaceId { get; set; }
    public bool IsSyncEnabled { get; set; }
    public int LastSyncedRevision { get; set; }
    public string? LastSyncedMetadataHash { get; set; }
    public LocalWorkspaceSyncStatus Status { get; set; } = LocalWorkspaceSyncStatus.LocalOnly;
    public DateTime? LastSyncedUtc { get; set; }
    public string? LastErrorMessage { get; set; }
    public bool AutoBackupEnabled { get; set; }
    public int AutoBackupIntervalDays { get; set; } = 7;
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>
/// Per-item durable incremental sync state (files, sources, non-local-only evidence) for offline queueing and change detection.
/// </summary>
public sealed class LocalSyncedItemState
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid StableItemId { get; set; }
    public string RelativeLogicalName { get; set; } = string.Empty;
    public int LastSyncedRevision { get; set; }
    public string? LastSyncedHash { get; set; }
    public bool IsPendingUpload { get; set; }
    public bool IsDeletedLocally { get; set; }
    public DateTime UpdatedUtc { get; set; }
}
