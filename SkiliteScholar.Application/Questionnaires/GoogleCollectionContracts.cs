using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Application.Questionnaires;

/// <summary>Only settings that can be applied or explicitly disclosed are represented here.</summary>
public sealed record GooglePublicationOptions(
    bool AcceptResponses = true,
    bool CollectRespondentEmail = false,
    bool RequireExplicitConsent = true,
    string? ConsentExceptionJustification = null,
    bool ClosingAsFinalInstruction = false,
    bool ConfirmMixedCollection = false,
    string? MixedCollectionReason = null);

public enum GoogleCompatibilitySeverity { Information, Warning, Blocking }

/// <summary>Compatibility is a technical assessment, never a declaration of scientific or ethics approval.</summary>
public sealed record GoogleCompatibilityFinding(string Code, GoogleCompatibilitySeverity Severity,
    string Message, Guid? QuestionId = null, bool RequiresAcknowledgement = false);

/// <summary>Structure-only snapshot; never contains respondent rows, raw answers or credentials.</summary>
public sealed record GoogleInstrumentSnapshot(Guid QuestionnaireId, int LocalRevision, string Title,
    string? Description, string? Population, string? Purpose, bool IsSimulated,
    QuestionnaireInstrumentDesign Design, IReadOnlyList<QuestionnaireQuestionDto> Questions);

/// <summary>Logical items are materialised in two passes so routing uses actual Google-assigned section IDs.</summary>
public sealed record GoogleFormPlannedItem(string LogicalKey, string Title, string? Description,
    Guid? QuestionId, Guid? SectionId, string PayloadJson);

public sealed record GoogleExternalQuestionMap(Guid LocalQuestionId, string ExternalQuestionId, string? GridRow = null);

/// <summary>Exact preview and fingerprints bind confirmation to the saved instrument and destination account.</summary>
public sealed record GooglePublicationReadiness(Guid WorkspaceId, Guid QuestionnaireId, int LocalRevision,
    string DestinationAccount, string Fingerprint, string MeasurementFingerprint, string Preview,
    GoogleInstrumentSnapshot Snapshot, IReadOnlyList<GoogleFormPlannedItem> Items,
    IReadOnlyList<GoogleCompatibilityFinding> Findings)
{
    public string StructureFingerprint { get; init; } = "";
    public bool CanPublish => Findings.All(f => f.Severity != GoogleCompatibilitySeverity.Blocking);
    public IReadOnlyList<string> RequiredAcknowledgements => Findings.Where(f => f.RequiresAcknowledgement).Select(f => f.Code).Distinct().ToArray();
}

/// <summary>Explicit researcher authorisation is required before any external mutation.</summary>
public sealed record PublishGoogleQuestionnaireRequest(Guid WorkspaceId, Guid QuestionnaireId, int ExpectedRevision,
    string ReadinessFingerprint, GooglePublicationOptions Options, bool ExternalActionsAuthorized,
    bool SimulatedPublicationConfirmed, IReadOnlyList<string> AcknowledgedWarnings, string? WarningJustification = null);

public sealed record GooglePublicationDto(Guid Id, Guid QuestionnaireId, int PublishedLocalRevision,
    string? FormId, string? RespondentLink, string? EditorLink, string DestinationAccount, bool IsSimulated,
    GooglePublicationState Publication, GoogleCollectionState Collection, GoogleSynchronizationState Synchronization,
    GoogleSpreadsheetMode SpreadsheetMode, string? SpreadsheetId, DateTime? PublishedUtc, DateTime? LastSuccessfulSyncUtc,
    int Version, string? Message = null)
{
    public GoogleResponseReconciliation? Reconciliation { get; init; }
    public string PublicationLabel => Publication switch
    {
        GooglePublicationState.Preparing => "Preparing publication", GooglePublicationState.ResourceCreated => "External form created; verification pending",
        GooglePublicationState.Verifying => "Verifying published structure", GooglePublicationState.Published => "Published",
        GooglePublicationState.ReconciliationRequired => "Recovery required", GooglePublicationState.Failed => "Publication failed",
        GooglePublicationState.Disconnected => "Historical collection connection", _ => "Publication status unavailable"
    };
    public string CollectionLabel => Collection switch
    {
        GoogleCollectionState.AcceptingResponses => "Accepting responses", GoogleCollectionState.NotStarted => "Not collecting",
        GoogleCollectionState.Closed => "Collection closed", GoogleCollectionState.ResponsesAvailable => "Responses available; collection availability not verified",
        _ => "Collection status unavailable"
    };
    public string SynchronizationLabel => Synchronization switch
    {
        GoogleSynchronizationState.Never => "Not synchronized", GoogleSynchronizationState.Running => "Synchronization in progress",
        GoogleSynchronizationState.UpToDate => "Last requested synchronization completed", GoogleSynchronizationState.ChangesDetected => "Changes require review",
        GoogleSynchronizationState.Failed => "Synchronization failed", GoogleSynchronizationState.AuthorizationRequired => "Reconnect Google",
        GoogleSynchronizationState.Conflict => "External changes require review", _ => "Synchronization status unavailable"
    };
    public string SpreadsheetLabel => SpreadsheetMode switch { GoogleSpreadsheetMode.NativeLinkedVerified => "Native linked spreadsheet verified", GoogleSpreadsheetMode.IndependentMirror => "Independent response-version mirror", GoogleSpreadsheetMode.ExistingReadOnly => "Existing spreadsheet, read-only", _ => "No spreadsheet connected" };
    public string DisplayTitle => $"Version {PublishedLocalRevision} · {PublicationLabel} · {CollectionLabel}";
}

