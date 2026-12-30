using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Application.ResearchStarter;

/// <summary>Conservative, offline academic-section recognition. Extraction creates review candidates, never authority.</summary>
public static class ResearchComponentRecognition
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
    public static string Normalize(string text) => Regex.Replace(StripNumber(text).ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ").Trim();
    public static string StripNumber(string text) => Regex.Replace(text.Trim(), @"^(?:\d+(?:\.\d+)*[.)]?|[a-z][.)]|[-*•])\s+", "", RegexOptions.IgnoreCase).Trim();

    public static ResearchComponentScope Identify(SectionClassification classification, string title)
    {
        // Another author's objectives in literature/results are not this workspace's research design.
        if (classification is SectionClassification.LiteratureReview or SectionClassification.References or SectionClassification.Results or SectionClassification.Appendix)
            return ResearchComponentScope.Unconfirmed;
        var label = Normalize(title);
        var scope = ResearchComponentScope.Unconfirmed;
        if (Regex.IsMatch(label, @"\b(aim|aims|general objective|purpose of (?:the )?(?:research|study))\b")) scope |= ResearchComponentScope.Aim;
        if (Regex.IsMatch(label, @"\b(objectives|specific objective)\b")) scope |= ResearchComponentScope.Objectives;
        if (Regex.IsMatch(label, @"\b(research questions|study questions|questions guiding the study|questions)\b")) scope |= ResearchComponentScope.Questions;
        if (classification == SectionClassification.Custom)
        {
            // A custom section mentioning objectives in a long discussion title needs explicit confirmation.
            if (label.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 9) return ResearchComponentScope.Unconfirmed;
            return scope;
        }
        return scope != ResearchComponentScope.Unconfirmed ? scope : classification switch
        {
            SectionClassification.ResearchAim => ResearchComponentScope.Aim,
            SectionClassification.ResearchObjectives => ResearchComponentScope.Objectives,
            SectionClassification.ResearchQuestions => ResearchComponentScope.Questions,
            _ => ResearchComponentScope.Unconfirmed
        };
    }

    public static bool Allows(ResearchComponentScope scope, AlignmentComponentKind kind) => kind switch
    {
        AlignmentComponentKind.Aim => scope.HasFlag(ResearchComponentScope.Aim),
        AlignmentComponentKind.Objective => scope.HasFlag(ResearchComponentScope.Objectives),
        AlignmentComponentKind.Question => scope.HasFlag(ResearchComponentScope.Questions), _ => false
    };

    public static IReadOnlyList<ResearchComponentProposal> Extract(string text, ResearchComponentScope scope)
    {
        if (text.Length > 200_000) throw new ArgumentException("Narrow this review to the relevant research section.");
        if (scope == ResearchComponentScope.Unconfirmed) return [];
        var result = new List<ResearchComponentProposal>();
        var current = scope is ResearchComponentScope.Aim or ResearchComponentScope.Objectives or ResearchComponentScope.Questions ? scope : ResearchComponentScope.Unconfirmed;
        foreach (var raw in text.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim().Trim('#').Trim(); if (line.Length == 0) continue;
            var heading = Normalize(line.TrimEnd(':'));
            if (Regex.IsMatch(heading, @"^(?:(?:research|study|specific|general) )?(?:aims?|objectives?|questions?)(?: of (?:the )?study)?$|^questions guiding the study$|^purpose of (?:the )?(?:research|study)$")
                && !Regex.IsMatch(raw, @"^\s*(?:\d+[.)]|[-*•])\s+"))
            {
                var found = Identify(SectionClassification.Custom, heading);
                if (found != ResearchComponentScope.Unconfirmed && found != ResearchComponentScope.Combined && (scope & found) == found)
                { current = found; continue; }
            }
            if (current == ResearchComponentScope.Unconfirmed) continue; // Combined prose without reliable subheadings is ambiguous.
            var wording = StripNumber(line);
            var kind = current switch { ResearchComponentScope.Aim => AlignmentComponentKind.Aim, ResearchComponentScope.Questions => AlignmentComponentKind.Question, _ => AlignmentComponentKind.Objective };
            var listed = Regex.IsMatch(raw, @"^\s*(?:\d+(?:\.\d+)*[.)]?|[a-z][.)]|[-*•])\s+", RegexOptions.IgnoreCase);
            var reliableParagraph = kind == AlignmentComponentKind.Aim || kind == AlignmentComponentKind.Objective && wording.StartsWith("To ", StringComparison.OrdinalIgnoreCase)
                || kind == AlignmentComponentKind.Question && wording.EndsWith('?');
            if (!listed && !reliableParagraph) continue;
            if (wording.Length < 8 || wording.Length > (kind == AlignmentComponentKind.Aim ? 2000 : 500))
                throw new ArgumentException("A proposed component is empty, too short or too long. Edit it before synchronization; wording was not truncated.");
            result.Add(new(kind, wording, Rationale: "Deterministic manuscript extraction; confirm this study's intended research component."));
            if (result.Count > 100) throw new ArgumentException("Review at most 100 research components at a time.");
        }
        return result;
    }

    public static string GenerationDirective(ResearchComponentScope scope) =>
        "For this research-component section return ONE JSON object with manuscript (academic text) and components (array). " +
        "Each component: kind (Aim, Objective or Question), text, existingId (authorized GUID for an explicit revision, otherwise null), " +
        "relatedObjectiveIds (approved objective GUIDs for questions), originatingQuestionId (approved question GUID for inverse objective proposals), rationale. " +
        $"Allowed scope: {scope}. Use only supplied authorized identities; never fabricate identities or research relationships. " +
        "Reuse approved wording unless explicitly proposing a reviewed revision or addition. Questions must reflect the supplied approved objectives; unequal counts and many-to-many links are allowed. " +
        "Do not copy questionnaire items or derive objectives from respondent outcomes. These are suggestions, not approved design, completed activities or achieved objectives. " +
        "Do not include commentary outside the JSON. If JSON is unavailable, use clear numbered research components under explicit Aim/Objectives/Research Questions headings.";

    public static (string Manuscript, IReadOnlyList<ResearchComponentProposal>? Components) ReadGeneration(string content)
    {
        var value = content.Trim();
        if (value.StartsWith("```", StringComparison.Ordinal))
        {
            var first = value.IndexOf('\n'); var end = value.LastIndexOf("```", StringComparison.Ordinal);
            if (first >= 0 && end > first) value = value[(first + 1)..end].Trim();
        }
        if (!value.StartsWith('{')) return (content, null);
        try
        {
            using var document = JsonDocument.Parse(value);
            var manuscript = document.RootElement.GetProperty("manuscript").GetString();
            var components = document.RootElement.GetProperty("components").Deserialize<ResearchComponentProposal[]>(Json);
            if (string.IsNullOrWhiteSpace(manuscript) || components is null || components.Length > 100) throw new JsonException();
            return (manuscript, components);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        { throw new InvalidOperationException("The provider returned malformed research components. The response cannot be approved; retry or review a manual draft."); }
    }
}
