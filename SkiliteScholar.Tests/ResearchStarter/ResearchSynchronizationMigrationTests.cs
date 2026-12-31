using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.ResearchStarter;

public sealed class ResearchSynchronizationMigrationTests
{
    [Fact]
    public async Task D2_AdditiveHistoricalUpgradePreservesCanonicalIdsLinksManuscriptAndExistingAlignmentHistory()
    {
        using var scope = new IsolatedStorageScope(); Directory.CreateDirectory(scope.Paths.DatabaseDirectory);
        var actor = Guid.NewGuid(); var objective = Guid.NewGuid(); var question = Guid.NewGuid(); var section = Guid.NewGuid(); var revision = Guid.NewGuid();
        var workspace = Workspace.Create(actor, "Synthetic historical business research", "Preserved historical context", ResearchMode.Hybrid, DateTime.UtcNow);
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            await db.GetService<IMigrator>().MigrateAsync("20261229210819_GoogleCollectionLifecycle");
            db.ResearcherAccounts.Add(new() { Id = actor, NormalizedPhoneNumber = "+233209990121", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow });
            db.Workspaces.Add(workspace);
            var starter = SkiliteScholar.Domain.ResearchStarter.ResearchStarter.SeedFromWorkspace(workspace, DateTime.UtcNow);
            starter.ResearchAim = "Preserved original research aim";
            starter.Objectives.Add(new() { Id = objective, ResearchStarterId = starter.Id, Statement = "Preserved approved objective", DisplayOrder = 3, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow });
            var rq = new ResearchQuestion { Id = question, ResearchStarterId = starter.Id, QuestionText = "Preserved research question?", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow };
            rq.SetRelatedObjectiveIds([objective]); starter.Questions.Add(rq); db.ResearchStarters.Add(starter);
            var doc = new ResearchDocument { Id = Guid.NewGuid(), WorkspaceId = workspace.Id, Title = workspace.Title, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow };
            db.ResearchDocuments.Add(doc);
            db.ResearchAlignmentRevisions.Add(new() { Id = revision, WorkspaceId = workspace.Id, ResearcherId = actor, Reason = "Preserved historical approval", SnapshotJson = "{\"prior\":\"synthetic canonical context\"}", CreatedUtc = DateTime.UtcNow });
            await db.SaveChangesAsync();
            var now = DateTime.UtcNow;
            await db.Database.ExecuteSqlInterpolatedAsync($@"INSERT INTO ResearchDocumentSections
                (Id, ResearchDocumentId, Title, DisplayNumber, Classification, DisplayOrder, NestingLevel,
                 ContentFormatVersion, StructuredContentJson, PlainTextSnapshot, WordCount, CharacterCount,
                 CompletionStatus, IsArchivedByTemplateSync, CitationProvenanceJson, CreatedUtc, UpdatedUtc, ConcurrencyVersion)
                VALUES ({section}, {doc.Id}, {"Institutional research purpose"}, {""}, {0}, {0}, {0},
                        {1}, {"{\"version\":1,\"blocks\":[]}"}, {"PRESERVED ACCEPTED MANUSCRIPT"}, {0}, {0},
                        {0}, {false}, {"[]"}, {now}, {now}, {7})");
        }
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            await db.Database.MigrateAsync();
            var o = await db.ResearchObjectives.SingleAsync(); Assert.Equal(objective, o.Id); Assert.Equal(3, o.DisplayOrder); Assert.Equal("Preserved approved objective", o.Statement);
            var q = await db.ResearchQuestions.SingleAsync(); Assert.Equal(question, q.Id); Assert.Equal(objective, Assert.Single(q.GetRelatedObjectiveIds()));
            var manuscript = await db.ResearchDocumentSections.SingleAsync(); Assert.Equal(section, manuscript.Id); Assert.Equal(7, manuscript.ConcurrencyVersion);
            Assert.Equal("PRESERVED ACCEPTED MANUSCRIPT", manuscript.PlainTextSnapshot); Assert.Equal("{\"version\":1,\"blocks\":[]}", manuscript.StructuredContentJson);
            Assert.Equal(revision, (await db.ResearchAlignmentRevisions.SingleAsync()).Id); Assert.Empty(await db.ResearchSynchronizationReceipts.ToListAsync());
            Assert.Equal("Preserved original research aim", (await db.ResearchStarters.SingleAsync()).ResearchAim);
            Assert.False(db.Database.HasPendingModelChanges()); Assert.Contains(await db.Database.GetAppliedMigrationsAsync(), m => m.EndsWith("ResearchComponentSynchronization"));
        }
    }
}
