namespace SkiliteScholar.Application.Writer;

/// <summary>Preserves canonical image occurrences during a prose-only replacement. Rewriting text
/// does not authorize the model to remove, replace or duplicate approved visual evidence.</summary>
public static class VisualFigurePreservation
{
    public static IReadOnlyList<StructuredBlock> PreserveForProseReplacement(
        IReadOnlyList<StructuredBlock> original, IReadOnlyList<StructuredBlock> replacement)
    {
        var figures = original.Select((block, index) => (block, index)).Where(x => x.block.Image is not null).ToArray();
        var required = StructuredContentTraversal.EnumerateRuns(original).Where(r => r.FigureAnchorId.HasValue || r.TableAnchorId.HasValue).ToArray();
        var replacementRuns = StructuredContentTraversal.EnumerateRuns(replacement).ToArray();
        _ = RestoreReferenceIdentities(required, replacementRuns); // Validate all required occurrences before mapping individual segments.
        // Restore per original run segment so prose/list/table structure is kept intact.
        IReadOnlyList<StructuredInlineRun> Map(IReadOnlyList<StructuredInlineRun> runs)
        {
            var result = new List<StructuredInlineRun>();
            foreach (var run in runs)
            {
                result.AddRange(RestoreReferenceIdentities(required, [run], requireAll: false));
            }
            return result;
        }
        var canonical = replacement.Select(block => block with
        {
            Runs = block.Runs is null ? null : Map(block.Runs),
            ListItems = block.ListItems?.Select(Map).ToArray(),
            TableRows = block.TableRows?.Select(row => row with
                { RichCells = Enumerable.Range(0, row.Cells.Count).Select(i => Map(row.GetCellRuns(i))).ToArray() }).ToArray()
        });
        if (figures.Length == 0) return canonical.ToArray();
        var result = canonical.Where(b => b.Image is null).ToList();
        foreach (var (block, index) in figures) result.Insert(Math.Min(index, result.Count), block);
        return result;
    }

    /// <summary>Only an unambiguous retained label can regain its canonical occurrence identity.
    /// Missing or duplicated references require explicit review instead of silent reference loss.</summary>
    public static IReadOnlyList<StructuredInlineRun> RestoreReferenceIdentities(IReadOnlyList<StructuredInlineRun> original,
        IReadOnlyList<StructuredInlineRun> replacement, bool requireAll = true)
    {
        var result = replacement.ToList();
        foreach (var group in original.Where(r => r.FigureAnchorId.HasValue || r.TableAnchorId.HasValue).GroupBy(r => r.Text, StringComparer.Ordinal))
        {
            var identities = group.Select(r => (r.FigureAnchorId, r.TableAnchorId)).Distinct().ToArray();
            if (identities.Length != 1 || string.IsNullOrWhiteSpace(group.Key)) throw new InvalidOperationException("Figure reference identity is ambiguous. Review the replacement manually.");
            var regex = new System.Text.RegularExpressions.Regex(@"(?<!\w)" + System.Text.RegularExpressions.Regex.Escape(group.Key) + @"(?!\w|\.\d)");
            var count = result.Sum(r => regex.Matches(r.Text).Count);
            if (requireAll && count != group.Count()) throw new InvalidOperationException("The proposed rewrite removes or duplicates an existing figure reference. Retain its label or review the reference manually.");
            var mapped = new List<StructuredInlineRun>();
            foreach (var run in result)
            {
                var start = 0;
                foreach (System.Text.RegularExpressions.Match match in regex.Matches(run.Text))
                {
                    if (match.Index > start) mapped.Add(run with { Text = run.Text[start..match.Index] });
                    mapped.Add(run with { Text = match.Value, FigureAnchorId = identities[0].FigureAnchorId, TableAnchorId = identities[0].TableAnchorId });
                    start = match.Index + match.Length;
                }
                if (start < run.Text.Length) mapped.Add(run with { Text = run.Text[start..] });
                else if (start == 0) mapped.Add(run);
            }
            result = mapped;
        }
        return result;
    }
}
