using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Literature;

namespace SkiliteScholar.Application.Literature;

public enum LiteratureSynthesisMode
{
    SummarizeSelectedStudies = 0,
    CompareMultipleStudies = 1,
    SynthesizeByTheme = 2,
    CompareMethodologies = 3,
    CompareExistingSystems = 4,
    HighlightCommonLimitations = 5,
    IdentifyConflictingFindings = 6,
    WriteResearchGapDiscussion = 7,
    GenerateRelatedWorksOverview = 8,
    GenerateObjectiveSpecificDiscussion = 9
}

public enum MatrixExportFormat
{
    Csv = 0,
    Xlsx = 1,
    Json = 2
}

public enum TableNumberingMode
{
    Continuous = 0,
    ChapterBased = 1
}

public sealed record MatrixColumnDefinition(
    string Key,
    string Header,
    bool IsStandard,
    int DisplayOrder);

public sealed record MatrixCellValue(
    string Value,
    EvidenceVerificationKind VerificationKind = EvidenceVerificationKind.ResearcherObservation,
    string? SourcePassage = null,
    string? PageOrSectionLocation = null,
    bool IsAiExtracted = false);

public sealed record LiteratureMatrixDto(
    Guid Id,
    Guid WorkspaceId,
    string Title,
    string Description,
    LiteratureMatrixKind Kind,
    IReadOnlyList<MatrixColumnDefinition> Columns,
    IReadOnlyList<LiteratureMatrixRowDto> Rows,
    int CurrentRevisionNumber,
    int ConcurrencyVersion,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc);

public sealed record LiteratureMatrixRowDto(
    Guid Id,
    Guid LiteratureMatrixId,
    Guid WorkspaceId,
    Guid? ReferenceId,
    int RowOrder,
    string TitleOrSystemName,
    string AuthorAndYear,
    IReadOnlyDictionary<string, MatrixCellValue> Cells,
    IReadOnlyList<Guid> LinkedObjectiveIds,
    string SupportingEvidenceSummary,
    string ResearcherNotes,
    MatrixEntryReviewStatus ReviewStatus,
    bool IsAiExtracted,
    bool HasVerifiedSourceContent,
    DateTimeOffset UpdatedUtc);

public sealed record UpdateMatrixRowRequest(
    string TitleOrSystemName,
    string AuthorAndYear,
    IReadOnlyDictionary<string, MatrixCellValue> Cells,
    IReadOnlyList<Guid> LinkedObjectiveIds,
    string SupportingEvidenceSummary,
    string ResearcherNotes,
    MatrixEntryReviewStatus ReviewStatus);

public sealed record SelectableLiteratureSourceDto(
    Guid SourceId,
    string Title,
    string AuthorAndYear,
    string SourceType,
    bool HasExtractedText,
    bool IsIndexedForRag,
    bool IsMetadataComplete,
    bool AlreadyInMatrix);

public sealed record ResearchGapDto(
    Guid Id,
    Guid WorkspaceId,
    string Title,
    ResearchGapCategory Category,
    string Description,
    IReadOnlyList<Guid> SupportingReferenceIds,
    IReadOnlyList<Guid> LinkedObjectiveIds,
    ResearchGapStatus Status,
    bool IsAiSuggested,
    string EvidenceNotes,
    DateTimeOffset UpdatedUtc);

public sealed record ObjectiveLiteratureCoverageDto(
    Guid ObjectiveId,
    int DisplayOrder,
    string ObjectiveText,
    int SupportingRowCount,
    int LinkedGapCount,
    IReadOnlyList<string> SupportingStudyLabels,
    bool HasSufficientCoverage);

public sealed record LiteratureSynthesisRequest(
    Guid WorkspaceId,
    Guid MatrixId,
    LiteratureSynthesisMode Mode,
    IReadOnlyList<Guid>? SelectedRowIds = null,
    Guid? FocusObjectiveId = null,
    Guid? TargetSectionId = null,
    AcademicWritingStyle WritingStyle = AcademicWritingStyle.NaturalAcademic,
    string? AdditionalInstructions = null);

public sealed record LiteratureSynthesisResult(
    bool Succeeded,
    string SynthesizedText,
    IReadOnlyList<Guid> ReferencedSourceIds,
    IReadOnlyList<string> Warnings,
    string? ProviderUsed,
    string? ModelUsed,
    string? ErrorMessage = null);

