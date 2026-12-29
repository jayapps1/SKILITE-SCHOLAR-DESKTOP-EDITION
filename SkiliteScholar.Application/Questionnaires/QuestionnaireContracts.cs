using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Application.Questionnaires;

public sealed record QuestionnaireSummaryDto(
    Guid Id,
    Guid WorkspaceId,
    string Title,
    string? Description,
    QuestionnaireStatus Status,
    DatasetSourceType SourceType,
    int DatasetRevision,
    int QuestionCount,
    int RespondentCount,
    int MappedQuestionCount,
    string? OriginalSourceFileName,
    DateTime CreatedUtc,
    DateTime UpdatedUtc)
{
    public string InstrumentReviewState { get; init; } = "Draft";
    public string InstrumentReviewLabel => InstrumentReviewState switch
    {
        "UnderReview" => "Under review", "Approved" => "Approved locally", "ReadyForCollection" => "Ready for collection",
        "RevisionRequired" => "Revision required", _ => "Draft instrument"
    };
    public string? TargetPopulation { get; init; }
    public string? ResearchPurpose { get; init; }
    public bool IsSimulated { get; init; }
    public bool HasGoogleCollection { get; init; }
    public string ResponseActionLabel => RespondentCount > 0 || HasGoogleCollection
        || SourceType is DatasetSourceType.GoogleForms or DatasetSourceType.GoogleSheets ? "View Responses" : "Enter Responses";
}

public sealed record QuestionnaireQuestionOptionDto(
    Guid Id,
    string Label,
    double? NumericValue,
    int DisplayOrder);

public sealed record QuestionnaireMappingDto(
    Guid Id,
    Guid QuestionId,
    Guid? ResearchObjectiveId,
    Guid? ResearchQuestionId,
    Guid? TemplateSectionId,
    string? MappingNotes);

public sealed record QuestionnaireQuestionDto(
    Guid Id,
    string? SectionTitle,
    string VariableCode,
    string QuestionText,
    QuestionnaireQuestionType QuestionType,
    bool IsRequired,
    int DisplayOrder,
    int? ScaleMin,
    int? ScaleMax,
    string? ScaleMinLabel,
    string? ScaleMaxLabel,
    string? OriginalColumnHeader,
    IReadOnlyList<QuestionnaireQuestionOptionDto> Options,
    IReadOnlyList<QuestionnaireMappingDto> Mappings)
{
    public QuestionnaireFieldRole FieldRole { get; init; }
    public double ClassificationConfidence { get; init; }
    public bool ClassificationConfirmed { get; init; }
    public QuestionnaireMappingStatus MappingStatus { get; init; }
    public double MappingConfidence { get; init; }
    public string DisplayQuestion => OriginalColumnHeader ?? QuestionText;
}

public sealed record QuestionnaireResponseValueDto(
    Guid Id,
    Guid QuestionId,
    string? RawValue,
    string? CleanedValue,
    bool IsMissing,
    string? ValidationWarning,
    bool HasUserCleanedOverride = false,
    string? SyncConflictNote = null)
{
    public QuestionnaireResponseDisposition Disposition { get; init; }
    public string AvailabilityLabel => Disposition switch
    {
        QuestionnaireResponseDisposition.SkippedByBranching => "Deliberately skipped by routing",
        QuestionnaireResponseDisposition.NotAskedInInstrumentRevision => "Not asked in the collected instrument version",
        QuestionnaireResponseDisposition.HistoricalInstrumentReviewRequired => "Historical instrument review required",
        _ => IsMissing ? "Unanswered applicable question" : "Response available"
    };
}

