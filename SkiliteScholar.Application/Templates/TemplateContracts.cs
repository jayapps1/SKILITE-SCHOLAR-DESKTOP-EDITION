using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Application.Templates;

public enum FormattingRequirementOrigin { ApplicationDefault, InferredFromLayout, ExplicitInstruction, Ambiguous, ResearcherEdited }
public sealed record FormattingRequirementDto(string Field, string Value, FormattingRequirementOrigin Origin,
    string SourceLocation, string SourceText, bool ResearcherApproved = false)
{
    public string OriginLabel => Origin switch
    {
        FormattingRequirementOrigin.ApplicationDefault => "Application default; no institutional instruction extracted",
        FormattingRequirementOrigin.InferredFromLayout => "Observed layout; requires researcher review",
        FormattingRequirementOrigin.ExplicitInstruction => "Explicit source instruction",
        FormattingRequirementOrigin.Ambiguous => "Conflicting or unspecified requirement; choose a value",
        FormattingRequirementOrigin.ResearcherEdited => "Researcher-selected formatting",
        _ => "Requires review"
    };
}

public sealed class TemplateConcurrencyException(string message) : Exception(message);

public sealed record TemplateFormattingDto(
    string FontFamily,
    double BodyFontSizePt,
    double Heading1FontSizePt,
    double Heading2FontSizePt,
    double Heading3FontSizePt,
    double LineSpacing,
    double ParagraphSpacingAfterPt,
    TextAlignmentOption TextAlignment,
    PageSizeOption PageSize,
    PageOrientationOption PageOrientation,
    double MarginTopCm,
    double MarginBottomCm,
    double MarginLeftCm,
    double MarginRightCm,
    bool EnableChapterNumbering,
    bool EnableSectionNumbering,
    CitationStyleOption CitationStyle,
    bool NumberFiguresByChapter,
    bool NumberTablesByChapter)
{
    public IReadOnlyList<FormattingRequirementDto> Requirements { get; init; } = [];
    public static TemplateFormattingDto Default { get; } = new(
        "Times New Roman", 12, 14, 13, 12, 1.5, 6,
        TextAlignmentOption.Justified, PageSizeOption.A4, PageOrientationOption.Portrait,
        2.54, 2.54, 3.81, 2.54, true, true, CitationStyleOption.Numbered, true, true);
}

public sealed record SectionGuidanceDto(
    string? Purpose,
    string? Description,
    string? RequiredTopics,
    string? IncludeInformation,
    string? AvoidInformation,
    int? TargetWordCount,
    int? MinWordCount,
    int? MaxWordCount,
    WritingStylePreference? WritingStyleOverride,
    ExplanationDepthPreference? ExplanationDepthOverride,
    bool RequireCitations,
    bool RequireAcademicSources,
    bool RequireProjectEvidence,
    bool IncludeResearchStarterContext,
    string? DiagramOrTableExpectations,
    string? AdditionalInstructions,
    IReadOnlyList<Guid> LinkedObjectiveIds,
    IReadOnlyList<Guid> LinkedQuestionIds)
{
    public static SectionGuidanceDto Empty { get; } = new(
        null, null, null, null, null, null, null, null, null, null,
        false, false, false, true, null, null, [], []);
}

public sealed record SectionCustomFieldOptionDto(Guid Id, string Label, int DisplayOrder);

public sealed record SectionCustomFieldDto(
    Guid Id,
    string Name,
    string? Description,
    CustomFieldType FieldType,
    string? SerializedValue,
    string? DefaultValue,
    bool IsRequired,
    bool IncludeInAiContext,
    int DisplayOrder,
    CustomFieldStatus Status,
    Guid? MappedStarterFieldId,
    string? MappedStarterPropertyName,
    bool OverrideMappedValue,
    IReadOnlyList<SectionCustomFieldOptionDto> Options);

public sealed record TemplateSectionDto(
    Guid Id,
    Guid? ParentSectionId,
    string Title,
    string DisplayNumber,
    string DisplayTitle,
    SectionClassification Classification,
    int DisplayOrder,
    int NestingLevel,
    bool IsOptional,
    bool IsNumbered,
    string? CustomNumberingPrefix,
    SectionGuidanceDto Guidance,
    IReadOnlyList<SectionCustomFieldDto> CustomFields);

public sealed record TemplateRevisionDto(
    Guid Id,
    int RevisionNumber,
    string Summary,
    int SectionCount,
    DateTime CreatedUtc);

public sealed record ResearchTemplateSummaryDto(
    Guid Id,
    Guid WorkspaceId,
    string Name,
    string? Description,
    TemplateOrigin Origin,
    TemplateStatus Status,
    string? OriginalFileName,
    int SectionCount,
    int Revision,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    DateTime? ActivatedUtc);

public sealed record ResearchTemplateDto(
    Guid Id,
    Guid WorkspaceId,
    string Name,
    string? Description,
    TemplateOrigin Origin,
    TemplateStatus Status,
    string? OriginalFileName,
    string? StoredFileName,
    string? FileContentHash,
    string? ImportWarningsSummary,
    int Revision,
    int ConcurrencyVersion,
    bool IsWorkspaceArchived,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    DateTime? ActivatedUtc,
    TemplateFormattingDto Formatting,
    IReadOnlyList<TemplateSectionDto> Sections,
    IReadOnlyList<TemplateRevisionDto> Revisions);

