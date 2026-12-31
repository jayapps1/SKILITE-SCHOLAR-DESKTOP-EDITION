using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Export;

public sealed partial class Phase7B5EPreviewExportProductionTests
{
    [Fact]
    public async Task Batch5_AdditiveMigrations_PreserveLegacyManuscriptReferencesVersionAndOriginalBytes()
    {
        using var scope = new IsolatedStorageScope();
        var harness = await DsamsExportHarness.CreateAsync(scope);
        var template = await harness.TemplateService.CreateFromBuiltInAsync(harness.WorkspaceId);
        await using var db = scope.ContextFactory.CreateDbContext();
        var beforeSections = await db.ResearchDocumentSections.AsNoTracking().OrderBy(s => s.Id)
            .Select(s => new { s.Id, s.Title, s.ParentSectionId, s.StructuredContentJson, s.PlainTextSnapshot }).ToArrayAsync();
        var beforeSources = await db.AcademicSources.CountAsync(s => s.WorkspaceId == harness.WorkspaceId);
        var documentId = await db.ResearchDocuments.Where(d => d.WorkspaceId == harness.WorkspaceId).Select(d => d.Id).SingleAsync();
        var migrations = db.Database.GetMigrations().ToArray();
        var firstBatch5 = Array.FindIndex(migrations, m => m.Contains("Batch5", StringComparison.Ordinal));
        Assert.True(firstBatch5 > 0);
        var migrator = db.Database.GetService<IMigrator>();
        // This is a disposable synthetic database. No researcher database is opened or downgraded.
        await migrator.MigrateAsync(migrations[firstBatch5 - 1]);
        var versionId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        const string legacyJson = "[]";
        await db.Database.ExecuteSqlInterpolatedAsync($@"INSERT INTO ResearchDocumentVersions
            (Id, WorkspaceId, ResearchDocumentId, Scope, Reason, Label, IsProtected, WordCount,
             ContentSnapshotJson, PlainTextSnapshot, CitationAnchorsSnapshotJson, CreatedUtc)
            VALUES ({versionId}, {harness.WorkspaceId}, {documentId}, {"FullDocument"}, {"ManualCheckpoint"},
                    {"Legacy protected version"}, {true}, {0}, {legacyJson}, {"Legacy text"}, {"[]"}, {now})");
        var file = Path.Combine(scope.RootDirectory, "legacy-original.txt");
        var original = Encoding.UTF8.GetBytes("Synthetic original — retained exactly.\n");
        await File.WriteAllBytesAsync(file, original);
        await migrator.MigrateAsync();
        db.ChangeTracker.Clear();
        var afterSections = await db.ResearchDocumentSections.AsNoTracking().OrderBy(s => s.Id)
            .Select(s => new { s.Id, s.Title, s.ParentSectionId, s.StructuredContentJson, s.PlainTextSnapshot }).ToArrayAsync();
        Assert.Equal(beforeSections, afterSections);
        Assert.Equal(beforeSources, await db.AcademicSources.CountAsync(s => s.WorkspaceId == harness.WorkspaceId));
        var version = await db.ResearchDocumentVersions.SingleAsync(v => v.Id == versionId);
        Assert.Equal(legacyJson, version.ContentSnapshotJson);
        Assert.True(version.IsProtected);
        Assert.Null(version.DocumentStateSnapshotJson);
        var retainedTemplate = await db.ResearchTemplates.SingleAsync(t => t.Id == template.Id);
        Assert.Null(retainedTemplate.Formatting.RequirementsJson);
        Assert.All(await db.ResearchDocumentSections.ToListAsync(), s =>
        { Assert.Null(s.OutlineRemovalId); Assert.Null(s.OutlineOverrides); });
        Assert.Equal(original, await File.ReadAllBytesAsync(file));
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }
}
