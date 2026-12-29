using SkiliteScholar.Domain.Workspaces;

namespace SkiliteScholar.Domain.Questionnaires;

public enum QuestionnaireFieldRole { ResearchItem = 0, Demographic = 1, Administrative = 2, ScreeningReview = 3, Excluded = 4 }
public enum QuestionnaireMappingStatus { Unmapped = 0, Suggested = 1, Approved = 2, Manual = 3, RequiresReview = 4 }

/// <summary>Separates an unanswered applicable item from routing exclusions and historical measurement incompatibility.</summary>
public enum QuestionnaireResponseDisposition { Applicable = 0, SkippedByBranching = 1, NotAskedInInstrumentRevision = 2, HistoricalInstrumentReviewRequired = 3 }

public enum QuestionnaireQuestionType
{
    OpenEndedText = 0,
    YesNo = 1,
    SingleChoice = 2,
    MultipleChoice = 3,
    LikertScale = 4,
    Numeric = 5,
    Date = 6,
    ShortText = 7,
    LongText = 8,
    Dropdown = 9,
    RatingScale = 10,
    AgreementScale = 11,
    FrequencyScale = 12,
    SatisfactionScale = 13,
    Ranking = 14,
    MultipleChoiceGrid = 15,
    CheckboxGrid = 16,
    Checkboxes = 17
}

public enum DatasetSourceType
{
    ManualEntry = 0,
    ExcelImport = 1,
    CsvImport = 2,
    GoogleForms = 3,
    GoogleSheets = 4,
    DocumentExtracted = 5
}

public enum QuestionnaireStatus
{
    Draft = 0,
    Active = 1,
    Archived = 2
}

/// <summary>
/// Workspace-owned research questionnaire and associated survey dataset.
/// Kept strictly separate from academic Research Questions stored in Research Starter.
/// </summary>
public sealed class ResearchQuestionnaire
{
    public const int MaxTitleLength = 200;
    public const int MaxDescriptionLength = 2000;

    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ResearcherId { get; set; }

    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? TargetPopulation { get; set; }
    public string? ResearchPurpose { get; set; }
    public bool IsSimulated { get; set; }
    public QuestionnaireStatus Status { get; set; } = QuestionnaireStatus.Draft;
    public DatasetSourceType SourceType { get; set; } = DatasetSourceType.ManualEntry;

    public int DatasetRevision { get; set; } = 1;
    /// <summary>Versioned authoring metadata; canonical questions and mappings remain authoritative.</summary>
    public string? InstrumentDesignJson { get; set; }
    /// <summary>Unique workspace-scoped successful batch identity prevents duplicate instruments during retries.</summary>
    public string? GenerationOperationKey { get; set; }
    /// <summary>Local authoring review state, independent of ethics approval and actual collection.</summary>
    public string InstrumentApprovalState { get; set; } = "Draft";
    public string? OriginalSourceFileName { get; set; }
    public string? OriginalSourceFileHash { get; set; }
    public string? SourceWorksheetName { get; set; }

    // Phase 2: External Google Forms / Google Sheets connection & synchronisation provenance
    public string? ExternalResourceId { get; set; }
    public string? ExternalResourceUrl { get; set; }
    public string? ExternalWorksheetId { get; set; }
    public string? ExternalRange { get; set; }
    public string? ExternalRowIdentityColumn { get; set; }
    public string? ConnectedGoogleAccountEmail { get; set; }
    public bool IsSharedExternalResource { get; set; }
    public DateTime? LastSyncedUtc { get; set; }
    public string? LastSyncStatus { get; set; }
    public string? LastSyncError { get; set; }

    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public Workspace? Workspace { get; set; }
    public ICollection<QuestionnaireQuestion> Questions { get; set; } = [];
    public ICollection<QuestionnaireRespondent> Respondents { get; set; } = [];
    public ICollection<QuestionnaireDatasetRevision> Revisions { get; set; } = [];
    public ICollection<QuestionnaireInstrumentRevision> InstrumentRevisions { get; set; } = [];
}

/// <summary>
/// A survey question / dataset variable inside a <see cref="ResearchQuestionnaire"/>.
/// Uses a stable GUID so edits never corrupt existing respondent values or objective mappings.
/// </summary>
public sealed class QuestionnaireQuestion
{
    public const int MaxQuestionTextLength = 1000;
    public const int MaxSectionTitleLength = 160;
    public const int MaxVariableCodeLength = 40;

    public Guid Id { get; set; }
    public Guid QuestionnaireId { get; set; }

    public string? SectionTitle { get; set; }
    public string VariableCode { get; set; } = string.Empty;
    public string QuestionText { get; set; } = string.Empty;
    public QuestionnaireQuestionType QuestionType { get; set; } = QuestionnaireQuestionType.OpenEndedText;
    public bool IsRequired { get; set; }
    public int DisplayOrder { get; set; }

    public int? ScaleMin { get; set; }
    public int? ScaleMax { get; set; }
    public string? ScaleMinLabel { get; set; }
    public string? ScaleMaxLabel { get; set; }
    public string? OriginalColumnHeader { get; set; }
    public QuestionnaireFieldRole FieldRole { get; set; }
    public double ClassificationConfidence { get; set; }
    public bool ClassificationConfirmed { get; set; }
    public QuestionnaireMappingStatus MappingStatus { get; set; }
    public double MappingConfidence { get; set; }
    public string? SuggestedMappingJson { get; set; }
    public string? MappingQuestionFingerprint { get; set; }


