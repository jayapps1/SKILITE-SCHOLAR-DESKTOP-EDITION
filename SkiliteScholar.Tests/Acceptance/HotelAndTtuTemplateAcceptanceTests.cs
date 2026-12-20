using System.Collections.Concurrent;
using System.IO;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Assistant;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Templates;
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
using Xunit;

namespace SkiliteScholar.Tests.Acceptance;

/// <summary>
/// End-to-end acceptance tests using the "Hotel and Guesthouse Management System" workspace
/// and a realistic TTU Final Project Report Template PDF fixture (with institutional headers,
/// 5 chapters, numbered &amp; lettered subsections, nested bullet instructions, and APA referencing).
/// </summary>
public sealed class HotelAndTtuTemplateAcceptanceTests
{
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

    /// <summary>
    /// Generates a valid, readable multi-page PDF 1.4 document mirroring the TTU Final Project Report
    /// Template structure (university header, department, template title, APA referencing notice,
    /// 5 chapters, lettered &amp; numbered subsections, and bulleted writing instructions).
    /// </summary>
    private static string BuildTtuTemplatePdfFixture(string targetDir)
    {
        var pdfPath = Path.Combine(targetDir, "TTU Final Project Report Template.pdf");
        var pages = new List<string[]>
        {
            new[]
            {
                "TAKORADI TECHNICAL UNIVERSITY",
                "COMPUTER SCIENCE DEPARTMENT",
                "FINAL PROJECT REPORT TEMPLATE",
                "Bachelor of Technology in Computer Science",
                "Use APA 7th edition referencing style throughout the report.",
                "Cover Page",
                "Abstract",
                "Table of Contents"
            },
            new[]
            {
                "CHAPTER ONE",
                "INTRODUCTION",
                "1.1 Background of the Study",
                "Briefly describe the domain and operational motivation.",
                "1.2 Problem Statement",
                "1.3 Aim and Objectives",
                "a. General Objective",
                "b. Specific Objectives",
                "1.4 Research Questions",
                "1.5 Scope and Limitations",
                "CHAPTER TWO",
                "LITERATURE REVIEW",
                "2.1 Review of Existing Systems",
                "2.2 Identified Research Gap"
            },
            new[]
            {
                "CHAPTER THREE",
                "METHODOLOGY AND SYSTEM DESIGN",
                "3.1 Research Methodology",
                "3.2 System Architecture",
                "3.2.1 Functional Requirements",
                "3.2.2 Non-Functional Requirements",
                "CHAPTER FOUR",
                "IMPLEMENTATION AND TESTING",
                "4.1 System Implementation",
                "4.2 Testing and Evaluation",
                "CHAPTER FIVE",
                "CONCLUSION AND RECOMMENDATIONS",
                "5.1 Summary of Findings",
                "5.2 Recommendations",
                "References",
                "Appendix A"
            }
        };

        var sb = new StringBuilder();
        var offsets = new List<int> { 0 };
        sb.Append("%PDF-1.4\n");

        int AddObj(int id, string body)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(sb.ToString()));
            sb.Append($"{id} 0 obj\n{body}\nendobj\n");
            return id;
        }

        // 1: Catalog, 2: Pages, 3: Font, then per-page content + page objects
        AddObj(1, "<< /Type /Catalog /Pages 2 0 R >>");
        var pageObjIds = new List<int>();
        for (var p = 0; p < pages.Count; p++) pageObjIds.Add(4 + p * 2);
        AddObj(2, $"<< /Type /Pages /Kids [{string.Join(' ', pageObjIds.Select(id => $"{id} 0 R"))}] /Count {pages.Count} >>");
        AddObj(3, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>");

        for (var p = 0; p < pages.Count; p++)
        {
            var pageId = 4 + p * 2;
            var contentId = 5 + p * 2;
            var stream = new StringBuilder();
            stream.Append("BT\n/F1 12 Tf\n");
            var y = 760;
            foreach (var line in pages[p])
            {
                var esc = line.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
                stream.Append($"1 0 0 1 60 {y} Tm ({esc}) Tj\n");
                y -= 24;
            }
            stream.Append("ET\n");
            var streamStr = stream.ToString();

            AddObj(pageId, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 3 0 R >> >> /Contents {contentId} 0 R >>");
            AddObj(contentId, $"<< /Length {Encoding.ASCII.GetByteCount(streamStr)} >>\nstream\n{streamStr}endstream");
        }

        var xrefPos = Encoding.ASCII.GetByteCount(sb.ToString());
        sb.Append($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        for (var i = 1; i < offsets.Count; i++)
        {
            sb.Append($"{offsets[i]:D10} 00000 n \n");
        }
        sb.Append($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");

        File.WriteAllBytes(pdfPath, Encoding.ASCII.GetBytes(sb.ToString()));
        return pdfPath;
    }

    [Fact]
    public async Task HotelAndGuesthouseManagementSystem_EndToEndAcceptance_Creation_TtuPdfImport_StarterPersistence_Hierarchy_AndAiContext()
    {
        using var scope = new IsolatedStorageScope();
        var clock = TimeProvider.System;
        var currentUser = new CurrentUserContext();
        var wsContext = new WorkspaceContext();
        var credStore = new InMemoryCredentialStore();

        new ApplicationDirectoryInitializer(scope.Paths, NullLogger<ApplicationDirectoryInitializer>.Instance).EnsureDirectories();
        await new DatabaseInitializer(scope.Paths, scope.ContextFactory, clock, NullLogger<DatabaseInitializer>.Instance).InitializeAsync();

        var settings = new SettingsService(scope.ContextFactory, clock, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        var memCache = new MemoryCacheService(settings, NullLogger<MemoryCacheService>.Instance);
        var diskCache = new DiskCacheService(scope.Paths, settings, clock, NullLogger<DiskCacheService>.Instance);
        var totp = new TotpService();
        var enrollment = new TotpEnrollmentService(totp, clock);
        var sessions = new SessionService(scope.ContextFactory, credStore, scope.Paths, currentUser, clock);
        var audit = new AuthenticationAuditService(scope.ContextFactory, currentUser, clock, NullLogger<AuthenticationAuditService>.Instance);
        var rPrefs = new ResearcherPreferencesService(scope.ContextFactory, currentUser, clock);
        var storage = new WorkspaceStorageService(scope.Paths, NullLogger<WorkspaceStorageService>.Instance);

        var auth = new AuthenticationService(
            scope.ContextFactory, new PhoneNumberNormalizer(), totp, enrollment, new RecoveryCodeService(),
            credStore, sessions, audit, currentUser, wsContext, rPrefs, memCache, diskCache, scope.Paths, clock);
        var profiles = new UserProfileService(scope.ContextFactory, currentUser, scope.Paths, clock, memCache);
        var workspaces = new WorkspaceService(
            scope.ContextFactory, currentUser, wsContext, storage, auth, memCache, diskCache, clock, NullLogger<WorkspaceService>.Instance);
        var starters = new ResearchStarterService(scope.ContextFactory, currentUser, workspaces, memCache, clock, NullLogger<ResearchStarterService>.Instance);
        var starterCtx = new ResearchStarterContextService(starters, profiles, currentUser, memCache, clock);
        var templates = new ResearchTemplateService(scope.ContextFactory, currentUser, workspaces, storage, memCache, clock, NullLogger<ResearchTemplateService>.Instance);
        var tplCtx = new ResearchTemplateContextService(templates, starters, currentUser, memCache, clock);
        var extractor = new DocumentTextExtractor(NullLogger<DocumentTextExtractor>.Instance);
        var pdfImporter = new PdfTemplateImporter(extractor, NullLogger<PdfTemplateImporter>.Instance);
        var sources = new AcademicSourceService(scope.ContextFactory, currentUser, workspaces, storage, extractor, new ReferenceMetadataParser(), memCache, clock, NullLogger<AcademicSourceService>.Instance);
        var aiCreds = new AiCredentialService(currentUser, credStore);
        var aiConfig = new AiProviderConfigurationService(scope.ContextFactory, currentUser, aiCreds, memCache, clock, NullLogger<AiProviderConfigurationService>.Instance);
        var catalog = new AiModelCatalogService([], aiConfig, aiCreds, currentUser, memCache, NullLogger<AiModelCatalogService>.Instance);
        var usage = new AiUsageAndPolicyService(scope.ContextFactory, currentUser, workspaces, clock);
        var aiExec = new AiExecutionService([], aiConfig, catalog, aiCreds, usage, usage, currentUser, clock, NullLogger<AiExecutionService>.Instance);
        var retrieval = new SemanticRetrievalService(scope.ContextFactory, currentUser, workspaces, storage, aiConfig, aiExec, memCache);
        var contextEngine = new ResearchContextEngine(
            scope.ContextFactory, currentUser, workspaces, starterCtx, tplCtx, retrieval, sources, aiConfig, new ContextBudgetService(), clock);
        var promptBuilder = new ResearchPromptBuilder(new ContextBudgetService());
        var docService = new ResearchDocumentService(
            scope.ContextFactory, currentUser, new FeatureAccessPolicy(currentUser), templates, storage, clock, NullLogger<ResearchDocumentService>.Instance);

        // Register local researcher
        var check = await auth.CheckPhoneForRegistrationAsync("GH", "0209876543");
        var pending = enrollment.StartRegistrationEnrollment(check.NormalizedPhoneNumber!, check.CountryIsoCode, check.CountryDialCode);
        var secret = totp.FromBase32(pending.ManualSetupKey);
        enrollment.VerifyEnrollmentCode(pending.EnrollmentId, totp.ComputeCode(secret, DateTime.UtcNow));
        Assert.True((await auth.CompleteRegistrationAsync(pending.EnrollmentId, false)).Succeeded);

        // 1. Workspace created WITHOUT selecting a template upfront
        var ws = await workspaces.CreateAsync(new CreateWorkspaceRequest(
            "Hotel and Guesthouse Management System",
            "Offline-capable reservation, room inventory, and billing platform for small hospitality businesses in Takoradi.",
            ResearchMode.Hybrid,
            ResearchDocumentType.FinalYearProjectReport));
        Assert.Null(await templates.GetActiveForWorkspaceAsync(ws.Id));

        // 2. Import TTU Final Project Report Template PDF after workspace creation
        var ttuPdf = BuildTtuTemplatePdfFixture(scope.RootDirectory);
        var preview = await pdfImporter.InspectPdfAsync(ttuPdf);
        Assert.True(preview.Succeeded, preview.ErrorMessage);
        Assert.Equal(CitationStyleOption.APA, preview.ExtractedFormatting.CitationStyle);

        // 3. University name, department, and report template title MUST NOT become chapters
        Assert.DoesNotContain(preview.DetectedHeadings, h => h.Title.Contains("TAKORADI TECHNICAL UNIVERSITY", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(preview.DetectedHeadings, h => h.Title.Contains("COMPUTER SCIENCE DEPARTMENT", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(preview.DetectedHeadings, h => h.Title.Contains("FINAL PROJECT REPORT TEMPLATE", StringComparison.OrdinalIgnoreCase));

        // 4. All 5 chapters and their numbered/lettered subsections appear in hierarchy
        var chapters = preview.DetectedHeadings.Where(h => h.Title.StartsWith("CHAPTER ", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Equal(5, chapters.Count);
        Assert.Contains(preview.DetectedHeadings, h => h.Title.Contains("1.1 Background", StringComparison.OrdinalIgnoreCase) && h.Level == 1);
        Assert.Contains(preview.DetectedHeadings, h => h.Title.Contains("a. General Objective", StringComparison.OrdinalIgnoreCase) && h.Level >= 1);
        Assert.Contains(preview.DetectedHeadings, h => h.Title.Contains("3.2.1 Functional Requirements", StringComparison.OrdinalIgnoreCase) && h.Level == 2);

        // Commit & activate the reviewed TTU template
        var committed = await templates.SaveImportedTemplateAsync(ws.Id, new CommitDocxImportRequest(
            ttuPdf, "TTU Final Project Report Template", "Imported TTU institutional template",
            ActivateImmediately: true, preview.ExtractedFormatting, preview.DetectedHeadings, preview.Warnings,
            Origin: TemplateOrigin.ImportedPdf));
        Assert.Equal(TemplateStatus.Active, committed.Status);

        // 5. Initialize manuscript document from TTU template & edit a subsection independently
        var doc = await docService.GetOrInitializeForWorkspaceAsync(ws.Id);
        var bgSection = doc.Sections.First(s => s.Title.Contains("Background", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(bgSection.ParentSectionId); // Nested under Chapter One!
        var bgDetail = await docService.GetSectionAsync(ws.Id, bgSection.Id);
        Assert.NotNull(bgDetail);
        await docService.SaveSectionContentAsync(new SaveSectionContentRequest(
            ws.Id,
            bgSection.Id,
            new StructuredSectionContent(1, [new StructuredBlock("paragraph", "left", 0, 6, 1.5, [new StructuredInlineRun("Small guesthouses in Takoradi rely on paper ledgers for room bookings.")])]),
            "Small guesthouses in Takoradi rely on paper ledgers for room bookings.",
            bgDetail!.ConcurrencyVersion,
            SectionCompletionStatus.InProgress));

        // 6. Expanded Research Starter + workspace & subsection custom fields persist across reload
        var draft = await starters.CreateOrGetDraftAsync(ws.Id);
        var objId = Guid.NewGuid();
        var customWsFieldId = Guid.NewGuid();
        var customSubFieldId = Guid.NewGuid();
        await starters.SaveDraftAsync(ws.Id, new SaveResearchStarterRequest(
            ws.Title, ws.ShortDescription, "Desktop/Web Hospitality Platform", "Hotel receptionists and managers",
            "Integrated booking, check-in, housekeeping, and billing software.",
            "Manual paper booking registers cause double-bookings and billing errors.",
            null, null, null, null, "Improves operational accuracy for local hospitality SMEs.",
            "To design and evaluate a Hotel and Guesthouse Management System for Takoradi hospitality SMEs.",
            "Covers reservation, room status, and invoicing modules.", "Excludes third-party OTA channel sync.", null,
            "Reduced booking conflicts and faster check-in.", 4, draft.ConcurrencyVersion, WritingPreferencesDto.Default,
            [new(objId, "Design a relational database schema for bookings, rooms, and invoices.", "Design", 0)],
            [new(Guid.NewGuid(), "How does a unified booking engine reduce double-booking errors?", 0, [objId])],
            [
                new(customWsFieldId, "Target Region", "Geographic deployment region", CustomFieldType.SingleLineText, "Takoradi, Western Region", null, false, 0, true, CustomFieldStatus.Active, [], null),
                new(customSubFieldId, "Hospitality Case Study Count", "Subsection-specific metric", CustomFieldType.Integer, "12", null, false, 1, true, CustomFieldStatus.Active, [], bgSection.TemplateSectionId)
            ],
            new ResearchStarterExtendedProfileDto(
                BackgroundOfStudy: "Hospitality SMEs in Takoradi increasingly require affordable local booking software.",
                Delimitations: "Limited to independent guesthouses under 40 rooms.",
                StudyArea: "Sekondi-Takoradi Metropolis",
                TargetPopulation: "Guesthouse owners and front-desk staff",
                ResearchMethodology: "Design Science Research",
                DataCollectionMethods: "Structured interviews and observation checklists",
                SoftwareDevelopmentMethodology: "Iterative Agile (Scrum)",
                TechnologyStack: "C#, .NET 10, WPF, SQLite, ASP.NET Core",
                SystemArchitecture: "Clean Architecture local-first desktop client",
                FunctionalRequirementsSummary: "Room search, reservation, check-in/out, billing receipt generation",
                NonFunctionalRequirementsSummary: "Offline reliability, sub-second room lookup, role-based access",
                ImplementationStatus: ProjectImplementationStatus.InProgress,
                ImplementationEvaluationNotes: "Database schema and booking UI prototype built; user acceptance testing pending.",
                ProjectInstitution: "Takoradi Technical University",
                ProjectDepartment: "Computer Science Department",
                ProjectProgramme: "BTech Computer Science",
                ProjectAcademicLevel: "Undergraduate",
                PreferredCitationStyle: "APA 7th")));

        // Simulate restart with fresh service instance
        var restartedStarters = new ResearchStarterService(scope.ContextFactory, currentUser, workspaces, memCache, clock, NullLogger<ResearchStarterService>.Instance);
        var reloaded = await restartedStarters.GetForWorkspaceAsync(ws.Id);
        Assert.NotNull(reloaded);
        Assert.Equal("Sekondi-Takoradi Metropolis", reloaded!.ExtendedProfile!.StudyArea);
        Assert.Equal(ProjectImplementationStatus.InProgress, reloaded.ExtendedProfile.ImplementationStatus);
        Assert.Equal(2, reloaded.CustomFields.Count);
        Assert.Contains(reloaded.CustomFields, f => f.Id == customSubFieldId && f.TargetTemplateSectionId == bgSection.TemplateSectionId && f.SerializedValue == "12");

        // 7. AI drafting context receives Research Starter, subsection custom field, AND InProgress truthfulness guard
        var assembled = await contextEngine.BuildContextAsync(new BuildResearchContextRequest(
            ws.Id, "Draft the Background of the Study section", ResearchContextMode.SectionAssistance,
            ResearchRequestType.SectionDrafting, SelectedSectionId: bgSection.TemplateSectionId));
        var prompt = promptBuilder.BuildPrompt(assembled);

        Assert.Contains("Hotel and Guesthouse Management System", prompt.UserPrompt);
        Assert.Contains("Sekondi-Takoradi Metropolis", prompt.UserPrompt);
        Assert.Contains("Hospitality Case Study Count: 12", prompt.UserPrompt);
        Assert.Contains("TRUTHFULNESS GUARD: Project implementation/evaluation is NOT yet completed", prompt.UserPrompt);
    }
}
