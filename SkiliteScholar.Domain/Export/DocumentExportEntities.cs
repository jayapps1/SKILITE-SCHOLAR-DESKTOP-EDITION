using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Domain.Export;

public enum ExportFormat
{
    Docx = 0,
    Pdf = 1
}

/// <summary>
/// Distinguishes clean institutional submission DOCX output from editable round-trip research DOCX output.
/// </summary>
public enum DocxExportMode
{
    /// <summary>Clean institutional submission output with no internal application round-trip metadata.</summary>
    AcademicSubmission = 0,
    /// <summary>Editable Word document with minimal non-sensitive round-trip metadata (Custom XML + Bookmarks + Custom Properties).</summary>
    EditableResearchDocument = 1
}

public enum ExportScopeKind
{
    IndividualSection = 0,
    IndividualChapter = 1,
    SelectedChapters = 2,
    CompleteProject = 3,
    SelectedSections = 4,
    ReferencesOnly = 5
}

public enum BibliographyInclusionPolicy
{
    CitedInSelectedScope = 0,
    CitedInCompleteDocument = 1,
    IncludeUncitedLibraryReferences = 2,
    ExcludeBibliography = 3
}

public enum PartialExportCitationPolicy
{
    PreserveCompleteDocumentNumbering = 0,
    RenumberWithinSelection = 1
}

public enum PaperSizeKind
{
    A4 = 0,
    Letter = 1,
    Legal = 2
}

public enum PageOrientationKind
{
    Portrait = 0,
    Landscape = 1
}

public enum ExportJobStatus
{
    Succeeded = 0,
    Failed = 1,
    Cancelled = 2
}

public enum FormattingSourceKind
{
    TemplateExtracted = 0,
    InstitutionalPreset = 1,
    ManualOverride = 2
}

/// <summary>
/// Workspace-scoped academic cover page, preliminary page, and typography/formatting configuration
/// used by the centralized Academic Document Compilation Engine. Never overwrites the original imported template.
/// </summary>
public sealed class DocumentExportProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }

    // Cover page metadata (optionally prefilled from Academic Profile & Research Starter, overridable per document)
    public string InstitutionName { get; set; } = string.Empty;
    public string InstitutionLogoRelativePath { get; set; } = string.Empty;
    public string Faculty { get; set; } = string.Empty;
    public string Department { get; set; } = string.Empty;
    public string Programme { get; set; } = string.Empty;
    public string ResearchTitle { get; set; } = string.Empty;
    public string StudentName { get; set; } = string.Empty;
    public string IndexNumber { get; set; } = string.Empty;
    public string SupervisorName { get; set; } = string.Empty;
    public string AcademicYear { get; set; } = string.Empty;
    public string Qualification { get; set; } = string.Empty;
    public string SubmissionDate { get; set; } = string.Empty;

    // Typography & page setup
    public PaperSizeKind PaperSize { get; set; } = PaperSizeKind.A4;
    public PageOrientationKind Orientation { get; set; } = PageOrientationKind.Portrait;
    public double MarginTopInches { get; set; } = 1.0;
    public double MarginBottomInches { get; set; } = 1.0;
    public double MarginLeftInches { get; set; } = 1.25;
    public double MarginRightInches { get; set; } = 1.0;
    public string FontFamily { get; set; } = "Times New Roman";
    public double BodyFontSizePt { get; set; } = 12.0;
    public double LineSpacing { get; set; } = 1.5;
    public double ParagraphSpacingAfterPt { get; set; } = 6.0;
    public double FirstLineIndentInches { get; set; } = 0.0;
    public int HeadingDepthForToc { get; set; } = 3;
    public FormattingSourceKind FormattingSource { get; set; } = FormattingSourceKind.TemplateExtracted;
    public string PresetName { get; set; } = "Standard University Thesis (A4)";

    // Pagination & headers/footers
    public int PreliminaryStartPage { get; set; } = 1;
    public int MainStartPage { get; set; } = 1;
    public string HeaderText { get; set; } = string.Empty;
    public string FooterText { get; set; } = string.Empty;
    public bool ShowPageBorder { get; set; }
    public bool ChapterPageBreaks { get; set; } = true;

    // Preliminary & final page toggles
    public bool IncludeCoverPage { get; set; } = true;
    public bool IncludeTitlePage { get; set; }
    public bool IncludeDeclaration { get; set; } = true;
    public bool IncludeCertification { get; set; }
    public bool IncludeDedication { get; set; }
    public bool IncludeAcknowledgements { get; set; } = true;
    public bool IncludeAbstract { get; set; } = true;
    public bool IncludeTableOfContents { get; set; } = true;
    public bool IncludeListOfFigures { get; set; } = true;
    public bool IncludeListOfTables { get; set; } = true;
    public bool IncludeListOfAbbreviations { get; set; }
    public bool IncludeReferences { get; set; } = true;
    public bool IncludeAppendices { get; set; } = true;
    public bool IncludeDraftWatermark { get; set; }

    // Optional preliminary page body text
    public string DeclarationText { get; set; } = string.Empty;
    public string CertificationText { get; set; } = string.Empty;
    public string DedicationText { get; set; } = string.Empty;
    public string AcknowledgementsText { get; set; } = string.Empty;
    public string AbstractText { get; set; } = string.Empty;
    public string AbbreviationsJson { get; set; } = "[]";

    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Workspace-owned persistent export history record tracking each DOCX/PDF export artifact.
