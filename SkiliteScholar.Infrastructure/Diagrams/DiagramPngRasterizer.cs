using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Domain.Diagrams;

namespace SkiliteScholar.Infrastructure.Diagrams;

/// <summary>
/// Deterministic, offline, zero-dependency RGBA PNG rasterizer for Skilite Scholar diagrams &amp; charts.
/// Renders crisp shapes, directional arrows with arrowheads, UML compartments, stick-figure actors,
/// sequence lifelines, chart bars/lines/pie slices/axes/legends, AND readable bitmap typography for every
/// node label, attribute, method, relationship label, message, axis label, and legend item.
/// </summary>
internal static class DiagramPngRasterizer
{
    private readonly record struct Rgba(byte R, byte G, byte B, byte A = 255);

    private static readonly Rgba White = new(255, 255, 255);
    private static readonly Rgba Navy = new(20, 34, 56);
    private static readonly Rgba AccentBlue = new(37, 99, 235);
    private static readonly Rgba SlateText = new(15, 23, 42);
    private static readonly Rgba MutedText = new(71, 85, 105);
    private static readonly Rgba BorderSlate = new(51, 65, 85);
    private static readonly Rgba SoftSurface = new(248, 250, 252);
    private static readonly Rgba SoftBlue = new(239, 246, 255);
    private static readonly Rgba SoftAmber = new(254, 249, 195);
    private static readonly Rgba AmberStroke = new(180, 83, 9);
    private static readonly Rgba LightGray = new(203, 213, 225);

    private static readonly Rgba[] ChartPalette =
    [
        new(37, 99, 235),
        new(20, 34, 56),
        new(14, 165, 233),
        new(22, 163, 74),
        new(217, 119, 6),
        new(124, 58, 237)
    ];

    public static byte[] RenderToPng(DiagramDefinitionModel def, int width, int height, string? chartHeading = null, string? chartWarning = null)
    {
        if (width <= 0 || height <= 0 || width > 16384 || height > 16384 || (long)width * height > 16_000_000)
            throw new InvalidOperationException("Diagram exceeds the local PNG pixel budget; retain SVG or split the layout.");
        var w = width;
        var h = height;
        var canvas = new PixelCanvas(w, h);
        canvas.Fill(White);
        canvas.DrawRectOutline(0, 0, w - 1, h - 1, LightGray, 2);

        if (def.DiagramType == DiagramType.GanttChart)
        {
            DrawGantt(canvas, def);
        }
        else if (IsChartType(def.DiagramType))
        {
            DrawChart(canvas, def, chartHeading is null ? 36 : 76);
            if (chartHeading is not null) canvas.DrawTextCentered(chartHeading, w / 2, 12, Navy, 1, w - 24);
            if (chartWarning is not null) canvas.DrawTextCentered(chartWarning, w / 2, 30, SlateText, 1, w - 24);
        }
        else if (def.DiagramType == DiagramType.UmlSequence)
        {
            DrawSequence(canvas, def);
        }
        else
        {
            DrawGraph(canvas, def);
        }

        return EncodePng(canvas);
    }

