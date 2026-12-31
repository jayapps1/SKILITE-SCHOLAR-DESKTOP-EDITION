using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Writer;

namespace SkiliteScholar.Infrastructure.Export;

internal static class AcademicPreliminaryPagination
{
    internal static List<CompiledDocumentPage> Reflow(IReadOnlyList<CompiledDocumentPage> pages,
        DocumentExportProfileDto profile, double width, double height, Func<string, string, double, double> measure)
    {
        var result = new List<CompiledDocumentPage>();
        foreach (var original in pages)
        {
            if (original.IsCoverPage) { result.Add(original); continue; }
            var blocks = new List<CompiledPageBlock>();
            var consumed = 0.0;
            void Flush()
            {
                if (blocks.Count == 0) return;
                result.Add(original with { Blocks = blocks.ToArray() });
                blocks.Clear(); consumed = 0;
            }
            void Add(CompiledPageBlock block, double required)
            {
                if (required > height) throw new InvalidOperationException("A preliminary-page item exceeds the printable height. Review its typography.");
                if (consumed + required > height && blocks.Count > 0) Flush();
                blocks.Add(block); consumed += required;
            }
            foreach (var block in original.Blocks)
            {
                if (block.Kind is "toc_row" or "lof_row" or "lot_row")
                {
                    var lines = AcademicPdfExporter.WrapCellText(block.Text,
                        Math.Max(20, width - block.IndentLevel * 18 - 60), block.FontSizePt, block.Bold ? "/F2" : "/F1", measure);
                    for (var i = 0; i < lines.Count; i++)
                        Add(block with { Text = lines[i], RightLabel = i == 0 ? block.RightLabel : string.Empty },
                            block.FontSizePt + block.SpaceAfterPt + 2);
                }
                else
                {
                    var lines = AcademicRichTextLayout.Wrap([new StructuredInlineRun(block.Text, Bold: block.Bold, Italic: block.Italic)],
                        width, block.FontSizePt, block.Kind == "paragraph" ? profile.LineSpacing : 1.25, measure);
                    for (var i = 0; i < lines.Count; i++)
                    {
                        var after = i == lines.Count - 1 ? block.SpaceAfterPt : 0;
                        Add(block with { Text = string.Concat(lines[i].Runs.Select(r => r.Text)), TextLines = [lines[i]], SpaceAfterPt = after },
                            lines[i].HeightPt + after);
                    }
                }
            }
            Flush();
        }
        return result;
    }
}
