using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure;
using SkiliteScholar.Infrastructure.Citations;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Sources;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Citations;

/// <summary>
/// Phase 7B.6A.3 automated regression &amp; acceptance suite for the hybrid AI Citation Finder:
/// - Cases A-E from practical researcher UAT (banner titles, conflicting stored DOIs, DOI suffix != printed pages,
///   wrong PDF author metadata "Graham Douglas", and mononymous + 5-author recovery "Winanti").
/// - Standard Verification zero-AI guarantee.
/// - AI strict JSON schema validation, prompt-injection isolation, and fabricated-DOI rejection.
/// - Researcher-confirmed field provenance protection, optimistic concurrency rejection, and citation anchor preservation.
/// - Reviewable batch investigation with cancellation and zero auto-apply.
/// - Deterministic BibTeX and RIS preview generation from verified structured metadata.
/// </summary>
public sealed class Phase7B6A3AiCitationFinderTests
{
    // ─── Case A: Banner Title ("Eurasian J. Sci. Eng., 2024, 10(3), 136-145") -> Clean Title + Discrepancy Preservation ───

    [Fact]
    public async Task CaseA_BannerTitle_FlaggedInvalidInQuality_AndRecoveredViaAiAssistedEvidenceWithDiscrepancyNotes()
    {
        using var scope = new IsolatedStorageScope();
        var fakeEnrichment = new FakeEnrichmentService();
        var fakeAi = new FakeAiGenerationService("""
            {
              "proposedTitle": "A Review of Students Attendance Management Systems",
              "candidateAuthors": ["Yousif Al-Dabbagh", "Ali Al-Samarraie"],
              "publicationType": "JournalArticle",
              "publicationYear": 2024,
              "evidenceBackedDois": ["10.23918/eajse.v10i3p13"],
              "evidenceBackedIsbns": [],
              "searchQueries": ["A Review of Students Attendance Management Systems"],
              "conflictingFields": ["title: stored title is a journal citation banner"],
              "uncertaintyIndicators": ["issue year vs online publication date"],
              "reasoningSummary": "Front-matter identifies the article title and DOI 10.23918/eajse.v10i3p13."
            }
            """);

        fakeEnrichment.ExactDoiMap["10.23918/eajse.v10i3p13"] = new ScholarlyMetadataCandidateDto(
            "Crossref",
            "A Review of Students Attendance Management Systems",
            AcademicSourceType.JournalArticle,
            [
                new ReferenceAuthorInput("Yousif Al-Dabbagh", "Al-Dabbagh", "Yousif"),
                new ReferenceAuthorInput("Ali Al-Samarraie", "Al-Samarraie", "Ali")
            ],
            2024,
            "Eurasian Journal of Science and Engineering",
            "Tishk International University",
            "10",
            "3",
            "136-145",
            "10.23918/eajse.v10i3p13",
            null,
            null,
            "https://doi.org/10.23918/eajse.v10i3p13",
            null,
            0.96);

        var h = await FinderHarness.CreateAsync(scope, fakeEnrichment, fakeAi);

        // Save reference with the exact Case A contaminated banner title
        var saved = await h.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            h.WorkspaceId, null,
            "Eurasian J. Sci. Eng., 2024, 10(3), 136-145",
            AcademicSourceType.JournalArticle,
            [],
            PublicationYear: 2023,
            Doi: "10.23918/eajse.v10i3p13"));

        // Quality assessment MUST flag the journal citation banner title as Invalid (not citation-ready!)
        var quality = h.IdentityService.AssessQuality(
            saved.Title, [], saved.PublicationYear, saved.JournalOrConference, saved.Publisher,
            saved.Doi, saved.Url, saved.PageRange, saved.SourceType, new Dictionary<string, MetadataFieldOrigin>());
        Assert.Equal(CitationReadinessStatus.Invalid, quality.Status);
        Assert.False(quality.IsCitationReady);

        // Run AI-Assisted Verification
        var result = await h.Finder.InvestigateReferenceAsync(new CitationInvestigationRequest(
            h.WorkspaceId, saved.Id, CitationInvestigationMode.AiAssistedVerification));

        Assert.True(result.Succeeded);
        Assert.True(result.UsedAi);
        Assert.NotNull(result.AiAnalysis);
        Assert.True(result.AiAnalysis!.IsValidSchema);
        Assert.NotNull(result.RecommendedCandidate);
        Assert.Equal("A Review of Students Attendance Management Systems", result.RecommendedCandidate!.Candidate.Title);
        Assert.Equal("10.23918/eajse.v10i3p13", result.RecommendedCandidate.ReturnedDoi);
        Assert.Contains(result.DiscrepancyNotes, n => n.Contains("banner", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(result.RecommendedProposal);
        Assert.Contains("A Review of Students Attendance Management Systems", result.BibTeXPreview);
        Assert.Contains("10.23918/eajse.v10i3p13", result.BibTeXPreview);
    }

    // ─── Case B: Masalha & Hirzallah (2014) Holding Taju (2024)'s Wrong DOI -> Conflict Flagged + Correct Paper Found ───

    [Fact]
    public async Task CaseB_WrongStoredDoi_FlagsExistingDoiConflict_DoesNotRecommendWrongPaper_AndFindsTrueMasalha2014Paper()
    {
        using var scope = new IsolatedStorageScope();
        var fakeEnrichment = new FakeEnrichmentService();
        var fakeAi = new FakeAiGenerationService("{}");

        var tajuDoi = "10.31154/cogito.v10i1.636.642-653";
        var masalhaDoi = "10.14569/IJACSA.2014.050310";

        fakeEnrichment.ExactDoiMap[tajuDoi] = new ScholarlyMetadataCandidateDto(
            "Crossref",
            "Implementing QR code and Geolocation Technologies for the Student Attendance System",
            AcademicSourceType.JournalArticle,
            [
                new ReferenceAuthorInput("Semmy Wellem Taju", "Taju", "Semmy Wellem"),
                new ReferenceAuthorInput("Yonatan Putra Mamahit", "Mamahit", "Yonatan Putra"),
                new ReferenceAuthorInput("Jeremy Andrew Pongantung", "Pongantung", "Jeremy Andrew")
            ],
            2024, "CogITo Smart Journal", null, "10", "1", "221-232", tajuDoi, null, null, null, null, 0.99);

        fakeEnrichment.SearchResults.Add(new ScholarlyMetadataCandidateDto(
            "Crossref",
            "A Students Attendance System Using QR Code",
            AcademicSourceType.JournalArticle,
            [
                new ReferenceAuthorInput("Fadi Masalha", "Masalha", "Fadi"),
                new ReferenceAuthorInput("Nael Hirzallah", "Hirzallah", "Nael")
            ],
            2014, "International Journal of Advanced Computer Science and Applications", null, "5", "3", "75-79", masalhaDoi, null, null, null, null, 0.98));

        var h = await FinderHarness.CreateAsync(scope, fakeEnrichment, fakeAi);

        var masalha = await h.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            h.WorkspaceId, null,
            "A Students Attendance System Using QR Code",
            AcademicSourceType.JournalArticle,
            [
                new ReferenceAuthorInput("Fadi Masalha", "Masalha", "Fadi"),
                new ReferenceAuthorInput("Nael Hirzallah", "Hirzallah", "Nael")
            ],
            PublicationYear: 2014,
            PageRange: "642-653",
            Doi: tajuDoi));

        // Standard Verification (0 AI tokens!)
        var result = await h.Finder.InvestigateReferenceAsync(new CitationInvestigationRequest(
            h.WorkspaceId, masalha.Id, CitationInvestigationMode.StandardVerification));

        Assert.True(result.Succeeded);
        Assert.False(result.UsedAi);
        Assert.Equal(0, fakeAi.CallCount);
        Assert.Equal(0, result.AiInputTokens);
        Assert.Equal(0, result.AiOutputTokens);

        // MUST detect that the stored DOI belongs to a different publication!
        Assert.True(result.ExistingDoiConflict);
        Assert.Contains("DIFFERENT publication", result.ExistingDoiConflictExplanation!, StringComparison.OrdinalIgnoreCase);

        // MUST recommend the real Masalha (2014) paper (DOI 10.14569/IJACSA.2014.050310, pages 75-79), NEVER Taju (2024)!
        Assert.NotNull(result.RecommendedCandidate);
        Assert.Equal("A Students Attendance System Using QR Code", result.RecommendedCandidate!.Candidate.Title);
        Assert.Equal("10.14569/ijacsa.2014.050310", result.RecommendedCandidate.ReturnedDoi, ignoreCase: true);
        Assert.Equal("75-79", result.RecommendedCandidate.Candidate.PageRange);
    }

    // ─── Case C: Taju et al. (2024) DOI Suffix (642-653) != Printed Page Range (221-232) ───

    [Fact]
    public async Task CaseC_DoiSuffixDoesNotEqualPrintedPages_RecordsDiscrepancyAndNeverInfersPagesFromDoiSuffix()
    {
        using var scope = new IsolatedStorageScope();
        var fakeEnrichment = new FakeEnrichmentService();
        var tajuDoi = "10.31154/cogito.v10i1.636.642-653";

        fakeEnrichment.ExactDoiMap[tajuDoi] = new ScholarlyMetadataCandidateDto(
            "Crossref",
            "Implementing QR code and Geolocation Technologies for the Student Attendance System",
            AcademicSourceType.JournalArticle,
            [
                new ReferenceAuthorInput("Semmy Wellem Taju", "Taju", "Semmy Wellem"),
                new ReferenceAuthorInput("Yonatan Putra Mamahit", "Mamahit", "Yonatan Putra"),
                new ReferenceAuthorInput("Jeremy Andrew Pongantung", "Pongantung", "Jeremy Andrew")
            ],
            2024, "CogITo Smart Journal", null, "10", "1", "221-232", tajuDoi, null, null, null, null, 0.99);

        var h = await FinderHarness.CreateAsync(scope, fakeEnrichment, null);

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
            PageRange: "221-232",
            Doi: tajuDoi));

        var result = await h.Finder.InvestigateReferenceAsync(new CitationInvestigationRequest(
            h.WorkspaceId, taju.Id, CitationInvestigationMode.StandardVerification));

        Assert.True(result.Succeeded);
        Assert.False(result.ExistingDoiConflict);
        Assert.Equal(CitationMatchClassification.StronglyCorroboratedMatch, result.Classification);
        Assert.Contains(result.DiscrepancyNotes, n => n.Contains("642-653") && n.Contains("221-232"));
        Assert.Contains("pages     = {221-232}", result.BibTeXPreview);
        Assert.DoesNotContain("pages     = {642-653}", result.BibTeXPreview);
    }

    // ─── Case D: Hamzah et al. (2021) Wrong Author "Graham Douglas" + Missing Year -> 5 Authors + DOI Recovered ───

    [Fact]
    public async Task CaseD_CorruptedAuthorAndMissingYear_RecoveredToFiveAuthorsAnd2021Doi()
    {
        using var scope = new IsolatedStorageScope();
        var fakeEnrichment = new FakeEnrichmentService();
        var fakeAi = new FakeAiGenerationService("""
            {
              "proposedTitle": "Design and development of student attendance system using QR-Code for UiTM Cawangan Terengganu",
              "candidateAuthors": ["S. S. Hamzah", "U. F. Bahrin", "S. N. S. Yasin", "Z. D. Eri", "H. A. M. A. Majid"],
              "publicationType": "ConferencePaper",
              "publicationYear": 2021,
              "evidenceBackedDois": [],
              "evidenceBackedIsbns": [],
              "searchQueries": ["Design and development of student attendance system using QR-Code for UiTM Cawangan Terengganu Hamzah"],
              "conflictingFields": ["authors: Graham Douglas is not an author of the paper"],
              "uncertaintyIndicators": [],
              "reasoningSummary": "Extracted true title and five authors from conference paper metadata."
            }
            """);

        fakeEnrichment.SearchResults.Add(new ScholarlyMetadataCandidateDto(
            "Crossref",
            "Design and development of student attendance system using QR-Code for UiTM Cawangan Terengganu",
            AcademicSourceType.ConferencePaper,
            [
                new ReferenceAuthorInput("S. S. Hamzah", "Hamzah", "S. S."),
                new ReferenceAuthorInput("U. F. Bahrin", "Bahrin", "U. F."),
                new ReferenceAuthorInput("S. N. S. Yasin", "Yasin", "S. N. S."),
                new ReferenceAuthorInput("Z. D. Eri", "Eri", "Z. D."),
                new ReferenceAuthorInput("H. A. M. A. Majid", "Majid", "H. A. M. A.")
            ],
            2021,
            "IOP Conference Series: Materials Science and Engineering",
            "IOP Publishing",
            "1176",
            "1",
            "012031",
            "10.1088/1757-899X/1176/1/012031",
            null, null, null, null, 0.97));

        var h = await FinderHarness.CreateAsync(scope, fakeEnrichment, fakeAi);

        var hamzah = await h.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            h.WorkspaceId, null,
            "IOP Conference Series: Design and development of student attendance system using QR-Code for UiTM Cawangan Terengganu",
            AcademicSourceType.ConferencePaper,
            [new ReferenceAuthorInput("Graham Douglas", "Douglas", "Graham")],
            PublicationYear: null));

        var result = await h.Finder.InvestigateReferenceAsync(new CitationInvestigationRequest(
            h.WorkspaceId, hamzah.Id, CitationInvestigationMode.AiAssistedVerification));

        Assert.True(result.Succeeded);
        Assert.NotNull(result.RecommendedCandidate);
        Assert.Equal(5, result.RecommendedCandidate!.Candidate.Authors.Count);
        Assert.Equal(2021, result.RecommendedCandidate.Candidate.PublicationYear);
        Assert.Equal("10.1088/1757-899x/1176/1/012031", result.RecommendedCandidate.ReturnedDoi, ignoreCase: true);
    }

    // ─── Case E: Winanti et al. (2024) Mononymous Author + Incomplete 1-of-5 Author List Recovery ───

    [Fact]
    public async Task CaseE_MononymousAuthorWinanti_ExtractedLocallyAndRecoveredToFiveAuthorsInFinder()
    {
        // 1. Verify local BibliographicMetadataExtractor preserves mononymous author "Winanti" alongside multi-word co-authors
        using var scope = new IsolatedStorageScope();
        Directory.CreateDirectory(scope.RootDirectory);
        var txtPath = Path.Combine(scope.RootDirectory, "winanti_2024.txt");
        await File.WriteAllTextAsync(txtPath, """
            Integrating QR Code to e-Class System for Managing Attendance Lecture Services in Higher Education
            Winanti, Adi Nugroho, Budi Haryanto, Nana Supiana, Erick Fernando
            International Journal of Information Engineering and Electronic Business, Vol. 16, No. 4, 2024
            DOI: 10.5815/ijieeb.2024.04.06
            Abstract
            This study integrates QR code attendance tracking into an e-Class lecture management system.
            """);

        var extractor = new BibliographicMetadataExtractor();
        var extracted = await extractor.ExtractFromFileAsync(txtPath);
        Assert.Equal(5, extracted.Authors.Count);
        Assert.Contains(extracted.Authors, a => a.DisplayName == "Winanti" && a.FamilyName == "Winanti" && a.GivenName is null);
        Assert.Contains(extracted.Authors, a => a.DisplayName == "Adi Nugroho");
        Assert.Contains(extracted.Authors, a => a.DisplayName == "Erick Fernando");

        // 2. Verify Finder recovers all 5 authors + DOI + deterministic BibTeX/RIS
        var fakeEnrichment = new FakeEnrichmentService();
        fakeEnrichment.SearchResults.Add(new ScholarlyMetadataCandidateDto(
            "Crossref",
            "Integrating QR Code to e-Class System for Managing Attendance Lecture Services in Higher Education",
            AcademicSourceType.JournalArticle,
            [
                new ReferenceAuthorInput("Winanti", "Winanti", null),
                new ReferenceAuthorInput("Adi Nugroho", "Nugroho", "Adi"),
                new ReferenceAuthorInput("Budi Haryanto", "Haryanto", "Budi"),
                new ReferenceAuthorInput("Nana Supiana", "Supiana", "Nana"),
                new ReferenceAuthorInput("Erick Fernando", "Fernando", "Erick")
            ],
            2024,
            "International Journal of Information Engineering and Electronic Business",
            "MECS Press",
            "16", "4", "65-75",
            "10.5815/ijieeb.2024.04.06",
            null, null, null, null, 0.98));

        var h = await FinderHarness.CreateAsync(scope, fakeEnrichment, null);
        var incomplete = await h.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            h.WorkspaceId, null,
            "Integrating QR Code to e-Class System",
            AcademicSourceType.JournalArticle,
            [new ReferenceAuthorInput("Adi Nugroho", "Nugroho", "Adi")],
            PublicationYear: 2024));

        var result = await h.Finder.InvestigateReferenceAsync(new CitationInvestigationRequest(
            h.WorkspaceId, incomplete.Id, CitationInvestigationMode.StandardVerification));

        Assert.True(result.Succeeded);
        Assert.NotNull(result.RecommendedCandidate);
        Assert.Equal(5, result.RecommendedCandidate!.Candidate.Authors.Count);
        Assert.Contains(result.DiscrepancyNotes, n => n.Contains("5 author(s)", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("Winanti and Nugroho, Adi", result.BibTeXPreview);
        Assert.Contains("AU  - Winanti", result.RisPreview);
        Assert.Contains("DO  - 10.5815/ijieeb.2024.04.06", result.RisPreview);
    }

    // ─── Anti-Hallucination, Malformed JSON & Prompt-Injection Isolation ───

    [Fact]
    public async Task AiHallucinatedDoi_StrippedAndNeverQueried_AndMalformedJsonDegradesGracefully()
    {
        using var scope = new IsolatedStorageScope();
        var fakeEnrichment = new FakeEnrichmentService();
        var fakeAiWithHallucination = new FakeAiGenerationService("""
            {
              "proposedTitle": "Real Paper Title",
              "candidateAuthors": ["Jane Doe"],
              "publicationType": "JournalArticle",
              "publicationYear": 2024,
              "evidenceBackedDois": ["10.9999/hallucinated.doi.12345"],
              "evidenceBackedIsbns": ["978-0-00-000000-0"],
              "searchQueries": ["Real Paper Title Jane Doe"],
              "conflictingFields": [],
              "uncertaintyIndicators": [],
              "reasoningSummary": "Hallucinated DOI test."
            }
            """);

        var h = await FinderHarness.CreateAsync(scope, fakeEnrichment, fakeAiWithHallucination);
        var saved = await h.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            h.WorkspaceId, null,
            "Real Paper Title",
            AcademicSourceType.JournalArticle,
            [new ReferenceAuthorInput("Jane Doe", "Doe", "Jane")],
            PublicationYear: 2024));

        var res = await h.Finder.InvestigateReferenceAsync(new CitationInvestigationRequest(
            h.WorkspaceId, saved.Id, CitationInvestigationMode.AiAssistedVerification));

        Assert.True(res.Succeeded);
        Assert.NotNull(res.AiAnalysis);
        Assert.Empty(res.AiAnalysis!.EvidenceBackedDois);
        Assert.Contains("10.9999/hallucinated.doi.12345", res.AiAnalysis.RejectedHallucinatedIdentifiers);
        Assert.DoesNotContain("10.9999/hallucinated.doi.12345", fakeEnrichment.QueriedExactDois);

        // Prompt-injection isolation check
        Assert.Contains("<<<UNTRUSTED_DOCUMENT_DATA_START>>>", fakeAiWithHallucination.LastUserPrompt);
        Assert.Contains("<<<UNTRUSTED_DOCUMENT_DATA_END>>>", fakeAiWithHallucination.LastUserPrompt);

        // Malformed JSON fallback check
        var badJsonAi = new FakeAiGenerationService("Sure! Here is the citation: not valid json {{{");
        var h2 = await FinderHarness.CreateAsync(scope, fakeEnrichment, badJsonAi);
        var saved2 = await h2.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            h2.WorkspaceId, null, "Another Paper", AcademicSourceType.JournalArticle, [], 2023));
        var res2 = await h2.Finder.InvestigateReferenceAsync(new CitationInvestigationRequest(
            h2.WorkspaceId, saved2.Id, CitationInvestigationMode.AiAssistedVerification));

        Assert.True(res2.Succeeded);
        Assert.NotNull(res2.AiAnalysis);
        Assert.False(res2.AiAnalysis!.IsValidSchema);
        Assert.Contains(res2.Diagnostics, d => d.Contains("JSON schema validation", StringComparison.OrdinalIgnoreCase));
    }

    // ─── Provenance Protection, Concurrency Guard & Batch Zero Auto-Apply ───

    [Fact]
    public async Task BatchInvestigation_NeverAutoApplies_SupportsCancellation_AndStaleConcurrencyApplyIsRejected()
    {
        using var scope = new IsolatedStorageScope();
        var fakeEnrichment = new FakeEnrichmentService();
        fakeEnrichment.SearchResults.Add(new ScholarlyMetadataCandidateDto(
            "Crossref",
            "Verified Attendance Paper",
            AcademicSourceType.JournalArticle,
            [new ReferenceAuthorInput("Ada Lovelace", "Lovelace", "Ada")],
            2024, "Journal of Systems", "ACM", "12", "1", "10-20",
            "10.1145/1234567.1234568", null, null, null, null, 0.99));

        var h = await FinderHarness.CreateAsync(scope, fakeEnrichment, null);

        var r1 = await h.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            h.WorkspaceId, null,
            "Verified Attendance Paper",
            AcademicSourceType.JournalArticle,
            [new ReferenceAuthorInput("Ada Lovelace", "Lovelace", "Ada")],
            PublicationYear: null));

        // 1. Batch investigation MUST NOT auto-apply any metadata changes
        var batch = await h.Finder.InvestigateBatchAsync(
            h.WorkspaceId,
            BatchCitationInvestigationScope.NeedsMetadataReview,
            CitationInvestigationMode.StandardVerification);

        Assert.Equal(1, batch.TotalEvaluated);
        Assert.False(batch.WasCancelled);
        var reloadedBeforeApply = await h.RefLib.GetByIdAsync(h.WorkspaceId, r1.Id);
        Assert.Null(reloadedBeforeApply!.PublicationYear); // untouched!
        Assert.Null(reloadedBeforeApply.Doi); // untouched!

        // 2. Stale concurrency version MUST be rejected on ApplyInvestigationProposalAsync
        var proposal = batch.Items[0].Result.RecommendedProposal;
        Assert.NotNull(proposal);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            h.Finder.ApplyInvestigationProposalAsync(new ApplyMetadataReviewRequest(
                h.WorkspaceId,
                r1.Id,
                ExpectedConcurrencyVersion: proposal!.ExpectedConcurrencyVersion + 99,
                SelectedFieldValues: new Dictionary<string, string?> { ["doi"] = "10.1145/1234567.1234568" },
                ProposedAuthors: null,
                AppliedOrigin: MetadataFieldOrigin.ScholarlyProvider)));

        // 3. Valid concurrency version applies cleanly
        var applied = await h.Finder.ApplyInvestigationProposalAsync(new ApplyMetadataReviewRequest(
            h.WorkspaceId,
            r1.Id,
            ExpectedConcurrencyVersion: proposal.ExpectedConcurrencyVersion,
            SelectedFieldValues: new Dictionary<string, string?> { ["doi"] = "10.1145/1234567.1234568", ["year"] = "2024" },
            ProposedAuthors: null,
            AppliedOrigin: MetadataFieldOrigin.ScholarlyProvider,
            MarkAsResearcherConfirmed: true));

        Assert.Equal("10.1145/1234567.1234568", applied.Doi);
        Assert.Equal(2024, applied.PublicationYear);

        // 4. Cancellation check
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelledBatch = await h.Finder.InvestigateBatchAsync(
            h.WorkspaceId,
            BatchCitationInvestigationScope.AllWorkspaceReferences,
            CitationInvestigationMode.StandardVerification,
            ct: cts.Token);
        Assert.True(cancelledBatch.WasCancelled);
    }

    // ─── Test Doubles & Isolated Harness ───

    private sealed class FakeEnrichmentService : IScholarlyMetadataEnrichmentService
    {
        public Dictionary<string, ScholarlyMetadataCandidateDto> ExactDoiMap { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<ScholarlyMetadataCandidateDto> SearchResults { get; } = [];
        public List<string> QueriedExactDois { get; } = [];

        public Task<ScholarlyMetadataCandidateDto?> LookupExactDoiAsync(string doi, CancellationToken cancellationToken = default)
        {
            var norm = AcademicSource.NormalizeDoi(doi) ?? doi;
            QueriedExactDois.Add(norm);
            return Task.FromResult(ExactDoiMap.TryGetValue(norm, out var found) ? found : null);
        }

        public Task<IReadOnlyList<ScholarlyMetadataCandidateDto>> SearchAsync(string query, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyList<ScholarlyMetadataCandidateDto>>(SearchResults);
        }

        public Task<ScholarlyMetadataCandidateDto?> FetchFromPublisherUrlAsync(string url, CancellationToken cancellationToken = default) =>
            Task.FromResult<ScholarlyMetadataCandidateDto?>(null);
    }

    private sealed class FakeAiGenerationService(string jsonResponse) : IAiGenerationService
    {
        public int CallCount { get; private set; }
        public string LastUserPrompt { get; private set; } = string.Empty;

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
            CallCount++;
            LastUserPrompt = userPrompt;
            return Task.FromResult(new AiGenerationResponse(
                Succeeded: true,
                RequestId: Guid.NewGuid(),
                Content: jsonResponse,
                ProviderRequestId: "fake-req",
                ReturnedModelId: "fake-citation-model",
                InputTokens: 320,
                OutputTokens: 140,
                MeasurementKind: AiUsageMeasurementKind.Unavailable,
                EstimatedCostUsd: 0.001m,
                PricingNote: null,
                DurationMs: 25,
                ErrorCategory: AiErrorCategory.None,
                ErrorMessage: null,
                CompletedUtc: DateTime.UtcNow));
        }

        public Task<AiGenerationResponse> GenerateTextAsync(
            AiExecutionRouteOverride? routeOverride,
            string systemInstruction,
            string userPrompt,
            Guid? workspaceId = null,
            int? maxOutputTokens = null,
            float? temperature = null,
            bool expectJsonObject = false,
            CancellationToken cancellationToken = default) =>
            GenerateTextAsync(systemInstruction, userPrompt, workspaceId, routeOverride?.ModelId, maxOutputTokens, temperature, expectJsonObject, cancellationToken);

        public Task<AiGenerationResponse> GenerateTextAsync(
            AiExecutionRouteOverride? routeOverride,
            string systemInstruction,
            string userPrompt,
            IReadOnlyList<AiImageAttachment>? imageAttachments,
            Guid? workspaceId = null,
            int? maxOutputTokens = null,
            float? temperature = null,
            bool expectJsonObject = false,
            CancellationToken cancellationToken = default) =>
            GenerateTextAsync(systemInstruction, userPrompt, workspaceId, routeOverride?.ModelId, maxOutputTokens, temperature, expectJsonObject, cancellationToken);
    }

    private sealed class FinderHarness
    {
        public required Guid WorkspaceId { get; init; }
        public required IUnifiedReferenceLibraryService RefLib { get; init; }
        public required IBibliographicIdentityService IdentityService { get; init; }
        public required IScholarlyCitationFinderService Finder { get; init; }

        public static async Task<FinderHarness> CreateAsync(
            IsolatedStorageScope scope,
            IScholarlyMetadataEnrichmentService enrichment,
            IAiGenerationService? ai)
        {
            Directory.CreateDirectory(scope.RootDirectory);
            Directory.CreateDirectory(Path.GetDirectoryName(scope.Paths.DatabaseFilePath)!);
            await using (var initDb = scope.ContextFactory.CreateDbContext())
            {
                await initDb.Database.MigrateAsync();
            }

            var researcherId = Guid.NewGuid();
            var workspaceId = Guid.NewGuid();
            var now = DateTime.UtcNow;

            await using (var db = scope.ContextFactory.CreateDbContext())
            {
                db.ResearcherAccounts.Add(new ResearcherAccount
                {
                    Id = researcherId,
                    NormalizedPhoneNumber = $"+23320{Random.Shared.Next(1000000, 9999999)}",
                    CreatedUtc = now,
                    UpdatedUtc = now
                });
                db.Workspaces.Add(new Workspace
                {
                    Id = workspaceId,
                    OwnerResearcherId = researcherId,
                    Title = "Attendance System Citation Study",
                    ShortDescription = "Phase 7B.6A.3 fixture",
                    ResearchMode = ResearchMode.Hybrid,
                    Status = WorkspaceStatus.Active,
                    CreatedUtc = now,
                    UpdatedUtc = now,
                    LastOpenedUtc = now
                });
                await db.SaveChangesAsync();
            }

            var services = new ServiceCollection();
            services.AddLogging();
            services.AddInfrastructure(scope.Paths);
            var sp = services.BuildServiceProvider();

            var dbFactory = sp.GetRequiredService<IDbContextFactory<ScholarDbContext>>();
            var currentUser = (CurrentUserContext)sp.GetRequiredService<ICurrentUserContext>();
            currentUser.SetAuthenticated(researcherId, "Citation Tester", "CT", "+233200000001", null, Guid.NewGuid());

            var refLib = sp.GetRequiredService<IUnifiedReferenceLibraryService>();
            var reconciliation = sp.GetRequiredService<IReferenceReconciliationService>();
            var extractor = sp.GetRequiredService<IBibliographicMetadataExtractor>();
            var identity = sp.GetRequiredService<IBibliographicIdentityService>();
            var formatting = sp.GetRequiredService<ICitationFormattingEngine>();

            var finder = new ScholarlyCitationFinderService(
                dbFactory,
                currentUser,
                refLib,
                reconciliation,
                enrichment,
                extractor,
                identity,
                formatting,
                TimeProvider.System,
                NullLogger<ScholarlyCitationFinderService>.Instance,
                ai);

            return new FinderHarness
            {
                WorkspaceId = workspaceId,
                RefLib = refLib,
                IdentityService = identity,
                Finder = finder
            };
        }
    }
}
