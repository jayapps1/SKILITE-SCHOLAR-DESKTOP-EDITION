using System.Collections.Concurrent;
using System.IO.Compression;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.ResearchStarter;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Infrastructure.Templates;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Templates;

public sealed class ResearchTemplateTests
{
    private sealed class ControllableClock(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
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

    private sealed class TemplateHarness : IDisposable
    {
        public IsolatedStorageScope Scope { get; } = new();
        public ControllableClock Clock { get; } = new(new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero));
        public InMemoryCredentialStore CredStore { get; } = new();
        public TotpService Totp { get; } = new();
        public TotpEnrollmentService Enrollment { get; }
        public CurrentUserContext CurrentUser { get; } = new();
        public WorkspaceContext WorkspaceContext { get; } = new();
        public SettingsService Settings { get; }
        public MemoryCacheService MemoryCache { get; }
        public DiskCacheService DiskCache { get; }
        public AuthenticationService Auth { get; }
        public AccountLockService LockService { get; }
        public WorkspaceService Workspaces { get; }
        public ResearchStarterService Starters { get; }
        public ResearchStarterContextService StarterContexts { get; }
        public DocxTemplateImporter Importer { get; }
        public ResearchTemplateService Templates { get; }
        public ResearchTemplateContextService TemplateContexts { get; }
        public string TempFixturesDir { get; }

        public TemplateHarness()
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

            LockService = new AccountLockService(CurrentUser, Auth, audit, Clock);

            var profiles = new UserProfileService(
                Scope.ContextFactory, CurrentUser, Scope.Paths, Clock, MemoryCache);

            Workspaces = new WorkspaceService(
                Scope.ContextFactory, CurrentUser, WorkspaceContext, wsStorage, Auth, MemoryCache, DiskCache, Clock,
                NullLogger<WorkspaceService>.Instance);

            Starters = new ResearchStarterService(
                Scope.ContextFactory, CurrentUser, Workspaces, MemoryCache, Clock,
                NullLogger<ResearchStarterService>.Instance);

            StarterContexts = new ResearchStarterContextService(
                Starters, profiles, CurrentUser, MemoryCache, Clock);

            Importer = new DocxTemplateImporter(NullLogger<DocxTemplateImporter>.Instance);

            Templates = new ResearchTemplateService(
                Scope.ContextFactory, CurrentUser, Workspaces, wsStorage, MemoryCache, Clock,
                NullLogger<ResearchTemplateService>.Instance);

            TemplateContexts = new ResearchTemplateContextService(
                Templates, Starters, CurrentUser, MemoryCache, Clock);

            TempFixturesDir = Path.Combine(Scope.RootDirectory, "Fixtures");
            Directory.CreateDirectory(TempFixturesDir);
        }

        public async Task<(Guid ResearcherId, byte[] Secret)> RegisterAndSignInAsync(string localPhone)
        {
            var check = await Auth.CheckPhoneForRegistrationAsync("GH", localPhone);
            var pending = Enrollment.StartRegistrationEnrollment(check.NormalizedPhoneNumber!, check.CountryIsoCode, check.CountryDialCode);
            var secret = Totp.FromBase32(pending.ManualSetupKey);
            Enrollment.VerifyEnrollmentCode(pending.EnrollmentId, Totp.ComputeCode(secret, Clock.GetUtcNow().UtcDateTime));
            var completed = await Auth.CompleteRegistrationAsync(pending.EnrollmentId, false);
            return (completed.ResearcherId!.Value, secret);
        }

        public async Task SignInExistingAsync(string localPhone, byte[] secret)
        {
            Clock.Advance(TimeSpan.FromSeconds(35));
            var code = Totp.ComputeCode(secret, Clock.GetUtcNow().UtcDateTime);
            var login = await Auth.LoginAsync("GH", localPhone, code, rememberDevice: false);
            Assert.True(login.Succeeded);
        }