public sealed record SaveResearchTemplateRequest(
    string Name,
    string? Description,
    int ExpectedConcurrencyVersion,
    string? RevisionSummary,
    TemplateFormattingDto Formatting,
    IReadOnlyList<TemplateSectionDto> Sections);

public enum HeadingDetectionConfidence
{
    High = 0,
    Medium = 1,
    Low = 2
}

public sealed record DocxImportCandidateHeading(
    Guid TempId,
    Guid? ParentTempId,
    string Title,
    int Level,
    HeadingDetectionConfidence Confidence,
    string DetectionSource,
    SectionClassification Classification,
    string? CandidateInstruction,
    bool IncludeInstruction,
    bool IsSelected = true,
    string? OriginalExtractedText = null,
    string? PreviewNumber = null);

public sealed record DocxImportPreviewResult(
    bool Succeeded,
    string? SourceFilePath,
    string? OriginalFileName,
    string? FileContentHash,
    IReadOnlyList<DocxImportCandidateHeading> DetectedHeadings,
    TemplateFormattingDto ExtractedFormatting,
    IReadOnlyList<string> Warnings,
    bool HasSubstantialBodyText,
    string? ErrorMessage,
    TemplateOrigin SourceOrigin = TemplateOrigin.ImportedDocx,
    bool IsScannedOrUnreadablePdf = false);

public sealed record CommitDocxImportRequest(
    string SourceFilePath,
    string TemplateName,
    string? Description,
    bool ActivateImmediately,
    TemplateFormattingDto Formatting,
    IReadOnlyList<DocxImportCandidateHeading> ApprovedHeadings,
    IReadOnlyList<string> Warnings,
    TemplateOrigin Origin = TemplateOrigin.ImportedDocx);

public sealed record ResolvedSectionFieldEntry(
    Guid FieldId,
    string Name,
    CustomFieldType FieldType,
    string? ResolvedValue,
    string ValueSource,
    bool IsMissing);

public sealed record TemplateSectionContextSnapshot(
    Guid WorkspaceId,
    Guid ActiveTemplateId,
    string TemplateName,
    int TemplateRevision,
    Guid SelectedSectionId,
    string DisplayNumber,
    string VisibleTitle,
    SectionClassification Classification,
    IReadOnlyList<string> SectionHierarchyPath,
    SectionGuidanceDto Guidance,
    WritingPreferencesDto ResolvedWritingPreferences,
    IReadOnlyList<ResearchObjectiveDto> LinkedObjectives,
    IReadOnlyList<ResearchQuestionDto> LinkedQuestions,
    IReadOnlyList<Guid> StaleObjectiveIds,
    IReadOnlyList<ResolvedSectionFieldEntry> ResolvedCustomFields,
    IReadOnlyList<string> MissingInformationWarnings,
    DateTime GeneratedUtc);

public interface IDocxTemplateImporter
{
    Task<DocxImportPreviewResult> InspectDocxAsync(string filePath, CancellationToken cancellationToken = default);
}

public interface IPdfTemplateImporter
{
    Task<DocxImportPreviewResult> InspectPdfAsync(string filePath, CancellationToken cancellationToken = default);
}

/// <summary>
/// Unified institutional template file importer that validates file types and routes
/// to the appropriate PDF or DOCX template parser.
/// </summary>
public interface ITemplateFileImporter
{
    Task<DocxImportPreviewResult> InspectFileAsync(string filePath, CancellationToken cancellationToken = default);
}

public interface IResearchTemplateService
{
    Task<IReadOnlyList<ResearchTemplateSummaryDto>> ListForWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    Task<ResearchTemplateDto?> GetByIdAsync(Guid workspaceId, Guid templateId, CancellationToken cancellationToken = default);

    Task<ResearchTemplateDto?> GetActiveForWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken = default);

    Task<ResearchTemplateDto> CreateFromBuiltInAsync(Guid workspaceId, bool activateImmediately = false, CancellationToken cancellationToken = default);

    Task<ResearchTemplateDto> CreateManualDraftAsync(Guid workspaceId, string name, string? description, CancellationToken cancellationToken = default);

    Task<ResearchTemplateDto> SaveImportedTemplateAsync(Guid workspaceId, CommitDocxImportRequest request, CancellationToken cancellationToken = default);

    Task<ResearchTemplateDto> SaveTemplateAsync(Guid workspaceId, Guid templateId, SaveResearchTemplateRequest request, CancellationToken cancellationToken = default);

    Task<ResearchTemplateDto> DuplicateTemplateAsync(Guid workspaceId, Guid templateId, string? newName = null, CancellationToken cancellationToken = default);

    Task<ResearchTemplateDto> ActivateTemplateAsync(Guid workspaceId, Guid templateId, CancellationToken cancellationToken = default);

    Task<ResearchTemplateDto> ArchiveTemplateAsync(Guid workspaceId, Guid templateId, CancellationToken cancellationToken = default);

    Task<ResearchTemplateDto> RestoreArchivedToDraftAsync(Guid workspaceId, Guid templateId, CancellationToken cancellationToken = default);

    Task DeleteInactiveTemplateAsync(Guid workspaceId, Guid templateId, CancellationToken cancellationToken = default);
}

public interface IResearchTemplateContextService
{
    Task<TemplateSectionContextSnapshot?> BuildSectionContextAsync(Guid workspaceId, Guid sectionId, CancellationToken cancellationToken = default);

    string FormatAsReadableText(TemplateSectionContextSnapshot snapshot);
}
