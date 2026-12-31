namespace SkiliteScholar.Domain.Diagrams;

public enum DiagramCategory
{
    Uml = 0,
    SoftwareDevelopment = 1,
    AcademicResearch = 2,
    ChartsAndData = 3
}

public enum DiagramType
{
    // UML
    UmlUseCase = 0,
    UmlClass = 1,
    UmlSequence = 2,
    UmlActivity = 3,
    UmlComponent = 4,
    UmlDeployment = 5,
    UmlState = 6,

    // Software Development
    EntityRelationshipDiagram = 10,
    SystemArchitecture = 11,
    DataFlowDiagram = 12,
    DatabaseSchema = 13,
    NetworkArchitecture = 14,
    Flowchart = 15,
    SystemWorkflow = 16,

    // Academic Research
    ConceptualFramework = 20,
    TheoreticalFramework = 21,
    ResearchMethodologyFlowchart = 22,
    ResearchProcessDiagram = 23,
    GanttChart = 24,
    OtherAcademicIllustration = 25,
    OrganisationalChart = 26,
    StudyAreaMap = 27,
    InterfacePrototype = 28,
    ApplicationScreenshot = 29,

    // Charts & Data Visualization
    BarChart = 30,
    LineChart = 31,
    PieChart = 32,
    ScatterPlot = 33
}

public enum DiagramOrigin
{
    Manual = 0,
    AiGenerated = 1,
    Imported = 2
}

public enum DiagramLayoutDirection
{
    TopToBottom = 0,
    LeftToRight = 1
}

public enum FigureNumberingMode
{
    Continuous = 0,
    ChapterBased = 1
}

/// <summary>
/// Workspace-owned editable visual artifact (diagram or statistical chart).
/// Keeps editable structured definition separate from rendered vector/raster previews.
/// </summary>
public sealed class DiagramArtifact
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }

    public string Title { get; set; } = string.Empty;
    public DiagramType DiagramType { get; set; } = DiagramType.SystemArchitecture;
    public DiagramOrigin Origin { get; set; } = DiagramOrigin.Manual;
    public DiagramLayoutDirection LayoutDirection { get; set; } = DiagramLayoutDirection.TopToBottom;

    public string? Description { get; set; }
    public string Caption { get; set; } = string.Empty;
    public string? SourceAttribution { get; set; }

    public Guid? LinkedReferenceId { get; set; }
    public Guid? LinkedObjectiveId { get; set; }
    public string? LinkedRequirementLabel { get; set; }

    /// <summary>Structured editable diagram definition (nodes, edges, attributes, chart series, styling).</summary>
    public string DefinitionJson { get; set; } = "{}";

    /// <summary>Editable Mermaid-compatible / structured DSL syntax kept synchronized with DefinitionJson.</summary>
    public string SourceSyntax { get; set; } = string.Empty;

    /// <summary>Relative path inside the workspace's protected Diagrams directory.</summary>
    public string? RenderedSvgRelativePath { get; set; }
    public string? RenderedPngRelativePath { get; set; }
    public string RendererVersion { get; set; } = "SkiliteVectorEngine-1.0";

    public int CurrentRevisionNumber { get; set; } = 1;
    public int ConcurrencyVersion { get; set; } = 1;

    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public List<DiagramRevision> Revisions { get; set; } = [];
}

/// <summary>
/// Immutable revision snapshot of a DiagramArtifact for version history and safe restoration.
/// </summary>
public sealed class DiagramRevision
{
    public Guid Id { get; set; }
    public Guid DiagramArtifactId { get; set; }
    public Guid WorkspaceId { get; set; }
    public int RevisionNumber { get; set; }
    public string Label { get; set; } = string.Empty;
    public string? ChangeDescription { get; set; }
    public bool IsProtected { get; set; }
    public string DefinitionJson { get; set; } = "{}";
    public string SourceSyntax { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }
}

/// <summary>
/// Dynamic link between a ResearchDocumentSection and an editable DiagramArtifact.
/// Powers automatic Figure numbering (Continuous or Chapter-based), cross-references,
/// List of Figures, and explicit synchronization of approved visual revisions. Saving
/// the source diagram does not authorize changing an existing manuscript occurrence.
/// </summary>
public sealed class DocumentFigureAnchor
{
    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }
    public Guid ResearchDocumentId { get; set; }
    public Guid ResearchDocumentSectionId { get; set; }
    public Guid? DiagramArtifactId { get; set; }

    public int SyncedDiagramRevision { get; set; } = 1;
    public int PositionOrder { get; set; }
    public string CrossReferenceKey { get; set; } = string.Empty;
    public string Caption { get; set; } = string.Empty;
    public string? AcademicExplanation { get; set; }
    /// <summary>Revision explicitly used or reviewed for the stored explanation. Null legacy
    /// provenance is treated as requiring review when an explanation is present.</summary>
    public int? ExplanationDiagramRevision { get; set; }
    public string? SourceAttribution { get; set; }
    public Guid? SupportingReferenceId { get; set; }

    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
}
