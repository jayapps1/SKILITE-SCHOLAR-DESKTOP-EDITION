namespace SkiliteScholar.Cloud.Domain.Storage;

public enum CloudSyncStatus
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

public enum StorageReservationStatus
{
    Reserved = 0,
    Committed = 1,
    Released = 2,
    Expired = 3
}

public enum CloudObjectCategory
{
    WorkspaceMetadata = 0,
    ResearchStarter = 1,
    Template = 2,
    AcademicSource = 3,
    ProjectEvidence = 4,
    ResearchNote = 5,
    ConversationDraft = 6,
    BackupArchive = 7,
    FutureDocument = 8
}

public enum SyncConflictResolution
{
    Unresolved = 0,
    KeepLocal = 1,
    KeepCloud = 2,
    KeepBoth = 3
}

public enum CloudBackupStatus
{
    Creating = 0,
    Completed = 1,
    Failed = 2,
    Expired = 3
}

public enum MalwareScanStatus
{
    NotConfigured = 0,
    Clean = 1,
    Quarantined = 2,
    ScanFailed = 3
}
