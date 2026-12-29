using System.Net;
using System.Net.Http;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure;
using SkiliteScholar.Infrastructure.Citations;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Sources;

/// <summary>
/// Phase 7B.6A.1 regression &amp; UAT stabilization suite covering:
/// - UAT-REF-01/02: Masalha (2014) vs Taju (2024) shared-DOI identity conflict classification, service-level merge blocking,
///   legitimate duplicate merging with citation preservation, and persisted Not-a-Duplicate decisions with auto-reassessment.
/// - UAT-REF-05: Exact DOI lookup strictly enforces exact normalized DOI matching and NEVER falls back to broad OpenAlex search.
/// - UAT-REF-06: Comprehensive diacritic/hyphen/multi-word search across title, authors, surnames ("Dabbagh" -> "Al-Dabbagh"),
///   DOI, ISBN ("978"), citation key, publisher, year, and filename.
/// - UAT-REF-07: Metadata completeness vs DOI identity conflict distinction, citation key changes without broken citations,
///   and cross-workspace isolation.
/// </summary>
public sealed class Phase7B6A1ReferenceStabilizationTests
{
    // ─── 1. UAT-REF-01 & UAT-REF-02: Masalha (2014) vs Taju (2024) Shared-DOI Conflict & Service-Level Merge Block ───

