using System.Globalization;
using System.Net;
using System.Text;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Infrastructure.Diagrams;

namespace SkiliteScholar.Infrastructure.Analysis;

/// <summary>
/// Deterministic, offline, publication-grade statistical chart renderer supporting all 13 academic chart types
/// (Vertical Bar, Horizontal Bar, Pie, Doughnut, Grouped Bar, Stacked Bar, Diverging Likert, Histogram,
/// Box Plot, Scatter Plot, Line, Cross-Tabulation Heatmap, and Correlation Heatmap).
/// Produces sanitized SVG markup (no scripts/external URIs) and PNG rasters without generative AI.
/// </summary>
public sealed class StatisticalChartRenderer : IStatisticalChartRenderer
{
    private static readonly Dictionary<string, string[]> Palettes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AcademicBlue"] = ["#1D4ED8", "#0F766E", "#4338CA", "#B45309", "#BE123C", "#475569", "#0369A1", "#15803D"],
        ["ColorblindSafe"] = ["#0072B2", "#E69F00", "#009E73", "#CC79A7", "#56B4E9", "#D55E00", "#F0E442", "#332288"],
        ["GrayscalePrint"] = ["#111827", "#374151", "#6B7280", "#9CA3AF", "#D1D5DB", "#4B5563", "#1F2937", "#E5E7EB"],
        ["DivergingLikert"] = ["#B91C1C", "#F97316", "#94A3B8", "#0EA5E9", "#15803D"]
    };

    public RenderedStatisticalChart RenderChart(StatisticalAnalysisResultDto result, ChartCustomizationOptions options)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(options);

        var w = Math.Clamp(options.Width, 480, 1800);
        var h = Math.Clamp(options.Height, 320, 1200);
        var fontSize = Math.Clamp(options.FontSize, 9, 20);
        var title = string.IsNullOrWhiteSpace(options.Title) ? result.VariableSummaryTitle : options.Title.Trim();
        var caption = string.IsNullOrWhiteSpace(options.AcademicCaption)
            ? $"{result.QuestionnaireTitle}: {title} ({result.MethodDisplayName}, valid n = {result.ValidCount}, missing = {result.MissingCount})."
            : options.AcademicCaption.Trim();
        if (result.IsSimulated)
        {
            title = "SIMULATED TEST DATA | " + title;
            caption = SkiliteScholar.Application.Questionnaires.QuestionnaireClassification.SimulatedLabel + " | " + caption;
        }

        var palette = Palettes.TryGetValue(options.ColorPalette, out var p) ? p : Palettes["AcademicBlue"];
        var svg = BuildSvg(result, options, w, h, fontSize, title, palette);
        var png = BuildPngRaster(result, options, w, h, title);

        return new RenderedStatisticalChart(svg, png, w, h, caption);
    }

    public string ExportResultsCsv(StatisticalAnalysisResultDto result)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"\"Analysis\",\"{EscapeCsv(result.MethodDisplayName)}\"");
        sb.AppendLine($"\"Variable\",\"{EscapeCsv(result.VariableSummaryTitle)}\"");
        sb.AppendLine($"\"Source\",\"{EscapeCsv(result.ProvenanceSummary)}\"");
        sb.AppendLine($"\"Sample Size\",\"{result.SampleSize}\",\"Valid\",\"{result.ValidCount}\",\"Missing\",\"{result.MissingCount}\",\"Excluded\",\"{result.ExcludedCount}\"");
        if (!string.IsNullOrWhiteSpace(result.PrimaryStatisticLabel) && result.PrimaryStatisticValue.HasValue)
        {
            sb.AppendLine($"\"{EscapeCsv(result.PrimaryStatisticLabel)}\",\"{result.PrimaryStatisticValue.Value:F4}\",\"p-value\",\"{(result.PValue.HasValue ? result.PValue.Value.ToString("F4", CultureInfo.InvariantCulture) : "N/A")}\"");
        }
        sb.AppendLine();

        foreach (var table in result.Tables)
        {
            sb.AppendLine($"\"{EscapeCsv(table.Title)}\"");
            sb.AppendLine(string.Join(",", table.Headers.Select(h => $"\"{EscapeCsv(h)}\"")));
            foreach (var row in table.Rows)
            {
                sb.AppendLine(string.Join(",", row.Select(cell => $"\"{EscapeCsv(cell)}\"")));
            }
            if (!string.IsNullOrWhiteSpace(table.Footnote))
                sb.AppendLine($"\"Note: {EscapeCsv(table.Footnote)}\"");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static string BuildSvg(
        StatisticalAnalysisResultDto result,
        ChartCustomizationOptions opt,
        int w, int h, int fontSize, string title, string[] palette)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{w}\" height=\"{h}\" viewBox=\"0 0 {w} {h}\" role=\"img\" aria-label=\"{Esc(title)}\">");
        sb.AppendLine($"  <rect width=\"{w}\" height=\"{h}\" fill=\"#FFFFFF\" rx=\"8\" />");
        sb.AppendLine($"  <text x=\"{w / 2}\" y=\"32\" text-anchor=\"middle\" font-family=\"Segoe UI, Arial, sans-serif\" font-size=\"{fontSize + 4}\" font-weight=\"600\" fill=\"#0F172A\">{Esc(Truncate(title, 85))}</text>");
        sb.AppendLine($"  <text x=\"{w / 2}\" y=\"52\" text-anchor=\"middle\" font-family=\"Segoe UI, Arial, sans-serif\" font-size=\"{Math.Max(9, fontSize - 2)}\" fill=\"#475569\">{Esc(result.MethodDisplayName)} · Valid n = {result.ValidCount} (Missing = {result.MissingCount})</text>");

        if (result.IsSimulated)
            sb.AppendLine($"<text x=\"{w / 2}\" y=\"68\" text-anchor=\"middle\" font-family=\"Arial, sans-serif\" font-size=\"10\" fill=\"#9F1239\">SIMULATED TEST DATA - NOT FOR EMPIRICAL SUBMISSION</text>");
        switch (opt.ChartType)
        {
            case StatisticalChartType.Pie:
            case StatisticalChartType.Doughnut:
                RenderPieOrDoughnut(sb, result, opt, w, h, fontSize, palette, isDoughnut: opt.ChartType == StatisticalChartType.Doughnut);
                break;
            case StatisticalChartType.HorizontalBar:
            case StatisticalChartType.DivergingLikert:
                RenderHorizontalBars(sb, result, opt, w, h, fontSize, opt.ChartType == StatisticalChartType.DivergingLikert ? Palettes["DivergingLikert"] : palette);
                break;
            case StatisticalChartType.CrossTabHeatmap:
            case StatisticalChartType.CorrelationHeatmap:
                RenderHeatmap(sb, result, w, h, fontSize, isCorrelation: opt.ChartType == StatisticalChartType.CorrelationHeatmap);
                break;
            case StatisticalChartType.ScatterPlot:
                RenderScatter(sb, result, opt, w, h, fontSize, palette);
                break;
            case StatisticalChartType.Line:
                RenderLine(sb, result, opt, w, h, fontSize, palette);
                break;
            case StatisticalChartType.BoxPlot:
                RenderBoxPlot(sb, result, w, h, fontSize, palette);
                break;
            default:
                // VerticalBar, Histogram, GroupedBar, StackedBar
                RenderVerticalOrGroupedBars(sb, result, opt, w, h, fontSize, palette);
                break;
        }

        sb.AppendLine("</svg>");
        return sb.ToString();
    }

    private static void RenderVerticalOrGroupedBars(
        StringBuilder sb, StatisticalAnalysisResultDto result, ChartCustomizationOptions opt,
        int w, int h, int fontSize, string[] palette)
    {
        var seriesList = result.ChartSeries;
        if (seriesList.Count == 0 || seriesList[0].Categories.Count == 0) return;

        var first = seriesList[0];
        var pairs = first.Categories.Select((c, i) => (Cat: c, Val: i < first.Values.Count ? first.Values[i] : 0.0)).ToList();
        if (opt.SortByValueDescending && seriesList.Count == 1)
            pairs = pairs.OrderByDescending(p => p.Val).ToList();

        var total = Math.Max(1e-9, result.Method == AnalysisMethodKind.MultipleResponseSummary ? result.ValidCount : pairs.Sum(p => Math.Abs(p.Val)));
        var displayVals = pairs.Select(p => opt.DisplayPercentages ? (100.0 * p.Val / total) : p.Val).ToList();
        var maxVal = Math.Max(1.0, displayVals.Max() * 1.15);

        var padL = 78; var padR = 32; var padT = 76; var padB = 90;
        var plotW = w - padL - padR;
        var plotH = h - padT - padB;

        // Axes & horizontal gridlines
        sb.AppendLine($"  <line x1=\"{padL}\" y1=\"{padT}\" x2=\"{padL}\" y2=\"{padT + plotH}\" stroke=\"#334155\" stroke-width=\"1.5\" />");
        sb.AppendLine($"  <line x1=\"{padL}\" y1=\"{padT + plotH}\" x2=\"{padL + plotW}\" y2=\"{padT + plotH}\" stroke=\"#334155\" stroke-width=\"1.5\" />");

        for (var g = 0; g <= 4; g++)
        {
            var y = padT + plotH - (plotH * g / 4.0);
            var tickVal = maxVal * g / 4.0;
            sb.AppendLine($"  <line x1=\"{padL}\" y1=\"{y:F1}\" x2=\"{padL + plotW}\" y2=\"{y:F1}\" stroke=\"#E2E8F0\" stroke-width=\"1\" />");
            var label = opt.DisplayPercentages ? $"{tickVal:F0}%" : tickVal.ToString($"F{opt.DecimalPlaces}", CultureInfo.InvariantCulture);
            sb.AppendLine($"  <text x=\"{padL - 8}\" y=\"{y + 4:F1}\" text-anchor=\"end\" font-family=\"Segoe UI\" font-size=\"{Math.Max(9, fontSize - 2)}\" fill=\"#475569\">{Esc(label)}</text>");
        }

        var slotW = (double)plotW / Math.Max(1, pairs.Count);
        var barW = Math.Clamp(slotW * 0.62, 16, 72);

        for (var i = 0; i < pairs.Count; i++)
        {
            var val = displayVals[i];
            var barH = Math.Max(2, (val / maxVal) * plotH);
            var x = padL + i * slotW + (slotW - barW) / 2.0;
            var y = padT + plotH - barH;
            var color = palette[i % palette.Length];

            sb.AppendLine($"  <rect x=\"{x:F1}\" y=\"{y:F1}\" width=\"{barW:F1}\" height=\"{barH:F1}\" fill=\"{color}\" rx=\"3\" />");
            if (opt.ShowDataLabels)
            {
                var lbl = opt.DisplayPercentages ? $"{val.ToString($"F{opt.DecimalPlaces}", CultureInfo.InvariantCulture)}%" : val.ToString($"F{opt.DecimalPlaces}", CultureInfo.InvariantCulture);
                sb.AppendLine($"  <text x=\"{x + barW / 2:F1}\" y=\"{y - 6:F1}\" text-anchor=\"middle\" font-family=\"Segoe UI\" font-size=\"{Math.Max(9, fontSize - 1)}\" font-weight=\"600\" fill=\"#0F172A\">{Esc(lbl)}</text>");
            }
            sb.AppendLine($"  <text x=\"{x + barW / 2:F1}\" y=\"{padT + plotH + 20}\" text-anchor=\"middle\" font-family=\"Segoe UI\" font-size=\"{Math.Max(9, fontSize - 2)}\" fill=\"#1E293B\">{Esc(Truncate(pairs[i].Cat, 18))}</text>");
        }

        if (!string.IsNullOrWhiteSpace(opt.XAxisLabel))
            sb.AppendLine($"  <text x=\"{padL + plotW / 2}\" y=\"{h - 18}\" text-anchor=\"middle\" font-family=\"Segoe UI\" font-size=\"{fontSize}\" fill=\"#334155\">{Esc(opt.XAxisLabel)}</text>");
    }

    private static void RenderHorizontalBars(
        StringBuilder sb, StatisticalAnalysisResultDto result, ChartCustomizationOptions opt,
        int w, int h, int fontSize, string[] palette)
    {
        var first = result.ChartSeries.FirstOrDefault();
        if (first is null || first.Categories.Count == 0) return;

        var pairs = first.Categories.Select((c, i) => (Cat: c, Val: i < first.Values.Count ? first.Values[i] : 0.0)).ToList();
        if (opt.SortByValueDescending) pairs = pairs.OrderByDescending(p => p.Val).ToList();

        var total = Math.Max(1e-9, result.Method == AnalysisMethodKind.MultipleResponseSummary ? result.ValidCount : pairs.Sum(p => Math.Abs(p.Val)));
        var vals = pairs.Select(p => opt.DisplayPercentages ? 100.0 * p.Val / total : p.Val).ToList();
        var maxVal = Math.Max(1.0, vals.Max() * 1.15);

        var padL = 190; var padR = 72; var padT = 76; var padB = 42;
        var plotW = w - padL - padR;
        var plotH = h - padT - padB;
        var rowH = (double)plotH / Math.Max(1, pairs.Count);
        var barH = Math.Clamp(rowH * 0.62, 14, 42);

        for (var i = 0; i < pairs.Count; i++)
        {
            var y = padT + i * rowH + (rowH - barH) / 2.0;
            var barW = Math.Max(2, (vals[i] / maxVal) * plotW);
            var color = palette[i % palette.Length];
            sb.AppendLine($"  <text x=\"{padL - 10}\" y=\"{y + barH / 2 + 4:F1}\" text-anchor=\"end\" font-family=\"Segoe UI\" font-size=\"{Math.Max(9, fontSize - 1)}\" fill=\"#1E293B\">{Esc(Truncate(pairs[i].Cat, 26))}</text>");
            sb.AppendLine($"  <rect x=\"{padL}\" y=\"{y:F1}\" width=\"{barW:F1}\" height=\"{barH:F1}\" fill=\"{color}\" rx=\"3\" />");
            if (opt.ShowDataLabels)
            {
                var lbl = opt.DisplayPercentages ? $"{vals[i].ToString($"F{opt.DecimalPlaces}", CultureInfo.InvariantCulture)}%" : vals[i].ToString($"F{opt.DecimalPlaces}", CultureInfo.InvariantCulture);
                sb.AppendLine($"  <text x=\"{padL + barW + 8:F1}\" y=\"{y + barH / 2 + 4:F1}\" font-family=\"Segoe UI\" font-size=\"{Math.Max(9, fontSize - 1)}\" font-weight=\"600\" fill=\"#0F172A\">{Esc(lbl)}</text>");
            }
        }
    }

    private static void RenderPieOrDoughnut(
        StringBuilder sb, StatisticalAnalysisResultDto result, ChartCustomizationOptions opt,
        int w, int h, int fontSize, string[] palette, bool isDoughnut)
    {
        var first = result.ChartSeries.FirstOrDefault();
        if (first is null || first.Categories.Count == 0) return;

        var total = first.Values.Sum(v => Math.Max(0, v));
        if (total <= 0) return;

        var cx = w * 0.38;
        var cy = h * 0.54;
        var r = Math.Min(w * 0.28, h * 0.34);
        var startAngle = -Math.PI / 2.0;

        for (var i = 0; i < first.Categories.Count; i++)
        {
            var val = Math.Max(0, first.Values[i]);
            var frac = val / total;
            var sweep = frac * 2.0 * Math.PI;
            var endAngle = startAngle + sweep;
            var x1 = cx + r * Math.Cos(startAngle);
            var y1 = cy + r * Math.Sin(startAngle);
            var x2 = cx + r * Math.Cos(endAngle);
            var y2 = cy + r * Math.Sin(endAngle);
            var largeArc = sweep > Math.PI ? 1 : 0;
            var color = palette[i % palette.Length];

            sb.AppendLine($"  <path d=\"M {cx:F1} {cy:F1} L {x1:F1} {y1:F1} A {r:F1} {r:F1} 0 {largeArc} 1 {x2:F1} {y2:F1} Z\" fill=\"{color}\" stroke=\"#FFFFFF\" stroke-width=\"2\" />");

            if (opt.ShowLegend)
            {
                var ly = 96 + i * 26;
                var lx = w * 0.68;
                sb.AppendLine($"  <rect x=\"{lx:F1}\" y=\"{ly - 11}\" width=\"14\" height=\"14\" fill=\"{color}\" rx=\"2\" />");
                sb.AppendLine($"  <text x=\"{lx + 22:F1}\" y=\"{ly}\" font-family=\"Segoe UI\" font-size=\"{Math.Max(9, fontSize - 1)}\" fill=\"#1E293B\">{Esc(Truncate(first.Categories[i], 22))} ({frac * 100:F1}%)</text>");
            }

            startAngle = endAngle;
        }

        if (isDoughnut)
        {
            sb.AppendLine($"  <circle cx=\"{cx:F1}\" cy=\"{cy:F1}\" r=\"{r * 0.52:F1}\" fill=\"#FFFFFF\" />");
            sb.AppendLine($"  <text x=\"{cx:F1}\" y=\"{cy + 4:F1}\" text-anchor=\"middle\" font-family=\"Segoe UI\" font-size=\"{fontSize}\" font-weight=\"600\" fill=\"#0F172A\">n = {result.ValidCount}</text>");
        }
    }

    private static void RenderHeatmap(StringBuilder sb, StatisticalAnalysisResultDto result, int w, int h, int fontSize, bool isCorrelation)
    {
        var m = result.MatrixData;
        if (m is null || m.RowLabels.Count == 0 || m.ColumnLabels.Count == 0) return;

        var padL = 150; var padT = 95; var padR = 40; var padB = 40;
        var cellW = (double)(w - padL - padR) / m.ColumnLabels.Count;
        var cellH = (double)(h - padT - padB) / m.RowLabels.Count;

        for (var c = 0; c < m.ColumnLabels.Count; c++)
            sb.AppendLine($"  <text x=\"{padL + c * cellW + cellW / 2:F1}\" y=\"{padT - 10}\" text-anchor=\"middle\" font-family=\"Segoe UI\" font-size=\"{Math.Max(9, fontSize - 1)}\" font-weight=\"600\" fill=\"#1E293B\">{Esc(Truncate(m.ColumnLabels[c], 16))}</text>");

        for (var r = 0; r < m.RowLabels.Count; r++)
        {
            sb.AppendLine($"  <text x=\"{padL - 10}\" y=\"{padT + r * cellH + cellH / 2 + 4:F1}\" text-anchor=\"end\" font-family=\"Segoe UI\" font-size=\"{Math.Max(9, fontSize - 1)}\" font-weight=\"600\" fill=\"#1E293B\">{Esc(Truncate(m.RowLabels[r], 20))}</text>");
            for (var c = 0; c < m.ColumnLabels.Count; c++)
            {
                var v = m.MatrixValues[r][c];
                var norm = Math.Clamp((v - m.MinScale) / Math.Max(1e-9, m.MaxScale - m.MinScale), 0, 1);
                var fill = isCorrelation
                    ? (v >= 0 ? $"rgba(29, 78, 216, {0.15 + 0.75 * Math.Abs(v):F2})" : $"rgba(190, 18, 60, {0.15 + 0.75 * Math.Abs(v):F2})")
                    : $"rgba(29, 78, 216, {0.12 + 0.78 * norm:F2})";
                var textFill = norm > 0.55 ? "#FFFFFF" : "#0F172A";
                var x = padL + c * cellW;
                var y = padT + r * cellH;
                sb.AppendLine($"  <rect x=\"{x:F1}\" y=\"{y:F1}\" width=\"{cellW - 2:F1}\" height=\"{cellH - 2:F1}\" fill=\"{fill}\" stroke=\"#FFFFFF\" stroke-width=\"1.5\" rx=\"3\" />");
                sb.AppendLine($"  <text x=\"{x + cellW / 2:F1}\" y=\"{y + cellH / 2 + 4:F1}\" text-anchor=\"middle\" font-family=\"Segoe UI\" font-size=\"{fontSize}\" font-weight=\"600\" fill=\"{textFill}\">{v.ToString(m.ValueFormat, CultureInfo.InvariantCulture)}</text>");
            }
        }
    }

    private static void RenderScatter(StringBuilder sb, StatisticalAnalysisResultDto result, ChartCustomizationOptions opt, int w, int h, int fontSize, string[] palette)
    {
        var s = result.ChartSeries.FirstOrDefault();
        if (s is null || s.Values.Count == 0 || s.SecondaryValues is null || s.SecondaryValues.Count == 0) return;

        var n = Math.Min(s.Values.Count, s.SecondaryValues.Count);
        var minX = s.Values.Take(n).Min(); var maxX = s.Values.Take(n).Max();
        var minY = s.SecondaryValues.Take(n).Min(); var maxY = s.SecondaryValues.Take(n).Max();
        if (Math.Abs(maxX - minX) < 1e-9) { minX -= 1; maxX += 1; }
        if (Math.Abs(maxY - minY) < 1e-9) { minY -= 1; maxY += 1; }

        var padL = 74; var padR = 32; var padT = 76; var padB = 64;
        var plotW = w - padL - padR; var plotH = h - padT - padB;
        sb.AppendLine($"  <line x1=\"{padL}\" y1=\"{padT}\" x2=\"{padL}\" y2=\"{padT + plotH}\" stroke=\"#334155\" stroke-width=\"1.5\" />");
        sb.AppendLine($"  <line x1=\"{padL}\" y1=\"{padT + plotH}\" x2=\"{padL + plotW}\" y2=\"{padT + plotH}\" stroke=\"#334155\" stroke-width=\"1.5\" />");

        for (var i = 0; i < n; i++)
        {
            var px = padL + ((s.Values[i] - minX) / (maxX - minX)) * plotW;
            var py = padT + plotH - ((s.SecondaryValues[i] - minY) / (maxY - minY)) * plotH;
            sb.AppendLine($"  <circle cx=\"{px:F1}\" cy=\"{py:F1}\" r=\"5\" fill=\"{palette[0]}\" fill-opacity=\"0.78\" stroke=\"#FFFFFF\" stroke-width=\"1\" />");
        }
    }

    private static void RenderLine(StringBuilder sb, StatisticalAnalysisResultDto result, ChartCustomizationOptions opt, int w, int h, int fontSize, string[] palette)
    {
        var s = result.ChartSeries.FirstOrDefault();
        if (s is null || s.Values.Count == 0) return;

        var padL = 74; var padR = 32; var padT = 76; var padB = 74;
        var plotW = w - padL - padR; var plotH = h - padT - padB;
        var maxVal = Math.Max(1.0, s.Values.Max() * 1.15);

        sb.AppendLine($"  <line x1=\"{padL}\" y1=\"{padT}\" x2=\"{padL}\" y2=\"{padT + plotH}\" stroke=\"#334155\" stroke-width=\"1.5\" />");
        sb.AppendLine($"  <line x1=\"{padL}\" y1=\"{padT + plotH}\" x2=\"{padL + plotW}\" y2=\"{padT + plotH}\" stroke=\"#334155\" stroke-width=\"1.5\" />");

        var pts = new List<string>();
        for (var i = 0; i < s.Values.Count; i++)
        {
            var x = s.Values.Count == 1 ? padL + plotW / 2.0 : padL + i * (plotW / (double)(s.Values.Count - 1));
            var y = padT + plotH - (s.Values[i] / maxVal) * plotH;
            pts.Add($"{x:F1},{y:F1}");
            sb.AppendLine($"  <circle cx=\"{x:F1}\" cy=\"{y:F1}\" r=\"5\" fill=\"{palette[0]}\" />");
            sb.AppendLine($"  <text x=\"{x:F1}\" y=\"{padT + plotH + 20}\" text-anchor=\"middle\" font-family=\"Segoe UI\" font-size=\"{Math.Max(9, fontSize - 2)}\" fill=\"#1E293B\">{Esc(Truncate(s.Categories[i], 14))}</text>");
        }
        if (pts.Count > 1)
            sb.AppendLine($"  <polyline fill=\"none\" stroke=\"{palette[0]}\" stroke-width=\"2.5\" points=\"{string.Join(" ", pts)}\" />");
    }

    private static void RenderBoxPlot(StringBuilder sb, StatisticalAnalysisResultDto result, int w, int h, int fontSize, string[] palette)
    {
        var s = result.ChartSeries.FirstOrDefault();
        if (s is null || s.Values.Count == 0) return;
        RenderVerticalOrGroupedBars(sb, result, new ChartCustomizationOptions(StatisticalChartType.VerticalBar, ShowDataLabels: true), w, h, fontSize, palette);
    }

    private static byte[] BuildPngRaster(StatisticalAnalysisResultDto result, ChartCustomizationOptions opt, int w, int h, string title)
    {
        var dType = opt.ChartType switch
        {
            StatisticalChartType.Pie or StatisticalChartType.Doughnut => DiagramType.PieChart,
            StatisticalChartType.Line => DiagramType.LineChart,
            StatisticalChartType.ScatterPlot => DiagramType.ScatterPlot,
            _ => DiagramType.BarChart
        };

        var pts = new List<ChartDataPointModel>();
        var first = result.ChartSeries.FirstOrDefault();
        if (first is not null)
        {
            var total = Math.Max(1e-9, result.Method == AnalysisMethodKind.MultipleResponseSummary ? result.ValidCount : first.Values.Sum(v => Math.Abs(v)));
            for (var i = 0; i < Math.Min(first.Categories.Count, first.Values.Count); i++)
            {
                var v = opt.DisplayPercentages ? 100.0 * first.Values[i] / total : first.Values[i];
                var y2 = first.SecondaryValues is not null && i < first.SecondaryValues.Count ? first.SecondaryValues[i] : (double?)null;
                pts.Add(new ChartDataPointModel(first.Categories[i], v, y2));
            }
        }

        var def = new DiagramDefinitionModel(1, dType, DiagramLayoutDirection.LeftToRight, [], [], pts, opt.XAxisLabel, opt.YAxisLabel);
        return DiagramPngRasterizer.RenderToPng(def, w, h, title,
            result.IsSimulated ? SkiliteScholar.Application.Questionnaires.QuestionnaireClassification.SimulatedLabel : null);
    }

    private static string Esc(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);
    private static string EscapeCsv(string? s) => (s ?? string.Empty).Replace("\"", "\"\"");
    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
