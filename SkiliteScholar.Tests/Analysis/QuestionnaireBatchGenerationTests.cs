using System.Text.Json;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Infrastructure.Questionnaires;

namespace SkiliteScholar.Tests.Analysis;

public sealed partial class ResearchAnalysisAndChartsTests
{
    [Fact]
    public async Task PartB_BatchGeneration_PreservesSuccessAndRetriesOnlyFailedInstrumentAfterServiceRecreation()
    {
        using var env = new TestEnv();
        var (_, workspace) = await env.RegisterAndCreateWorkspaceAsync("0549950279", "Synthetic multiple instruments");
        var objective = await SeedAlignmentPlan(env, workspace.Id, "Investigate agricultural marketplace practices");
        var alignment = Alignment(env);
        async Task<Guid> ApprovePlan(string population)
        {
            var review = await alignment.ReviewAsync(workspace.Id);
            var plan = await alignment.ProposeInstrumentAsync(workspace.Id, review.Input.Fingerprint,
                new InstrumentPlan("Questionnaire", population, "Marketplace practices", "Baseline", [objective], [], ["practices"], "Planned evidence only"));
            review = await alignment.ReviewAsync(workspace.Id);
            await alignment.DecideAsync(new(workspace.Id, plan.Id, plan.Version, review.Input.Fingerprint, AlignmentReviewStatus.Approved));
            return plan.Id;
        }
        var farmers = await ApprovePlan("Farmers"); var buyers = await ApprovePlan("Buyers");
        var current = await alignment.ReviewAsync(workspace.Id);
        var item = new GeneratedQuestionnaireItem("Q01", "Describe your marketplace practices", QuestionnaireQuestionType.OpenEndedText,
            "Practices", false, [], [objective], [], "practices", "Thematic review", "Supports practice investigation");
        var ai = new PlanningAi { Payload = JsonSerializer.Serialize(new GeneratedQuestionnaireDraft("Voluntary study", "", "", "Thank you", [item])) };
        ai.OnGenerate = () => ai.Fail = ai.Calls == 2;
        var generator = new QuestionnaireDraftGenerationService(alignment, env.Questionnaires, ai, env.Scope.ContextFactory);
        var batch = new QuestionnaireBatchGenerationService(generator, env.Questionnaires, alignment);
        var operation = Guid.NewGuid();
        QuestionnaireGenerationRequest Request(Guid plan, string population) => new(workspace.Id, current.Input.Fingerprint,
            population + " instrument", population, "Marketplace practices", "Baseline", 1, "Plain English", "Appropriate stakeholder language",
            InstrumentPlanId: plan, ExternalTransmissionApproved: true);
        var first = await batch.GenerateAsync(operation, [Request(farmers, "Farmers"), Request(buyers, "Buyers")]);
        var retained = Assert.Single(first.Completed);
        Assert.Single(first.Errors);
        Assert.Equal("Farmers", retained.TargetPopulation);
        Assert.Single(await env.Questionnaires.ListAsync(workspace.Id));
        ai.OnGenerate = null; ai.Fail = false;
        current = await alignment.ReviewAsync(workspace.Id);
        batch = new(new QuestionnaireDraftGenerationService(alignment, env.Questionnaires, ai, env.Scope.ContextFactory), env.Questionnaires, alignment);
        var retried = await batch.GenerateAsync(operation, [Request(farmers, "Farmers"), Request(buyers, "Buyers")]);
        Assert.Equal(2, retried.Completed.Count);
        Assert.Empty(retried.Errors);
        Assert.Equal(3, ai.Calls);
        Assert.Contains(retried.Completed, q => q.Id == retained.Id);
        Assert.Equal(new[] { "Buyers", "Farmers" }, retried.Completed.Select(q => q.TargetPopulation).Order());
        var details = await Task.WhenAll(retried.Completed.Select(q => env.Questionnaires.GetByIdAsync(workspace.Id, q.Id)));
        Assert.All(details, q => { Assert.Empty(q!.Respondents); Assert.Equal("Q01", Assert.Single(q.Questions).VariableCode); });
        Assert.NotEqual(details[0]!.Questions[0].Id, details[1]!.Questions[0].Id);
    }
}
