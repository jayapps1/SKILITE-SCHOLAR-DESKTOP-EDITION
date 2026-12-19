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
                    "QUICK COMMAND /requirements: Organize Functional Requirements (grouped by subsystem/user role with stable IDs such as FR-01) and Non-Functional Requirements (security, performance, usability, reliability, maintainability with IDs such as NFR-01) grounded in the workspace Research Starter and project evidence. Clearly mark any unverified operational metrics as [To Be Validated].")
        };

        _executors = new Dictionary<string, IAcademicQuickCommandExecutor>(StringComparer.OrdinalIgnoreCase);
        foreach (var ex in builtIns) _executors[ex.Command] = ex;
        if (externalExecutors is not null)
        {
            foreach (var ex in externalExecutors) _executors[ex.Command] = ex;
        }

        // Prepared extension points for Phase 8 (Diagram Studio). Not advertised until an executor is registered.
        var phase8Planned = new[]
        {
            new AcademicQuickCommandDescriptor("/diagram", "Diagram", "Generate a structured software diagram.", "Diagrams", false, "Requires Diagram Studio (Phase 8)."),
            new AcademicQuickCommandDescriptor("/flowchart", "Flowchart", "Generate a process or algorithm flowchart.", "Diagrams", false, "Requires Diagram Studio (Phase 8)."),
            new AcademicQuickCommandDescriptor("/architecture", "Architecture Diagram", "Generate a system architecture diagram.", "Diagrams", false, "Requires Diagram Studio (Phase 8)."),
            new AcademicQuickCommandDescriptor("/uml", "UML Diagram", "Generate a UML class, sequence, or use-case diagram.", "Diagrams", false, "Requires Diagram Studio (Phase 8)."),
            new AcademicQuickCommandDescriptor("/erd", "Entity-Relationship Diagram", "Generate a database ERD.", "Diagrams", false, "Requires Diagram Studio (Phase 8)."),
            new AcademicQuickCommandDescriptor("/chart", "Research Chart", "Generate a data visualization chart.", "Diagrams", false, "Requires Diagram Studio (Phase 8).")
        };

        var all = new List<AcademicQuickCommandDescriptor>(_executors.Values.Select(e => e.Descriptor));
        foreach (var planned in phase8Planned)
        {
            if (!_executors.ContainsKey(planned.Command))
            {
                all.Add(planned);
            }
        }
        _allDescriptors = all;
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
