using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Domain.Diagrams;

namespace SkiliteScholar.Infrastructure.Diagrams;

/// <summary>
/// Offline, deterministic, zero-CDN vector diagram &amp; statistical chart rendering engine.
/// Produces sanitized academic SVG (free of scripts/event handlers/external URIs) and valid PNG rasters,
/// supporting authentic UML, Software Engineering, Academic Research, and Chart notations.
/// </summary>
public sealed partial class NativeDiagramRenderingEngine : IDiagramRenderingEngine
{
    public string RendererVersion => "SkiliteVectorEngine-2.0";

    private const int MaxNodesLimit = 80;
    private const int MaxEdgesLimit = 160;
    private const int MaxChartPointsLimit = 100;

    [GeneratedRegex(@"<script[\s\S]*?</script>|<foreignObject[\s\S]*?</foreignObject>", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex DangerousTagRegex();

    [GeneratedRegex(@"\son[a-z]+\s*=\s*(""[^""]*""|'[^']*'|[^\s>]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex EventHandlerAttrRegex();

    [GeneratedRegex(@"javascript\s*:", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex JsUriRegex();

    private static readonly IReadOnlyList<DiagramTypeDescriptor> SupportedTypes =
    [
        // UML
        new(DiagramType.UmlUseCase, DiagramCategory.Uml, "Use Case Diagram", "Actors, system boundary, elliptical use cases, <<include>>/<<extend>>.", "/usecase"),
        new(DiagramType.UmlClass, DiagramCategory.Uml, "Class Diagram", "3-compartment UML classes (Name, Attributes, Methods) and relationships.", "/uml"),
        new(DiagramType.UmlSequence, DiagramCategory.Uml, "Sequence Diagram", "Lifelines and numbered sequential interaction messages.", "/sequence"),
        new(DiagramType.UmlActivity, DiagramCategory.Uml, "Activity Diagram", "Start/end states, rounded activities, decision diamonds, control flows.", "/activity"),
        new(DiagramType.UmlComponent, DiagramCategory.Uml, "Component Diagram", "<<component>> blocks and interface dependencies.", "/uml"),
        new(DiagramType.UmlDeployment, DiagramCategory.Uml, "Deployment Diagram", "<<node>> deployment targets and artifact links.", "/uml"),
        new(DiagramType.UmlState, DiagramCategory.Uml, "State Diagram", "States and guarded transition arrows.", "/uml"),

        // Software Development
        new(DiagramType.EntityRelationshipDiagram, DiagramCategory.SoftwareDevelopment, "Entity Relationship Diagram (ERD)", "Entities with PK/FK attributes and cardinality links.", "/erd"),
        new(DiagramType.SystemArchitecture, DiagramCategory.SoftwareDevelopment, "System Architecture Diagram", "Layered architectural components and service boundaries.", "/architecture"),
        new(DiagramType.DataFlowDiagram, DiagramCategory.SoftwareDevelopment, "Data Flow Diagram (DFD)", "External entities, processes, data stores, and labelled flows.", "/dfd"),
        new(DiagramType.DatabaseSchema, DiagramCategory.SoftwareDevelopment, "Database Schema Diagram", "Relational tables, keys, and foreign-key relations.", "/erd"),
        new(DiagramType.NetworkArchitecture, DiagramCategory.SoftwareDevelopment, "Network Architecture Diagram", "Network zones, gateways, servers, and protocols.", "/architecture"),
        new(DiagramType.Flowchart, DiagramCategory.SoftwareDevelopment, "Flowchart", "Process steps, decisions, and directional control flow.", "/flowchart"),
        new(DiagramType.SystemWorkflow, DiagramCategory.SoftwareDevelopment, "System Workflow Diagram", "End-to-end operational workflow stages.", "/flowchart"),

        // Academic Research
        new(DiagramType.ConceptualFramework, DiagramCategory.AcademicResearch, "Conceptual Framework", "Independent, mediating, and dependent research constructs.", "/diagram"),
        new(DiagramType.TheoreticalFramework, DiagramCategory.AcademicResearch, "Theoretical Framework", "Foundational theories mapped to study dimensions.", "/diagram"),
        new(DiagramType.ResearchMethodologyFlowchart, DiagramCategory.AcademicResearch, "Research Methodology Flowchart", "Sequential research design, data collection, and evaluation stages.", "/flowchart"),
        new(DiagramType.ResearchProcessDiagram, DiagramCategory.AcademicResearch, "Research Process Diagram", "Iterative academic investigation workflow.", "/diagram"),
        new(DiagramType.GanttChart, DiagramCategory.AcademicResearch, "Gantt Chart", "Project schedule milestones and phase durations.", "/chart"),

        // Charts & Data Visualization
        new(DiagramType.BarChart, DiagramCategory.ChartsAndData, "Bar Chart", "Categorical quantitative comparison from real provided data.", "/chart"),
        new(DiagramType.LineChart, DiagramCategory.ChartsAndData, "Line Chart", "Trend visualization across ordered quantitative points.", "/chart"),
        new(DiagramType.PieChart, DiagramCategory.ChartsAndData, "Pie Chart", "Proportional distribution from real provided values.", "/chart"),
        new(DiagramType.ScatterPlot, DiagramCategory.ChartsAndData, "Scatter Plot", "Bivariate numerical distribution (X/Y) from real provided data.", "/chart")
    ];

    public IReadOnlyList<DiagramTypeDescriptor> GetSupportedTypes() => SupportedTypes;

    public DiagramDefinitionModel CreateStarterTemplate(DiagramType type) => type switch
    {
        DiagramType.ConceptualFramework or DiagramType.TheoreticalFramework => new(1, type, DiagramLayoutDirection.LeftToRight,
            [new("concept_a", "Research concept A", "rectangle"), new("concept_b", "Research concept B", "rectangle")],
            [new("concept_relation", "concept_a", "concept_b", "Proposed relationship - verify against approved model")]),
        DiagramType.ResearchMethodologyFlowchart or DiagramType.ResearchProcessDiagram => new(1, type, DiagramLayoutDirection.TopToBottom,
            [new("design", "Design study", "rounded"), new("collect", "Collect authorised evidence", "rounded"), new("analyse", "Analyse and interpret evidence", "rounded")],
            [new("step_1", "design", "collect"), new("step_2", "collect", "analyse")]),
        DiagramType.UmlActivity or DiagramType.UmlState => new(1, type, DiagramLayoutDirection.TopToBottom,
            [new("initial", "Initial state", "state"), new("next", "Next state or activity", "state"), new("final", "Final state", "state")],
            [new("transition_1", "initial", "next", "Review transition"), new("transition_2", "next", "final", "Review transition")]),
        DiagramType.UmlUseCase => new(1, type, DiagramLayoutDirection.LeftToRight,
        [
            new("actor_1", "Researcher", "actor", "Primary Actor"),
            new("uc_1", "Upload Academic Paper", "oval", "<<use case>>"),
            new("uc_2", "Generate Grounded Draft", "oval", "<<use case>>"),
            new("uc_3", "Export Formatted Thesis", "oval", "<<use case>>")
        ],
        [
            new("e1", "actor_1", "uc_1", "initiates", "association"),
            new("e2", "actor_1", "uc_2", "initiates", "association"),
            new("e3", "uc_2", "uc_1", "<<include>>", "dashed"),
            new("e4", "actor_1", "uc_3", "initiates", "association")
        ]),

        DiagramType.UmlClass => new(1, type, DiagramLayoutDirection.LeftToRight,
        [
            new("c1", "Workspace", "class", "<<entity>>", ["+ Id: Guid", "+ Title: string", "+ Status: WorkspaceStatus"], ["+ Archive(): void"]),
            new("c2", "ResearchDocument", "class", "<<entity>>", ["+ Id: Guid", "+ CitationStyle: CitationStyleOption", "+ TotalWordCount: int"], ["+ SyncTemplate(): void"]),
            new("c3", "DiagramArtifact", "class", "<<entity>>", ["+ Id: Guid", "+ DiagramType: DiagramType", "+ CurrentRevision: int"], ["+ RenderSvg(): string"])
        ],
        [
            new("e1", "c1", "c2", "owns", "composition", "1", "0..1"),
            new("e2", "c1", "c3", "contains", "aggregation", "1", "0..*")
        ]),

        DiagramType.UmlSequence => new(1, type, DiagramLayoutDirection.LeftToRight,
        [
            new("s1", "Researcher", "actor"),
            new("s2", "WPF Desktop UI", "rectangle"),
            new("s3", "Application Service", "rectangle"),
            new("s4", "SQLite Database", "cylinder")
        ],
        [
            new("m1", "s1", "s2", "1. Click Save Section", "message"),
            new("m2", "s2", "s3", "2. SaveSectionContentAsync()", "message"),
            new("m3", "s3", "s4", "3. Persist JSON & Citations", "message"),
            new("m4", "s4", "s2", "4. Return Saved Revision", "dashed")
        ]),

        DiagramType.EntityRelationshipDiagram or DiagramType.DatabaseSchema => new(1, type, DiagramLayoutDirection.LeftToRight,
        [
            new("t1", "Workspaces", "entity", "TABLE", ["PK Id (GUID)", "FK OwnerResearcherId", "Title (TEXT)", "Status (INT)"]),
            new("t2", "AcademicSources", "entity", "TABLE", ["PK Id (GUID)", "FK WorkspaceId", "Title (TEXT)", "NormalizedDoi (TEXT)"]),
            new("t3", "DocumentCitationAnchors", "entity", "TABLE", ["PK Id (GUID)", "FK SectionId", "FK ReferenceId", "Locator (TEXT)"])
        ],
        [
            new("r1", "t1", "t2", "1 : N", "cardinality", "1", "0..*"),
            new("r2", "t2", "t3", "1 : N", "cardinality", "1", "0..*")
        ]),

        DiagramType.DataFlowDiagram => new(1, type, DiagramLayoutDirection.LeftToRight,
        [
            new("ext1", "Researcher", "rectangle", "External Entity"),
            new("p1", "1.0 Process Sources & Citations", "rounded", "Process"),
            new("ds1", "D1 Local SQLite Knowledge Base", "datastore", "Data Store"),
            new("p2", "2.0 Render Manuscript & Figures", "rounded", "Process")
        ],
        [
            new("f1", "ext1", "p1", "PDF / BibTeX Input"),
            new("f2", "p1", "ds1", "Extracted Chunks & Metadata"),
            new("f3", "ds1", "p2", "Verified Citations & Diagrams"),
            new("f4", "p2", "ext1", "Formatted Research Manuscript")
        ]),

        DiagramType.BarChart or DiagramType.LineChart or DiagramType.PieChart or DiagramType.ScatterPlot or DiagramType.GanttChart => new(
            1, type, DiagramLayoutDirection.LeftToRight, [], [],
            ChartPoints:
            [
                new("Phase 1", 25, 10, "Actual"),
                new("Phase 2", 42, 22, "Actual"),
                new("Phase 3", 68, 35, "Actual"),
                new("Phase 4", 85, 48, "Actual")
            ],
            XAxisLabel: "Research Stage",
            YAxisLabel: "Measured Value"),

        _ => new(1, type, DiagramLayoutDirection.TopToBottom,
        [
            new("n1", "Presentation Layer (WPF MVVM)", "component", "<<UI>>"),
            new("n2", "Application Services & Policies", "component", "<<Use Cases>>"),
            new("n3", "Domain Model (Zero Dependencies)", "component", "<<Core>>"),
            new("n4", "Infrastructure (SQLite, RAG, AI Providers)", "cylinder", "<<Persistence & AI>>")
        ],
        [
            new("e1", "n1", "n2", "invokes"),
            new("e2", "n2", "n3", "validates"),
            new("e3", "n2", "n4", "persists & retrieves")
        ])
    };

    public DiagramValidationResult ValidateDefinition(DiagramDefinitionModel definition)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        if (definition is null)
        {
            return new DiagramValidationResult(false, ["Diagram definition cannot be null."], []);
        }

        var isChart = IsChartType(definition.DiagramType);
        if (isChart)
        {
            var pts = definition.ChartPoints ?? [];
            if (pts.Count == 0) errors.Add("Charts and Gantt timelines require at least one real data point.");
            if (pts.Count > MaxChartPointsLimit) errors.Add($"Chart exceeds maximum limit of {MaxChartPointsLimit} data points.");
            if (pts.Any(p => !double.IsFinite(p.Value) || p.SecondaryValue.HasValue && !double.IsFinite(p.SecondaryValue.Value)))
                errors.Add("Chart coordinates must be finite values.");
            if (definition.DiagramType == DiagramType.GanttChart && pts.Any(point => !double.IsFinite(point.Value)
                || point.Value < 0 || (point.SecondaryValue.HasValue && !double.IsFinite(point.SecondaryValue.Value))
                || point.Label.Length > 2000)) errors.Add("Gantt tasks require finite, non-negative durations and labels within the local renderer limit.");
            if (definition.DiagramType == DiagramType.GanttChart && pts.Any(point => point.Label.Any(character => character > 127)))
                warnings.Add("Review native PNG glyphs for non-ASCII task labels. SVG text and editable source retain the complete labels.");
            if (definition.DiagramType == DiagramType.GanttChart)
            {
                var cursor = 0.0;
                var minimum = 0.0;
                var maximum = 0.0;
                foreach (var point in pts)
                {
                    var start = point.SecondaryValue ?? cursor;
                    cursor = start + point.Value;
                    minimum = Math.Min(minimum, start);
                    maximum = Math.Max(maximum, cursor);
                    if (!double.IsFinite(cursor) || !double.IsFinite(maximum - minimum))
                    { errors.Add("Gantt coordinates exceed the finite local layout range."); break; }
                }
            }
            if (definition.DiagramType == DiagramType.PieChart && pts.Any(p => p.Value < 0))
                errors.Add("Pie chart values cannot be negative.");
        }
        else
        {
            if (definition.Nodes.Count == 0) errors.Add("Diagram must contain at least one node/component.");
            if (definition.Nodes.Count > MaxNodesLimit) errors.Add($"Diagram exceeds maximum complexity limit of {MaxNodesLimit} nodes.");
            if (definition.Edges.Count > MaxEdgesLimit) errors.Add($"Diagram exceeds maximum limit of {MaxEdgesLimit} relationships.");

            var nodeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in definition.Nodes)
            {
                if (string.IsNullOrWhiteSpace(n.Id)) errors.Add("Every diagram node must have a non-empty Id.");
                else if (!nodeIds.Add(n.Id)) errors.Add($"Duplicate node Id detected: '{n.Id}'.");
                if (string.IsNullOrWhiteSpace(n.Label)) warnings.Add($"Node '{n.Id}' has an empty label.");
                if (n.Id.Length > 100 || n.Label.Length > 2000 || (n.Attributes?.Sum(a => a.Length) ?? 0) > 10_000
                    || (n.Methods?.Sum(m => m.Length) ?? 0) > 10_000)
                    errors.Add("Node content exceeds the bounded local renderer limits.");
            }

            foreach (var e in definition.Edges)
            {
                if (!nodeIds.Contains(e.FromNodeId)) errors.Add($"Relationship '{e.Id}' references unknown source node '{e.FromNodeId}'.");
                if (!nodeIds.Contains(e.ToNodeId)) errors.Add($"Relationship '{e.Id}' references unknown target node '{e.ToNodeId}'.");
            }

            // Notation sanity check: UML Use Case should include at least one actor or oval use case
            if (definition.DiagramType == DiagramType.UmlUseCase &&
                !definition.Nodes.Any(n => n.Shape is "actor" or "oval"))
            {
                warnings.Add("Use Case diagram should use 'actor' and 'oval' shapes for proper UML notation.");
            }
            if (definition.DiagramType == DiagramType.UmlUseCase &&
                (!definition.Nodes.Any(n => n.Shape == "actor") || !definition.Nodes.Any(n => n.Shape == "oval")))
                warnings.Add("Review use-case notation: both actors and use cases are expected. Confirm the system boundary and associations.");
            if (definition.DiagramType == DiagramType.UmlClass && definition.Nodes.Any(n => n.Shape != "class"))
                warnings.Add("Review class notation: use class compartments and check attributes, operations and relationship multiplicities.");
            if (definition.DiagramType is DiagramType.EntityRelationshipDiagram or DiagramType.DatabaseSchema)
            {
                if (definition.Nodes.Any(n => n.Attributes is not { Count: > 0 })) warnings.Add("Some entities have no supplied attributes. Verify the model against the approved schema; missing keys are not inferred.");
                if (definition.Edges.Any(e => string.IsNullOrWhiteSpace(e.SourceMultiplicity) && string.IsNullOrWhiteSpace(e.TargetMultiplicity) && string.IsNullOrWhiteSpace(e.Label)))
                    warnings.Add("Some data relationships have no documented cardinality. Add only schema-supported multiplicities.");
            }
            if (definition.DiagramType == DiagramType.DataFlowDiagram)
                warnings.Add("Review DFD entities, processes, stores, labelled flows and decomposition level. A rendered connected-box model does not establish conventional DFD compliance.");
            if (definition.DiagramType is DiagramType.ConceptualFramework or DiagramType.TheoreticalFramework)
                warnings.Add("Review conceptual relationships against the approved research model. Arrows do not establish causation or empirical support.");
        }

        return new DiagramValidationResult(errors.Count == 0, errors, warnings);
    }

    public string GenerateSourceSyntax(DiagramDefinitionModel def)
    {
        var sb = new StringBuilder();
        if (IsChartType(def.DiagramType))
        {
            sb.AppendLine($"%% {def.DiagramType}");
            if (!string.IsNullOrWhiteSpace(def.XAxisLabel)) sb.AppendLine($"x-axis \"{def.XAxisLabel}\"");
            if (!string.IsNullOrWhiteSpace(def.YAxisLabel)) sb.AppendLine($"y-axis \"{def.YAxisLabel}\"");
            foreach (var pt in def.ChartPoints ?? [])
            {
                sb.AppendLine($"data \"{pt.Label}\" : {pt.Value.ToString(CultureInfo.InvariantCulture)}");
            }
            return sb.ToString().TrimEnd();
        }

        var dir = def.LayoutDirection == DiagramLayoutDirection.LeftToRight ? "LR" : "TD";
        sb.AppendLine(def.DiagramType switch
        {
            DiagramType.UmlClass => "classDiagram",
            DiagramType.UmlSequence => "sequenceDiagram",
            DiagramType.EntityRelationshipDiagram or DiagramType.DatabaseSchema => "erDiagram",
            DiagramType.UmlState => "stateDiagram-v2",
            _ => $"flowchart {dir}"
        });

        foreach (var n in def.Nodes)
        {
            sb.AppendLine($"  {n.Id}[\"{n.Label}\"] %% shape:{n.Shape}");
        }
        foreach (var e in def.Edges)
        {
            var arrow = e.RelationKind == "dashed" ? "-.->" : "-->";
            var lbl = string.IsNullOrWhiteSpace(e.Label) ? string.Empty : $"|{e.Label}|";
            sb.AppendLine($"  {e.FromNodeId} {arrow}{lbl} {e.ToNodeId}");
        }

        return sb.ToString().TrimEnd();
    }

    public DiagramDefinitionModel? TryParseSourceSyntax(DiagramType type, string sourceSyntax)
    {
        if (string.IsNullOrWhiteSpace(sourceSyntax)) return null;
        var lines = sourceSyntax.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);

        var firstNonComment = lines.Select(l => l.Trim()).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l) && !l.StartsWith("%%", StringComparison.Ordinal)) ?? string.Empty;

        // 0. True Gantt chart parsing into ChartPoints (start offset, duration, section, milestones) when DiagramType.GanttChart
        if (type == DiagramType.GanttChart && firstNonComment.StartsWith("gantt", StringComparison.OrdinalIgnoreCase))
        {
            return MermaidGanttParser.Parse(sourceSyntax, MaxChartPointsLimit);
        }

        if (IsChartType(type))
        {
            var points = new List<ChartDataPointModel>();
            string? xAxis = null, yAxis = null;
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (line.StartsWith("x-axis", StringComparison.OrdinalIgnoreCase)) xAxis = line[6..].Trim().Trim('"');
                else if (line.StartsWith("y-axis", StringComparison.OrdinalIgnoreCase)) yAxis = line[6..].Trim().Trim('"');
                else if (line.StartsWith("data", StringComparison.OrdinalIgnoreCase))
                {
                    var m = Regex.Match(line, @"data\s+""([^""]+)""\s*:\s*([\-0-9\.]+)");
                    if (m.Success && double.TryParse(m.Groups[2].Value, CultureInfo.InvariantCulture, out var v))
                    {
                        points.Add(new ChartDataPointModel(m.Groups[1].Value, v));
                    }
                }
            }
            return points.Count > 0 ? new DiagramDefinitionModel(1, type, DiagramLayoutDirection.LeftToRight, [], [], points, xAxis, yAxis) : null;
        }

        var dir = DiagramLayoutDirection.TopToBottom;
        var nodes = new Dictionary<string, DiagramNodeModel>(StringComparer.OrdinalIgnoreCase);
        var edges = new List<DiagramEdgeModel>();
        var edgeIdx = 1;

        // 1. Gantt chart Mermaid syntax -> structured phase/task timeline flow
        if (firstNonComment.StartsWith("gantt", StringComparison.OrdinalIgnoreCase))
        {
            dir = DiagramLayoutDirection.LeftToRight;
            string? currentSection = null;
            string? prevTaskId = null;
            var taskIdx = 1;
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (string.IsNullOrWhiteSpace(line) || line.StartsWith("%%", StringComparison.Ordinal)
                    || line.StartsWith("gantt", StringComparison.OrdinalIgnoreCase)
                    || line.StartsWith("title ", StringComparison.OrdinalIgnoreCase)
                    || line.StartsWith("dateFormat", StringComparison.OrdinalIgnoreCase)
                    || line.StartsWith("axisFormat", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (line.StartsWith("section ", StringComparison.OrdinalIgnoreCase))
                {
                    currentSection = line[8..].Trim();
                    continue;
                }

                var colonIdx = line.IndexOf(':');
                if (colonIdx > 0)
                {
                    var taskLabel = line[..colonIdx].Trim();
                    var taskMeta = line[(colonIdx + 1)..].Trim();
                    var id = $"T{taskIdx++}";
                    var fullLabel = string.IsNullOrWhiteSpace(currentSection) ? taskLabel : $"{currentSection}: {taskLabel}";
                    var shape = taskMeta.Contains("milestone", StringComparison.OrdinalIgnoreCase) ? "diamond" : "rounded";
                    nodes[id] = new DiagramNodeModel(id, fullLabel, shape);
                    if (prevTaskId is not null)
                    {
                        edges.Add(new DiagramEdgeModel($"e{edgeIdx++}", prevTaskId, id, null, "arrow"));
                    }
                    prevTaskId = id;
                }
            }

            return nodes.Count > 0 ? new DiagramDefinitionModel(1, type, dir, nodes.Values.ToList(), edges) : null;
        }

        // 2. Sequence diagram Mermaid syntax
        if (firstNonComment.StartsWith("sequenceDiagram", StringComparison.OrdinalIgnoreCase))
        {
            dir = DiagramLayoutDirection.LeftToRight;
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (string.IsNullOrWhiteSpace(line) || line.StartsWith("%%", StringComparison.Ordinal) || line.StartsWith("sequenceDiagram", StringComparison.OrdinalIgnoreCase))
                    continue;

                var partMatch = Regex.Match(line, @"^(participant|actor)\s+([A-Za-z0-9_]+)(?:\s+as\s+(.+))?$", RegexOptions.IgnoreCase);
                if (partMatch.Success)
                {
                    var kind = partMatch.Groups[1].Value;
                    var id = partMatch.Groups[2].Value;
                    var lbl = partMatch.Groups[3].Success ? partMatch.Groups[3].Value.Trim() : id;
                    nodes[id] = new DiagramNodeModel(id, lbl, kind.Equals("actor", StringComparison.OrdinalIgnoreCase) ? "actor" : "rounded");
                    continue;
                }

                var msgMatch = Regex.Match(line, @"^([A-Za-z0-9_]+)\s*(-->>|->>|-->|->)\s*([A-Za-z0-9_]+)\s*:\s*(.+)$");
                if (msgMatch.Success)
                {
                    var from = msgMatch.Groups[1].Value;
                    var op = msgMatch.Groups[2].Value;
                    var to = msgMatch.Groups[3].Value;
                    var lbl = msgMatch.Groups[4].Value.Trim();
                    if (!nodes.ContainsKey(from)) nodes[from] = new DiagramNodeModel(from, from, "rounded");
                    if (!nodes.ContainsKey(to)) nodes[to] = new DiagramNodeModel(to, to, "rounded");
                    edges.Add(new DiagramEdgeModel($"e{edgeIdx++}", from, to, lbl, op.StartsWith("--", StringComparison.Ordinal) ? "dashed" : "arrow"));
                }
            }

            return nodes.Count > 0 ? new DiagramDefinitionModel(1, type, dir, nodes.Values.ToList(), edges) : null;
        }

        // 3. ER Diagram Mermaid syntax (preserves entity shape, attributes inside { ... }, and cardinality labels)
        if (firstNonComment.StartsWith("erDiagram", StringComparison.OrdinalIgnoreCase))
        {
            string? activeEntityId = null;
            var entityAttrs = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (string.IsNullOrWhiteSpace(line) || line.StartsWith("%%", StringComparison.Ordinal) || line.StartsWith("erDiagram", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (activeEntityId is not null)
                {
                    if (line == "}")
                    {
                        activeEntityId = null;
                        continue;
                    }
                    entityAttrs[activeEntityId].Add(line);
                    continue;
                }

                var erRel = Regex.Match(line, @"^([A-Za-z0-9_\-]+)\s+([\|\}o][\|\}o\-]+)[\.\-]+([\|\{o][\|\{o\-]+)\s+([A-Za-z0-9_\-]+)\s*:\s*""?([^""]+)""?$");
                if (erRel.Success)
                {
                    var from = erRel.Groups[1].Value;
                    var leftCard = MapErCardinality(erRel.Groups[2].Value);
                    var rightCard = MapErCardinality(erRel.Groups[3].Value);
                    var to = erRel.Groups[4].Value;
                    var lbl = erRel.Groups[5].Value.Trim();
                    if (!nodes.ContainsKey(from)) nodes[from] = new DiagramNodeModel(from, from.Replace('_', ' '), "entity");
                    if (!nodes.ContainsKey(to)) nodes[to] = new DiagramNodeModel(to, to.Replace('_', ' '), "entity");
                    edges.Add(new DiagramEdgeModel($"e{edgeIdx++}", from, to, lbl, "cardinality", leftCard, rightCard));
                    continue;
                }

                var entityDecl = Regex.Match(line, @"^([A-Za-z0-9_\-]+)\s*\{$");
                if (entityDecl.Success)
                {
                    var id = entityDecl.Groups[1].Value;
                    if (!nodes.ContainsKey(id)) nodes[id] = new DiagramNodeModel(id, id.Replace('_', ' '), "entity");
                    if (!entityAttrs.ContainsKey(id)) entityAttrs[id] = [];
                    activeEntityId = id;
                }
            }

            foreach (var (id, attrs) in entityAttrs)
            {
                if (nodes.TryGetValue(id, out var existing) && attrs.Count > 0)
                {
                    nodes[id] = existing with { Attributes = attrs };
                }
            }

            return nodes.Count > 0 ? new DiagramDefinitionModel(1, type, dir, nodes.Values.ToList(), edges) : null;

            static string MapErCardinality(string sym)
            {
                if (sym.Contains('{') || sym.Contains('}'))
                    return sym.Contains('o') ? "0..*" : "1..*";
                return sym.Contains('o') ? "0..1" : "1";
            }
        }

        // 4. Class / State Diagram Mermaid syntax
        if (firstNonComment.StartsWith("classDiagram", StringComparison.OrdinalIgnoreCase)
            || firstNonComment.StartsWith("stateDiagram", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (string.IsNullOrWhiteSpace(line) || line.StartsWith("%%", StringComparison.Ordinal)
                    || line.StartsWith("classDiagram", StringComparison.OrdinalIgnoreCase)
                    || line.StartsWith("stateDiagram", StringComparison.OrdinalIgnoreCase))
                    continue;

                var relMatch = Regex.Match(line, @"^([A-Za-z0-9_\*\[\]]+)\s*(<\|--|\*--|o--|-->|\.\.>|\.\.\|>|--)\s*([A-Za-z0-9_\*\[\]]+)(?:\s*:\s*(.+))?$");
                if (relMatch.Success)
                {
                    var from = relMatch.Groups[1].Value.Replace("[*]", "Start");
                    var op = relMatch.Groups[2].Value;
                    var to = relMatch.Groups[3].Value.Replace("[*]", "End");
                    var lbl = relMatch.Groups[4].Success ? relMatch.Groups[4].Value.Trim() : null;
                    if (!nodes.ContainsKey(from)) nodes[from] = new DiagramNodeModel(from, from, DefaultShapeForType(type));
                    if (!nodes.ContainsKey(to)) nodes[to] = new DiagramNodeModel(to, to, DefaultShapeForType(type));
                    edges.Add(new DiagramEdgeModel($"e{edgeIdx++}", from, to, lbl, op.Contains('.') ? "dashed" : "arrow"));
                    continue;
                }

                var clsDecl = Regex.Match(line, @"^class\s+([A-Za-z0-9_]+)");
                if (clsDecl.Success)
                {
                    var id = clsDecl.Groups[1].Value;
                    if (!nodes.ContainsKey(id)) nodes[id] = new DiagramNodeModel(id, id, "rect");
                }
            }

            return nodes.Count > 0 ? new DiagramDefinitionModel(1, type, dir, nodes.Values.ToList(), edges) : null;
        }

        // 5. Flowchart / Graph Mermaid syntax (supports both standalone node declarations and inline labeled edges)
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.StartsWith("%%", StringComparison.Ordinal) || line.StartsWith("subgraph ", StringComparison.OrdinalIgnoreCase) || line.Equals("end", StringComparison.OrdinalIgnoreCase))
                continue;
            if (line.StartsWith("flowchart LR", StringComparison.OrdinalIgnoreCase) || line.StartsWith("graph LR", StringComparison.OrdinalIgnoreCase))
            {
                dir = DiagramLayoutDirection.LeftToRight;
                continue;
            }
            if (line.StartsWith("flowchart ", StringComparison.OrdinalIgnoreCase) || line.StartsWith("graph ", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Inline edge with optional inline node labels: e.g. A[User App] -->|HTTP| B[(SQLite DB)]
            var edgeMatch = Regex.Match(line,
                @"^([A-Za-z0-9_]+)(?:\[\(?""?([^""\]\)]+)""?\)?\]|\(""([^""]+)""\)|\(([^\)]+)\)|\{""?([^""\}]+)""?\})?\s*(-->|-.->|==>|--)\s*(?:\|([^|]+)\|)?\s*([A-Za-z0-9_]+)(?:\[\(?""?([^""\]\)]+)""?\)?\]|\(""([^""]+)""\)|\(([^\)]+)\)|\{""?([^""\}]+)""?\})?");
            if (edgeMatch.Success)
            {
                var from = edgeMatch.Groups[1].Value;
                var fromLabel = FirstNonEmpty(edgeMatch.Groups[2].Value, edgeMatch.Groups[3].Value, edgeMatch.Groups[4].Value, edgeMatch.Groups[5].Value);
                var op = edgeMatch.Groups[6].Value;
                var lbl = edgeMatch.Groups[7].Success ? edgeMatch.Groups[7].Value.Trim() : null;
                var to = edgeMatch.Groups[8].Value;
                var toLabel = FirstNonEmpty(edgeMatch.Groups[9].Value, edgeMatch.Groups[10].Value, edgeMatch.Groups[11].Value, edgeMatch.Groups[12].Value);

                if (!nodes.ContainsKey(from) || !string.IsNullOrWhiteSpace(fromLabel))
                    nodes[from] = new DiagramNodeModel(from, string.IsNullOrWhiteSpace(fromLabel) ? from : fromLabel.Trim(), DefaultShapeForType(type));
                if (!nodes.ContainsKey(to) || !string.IsNullOrWhiteSpace(toLabel))
                    nodes[to] = new DiagramNodeModel(to, string.IsNullOrWhiteSpace(toLabel) ? to : toLabel.Trim(), DefaultShapeForType(type));
                edges.Add(new DiagramEdgeModel($"e{edgeIdx++}", from, to, lbl, op == "-.->" ? "dashed" : "arrow"));
                continue;
            }

            var nodeMatch = Regex.Match(line, @"^([A-Za-z0-9_]+)(?:\[\(?""?([^""\]\)]+)""?\)?\]|\(""([^""]+)""\)|\(([^\)]+)\)|\{""?([^""\}]+)""?\})(?:\s*%%\s*shape:([a-z]+))?");
            if (nodeMatch.Success)
            {
                var id = nodeMatch.Groups[1].Value;
                var label = FirstNonEmpty(nodeMatch.Groups[2].Value, nodeMatch.Groups[3].Value, nodeMatch.Groups[4].Value, nodeMatch.Groups[5].Value)?.Trim() ?? id;
                var shape = nodeMatch.Groups[6].Success ? nodeMatch.Groups[6].Value.Trim() : DefaultShapeForType(type);
                nodes[id] = new DiagramNodeModel(id, label, shape);
            }
        }

        return nodes.Count > 0 ? new DiagramDefinitionModel(1, type, dir, nodes.Values.ToList(), edges) : null;

        static string? FirstNonEmpty(params string[] candidates)
            => candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c));
    }

    public string SanitizeSvg(string rawSvg)
    {
        if (string.IsNullOrWhiteSpace(rawSvg)) return string.Empty;
        var clean = DangerousTagRegex().Replace(rawSvg, string.Empty);
        clean = EventHandlerAttrRegex().Replace(clean, string.Empty);
        clean = JsUriRegex().Replace(clean, string.Empty);
        return clean;
    }

    public RenderedDiagramOutput Render(DiagramDefinitionModel definition, bool includePng = true)
    {
        var validation = ValidateDefinition(definition);
        if (!validation.IsValid)
        {
            return new RenderedDiagramOutput(false, string.Empty, null, 0, 0, RendererVersion, validation.Warnings, string.Join(" ", validation.Errors));
        }

        string rawSvg;
        int width, height;

        if (definition.DiagramType == DiagramType.GanttChart)
        {
            (rawSvg, width, height) = RenderGanttSvg(definition);
        }
        else if (IsChartType(definition.DiagramType))
        {
            (rawSvg, width, height) = RenderChartSvg(definition);
        }
        else if (definition.DiagramType == DiagramType.UmlSequence)
        {
            (rawSvg, width, height) = RenderSequenceSvg(definition);
        }
        else
        {
            (rawSvg, width, height) = RenderGraphSvg(definition);
        }

        var safeSvg = SanitizeSvg(rawSvg);
        var warnings = validation.Warnings.ToList();
        var canRasterize = width > 0 && height > 0 && width <= 16384 && height <= 16384 && (long)width * height <= 16_000_000;
        if (includePng && !canRasterize)
            warnings.Add("The complete SVG exceeds the local PNG pixel budget. SVG and editable source are preserved; split the diagram before PNG insertion. No clipped bitmap was generated.");
        var png = includePng && canRasterize ? DiagramPngRasterizer.RenderToPng(definition, width, height) : null;

        return new RenderedDiagramOutput(true, safeSvg, png, width, height, RendererVersion, warnings);
    }

    private static (string Svg, int Width, int Height) RenderGraphSvg(DiagramDefinitionModel def)
    {
        var isLr = def.LayoutDirection == DiagramLayoutDirection.LeftToRight;
        const int nodeW = 210;
        const int nodeH = 74;
        const int gapX = 70;
        const int gapY = 64;
        const int pad = 44;

        var cols = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(def.Nodes.Count)));
        if (isLr && def.Nodes.Count <= 5) cols = def.Nodes.Count;
        if (!isLr && def.Nodes.Count <= 4) cols = 1;

        var positions = new Dictionary<string, (int X, int Y, int W, int H)>(StringComparer.OrdinalIgnoreCase);
        var maxX = pad + nodeW;
        var maxY = pad + nodeH;

        for (var i = 0; i < def.Nodes.Count; i++)
        {
            var n = def.Nodes[i];
            var extraH = ((n.Attributes?.Count ?? 0) + (n.Methods?.Count ?? 0)) * 15;
            var h = Math.Max(nodeH, nodeH + extraH);
            var col = n.ColumnHint ?? (isLr ? i % cols : i % cols);
            var row = n.RowHint ?? (i / cols);
            var x = pad + col * (nodeW + gapX);
            var y = pad + row * (nodeH + 45 + gapY);
            positions[n.Id] = (x, y, nodeW, h);
            maxX = Math.Max(maxX, x + nodeW);
            maxY = Math.Max(maxY, y + h);
        }

        var width = maxX + pad;
        var height = maxY + pad;
        var sb = new StringBuilder();
        sb.AppendLine($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{width}\" height=\"{height}\" viewBox=\"0 0 {width} {height}\">");
        sb.AppendLine("<defs>");
        sb.AppendLine("  <marker id=\"arrow\" viewBox=\"0 0 10 10\" refX=\"9\" refY=\"5\" markerWidth=\"7\" markerHeight=\"7\" orient=\"auto-start-reverse\"><path d=\"M 0 1 L 10 5 L 0 9 z\" fill=\"#334155\" /></marker>");
        sb.AppendLine("</defs>");
        sb.AppendLine($"<rect width=\"{width}\" height=\"{height}\" fill=\"#FFFFFF\" rx=\"8\" />");

        // UML Use Case system boundary
        if (def.DiagramType == DiagramType.UmlUseCase)
        {
            sb.AppendLine($"<rect x=\"{pad + nodeW + 30}\" y=\"{pad - 18}\" width=\"{Math.Max(220, width - pad * 2 - nodeW - 30)}\" height=\"{height - pad * 2 + 36}\" fill=\"#F8FAFC\" stroke=\"#94A3B8\" stroke-width=\"1.5\" rx=\"6\" />");
        }

        // Render edges first with border-clipped endpoints so SVG arrowheads are NEVER hidden behind opaque node boxes
        foreach (var e in def.Edges)
        {
            if (!positions.TryGetValue(e.FromNodeId, out var a) || !positions.TryGetValue(e.ToNodeId, out var b)) continue;
            var (x1, y1, x2, y2) = ComputeSvgBorderClippedEdge(a, b);
            var dash = e.RelationKind == "dashed" ? " stroke-dasharray=\"6,4\"" : string.Empty;
            sb.AppendLine($"<line x1=\"{x1}\" y1=\"{y1}\" x2=\"{x2}\" y2=\"{y2}\" stroke=\"#334155\" stroke-width=\"1.6\"{dash} marker-end=\"url(#arrow)\" />");
            if (!string.IsNullOrWhiteSpace(e.Label))
            {
                var mx = (x1 + x2) / 2;
                var my = (y1 + y2) / 2 - 6;
                sb.AppendLine($"<rect x=\"{mx - 48}\" y=\"{my - 12}\" width=\"96\" height=\"16\" fill=\"#FFFFFF\" opacity=\"0.9\" rx=\"3\" />");
                sb.AppendLine($"<text x=\"{mx}\" y=\"{my}\" text-anchor=\"middle\" font-family=\"{Esc(def.FontFamily)}\" font-size=\"11\" fill=\"#475569\">{Esc(e.Label)}</text>");
            }
            if (!string.IsNullOrWhiteSpace(e.SourceMultiplicity))
            {
                var sx = x1 + (int)((x2 - x1) * 0.22);
                var sy = y1 + (int)((y2 - y1) * 0.22) - 8;
                sb.AppendLine($"<rect x=\"{sx - 16}\" y=\"{sy - 11}\" width=\"32\" height=\"14\" fill=\"#FFFFFF\" opacity=\"0.92\" rx=\"2\" />");
                sb.AppendLine($"<text x=\"{sx}\" y=\"{sy}\" text-anchor=\"middle\" font-family=\"{Esc(def.FontFamily)}\" font-size=\"10.5\" font-weight=\"700\" fill=\"#1E3A5F\">{Esc(e.SourceMultiplicity)}</text>");
            }
            if (!string.IsNullOrWhiteSpace(e.TargetMultiplicity))
            {
                var tx = x1 + (int)((x2 - x1) * 0.78);
                var ty = y1 + (int)((y2 - y1) * 0.78) - 8;
                sb.AppendLine($"<rect x=\"{tx - 16}\" y=\"{ty - 11}\" width=\"32\" height=\"14\" fill=\"#FFFFFF\" opacity=\"0.92\" rx=\"2\" />");
                sb.AppendLine($"<text x=\"{tx}\" y=\"{ty}\" text-anchor=\"middle\" font-family=\"{Esc(def.FontFamily)}\" font-size=\"10.5\" font-weight=\"700\" fill=\"#1E3A5F\">{Esc(e.TargetMultiplicity)}</text>");
            }
        }

        // Render nodes with notation-appropriate shapes
        foreach (var n in def.Nodes)
        {
            var (x, y, w, h) = positions[n.Id];
            var fill = string.IsNullOrWhiteSpace(n.FillHex) ? "#F8FAFC" : n.FillHex;
            var stroke = string.IsNullOrWhiteSpace(n.StrokeHex) ? "#1E3A5F" : n.StrokeHex;

            if (n.Shape == "oval")
            {
                sb.AppendLine($"<ellipse cx=\"{x + w / 2}\" cy=\"{y + h / 2}\" rx=\"{w / 2}\" ry=\"{h / 2}\" fill=\"{Esc(fill)}\" stroke=\"{Esc(stroke)}\" stroke-width=\"1.6\" />");
            }
            else if (n.Shape == "actor")
            {
                var cx = x + w / 2;
                sb.AppendLine($"<circle cx=\"{cx}\" cy=\"{y + 16}\" r=\"10\" fill=\"#FFFFFF\" stroke=\"{Esc(stroke)}\" stroke-width=\"1.8\" />");
                sb.AppendLine($"<line x1=\"{cx}\" y1=\"{y + 26}\" x2=\"{cx}\" y2=\"{y + 50}\" stroke=\"{Esc(stroke)}\" stroke-width=\"1.8\" />");
                sb.AppendLine($"<line x1=\"{cx - 16}\" y1=\"{y + 34}\" x2=\"{cx + 16}\" y2=\"{y + 34}\" stroke=\"{Esc(stroke)}\" stroke-width=\"1.8\" />");
                sb.AppendLine($"<line x1=\"{cx}\" y1=\"{y + 50}\" x2=\"{cx - 14}\" y2=\"{y + 66}\" stroke=\"{Esc(stroke)}\" stroke-width=\"1.8\" />");
                sb.AppendLine($"<line x1=\"{cx}\" y1=\"{y + 50}\" x2=\"{cx + 14}\" y2=\"{y + 66}\" stroke=\"{Esc(stroke)}\" stroke-width=\"1.8\" />");
            }
            else if (n.Shape == "diamond")
            {
                sb.AppendLine($"<polygon points=\"{x + w / 2},{y} {x + w},{y + h / 2} {x + w / 2},{y + h} {x},{y + h / 2}\" fill=\"#FEF9C3\" stroke=\"#B45309\" stroke-width=\"1.6\" />");
            }
            else if (n.Shape == "cylinder")
            {
                sb.AppendLine($"<rect x=\"{x}\" y=\"{y + 10}\" width=\"{w}\" height=\"{h - 20}\" fill=\"#EFF6FF\" stroke=\"{Esc(stroke)}\" stroke-width=\"1.6\" />");
                sb.AppendLine($"<ellipse cx=\"{x + w / 2}\" cy=\"{y + 10}\" rx=\"{w / 2}\" ry=\"10\" fill=\"#DBEAFE\" stroke=\"{Esc(stroke)}\" stroke-width=\"1.6\" />");
                sb.AppendLine($"<ellipse cx=\"{x + w / 2}\" cy=\"{y + h - 10}\" rx=\"{w / 2}\" ry=\"10\" fill=\"#EFF6FF\" stroke=\"{Esc(stroke)}\" stroke-width=\"1.6\" />");
            }
            else if (n.Shape == "datastore")
            {
                sb.AppendLine($"<rect x=\"{x}\" y=\"{y}\" width=\"{w}\" height=\"{h}\" fill=\"#F8FAFC\" stroke=\"none\" />");
                sb.AppendLine($"<line x1=\"{x}\" y1=\"{y}\" x2=\"{x + w}\" y2=\"{y}\" stroke=\"{Esc(stroke)}\" stroke-width=\"1.8\" />");
                sb.AppendLine($"<line x1=\"{x}\" y1=\"{y + h}\" x2=\"{x + w}\" y2=\"{y + h}\" stroke=\"{Esc(stroke)}\" stroke-width=\"1.8\" />");
                sb.AppendLine($"<line x1=\"{x}\" y1=\"{y}\" x2=\"{x}\" y2=\"{y + h}\" stroke=\"{Esc(stroke)}\" stroke-width=\"1.8\" />");
            }
            else
            {
                var rx = n.Shape is "rounded" or "state" ? 14 : 5;
                sb.AppendLine($"<rect x=\"{x}\" y=\"{y}\" width=\"{w}\" height=\"{h}\" fill=\"{Esc(fill)}\" stroke=\"{Esc(stroke)}\" stroke-width=\"1.6\" rx=\"{rx}\" />");
                if (n.Shape is "class" or "entity")
                {
                    sb.AppendLine($"<rect x=\"{x}\" y=\"{y}\" width=\"{w}\" height=\"32\" fill=\"#142238\" rx=\"4\" />");
                    sb.AppendLine($"<text x=\"{x + w / 2}\" y=\"{y + 21}\" text-anchor=\"middle\" font-family=\"{Esc(def.FontFamily)}\" font-size=\"12.5\" font-weight=\"bold\" fill=\"#FFFFFF\">{Esc(n.Label)}</text>");
                    var ty = y + 48;
                    foreach (var attr in n.Attributes ?? [])
                    {
                        sb.AppendLine($"<text x=\"{x + 10}\" y=\"{ty}\" font-family=\"Consolas, monospace\" font-size=\"11\" fill=\"#0F172A\">{Esc(attr)}</text>");
                        ty += 15;
                    }
                    if (n.Methods is { Count: > 0 })
                    {
                        sb.AppendLine($"<line x1=\"{x}\" y1=\"{ty - 9}\" x2=\"{x + w}\" y2=\"{ty - 9}\" stroke=\"#CBD5E1\" stroke-width=\"1\" />");
                        foreach (var m in n.Methods)
                        {
                            sb.AppendLine($"<text x=\"{x + 10}\" y=\"{ty}\" font-family=\"Consolas, monospace\" font-size=\"11\" fill=\"#334155\">{Esc(m)}</text>");
                            ty += 15;
                        }
                    }
                    continue;
                }
            }

            if (n.Shape == "actor")
            {
                sb.AppendLine($"<text x=\"{x + w / 2}\" y=\"{y + h + 14}\" text-anchor=\"middle\" font-family=\"{Esc(def.FontFamily)}\" font-size=\"12\" font-weight=\"600\" fill=\"#0F172A\">{Esc(n.Label)}</text>");
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(n.SubtitleOrStereotype))
                {
                    sb.AppendLine($"<text x=\"{x + w / 2}\" y=\"{y + 22}\" text-anchor=\"middle\" font-family=\"{Esc(def.FontFamily)}\" font-size=\"10.5\" fill=\"#2563EB\">{Esc(n.SubtitleOrStereotype)}</text>");
                    sb.AppendLine($"<text x=\"{x + w / 2}\" y=\"{y + 44}\" text-anchor=\"middle\" font-family=\"{Esc(def.FontFamily)}\" font-size=\"12.5\" font-weight=\"600\" fill=\"#0F172A\">{Esc(n.Label)}</text>");
                }
                else
                {
                    sb.AppendLine($"<text x=\"{x + w / 2}\" y=\"{y + h / 2 + 4}\" text-anchor=\"middle\" font-family=\"{Esc(def.FontFamily)}\" font-size=\"12.5\" font-weight=\"600\" fill=\"#0F172A\">{Esc(n.Label)}</text>");
                }
            }
        }

        sb.AppendLine("</svg>");
        return (sb.ToString(), width, height);
    }

    private static (string Svg, int Width, int Height) RenderSequenceSvg(DiagramDefinitionModel def)
    {
        const int colW = 190;
        const int pad = 40;
        var width = Math.Max(640, pad * 2 + def.Nodes.Count * colW);
        var height = Math.Max(360, 170 + def.Edges.Count * 54);
        var sb = new StringBuilder();
        sb.AppendLine($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{width}\" height=\"{height}\" viewBox=\"0 0 {width} {height}\">");
        sb.AppendLine("<defs><marker id=\"arrow\" viewBox=\"0 0 10 10\" refX=\"9\" refY=\"5\" markerWidth=\"7\" markerHeight=\"7\" orient=\"auto-start-reverse\"><path d=\"M 0 1 L 10 5 L 0 9 z\" fill=\"#1E3A5F\" /></marker></defs>");
        sb.AppendLine($"<rect width=\"{width}\" height=\"{height}\" fill=\"#FFFFFF\" rx=\"8\" />");

        var xMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < def.Nodes.Count; i++)
        {
            var n = def.Nodes[i];
            var cx = pad + i * colW + colW / 2;
            xMap[n.Id] = cx;
            if (string.Equals(n.Shape, "actor", StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine($"<circle cx=\"{cx}\" cy=\"22\" r=\"9\" fill=\"none\" stroke=\"#142238\" stroke-width=\"2\" />");
                sb.AppendLine($"<line x1=\"{cx}\" y1=\"31\" x2=\"{cx}\" y2=\"49\" stroke=\"#142238\" stroke-width=\"2\" />");
                sb.AppendLine($"<line x1=\"{cx - 12}\" y1=\"38\" x2=\"{cx + 12}\" y2=\"38\" stroke=\"#142238\" stroke-width=\"2\" />");
                sb.AppendLine($"<line x1=\"{cx}\" y1=\"49\" x2=\"{cx - 10}\" y2=\"60\" stroke=\"#142238\" stroke-width=\"2\" />");
                sb.AppendLine($"<line x1=\"{cx}\" y1=\"49\" x2=\"{cx + 10}\" y2=\"60\" stroke=\"#142238\" stroke-width=\"2\" />");
                sb.AppendLine($"<text x=\"{cx}\" y=\"74\" text-anchor=\"middle\" font-family=\"{Esc(def.FontFamily)}\" font-size=\"12\" font-weight=\"600\" fill=\"#142238\">{Esc(n.Label)}</text>");
                sb.AppendLine($"<line x1=\"{cx}\" y1=\"80\" x2=\"{cx}\" y2=\"{height - 52}\" stroke=\"#94A3B8\" stroke-width=\"1.4\" stroke-dasharray=\"5,5\" />");
            }
            else
            {
                sb.AppendLine($"<rect x=\"{cx - 72}\" y=\"24\" width=\"144\" height=\"38\" fill=\"#142238\" rx=\"5\" />");
                sb.AppendLine($"<text x=\"{cx}\" y=\"47\" text-anchor=\"middle\" font-family=\"{Esc(def.FontFamily)}\" font-size=\"12\" font-weight=\"600\" fill=\"#FFFFFF\">{Esc(n.Label)}</text>");
                sb.AppendLine($"<line x1=\"{cx}\" y1=\"62\" x2=\"{cx}\" y2=\"{height - 52}\" stroke=\"#94A3B8\" stroke-width=\"1.4\" stroke-dasharray=\"5,5\" />");
            }
            // Bottom lifeline footer box
            sb.AppendLine($"<rect x=\"{cx - 60}\" y=\"{height - 48}\" width=\"120\" height=\"28\" fill=\"#F1F5F9\" stroke=\"#CBD5E1\" stroke-width=\"1\" rx=\"4\" />");
            sb.AppendLine($"<text x=\"{cx}\" y=\"{height - 30}\" text-anchor=\"middle\" font-family=\"{Esc(def.FontFamily)}\" font-size=\"11\" font-weight=\"600\" fill=\"#334155\">{Esc(n.Label)}</text>");
        }

        var y = 112;
        foreach (var e in def.Edges)
        {
            if (xMap.TryGetValue(e.FromNodeId, out var x1) && xMap.TryGetValue(e.ToNodeId, out var x2))
            {
                var dash = e.RelationKind == "dashed" ? " stroke-dasharray=\"5,4\"" : string.Empty;
                // Activation bar on receiving lifeline
                sb.AppendLine($"<rect x=\"{x2 - 5}\" y=\"{y - 4}\" width=\"10\" height=\"28\" fill=\"#DBEAFE\" stroke=\"#2563EB\" stroke-width=\"1\" rx=\"2\" />");

                if (x1 == x2)
                {
                    // Self-message loop
                    sb.AppendLine($"<path d=\"M {x1} {y} L {x1 + 42} {y} L {x1 + 42} {y + 22} L {x1 + 6} {y + 22}\" fill=\"none\" stroke=\"#1E3A5F\" stroke-width=\"1.6\"{dash} marker-end=\"url(#arrow)\" />");
                    if (!string.IsNullOrWhiteSpace(e.Label))
                    {
                        sb.AppendLine($"<rect x=\"{x1 + 10}\" y=\"{y - 16}\" width=\"130\" height=\"15\" fill=\"#FFFFFF\" opacity=\"0.92\" rx=\"3\" />");
                        sb.AppendLine($"<text x=\"{x1 + 14}\" y=\"{y - 5}\" text-anchor=\"start\" font-family=\"{Esc(def.FontFamily)}\" font-size=\"11\" fill=\"#0F172A\">{Esc(e.Label)}</text>");
                    }
                }
                else
                {
                    sb.AppendLine($"<line x1=\"{x1}\" y1=\"{y}\" x2=\"{x2}\" y2=\"{y}\" stroke=\"#1E3A5F\" stroke-width=\"1.6\"{dash} marker-end=\"url(#arrow)\" />");
                    if (!string.IsNullOrWhiteSpace(e.Label))
                    {
                        var mx = (x1 + x2) / 2;
                        var pillW = Math.Clamp(e.Label.Length * 7 + 16, 60, 220);
                        sb.AppendLine($"<rect x=\"{mx - pillW / 2}\" y=\"{y - 18}\" width=\"{pillW}\" height=\"15\" fill=\"#FFFFFF\" opacity=\"0.94\" rx=\"3\" />");
                        sb.AppendLine($"<text x=\"{mx}\" y=\"{y - 7}\" text-anchor=\"middle\" font-family=\"{Esc(def.FontFamily)}\" font-size=\"11.5\" fill=\"#0F172A\">{Esc(e.Label)}</text>");
                    }
                }
                y += 50;
            }
        }

        sb.AppendLine("</svg>");
        return (sb.ToString(), width, height);
    }

    private static (string Svg, int Width, int Height) RenderGanttSvg(DiagramDefinitionModel def)
    {
        var layout = GanttTimelineLayout.Create(def);
        var width = GanttTimelineLayout.Width;
        var height = layout.Height;
        var source = new StringBuilder();
        source.AppendLine($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{width}\" height=\"{height}\" viewBox=\"0 0 {width} {height}\">");
        source.AppendLine($"<rect width=\"{width}\" height=\"{height}\" fill=\"#FFFFFF\" rx=\"8\" />");
        source.AppendLine($"<rect width=\"{width}\" height=\"48\" fill=\"#142238\" rx=\"6\" />");
        source.AppendLine($"<text x=\"16\" y=\"28\" font-family=\"{Esc(def.FontFamily)}\" font-size=\"12\" fill=\"#FFFFFF\">{Esc(def.YAxisLabel ?? "Activities")}</text>");
        source.AppendLine($"<text x=\"{GanttTimelineLayout.Left + layout.PlotWidth / 2}\" y=\"18\" text-anchor=\"middle\" font-family=\"{Esc(def.FontFamily)}\" font-size=\"11\" fill=\"#FFFFFF\">{Esc(def.XAxisLabel ?? "Elapsed weeks")}</text>");
        var ticks = (int)Math.Clamp(Math.Ceiling(layout.Range), 1, 12);
        for (var tick = 0; tick <= ticks; tick++)
        {
            var week = layout.Minimum + tick * layout.Range / ticks;
            var x = layout.X(week);
            source.AppendLine($"<line x1=\"{x}\" y1=\"48\" x2=\"{x}\" y2=\"{height - GanttTimelineLayout.Bottom}\" stroke=\"#E2E8F0\" stroke-width=\"1\" />");
            source.AppendLine($"<text x=\"{x}\" y=\"40\" text-anchor=\"middle\" font-family=\"{Esc(def.FontFamily)}\" font-size=\"10\" fill=\"#FFFFFF\">W{week:G3}</text>");
        }
        for (var i = 0; i < layout.Points.Count; i++)
        {
            var point = layout.Points[i];
            var rowTop = layout.RowTops[i];
            var rowHeight = layout.RowHeights[i];
            var center = rowTop + rowHeight / 2;
            var color = layout.Color(i);
            if (i % 2 == 1) source.AppendLine($"<rect x=\"8\" y=\"{rowTop}\" width=\"{width - 16}\" height=\"{rowHeight}\" fill=\"#F8FAFC\" />");
            source.AppendLine($"<g><title>{Esc(point.Label)}</title>");
            for (var line = 0; line < layout.Labels[i].Count; line++)
            {
                var y = center - layout.Labels[i].Count * 7 + 12 + line * 14;
                source.AppendLine($"<text x=\"16\" y=\"{y}\" font-family=\"{Esc(def.FontFamily)}\" font-size=\"11\" fill=\"#0F172A\">{Esc(layout.Labels[i][line])}</text>");
            }
            var start = point.SecondaryValue!.Value;
            var x = layout.X(start);
            var barWidth = layout.BarWidth(point.Value);
            if (point.SeriesName == "milestone")
                source.AppendLine($"<polygon points=\"{x},{center - 9} {x + 9},{center} {x},{center + 9} {x - 9},{center}\" fill=\"{color}\" stroke=\"#92400E\" stroke-width=\"1\" />");
            else
            {
                source.AppendLine($"<rect x=\"{x}\" y=\"{center - 10}\" width=\"{barWidth}\" height=\"20\" fill=\"{color}\" rx=\"3\" />");
                var textX = Math.Min(width - 12, x + barWidth + 76);
                var textY = barWidth >= 90 ? center + 4 : rowTop + rowHeight - 2;
                var textColor = barWidth >= 90 ? "#FFFFFF" : "#475569";
                if (barWidth >= 90) textX = x + barWidth - 4;
                source.AppendLine($"<text x=\"{textX}\" y=\"{textY}\" text-anchor=\"end\" font-family=\"{Esc(def.FontFamily)}\" font-size=\"9\" fill=\"{textColor}\">W{start:G3}-W{start + point.Value:G3}</text>");
            }
            source.AppendLine("</g>");
        }
        source.AppendLine("</svg>");
        return (source.ToString(), width, height);
    }

    private static (string Svg, int Width, int Height) RenderChartSvg(DiagramDefinitionModel def)
    {
        const int width = 760;
        const int height = 420;
        const int left = 72, right = 40, top = 36, bottom = 68;
        var plotW = width - left - right;
        var plotH = height - top - bottom;
        var pts = def.ChartPoints ?? [];
        var maxVal = Math.Max(1.0, pts.Max(p => p.Value));
        string[] palette = ["#2563EB", "#142238", "#0EA5E9", "#16A34A", "#D97706", "#7C3AED"];

        var sb = new StringBuilder();
        sb.AppendLine($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{width}\" height=\"{height}\" viewBox=\"0 0 {width} {height}\">");
        sb.AppendLine($"<rect width=\"{width}\" height=\"{height}\" fill=\"#FFFFFF\" rx=\"8\" />");

        if (def.DiagramType == DiagramType.PieChart)
        {
            var total = Math.Max(0.0001, pts.Sum(p => p.Value));
            double angle = -Math.PI / 2;
            const double cx = 260, cy = 210, r = 140;
            for (var i = 0; i < pts.Count; i++)
            {
                var slice = pts[i].Value / total * 2 * Math.PI;
                var x1 = cx + r * Math.Cos(angle);
                var y1 = cy + r * Math.Sin(angle);
                var x2 = cx + r * Math.Cos(angle + slice);
                var y2 = cy + r * Math.Sin(angle + slice);
                var largeArc = slice > Math.PI ? 1 : 0;
                var color = pts[i].ColorHex ?? palette[i % palette.Length];
                sb.AppendLine(FormattableString.Invariant($"<path d=\"M {cx},{cy} L {x1:F1},{y1:F1} A {r},{r} 0 {largeArc},1 {x2:F1},{y2:F1} Z\" fill=\"{Esc(color)}\" stroke=\"#FFFFFF\" stroke-width=\"2\" />"));
                sb.AppendLine($"<rect x=\"460\" y=\"{70 + i * 28}\" width=\"14\" height=\"14\" fill=\"{Esc(color)}\" rx=\"2\" />");
                sb.AppendLine($"<text x=\"482\" y=\"{82 + i * 28}\" font-family=\"{Esc(def.FontFamily)}\" font-size=\"12\" fill=\"#0F172A\">{Esc(pts[i].Label)} ({pts[i].Value:G4})</text>");
                angle += slice;
            }
        }
        else
        {
            sb.AppendLine($"<line x1=\"{left}\" y1=\"{top}\" x2=\"{left}\" y2=\"{top + plotH}\" stroke=\"#334155\" stroke-width=\"1.5\" />");
            sb.AppendLine($"<line x1=\"{left}\" y1=\"{top + plotH}\" x2=\"{left + plotW}\" y2=\"{top + plotH}\" stroke=\"#334155\" stroke-width=\"1.5\" />");

            var step = plotW / Math.Max(1, pts.Count);
            var linePoints = new List<string>();
            for (var i = 0; i < pts.Count; i++)
            {
                var pt = pts[i];
                var barH = (int)Math.Round(pt.Value / maxVal * (plotH - 20));
                var cx = left + i * step + step / 2;
                var y = top + plotH - barH;
                var color = pt.ColorHex ?? palette[i % palette.Length];

                if (def.DiagramType is DiagramType.BarChart or DiagramType.GanttChart)
                {
                    var bw = Math.Max(20, step - 24);
                    sb.AppendLine($"<rect x=\"{cx - bw / 2}\" y=\"{y}\" width=\"{bw}\" height=\"{barH}\" fill=\"{Esc(color)}\" rx=\"3\" />");
                }
                else
                {
                    linePoints.Add($"{cx},{y}");
                    sb.AppendLine($"<circle cx=\"{cx}\" cy=\"{y}\" r=\"5\" fill=\"{Esc(color)}\" />");
                }
                sb.AppendLine($"<text x=\"{cx}\" y=\"{y - 6}\" text-anchor=\"middle\" font-family=\"{Esc(def.FontFamily)}\" font-size=\"11\" fill=\"#0F172A\">{pt.Value:G4}</text>");
                sb.AppendLine($"<text x=\"{cx}\" y=\"{top + plotH + 20}\" text-anchor=\"middle\" font-family=\"{Esc(def.FontFamily)}\" font-size=\"11\" fill=\"#475569\">{Esc(pt.Label)}</text>");
            }

            if (def.DiagramType == DiagramType.LineChart && linePoints.Count > 1)
            {
                sb.AppendLine($"<polyline fill=\"none\" stroke=\"#2563EB\" stroke-width=\"2.2\" points=\"{string.Join(" ", linePoints)}\" />");
            }
        }

        sb.AppendLine("</svg>");
        return (sb.ToString(), width, height);
    }

    private static bool IsChartType(DiagramType t) =>
        t is DiagramType.BarChart or DiagramType.LineChart or DiagramType.PieChart or DiagramType.ScatterPlot or DiagramType.GanttChart;

    private static string DefaultShapeForType(DiagramType t) => t switch
    {
        DiagramType.UmlUseCase => "oval",
        DiagramType.UmlClass => "class",
        DiagramType.EntityRelationshipDiagram or DiagramType.DatabaseSchema => "entity",
        DiagramType.UmlActivity or DiagramType.UmlState => "rounded",
        DiagramType.DataFlowDiagram => "rounded",
        _ => "rectangle"
    };

    private static (int X1, int Y1, int X2, int Y2) ComputeSvgBorderClippedEdge(
        (int X, int Y, int W, int H) a,
        (int X, int Y, int W, int H) b)
    {
        double ax = a.X + a.W / 2.0, ay = a.Y + a.H / 2.0;
        double bx = b.X + b.W / 2.0, by = b.Y + b.H / 2.0;
        double dx = bx - ax, dy = by - ay;
        if (Math.Abs(dx) < 0.001 && Math.Abs(dy) < 0.001)
            return ((int)ax, (int)ay, (int)bx, (int)by);

        static (double X, double Y) ClipToRect(double cx, double cy, double hw, double hh, double vx, double vy)
        {
            var tx = Math.Abs(vx) > 0.001 ? hw / Math.Abs(vx) : double.PositiveInfinity;
            var ty = Math.Abs(vy) > 0.001 ? hh / Math.Abs(vy) : double.PositiveInfinity;
            var t = Math.Min(tx, ty);
            return (cx + vx * t, cy + vy * t);
        }

        var (sx, sy) = ClipToRect(ax, ay, a.W / 2.0 + 2, a.H / 2.0 + 2, dx, dy);
        var (ex, ey) = ClipToRect(bx, by, b.W / 2.0 + 3, b.H / 2.0 + 3, -dx, -dy);
        return ((int)Math.Round(sx), (int)Math.Round(sy), (int)Math.Round(ex), (int)Math.Round(ey));
    }

    private static string Esc(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);
}
