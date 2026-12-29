using System.Globalization;
using System.Text.RegularExpressions;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Domain.Diagrams;

namespace SkiliteScholar.Infrastructure.Diagrams;

/// <summary>Parses supported explicit timing faithfully; unsupported scheduling semantics remain unrendered.</summary>
internal static class MermaidGanttParser
{
    private sealed record TaskSpec(string Id, string Label, string? Phase, string? Start, string End,
        string? PreviousId, bool Milestone, string? Color);

    public static DiagramDefinitionModel? Parse(string source, int maximumTasks)
    {
        var tasks = new List<TaskSpec>();
        string? phase = null;
        var dateFormat = "YYYY-MM-DD";
        foreach (var raw in source.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("%%", StringComparison.Ordinal)) continue;
            if (line.StartsWith("dateFormat ", StringComparison.OrdinalIgnoreCase)) { dateFormat = line[11..].Trim(); continue; }
            if (line.StartsWith("section ", StringComparison.OrdinalIgnoreCase)) { phase = line[8..].Trim(); continue; }
            if (line.Equals("gantt", StringComparison.OrdinalIgnoreCase) || line.StartsWith("title ", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("axisFormat ", StringComparison.OrdinalIgnoreCase) || line.StartsWith("tickInterval ", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("todayMarker ", StringComparison.OrdinalIgnoreCase)) continue;
            // Excluded working days and arbitrary directives must not be approximated by invented durations.
            var colon = line.IndexOf(':');
            if (colon <= 0) return null;
            var tokens = line[(colon + 1)..].Split(',').Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
            var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (tokens.Count > 0 && tokens[0] is "done" or "active" or "crit" or "milestone")
            { flags.Add(tokens[0]); tokens.RemoveAt(0); }
            if (tokens.Count is < 1 or > 3) return null;
            var id = tokens.Count == 3 ? tokens[0] : $"task_{tasks.Count + 1}";
            var start = tokens.Count >= 2 ? tokens[^2] : null;
            var end = tokens[^1];
            if (tasks.Any(t => t.Id.Equals(id, StringComparison.Ordinal))) return null;
            tasks.Add(new(id, line[..colon].Trim(), phase, start, end,
                tasks.LastOrDefault()?.Id, flags.Contains("milestone"),
                flags.Contains("crit") ? "#DC2626" : flags.Contains("done") ? "#16A34A" : null));
            if (tasks.Count > maximumTasks) return null;
        }
        if (tasks.Count == 0 || dateFormat is not ("YYYY-MM-DD" or "X")) return null;
        var ids = tasks.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var resolved = new Dictionary<string, (double Start, double End)>(StringComparer.Ordinal);
        var pending = tasks.ToList();
        var relativeRoot = tasks.Any(t => t.Start is null && t.PreviousId is null);
        var absoluteRoot = dateFormat != "X" && tasks.Any(t => t.Start is not null && !t.Start.StartsWith("after ", StringComparison.OrdinalIgnoreCase));
        if (relativeRoot && absoluteRoot) return null;
        while (pending.Count > 0)
        {
            var progress = false;
            foreach (var task in pending.ToArray())
            {
                double start;
                if (task.Start?.StartsWith("after ", StringComparison.OrdinalIgnoreCase) == true)
                {
                    var predecessors = task.Start[6..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (predecessors.Length == 0 || predecessors.Any(id => !ids.Contains(id))) return null;
                    if (predecessors.Any(id => !resolved.ContainsKey(id))) continue;
                    start = predecessors.Max(id => resolved[id].End);
                }
                else if (task.Start is not null)
                {
                    if (!TryDate(task.Start, dateFormat, out start)) return null;
                }
                else if (task.PreviousId is not null)
                {
                    if (!resolved.TryGetValue(task.PreviousId, out var previous)) continue;
                    start = previous.End;
                }
                else start = 0;

                double end;
                if (task.End.StartsWith("until ", StringComparison.OrdinalIgnoreCase))
                {
                    var targets = task.End[6..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (targets.Length == 0 || targets.Any(id => !ids.Contains(id))) return null;
                    if (targets.Any(id => !resolved.ContainsKey(id))) continue;
                    end = targets.Min(id => resolved[id].Start);
                }
                else if (!TryDuration(task.End, start, out end) && !TryDate(task.End, dateFormat, out end)) return null;
                if (!double.IsFinite(start) || !double.IsFinite(end) || end < start) return null;
                resolved[task.Id] = (start, end);
                pending.Remove(task);
                progress = true;
            }
            if (!progress) return null; // Unknown or cyclic relationships never receive fabricated coordinates.
        }
        var origin = dateFormat == "X" || !absoluteRoot ? 0 : resolved.Values.Min(t => t.Start);
        var points = tasks.Select(task =>
        {
            var timing = resolved[task.Id];
            // Mermaid locates duration-bearing milestones at the supplied interval midpoint.
            // Retain the interval above for dependency resolution; render the marker as one instant.
            var position = task.Milestone ? timing.Start + (timing.End - timing.Start) / 2 : timing.Start;
            return new ChartDataPointModel(task.Label, task.Milestone ? 0 : (timing.End - timing.Start) / 604800.0,
                SecondaryValue: (position - origin) / 604800.0,
                SeriesName: task.Milestone ? "milestone" : task.Phase, ColorHex: task.Color);
        }).ToArray();
        var axis = dateFormat == "X" || !absoluteRoot ? "Elapsed weeks" :
            $"Weeks from {DateTimeOffset.FromUnixTimeSeconds((long)origin):yyyy-MM-dd}";
        return new(1, DiagramType.GanttChart, DiagramLayoutDirection.LeftToRight, [], [], points, axis, "Activities");
    }

    private static bool TryDate(string token, string format, out double seconds)
    {
        seconds = 0;
        if (format == "X") return double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out seconds) && double.IsFinite(seconds);
        if (!DateTimeOffset.TryParseExact(token, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)) return false;
        seconds = date.ToUnixTimeSeconds();
        return true;
    }

    private static bool TryDuration(string token, double start, out double end)
    {
        end = 0;
        var match = Regex.Match(token, @"^(?<amount>\d+(?:\.\d+)?)(?<unit>ms|s|m|h|d|w|M|y)$");
        if (!match.Success || !double.TryParse(match.Groups["amount"].Value, CultureInfo.InvariantCulture, out var amount)) return false;
        var unit = match.Groups["unit"].Value;
        if (unit is "M" or "y")
        {
            if (amount != Math.Truncate(amount) || amount > int.MaxValue) return false;
            try
            {
                var date = DateTimeOffset.FromUnixTimeSeconds((long)start);
                end = (unit == "M" ? date.AddMonths((int)amount) : date.AddYears((int)amount)).ToUnixTimeSeconds();
                return true;
            }
            catch (ArgumentOutOfRangeException) { return false; }
        }
        var multiplier = unit switch { "ms" => 0.001, "s" => 1, "m" => 60, "h" => 3600, "d" => 86400, "w" => 604800, _ => 0 };
        end = start + amount * multiplier;
        return multiplier > 0 && double.IsFinite(end);
    }
}
