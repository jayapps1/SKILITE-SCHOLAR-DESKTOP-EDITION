using SkiliteScholar.Application.Writer;

namespace SkiliteScholar.Application.ResearchStarter;

/// <summary>Edits one unaccepted component while retaining surrounding rich-text runs and all unrelated blocks.</summary>
public static class ResearchComponentTextEditor
{
    public static StructuredSectionContent Replace(StructuredSectionContent content, string original, string replacement)
    {
        var matches = 0;
        IReadOnlyList<StructuredInlineRun> Change(IReadOnlyList<StructuredInlineRun> runs)
        {
            var text = string.Concat(runs.Select(r => r.Text)); var start = text.IndexOf(original, StringComparison.Ordinal);
            if (start < 0) return runs;
            if (text.IndexOf(original, start + original.Length, StringComparison.Ordinal) >= 0)
                throw new InvalidOperationException("This wording appears more than once. Edit the manuscript directly before reviewing components.");
            matches++; var end = start + original.Length; var offset = 0; var result = new List<StructuredInlineRun>(); var inserted = false;
            foreach (var run in runs)
            {
                var next = offset + run.Text.Length;
                if (next <= start || offset >= end) result.Add(run);
                else
                {
                    if (run.CitationAnchorId.HasValue || run.ImportedCitationBookmark is not null)
                        throw new InvalidOperationException("Edit cited component wording in the manuscript editor so citation boundaries can be reviewed.");
                    if (!inserted)
                    {
                        result.Add(run with { Text = run.Text[..Math.Max(0, start - offset)] + replacement }); inserted = true;
                    }
                    if (next > end) result.Add(run with { Text = run.Text[(end - offset)..] });
                }
                offset = next;
            }
            return result;
        }
        var blocks = content.Blocks.Select(block => block with
        {
            Runs = block.Runs is null ? null : Change(block.Runs),
            ListItems = block.ListItems?.Select(Change).ToArray()
        }).ToArray();
        if (matches != 1) throw new InvalidOperationException("The component could not be uniquely edited without changing other content. Edit the draft directly, then review it again.");
        return content with { Blocks = blocks };
    }
}
