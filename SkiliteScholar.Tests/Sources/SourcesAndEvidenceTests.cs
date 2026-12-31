using System.Buffers.Binary;
using System.Collections.Concurrent;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Dashboard;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Sources;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Tests.Helpers;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace SkiliteScholar.Tests.Sources;

public sealed partial class SourcesAndEvidenceTests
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

    private sealed class SourcesHarness : IDisposable
    {
        public IsolatedStorageScope Scope { get; } = new();
        public ControllableClock Clock { get; } = new(new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero));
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
        public DocumentTextExtractor Extractor { get; }
        public ReferenceMetadataParser RefParser { get; }
        public AcademicSourceService Sources { get; }
        public ResearchNoteService Notes { get; }
        public ProjectEvidenceService Evidence { get; }
        public DashboardService Dashboard { get; }
        public string FixturesDir { get; }

        public SourcesHarness()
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
            Workspaces = new WorkspaceService(
                Scope.ContextFactory, CurrentUser, WorkspaceContext, wsStorage, Auth, MemoryCache, DiskCache, Clock,
                NullLogger<WorkspaceService>.Instance);

            Extractor = new DocumentTextExtractor(NullLogger<DocumentTextExtractor>.Instance);
            RefParser = new ReferenceMetadataParser();
            Sources = new AcademicSourceService(
                Scope.ContextFactory, CurrentUser, Workspaces, wsStorage, Extractor, RefParser, MemoryCache, Clock,
                NullLogger<AcademicSourceService>.Instance);
            Notes = new ResearchNoteService(Scope.ContextFactory, CurrentUser, Workspaces, Clock);
            Evidence = new ProjectEvidenceService(
                Scope.ContextFactory, CurrentUser, Workspaces, wsStorage, Extractor, MemoryCache, Clock,
                NullLogger<ProjectEvidenceService>.Instance);
            Dashboard = new DashboardService(
                new StorageStatusService(Scope.Paths, Scope.ContextFactory, NullLogger<StorageStatusService>.Instance),
                Scope.ContextFactory, CurrentUser, wsStorage);

            FixturesDir = Path.Combine(Scope.RootDirectory, "Fixtures");
            Directory.CreateDirectory(FixturesDir);
        }

        public async Task<(Guid ResearcherId, byte[] Secret)> RegisterAndSignInAsync(string phone)
        {
            var check = await Auth.CheckPhoneForRegistrationAsync("GH", phone);
            var pending = Enrollment.StartRegistrationEnrollment(check.NormalizedPhoneNumber!, check.CountryIsoCode, check.CountryDialCode);
            var secret = Totp.FromBase32(pending.ManualSetupKey);
            Enrollment.VerifyEnrollmentCode(pending.EnrollmentId, Totp.ComputeCode(secret, Clock.GetUtcNow().UtcDateTime));
            var completed = await Auth.CompleteRegistrationAsync(pending.EnrollmentId, false);
            return (completed.ResearcherId!.Value, secret);
        }

        public async Task SignInExistingAsync(string phone, byte[] secret)
        {
            Clock.Advance(TimeSpan.FromSeconds(35));
            var code = Totp.ComputeCode(secret, Clock.GetUtcNow().UtcDateTime);
            Assert.True((await Auth.LoginAsync("GH", phone, code, false)).Succeeded);
        }

        public void Dispose()
        {
            MemoryCache.Dispose();
            Settings.Dispose();
            Scope.Dispose();
        }
    }

    private static string CreateSyntheticReadablePdf(string dir)
    {
        var path = Path.Combine(dir, "software-architecture-paper.pdf");
        var builder = new PdfDocumentBuilder();
        builder.DocumentInformation.Title = "Clean Architecture for Offline Desktop Systems";
        builder.DocumentInformation.Author = "Ada Lovelace";
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);

        var p1 = builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        p1.AddText("Page one discusses clean architecture principles and dependency inversion in desktop research applications.", 12, new PdfPoint(40, 750), font);

        var p2 = builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4);
        p2.AddText("Page two evaluates SQLite persistence performance and local document chunking provenance.", 12, new PdfPoint(40, 750), font);

        File.WriteAllBytes(path, builder.Build());
        return path;
    }

    private static string CreateSyntheticScannedEmptyPdf(string dir)
    {
        var path = Path.Combine(dir, "scanned-no-text.pdf");
        var builder = new PdfDocumentBuilder();
        builder.AddPage(UglyToad.PdfPig.Content.PageSize.A4); // Page with zero machine-readable text
        File.WriteAllBytes(path, builder.Build());
        return path;
    }

    private static string CreateSyntheticAcademicDocx(string dir)
    {
        var path = Path.Combine(dir, "empirical-study.docx");
        using var doc = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        main.Document = new Document(new Body());
        doc.PackageProperties.Title = "Empirical Software Testing Study";
        doc.PackageProperties.Creator = "Grace Hopper";

        var body = main.Document.Body!;
        body.Append(new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = "Heading1" }), new Run(new Text("1. Introduction"))));
        body.Append(new Paragraph(new Run(new Text("Automated testing improves software reliability and reduces regressions."))));

        var table = new Table(
            new TableRow(new TableCell(new Paragraph(new Run(new Text("Metric")))), new TableCell(new Paragraph(new Run(new Text("Result"))))),
            new TableRow(new TableCell(new Paragraph(new Run(new Text("Pass Rate")))), new TableCell(new Paragraph(new Run(new Text("99.4%"))))));
        body.Append(table);

        main.Document.Save();
        return path;
    }

    private static string CreateMinimalValidPng(string dir, int width, int height)
    {
        var path = Path.Combine(dir, "screenshot.png");
        var bytes = new byte[33];
        // PNG signature + IHDR chunk header with width/height
        byte[] sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52];
        Array.Copy(sig, bytes, sig.Length);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20, 4), height);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public async Task PdfImport_ExtractsPageProvenance_DetectsScannedPdfs_AndRejectsMalformedPdf()
    {
        using var h = new SourcesHarness();
        await h.RegisterAndSignInAsync("0547000001");
        var ws = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("PDF Research WS", null, ResearchMode.Hybrid));

        var readablePdf = CreateSyntheticReadablePdf(h.FixturesDir);
        var scannedPdf = CreateSyntheticScannedEmptyPdf(h.FixturesDir);
        var corruptPdf = Path.Combine(h.FixturesDir, "corrupt.pdf");
        await File.WriteAllTextAsync(corruptPdf, "not a pdf file");

        var results = await h.Sources.ImportFilesAsync(ws.Id, [readablePdf, scannedPdf, corruptPdf]);
        Assert.Equal(3, results.Count);

        // 1. Readable PDF -> ReadyForEmbedding with Page 1 & Page 2 provenance
        Assert.True(results[0].Succeeded);
        Assert.Equal(DocumentProcessingStatus.ReadyForEmbedding, results[0].Status);
        var detail = await h.Sources.GetByIdAsync(ws.Id, results[0].AcademicSourceId!.Value);
        Assert.NotNull(detail);
        Assert.Equal("Clean Architecture for Offline Desktop Systems", detail!.Title);
        Assert.Equal(SemanticIndexingStatus.NotIndexed, detail.SemanticIndexingStatus);
        Assert.Equal(2, detail.CurrentExtractedDocument!.PageCount);
        Assert.Contains("Page 1", detail.CurrentExtractedDocument.FullText);
        Assert.Contains("Page 2", detail.CurrentExtractedDocument.FullText);
        Assert.True(File.Exists(detail.ManagedFileFullPath));

        var chunks = await h.Sources.GetCurrentChunksAsync(ws.Id, detail.Id);
        Assert.NotEmpty(chunks);
        Assert.All(chunks, c => Assert.Equal(detail.CurrentRevisionId, c.SourceRevisionId));
        Assert.Contains(chunks, c => c.PageNumber == 1);

        // 2. Scanned/empty PDF -> TextUnavailable (never silently classified as processed!)
        Assert.True(results[1].Succeeded);
        Assert.Equal(DocumentProcessingStatus.TextUnavailable, results[1].Status);
        var scannedDetail = await h.Sources.GetByIdAsync(ws.Id, results[1].AcademicSourceId!.Value);
        Assert.False(scannedDetail!.CurrentExtractedDocument!.HasReadableText);
        Assert.Equal(0, scannedDetail.CurrentChunkCount);

        // 3. Corrupt PDF -> ProcessingFailed
        Assert.Equal(DocumentProcessingStatus.ProcessingFailed, results[2].Status);

        // 4. Exact file-hash duplicate is skipped cleanly
        var dupResult = await h.Sources.ImportFilesAsync(ws.Id, [readablePdf]);
        Assert.Single(dupResult);
        Assert.True(dupResult[0].SkippedAsDuplicate);
        Assert.Equal(DuplicateMatchKind.ExactFileHash, dupResult[0].DuplicateMatch!.MatchKind);
    }

    [Fact]
    public async Task DocxAndMarkdown_ExtractHeadingsTablesAndDeterministicChunks()
    {
        using var h = new SourcesHarness();
        await h.RegisterAndSignInAsync("0547000002");
        var ws = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("DOCX MD WS", null, ResearchMode.Manual));

        var docxPath = CreateSyntheticAcademicDocx(h.FixturesDir);
        var mdPath = Path.Combine(h.FixturesDir, "notes.md");
        await File.WriteAllTextAsync(mdPath, "# System Design Notes\n\nModular services isolate persistence from WPF views.\n\n## Caching Strategy\n\nBounded LRU eviction protects disk space.");

        var results = await h.Sources.ImportFilesAsync(ws.Id, [docxPath, mdPath]);
        Assert.All(results, r => Assert.True(r.Succeeded));

        var docxDetail = await h.Sources.GetByIdAsync(ws.Id, results[0].AcademicSourceId!.Value);
        Assert.Equal("Empirical Software Testing Study", docxDetail!.Title);
        Assert.Equal(0, docxDetail.CurrentExtractedDocument!.PageCount); // Never invent DOCX page numbers
        Assert.Contains("Pass Rate", docxDetail.CurrentExtractedDocument.FullText);
        Assert.Contains("99.4%", docxDetail.CurrentExtractedDocument.FullText);

        var mdDetail = await h.Sources.GetByIdAsync(ws.Id, results[1].AcademicSourceId!.Value);
        Assert.Equal("System Design Notes", mdDetail!.Title);
        Assert.True(mdDetail.CurrentChunkCount >= 1);

        // Local search finds sources by extracted document text!
        var found = await h.Sources.SearchAsync(ws.Id, new SourceSearchFilter(Query: "99.4%"));
        Assert.Single(found);
        Assert.Equal(docxDetail.Id, found[0].Id);
    }

    [Fact]
    public async Task BibTexAndRisImport_PreservesUnicodeAuthorsDetectsDuplicatesAndSupportsLaterAttachment()
    {
        using var h = new SourcesHarness();
        await h.RegisterAndSignInAsync("0547000003");
        var ws = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Ref Import WS", null, ResearchMode.Hybrid));

        var bibPath = Path.Combine(h.FixturesDir, "refs.bib");
        await File.WriteAllTextAsync(bibPath, """
            @article{mensah2025offline,
              title = {{Offline-First} Research {Assistants} in Caf\'e Networks},
              author = {Mensah, Kwame and {IEEE Computer Society}},
              year = {2025},
              journal = {Journal of Software Systems},
              doi = {10.1000/jss.2025.001},
              customfield = {extra value}
            }
            @inproceedings{adjei2024rag,
              title = {Local Retrieval Augmented Generation},
              author = {Ama Adjei},
              year = {2024},
              booktitle = {ICSE}
            }
            """);

        var preview = await h.Sources.PreviewReferenceFileAsync(ws.Id, bibPath);
        Assert.True(preview.Succeeded);
        Assert.Equal(2, preview.Candidates.Count);
        Assert.Contains("Café", preview.Candidates[0].Metadata.Title);
        Assert.Equal(2, preview.Candidates[0].Metadata.Authors.Count);
        Assert.True(preview.Candidates[0].Metadata.Authors[1].IsOrganization);
        Assert.NotEmpty(preview.Candidates[0].Warnings); // Unmapped customfield warning

        var imported = await h.Sources.CommitReferenceImportAsync(ws.Id, preview.Candidates);
        Assert.Equal(2, imported.Count);
        Assert.All(imported, s => Assert.Equal(DocumentProcessingStatus.MetadataOnly, s.ProcessingStatus));

        // Re-previewing the same BibTeX detects ExactDoi + ProbableMetadata duplicates!
        var secondPreview = await h.Sources.PreviewReferenceFileAsync(ws.Id, bibPath);
        Assert.Equal(DuplicateMatchKind.ExactDoi, secondPreview.Candidates[0].DuplicateMatch!.MatchKind);
        Assert.Equal(DuplicateMatchKind.ProbableMetadata, secondPreview.Candidates[1].DuplicateMatch!.MatchKind);

        // RIS import test
        var risPath = Path.Combine(h.FixturesDir, "refs.ris");
        await File.WriteAllTextAsync(risPath, "TY  - JOUR\nTI  - Evaluating SQLite Full-Text Search\nAU  - Boateng, Kofi\nPY  - 2023\nJO  - Data Eng Review\nDO  - 10.1000/der.2023.42\nER  -\n");
        var risPreview = await h.Sources.PreviewReferenceFileAsync(ws.Id, risPath);
        Assert.True(risPreview.Succeeded);
        Assert.Single(risPreview.Candidates);
        Assert.Equal("Evaluating SQLite Full-Text Search", risPreview.Candidates[0].Metadata.Title);

        // Attach a full-text document later to the metadata-only source, then replace it (Revision 1 -> Revision 2)
        var targetId = imported[0].Id;
        var v1 = Path.Combine(h.FixturesDir, "v1.txt");
        var v2 = Path.Combine(h.FixturesDir, "v2.txt");
        await File.WriteAllTextAsync(v1, "Version one extracted passage about offline architecture.");
        await File.WriteAllTextAsync(v2, "Version two updated passage with benchmark results.");

        var attached1 = await h.Sources.AttachOrReplaceDocumentAsync(ws.Id, targetId, v1, "Initial PDF/TXT attach");
        Assert.Equal(DocumentProcessingStatus.ReadyForEmbedding, attached1.ProcessingStatus);
        Assert.Single(attached1.Revisions);

        var attached2 = await h.Sources.AttachOrReplaceDocumentAsync(ws.Id, targetId, v2, "Updated manuscript");
        Assert.Equal(2, attached2.Revisions.Count);
        Assert.NotEqual(attached1.CurrentRevisionId, attached2.CurrentRevisionId);

        // RAG preparation returns only current revision chunks
        var ragChunks = await h.Sources.GetReadyAcademicChunksAsync(ws.Id);
        Assert.Single(ragChunks);
        Assert.Contains("Version two", ragChunks[0].ExtractedPassage);
        Assert.Equal(attached2.CurrentRevisionId, ragChunks[0].SourceRevisionId);
    }

    [Fact]
    public async Task ProjectEvidence_DetectsLikelySecretsValidatesImagesPreviewsCsvAndUpdatesDashboard()
    {
        using var h = new SourcesHarness();
        await h.RegisterAndSignInAsync("0547000004");
        var ws = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Evidence WS", null, ResearchMode.Hybrid));

        // 1. Source code containing a likely API key -> flagged and defaulted to IncludeInAiContext = false!
        var secretCode = Path.Combine(h.FixturesDir, "appsettings.json");
        await File.WriteAllTextAsync(secretCode, """{ "ApiKey": "sk-test1234567890abcdef1234567890" }""");
        var evSecret = await h.Evidence.ImportAsync(ws.Id, new ImportProjectEvidenceRequest(
            secretCode, "App Config Sample", ProjectEvidenceCategory.ConfigurationSample, "Contains test key", ["config"], null, null, null, IncludeInAiContext: true));
        Assert.True(evSecret.ContainsLikelySecrets);
        Assert.False(evSecret.IncludeInAiContext);

        // 2. Valid PNG screenshot -> reads dimensions cleanly
        var pngPath = CreateMinimalValidPng(h.FixturesDir, 1280, 720);
        var evImg = await h.Evidence.ImportAsync(ws.Id, new ImportProjectEvidenceRequest(
            pngPath, "Main UI Screenshot", ProjectEvidenceCategory.ApplicationScreenshot, "Dark mode shell", ["ui"], null, null, null, IncludeInAiContext: true));
        Assert.Equal(1280, evImg.ImageWidth);
        Assert.Equal(720, evImg.ImageHeight);

        // 3. Invalid PNG rejected
        var badPng = Path.Combine(h.FixturesDir, "fake.png");
        await File.WriteAllTextAsync(badPng, "not a png");
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Evidence.ImportAsync(ws.Id, new ImportProjectEvidenceRequest(
            badPng, "Fake PNG", ProjectEvidenceCategory.ApplicationScreenshot, null, [], null, null, null)));

        // 4. CSV bounded preview
        var csvPath = Path.Combine(h.FixturesDir, "benchmarks.csv");
        var csvLines = new List<string> { "Case,LatencyMs,Passed" };
        for (var i = 1; i <= 15; i++) csvLines.Add($"Test-{i},{i * 10},true");
        await File.WriteAllLinesAsync(csvPath, csvLines);

        var evCsv = await h.Evidence.ImportAsync(ws.Id, new ImportProjectEvidenceRequest(
            csvPath, "Test Benchmarks", ProjectEvidenceCategory.TestResult, null, ["tests"], null, null, null));
        var preview = await h.Evidence.TryReadCsvPreviewAsync(ws.Id, evCsv.Id, maxRows: 5);
        Assert.NotNull(preview);
        Assert.Equal(3, preview!.Headers.Count);
        Assert.Equal(5, preview.Rows.Count);
        Assert.True(preview.WasTruncated);

        // AI-eligible project evidence excludes the secret-flagged file!
        var ragEvidence = await h.Sources.GetAiEligibleProjectEvidenceAsync(ws.Id);
        Assert.DoesNotContain(ragEvidence, e => e.EvidenceId == evSecret.Id);
        Assert.Contains(ragEvidence, e => e.EvidenceId == evCsv.Id);

        // Research notes CRUD
        var note = await h.Notes.CreateAsync(ws.Id, new SaveResearchNoteRequest(
            null, "Architecture Observation", "SQLite WAL mode keeps desktop responsive.",
            ResearchNoteKind.Commentary, null, "Notes", null, null, null));
        Assert.Single(await h.Notes.ListAsync(ws.Id, query: "WAL"));
        await h.Notes.DeleteAsync(ws.Id, note.Id);
        Assert.Empty(await h.Notes.ListAsync(ws.Id));

        // Dashboard reflects real ProjectEvidenceCount
        var dash = await h.Dashboard.GetSummaryAsync();
        Assert.Equal(3, dash.ProjectEvidenceCount);
    }

    [Fact]
    public async Task OwnershipIsolationArchivedReadOnlyAndWorkspaceCascadeDeletion_AreStrictlyEnforced()
    {
        using var h = new SourcesHarness();
        var (_, secretA) = await h.RegisterAndSignInAsync("0547000005");
        var wsA = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Private WS A", null, ResearchMode.Manual));

        var srcA = await h.Sources.CreateManualReferenceAsync(wsA.Id, new SaveAcademicSourceMetadataRequest(
            "Confidential Paper", 2026, null, AcademicSourceType.JournalArticle, null, null, null, null, null, null,
            null, null, null, null, null, null, null, null, null, null, MetadataProvenance.Manual, [], []));

        // Researcher B cannot access Researcher A's sources, notes, evidence, or RAG chunks
        await h.Auth.LogoutAsync();
        await h.RegisterAndSignInAsync("0547000006");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.Sources.SearchAsync(wsA.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.Sources.GetByIdAsync(wsA.Id, srcA.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.Sources.GetReadyAcademicChunksAsync(wsA.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.Evidence.SearchAsync(wsA.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.Notes.ListAsync(wsA.Id));

        // Sign back in as Researcher A, archive workspace -> reads allowed, edits blocked
        await h.Auth.LogoutAsync();
        await h.SignInExistingAsync("0547000005", secretA);
        await h.Workspaces.ArchiveAsync(wsA.Id);
        Assert.NotNull(await h.Sources.GetByIdAsync(wsA.Id, srcA.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Sources.ArchiveSourceAsync(wsA.Id, srcA.Id));

        // Restore and permanently delete workspace -> academic sources cascade cleanly in SQLite
        await h.Workspaces.RestoreAsync(wsA.Id);
        h.Clock.Advance(TimeSpan.FromSeconds(35));
        var del = await h.Workspaces.DeletePermanentlyAsync(wsA.Id, h.Totp.ComputeCode(secretA, h.Clock.GetUtcNow().UtcDateTime));
        Assert.True(del.Succeeded);

        await using var ctx = await h.Scope.ContextFactory.CreateDbContextAsync();
        Assert.Empty(await ctx.AcademicSources.Where(s => s.WorkspaceId == wsA.Id).ToListAsync());
    }
}