    private static void DrawGraph(PixelCanvas c, DiagramDefinitionModel def)
    {
        var isLr = def.LayoutDirection == DiagramLayoutDirection.LeftToRight;
        const int nodeW = 210;
        const int nodeH = 74;
        const int gapX = 70;
        const int gapY = 64;
        const int pad = 44;

        var cols = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(def.Nodes.Count)));
        if (isLr && def.Nodes.Count <= 5) cols = def.Nodes.Count;
        if (!isLr && def.Nodes.Count <= 4) cols = 1;

        var positions = new Dictionary<string, (int X, int Y, int W, int H)>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < def.Nodes.Count; i++)
        {
            var n = def.Nodes[i];
            var extraH = ((n.Attributes?.Count ?? 0) + (n.Methods?.Count ?? 0)) * 16;
            var nh = Math.Max(nodeH, nodeH + extraH);
            var col = n.ColumnHint ?? (i % cols);
            var row = n.RowHint ?? (i / cols);
            var x = pad + col * (nodeW + gapX);
            var y = pad + row * (nodeH + 45 + gapY);
            positions[n.Id] = (x, y, nodeW, nh);
        }

        // UML Use Case system boundary
        if (def.DiagramType == DiagramType.UmlUseCase)
        {
            var bx = pad + nodeW + 30;
            var bw = Math.Max(200, c.Width - pad - bx);
            c.FillRect(bx, pad - 16, bw, c.Height - pad * 2 + 32, SoftSurface);
            c.DrawRectOutline(bx, pad - 16, bw, c.Height - pad * 2 + 32, LightGray, 2);
        }

        // Draw directional edges with arrowheads and crisp labels
        foreach (var e in def.Edges)
        {
            if (!positions.TryGetValue(e.FromNodeId, out var a) || !positions.TryGetValue(e.ToNodeId, out var b)) continue;
            var (x1, y1, x2, y2) = ComputeEdgeEndpoints(a, b);
            c.DrawArrow(x1, y1, x2, y2, BorderSlate, dashed: e.RelationKind == "dashed");

            if (!string.IsNullOrWhiteSpace(e.Label))
            {
                var mx = (x1 + x2) / 2;
                var my = (y1 + y2) / 2 - 12;
                var textW = MeasureTextWidth(e.Label, scale: 1) + 10;
                c.FillRect(mx - textW / 2, my - 2, textW, 13, White);
                c.DrawTextCentered(e.Label, mx, my + 1, MutedText, scale: 1, maxWidth: 160);
            }
            if (!string.IsNullOrWhiteSpace(e.SourceMultiplicity))
            {
                var sx = x1 + (int)((x2 - x1) * 0.22);
                var sy = y1 + (int)((y2 - y1) * 0.22) - 10;
                c.FillRect(sx - 16, sy - 2, 32, 12, White);
                c.DrawTextCentered(e.SourceMultiplicity, sx, sy, Navy, scale: 1, maxWidth: 30);
            }
            if (!string.IsNullOrWhiteSpace(e.TargetMultiplicity))
            {
                var tx = x1 + (int)((x2 - x1) * 0.78);
                var ty = y1 + (int)((y2 - y1) * 0.78) - 10;
                c.FillRect(tx - 16, ty - 2, 32, 12, White);
                c.DrawTextCentered(e.TargetMultiplicity, tx, ty, Navy, scale: 1, maxWidth: 30);
            }
        }

        // Draw nodes with notation-appropriate geometry and full readable labels
        foreach (var n in def.Nodes)
        {
            var (x, y, w, h) = positions[n.Id];
            if (n.Shape == "actor")
            {
                var cx = x + w / 2;
                c.DrawCircleOutline(cx, y + 16, 10, Navy, 2);
                c.DrawLine(cx, y + 26, cx, y + 50, Navy, 2);
                c.DrawLine(cx - 16, y + 34, cx + 16, y + 34, Navy, 2);
                c.DrawLine(cx, y + 50, cx - 14, y + 66, Navy, 2);
                c.DrawLine(cx, y + 50, cx + 14, y + 66, Navy, 2);
                c.DrawTextCentered(n.Label, cx, y + h + 4, SlateText, scale: 2, maxWidth: w + 20);
            }
            else if (n.Shape == "oval")
            {
                c.FillEllipse(x + w / 2, y + h / 2, w / 2, h / 2, SoftBlue);
                c.DrawEllipseOutline(x + w / 2, y + h / 2, w / 2, h / 2, Navy, 2);
                DrawNodeLabelBlock(c, n, x, y, w, h);
            }
            else if (n.Shape == "diamond")
            {
                c.FillDiamond(x + w / 2, y + h / 2, w / 2, h / 2, SoftAmber);
                c.DrawLine(x + w / 2, y, x + w, y + h / 2, AmberStroke, 2);
                c.DrawLine(x + w, y + h / 2, x + w / 2, y + h, AmberStroke, 2);
                c.DrawLine(x + w / 2, y + h, x, y + h / 2, AmberStroke, 2);
                c.DrawLine(x, y + h / 2, x + w / 2, y, AmberStroke, 2);
                c.DrawTextCentered(n.Label, x + w / 2, y + h / 2 - 5, SlateText, scale: 1, maxWidth: w - 34);
            }
            else if (n.Shape == "cylinder")
            {
                c.FillRect(x, y + 10, w, h - 20, SoftBlue);
                c.FillEllipse(x + w / 2, y + 10, w / 2, 10, new(219, 234, 254));
                c.FillEllipse(x + w / 2, y + h - 10, w / 2, 10, SoftBlue);
                c.DrawLine(x, y + 10, x, y + h - 10, Navy, 2);
                c.DrawLine(x + w, y + 10, x + w, y + h - 10, Navy, 2);
                c.DrawEllipseOutline(x + w / 2, y + 10, w / 2, 10, Navy, 2);
                c.DrawEllipseOutline(x + w / 2, y + h - 10, w / 2, 10, Navy, 2);
                DrawNodeLabelBlock(c, n, x, y + 8, w, h - 14);
            }
            else if (n.Shape == "datastore")
            {
                c.FillRect(x, y, w, h, SoftSurface);
                c.DrawLine(x, y, x + w, y, Navy, 2);
                c.DrawLine(x, y + h, x + w, y + h, Navy, 2);
                c.DrawLine(x, y, x, y + h, Navy, 2);
                DrawNodeLabelBlock(c, n, x, y, w, h);
            }
            else if (n.Shape is "class" or "entity")
            {
                c.FillRect(x, y, w, h, White);
                c.FillRect(x, y, w, 30, Navy);
                c.DrawRectOutline(x, y, w, h, Navy, 2);
                c.DrawTextCentered(n.Label, x + w / 2, y + 10, White, scale: 1, maxWidth: w - 12);

                var ty = y + 38;
                foreach (var attr in n.Attributes ?? [])
                {
                    c.DrawTextLeft(attr, x + 8, ty, SlateText, scale: 1, maxWidth: w - 16);
                    ty += 14;
                }
                if (n.Methods is { Count: > 0 })
                {
                    c.DrawLine(x, ty - 4, x + w, ty - 4, LightGray, 1);
                    ty += 2;
                    foreach (var m in n.Methods)
                    {
                        c.DrawTextLeft(m, x + 8, ty, MutedText, scale: 1, maxWidth: w - 16);
                        ty += 14;
                    }
                }
            }
            else
            {
                c.FillRect(x, y, w, h, SoftSurface);
                c.DrawRectOutline(x, y, w, h, Navy, 2);
                DrawNodeLabelBlock(c, n, x, y, w, h);
            }
        }
    }

    private static void DrawNodeLabelBlock(PixelCanvas c, DiagramNodeModel n, int x, int y, int w, int h)
    {
        if (!string.IsNullOrWhiteSpace(n.SubtitleOrStereotype))
        {
            c.DrawTextCentered(n.SubtitleOrStereotype, x + w / 2, y + 14, AccentBlue, scale: 1, maxWidth: w - 14);
            c.DrawTextCentered(n.Label, x + w / 2, y + 34, SlateText, scale: 1, maxWidth: w - 14);
        }
        else
        {
            c.DrawTextCentered(n.Label, x + w / 2, y + h / 2 - 4, SlateText, scale: 1, maxWidth: w - 14);
        }
    }

    private static void DrawSequence(PixelCanvas c, DiagramDefinitionModel def)
    {
        const int colW = 190;
        const int pad = 40;
        var xMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < def.Nodes.Count; i++)
        {
            var n = def.Nodes[i];
            var cx = pad + i * colW + colW / 2;
            xMap[n.Id] = cx;
            if (string.Equals(n.Shape, "actor", StringComparison.OrdinalIgnoreCase))
            {
                c.DrawCircleOutline(cx, 22, 9, Navy, 2);
                c.DrawLine(cx, 31, cx, 49, Navy, 2);
                c.DrawLine(cx - 12, 38, cx + 12, 38, Navy, 2);
                c.DrawLine(cx, 49, cx - 10, 60, Navy, 2);
                c.DrawLine(cx, 49, cx + 10, 60, Navy, 2);
                c.DrawTextCentered(n.Label, cx, 64, Navy, scale: 1, maxWidth: 132);
                c.DrawLine(cx, 78, cx, c.Height - 48, LightGray, 2, dashed: true);
            }
            else
            {
                c.FillRect(cx - 72, 24, 144, 38, Navy);
                c.DrawTextCentered(n.Label, cx, 39, White, scale: 1, maxWidth: 132);
                c.DrawLine(cx, 62, cx, c.Height - 48, LightGray, 2, dashed: true);
            }
            c.FillRect(cx - 60, c.Height - 44, 120, 24, SoftSurface);
            c.DrawRectOutline(cx - 60, c.Height - 44, 120, 24, LightGray, 1);
            c.DrawTextCentered(n.Label, cx, c.Height - 36, SlateText, scale: 1, maxWidth: 112);
        }

        var y = 108;
        foreach (var e in def.Edges)
        {
            if (xMap.TryGetValue(e.FromNodeId, out var x1) && xMap.TryGetValue(e.ToNodeId, out var x2))
            {
                c.FillRect(x2 - 5, y - 4, 10, 26, SoftBlue);
                c.DrawRectOutline(x2 - 5, y - 4, 10, 26, AccentBlue, 1);
                if (x1 == x2)
                {
                    c.DrawLine(x1, y, x1 + 38, y, Navy, 2, dashed: e.RelationKind == "dashed");
                    c.DrawLine(x1 + 38, y, x1 + 38, y + 20, Navy, 2, dashed: e.RelationKind == "dashed");
                    c.DrawArrow(x1 + 38, y + 20, x1 + 6, y + 20, Navy, dashed: e.RelationKind == "dashed");
                    if (!string.IsNullOrWhiteSpace(e.Label))
                    {
                        c.DrawTextLeft(e.Label, x1 + 10, y - 14, SlateText, scale: 1, maxWidth: 140);
                    }
                }
                else
                {
                    c.DrawArrow(x1, y, x2, y, Navy, dashed: e.RelationKind == "dashed");
                    if (!string.IsNullOrWhiteSpace(e.Label))
                    {
                        var mx = (x1 + x2) / 2;
                        var tw = MeasureTextWidth(e.Label, scale: 1) + 10;
                        c.FillRect(mx - tw / 2, y - 16, tw, 13, White);
                        c.DrawTextCentered(e.Label, mx, y - 14, SlateText, scale: 1, maxWidth: Math.Abs(x2 - x1) + 40);
                    }
                }
                y += 50;
            }
        }
    }

    private static void DrawGantt(PixelCanvas canvas, DiagramDefinitionModel definition)
    {
        var layout = GanttTimelineLayout.Create(definition);
        canvas.FillRect(0, 0, canvas.Width, 48, Navy);
        canvas.DrawTextLeft(definition.YAxisLabel ?? "Activities", 14, 18, White, 1, GanttTimelineLayout.Left - 20);
        canvas.DrawTextCentered(definition.XAxisLabel ?? "Elapsed weeks", GanttTimelineLayout.Left + layout.PlotWidth / 2, 10, White, 1, layout.PlotWidth);
        var ticks = (int)Math.Clamp(Math.Ceiling(layout.Range), 1, 12);
        for (var tick = 0; tick <= ticks; tick++)
        {
            var week = layout.Minimum + tick * layout.Range / ticks;
            var x = layout.X(week);
            canvas.DrawLine(x, 48, x, canvas.Height - GanttTimelineLayout.Bottom, LightGray, 1);
            canvas.DrawTextCentered($"W{week:G3}", x, 30, White, 1, 48);
        }
        for (var i = 0; i < layout.Points.Count; i++)
        {
            var point = layout.Points[i];
            var top = layout.RowTops[i];
            var height = layout.RowHeights[i];
            var center = top + height / 2;
            if (i % 2 == 1) canvas.FillRect(8, top, canvas.Width - 16, height, SoftSurface);
            for (var line = 0; line < layout.Labels[i].Count; line++)
                canvas.DrawTextLeft(layout.Labels[i][line], 16, center - layout.Labels[i].Count * 7 + line * 14 + 3, SlateText, 1, GanttTimelineLayout.Left - 22);
            var hex = layout.Color(i);
            var color = new Rgba(Convert.ToByte(hex.Substring(1, 2), 16), Convert.ToByte(hex.Substring(3, 2), 16), Convert.ToByte(hex.Substring(5, 2), 16));
            var start = point.SecondaryValue!.Value;
            var x = layout.X(start);
            var width = layout.BarWidth(point.Value);
            if (point.SeriesName == "milestone") canvas.FillDiamond(x, center, 9, 9, color);
            else
            {
                canvas.FillRect(x, center - 10, width, 20, color);
                var text = $"W{start:G3}-W{start + point.Value:G3}";
                var textRight = Math.Min(canvas.Width - 12, x + width + 76);
                var textTop = width >= 90 ? center - 3 : top + height - 9;
                if (width >= 90) textRight = x + width - 4;
                canvas.DrawTextLeft(text, textRight - MeasureTextWidth(text, 1), textTop,
                    width >= 90 ? White : MutedText, 1, 100);
            }
        }
    }

    private static void DrawChart(PixelCanvas c, DiagramDefinitionModel def, int top = 36)
    {
        const int left = 72, right = 40, bottom = 68;
        var plotW = c.Width - left - right;
        var plotH = c.Height - top - bottom;
        var pts = def.ChartPoints ?? [];
        var maxVal = Math.Max(1.0, pts.Max(p => p.Value));

        if (def.DiagramType == DiagramType.PieChart)
        {
            var total = Math.Max(0.0001, pts.Sum(p => p.Value));
            double startAngle = -Math.PI / 2;
            const int cx = 240, cy = 205, radius = 132;
            for (var i = 0; i < pts.Count; i++)
            {
                var sweep = pts[i].Value / total * 2 * Math.PI;
                var color = ChartPalette[i % ChartPalette.Length];
                c.FillPieSlice(cx, cy, radius, startAngle, startAngle + sweep, color);
                startAngle += sweep;

                // Legend entry with crisp text label and value
                var ly = 66 + i * 26;
                c.FillRect(430, ly, 14, 14, color);
                c.DrawTextLeft($"{pts[i].Label} ({pts[i].Value:G4})", 452, ly + 3, SlateText, scale: 1, maxWidth: c.Width - 462);
            }
            return;
        }

        // Axes + labels
        c.DrawLine(left, top, left, top + plotH, BorderSlate, 2);
        c.DrawLine(left, top + plotH, left + plotW, top + plotH, BorderSlate, 2);
        if (!string.IsNullOrWhiteSpace(def.XAxisLabel))
            c.DrawTextCentered(def.XAxisLabel, left + plotW / 2, c.Height - 20, MutedText, scale: 1, maxWidth: plotW);
        if (!string.IsNullOrWhiteSpace(def.YAxisLabel))
            c.DrawTextLeft(def.YAxisLabel, 12, 12, MutedText, scale: 1, maxWidth: 260);

        var step = plotW / Math.Max(1, pts.Count);
        int? prevX = null, prevY = null;
        for (var i = 0; i < pts.Count; i++)
        {
            var pt = pts[i];
            var barH = (int)Math.Round(pt.Value / maxVal * (plotH - 24));
            var cx = left + i * step + step / 2;
            var y = top + plotH - barH;
            var color = ChartPalette[i % ChartPalette.Length];

            if (def.DiagramType is DiagramType.BarChart or DiagramType.GanttChart)
            {
                var bw = Math.Max(22, step - 26);
                c.FillRect(cx - bw / 2, y, bw, barH, color);
            }
            else
            {
                c.FillCircle(cx, y, 5, color);
                if (def.DiagramType == DiagramType.LineChart && prevX.HasValue && prevY.HasValue)
                {
                    c.DrawLine(prevX.Value, prevY.Value, cx, y, AccentBlue, 2);
                }
                prevX = cx;
                prevY = y;
            }

            c.DrawTextCentered($"{pt.Value:G4}", cx, Math.Max(top + 2, y - 14), SlateText, scale: 1, maxWidth: step);
            c.DrawTextCentered(pt.Label, cx, top + plotH + 10, MutedText, scale: 1, maxWidth: step - 4);
        }
    }

    private static (int X1, int Y1, int X2, int Y2) ComputeEdgeEndpoints((int X, int Y, int W, int H) a, (int X, int Y, int W, int H) b)
    {
        var acx = a.X + a.W / 2;
        var acy = a.Y + a.H / 2;
        var bcx = b.X + b.W / 2;
        var bcy = b.Y + b.H / 2;

        if (Math.Abs(bcx - acx) >= Math.Abs(bcy - acy))
        {
            return bcx >= acx
                ? (a.X + a.W, acy, b.X, bcy)
                : (a.X, acy, b.X + b.W, bcy);
        }
        return bcy >= acy
            ? (acx, a.Y + a.H, bcx, b.Y)
            : (acx, a.Y, bcx, b.Y + b.H);
    }

    private static bool IsChartType(DiagramType t) =>
        t is DiagramType.BarChart or DiagramType.LineChart or DiagramType.PieChart or DiagramType.ScatterPlot or DiagramType.GanttChart;

    private static int MeasureTextWidth(string text, int scale) => text.Length * 6 * scale;

    private sealed class PixelCanvas(int width, int height)
    {
        public int Width { get; } = width;
        public int Height { get; } = height;
        public byte[] RawRows { get; } = new byte[height * (1 + width * 4)];

        public void Fill(Rgba c)
        {
            for (var y = 0; y < Height; y++)
            {
                var row = y * (1 + Width * 4);
                RawRows[row] = 0;
                for (var x = 0; x < Width; x++)
                {
                    var p = row + 1 + x * 4;
                    RawRows[p] = c.R; RawRows[p + 1] = c.G; RawRows[p + 2] = c.B; RawRows[p + 3] = c.A;
                }
            }
        }

        public void SetPixel(int x, int y, Rgba c)
        {
            if (x < 0 || y < 0 || x >= Width || y >= Height) return;
            var p = y * (1 + Width * 4) + 1 + x * 4;
            RawRows[p] = c.R; RawRows[p + 1] = c.G; RawRows[p + 2] = c.B; RawRows[p + 3] = c.A;
        }

        public void FillRect(int x, int y, int w, int h, Rgba c)
        {
            for (var yy = Math.Max(0, y); yy < Math.Min(Height, y + h); yy++)
                for (var xx = Math.Max(0, x); xx < Math.Min(Width, x + w); xx++)
                    SetPixel(xx, yy, c);
        }

        public void DrawRectOutline(int x, int y, int w, int h, Rgba c, int thickness)
        {
            FillRect(x, y, w, thickness, c);
            FillRect(x, y + h - thickness, w, thickness, c);
            FillRect(x, y, thickness, h, c);
            FillRect(x + w - thickness, y, thickness, h, c);
        }

        public void DrawLine(int x0, int y0, int x1, int y1, Rgba c, int thickness = 1, bool dashed = false)
        {
            var dx = Math.Abs(x1 - x0);
            var dy = Math.Abs(y1 - y0);
            var sx = x0 < x1 ? 1 : -1;
            var sy = y0 < y1 ? 1 : -1;
            var err = dx - dy;
            var step = 0;

            while (true)
            {
                if (!dashed || (step / 6) % 2 == 0)
                {
                    FillRect(x0 - thickness / 2, y0 - thickness / 2, thickness, thickness, c);
                }
                if (x0 == x1 && y0 == y1) break;
                var e2 = 2 * err;
                if (e2 > -dy) { err -= dy; x0 += sx; }
                if (e2 < dx) { err += dx; y0 += sy; }
                step++;
            }
        }

        public void DrawArrow(int x1, int y1, int x2, int y2, Rgba c, bool dashed = false)
        {
            DrawLine(x1, y1, x2, y2, c, 2, dashed);
            var angle = Math.Atan2(y2 - y1, x2 - x1);
            const double headLen = 10.0;
            var ax = x2 - (int)Math.Round(headLen * Math.Cos(angle - Math.PI / 6));
            var ay = y2 - (int)Math.Round(headLen * Math.Sin(angle - Math.PI / 6));
            var bx = x2 - (int)Math.Round(headLen * Math.Cos(angle + Math.PI / 6));
            var by = y2 - (int)Math.Round(headLen * Math.Sin(angle + Math.PI / 6));
            DrawLine(x2, y2, ax, ay, c, 2);
            DrawLine(x2, y2, bx, by, c, 2);
        }

        public void FillCircle(int cx, int cy, int r, Rgba c)
        {
            for (var y = -r; y <= r; y++)
                for (var x = -r; x <= r; x++)
                    if (x * x + y * y <= r * r) SetPixel(cx + x, cy + y, c);
        }

        public void DrawCircleOutline(int cx, int cy, int r, Rgba c, int thickness)
        {
            for (var deg = 0; deg < 360; deg += 2)
            {
                var rad = deg * Math.PI / 180.0;
                FillRect(cx + (int)Math.Round(r * Math.Cos(rad)), cy + (int)Math.Round(r * Math.Sin(rad)), thickness, thickness, c);
            }
        }

        public void FillEllipse(int cx, int cy, int rx, int ry, Rgba c)
        {
            if (rx <= 0 || ry <= 0) return;
            for (var y = -ry; y <= ry; y++)
                for (var x = -rx; x <= rx; x++)
                    if ((x * x) / (double)(rx * rx) + (y * y) / (double)(ry * ry) <= 1.0)
                        SetPixel(cx + x, cy + y, c);
        }

        public void DrawEllipseOutline(int cx, int cy, int rx, int ry, Rgba c, int thickness)
        {
            for (var deg = 0; deg < 360; deg++)
            {
                var rad = deg * Math.PI / 180.0;
                FillRect(cx + (int)Math.Round(rx * Math.Cos(rad)), cy + (int)Math.Round(ry * Math.Sin(rad)), thickness, thickness, c);
            }
        }

        public void FillDiamond(int cx, int cy, int rx, int ry, Rgba c)
        {
            for (var y = -ry; y <= ry; y++)
                for (var x = -rx; x <= rx; x++)
                    if (Math.Abs(x) / (double)rx + Math.Abs(y) / (double)ry <= 1.0)
                        SetPixel(cx + x, cy + y, c);
        }

        public void FillPieSlice(int cx, int cy, int r, double startAngle, double endAngle, Rgba c)
        {
            for (var y = -r; y <= r; y++)
            {
                for (var x = -r; x <= r; x++)
                {
                    if (x * x + y * y > r * r) continue;
                    var a = Math.Atan2(y, x);
                    while (a < startAngle) a += 2 * Math.PI;
                    if (a <= endAngle) SetPixel(cx + x, cy + y, c);
                }
            }
        }

        public void DrawTextCentered(string text, int centerX, int topY, Rgba color, int scale, int maxWidth)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var maxChars = Math.Max(3, maxWidth / (6 * scale));
            var display = text.Length > maxChars ? text[..(maxChars - 1)] + "." : text;
            var startX = centerX - (display.Length * 6 * scale) / 2;
            DrawTextLeft(display, startX, topY, color, scale, maxWidth);
        }

        public void DrawTextLeft(string text, int startX, int topY, Rgba color, int scale, int maxWidth)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var maxChars = Math.Max(3, maxWidth / (6 * scale));
            var display = text.Length > maxChars ? text[..(maxChars - 1)] + "." : text;
            var x = startX;
            foreach (var ch in display)
            {
                var glyph = GetGlyph5x7(char.ToUpperInvariant(ch));
                for (var row = 0; row < 7; row++)
                {
                    var bits = glyph[row];
                    for (var col = 0; col < 5; col++)
                    {
                        if ((bits & (1 << (4 - col))) != 0)
                        {
                            FillRect(x + col * scale, topY + row * scale, scale, scale, color);
                        }
                    }
                }
                x += 6 * scale;
            }
        }
    }

    private static byte[] GetGlyph5x7(char ch) => ch switch
    {
        'A' => [0x0E, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11],
        'B' => [0x1E, 0x11, 0x11, 0x1E, 0x11, 0x11, 0x1E],
        'C' => [0x0E, 0x11, 0x10, 0x10, 0x10, 0x11, 0x0E],
        'D' => [0x1C, 0x12, 0x11, 0x11, 0x11, 0x12, 0x1C],
        'E' => [0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x1F],
        'F' => [0x1F, 0x10, 0x10, 0x1E, 0x10, 0x10, 0x10],
        'G' => [0x0E, 0x11, 0x10, 0x17, 0x11, 0x11, 0x0F],
        'H' => [0x11, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x11],
        'I' => [0x0E, 0x04, 0x04, 0x04, 0x04, 0x04, 0x0E],
        'J' => [0x07, 0x02, 0x02, 0x02, 0x12, 0x12, 0x0C],
        'K' => [0x11, 0x12, 0x14, 0x18, 0x14, 0x12, 0x11],
        'L' => [0x10, 0x10, 0x10, 0x10, 0x10, 0x10, 0x1F],
        'M' => [0x11, 0x1B, 0x15, 0x15, 0x11, 0x11, 0x11],
        'N' => [0x11, 0x19, 0x15, 0x13, 0x11, 0x11, 0x11],
        'O' => [0x0E, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E],
        'P' => [0x1E, 0x11, 0x11, 0x1E, 0x10, 0x10, 0x10],
        'Q' => [0x0E, 0x11, 0x11, 0x11, 0x15, 0x12, 0x0D],
        'R' => [0x1E, 0x11, 0x11, 0x1E, 0x14, 0x12, 0x11],
        'S' => [0x0F, 0x10, 0x10, 0x0E, 0x01, 0x01, 0x1E],
        'T' => [0x1F, 0x04, 0x04, 0x04, 0x04, 0x04, 0x04],
        'U' => [0x11, 0x11, 0x11, 0x11, 0x11, 0x11, 0x0E],
        'V' => [0x11, 0x11, 0x11, 0x11, 0x11, 0x0A, 0x04],
        'W' => [0x11, 0x11, 0x11, 0x15, 0x15, 0x1B, 0x11],
        'X' => [0x11, 0x11, 0x0A, 0x04, 0x0A, 0x11, 0x11],
        'Y' => [0x11, 0x11, 0x0A, 0x04, 0x04, 0x04, 0x04],
        'Z' => [0x1F, 0x01, 0x02, 0x04, 0x08, 0x10, 0x1F],
        '0' => [0x0E, 0x11, 0x13, 0x15, 0x19, 0x11, 0x0E],
        '1' => [0x04, 0x0C, 0x04, 0x04, 0x04, 0x04, 0x0E],
        '2' => [0x0E, 0x11, 0x01, 0x02, 0x04, 0x08, 0x1F],
        '3' => [0x1E, 0x01, 0x01, 0x0E, 0x01, 0x01, 0x1E],
        '4' => [0x02, 0x06, 0x0A, 0x12, 0x1F, 0x02, 0x02],
        '5' => [0x1F, 0x10, 0x1E, 0x01, 0x01, 0x11, 0x0E],
        '6' => [0x06, 0x08, 0x10, 0x1E, 0x11, 0x11, 0x0E],
        '7' => [0x1F, 0x01, 0x02, 0x04, 0x08, 0x08, 0x08],
        '8' => [0x0E, 0x11, 0x11, 0x0E, 0x11, 0x11, 0x0E],
        '9' => [0x0E, 0x11, 0x11, 0x0F, 0x01, 0x02, 0x0C],
        '.' => [0x00, 0x00, 0x00, 0x00, 0x00, 0x0C, 0x0C],
        ',' => [0x00, 0x00, 0x00, 0x00, 0x00, 0x04, 0x08],
        ':' => [0x00, 0x0C, 0x0C, 0x00, 0x0C, 0x0C, 0x00],
        '-' => [0x00, 0x00, 0x00, 0x1F, 0x00, 0x00, 0x00],
        '+' => [0x00, 0x04, 0x04, 0x1F, 0x04, 0x04, 0x00],
        '/' => [0x01, 0x02, 0x02, 0x04, 0x08, 0x08, 0x10],
        '(' => [0x02, 0x04, 0x08, 0x08, 0x08, 0x04, 0x02],
        ')' => [0x08, 0x04, 0x02, 0x02, 0x02, 0x04, 0x08],
        '<' => [0x02, 0x04, 0x08, 0x10, 0x08, 0x04, 0x02],
        '>' => [0x08, 0x04, 0x02, 0x01, 0x02, 0x04, 0x08],
        '_' => [0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x1F],
        '&' => [0x0C, 0x12, 0x14, 0x08, 0x15, 0x12, 0x0D],
        '*' => [0x00, 0x04, 0x15, 0x0E, 0x15, 0x04, 0x00],
        '%' => [0x19, 0x1A, 0x02, 0x04, 0x08, 0x0B, 0x13],
        '#' => [0x0A, 0x0A, 0x1F, 0x0A, 0x1F, 0x0A, 0x0A],
        '=' => [0x00, 0x00, 0x1F, 0x00, 0x1F, 0x00, 0x00],
        '?' => [0x0E, 0x11, 0x01, 0x02, 0x04, 0x00, 0x04],
        '[' => [0x0E, 0x08, 0x08, 0x08, 0x08, 0x08, 0x0E],
        ']' => [0x0E, 0x02, 0x02, 0x02, 0x02, 0x02, 0x0E],
        _ => [0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]
    };

    private static byte[] EncodePng(PixelCanvas canvas)
    {
        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), canvas.Width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), canvas.Height);
        ihdr[8] = 8;
        ihdr[9] = 6;
        WriteChunk(ms, "IHDR", ihdr);

        byte[] compressed;
        using (var cms = new MemoryStream())
        {
            using (var zlib = new ZLibStream(cms, CompressionLevel.Fastest, leaveOpen: true))
            {
                zlib.Write(canvas.RawRows, 0, canvas.RawRows.Length);
            }
            compressed = cms.ToArray();
        }
        WriteChunk(ms, "IDAT", compressed);
        WriteChunk(ms, "IEND", []);
        return ms.ToArray();
    }

    private static void WriteChunk(Stream s, string type, byte[] data)
    {
        var len = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        s.Write(len);
        var tb = Encoding.ASCII.GetBytes(type);
        s.Write(tb);
        s.Write(data);

        uint crc = 0xFFFFFFFF;
        foreach (var b in tb) { crc ^= b; for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1; }
        foreach (var b in data) { crc ^= b; for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1; }
        var cb = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(cb, ~crc);
        s.Write(cb);
    }
}
