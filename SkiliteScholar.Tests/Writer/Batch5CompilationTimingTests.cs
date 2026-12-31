using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Infrastructure;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Writer;

public sealed partial class Phase7DAcademicQualityAndComplianceTests
{
    private sealed class CompilationTimingRecorder : ICompilationTimingObserver
    {
        public List<object> Phases { get; } = [];
        public void Record(string phase, TimeSpan elapsed) => Phases.Add(new { Phase = phase, Milliseconds = elapsed.TotalMilliseconds });
    }

    [Fact]
    public async Task Batch5_FixedCompilationTimingSequence_PreservesPreflightDecisions_WithoutChangingStrictThreshold()
    {
        using var scope = new IsolatedStorageScope();
        var (seedHost, userId) = await InitializeHostAsync(scope);
        using var seedHostLifetime = seedHost;
        var workspaceId = await SeedPreflightFixtureAsync(scope, userId);
        var recorder = new CompilationTimingRecorder();
        ServiceProvider CreateMeasuredHost()
        {
            var services = new ServiceCollection();
            services.AddLogging(); services.AddInfrastructure(scope.Paths);
            services.AddSingleton<ICompilationTimingObserver>(recorder);
            var host = services.BuildServiceProvider();
            ((CurrentUserContext)host.GetRequiredService<ICurrentUserContext>()).SetAuthenticated(userId,
                "Synthetic timing researcher", "TR", "+233200000074", null, Guid.NewGuid());
            return host;
        }
        using var firstHost = CreateMeasuredHost();
        using var freshHost = CreateMeasuredHost();
        var samples = new List<object>();
        string[]? originalCodes = null;
        foreach (var condition in new[] { "first_provider_invocation", "warm_repeat_1", "warm_repeat_2", "warm_new_provider" })
        {
            recorder.Phases.Clear();
            var compiler = (condition == "warm_new_provider" ? freshHost : firstHost).GetRequiredService<IAcademicDocumentCompiler>();
            using var process = Process.GetCurrentProcess();
            var cpuBefore = process.TotalProcessorTime;
            var allocatedBefore = GC.GetTotalAllocatedBytes();
            var timer = Stopwatch.StartNew();
            var snapshot = await compiler.CompileAsync(new(workspaceId, ExportScopeKind.CompleteProject,
                IncludeCoverPage: true, IncludeTableOfContents: true, IncludeReferences: true, IncludeDraftWatermark: true));
            timer.Stop();
            var codes = snapshot.Validation.Issues.Select(i => i.Code).Order(StringComparer.Ordinal).ToArray();
            originalCodes ??= codes;
            Assert.Equal(originalCodes, codes);
            Assert.False(snapshot.Validation.HasBlockingErrors);
            Assert.Equal(6, recorder.Phases.Count);
            samples.Add(new { Condition = condition, TotalMilliseconds = timer.Elapsed.TotalMilliseconds,
                ProcessCpuMilliseconds = (process.TotalProcessorTime - cpuBefore).TotalMilliseconds,
                ProcessAllocatedBytes = GC.GetTotalAllocatedBytes() - allocatedBefore,
                Phases = recorder.Phases.ToArray(), SectionCount = snapshot.Sections.Count, PageCount = snapshot.Pages.Count });
        }
        var probe = Stopwatch.StartNew();
        await using (var db = scope.ContextFactory.CreateDbContext()) await db.Database.ExecuteSqlRawAsync("SELECT 1");
        probe.Stop(); var warmSqliteProbeMs = probe.Elapsed.TotalMilliseconds;
        var file = Path.Combine(scope.RootDirectory, "synthetic-timing-probe.bin");
        await File.WriteAllBytesAsync(file, new byte[8192]);
        probe.Restart(); _ = await File.ReadAllBytesAsync(file); probe.Stop();
        var directory = Path.Combine(@"D:\SkiliteScholarDesktop", "TestOutputs", "Batch5", "Timing");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, $"fixed-sequence-{DateTime.UtcNow:yyyyMMddTHHmmssfff}.json"),
            JsonSerializer.Serialize(new { Samples = samples, WarmSqliteProbeMilliseconds = warmSqliteProbeMs,
                WarmSynthetic8KbReadMilliseconds = probe.Elapsed.TotalMilliseconds,
                Limits = "Fixed four samples. No OS cache eviction, JIT reset or load isolation. CPU/allocation are process-wide. No timing threshold is changed; the original strict preflight test remains separate." },
                new JsonSerializerOptions { WriteIndented = true }));
    }
}
