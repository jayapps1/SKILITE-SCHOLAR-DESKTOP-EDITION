using SkiliteScholar.Cloud.Domain;
using SkiliteScholar.Cloud.Domain.Storage;

namespace SkiliteScholar.Cloud.Application.Storage;

public sealed class CloudStorageOptions
{
    public const string SectionName = "CloudStorage";

    /// <summary>
    /// "LocalFilesystem" (default for local dev), "Temporary" (isolated tests), or "S3Compatible" (production).
    /// </summary>
    public string Provider { get; set; } = "LocalFilesystem";
    public string LocalRootPath { get; set; } = "CloudObjectStorage";

    // Production S3-compatible configuration (loaded from protected environment/secrets only)
    public string? S3EndpointUrl { get; set; }
    public string? S3BucketName { get; set; }
    public string S3Region { get; set; } = "us-east-1";
    public string? S3AccessKey { get; set; }
    public string? S3SecretKey { get; set; }
    public bool S3UseServerSideEncryption { get; set; } = true;

    public long MaxSingleFileBytes { get; set; } = 50_000_000L; // 50 MB
    public long MaxArchiveExtractionBytes { get; set; } = 100_000_000L;
    public int MaxConcurrentTransfers { get; set; } = 4;
    public int CompanionStorageGb { get; set; } = 10;
    public int PlatinumStorageGb { get; set; } = 50;
    public int CompanionBackupRetentionDays { get; set; } = 30;
    public int PlatinumBackupRetentionDays { get; set; } = 90;
    public int ExpiredGraceRecoveryDays { get; set; } = 30;

    public List<string> AllowedExtensions { get; set; } =
    [
        ".pdf", ".docx", ".txt", ".md", ".json", ".csv", ".png", ".jpg", ".jpeg",
        ".svg", ".bib", ".ris", ".cs", ".py", ".ts", ".js", ".sql", ".xml", ".yaml", ".yml", ".zip"
    ];
}

