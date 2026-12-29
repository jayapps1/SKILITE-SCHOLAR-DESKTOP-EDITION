using System.Text.RegularExpressions;

namespace SkiliteScholar.Application.Writer;

public static class ProjectScheduleValidator
{
    public static IReadOnlyList<ProjectScheduleDependencyDto> Dependencies(ProjectScheduleItemDto item) =>
        (item.Dependencies ?? []).Concat(string.IsNullOrWhiteSpace(item.DependsOnTaskId)
            ? [] : new[] { new ProjectScheduleDependencyDto(item.DependsOnTaskId) }).Distinct().ToArray();

    public static bool TryRelativeBounds(ProjectScheduleItemDto item, out long startDay, out long endDay, out string unit, out bool spansPeriods)
    {
        startDay = endDay = 0;
        unit = "";
        spansPeriods = false;
        var match = Regex.Match(item.RelativePeriodLabel ?? "", @"^\s*(?<unit>weeks?|wks?|days?)\s*(?<start>\d+)(?:\s*(?:-|\u2013|to)\s*(?<end>\d+))?\s*$", RegexOptions.IgnoreCase);
        if (!match.Success || !int.TryParse(match.Groups["start"].Value, out var start) || start < 1) return false;
        var end = start;
        if (match.Groups["end"].Success && (!int.TryParse(match.Groups["end"].Value, out end) || end < start)) return false;
        unit = match.Groups["unit"].Value.StartsWith('w') || match.Groups["unit"].Value.StartsWith('W') ? "weeks" : "days";
        var multiplier = unit == "weeks" ? 7L : 1L;
        startDay = (start - 1L) * multiplier;
        endDay = item.IsMilestone ? startDay : end * multiplier;
        spansPeriods = end != start;
        return true;
    }

    public static IReadOnlyList<string> Validate(IReadOnlyList<ProjectScheduleItemDto> items)
    {
        var warnings = new List<string>();
        var groups = items.GroupBy(i => i.TaskId, StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var duplicate in groups.Where(g => string.IsNullOrWhiteSpace(g.Key) || g.Count() > 1))
            warnings.Add($"Schedule task identity '{duplicate.Key}' is missing or duplicated; review the affected activities.");
        var tasks = groups.Where(g => !string.IsNullOrWhiteSpace(g.Key)).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            var calendar = item.StartDate.HasValue && item.EndDate.HasValue;
            var relative = TryRelativeBounds(item, out var relativeStart, out var relativeEnd, out _, out var spans);
            if (calendar && item.EndDate < item.StartDate) warnings.Add($"Activity '{item.ActivityName}' ends before it starts.");
            if (item.StartDate.HasValue != item.EndDate.HasValue) warnings.Add($"Activity '{item.ActivityName}' has an incomplete calendar boundary.");
            if (!calendar && !relative) warnings.Add($"Activity '{item.ActivityName}' needs approved dates or an explicit day/week position; no dates or duration will be invented.");
            if (item.IsMilestone && ((calendar && item.StartDate != item.EndDate) || (!calendar && relative && spans)))
                warnings.Add($"Milestone '{item.ActivityName}' spans a range. Confirm a single milestone position or classify it as an activity.");
            foreach (var dependency in Dependencies(item))
            {
                if (!tasks.TryGetValue(dependency.PredecessorTaskId, out var predecessor))
                {
                    warnings.Add($"Activity '{item.ActivityName}' references unknown dependency '{dependency.PredecessorTaskId}'.");
                    continue;
                }
                if (predecessor.TaskId.Equals(item.TaskId, StringComparison.OrdinalIgnoreCase))
                {
                    warnings.Add($"Activity '{item.ActivityName}' cannot depend on itself.");
                    continue;
                }
                long start, end, previousStart, previousEnd;
                if (calendar && predecessor.StartDate.HasValue && predecessor.EndDate.HasValue)
                {
                    start = item.StartDate!.Value.DayNumber; end = item.EndDate!.Value.DayNumber;
                    previousStart = predecessor.StartDate.Value.DayNumber; previousEnd = predecessor.EndDate.Value.DayNumber;
                }
                else if (!calendar && relative && TryRelativeBounds(predecessor, out previousStart, out previousEnd, out _, out _))
                { start = relativeStart; end = relativeEnd; }
                else
                {
                    warnings.Add($"Dependency '{predecessor.TaskId}' to '{item.TaskId}' mixes unaligned calendar/relative boundaries and requires review.");
                    continue;
                }
                var actual = dependency.Kind is ProjectScheduleDependencyKind.FinishToFinish or ProjectScheduleDependencyKind.StartToFinish ? end : start;
                var required = dependency.Kind is ProjectScheduleDependencyKind.StartToStart or ProjectScheduleDependencyKind.StartToFinish ? previousStart : previousEnd;
                if (actual < required + dependency.LagDays)
                    warnings.Add($"Activity '{item.ActivityName}' violates {dependency.Kind} dependency on '{predecessor.TaskId}' with lag/lead {dependency.LagDays} day(s). Approved dates have been preserved.");
            }
        }
        var incoming = tasks.Keys.ToDictionary(id => id, _ => 0, StringComparer.OrdinalIgnoreCase);
        var following = tasks.Keys.ToDictionary(id => id, _ => new List<string>(), StringComparer.OrdinalIgnoreCase);
        foreach (var item in tasks.Values)
            foreach (var predecessor in Dependencies(item).Select(d => d.PredecessorTaskId).Distinct(StringComparer.OrdinalIgnoreCase).Where(tasks.ContainsKey))
            { incoming[item.TaskId]++; following[predecessor].Add(item.TaskId); }
        var ready = new Queue<string>(incoming.Where(pair => pair.Value == 0).Select(pair => pair.Key));
        var visited = 0;
        while (ready.TryDequeue(out var id))
        {
            visited++;
            foreach (var next in following[id]) if (--incoming[next] == 0) ready.Enqueue(next);
        }
        if (visited != tasks.Count) warnings.Add("The schedule contains a circular dependency; review the activity relationships before approving it.");
        return warnings.Distinct(StringComparer.Ordinal).ToArray();
    }
}
