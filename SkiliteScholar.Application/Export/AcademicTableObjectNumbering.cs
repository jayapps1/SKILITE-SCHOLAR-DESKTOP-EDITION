using System.Text.RegularExpressions;
using SkiliteScholar.Application.Literature;
using SkiliteScholar.Application.Writer;

namespace SkiliteScholar.Application.Export;

public sealed record AcademicTableIdentity(Guid Id, string Caption, IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows);
public sealed record AcademicTableNumberingSection(Guid Id, Guid? ParentId, string DisplayNumber, IReadOnlyList<Guid> TableIds);

/// <summary>Shared current-manuscript table identity binding and numbering policy.</summary>
public static class AcademicTableObjectNumbering
{
    public static List<StructuredBlock> BindIdentities(IReadOnlyList<StructuredBlock> original, IReadOnlyList<AcademicTableIdentity> registered)
    {
        var blocks = AcademicTableCaptionNormalizer.Normalize(original);
        for (var i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            if (block.BlockType != "table" || block.TableAnchorId.HasValue || block.TableRows is not { Count: > 0 }
                || string.IsNullOrWhiteSpace(block.TableCaption)) continue;
            var matches = registered.Where(table => AcademicTableCaptionNormalizer.NormalizeTitle(table.Caption) == block.TableCaption
                && table.Headers.SequenceEqual(block.TableRows[0].VisibleCells)
                && table.Rows.Count == block.TableRows.Count - 1
                && table.Rows.Select((row, index) => row.SequenceEqual(block.TableRows[index + 1].VisibleCells)).All(equal => equal)).ToArray();
            if (matches.Length == 1) blocks[i] = block with { TableAnchorId = matches[0].Id };
        }
        return StructuredContentTraversal.EnsureTableIdentities(new(1, blocks)).Blocks.ToList();
    }

    public static IReadOnlyDictionary<Guid, string> Assign(IReadOnlyList<AcademicTableNumberingSection> sections, TableNumberingMode mode)
    {
        var byId = sections.ToDictionary(s => s.Id);
        var chapterCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var labels = new Dictionary<Guid, string>();
        var continuous = 0;
        foreach (var section in sections)
        {
            var root = section;
            var visited = new HashSet<Guid>();
            while (root.ParentId is Guid parent && byId.TryGetValue(parent, out var ancestor) && visited.Add(parent)) root = ancestor;
            var chapter = Regex.Match(root.DisplayNumber, @"^\d+|^[A-Za-z](?=\.|$)").Value;
            foreach (var tableId in section.TableIds)
            {
                if (labels.ContainsKey(tableId)) continue;
                continuous++;
                if (mode == TableNumberingMode.ChapterBased && chapter.Length > 0)
                {
                    var next = chapterCounts.GetValueOrDefault(chapter) + 1;
                    chapterCounts[chapter] = next;
                    labels[tableId] = $"Table {chapter}.{next}";
                }
                else labels[tableId] = $"Table {continuous}";
            }
        }
        return labels;
    }
}
