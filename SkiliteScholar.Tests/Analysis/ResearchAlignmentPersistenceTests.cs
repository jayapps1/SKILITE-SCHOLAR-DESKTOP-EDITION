using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Infrastructure.ResearchStarter;

namespace SkiliteScholar.Tests.Analysis;

public sealed partial class ResearchAnalysisAndChartsTests
{
    private static ResearchAlignmentService Alignment(TestEnv env, IAiGenerationService? ai = null) => new(env.Scope.ContextFactory, env.CurrentUser, env.Workspaces, env.MemoryCache, env.Clock, ai);
    private static async Task<Guid> SeedAlignmentPlan(TestEnv env, Guid workspace, string statement = "Investigate existing practice challenges")
    {
        var id = Guid.NewGuid();
        await using var db = env.Scope.ContextFactory.CreateDbContext();
        var ws = await db.Workspaces.SingleAsync(w => w.Id == workspace);
        var starter = Domain.ResearchStarter.ResearchStarter.SeedFromWorkspace(ws, env.Clock.GetUtcNow().UtcDateTime);
        starter.ProjectDescription = "Synthetic research planning fixture";
        starter.Objectives.Add(new() { Id = id, ResearchStarterId = starter.Id, Statement = statement, CreatedUtc = env.Clock.GetUtcNow().UtcDateTime, UpdatedUtc = env.Clock.GetUtcNow().UtcDateTime });
        db.ResearchStarters.Add(starter); await db.SaveChangesAsync(); return id;
    }
    [Fact]
    public async Task Alignment_T09_T13_T14_T16_T17_T30_T31_T32_T34_ReviewPersistenceRejectionAndStaleApprovals()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549950311", "Alignment persistence");
        var objective = await SeedAlignmentPlan(env, ws.Id); var service = Alignment(env);
        var initial = await service.ReviewAsync(ws.Id);
        var review = await service.RecommendAsync(new(ws.Id, initial.Input.Fingerprint, ResearchPlanningTask.Instruments));
        Assert.Empty(await service.ApprovedWriterContextAsync(ws.Id));
        var instrument = Assert.Single(review.Entries, e => e.Suggestion.Kind == AlignmentComponentKind.Instrument);
        var approved = await service.DecideAsync(new(ws.Id, instrument.Id, instrument.Version, review.Input.Fingerprint, AlignmentReviewStatus.Approved));
        Assert.Equal(AlignmentReviewStatus.Approved, approved.Status);
        Assert.Contains("not completed activities", await Alignment(env).ApprovedWriterContextAsync(ws.Id));
        await Assert.ThrowsAsync<ResearchStarterConcurrencyException>(() => service.DecideAsync(new(ws.Id, instrument.Id, instrument.Version, review.Input.Fingerprint, AlignmentReviewStatus.Rejected)));
        var evidence = review.Entries.Single(e => e.Suggestion.Kind == AlignmentComponentKind.Evidence);
        var current = await service.ReviewAsync(ws.Id);
        await service.DecideAsync(new(ws.Id, evidence.Id, evidence.Version, current.Input.Fingerprint, AlignmentReviewStatus.Rejected));
        var repeated = await service.RecommendAsync(new(ws.Id, current.Input.Fingerprint, ResearchPlanningTask.Instruments));
        Assert.Single(repeated.Entries, e => e.Id == evidence.Id && e.Status == AlignmentReviewStatus.Rejected);
        var withAim = await service.RecommendAsync(new(ws.Id, current.Input.Fingerprint, ResearchPlanningTask.Aim));
        var staleAim = withAim.Entries.Single(e => e.Suggestion.Kind == AlignmentComponentKind.Aim);
        var withQuestion = await service.RecommendAsync(new(ws.Id, current.Input.Fingerprint, ResearchPlanningTask.Questions));
        var orphanedQuestion = withQuestion.Entries.Single(e => e.Suggestion.Kind == AlignmentComponentKind.Question);
        await using (var db = env.Scope.ContextFactory.CreateDbContext()) { var o = await db.ResearchObjectives.SingleAsync(o => o.Id == objective); o.Statement = "Review literature evidence"; await db.SaveChangesAsync(); }
        var changed = await Alignment(env).ReviewAsync(ws.Id);
        Assert.Equal(AlignmentReviewStatus.RequiresReview, changed.Entries.Single(e => e.Id == approved.Id).Status);
        Assert.Equal(AlignmentReviewStatus.Outdated, changed.Entries.Single(e => e.Id == staleAim.Id).Status);
        Assert.Equal(AlignmentReviewStatus.Rejected, (await service.DecideAsync(new(ws.Id, staleAim.Id, staleAim.Version, changed.Input.Fingerprint, AlignmentReviewStatus.Rejected))).Status);
        Assert.Empty(await service.ApprovedWriterContextAsync(ws.Id));
        await using (var remove = env.Scope.ContextFactory.CreateDbContext()) { remove.ResearchObjectives.Remove(await remove.ResearchObjectives.SingleAsync(o => o.Id == objective)); await remove.SaveChangesAsync(); }
        var orphaned = await service.ReviewAsync(ws.Id);
        Assert.Equal(AlignmentReviewStatus.Rejected, (await service.DecideAsync(new(ws.Id, orphanedQuestion.Id, orphanedQuestion.Version, orphaned.Input.Fingerprint, AlignmentReviewStatus.Rejected))).Status);
        await using (var db = env.Scope.ContextFactory.CreateDbContext()) Assert.True(await db.ResearchAlignmentRevisions.CountAsync() >= 4);
    }
    [Fact]
    public async Task Alignment_T08_T09_T10_T15_T25_T26_T29_ManyToManyCanonicalApprovalAndImpact()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549950312", "Alignment relationships");
        var objective = await SeedAlignmentPlan(env, ws.Id); var service = Alignment(env);
        var initial = await service.ReviewAsync(ws.Id);
        var suggested = await service.RecommendAsync(new(ws.Id, initial.Input.Fingerprint, ResearchPlanningTask.Questions));
        var question = Assert.Single(suggested.Entries);
        var approved = await service.DecideAsync(new(ws.Id, question.Id, question.Version, suggested.Input.Fingerprint, AlignmentReviewStatus.Approved));
        var secondObjective = Guid.NewGuid();
        await using (var add = env.Scope.ContextFactory.CreateDbContext())
        {
            var starter = await add.ResearchStarters.SingleAsync(s => s.WorkspaceId == ws.Id);
            add.ResearchObjectives.Add(new() { Id = secondObjective, ResearchStarterId = starter.Id, Statement = "Examine existing practice challenges", DisplayOrder = 1, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow });
            await add.SaveChangesAsync();
        }
        var beforeLinks = await service.ReviewAsync(ws.Id);
        var links = await service.RecommendAsync(new(ws.Id, beforeLinks.Input.Fingerprint, ResearchPlanningTask.CheckAlignment));
        var extraLink = links.Entries.Single(e => e.Suggestion.Kind == AlignmentComponentKind.Relationship && e.Suggestion.SourceId == secondObjective);
        await service.DecideAsync(new(ws.Id, extraLink.Id, extraLink.Version, links.Input.Fingerprint, AlignmentReviewStatus.Approved, ImpactReviewed: true));
        var beforeReorder = await service.ReviewAsync(ws.Id);
        await using (var reorder = env.Scope.ContextFactory.CreateDbContext())
        {
            foreach (var item in await reorder.ResearchObjectives.ToListAsync()) item.DisplayOrder = 5 - item.DisplayOrder;
            await reorder.SaveChangesAsync();
        }
        Assert.Equal(beforeReorder.Input.Fingerprint, (await service.ReviewAsync(ws.Id)).Input.Fingerprint);
        var impact = await service.PreviewImpactAsync(ws.Id, objective);
        Assert.Contains(approved.Suggestion.TargetId!.Value, impact.Questions);
        var current = await service.ReviewAsync(ws.Id);
        var rewrite = await service.RecommendAsync(new(ws.Id, current.Input.Fingerprint, ResearchPlanningTask.ImproveQuestion, SelectedComponentId: approved.Suggestion.TargetId));
        var edit = rewrite.Entries.Last(e => e.Suggestion.TargetId == approved.Suggestion.TargetId && e.Status == AlignmentReviewStatus.Suggested);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.DecideAsync(new(ws.Id, edit.Id, edit.Version, rewrite.Input.Fingerprint, AlignmentReviewStatus.Approved, "Revised question?")));
        await service.DecideAsync(new(ws.Id, edit.Id, edit.Version, rewrite.Input.Fingerprint, AlignmentReviewStatus.Approved, "Revised question?", true, true));
        await using var db = env.Scope.ContextFactory.CreateDbContext();
        var stored = await db.ResearchQuestions.SingleAsync(q => q.Id == approved.Suggestion.TargetId);
        Assert.Equal("Revised question?", stored.QuestionText);
        Assert.Contains(objective, stored.GetRelatedObjectiveIds());
        Assert.Contains(secondObjective, stored.GetRelatedObjectiveIds());
    }
    [Fact]
    public async Task Alignment_T18_T19_T23_T27_T35_T36_MultipleInstrumentsNoRespondentContentOrFavourableOutcomeDependence()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549950313", "Alignment questionnaire structure");
        foreach (var pop in new[] { "Farmers", "Buyers" })
        {
            var q = await env.Questionnaires.CreateAsync(ws.Id, new(pop + " survey"));
            var item = Guid.NewGuid();
            q = await env.Questionnaires.SaveQuestionsAsync(ws.Id, q.Id, [new(item, "Needs", "Q01", "Required market features", Domain.Questionnaires.QuestionnaireQuestionType.OpenEndedText, false, 0, [])]);
            await env.Questionnaires.ConfigureStudyAsync(ws.Id, q.Id, q.DatasetRevision, pop, "Requirements collection", true);
            await env.Questionnaires.SaveRespondentAsync(ws.Id, q.Id, new(null, "SECRET RESPONDENT", null, [new(item, "SECRET FAVOURABLE OUTCOME")]));
        }
        var service = Alignment(env); var review = await service.ReviewAsync(ws.Id);
        Assert.Equal(2, review.Input.Components.Count(c => c.Kind == AlignmentComponentKind.Item));
        Assert.Equal(2, review.Input.Components.Count(c => c.Kind == AlignmentComponentKind.Questionnaire));
        Assert.DoesNotContain("SECRET", JsonSerializer.Serialize(review.Input));
        var proposed = await service.RecommendAsync(new(ws.Id, review.Input.Fingerprint, ResearchPlanningTask.Questionnaires));
        Assert.Contains(proposed.Entries, e => e.Suggestion.Kind == AlignmentComponentKind.Objective && e.Suggestion.Explanation.Contains("Retrospective"));
        Assert.All(proposed.Input.Components.Where(c => c.Kind == AlignmentComponentKind.Questionnaire), c => Assert.True(c.IsSimulated));
    }
    [Fact]
    public async Task Alignment_T37_T38_UnauthorizedWorkspacesAndSessionsAreRejected()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549950314", "Alignment isolation");
        var service = Alignment(env);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReviewAsync(Guid.NewGuid()));
        await env.RegisterAndCreateWorkspaceAsync("0549950315", "Other isolated researcher");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReviewAsync(ws.Id));
    }
    private sealed class PlanningAi : IAiGenerationService
    {
        public int Calls; public string LastPrompt = ""; public bool Fail; public string Payload = "{\"suggestions\":[]}"; public Action? OnGenerate;
        public Task<AiGenerationResponse> GenerateTextAsync(string systemInstruction, string userPrompt, Guid? workspaceId = null, string? modelOverride = null,
            int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested(); Calls++; LastPrompt = userPrompt;
            OnGenerate?.Invoke();
            return Task.FromResult(new AiGenerationResponse(!Fail, Guid.NewGuid(), Payload, null, "fixture", 1, 1, default, null, null, 1, default, Fail ? "Controlled failure" : null, DateTime.UtcNow));
        }
    }
    [Fact]
    public async Task Alignment_T22_T25_T27_T44_BaselineServiceAssessmentIsNotForcedIntoPostImplementationEvaluation()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549950319", "Business baseline alignment");
        var objective = await SeedAlignmentPlan(env, ws.Id, "Assess customer satisfaction with existing services");
        var q = await env.Questionnaires.CreateAsync(ws.Id, new("Existing service baseline survey")); var item = Guid.NewGuid();
        q = await env.Questionnaires.SaveQuestionsAsync(ws.Id, q.Id, [new(item, "Satisfaction", "Q01", "Customer satisfaction with the current service", Domain.Questionnaires.QuestionnaireQuestionType.SingleChoice, false, 0, ["Satisfied", "Unsatisfied"])]);
        await env.Questionnaires.ConfigureStudyAsync(ws.Id, q.Id, q.DatasetRevision, "Customers", "Baseline assessment of existing services", false);
        var service = Alignment(env); var review = await service.ReviewAsync(ws.Id);
        var suggestions = await service.RecommendAsync(new(ws.Id, review.Input.Fingerprint, ResearchPlanningTask.CheckAlignment));
        var link = suggestions.Entries.Single(e => e.Suggestion.Kind == AlignmentComponentKind.Relationship && e.Suggestion.TargetId == item);
        Assert.NotEqual(AlignmentConfidence.ContextRequired, link.Suggestion.Confidence);
        await service.DecideAsync(new(ws.Id, link.Id, link.Version, suggestions.Input.Fingerprint, AlignmentReviewStatus.Approved, ImpactReviewed: true));
        var approved = await service.ReviewAsync(ws.Id);
        Assert.DoesNotContain(approved.Issues, i => i.Severity == "Serious inconsistency");
        Assert.False(LocalResearchAlignmentPlanner.RequiresPostUseEvidence("Assess customer satisfaction with existing services"));
        Assert.True(LocalResearchAlignmentPlanner.RequiresPostUseEvidence("Evaluate the usability of the implemented platform"));
        var demographics = await env.Questionnaires.CreateAsync(ws.Id, new("Existing demographic stratification instrument")); var role = Guid.NewGuid();
        await env.Questionnaires.SaveQuestionsAsync(ws.Id, demographics.Id, [new(role, "Characteristics", "Q01", "Role", Domain.Questionnaires.QuestionnaireQuestionType.SingleChoice, false, 0, ["Customer", "Staff"])]);
        await using (var existing = env.Scope.ContextFactory.CreateDbContext())
        {
            existing.QuestionnaireQuestionMappings.Add(new() { Id = Guid.NewGuid(), QuestionId = role, ResearchObjectiveId = objective,
                MappingNotes = "Existing researcher-established stratification link", CreatedUtc = DateTime.UtcNow });
            (await existing.QuestionnaireQuestions.SingleAsync(i => i.Id == role)).MappingStatus = Domain.Questionnaires.QuestionnaireMappingStatus.Manual;
            await existing.SaveChangesAsync();
        }
        var impact = await service.PreviewImpactAsync(ws.Id, objective);
        Assert.Equal(2, impact.Questionnaires.Count); Assert.Equal(2, impact.Mappings.Count);
        Assert.Contains(demographics.Id, impact.Questionnaires);
        var questionnaireImpact = await service.PreviewImpactAsync(ws.Id, demographics.Id);
        Assert.Single(questionnaireImpact.Mappings); Assert.Contains(demographics.Id, questionnaireImpact.Questionnaires);
        await using var db = env.Scope.ContextFactory.CreateDbContext();
        Assert.Contains(await db.QuestionnaireQuestionMappings.ToListAsync(), m => m.QuestionId == item && m.ResearchObjectiveId == objective);
    }
    [Fact]
    public async Task Alignment_T17_T18_T20_ManualAndCombinedInstrumentsKeepPopulationAndStageIndependent()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549950317", "Alignment instrument plans");
        var objective = await SeedAlignmentPlan(env, ws.Id); var service = Alignment(env); var review = await service.ReviewAsync(ws.Id);
        var plan = new InstrumentPlan("Interview guide", "Farmers", "Needs", "Before intervention", [objective], [], ["Needs"], "Proposed only");
        var first = await service.ProposeInstrumentAsync(ws.Id, review.Input.Fingerprint, plan);
        var second = await service.ProposeInstrumentAsync(ws.Id, review.Input.Fingerprint, plan with { Purpose = "Existing practices" });
        var combined = await service.CombineInstrumentPlansAsync(ws.Id, review.Input.Fingerprint, first.Id, second.Id);
        Assert.Equal(AlignmentReviewStatus.Suggested, combined.Status); Assert.Equal("Farmers", combined.Suggestion.Instrument!.Population);
        Assert.Contains("Needs", combined.Suggestion.Instrument.Purpose); Assert.Contains("Existing practices", combined.Suggestion.Instrument.Purpose);
        var other = await service.ProposeInstrumentAsync(ws.Id, review.Input.Fingerprint, plan with { Population = "Buyers" });
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CombineInstrumentPlansAsync(ws.Id, review.Input.Fingerprint, first.Id, other.Id));
        Assert.Empty(await service.ApprovedWriterContextAsync(ws.Id));
    }
    [Fact]
    public async Task Alignment_T15_T25_T29_T30_ManualStarterSaveCannotBypassApprovedPlanImpactReview()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549950318", "Alignment manual revision");
        var objective = await SeedAlignmentPlan(env, ws.Id); var service = Alignment(env);
        var starterService = new ResearchStarterService(env.Scope.ContextFactory, env.CurrentUser, env.Workspaces, env.MemoryCache, env.Clock,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ResearchStarterService>.Instance);
        var review = await service.ReviewAsync(ws.Id);
        var recommended = await service.RecommendAsync(new(ws.Id, review.Input.Fingerprint, ResearchPlanningTask.Instruments));
        var plan = recommended.Entries.Single(e => e.Suggestion.Kind == AlignmentComponentKind.Instrument);
        await service.DecideAsync(new(ws.Id, plan.Id, plan.Version, recommended.Input.Fingerprint, AlignmentReviewStatus.Approved));
        var dto = await starterService.GetForWorkspaceAsync(ws.Id);
        // DTO/request share the canonical field names; serialization preserves every existing custom/extended field.
        var request = JsonSerializer.Deserialize<SaveResearchStarterRequest>(JsonSerializer.Serialize(dto))! with
        { ExpectedConcurrencyVersion = dto!.ConcurrencyVersion, Objectives = [new(objective, "Investigate revised challenges", null, 0)] };
        await Assert.ThrowsAsync<ResearchStarterConcurrencyException>(() => starterService.SaveDraftAsync(ws.Id, request));
        review = await service.ReviewAsync(ws.Id);
        await starterService.SaveDraftAsync(ws.Id, request with { AlignmentImpactFingerprint = review.Input.Fingerprint, ApproveAlignmentAmendment = true });
        var after = await service.ReviewAsync(ws.Id);
        Assert.Equal(AlignmentReviewStatus.RequiresReview, after.Entries.Single(e => e.Id == plan.Id).Status);
        await using var db = env.Scope.ContextFactory.CreateDbContext();
        Assert.Contains(await db.ResearchAlignmentRevisions.ToListAsync(), r => r.Reason.Contains("manual edit") && r.SnapshotJson.Contains("Investigate existing practice challenges"));
    }
    [Fact]
    public async Task Alignment_T39_T40_T41_T49_T50_MockedProviderFailureRetryDedupUnknownIdsAndCancellation()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549950316", "Alignment mocked provider");
        await SeedAlignmentPlan(env, ws.Id); var ai = new PlanningAi { Fail = true }; var service = Alignment(env, ai);
        var dataset = await env.Questionnaires.CreateAsync(ws.Id, new("Synthetic approved finding source")); var itemId = Guid.NewGuid();
        await env.Questionnaires.SaveQuestionsAsync(ws.Id, dataset.Id, [new(itemId, "Practice", "Q01", "Existing practice challenge", Domain.Questionnaires.QuestionnaireQuestionType.SingleChoice, false, 0, ["Yes", "No"])]);
        await env.Questionnaires.SaveRespondentAsync(ws.Id, dataset.Id, new(null, "SYNTHETIC PRIVATE ROW", null, [new(itemId, "Yes")]));
        var calculated = (await env.Analysis.AnalyseQuestionnairesAsync(new(ws.Id, [dataset.Id]))).Questionnaires.Single().Results.Single();
        await env.Analysis.SaveAnalysisRunAsync(new(ws.Id, dataset.Id, "FAVOURABLE FINDING SENTINEL", calculated, Status: Domain.Analysis.AnalysisFindingStatus.ApprovedFinding));
        var review = await service.ReviewAsync(ws.Id);
        Assert.Contains(review.Input.Components, c => c.Kind == AlignmentComponentKind.Finding && c.Text == "FAVOURABLE FINDING SENTINEL");
        var request = new AlignmentGenerationRequest(ws.Id, review.Input.Fingerprint, ResearchPlanningTask.Aim, true, true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RecommendAsync(request)); Assert.Equal(1, ai.Calls);
        ai.Fail = false; ai.Payload = JsonSerializer.Serialize(new { suggestions = new[] { new AlignmentSuggestion(AlignmentComponentKind.Aim, "Investigate documented stakeholder needs", "Fixture planning suggestion") } });
        await Task.WhenAll(service.RecommendAsync(request), service.RecommendAsync(request)); Assert.Equal(2, ai.Calls);
        await Alignment(env, ai).RecommendAsync(request); Assert.Equal(2, ai.Calls); // durable receipt survives service recreation
        Assert.DoesNotContain("Respondent", ai.LastPrompt);
        Assert.DoesNotContain("FAVOURABLE FINDING SENTINEL", ai.LastPrompt);
        Assert.DoesNotContain("SYNTHETIC PRIVATE ROW", ai.LastPrompt);
        Assert.DoesNotContain("ResearcherId", ai.LastPrompt);
        var bad = ai.Payload = JsonSerializer.Serialize(new { suggestions = new[] { new AlignmentSuggestion(AlignmentComponentKind.Objective, "Review a construct", "Invalid target fixture", SourceId: Guid.NewGuid()) } });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.RecommendAsync(request with { Task = ResearchPlanningTask.Objectives }));
        var cancelled = new CancellationToken(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RecommendAsync(request, cancelled));
        using var inFlight = new CancellationTokenSource();
        ai.Payload = JsonSerializer.Serialize(new { suggestions = new[] { new AlignmentSuggestion(AlignmentComponentKind.Methodology, "Controlled cancelled recommendation", "Cancellation fixture") } });
        ai.OnGenerate = inFlight.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.RecommendAsync(request with { Task = ResearchPlanningTask.Methodology }, inFlight.Token));
        Assert.Single((await service.ReviewAsync(ws.Id)).Entries);
    }
}
