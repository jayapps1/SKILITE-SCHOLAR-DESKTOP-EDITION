using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Infrastructure.Dashboard;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Startup;

public sealed class StartupAndWorkspaceTests
{
    [Fact]
    public void WorkspaceContext_TracksSelectionAndClearsWhenRemoved()
    {
        var context = new WorkspaceContext();
        Assert.False(context.HasWorkspace);
        Assert.Null(context.Current);

        var ws1 = new WorkspaceReference(Guid.NewGuid(), "Thesis Project");
        var ws2 = new WorkspaceReference(Guid.NewGuid(), "Capstone Study");

        context.SetAvailable([ws1, ws2]);
        Assert.True(context.Select(ws1.Id));
        Assert.True(context.HasWorkspace);
        Assert.Equal(ws1, context.Current);

        // Selecting an unknown id fails and preserves current selection.
        Assert.False(context.Select(Guid.NewGuid()));
        Assert.Equal(ws1, context.Current);

        // Removing the selected workspace clears Current.
        context.SetAvailable([ws2]);
        Assert.False(context.HasWorkspace);
        Assert.Null(context.Current);
    }

    [Fact]
    public async Task RepeatableStartupPipeline_InitializesDirectoriesDatabaseSettingsAndDashboardCleanly()
    {
        using var scope = new IsolatedStorageScope();
        var dirInit = new ApplicationDirectoryInitializer(scope.Paths, NullLogger<ApplicationDirectoryInitializer>.Instance);
        var dbInit = new DatabaseInitializer(scope.Paths, scope.ContextFactory, TimeProvider.System, NullLogger<DatabaseInitializer>.Instance);
        using var settingsService = new SettingsService(scope.ContextFactory, TimeProvider.System, NullLogger<SettingsService>.Instance);
        var storageStatus = new StorageStatusService(scope.Paths, scope.ContextFactory, NullLogger<StorageStatusService>.Instance);
        var workspaceStorage = new WorkspaceStorageService(scope.Paths, NullLogger<WorkspaceStorageService>.Instance);
        var dashboardService = new DashboardService(storageStatus, scope.ContextFactory, new CurrentUserContext(), workspaceStorage);

        // Run the full startup sequence twice to verify idempotency.
        for (var i = 0; i < 2; i++)
        {
            dirInit.EnsureDirectories();
            await dbInit.InitializeAsync();
            await settingsService.LoadAsync();
        }

        var summary = await dashboardService.GetSummaryAsync();

        // A newly installed application must report zero records and a healthy local database.
        Assert.Equal(0, summary.WorkspaceCount);
        Assert.Equal(0, summary.SourceCount);
        Assert.Equal(0, summary.DocumentCount);
        Assert.Equal(0, summary.DiagramCount);
        Assert.Empty(summary.RecentWorkspaces);
        Assert.Empty(summary.RecentActivity);
        Assert.True(summary.Storage.IsDatabaseAvailable);
        Assert.True(summary.Storage.DatabaseSizeBytes > 0);
        Assert.True(summary.Storage.AppliedMigrationCount >= 1);
    }
}
