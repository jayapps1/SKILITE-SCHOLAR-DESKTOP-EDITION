using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.ResearchStarter;

public sealed class ResearchAlignmentMigrationTests
{
    [Fact]
    public async Task T48_AdditiveUpgradePreservesPriorPlanMappingAndResponses_InFreshPreUpgradeFixture()
    {
        using var scope = new IsolatedStorageScope(); Directory.CreateDirectory(scope.Paths.DatabaseDirectory);
        var actor = Guid.NewGuid(); var objectiveId = Guid.NewGuid(); var questionnaireId = Guid.NewGuid(); var itemId = Guid.NewGuid(); var responseId = Guid.NewGuid(); var mappingId = Guid.NewGuid(); var valueId = Guid.NewGuid();
        var ws = Workspace.Create(actor, "Synthetic pre-upgrade study", null, ResearchMode.Hybrid, DateTime.UtcNow);
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            await db.GetService<IMigrator>().MigrateAsync("20261228133401_QuestionnaireClassificationAndMappingReview");
            db.ResearcherAccounts.Add(new() { Id = actor, NormalizedPhoneNumber = "+233209990001", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow });
            db.Workspaces.Add(ws);
            var starter = Domain.ResearchStarter.ResearchStarter.SeedFromWorkspace(ws, DateTime.UtcNow);
            starter.Objectives.Add(new() { Id = objectiveId, ResearchStarterId = starter.Id, Statement = "Preserved approved study objective", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow });
            db.ResearchStarters.Add(starter);
            await db.SaveChangesAsync();
            // The pre-upgrade schema deliberately lacks Part B columns. Insert its historical shape,
            // rather than asking the current EF model to insert columns that do not exist yet.
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO ResearchQuestionnaires (Id, WorkspaceId, ResearcherId, Title, Status, SourceType, DatasetRevision, IsSimulated, CreatedUtc, UpdatedUtc) VALUES ({questionnaireId}, {ws.Id}, {actor}, {"Preserved instrument"}, {"Draft"}, {"ManualEntry"}, {3}, {true}, {DateTime.UtcNow}, {DateTime.UtcNow})");
            db.QuestionnaireQuestions.Add(new() { Id = itemId, QuestionnaireId = questionnaireId, VariableCode = "Q01", QuestionText = "Synthetic existing item", MappingStatus = QuestionnaireMappingStatus.Approved, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow });
            db.QuestionnaireQuestionMappings.Add(new() { Id = mappingId, QuestionId = itemId, ResearchObjectiveId = objectiveId, CreatedUtc = DateTime.UtcNow });
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO QuestionnaireRespondents (Id, QuestionnaireId, RespondentCode, IsPotentialDuplicate, CreatedUtc, UpdatedUtc) VALUES ({responseId}, {questionnaireId}, {"SYNTHETIC-01"}, {false}, {DateTime.UtcNow}, {DateTime.UtcNow})");
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO QuestionnaireResponseValues (Id, RespondentId, QuestionId, RawValue, CleanedValue, IsMissing, HasUserCleanedOverride, UpdatedUtc) VALUES ({valueId}, {responseId}, {itemId}, {"SYNTHETIC PRESERVED RESPONSE"}, {"SYNTHETIC PRESERVED RESPONSE"}, {false}, {false}, {DateTime.UtcNow})");
        }
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            await db.Database.MigrateAsync();
            Assert.Equal("Preserved approved study objective", (await db.ResearchObjectives.SingleAsync(o => o.Id == objectiveId)).Statement);
            Assert.Equal(objectiveId, (await db.QuestionnaireQuestionMappings.SingleAsync(m => m.Id == mappingId)).ResearchObjectiveId);
            Assert.Equal(QuestionnaireMappingStatus.Approved, (await db.QuestionnaireQuestions.SingleAsync(i => i.Id == itemId)).MappingStatus);
            Assert.Equal(responseId, (await db.QuestionnaireRespondents.SingleAsync()).Id);
            var preservedValue = await db.QuestionnaireResponseValues.SingleAsync(v => v.Id == valueId);
            Assert.Equal("SYNTHETIC PRESERVED RESPONSE", preservedValue.RawValue);
            Assert.Equal(QuestionnaireResponseDisposition.Applicable, preservedValue.Disposition);
            Assert.Equal(3, (await db.ResearchQuestionnaires.SingleAsync()).DatasetRevision);
            Assert.Empty(await db.ResearchAlignmentEntries.ToListAsync());
            Assert.Contains((await db.Database.GetAppliedMigrationsAsync()), m => m.EndsWith("AddResearchAlignmentPlanning"));
            var legacy = await db.QuestionnaireRespondents.SingleAsync();
            Assert.Null(legacy.ExternalSourceResourceId);
            Assert.Equal(QuestionnaireParticipationState.NotRecorded, legacy.ParticipationState);
            Assert.Empty(await db.GoogleQuestionnairePublications.ToListAsync());
            Assert.Empty(await db.GoogleCollectionOperations.ToListAsync());
            Assert.Empty(await db.GoogleResponseRevisions.ToListAsync());
            Assert.Empty(await db.GooglePublicationBatchReceipts.ToListAsync());
            Assert.Contains(await db.Database.GetAppliedMigrationsAsync(), m => m.EndsWith("GoogleCollectionLifecycle"));
            Assert.False(db.Database.HasPendingModelChanges());
        }
    }
}
