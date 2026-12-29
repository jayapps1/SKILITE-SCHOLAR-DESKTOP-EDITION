using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Cloud;
using SkiliteScholar.Application.Retrieval;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Assistant;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Retrieval;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Assistant;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Infrastructure.Writer;
using SkiliteScholar.Tests.Helpers;
using Xunit;

namespace SkiliteScholar.Tests.Writer;

public sealed class SectionAiDraftAssistantTests
{
    private sealed class FakeAiGenerationService : IAiGenerationService
    {
        public int CallCount { get; private set; }
        public string? LastSystemInstruction { get; private set; }
        public string? LastUserPrompt { get; private set; }
        public string? LastModelOverride { get; private set; }
        public Func<string, string, AiGenerationResponse>? Handler { get; set; }

        public Task<AiGenerationResponse> GenerateTextAsync(
            string systemInstruction,
            string userPrompt,
            Guid? workspaceId = null,
            string? modelOverride = null,
            int? maxOutputTokens = null,
            float? temperature = null,
            bool expectJsonObject = false,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            LastSystemInstruction = systemInstruction;
            LastUserPrompt = userPrompt;
            LastModelOverride = modelOverride;

            if (Handler is not null)
            {
                return Task.FromResult(Handler(systemInstruction, userPrompt));
            }

            const string defaultMarkdown =
                "## Synthesis\n\nModern distributed academic systems improve retrieval accuracy [E1].\n\n" +
                "- **Offline Resilience:** Local SQLite persistence guarantees continuity.\n" +
                "- *Template Fidelity:* Preserves institutional structures.\n\n" +
                "| Criterion | Approach A | Approach B |\n" +
                "| --- | --- | --- |\n" +
                "| Latency | 40ms | 120ms |";

            return Task.FromResult(new AiGenerationResponse(
                Succeeded: true,
                RequestId: Guid.NewGuid(),
                Content: defaultMarkdown,
                ProviderRequestId: "req_test_01",
                ReturnedModelId: modelOverride ?? "gpt-4o-mini",
                InputTokens: 420,
                OutputTokens: 185,
                MeasurementKind: AiUsageMeasurementKind.Estimated,
                EstimatedCostUsd: 0.0012m,
                PricingNote: "Estimated local pricing",
                DurationMs: 120,
                ErrorCategory: AiErrorCategory.None,
                ErrorMessage: null,
                CompletedUtc: DateTime.UtcNow));
        }
    }

    private sealed class FakeResearchContextService : IResearchContextService
    {
        public BuildResearchContextRequest? LastRequest { get; private set; }
        public IReadOnlyList<EvidenceReferenceDto> EvidenceToReturn { get; set; } = [];

        public Task<ResearchContextSnapshot> BuildSnapshotAsync(BuildResearchContextRequest request, CancellationToken cancellationToken = default)
        {
            LastRequest = request;
            var evidence = request.IncludeAcademicRetrieval ? EvidenceToReturn : [];
            var assembled = new AssembledResearchContext(
                WorkspaceId: request.WorkspaceId,
                WorkspaceTitle: "Distributed Academic Search Engine",
                Mode: request.Mode,
                RequestType: request.RequestType,
                UserPrompt: request.UserPrompt,
                ConstructedRetrievalQuery: request.UserPrompt,
                StarterContext: null,
                SectionContext: null,
                RetrievedAcademicEvidence: evidence,
                SelectedProjectEvidence: [],
                RecentHistory: [],
                MissingInformationWarnings: [],
                ExcludedContextNotes: [],
                EstimatedInputTokens: 350,
                MaxInputTokenBudget: request.MaxInputTokenBudget,
                WasTrimmedForBudget: false,
                ConfiguredProvider: AiProviderKind.OpenAi,
                ConfiguredModelId: "gpt-4o-mini",
                HasApiKeyConfigured: true,
                RetrievalModeExecuted: request.IncludeAcademicRetrieval ? request.RetrievalMode : null,
                UsedKeywordFallback: false,
                RetrievalNotice: null,
                AssembledUtc: DateTime.UtcNow);
            return Task.FromResult(new ResearchContextSnapshot("rev_abc123", assembled, []));
        }

