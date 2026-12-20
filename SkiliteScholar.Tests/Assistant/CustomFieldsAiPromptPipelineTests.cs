using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Assistant;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Retrieval;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.AI;
using SkiliteScholar.Infrastructure.Assistant;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.ResearchStarter;
using SkiliteScholar.Infrastructure.Retrieval;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Sources;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Infrastructure.Templates;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Infrastructure.Writer;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Assistant;

/// <summary>
/// End-to-end tests proving that simplified Research Starter custom project fields (Name + multiline Description)
/// automatically reach the actual AI prompt construction pipelines (AI Chat, Methodology/Literature Assistance,
/// and Section AI Draft / Suggested Quick Commands), update immediately on edit/delete without mutating
/// historical snapshots, enforce workspace isolation and duplicate-name rejection, and record explicit
/// exclusion notes when trimmed by the context token budget.
/// </summary>
public sealed class CustomFieldsAiPromptPipelineTests
{
    private sealed class ControllableClock(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;
        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class InMemoryCredentialStore : ISecureCredentialStore
    {
        private readonly ConcurrentDictionary<(Guid, string), byte[]> _secrets = new();
        private string? _token;
        public Task SaveSecretAsync(Guid ownerId, string key, byte[] secretBytes, CancellationToken ct = default) { _secrets[(ownerId, key)] = (byte[])secretBytes.Clone(); return Task.CompletedTask; }
        public Task<byte[]?> TryReadSecretAsync(Guid ownerId, string key, CancellationToken ct = default) => Task.FromResult(_secrets.TryGetValue((ownerId, key), out var b) ? (byte[])b.Clone() : null);
        public Task<bool> ExistsAsync(Guid ownerId, string key, CancellationToken ct = default) => Task.FromResult(_secrets.ContainsKey((ownerId, key)));
        public Task DeleteSecretAsync(Guid ownerId, string key, CancellationToken ct = default) { _secrets.TryRemove((ownerId, key), out _); return Task.CompletedTask; }
        public Task DeleteAllForOwnerAsync(Guid ownerId, CancellationToken ct = default) { foreach (var k in _secrets.Keys.Where(x => x.Item1 == ownerId).ToList()) _secrets.TryRemove(k, out _); return Task.CompletedTask; }
        public Task SaveRememberedSessionTokenAsync(string token, CancellationToken ct = default) { _token = token; return Task.CompletedTask; }
        public Task<string?> TryReadRememberedSessionTokenAsync(CancellationToken ct = default) => Task.FromResult(_token);
        public Task ClearRememberedSessionTokenAsync(CancellationToken ct = default) { _token = null; return Task.CompletedTask; }
    }

    private sealed class CapturingAiProvider(TimeProvider clock) : IAiProvider
    {
        public AiProviderKind ProviderKind => AiProviderKind.OpenAi;
        public string ProviderKey => "openai";
        public string? LastSystemPrompt { get; private set; }
        public string? LastUserPrompt { get; private set; }

        public Task<IReadOnlyList<AiModelDescriptor>> ListModelsAsync(string apiKey, TimeSpan timeout, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);

        public Task<AiGenerationResponse> GenerateTextAsync(string apiKey, AiGenerationRequest request, TimeSpan timeout, CancellationToken ct = default)
        {
            LastSystemPrompt = request.SystemInstruction;
            LastUserPrompt = request.UserPrompt;

            var content = request.ExpectJsonObject
                ? JsonSerializer.Serialize(new
                {
                    responseText = "Grounded academic analysis incorporating custom project specifications.",
                    referencedEvidenceIds = Array.Empty<string>(),
                    missingInformationWarnings = Array.Empty<string>(),
                    unsupportedClaims = Array.Empty<string>(),
                    followUpSuggestions = new[] { "Expand methodology section." }
                })
                : "The proposed system adopts local-first SQLite synchronization to maintain reliability under intermittent clinic connectivity.";

            return Task.FromResult(new AiGenerationResponse(
                true, request.RequestId, content, "req_cf_001", request.ModelId ?? "gpt-4o-mini",
                250, 90, AiUsageMeasurementKind.Measured, 0.0001m, "Fake", 25,
                AiErrorCategory.None, null, clock.GetUtcNow().UtcDateTime));
        }

        public Task<AiEmbeddingResponse> GenerateEmbeddingsAsync(string apiKey, AiEmbeddingRequest request, TimeSpan timeout, CancellationToken ct = default) =>
            Task.FromResult(new AiEmbeddingResponse(
                true, request.RequestId, request.Inputs.Select(_ => (ReadOnlyMemory<float>)new[] { 1f, 0f, 0f, 0f }).ToList(),
                4, null, "text-embedding-3-small", 10, AiUsageMeasurementKind.Measured, 0m, "Fake", 5,
                AiErrorCategory.None, null, clock.GetUtcNow().UtcDateTime));
    }

    private sealed class StubProviderProfileService : IAiProviderProfileService
    {
        public Task<IReadOnlyList<AiProviderProfileDto>> ListForCurrentResearcherAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<AiProviderProfileDto>>([]);
        public Task<AiProviderProfileDto?> GetByIdAsync(Guid profileId, CancellationToken ct = default) =>
            Task.FromResult<AiProviderProfileDto?>(null);
        public Task<AiProviderProfileDto> SaveProfileAsync(SaveAiProviderProfileRequest r, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteProfileAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetEnabledAsync(Guid id, bool e, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetDefaultAsync(Guid id, bool g, bool e, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<AiModelDefinitionDto> RegisterManualModelAsync(RegisterManualModelRequest r, CancellationToken ct = default) => throw new NotSupportedException();
        public Task RemoveModelAsync(Guid pid, Guid mid, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ProfileConnectionTestResult> TestConnectionAsync(Guid pid, CancellationToken ct = default) => throw new NotSupportedException();
        public Task EnsureLegacyOpenAiMigratedAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<string?> TryReadProfileCredentialAsync(Guid rid, Guid pid, AiAdapterKind k, CancellationToken ct = default) => Task.FromResult<string?>(null);
    }

    private sealed class PipelineHarness : IDisposable
    {
        public IsolatedStorageScope Scope { get; } = new();
        public ControllableClock Clock { get; } = new(new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero));
        public InMemoryCredentialStore CredStore { get; } = new();
        public TotpService Totp { get; } = new();
        public TotpEnrollmentService Enrollment { get; }
        public CurrentUserContext CurrentUser { get; } = new();
        public WorkspaceContext WorkspaceContext { get; } = new();
        public SettingsService Settings { get; }
        public MemoryCacheService MemoryCache { get; }
        public DiskCacheService DiskCache { get; }
        public AuthenticationService Auth { get; }
        public WorkspaceService Workspaces { get; }
        public ResearchStarterService Starters { get; }
        public ResearchStarterContextService StarterContexts { get; }
        public ResearchTemplateService Templates { get; }
        public ResearchTemplateContextService TemplateContexts { get; }
        public AcademicSourceService Sources { get; }
        public CapturingAiProvider FakeProvider { get; }
        public AiProviderConfigurationService AiConfig { get; }
        public ResearchContextEngine ContextEngine { get; }
        public ResearchContextService ContextService { get; }
        public ResearchConversationAndGenerationService Assistant { get; }
        public ResearchDocumentService Documents { get; }
        public SectionAiDraftService SectionDrafts { get; }
        public string FixturesDir { get; }

        public PipelineHarness()
        {
            new ApplicationDirectoryInitializer(Scope.Paths, NullLogger<ApplicationDirectoryInitializer>.Instance).EnsureDirectories();
            new DatabaseInitializer(Scope.Paths, Scope.ContextFactory, Clock, NullLogger<DatabaseInitializer>.Instance)
                .InitializeAsync().GetAwaiter().GetResult();

            Settings = new SettingsService(Scope.ContextFactory, Clock, NullLogger<SettingsService>.Instance);
            Settings.LoadAsync().GetAwaiter().GetResult();
            MemoryCache = new MemoryCacheService(Settings, NullLogger<MemoryCacheService>.Instance);
            DiskCache = new DiskCacheService(Scope.Paths, Settings, Clock, NullLogger<DiskCacheService>.Instance);
            Enrollment = new TotpEnrollmentService(Totp, Clock);
            var sessions = new SessionService(Scope.ContextFactory, CredStore, Scope.Paths, CurrentUser, Clock);
            var audit = new AuthenticationAuditService(Scope.ContextFactory, CurrentUser, Clock, NullLogger<AuthenticationAuditService>.Instance);
            var rPrefs = new ResearcherPreferencesService(Scope.ContextFactory, CurrentUser, Clock);
            var wsStorage = new WorkspaceStorageService(Scope.Paths, NullLogger<WorkspaceStorageService>.Instance);

            Auth = new AuthenticationService(
                Scope.ContextFactory, new PhoneNumberNormalizer(), Totp, Enrollment, new RecoveryCodeService(),
                CredStore, sessions, audit, CurrentUser, WorkspaceContext, rPrefs, MemoryCache, DiskCache, Scope.Paths, Clock);
            var profiles = new UserProfileService(Scope.ContextFactory, CurrentUser, Scope.Paths, Clock, MemoryCache);
            Workspaces = new WorkspaceService(
                Scope.ContextFactory, CurrentUser, WorkspaceContext, wsStorage, Auth, MemoryCache, DiskCache, Clock,
                NullLogger<WorkspaceService>.Instance);

            Starters = new ResearchStarterService(Scope.ContextFactory, CurrentUser, Workspaces, MemoryCache, Clock, NullLogger<ResearchStarterService>.Instance);
            StarterContexts = new ResearchStarterContextService(Starters, profiles, CurrentUser, MemoryCache, Clock);
            Templates = new ResearchTemplateService(Scope.ContextFactory, CurrentUser, Workspaces, wsStorage, MemoryCache, Clock, NullLogger<ResearchTemplateService>.Instance);
            TemplateContexts = new ResearchTemplateContextService(Templates, Starters, CurrentUser, MemoryCache, Clock);

            var extractor = new DocumentTextExtractor(NullLogger<DocumentTextExtractor>.Instance);
            Sources = new AcademicSourceService(Scope.ContextFactory, CurrentUser, Workspaces, wsStorage, extractor, new ReferenceMetadataParser(), MemoryCache, Clock, NullLogger<AcademicSourceService>.Instance);

            var aiCreds = new AiCredentialService(CurrentUser, CredStore);
            FakeProvider = new CapturingAiProvider(Clock);
            AiConfig = new AiProviderConfigurationService(Scope.ContextFactory, CurrentUser, aiCreds, MemoryCache, Clock, NullLogger<AiProviderConfigurationService>.Instance);
            var catalog = new AiModelCatalogService([FakeProvider], AiConfig, aiCreds, CurrentUser, MemoryCache, NullLogger<AiModelCatalogService>.Instance);
            var usage = new AiUsageAndPolicyService(Scope.ContextFactory, CurrentUser, Workspaces, Clock);
            var aiExec = new AiExecutionService([FakeProvider], AiConfig, catalog, aiCreds, usage, usage, CurrentUser, Clock, NullLogger<AiExecutionService>.Instance);

            var retrieval = new SemanticRetrievalService(Scope.ContextFactory, CurrentUser, Workspaces, wsStorage, AiConfig, aiExec, MemoryCache);
            var budget = new ContextBudgetService();
            var promptBuilder = new ResearchPromptBuilder(budget);
            var citationValidator = new CitationValidationService();

            ContextEngine = new ResearchContextEngine(
                Scope.ContextFactory, CurrentUser, Workspaces, StarterContexts, TemplateContexts, retrieval, Sources, AiConfig, budget, Clock);
            var notes = new ResearchNoteService(Scope.ContextFactory, CurrentUser, Workspaces, Clock);
            ContextService = new ResearchContextService(ContextEngine, notes);
            var savedDrafts = new SavedResearchDraftService(Scope.ContextFactory, CurrentUser, Workspaces, Clock);

            Assistant = new ResearchConversationAndGenerationService(
                Scope.ContextFactory, CurrentUser, Workspaces, ContextEngine, promptBuilder, citationValidator, aiExec, Clock,
                NullLogger<ResearchConversationAndGenerationService>.Instance);

            var featureAccess = new FeatureAccessPolicy(CurrentUser);
            Documents = new ResearchDocumentService(
                Scope.ContextFactory, CurrentUser, featureAccess, Templates, wsStorage, Clock, NullLogger<ResearchDocumentService>.Instance);

            SectionDrafts = new SectionAiDraftService(
                Scope.ContextFactory,
                CurrentUser,
                featureAccess,
                Documents,
                Documents,
                ContextService,
                citationValidator,
                aiExec,
                new StubProviderProfileService(),
                savedDrafts,
                new AcademicQuickCommandRegistry(),
                Clock,
                NullLogger<SectionAiDraftService>.Instance);

            FixturesDir = Path.Combine(Scope.RootDirectory, "CustomFieldFixtures");
            Directory.CreateDirectory(FixturesDir);
        }

        public async Task RegisterAndConfigureAiAsync(string phone)
        {
            var check = await Auth.CheckPhoneForRegistrationAsync("GH", phone);
            var pending = Enrollment.StartRegistrationEnrollment(check.NormalizedPhoneNumber!, check.CountryIsoCode, check.CountryDialCode);
            var secret = Totp.FromBase32(pending.ManualSetupKey);
            Enrollment.VerifyEnrollmentCode(pending.EnrollmentId, Totp.ComputeCode(secret, Clock.GetUtcNow().UtcDateTime));
            await Auth.CompleteRegistrationAsync(pending.EnrollmentId, false);
            await AiConfig.SaveForCurrentResearcherAsync(new SaveAiConfigurationRequest(
                AiProviderKind.OpenAi, "gpt-4o-mini", "text-embedding-3-small", 4, 60, 4096, 2, 200, 25m, true,
                NewApiKey: "sk-test-custom-fields-key-123456"));
        }

        public void Dispose()
        {
            MemoryCache.Dispose();
            Settings.Dispose();
            Scope.Dispose();
        }
    }

    [Fact]
    public async Task SavedCustomFields_ReachActualAiChatAndSectionDraftPromptPipelines_AndUpdateOnEditAndDelete()
    {
        using var h = new PipelineHarness();
        await h.RegisterAndConfigureAiAsync("0549700001");

        var ws1 = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest(
            "Offline Clinic Synchronization Platform",
            "Local-first clinical record synchronization for rural health posts.",
            ResearchMode.Hybrid,
            ResearchDocumentType.FinalYearProjectReport));

        var tpl = await h.Templates.CreateFromBuiltInAsync(ws1.Id, true);
        var doc = await h.Documents.GetOrInitializeForWorkspaceAsync(ws1.Id);
        var methodSection = doc.Sections.First(s =>
            s.Title.Contains("Methodology", StringComparison.OrdinalIgnoreCase) ||
            s.Title.Contains("Problem", StringComparison.OrdinalIgnoreCase));

        // Upload an academic source so retrieved evidence also reaches the prompt.
        var paperPath = Path.Combine(h.FixturesDir, "offline-clinic-sync.txt");
        await File.WriteAllTextAsync(paperPath,
            "Rural health clinics face intermittent 3G outages. Local-first SQLite WAL queues with idempotent replay reduce synchronization conflicts by 82 percent.");
        await h.Sources.ImportFilesAsync(ws1.Id, [paperPath]);

        var starter = await h.Starters.CreateOrGetDraftAsync(ws1.Id);
        var syncFieldId = Guid.NewGuid();
        var hwFieldId = Guid.NewGuid();

        var savedV1 = await h.Starters.SaveDraftAsync(ws1.Id, new SaveResearchStarterRequest(
            ProjectTitle: "Offline Clinic Synchronization Platform",
            ProjectDescription: "A Windows desktop system synchronizing patient encounters across intermittent rural networks.",
            ProjectType: "Desktop Healthcare System",
            TargetUsers: "Rural clinic nurses and health administrators",
            ProposedSolution: "Local-first SQLite queue with conflict-free delta synchronization.",
            ProblemDescription: "Paper-based clinic logs cause delayed referrals and duplicate patient records.",
            ExistingSituation: "Manual registers synchronized monthly.",
            CurrentChallenges: "Frequent 3G outages corrupt half-submitted web forms.",
            AffectedStakeholders: "Nurses, doctors, and rural patients",
            ProposedImprovement: "Deterministic offline queue with background reconciliation.",
            Significance: "Prevents clinical data loss in low-connectivity districts.",
            ResearchAim: "To design and evaluate an offline-resilient clinical synchronization platform.",
            Scope: "Three rural health clinics in the Western Region.",
            Limitations: "Evaluated on Windows laptops only.",
            Assumptions: "Clinics recharge laptops via solar backup.",
            ExpectedOutcomes: "Zero-loss offline encounter capture.",
            LastCompletedStep: 5,
            ExpectedConcurrencyVersion: starter.ConcurrencyVersion,
            WritingPreferences: WritingPreferencesDto.Default,
            Objectives:
            [
                new(Guid.NewGuid(), "To architect a local-first SQLite WAL synchronization queue.", "Architecture", 0)
            ],
            Questions:
            [
                new(Guid.NewGuid(), "How effectively does idempotent delta replay prevent duplicate clinic records?", 0, [])
            ],
            CustomFields:
            [
                new(syncFieldId, "Offline Sync Strategy",
                    "Clinics operate on intermittent 3G networks and require SQLite WAL local-first queueing.\nDeltas replay idempotently using client-generated ULIDs.",
                    CustomFieldType.MultilineText,
                    "Clinics operate on intermittent 3G networks and require SQLite WAL local-first queueing.\nDeltas replay idempotently using client-generated ULIDs.",
                    null, false, 0, true, CustomFieldStatus.Active, []),
                new(hwFieldId, "Clinic Hardware Constraints",
                    "Target machines have 4 GB RAM and solar-powered 12V batteries.",
                    CustomFieldType.MultilineText,
                    "Target machines have 4 GB RAM and solar-powered 12V batteries.",
                    null, false, 1, true, CustomFieldStatus.Active, [])
            ]));

        // Capture immutable historical snapshot before any edits.
        var historicalSnapshot = await h.ContextService.BuildSnapshotAsync(new BuildResearchContextRequest(
            ws1.Id, "Explain our offline sync methodology", ResearchContextMode.SectionAssistance,
            ResearchRequestType.MethodologyAssistance, SelectedSectionId: methodSection.TemplateSectionId));

        // 1. Verify AI Chat / Methodology prompt pipeline receives custom field names + multiline descriptions,
        //    objectives, research questions, template guidance, and retrieved evidence.
        var conv = await h.Assistant.CreateAsync(ws1.Id, "Methodology Discussion", ResearchContextMode.SectionAssistance, methodSection.TemplateSectionId);
        var chatOutcome = await h.Assistant.SendMessageAsync(new SendResearchMessageRequest(
            WorkspaceId: ws1.Id,
            ConversationId: conv.Id,
            UserPrompt: "Help me explain the offline sync methodology and hardware constraints.",
            Mode: ResearchContextMode.SectionAssistance,
            RequestType: ResearchRequestType.MethodologyAssistance,
            SelectedSectionId: methodSection.TemplateSectionId,
            RetrievalMode: RetrievalMode.LocalKeyword,
            TopK: 4,
            UserAuthorizedExternalTransmission: true));

        Assert.True(chatOutcome.Succeeded, chatOutcome.ErrorMessage);
        Assert.NotNull(h.FakeProvider.LastUserPrompt);
        var chatPrompt = h.FakeProvider.LastUserPrompt!;
        Assert.Contains("Offline Sync Strategy", chatPrompt);
        Assert.Contains("Deltas replay idempotently using client-generated ULIDs.", chatPrompt);
        Assert.Contains("Clinic Hardware Constraints", chatPrompt);
        Assert.Contains("solar-powered 12V batteries", chatPrompt);
        Assert.Contains("To architect a local-first SQLite WAL synchronization queue.", chatPrompt);
        Assert.Contains("How effectively does idempotent delta replay prevent duplicate clinic records?", chatPrompt);
        Assert.Contains("reduce synchronization conflicts by 82 percent", chatPrompt);

        // 2. Verify Section AI Draft / Suggested Quick Command prompt pipeline ALSO receives custom fields,
        //    objectives, research questions, template instructions, and retrieved evidence.
        var draftPreview = await h.SectionDrafts.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            WorkspaceId: ws1.Id,
            SectionId: methodSection.Id,
            Action: SectionDraftAction.GeneratePreview,
            WritingStyle: AcademicWritingStyle.NaturalAcademic,
            WritingDepth: AcademicWritingDepth.Balanced,
            SourceScope: DraftSourceScope.AllEligibleSources,
            RetrievalMode: RetrievalMode.LocalKeyword,
            QuickCommand: "/methodology",
            UserAuthorizedExternalTransmission: true));

        Assert.True(draftPreview.Succeeded, draftPreview.ErrorMessage);
        var draftPrompt = h.FakeProvider.LastUserPrompt!;
        Assert.Contains("Offline Sync Strategy", draftPrompt);
        Assert.Contains("Deltas replay idempotently using client-generated ULIDs.", draftPrompt);
        Assert.Contains("Clinic Hardware Constraints", draftPrompt);
        Assert.Contains("solar-powered 12V batteries", draftPrompt);
        Assert.Contains("To architect a local-first SQLite WAL synchronization queue.", draftPrompt);
        Assert.Contains("How effectively does idempotent delta replay prevent duplicate clinic records?", draftPrompt);
        Assert.Contains("reduce synchronization conflicts by 82 percent", draftPrompt);

        // 3. Edit custom field and verify subsequent AI prompt updates immediately while historical snapshot stays unchanged.
        var savedV2 = await h.Starters.SaveDraftAsync(ws1.Id, new SaveResearchStarterRequest(
            savedV1.ProjectTitle, savedV1.ProjectDescription, savedV1.ProjectType, savedV1.TargetUsers, savedV1.ProposedSolution,
            savedV1.ProblemDescription, savedV1.ExistingSituation, savedV1.CurrentChallenges, savedV1.AffectedStakeholders,
            savedV1.ProposedImprovement, savedV1.Significance, savedV1.ResearchAim, savedV1.Scope, savedV1.Limitations,
            savedV1.Assumptions, savedV1.ExpectedOutcomes, 5, savedV1.ConcurrencyVersion, savedV1.WritingPreferences,
            savedV1.Objectives, savedV1.Questions,
            [
                new(syncFieldId, "Zero-Downtime Sync Engine",
                    "Uses CRDT vector clocks over local SQLite snapshots with encrypted USB fallback.",
                    CustomFieldType.MultilineText,
                    "Uses CRDT vector clocks over local SQLite snapshots with encrypted USB fallback.",
                    null, false, 0, true, CustomFieldStatus.Active, []),
                new(hwFieldId, "Clinic Hardware Constraints",
                    "Target machines have 4 GB RAM and solar-powered 12V batteries.",
                    CustomFieldType.MultilineText,
                    "Target machines have 4 GB RAM and solar-powered 12V batteries.",
                    null, false, 1, true, CustomFieldStatus.Active, [])
            ]));

        Assert.True(savedV2.ContextRevision > savedV1.ContextRevision);

        // Historical snapshot must remain completely immutable.
        Assert.Contains(historicalSnapshot.Context.StarterContext!.IncludedCustomFields, f => f.Name == "Offline Sync Strategy");

        var editedDraft = await h.SectionDrafts.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            WorkspaceId: ws1.Id,
            SectionId: methodSection.Id,
            Action: SectionDraftAction.Rewrite,
            WritingStyle: AcademicWritingStyle.NaturalAcademic,
            WritingDepth: AcademicWritingDepth.Balanced,
            SourceScope: DraftSourceScope.NoSources,
            UserAuthorizedExternalTransmission: true));