        public void Dispose()
        {
            MemoryCache.Dispose();
            Settings.Dispose();
            Scope.Dispose();
        }
    }

    private static string CreateSyntheticStandardDocx(string directory)
    {
        var path = Path.Combine(directory, "InstitutionalTemplate.docx");
        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        main.Document = new Document(new Body());

        var stylesPart = main.AddNewPart<StyleDefinitionsPart>();
        stylesPart.Styles = new Styles(
            new Style(
                new StyleName { Val = "Heading 1" },
                new StyleParagraphProperties(new OutlineLevel { Val = 0 }))
            { Type = StyleValues.Paragraph, StyleId = "Heading1" },
            new Style(
                new StyleName { Val = "Heading 2" },
                new StyleParagraphProperties(new OutlineLevel { Val = 1 }))
            { Type = StyleValues.Paragraph, StyleId = "Heading2" },
            new Style(
                new StyleName { Val = "Heading 3" },
                new StyleParagraphProperties(new OutlineLevel { Val = 2 }))
            { Type = StyleValues.Paragraph, StyleId = "Heading3" },
            new Style(
                new StyleName { Val = "toc 1" })
            { Type = StyleValues.Paragraph, StyleId = "TOC1" },
            new Style(
                new StyleName { Val = "Normal" },
                new StyleRunProperties(new RunFonts { Ascii = "Calibri" }, new FontSize { Val = "24" }))
            { Type = StyleValues.Paragraph, StyleId = "Normal", Default = true });

        var body = main.Document.Body!;
        // TOC entry — must be skipped!
        body.Append(MakeStyledParagraph("TOC1", "CHAPTER ONE INTRODUCTION ... 1"));

        // Chapter 1 + candidate institutional instruction
        body.Append(MakeStyledParagraph("Heading1", "CHAPTER ONE: INTRODUCTION"));
        body.Append(MakePlainParagraph("[Describe the project context, motivation, and software engineering relevance.]"));
        body.Append(MakeStyledParagraph("Heading2", "1.1 Background of the Study"));

        // Bold body paragraph with period — must NOT be mistaken for a heading!
        body.Append(new Paragraph(
            new Run(new RunProperties(new Bold()), new Text("This is a regular bold sentence inside a body paragraph that ends with a period and must not be detected as a heading."))));

        body.Append(MakeStyledParagraph("Heading2", "1.2 Statement of the Problem"));
        body.Append(MakeStyledParagraph("Heading1", "CHAPTER THREE: METHODOLOGY AND SYSTEM DESIGN"));
        body.Append(MakeStyledParagraph("Heading3", "3.3.1 Functional Requirements"));

        main.Document.Save();
        return path;
    }

    private static string CreateSyntheticCustomStyleDocx(string directory)
    {
        var path = Path.Combine(directory, "CustomUniversityTemplate.docx");
        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        main.Document = new Document(new Body());

        var stylesPart = main.AddNewPart<StyleDefinitionsPart>();
        stylesPart.Styles = new Styles(
            new Style(
                new StyleName { Val = "UniChapter" },
                new StyleParagraphProperties(new OutlineLevel { Val = 0 }))
            { Type = StyleValues.Paragraph, StyleId = "UniChapter" });

        var body = main.Document.Body!;
        body.Append(MakeStyledParagraph("UniChapter", "CHAPTER ONE — PROJECT OVERVIEW"));
        // Conservative bold uppercase fallback heading
        body.Append(new Paragraph(
            new Run(new RunProperties(new Bold()), new Text("LITERATURE REVIEW"))));
        body.Append(MakePlainParagraph("1.1 Research Context"));

        main.Document.Save();
        return path;
    }

    private static Paragraph MakeStyledParagraph(string styleId, string text) =>
        new(
            new ParagraphProperties(new ParagraphStyleId { Val = styleId }),
            new Run(new Text(text)));

    private static Paragraph MakePlainParagraph(string text) =>
        new(new Run(new Text(text)));

    [Fact]
    public async Task BuiltInTemplate_CreatesIndependentEditableWorkspaceCopies()
    {
        using var h = new TemplateHarness();
        await h.RegisterAndSignInAsync("0541112221");

        var ws1 = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("WS One", "Desc 1", ResearchMode.Hybrid));
        var ws2 = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("WS Two", "Desc 2", ResearchMode.Manual));

        var tpl1 = await h.Templates.CreateFromBuiltInAsync(ws1.Id, activateImmediately: true);
        var tpl2 = await h.Templates.CreateFromBuiltInAsync(ws2.Id, activateImmediately: true);

        Assert.NotEqual(tpl1.Id, tpl2.Id);
        Assert.Equal(TemplateOrigin.BuiltIn, tpl1.Origin);
        Assert.Equal(TemplateStatus.Active, tpl1.Status);
        Assert.True(tpl1.Sections.Count >= 40);
        Assert.Contains(tpl1.Sections, s => s.Classification == SectionClassification.ProblemStatement);

        // Mutate ws1's copy and confirm ws2's copy is completely unaffected
        var updatedSections = tpl1.Sections.Select((s, idx) => idx == 0 ? s with { Title = "Custom Cover Page" } : s).ToList();
        var saved1 = await h.Templates.SaveTemplateAsync(ws1.Id, tpl1.Id,
            new SaveResearchTemplateRequest("Edited WS1 Template", null, tpl1.ConcurrencyVersion, "Renamed cover", tpl1.Formatting, updatedSections));

        var reloaded2 = await h.Templates.GetByIdAsync(ws2.Id, tpl2.Id);
        Assert.Equal("Custom Cover Page", saved1.Sections[0].Title);
        Assert.Equal("Cover Page", reloaded2!.Sections[0].Title);
    }

    [Fact]
    public async Task DocxImport_ExtractsHeadingsSkipsTocAndBoldBody_AndPersistsSafeCopy()
    {
        using var h = new TemplateHarness();
        await h.RegisterAndSignInAsync("0541112222");
        var ws = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("DOCX Project", "Desc", ResearchMode.Hybrid));

        var docxPath = CreateSyntheticStandardDocx(h.TempFixturesDir);
        var preview = await h.Importer.InspectDocxAsync(docxPath);

        Assert.True(preview.Succeeded);
        Assert.Equal("Calibri", preview.ExtractedFormatting.FontFamily);
        Assert.Equal(5, preview.DetectedHeadings.Count);
        Assert.DoesNotContain(preview.DetectedHeadings, x => x.Title.Contains("... 1"));
        Assert.DoesNotContain(preview.DetectedHeadings, x => x.Title.Contains("regular bold sentence"));

        var ch1 = preview.DetectedHeadings[0];
        Assert.Equal("CHAPTER ONE: INTRODUCTION", ch1.Title);
        Assert.False(string.IsNullOrWhiteSpace(ch1.CandidateInstruction));
        // Institutional writing guidance is preserved by default into section Guidance (never into manuscript prose) and remains toggleable
        Assert.True(ch1.IncludeInstruction);

        // Opt-in to keeping the institutional instruction on ch1
        var approved = preview.DetectedHeadings
            .Select((c, i) => i == 0 ? c with { IncludeInstruction = true } : c)
            .ToList();

        var saved = await h.Templates.SaveImportedTemplateAsync(ws.Id, new CommitDocxImportRequest(
            docxPath, "University CS Template", "Reviewed import", ActivateImmediately: true,
            preview.ExtractedFormatting, approved, preview.Warnings));

        Assert.Equal(TemplateOrigin.ImportedDocx, saved.Origin);
        Assert.Equal(TemplateStatus.Active, saved.Status);
        Assert.Equal("InstitutionalTemplate.docx", saved.OriginalFileName);
        Assert.NotNull(saved.StoredFileName);
        Assert.StartsWith("tpl-", saved.StoredFileName);
        Assert.False(string.IsNullOrWhiteSpace(saved.FileContentHash));

        // Verify stored copy is inside the researcher-owned workspace Templates directory
        var storedFullPath = Path.Combine(ws.StorageDirectoryPath, "Templates", saved.StoredFileName!);
        Assert.True(File.Exists(storedFullPath));

        // Verify opted-in instruction was saved as section guidance
        Assert.Contains("project context", saved.Sections[0].Guidance.AdditionalInstructions ?? string.Empty);

        // Verify numbering does not duplicate embedded "1.1"
        var bg = saved.Sections.First(s => s.Title.Contains("Background"));
        Assert.DoesNotContain("1.1 1.1", bg.DisplayTitle);
    }

    [Fact]
    public async Task DocxImport_DetectsCustomOutlineStylesAndManualFallbackHeadings()
    {
        using var h = new TemplateHarness();
        var docxPath = CreateSyntheticCustomStyleDocx(h.TempFixturesDir);

        var preview = await h.Importer.InspectDocxAsync(docxPath);

        Assert.True(preview.Succeeded);
        Assert.Contains(preview.DetectedHeadings, x => x.Title.Contains("CHAPTER ONE"));
        Assert.Contains(preview.DetectedHeadings, x => x.Title == "LITERATURE REVIEW");
        Assert.Contains(preview.DetectedHeadings, x =>
            x.Title == "Research Context" &&
            x.OriginalExtractedText == "1.1 Research Context" &&
            !string.IsNullOrWhiteSpace(x.PreviewNumber));
    }

    [Fact]
    public async Task DocxImport_RejectsUnsupportedMalformedMacroAndEncryptedFiles()
    {
        using var h = new TemplateHarness();

        // 1. Legacy .doc
        var docFile = Path.Combine(h.TempFixturesDir, "legacy.doc");
        await File.WriteAllBytesAsync(docFile, [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]);
        var docRes = await h.Importer.InspectDocxAsync(docFile);
        Assert.False(docRes.Succeeded);
        Assert.Contains(".doc", docRes.ErrorMessage!, StringComparison.OrdinalIgnoreCase);

        // 2. Macro-enabled .docm
        var docmFile = Path.Combine(h.TempFixturesDir, "macros.docm");
        await File.WriteAllBytesAsync(docmFile, [0x50, 0x4B, 0x03, 0x04]);
        var docmRes = await h.Importer.InspectDocxAsync(docmFile);
        Assert.False(docmRes.Succeeded);
        Assert.Contains("macro", docmRes.ErrorMessage!, StringComparison.OrdinalIgnoreCase);

        // 3. Encrypted OLE2 file renamed to .docx
        var encFile = Path.Combine(h.TempFixturesDir, "encrypted.docx");
        await File.WriteAllBytesAsync(encFile, [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]);
        var encRes = await h.Importer.InspectDocxAsync(encFile);
        Assert.False(encRes.Succeeded);
        Assert.Contains("encrypted", encRes.ErrorMessage!, StringComparison.OrdinalIgnoreCase);

        // 4. Corrupted non-ZIP .docx
        var badFile = Path.Combine(h.TempFixturesDir, "corrupt.docx");
        await File.WriteAllTextAsync(badFile, "not a zip file at all");
        var badRes = await h.Importer.InspectDocxAsync(badFile);
        Assert.False(badRes.Succeeded);

        // 5. ZIP .docx containing embedded VBA macro payload
        var macroPayloadPath = Path.Combine(h.TempFixturesDir, "hidden-macro.docx");
        using (var zip = ZipFile.Open(macroPayloadPath, ZipArchiveMode.Create))
        {
            var e = zip.CreateEntry("word/vbaProject.bin");
            using var sw = new StreamWriter(e.Open());
            sw.Write("fake vba");
        }
        var macroRes = await h.Importer.InspectDocxAsync(macroPayloadPath);
        Assert.False(macroRes.Succeeded);
        Assert.Contains("macro", macroRes.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void HierarchyValidation_RejectsCyclesAndExcessiveDepth()
    {
        var aId = Guid.NewGuid();
        var bId = Guid.NewGuid();
        var cyclic = new List<ResearchTemplateSection>
        {
            new() { Id = aId, ParentSectionId = bId, Title = "A" },
            new() { Id = bId, ParentSectionId = aId, Title = "B" }
        };

        var cycleEx = Assert.Throws<InvalidOperationException>(() => TemplateHierarchyEngine.ValidateHierarchy(cyclic));
        Assert.Contains("cyclic", cycleEx.Message, StringComparison.OrdinalIgnoreCase);

        // Depth 5 exceeds MaxNestingDepth (4)
        var chain = new List<ResearchTemplateSection>();
        Guid? parent = null;
        for (var i = 0; i < 6; i++)
        {
            var id = Guid.NewGuid();
            chain.Add(new ResearchTemplateSection { Id = id, ParentSectionId = parent, Title = $"Level {i}" });
            parent = id;
        }
        var depthEx = Assert.Throws<InvalidOperationException>(() => TemplateHierarchyEngine.ValidateHierarchy(chain));
        Assert.Contains("depth", depthEx.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SingleActiveTemplate_EnforcedTransactionally_AndLifecycleWorks()
    {
        using var h = new TemplateHarness();
        await h.RegisterAndSignInAsync("0541112223");
        var ws = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Lifecycle WS", "Desc", ResearchMode.Hybrid));

        var t1 = await h.Templates.CreateFromBuiltInAsync(ws.Id, activateImmediately: true);
        var t2 = await h.Templates.CreateManualDraftAsync(ws.Id, "Manual Structure", "Custom");

        Assert.Equal(TemplateStatus.Active, t1.Status);
        Assert.Equal(TemplateStatus.Draft, t2.Status);

        // Cannot activate an empty manual template with 0 sections
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Templates.ActivateTemplateAsync(ws.Id, t2.Id));

        // Add a section to t2 before activating
        var t2WithSection = await h.Templates.SaveTemplateAsync(ws.Id, t2.Id, new SaveResearchTemplateRequest(
            t2.Name, t2.Description, t2.ConcurrencyVersion, "Added chapter", t2.Formatting,
            [new TemplateSectionDto(Guid.NewGuid(), null, "Introduction", "", "Introduction", SectionClassification.Chapter, 0, 0, false, true, null, SectionGuidanceDto.Empty, [])]));

        // Cannot delete active template
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Templates.DeleteInactiveTemplateAsync(ws.Id, t1.Id));

        // Activating t2 demotes t1 to Draft atomically so only one template is Active
        var t2Active = await h.Templates.ActivateTemplateAsync(ws.Id, t2WithSection.Id);
        Assert.Equal(TemplateStatus.Active, t2Active.Status);

        var t1Reloaded = await h.Templates.GetByIdAsync(ws.Id, t1.Id);
        Assert.Equal(TemplateStatus.Draft, t1Reloaded!.Status);

        // Explicitly archive t1 -> archived template cannot be edited until restored
        var t1Archived = await h.Templates.ArchiveTemplateAsync(ws.Id, t1.Id);
        Assert.Equal(TemplateStatus.Archived, t1Archived.Status);

        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Templates.SaveTemplateAsync(
            ws.Id, t1.Id, new SaveResearchTemplateRequest("Fail", null, t1Archived.ConcurrencyVersion, null, t1Archived.Formatting, t1Archived.Sections)));

        // Restore t1 to draft and delete it
        var t1Draft = await h.Templates.RestoreArchivedToDraftAsync(ws.Id, t1.Id);
        Assert.Equal(TemplateStatus.Draft, t1Draft.Status);

        await h.Templates.DeleteInactiveTemplateAsync(ws.Id, t1.Id);
        Assert.Null(await h.Templates.GetByIdAsync(ws.Id, t1.Id));
    }

    [Fact]
    public async Task SectionContextSnapshot_ResolvesInheritanceOverridesStarterMappingsAndStaleObjectives()
    {
        using var h = new TemplateHarness();
        await h.RegisterAndSignInAsync("0541112224");
        var ws = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Smart Inventory System", "AI inventory tracker", ResearchMode.Hybrid));

        // Populate Research Starter with an objective, custom field, and writing preferences
        var starter = await h.Starters.CreateOrGetDraftAsync(ws.Id);
        var objId = Guid.NewGuid();
        var starterFieldId = Guid.NewGuid();
        await h.Starters.SaveDraftAsync(ws.Id, new SaveResearchStarterRequest(
            ProjectTitle: "Smart Inventory System",
            ProjectDescription: "A desktop inventory platform for small pharmacies.",
            ProjectType: "Desktop",
            TargetUsers: "Pharmacists",
            ProposedSolution: "Offline-first WPF application",
            ProblemDescription: "Manual stock records lead to frequent shortages.",
            ExistingSituation: null, CurrentChallenges: null, AffectedStakeholders: null,
            ProposedImprovement: null, Significance: null,
            ResearchAim: "To design and build an offline inventory system.",
            Scope: null, Limitations: null, Assumptions: null, ExpectedOutcomes: null,
            LastCompletedStep: 5,
            ExpectedConcurrencyVersion: starter.ConcurrencyVersion,
            WritingPreferences: new WritingPreferencesDto("English", WritingStylePreference.NaturalAcademic, EnglishSpellingConvention.British, ExplanationDepthPreference.Comprehensive, "Use clear paragraphs."),
            Objectives: [new ResearchObjectiveDto(objId, "Design a normalized SQLite schema for stock tracking.", "Design", 0)],
            Questions: [],
            CustomFields: [new ResearchCustomFieldDto(starterFieldId, "Database Engine", null, CustomFieldType.SingleLineText, "SQLite 3", null, false, 0, true, CustomFieldStatus.Active, [])]));

        // Create manual template, add a section with guidance, custom fields, and stale objective link
        var tpl = await h.Templates.CreateManualDraftAsync(ws.Id, "Context Test Template", null);
        var sectionId = Guid.NewGuid();
        var staleObjectiveId = Guid.NewGuid();

        var updatedSection = new TemplateSectionDto(
            sectionId, null, "System Architecture", "", "System Architecture",
            SectionClassification.SystemArchitecture, 0, 0, false, true, null,
            SectionGuidanceDto.Empty with
            {
                Purpose = "Document the core architecture and database schema.",
                WritingStyleOverride = WritingStylePreference.Technical, // explicit override
                ExplanationDepthOverride = null, // inherits Comprehensive from workspace
                RequireProjectEvidence = true,
                LinkedObjectiveIds = [objId, staleObjectiveId]
            },
            [
                new SectionCustomFieldDto(Guid.NewGuid(), "Inherited Title", null, CustomFieldType.SingleLineText, null, null, false, true, 0, CustomFieldStatus.Active, null, "ProjectTitle", false, []),
                new SectionCustomFieldDto(Guid.NewGuid(), "Mapped DB", null, CustomFieldType.SingleLineText, "PostgreSQL Override", null, false, true, 1, CustomFieldStatus.Active, starterFieldId, "Database Engine", OverrideMappedValue: true, [])
            ]);

        var saved = await h.Templates.SaveTemplateAsync(ws.Id, tpl.Id, new SaveResearchTemplateRequest(
            tpl.Name, tpl.Description, tpl.ConcurrencyVersion, "Added guidance and mappings", tpl.Formatting, [updatedSection]));
        await h.Templates.ActivateTemplateAsync(ws.Id, saved.Id);

        var snapshot = await h.TemplateContexts.BuildSectionContextAsync(ws.Id, sectionId);
        Assert.NotNull(snapshot);

        // Writing preference: Technical override + inherited Comprehensive depth
        Assert.Equal(WritingStylePreference.Technical, snapshot.ResolvedWritingPreferences.WritingStyle);
        Assert.Equal(ExplanationDepthPreference.Comprehensive, snapshot.ResolvedWritingPreferences.ExplanationDepth);

        // Objectives: 1 valid linked, 1 stale detected
        Assert.Single(snapshot.LinkedObjectives);
        Assert.Equal(objId, snapshot.LinkedObjectives[0].Id);
        Assert.Single(snapshot.StaleObjectiveIds);
        Assert.Equal(staleObjectiveId, snapshot.StaleObjectiveIds[0]);

        // Custom fields: inherited ProjectTitle + local override on Mapped DB
        var inherited = snapshot.ResolvedCustomFields.First(f => f.Name == "Inherited Title");
        Assert.Equal("Smart Inventory System", inherited.ResolvedValue);
        Assert.Contains("Inherited", inherited.ValueSource);

        var overridden = snapshot.ResolvedCustomFields.First(f => f.Name == "Mapped DB");
        Assert.Equal("PostgreSQL Override", overridden.ResolvedValue);
        Assert.Contains("override", overridden.ValueSource, StringComparison.OrdinalIgnoreCase);

        var text = h.TemplateContexts.FormatAsReadableText(snapshot);
        Assert.Contains("No data has been sent to any AI provider", text);
    }

    [Fact]
    public async Task Security_EnforcesResearcherIsolationArchivedReadOnlyAndLockedRejection()
    {
        using var h = new TemplateHarness();

        // Researcher A creates workspace + active template
        var (_, secretA) = await h.RegisterAndSignInAsync("0541112225");
        var wsA = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Researcher A Project", "Private", ResearchMode.Manual));
        var tplA = await h.Templates.CreateFromBuiltInAsync(wsA.Id, activateImmediately: true);

        // Lock session -> rejected
        await h.LockService.LockAsync("Test");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.Templates.ListForWorkspaceAsync(wsA.Id));

        // Sign out and register Researcher B
        await h.Auth.LogoutAsync();
        await h.RegisterAndSignInAsync("0541112226");

        // Researcher B cannot access Researcher A's templates or context
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.Templates.ListForWorkspaceAsync(wsA.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.Templates.GetByIdAsync(wsA.Id, tplA.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.TemplateContexts.BuildSectionContextAsync(wsA.Id, tplA.Sections[0].Id));

        // Sign back in as Researcher A, archive workspace -> read allowed, writes rejected
        await h.Auth.LogoutAsync();
        await h.SignInExistingAsync("0541112225", secretA);
        await h.Workspaces.ArchiveAsync(wsA.Id);

        var readArchived = await h.Templates.GetByIdAsync(wsA.Id, tplA.Id);
        Assert.NotNull(readArchived);
        Assert.True(readArchived.IsWorkspaceArchived);

        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Templates.CreateManualDraftAsync(wsA.Id, "Blocked", null));
    }

    [Fact]
    public async Task ManualTemplateCreation_AndListForWorkspace_WorksWithoutResearchStarterPersistsAndIsolatesWorkspaces()
    {
        using var h = new TemplateHarness();
        await h.RegisterAndSignInAsync("0541112299");

        // Neither workspace has a Research Starter initialized — templates must still work.
        var wsA = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Workspace Alpha", "First project", ResearchMode.Manual));
        var wsB = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Workspace Beta", "Second project", ResearchMode.Hybrid));

        // Regression check: ListForWorkspaceAsync previously failed with an EF Core LINQ translation error.
        Assert.Empty(await h.Templates.ListForWorkspaceAsync(wsA.Id));

        var manual = await h.Templates.CreateManualDraftAsync(wsA.Id, "Custom Research Template 1", "Manual draft");
        var listAfterManual = await h.Templates.ListForWorkspaceAsync(wsA.Id);
        Assert.Single(listAfterManual);
        Assert.Equal(manual.Id, listAfterManual[0].Id);
        Assert.Equal(TemplateStatus.Draft, listAfterManual[0].Status);

        // Add an active built-in template and verify Active sorts first while Workspace B stays isolated.
        var builtIn = await h.Templates.CreateFromBuiltInAsync(wsA.Id, activateImmediately: true);
        var ordered = await h.Templates.ListForWorkspaceAsync(wsA.Id);
        Assert.Equal(2, ordered.Count);
        Assert.Equal(builtIn.Id, ordered[0].Id);
        Assert.Equal(TemplateStatus.Active, ordered[0].Status);
        Assert.Equal(manual.Id, ordered[1].Id);

        Assert.Empty(await h.Templates.ListForWorkspaceAsync(wsB.Id));

        // Simulate restart (clear in-memory cache) and verify persistence from SQLite.
        h.MemoryCache.Clear();
        var afterRestart = await h.Templates.ListForWorkspaceAsync(wsA.Id);
        Assert.Equal(2, afterRestart.Count);
        Assert.Contains(afterRestart, t => t.Id == manual.Id && t.Name == "Custom Research Template 1");
    }
}