public sealed record QuestionnaireRespondentDto(
    Guid Id,
    string RespondentCode,
    DateTime? SubmittedTimestampUtc,
    int? SourceRowNumber,
    bool IsPotentialDuplicate,
    IReadOnlyList<QuestionnaireResponseValueDto> Values,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    string? ExternalResponseId = null,
    string? ContributorLabel = null,
    bool IsRemoteDeletedPendingReview = false)
{
    public string? ExternalSourceResourceId { get; init; }
    public QuestionnaireParticipationState ParticipationState { get; init; }
    public bool IsExternalResponse => !string.IsNullOrWhiteSpace(ExternalResponseId) || !string.IsNullOrWhiteSpace(ExternalSourceResourceId);
    public bool IsLocalResponse => !IsExternalResponse;
    public string ExternalReviewActionLabel => ParticipationState == QuestionnaireParticipationState.ExcludedByResearcher
        ? "Request eligibility revalidation" : "Exclude; retain raw";
    public string CollectionEligibilityLabel => ParticipationState switch
    {
        QuestionnaireParticipationState.Accepted => "Consent accepted",
        QuestionnaireParticipationState.Refused => "Consent refused; excluded",
        QuestionnaireParticipationState.AwaitingConsent => "Consent review required",
        QuestionnaireParticipationState.AwaitingDataReview => "Response validation review required",
        QuestionnaireParticipationState.HistoricalCollectionReviewRequired => "Historical collection; comparability review required",
        QuestionnaireParticipationState.ExcludedByResearcher => "Excluded by researcher",
        _ => "No managed consent decision recorded"
    };
}

public sealed record DatasetRevisionDto(
    Guid Id,
    int RevisionNumber,
    DatasetSourceType SourceType,
    string? OriginalFileName,
    string? FileContentHash,
    string? WorksheetName,
    int ImportedRowCount,
    string Summary,
    DateTime CreatedUtc,
    string? ContributorLabel = null,
    string? ExternalResourceId = null);

public sealed record DatasetValidationSummaryDto(
    int TotalRespondents,
    int TotalQuestions,
    int MissingRequiredCellCount,
    int InvalidValueCellCount,
    int PotentialDuplicateRespondentCount,
    IReadOnlyList<string> Warnings);

public sealed record QuestionnaireDetailDto(
    Guid Id,
    Guid WorkspaceId,
    string Title,
    string? Description,
    QuestionnaireStatus Status,
    DatasetSourceType SourceType,
    int DatasetRevision,
    string? OriginalSourceFileName,
    string? OriginalSourceFileHash,
    string? SourceWorksheetName,
    bool IsWorkspaceArchived,
    IReadOnlyList<QuestionnaireQuestionDto> Questions,
    IReadOnlyList<QuestionnaireRespondentDto> Respondents,
    IReadOnlyList<DatasetRevisionDto> Revisions,
    DatasetValidationSummaryDto Validation,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    string? ExternalResourceId = null,
    DateTime? LastSyncedUtc = null,
    string? LastSyncStatus = null,
    string? LastSyncError = null,
    bool IsSharedExternalResource = false,
    string? ConnectedGoogleAccountEmail = null,
    string? ExternalRowIdentityColumn = null)
{
    public InstrumentApprovalState InstrumentApproval { get; init; } = InstrumentApprovalState.Draft;
    public string? TargetPopulation { get; init; }
    public string? ResearchPurpose { get; init; }
    public bool IsSimulated { get; init; }
}

public sealed record CreateQuestionnaireRequest(
    string Title,
    string? Description = null,
    DatasetSourceType SourceType = DatasetSourceType.ManualEntry);

public sealed record SaveQuestionnaireQuestionRequest(
    Guid Id,
    string? SectionTitle,
    string? VariableCode,
    string QuestionText,
    QuestionnaireQuestionType QuestionType,
    bool IsRequired,
    int DisplayOrder,
    IReadOnlyList<string> OptionLabels,
    int? ScaleMin = null,
    int? ScaleMax = null,
    string? ScaleMinLabel = null,
    string? ScaleMaxLabel = null,
    string? OriginalColumnHeader = null)
{
    /// <summary>Optional authoring metadata; omitted metadata preserves the existing stable item's design.</summary>
    public QuestionnaireItemDesign? Design { get; init; }
}

public sealed record SaveRespondentAnswerRequest(
    Guid QuestionId,
    string? RawValue,
    string? CleanedValue = null);

public sealed record SaveRespondentRequest(
    Guid? RespondentId,
    string? RespondentCode,
    DateTime? SubmittedTimestampUtc,
    IReadOnlyList<SaveRespondentAnswerRequest> Answers);

public sealed record SaveQuestionMappingsRequest(
    IReadOnlyList<Guid> ResearchObjectiveIds,
    IReadOnlyList<Guid> ResearchQuestionIds,
    Guid? TemplateSectionId,
    string? MappingNotes = null);

