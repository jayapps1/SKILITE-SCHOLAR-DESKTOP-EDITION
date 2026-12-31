using System.Collections.Concurrent;
using System.IO;
using System.Text;
using Microsoft.EntityFrameworkCore;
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

namespace SkiliteScholar.Tests.Templates;

/// <summary>
/// Proves that the Dynamic Template Engine is genuinely institution-independent, configuration-driven,
/// and never tailored to a single university or five-chapter layout by importing and switching across
/// three structurally different institutional templates (4-chapter Harvard proposal, 6-chapter IEEE
/// dissertation, and 3-part Vancouver technical specification) while preserving Research Starter data
/// and written manuscript prose via safe section mapping.
/// </summary>
public sealed class InstitutionIndependentDynamicTemplateTests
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

    private static string BuildPdf(string path, params string[][] pages)
    {
        var sb = new StringBuilder();
        var offsets = new List<int> { 0 };
        sb.Append("%PDF-1.4\n");

        int AddObj(int id, string body)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(sb.ToString()));
            sb.Append($"{id} 0 obj\n{body}\nendobj\n");
            return id;
        }

        AddObj(1, "<< /Type /Catalog /Pages 2 0 R >>");
        var pageObjIds = Enumerable.Range(0, pages.Length).Select(p => 4 + p * 2).ToList();
        AddObj(2, $"<< /Type /Pages /Kids [{string.Join(' ', pageObjIds.Select(id => $"{id} 0 R"))}] /Count {pages.Length} >>");
        AddObj(3, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold >>");

        for (var p = 0; p < pages.Length; p++)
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
                y -= 22;
            }
            stream.Append("ET\n");
            var streamStr = stream.ToString();
            AddObj(pageId, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 3 0 R >> >> /Contents {contentId} 0 R >>");
            AddObj(contentId, $"<< /Length {Encoding.ASCII.GetByteCount(streamStr)} >>\nstream\n{streamStr}endstream");
        }

        var xrefPos = Encoding.ASCII.GetByteCount(sb.ToString());
        sb.Append($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        for (var i = 1; i < offsets.Count; i++) sb.Append($"{offsets[i]:D10} 00000 n \n");
        sb.Append($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes(sb.ToString()));
        return path;
    }

    [Fact]
    public void ProductionTemplateEngine_ContainsZeroTtuHardcoding()
    {
        var solutionRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var dirs = new[] { "SkiliteScholar.Domain", "SkiliteScholar.Application", "SkiliteScholar.Infrastructure" };
        foreach (var dir in dirs)
        {
            var fullDir = Path.Combine(solutionRoot, dir);
            foreach (var file in Directory.EnumerateFiles(fullDir, "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") ||
                    file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")) continue;

                var content = File.ReadAllText(file);
                Assert.DoesNotContain("Takoradi Technical University", content, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public async Task ThreeStructurallyDifferentInstitutionalTemplates_ImportDynamically_AdaptAiContext_AndPreserveResearchAndManuscriptOnSwitch()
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
        var docService = new ResearchDocumentService(
            scope.ContextFactory, currentUser, new FeatureAccessPolicy(currentUser), templates, storage, clock, NullLogger<ResearchDocumentService>.Instance);

        var check = await auth.CheckPhoneForRegistrationAsync("GH", "0207771234");
        var pending = enrollment.StartRegistrationEnrollment(check.NormalizedPhoneNumber!, check.CountryIsoCode, check.CountryDialCode);
        var secret = totp.FromBase32(pending.ManualSetupKey);
        enrollment.VerifyEnrollmentCode(pending.EnrollmentId, totp.ComputeCode(secret, DateTime.UtcNow));
        Assert.True((await auth.CompleteRegistrationAsync(pending.EnrollmentId, false)).Succeeded);

        var ws = await workspaces.CreateAsync(new CreateWorkspaceRequest(
            "Adaptive Energy Grid Telemetry", "Smart grid telemetry software platform", ResearchMode.Hybrid, ResearchDocumentType.ResearchProposal));

        // Seed reusable Research Starter data (independent of any institution template!)
        var draft = await starters.CreateOrGetDraftAsync(ws.Id);
        await starters.SaveDraftAsync(ws.Id, new SaveResearchStarterRequest(
            ws.Title, ws.ShortDescription, "Telemetry Platform", "Grid operators", "Edge-to-cloud telemetry broker",
            "Legacy substations lose outage telemetry during cellular drops.", null, null, null, null, null,
            "To design an offline-resilient energy telemetry broker.", "Substation telemetry ingestion", null, null, null,
            4, draft.ConcurrencyVersion, WritingPreferencesDto.Default,
            [new(Guid.NewGuid(), "Design store-and-forward MQTT telemetry queueing.", "Design", 0)], [], [],
            new ResearchStarterExtendedProfileDto(TechnologyStack: "C#, MQTT, SQLite", ImplementationStatus: ProjectImplementationStatus.Proposed)));

        // ===== INSTITUTION 1: 4-Chapter Harvard Proposal (Roman Numerals + Lettered Subsections) =====
        var uccPdf = BuildPdf(Path.Combine(scope.RootDirectory, "Inst1_Harvard_Proposal.pdf"),
            ["UNIVERSITY OF CAPE COAST", "SCHOOL OF PHYSICAL SCIENCES", "POSTGRADUATE PROPOSAL TEMPLATE", "All references must follow Harvard (Cite Them Right) referencing style.", "Abstract"],
            ["CHAPTER I", "INTRODUCTION", "a. Problem Statement", "b. Research Objectives", "CHAPTER II", "PRELIMINARY LITERATURE", "CHAPTER III", "PROPOSED METHODOLOGY", "CHAPTER IV", "WORK PLAN AND BUDGET", "References"]);
        var prev1 = await pdfImporter.InspectPdfAsync(uccPdf);
        Assert.True(prev1.Succeeded);
        Assert.Equal(CitationStyleOption.Harvard, prev1.ExtractedFormatting.CitationStyle);
        Assert.Equal(4, prev1.DetectedHeadings.Count(h => h.Title.StartsWith("CHAPTER ", StringComparison.OrdinalIgnoreCase)));
        Assert.DoesNotContain(prev1.DetectedHeadings, h => h.Title.Contains("UNIVERSITY OF CAPE COAST", StringComparison.OrdinalIgnoreCase));

        var tpl1 = await templates.SaveImportedTemplateAsync(ws.Id, new CommitDocxImportRequest(
            uccPdf, "Inst 1 — 4-Chapter Harvard Proposal", null, true, prev1.ExtractedFormatting, prev1.DetectedHeadings, prev1.Warnings, TemplateOrigin.ImportedPdf));

        // Write prose in Problem Statement AND in Work Plan (which won't exist in Institution 2!)
        var doc1 = await docService.GetOrInitializeForWorkspaceAsync(ws.Id);
        var prob1 = doc1.Sections.First(s => s.Title.Contains("Problem", StringComparison.OrdinalIgnoreCase));
        var budget1 = doc1.Sections.First(s => s.Title.Contains("WORK PLAN", StringComparison.OrdinalIgnoreCase));
        var prob1Detail = await docService.GetSectionAsync(ws.Id, prob1.Id);
        var budget1Detail = await docService.GetSectionAsync(ws.Id, budget1.Id);

        const string savedProblemProse = "Substation outages frequently go unreported for hours due to intermittent cellular links.";
        const string savedBudgetProse = "Estimated hardware testbed budget is GHS 4,200 across three phases.";
        await docService.SaveSectionContentAsync(new SaveSectionContentRequest(
            ws.Id, prob1.Id, new StructuredSectionContent(1, [new StructuredBlock("paragraph", "left", 0, 6, 1.5, [new StructuredInlineRun(savedProblemProse)])]),
            savedProblemProse, prob1Detail!.ConcurrencyVersion, SectionCompletionStatus.InProgress));
        await docService.SaveSectionContentAsync(new SaveSectionContentRequest(
            ws.Id, budget1.Id, new StructuredSectionContent(1, [new StructuredBlock("paragraph", "left", 0, 6, 1.5, [new StructuredInlineRun(savedBudgetProse)])]),
            savedBudgetProse, budget1Detail!.ConcurrencyVersion, SectionCompletionStatus.InProgress));

        // ===== INSTITUTION 2: 6-Chapter IEEE Dissertation (Numeric Chapters + 3-Level Nested Subsections) =====
        var knustPdf = BuildPdf(Path.Combine(scope.RootDirectory, "Inst2_IEEE_Dissertation.pdf"),
            ["KWAME NKRUMAH UNIVERSITY OF SCIENCE AND TECHNOLOGY", "DEPARTMENT OF COMPUTER ENGINEERING", "Use IEEE citation style for all references.", "Abstract"],
            ["CHAPTER 1", "INTRODUCTION", "1.1 Problem Statement", "CHAPTER 2", "LITERATURE REVIEW", "CHAPTER 3", "SYSTEM DESIGN", "3.1 Architecture", "3.1.1 Edge Queueing Protocol"],
            ["CHAPTER 4", "IMPLEMENTATION", "CHAPTER 5", "EMPIRICAL EVALUATION", "CHAPTER 6", "CONCLUSIONS AND FUTURE WORK", "References"]);
        var prev2 = await pdfImporter.InspectPdfAsync(knustPdf);
        Assert.True(prev2.Succeeded);
        Assert.Equal(CitationStyleOption.IEEE, prev2.ExtractedFormatting.CitationStyle);
        Assert.Equal(6, prev2.DetectedHeadings.Count(h => h.Title.StartsWith("CHAPTER ", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains(prev2.DetectedHeadings, h => h.Title == "Edge Queueing Protocol" && h.PreviewNumber == "3.1.1" && h.Level == 2);

        var tpl2 = await templates.SaveImportedTemplateAsync(ws.Id, new CommitDocxImportRequest(
            knustPdf, "Inst 2 — 6-Chapter IEEE Dissertation", null, true, prev2.ExtractedFormatting, prev2.DetectedHeadings, prev2.Warnings, TemplateOrigin.ImportedPdf));

        // Safe template switch: without confirmation, refuses to archive unmapped Work Plan prose!
        await Assert.ThrowsAsync<InvalidOperationException>(() => docService.SyncWithActiveTemplateAsync(ws.Id, confirmArchiveRemovedSections: false));

        // With explicit confirmation: remaps Problem Statement prose IN-PLACE to Template 2's 1.1 Problem Statement AND preserves Work Plan as archived (never deleted)!
        var doc2 = await docService.SyncWithActiveTemplateAsync(ws.Id, confirmArchiveRemovedSections: true);
        var mappedProb = doc2.Sections.First(s => s.Title.Contains("Problem", StringComparison.OrdinalIgnoreCase));
        var mappedProbDetail = await docService.GetSectionAsync(ws.Id, mappedProb.Id);
        Assert.Contains(savedProblemProse, mappedProbDetail!.PlainTextSnapshot);
        Assert.Equal(tpl2.Id, doc2.ActiveTemplateId);

        await using (var checkDb = await scope.ContextFactory.CreateDbContextAsync())
        {
            var archivedBudget = await checkDb.ResearchDocumentSections.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == budget1.Id);
            Assert.NotNull(archivedBudget);
            Assert.True(archivedBudget!.IsArchivedByTemplateSync);
            Assert.Contains(savedBudgetProse, archivedBudget.PlainTextSnapshot);
        }

        // ===== INSTITUTION 3: 3-Part Vancouver Technical Specification (PART 1..3, Non-Chapter Structure) =====
        var ashesiPdf = BuildPdf(Path.Combine(scope.RootDirectory, "Inst3_Vancouver_Capstone.pdf"),
            ["ASHESI UNIVERSITY", "COMPUTER SCIENCE DEPARTMENT", "Follow Vancouver referencing format.", "Abstract"],
            ["PART 1", "SPECIFICATION AND PROBLEM STATEMENT", "1.1 Problem Statement", "PART 2", "ENGINEERING DESIGN AND VERIFICATION", "2.1 Architecture", "PART 3", "DEPLOYMENT AND REFLECTION", "3.1 Recommendations", "References"]);
        var prev3 = await pdfImporter.InspectPdfAsync(ashesiPdf);
        Assert.True(prev3.Succeeded);
        Assert.Equal(CitationStyleOption.Vancouver, prev3.ExtractedFormatting.CitationStyle);
        Assert.Equal(3, prev3.DetectedHeadings.Count(h => h.Title.StartsWith("PART ", StringComparison.OrdinalIgnoreCase)));

        var tpl3 = await templates.SaveImportedTemplateAsync(ws.Id, new CommitDocxImportRequest(
            ashesiPdf, "Inst 3 — 3-Part Vancouver Technical Spec", null, true, prev3.ExtractedFormatting, prev3.DetectedHeadings, prev3.Warnings, TemplateOrigin.ImportedPdf));

        var doc3 = await docService.SyncWithActiveTemplateAsync(ws.Id, confirmArchiveRemovedSections: true);
        var prob3 = doc3.Sections.First(s => s.Title.Contains("Problem", StringComparison.OrdinalIgnoreCase) && s.ParentSectionId.HasValue);
        var prob3Detail = await docService.GetSectionAsync(ws.Id, prob3.Id);
        Assert.Contains(savedProblemProse, prob3Detail!.PlainTextSnapshot);

        // AI Context dynamically reflects Template 3 AND preserved reusable Research Starter data!
        var ctx3 = await contextEngine.BuildContextAsync(new BuildResearchContextRequest(
            ws.Id, "Draft problem statement", ResearchContextMode.SectionAssistance, ResearchRequestType.SectionDrafting,
            SelectedSectionId: prob3.TemplateSectionId));
        Assert.Equal("Inst 3 — 3-Part Vancouver Technical Spec", ctx3.SectionContext!.TemplateName);
        Assert.Equal("C#, MQTT, SQLite", ctx3.StarterContext!.ExtendedProfile!.TechnologyStack);
    }
}
