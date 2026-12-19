using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Domain.Export;

public enum ExportFormat
{
    Docx = 0,
    Pdf = 1
}

public enum ExportScopeKind
{
    IndividualSection = 0,
    IndividualChapter = 1,
    SelectedChapters = 2,
    CompleteProject = 3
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