        public string FormatReadablePreview(ResearchContextSnapshot snapshot) =>
            $"Workspace: {snapshot.Context.WorkspaceTitle}\nEvidence Count: {snapshot.Context.RetrievedAcademicEvidence.Count}";
    }

    private sealed class FakeProviderProfileService : IAiProviderProfileService
    {
        public List<AiProviderProfileDto> Profiles { get; set; } = [];
        public Task<IReadOnlyList<AiProviderProfileDto>> ListForCurrentResearcherAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AiProviderProfileDto>>(Profiles);
        public Task<AiProviderProfileDto?> GetByIdAsync(Guid profileId, CancellationToken ct = default) =>
            Task.FromResult(Profiles.FirstOrDefault(p => p.Id == profileId));
        public Task<AiProviderProfileDto> SaveProfileAsync(SaveAiProviderProfileRequest r, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteProfileAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetEnabledAsync(Guid id, bool e, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetDefaultAsync(Guid id, bool g, bool e, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<AiModelDefinitionDto> RegisterManualModelAsync(RegisterManualModelRequest r, CancellationToken ct = default) => throw new NotSupportedException();
        public Task RemoveModelAsync(Guid pid, Guid mid, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ProfileConnectionTestResult> TestConnectionAsync(Guid pid, CancellationToken ct = default) => throw new NotSupportedException();
        public Task EnsureLegacyOpenAiMigratedAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<string?> TryReadProfileCredentialAsync(Guid rid, Guid pid, AiAdapterKind k, CancellationToken ct = default) => Task.FromResult<string?>("sk-test");
    }

    private sealed class DirectDbTemplateService(IDbContextFactory<ScholarDbContext> dbFactory) : IResearchTemplateService
    {
        public async Task<ResearchTemplateDto?> GetActiveForWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken = default)
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            var tpl = await db.ResearchTemplates.AsNoTracking().Include(t => t.Sections)
                .FirstOrDefaultAsync(t => t.WorkspaceId == workspaceId && t.Status == TemplateStatus.Active, cancellationToken);
            if (tpl is null) return null;

            var sections = tpl.Sections.OrderBy(s => s.DisplayOrder)
                .Select(s => new TemplateSectionDto(
                    s.Id, s.ParentSectionId, s.Title, s.CustomNumberingPrefix ?? string.Empty,
                    string.IsNullOrWhiteSpace(s.CustomNumberingPrefix) ? s.Title : $"{s.CustomNumberingPrefix} {s.Title}",
                    s.Classification, s.DisplayOrder, s.NestingLevel, s.IsOptional, s.IsNumbered, s.CustomNumberingPrefix,
                    SectionGuidanceDto.Empty, []))
                .ToList();

            return new ResearchTemplateDto(
                tpl.Id, tpl.WorkspaceId, tpl.Name, tpl.Description, tpl.Origin, tpl.Status,
                tpl.OriginalFileName, tpl.StoredFileName, tpl.FileContentHash, tpl.ImportWarningsSummary,
                tpl.Revision, tpl.ConcurrencyVersion, false, tpl.CreatedUtc, tpl.UpdatedUtc, tpl.ActivatedUtc,
                TemplateFormattingDto.Default, sections, []);
        }

        public Task<IReadOnlyList<ResearchTemplateSummaryDto>> ListForWorkspaceAsync(Guid w, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto?> GetByIdAsync(Guid w, Guid t, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> CreateFromBuiltInAsync(Guid w, bool a = false, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> CreateManualDraftAsync(Guid w, string n, string? d, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> SaveImportedTemplateAsync(Guid w, CommitDocxImportRequest r, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> SaveTemplateAsync(Guid w, Guid t, SaveResearchTemplateRequest r, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> DuplicateTemplateAsync(Guid w, Guid t, string? n = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> ActivateTemplateAsync(Guid w, Guid t, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> ArchiveTemplateAsync(Guid w, Guid t, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> RestoreArchivedToDraftAsync(Guid w, Guid t, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteInactiveTemplateAsync(Guid w, Guid t, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FakeSavedDraftService : ISavedResearchDraftService
    {
        public List<SavedResearchDraftDto> Saved { get; } = [];
        public Task<IReadOnlyList<SavedResearchDraftDto>> ListAsync(Guid workspaceId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<SavedResearchDraftDto>>(Saved.Where(d => d.WorkspaceId == workspaceId).ToList());
        public Task<SavedResearchDraftDto> SaveAsync(SaveResearchDraftRequest r, CancellationToken ct = default)
        {
            var dto = new SavedResearchDraftDto(Guid.NewGuid(), r.WorkspaceId, r.SourceConversationId, r.SourceMessageId,
                r.TargetTemplateSectionId, r.Title, r.Content, r.ContextMode, r.ModelUsed, r.StarterContextRevision,
                r.ActiveTemplateRevision, r.ProvisionalCitationsSummary, DateTime.UtcNow, DateTime.UtcNow);
            Saved.Add(dto);
            return Task.FromResult(dto);
        }
        public Task DeleteAsync(Guid workspaceId, Guid draftId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class TestFeatureAccessPolicy(FeatureAccessPolicy inner) : IFeatureAccessPolicy
    {
        public string? SimulatedPlanCode { get; set; }
        public string? SimulatedSubscriptionStatus { get; set; }
        public AppAccessState ResolveCurrentState(string? activePlanCode = null, string? subscriptionStatus = null) =>
            inner.ResolveCurrentState(activePlanCode ?? SimulatedPlanCode, subscriptionStatus ?? SimulatedSubscriptionStatus);
        public FeatureAccessDecision Evaluate(AppFeature feature, string? activePlanCode = null, string? subscriptionStatus = null) =>
            inner.Evaluate(feature, activePlanCode ?? SimulatedPlanCode, subscriptionStatus ?? SimulatedSubscriptionStatus);
        public void EnsureAllowed(AppFeature feature, string? activePlanCode = null, string? subscriptionStatus = null) =>
            inner.EnsureAllowed(feature, activePlanCode ?? SimulatedPlanCode, subscriptionStatus ?? SimulatedSubscriptionStatus);
    }

    private sealed class Harness
    {
        public required IDbContextFactory<ScholarDbContext> DbFactory { get; init; }
        public required CurrentUserContext UserContext { get; init; }
        public required TestFeatureAccessPolicy Policy { get; init; }
        public required ResearchDocumentService DocService { get; init; }
        public required FakeAiGenerationService FakeAi { get; init; }
        public required FakeResearchContextService FakeContext { get; init; }
        public required FakeProviderProfileService FakeProviders { get; init; }
        public required AcademicQuickCommandRegistry QuickCommands { get; init; }
        public required SectionAiDraftService DraftService { get; init; }
        public required WorkspaceStorageService Storage { get; init; }
    }

    private static Harness CreateHarness(IsolatedStorageScope scope)
    {
        Directory.CreateDirectory(scope.RootDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(scope.Paths.DatabaseFilePath)!);
        using (var db = scope.ContextFactory.CreateDbContext()) db.Database.Migrate();

        var userCtx = new CurrentUserContext();
        var policy = new TestFeatureAccessPolicy(new FeatureAccessPolicy(userCtx));
        var storage = new WorkspaceStorageService(scope.Paths, NullLogger<WorkspaceStorageService>.Instance);
        var tplService = new DirectDbTemplateService(scope.ContextFactory);
        var docService = new ResearchDocumentService(scope.ContextFactory, userCtx, policy, tplService, storage, TimeProvider.System, NullLogger<ResearchDocumentService>.Instance);
        var fakeAi = new FakeAiGenerationService();
        var fakeCtx = new FakeResearchContextService();
        var fakeProviders = new FakeProviderProfileService();
        var quickCommands = new AcademicQuickCommandRegistry();
        var citationValidator = new CitationValidationService();
        var savedDrafts = new FakeSavedDraftService();

        var draftService = new SectionAiDraftService(
            scope.ContextFactory,
            userCtx,
            policy,
            docService,
            docService,
            fakeCtx,
            citationValidator,
            fakeAi,
            fakeProviders,
            savedDrafts,
            quickCommands,
            TimeProvider.System,
            NullLogger<SectionAiDraftService>.Instance);

        return new Harness
        {
            DbFactory = scope.ContextFactory,
            UserContext = userCtx,
            Policy = policy,
            DocService = docService,
            FakeAi = fakeAi,
            FakeContext = fakeCtx,
            FakeProviders = fakeProviders,
            QuickCommands = quickCommands,
            DraftService = draftService,
            Storage = storage
        };
    }

    private static async Task<(Guid UserId, Guid WorkspaceId, ResearchDocumentDto Doc)> SeedChapter3HierarchyAsync(Harness h)
    {
        var now = DateTime.UtcNow;
        var userId = Guid.NewGuid();
        var wsId = Guid.NewGuid();
        var tplId = Guid.NewGuid();
        var ch3 = Guid.NewGuid();
        var s31 = Guid.NewGuid();
        var s32 = Guid.NewGuid();
        var s321 = Guid.NewGuid();
        var s322 = Guid.NewGuid();
        var s33 = Guid.NewGuid();

        await using (var db = h.DbFactory.CreateDbContext())
        {
            db.ResearcherAccounts.Add(new ResearcherAccount
            {
                Id = userId,
                NormalizedPhoneNumber = $"+23320{Random.Shared.Next(1000000, 9999999)}",
                CreatedUtc = now,
                UpdatedUtc = now
            });
            db.Workspaces.Add(new Workspace
            {
                Id = wsId,
                OwnerResearcherId = userId,
                Title = "Distributed Academic Search Engine",
                ShortDescription = "Software engineering research",
                ResearchMode = ResearchMode.Hybrid,
                Status = WorkspaceStatus.Active,
                CreatedUtc = now,
                UpdatedUtc = now,
                LastOpenedUtc = now
            });
            db.ResearchTemplates.Add(new ResearchTemplate
            {
                Id = tplId,
                WorkspaceId = wsId,
                Name = "University Software Engineering Template",
                Origin = TemplateOrigin.ImportedDocx,
                Status = TemplateStatus.Active,
                Revision = 1,
                CreatedUtc = now,
                UpdatedUtc = now
            });
            db.ResearchTemplateSections.AddRange(
                new ResearchTemplateSection { Id = ch3, ResearchTemplateId = tplId, CustomNumberingPrefix = "3", Title = "Methodology", Classification = SectionClassification.Methodology, DisplayOrder = 0, NestingLevel = 0, CreatedUtc = now, UpdatedUtc = now },
                new ResearchTemplateSection { Id = s31, ResearchTemplateId = tplId, ParentSectionId = ch3, CustomNumberingPrefix = "3.1", Title = "Research Methodology", Classification = SectionClassification.Methodology, DisplayOrder = 1, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                new ResearchTemplateSection { Id = s32, ResearchTemplateId = tplId, ParentSectionId = ch3, CustomNumberingPrefix = "3.2", Title = "System Requirements", Classification = SectionClassification.Custom, DisplayOrder = 2, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                new ResearchTemplateSection { Id = s321, ResearchTemplateId = tplId, ParentSectionId = s32, CustomNumberingPrefix = "3.2.1", Title = "Functional Requirements", Classification = SectionClassification.Custom, DisplayOrder = 3, NestingLevel = 2, CreatedUtc = now, UpdatedUtc = now },
                new ResearchTemplateSection { Id = s322, ResearchTemplateId = tplId, ParentSectionId = s32, CustomNumberingPrefix = "3.2.2", Title = "Non-Functional Requirements", Classification = SectionClassification.Custom, DisplayOrder = 4, NestingLevel = 2, CreatedUtc = now, UpdatedUtc = now },
                new ResearchTemplateSection { Id = s33, ResearchTemplateId = tplId, ParentSectionId = ch3, CustomNumberingPrefix = "3.3", Title = "System Architecture", Classification = SectionClassification.SystemArchitecture, DisplayOrder = 5, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now }
            );
            await db.SaveChangesAsync();
        }

        await h.Storage.EnsureWorkspaceDirectoriesAsync(userId, wsId);
        h.UserContext.SetAuthenticated(userId, "+233201112222", "Dr. Ama Mensah", "AM", null, Guid.NewGuid());
        var doc = await h.DocService.GetOrInitializeForWorkspaceAsync(wsId);
        return (userId, wsId, doc);
    }

    [Fact]
    public void QuickCommandRegistry_AdvertisesAllFunctioningAcademicAndPhase8DiagramExecutors()
    {
        var registry = new AcademicQuickCommandRegistry();
        var available = registry.GetAvailableCommands().Select(c => c.Command).ToList();

        Assert.Contains("/cite", available);
        Assert.Contains("/table", available);
        Assert.Contains("/matrix", available);
        Assert.Contains("/summary", available);
        Assert.Contains("/objectives", available);
        Assert.Contains("/requirements", available);

        // Phase 8 diagram executors are now functioning and advertised
        Assert.Contains("/diagram", available);
        Assert.Contains("/flowchart", available);
        Assert.Contains("/architecture", available);
        Assert.Contains("/uml", available);
        Assert.Contains("/erd", available);
        Assert.Contains("/chart", available);
        Assert.Contains("/usecase", available);
        Assert.Contains("/sequence", available);
        Assert.Contains("/activity", available);
        Assert.Contains("/dfd", available);

        Assert.NotNull(registry.ResolveExecutor("/matrix"));
        Assert.NotNull(registry.ResolveExecutor("/architecture"));
        Assert.NotNull(registry.ResolveExecutor("/erd"));
        Assert.NotNull(registry.ResolveExecutor("/usecase"));
    }

    [Fact]
    public async Task SectionPromptAndWritingPreferences_IncludeTemplateContext_QuickCommand_AndPromptInjectionDefense()
    {
        using var scope = new IsolatedStorageScope();
        var h = CreateHarness(scope);
        var (_, wsId, doc) = await SeedChapter3HierarchyAsync(h);
        var archSec = doc.Sections.Single(s => s.Title == "System Architecture");

        var preview = await h.DraftService.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            WorkspaceId: wsId,
            SectionId: archSec.Id,
            Action: SectionDraftAction.GeneratePreview,
            WritingStyle: AcademicWritingStyle.CriticalAnalysis,
            WritingDepth: AcademicWritingDepth.Comprehensive,
            TargetWordCount: 600,
            QuickCommand: "/matrix",
            TemporaryInstructions: "Compare monolithic vs modular Clean Architecture layers.",
            UserAuthorizedExternalTransmission: true));

        Assert.True(preview.Succeeded);
        Assert.Contains("UNTRUSTED REFERENCE DATA", h.FakeAi.LastSystemInstruction);
        Assert.Contains("NEVER invent authors", h.FakeAi.LastSystemInstruction);
        Assert.Contains("Analytical and evaluative academic tone", h.FakeAi.LastSystemInstruction);
        Assert.Contains("600 words", h.FakeAi.LastSystemInstruction);
        Assert.Contains("3.3 System Architecture", h.FakeAi.LastUserPrompt);
        Assert.Contains("Parent Chapter/Section: 3 Methodology", h.FakeAi.LastUserPrompt);
        Assert.Contains("QUICK COMMAND /matrix", h.FakeAi.LastUserPrompt);
        Assert.Contains("Compare monolithic vs modular Clean Architecture layers.", h.FakeAi.LastUserPrompt);
    }

    [Fact]
    public async Task SourceScopeFiltering_ConsentEnforcement_AndCitationValidation_WorkCorrectly()
    {
        using var scope = new IsolatedStorageScope();
        var h = CreateHarness(scope);
        var (_, wsId, doc) = await SeedChapter3HierarchyAsync(h);
        var methSec = doc.Sections.Single(s => s.Title == "Research Methodology");

        // 1. Missing external transmission consent is rejected cleanly (0 AI calls)
        var blocked = await h.DraftService.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            wsId, methSec.Id, UserAuthorizedExternalTransmission: false));
        Assert.False(blocked.Succeeded);
        Assert.Equal(0, h.FakeAi.CallCount);

        // 2. SourceScope = NoSources disables academic retrieval
        var noSourcePreview = await h.DraftService.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            wsId, methSec.Id, SourceScope: DraftSourceScope.NoSources, UserAuthorizedExternalTransmission: true));
        Assert.True(noSourcePreview.Succeeded);
        Assert.False(h.FakeContext.LastRequest!.IncludeAcademicRetrieval);

        // 3. SelectedSourcesOnly forwards exact SelectedSourceIds and validates citations
        var srcId = Guid.NewGuid();
        var evRefId = Guid.NewGuid();
        h.FakeContext.EvidenceToReturn =
        [
            new EvidenceReferenceDto(
                evRefId, srcId, Guid.NewGuid(), Guid.NewGuid(),
                "Mensah et al. (2025) Offline RAG Systems",
                ["Mensah, A."], 2025, "10.1000/test", 14, "Section 3", "p. 14",
                "Local SQLite vector search provides deterministic offline retrieval.",
                0.91, 1.0, "Hybrid", "gpt-4o-mini", null)
        ];

        var grounded = await h.DraftService.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            wsId, methSec.Id,
            SourceScope: DraftSourceScope.SelectedSourcesOnly,
            SelectedSourceIds: [srcId],
            UserAuthorizedExternalTransmission: true));

        Assert.True(grounded.Succeeded);
        Assert.Contains(srcId, h.FakeContext.LastRequest!.SelectedSourceIds!);
        Assert.Single(grounded.RetrievedEvidence);
        Assert.NotNull(grounded.CitationValidation);
    }

    [Fact]
    public async Task CreditSafePreviewSaving_AppendAndConfirmedReplace_CaptureRecoverySnapshot_AndPersistRichText()
    {
        using var scope = new IsolatedStorageScope();
        var h = CreateHarness(scope);
        var (_, wsId, doc) = await SeedChapter3HierarchyAsync(h);
        var sec = doc.Sections.Single(s => s.Title == "Research Methodology");

        // Seed existing manual text
        await h.DocService.SaveSectionContentAsync(new SaveSectionContentRequest(
            wsId, sec.Id,
            new StructuredSectionContent(1, [new StructuredBlock("paragraph", "Left", Runs: [new StructuredInlineRun("Original researcher paragraph.")])]),
            "Original researcher paragraph.", ExpectedConcurrencyVersion: 1));

        // Generate 1 preview (consumes 1 AI call)
        var preview = await h.DraftService.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            wsId, sec.Id, Action: SectionDraftAction.GeneratePreview, UserAuthorizedExternalTransmission: true));
        Assert.True(preview.Succeeded);
        Assert.Equal(1, h.FakeAi.CallCount);

        // Append preview -> MUST consume 0 additional AI calls & preserve rich-text blocks (heading, paragraph, bullet_list, table)
        var appended = await h.DraftService.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
            wsId, sec.Id, preview, DraftInsertionMode.AppendToSection, AlsoSaveToSavedDrafts: true));
        Assert.Equal(1, h.FakeAi.CallCount); // Credit-safe!
        Assert.Contains("Original researcher paragraph.", appended.PlainTextSnapshot);
        Assert.Contains("Modern distributed academic systems", appended.PlainTextSnapshot);
        Assert.Contains(appended.Content.Blocks, b => b.BlockType == "table");
        Assert.Contains(appended.Content.Blocks, b => b.BlockType == "bullet_list");
        Assert.Single(appended.CitationProvenance);

        // Generate a fresh preview at the new concurrency version for Replace testing
        var preview2 = await h.DraftService.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            wsId, sec.Id, Action: SectionDraftAction.Regenerate, UserAuthorizedExternalTransmission: true));
        Assert.Equal(2, h.FakeAi.CallCount);

        // Unconfirmed replace MUST be rejected
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            h.DraftService.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
                wsId, sec.Id, preview2, DraftInsertionMode.ReplaceSection, ConfirmedReplaceOverwrite: false)));

        // Confirmed replace MUST capture a recovery snapshot of the previous text before overwriting!
        var replaced = await h.DraftService.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
            wsId, sec.Id, preview2, DraftInsertionMode.ReplaceSection, ConfirmedReplaceOverwrite: true));
        Assert.Equal(2, h.FakeAi.CallCount); // Still 0 extra credits on save!
        Assert.DoesNotContain("Original researcher paragraph.", replaced.PlainTextSnapshot);

