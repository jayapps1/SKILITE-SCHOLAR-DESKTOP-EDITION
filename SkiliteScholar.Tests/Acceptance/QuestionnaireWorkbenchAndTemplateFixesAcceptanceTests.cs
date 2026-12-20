using System.Collections.Concurrent;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Assistant;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.AI;
using SkiliteScholar.Infrastructure.Assistant;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Questionnaires;
using SkiliteScholar.Infrastructure.ResearchStarter;
using SkiliteScholar.Infrastructure.Retrieval;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Sources;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Infrastructure.Templates;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Acceptance;

/// <summary>
/// Comprehensive 16-point acceptance test suite covering:
/// - AgriLink Ghana & Hotel and Guesthouse Management System workspaces
/// - Research Starter multiline bulk paste, duplicate removal, and non-destructive consolidation
/// - Intelligent PDF template heading extraction, sibling (a)-(h) hierarchy fix, multi-marker line recovery,
///   genuine 3.1/3.1.1 nesting, and missing-marker gap detection
/// - Phase 1 Questionnaire & Data Analysis Workbench (manual builder, bulk paste, individual & spreadsheet response entry,
///   real .xlsx & .csv import with Unicode/multiline/quoted/duplicate headers, objective/section mapping,
///   researcher/workspace isolation, raw-data AI privacy protection, and restart persistence).
/// </summary>
public sealed class QuestionnaireWorkbenchAndTemplateFixesAcceptanceTests
{
    private sealed class FixedClock(DateTimeOffset initial) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => initial;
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

    private sealed class AcceptanceHarness : IDisposable
    {
        public IsolatedStorageScope Scope { get; } = new();
        public FixedClock Clock { get; } = new(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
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
        public PdfTemplateImporter PdfImporter { get; }
        public QuestionnaireWorkbenchService Questionnaires { get; }
        public TabularDatasetImportService TabularImporter { get; }
        public ResearchContextEngine ContextEngine { get; }
        public ResearchContextService ContextService { get; }
        public ResearchPromptBuilder PromptBuilder { get; }
        public string FixturesDir { get; }

        public AcceptanceHarness()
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
            PdfImporter = new PdfTemplateImporter(extractor, NullLogger<PdfTemplateImporter>.Instance);
            var sources = new AcademicSourceService(Scope.ContextFactory, CurrentUser, Workspaces, wsStorage, extractor, new ReferenceMetadataParser(), MemoryCache, Clock, NullLogger<AcademicSourceService>.Instance);

            var aiCreds = new AiCredentialService(CurrentUser, CredStore);
            var aiConfig = new AiProviderConfigurationService(Scope.ContextFactory, CurrentUser, aiCreds, MemoryCache, Clock, NullLogger<AiProviderConfigurationService>.Instance);
            var catalog = new AiModelCatalogService([], aiConfig, aiCreds, CurrentUser, MemoryCache, NullLogger<AiModelCatalogService>.Instance);
            var usage = new AiUsageAndPolicyService(Scope.ContextFactory, CurrentUser, Workspaces, Clock);
            var aiExec = new AiExecutionService([], aiConfig, catalog, aiCreds, usage, usage, CurrentUser, Clock, NullLogger<AiExecutionService>.Instance);
            var retrieval = new SemanticRetrievalService(Scope.ContextFactory, CurrentUser, Workspaces, wsStorage, aiConfig, aiExec, MemoryCache);

            Questionnaires = new QuestionnaireWorkbenchService(
                Scope.ContextFactory, CurrentUser, Workspaces, MemoryCache, Clock, NullLogger<QuestionnaireWorkbenchService>.Instance);
            TabularImporter = new TabularDatasetImportService(
                Scope.ContextFactory, CurrentUser, Workspaces, MemoryCache, Clock, NullLogger<TabularDatasetImportService>.Instance);

            var budget = new ContextBudgetService();
            PromptBuilder = new ResearchPromptBuilder(budget);
            ContextEngine = new ResearchContextEngine(
                Scope.ContextFactory, CurrentUser, Workspaces, StarterContexts, TemplateContexts, retrieval, sources, aiConfig, budget, Clock,
                questionnaireService: Questionnaires);
            var notes = new ResearchNoteService(Scope.ContextFactory, CurrentUser, Workspaces, Clock);
            ContextService = new ResearchContextService(ContextEngine, notes);

            FixturesDir = Path.Combine(Scope.RootDirectory, "WorkbenchAcceptanceFixtures");
            Directory.CreateDirectory(FixturesDir);
        }

