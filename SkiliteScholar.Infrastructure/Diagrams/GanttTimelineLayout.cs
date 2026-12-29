using System.Globalization;
using System.Text.RegularExpressions;
using SkiliteScholar.Application.Diagrams;

namespace SkiliteScholar.Infrastructure.Diagrams;

internal sealed record GanttTimelineLayout(IReadOnlyList<ChartDataPointModel> Points,
    IReadOnlyList<IReadOnlyList<string>> Labels, IReadOnlyList<int> RowTops, IReadOnlyList<int> RowHeights,
    double Minimum, double Range, int Height)
{
    public const int Width = 840, Left = 210, Right = 36, Top = 56, Bottom = 42;
    public int PlotWidth => Width - Left - Right;
    public int X(double week) => Left + (int)Math.Round((week - Minimum) / Range * PlotWidth);
    public int BarWidth(double duration) => Math.Max(2, (int)Math.Round(duration / Range * PlotWidth));
    private static readonly string[] Palette = ["#2563EB", "#0EA5E9", "#16A34A", "#D97706", "#7C3AED", "#142238"];

    public string Color(int index)
    {
        var point = Points[index];
        if (point.ColorHex is { } color && Regex.IsMatch(color, @"^#[0-9A-Fa-f]{6}$")) return color;
        return point.SeriesName == "milestone" ? "#D97706" : Palette[index % Palette.Length];
    }

    public static GanttTimelineLayout Create(DiagramDefinitionModel definition)
    {
        var cursor = 0.0;
        var points = (definition.ChartPoints ?? []).Select(point =>
        {
            var start = point.SecondaryValue ?? cursor;
            cursor = start + point.Value;
            return point with { SecondaryValue = start };
        }).ToArray();
        var labels = points.Select(point => Wrap(point.Label)).ToArray();
        var rowTops = new List<int>();
        var heights = new List<int>();
        var position = Top;
        foreach (var lines in labels)
        {
            rowTops.Add(position);
            var height = Math.Max(38, lines.Count * 14 + 12);
            heights.Add(height);
            position += height;
        }
        var minimum = Math.Min(0, Math.Floor(points.Min(point => point.SecondaryValue!.Value)));
        var maximum = Math.Max(minimum + 1, Math.Ceiling(points.Max(point => point.SecondaryValue!.Value + point.Value)));
        return new(points, labels, rowTops, heights, minimum, maximum - minimum, Math.Max(300, position + Bottom));
    }

    private static IReadOnlyList<string> Wrap(string label)
    {
        var words = Regex.Split(label.Trim(), @"\s+").SelectMany(word =>
        {
            var elements = new List<string>();
            var enumerator = StringInfo.GetTextElementEnumerator(word);
            while (enumerator.MoveNext()) elements.Add(enumerator.GetTextElement());
            return elements.Chunk(26).Select(chunk => string.Concat(chunk));
        });
        var lines = new List<string>();
        var current = "";
        foreach (var word in words)
        {
            if (current.Length > 0 && new StringInfo(current + " " + word).LengthInTextElements > 26)
            { lines.Add(current); current = ""; }
            current = current.Length == 0 ? word : current + " " + word;
        }
        if (current.Length > 0) lines.Add(current);
        return lines.Count == 0 ? [""] : lines;
    }
}
