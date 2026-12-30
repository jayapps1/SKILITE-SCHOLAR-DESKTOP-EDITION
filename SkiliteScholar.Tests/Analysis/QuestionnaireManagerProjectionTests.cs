using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Infrastructure.Questionnaires;

namespace SkiliteScholar.Tests.Analysis;

public sealed partial class ResearchAnalysisAndChartsTests
{
    private static QuestionnaireManagerService ManagerProjection(TestEnv env) => new(env.Scope.ContextFactory,
        env.CurrentUser, env.Workspaces, env.Questionnaires, env.Analysis);

    [Fact]
    public async Task ManagerProjection_Reads37SavedFieldsAndReviewStateWithoutGeneratingOrApprovingRelationships()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549950401", "Synthetic manager classifications");
        var q = await env.Questionnaires.CreateAsync(ws.Id, new("Independent instrument"));
        var requests = Enumerable.Range(0, 37).Select(i => new SaveQuestionnaireQuestionRequest(Guid.NewGuid(), "Experience", "Q" + (i + 1),
            i == 34 ? "Age group" : i == 35 ? "Gender" : i == 36 ? "Import tracking" : "Describe service practice number " + (i + 1),
            QuestionnaireQuestionType.ShortText, false, i, [])).ToArray();
        q = await env.Questionnaires.SaveQuestionsAsync(ws.Id, q.Id, requests);
        await using (var db = await env.Scope.ContextFactory.CreateDbContextAsync())
        { (await db.QuestionnaireQuestions.SingleAsync(i => i.Id == requests[0].Id)).MappingStatus = QuestionnaireMappingStatus.RequiresReview; await db.SaveChangesAsync(); }
        var before = await env.Questionnaires.GetByIdAsync(ws.Id, q.Id);
        var snapshot = await ManagerProjection(env).LoadAsync(ws.Id);
        var item = Assert.Single(snapshot.Questionnaires);
        Assert.Equal(37, item.Summary.QuestionCount); Assert.Equal(0, item.Relationships.ApprovedItems); Assert.Equal(1, item.Relationships.RequiresReview);
        Assert.Equal(1, snapshot.RequiringAttention); Assert.Equal(0, snapshot.AvailableFindings); Assert.Equal(0, snapshot.Published);
        Assert.Equal("Research stage not documented", item.Stage); Assert.Equal("Target population not documented", item.Population);
        var after = await env.Questionnaires.GetByIdAsync(ws.Id, q.Id);
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(after));
        Assert.Equal(34, after!.Questions.Count(i => i.FieldRole == QuestionnaireFieldRole.ResearchItem));
        Assert.Equal(2, after.Questions.Count(i => i.FieldRole == QuestionnaireFieldRole.Demographic));
        Assert.Equal(1, after.Questions.Count(i => i.FieldRole == QuestionnaireFieldRole.Administrative));
        Assert.All(after.Questions, i => Assert.Empty(i.Mappings));
        await using var verify = await env.Scope.ContextFactory.CreateDbContextAsync(); Assert.Equal(0, await verify.AiUsageRecords.CountAsync());
    }

    [Fact]
    public async Task ManagerProjection_133SimulatedImportsAreStoredButUnavailableUntilExplicitInclusion()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549950402", "Synthetic manager simulation counts");
        var q = await env.Questionnaires.CreateAsync(ws.Id, new("Simulation fixture")); var ack = Guid.NewGuid(); var item = Guid.NewGuid();
        q = await env.Questionnaires.SaveQuestionsAsync(ws.Id, q.Id,
            [new(ack, null, "Q1", "Test data acknowledgement", QuestionnaireQuestionType.ShortText, false, 0, []),
             new(item, null, "Q2", "Describe available support", QuestionnaireQuestionType.ShortText, false, 1, [])]);
        q = await env.Questionnaires.BulkSaveRespondentsAsync(ws.Id, q.Id, Enumerable.Range(1, 133)
            .Select(i => new SaveRespondentRequest(null, "Synthetic-" + i, null, [new(item, "Synthetic support answer")])).ToArray());
        await using (var db = await env.Scope.ContextFactory.CreateDbContextAsync())
        {
            var rows = await db.QuestionnaireRespondents.Where(r => r.QuestionnaireId == q.Id).ToListAsync();
            for (var i = 0; i < rows.Count; i++) rows[i].SourceRowNumber = i + 2; // Explicit imported-row provenance in a disposable fixture.
            await db.SaveChangesAsync();
        }
        var service = ManagerProjection(env); var excluded = Assert.Single((await service.LoadAsync(ws.Id)).Questionnaires);
        Assert.True(excluded.Summary.IsSimulated); Assert.Equal(133, excluded.Responses.Recorded); Assert.Equal(133, excluded.Responses.Imported);
        Assert.Equal(0, excluded.Responses.Eligible); Assert.Equal(133, excluded.Responses.Excluded); Assert.Equal(133, excluded.Responses.Simulated); Assert.Equal(0, excluded.Responses.AvailableForAnalysis);
        var included = Assert.Single((await service.LoadAsync(ws.Id, true)).Questionnaires);
        Assert.Equal(133, included.Responses.Eligible); Assert.Equal(133, included.Responses.AvailableForAnalysis); Assert.Equal(0, included.Responses.Excluded);
        Assert.Equal(excluded.Summary.DatasetRevision, included.Summary.DatasetRevision);
        await using var verify = await env.Scope.ContextFactory.CreateDbContextAsync();
        Assert.Equal(133, await verify.QuestionnaireRespondents.CountAsync()); Assert.Equal(0, await verify.AiUsageRecords.CountAsync());
    }

    [Fact]
    public async Task ManagerProjection_ReviewedLinksAndRealFindingsRemainSourceBoundAndStaleAfterDatasetChanges()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549950403", "Synthetic manager findings");
        var objective = await SeedAlignmentPlan(env, ws.Id); var id = Guid.NewGuid();
        var q = await env.Questionnaires.CreateAsync(ws.Id, new("Frequency instrument"));
        q = await env.Questionnaires.SaveQuestionsAsync(ws.Id, q.Id, [new(id, "Experience", "Q1", "Available support category", QuestionnaireQuestionType.SingleChoice, false, 0, ["Available", "Unavailable"])]);
        q = await env.Questionnaires.SaveQuestionMappingsAsync(ws.Id, q.Id, id, new([objective], [], null));
        q = await env.Questionnaires.BulkSaveRespondentsAsync(ws.Id, q.Id, Enumerable.Range(0, 6).Select(i => new SaveRespondentRequest(null, "Fixture-" + i, null, [new(id, i % 2 == 0 ? "Available" : "Unavailable")])).ToArray());
        var result = await env.Analysis.RunAnalysisAsync(new(ws.Id, q.Id, AnalysisMethodKind.FrequencyDistribution, [id])); Assert.True(result.Succeeded);
        await env.Analysis.SaveAnalysisRunAsync(new(ws.Id, q.Id, "Calculated synthetic finding", result, Status: AnalysisFindingStatus.ApprovedFinding, LinkedObjectiveIds: [objective]));
        var service = ManagerProjection(env); var initial = Assert.Single((await service.LoadAsync(ws.Id)).Questionnaires);
        Assert.Equal(1, initial.Relationships.ApprovedItems); Assert.Single(initial.Relationships.Objectives);
        var finding = Assert.Single(initial.Findings); Assert.True(finding.HasResult); Assert.True(finding.IsApproved); Assert.True(finding.IsCurrent);
        Assert.Contains("Approved findings", finding.Categories); Assert.Contains("Report readiness", finding.Categories); Assert.Equal(1, initial.ApprovedFindingCount);
        await env.Questionnaires.SaveRespondentAsync(ws.Id, q.Id, new(null, "New synthetic row", null, [new(id, "Available")]));
        var changed = Assert.Single((await service.LoadAsync(ws.Id)).Questionnaires);
        Assert.False(Assert.Single(changed.Findings).IsCurrent); Assert.Equal(0, changed.CurrentFindingCount); Assert.Equal(0, changed.ApprovedFindingCount);
        Assert.DoesNotContain("Report readiness", changed.Findings[0].Categories); Assert.Equal(7, changed.Responses.Recorded);
        var (_, second) = await env.RegisterAndCreateWorkspaceAsync("0549950404", "Independent researcher fixture");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.LoadAsync(ws.Id));
        Assert.Empty((await service.LoadAsync(second.Id)).Questionnaires);
    }

    [Fact]
    public async Task ManagerProjection_PreservesManualClassificationAndCancellationDoesNotWriteResearchData()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549950405", "Synthetic manager cancellation");
        var id = Guid.NewGuid(); var q = await env.Questionnaires.CreateAsync(ws.Id, new("Explicit classification"));
        q = await env.Questionnaires.SaveQuestionsAsync(ws.Id, q.Id, [new(id, null, "Q1", "Administrative acknowledgement wording", QuestionnaireQuestionType.ShortText, false, 0, [])]);
        q = await env.Questionnaires.SetClassificationAsync(ws.Id, q.Id, id, q.DatasetRevision, QuestionnaireFieldRole.Administrative);
        var service = ManagerProjection(env); await service.LoadAsync(ws.Id);
        var after = await env.Questionnaires.GetByIdAsync(ws.Id, q.Id); Assert.True(after!.Questions.Single().ClassificationConfirmed);
        Assert.Equal(QuestionnaireFieldRole.Administrative, after.Questions.Single().FieldRole); Assert.Equal(q.DatasetRevision, after.DatasetRevision);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.LoadAsync(ws.Id, cancellationToken: cancelled.Token));
        Assert.Equal(q.DatasetRevision, (await env.Questionnaires.GetByIdAsync(ws.Id, q.Id))!.DatasetRevision);
        await using var verify = await env.Scope.ContextFactory.CreateDbContextAsync(); Assert.Equal(0, await verify.AiUsageRecords.CountAsync());
    }

    [Fact]
    public async Task ManagerProjection_RecommendationsDoNotCountAsCompletedFindingsOrReportReadiness()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549950406", "Synthetic recommendation display");
        var id = Guid.NewGuid(); var q = await env.Questionnaires.CreateAsync(ws.Id, new("Recommendation source"));
        q = await env.Questionnaires.SaveQuestionsAsync(ws.Id, q.Id, [new(id, null, "Q1", "Support category", QuestionnaireQuestionType.SingleChoice, false, 0, ["Available", "Unavailable"])]);
        q = await env.Questionnaires.BulkSaveRespondentsAsync(ws.Id, q.Id,
            [new(null, "SYN-A", null, [new(id, "Available")]), new(null, "SYN-B", null, [new(id, "Unavailable")])]);
        var result = await env.Analysis.RunAnalysisAsync(new(ws.Id, q.Id, AnalysisMethodKind.FrequencyDistribution, [id])); Assert.True(result.Succeeded);
        await env.Analysis.SaveAnalysisRunAsync(new(ws.Id, q.Id, "Recommendation awaiting execution/review", result, Status: AnalysisFindingStatus.Recommendation));
        var snapshot = await ManagerProjection(env).LoadAsync(ws.Id); var item = Assert.Single(snapshot.Questionnaires);
        Assert.Equal(0, snapshot.AvailableFindings); Assert.Equal(1, snapshot.AwaitingAnalysis); Assert.Equal(0, item.CurrentFindingCount);
        var finding = Assert.Single(item.Findings); Assert.False(finding.HasResult); Assert.False(finding.IsApproved);
        Assert.Contains("Findings awaiting review", finding.Categories); Assert.DoesNotContain("Report readiness", finding.Categories);
    }
}