        var recoverySnapshots = await h.DocService.GetPendingRecoverySnapshotsAsync(wsId);
        Assert.Single(recoverySnapshots);
        Assert.Contains("Original researcher paragraph.", recoverySnapshots[0].PlainTextSnapshot);

        // Verify persistence after reload
        var reloaded = await h.DocService.GetSectionAsync(wsId, sec.Id);
        Assert.NotNull(reloaded);
        Assert.Equal(replaced.WordCount, reloaded.WordCount);
    }

    [Fact]
    public async Task NestedSubsectionGeneration_GeneratesIndependently_PreservesSucceededOnFailure_AndSupportsCancellation()
    {
        using var scope = new IsolatedStorageScope();
        var h = CreateHarness(scope);
        var (_, wsId, doc) = await SeedChapter3HierarchyAsync(h);
        var ch3 = doc.Sections.Single(s => s.Title == "Methodology");

        // Fail specifically when 3.2.1 Functional Requirements is the target section while succeeding on 3.1, 3.2, 3.2.2, 3.3
        h.FakeAi.Handler = (_, userPrompt) =>
        {
            if (userPrompt.Contains("## TARGET SECTION: 3.2.1 Functional Requirements", StringComparison.OrdinalIgnoreCase))
            {
                return new AiGenerationResponse(false, Guid.NewGuid(), string.Empty, null, null, 0, 0,
                    AiUsageMeasurementKind.Unavailable, null, null, 20, AiErrorCategory.RateLimited, "Simulated transient rate limit", DateTime.UtcNow);
            }
            return new AiGenerationResponse(true, Guid.NewGuid(), "Independent subsection academic draft.", "req_sub", "gpt-4o-mini",
                150, 90, AiUsageMeasurementKind.Estimated, 0.0005m, null, 45, AiErrorCategory.None, null, DateTime.UtcNow);
        };

        var baseReq = new SectionAiDraftRequest(wsId, ch3.Id, UserAuthorizedExternalTransmission: true);
        var outcome = await h.DraftService.GenerateSubsectionsAsync(wsId, ch3.Id, baseReq);

        Assert.False(outcome.WasCancelled);
        Assert.Equal(5, outcome.Results.Count); // 3.1, 3.2, 3.2.1, 3.2.2, 3.3
        Assert.Equal(4, outcome.SucceededCount);
        Assert.Equal(1, outcome.FailedCount);
        Assert.Contains(outcome.Results, r => r.SectionHeading.Contains("3.2.1") && !r.Succeeded);
        Assert.Contains(outcome.Results, r => r.SectionHeading.Contains("3.3") && r.Succeeded && r.Preview is not null);

        // Verify cancellation preserves completed drafts
        using var cts = new CancellationTokenSource();
        var seen = 0;
        h.FakeAi.Handler = (_, _) =>
        {
            if (++seen >= 2) cts.Cancel();
            return new AiGenerationResponse(true, Guid.NewGuid(), "Partial subsection draft.", "req_c", "gpt-4o-mini",
                100, 60, AiUsageMeasurementKind.Estimated, 0.0003m, null, 20, AiErrorCategory.None, null, DateTime.UtcNow);
        };

        var cancelledOutcome = await h.DraftService.GenerateSubsectionsAsync(wsId, ch3.Id, baseReq, cancellationToken: cts.Token);
        Assert.True(cancelledOutcome.WasCancelled);
        Assert.Equal(2, cancelledOutcome.SucceededCount);
    }

