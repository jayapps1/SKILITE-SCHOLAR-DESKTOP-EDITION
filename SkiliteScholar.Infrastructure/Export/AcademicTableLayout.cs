using System.Globalization;
using SkiliteScholar.Application.Export;

namespace SkiliteScholar.Infrastructure.Export;

/// <summary>Shared content-aware column sizing and measured wrapping; never modifies source cells.</summary>
internal static class AcademicTableLayout
{
    internal const double FontSizePt = 8.5;
    internal const double LineHeightPt = 11.5;
    internal const double PaddingPt = 4;

    internal static double[] ColumnWidths(CompiledTableItem table, double usableWidth)
    {
        var count = Math.Max(1, table.Headers.Count);
        var weights = new double[count];
        for (var c = 0; c < count; c++)
        {
            var values = table.Rows.Select(r => c < r.Count ? r[c] : string.Empty)
                .Prepend(c < table.Headers.Count ? table.Headers[c] : string.Empty);
            // Square-root weighting gives prose room without starving short identifiers or numbers.
            weights[c] = Math.Sqrt(Math.Clamp(values.Max(v => v?.Length ?? 0), 8, 200));
        }
        var minimum = usableWidth / count * 0.55;
        var remainder = usableWidth - minimum * count;
        var sum = weights.Sum();
        return weights.Select(w => minimum + remainder * w / sum).ToArray();
    }

    internal static bool[] NumericColumns(CompiledTableItem table) => Enumerable.Range(0, Math.Max(1, table.Headers.Count))
        .Select(c =>
        {
            var values = table.Rows.Select(r => c < r.Count ? r[c].Trim() : string.Empty)
                .Where(v => v.Length > 0).ToArray();
            return values.Length > 0 && values.All(v => double.TryParse(v.TrimEnd('%'),
                NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out _));
        }).ToArray();

    internal static IReadOnlyList<IReadOnlyList<string>> WrapCells(IReadOnlyList<string> cells,
        IReadOnlyList<double> widths, bool header, Func<string, string, double, double> measure) =>
        Enumerable.Range(0, widths.Count).Select(c => (IReadOnlyList<string>)AcademicPdfExporter.WrapCellText(
            c < cells.Count ? cells[c] : string.Empty, Math.Max(1, widths[c] - PaddingPt * 2),
            FontSizePt, header ? "/F2" : "/F1", measure)).ToArray();

    internal static double Height(int lines, bool header = false) =>
        Math.Max(header ? 22 : 20, lines * LineHeightPt + PaddingPt * 2);
}
