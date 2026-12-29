namespace SkiliteScholar.Domain.Questionnaires;

/// <summary>Publication, collection and synchronisation are independent of academic instrument approval.</summary>
public enum GooglePublicationState { Preparing, ResourceCreated, Verifying, Published, ReconciliationRequired, Failed, Disconnected }
public enum GoogleCollectionState { Unknown, NotStarted, AcceptingResponses, Closed, ResponsesAvailable }
public enum GoogleSynchronizationState { Never, Running, UpToDate, ChangesDetected, Failed, AuthorizationRequired, Conflict }
public enum GoogleSpreadsheetMode { None, NativeLinkedVerified, IndependentMirror, ExistingReadOnly }
public enum GoogleCollectionOperationKind { Publish, Synchronize, Spreadsheet, ChangeCollection, ResolveConflict }
public enum GoogleCollectionOperationState { Running, Completed, Failed, Uncertain, Cancelled, Conflict }
public enum QuestionnaireParticipationState { NotRecorded, Accepted, Refused, AwaitingConsent, ExcludedByResearcher, AwaitingDataReview, HistoricalCollectionReviewRequired }

/// <summary>
/// One immutable published instrument version and its mutable, independently verified collection state.
/// Tokens and response payloads never belong in this record. Older publication snapshots are retained.
/// </summary>
public sealed class GoogleQuestionnairePublication
{
    public Guid Id { get; set; }
    public Guid ResearcherId { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid QuestionnaireId { get; set; }
    public Guid InstrumentRevisionId { get; set; }
    public int PublishedLocalRevision { get; set; }
    public string StructureFingerprint { get; set; } = "";
    public string MeasurementFingerprint { get; set; } = "";
    public string LocalSnapshotJson { get; set; } = "";
    public string PlanJson { get; set; } = "";
    public string ExternalQuestionMapJson { get; set; } = "[]";
    public string? VerifiedExternalJson { get; set; }
    public string? ExternalFormId { get; set; }
    public string? ExternalRevisionId { get; set; }
    public string? ResponderUri { get; set; }
    public string? EditorUri { get; set; }
    public string DestinationAccount { get; set; } = "";
    public bool IsCurrent { get; set; }
    public bool IsSimulated { get; set; }
    public bool MixedCollectionApproved { get; set; }
    public string? MixedCollectionReason { get; set; }
    public GooglePublicationState PublicationState { get; set; }
    public GoogleCollectionState CollectionState { get; set; }
    public GoogleSynchronizationState SynchronizationState { get; set; }
    public GoogleSpreadsheetMode SpreadsheetMode { get; set; }
    public string? SpreadsheetId { get; set; }
    public int? WorksheetId { get; set; }
    public string? WorksheetTitle { get; set; }
    public string? LastMirrorFingerprint { get; set; }
    public string? ResponseCursor { get; set; }
    public string? LastReconciliationJson { get; set; }
    public Guid? ActiveSyncOperationId { get; set; }
    public DateTime? SyncLeaseUntilUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public DateTime? PublishedUtc { get; set; }
    public DateTime? LastSuccessfulSyncUtc { get; set; }
    public int Version { get; set; }
}

/// <summary>
/// Durable external-operation receipt. An ambiguous create is Uncertain, never silently retried.
/// Operation keys deduplicate publication intents; completed sync receipts remain an audit history.
/// </summary>
public sealed class GoogleCollectionOperation
{
    public Guid Id { get; set; }
    public Guid ResearcherId { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid QuestionnaireId { get; set; }
    public Guid PublicationId { get; set; }
    public GoogleCollectionOperationKind Kind { get; set; }
    public GoogleCollectionOperationState State { get; set; }
    public string OperationKey { get; set; } = "";
    public string Stage { get; set; } = "";
    public string? KnownExternalId { get; set; }
    public string? RequestJson { get; set; }
    public string? OutcomeJson { get; set; }
    public string? SafeError { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public DateTime? CompletedUtc { get; set; }
    public int Version { get; set; }
}

/// <summary>Private, append-only prior response state; excluded from logs, AI context and instrument exports.</summary>
public sealed class GoogleResponseRevision
{
    public Guid Id { get; set; }
    public Guid ResearcherId { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid QuestionnaireId { get; set; }
    /// <summary>Null for quarantined incoming payloads that could not safely become a canonical respondent.</summary>
    public Guid? RespondentId { get; set; }
    public string? ExternalResponseId { get; set; }
    public Guid? OperationId { get; set; }
    public string SourceResourceId { get; set; } = "";
    public string Reason { get; set; } = "";
    public string SnapshotJson { get; set; } = "";
    public DateTime CreatedUtc { get; set; }
}

/// <summary>Preserves a three-way structure conflict without overwriting local or external academic content.</summary>
public sealed class GoogleCollectionConflict
{
    public Guid Id { get; set; }
    public Guid ResearcherId { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid QuestionnaireId { get; set; }
    public Guid PublicationId { get; set; }
    public string LocalSnapshotJson { get; set; } = "";
    public string PublishedExternalJson { get; set; } = "";
    public string CurrentExternalJson { get; set; } = "";
    public string Summary { get; set; } = "";
    public bool Resolved { get; set; }
    public string? Resolution { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>Response-free durable batch intent and per-instrument progress; successful publications survive restarts.</summary>
public sealed class GooglePublicationBatchReceipt
{
    public Guid Id { get; set; }
    public Guid ResearcherId { get; set; }
    public Guid WorkspaceId { get; set; }
    public string OperationKey { get; set; } = "";
    public string RequestsJson { get; set; } = "[]";
    public string OutcomesJson { get; set; } = "[]";
    public GoogleCollectionOperationState State { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public int Version { get; set; }
}
