using System.Collections.Concurrent;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Sources;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Infrastructure.Templates;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Tests.Helpers;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace SkiliteScholar.Tests.Templates;

public sealed class PdfTemplateImportTests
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

    private sealed class PdfTemplateHarness : IDisposable
    {
        public IsolatedStorageScope Scope { get; } = new();
        public ControllableClock Clock { get; } = new(new DateTimeOffset(2026, 12, 18, 14, 0, 0, TimeSpan.Zero));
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
        public DocxTemplateImporter DocxImporter { get; }
        public PdfTemplateImporter PdfImporter { get; }
        public UnifiedTemplateFileImporter UnifiedImporter { get; }
        public ResearchTemplateService Templates { get; }
        public string FixturesDir { get; }

        public PdfTemplateHarness()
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
            Workspaces = new WorkspaceService(
                Scope.ContextFactory, CurrentUser, WorkspaceContext, wsStorage, Auth, MemoryCache, DiskCache, Clock,
                NullLogger<WorkspaceService>.Instance);

            var extractor = new DocumentTextExtractor(NullLogger<DocumentTextExtractor>.Instance);
            DocxImporter = new DocxTemplateImporter(NullLogger<DocxTemplateImporter>.Instance);
            PdfImporter = new PdfTemplateImporter(extractor, NullLogger<PdfTemplateImporter>.Instance);
            UnifiedImporter = new UnifiedTemplateFileImporter(DocxImporter, PdfImporter);
            Templates = new ResearchTemplateService(
                Scope.ContextFactory, CurrentUser, Workspaces, wsStorage, MemoryCache, Clock,
                NullLogger<ResearchTemplateService>.Instance);

            FixturesDir = Path.Combine(Scope.RootDirectory, "PdfFixtures");
            Directory.CreateDirectory(FixturesDir);
        }

        public async Task RegisterAndSignInAsync(string phone)
        {
            var check = await Auth.CheckPhoneForRegistrationAsync("GH", phone);
            var pending = Enrollment.StartRegistrationEnrollment(check.NormalizedPhoneNumber!, check.CountryIsoCode, check.CountryDialCode);
            var secret = Totp.FromBase32(pending.ManualSetupKey);
            Enrollment.VerifyEnrollmentCode(pending.EnrollmentId, Totp.ComputeCode(secret, Clock.GetUtcNow().UtcDateTime));
            var completed = await Auth.CompleteRegistrationAsync(pending.EnrollmentId, false);
            Assert.True(completed.Succeeded);
        }

        public void Dispose()
        {
            MemoryCache.Dispose();
            Settings.Dispose();
            Scope.Dispose();
        }
    }

    private static string CreateInstitutionalPdf(string dir)
    {
        var path = Path.Combine(dir, "UniversityCSGuidelines.pdf");
        var builder = new PdfDocumentBuilder();
        var bodyFont = builder.AddStandard14Font(Standard14Font.TimesRoman);
        var boldFont = builder.AddStandard14Font(Standard14Font.TimesBold);

        // Page 1: Preliminary + TOC (with repeated header & footer)
        var p1 = builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        p1.AddText("UNIVERSITY OF SOFTWARE ENGINEERING TEMPLATE", 10, new PdfPoint(50, 810), bodyFont);
        p1.AddText("ABSTRACT", 14, new PdfPoint(50, 740), boldFont);
        p1.AddText("TABLE OF CONTENTS", 14, new PdfPoint(50, 680), boldFont);
        p1.AddText("CHAPTER ONE: INTRODUCTION ........... 2", 11, new PdfPoint(50, 650), bodyFont);
        p1.AddText("1.1 Background of the Study ........... 2", 11, new PdfPoint(50, 630), bodyFont);
        p1.AddText("Page 1 of 3", 9, new PdfPoint(260, 30), bodyFont);

        // Page 2: Chapter One + candidate instruction + subsections
        var p2 = builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        p2.AddText("UNIVERSITY OF SOFTWARE ENGINEERING TEMPLATE", 10, new PdfPoint(50, 810), bodyFont);
        p2.AddText("CHAPTER ONE: INTRODUCTION", 15, new PdfPoint(50, 740), boldFont);
        p2.AddText("[Describe the project motivation, domain context, and proposed software system.]", 11, new PdfPoint(50, 715), bodyFont);
        p2.AddText("1.1 Background of the Study", 13, new PdfPoint(50, 675), boldFont);
        p2.AddText("Software engineering research projects require clear empirical grounding and structured documentation.", 11, new PdfPoint(50, 650), bodyFont);
        p2.AddText("1.2 Statement of the Problem", 13, new PdfPoint(50, 610), boldFont);
        p2.AddText("3.3.1 Functional Requirements", 12, new PdfPoint(50, 570), boldFont);
        p2.AddText("Page 2 of 3", 9, new PdfPoint(260, 30), bodyFont);

        // Page 3: References & Appendix
        var p3 = builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        p3.AddText("UNIVERSITY OF SOFTWARE ENGINEERING TEMPLATE", 10, new PdfPoint(50, 810), bodyFont);
        p3.AddText("REFERENCES", 14, new PdfPoint(50, 740), boldFont);
        p3.AddText("APPENDIX A: SYSTEM QUESTIONNAIRE", 14, new PdfPoint(50, 680), boldFont);
        p3.AddText("Page 3 of 3", 9, new PdfPoint(260, 30), bodyFont);

        File.WriteAllBytes(path, builder.Build());
        return path;
    }

    [Fact]
    public async Task PdfImport_ExtractsHierarchySkipsTocHeadersFooters_PersistsOriginalPdfAndIsolatesWorkspaces()
    {
        using var h = new PdfTemplateHarness();
        await h.RegisterAndSignInAsync("0548000001");

        var ws1 = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("PDF Template WS 1", null, ResearchMode.Hybrid));
        var ws2 = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("PDF Template WS 2", null, ResearchMode.Manual));

        // Create built-in active template first to verify PDF import activates independently without merging.
        var builtIn = await h.Templates.CreateFromBuiltInAsync(ws1.Id, activateImmediately: true);

        var pdfPath = CreateInstitutionalPdf(h.FixturesDir);
        var preview = await h.UnifiedImporter.InspectFileAsync(pdfPath);

        Assert.True(preview.Succeeded);
        Assert.Equal(TemplateOrigin.ImportedPdf, preview.SourceOrigin);
        Assert.False(preview.IsScannedOrUnreadablePdf);

        // Repeated header, page numbers, and TOC leader-dot lines must be excluded!
        Assert.DoesNotContain(preview.DetectedHeadings, x => x.Title.Contains("UNIVERSITY OF SOFTWARE ENGINEERING"));
        Assert.DoesNotContain(preview.DetectedHeadings, x => x.Title.Contains("..........."));
        Assert.DoesNotContain(preview.DetectedHeadings, x => x.Title.StartsWith("Page ", StringComparison.OrdinalIgnoreCase));

        // Expected chapters, subsections, preliminary, references, and appendix are extracted!
        Assert.Contains(preview.DetectedHeadings, x => x.Title == "ABSTRACT");
        var ch1 = preview.DetectedHeadings.First(x => x.Title == "CHAPTER ONE: INTRODUCTION");
        Assert.Equal(0, ch1.Level);
        Assert.False(string.IsNullOrWhiteSpace(ch1.CandidateInstruction));
        Assert.True(ch1.IncludeInstruction); // Complete institutional writing guidance is preserved by default

        var bg = preview.DetectedHeadings.First(x => x.Title == "Background of the Study");
        Assert.Equal("1.1 Background of the Study", bg.OriginalExtractedText);
        Assert.Equal(ch1.TempId, bg.ParentTempId); // Hierarchy reconstructed under Chapter One
        Assert.Contains(preview.DetectedHeadings, x => x.Title == "REFERENCES");
        Assert.Contains(preview.DetectedHeadings, x => x.Title.StartsWith("APPENDIX A"));

        // Commit and activate PDF template
        var approved = preview.DetectedHeadings
            .Select(c => c.TempId == ch1.TempId ? c with { IncludeInstruction = true } : c)
            .ToList();

        var saved = await h.Templates.SaveImportedTemplateAsync(ws1.Id, new CommitDocxImportRequest(
            pdfPath, "University CS PDF Template", "Imported from PDF", ActivateImmediately: true,
            preview.ExtractedFormatting, approved, preview.Warnings, TemplateOrigin.ImportedPdf));

        Assert.Equal(TemplateOrigin.ImportedPdf, saved.Origin);
        Assert.Equal(TemplateStatus.Active, saved.Status);
        Assert.EndsWith(".pdf", saved.StoredFileName!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(approved.Count, saved.Sections.Count); // Never merged with built-in 40+ sections!

        // Original PDF preserved in researcher-owned workspace Templates directory
        var storedPdfPath = Path.Combine(ws1.StorageDirectoryPath, "Templates", saved.StoredFileName!);
        Assert.True(File.Exists(storedPdfPath));

        // Single-active-template rule preserved: previous built-in template is demoted to Draft
        var oldBuiltIn = await h.Templates.GetByIdAsync(ws1.Id, builtIn.Id);
        Assert.Equal(TemplateStatus.Draft, oldBuiltIn!.Status);

        // Workspace isolation: ws2 has zero templates
        Assert.Empty(await h.Templates.ListForWorkspaceAsync(ws2.Id));
    }

    [Fact]
    public async Task PdfImport_DetectsScannedPdfRejectsMalformedPdf_AndPreservesDocxImport()
    {
        using var h = new PdfTemplateHarness();

        // 1. Scanned / empty PDF -> rejected honestly with IsScannedOrUnreadablePdf = true and 0 fabricated headings
        var scannedPath = Path.Combine(h.FixturesDir, "scanned-template.pdf");
        var scannedBuilder = new PdfDocumentBuilder();
        scannedBuilder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        File.WriteAllBytes(scannedPath, scannedBuilder.Build());

        var scannedRes = await h.UnifiedImporter.InspectFileAsync(scannedPath);
        Assert.False(scannedRes.Succeeded);
        Assert.True(scannedRes.IsScannedOrUnreadablePdf);
        Assert.Empty(scannedRes.DetectedHeadings);

        // 2. Malformed / corrupted PDF -> rejected cleanly
        var corruptPath = Path.Combine(h.FixturesDir, "corrupt.pdf");
        await File.WriteAllTextAsync(corruptPath, "not a pdf document");
        var corruptRes = await h.UnifiedImporter.InspectFileAsync(corruptPath);
        Assert.False(corruptRes.Succeeded);
        Assert.False(corruptRes.IsScannedOrUnreadablePdf);

        // 3. Existing DOCX importer still works through the unified importer!
        var docxPath = Path.Combine(h.FixturesDir, "simple.docx");
        using (var doc = WordprocessingDocument.Create(docxPath, WordprocessingDocumentType.Document))
        {
            var main = doc.AddMainDocumentPart();
            main.Document = new Document(new Body(
                new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = "Heading1" }), new Run(new Text("CHAPTER ONE: OVERVIEW")))));
            main.Document.Save();
        }

        var docxRes = await h.UnifiedImporter.InspectFileAsync(docxPath);
        Assert.True(docxRes.Succeeded);
        Assert.Equal(TemplateOrigin.ImportedDocx, docxRes.SourceOrigin);
        Assert.Single(docxRes.DetectedHeadings);
    }
}
