using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Writer;
using SkiliteScholar.Infrastructure.ResearchStarter;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Writer;

public sealed partial class Phase7B5DAcademicDocumentCompilationTests
{
    [Fact]
    public async Task D2_WriterGeneratedAimRequiresExplicitApprovalAndPersistsWithoutChangingDocumentStage()
    {
        using var scope = new IsolatedStorageScope(); var h = await DsamsHarness.CreateAsync(scope);
        await SetResearchSection(scope, h.Sec13Id, SectionClassification.Custom, "Aim of the Study");
        const string aim = "To investigate documented institutional requirements for reliable attendance recording in Ghanaian universities.";
        var fake = new ComponentGenerationFake(System.Text.Json.JsonSerializer.Serialize(new { manuscript = aim,
            components = new[] { new { kind = "Aim", text = aim, rationale = "Proposed study purpose, requiring researcher approval." } } }));
        var writer = ActivatorUtilities.CreateInstance<SectionAiDraftService>(h.Services, fake);
        var preview = await writer.GenerateDraftPreviewAsync(ComponentGenerationRequest(h, h.Sec13Id));
        Assert.True(preview.Succeeded, preview.ErrorMessage); Assert.Equal(AlignmentComponentKind.Aim, Assert.Single(preview.ResearchComponents!).Kind);
        var synchronizer = h.Services.GetRequiredService<IResearchComponentSynchronizationService>();
        Assert.DoesNotContain((await synchronizer.GetCanonicalStructureAsync(h.WorkspaceId)).Context.Components, c => c.Kind == AlignmentComponentKind.Aim);
        var (_, approval) = await ComponentReview(h, preview);
        var applied = await writer.ApplyPreviewToSectionAsync(new(h.WorkspaceId, h.Sec13Id, preview, DraftInsertionMode.ReplaceSection,
            ExplicitAcceptIncompleteDraft: true, ResearchComponentApproval: approval));
        Assert.Contains(aim, applied.PlainTextSnapshot); Assert.Equal(1, fake.Calls);
        var canonical = await synchronizer.GetCanonicalStructureAsync(h.WorkspaceId);
        Assert.Equal(aim, Assert.Single(canonical.Context.Components, c => c.Kind == AlignmentComponentKind.Aim).Text);
        Assert.Equal("FinalYearProjectReport", canonical.Context.DocumentStage);
        Assert.Equal(aim, (await h.Services.GetRequiredService<IResearchStarterService>().GetForWorkspaceAsync(h.WorkspaceId))!.ResearchAim);
    }

