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
    bool PageBreakBefore = false,
    Guid? TableAnchorId = null,
    string? TableCaption = null,
    string? TableSourceAttribution = null,
    Guid? AnalysisRunId = null,
    int? DatasetRevisionAtRun = null,
    string? ImportedTableBookmark = null,
    Guid? QuestionnaireInstrumentId = null);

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
    bool Subscript = false,
    string? ImportedCitationBookmark = null,
    Guid? FigureAnchorId = null,
    Guid? TableAnchorId = null);

public sealed record StructuredTableRow(
    IReadOnlyList<string> Cells,
    IReadOnlyList<IReadOnlyList<StructuredInlineRun>>? RichCells = null)
{
    public IReadOnlyList<StructuredInlineRun> GetCellRuns(int index) =>
        RichCells is not null && index < RichCells.Count ? RichCells[index] : [new(Cells[index])];

    public IReadOnlyList<string> VisibleCells => Enumerable.Range(0, Cells.Count)
        .Select(i => string.Concat(GetCellRuns(i).Select(r => r.Text))).ToArray();
}

/// <summary>Enumerates identity-bearing inline content; plain numeric text never implies a citation.</summary>
public static class StructuredContentTraversal
{
    public static StructuredSectionContent EnsureTableIdentities(StructuredSectionContent content)
    {
        var seen = new HashSet<Guid>();
        return content with { Blocks = content.Blocks.Select(block =>
        {
            if (block.BlockType != "table") return block;
            var id = block.TableAnchorId;
            if (!id.HasValue || !seen.Add(id.Value))
            {
                id = Guid.NewGuid();
                seen.Add(id.Value);
            }
            return block with { TableAnchorId = id };
        }).ToArray() };
    }

    public static string ExtractPlainText(IEnumerable<StructuredBlock> blocks) => string.Join("\n\n", blocks.Select(block =>
        block.Runs is { Count: > 0 } ? string.Concat(block.Runs.Select(r => r.Text)) :
        block.ListItems is { Count: > 0 } ? string.Join("\n", block.ListItems.Select(item => string.Concat(item.Select(r => r.Text)))) :
        block.TableRows is { Count: > 0 } ? string.Join("\n", block.TableRows.Select(row => string.Join(" | ", row.VisibleCells))) : string.Empty)
        .Where(text => !string.IsNullOrWhiteSpace(text)));

    public static IEnumerable<StructuredInlineRun> EnumerateRuns(IEnumerable<StructuredBlock> blocks)
    {
        foreach (var block in blocks)
        {
            foreach (var run in block.Runs ?? []) yield return run;
            foreach (var item in block.ListItems ?? [])
                foreach (var run in item) yield return run;
            foreach (var row in block.TableRows ?? [])
                for (var i = 0; i < row.Cells.Count; i++)
                    foreach (var run in row.GetCellRuns(i)) yield return run;
        }
    }
}

public sealed record StructuredImageRef(
    string RelativeWorkspacePath,
    string AltText,
    double WidthPx = 420,
    double HeightPx = 280,
    Guid? DiagramArtifactId = null,
    Guid? FigureAnchorId = null,
    Guid? AnalysisRunId = null,
    int? DatasetRevisionAtRun = null);

public sealed record DocumentFormattingSettingsDto(
    string FontFamily,
    double BodyFontSizePt,
    double LineSpacing,
    double ParagraphSpacingAfterPt,
    DocumentPaperAppearance PaperAppearance,
    IReadOnlyDictionary<Guid, bool>? ChapterAiGenerationOverrides = null,
    IReadOnlyDictionary<Guid, bool>? TemplateChapterAiGenerationOverrides = null)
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
    int ConcurrencyVersion,
    bool IsMainChapterHeading = false,
    bool HasChildSubsections = false,
    bool IsAiGenerationEnabled = true,
    int AggregatedDescendantWordCount = 0)
{
    public string DisplayHeading => TemplateHierarchyEngine.FormatSectionHeading(Title, DisplayNumber);
    public int TotalChapterWordCount => WordCount + AggregatedDescendantWordCount;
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
    int ConcurrencyVersion,
    bool IsMainChapterHeading = false,
    bool HasChildSubsections = false,
    bool IsAiGenerationEnabled = true);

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

public sealed record SaveSectionBatchItem(
    Guid SectionId,
    StructuredSectionContent Content,
    string PlainTextSnapshot,
    int ExpectedConcurrencyVersion,
    SectionCompletionStatus? CompletionStatusOverride = null);

public sealed record SaveMultipleSectionsRequest(
    Guid WorkspaceId,
    IReadOnlyList<SaveSectionBatchItem> Sections);