/// </summary>
public sealed class DocumentExportHistoryRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid ResearchDocumentId { get; set; }
    public int DocumentRevision { get; set; }
    public Guid CompilationSnapshotId { get; set; }
    public ExportFormat Format { get; set; }
    public DocxExportMode ExportMode { get; set; } = DocxExportMode.AcademicSubmission;
    public ExportScopeKind Scope { get; set; }
    public string ScopeDescription { get; set; } = string.Empty;
    public CitationStyleOption CitationStyle { get; set; } = CitationStyleOption.APA;
    public PartialExportCitationPolicy CitationPolicy { get; set; } = PartialExportCitationPolicy.PreserveCompleteDocumentNumbering;
    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public int PageCount { get; set; }
    public ExportJobStatus Status { get; set; } = ExportJobStatus.Succeeded;
    public int WarningCount { get; set; }
    public string? ErrorMessage { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Immutable baseline snapshot captured whenever an Editable Research Document (.docx) is exported.
/// Stores structural section identities, block hashes, citation anchor maps, figure checksums, and
/// statistical table baselines so future reimports (Phase 5) and comparisons (Phase 6) can reliably
/// recover structure and detect external modifications without embedding sensitive data in the DOCX.
/// </summary>
public sealed class DocumentExportSnapshot
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid ResearchDocumentId { get; set; }
    public int DocumentRevision { get; set; }
    public Guid? ActiveTemplateId { get; set; }
    public int ActiveTemplateRevision { get; set; }
    public DocxExportMode ExportMode { get; set; } = DocxExportMode.EditableResearchDocument;
    public ExportScopeKind ExportScope { get; set; } = ExportScopeKind.CompleteProject;
    public CitationStyleOption CitationStyle { get; set; } = CitationStyleOption.APA;
    public string SchemaVersion { get; set; } = "1.0";
    public string ExportedFileName { get; set; } = string.Empty;
    public string ExportedFileSha256 { get; set; } = string.Empty;
    public string SectionsSnapshotJson { get; set; } = "[]";
    public string CitationsSnapshotJson { get; set; } = "[]";
    public string FiguresSnapshotJson { get; set; } = "[]";
    public string TablesSnapshotJson { get; set; } = "[]";

    /// <summary>
    /// Phase 6 additive baseline storage: retains full original exported section text and structured blocks
    /// locally in SQLite so genuine three-way comparison can reconstruct the common ancestor without
    /// bloating the exported DOCX file. Older Phase 5 snapshots have empty string and safely fall back to two-way comparison.
    /// </summary>
    public string BaselineFullContentJson { get; set; } = string.Empty;
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Persistent audit record of each committed Microsoft Word (.docx) reimport into a research workspace.
/// Supports duplicate import detection, non-destructive version linkage, and traceability review.
/// </summary>
public sealed class DocumentRoundTripImportRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid WorkspaceId { get; set; }
    public Guid ResearchDocumentId { get; set; }
    public Guid? MatchedExportSnapshotId { get; set; }
    public string SourceFileName { get; set; } = string.Empty;
    public string SourceFileSha256 { get; set; } = string.Empty;
    public bool IsExternalDocument { get; set; }
    public bool HadCrossWorkspaceMetadata { get; set; }
    public string ImportAction { get; set; } = "NewRevision";
    public string TrackedChangesMode { get; set; } = "AcceptFinalVisible";
    public Guid? PreImportVersionId { get; set; }
    public Guid? PostImportVersionId { get; set; }
    public int UpdatedSectionCount { get; set; }
    public int AddedSectionCount { get; set; }
    public int CommentsDetectedCount { get; set; }
    public int TrackedChangesDetectedCount { get; set; }
    public int StatisticalDiscrepancyCount { get; set; }
    public DateTimeOffset ImportedUtc { get; set; } = DateTimeOffset.UtcNow;
}