public sealed record MatrixExportResult(
    string FileName,
    string ContentType,
    byte[] Bytes);

public sealed record DocumentTableAnchorDto(
    Guid Id,
    Guid WorkspaceId,
    Guid ResearchDocumentId,
    Guid ResearchDocumentSectionId,
    string SectionTitle,
    Guid? LiteratureMatrixId,
    int SyncedMatrixRevision,
    int LatestMatrixRevision,
    bool IsOutdated,
    int PositionOrder,
    string FormattedLabel,
    string CrossReferenceKey,
    string Caption,
    string SourceAttribution,
    Guid? SupportingReferenceId,
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    DateTimeOffset UpdatedUtc);

public sealed record InsertTableIntoSectionRequest(
    Guid WorkspaceId,
    Guid DocumentId,
    Guid SectionId,
    Guid LiteratureMatrixId,
    string Caption,
    string? SourceAttribution = null,
    IReadOnlyList<string>? SelectedColumnKeys = null,
    IReadOnlyList<Guid>? SelectedRowIds = null,
    TableNumberingMode NumberingMode = TableNumberingMode.ChapterBased,
    bool InsertCrossReferenceSentence = true);

public sealed record InsertCustomTableIntoSectionRequest(
    Guid WorkspaceId,
    Guid DocumentId,
    Guid SectionId,
    string Caption,
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    string? SourceAttribution = null,
    Guid? SupportingReferenceId = null,
    TableNumberingMode NumberingMode = TableNumberingMode.ChapterBased,
    bool InsertCrossReferenceSentence = false,
    Guid? AnalysisRunId = null,
    int? DatasetRevisionAtRun = null);

public sealed record UpdateTableContentRequest(
    Guid WorkspaceId,
    Guid TableAnchorId,
    string Caption,
    string? SourceAttribution,
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    IReadOnlyList<SkiliteScholar.Application.Writer.StructuredTableRow>? StructuredRows = null,
    int? ExpectedSectionConcurrencyVersion = null);

public sealed record InsertTableResult(
    bool Succeeded,
    DocumentTableAnchorDto? Anchor,
    string? ErrorMessage = null);

public sealed record ListOfTablesEntryDto(
    Guid TableAnchorId,
    string FormattedLabel,
    string Caption,
    string SectionTitle,
    string CrossReferenceKey,
    bool IsOutdated);

public interface ILiteratureMatrixService
{
    Task<IReadOnlyList<LiteratureMatrixDto>> GetMatricesAsync(
        Guid workspaceId,
        LiteratureMatrixKind? kind = null,
        CancellationToken ct = default);

    Task<LiteratureMatrixDto> GetOrCreateDefaultMatrixAsync(
        Guid workspaceId,
        LiteratureMatrixKind kind,
        CancellationToken ct = default);

    Task<LiteratureMatrixDto> CreateMatrixAsync(
        Guid workspaceId,
        string title,
        LiteratureMatrixKind kind,
        string? description = null,
        CancellationToken ct = default);

    Task<LiteratureMatrixDto> AddColumnAsync(
        Guid workspaceId,
        Guid matrixId,
        string header,
        CancellationToken ct = default);

    Task<LiteratureMatrixDto> RenameColumnAsync(
        Guid workspaceId,
        Guid matrixId,
        string columnKey,
        string newHeader,
        CancellationToken ct = default);

    Task<LiteratureMatrixDto> ReorderColumnAsync(
        Guid workspaceId,
        Guid matrixId,
        string columnKey,
        int newOrderIndex,
        CancellationToken ct = default);

    Task<LiteratureMatrixDto> RemoveColumnAsync(
        Guid workspaceId,
        Guid matrixId,
        string columnKey,
        CancellationToken ct = default);

    Task<IReadOnlyList<SelectableLiteratureSourceDto>> GetSelectableSourcesAsync(
        Guid workspaceId,
        Guid matrixId,
        CancellationToken ct = default);

    Task<LiteratureMatrixDto> AddRowsFromSourcesAsync(
        Guid workspaceId,
        Guid matrixId,
        IReadOnlyList<Guid> sourceIds,
        CancellationToken ct = default);

    Task<LiteratureMatrixRowDto> AddManualRowAsync(
        Guid workspaceId,
        Guid matrixId,
        string titleOrSystemName,
        string? authorAndYear,
        IReadOnlyDictionary<string, MatrixCellValue>? cells = null,
        CancellationToken ct = default);

