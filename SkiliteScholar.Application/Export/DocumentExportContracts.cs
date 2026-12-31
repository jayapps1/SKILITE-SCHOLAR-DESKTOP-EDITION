using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Literature;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Application.Export;

/// <summary>Optional aggregate timing observer. Receives phase names and durations only, never manuscript or source data.</summary>
public interface ICompilationTimingObserver
{
    void Record(string phase, TimeSpan elapsed);
}

public sealed record AbbreviationEntryDto(string Acronym, string FullForm);

public sealed record InstitutionalFormattingPresetDto(
    string Name,
    string Description,
    PaperSizeKind PaperSize,
    double MarginTopInches,
    double MarginBottomInches,
    double MarginLeftInches,
    double MarginRightInches,
    string FontFamily,
    double BodyFontSizePt,
    double LineSpacing,
    double ParagraphSpacingAfterPt,
    double FirstLineIndentInches);

public sealed record DocumentExportProfileDto(
    Guid Id,
    Guid WorkspaceId,
    string InstitutionName,
    string InstitutionLogoRelativePath,
    string Faculty,
    string Department,
    string Programme,
    string ResearchTitle,
    string StudentName,
    string IndexNumber,
    string SupervisorName,
    string AcademicYear,
    string Qualification,
    string SubmissionDate,
    PaperSizeKind PaperSize,
    PageOrientationKind Orientation,
    double MarginTopInches,
    double MarginBottomInches,
    double MarginLeftInches,
    double MarginRightInches,
    string FontFamily,
    double BodyFontSizePt,
    double LineSpacing,
    double ParagraphSpacingAfterPt,
    double FirstLineIndentInches,
    int HeadingDepthForToc,
    FormattingSourceKind FormattingSource,
    string PresetName,
    int PreliminaryStartPage,
    int MainStartPage,
    string HeaderText,
    string FooterText,
    bool ShowPageBorder,
    bool ChapterPageBreaks,
    bool IncludeCoverPage,
    bool IncludeTitlePage,
    bool IncludeDeclaration,
    bool IncludeCertification,
    bool IncludeDedication,
    bool IncludeAcknowledgements,
    bool IncludeAbstract,
    bool IncludeTableOfContents,
    bool IncludeListOfFigures,
    bool IncludeListOfTables,
    bool IncludeListOfAbbreviations,
    bool IncludeReferences,
    bool IncludeAppendices,
    bool IncludeDraftWatermark,
    string DeclarationText,
    string CertificationText,
    string DedicationText,
    string AcknowledgementsText,
    string AbstractText,
    IReadOnlyList<AbbreviationEntryDto> Abbreviations,
    DateTimeOffset UpdatedUtc);

public sealed record ExportCompilationRequest(
    Guid WorkspaceId,
    ExportScopeKind Scope = ExportScopeKind.CompleteProject,
    Guid? TargetSectionId = null,
    IReadOnlyList<Guid>? SelectedChapterIds = null,
    bool IncludeSubsections = true,
    CitationStyleOption? CitationStyleOverride = null,
    PartialExportCitationPolicy CitationPolicy = PartialExportCitationPolicy.PreserveCompleteDocumentNumbering,
    bool? IncludeCoverPage = null,
    bool? IncludeTableOfContents = null,
    bool? IncludeListOfFigures = null,
    bool? IncludeListOfTables = null,
    bool? IncludeReferences = null,
    bool? IncludeAppendices = null,
    bool? IncludeDraftWatermark = null,
    FigureNumberingMode FigureNumberingMode = FigureNumberingMode.ChapterBased,
    TableNumberingMode TableNumberingMode = TableNumberingMode.ChapterBased,
    IReadOnlyList<Guid>? SelectedSectionIds = null,
    BibliographyInclusionPolicy BibliographyPolicy = BibliographyInclusionPolicy.CitedInSelectedScope);

public sealed record ExportValidationIssueDto(
    string Code,
    string Category,
    string Message,
    string? SectionHeading,
    bool IsBlockingError,
    string? SuggestedAction);

