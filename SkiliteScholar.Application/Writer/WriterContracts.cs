using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Writer;

namespace SkiliteScholar.Application.Writer;

public sealed class DocumentConcurrencyException(string message) : Exception(message);

/// <summary>
/// Provider-independent, XAML-free structured rich-text document model (Schema Version 1).
/// Safe for serialization, future DOCX/PDF export, citation formatting, and AI draft insertion.
/// </summary>
public sealed record StructuredSectionContent(
    int Version,
    IReadOnlyList<StructuredBlock> Blocks)
{
    public static StructuredSectionContent Empty { get; } = new(1, []);
}

public sealed record StructuredBlock(
    string BlockType, // "paragraph" | "heading1" | "heading2" | "heading3" | "bullet_list" | "numbered_list" | "table" | "image"
    string Alignment = "Left", // "Left" | "Center" | "Right" | "Justify"
    double LineSpacing = 1.5,
    double SpaceAfterPt = 6.0,
    double LeftIndentPt = 0.0,
    IReadOnlyList<StructuredInlineRun>? Runs = null,
    IReadOnlyList<IReadOnlyList<StructuredInlineRun>>? ListItems = null,
    IReadOnlyList<StructuredTableRow>? TableRows = null,
    StructuredImageRef? Image = null,
    double SpaceBeforePt = 0.0,
    string? ListStyle = null, // "disc" | "decimal" | "upper_roman" | "lower_roman" | "upper_alpha" | "lower_alpha"
    bool PageBreakBefore = false);

public sealed record StructuredInlineRun(
    string Text,
    bool Bold = false,
    bool Italic = false,
    bool Underline = false,
    string? FontFamily = null,
    double? FontSizePt = null,
    string? ForegroundHex = null,
    string? HighlightHex = null,
    Guid? CitationAnchorId = null,
    bool Strikethrough = false,
    bool Superscript = false,
    bool Subscript = false);

public sealed record StructuredTableRow(IReadOnlyList<string> Cells);

public sealed record StructuredImageRef(
    string RelativeWorkspacePath,
    string AltText,
    double WidthPx = 420,
    double HeightPx = 280,
    Guid? DiagramArtifactId = null,
    Guid? FigureAnchorId = null);

public sealed record DocumentFormattingSettingsDto(
    string FontFamily,
    double BodyFontSizePt,
    double LineSpacing,
    double ParagraphSpacingAfterPt,
    DocumentPaperAppearance PaperAppearance)
{
    public static DocumentFormattingSettingsDto Default { get; } = new(
        "Times New Roman", 12.0, 1.5, 6.0, DocumentPaperAppearance.LightPaper);
}

public sealed record SectionCitationProvenanceDto(
    Guid DraftId,
    string DraftTitle,
    string? CitationsJson,
    DateTime InsertedUtc);

public sealed record ResearchDocumentSectionSummaryDto(
    Guid Id,
    Guid? TemplateSectionId,
    Guid? ParentSectionId,
    string Title,
    string DisplayNumber,
    SectionClassification Classification,
    int DisplayOrder,
    int NestingLevel,
    int WordCount,
    int CharacterCount,
    SectionCompletionStatus CompletionStatus,
    bool IsArchivedByTemplateSync,
    DateTime UpdatedUtc,
    DateTime? LastSavedUtc,
    int ConcurrencyVersion)
{
    public string DisplayHeading => string.IsNullOrWhiteSpace(DisplayNumber) ? Title : $"{DisplayNumber} {Title}";
}

public sealed record ResearchDocumentSectionDetailDto(
    Guid Id,
    Guid ResearchDocumentId,
    Guid? TemplateSectionId,
    Guid? ParentSectionId,
    string Title,
    string DisplayNumber,
    SectionClassification Classification,
    int DisplayOrder,
    int NestingLevel,
    StructuredSectionContent Content,
    string PlainTextSnapshot,
    int WordCount,
    int CharacterCount,
    SectionCompletionStatus CompletionStatus,
    bool IsArchivedByTemplateSync,
    IReadOnlyList<SectionCitationProvenanceDto> CitationProvenance,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    DateTime? LastSavedUtc,
    int ConcurrencyVersion);

public sealed record ResearchDocumentDto(
    Guid Id,
    Guid WorkspaceId,
    string Title,
    string? Subtitle,
    Guid? ActiveTemplateId,
    int ActiveTemplateRevision,
    bool IsWorkspaceArchived,
    bool HasTemplateUpdateAvailable,
    DocumentFormattingSettingsDto Formatting,
    int TotalWordCount,
    int TotalCharacterCount,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    DateTime? LastSavedUtc,
    int ConcurrencyVersion,
    IReadOnlyList<ResearchDocumentSectionSummaryDto> Sections);

