using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Infrastructure.Analysis;

namespace SkiliteScholar.Tests.Analysis;

public sealed partial class ResearchAnalysisAndChartsTests
{
    [Fact]
    public async Task Batch1_WholeAnalysisRetainsOriginalInstrumentSectionsAcrossDatabaseReload()
    {
        using var env = new TestEnv();
        var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901903", "Questionnaire section review");
        var q = await WorkflowFixture(env, ws.Id, "Agriculture");
        var saved = await Workflow(env).AnalyseEntireQuestionnaireAsync(new(ws.Id, q.Id));
        Assert.All(saved.Findings, f => Assert.Equal(q.Questions.Single(i => i.Id == f.QuestionId).SectionTitle, f.SectionTitle));
        // Preserve historical section provenance even when a later edit has not advanced a legacy revision.
        await using (var db = env.Scope.ContextFactory.CreateDbContext())
        {
            (await db.QuestionnaireQuestions.SingleAsync(i => i.Id == saved.Findings[0].QuestionId)).SectionTitle = "Changed later section";
            await db.SaveChangesAsync();
        }
        var reloaded = await Workflow(env).LoadLatestAnalysisAsync(ws.Id, q.Id);
        Assert.NotNull(reloaded);
        Assert.False(reloaded.IsCurrent);
        Assert.Equal(saved.Findings.Select(f => f.SectionTitle), reloaded.Findings.Select(f => f.SectionTitle));
        Assert.Contains(reloaded.Findings, f => f.Category == "Respondent characteristics");
        Assert.Contains(reloaded.Findings, f => f.Category == "Written-response review");
    }

    [Theory]
    [InlineData("response")]
    [InlineData("classification")]
    [InlineData("relationship")]
    [InlineData("missing-parent")]
    public async Task Batch1_GeneralEvidenceSummaryHonoursWholeAnalysisFingerprintsAndParentProvenance(string change)
    {
        using var env = new TestEnv();
        var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901901", "Independent evidence freshness");
        var q = await WorkflowFixture(env, ws.Id, "Education");
        var workflow = Workflow(env);
        var saved = await workflow.AnalyseEntireQuestionnaireAsync(new(ws.Id, q.Id));
        var finding = saved.Findings.Single(f => f.Question == "Preferred channel");
        await workflow.ReviewFindingsAsync(new(ws.Id, q.Id, saved.Id, saved.ReviewFingerprint,
            [new(finding.Id, QuestionnaireFindingDecisionKind.Approve)], true));
        var intelligence = new ResearchIntelligenceService(env.Scope.ContextFactory, env.CurrentUser, env.Workspaces, env.Clock);
        Assert.False((await intelligence.BuildStatisticalContextSummariesAsync(ws.Id)).Single(s => s.RunId == finding.Id).IsPotentiallyStale);
        string historicalResults;
        await using (var db = env.Scope.ContextFactory.CreateDbContext())
        {
            historicalResults = (await db.ResearchAnalysisRuns.SingleAsync(r => r.Id == finding.Id)).ResultsJson;
            // Legacy/restored sources can retain their revision integer. Fingerprints, rather than
            // that integer alone, are the existing workflow's authority for current approval.
            if (change == "response")
                (await db.QuestionnaireResponseValues.FirstAsync(v => v.QuestionId == finding.QuestionId)).RawValue = "Changed legacy value";
            else if (change == "classification")
            {
                var item = await db.QuestionnaireQuestions.SingleAsync(i => i.Id == finding.QuestionId);
                item.FieldRole = QuestionnaireFieldRole.Administrative;
                item.ClassificationConfirmed = true;
            }
            else if (change == "relationship")
                (await db.QuestionnaireQuestions.SingleAsync(i => i.Id == finding.QuestionId)).MappingStatus = QuestionnaireMappingStatus.RequiresReview;
            else db.ResearchAnalysisRuns.Remove(await db.ResearchAnalysisRuns.SingleAsync(r => r.Id == saved.Id));
            await db.SaveChangesAsync();
        }
        var summaries = await intelligence.BuildStatisticalContextSummariesAsync(ws.Id);
        Assert.DoesNotContain(summaries, s => s.RunId == finding.Id && !s.IsPotentiallyStale);
        await using var verify = env.Scope.ContextFactory.CreateDbContext();
        Assert.Equal(q.DatasetRevision, (await verify.ResearchQuestionnaires.SingleAsync(i => i.Id == q.Id)).DatasetRevision);
        Assert.Equal(historicalResults, (await verify.ResearchAnalysisRuns.SingleAsync(r => r.Id == finding.Id)).ResultsJson);
        Assert.Empty(await verify.AiUsageRecords.ToListAsync());
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    public async Task Batch1_InstrumentDerivedQuestionsDiscloseCollectionStageWithoutAssumingCausality(int itemCount, bool collected)
    {
        using var env = new TestEnv();
        var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901902", "Agricultural research support");
        var q = await env.Questionnaires.CreateAsync(ws.Id, new("Research support experiences"));
        var items = Enumerable.Range(0, itemCount).Select(i => new SaveQuestionnaireQuestionRequest(Guid.NewGuid(),
            "Research resources", "Q" + i, "Describe support experience " + i,
            QuestionnaireQuestionType.OpenEndedText, false, i, [])).ToArray();
        q = await env.Questionnaires.SaveQuestionsAsync(ws.Id, q.Id, items);
        if (collected) await env.Questionnaires.SaveRespondentAsync(ws.Id, q.Id,
            new(null, "SYNTHETIC-1", null, items.Select(i => new SaveRespondentAnswerRequest(i.Id, "Documented support")).ToArray()));
        var intelligence = new ResearchIntelligenceService(env.Scope.ContextFactory, env.CurrentUser, env.Workspaces, env.Clock);
        var proposal = Assert.Single(await intelligence.SuggestQuestionnaireGroundedResearchQuestionsAsync(ws.Id));
        Assert.Equal(collected, proposal.Rationale.Contains("Retrospective exploratory", StringComparison.Ordinal));
        Assert.DoesNotContain("influence", proposal.ProposedResearchQuestion, StringComparison.OrdinalIgnoreCase);
        Assert.False(proposal.IsExactItemPromotion);
        Assert.Equal(itemCount, proposal.SupportingQuestionIds.Count);
        await using var db = env.Scope.ContextFactory.CreateDbContext();
        Assert.Empty(await db.ResearchQuestions.ToListAsync());
        Assert.Empty(await db.AiUsageRecords.ToListAsync());
    }
}
