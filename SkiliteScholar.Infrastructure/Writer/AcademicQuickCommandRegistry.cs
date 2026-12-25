using System.Text;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Writer;

namespace SkiliteScholar.Infrastructure.Writer;

/// <summary>
/// Registry of contextual academic quick commands for the Research Writer AI Draft Assistant.
/// Only advertises commands backed by functioning executors (/cite, /table, /matrix, /summary, /objectives, /requirements),
/// while keeping Phase 8 diagram extension points registered as unavailable until Phase 8 is implemented.
/// </summary>
public sealed class AcademicQuickCommandRegistry : IAcademicQuickCommandRegistry
{
    private readonly Dictionary<string, IAcademicQuickCommandExecutor> _executors;
    private readonly IReadOnlyList<AcademicQuickCommandDescriptor> _allDescriptors;

    public AcademicQuickCommandRegistry(IEnumerable<IAcademicQuickCommandExecutor>? externalExecutors = null)
    {
        var builtIns = new IAcademicQuickCommandExecutor[]
        {
            new SimpleQuickCommandExecutor(
                "/cite", "Cite Evidence", "Retrieve and reference verified supporting evidence for this section.", "Evidence",
                (_, ctx) =>
                    "QUICK COMMAND /cite: Synthesize the key supporting evidence from the retrieved academic sources below. " +
                    "Cite EVERY claim strictly using the authorized [E#] evidence identifiers provided in context. " +
                    "Do NOT invent authors, publication years, DOIs, page numbers, or references. Explicitly state where evidence is missing."),

            new SimpleQuickCommandExecutor(
                "/image", "Explain Visual Evidence", "Analyze and explain uploaded diagrams, schemas, or screenshots in academic prose.", "Visuals",
                (_, _) =>
                    "QUICK COMMAND /image: Provide a clear, rigorous academic explanation of the attached visual evidence ([IMG-#]). " +
                    "Describe ONLY visible entities, attributes, keys, relationships, components, or interface elements. Do not invent unseen details."),

            new SimpleQuickCommandExecutor(
                "/figure", "Figure Caption & Explanation", "Generate a formal numbered figure caption, attribution, and academic narrative for uploaded images.", "Visuals",
                (_, _) =>
                    "QUICK COMMAND /figure: Draft an academic figure caption, appropriate source attribution, and narrative discussion referencing the attached image(s) " +
                    "as numbered academic figures aligned with the current section."),

            new SimpleQuickCommandExecutor(
                "/interface", "Explain Interface Screenshot", "Describe visible UI elements, user workflows, and design choices in an attached screenshot or prototype.", "Visuals",
                (_, _) =>
                    "QUICK COMMAND /interface: Explain the visible interface layout, controls, and user workflow shown in the attached interface image. " +
                    "Explicitly respect whether the image is a prototype or an implemented screen and never claim unseen backend behavior."),

            new SimpleQuickCommandExecutor(
                "/table", "Structured Table", "Generate a formatted academic Markdown table from real or clearly labelled conceptual data.", "Structure",
                (_, _) =>
                    "QUICK COMMAND /table: Produce a well-structured academic Markdown pipe table (| Header 1 | Header 2 | ... |) with a concise introductory sentence and caption. " +
                    "Populate cells strictly from real workspace evidence/sources; where illustrative structure is needed, clearly label entries as [Conceptual] or [To Be Measured]."),

            new SimpleQuickCommandExecutor(
                "/matrix", "Comparison Matrix", "Generate a comparative literature or system analysis matrix across approaches.", "Analysis",
                (_, _) =>
                    "QUICK COMMAND /matrix: Produce a comparative Markdown pipe table comparing relevant existing systems, methods, or studies from the retrieved sources across clear technical criteria (e.g., Approach, Strengths, Limitations, Relevance to This Study). " +
                    "Cite authorized [E#] evidence IDs for every source-backed row and never fabricate study metrics."),

            new SimpleQuickCommandExecutor(
                "/summary", "Summarize Research", "Summarize available academic sources and project context for this section.", "Synthesis",
                (_, _) =>
                    "QUICK COMMAND /summary: Provide a coherent, concise academic synthesis summarizing the relevant project context, key findings from the retrieved academic sources, and open research gaps. " +
                    "Preserve authorized [E#] citation identifiers and highlight any missing evidence."),

            new SimpleQuickCommandExecutor(
                "/objectives", "Organize Objectives", "Structure specific, measurable software development research objectives.", "Planning",
                (_, ctx) =>
                {
                    var sb = new StringBuilder("QUICK COMMAND /objectives: Organize clear, numbered, measurable software development research objectives aligned with the workspace Research Starter.");
                    if (ctx.Context.StarterContext?.Objectives is { Count: > 0 } objs)
                    {
                        sb.Append(" Ground directly in these recorded objectives without distorting their intent: ");
                        sb.Append(string.Join("; ", objs.Select(o => o.Statement)));
                    }
                    return sb.ToString();
                }),

            new SimpleQuickCommandExecutor(
                "/requirements", "Organize Requirements", "Structure functional and non-functional software engineering requirements.", "Software Engineering",
                (_, _) =>
                    "QUICK COMMAND /requirements: Organize Functional Requirements (grouped by subsystem/user role with stable IDs such as FR-01) and Non-Functional Requirements (security, performance, usability, reliability, maintainability with IDs such as NFR-01) grounded in the workspace Research Starter and project evidence. Clearly mark any unverified operational metrics as [To Be Validated]."),

            // Phase 8: Functioning Diagram & Chart Quick Commands
            new SimpleQuickCommandExecutor(
                "/diagram", "Generate Diagram", "Generate a structured academic or software diagram and prepare it for direct report insertion.", "Diagrams",
                (_, _) => "QUICK COMMAND /diagram: Generate a clear, validated software engineering or academic diagram aligned with the active workspace and target section."),
            new SimpleQuickCommandExecutor(
                "/flowchart", "Flowchart", "Generate a directional process or methodology flowchart.", "Diagrams",
                (_, _) => "QUICK COMMAND /flowchart: Generate a structured flowchart with clear start/end nodes, process steps, and decision branches."),
            new SimpleQuickCommandExecutor(
                "/architecture", "System Architecture", "Generate a layered software system architecture diagram.", "Diagrams",
                (_, _) => "QUICK COMMAND /architecture: Generate a layered system architecture diagram reflecting actual workspace components, interfaces, and boundaries."),
            new SimpleQuickCommandExecutor(
                "/uml", "UML Diagram", "Generate a valid UML Class, Component, Deployment, or State diagram.", "Diagrams",
                (_, _) => "QUICK COMMAND /uml: Generate an authentic UML diagram (with proper stereotypes, compartments, and relationships — never a generic flowchart)."),
            new SimpleQuickCommandExecutor(
                "/erd", "Entity-Relationship Diagram", "Generate a relational ERD / database schema diagram with keys and cardinalities.", "Diagrams",
                (_, _) => "QUICK COMMAND /erd: Generate an Entity-Relationship Diagram with PK/FK attributes and explicit cardinality relationships."),
            new SimpleQuickCommandExecutor(
                "/chart", "Data Chart", "Generate a quantitative chart strictly from provided numerical data.", "Diagrams",
                (_, _) => "QUICK COMMAND /chart: Generate a quantitative Bar, Line, Pie, or Scatter chart using ONLY real provided workspace data — never fabricate measurements."),
            new SimpleQuickCommandExecutor(
                "/usecase", "UML Use Case Diagram", "Generate a UML Use Case diagram with actors, system boundary, and use cases.", "Diagrams",
                (_, _) => "QUICK COMMAND /usecase: Generate a UML Use Case diagram with stick-figure actors, elliptical use cases, and <<include>>/<<extend>> links."),
            new SimpleQuickCommandExecutor(
                "/sequence", "UML Sequence Diagram", "Generate a UML Sequence diagram with lifelines and numbered interaction messages.", "Diagrams",
                (_, _) => "QUICK COMMAND /sequence: Generate a UML Sequence diagram with clear participant lifelines and numbered sequential messages."),
            new SimpleQuickCommandExecutor(
                "/activity", "UML Activity Diagram", "Generate a UML Activity diagram modeling workflow control flows and decisions.", "Diagrams",
                (_, _) => "QUICK COMMAND /activity: Generate a UML Activity diagram with clear activity states, decision nodes, and directional flows."),
            new SimpleQuickCommandExecutor(
                "/dfd", "Data Flow Diagram (DFD)", "Generate a Context or Level-1 Data Flow Diagram with external entities, processes, and data stores.", "Diagrams",
                (_, _) => "QUICK COMMAND /dfd: Generate a Data Flow Diagram distinguishing external entities, numbered processes, open data stores, and labelled data flows."),

            // Phase 8A: Literature Review Matrix, Comparative Analysis & Evidence-Grounded Synthesis Quick Commands
            new SimpleQuickCommandExecutor(
                "/literature", "Literature Synthesis", "Synthesize selected studies from the workspace Literature Review Matrix with verified citations.", "Literature",
                (_, _) => "QUICK COMMAND /literature: Synthesize the workspace's reviewed academic literature thematically across aims, methodologies, findings, and limitations. Cite ONLY authorized [E#] evidence identifiers and never fabricate findings or metrics."),
            new SimpleQuickCommandExecutor(
                "/compare", "Comparative System Analysis", "Compare existing software systems across technical criteria, strengths, and limitations.", "Literature",
                (_, _) => "QUICK COMMAND /compare: Produce a structured comparative analysis of existing software systems from the workspace matrix across architecture, technologies, authentication, security, usability, and limitations. Clearly distinguish verified system features from researcher observations."),
            new SimpleQuickCommandExecutor(
                "/relatedworks", "Related Works Overview", "Draft an evidence-grounded Related Works narrative connecting prior studies to the project.", "Literature",
                (_, _) => "QUICK COMMAND /relatedworks: Draft a cohesive Related Works section organizing prior academic works by theme/approach rather than isolated paper summaries, highlighting how each informs the current software development project."),
            new SimpleQuickCommandExecutor(
                "/researchgap", "Research Gap Discussion", "Articulate evidence-backed research gaps and align them with the project's objectives.", "Literature",
                (_, _) => "QUICK COMMAND /researchgap: Discuss the concrete technological, methodological, functional, or security research gaps evidenced by the reviewed literature and explain how the proposed software system addresses them."),
            new SimpleQuickCommandExecutor(
                "/synthesis", "Thematic Synthesis", "Synthesize agreements, conflicts, and common limitations across multiple academic sources.", "Literature",
                (_, _) => "QUICK COMMAND /synthesis: Critically synthesize findings across the retrieved studies, identifying consensus, conflicting evidence, and recurring limitations using natural academic prose and verified [E#] citations.")
        };

        _executors = new Dictionary<string, IAcademicQuickCommandExecutor>(StringComparer.OrdinalIgnoreCase);
        foreach (var ex in builtIns) _executors[ex.Command] = ex;
        if (externalExecutors is not null)
        {
            foreach (var ex in externalExecutors) _executors[ex.Command] = ex;
        }

        _allDescriptors = _executors.Values.Select(e => e.Descriptor).ToList();
    }

    public IReadOnlyList<AcademicQuickCommandDescriptor> GetAvailableCommands() =>
        _allDescriptors.Where(d => d.IsAvailable).ToList();

    public IReadOnlyList<AcademicQuickCommandDescriptor> GetAllRegisteredCommands() => _allDescriptors;

    public IAcademicQuickCommandExecutor? ResolveExecutor(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        return _executors.TryGetValue(command.Trim(), out var executor) ? executor : null;
    }

    private sealed class SimpleQuickCommandExecutor(
        string command,
        string label,
        string description,
        string category,
        Func<SectionAiDraftRequest, ResearchContextSnapshot, string> directiveBuilder) : IAcademicQuickCommandExecutor
    {
        public string Command => command;
        public AcademicQuickCommandDescriptor Descriptor { get; } = new(command, label, description, category, IsAvailable: true);
        public string BuildCommandDirective(SectionAiDraftRequest request, ResearchContextSnapshot context) =>
            directiveBuilder(request, context);
    }
}