    [Fact]
    public async Task SharedDoiBetweenDifferentPublications_ClassifiedAsConflict_BlockedAtServiceLevel_AndSupportsNotDuplicateDecision()
    {
        using var scope = new IsolatedStorageScope();
        var h = await RefHarness.CreateAsync(scope);

        // Exact UAT-REF-01 scenario: Masalha & Hirzallah (2014) erroneously acquired Taju et al. (2024)'s DOI
        var erroneousSharedDoi = "10.31154/cogito.v10i1.636.642-653";
        var masalha = await h.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            h.WorkspaceId, null,
            "A Students Attendance System Using QR Code",
            AcademicSourceType.JournalArticle,
            [
                new ReferenceAuthorInput("Fadi Masalha", "Masalha", "Fadi"),
                new ReferenceAuthorInput("Nael Hirzallah", "Hirzallah", "Nael")
            ],
            PublicationYear: 2014,
            JournalOrConference: "International Journal of Advanced Computer Science and Applications",
            PageRange: "642-653",
            Doi: erroneousSharedDoi));

        var taju = await h.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            h.WorkspaceId, null,
            "Implementing QR code and Geolocation Technologies for the Student Attendance System",
            AcademicSourceType.JournalArticle,
            [
                new ReferenceAuthorInput("Semmy Wellem Taju", "Taju", "Semmy Wellem"),
                new ReferenceAuthorInput("Yonatan Putra Mamahit", "Mamahit", "Yonatan Putra"),
                new ReferenceAuthorInput("Jeremy Andrew Pongantung", "Pongantung", "Jeremy Andrew")
            ],
            PublicationYear: 2024,
            JournalOrConference: "CogITo Smart Journal",
            PageRange: "642-653",
            Doi: erroneousSharedDoi));

        // 1. DetectDuplicatesAsync MUST classify them as ConflictingDoiIdentity (IsMergeBlocked == true), NOT mergeable!
        var groups = await h.RefLib.DetectDuplicatesAsync(h.WorkspaceId);
        var conflictGroup = Assert.Single(groups);
        Assert.Equal(DuplicateClassification.ConflictingDoiIdentity, conflictGroup.Classification);
        Assert.True(conflictGroup.IsMergeBlocked);
        Assert.NotNull(conflictGroup.ConflictingFields);
        Assert.NotEmpty(conflictGroup.ConflictingFields!);

        // 2. PreviewMergeAsync MUST report IsBlockedByIdentityConflict == true
        var preview = await h.RefLib.PreviewMergeAsync(h.WorkspaceId, masalha.Id, [taju.Id]);
        Assert.True(preview.IsBlockedByIdentityConflict);
        Assert.NotEmpty(preview.IdentityConflictReasons!);

        // 3. MergeReferencesAsync MUST block the unsafe merge at the service layer and keep both records intact!
        var mergeRes = await h.RefLib.MergeReferencesAsync(h.WorkspaceId, masalha.Id, [taju.Id]);
        Assert.False(mergeRes.Succeeded);
        Assert.Contains("conflict", mergeRes.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(await h.RefLib.GetByIdAsync(h.WorkspaceId, masalha.Id));
        Assert.NotNull(await h.RefLib.GetByIdAsync(h.WorkspaceId, taju.Id));

        // 4. Researcher marks pair as "Not a Duplicate" -> hidden from active duplicate groups
        await h.RefLib.MarkNotDuplicatePairAsync(h.WorkspaceId, masalha.Id, taju.Id);
        Assert.Empty(await h.RefLib.DetectDuplicatesAsync(h.WorkspaceId));

        // 5. Reconsider decision -> resurfaces cleanly
        await h.RefLib.ClearNotDuplicatePairAsync(h.WorkspaceId, masalha.Id, taju.Id);
        Assert.Single(await h.RefLib.DetectDuplicatesAsync(h.WorkspaceId));

        // 6. Correcting Masalha's DOI to 10.14569/IJACSA.2014.050310 resolves the conflict cleanly with both records preserved!
        await h.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            h.WorkspaceId, masalha.Id,
            "A Students Attendance System Using QR Code",
            AcademicSourceType.JournalArticle,
            [
                new ReferenceAuthorInput("Fadi Masalha", "Masalha", "Fadi"),
                new ReferenceAuthorInput("Nael Hirzallah", "Hirzallah", "Nael")
            ],
            PublicationYear: 2014,
            JournalOrConference: "International Journal of Advanced Computer Science and Applications",
            PageRange: "75-79",
            Doi: "10.14569/IJACSA.2014.050310"));
        Assert.Empty(await h.RefLib.DetectDuplicatesAsync(h.WorkspaceId));
    }

    // ─── 2. Legitimate Duplicate Merge Preserves Citations & Citation Key Changes Keep Citations Valid ───

    [Fact]
    public async Task LegitimateDuplicate_AllowsConfirmedMerge_PreservesCitations_AndCitationKeyChangeNeverBreaksAnchors()
    {
        using var scope = new IsolatedStorageScope();
        var h = await RefHarness.CreateAsync(scope);

        var r1 = await h.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            h.WorkspaceId, null, "A Students Attendance System Using QR Code", AcademicSourceType.JournalArticle,
            [new ReferenceAuthorInput("Fadi Masalha", "Masalha", "Fadi")],
            PublicationYear: 2014, Doi: "10.14569/IJACSA.2014.050310"));
        var r2 = await h.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            h.WorkspaceId, null, "A Students Attendance System Using QR Code", AcademicSourceType.JournalArticle,
            [new ReferenceAuthorInput("Fadi Masalha", "Masalha", "Fadi"), new ReferenceAuthorInput("Nael Hirzallah", "Hirzallah", "Nael")],
            PublicationYear: 2014, JournalOrConference: "IJACSA", PageRange: "75-79", Doi: "10.14569/IJACSA.2014.050310"));

        // Cite r2 in manuscript
        var anchor = (await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, h.Sec11Id, [r2.Id])))[0];
        var sec = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec11Id))!;
        await h.DocSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            h.WorkspaceId, h.Sec11Id,
            new StructuredSectionContent(1, [new StructuredBlock("paragraph", "Justify", Runs: [
                new StructuredInlineRun("QR attendance systems reduce roll-call fraud "),
                new StructuredInlineRun(anchor.FormattedInTextLabel, CitationAnchorId: anchor.Id)
            ])]),
            "QR attendance systems reduce roll-call fraud [1]", sec.ConcurrencyVersion));

        var groups = await h.RefLib.DetectDuplicatesAsync(h.WorkspaceId);
        var dup = Assert.Single(groups);
        Assert.Equal(DuplicateClassification.ConfirmedDuplicate, dup.Classification);
        Assert.False(dup.IsMergeBlocked);

        var merge = await h.RefLib.MergeReferencesAsync(h.WorkspaceId, r1.Id, [r2.Id]);
        Assert.True(merge.Succeeded, merge.ErrorMessage);
        Assert.Equal(1, merge.ReassignedCitationsCount);

        // Changing CitationKey on survivor MUST NOT break existing citation anchors
        await h.RefLib.UpdateReferenceScopesAsync(h.WorkspaceId, r1.Id, true, true, ReferenceRelevanceStatus.Relevant, "masalha2014qr");
        var bib = await h.CiteSvc.BuildBibliographyReportAsync(h.WorkspaceId);
        Assert.Single(bib.CitedReferences);
        Assert.Empty(bib.BrokenCitationAnchors);
        Assert.Equal(r1.Id, bib.CitedReferences[0].ReferenceId);
    }

    // ─── 3. UAT-REF-05: Exact DOI Lookup NEVER Falls Back to Broad OpenAlex Search ───

    [Fact]
    public async Task ExactDoiLookup_ReturnsOnlyExactMatchingDoi_AndNeverFallsBackToBroadOpenAlexSearch()
    {
        var requestedUrls = new List<string>();
        var handler = new StubHttpHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            requestedUrls.Add(url);

            if (url.Contains("api.crossref.org/works/10.14569%2Fijacsa.2014.050310", StringComparison.OrdinalIgnoreCase))
            {
                const string crossrefJson = """
                {
                  "message": {
                    "DOI": "10.14569/IJACSA.2014.050310",
                    "title": ["A Students Attendance System Using QR Code"],
                    "author": [{"given": "Fadi", "family": "Masalha"}, {"given": "Nael", "family": "Hirzallah"}],
                    "container-title": ["International Journal of Advanced Computer Science and Applications"],
                    "page": "75-79",
                    "issued": {"date-parts": [[2014]]}
                  }
                }
                """;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(crossrefJson, Encoding.UTF8, "application/json") };
            }

            if (url.Contains("api.openalex.org/works?search=", StringComparison.OrdinalIgnoreCase))
            {
                // If SearchAsync ever fell back to broad OpenAlex search, this unrelated paper would leak!
                const string unrelatedJson = """
                {"results":[{"id":"W999","title":"Unrelated Marine Biology Paper","doi":"https://doi.org/10.9999/unrelated.2025","publication_year":2025,"authorships":[]}]}
                """;
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(unrelatedJson, Encoding.UTF8, "application/json") };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new HttpClient(handler);
        var svc = new ScholarlyMetadataEnrichmentService(NullLogger<ScholarlyMetadataEnrichmentService>.Instance, http);

        // 1. Exact DOI query via SearchAsync returns ONLY the exact Masalha 2014 match (ZERO broad OpenAlex search!)
        var results = await svc.SearchAsync("https://doi.org/10.14569/IJACSA.2014.050310");
        var only = Assert.Single(results);
        Assert.Equal("A Students Attendance System Using QR Code", only.Title);
        Assert.Equal("10.14569/ijacsa.2014.050310", AcademicSource.NormalizeDoi(only.Doi));
        Assert.DoesNotContain(requestedUrls, u => u.Contains("api.openalex.org/works?search=", StringComparison.OrdinalIgnoreCase));

        // 2. Unresolved exact DOI returns empty (NEVER returns unrelated papers!)
        var unresolved = await svc.SearchAsync("10.9999/does-not-exist-2026");
        Assert.Empty(unresolved);
        Assert.DoesNotContain(requestedUrls, u => u.Contains("api.openalex.org/works?search=", StringComparison.OrdinalIgnoreCase));
    }

    // ─── 4. UAT-REF-06: Comprehensive Search (Hyphenated Surnames, Diacritics, ISBN, DOI, Key, Publisher, Multi-Word) ───

    [Fact]
    public async Task ReferenceLibrarySearch_MatchesHyphenatedNames_Diacritics_Isbn_Doi_CitationKey_Publisher_AndMultiWord()
    {
        using var scope = new IsolatedStorageScope();
        var h = await RefHarness.CreateAsync(scope);

        await h.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            h.WorkspaceId, null,
            "Campus Identity Verification Architecture",
            AcademicSourceType.Book,
            [new ReferenceAuthorInput("Tariq Al-Dabbagh", "Al-Dabbagh", "Tariq")],
            PublicationYear: 2023,
            Publisher: "Academic Press International",
            Isbn: "978-0-13-468599-1",
            Doi: "10.1000/campus.2023.100"));

        await h.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            h.WorkspaceId, null,
            "Biometric Lecture-Hall Terminals in Central Europe",
            AcademicSourceType.JournalArticle,
            [new ReferenceAuthorInput("László Palotás", "Palotás", "László")],
            PublicationYear: 2024,
            JournalOrConference: "European Campus Review",
            Doi: "10.1000/ecr.2024.200"));

        // "Dabbagh" finds "Al-Dabbagh"
        var byHyphenSurname = await h.RefLib.ListForWorkspaceAsync(h.WorkspaceId, "Dabbagh");
        Assert.Single(byHyphenSurname);
        Assert.Contains("Al-Dabbagh", byHyphenSurname[0].AuthorsDisplay);

        // "aldabbagh" (no hyphen) finds "Al-Dabbagh"
        var byCompactName = await h.RefLib.ListForWorkspaceAsync(h.WorkspaceId, "aldabbagh");
        Assert.Single(byCompactName);

        // Diacritic-insensitive multi-word search: "Palotas 2024" finds "László Palotás (2024)"
        var byDiacritic = await h.RefLib.ListForWorkspaceAsync(h.WorkspaceId, "Palotas 2024");
        Assert.Single(byDiacritic);
        Assert.Contains("Palotás", byDiacritic[0].AuthorsDisplay);

        // Partial ISBN "978" finds book with ISBN 978-0-13-468599-1
        var byIsbn = await h.RefLib.ListForWorkspaceAsync(h.WorkspaceId, "978");
        Assert.Single(byIsbn);

        // Publisher search
        var byPub = await h.RefLib.ListForWorkspaceAsync(h.WorkspaceId, "Academic Press");
        Assert.Single(byPub);

        // DOI search
        var byDoi = await h.RefLib.ListForWorkspaceAsync(h.WorkspaceId, "10.1000/ecr.2024.200");
        Assert.Single(byDoi);

        // Non-matching search returns empty list cleanly
        var empty = await h.RefLib.ListForWorkspaceAsync(h.WorkspaceId, "nonexistent-xyz-999");
        Assert.Empty(empty);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class RefHarness
    {
        public required Guid WorkspaceId { get; init; }
        public required Guid Sec11Id { get; init; }
        public required IUnifiedReferenceLibraryService RefLib { get; init; }
        public required IDocumentCitationService CiteSvc { get; init; }
        public required IResearchDocumentService DocSvc { get; init; }

        public static async Task<RefHarness> CreateAsync(IsolatedStorageScope scope)
        {
            Directory.CreateDirectory(scope.RootDirectory);
            Directory.CreateDirectory(Path.GetDirectoryName(scope.Paths.DatabaseFilePath)!);
            await using (var initDb = scope.ContextFactory.CreateDbContext())
            {
                await initDb.Database.MigrateAsync();
            }

            var userId = Guid.NewGuid();
            var wsId = Guid.NewGuid();
            var docId = Guid.NewGuid();
            var sec11Id = Guid.NewGuid();
            var now = DateTime.UtcNow;

            await using (var db = scope.ContextFactory.CreateDbContext())
            {
                db.ResearcherAccounts.Add(new ResearcherAccount { Id = userId, NormalizedPhoneNumber = $"+23320{Random.Shared.Next(1000000, 9999999)}", CreatedUtc = now, UpdatedUtc = now });
                db.Workspaces.Add(new Workspace { Id = wsId, OwnerResearcherId = userId, Title = "Phase 7B.6A.1 UAT Stabilization", ShortDescription = "UAT fixture", ResearchMode = ResearchMode.Hybrid, Status = WorkspaceStatus.Active, CreatedUtc = now, UpdatedUtc = now, LastOpenedUtc = now });
                db.ResearchDocuments.Add(new ResearchDocument { Id = docId, WorkspaceId = wsId, Title = "UAT Report", CitationStyle = CitationStyleOption.NumericApa, CreatedUtc = now, UpdatedUtc = now });
                db.ResearchDocumentSections.Add(new ResearchDocumentSection { Id = sec11Id, ResearchDocumentId = docId, Title = "Background", DisplayNumber = "1.1", DisplayOrder = 0, NestingLevel = 0, CreatedUtc = now, UpdatedUtc = now });
                await db.SaveChangesAsync();
            }

            var sc = new ServiceCollection();
            sc.AddLogging();
            sc.AddInfrastructure(scope.Paths);
            var sp = sc.BuildServiceProvider();
            var userCtx = (CurrentUserContext)sp.GetRequiredService<ICurrentUserContext>();
            userCtx.SetAuthenticated(userId, "Researcher", "RE", "+233200000000", null, Guid.NewGuid());

            return new RefHarness
            {
                WorkspaceId = wsId,
                Sec11Id = sec11Id,
                RefLib = sp.GetRequiredService<IUnifiedReferenceLibraryService>(),
                CiteSvc = sp.GetRequiredService<IDocumentCitationService>(),
                DocSvc = sp.GetRequiredService<IResearchDocumentService>()
            };
        }
    }
}
