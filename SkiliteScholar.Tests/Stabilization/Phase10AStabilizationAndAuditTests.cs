using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Abstractions.Storage;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Dashboard;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Tests.Helpers;
using Xunit;

namespace SkiliteScholar.Tests.Stabilization;

public sealed class Phase10AStabilizationAndAuditTests
{
    [Fact]
    public void NavigationCatalog_AllFifteenPrimaryModules_AreMarkedAvailable()
    {
        Assert.Equal(17, NavigationCatalog.All.Count);
        foreach (var dest in NavigationCatalog.All)
        {
            Assert.True(dest.IsAvailable, $"Module '{dest.Title}' ({dest.Key}) should be marked IsAvailable = true.");
        }
    }

    [Fact]
    public async Task DashboardService_ReturnsRealPersistedDocumentDiagramAndExportCounts()
    {
        using var scope = new IsolatedStorageScope();
        Directory.CreateDirectory(scope.RootDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(scope.Paths.DatabaseFilePath)!);
        await using (var initDb = await scope.ContextFactory.CreateDbContextAsync())
        {
            await initDb.Database.MigrateAsync();
        }

        var userId = Guid.NewGuid();
        var wsId = Guid.NewGuid();
        var docId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        await using (var db = await scope.ContextFactory.CreateDbContextAsync())
        {
            db.ResearcherAccounts.Add(new ResearcherAccount
            {
                Id = userId,
                NormalizedPhoneNumber = "+233209876543",
                Status = AccountStatus.Active,
                CreatedUtc = now,
                UpdatedUtc = now
            });
            db.Workspaces.Add(new Workspace
            {
                Id = wsId,
                OwnerResearcherId = userId,
                Title = "Stabilization Audit Project",
                ShortDescription = "Phase 10A verification",
                ResearchDiscipline = ResearchDiscipline.SoftwareDevelopment,
                ResearchMode = ResearchMode.Manual,
                Status = WorkspaceStatus.Active,
                CreatedUtc = now,
                UpdatedUtc = now
            });
            db.ResearchDocuments.Add(new ResearchDocument
            {
                Id = docId,
                WorkspaceId = wsId,
                Title = "Final Project Report",
                CreatedUtc = now,
                UpdatedUtc = now
            });
            db.DiagramArtifacts.Add(new DiagramArtifact
            {
                Id = Guid.NewGuid(),
                WorkspaceId = wsId,
                Title = "System Architecture",
                Caption = "Layered Architecture",
                DiagramType = DiagramType.SystemArchitecture,
                Origin = DiagramOrigin.Manual,
                RendererVersion = "SkiliteVectorEngine-2.0",
                DefinitionJson = "{}",
                SourceSyntax = "graph TD",
                CurrentRevisionNumber = 1,
                CreatedUtc = now,
                UpdatedUtc = now
            });
            db.DocumentExportHistoryRecords.Add(new DocumentExportHistoryRecord
            {
                Id = Guid.NewGuid(),
                WorkspaceId = wsId,
                ResearchDocumentId = docId,
                DocumentRevision = 1,
                CompilationSnapshotId = Guid.NewGuid(),
                Format = ExportFormat.Pdf,
                Scope = ExportScopeKind.CompleteProject,
                ScopeDescription = "Complete Academic Project",
                FilePath = Path.Combine(scope.RootDirectory, "FinalReport.pdf"),
                FileName = "FinalReport.pdf",
                FileSizeBytes = 12345,
                PageCount = 10,
                Status = ExportJobStatus.Succeeded,
                CreatedUtc = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var userCtx = new CurrentUserContext();
        userCtx.SetAuthenticated(userId, "+233209876543", "Audit Researcher", "AR", null, Guid.NewGuid());
        var storageSvc = new WorkspaceStorageService(scope.Paths, NullLogger<WorkspaceStorageService>.Instance);
        var statusSvc = new StorageStatusService(scope.Paths, scope.ContextFactory, NullLogger<StorageStatusService>.Instance);
        var dashSvc = new DashboardService(statusSvc, scope.ContextFactory, userCtx, storageSvc);

        var summary = await dashSvc.GetSummaryAsync();
        Assert.Equal(1, summary.WorkspaceCount);
        Assert.Equal(1, summary.DocumentCount);
        Assert.Equal(1, summary.DiagramCount);
        Assert.Contains(summary.RecentActivity, a => a.Description.Contains("Exported Pdf \"FinalReport.pdf\""));
    }

    [Fact]
    public void DesktopXamlViews_UseOnlyRegisteredConverterKeys()
    {
        // Locate solution root by walking up from test bin directory
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SkiliteScholar.sln")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);

        var viewsDir = Path.Combine(dir!.FullName, "SkiliteScholar.Desktop", "Views");
        Assert.True(Directory.Exists(viewsDir));

        var invalidKeys = new[]
        {
            "StaticResource BooleanToVisibilityConverter",
            "StaticResource InverseBooleanToVisibilityConverter",
            "StaticResource NullToVisibilityConverter"
        };

        foreach (var file in Directory.EnumerateFiles(viewsDir, "*.xaml", SearchOption.AllDirectories))
        {
            var xaml = File.ReadAllText(file);
            foreach (var bad in invalidKeys)
            {
                Assert.DoesNotContain(bad, xaml, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void QuestionnairesAndSettingsViews_ReferenceOnlyRegisteredStaticAndDynamicResources()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SkiliteScholar.sln")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);

        var desktopDir = Path.Combine(dir!.FullName, "SkiliteScholar.Desktop");
        var definedKeys = new HashSet<string>(StringComparer.Ordinal);
        var keyRegex = new System.Text.RegularExpressions.Regex(@"x:Key=""([^""]+)""");
        var refRegex = new System.Text.RegularExpressions.Regex(@"\{(StaticResource|DynamicResource)\s+([^\s\}]+)\}");

        foreach (var file in Directory.EnumerateFiles(desktopDir, "*.xaml", SearchOption.AllDirectories))
        {
            var content = File.ReadAllText(file);
            foreach (System.Text.RegularExpressions.Match m in keyRegex.Matches(content))
            {
                definedKeys.Add(m.Groups[1].Value);
            }
        }

        var viewsDir = Path.Combine(desktopDir, "Views");
        Assert.True(Directory.Exists(viewsDir));
        var targetViews = Directory.EnumerateFiles(viewsDir, "*.xaml", SearchOption.AllDirectories).ToList();
        Assert.True(targetViews.Count >= 20, $"Expected at least 20 XAML views, found {targetViews.Count}.");

        var missing = new List<string>();
        foreach (var viewFile in targetViews)
        {
            var xaml = File.ReadAllText(viewFile);
            foreach (System.Text.RegularExpressions.Match m in refRegex.Matches(xaml))
            {
                var key = m.Groups[2].Value;
                if (!definedKeys.Contains(key))
                {
                    missing.Add($"{Path.GetFileName(viewFile)}: missing {m.Groups[1].Value} '{key}'");
                }
            }
        }

        Assert.True(missing.Count == 0, "Unregistered XAML resource references found:\n" + string.Join("\n", missing));
    }

    [Fact]
    public void LightAndDarkThemeDictionaries_DefineIdenticalResourceKeySets()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SkiliteScholar.sln")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);

        var themesDir = Path.Combine(dir!.FullName, "SkiliteScholar.Desktop", "Resources", "Themes");
        var lightXaml = File.ReadAllText(Path.Combine(themesDir, "Light.xaml"));
        var darkXaml = File.ReadAllText(Path.Combine(themesDir, "Dark.xaml"));
        var keyRegex = new System.Text.RegularExpressions.Regex(@"x:Key=""([^""]+)""");

        var lightKeys = keyRegex.Matches(lightXaml).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        var darkKeys = keyRegex.Matches(darkXaml).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);

        var onlyInLight = lightKeys.Except(darkKeys).ToList();
        var onlyInDark = darkKeys.Except(lightKeys).ToList();

        Assert.True(onlyInLight.Count == 0 && onlyInDark.Count == 0,
            $"Theme parity mismatch. Only in Light: [{string.Join(", ", onlyInLight)}]; Only in Dark: [{string.Join(", ", onlyInDark)}]");
    }
}