public sealed record SaveSectionContentRequest(
    Guid WorkspaceId,
    Guid SectionId,
    StructuredSectionContent Content,
    string PlainTextSnapshot,
    int ExpectedConcurrencyVersion,
    SectionCompletionStatus? CompletionStatusOverride = null);

public sealed record SaveSectionResult(
    bool Succeeded,
    int NewConcurrencyVersion,
    int SectionWordCount,
    int SectionCharacterCount,
    int DocumentTotalWordCount,
    int DocumentTotalCharacterCount,
    DateTime SavedUtc,
    string? ErrorMessage = null);

public sealed record TemplateSyncPreviewDto(
    bool HasChanges,
    int SectionsToAdd,
    int SectionsToRenameOrReorder,
    int SectionsToArchiveWithContent,
    IReadOnlyList<string> AffectedRemovedSectionTitles);

public sealed record InsertSavedDraftRequest(
    Guid WorkspaceId,
    Guid SectionId,
    Guid SavedDraftId,
    DraftInsertionMode Mode,
    bool ConfirmedReplaceOverwrite = false);

public sealed record DocumentRecoverySnapshotDto(
    Guid SnapshotId,
    Guid SectionId,
    string SectionTitle,
    StructuredSectionContent Content,
    string PlainTextSnapshot,
    int WordCount,
    DateTime CapturedUtc);

public sealed record ValidatedImageAssetResult(
    bool Succeeded,
    string? RelativeWorkspacePath,
    string? FullFilePath,
    string? ErrorMessage = null);

public interface IResearchDocumentService
{
    Task<ResearchDocumentDto> GetOrInitializeForWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken = default);
    Task<ResearchDocumentSectionDetailDto?> GetSectionAsync(Guid workspaceId, Guid sectionId, CancellationToken cancellationToken = default);
    Task<SaveSectionResult> SaveSectionContentAsync(SaveSectionContentRequest request, CancellationToken cancellationToken = default);
    Task<ResearchDocumentSectionSummaryDto> UpdateSectionStatusAsync(Guid workspaceId, Guid sectionId, SectionCompletionStatus status, CancellationToken cancellationToken = default);
    Task<ResearchDocumentDto> UpdateDocumentMetadataAsync(Guid workspaceId, string title, DocumentFormattingSettingsDto formatting, CancellationToken cancellationToken = default);

    Task<TemplateSyncPreviewDto> PreviewTemplateSyncAsync(Guid workspaceId, CancellationToken cancellationToken = default);
    Task<ResearchDocumentDto> SyncWithActiveTemplateAsync(Guid workspaceId, bool confirmArchiveRemovedSections = false, CancellationToken cancellationToken = default);

    Task<ResearchDocumentSectionDetailDto> InsertSavedDraftAsync(InsertSavedDraftRequest request, CancellationToken cancellationToken = default);

    Task SaveRecoverySnapshotAsync(Guid workspaceId, Guid sectionId, StructuredSectionContent content, string plainTextSnapshot, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DocumentRecoverySnapshotDto>> GetPendingRecoverySnapshotsAsync(Guid workspaceId, CancellationToken cancellationToken = default);
    Task DiscardRecoverySnapshotAsync(Guid workspaceId, Guid sectionId, CancellationToken cancellationToken = default);

    Task<ValidatedImageAssetResult> ImportValidatedImageAssetAsync(Guid workspaceId, string sourceFilePath, CancellationToken cancellationToken = default);
}

/// <summary>
/// Prepared integration boundary for Phase 7B (AI Draft Assistant section generation).
/// Keeps Phase 7A free of duplicate AI generation engines while exposing structured section state.
/// </summary>
public sealed record WriterSectionAiBridgeContext(
    Guid WorkspaceId,
    Guid DocumentId,
    Guid SectionId,
    Guid? TemplateSectionId,
    string SectionHeading,
    string CurrentPlainText,
    int CurrentWordCount,
    IReadOnlyList<SectionCitationProvenanceDto> ExistingCitations);

public interface IResearchWriterAiExtensionPoint
{
    Task<WriterSectionAiBridgeContext?> BuildSectionBridgeContextAsync(Guid workspaceId, Guid sectionId, CancellationToken cancellationToken = default);
}
