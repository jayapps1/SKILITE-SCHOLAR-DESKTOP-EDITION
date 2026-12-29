using System.Buffers.Binary;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Infrastructure.Diagrams;
using Xunit;

namespace SkiliteScholar.Tests.Diagrams;

public sealed class Phase7E4BScheduleTests
{
    private readonly NativeDiagramRenderingEngine engine = new();

    [Fact]
    public void ExplicitOverlapsAndMilestonesKeepTheirTiming()
    {
        var model = engine.TryParseSourceSyntax(DiagramType.GanttChart,
            "gantt\ndateFormat YYYY-MM-DD\nAnalysis :a, 2026-01-01, 10d\nDesign :b, 2026-01-03, 4d\nDelivery :milestone, c, after a b, 0d");
        Assert.NotNull(model);
        var points = model.ChartPoints!;
        Assert.Equal(10d / 7, points[0].Value, 7);
        Assert.Equal(4d / 7, points[1].Value, 7);
        Assert.Equal(2d / 7, points[1].SecondaryValue!.Value - points[0].SecondaryValue!.Value, 7);
        Assert.Equal(0, points[2].Value);
        Assert.Equal(10d / 7, points[2].SecondaryValue!.Value - points[0].SecondaryValue!.Value, 7);
    }

    [Theory]
    [InlineData("Unknown :a, after missing, 2d")]
    [InlineData("Cycle A :a, after b, 2d\nCycle B :b, after a, 2d")]
    [InlineData("excludes weekends\nTask :a, 2026-01-01, 2d")]
    [InlineData("Task :a, 2026-01-01, bananas")]
    public void UnsupportedTimingIsNotInvented(string tasks) =>
        Assert.Null(engine.TryParseSourceSyntax(DiagramType.GanttChart, "gantt\ndateFormat YYYY-MM-DD\n" + tasks));

    [Fact]
    public void DurationBearingMermaidMilestoneRendersAtItsSpecifiedMidpoint()
    {
        var model = engine.TryParseSourceSyntax(DiagramType.GanttChart,
            "gantt\ndateFormat YYYY-MM-DD\nReview :a, 2026-01-01, 7d\nDefense :milestone, m, 2026-01-08, 2d\nArchive :b, after m, 1d");
        Assert.NotNull(model);
        Assert.Equal(0, model.ChartPoints![1].Value);
        Assert.Equal(8d / 7, model.ChartPoints[1].SecondaryValue!.Value, 7);
        Assert.Equal(9d / 7, model.ChartPoints[2].SecondaryValue!.Value, 7);
    }

    [Fact]
    public void MinutesAndCalendarMonthsAreDistinct()
    {
        var model = engine.TryParseSourceSyntax(DiagramType.GanttChart,
            "gantt\ndateFormat YYYY-MM-DD\nMinute :a, 2026-01-01, 1m\nMonth :b, 2026-01-01, 1M");
        Assert.NotNull(model);
        Assert.Equal(1d / 10080, model.ChartPoints![0].Value, 7);
        Assert.Equal(31d / 7, model.ChartPoints[1].Value, 7);
    }

    [Fact]
    public void RelativeSchedulesRequireExplicitPositionsAndPointMilestones()
    {
        var unknown = new ProjectScheduleItemDto("a", "Unknown", "Research", null, null);
        Assert.NotEmpty(ProjectScheduleValidator.Validate([unknown]));
        var range = unknown with { RelativePeriodLabel = "Week 7-8", IsMilestone = true };
        Assert.Contains(ProjectScheduleValidator.Validate([range]), w => w.Contains("spans a range"));
        Assert.Empty(ProjectScheduleValidator.Validate([range with { IsMilestone = false }]));
    }

    [Fact]
    public void TypedDependenciesValidateOverlapAndLag()
    {
        var a = new ProjectScheduleItemDto("a", "Analysis", "Research", new(2026, 1, 1), new(2026, 1, 10));
        var b = new ProjectScheduleItemDto("b", "Design", "Research", new(2026, 1, 3), new(2026, 1, 8),
            Dependencies: [new("a", ProjectScheduleDependencyKind.StartToStart, 2)]);
        Assert.Empty(ProjectScheduleValidator.Validate([a, b]));
        Assert.NotEmpty(ProjectScheduleValidator.Validate([a, b with { Dependencies = [new("a")] }]));
        Assert.Empty(ProjectScheduleValidator.Validate([a, b with { Dependencies = [new("a", LagDays: -7)] }]));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void PngAndSvgShareCompleteCanvas(int count)
    {
        var model = new DiagramDefinitionModel(1, DiagramType.GanttChart, DiagramLayoutDirection.TopToBottom,
            [], [], Enumerable.Range(0, count).Select(i => new ChartDataPointModel($"Activity {i}", 2, i)).ToArray());
        var output = engine.Render(model);
        Assert.True(output.Succeeded, output.ErrorMessage);
        Assert.NotNull(output.PngBytes);
        Assert.Equal(output.WidthPx, BinaryPrimitives.ReadInt32BigEndian(output.PngBytes.AsSpan(16, 4)));
        Assert.Equal(output.HeightPx, BinaryPrimitives.ReadInt32BigEndian(output.PngBytes.AsSpan(20, 4)));
        Assert.Contains($"viewBox=\"0 0 {output.WidthPx} {output.HeightPx}\"", output.SanitizedSvg);
    }

    [Fact]
    public void OversizedLabelsPreserveSvgWithoutClippingPng()
    {
        var model = new DiagramDefinitionModel(1, DiagramType.GanttChart, DiagramLayoutDirection.TopToBottom,
            [], [], Enumerable.Range(0, 100).Select(i => new ChartDataPointModel(new string('A', 1900), 2, i)).ToArray());
        var output = engine.Render(model);
        Assert.True(output.Succeeded, output.ErrorMessage);
        Assert.Null(output.PngBytes);
        Assert.NotEmpty(output.SanitizedSvg);
        Assert.Contains(output.ValidationWarnings, w => w.Contains("pixel budget"));
    }
}

