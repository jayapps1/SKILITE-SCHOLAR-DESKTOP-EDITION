using System.Text.RegularExpressions;

namespace SkiliteScholar.Application.Writer;

/// <summary>Human-readable suggestion only; filename cleanup never establishes visual contents.</summary>
public static partial class AcademicFigureCaption
{
    [GeneratedRegex(@"^(?:Figure\s+\d+(?:\.\d+)*\s*[:.\-–—]?\s*)", RegexOptions.IgnoreCase)]
    private static partial Regex NumberPrefix();
    [GeneratedRegex(@"[\s_]+")]
    private static partial Regex Spacing();
    public static string SuggestFromTitle(string? title)
    {
        var value = title?.Trim() ?? "";
        if (Path.GetExtension(value).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".svg" or ".webp" or ".bmp" or ".tif" or ".tiff")
            value = Path.GetFileNameWithoutExtension(value);
        value = Spacing().Replace(NumberPrefix().Replace(value, ""), " ").Trim();
        return value.Length == 0 ? "Research visual — review caption" : value[..Math.Min(250, value.Length)];
    }
}
