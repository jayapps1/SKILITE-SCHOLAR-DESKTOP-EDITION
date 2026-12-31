using SkiliteScholar.Domain.Diagrams;

namespace SkiliteScholar.Application.Diagrams;

// ---- Editable Structured Diagram Model (UI-Independent) ----

public sealed record DiagramNodeModel(
    string Id,
    string Label,
    string Shape = "rectangle", // "rectangle" | "rounded" | "actor" | "oval" | "diamond" | "cylinder" | "component" | "package" | "state" | "entity" | "class" | "datastore"
    string? SubtitleOrStereotype = null,
    IReadOnlyList<string>? Attributes = null,
    IReadOnlyList<string>? Methods = null,
    string? FillHex = null,
    string? StrokeHex = null,
    int? ColumnHint = null,
    int? RowHint = null);

public sealed record DiagramEdgeModel(
    string Id,
    string FromNodeId,
    string ToNodeId,
    string? Label = null,
    string RelationKind = "arrow", // "arrow" | "dashed" | "inheritance" | "composition" | "aggregation" | "association" | "cardinality" | "message"
    string? SourceMultiplicity = null,
    string? TargetMultiplicity = null);

public sealed record ChartDataPointModel(
    string Label,
    double Value,
    double? SecondaryValue = null,
    string? SeriesName = null,
    string? ColorHex = null);

public sealed record DiagramDefinitionModel(
    int SchemaVersion,
    DiagramType DiagramType,
    DiagramLayoutDirection LayoutDirection,
    IReadOnlyList<DiagramNodeModel> Nodes,
    IReadOnlyList<DiagramEdgeModel> Edges,
    IReadOnlyList<ChartDataPointModel>? ChartPoints = null,
    string? XAxisLabel = null,
    string? YAxisLabel = null,
    string FontFamily = "Segoe UI",
    bool ShowGrid = false,
    Guid? OriginalSourceEvidenceId = null)
{
    public static DiagramDefinitionModel Empty(DiagramType type) =>
        new(1, type, DiagramLayoutDirection.TopToBottom, [], [], []);
}

public sealed record DiagramValidationResult(
    bool IsValid,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings);

public sealed record RenderedDiagramOutput(
    bool Succeeded,
    string SanitizedSvg,
    byte[]? PngBytes,
    int WidthPx,
    int HeightPx,
    string RendererVersion,
    IReadOnlyList<string> ValidationWarnings,
    string? ErrorMessage = null);

// ---- DTOs & Requests ----

public sealed record DiagramTypeDescriptor(
    DiagramType Type,
    DiagramCategory Category,
    string DisplayName,
    string NotationSummary,
    string QuickCommand);

public sealed record DiagramRevisionDto(
    Guid Id,
    Guid DiagramArtifactId,
    int RevisionNumber,
    string Label,
    string? ChangeDescription,
    bool IsProtected,
    DateTime CreatedUtc);

public sealed record DiagramArtifactDto(
    Guid Id,
    Guid WorkspaceId,
    string Title,
    DiagramType DiagramType,
    DiagramCategory Category,
    DiagramOrigin Origin,
    DiagramLayoutDirection LayoutDirection,
    string? Description,
    string Caption,
    string? SourceAttribution,
    Guid? LinkedReferenceId,
    Guid? LinkedObjectiveId,
    string? LinkedRequirementLabel,
    DiagramDefinitionModel Definition,
    string SourceSyntax,
    string? RenderedSvgFullPath,
    string? RenderedPngFullPath,
    string RendererVersion,
    int CurrentRevisionNumber,
    int ConcurrencyVersion,
    int LinkedFigureCount,
    DateTime CreatedUtc,
    DateTime UpdatedUtc);

public sealed record SaveDiagramArtifactRequest(
    Guid WorkspaceId,
    Guid? DiagramId,
    string Title,
    DiagramType DiagramType,
    DiagramOrigin Origin,
    DiagramLayoutDirection LayoutDirection,
    string Caption,
    DiagramDefinitionModel Definition,
    string? SourceSyntax = null,
    string? Description = null,
    string? SourceAttribution = null,
    Guid? LinkedReferenceId = null,
    Guid? LinkedObjectiveId = null,
    string? LinkedRequirementLabel = null,
    string? RevisionLabel = null,
    bool ProtectRevision = false,
    int? ExpectedConcurrencyVersion = null);