public sealed record ExportValidationReportDto(
    bool HasBlockingErrors,
    int BlockingErrorCount,
    int WarningCount,
    IReadOnlyList<ExportValidationIssueDto> Issues);

public sealed record CompiledFigureItem(
    Guid FigureAnchorId,
    Guid SectionId,
    string FormattedLabel,
    string Caption,
    string SourceAttribution,
    string? AcademicExplanation,
    string? ResolvedPngPath,
    byte[]? PngBytes,
    int WidthPx,
    int HeightPx,
    bool IsLandscapeRecommended,
    int PageNumber);

public sealed record CompiledTableItem(
    Guid TableAnchorId,
    Guid SectionId,
    string FormattedLabel,
    string Caption,
    string SourceAttribution,
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    bool IsLandscapeRecommended,
    bool IsOutdated,
    int PageNumber,
    IReadOnlyList<StructuredTableRow>? StructuredRows = null);

public sealed record CompiledSectionItem(
    Guid SectionId,
    Guid? ParentSectionId,
    string DisplayNumber,
    string Title,
    string FullHeading,
    int NestingLevel,
    SectionClassification Classification,
    IReadOnlyList<StructuredBlock> Blocks,
    string PlainText,
    int WordCount,
    int StartPageNumber);

public sealed record CompiledTocEntry(
    Guid? SectionId,
    string Label,
    int Level,
    string FormattedPageNumber,
    int PhysicalPageIndex,
    bool IsPreliminary);

public sealed record CompiledBibliographyEntry(
    Guid ReferenceId,
    int DisplayOrder,
    string FormattedReference,
    string CitationKey,
    IReadOnlyList<StructuredInlineRun>? Runs = null);

public sealed record CompiledPageBlock(
    string Kind, // "cover" | "heading1" | "heading2" | "heading3" | "paragraph" | "toc_row" | "lof_row" | "lot_row" | "figure" | "table" | "reference" | "spacer"
    string Text,
    bool Bold = false,
    bool Italic = false,
    string Alignment = "Left",
    double FontSizePt = 12.0,
    double SpaceAfterPt = 6.0,
    int IndentLevel = 0,
    string? RightLabel = null,
    int? TargetPhysicalPageIndex = null,
    CompiledFigureItem? Figure = null,
    CompiledTableItem? Table = null,
    int TableStartRowIndex = 0,
    int TableRowCount = 0,
    CompiledTablePageLayout? TableLayout = null,
    IReadOnlyList<CompiledTextLine>? TextLines = null);

/// <summary>One measured rich-text line. Rendering consumes this layout without repaginating or clipping its runs.</summary>
public sealed record CompiledTextLine(IReadOnlyList<StructuredInlineRun> Runs, double HeightPt, double LeftIndentPt);

/// <summary>Measured, immutable table fragments shared by pagination, preview and PDF drawing.
/// A logical row can continue on another page without changing the canonical table data.</summary>
public sealed record CompiledTablePageLayout(
    IReadOnlyList<double> ColumnWidthsPt,
    IReadOnlyList<IReadOnlyList<string>> HeaderLines,
    IReadOnlyList<CompiledTableRowFragment> Rows,
    IReadOnlyList<bool> NumericColumns,
    bool IsFinalSlice = true);

public sealed record CompiledTableRowFragment(
    int SourceRowIndex,
    int StartLine,
    int LineCount,
    IReadOnlyList<IReadOnlyList<string>> CellLines);

public sealed record CompiledDocumentPage(
    int PhysicalPageIndex, // 1-based physical page index
    string FormattedPageNumber, // "" on cover, "i","ii" on prelim, "1","2" on main
    bool IsCoverPage,
    bool IsPreliminary,
    bool IsLandscape,
    string SectionBanner,
    string HeaderText,
    string FooterText,
    bool ShowDraftWatermark,
    IReadOnlyList<CompiledPageBlock> Blocks);