        Assert.True(editedDraft.Succeeded, editedDraft.ErrorMessage);
        Assert.NotEqual(historicalSnapshot.ContextRevisionHash, editedDraft.ContextRevisionHash);
        var editedPrompt = h.FakeProvider.LastUserPrompt!;
        Assert.Contains("Zero-Downtime Sync Engine", editedPrompt);
        Assert.Contains("CRDT vector clocks over local SQLite snapshots", editedPrompt);
        Assert.DoesNotContain("Deltas replay idempotently using client-generated ULIDs.", editedPrompt);

        // 4. Delete custom field and verify subsequent AI prompt no longer contains it.
        var savedV3 = await h.Starters.SaveDraftAsync(ws1.Id, new SaveResearchStarterRequest(
            savedV2.ProjectTitle, savedV2.ProjectDescription, savedV2.ProjectType, savedV2.TargetUsers, savedV2.ProposedSolution,
            savedV2.ProblemDescription, savedV2.ExistingSituation, savedV2.CurrentChallenges, savedV2.AffectedStakeholders,
            savedV2.ProposedImprovement, savedV2.Significance, savedV2.ResearchAim, savedV2.Scope, savedV2.Limitations,
            savedV2.Assumptions, savedV2.ExpectedOutcomes, 5, savedV2.ConcurrencyVersion, savedV2.WritingPreferences,
            savedV2.Objectives, savedV2.Questions,
            [
                new(syncFieldId, "Zero-Downtime Sync Engine",
                    "Uses CRDT vector clocks over local SQLite snapshots with encrypted USB fallback.",
                    CustomFieldType.MultilineText,
                    "Uses CRDT vector clocks over local SQLite snapshots with encrypted USB fallback.",
                    null, false, 0, true, CustomFieldStatus.Active, [])
            ]));