public enum AiDiagramAction
{
    GenerateDiagram = 0,
    Regenerate = 1,
    ImproveLayout = 2,
    SimplifyDiagram = 3,
    ExpandDiagram = 4,
    CorrectDiagramSyntax = 5,
    AddComponents = 6,
    ModifyRelationships = 7,
    ExplainDiagram = 8,
    GenerateAcademicCaption = 9,
    GenerateSupportingDescription = 10
}

public sealed record AiDiagramGenerationRequest(
    Guid WorkspaceId,
    DiagramType DiagramType,
    AiDiagramAction Action = AiDiagramAction.GenerateDiagram,
    Guid? TargetSectionId = null,
    Guid? ExistingDiagramId = null,
    string? Instructions = null,
    DiagramLayoutDirection LayoutDirection = DiagramLayoutDirection.TopToBottom,
    Guid? PreferredProviderProfileId = null,
    string? ModelOverride = null,
    bool UserAuthorizedExternalTransmission = false,
    bool IncludeAcademicExplanation = false);

public sealed record AiDiagramPreviewDto(
    Guid PreviewId,
    bool Succeeded,
    DiagramType DiagramType,
    string SuggestedTitle,
    string SuggestedCaption,
    string? SuggestedExplanation,
    DiagramDefinitionModel Definition,
    string SourceSyntax,
    string SanitizedSvg,
    DiagramValidationResult Validation,
    string? ModelUsed,
    int InputTokens,
    int OutputTokens,
    string? ErrorMessage,
    DateTime GeneratedUtc);

public sealed record DocumentFigureAnchorDto(
    Guid Id,
    Guid WorkspaceId,
    Guid ResearchDocumentId,
    Guid ResearchDocumentSectionId,
    string SectionHeading,
    Guid? DiagramArtifactId,
    string? DiagramTitle,
    int SyncedDiagramRevision,
    int LatestDiagramRevision,
    bool IsOutdatedRevision,
    bool IsBrokenArtifact,
    string FigureNumberLabel, // e.g. "Figure 1" or "Figure 3.1"
    string CrossReferenceKey,
    string Caption,
    string? AcademicExplanation,
    string? SourceAttribution,
    Guid? SupportingReferenceId,
    string? RenderedSvgFullPath,
    string? RenderedPngFullPath,
    bool RequiresExplanationReview = false);

public sealed record InsertFigureIntoReportRequest(
    Guid WorkspaceId,
    Guid SectionId,
    Guid DiagramArtifactId,
    string? CaptionOverride = null,
    string? AcademicExplanation = null,
    string? SourceAttribution = null,
    Guid? SupportingReferenceId = null,
    Guid? ReplaceExistingFigureAnchorId = null,
    bool ConfirmedReplaceExisting = false,
    bool InsertCrossReferenceSentence = false,
    double? DisplayWidthPx = null,
    double? DisplayHeightPx = null,
    int? InsertAtBlockIndex = null);

public sealed record InsertRenderedImageFigureRequest(
    Guid WorkspaceId,
    Guid SectionId,
    string Caption,
    string RelativeWorkspaceImagePath,
    double WidthPx = 540,
    double HeightPx = 340,
    string? AcademicExplanation = null,
    string? SourceAttribution = null,
    Guid? SupportingReferenceId = null,
    bool InsertCrossReferenceSentence = false,
    Guid? AnalysisRunId = null,
    int? DatasetRevisionAtRun = null);

public sealed record ListOfFiguresReportDto(
    Guid WorkspaceId,
    FigureNumberingMode NumberingMode,
    IReadOnlyList<DocumentFigureAnchorDto> Entries,
    string FormattedListText);

// ---- Service Contracts ----

