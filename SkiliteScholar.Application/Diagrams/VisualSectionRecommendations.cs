using System.Text.RegularExpressions;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Diagrams;

namespace SkiliteScholar.Application.Diagrams;

/// <summary>Reviewable suggestions against actual canonical headings. Chapter numbers and a
/// software discipline are never assumed; a tie or absent purpose match leaves selection to the researcher.</summary>
public static class VisualSectionRecommendations
{
    public static ResearchDocumentSectionSummaryDto? Suggest(IReadOnlyList<ResearchDocumentSectionSummaryDto> sections,
        DiagramType type, string? title, VisualEvidenceStatus status = VisualEvidenceStatus.ProposedDesign)
    {
        string[] terms = type switch
        {
            DiagramType.ConceptualFramework => ["conceptual framework", "conceptual model"],
            DiagramType.TheoreticalFramework => ["theoretical framework", "theoretical model"],
            DiagramType.EntityRelationshipDiagram or DiagramType.DatabaseSchema => ["database design", "data model", "schema", "entity relationship"],
            DiagramType.UmlClass => ["class diagram", "class design", "system design"],
            DiagramType.UmlSequence => ["sequence", "interaction design", "system design"],
            DiagramType.UmlUseCase => ["use case", "requirements", "system analysis"],
            DiagramType.UmlState => ["state transition", "state machine", "behaviour", "behavior"],
            DiagramType.ResearchMethodologyFlowchart or DiagramType.ResearchProcessDiagram => ["methodology", "research design", "research process", "methods"],
            DiagramType.StudyAreaMap => ["study area", "study site", "study setting"],
            DiagramType.ApplicationScreenshot or DiagramType.InterfacePrototype => status == VisualEvidenceStatus.ImplementedSystem
                ? ["implementation", "results", "interface"] : ["prototype", "interface design", "proposed design"],
            DiagramType.SystemArchitecture => ["system architecture", "architectural design"],
            DiagramType.Flowchart or DiagramType.UmlActivity or DiagramType.DataFlowDiagram => ["process", "workflow", "activity", "data flow"],
            _ => []
        };
        var words = Regex.Matches(title?.ToLowerInvariant() ?? "", @"\b[a-z]{4,}\b").Select(m => m.Value).Distinct().ToArray();
        var ranked = sections.Where(s => !s.IsArchivedByTemplateSync).Select(s =>
        {
            var heading = s.Title.ToLowerInvariant();
            var score = terms.Sum(term => heading.Contains(term, StringComparison.Ordinal) ? 20 : 0)
                + words.Count(word => heading.Contains(word, StringComparison.Ordinal)) * 2;
            return (Section: s, Score: score);
        }).Where(x => x.Score > 0).OrderByDescending(x => x.Score).ToArray();
        return ranked.Length == 0 || ranked.Length > 1 && ranked[0].Score == ranked[1].Score ? null : ranked[0].Section;
    }
}