public sealed record GooglePublicationOutcome(bool Succeeded, GooglePublicationDto? Publication,
    Guid? OperationId, bool RequiresReconciliation, string Message);

/// <summary>Counts report distinct stages; unknown Google UI totals are null, not invented from retrieved data.</summary>
public sealed record GoogleResponseReconciliation(
    int? GoogleReportedCount, int RetrievedRecords, int DistinctExternalIds, int? SpreadsheetRows,
    int LocalRecords, int DuplicateExternalRecords, int InvalidRecords, int ConsentRefusals,
    int IneligibleRecords, int ExcludedRecords, int AwaitingReview, int UnavailableRemotely,
    int AvailableForAnalysis, bool CompleteRetrieval, IReadOnlyList<string> Explanations)
{
    public int? DatasetRevision { get; init; }
}

public sealed record SynchronizeGooglePublicationRequest(Guid WorkspaceId, Guid PublicationId, Guid OperationId,
    bool FullReconciliation = false);

public sealed record GooglePublicationSyncOutcome(bool Succeeded, Guid OperationId, int Added, int Updated,
    int PreservedOverrides, GoogleResponseReconciliation Reconciliation, string Message);

public sealed record GooglePublicationBatchOutcome(IReadOnlyList<GooglePublicationOutcome> Results)
{
    public Guid? BatchId { get; init; }
    public string? Message { get; init; }
    public bool AllSucceeded => Results.Count > 0 && Results.All(r => r.Succeeded);
}

public sealed record GooglePublicationBatchDto(Guid Id, Guid WorkspaceId, GoogleCollectionOperationState State,
    DateTime CreatedUtc, DateTime UpdatedUtc, IReadOnlyList<PublishGoogleQuestionnaireRequest> Requests,
    IReadOnlyList<GooglePublicationOutcome> Results)
{
    public string DisplayLabel => $"{CreatedUtc:yyyy-MM-dd HH:mm} UTC · {Results.Count(r => r.Succeeded)}/{Requests.Count} completed · {State}";
}

public sealed record GoogleSpreadsheetConnectionRequest(Guid WorkspaceId, Guid PublicationId,
    GoogleSpreadsheetMode Mode, string? SpreadsheetId, bool ExternalActionsAuthorized, int ExpectedPublicationVersion);

public sealed record GooglePublicationHistoryDto(Guid OperationId, GoogleCollectionOperationKind Kind,
    GoogleCollectionOperationState State, string Stage, DateTime CreatedUtc, DateTime UpdatedUtc, string? SafeError);

public enum GoogleConflictResolution { VerifyRestoredPublishedStructure, RetainHistoryAndUseSeparatePublication }
public sealed record GoogleStructureChange(string Source, string Change, string Before, string After,
    bool OptionsChanged, bool RoutingChanged, bool ValidationChanged);