        var afterDeleteChat = await h.Assistant.SendMessageAsync(new SendResearchMessageRequest(
            WorkspaceId: ws1.Id,
            ConversationId: conv.Id,
            UserPrompt: "Summarize the project hardware and sync architecture.",
            Mode: ResearchContextMode.GeneralResearch,
            RequestType: ResearchRequestType.TechnicalExplanation,
            IncludeAcademicRetrieval: false,
            UserAuthorizedExternalTransmission: true));

        Assert.True(afterDeleteChat.Succeeded, afterDeleteChat.ErrorMessage);
        var afterDeletePrompt = h.FakeProvider.LastUserPrompt!;
        Assert.Contains("Zero-Downtime Sync Engine", afterDeletePrompt);
        Assert.DoesNotContain("Clinic Hardware Constraints", afterDeletePrompt);
        Assert.DoesNotContain("solar-powered 12V batteries", afterDeletePrompt);

        // 5. Duplicate custom field name within the same workspace must be rejected.
        await Assert.ThrowsAsync<ArgumentException>(() => h.Starters.SaveDraftAsync(ws1.Id, new SaveResearchStarterRequest(
            savedV3.ProjectTitle, savedV3.ProjectDescription, savedV3.ProjectType, savedV3.TargetUsers, savedV3.ProposedSolution,
            savedV3.ProblemDescription, savedV3.ExistingSituation, savedV3.CurrentChallenges, savedV3.AffectedStakeholders,
            savedV3.ProposedImprovement, savedV3.Significance, savedV3.ResearchAim, savedV3.Scope, savedV3.Limitations,
            savedV3.Assumptions, savedV3.ExpectedOutcomes, 5, savedV3.ConcurrencyVersion, savedV3.WritingPreferences,
            savedV3.Objectives, savedV3.Questions,
            [
                new(syncFieldId, "Zero-Downtime Sync Engine", "Desc 1", CustomFieldType.MultilineText, "Desc 1", null, false, 0, true, CustomFieldStatus.Active, []),
                new(Guid.NewGuid(), "  zero-downtime  sync engine ", "Desc 2", CustomFieldType.MultilineText, "Desc 2", null, false, 1, true, CustomFieldStatus.Active, [])
            ])));