    [Fact]
    public async Task D2_StarterFirstMockedApprovalsReachWriterForObjectivesAndQuestionsWithoutProviderCallsForReuse()
    {
        using var scope = new IsolatedStorageScope(); var h = await DsamsHarness.CreateAsync(scope);
        var starter = h.Services.GetRequiredService<IResearchStarterService>(); var initial = await starter.CreateOrGetDraftAsync(h.WorkspaceId);
        await starter.SaveDraftAsync(h.WorkspaceId, new SaveResearchStarterRequest(
            ProjectTitle: initial.ProjectTitle, ProjectDescription: "Synthetic institutional research context for an approved final-year project.", ProjectType: null,
            TargetUsers: null, ProposedSolution: null, ProblemDescription: "Documented institutional support and evidence requirements need research.", ExistingSituation: null,
            CurrentChallenges: null, AffectedStakeholders: null, ProposedImprovement: null, Significance: null, ResearchAim: null, Scope: null, Limitations: null,
            Assumptions: null, ExpectedOutcomes: null, LastCompletedStep: 1, ExpectedConcurrencyVersion: initial.ConcurrencyVersion,
            WritingPreferences: WritingPreferencesDto.Default, Objectives: [], Questions: [], CustomFields: []));
        const string objective = "To examine documented institutional evidence and support requirements.";
        var objectiveAi = new ComponentGenerationFake(System.Text.Json.JsonSerializer.Serialize(new { suggestions = new[] { new AlignmentSuggestion(AlignmentComponentKind.Objective, objective, "Proposed from saved topic and problem; requires explicit approval.") } }));
        var objectiveEngine = ActivatorUtilities.CreateInstance<ResearchAlignmentService>(h.Services, objectiveAi);
        var before = await objectiveEngine.ReviewAsync(h.WorkspaceId);
        var proposed = await objectiveEngine.RecommendAsync(new(h.WorkspaceId, before.Input.Fingerprint, ResearchPlanningTask.Objectives, UseAi: true, ExternalTransmissionApproved: true));
        var pending = Assert.Single(proposed.Entries); await objectiveEngine.DecideAsync(new(h.WorkspaceId, pending.Id, pending.Version, proposed.Input.Fingerprint, AlignmentReviewStatus.Approved));
        var objectiveId = Assert.Single((await starter.GetForWorkspaceAsync(h.WorkspaceId))!.Objectives).Id;
        const string question = "What documented evidence and support requirements inform the institutional research?";
        var questionAi = new ComponentGenerationFake(System.Text.Json.JsonSerializer.Serialize(new { suggestions = new[] { new AlignmentSuggestion(AlignmentComponentKind.Question, question,
            "Proposed from the approved objective; retain its actual originating identity.", RelatedIds: [objectiveId]) } }));
        var questionEngine = ActivatorUtilities.CreateInstance<ResearchAlignmentService>(h.Services, questionAi);
        before = await questionEngine.ReviewAsync(h.WorkspaceId);
        proposed = await questionEngine.RecommendAsync(new(h.WorkspaceId, before.Input.Fingerprint, ResearchPlanningTask.Questions, UseAi: true, ExternalTransmissionApproved: true));
        pending = Assert.Single(proposed.Entries, e => e.Suggestion.Kind == AlignmentComponentKind.Question);
        await questionEngine.DecideAsync(new(h.WorkspaceId, pending.Id, pending.Version, proposed.Input.Fingerprint, AlignmentReviewStatus.Approved));
        var shared = (await starter.GetForWorkspaceAsync(h.WorkspaceId))!; var questionId = Assert.Single(shared.Questions).Id;
        Assert.Equal(1, objectiveAi.Calls); Assert.Equal(1, questionAi.Calls);
        await SetResearchSection(scope, h.Sec13Id, SectionClassification.ResearchObjectives, "Specific Objectives");
        await SetResearchSection(scope, h.Sec14Id, SectionClassification.ResearchQuestions, "Research Questions");
        var mustNotGenerate = new ComponentGenerationFake("No provider call is needed for approved retrieval");
        var writer = ActivatorUtilities.CreateInstance<SectionAiDraftService>(h.Services, mustNotGenerate);
        var objectives = await writer.GenerateDraftPreviewAsync(ComponentGenerationRequest(h, h.Sec13Id, consent: false) with { ResearchComponentIntent = ResearchComponentGenerationIntent.UseApproved });
        var questions = await writer.GenerateDraftPreviewAsync(ComponentGenerationRequest(h, h.Sec14Id, consent: false) with { ResearchComponentIntent = ResearchComponentGenerationIntent.UseApproved });
        Assert.True(objectives.Succeeded); Assert.True(questions.Succeeded); Assert.Equal(0, mustNotGenerate.Calls);
        Assert.Equal(objectiveId, Assert.Single(objectives.ResearchComponents!).ExistingId); Assert.Equal(questionId, Assert.Single(questions.ResearchComponents!).ExistingId);
        Assert.Equal(objectiveId, Assert.Single(Assert.Single(questions.ResearchComponents!).RelatedObjectiveIds!));
        Assert.Contains(objective, objectives.GeneratedContent); Assert.Contains(question, questions.GeneratedContent);
        Assert.Equal("FinalYearProjectReport", (await questionEngine.ReviewAsync(h.WorkspaceId)).Input.DocumentStage);
    }

