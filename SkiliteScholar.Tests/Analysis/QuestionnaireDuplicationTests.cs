using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Tests.Analysis;

public sealed partial class ResearchAnalysisAndChartsTests
{
    [Fact]
    public async Task PartB_DuplicateInstrument_CopiesStructureAndReviewableLinksButNoResponsesConnectionsOrApprovals()
    {
        using var env = new TestEnv();
        var (_, workspace) = await env.RegisterAndCreateWorkspaceAsync("0549950294", "Synthetic independent duplication");
        var objective = await SeedAlignmentPlan(env, workspace.Id);
        var id = Guid.NewGuid();
        var source = await env.Questionnaires.CreateAsync(workspace.Id, new("Original synthetic instrument"));
        source = await env.Questionnaires.SaveQuestionsAsync(workspace.Id, source.Id,
            [new(id, "Experience", "Q01", "Describe the documented service experience", QuestionnaireQuestionType.LongText, false, 0, [])]);
        source = await env.Questionnaires.SaveQuestionMappingsAsync(workspace.Id, source.Id, id, new([objective], [], null));
        source = await env.Questionnaires.SetInstrumentApprovalAsync(workspace.Id, source.Id, source.DatasetRevision, InstrumentApprovalState.Approved);
        source = await env.Questionnaires.SaveRespondentAsync(workspace.Id, source.Id, new(null, "SYNTHETIC-ORIGINAL", null, [new(id, "PRIVATE SYNTHETIC RAW ANSWER MUST NOT BE COPIED")]));
        await using (var db = env.Scope.ContextFactory.CreateDbContext())
        {
            var original = await db.ResearchQuestionnaires.SingleAsync(q => q.Id == source.Id);
            original.IsSimulated = true; original.ExternalResourceId = "SYNTHETIC-CONNECTION"; original.ConnectedGoogleAccountEmail = "synthetic@example.invalid";
            await db.SaveChangesAsync();
        }
        var copy = await env.Questionnaires.DuplicateInstrumentAsync(workspace.Id, source.Id, "Independent structure copy");
        Assert.NotEqual(source.Id, copy.Id); Assert.Empty(copy.Respondents); Assert.True(copy.IsSimulated);
        Assert.Equal(InstrumentApprovalState.Draft, copy.InstrumentApproval);
        var item = Assert.Single(copy.Questions); Assert.NotEqual(id, item.Id); Assert.Equal("Q01", item.VariableCode);
        Assert.Equal(QuestionnaireMappingStatus.RequiresReview, item.MappingStatus);
        Assert.Equal(objective, Assert.Single(item.Mappings).ResearchObjectiveId);
        var design = await env.Questionnaires.GetInstrumentDesignAsync(workspace.Id, copy.Id);
        Assert.All(design.Items, metadata => Assert.Equal(QuestionnaireContentReviewState.Pending, metadata.ContentReview));
        var unchanged = (await env.Questionnaires.GetByIdAsync(workspace.Id, source.Id))!;
        Assert.Equal(source.DatasetRevision, unchanged.DatasetRevision);
        Assert.Equal("PRIVATE SYNTHETIC RAW ANSWER MUST NOT BE COPIED", unchanged.Respondents.Single().Values.Single().RawValue);
        await using var final = env.Scope.ContextFactory.CreateDbContext();
        var copiedEntity = await final.ResearchQuestionnaires.SingleAsync(q => q.Id == copy.Id);
        Assert.Null(copiedEntity.ExternalResourceId); Assert.Null(copiedEntity.ConnectedGoogleAccountEmail);
        Assert.Equal(DatasetSourceType.ManualEntry, copiedEntity.SourceType);
        Assert.Equal(0, await final.QuestionnaireResponseValues.CountAsync(v => v.Respondent!.QuestionnaireId == copy.Id));
        Assert.Equal(0, await final.AiUsageRecords.CountAsync());
    }
}
