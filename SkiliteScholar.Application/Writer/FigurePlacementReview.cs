using System.Text.RegularExpressions;

namespace SkiliteScholar.Application.Writer;

public sealed record ReviewedFigurePlacement(StructuredSectionContent Content,
    IReadOnlyList<ProposedFigureInsertionDto> Proposals, IReadOnlyList<string> Warnings);

/// <summary>Only request-local asset identities can become placement proposals. Markers are review
/// metadata, never image URLs, source bytes, final numbering or automatically accepted figures.</summary>
public static partial class FigurePlacementReview
{
    [GeneratedRegex(@"^\[\[FIG:(?<id>[A-Za-z0-9_-]+)(?:\|(?<caption>[^\]\r\n]{1,250}))?\]\]$")]
    private static partial Regex Marker();
    [GeneratedRegex(@"(?m)^\s*\[\[FIG:[^\r\n]*\]\]\s*$")]
    private static partial Regex MarkerLine();
    public static string RemoveMarkerLines(string text) => MarkerLine().Replace(text, "").Trim();

    public static ReviewedFigurePlacement Extract(StructuredSectionContent content, IReadOnlyList<ProposedFigureInsertionDto> proposals)
    {
        var known = proposals.ToDictionary(p => p.AttachmentId, StringComparer.Ordinal);
        var blocks = new List<StructuredBlock>(); var warnings = new List<string>();
        foreach (var block in content.Blocks)
        {
            var text = block.Runs is null ? "" : string.Concat(block.Runs.Select(r => r.Text)).Trim();
            var marker = Marker().Match(text);
            if (!marker.Success) { blocks.Add(block); continue; }
            var id = marker.Groups["id"].Value;
            if (known.TryGetValue(id, out var proposal))
            {
                known[id] = proposal with { ProposedBlockIndex = blocks.Count,
                    ProposedCaption = marker.Groups["caption"].Success ? AcademicFigureCaption.SuggestFromTitle(marker.Groups["caption"].Value) : proposal.ProposedCaption };
            }
            else warnings.Add("An unrecognised visual placement identity was omitted. Only explicitly attached assets may be inserted.");
        }
        return new(new(content.Version, blocks), proposals.Select(p => known[p.AttachmentId]).ToArray(), warnings);
    }
}