    [Fact]
    public async Task D2_UncertainProviderOutcomePreventsAutomaticResubmissionOfTheSameGenerationOperation()
    {
        using var scope = new IsolatedStorageScope(); var h = await DsamsHarness.CreateAsync(scope);
        await SetResearchSection(scope, h.Sec13Id, SectionClassification.ResearchObjectives, "Specific Objectives");
        var fake = new ComponentGenerationFake("No returned provider result") { DuringGeneration = () => throw new IOException("Synthetic lost provider outcome") };
        var request = ComponentGenerationRequest(h, h.Sec13Id) with { ResearchGenerationOperationId = Guid.NewGuid() };
        await Assert.ThrowsAsync<IOException>(() => ActivatorUtilities.CreateInstance<SectionAiDraftService>(h.Services, fake).GenerateDraftPreviewAsync(request));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ActivatorUtilities.CreateInstance<SectionAiDraftService>(h.Services, fake).GenerateDraftPreviewAsync(request));
        Assert.Equal(1, fake.Calls);
        await using var db = scope.ContextFactory.CreateDbContext(); Assert.Equal("Generating", (await db.ResearchSynchronizationReceipts.SingleAsync()).Status);
        Assert.Empty(await db.ResearchObjectives.ToListAsync()); Assert.Equal("", (await db.ResearchDocumentSections.SingleAsync(s => s.Id == h.Sec13Id)).PlainTextSnapshot);
    }
    private sealed class ComponentGenerationFake(string response) : IAiGenerationService
    {
        internal int Calls; internal string LastPrompt = "";
        internal bool Fail { get; set; }
        internal Action? DuringGeneration { get; set; }
        public Task<AiGenerationResponse> GenerateTextAsync(string systemInstruction, string userPrompt, Guid? workspaceId = null,
            string? modelOverride = null, int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested(); Calls++; LastPrompt = userPrompt; DuringGeneration?.Invoke();
            return Task.FromResult(new AiGenerationResponse(!Fail, Guid.NewGuid(), response, "synthetic-component-generation", "mock-model", 40, 60,
                AiUsageMeasurementKind.Estimated, 0, "Mocked provider; no billable request", 1, Fail ? AiErrorCategory.NetworkUnavailable : AiErrorCategory.None, Fail ? "Synthetic provider failure" : null, DateTime.UtcNow));
        }
    }
    private static SectionAiDraftRequest ComponentGenerationRequest(DsamsHarness h, Guid section, bool consent = true) => new(
        h.WorkspaceId, section, SectionDraftAction.GeneratePreview, SourceScope: DraftSourceScope.NoSources,
        RequireCitations: false, IncludeProjectEvidence: false, IncludeRelatedSections: false,
        UserAuthorizedExternalTransmission: consent, ResearchComponentIntent: ResearchComponentGenerationIntent.AddSuggestions);
    private static async Task SetResearchSection(IsolatedStorageScope scope, Guid section, SectionClassification kind, string title)
    {
        await using var db = scope.ContextFactory.CreateDbContext(); var row = await db.ResearchDocumentSections.SingleAsync(s => s.Id == section);
        row.Classification = kind; row.Title = title; await db.SaveChangesAsync();
    }
    private static async Task<(ResearchSynchronizationReview Review, ApproveResearchComponentsRequest Approval)> ComponentReview(
        DsamsHarness h, SectionAiDraftPreviewDto preview)
    {
        var service = h.Services.GetRequiredService<IResearchComponentSynchronizationService>();
        var review = await service.ReviewSectionComponentsAsync(new(h.WorkspaceId, preview.SectionId, preview.PreviewId,
            preview.SectionConcurrencyVersionAtGeneration, GeneratedText: preview.GeneratedContent,
            StructuredCandidates: preview.ResearchComponents, GenerationResearchFingerprint: preview.ResearchStructureFingerprint));
        return (review, new(h.WorkspaceId, review.Id, review.Version,
            review.Candidates.Select(c => new ResearchComponentApproval(c.Id, ResearchComponentDecision.ApproveNew)).ToArray()));
    }

    [Fact]
    public async Task D2_WriterFirstTypedObjectivesAndQuestionsSynchronizeThroughRealAcceptanceAndOriginatingObjectiveIds()
    {
        using var scope = new IsolatedStorageScope(); var h = await DsamsHarness.CreateAsync(scope);
        await SetResearchSection(scope, h.Sec13Id, SectionClassification.ResearchObjectives, "Objectives of the Study");
        const string objective = "To examine documented stakeholder requirements for a university attendance management system in Ghana.";
        var fake = new ComponentGenerationFake(System.Text.Json.JsonSerializer.Serialize(new { manuscript = "1. " + objective,
            components = new[] { new { kind = "Objective", text = objective, rationale = "Proposed requirements research; technical implementation requires separate evidence." } } }));
        var writer = ActivatorUtilities.CreateInstance<SectionAiDraftService>(h.Services, fake);
        var preview = await writer.GenerateDraftPreviewAsync(ComponentGenerationRequest(h, h.Sec13Id));
        Assert.True(preview.Succeeded, preview.ErrorMessage); Assert.Single(preview.ResearchComponents!); Assert.Equal(1, fake.Calls);
        var (review, approval) = await ComponentReview(h, preview);
        var watch = Stopwatch.StartNew();
        var applied = await writer.ApplyPreviewToSectionAsync(new(h.WorkspaceId, preview.SectionId, preview, DraftInsertionMode.ReplaceSection,
            ExplicitAcceptIncompleteDraft: true, IdempotencyKey: preview.PreviewId, ResearchComponentApproval: approval));
        watch.Stop(); Console.WriteLine($"D2_COORDINATED_ACCEPTANCE_MS={watch.Elapsed.TotalMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        Assert.Contains(objective, applied.PlainTextSnapshot);
        var canonical = await h.Services.GetRequiredService<IResearchComponentSynchronizationService>().GetCanonicalStructureAsync(h.WorkspaceId);
        var approvedObjective = Assert.Single(canonical.Context.Components, c => c.Kind == AlignmentComponentKind.Objective);
        Assert.Equal(objective, approvedObjective.Text);
        await SetResearchSection(scope, h.Sec14Id, SectionClassification.ResearchQuestions, "Questions Guiding the Study");
        const string question = "What requirements do documented stakeholders identify for the university attendance management system?";
        var questionFake = new ComponentGenerationFake(System.Text.Json.JsonSerializer.Serialize(new { manuscript = "1. " + question,
            components = new[] { new { kind = "Question", text = question, relatedObjectiveIds = new[] { approvedObjective.Id }, rationale = "Originating approved requirements objective." } } }));
        var questionWriter = ActivatorUtilities.CreateInstance<SectionAiDraftService>(h.Services, questionFake);
        var questionPreview = await questionWriter.GenerateDraftPreviewAsync(ComponentGenerationRequest(h, h.Sec14Id));
        Assert.Contains(approvedObjective.Id.ToString(), questionFake.LastPrompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(objective, questionFake.LastPrompt); Assert.Equal(1, questionFake.Calls);
        var (_, questionApproval) = await ComponentReview(h, questionPreview);
        await questionWriter.ApplyPreviewToSectionAsync(new(h.WorkspaceId, h.Sec14Id, questionPreview, DraftInsertionMode.ReplaceSection,
            ExplicitAcceptIncompleteDraft: true, ResearchComponentApproval: questionApproval));
        var shared = await h.Services.GetRequiredService<IResearchStarterService>().GetForWorkspaceAsync(h.WorkspaceId);
        Assert.Equal(approvedObjective.Id, Assert.Single(shared!.Objectives).Id);
        Assert.Equal(approvedObjective.Id, Assert.Single(Assert.Single(shared.Questions).RelatedObjectiveIds));
        Assert.Contains("technical implementation requires separate evidence", review.Candidates[0].Proposal.Rationale);
        await using var db = scope.ContextFactory.CreateDbContext(); Assert.Empty(await db.AiUsageRecords.ToListAsync());
        Assert.Equal(2, await db.ResearchSynchronizationReceipts.CountAsync(r => r.Status == "Applied"));
    }

    [Fact]
    public async Task D2_CoordinatedPersistenceFailureRollsBackManuscriptAndCanonicalRowsThenSameReceiptRecovers()
    {
        using var scope = new IsolatedStorageScope(); var h = await DsamsHarness.CreateAsync(scope);
        await SetResearchSection(scope, h.Sec13Id, SectionClassification.ResearchObjectives, "Specific Objectives");
        const string first = "To investigate documented current attendance recording practices.";
        const string second = "To examine SECOND FAILURE requirements for stakeholder review.";
        var fake = new ComponentGenerationFake($"1. {first}\n2. {second}");
        var writer = ActivatorUtilities.CreateInstance<SectionAiDraftService>(h.Services, fake);
        var preview = await writer.GenerateDraftPreviewAsync(ComponentGenerationRequest(h, h.Sec13Id));
        var (_, approval) = await ComponentReview(h, preview);
        await using (var db = scope.ContextFactory.CreateDbContext())
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER SyntheticComponentFailure BEFORE INSERT ON ResearchObjectives WHEN NEW.Statement LIKE '%SECOND FAILURE%' BEGIN SELECT RAISE(ABORT, 'synthetic persistence fault'); END;");
        var request = new ApplyDraftPreviewRequest(h.WorkspaceId, h.Sec13Id, preview, DraftInsertionMode.ReplaceSection,
            ExplicitAcceptIncompleteDraft: true, IdempotencyKey: preview.PreviewId, ResearchComponentApproval: approval);
        await Assert.ThrowsAsync<DbUpdateException>(() => writer.ApplyPreviewToSectionAsync(request));
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            Assert.Empty(await db.ResearchObjectives.ToListAsync()); Assert.Empty(await db.ResearchStarters.ToListAsync());
            Assert.Equal("", (await db.ResearchDocumentSections.SingleAsync(s => s.Id == h.Sec13Id)).PlainTextSnapshot);
            Assert.Equal("Pending review", (await db.ResearchSynchronizationReceipts.SingleAsync(r => r.OperationPurpose == "ComponentReview")).Status);
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER SyntheticComponentFailure;");
        }
        var applied = await writer.ApplyPreviewToSectionAsync(request); Assert.Contains(second, applied.PlainTextSnapshot);
        var repeated = await ActivatorUtilities.CreateInstance<SectionAiDraftService>(h.Services, fake).ApplyPreviewToSectionAsync(request);
        Assert.Equal(applied.ConcurrencyVersion, repeated.ConcurrencyVersion); Assert.Equal(1, fake.Calls);
        await using var verify = scope.ContextFactory.CreateDbContext(); Assert.Equal(2, await verify.ResearchObjectives.CountAsync());
        Assert.Single(await verify.ResearchSynchronizationReceipts.Where(r => r.OperationPurpose == "ComponentReview").ToListAsync());
        Assert.Single(await verify.ResearchSynchronizationReceipts.Where(r => r.OperationPurpose == "ComponentGeneration").ToListAsync());
    }

    [Fact]
    public async Task D2_ProseOnlyAcceptancePreservesManuscriptWithoutApprovingSuggestionsAndApprovedReuseDoesNotCallAi()
    {
        using var scope = new IsolatedStorageScope(); var h = await DsamsHarness.CreateAsync(scope);
        await SetResearchSection(scope, h.Sec13Id, SectionClassification.ResearchObjectives, "Study Objectives");
        const string wording = "To review institutional evidence requirements for a university attendance system.";
        var fake = new ComponentGenerationFake("1. " + wording); var writer = ActivatorUtilities.CreateInstance<SectionAiDraftService>(h.Services, fake);
        var preview = await writer.GenerateDraftPreviewAsync(ComponentGenerationRequest(h, h.Sec13Id));
        await writer.ApplyPreviewToSectionAsync(new(h.WorkspaceId, h.Sec13Id, preview, DraftInsertionMode.ReplaceSection, ExplicitAcceptIncompleteDraft: true));
        await using (var db = scope.ContextFactory.CreateDbContext())
        { Assert.Empty(await db.ResearchObjectives.ToListAsync()); Assert.Contains(wording, (await db.ResearchDocumentSections.SingleAsync(s => s.Id == h.Sec13Id)).PlainTextSnapshot); }
        var sync = h.Services.GetRequiredService<IResearchComponentSynchronizationService>();
        var source = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec13Id))!;
        var review = await sync.ReviewSectionComponentsAsync(new(h.WorkspaceId, h.Sec13Id, Guid.NewGuid(), source.ConcurrencyVersion));
        await sync.ApproveSectionComponentsAsync(new(h.WorkspaceId, review.Id, review.Version, [new(review.Candidates[0].Id, ResearchComponentDecision.ApproveNew)]));
        var reuse = await writer.GenerateDraftPreviewAsync(ComponentGenerationRequest(h, h.Sec13Id, consent: false) with { ResearchComponentIntent = ResearchComponentGenerationIntent.UseApproved });
        Assert.True(reuse.Succeeded); Assert.Equal(1, fake.Calls); Assert.Equal(0, reuse.InputTokens); Assert.Equal(0, reuse.OutputTokens);
        Assert.Contains(wording, reuse.GeneratedContent);
    }

    [Fact]
    public async Task D2_OptionalAiRequiresConsentAndStaleCanonicalGenerationCannotBeAccepted()
    {
        using var scope = new IsolatedStorageScope(); var h = await DsamsHarness.CreateAsync(scope);
        await SetResearchSection(scope, h.Sec13Id, SectionClassification.ResearchObjectives, "Specific Objectives");
        var fake = new ComponentGenerationFake("1. To examine documented institutional attendance practices.");
        var writer = ActivatorUtilities.CreateInstance<SectionAiDraftService>(h.Services, fake);
        var denied = await writer.GenerateDraftPreviewAsync(ComponentGenerationRequest(h, h.Sec13Id, consent: false));
        Assert.False(denied.Succeeded); Assert.Equal(0, fake.Calls);
        var preview = await writer.GenerateDraftPreviewAsync(ComponentGenerationRequest(h, h.Sec13Id));
        var sync = h.Services.GetRequiredService<IResearchComponentSynchronizationService>(); var (_, approval) = await ComponentReview(h, preview);
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var ws = await db.Workspaces.SingleAsync(w => w.Id == h.WorkspaceId);
            var starter = SkiliteScholar.Domain.ResearchStarter.ResearchStarter.SeedFromWorkspace(ws, DateTime.UtcNow);
            starter.ResearchAim = "Newer approved canonical intent"; db.ResearchStarters.Add(starter); await db.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<ResearchStarterConcurrencyException>(() => writer.ApplyPreviewToSectionAsync(new(h.WorkspaceId, h.Sec13Id, preview,
            DraftInsertionMode.ReplaceSection, ExplicitAcceptIncompleteDraft: true, ResearchComponentApproval: approval)));
        await using var verify = scope.ContextFactory.CreateDbContext(); Assert.Empty(await verify.ResearchObjectives.ToListAsync());
        Assert.Equal("", (await verify.ResearchDocumentSections.SingleAsync(s => s.Id == h.Sec13Id)).PlainTextSnapshot);
        Assert.Equal(1, fake.Calls);
    }

    [Fact]
    public async Task D2_DurableGenerationReceiptReusesCompletedDraftAcrossServiceRecreationWithoutDuplicatePaidCalls()
    {
        using var scope = new IsolatedStorageScope(); var h = await DsamsHarness.CreateAsync(scope);
        await SetResearchSection(scope, h.Sec13Id, SectionClassification.ResearchObjectives, "Specific Objectives");
        var fake = new ComponentGenerationFake("1. To examine documented institutional support requirements.");
        var request = ComponentGenerationRequest(h, h.Sec13Id) with { ResearchGenerationOperationId = Guid.NewGuid() };
        var first = await ActivatorUtilities.CreateInstance<SectionAiDraftService>(h.Services, fake).GenerateDraftPreviewAsync(request);
        var second = await ActivatorUtilities.CreateInstance<SectionAiDraftService>(h.Services, fake).GenerateDraftPreviewAsync(request);
        Assert.Equal(1, fake.Calls); Assert.Equal(first.PreviewId, second.PreviewId); Assert.True(second.ReusedGenerationReceipt);
        var recovered = await h.Services.GetRequiredService<IResearchComponentSynchronizationService>().RecoverLatestComponentGenerationAsync(h.WorkspaceId, h.Sec13Id);
        Assert.NotNull(recovered); Assert.Equal(first.GeneratedContent, recovered.GeneratedContent); Assert.True(recovered.ReusedGenerationReceipt);
        await Assert.ThrowsAsync<InvalidOperationException>(() => ActivatorUtilities.CreateInstance<SectionAiDraftService>(h.Services, fake)
            .GenerateDraftPreviewAsync(request with { TemporaryInstructions = "Changed operation content" }));
        Assert.Equal(1, fake.Calls);
    }

    [Fact]
    public async Task D2_ProviderFailureRetainsReturnedPartialDraftAndReceiptWithoutApprovingOrRepeatingTheRequest()
    {
        using var scope = new IsolatedStorageScope(); var h = await DsamsHarness.CreateAsync(scope);
        await SetResearchSection(scope, h.Sec13Id, SectionClassification.ResearchObjectives, "Specific Objectives");
        const string partial = "1. To examine documented institutional support requirements before";
        var fake = new ComponentGenerationFake(partial) { Fail = true };
        var request = ComponentGenerationRequest(h, h.Sec13Id) with { ResearchGenerationOperationId = Guid.NewGuid() };
        var service = ActivatorUtilities.CreateInstance<SectionAiDraftService>(h.Services, fake);
        var first = await service.GenerateDraftPreviewAsync(request); Assert.False(first.Succeeded); Assert.Equal(partial, first.GeneratedContent);
        var second = await ActivatorUtilities.CreateInstance<SectionAiDraftService>(h.Services, fake).GenerateDraftPreviewAsync(request);
        Assert.True(second.ReusedGenerationReceipt); Assert.False(second.Succeeded); Assert.Equal(partial, second.GeneratedContent); Assert.Equal(1, fake.Calls);
        Assert.Contains(await h.Services.GetRequiredService<SkiliteScholar.Application.Assistant.ISavedResearchDraftService>().ListAsync(h.WorkspaceId), draft => draft.Content == partial);
        await using var db = scope.ContextFactory.CreateDbContext(); Assert.Empty(await db.ResearchObjectives.ToListAsync()); Assert.Equal("", (await db.ResearchDocumentSections.SingleAsync(s => s.Id == h.Sec13Id)).PlainTextSnapshot);
    }
}
