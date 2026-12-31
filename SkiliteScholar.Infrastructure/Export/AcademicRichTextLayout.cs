using System.Text.RegularExpressions;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Writer;

namespace SkiliteScholar.Infrastructure.Export;

internal static class AcademicRichTextLayout
{
    internal static string FontKey(StructuredInlineRun run) => run.Bold ? "/F2" : run.Italic ? "/F3" : "/F1";
    internal static double FontSize(StructuredInlineRun run, double fallback) =>
        (run.FontSizePt ?? fallback) * (run.Superscript || run.Subscript ? 0.7 : 1);

    internal static IReadOnlyList<CompiledTextLine> Wrap(IReadOnlyList<StructuredInlineRun> runs, double width,
        double fontSize, double spacing, Func<string, string, double, double> measure,
        double firstIndent = 0, double continuationIndent = 0)
    {
        var result = new List<CompiledTextLine>();
        var current = new List<StructuredInlineRun>();
        var usedWidth = 0.0;
        double Indent() => result.Count == 0 ? firstIndent : continuationIndent;
        double Available() => Math.Max(1, width - Indent());
        void Flush()
        {
            var maxSize = current.Count == 0 ? fontSize : current.Max(r => r.FontSizePt ?? fontSize);
            result.Add(new(current.ToArray(), Math.Max(fontSize, maxSize) * spacing, Indent()));
            current.Clear(); usedWidth = 0;
        }
        void Append(StructuredInlineRun run, string text)
        {
            if (current.Count > 0 && (current[^1] with { Text = run.Text }) == run)
                current[^1] = current[^1] with { Text = current[^1].Text + text };
            else current.Add(run with { Text = text });
            usedWidth += measure(text, FontKey(run), FontSize(run, fontSize));
        }
        foreach (var run in runs)
        {
            foreach (Match token in Regex.Matches(run.Text ?? string.Empty, @"\r\n|[\r\n]|[^\S\r\n]+|[^\s]+"))
            {
                var text = token.Value.Replace("\t", "    ", StringComparison.Ordinal);
                if (text is "\r\n" or "\r" or "\n") { Flush(); continue; }
                var measured = measure(text, FontKey(run), FontSize(run, fontSize));
                if (usedWidth + measured > Available() && current.Count > 0) Flush();
                if (string.IsNullOrWhiteSpace(text) && current.Count == 0) continue;
                if (measured <= Available()) { Append(run, text); continue; }
                // Long URLs and identifiers are split at Unicode scalar boundaries without losing text.
                foreach (var rune in text.EnumerateRunes())
                {
                    var piece = rune.ToString();
                    var pieceWidth = measure(piece, FontKey(run), FontSize(run, fontSize));
                    if (usedWidth + pieceWidth > Available() && current.Count > 0) Flush();
                    Append(run, piece);
                }
            }
        }
        if (current.Count > 0) Flush();
        return result;
    }
}