public sealed record CloudStorageQuotaDto(
    Guid CloudAccountId,
    CloudPlanTier PlanTier,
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

public sealed record StorageReservationHandle(
    bool Allowed,
    Guid ReservationId,
    string ReservationKey,
    long ReservedBytes,
    string? ErrorCode,
    string? ErrorMessage);

public sealed record MalwareScanResult(
    MalwareScanStatus Status,
    string Detail);

public sealed record CloudWorkspaceSummaryDto(
    Guid CloudWorkspaceId,
    Guid OriginLocalWorkspaceId,
    string Title,
    string? ShortDescription,
    string ResearchMode,
    int Revision,
    string MetadataSha256,
    int FileCount,
    long TotalFileBytes,
    int UnresolvedConflicts,
    bool IsDeleted,
    DateTime UpdatedUtc);

public sealed record SyncWorkspaceMetadataRequest(
    Guid? CloudWorkspaceId,
    Guid OriginLocalWorkspaceId,
    string Title,
    string? ShortDescription,
    string ResearchMode,
    int BaseRevision,
    string MetadataJson);

public sealed record SyncWorkspaceMetadataResponse(
    bool Succeeded,
    bool ConflictDetected,
    CloudWorkspaceSummaryDto? Workspace,
    SyncConflictDto? Conflict,
    string? ErrorCode,
    string? ErrorMessage);

public sealed record CloudWorkspaceFileDto(
    Guid FileId,
    Guid CloudWorkspaceId,
    Guid StableItemId,
    CloudObjectCategory Category,
    string RelativeLogicalName,
    string MimeType,
    int CurrentRevision,
    string ContentSha256,
    long SizeBytes,
    MalwareScanStatus ScanStatus,
    bool IsDeleted,
    DateTime UpdatedUtc);

public sealed record UploadWorkspaceFileRequest(
    Guid CloudWorkspaceId,
    Guid StableItemId,
    CloudObjectCategory Category,
    string RelativeLogicalName,
    string MimeType,
    int BaseRevision,
    string ExpectedSha256,
    string? ReservationKey = null);

public sealed record UploadWorkspaceFileResponse(
    bool Succeeded,
    bool ConflictDetected,
    bool DeduplicatedWithinAccount,
    CloudWorkspaceFileDto? File,
    SyncConflictDto? Conflict,
    string? ErrorCode,
    string? ErrorMessage);

public sealed record SyncConflictDto(
    Guid ConflictId,
    Guid CloudWorkspaceId,
    Guid StableItemId,
    string ItemLabel,
    int LocalRevision,
    int CloudRevision,
    string LocalPreview,
    string CloudPreview,
    SyncConflictResolution Resolution,
    DateTime DetectedUtc,
    DateTime? ResolvedUtc);

public sealed record ResolveConflictRequest(
    SyncConflictResolution Resolution,
    string? MergedMetadataJson = null);

public sealed record CloudBackupDto(
    Guid BackupId,
    Guid CloudWorkspaceId,
    string SchemaVersion,
    string WorkspaceTitleSnapshot,
    CloudBackupStatus Status,
    string ManifestSha256,
    string ArchiveSha256,
    long TotalSizeBytes,
    int FileCount,
    int RetentionDays,
    DateTime ExpiresUtc,
    DateTime CreatedUtc);

public sealed record CloudBackupPreviewDto(
    CloudBackupDto Backup,
    bool IntegrityVerified,
    IReadOnlyList<string> IncludedFiles,
    string IntegrityNote);

public sealed record CloudSyncHistoryDto(
    Guid Id,
    Guid? CloudWorkspaceId,
    string Direction,
    int UploadedCount,
    int DownloadedCount,
    int ConflictCount,
    bool Succeeded,
    string? ErrorSummary,
    DateTime CompletedUtc);

public sealed record CloudStorageDashboardDto(
    CloudStorageQuotaDto Quota,
    IReadOnlyList<CloudWorkspaceSummaryDto> Workspaces,
    IReadOnlyList<CloudBackupDto> Backups,
    IReadOnlyList<CloudSyncHistoryDto> RecentSyncHistory,
    string MalwareScannerDisclosure,
    string TransportEncryptionDisclosure);

public interface ICloudObjectStorageService
{
    string ProviderName { get; }
    bool IsConfigured { get; }

    Task<(long WrittenBytes, string Sha256Hex)> PutObjectAsync(string objectKey, Stream content, CancellationToken cancellationToken = default);
    Task<Stream?> OpenReadAsync(string objectKey, CancellationToken cancellationToken = default);
    Task<bool> ExistsAsync(string objectKey, CancellationToken cancellationToken = default);
    Task DeleteObjectAsync(string objectKey, CancellationToken cancellationToken = default);
}

public interface IMalwareScannerService
{
    string DisclosureMessage { get; }
    Task<MalwareScanResult> ScanAsync(Stream content, string fileName, CancellationToken cancellationToken = default);
}

public interface ICloudStorageQuotaService
{
    Task<CloudStorageQuotaDto> GetQuotaAsync(Guid cloudAccountId, CancellationToken cancellationToken = default);
    Task<StorageReservationHandle> ReserveBytesAsync(Guid cloudAccountId, string reservationKey, long requestedBytes, CancellationToken cancellationToken = default);
    Task CommitReservationAsync(Guid cloudAccountId, Guid reservationId, long actualBytes, bool isBackup, long retainedRevisionDeltaBytes = 0, CancellationToken cancellationToken = default);
    Task ReleaseReservationAsync(Guid cloudAccountId, Guid reservationId, CancellationToken cancellationToken = default);
    Task RecordDeletionReclaimedBytesAsync(Guid cloudAccountId, long reclaimedActiveBytes, long reclaimedBackupBytes, CancellationToken cancellationToken = default);
    Task<bool> CanDownloadDuringActiveOrGraceAsync(Guid cloudAccountId, CancellationToken cancellationToken = default);
}

public interface ICloudWorkspaceService
{
    Task<IReadOnlyList<CloudWorkspaceSummaryDto>> ListWorkspacesAsync(Guid cloudAccountId, CancellationToken cancellationToken = default);
    Task<CloudWorkspaceSummaryDto?> GetWorkspaceAsync(Guid cloudAccountId, Guid cloudWorkspaceId, CancellationToken cancellationToken = default);
    Task<string?> GetWorkspaceMetadataJsonAsync(Guid cloudAccountId, Guid cloudWorkspaceId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CloudWorkspaceFileDto>> ListFilesAsync(Guid cloudAccountId, Guid cloudWorkspaceId, bool includeDeleted = true, CancellationToken cancellationToken = default);
    Task<UploadWorkspaceFileResponse> UploadFileAsync(Guid cloudAccountId, Guid? deviceConnectionId, UploadWorkspaceFileRequest request, Stream contentStream, CancellationToken cancellationToken = default);
    Task<(Stream Content, string FileName, string MimeType, string Sha256)?> DownloadFileAsync(Guid cloudAccountId, Guid cloudWorkspaceId, Guid stableItemId, CancellationToken cancellationToken = default);
    Task<bool> DeleteFileTombstoneAsync(Guid cloudAccountId, Guid? deviceConnectionId, Guid cloudWorkspaceId, Guid stableItemId, CancellationToken cancellationToken = default);
}

public interface IWorkspaceSyncService
{
    Task<SyncWorkspaceMetadataResponse> SyncWorkspaceMetadataAsync(Guid cloudAccountId, Guid? deviceConnectionId, SyncWorkspaceMetadataRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CloudSyncHistoryDto>> GetSyncHistoryAsync(Guid cloudAccountId, CancellationToken cancellationToken = default);
    Task<CloudStorageDashboardDto> GetStorageDashboardAsync(Guid cloudAccountId, CancellationToken cancellationToken = default);
}

public interface ISyncConflictService
{
    Task<IReadOnlyList<SyncConflictDto>> ListConflictsAsync(Guid cloudAccountId, Guid cloudWorkspaceId, CancellationToken cancellationToken = default);
    Task<SyncConflictDto?> ResolveConflictAsync(Guid cloudAccountId, Guid conflictId, ResolveConflictRequest request, CancellationToken cancellationToken = default);
}

public interface ICloudBackupService
{
    Task<CloudBackupDto> CreateBackupAsync(Guid cloudAccountId, Guid cloudWorkspaceId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CloudBackupDto>> ListBackupsAsync(Guid cloudAccountId, Guid? cloudWorkspaceId = null, CancellationToken cancellationToken = default);
    Task<CloudBackupPreviewDto?> PreviewBackupAsync(Guid cloudAccountId, Guid backupId, CancellationToken cancellationToken = default);
    Task<(Stream Content, string FileName, string Sha256)?> DownloadBackupAsync(Guid cloudAccountId, Guid backupId, CancellationToken cancellationToken = default);
}

public interface ICloudRestoreService
{
    Task<CloudWorkspaceSummaryDto> RestoreAsNewWorkspaceAsync(Guid cloudAccountId, Guid backupId, string? newTitleOverride = null, CancellationToken cancellationToken = default);
    Task<CloudWorkspaceSummaryDto> RestoreIntoExistingWorkspaceAsync(Guid cloudAccountId, Guid backupId, bool confirmedSafetyBackup, CancellationToken cancellationToken = default);
}
