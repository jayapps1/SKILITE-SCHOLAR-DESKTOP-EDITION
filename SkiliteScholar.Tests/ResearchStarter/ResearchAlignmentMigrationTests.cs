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
        var actor = Guid.NewGuid(); var objectiveId = Guid.NewGuid(); var questionnaireId = Guid.NewGuid(); var itemId = Guid.NewGuid(); var responseId = Guid.NewGuid(); var mappingId = Guid.NewGuid();
        var ws = Workspace.Create(actor, "Synthetic pre-upgrade study", null, ResearchMode.Hybrid, DateTime.UtcNow);
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            await db.GetService<IMigrator>().MigrateAsync("20261228133401_QuestionnaireClassificationAndMappingReview");
            db.ResearcherAccounts.Add(new() { Id = actor, NormalizedPhoneNumber = "+233209990001", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow });
            db.Workspaces.Add(ws);
            var starter = Domain.ResearchStarter.ResearchStarter.SeedFromWorkspace(ws, DateTime.UtcNow);
            starter.Objectives.Add(new() { Id = objectiveId, ResearchStarterId = starter.Id, Statement = "Preserved approved study objective", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow });
            db.ResearchStarters.Add(starter);
            db.ResearchQuestionnaires.Add(new() { Id = questionnaireId, WorkspaceId = ws.Id, ResearcherId = actor, Title = "Preserved instrument", IsSimulated = true, DatasetRevision = 3, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow });
            db.QuestionnaireQuestions.Add(new() { Id = itemId, QuestionnaireId = questionnaireId, VariableCode = "Q01", QuestionText = "Synthetic existing item", MappingStatus = QuestionnaireMappingStatus.Approved, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow });
            db.QuestionnaireQuestionMappings.Add(new() { Id = mappingId, QuestionId = itemId, ResearchObjectiveId = objectiveId, CreatedUtc = DateTime.UtcNow });
            db.QuestionnaireRespondents.Add(new() { Id = responseId, QuestionnaireId = questionnaireId, RespondentCode = "SYNTHETIC-01", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            await db.Database.MigrateAsync();
            Assert.Equal("Preserved approved study objective", (await db.ResearchObjectives.SingleAsync(o => o.Id == objectiveId)).Statement);
            Assert.Equal(objectiveId, (await db.QuestionnaireQuestionMappings.SingleAsync(m => m.Id == mappingId)).ResearchObjectiveId);
            Assert.Equal(QuestionnaireMappingStatus.Approved, (await db.QuestionnaireQuestions.SingleAsync(i => i.Id == itemId)).MappingStatus);
            Assert.Equal(responseId, (await db.QuestionnaireRespondents.SingleAsync()).Id);
            Assert.Equal(3, (await db.ResearchQuestionnaires.SingleAsync()).DatasetRevision);
            Assert.Empty(await db.ResearchAlignmentEntries.ToListAsync());
            Assert.Contains((await db.Database.GetAppliedMigrationsAsync()), m => m.EndsWith("AddResearchAlignmentPlanning"));
        }
    }
}
