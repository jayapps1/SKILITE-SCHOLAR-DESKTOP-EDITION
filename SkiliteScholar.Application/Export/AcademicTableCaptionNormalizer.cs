using System.Text.RegularExpressions;
using SkiliteScholar.Application.Writer;

namespace SkiliteScholar.Application.Export;

/// <summary>Consolidates explicit adjacent caption metadata in a compilation copy; never edits stored prose.</summary>
public static class AcademicTableCaptionNormalizer
{
    private static readonly Regex NumberPrefix = new(@"^\s*Table\s+\d+(?:\.\d+)*(?:\s*[:\-]\s*|\.\s+|\s+)", RegexOptions.IgnoreCase);

    public static string NormalizeTitle(string? caption) => NumberPrefix.Replace(caption ?? string.Empty, string.Empty).Trim();

    public static List<StructuredBlock> Normalize(IReadOnlyList<StructuredBlock> blocks)
    {
        var result = new List<StructuredBlock>();
        foreach (var block in blocks)
        {
            if (block.BlockType != "table") { result.Add(block); continue; }
            var caption = block.TableCaption;
            if (!string.IsNullOrWhiteSpace(caption))
            {
                caption = NumberPrefix.Replace(caption, string.Empty).Trim();
                if (result.LastOrDefault() is { BlockType: "paragraph", Runs: { Count: > 0 } } previous
                    && previous.Runs.All(r => !r.CitationAnchorId.HasValue))
                {
                    var text = string.Concat(previous.Runs.Select(r => r.Text)).Trim();
                    if (NumberPrefix.IsMatch(text) && string.Equals(NumberPrefix.Replace(text, string.Empty).Trim(), caption, StringComparison.OrdinalIgnoreCase))
                        result.RemoveAt(result.Count - 1);
                }
            }
            else if (result.LastOrDefault() is { BlockType: "paragraph", Runs: { Count: > 0 } } proposed
                     && proposed.Runs.All(r => !r.CitationAnchorId.HasValue))
            {
                var text = string.Concat(proposed.Runs.Select(r => r.Text)).Trim();
                // Without explicit matching metadata, keep ambiguous prose for researcher review.
                if (Regex.IsMatch(text, @"^\s*Table\s+\d+(?:\.\d+)*\s*:\s*", RegexOptions.IgnoreCase) && proposed.Runs.All(r => r.Bold))
                {
                    caption = NumberPrefix.Replace(text, string.Empty).Trim();
                    result.RemoveAt(result.Count - 1);
                }
            }
            result.Add(block with { TableCaption = caption });
        }
        return result;
    }
}