        public async Task RegisterAndSignInAsync(string phone)
        {
            var check = await Auth.CheckPhoneForRegistrationAsync("GH", phone);
            var pending = Enrollment.StartRegistrationEnrollment(check.NormalizedPhoneNumber!, check.CountryIsoCode, check.CountryDialCode);
            var secret = Totp.FromBase32(pending.ManualSetupKey);
            Enrollment.VerifyEnrollmentCode(pending.EnrollmentId, Totp.ComputeCode(secret, Clock.GetUtcNow().UtcDateTime));
            await Auth.CompleteRegistrationAsync(pending.EnrollmentId, false);
        }

        public void Dispose()
        {
            MemoryCache.Dispose();
            Settings.Dispose();
            Scope.Dispose();
        }
    }

    [Fact]
    public async Task Task1And2_AgriLinkGhana_MultilineStakeholderBulkPaste_AndNonDestructiveConsolidation()
    {
        // Tests 1, 2, 3: Multiline stakeholder input, bulk paste, duplicate removal, non-destructive preservation, and AI context.
        var pastedStakeholders = """
            • Smallholder farmers in Ashanti and Bono regions
            - Produce aggregators; Wholesale market buyers
            1. Agricultural extension officers
            2. Smallholder farmers in Ashanti and Bono regions

            • Transport and logistics cooperatives
            """;

        var parsed = MultilineListNormalizer.ParseEntries(pastedStakeholders);
        Assert.Equal(5, parsed.Items.Count);
        Assert.Equal(1, parsed.DuplicatesRemoved);
        Assert.Contains("Smallholder farmers in Ashanti and Bono regions", parsed.Items);
        Assert.Contains("Produce aggregators", parsed.Items);
        Assert.Contains("Wholesale market buyers", parsed.Items);
        Assert.Contains("Agricultural extension officers", parsed.Items);
        Assert.Contains("Transport and logistics cooperatives", parsed.Items);

        // Non-destructive consolidation preserves distinct legacy AffectedStakeholders entries.
        var consolidated = MultilineListNormalizer.ConsolidateNonDestructively(
            parsed.FormattedMultiline,
            "District Agriculture Directorate; Produce aggregators");
        Assert.NotNull(consolidated);
        Assert.Contains("District Agriculture Directorate", consolidated);
        Assert.Contains("Smallholder farmers in Ashanti and Bono regions", consolidated);

        using var h = new AcceptanceHarness();
        await h.RegisterAndSignInAsync("0549800001");
        var ws = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest(
            "AgriLink Ghana Digital Produce Marketplace",
            "Connecting smallholder farmers to verified regional buyers.",
            ResearchMode.Hybrid,
            ResearchDocumentType.FinalYearProjectReport));