// ==================== EXCEL & CSV IMPORT CONTRACTS ====================

public sealed record TabularColumnSuggestionDto(
    int ColumnIndex,
    string RawHeader,
    string NormalizedHeader,
    bool IsDuplicateHeader,
    bool IsMetadataOrTimestampColumn,
    QuestionnaireQuestionType SuggestedQuestionType,
    IReadOnlyList<string> DetectedDistinctOptions,
    IReadOnlyList<string> SampleValues,
    int MissingValueCount,
    Guid? SuggestedExistingQuestionId = null);

public sealed record TabularImportPreviewResult(
    bool Succeeded,
    string? SourceFilePath,
    string? OriginalFileName,
    string? FileContentHash,
    DatasetSourceType SourceType,
    IReadOnlyList<string> AvailableWorksheets,
    string? SelectedWorksheetName,
    int SelectedHeaderRowIndex,
    int TotalDataRowCount,
    IReadOnlyList<TabularColumnSuggestionDto> Columns,
    IReadOnlyList<IReadOnlyList<string>> PreviewRows,
    IReadOnlyList<string> Warnings,
    string? ErrorMessage);

public sealed record TabularColumnMappingDto(
    int ColumnIndex,
    bool IncludeColumn,
    bool TreatAsTimestampMetadata,
    Guid? TargetExistingQuestionId,
    string QuestionText,
    string? SectionTitle,
    QuestionnaireQuestionType QuestionType,
    bool IsRequired,
    IReadOnlyList<string> OptionLabels);

public sealed record CommitTabularImportRequest(
    Guid WorkspaceId,
    Guid? TargetQuestionnaireId,
    string? NewQuestionnaireTitle,
    string? NewQuestionnaireDescription,
    string SourceFilePath,
    string? SelectedWorksheetName,
    int HeaderRowIndex,
    IReadOnlyList<TabularColumnMappingDto> ColumnMappings,
    string? ContributorLabel = null,
    string? RowIdentityColumnHeader = null);

public sealed record TabularImportOutcome(
    bool Succeeded,
    Guid? QuestionnaireId,
    int QuestionsCreated,
    int RespondentsImported,
    int ValidationWarningCount,
    IReadOnlyList<string> Warnings,
    string? ErrorMessage);

// ==================== PII-FREE AI CONTEXT METADATA ====================

public sealed record QuestionnaireVariableContextDto(
    string VariableCode,
    string QuestionText,
    QuestionnaireQuestionType QuestionType,
    IReadOnlyList<Guid> MappedObjectiveIds,
    IReadOnlyList<Guid> MappedResearchQuestionIds,
    Guid? MappedTemplateSectionId);

/// <summary>
/// PII-free, aggregate-only questionnaire metadata exposed to the AI Research Context Engine.
/// NEVER contains raw respondent rows or personally identifiable respondent data.
/// </summary>
public sealed record QuestionnaireContextSummaryDto(
    Guid QuestionnaireId,
    string Title,
    int DatasetRevision,
    DatasetSourceType SourceType,
    int QuestionCount,
    int RespondentCount,
    IReadOnlyList<QuestionnaireVariableContextDto> Variables,
    DateTime? LastSyncedUtc = null,
    string? SyncStatus = null)
{
    public string InstrumentReviewState { get; init; } = "Draft";
    public bool IsInstrumentApproved => InstrumentReviewState is "Approved" or "ReadyForCollection";
    public int VerifiedPublicationCount { get; init; }
    public GoogleCollectionState? RecordedCollectionState { get; init; }
    public GoogleSynchronizationState? RecordedSynchronizationState { get; init; }
    public int? CurrentValidatedResponseCount { get; init; }
    public int? CurrentPublicationResponseCount { get; init; }
    public int OtherOrLocalSourceResponseCount { get; init; }
    public int UnverifiedLegacyProvenanceCount { get; init; }
    public int CurrentAnalysisCount { get; init; }
    public int CurrentApprovedFindingCount { get; init; }
    public int StaleAnalysisCount { get; init; }
    public string CollectionLifecycleSummary => $"Instrument designed; locally approved: {IsInstrumentApproved}; "
        + $"verified app publication versions: {VerifiedPublicationCount}; recorded collection state: {RecordedCollectionState?.ToString() ?? "not verified"}; "
        + $"recorded source synchronization: {RecordedSynchronizationState?.ToString() ?? "not verified"}; "
        + $"stored response rows: {RespondentCount}; validated analysis-eligible rows at this dataset revision: {CurrentValidatedResponseCount?.ToString() ?? "not verified"}; "
        + $"rows identified to the current publication: {CurrentPublicationResponseCount?.ToString() ?? "not verified"}; "
        + $"other/local/historical-source rows: {OtherOrLocalSourceResponseCount}; legacy rows with unverified external provenance: {UnverifiedLegacyProvenanceCount}; "
        + $"current saved analyses: {CurrentAnalysisCount}; current approved findings: {CurrentApprovedFindingCount}; stale analyses/findings requiring review: {StaleAnalysisCount}. "
        + "Recorded state is not a live completion certificate. Publication alone proves neither administration, respondent completion, technical implementation nor objective achievement.";
    public bool IsSimulated { get; init; }
    public string? Population { get; init; }
    public string? Purpose { get; init; }
}