    // Phase 2: Stable external question identity, grid parent grouping, unsupported type & PII flags
    public string? ExternalQuestionId { get; set; }
    public string? ExternalGroupTitle { get; set; }
    public bool IsUnsupportedExternalType { get; set; }
    public string? UnsupportedTypeNote { get; set; }
    public bool IsPotentialPiiField { get; set; }

    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public ResearchQuestionnaire? Questionnaire { get; set; }
    public ICollection<QuestionnaireQuestionOption> Options { get; set; } = [];
    public ICollection<QuestionnaireQuestionMapping> Mappings { get; set; } = [];
}

public sealed class QuestionnaireQuestionOption
{
    public const int MaxLabelLength = 200;

    public Guid Id { get; set; }
    public Guid QuestionId { get; set; }
    public string Label { get; set; } = string.Empty;
    public double? NumericValue { get; set; }
    public int DisplayOrder { get; set; }

    public QuestionnaireQuestion? Question { get; set; }
}

/// <summary>
/// An anonymous respondent row belonging to a <see cref="ResearchQuestionnaire"/>.
/// Stores anonymous codes (e.g. R-001) and never exposes raw respondent records to external AI providers.
/// </summary>
public sealed class QuestionnaireRespondent
{
    public const int MaxRespondentCodeLength = 64;

    public Guid Id { get; set; }
    public Guid QuestionnaireId { get; set; }
    /// <summary>Immutable instrument snapshot associated with this response; null denotes a legacy unpinned structure.</summary>
    public Guid? InstrumentRevisionId { get; set; }
    public string RespondentCode { get; set; } = string.Empty;
    public DateTime? SubmittedTimestampUtc { get; set; }
    public int? SourceRowNumber { get; set; }
    public string? SourceMetadataJson { get; set; }
    public bool IsPotentialDuplicate { get; set; }

    // Phase 2: Stable external response identity, contributor provenance, and safe remote-delete review flag
    public string? ExternalResponseId { get; set; }
    /// <summary>Source-scoped identity. Null preserves unknown legacy provenance without inventing a form association.</summary>
    public string? ExternalSourceResourceId { get; set; }
    public QuestionnaireParticipationState ParticipationState { get; set; }
    public DateTime? ExternalLastSubmittedUtc { get; set; }
    public string? ContributorLabel { get; set; }
    public bool IsRemoteDeletedPendingReview { get; set; }

    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public ResearchQuestionnaire? Questionnaire { get; set; }
    public ICollection<QuestionnaireResponseValue> Values { get; set; } = [];
}

/// <summary>
/// Preserves the original <see cref="RawValue"/> untouched alongside an independently managed
/// <see cref="CleanedValue"/> for future statistical analysis and qualitative coding.
/// </summary>
public sealed class QuestionnaireResponseValue
{
    public const int MaxValueLength = 4000;

    public Guid Id { get; set; }
    public Guid RespondentId { get; set; }
    public Guid QuestionId { get; set; }

    public string? RawValue { get; set; }
    public string? CleanedValue { get; set; }
    public bool IsMissing { get; set; }
    /// <summary>Collection-time routing disposition; historical incompatibility can additionally be projected without rewriting raw values.</summary>
    public QuestionnaireResponseDisposition Disposition { get; set; }
    public string? ValidationWarning { get; set; }

    // Phase 2: Protect researcher-cleaned values from being silently overwritten during remote sync
    public bool HasUserCleanedOverride { get; set; }
    public string? SyncConflictNote { get; set; }

    public DateTime UpdatedUtc { get; set; }

    public QuestionnaireRespondent? Respondent { get; set; }
    public QuestionnaireQuestion? Question { get; set; }
}

/// <summary>
/// Associates a questionnaire question / dataset variable with stable Research Starter
/// Objective IDs, academic Research Question IDs, and/or institutional Template Section IDs.
/// </summary>
public sealed class QuestionnaireQuestionMapping
{
    public Guid Id { get; set; }
    public Guid QuestionId { get; set; }

    public Guid? ResearchObjectiveId { get; set; }
    public Guid? ResearchQuestionId { get; set; }
    public Guid? TemplateSectionId { get; set; }
    public string? MappingNotes { get; set; }
    public DateTime CreatedUtc { get; set; }

    public QuestionnaireQuestion? Question { get; set; }
}

/// <summary>
/// Append-only provenance log of dataset imports and structural revisions.
/// </summary>
public sealed class QuestionnaireDatasetRevision
{
    public Guid Id { get; set; }
    public Guid QuestionnaireId { get; set; }
    public int RevisionNumber { get; set; }
    public DatasetSourceType SourceType { get; set; }
    public string? OriginalFileName { get; set; }
    public string? FileContentHash { get; set; }
    public string? WorksheetName { get; set; }
    public int ImportedRowCount { get; set; }
    public string? ContributorLabel { get; set; }
    public string? ExternalResourceId { get; set; }
    public string Summary { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }

    public ResearchQuestionnaire? Questionnaire { get; set; }
}
