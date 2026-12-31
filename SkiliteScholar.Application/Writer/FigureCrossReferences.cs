namespace SkiliteScholar.Application.Writer;

/// <summary>Resolve numbered labels from stable occurrence identities. Ordinary numeric prose
/// is never guessed to be an identity-bearing figure reference.</summary>
public static class FigureCrossReferences
{
    public static IReadOnlyList<StructuredBlock> Resolve(IReadOnlyList<StructuredBlock> blocks, IReadOnlyDictionary<Guid, string> labels,
        IReadOnlyDictionary<Guid, string>? tableLabels = null)
    {
        StructuredInlineRun Map(StructuredInlineRun run) => run.FigureAnchorId is { } id
            ? run with { Text = labels.GetValueOrDefault(id, "[Missing figure]") }
            : run.TableAnchorId is { } tableId && tableLabels is not null
                ? run with { Text = tableLabels.GetValueOrDefault(tableId, "[Missing table]") } : run;
        return blocks.Select(block => block with
        {
            Runs = block.Runs?.Select(Map).ToArray(),
            ListItems = block.ListItems?.Select(item => (IReadOnlyList<StructuredInlineRun>)item.Select(Map).ToArray()).ToArray(),
            TableRows = block.TableRows?.Select(row => row with
            { RichCells = Enumerable.Range(0, row.Cells.Count).Select(index => (IReadOnlyList<StructuredInlineRun>)row.GetCellRuns(index).Select(Map).ToArray()).ToArray() }).ToArray()
        }).ToArray();
    }
}