    Task<LiteratureMatrixRowDto> UpdateRowAsync(
        Guid workspaceId,
        Guid matrixId,
        Guid rowId,
        UpdateMatrixRowRequest request,
        CancellationToken ct = default);

    Task DeleteRowAsync(
        Guid workspaceId,
        Guid matrixId,
        Guid rowId,
        CancellationToken ct = default);

    Task<LiteratureMatrixRowDto> ExtractRowFromSourceWithAiAsync(
        Guid workspaceId,
        Guid matrixId,
        Guid rowId,
        CancellationToken ct = default);

    Task<IReadOnlyList<ResearchGapDto>> GetResearchGapsAsync(
        Guid workspaceId,
        CancellationToken ct = default);

    Task<ResearchGapDto> CreateResearchGapAsync(
        Guid workspaceId,
        string title,
        ResearchGapCategory category,
        string description,
        IReadOnlyList<Guid>? supportingReferenceIds = null,
        IReadOnlyList<Guid>? linkedObjectiveIds = null,
        string? evidenceNotes = null,
        CancellationToken ct = default);

    Task<ResearchGapDto> UpdateResearchGapAsync(
        Guid workspaceId,
        Guid gapId,
        string title,
        ResearchGapCategory category,
        string description,
        ResearchGapStatus status,
        IReadOnlyList<Guid>? supportingReferenceIds = null,
        IReadOnlyList<Guid>? linkedObjectiveIds = null,
        string? evidenceNotes = null,
        CancellationToken ct = default);

    Task DeleteResearchGapAsync(
        Guid workspaceId,
        Guid gapId,
        CancellationToken ct = default);

    Task<IReadOnlyList<ResearchGapDto>> SuggestResearchGapsWithAiAsync(
        Guid workspaceId,
        Guid? matrixId = null,
        CancellationToken ct = default);

    Task<IReadOnlyList<ObjectiveLiteratureCoverageDto>> GetObjectiveCoverageAsync(
        Guid workspaceId,
        CancellationToken ct = default);

    Task<LiteratureSynthesisResult> SynthesizeLiteratureAsync(
        LiteratureSynthesisRequest request,
        CancellationToken ct = default);

    Task<bool> InsertSynthesisIntoWriterSectionAsync(
        Guid workspaceId,
        Guid sectionId,
        string synthesisText,
        IReadOnlyList<Guid> referencedSourceIds,
        bool appendToSection = true,
        CancellationToken ct = default);

    Task<MatrixExportResult> ExportMatrixAsync(
        Guid workspaceId,
        Guid matrixId,
        MatrixExportFormat format,
        CancellationToken ct = default);
}

public interface IDocumentTableService
{
    Task<IReadOnlyList<DocumentTableAnchorDto>> GetDocumentTablesAsync(
        Guid workspaceId,
        Guid documentId,
        TableNumberingMode numberingMode = TableNumberingMode.ChapterBased,
        CancellationToken ct = default);

    Task<InsertTableResult> InsertMatrixTableIntoSectionAsync(
        InsertTableIntoSectionRequest request,
        CancellationToken ct = default);

    Task<InsertTableResult> InsertCustomTableIntoSectionAsync(
        InsertCustomTableIntoSectionRequest request,
        CancellationToken ct = default);

    Task<DocumentTableAnchorDto?> UpdateTableContentAsync(
        UpdateTableContentRequest request,
        CancellationToken ct = default);

    Task<DocumentTableAnchorDto?> SyncLinkedTableAsync(
        Guid workspaceId,
        Guid tableAnchorId,
        CancellationToken ct = default);

    Task<int> SyncAllOutdatedTablesForMatrixAsync(
        Guid workspaceId,
        Guid matrixId,
        CancellationToken ct = default);

    Task<DocumentTableAnchorDto?> UpdateTableCaptionAsync(
        Guid workspaceId,
        Guid tableAnchorId,
        string caption,
        string? sourceAttribution,
        CancellationToken ct = default);

    Task RemoveTableAnchorAsync(
        Guid workspaceId,
        Guid tableAnchorId,
        CancellationToken ct = default);

    Task<IReadOnlyList<ListOfTablesEntryDto>> BuildListOfTablesAsync(
        Guid workspaceId,
        Guid documentId,
        TableNumberingMode numberingMode = TableNumberingMode.ChapterBased,
        CancellationToken ct = default);
}