public sealed record GoogleCollectionConflictReviewDto(Guid Id, Guid PublicationId, int PublicationVersion, int LocalRevision,
    DateTime ObservedUtc, string LocalPreview, string PublishedPreview, string ExternalPreview,
    IReadOnlyList<GoogleStructureChange> Changes, bool MeasurementFingerprintMatches, bool Resolved, string? Resolution)
{
    public int LocalResponseCount { get; init; }
    public string DisplayLabel => $"Observed {ObservedUtc:yyyy-MM-dd HH:mm} UTC · {(Resolved ? "Reviewed resolution retained" : "Review required")}";
}
/// <summary>Exact review version and justification bind a local resolution; this request never silently changes Google questions.</summary>
public sealed record ResolveGoogleCollectionConflictRequest(Guid WorkspaceId, Guid ConflictId, int ExpectedPublicationVersion,
    int ExpectedLocalRevision, GoogleConflictResolution Resolution, bool ReviewConfirmed, string Justification,
    Guid? SeparatePublicationId = null);
/// <summary>Eligibility review changes analysis inclusion, never raw external answers or remote submissions.</summary>
public sealed record ReviewGoogleResponseEligibilityRequest(Guid WorkspaceId, Guid QuestionnaireId, Guid RespondentId,
    int ExpectedDatasetRevision, bool Exclude, string Justification);
public sealed record GoogleResponseReviewRecordDto(Guid Id, string? ExternalResponseId, DateTime CreatedUtc, string Reason)
{
    public string DisplayLabel => $"{CreatedUtc:yyyy-MM-dd HH:mm} UTC · {Reason}";
}
public sealed record GoogleResponseReviewPageDto(int Page, IReadOnlyList<GoogleResponseReviewRecordDto> Records, bool HasMore);
/// <summary>Private researcher-only payload; never include this contract in Writer context, AI requests, logs or instrument exports.</summary>
public sealed record GooglePrivateResponseReviewDto(Guid Id, string OriginalPayloadJson);

/// <summary>Deterministic collection operations use no AI service and preserve canonical questionnaire identities.</summary>
public interface IGoogleQuestionnaireCollectionService
{
    Task<GooglePublicationReadiness> AssessPublicationAsync(Guid workspaceId, Guid questionnaireId,
        GooglePublicationOptions options, CancellationToken cancellationToken = default);
    Task<GooglePublicationOutcome> PublishAsync(PublishGoogleQuestionnaireRequest request, CancellationToken cancellationToken = default);
    Task<GooglePublicationBatchOutcome> PublishBatchAsync(IReadOnlyList<PublishGoogleQuestionnaireRequest> requests, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GooglePublicationBatchDto>> ListPublicationBatchesAsync(Guid workspaceId, CancellationToken cancellationToken = default);
    Task<GooglePublicationBatchOutcome> ResumePublicationBatchAsync(Guid workspaceId, Guid batchId,
        IReadOnlyList<PublishGoogleQuestionnaireRequest> correctedFailedRequests, bool externalActionsAuthorized, CancellationToken cancellationToken = default);
    Task<GooglePublicationOutcome> ReconcilePublicationAsync(Guid workspaceId, Guid publicationId, bool externalActionsAuthorized,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GooglePublicationDto>> ListPublicationsAsync(Guid workspaceId, Guid questionnaireId, CancellationToken cancellationToken = default);
    Task<GooglePublicationSyncOutcome> SynchronizeAsync(SynchronizeGooglePublicationRequest request, CancellationToken cancellationToken = default);
    Task<GooglePublicationOutcome> ConnectSpreadsheetAsync(GoogleSpreadsheetConnectionRequest request, CancellationToken cancellationToken = default);
    Task<GooglePublicationOutcome> SetCollectionOpenAsync(Guid workspaceId, Guid publicationId, int expectedVersion,
        bool acceptingResponses, bool externalActionsAuthorized, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GooglePublicationHistoryDto>> GetCollectionHistoryAsync(Guid workspaceId, Guid questionnaireId,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GoogleCollectionConflictReviewDto>> ListCollectionConflictsAsync(Guid workspaceId, Guid publicationId,
        CancellationToken cancellationToken = default);
    Task<GooglePublicationOutcome> ResolveCollectionConflictAsync(ResolveGoogleCollectionConflictRequest request,
        CancellationToken cancellationToken = default);
    Task<QuestionnaireDetailDto> ReviewResponseEligibilityAsync(ReviewGoogleResponseEligibilityRequest request,
        CancellationToken cancellationToken = default);
    Task<GoogleResponseReviewPageDto> ListResponseReviewRecordsAsync(Guid workspaceId, Guid publicationId, int page = 0,
        bool includeHistorical = false, CancellationToken cancellationToken = default);
    Task<GooglePrivateResponseReviewDto> GetPrivateResponseReviewAsync(Guid workspaceId, Guid publicationId, Guid reviewId,
        CancellationToken cancellationToken = default);
}
