using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Infrastructure.Analysis;
using SkiliteScholar.Infrastructure.ResearchStarter;
using Microsoft.Extensions.Logging.Abstractions;

namespace SkiliteScholar.Tests.Analysis;

public sealed partial class ResearchAnalysisAndChartsTests
{
    [Fact]
    public async Task D2_LegacyQuestionnaireFirstApprovalUsesCanonicalRevisionsNotificationsAndNoDestructiveReplacement()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901219", "Questionnaire first shared context");
        var item = Guid.NewGuid(); var admin = Guid.NewGuid(); var questionnaire = await env.Questionnaires.CreateAsync(ws.Id, new("Independent requirements instrument"));
        questionnaire = await env.Questionnaires.SaveQuestionsAsync(ws.Id, questionnaire.Id,
            [new(item, "Institutional requirements", "Q1", "Which support requirements matter to this study?", QuestionnaireQuestionType.ShortText, false, 0, []),
             new(admin, "Institutional requirements", "TRACK", "Internal tracking code", QuestionnaireQuestionType.ShortText, false, 1, [])]);
        await env.Questionnaires.SetClassificationAsync(ws.Id, questionnaire.Id, admin, questionnaire.DatasetRevision, QuestionnaireFieldRole.Administrative);
        var changes = new ResearchContextChanges(); var notifications = 0; changes.Changed += (_, _) => notifications++;
        var intelligence = new ResearchIntelligenceService(env.Scope.ContextFactory, env.CurrentUser, env.Workspaces, env.Clock, changes);
        var starter = new ResearchStarterService(env.Scope.ContextFactory, env.CurrentUser, env.Workspaces, env.MemoryCache, env.Clock, NullLogger<ResearchStarterService>.Instance);
        Assert.Null(await starter.GetForWorkspaceAsync(ws.Id));
        var proposals = await intelligence.SuggestQuestionnaireGroundedResearchQuestionsAsync(ws.Id);
        var proposal = Assert.Single(proposals); Assert.DoesNotContain(admin, proposal.SupportingQuestionIds); Assert.False(proposal.IsExactItemPromotion);
        Assert.NotEqual("Which support requirements matter to this study?", proposal.ProposedResearchQuestion);
        Assert.Equal(1, await intelligence.ApproveResearchQuestionSuggestionsAsync(ws.Id, [proposal.ProposedResearchQuestion]));
        var current = (await starter.GetForWorkspaceAsync(ws.Id))!; var question = Assert.Single(current.Questions);
        Assert.True(current.ContextRevision > 0); Assert.Equal(1, notifications);
        Assert.Equal(0, await intelligence.ApproveResearchQuestionSuggestionsAsync(ws.Id, [proposal.ProposedResearchQuestion]));
        Assert.Equal(current.ContextRevision, (await starter.GetForWorkspaceAsync(ws.Id))!.ContextRevision); Assert.Equal(1, notifications);
        await Assert.ThrowsAsync<InvalidOperationException>(() => intelligence.ApproveResearchQuestionSuggestionsAsync(ws.Id, ["What revised institutional requirements should be examined?"], replaceExisting: true));
        Assert.Equal(question.Id, Assert.Single((await starter.GetForWorkspaceAsync(ws.Id))!.Questions).Id);
        await using var db = env.Scope.ContextFactory.CreateDbContext(); Assert.Empty(await db.AiUsageRecords.ToListAsync()); Assert.True(await db.ResearchAlignmentRevisions.AnyAsync());
    }

    [Fact]
    public async Task D2_ArchivedComponentsAreExcludedFromAutomaticMappingSynthesisAndActiveWriterContextWithoutDeletingHistory()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901220", "Archived context exclusion");
        var objective = await SeedAlignmentPlan(env, ws.Id, "To examine institutional attendance support requirements.");
        var item = Guid.NewGuid(); var unmapped = Guid.NewGuid(); var questionnaire = await env.Questionnaires.CreateAsync(ws.Id, new("Independent evidence instrument"));
        questionnaire = await env.Questionnaires.SaveQuestionsAsync(ws.Id, questionnaire.Id,
            [new(item, "Requirements", "Q1", "Institutional attendance support requirements", QuestionnaireQuestionType.ShortText, false, 0, []),
             new(unmapped, "Requirements", "Q2", "Institutional attendance support requirements", QuestionnaireQuestionType.ShortText, false, 1, [])]);
        await env.Questionnaires.SaveQuestionMappingsAsync(ws.Id, questionnaire.Id, item, new([objective], [], null));
        var service = Synchronizer(env); var before = await service.GetCanonicalStructureAsync(ws.Id);
        await service.SetComponentArchivedAsync(new(ws.Id, objective, AlignmentComponentKind.Objective, before.Context.Fingerprint, true, "Archive superseded study scope; preserve history"), true);
        Assert.Empty(await env.Analysis.SynthesizeObjectivesAcrossQuestionnairesAsync(ws.Id));
        var proposed = await env.Questionnaires.SuggestMappingsAsync(ws.Id, questionnaire.Id);
        Assert.DoesNotContain(objective, Assert.Single(proposed, p => p.QuestionId == unmapped).ObjectiveIds);
        var retained = Assert.Single(proposed, p => p.QuestionId == item);
        Assert.Contains(objective, retained.ObjectiveIds);
        Assert.Equal(QuestionnaireMappingStatus.RequiresReview, retained.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => env.Questionnaires.SaveQuestionMappingsAsync(ws.Id, questionnaire.Id, item, new([objective], [], null)));
        var starter = new ResearchStarterService(env.Scope.ContextFactory, env.CurrentUser, env.Workspaces, env.MemoryCache, env.Clock, NullLogger<ResearchStarterService>.Instance);
        Assert.Empty((await starter.GetForWorkspaceAsync(ws.Id))!.Objectives); Assert.Empty((await starter.ReopenAsDraftAsync(ws.Id)).Objectives);
        var section = await ComponentManuscript(env, ws.Id, "1. To examine institutional attendance support requirements.");
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ReviewSectionComponentsAsync(new(ws.Id, section, Guid.NewGuid(), 1)));
        await using var verify = env.Scope.ContextFactory.CreateDbContext(); Assert.Equal(objective, (await verify.ResearchObjectives.SingleAsync()).Id);
        Assert.Equal(objective, (await verify.QuestionnaireQuestionMappings.SingleAsync()).ResearchObjectiveId);
    }
    [Fact]
    public async Task D2_UnequalFiveObjectivesAndFourQuestionsAreAllowedButUnsupportedOneToOneManuscriptClaimsNeedReview()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901215", "Unequal academic relationships");
        var first = await SeedAlignmentPlan(env, ws.Id, "To examine documented practice 1."); var ids = new List<Guid> { first };
        await using (var db = env.Scope.ContextFactory.CreateDbContext())
        {
            var starter = await db.ResearchStarters.SingleAsync();
            for (var i = 2; i <= 5; i++) { var id = Guid.NewGuid(); ids.Add(id); db.ResearchObjectives.Add(new() { Id = id, ResearchStarterId = starter.Id, Statement = $"To examine documented practice {i}.", DisplayOrder = i - 1, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow }); }
            for (var i = 0; i < 4; i++)
            { var q = new ResearchQuestion { Id = Guid.NewGuid(), ResearchStarterId = starter.Id, QuestionText = $"What documented requirements inform practice {i + 1}?", DisplayOrder = i, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow }; q.SetRelatedObjectiveIds(i == 0 ? [ids[0], ids[1]] : i == 3 ? [ids[3], ids[4]] : [ids[i + 1]]); db.ResearchQuestions.Add(q); }
            await db.SaveChangesAsync();
        }
        var section = await ComponentManuscript(env, ws.Id, "The manuscript claims one-to-one correspondence.\n1. To examine documented practice 1.");
        var service = Synchronizer(env); var review = await service.ReviewSectionComponentsAsync(new(ws.Id, section, Guid.NewGuid(), 1));
        Assert.Contains(review.Notices, n => n.Contains("one-to-one"));
        await using (var db = env.Scope.ContextFactory.CreateDbContext()) { var row = await db.ResearchDocumentSections.SingleAsync(); row.PlainTextSnapshot = "1. To examine documented practice 1."; row.ConcurrencyVersion++; await db.SaveChangesAsync(); }
        var ordinary = await service.ReviewSectionComponentsAsync(new(ws.Id, section, Guid.NewGuid(), 2));
        Assert.DoesNotContain(ordinary.Notices, n => n.Contains("one-to-one"));
        var canonical = await service.GetCanonicalStructureAsync(ws.Id); Assert.Equal(5, canonical.Context.Components.Count(c => c.Kind == AlignmentComponentKind.Objective)); Assert.Equal(4, canonical.Context.Components.Count(c => c.Kind == AlignmentComponentKind.Question));
    }

    [Fact]
    public async Task D2_ActualForeignWorkspaceIdsAndAnotherResearcherCannotApproveOrReadAnOwnedSynchronization()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901216", "Owned synchronization");
        var other = await env.Workspaces.CreateAsync(new("Other owned research", null, SkiliteScholar.Domain.Workspaces.ResearchMode.Hybrid));
        var foreignObjective = await SeedAlignmentPlan(env, other.Id);
        var source = await ComponentManuscript(env, ws.Id, "1. To examine local evidence requirements."); var foreignSource = await ComponentManuscript(env, other.Id, "1. To examine other research requirements.");
        var service = Synchronizer(env); var review = await service.ReviewSectionComponentsAsync(new(ws.Id, source, Guid.NewGuid(), 1));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReviewSectionComponentsAsync(new(ws.Id, foreignSource, Guid.NewGuid(), 1)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ReviewSectionComponentsAsync(new(ws.Id, source, Guid.NewGuid(), 1,
            StructuredCandidates: [new(AlignmentComponentKind.Objective, "To examine local evidence requirements.", foreignObjective)])));
        await env.RegisterAndCreateWorkspaceAsync("0549901217", "Different researcher");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ApproveSectionComponentsAsync(ApproveAll(review)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ListComponentReviewsAsync(ws.Id));
        await using var verify = env.Scope.ContextFactory.CreateDbContext();
        Assert.Equal("Pending review", (await verify.ResearchSynchronizationReceipts.SingleAsync()).Status);
        Assert.Equal(foreignObjective, (await verify.ResearchObjectives.SingleAsync()).Id);
    }

    [Fact]
    public async Task D2_ConflictingResearchQuestionRevisionRequiresExplicitTargetAndRetainsOriginalIdentityAndHistory()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901218", "Research question revision");
        await SeedAlignmentPlan(env, ws.Id); var question = Guid.NewGuid();
        await using (var db = env.Scope.ContextFactory.CreateDbContext()) { var starter = await db.ResearchStarters.SingleAsync(); db.ResearchQuestions.Add(new() { Id = question, ResearchStarterId = starter.Id, QuestionText = "What current service practices are documented?", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow }); await db.SaveChangesAsync(); }
        const string revised = "What institutional requirements support the documented service practices?";
        var section = await ComponentManuscript(env, ws.Id, "1. " + revised, SectionClassification.ResearchQuestions, "Research Questions");
        var service = Synchronizer(env); var review = await service.ReviewSectionComponentsAsync(new(ws.Id, section, Guid.NewGuid(), 1,
            StructuredCandidates: [new(AlignmentComponentKind.Question, revised, question)]));
        Assert.Equal("What current service practices are documented?", review.Candidates[0].ApprovedWording);
        var approval = new ApproveResearchComponentsRequest(ws.Id, review.Id, review.Version, [new(review.Candidates[0].Id, ResearchComponentDecision.ApproveRevision)]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApproveSectionComponentsAsync(approval));
        await service.ApproveSectionComponentsAsync(approval with { ImpactReviewed = true });
        await using var verify = env.Scope.ContextFactory.CreateDbContext(); var row = await verify.ResearchQuestions.SingleAsync();
        Assert.Equal(question, row.Id); Assert.Equal(revised, row.QuestionText);
        Assert.Contains(await verify.ResearchAlignmentRevisions.Select(r => r.SnapshotJson).ToListAsync(), snapshot => snapshot.Contains("What current service practices are documented?"));
    }
    [Fact]
    public async Task D2_ManyToManyQuestionsAndInverseObjectivesRetainOriginatingIdentitiesWithUnequalCounts()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901211", "Social sciences relationships");
        var first = await SeedAlignmentPlan(env, ws.Id, "Examine current public service delivery practices"); var second = Guid.NewGuid();
        await using (var db = env.Scope.ContextFactory.CreateDbContext())
        { var starter = await db.ResearchStarters.SingleAsync(); db.ResearchObjectives.Add(new() { Id = second, ResearchStarterId = starter.Id, Statement = "Assess public service support requirements", DisplayOrder = 1, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow }); await db.SaveChangesAsync(); }
        const string q1 = "What practices and support requirements shape public service delivery?";
        const string q2 = "How do documented service practices affect administrative support needs?";
        var section = await ComponentManuscript(env, ws.Id, "1. " + q1 + "\n2. " + q2, SectionClassification.ResearchQuestions, "Research Questions");
        var service = Synchronizer(env);
        var review = await service.ReviewSectionComponentsAsync(new(ws.Id, section, Guid.NewGuid(), 1,
            StructuredCandidates: [new(AlignmentComponentKind.Question, q1, RelatedObjectiveIds: [first, second]), new(AlignmentComponentKind.Question, q2, RelatedObjectiveIds: [first])]));
        await service.ApproveSectionComponentsAsync(ApproveAll(review));
        var shared = await service.GetCanonicalStructureAsync(ws.Id); var questions = shared.Context.Components.Where(c => c.Kind == AlignmentComponentKind.Question).ToArray();
        Assert.Equal(2, questions.Length); Assert.Contains(questions, q => q.RelatedIds!.Count == 2); Assert.Equal(2, questions.Count(q => q.RelatedIds!.Contains(first)));
        var inverseText = "To document how administrative support requirements affect service governance.";
        await using (var db = env.Scope.ContextFactory.CreateDbContext())
        { var row = await db.ResearchDocumentSections.SingleAsync(s => s.Id == section); row.Classification = SectionClassification.ResearchObjectives; row.Title = "Study Objectives"; row.PlainTextSnapshot = "1. " + inverseText; row.ConcurrencyVersion++; await db.SaveChangesAsync(); }
        var inverse = await service.ReviewSectionComponentsAsync(new(ws.Id, section, Guid.NewGuid(), 2,
            StructuredCandidates: [new(AlignmentComponentKind.Objective, inverseText, OriginatingQuestionId: questions[0].Id)]));
        var approved = await service.ApproveSectionComponentsAsync(ApproveAll(inverse));
        var current = await service.GetCanonicalStructureAsync(ws.Id);
        Assert.Equal(3, current.Context.Components.Count(c => c.Kind == AlignmentComponentKind.Objective)); Assert.Equal(2, current.Context.Components.Count(c => c.Kind == AlignmentComponentKind.Question));
        Assert.Contains(approved.ApprovedComponentIds![0], current.Context.Components.Single(c => c.Id == questions[0].Id).RelatedIds!);
        Assert.DoesNotContain(current.Issues, i => i.Message.Contains("equal number", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task D2_CombinedAimApprovalAndDisplayReorderingPreserveCanonicalIdsAndDocumentStage()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901212", "Full final-year technical research");
        var section = await ComponentManuscript(env, ws.Id,
            "Research Aim\nTo investigate documented institutional needs for an attendance management system.\nSpecific Objectives\n1. To examine current recording practices.\n2. To evaluate documented technical verification requirements.",
            SectionClassification.ResearchObjectives, "Aim and Objectives");
        var service = Synchronizer(env); var review = await service.ReviewSectionComponentsAsync(new(ws.Id, section, Guid.NewGuid(), 1));
        Assert.Equal(3, review.Candidates.Count); await service.ApproveSectionComponentsAsync(ApproveAll(review));
        var before = await service.GetCanonicalStructureAsync(ws.Id);
        Assert.Equal("FinalYearProjectReport", before.Context.DocumentStage); Assert.Single(before.Context.Components, c => c.Kind == AlignmentComponentKind.Aim);
        var ids = before.Context.Components.Where(c => c.Kind == AlignmentComponentKind.Objective).Select(c => c.Id).ToArray();
        await using (var db = env.Scope.ContextFactory.CreateDbContext())
        { var rows = await db.ResearchObjectives.OrderBy(o => o.DisplayOrder).ToListAsync(); rows[0].DisplayOrder = 2; rows[1].DisplayOrder = 0; await db.SaveChangesAsync(); }
        var reordered = await service.GetCanonicalStructureAsync(ws.Id);
        Assert.Equal(ids.Reverse(), reordered.Context.Components.Where(c => c.Kind == AlignmentComponentKind.Objective).Select(c => c.Id));
        Assert.Equal(before.Context.Fingerprint, reordered.Context.Fingerprint);
        await using var verify = env.Scope.ContextFactory.CreateDbContext(); Assert.Empty(await verify.ResearchQuestionnaires.ToListAsync());
    }

    [Fact]
    public async Task D2_ConcurrentManualApprovalHasOneCanonicalResultAndCommitNotificationPreservesUnrelatedCache()
    {
        using var env = new TestEnv(); var (actor, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901213", "Concurrent canonical context");
        var changes = new ResearchContextChanges(); var observedRows = 0; var notifications = 0;
        changes.Changed += (_, _) => { using var db = env.Scope.ContextFactory.CreateDbContext(); observedRows = db.ResearchObjectives.Count(); notifications++; };
        var calls = 0;
        await env.MemoryCache.GetOrCreateAsync("unrelated-valid-cache", _ => { calls++; return Task.FromResult("preserved"); }, new MemoryCacheEntryOptions { WorkspaceId = ws.Id, ResearcherId = actor });
        var section = await ComponentManuscript(env, ws.Id, "1. To investigate local institutional context requirements.");
        var service = Synchronizer(env, changes); var review = await service.ReviewSectionComponentsAsync(new(ws.Id, section, Guid.NewGuid(), 1));
        var request = ApproveAll(review);
        using var gate = new ManualResetEventSlim(false);
        var first = Task.Run(async () => { gate.Wait(); return await service.ApproveSectionComponentsAsync(request); });
        var second = Task.Run(async () => { gate.Wait(); return await Synchronizer(env, changes).ApproveSectionComponentsAsync(request); });
        gate.Set(); var results = await Task.WhenAll(first, second);
        Assert.Equal(results[0].ApprovedComponentIds, results[1].ApprovedComponentIds); Assert.Equal(1, observedRows); Assert.Equal(1, notifications);
        var cached = await env.MemoryCache.GetOrCreateAsync("unrelated-valid-cache", _ => { calls++; return Task.FromResult("unexpected replacement"); }, new MemoryCacheEntryOptions { WorkspaceId = ws.Id, ResearcherId = actor });
        Assert.Equal("preserved", cached); Assert.Equal(1, calls);
        await using var verify = env.Scope.ContextFactory.CreateDbContext(); Assert.Single(await verify.ResearchObjectives.ToListAsync());
    }

    [Fact]
    public async Task D2_AnalysisFirstAndIndependentInstrumentsPreserveResponsesStatisticsAndSimulationSafeguards()
    {
        using var env = new TestEnv(); var (_, ws) = await env.RegisterAndCreateWorkspaceAsync("0549901214", "Digital Student Attendance Management System for Universities in Ghana");
        var item = Guid.NewGuid(); var requirements = await env.Questionnaires.CreateAsync(ws.Id, new("Requirements instrument"));
        requirements = await env.Questionnaires.SaveQuestionsAsync(ws.Id, requirements.Id,
            [new(item, "Requirements", "Q1", "Documented attendance support", QuestionnaireQuestionType.SingleChoice, false, 0, ["Available", "Unavailable"])]);
        requirements = await env.Questionnaires.BulkSaveRespondentsAsync(ws.Id, requirements.Id,
            [new(null, "SYN-1", null, [new(item, "Available")]), new(null, "SYN-2", null, [new(item, "Unavailable")])]);
        var result = await env.Analysis.RunAnalysisAsync(new(ws.Id, requirements.Id, AnalysisMethodKind.FrequencyDistribution, [item])); Assert.True(result.Succeeded);
        await env.Analysis.SaveAnalysisRunAsync(new(ws.Id, requirements.Id, "Preserved unlinked analysis", result, Status: AnalysisFindingStatus.ApprovedFinding));
        var evaluation = await env.Questionnaires.CreateAsync(ws.Id, new("Independent evaluation instrument")); var simulatedItem = Guid.NewGuid();
        evaluation = await env.Questionnaires.SaveQuestionsAsync(ws.Id, evaluation.Id,
            [new(Guid.NewGuid(), null, "ACK", "Test data acknowledgement", QuestionnaireQuestionType.ShortText, false, 0, []),
             new(simulatedItem, null, "E1", "Describe evaluation support", QuestionnaireQuestionType.ShortText, false, 1, [])]);
        evaluation = await env.Questionnaires.SaveRespondentAsync(ws.Id, evaluation.Id, new(null, "SYN-E1", null, [new(simulatedItem, "Synthetic evaluation record")]));
        string originalResults;
        await using (var db = env.Scope.ContextFactory.CreateDbContext()) originalResults = (await db.ResearchAnalysisRuns.SingleAsync()).ResultsJson;
        var section = await ComponentManuscript(env, ws.Id, "1. To examine documented attendance support requirements.");
        var service = Synchronizer(env); var review = await service.ReviewSectionComponentsAsync(new(ws.Id, section, Guid.NewGuid(), 1));
        Assert.Contains(review.Notices, n => n.Contains("retrospective", StringComparison.OrdinalIgnoreCase));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApproveSectionComponentsAsync(ApproveAll(review)));
        var approved = await service.ApproveSectionComponentsAsync(ApproveAll(review) with { ImpactReviewed = true, AmendmentReason = "Retrospective exploratory context; not represented as a pre-established objective." });
        var after = (await env.Questionnaires.GetByIdAsync(ws.Id, requirements.Id))!;
        Assert.Equal(requirements.DatasetRevision, after.DatasetRevision); Assert.Equal(2, after.Respondents.Count);
        var manager = await ManagerProjection(env).LoadAsync(ws.Id);
        Assert.Equal(2, manager.Questionnaires.Count); Assert.Equal(0, manager.Questionnaires.Single(q => q.Id == evaluation.Id).Responses.AvailableForAnalysis);
        var objective = approved.ApprovedComponentIds![0];
        after = await env.Questionnaires.SaveQuestionMappingsAsync(ws.Id, after.Id, item, new([objective], [], null));
        var current = await service.GetCanonicalStructureAsync(ws.Id);
        var revisedText = "To investigate institutional support and governance requirements for attendance recording.";
        await using (var db = env.Scope.ContextFactory.CreateDbContext())
        { var source = await db.ResearchDocumentSections.SingleAsync(s => s.Id == section); source.PlainTextSnapshot = "1. " + revisedText; source.ConcurrencyVersion++; await db.SaveChangesAsync(); }
        var revision = await service.ReviewSectionComponentsAsync(new(ws.Id, section, Guid.NewGuid(), 2,
            StructuredCandidates: [new(AlignmentComponentKind.Objective, revisedText, objective)]));
        await service.ApproveSectionComponentsAsync(new(ws.Id, revision.Id, revision.Version,
            [new(revision.Candidates[0].Id, ResearchComponentDecision.ApproveRevision)], true, "Corrective interpretation amendment; response values and statistical calculations retained."));
        await using var verify = env.Scope.ContextFactory.CreateDbContext();
        Assert.Equal(originalResults, (await verify.ResearchAnalysisRuns.SingleAsync()).ResultsJson);
        Assert.Equal(3, await verify.QuestionnaireRespondents.CountAsync()); Assert.Equal(QuestionnaireMappingStatus.RequiresReview, (await verify.QuestionnaireQuestions.SingleAsync(q => q.Id == item)).MappingStatus);
        Assert.True((await env.Analysis.ListSavedRunsAsync(ws.Id)).Single().IsPotentiallyStale);
        Assert.Contains((await verify.QuestionnaireResponseValues.Select(v => v.RawValue).ToListAsync()), value => value == "Available");
        Assert.Equal("FinalYearProjectReport", current.Context.DocumentStage);
    }
}