public sealed record SaveMultipleSectionsResult(
    bool Succeeded,
    int SavedSectionCount,
    IReadOnlyDictionary<Guid, int> NewConcurrencyVersions,
    int DocumentTotalWordCount,
    int DocumentTotalCharacterCount,
    int PrunedGhostAnchorCount,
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

public enum DocumentRecoveryState { UnsavedEdits, HistoricalAcceptedRevision, AlreadyPersisted }

public sealed record DocumentRecoverySnapshotDto(
    Guid SnapshotId,
    Guid SectionId,
    string SectionTitle,
    StructuredSectionContent Content,
    string PlainTextSnapshot,
    int WordCount,
    DateTime CapturedUtc,
    DocumentRecoveryState State = DocumentRecoveryState.UnsavedEdits);

public sealed record ValidatedImageAssetResult(
    bool Succeeded,
    string? RelativeWorkspacePath,
    string? FullFilePath,
    string? ErrorMessage = null);

public sealed record ConvertInternalHeadingPreviewDto(
    bool CanConvert,
    Guid ParentSectionId,
    string ParentSectionHeading,
    int HeadingBlockIndex,
    string ProposedDisplayNumber,
    string ProposedTitle,
    int ProposedNestingLevel,
    int BlocksToMoveCount,
    int WordsToMoveCount,
    bool HasDuplicateNumberConflict,
    string? ValidationMessage);

public sealed record ConvertInternalHeadingToSubsectionRequest(
    Guid WorkspaceId,
    Guid ParentSectionId,
    int HeadingBlockIndex,
    string? OverrideDisplayNumber = null,
    string? OverrideTitle = null,
    bool ResearcherConfirmed = false);

public sealed record ConvertInternalHeadingResultDto(
    bool Succeeded,
    ResearchDocumentSectionSummaryDto? CreatedSubsection,
    string? ErrorMessage = null);

public interface IResearchDocumentService
{
    Task<OutlineChangeImpactDto> PreviewOutlineRemovalAsync(Guid workspaceId, Guid sectionId, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("Outline editing is unavailable in this implementation.");
    Task<ResearchDocumentDto> EditOutlineAsync(EditDocumentOutlineRequest request, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("Outline editing is unavailable in this implementation.");
    Task<TemplateReplacementPreview> PreviewTemplateReplacementAsync(Guid workspaceId, Guid targetTemplateId, bool resetResearcherOutline = false, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("Template replacement is unavailable in this implementation.");
    Task<ResearchDocumentDto> ReplaceTemplateAsync(ReplaceDocumentTemplateRequest request, CancellationToken cancellationToken = default)
        => throw new NotSupportedException("Template replacement is unavailable in this implementation.");
    Task<ResearchDocumentDto> GetOrInitializeForWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken = default);
    Task<ResearchDocumentSectionDetailDto?> GetSectionAsync(Guid workspaceId, Guid sectionId, CancellationToken cancellationToken = default);
    Task<SaveSectionResult> SaveSectionContentAsync(SaveSectionContentRequest request, CancellationToken cancellationToken = default);
    Task<SaveMultipleSectionsResult> SaveMultipleSectionsAtomicallyAsync(SaveMultipleSectionsRequest request, CancellationToken cancellationToken = default);
    Task<ResearchDocumentSectionSummaryDto> UpdateSectionStatusAsync(Guid workspaceId, Guid sectionId, SectionCompletionStatus status, CancellationToken cancellationToken = default);
    Task<ResearchDocumentDto> UpdateDocumentMetadataAsync(Guid workspaceId, string title, DocumentFormattingSettingsDto formatting, CancellationToken cancellationToken = default);

    Task<TemplateSyncPreviewDto> PreviewTemplateSyncAsync(Guid workspaceId, CancellationToken cancellationToken = default);
    Task<ResearchDocumentDto> SyncWithActiveTemplateAsync(Guid workspaceId, bool confirmArchiveRemovedSections = false, CancellationToken cancellationToken = default);

    Task<ResearchDocumentSectionDetailDto> InsertSavedDraftAsync(InsertSavedDraftRequest request, CancellationToken cancellationToken = default);

    Task SaveRecoverySnapshotAsync(Guid workspaceId, Guid sectionId, StructuredSectionContent content, string plainTextSnapshot, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DocumentRecoverySnapshotDto>> GetPendingRecoverySnapshotsAsync(Guid workspaceId, CancellationToken cancellationToken = default);
    Task DiscardRecoverySnapshotAsync(Guid workspaceId, Guid sectionId, CancellationToken cancellationToken = default);

    Task<ValidatedImageAssetResult> ImportValidatedImageAssetAsync(Guid workspaceId, string sourceFilePath, CancellationToken cancellationToken = default);

    Task<ConvertInternalHeadingPreviewDto> PreviewConvertInternalHeadingAsync(
        Guid workspaceId,
        Guid parentSectionId,
        int headingBlockIndex,
        CancellationToken cancellationToken = default);

    Task<ConvertInternalHeadingResultDto> ConvertInternalHeadingToSubsectionAsync(
        ConvertInternalHeadingToSubsectionRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Persists the independent AI generation toggle for a main chapter heading without modifying or
    /// deleting any existing manuscript content under that heading. Zero AI credits.
    /// </summary>
    Task<ResearchDocumentSectionSummaryDto> SetChapterAiGenerationEnabledAsync(
        Guid workspaceId,
        Guid sectionId,
        bool enabled,
        CancellationToken cancellationToken = default);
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
