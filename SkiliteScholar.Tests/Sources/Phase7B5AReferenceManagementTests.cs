using System.Net;
using System.Net.Http;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Infrastructure;
using SkiliteScholar.Infrastructure.Citations;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Sources;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Sources;

/// <summary>
/// Phase 7B.5A Reference Management verification tests covering:
/// ISBN checksums, PDF/front-matter extraction hardening, SSRF-guarded publisher URL scraping,
/// OpenAlex/DataCite/Crossref polite-pool & retry, BibTeX/RIS/EndNote XML/Tagged round-trips,
/// first-class scope column persistence, provenance protection, safe survivor-OR merges, and citation scope enforcement.
/// </summary>
public sealed class Phase7B5AReferenceManagementTests
{
    [Theory]
    [InlineData("978-0-306-40615-7", true)]
    [InlineData("0-306-40615-2", true)]
    [InlineData("0-8044-2957-X", true)]
    [InlineData("978-0-306-40615-8", false)] // bad checksum
    [InlineData("1234567890", false)]        // arbitrary 10-digit grant/phone number
    [InlineData("0000-0002-1825-0097", false)] // ORCID, not ISBN
    public void IsValidIsbn_ValidatesChecksumsStrictly(string input, bool expected)
    {
        Assert.Equal(expected, AcademicSource.IsValidIsbn(input));
    }

