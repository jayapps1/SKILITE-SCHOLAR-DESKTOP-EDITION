namespace SkiliteScholar.Application.Writer;

/// <summary>Preserves identities supplied by an existing cell; never infers references from numeric text.</summary>
public static class RichTableCellEditor
{
    public static bool TryRewrite(IReadOnlyList<StructuredInlineRun> original, string editedText,
        out IReadOnlyList<StructuredInlineRun> result)
    {
        result = original;
        if (string.Concat(original.Select(r => r.Text)) == editedText) return true;
        var citations = original.Where(r => r.CitationAnchorId.HasValue).ToArray();
        if (citations.Length == 0) { result = [new(editedText)]; return true; }
        foreach (var label in citations.GroupBy(r => r.Text))
        {
            if (string.IsNullOrEmpty(label.Key)) return false;
            var count = 0;
            var offset = 0;
            while ((offset = editedText.IndexOf(label.Key, offset, StringComparison.Ordinal)) >= 0)
            {
                count++;
                offset += label.Key.Length;
            }
            if (count != label.Count()) return false;
        }
        var rewritten = new List<StructuredInlineRun>();
        var position = 0;
        foreach (var citation in citations)
        {
            var index = editedText.IndexOf(citation.Text, position, StringComparison.Ordinal);
            if (index < 0) return false;
            if (index > position) rewritten.Add(new(editedText[position..index]));
            rewritten.Add(citation);
            position = index + citation.Text.Length;
        }
        if (position < editedText.Length) rewritten.Add(new(editedText[position..]));
        result = rewritten;
        return true;
    }
}