        var draft = await h.Starters.CreateOrGetDraftAsync(ws.Id);
        var saved = await h.Starters.SaveDraftAsync(ws.Id, new SaveResearchStarterRequest(
            ProjectTitle: "AgriLink Ghana Digital Produce Marketplace",
            ProjectDescription: "Offline-tolerant agricultural marketplace platform for Ghanaian smallholder farmers.",
            ProjectType: "Web and Mobile Marketplace",
            TargetUsers: consolidated,
            ProposedSolution: "Direct farmer-to-buyer listing with USSD/offline SMS price alerts.",
            ProblemDescription: "Post-harvest losses occur due to opaque middleman pricing.",
            ExistingSituation: "Manual roadside brokerage.",
            CurrentChallenges: "No transparent price discovery.",
            AffectedStakeholders: "District Agriculture Directorate",
            ProposedImprovement: "Verified buyer escrow and harvest scheduling.",
            Significance: "Increases farmer income and reduces spoilage.",
            ResearchAim: "To design and evaluate AgriLink Ghana for direct farm-to-market trade.",
            Scope: "Three farming districts in Ghana.",
            Limitations: "Intermittent rural 3G connectivity.",
            Assumptions: "Farmers have access to feature phones or shared smartphones.",
            ExpectedOutcomes: "Higher price transparency and reduced post-harvest waste.",
            LastCompletedStep: 5,
            ExpectedConcurrencyVersion: draft.ConcurrencyVersion,
            WritingPreferences: WritingPreferencesDto.Default,
            Objectives: [new(Guid.NewGuid(), "To design an offline-capable harvest listing module.", "Design", 0)],
            Questions: [new(Guid.NewGuid(), "How does direct price visibility affect farm-gate revenue?", 0, [])],
            CustomFields:
            [
                new(Guid.NewGuid(), "Mobile Money Settlement", "Supports MTN MoMo and Telecel Cash escrow payouts upon buyer delivery confirmation.",
                    CustomFieldType.MultilineText, "Supports MTN MoMo and Telecel Cash escrow payouts upon buyer delivery confirmation.",
                    null, false, 0, true, CustomFieldStatus.Active, [])
            ]));

        // Verify persistence and AI context propagation (with zero truncation).
        var reloaded = await h.Starters.GetForWorkspaceAsync(ws.Id);
        Assert.NotNull(reloaded);
        Assert.Contains("District Agriculture Directorate", reloaded!.TargetUsers!);
        Assert.Contains("Transport and logistics cooperatives", reloaded.TargetUsers!);