public interface IDiagramRenderingEngine
{
    string RendererVersion { get; }
    IReadOnlyList<DiagramTypeDescriptor> GetSupportedTypes();
    DiagramDefinitionModel CreateStarterTemplate(DiagramType type);
    DiagramValidationResult ValidateDefinition(DiagramDefinitionModel definition);
    string GenerateSourceSyntax(DiagramDefinitionModel definition);
    DiagramDefinitionModel? TryParseSourceSyntax(DiagramType type, string sourceSyntax);
    string SanitizeSvg(string rawSvg);
    RenderedDiagramOutput Render(DiagramDefinitionModel definition, bool includePng = true);
}

public interface IDiagramStudioService
{
    /// <summary>Preserve external editable source in existing Project Evidence. Unsupported native
    /// rendering is reported explicitly and never replaced with a fabricated preview.</summary>
    Task<ExternalDiagramImportResult> ImportExternalSourceAsync(Guid workspaceId, string sourceFilePath, CancellationToken ct = default);
    Task<IReadOnlyList<ExternalDiagramImportResult>> ListExternalSourcesAsync(Guid workspaceId, CancellationToken ct = default);
    Task ArchiveEvidenceAsync(Guid workspaceId, Guid evidenceId, CancellationToken ct = default);
    Task<IReadOnlyList<DiagramArtifactDto>> ListForWorkspaceAsync(Guid workspaceId, string? search = null, DiagramCategory? category = null, CancellationToken ct = default);
    Task<DiagramArtifactDto?> GetByIdAsync(Guid workspaceId, Guid diagramId, CancellationToken ct = default);
    Task<DiagramArtifactDto> SaveDiagramAsync(SaveDiagramArtifactRequest request, CancellationToken ct = default);
    Task<DiagramArtifactDto> DuplicateDiagramAsync(Guid workspaceId, Guid diagramId, string? newTitle = null, CancellationToken ct = default);
    Task DeleteDiagramAsync(Guid workspaceId, Guid diagramId, bool forceDeleteUsedInDocument = false, CancellationToken ct = default);
    Task<IReadOnlyList<DiagramRevisionDto>> ListRevisionsAsync(Guid workspaceId, Guid diagramId, CancellationToken ct = default);
    Task<DiagramArtifactDto> RestoreRevisionAsync(Guid workspaceId, Guid diagramId, Guid revisionId, CancellationToken ct = default);
    Task<AiDiagramPreviewDto> GenerateAiDiagramPreviewAsync(AiDiagramGenerationRequest request, CancellationToken ct = default);
    Task<(string SvgContent, byte[]? PngBytes, string DefinitionJson, string SourceSyntax)> ExportDiagramAssetsAsync(Guid workspaceId, Guid diagramId, CancellationToken ct = default);
}

public sealed record ExternalDiagramImportResult(Guid EvidenceId, string OriginalFileName, string ManagedOriginalPath,
    DiagramClassificationSuggestion Classification, string PreviewStatus, string? EditableSource = null);

public interface IDocumentFigureService
{
    Task<DocumentFigureAnchorDto> InsertDiagramIntoSectionAsync(InsertFigureIntoReportRequest request, CancellationToken ct = default);
    Task<DocumentFigureAnchorDto> InsertRenderedImageFigureIntoSectionAsync(InsertRenderedImageFigureRequest request, CancellationToken ct = default);
    Task<DocumentFigureAnchorDto> UpdateFigureCaptionOrSyncAsync(Guid workspaceId, Guid figureAnchorId, string? newCaption = null, string? newExplanation = null, bool syncToLatestRevision = true, CancellationToken ct = default, int? expectedSyncedRevision = null, int? expectedLatestDiagramRevision = null);
    Task RemoveFigureAsync(Guid workspaceId, Guid figureAnchorId, CancellationToken ct = default);
    Task<IReadOnlyList<DocumentFigureAnchorDto>> ListSectionFiguresAsync(Guid workspaceId, Guid sectionId, CancellationToken ct = default);
    Task<ListOfFiguresReportDto> BuildListOfFiguresAsync(Guid workspaceId, FigureNumberingMode? modeOverride = null, CancellationToken ct = default);
    Task<int> SyncLinkedFiguresForDiagramAsync(Guid workspaceId, Guid diagramArtifactId, CancellationToken ct = default);
}
