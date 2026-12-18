using System.ComponentModel.DataAnnotations;

namespace SkiliteScholar.Cloud.Domain.Storage;

/// <summary>
/// Per-account authoritative storage accounting and DB-backed optimistic concurrency anchor.
/// Used by both Phase 6F storage quota reservations and Phase 6E/6F multi-instance credit ledger hardening.
/// Storage units use SI decimal gigabytes (1 GB = 1,000,000,000 bytes), clearly distinguished from GiB (1,073,741,824 bytes).
/// </summary>
public sealed class CloudStorageAccountState
{
    public const long BytesPerGb = 1_000_000_000L;
    public const long BytesPerGiB = 1_073_741_824L;

    public Guid Id { get; set; }
    public Guid CloudAccountId { get; set; }
    public long AllocatedBytes { get; set; }
    public long ActiveFilesBytes { get; set; }
    public long RetainedRevisionsBytes { get; set; }
    public long BackupBytes { get; set; }
    public long ReservedBytes { get; set; }

    /// <summary>
    /// Incremented atomically inside transactions to detect concurrent credit or quota mutations across multiple backend instances.
    /// </summary>
    public long CreditBalanceVersion { get; set; }

    [ConcurrencyCheck]
    public Guid ConcurrencyStamp { get; set; } = Guid.NewGuid();

    public DateTime UpdatedUtc { get; set; }

    public CloudAccount? CloudAccount { get; set; }

    public long TotalUsedBytes => ActiveFilesBytes + RetainedRevisionsBytes + BackupBytes;
    public long TotalCommittedAndReservedBytes => TotalUsedBytes + ReservedBytes;
    public long AvailableBytes => Math.Max(0, AllocatedBytes - TotalCommittedAndReservedBytes);
}

/// <summary>
/// Transactional storage quota reservation preventing concurrent uploads from exceeding account limits.
/// </summary>
public sealed class StorageQuotaReservation
{
    public Guid Id { get; set; }
    public Guid CloudAccountId { get; set; }
    public string ReservationKey { get; set; } = string.Empty;
    public long RequestedBytes { get; set; }
    public long CommittedBytes { get; set; }
    public StorageReservationStatus Status { get; set; } = StorageReservationStatus.Reserved;
    public DateTime CreatedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public DateTime? ResolvedUtc { get; set; }
}

/// <summary>
/// Cloud-synchronized workspace owned by a verified CloudAccount (independent of local desktop researcher IDs).
/// </summary>
public sealed class CloudWorkspaceRecord
{
    public Guid Id { get; set; }
    public Guid CloudAccountId { get; set; }
    public Guid OriginLocalWorkspaceId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? ShortDescription { get; set; }
    public string ResearchMode { get; set; } = "Hybrid";
    public int Revision { get; set; } = 1;
    public string MetadataJson { get; set; } = "{}";
    public string MetadataSha256 { get; set; } = string.Empty;
    public bool IsDeleted { get; set; }
    public DateTime? DeletedUtc { get; set; }
    public Guid? LastSyncedByDeviceId { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public CloudAccount? CloudAccount { get; set; }
    public List<CloudWorkspaceFile> Files { get; set; } = [];
    public List<CloudBackupRecord> Backups { get; set; } = [];
}

/// <summary>
/// Metadata record for a synchronized research file stored in external object storage (never as a SQL BLOB).
/// </summary>
public sealed class CloudWorkspaceFile
{
    public Guid Id { get; set; }
    public Guid CloudWorkspaceId { get; set; }
    public Guid CloudAccountId { get; set; }
    public Guid StableItemId { get; set; }
    public CloudObjectCategory Category { get; set; }
    public string RelativeLogicalName { get; set; } = string.Empty;
    public string MimeType { get; set; } = "application/octet-stream";
    public int CurrentRevision { get; set; } = 1;
    public string CurrentObjectKey { get; set; } = string.Empty;
    public string ContentSha256 { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public MalwareScanStatus ScanStatus { get; set; } = MalwareScanStatus.NotConfigured;
    public bool IsDeleted { get; set; }
    public DateTime? DeletedUtc { get; set; }
    public Guid? LastUpdatedByDeviceId { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public CloudWorkspaceRecord? Workspace { get; set; }
    public List<CloudFileRevision> Revisions { get; set; } = [];
}

/// <summary>
/// Retained historical revision of a synchronized workspace file.
/// </summary>
public sealed class CloudFileRevision
{
    public Guid Id { get; set; }
    public Guid CloudWorkspaceFileId { get; set; }
    public Guid CloudAccountId { get; set; }
    public int RevisionNumber { get; set; }
    public string ObjectKey { get; set; } = string.Empty;
    public string ContentSha256 { get; set; } = string.Empty;
    public long SizeBytes { get; set; }
    public Guid? CreatedByDeviceId { get; set; }
    public DateTime CreatedUtc { get; set; }

    public CloudWorkspaceFile? File { get; set; }
}

/// <summary>
/// Multi-device revision conflict record preserving both versions until explicitly resolved by the researcher.
/// </summary>
public sealed class SyncConflictRecord
{
    public Guid Id { get; set; }
    public Guid CloudWorkspaceId { get; set; }
    public Guid CloudAccountId { get; set; }
    public Guid StableItemId { get; set; }
    public string ItemLabel { get; set; } = string.Empty;
    public int LocalRevision { get; set; }
    public int CloudRevision { get; set; }
    public string LocalPreview { get; set; } = string.Empty;
    public string CloudPreview { get; set; } = string.Empty;
    public string? LocalObjectKey { get; set; }
    public string? CloudObjectKey { get; set; }
    public SyncConflictResolution Resolution { get; set; } = SyncConflictResolution.Unresolved;
    public DateTime DetectedUtc { get; set; }
    public DateTime? ResolvedUtc { get; set; }
}

/// <summary>
/// Immutable, timestamped workspace backup with verified manifest and object-storage archive.
/// </summary>
public sealed class CloudBackupRecord
{
    public Guid Id { get; set; }
    public Guid CloudWorkspaceId { get; set; }
    public Guid CloudAccountId { get; set; }
    public string SchemaVersion { get; set; } = "1.0";
    public string WorkspaceTitleSnapshot { get; set; } = string.Empty;
    public CloudBackupStatus Status { get; set; } = CloudBackupStatus.Creating;
    public string ManifestJson { get; set; } = "{}";
    public string ManifestSha256 { get; set; } = string.Empty;
    public string ArchiveObjectKey { get; set; } = string.Empty;
    public string ArchiveSha256 { get; set; } = string.Empty;
    public long TotalSizeBytes { get; set; }
    public int FileCount { get; set; }
    public int RetentionDays { get; set; } = 30;
    public DateTime ExpiresUtc { get; set; }
    public DateTime CreatedUtc { get; set; }

    public CloudWorkspaceRecord? Workspace { get; set; }
}

/// <summary>
/// Server-side synchronization history log for diagnostics and user visibility.
/// </summary>
public sealed class CloudSyncOperationLog
{
    public Guid Id { get; set; }
    public Guid CloudAccountId { get; set; }
    public Guid? CloudWorkspaceId { get; set; }
    public Guid? DeviceConnectionId { get; set; }
    public string Direction { get; set; } = "Bidirectional";
    public int UploadedCount { get; set; }
    public int DownloadedCount { get; set; }
    public int ConflictCount { get; set; }
    public bool Succeeded { get; set; }
    public string? ErrorSummary { get; set; }
    public DateTime CompletedUtc { get; set; }
}
