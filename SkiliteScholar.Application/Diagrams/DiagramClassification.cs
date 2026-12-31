using System.Text.RegularExpressions;
using SkiliteScholar.Domain.Diagrams;

namespace SkiliteScholar.Application.Diagrams;

public sealed record DiagramClassificationSuggestion(DiagramType? Type, string Reason, bool RequiresReview = true);

/// <summary>Deterministic suggestions use actual source syntax first. A researcher-approved type
/// remains authoritative; an ambiguous connected-box visual is never assumed to be architecture.</summary>
public static class DiagramClassification
{
    public static DiagramClassificationSuggestion Suggest(string? source, string? titleOrInstructions,
        DiagramType? approvedType = null)
    {
        if (approvedType.HasValue) return new(approvedType, "Researcher-approved classification retained.", false);
        var header = (source ?? "").Split('\n').Select(l => l.Trim())
            .FirstOrDefault(l => l.Length > 0 && !l.StartsWith("%%", StringComparison.Ordinal)) ?? "";
        foreach (var (prefix, type) in new (string, DiagramType)[]
        {
            ("classDiagram", DiagramType.UmlClass), ("sequenceDiagram", DiagramType.UmlSequence),
            ("stateDiagram", DiagramType.UmlState), ("erDiagram", DiagramType.EntityRelationshipDiagram),
            ("gantt", DiagramType.GanttChart)
        })
            if (header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return new(type, "Recognised editable source notation.");
        var text = Regex.Replace(titleOrInstructions ?? "", "[_-]+", " ").ToLowerInvariant();
        var matches = new List<DiagramType>();
        foreach (var (phrase, type) in new (string, DiagramType)[]
        {
            ("conceptual framework", DiagramType.ConceptualFramework), ("theoretical framework", DiagramType.TheoreticalFramework),
            ("class diagram", DiagramType.UmlClass), ("sequence diagram", DiagramType.UmlSequence),
            ("activity diagram", DiagramType.UmlActivity), ("state transition", DiagramType.UmlState),
            ("state machine", DiagramType.UmlState), ("state diagram", DiagramType.UmlState),
            ("use case", DiagramType.UmlUseCase), ("entity relationship", DiagramType.EntityRelationshipDiagram),
            ("erd", DiagramType.EntityRelationshipDiagram), ("data flow", DiagramType.DataFlowDiagram),
            ("methodology flowchart", DiagramType.ResearchMethodologyFlowchart),
            ("research process", DiagramType.ResearchProcessDiagram), ("database schema", DiagramType.DatabaseSchema),
            ("system architecture", DiagramType.SystemArchitecture), ("component diagram", DiagramType.UmlComponent),
            ("deployment diagram", DiagramType.UmlDeployment), ("organisational", DiagramType.OrganisationalChart)
        })
            if (Regex.IsMatch(text, @"\b" + Regex.Escape(phrase) + @"\b", RegexOptions.CultureInvariant)) matches.Add(type);
        var unique = matches.Distinct().ToArray();
        if (unique.Length == 1) return new(unique[0], "Suggested from researcher-provided description; confirm the visual type.");
        if (unique.Length > 1) return new(null, "Several diagram types are mentioned. Select the intended type.");
        if (header.StartsWith("flowchart", StringComparison.OrdinalIgnoreCase) || header.StartsWith("graph ", StringComparison.OrdinalIgnoreCase))
            return new(DiagramType.Flowchart, "Flowchart source; purpose-specific classification requires researcher review.");
        return new(null, "No reliable type is established. Select an appropriate academic visual classification.");
    }
}