/// <summary>
/// Immutable, deterministic compilation snapshot shared by both Document Preview and DOCX/PDF Export.
/// </summary>
public sealed record CompiledDocumentSnapshot(
    Guid SnapshotId,
    Guid WorkspaceId,
    Guid ResearchDocumentId,
    int DocumentRevision,
    string WorkspaceTitle,
    string DocumentTitle,
    string ScopeDescription,
    CitationStyleOption EffectiveCitationStyle,
    PartialExportCitationPolicy CitationPolicy,
    DateTimeOffset CompiledUtc,
    DocumentExportProfileDto Profile,
    ExportCompilationRequest Request,
    ExportValidationReportDto Validation,
    IReadOnlyList<CompiledSectionItem> Sections,
    IReadOnlyList<CompiledTocEntry> TocEntries,
    IReadOnlyList<CompiledFigureItem> Figures,
    IReadOnlyList<CompiledTableItem> Tables,
    IReadOnlyList<CompiledBibliographyEntry> Bibliography,
    IReadOnlyList<CompiledDocumentPage> Pages);

public sealed record DocumentExportRequest(
    Guid WorkspaceId,
    ExportCompilationRequest CompilationRequest,
    ExportFormat Format,
    string OutputFilePath,
    bool ConfirmProceedWithWarnings = false,
    DocxExportMode ExportMode = DocxExportMode.AcademicSubmission);

public sealed record DocumentExportHistoryDto(
    Guid Id,
    Guid WorkspaceId,
    Guid ResearchDocumentId,
    int DocumentRevision,
    Guid CompilationSnapshotId,
    ExportFormat Format,
    ExportScopeKind Scope,
    string ScopeDescription,
    CitationStyleOption CitationStyle,
    PartialExportCitationPolicy CitationPolicy,
    string FilePath,
    string FileName,
    long FileSizeBytes,
    int PageCount,
    ExportJobStatus Status,
    int WarningCount,
    string? ErrorMessage,
    DateTimeOffset CreatedUtc,
    DocxExportMode ExportMode = DocxExportMode.AcademicSubmission,
    Guid? ExportSnapshotId = null);

public sealed record DocumentExportResultDto(
    bool Succeeded,
    DocumentExportHistoryDto? HistoryRecord,
    ExportValidationReportDto ValidationReport,
    string? ErrorMessage = null);

public interface IDocumentExportProfileService
{
    IReadOnlyList<InstitutionalFormattingPresetDto> GetInstitutionalPresets();

    Task<DocumentExportProfileDto> GetOrInitializeProfileAsync(
        Guid workspaceId,
        CancellationToken ct = default);

    Task<DocumentExportProfileDto> SaveProfileAsync(
        DocumentExportProfileDto profile,
        CancellationToken ct = default);

    Task<DocumentExportProfileDto> ApplyPresetAsync(
        Guid workspaceId,
        string presetName,
        CancellationToken ct = default);
}

public interface IAcademicDocumentCompiler
{
    Task<CompiledDocumentSnapshot> CompileAsync(
        ExportCompilationRequest request,
        CancellationToken ct = default);
}

public interface IDocxDocumentExporter
{
    Task<long> ExportAsync(
        CompiledDocumentSnapshot snapshot,
        string outputPath,
        CancellationToken ct = default);

    Task<long> ExportAsync(
        CompiledDocumentSnapshot snapshot,
        string outputPath,
        DocxExportMode exportMode,
        DocxRoundTripManifest? roundTripManifest,
        CancellationToken ct = default) =>
        ExportAsync(snapshot, outputPath, ct);
}

public interface IPdfDocumentExporter
{
    Task<long> ExportAsync(
        CompiledDocumentSnapshot snapshot,
        string outputPath,
        CancellationToken ct = default);
}

public interface IDocumentExportOrchestrator
{
    Task<CompiledDocumentSnapshot> CompileAndValidateAsync(
        ExportCompilationRequest request,
        CancellationToken ct = default);

    Task<DocumentExportResultDto> ExportAsync(
        DocumentExportRequest request,
        CancellationToken ct = default);

    Task<IReadOnlyList<DocumentExportHistoryDto>> GetExportHistoryAsync(
        Guid workspaceId,
        CancellationToken ct = default);

    Task RemoveHistoryEntryAsync(
        Guid workspaceId,
        Guid historyRecordId,
        bool deleteFileOnDisk = false,
        CancellationToken ct = default);
}