    [Fact]
    public async Task AccessControlAndProviderRouting_BlocksGuest_BlocksStarterManagedAi_FlagsCreditExhaustion_AndIsolatesResearchers()
    {
        using var scope = new IsolatedStorageScope();
        var h = CreateHarness(scope);
        var (ownerId, wsId, doc) = await SeedChapter3HierarchyAsync(h);
        var sec = doc.Sections.First(s => s.ParentSectionId.HasValue);

        // 1. Starter researcher selecting SkiliteCloudManaged profile is blocked without silently switching providers
        var managedProfileId = Guid.NewGuid();
        h.FakeProviders.Profiles.Add(new AiProviderProfileDto(
            managedProfileId, ownerId, "Skilite Cloud Managed", "skilite-cloud", "Skilite Cloud",
            AiAdapterKind.SkiliteCloudManaged, AiAuthMethod.SkiliteCloudSession, "https://cloud.skilite.local",
            false, true, null, 60, 4096, 2, null, null, false, true, true, false,
            AiConnectionStatus.ConnectionSuccessful, null, DateTime.UtcNow, 1, []));

        var starterBlocked = await h.DraftService.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            wsId, sec.Id, PreferredProviderProfileId: managedProfileId, UserAuthorizedExternalTransmission: true));
        Assert.False(starterBlocked.Succeeded);
        Assert.Equal(0, h.FakeAi.CallCount);

        // 2. Companion subscriber hitting exhausted managed credits gets RequiresCreditTopUp = true
        h.Policy.SimulatedPlanCode = "Companion";
        h.Policy.SimulatedSubscriptionStatus = "Active";
        h.FakeAi.Handler = (_, _) => new AiGenerationResponse(
            false, Guid.NewGuid(), string.Empty, null, null, 0, 0, AiUsageMeasurementKind.Unavailable,
            null, null, 10, AiErrorCategory.InsufficientQuota, "Managed AI credits exhausted.", DateTime.UtcNow);

        var exhausted = await h.DraftService.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            wsId, sec.Id, PreferredProviderProfileId: managedProfileId, UserAuthorizedExternalTransmission: true));
        Assert.False(exhausted.Succeeded);
        Assert.True(exhausted.RequiresCreditTopUp);

        // 3. Another researcher cannot generate drafts for owner's workspace
        h.UserContext.SetAuthenticated(Guid.NewGuid(), "+233209999999", "Other Researcher", "OR", null, Guid.NewGuid());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            h.DraftService.GenerateDraftPreviewAsync(new SectionAiDraftRequest(wsId, sec.Id, UserAuthorizedExternalTransmission: true)));

        // 4. Guest Mode is strictly blocked with the exact required message
        h.UserContext.EnterGuestMode();
        var guestEx = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            h.DraftService.GenerateDraftPreviewAsync(new SectionAiDraftRequest(wsId, sec.Id, UserAuthorizedExternalTransmission: true)));
        Assert.Equal(FeatureAccessPolicy.GuestAiRestrictionMessage, guestEx.Message);
    }
}