        var ctx = await h.ContextEngine.BuildContextAsync(new BuildResearchContextRequest(
            ws.Id, "Explain mobile money settlement in AgriLink Ghana", ResearchContextMode.GeneralResearch,
            ResearchRequestType.TechnicalExplanation, IncludeAcademicRetrieval: false));
        var prompt = h.PromptBuilder.BuildPrompt(ctx);
        Assert.Contains("Mobile Money Settlement", prompt.UserPrompt);
        Assert.Contains("MTN MoMo and Telecel Cash escrow payouts", prompt.UserPrompt);
    }

    [Fact]
    public async Task Task3And4_TtuStyleTemplateFixture_ExtractsConciseHeadings_PreservesGuidance_FixesSiblingNesting_AndSplitsMultiMarkerLines()
    {
        // Tests 4, 5, 6, 7, 8: Concise heading extraction, full guidance preservation, sibling (a)-(h) hierarchy,
        // genuine 3.1/3.1.1 nesting, multi-marker line recovery, and missing-marker gap detection.
        using var h = new AcceptanceHarness();
        var pdfPath = Path.Combine(h.FixturesDir, "ttu-style-template-fixture.pdf");
        CreateMinimalTextPdf(pdfPath,
        [
            "TAKORADI TECHNICAL UNIVERSITY",
            "FACULTY OF APPLIED SCIENCES",
            "DEPARTMENT OF COMPUTER SCIENCE",
            "FINAL PROJECT REPORT TEMPLATE",
            "DECLARATION",
            "ABSTRACT",
            "CHAPTER ONE: INTRODUCTION",
            "(a) Background (general description/overview of the topic/description of the community in which the research will be conducted",
            "and historical context of the software problem)",
            "(b) Statement of the Problem (explain the operational gap requiring a software solution). (c) Aim and Objectives (state main aim and specific objectives)",
            "(d) Research Questions (formulate questions aligned with objectives)",
            "(e) Significance of the Study (describe benefits to stakeholders and academia)",
            "(f) Limitations (document constraints affecting the study)",
            "(g) Delimitations (define explicit project boundaries)",
            "(h) Organisation of the Study (outline remaining chapters)",
            "CHAPTER TWO: LITERATURE REVIEW",
            "2.1 Theoretical Framework",
            "2.2 Review of Existing Systems",
            "CHAPTER THREE: METHODOLOGY",
            "3.1 Research Design",
            "3.1.1 System Architecture",
            "3.1.2 Database Design",
            "CHAPTER FOUR: RESULTS AND DISCUSSION",
            "(a) System Implementation",
            "(b) Testing and Evaluation",
            "(d) Discussion of Findings",
            "REFERENCES"
        ]);

        var preview = await h.PdfImporter.InspectPdfAsync(pdfPath);
        Assert.True(preview.Succeeded, preview.ErrorMessage);

        // Zero institutional header leakage.
        Assert.DoesNotContain(preview.DetectedHeadings, x => x.Title.Contains("TAKORADI", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(preview.DetectedHeadings, x => x.Title.Contains("FINAL PROJECT REPORT TEMPLATE", StringComparison.OrdinalIgnoreCase));

        // 4 & 5: Concise canonical heading separate from complete institutional writing guidance (including continuation line!).
        var bg = preview.DetectedHeadings.FirstOrDefault(x => x.Title == "Background of the Study");
        Assert.NotNull(bg);
        Assert.Equal(SectionClassification.Background, bg!.Classification);
        Assert.True(bg.IncludeInstruction);
        Assert.NotNull(bg.CandidateInstruction);
        Assert.Contains("general description/overview of the topic", bg.CandidateInstruction);
        Assert.Contains("historical context of the software problem", bg.CandidateInstruction);
        Assert.Contains("(a) Background", bg.OriginalExtractedText!);

        // 7: Multi-marker line "(b) Statement of the Problem ... (c) Aim and Objectives ..." split into two distinct siblings!
        var prob = preview.DetectedHeadings.FirstOrDefault(x => x.Title == "Statement of the Problem");
        var aimObj = preview.DetectedHeadings.FirstOrDefault(x => x.Title == "Aim and Objectives");
        Assert.NotNull(prob);
        Assert.NotNull(aimObj);

        // 6: Sibling (a)-(h) numbering must be 1.1..1.8 (NOT progressive 1.1 -> 1.1.1 -> 1.1.1.1!).
        var ch1 = preview.DetectedHeadings.First(x => x.Title.Contains("CHAPTER ONE", StringComparison.OrdinalIgnoreCase));
        var ch1Children = preview.DetectedHeadings.Where(x => x.ParentTempId == ch1.TempId).ToList();
        Assert.Equal(8, ch1Children.Count);
        Assert.Equal(["1.1", "1.2", "1.3", "1.4", "1.5", "1.6", "1.7", "1.8"], ch1Children.Select(c => c.PreviewNumber ?? string.Empty).ToArray());
        Assert.All(ch1Children, c => Assert.Equal(1, c.Level));

        // 6: Genuine nested 3.1 -> 3.1.1, 3.1.2 hierarchy preserved!
        var sec31 = preview.DetectedHeadings.First(x => x.Title == "Research Design");
        var sec311 = preview.DetectedHeadings.First(x => x.Title == "System Architecture");
        var sec312 = preview.DetectedHeadings.First(x => x.Title == "Database Design");
        Assert.Equal(sec31.TempId, sec311.ParentTempId);
        Assert.Equal(sec31.TempId, sec312.ParentTempId);
        Assert.Equal(2, sec311.Level);
        Assert.Equal("3.1.1", sec311.PreviewNumber);
        Assert.Equal("3.1.2", sec312.PreviewNumber);

        // 8: Missing marker '(c)' in Chapter Four detected and warned (never silently ignored).
        Assert.Contains(preview.Warnings, w => w.Contains("'(c)'", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Tasks6To12_HotelManagementAndAgriLink_QuestionnaireBuilder_Responses_ExcelCsvImport_Mapping_Privacy_AndRestartPersistence()
    {
        // Tests 9, 10, 11, 12, 13, 14, 15, 16: Full Phase 1 Workbench end-to-end verification.
        using var h = new AcceptanceHarness();
        await h.RegisterAndSignInAsync("0549800002");

        var hotelWs = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest(
            "Hotel and Guesthouse Management System",
            "Desktop reservation, billing, and housekeeping software for mid-sized Ghanaian hotels.",
            ResearchMode.Hybrid,
            ResearchDocumentType.FinalYearProjectReport));

        var tpl = await h.Templates.CreateFromBuiltInAsync(hotelWs.Id, true);
        var resultsSecId = tpl.Sections.First(s => s.Classification is SectionClassification.Results or SectionClassification.Methodology or SectionClassification.Chapter).Id;

        var starterDraft = await h.Starters.CreateOrGetDraftAsync(hotelWs.Id);
        var obj1Id = Guid.NewGuid();
        var rq1Id = Guid.NewGuid();
        await h.Starters.SaveDraftAsync(hotelWs.Id, new SaveResearchStarterRequest(
            starterDraft.ProjectTitle, "Hotel reservation and housekeeping system.", "Desktop App", "Receptionists\nHotel Managers", "WPF + SQLite",
            "Double-bookings occur with paper ledgers.", null, null, null, null, null,
            "To automate room reservations and guest check-in.", null, null, null, null,
            4, starterDraft.ConcurrencyVersion, WritingPreferencesDto.Default,
            [new(obj1Id, "To evaluate check-in speed improvements after digital booking adoption.", "Evaluation", 0)],
            [new(rq1Id, "How satisfied are reception staff with the automated booking workflow?", 0, [obj1Id])],
            []));

        // 9 & 10: Create questionnaire & bulk paste questions (stable IDs preserved on edit).
        var qn = await h.Questionnaires.CreateAsync(hotelWs.Id, new CreateQuestionnaireRequest(
            "Hotel Staff Usability Survey",
            "Pre-deployment usability questionnaire for front-desk staff."));

        qn = await h.Questionnaires.BulkAddQuestionsAsync(hotelWs.Id, qn.Id, """
            1. Does your hotel currently experience double-booking errors?
            2. Rate your satisfaction with check-in speed (1 to 5).
            3. Average guest check-in time in minutes
            4. Additional operational feedback
            """, "Front Desk", QuestionnaireQuestionType.OpenEndedText);

        Assert.Equal(4, qn.Questions.Count);
        var q1Id = qn.Questions[0].Id;
        var q2Id = qn.Questions[1].Id;
        var q3Id = qn.Questions[2].Id;
        var q4Id = qn.Questions[3].Id;

        // Configure typed questions while keeping the exact same stable GUIDs.
        qn = await h.Questionnaires.SaveQuestionsAsync(hotelWs.Id, qn.Id,
        [
            new(q1Id, "Front Desk", "Q1", qn.Questions[0].QuestionText, QuestionnaireQuestionType.YesNo, true, 0, ["Yes", "No"]),
            new(q2Id, "Front Desk", "Q2", qn.Questions[1].QuestionText, QuestionnaireQuestionType.LikertScale, true, 1, ["1", "2", "3", "4", "5"], 1, 5),
            new(q3Id, "Front Desk", "Q3", qn.Questions[2].QuestionText, QuestionnaireQuestionType.Numeric, false, 2, []),
            new(q4Id, "Front Desk", "Q4", qn.Questions[3].QuestionText, QuestionnaireQuestionType.OpenEndedText, false, 3, [])
        ]);
        Assert.Equal(q1Id, qn.Questions[0].Id);

        // 11: Individual respondent entry + spreadsheet-style batch entry (raw vs cleaned + duplicate + validation warning).
        qn = await h.Questionnaires.SaveRespondentAsync(hotelWs.Id, qn.Id, new SaveRespondentRequest(
            null, null, null,
            [
                new(q1Id, "yes"), // raw="yes", cleaned="Yes"
                new(q2Id, "5"),
                new(q3Id, "4.5"),
                new(q4Id, "SECRET-RAW-RESPONDENT-NOTE-DO-NOT-SEND-TO-AI")
            ]));

        qn = await h.Questionnaires.BulkSaveRespondentsAsync(hotelWs.Id, qn.Id,
        [
            // Intentional duplicate of R-001
            new(null, null, null, [new(q1Id, "Yes"), new(q2Id, "5"), new(q3Id, "4.5"), new(q4Id, "SECRET-RAW-RESPONDENT-NOTE-DO-NOT-SEND-TO-AI")]),
            // Intentional invalid numeric + missing required Q1
            new(null, null, null, [new(q1Id, ""), new(q2Id, "4"), new(q3Id, "not-a-number"), new(q4Id, "Fast lookup needed")])
        ]);

        Assert.Equal(3, qn.Respondents.Count);
        var r1 = qn.Respondents[0];
        Assert.Equal("R-001", r1.RespondentCode);
        var r1Q1 = r1.Values.First(v => v.QuestionId == q1Id);
        Assert.Equal("yes", r1Q1.RawValue);
        Assert.Equal("Yes", r1Q1.CleanedValue);
        Assert.Equal(2, qn.Validation.PotentialDuplicateRespondentCount);
        Assert.True(qn.Validation.MissingRequiredCellCount >= 1);
        Assert.True(qn.Validation.InvalidValueCellCount >= 1);

        // 13: Objective, Research Question, and Template Section mapping using stable IDs.
        qn = await h.Questionnaires.SaveQuestionMappingsAsync(hotelWs.Id, qn.Id, q2Id, new SaveQuestionMappingsRequest(
            [obj1Id], [rq1Id], resultsSecId, "Primary satisfaction metric for Objective 1"));
        Assert.Contains(qn.Questions.First(q => q.Id == q2Id).Mappings, m => m.ResearchObjectiveId == obj1Id && m.TemplateSectionId == resultsSecId);

        // 12a: Real CSV import with quoted values, multiline answer, Unicode (₵), duplicate headers, timestamp, and missing values.
        var csvPath = Path.Combine(h.FixturesDir, "agrilink-survey.csv");
        await File.WriteAllTextAsync(csvPath,
            "Timestamp,Farmer Role,Role,Price Notes,Uses Mobile Money\n" +
            "2026-12-19 09:30,Cocoa Farmer,Lead,\"Earns ₵1,500 per bag;\nNeeds faster buyer settlement\",Yes\n" +
            "2026-12-19 10:15,Maize Farmer,,\"Direct market access in Kumasi\",No\n",
            Encoding.UTF8);

        var csvPreview = await h.TabularImporter.InspectFileAsync(csvPath);
        Assert.True(csvPreview.Succeeded, csvPreview.ErrorMessage);
        Assert.Equal(2, csvPreview.TotalDataRowCount);
        Assert.True(csvPreview.Columns[0].IsMetadataOrTimestampColumn);
        Assert.Equal(QuestionnaireQuestionType.YesNo, csvPreview.Columns[4].SuggestedQuestionType);

        var csvCommit = await h.TabularImporter.CommitImportAsync(new CommitTabularImportRequest(
            hotelWs.Id, null, "AgriLink Field CSV Survey", "Imported CSV", csvPath, "CSV", csvPreview.SelectedHeaderRowIndex,
            csvPreview.Columns.Select(c => new TabularColumnMappingDto(
                c.ColumnIndex, true, c.IsMetadataOrTimestampColumn, null, c.NormalizedHeader, "Field Data",
                c.SuggestedQuestionType, false, c.DetectedDistinctOptions)).ToList()));

        Assert.True(csvCommit.Succeeded, csvCommit.ErrorMessage);
        Assert.Equal(2, csvCommit.RespondentsImported);
        var importedCsvQn = await h.Questionnaires.GetByIdAsync(hotelWs.Id, csvCommit.QuestionnaireId!.Value);
        Assert.NotNull(importedCsvQn);
        Assert.Contains(importedCsvQn!.Respondents.SelectMany(r => r.Values), v => v.RawValue is not null && v.RawValue.Contains("₵1,500") && v.RawValue.Contains('\n'));
        Assert.Single(importedCsvQn.Revisions);
        Assert.False(string.IsNullOrWhiteSpace(importedCsvQn.OriginalSourceFileHash));

        // 12b: Real Excel (.xlsx) import with multiple worksheets + macro (.xlsm) rejection.
        var xlsxPath = Path.Combine(h.FixturesDir, "hotel-guest-feedback.xlsx");
        CreateSampleXlsx(xlsxPath);

        var xlPreview = await h.TabularImporter.InspectFileAsync(xlsxPath, worksheetName: "SurveyResponses");
        Assert.True(xlPreview.Succeeded, xlPreview.ErrorMessage);
        Assert.Contains("Cover", xlPreview.AvailableWorksheets);
        Assert.Contains("SurveyResponses", xlPreview.AvailableWorksheets);
        Assert.Equal("SurveyResponses", xlPreview.SelectedWorksheetName);
        Assert.Equal(2, xlPreview.TotalDataRowCount);

        var xlCommit = await h.TabularImporter.CommitImportAsync(new CommitTabularImportRequest(
            hotelWs.Id, null, "Hotel Guest Feedback XLSX", null, xlsxPath, "SurveyResponses", xlPreview.SelectedHeaderRowIndex,
            xlPreview.Columns.Select(c => new TabularColumnMappingDto(
                c.ColumnIndex, true, c.IsMetadataOrTimestampColumn, null, c.NormalizedHeader, "Guest Survey",
                c.SuggestedQuestionType, false, c.DetectedDistinctOptions)).ToList()));
        Assert.True(xlCommit.Succeeded, xlCommit.ErrorMessage);
        Assert.Equal(2, xlCommit.RespondentsImported);

        // Macro-enabled .xlsm must be rejected cleanly.
        var xlsmPath = Path.Combine(h.FixturesDir, "unsafe.xlsm");
        await File.WriteAllTextAsync(xlsmPath, "dummy");
        var macroPreview = await h.TabularImporter.InspectFileAsync(xlsmPath);
        Assert.False(macroPreview.Succeeded);
        Assert.Contains("Macro", macroPreview.ErrorMessage!, StringComparison.OrdinalIgnoreCase);

        // 15: AI Research Context includes PII-free questionnaire metadata/mappings and NEVER raw respondent answers!
        var snapshot = await h.ContextService.BuildSnapshotAsync(new BuildResearchContextRequest(
            hotelWs.Id, "Review our usability questionnaire alignment with Objective 1",
            ResearchContextMode.GeneralResearch, ResearchRequestType.MethodologyAssistance, IncludeAcademicRetrieval: false));
        var prompt = h.PromptBuilder.BuildPrompt(snapshot.Context);
        var previewText = h.ContextService.FormatReadablePreview(snapshot);

        Assert.Contains("Hotel Staff Usability Survey", prompt.UserPrompt);
        Assert.Contains("Mapped Objectives: 1", prompt.UserPrompt);
        Assert.Contains("Responses: 3", prompt.UserPrompt);
        Assert.DoesNotContain("SECRET-RAW-RESPONDENT-NOTE-DO-NOT-SEND-TO-AI", prompt.UserPrompt);
        Assert.DoesNotContain("SECRET-RAW-RESPONDENT-NOTE-DO-NOT-SEND-TO-AI", previewText);

        // 16: Restart persistence — fresh service instance reading the same SQLite database recovers all questionnaires, mappings & revisions.
        var freshService = new QuestionnaireWorkbenchService(
            h.Scope.ContextFactory, h.CurrentUser, h.Workspaces, h.MemoryCache, h.Clock, NullLogger<QuestionnaireWorkbenchService>.Instance);
        var afterRestartList = await freshService.ListAsync(hotelWs.Id);
        Assert.Equal(3, afterRestartList.Count);
        var afterRestartDetail = await freshService.GetByIdAsync(hotelWs.Id, qn.Id);
        Assert.Equal(3, afterRestartDetail!.Respondents.Count);
        Assert.Contains(afterRestartDetail.Questions.First(q => q.Id == q2Id).Mappings, m => m.ResearchObjectiveId == obj1Id);

        // 14: Researcher & Workspace isolation — Researcher B must be denied access to Researcher A's questionnaires.
        await h.Auth.LogoutAsync();
        await h.RegisterAndSignInAsync("0549800003");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => freshService.ListAsync(hotelWs.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => freshService.GetByIdAsync(hotelWs.Id, qn.Id));
    }

    private static void CreateSampleXlsx(string path)
    {
        using var doc = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
        var wbPart = doc.AddWorkbookPart();
        wbPart.Workbook = new Workbook();
        var sheets = wbPart.Workbook.AppendChild(new Sheets());

        // Sheet 1: Cover
        var ws1Part = wbPart.AddNewPart<WorksheetPart>();
        ws1Part.Worksheet = new Worksheet(new SheetData(
            new Row(MakeCell("A1", "Hotel Guest Survey Metadata"))));
        sheets.Append(new Sheet { Id = wbPart.GetIdOfPart(ws1Part), SheetId = 1, Name = "Cover" });

        // Sheet 2: SurveyResponses
        var ws2Part = wbPart.AddNewPart<WorksheetPart>();
        ws2Part.Worksheet = new Worksheet(new SheetData(
            new Row(MakeCell("A1", "Timestamp"), MakeCell("B1", "Room Cleanliness Rating"), MakeCell("C1", "Would Recommend")),
            new Row(MakeCell("A2", "2026-12-19 11:00"), MakeCell("B2", "5"), MakeCell("C2", "Yes")),
            new Row(MakeCell("A3", "2026-12-19 12:30"), MakeCell("B3", "4"), MakeCell("C3", "Yes"))));
        sheets.Append(new Sheet { Id = wbPart.GetIdOfPart(ws2Part), SheetId = 2, Name = "SurveyResponses" });

        wbPart.Workbook.Save();
    }

    private static Cell MakeCell(string reference, string text) =>
        new()
        {
            CellReference = reference,
            DataType = CellValues.InlineString,
            InlineString = new InlineString(new Text(text))
        };

    private static void CreateMinimalTextPdf(string path, string[] lines)
    {
        var sb = new StringBuilder();
        sb.Append("BT\n/F1 11 Tf\n");
        var y = 760;
        foreach (var line in lines)
        {
            var escaped = line.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
            sb.Append($"1 0 0 1 50 {y} Tm ({escaped}) Tj\n");
            y -= 20;
        }
        sb.Append("ET\n");
        var content = sb.ToString();
        var contentBytes = Encoding.ASCII.GetBytes(content);

        using var ms = new MemoryStream();
        using var sw = new StreamWriter(ms, Encoding.ASCII, leaveOpen: true);
        var offsets = new List<long>();

        sw.Write("%PDF-1.4\n");
        sw.Flush();

        void WriteObj(int num, string body)
        {
            offsets.Add(ms.Position);
            sw.Write($"{num} 0 obj\n{body}\nendobj\n");
            sw.Flush();
        }

        WriteObj(1, "<< /Type /Catalog /Pages 2 0 R >>");
        WriteObj(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        WriteObj(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>");
        WriteObj(4, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        WriteObj(5, $"<< /Length {contentBytes.Length} >>\nstream\n{content}endstream");

        var xrefPos = ms.Position;
        sw.Write($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var off in offsets) sw.Write($"{off:D10} 00000 n \n");
        sw.Write($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");
        sw.Flush();

        File.WriteAllBytes(path, ms.ToArray());
    }
}
