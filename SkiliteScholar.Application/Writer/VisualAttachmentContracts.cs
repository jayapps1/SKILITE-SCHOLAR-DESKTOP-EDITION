using SkiliteScholar.Application.Diagrams;

namespace SkiliteScholar.Application.Writer;

public enum VisualEvidenceClassification
{
    EntityRelationshipDiagram = 0,
    DatabaseSchema = 1,
    SystemArchitecture = 2,
    UseCaseDiagram = 3,
    ClassDiagram = 4,
    SequenceDiagram = 5,
    ActivityDiagram = 6,
    DataFlowDiagram = 7,
    Flowchart = 8,
    InterfacePrototype = 9,
    ApplicationScreenshot = 10,
    StatisticalChart = 11,
    TestingEvidence = 12,
    ConceptualFramework = 13,
    OtherVisualEvidence = 14
}

public enum VisualEvidenceStatus
{
    ProposedDesign = 0,
    ConceptualDesign = 1,
    InterfacePrototype = 2,
    ImplementedSystem = 3,
    VerifiedTestEvidence = 4,
    FieldData = 5,
    AiGeneratedIllustration = 6
}

public enum VisualAttachmentUsageMode
{
    AnalyzeAndExplainOnly = 0,
    InsertAsFigureOnly = 1,
    AnalyzeExplainAndInsertFigure = 2,
    SaveToProjectEvidence = 3,
    ContextualEvidenceOnly = 4
}

/// <summary>
/// Validated, workspace-scoped visual attachment staged for Research Writer AI drafting
/// and/or numbered academic figure insertion.
/// </summary>
public sealed record DraftVisualAttachmentDto(
    string AttachmentId,
    Guid WorkspaceId,
    string FileName,
    string MimeType,
    long SizeBytes,
    int WidthPx,
    int HeightPx,
    string ContentSha256,
    string RelativeWorkspacePath,
    string FullLocalPath,
    VisualEvidenceClassification Classification = VisualEvidenceClassification.OtherVisualEvidence,
    VisualEvidenceStatus EvidenceStatus = VisualEvidenceStatus.ProposedDesign,
    VisualAttachmentUsageMode UsageMode = VisualAttachmentUsageMode.AnalyzeExplainAndInsertFigure,
    string Title = "",
    string Description = "",
    string FigureCaption = "",
    string SourceAttribution = "",
    Guid? LinkedObjectiveId = null,
    Guid? LinkedEvidenceId = null,
    string AdditionalInstructions = "",
    bool ContainsPotentialPiiWarning = false);

/// <summary>
/// Structured figure insertion proposal returned alongside an AI draft preview.
/// Never inserted into the manuscript until explicitly approved by the researcher.
/// </summary>
public sealed record ProposedFigureInsertionDto(
    string AttachmentId,
    Guid? EvidenceId,
    string FileName,
    string ProposedCaption,
    string SourceAttribution,
    string RelativeWorkspacePath,
    string FullLocalPath,
    VisualEvidenceClassification Classification,
    VisualEvidenceStatus EvidenceStatus,
    bool IsSelectedForInsertion = true);

public sealed record VisualAttachmentValidationResult(
    bool IsValid,
    DraftVisualAttachmentDto? Attachment,
    bool IsDuplicateInEvidence,
    Guid? ExistingEvidenceId,
    IReadOnlyList<string> Warnings,
    string? ErrorMessage = null);

public sealed record VisualEvidenceLibraryItemDto(
    Guid EvidenceId,
    Guid WorkspaceId,
    string Title,
    string OriginalFileName,
    string MimeType,
    long SizeBytes,
    string ContentSha256,
    string FullLocalPath,
    string RelativeWorkspacePath,
    DateTime CreatedUtc);

public interface IVisualAttachmentService
{
    Task<VisualAttachmentValidationResult> ValidateAndStageFileAsync(
        Guid workspaceId,
        string sourceFilePath,
        VisualEvidenceClassification classification = VisualEvidenceClassification.OtherVisualEvidence,
        VisualEvidenceStatus status = VisualEvidenceStatus.ProposedDesign,
        VisualAttachmentUsageMode usageMode = VisualAttachmentUsageMode.AnalyzeExplainAndInsertFigure,
        CancellationToken ct = default);

    Task<VisualAttachmentValidationResult> StageClipboardPngAsync(
        Guid workspaceId,
        byte[] pngBytes,
        string? suggestedFileName = null,
        VisualEvidenceClassification classification = VisualEvidenceClassification.ApplicationScreenshot,
        VisualEvidenceStatus status = VisualEvidenceStatus.ImplementedSystem,
        CancellationToken ct = default);

    Task<IReadOnlyList<VisualEvidenceLibraryItemDto>> ListImageEvidenceForWorkspaceAsync(
        Guid workspaceId,
        CancellationToken ct = default);

    Task<Guid> SaveAttachmentToProjectEvidenceAsync(
        Guid workspaceId,
        DraftVisualAttachmentDto attachment,
        Guid? sectionId = null,
        CancellationToken ct = default);

    Task<DocumentFigureAnchorDto> InsertVisualAttachmentAsFigureAsync(
        Guid workspaceId,
        Guid sectionId,
        DraftVisualAttachmentDto attachment,
        string? captionOverride = null,
        string? academicExplanation = null,
        string? sourceAttributionOverride = null,
        CancellationToken ct = default);
}
