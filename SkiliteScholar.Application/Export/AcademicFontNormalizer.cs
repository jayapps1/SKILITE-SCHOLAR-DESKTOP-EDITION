namespace SkiliteScholar.Application.Export;

/// <summary>
/// Separates logical researcher-selected academic font families from PDF/PostScript/URW/TeX
/// internal font names (e.g., <c>NimbusRomNo9L-Regu</c>, <c>ABCDEE+TimesNewRomanPSMT</c>).
/// Ensures DOCX logical font properties always preserve the intended academic typeface and
/// never leak PDF resolver fallback or embedded subset identifiers.
/// </summary>
public static class AcademicFontNormalizer
{
    public const string DefaultAcademicFont = "Times New Roman";

    public sealed record FontNormalizationDiagnostic(
        string RawFontName,
        string NormalizedFontFamily,
        bool WasPdfOrSystemCloneNormalized,
        string? Reason);

    public static string Normalize(string? rawFontFamily, string fallback = DefaultAcademicFont)
        => Inspect(rawFontFamily, fallback).NormalizedFontFamily;

    public static FontNormalizationDiagnostic Inspect(string? rawFontFamily, string fallback = DefaultAcademicFont)
    {
        if (string.IsNullOrWhiteSpace(rawFontFamily))
        {
            return new FontNormalizationDiagnostic(string.Empty, fallback, false, null);
        }

        var trimmed = rawFontFamily.Trim();

        // Strip PDF subset prefix like "ABCDEE+TimesNewRomanPSMT" or "BCDEEE+NimbusRomNo9L-Regu"
        var plusIdx = trimmed.IndexOf('+');
        var stripped = plusIdx >= 0 && plusIdx < trimmed.Length - 1
            ? trimmed[(plusIdx + 1)..].Trim()
            : trimmed;
        var hadSubsetPrefix = plusIdx >= 0;

        // Exact or prefix match for known PDF/URW/Ghostscript/TeX/Linux serif clones of Times New Roman
        if (stripped.Contains("NimbusRom", StringComparison.OrdinalIgnoreCase)
            || stripped.Contains("TimesNewRoman", StringComparison.OrdinalIgnoreCase)
            || stripped.Contains("Times-Roman", StringComparison.OrdinalIgnoreCase)
            || stripped.Contains("TimesRoman", StringComparison.OrdinalIgnoreCase)
            || stripped.Contains("LiberationSerif", StringComparison.OrdinalIgnoreCase)
            || stripped.Contains("TeXGyreTermes", StringComparison.OrdinalIgnoreCase)
            || stripped.StartsWith("CMR", StringComparison.OrdinalIgnoreCase)
            || stripped.StartsWith("CMBX", StringComparison.OrdinalIgnoreCase)
            || stripped.StartsWith("CMTI", StringComparison.OrdinalIgnoreCase)
            || stripped.Equals("Times", StringComparison.OrdinalIgnoreCase))
        {
            var changed = !string.Equals(trimmed, "Times New Roman", StringComparison.OrdinalIgnoreCase);
            return new FontNormalizationDiagnostic(
                trimmed,
                "Times New Roman",
                changed,
                changed ? $"Mapped PDF/PostScript serif font '{trimmed}' to standard academic family 'Times New Roman'." : null);
        }

        // Sans-serif PDF/URW/Ghostscript clones -> Arial
        if (stripped.Contains("NimbusSan", StringComparison.OrdinalIgnoreCase)
            || stripped.Contains("LiberationSans", StringComparison.OrdinalIgnoreCase)
            || stripped.Contains("TeXGyreHeros", StringComparison.OrdinalIgnoreCase)
            || stripped.StartsWith("ArialMT", StringComparison.OrdinalIgnoreCase)
            || stripped.StartsWith("Arial-", StringComparison.OrdinalIgnoreCase)
            || stripped.Equals("Helvetica", StringComparison.OrdinalIgnoreCase)
            || stripped.StartsWith("Helvetica-", StringComparison.OrdinalIgnoreCase)
            || stripped.StartsWith("HelveticaNeue", StringComparison.OrdinalIgnoreCase))
        {
            var target = stripped.Contains("Helvetica", StringComparison.OrdinalIgnoreCase) && !hadSubsetPrefix && !stripped.Contains('-')
                ? "Helvetica"
                : "Arial";
            var changed = !string.Equals(trimmed, target, StringComparison.OrdinalIgnoreCase);
            return new FontNormalizationDiagnostic(
                trimmed,
                target,
                changed,
                changed ? $"Mapped PDF/PostScript sans-serif font '{trimmed}' to '{target}'." : null);
        }

        // Monospace PDF/URW clones -> Courier New
        if (stripped.Contains("NimbusMono", StringComparison.OrdinalIgnoreCase)
            || stripped.Contains("CourierNew", StringComparison.OrdinalIgnoreCase)
            || stripped.StartsWith("Courier-", StringComparison.OrdinalIgnoreCase)
            || stripped.Equals("Courier", StringComparison.OrdinalIgnoreCase)
            || stripped.Contains("LiberationMono", StringComparison.OrdinalIgnoreCase))
        {
            var changed = !string.Equals(trimmed, "Courier New", StringComparison.OrdinalIgnoreCase);
            return new FontNormalizationDiagnostic(
                trimmed,
                "Courier New",
                changed,
                changed ? $"Mapped PDF/PostScript monospace font '{trimmed}' to 'Courier New'." : null);
        }

        // Common academic families with PostScript suffixes (e.g. "Calibri-Bold", "Georgia-Italic", "CambriaMath", "GaramondPremrPro")
        string[] standardFamilies =
        [
            "Times New Roman", "Calibri", "Cambria", "Arial", "Georgia", "Garamond",
            "Palatino Linotype", "Book Antiqua", "Segoe UI", "Verdana", "Tahoma", "Trebuchet MS", "Courier New"
        ];
        foreach (var fam in standardFamilies)
        {
            if (string.Equals(stripped, fam, StringComparison.OrdinalIgnoreCase))
            {
                return new FontNormalizationDiagnostic(trimmed, fam, hadSubsetPrefix, hadSubsetPrefix ? $"Stripped PDF subset prefix from '{trimmed}'." : null);
            }

            var compactFam = fam.Replace(" ", string.Empty);
            if (stripped.StartsWith(compactFam, StringComparison.OrdinalIgnoreCase))
            {
                return new FontNormalizationDiagnostic(
                    trimmed,
                    fam,
                    true,
                    $"Normalized PostScript font identifier '{trimmed}' to logical family '{fam}'.");
            }
        }

        // Strip trailing PostScript style suffixes like "-Regu", "-Regular", "-Bold", "-Italic", "PSMT"
        var cleaned = System.Text.RegularExpressions.Regex.Replace(
            stripped,
            @"(-Regu|-Regular|-Bold|-Italic|-Ital|-Oblique|PSMT|MT)$",
            string.Empty,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim();

        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return new FontNormalizationDiagnostic(trimmed, fallback, true, $"Fell back to '{fallback}' for unrecognized font identifier '{trimmed}'.");
        }

        if (cleaned.Length > 60) cleaned = cleaned[..60];
        var wasModified = !string.Equals(trimmed, cleaned, StringComparison.Ordinal);
        return new FontNormalizationDiagnostic(
            trimmed,
            cleaned,
            wasModified,
            wasModified ? $"Normalized font identifier '{trimmed}' to '{cleaned}'." : null);
    }
}