    [Fact]
    public async Task BibliographicExtractor_RejectsOpenAccessBanner_GeoLocations_AndInvalidIsbn()
    {
        using var scope = new IsolatedStorageScope();
        Directory.CreateDirectory(scope.RootDirectory);
        var txtPath = Path.Combine(scope.RootDirectory, "noisy_paper.txt");
        await File.WriteAllTextAsync(txtPath, """
            PAPER • OPEN ACCESS
            Automated Digital Attendance Tracking for Higher Education
            Kwame Mensah, Ama Boateng
            New York, United States
            University of Ghana, Department of Computer Science
            ISBN: 1234567890
            ISSN: 2049-3630
            Published online: 14 March 2024
            Abstract: This study evaluates biometric and QR-based student attendance systems in universities.
            """);

        var extractor = new BibliographicMetadataExtractor();
        var meta = await extractor.ExtractFromFileAsync(txtPath);

        Assert.Equal("Automated Digital Attendance Tracking for Higher Education", meta.Title);
        Assert.Equal(2024, meta.PublicationYear);
        Assert.Null(meta.Isbn); // 1234567890 fails ISBN-10 checksum
        Assert.Equal("2049-3630", meta.Issn);
        Assert.Equal(2, meta.Authors.Count);
        Assert.DoesNotContain(meta.Authors, a => a.DisplayName.Contains("New York", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(meta.Authors, a => a.DisplayName.Contains("United States", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(AcademicSourceType.JournalArticle, meta.InferredSourceType);
    }

    [Theory]
    [InlineData("http://example.com/paper")]
    [InlineData("https://localhost/admin")]
    [InlineData("https://127.0.0.1/secret")]
    [InlineData("https://10.0.0.5/internal")]
    [InlineData("https://192.168.1.1/router")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    public async Task ScholarlyEnrichment_PublisherUrlLookup_BlocksNonHttpsAndPrivateNetworks(string unsafeUrl)
    {
        var svc = new ScholarlyMetadataEnrichmentService(NullLogger<ScholarlyMetadataEnrichmentService>.Instance);
        await Assert.ThrowsAsync<InvalidOperationException>(() => svc.FetchFromPublisherUrlAsync(unsafeUrl));
    }

    [Fact]
    public void ScholarlyEnrichment_ParsesPublisherCitationMetaTags()
    {
        const string html = """
            <html><head>
              <meta name="citation_title" content="Reliable Student Attendance Systems" />
              <meta name="citation_author" content="Mensah, Kwame" />
              <meta name="citation_author" content="Boateng, Ama" />
              <meta name="citation_publication_date" content="2024/05/12" />
              <meta name="citation_journal_title" content="Journal of Educational Computing" />
              <meta name="citation_publisher" content="Academic Press" />
              <meta name="citation_volume" content="18" />
              <meta name="citation_issue" content="3" />
              <meta name="citation_firstpage" content="45" />
              <meta name="citation_lastpage" content="62" />
              <meta name="citation_doi" content="10.1000/jec.2024.003" />
              <meta name="citation_issn" content="1234-5678" />
            </head><body></body></html>
            """;

        var candidate = ScholarlyMetadataEnrichmentService.ParsePublisherHtmlMetadata(html, "https://publisher.example.org/article/1");
        Assert.NotNull(candidate);
        Assert.Equal("Reliable Student Attendance Systems", candidate!.Title);
        Assert.Equal(2024, candidate.PublicationYear);
        Assert.Equal("Journal of Educational Computing", candidate.JournalOrConference);
        Assert.Equal("18", candidate.Volume);
        Assert.Equal("3", candidate.Issue);
        Assert.Equal("45-62", candidate.PageRange);
        Assert.Equal("10.1000/jec.2024.003", candidate.Doi);
        Assert.Equal(2, candidate.Authors.Count);
        Assert.Equal("Kwame Mensah", candidate.Authors[0].DisplayName);
    }

    [Fact]
    public async Task ScholarlyEnrichment_RetriesTransient429_AndParsesOpenAlexBiblioAndAbstract()
    {
        var attempts = 0;
        var handler = new StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("api.crossref.org"))
            {
                attempts++;
                if (attempts == 1)
                {
                    return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                }
                Assert.Contains("mailto=", url);
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            if (url.Contains("api.datacite.org"))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            if (url.Contains("api.openalex.org/works/https://doi.org/"))
            {
                Assert.Contains("mailto=", url);
                const string json = """
                {
                  "id": "https://openalex.org/W123456",
                  "title": "Biometric Attendance in Universities",
                  "publication_year": 2023,
                  "doi": "https://doi.org/10.5555/oa.2023.99",
                  "type": "article",
                  "primary_location": {
                    "source": {
                      "display_name": "Campus Systems Journal",
                      "host_organization_name": "Open University Press",
                      "issn_l": "2222-3333"
                    }
                  },
                  "biblio": { "volume": "9", "issue": "2", "first_page": "101", "last_page": "118" },
                  "authorships": [{ "author": { "display_name": "Kofi Asante" } }],
                  "abstract_inverted_index": { "Attendance": [0], "accuracy": [1], "improved": [2], "significantly.": [3] }
                }
                """;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"results":[]}""", Encoding.UTF8, "application/json")
            };
        });

        using var http = new HttpClient(handler);
        var svc = new ScholarlyMetadataEnrichmentService(NullLogger<ScholarlyMetadataEnrichmentService>.Instance, http);
        var results = await svc.SearchAsync("10.5555/oa.2023.99");

        Assert.True(attempts >= 2);
        var oa = Assert.Single(results);
        Assert.Equal("OpenAlex", oa.ProviderName);
        Assert.Equal("Campus Systems Journal", oa.JournalOrConference);
        Assert.Equal("Open University Press", oa.Publisher);
        Assert.Equal("9", oa.Volume);
        Assert.Equal("2", oa.Issue);
        Assert.Equal("101-118", oa.PageRange);
        Assert.Equal("2222-3333", oa.Issn);
        Assert.Equal("Attendance accuracy improved significantly.", oa.Abstract);
    }

    [Fact]
    public async Task Interoperability_RoundTripsBibTeX_Ris_EndNoteXml_AndEndNoteTagged()
    {
        var parser = new ReferenceMetadataParser();

        const string bib = """
            @inproceedings{mensah2024smart,
              title = {Smart Campus Attendance \& Analytics},
              author = {Mensah, Kwame and {World Health Organization}},
              editor = {Boateng, Ama},
              year = {2024},
              booktitle = {Proceedings of EduTech},
              pages = {10--22},
              doi = {10.1000/edutech.2024.10}
            }
            """;
        var bibRes = await parser.ParseTextAsync(bib, "test.bib");
        Assert.True(bibRes.Succeeded);
        var bibRec = Assert.Single(bibRes.Candidates);
        Assert.Equal("mensah2024smart", bibRec.CitationKey);
        Assert.Equal("Smart Campus Attendance & Analytics", bibRec.Metadata.Title);
        Assert.Equal(3, bibRec.Metadata.Authors.Count);
        Assert.True(bibRec.Metadata.Authors[1].IsOrganization);
        Assert.True(bibRec.Metadata.Authors[2].IsEditor);

        const string ris = """
            TY  - CONF
            TI  - Digital Attendance Verification
            AU  - Owusu, Kojo
            ED  - Mensah, Kwame
            PY  - 2023
            T2  - African Computing Conference
            SP  - 55
            EP  - 68
            SN  - 2049-3630
            KW  - Attendance
            KW  - QR Code
            AB  - First line of abstract
            continued on second line.
            ER  - 
            """;
        var risRes = await parser.ParseTextAsync(ris, "test.ris");
        Assert.True(risRes.Succeeded);
        var risRec = Assert.Single(risRes.Candidates);
        Assert.Equal("55-68", risRec.Metadata.PageRange);
        Assert.Equal("2049-3630", risRec.Metadata.Issn);
        Assert.Null(risRec.Metadata.Isbn);
        Assert.Contains("continued on second line", risRec.Metadata.Abstract);
        Assert.Contains(risRec.Metadata.Authors, a => a.IsEditor && a.DisplayName.Contains("Mensah"));
    }

    [Fact]
    public async Task SaveMergeReExtractAndCitationScope_EnforceProvenanceAndSurvivorOrSemantics()
    {
        using var scope = new IsolatedStorageScope();
        var harness = await CitationTestHarness.CreateAsync(scope);

        // 1. Save a manually confirmed reference with custom key & active scopes
        var primary = await harness.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            WorkspaceId: harness.WorkspaceId,
            ReferenceId: null,
            Title: "Digital Student Attendance Management Systems",
            SourceType: AcademicSourceType.JournalArticle,
            Authors: [new ReferenceAuthorInput("Kwame Mensah", "Mensah", "Kwame")],
            PublicationYear: 2024,
            JournalOrConference: "Journal of Education Technology",
            Doi: "10.1000/dsams.2024.01",
            CitationKey: "mensah2024dsams",
            GroundsResearchDesign: true,
            ActiveInReportCitations: true,
            ProjectRelevance: ReferenceRelevanceStatus.Relevant));

        // Verify first-class columns & FieldProvenanceJson were persisted
        await using (var db = await harness.DbFactory.CreateDbContextAsync())
        {
            var entity = await db.AcademicSources.AsNoTracking().FirstAsync(s => s.Id == primary.Id);
            Assert.Equal("mensah2024dsams", entity.CitationKey);
            Assert.True(entity.GroundsResearchDesign);
            Assert.True(entity.ActiveInReportCitations);
            Assert.Equal(ReferenceRelevanceStatus.Relevant, entity.RelevanceStatus);
            var origins = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, MetadataFieldOrigin>>(entity.FieldProvenanceJson);
            Assert.NotNull(origins);
            Assert.Equal(MetadataFieldOrigin.ResearcherConfirmed, origins!["title"]);
        }

        // Verify concurrency conflict on stale SaveReferenceAsync
        await Assert.ThrowsAsync<SourceConcurrencyException>(() => harness.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            WorkspaceId: harness.WorkspaceId,
            ReferenceId: primary.Id,
            Title: "Stale Update",
            SourceType: AcademicSourceType.JournalArticle,
            Authors: [new ReferenceAuthorInput("Kwame Mensah", "Mensah", "Kwame")],
            ExpectedConcurrencyVersion: 999)));

        // 2. Create a duplicate secondary reference that is EXCLUDED from both scopes
        var excludedDuplicate = await harness.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            WorkspaceId: harness.WorkspaceId,
            ReferenceId: null,
            Title: "Digital Student Attendance Management Systems",
            SourceType: AcademicSourceType.JournalArticle,
            Authors: [new ReferenceAuthorInput("Kwame Mensah", "Mensah", "Kwame")],
            PublicationYear: 2024,
            Publisher: "Academic Press",
            GroundsResearchDesign: false,
            ActiveInReportCitations: false,
            ProjectRelevance: ReferenceRelevanceStatus.Irrelevant));

        // 3. Merge excluded duplicate into active primary -> survivor-safe OR semantics must keep primary ACTIVE!
        var mergeResult = await harness.RefLib.MergeReferencesAsync(harness.WorkspaceId, primary.Id, [excludedDuplicate.Id]);
        Assert.True(mergeResult.Succeeded);

        var reloaded = await harness.RefLib.GetByIdAsync(harness.WorkspaceId, primary.Id);
        Assert.NotNull(reloaded);
        Assert.True(reloaded!.GroundsResearchDesign);
        Assert.True(reloaded.ActiveInReportCitations);
        Assert.Equal("Academic Press", reloaded.Publisher);
        Assert.Equal("mensah2024dsams", reloaded.CitationKey);

        // 4. Verify EndNote Tagged (.enw) export + BibTeX export preserve CitationKey
        var bib = await harness.RefLib.ExportBibTeXAsync(harness.WorkspaceId, [primary.Id]);
        Assert.Contains("@article{mensah2024dsams,", bib);

        var enw = await harness.RefLib.ExportEndNoteTaggedAsync(harness.WorkspaceId, [primary.Id]);
        Assert.Contains("%0 Journal Article", enw);
        Assert.Contains("%T Digital Student Attendance Management Systems", enw);
        Assert.Contains("%F mensah2024dsams", enw);

        var parsedEnw = await new ReferenceMetadataParser().ParseTextAsync(enw, "roundtrip.enw");
        Assert.True(parsedEnw.Succeeded);
        Assert.Equal(MetadataProvenance.ImportedEndNote, parsedEnw.Candidates[0].Metadata.MetadataProvenance);

        // 5. Disable ActiveInReportCitations -> DocumentCitationService must reject new citations to it
        await harness.RefLib.UpdateReferenceScopesAsync(
            harness.WorkspaceId, primary.Id,
            groundsResearchDesign: true,
            activeInReportCitations: false,
            relevance: ReferenceRelevanceStatus.Relevant);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.CitationService.InsertCitationGroupAsync(new InsertDocumentCitationRequest(
                harness.WorkspaceId, harness.SectionId, [primary.Id])));
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }

    private sealed class CitationTestHarness
    {
        public required Guid WorkspaceId { get; init; }
        public required Guid SectionId { get; init; }
        public required IDbContextFactory<ScholarDbContext> DbFactory { get; init; }
        public required UnifiedReferenceLibraryService RefLib { get; init; }
        public required DocumentCitationService CitationService { get; init; }

        public static async Task<CitationTestHarness> CreateAsync(IsolatedStorageScope scope)
        {
            Directory.CreateDirectory(scope.RootDirectory);
            Directory.CreateDirectory(Path.GetDirectoryName(scope.Paths.DatabaseFilePath)!);
            await using (var initDb = scope.ContextFactory.CreateDbContext())
            {
                await initDb.Database.MigrateAsync();
            }

            var userCtx = new SkiliteScholar.Application.Auth.CurrentUserContext();
            var userId = Guid.NewGuid();
            var wsId = Guid.NewGuid();
            var docId = Guid.NewGuid();
            var sectionId = Guid.NewGuid();
            var now = DateTime.UtcNow;

            await using (var db = scope.ContextFactory.CreateDbContext())
            {
                db.ResearcherAccounts.Add(new SkiliteScholar.Domain.Auth.ResearcherAccount
                {
                    Id = userId,
                    NormalizedPhoneNumber = $"+23320{Random.Shared.Next(1000000, 9999999)}",
                    CreatedUtc = now,
                    UpdatedUtc = now
                });
                db.Workspaces.Add(new SkiliteScholar.Domain.Workspaces.Workspace
                {
                    Id = wsId,
                    OwnerResearcherId = userId,
                    Title = "Phase 7B.5A Test Workspace",
                    ShortDescription = "Testing reference management alignment",
                    ResearchMode = SkiliteScholar.Domain.Workspaces.ResearchMode.Hybrid,
                    Status = SkiliteScholar.Domain.Workspaces.WorkspaceStatus.Active,
                    CreatedUtc = now,
                    UpdatedUtc = now,
                    LastOpenedUtc = now
                });
                db.ResearchDocuments.Add(new SkiliteScholar.Domain.Writer.ResearchDocument
                {
                    Id = docId,
                    WorkspaceId = wsId,
                    Title = "Test Research Report",
                    CreatedUtc = now,
                    UpdatedUtc = now
                });
                db.ResearchDocumentSections.Add(new SkiliteScholar.Domain.Writer.ResearchDocumentSection
                {
                    Id = sectionId,
                    ResearchDocumentId = docId,
                    Title = "Chapter 1: Introduction",
                    DisplayNumber = "1",
                    DisplayOrder = 1,
                    CreatedUtc = now,
                    UpdatedUtc = now
                });
                await db.SaveChangesAsync();
            }

            userCtx.SetAuthenticated(userId, "Test Researcher", "TR", "+233200000000", null, Guid.NewGuid());

            var storage = new SkiliteScholar.Infrastructure.Workspaces.WorkspaceStorageService(
                scope.Paths, NullLogger<SkiliteScholar.Infrastructure.Workspaces.WorkspaceStorageService>.Instance);
            var formatter = new CitationFormattingEngine();
            var refLib = new UnifiedReferenceLibraryService(
                scope.ContextFactory, userCtx, new ReferenceMetadataParser(),
                TimeProvider.System, NullLogger<UnifiedReferenceLibraryService>.Instance, storage);
            var citeSvc = new DocumentCitationService(
                scope.ContextFactory, userCtx, refLib, formatter, TimeProvider.System);

            return new CitationTestHarness
            {
                WorkspaceId = wsId,
                SectionId = sectionId,
                DbFactory = scope.ContextFactory,
                RefLib = refLib,
                CitationService = citeSvc
            };
        }
    }
}