public interface IQuestionnaireWorkbenchService
{
    /// <summary>Copies instrument structure into new identities without responses, external credentials or approval.</summary>
    Task<QuestionnaireDetailDto> DuplicateInstrumentAsync(Guid workspaceId, Guid questionnaireId, string title,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();
    /// <summary>Records explicit content decisions without editing words, mappings or raw responses.</summary>
    Task<QuestionnaireDetailDto> ReviewContentAsync(ReviewQuestionnaireContentRequest request,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();
    /// <summary>Restores an owned response-free draft as a new revision; collected instruments are never rewritten by restoration.</summary>
    Task<QuestionnaireDetailDto> RestoreInstrumentRevisionAsync(Guid workspaceId, Guid questionnaireId, Guid revisionId,
        int expectedRevision, string reason, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    Task<QuestionnaireAmendmentImpact> PreviewAmendmentAsync(AmendQuestionnaireStructureRequest request,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();
    Task<QuestionnaireAmendmentImpact> PreviewBulkAmendmentAsync(AppendQuestionnaireBulkRequest request,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();
    /// <summary>Records a quality finding decision without changing question wording or removing the audit finding.</summary>
    Task<QuestionnaireDetailDto> ReviewQualityFindingAsync(ReviewQuestionnaireQualityRequest request,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();
    Task<QuestionnaireDetailDto> AppendReviewedBulkAsync(AppendQuestionnaireBulkRequest request,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();
    /// <summary>Applies a revision-guarded structure edit after reviewing collected-data impact.</summary>
    Task<QuestionnaireDetailDto> AmendStructureAsync(AmendQuestionnaireStructureRequest request,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();
    /// <summary>Atomically creates a canonical draft instrument, optionally linked to an approved Part A plan.</summary>
    Task<QuestionnaireDetailDto> CreateAuthoredAsync(Guid workspaceId, CreateAuthoredQuestionnaireRequest request,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();
    /// <summary>Reads design-only metadata without returning respondent values.</summary>
    Task<QuestionnaireInstrumentDesign> GetInstrumentDesignAsync(Guid workspaceId, Guid questionnaireId, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();
    /// <summary>Saves a reviewed design using the canonical questionnaire revision concurrency token.</summary>
    Task<QuestionnaireDetailDto> SaveInstrumentDesignAsync(Guid workspaceId, Guid questionnaireId, int expectedRevision,
        QuestionnaireInstrumentDesign design, string amendmentReason, bool impactReviewed = false, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();
    /// <summary>Explicit local approval requires a current revision and no structural blockers.</summary>
    Task<QuestionnaireDetailDto> SetInstrumentApprovalAsync(Guid workspaceId, Guid questionnaireId, int expectedRevision,
        InstrumentApprovalState state, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    /// <summary>Returns structure-only history; response data is never copied into these snapshots.</summary>
    Task<IReadOnlyList<QuestionnaireInstrumentRevisionDto>> GetInstrumentHistoryAsync(Guid workspaceId, Guid questionnaireId,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();
    Task<QuestionnaireDetailDto> ConfigureStudyAsync(Guid workspaceId, Guid questionnaireId, int expectedRevision,
        string? population, string? purpose, bool simulated, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();
    Task<QuestionnaireDetailDto> SetClassificationAsync(Guid workspaceId, Guid questionnaireId, Guid questionId,
        int expectedRevision, QuestionnaireFieldRole role, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();
    Task<IReadOnlyList<QuestionnaireMappingSuggestionDto>> SuggestMappingsAsync(Guid workspaceId, Guid questionnaireId,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();
    Task<QuestionnaireDetailDto> ApplyMappingReviewAsync(BulkQuestionnaireMappingRequest request,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();
    Task<QuestionnaireDetailDto> ArchiveQuestionnaireAsync(Guid workspaceId, Guid questionnaireId, bool archive,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();
    Task<IReadOnlyList<QuestionnaireSummaryDto>> ListAsync(Guid workspaceId, CancellationToken cancellationToken = default);
    Task<QuestionnaireDetailDto?> GetByIdAsync(Guid workspaceId, Guid questionnaireId, CancellationToken cancellationToken = default);
    Task<QuestionnaireDetailDto> CreateAsync(Guid workspaceId, CreateQuestionnaireRequest request, CancellationToken cancellationToken = default);
    Task<QuestionnaireDetailDto> UpdateMetadataAsync(Guid workspaceId, Guid questionnaireId, string title, string? description, CancellationToken cancellationToken = default);
    Task DeleteAsync(Guid workspaceId, Guid questionnaireId, CancellationToken cancellationToken = default);

    Task<QuestionnaireDetailDto> SaveQuestionsAsync(
        Guid workspaceId,
        Guid questionnaireId,
        IReadOnlyList<SaveQuestionnaireQuestionRequest> questions,
        CancellationToken cancellationToken = default);

    Task<QuestionnaireDetailDto> BulkAddQuestionsAsync(
        Guid workspaceId,
        Guid questionnaireId,
        string rawMultilineQuestions,
        string? sectionTitle = null,
        QuestionnaireQuestionType defaultType = QuestionnaireQuestionType.OpenEndedText,
        CancellationToken cancellationToken = default);

    Task<QuestionnaireDetailDto> SaveRespondentAsync(
        Guid workspaceId,
        Guid questionnaireId,
        SaveRespondentRequest request,
        CancellationToken cancellationToken = default);

    Task<QuestionnaireDetailDto> BulkSaveRespondentsAsync(
        Guid workspaceId,
        Guid questionnaireId,
        IReadOnlyList<SaveRespondentRequest> respondents,
        CancellationToken cancellationToken = default);

    Task<QuestionnaireDetailDto> DeleteRespondentAsync(
        Guid workspaceId,
        Guid questionnaireId,
        Guid respondentId,
        CancellationToken cancellationToken = default);

    Task<QuestionnaireDetailDto> SaveQuestionMappingsAsync(
        Guid workspaceId,
        Guid questionnaireId,
        Guid questionId,
        SaveQuestionMappingsRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<QuestionnaireContextSummaryDto>> BuildContextSummariesAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default);
}

public interface ITabularDatasetImportService
{
    Task<TabularImportPreviewResult> InspectFileAsync(
        string filePath,
        string? worksheetName = null,
        int? headerRowIndex = null,
        IReadOnlyList<QuestionnaireQuestionDto>? existingQuestions = null,
        CancellationToken cancellationToken = default);

    Task<TabularImportOutcome> CommitImportAsync(
        CommitTabularImportRequest request,
        CancellationToken cancellationToken = default);
}

public sealed record QuestionnaireMappingSuggestionDto(Guid QuestionId, string QuestionLabel,
    QuestionnaireFieldRole FieldRole, IReadOnlyList<Guid> ObjectiveIds, IReadOnlyList<Guid> ResearchQuestionIds,
    Guid? TemplateSectionId, double Confidence, string Reason, QuestionnaireMappingStatus Status, string Fingerprint,
    int DatasetRevision, string ObjectiveLabels, string ResearchQuestionLabels, string? SectionLabel);
public enum MappingReviewAction { Approve, ClearSuggestion, Reset }
public sealed record BulkQuestionnaireMappingRequest(Guid WorkspaceId, Guid QuestionnaireId, int ExpectedRevision,
    IReadOnlyList<Guid> QuestionIds, MappingReviewAction Action, bool HighConfidenceOnly = false);