        // 6. Workspace isolation: Workspace 2 must never receive Workspace 1's custom fields.
        var ws2 = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Isolated Compiler Project", "Separate workspace", ResearchMode.Hybrid));
        var conv2 = await h.Assistant.CreateAsync(ws2.Id, "WS2 Chat", ResearchContextMode.GeneralResearch);
        var ws2Chat = await h.Assistant.SendMessageAsync(new SendResearchMessageRequest(
            WorkspaceId: ws2.Id,
            ConversationId: conv2.Id,
            UserPrompt: "Describe this project.",
            Mode: ResearchContextMode.GeneralResearch,
            RequestType: ResearchRequestType.TopicExplanation,
            IncludeAcademicRetrieval: false,
            UserAuthorizedExternalTransmission: true));

        Assert.True(ws2Chat.Succeeded, ws2Chat.ErrorMessage);
        Assert.DoesNotContain("Zero-Downtime Sync Engine", h.FakeProvider.LastUserPrompt!);
    }

    [Fact]
    public async Task CustomFields_RelevanceRankingAndBudgetTrimming_NeverSilentlyExcludesFields()
    {
        using var h = new PipelineHarness();
        await h.RegisterAndConfigureAiAsync("0549700002");

        var ws = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest(
            "Budgeted Custom Fields Study",
            "Testing relevance ranking and explicit exclusion notes.",
            ResearchMode.Hybrid));

        var draft = await h.Starters.CreateOrGetDraftAsync(ws.Id);
        var largeFiller = string.Join(' ', Enumerable.Repeat("unrelated administrative logistics padding text", 45));

        await h.Starters.SaveDraftAsync(ws.Id, new SaveResearchStarterRequest(
            draft.ProjectTitle, draft.ProjectDescription, null, null, null,
            "Evaluating context budgeting.", null, null, null, null, null,
            "Ensure relevant custom fields are prioritized.", null, null, null, null,
            5, draft.ConcurrencyVersion, WritingPreferencesDto.Default,
            [new(Guid.NewGuid(), "Verify budget notes", null, 0)], [],
            [
                new(Guid.NewGuid(), "Catering Logistics Notes", largeFiller, CustomFieldType.MultilineText, largeFiller, null, false, 0, true, CustomFieldStatus.Active, []),
                new(Guid.NewGuid(), "Telemetry Encryption Protocol", "Uses AES-256-GCM authenticated telemetry frames with per-device ephemeral keys.", CustomFieldType.MultilineText, "Uses AES-256-GCM authenticated telemetry frames with per-device ephemeral keys.", null, false, 1, true, CustomFieldStatus.Active, [])
            ]));

        var ctx = await h.ContextEngine.BuildContextAsync(new BuildResearchContextRequest(
            WorkspaceId: ws.Id,
            UserPrompt: "Explain the telemetry encryption protocol and key exchange design.",
            Mode: ResearchContextMode.GeneralResearch,
            RequestType: ResearchRequestType.TechnicalExplanation,
            IncludeAcademicRetrieval: false,
            IncludeProjectEvidence: false,
            MaxInputTokenBudget: 1000));

        // Relevance ranking must prioritize "Telemetry Encryption Protocol" even though it had DisplayOrder 1.
        Assert.NotNull(ctx.StarterContext);
        Assert.Contains(ctx.StarterContext!.IncludedCustomFields, f => f.Name == "Telemetry Encryption Protocol");

        // Large low-relevance field exceeding the 250-token custom-field slice must NOT be silently dropped.
        Assert.True(ctx.WasTrimmedForBudget);
        Assert.Contains(ctx.ExcludedContextNotes, n =>
            n.Contains("Catering Logistics Notes", StringComparison.Ordinal) &&
            n.Contains("context token budget", StringComparison.OrdinalIgnoreCase));
    }
}
