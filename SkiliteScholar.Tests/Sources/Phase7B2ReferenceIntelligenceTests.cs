using System.Net;
using System.Net.Http;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Infrastructure.Citations;
using SkiliteScholar.Infrastructure.Sources;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace SkiliteScholar.Tests.Sources;

/// <summary>
/// Phase 7B.2 — Academic Reference Intelligence, Metadata Extraction, Chunking,
/// Paste BibTeX/RIS/Formatted Citations, DataCite/Crossref DOI Lookup, and Safe Repair Tests.
/// </summary>
public sealed class Phase7B2ReferenceIntelligenceTests : IDisposable
{
    private readonly string _tempDir;

    public Phase7B2ReferenceIntelligenceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"skilite-p7b2-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public async Task BibliographicExtractor_ExtractsMultipleAuthorsVenueYearDoiAndJournalType_FromMultiAuthorPdf()
    {
        var pdfPath = CreatePdf("attendance_journal.pdf",
            [
                "Procedia Computer Science 161 (2019) 123-130",
                "An Android Based Course Attendance System Using Face Recognition",
                "Dwi Sunaryono1, Joko Siswantoro2, Radityo Anggoro3*",
                "Department of Informatics, Institut Teknologi Sepuluh Nopember, Indonesia",
                "DOI: 10.1016/j.procs.2019.11.127",
                "ISSN: 1877-0509",
                "Abstract: This paper presents an Android-based attendance system using face recognition to improve classroom verification.",
                "Keywords: attendance, face recognition, Android",
                "References",
                "[1] A. Smith, Prior Work, 2018. https://doi.org/10.1109/CITED.2018.9999999",
                "[2] B. Jones, Another Study, 2017. https://doi.org/10.1145/CITED.2017.8888888"
            ]);

        var extractor = new BibliographicMetadataExtractor();
        var meta = await extractor.ExtractFromFileAsync(pdfPath);

        Assert.Equal("An Android Based Course Attendance System Using Face Recognition", meta.Title);
        Assert.Equal(3, meta.Authors.Count);
        Assert.Equal("Dwi Sunaryono", meta.Authors[0].DisplayName);
        Assert.Equal("Joko Siswantoro", meta.Authors[1].DisplayName);
        Assert.Equal("Radityo Anggoro", meta.Authors[2].DisplayName);
        Assert.Equal(2019, meta.PublicationYear);
        Assert.Equal(AcademicSourceType.JournalArticle, meta.InferredSourceType);
        Assert.Contains("Procedia Computer Science", meta.JournalOrConference);
        Assert.Equal("1877-0509", meta.Issn);

        // Front-matter DOI is eligible for auto-proposal; reference-section DOIs are NOT!
        var eligible = meta.DoiCandidates.Where(d => d.IsEligibleForAutoProposal).ToList();
        Assert.Single(eligible);
        Assert.Equal("10.1016/j.procs.2019.11.127", eligible[0].NormalizedDoi);

        var refDois = meta.DoiCandidates.Where(d => d.Location == DoiCandidateLocation.ReferencesOrBibliography).ToList();
        Assert.Equal(2, refDois.Count);
        Assert.All(refDois, d => Assert.False(d.IsEligibleForAutoProposal));
    }

    [Fact]
    public async Task BibliographicExtractor_PreservesInternationalCompoundAndHyphenatedAuthors()
    {
        var txtPath = Path.Combine(_tempDir, "international_authors.txt");
        await File.WriteAllTextAsync(txtPath, string.Join('\n',
        [
            "International Conference on Software Engineering",
            "Evaluating Automated Attendance Verification Across University Campuses",
            "José García-López, Pieter van der Berg, Kwame Mensah",
            "Amina Al-Mansoor, Sarah O'Connor",
            "University of Accra, Ghana",
            "Copyright 2024 IEEE",
            "Abstract: We evaluate mobile attendance verification across five universities."
        ]), Encoding.UTF8);

        var extractor = new BibliographicMetadataExtractor();
        var meta = await extractor.ExtractFromFileAsync(txtPath);

        Assert.Equal(5, meta.Authors.Count);
        Assert.Equal("José García-López", meta.Authors[0].DisplayName);
        Assert.Equal("Pieter van der Berg", meta.Authors[1].DisplayName);
        Assert.Equal("van der Berg", meta.Authors[1].FamilyName);
        Assert.Equal("Kwame Mensah", meta.Authors[2].DisplayName);
        Assert.Equal("Amina Al-Mansoor", meta.Authors[3].DisplayName);
        Assert.Equal("Sarah O'Connor", meta.Authors[4].DisplayName);
        Assert.Equal(AcademicSourceType.ConferencePaper, meta.InferredSourceType);
        Assert.Equal(2024, meta.PublicationYear);
    }

    [Theory]
    [InlineData("ev-7a2da3bbb3214316863f18c02dd0529e", true)]
    [InlineData("ev-7a2da3bbb3214316863f18c02dd0529e.pdf", true)]
    [InlineData("rev-1-7a2da3bbb3214316863f18c02dd0529e.pdf", true)]
    [InlineData("7a2da3bb-b321-4316-863f-18c02dd0529e", true)]
    [InlineData("Digital Attendance System Survey.pdf", false)]
    public void IsInternalStorageIdentifier_DetectsInternalIdsWithoutFlaggingRealTitles(string value, bool expected)
    {
        Assert.Equal(expected, BibliographicMetadataExtractor.IsInternalStorageIdentifier(value));
    }

    [Theory]
    [InlineData("Windows", true)]
    [InlineData("Microsoft Word", true)]
    [InlineData("Lec2021", true)]
    [InlineData("user123", true)]
    [InlineData("ev-7a2da3bbb3214316863f18c02dd0529e", true)]
    [InlineData("admin@university.edu", true)]
    [InlineData("Dwi Sunaryono", false)]
    [InlineData("Kwame Boateng", false)]
    public void IsSuspiciousAuthorValue_RejectsContaminatedUsernamesAndIds(string author, bool expectedSuspicious)
    {
        var extractor = new BibliographicMetadataExtractor();
        Assert.Equal(expectedSuspicious, extractor.IsSuspiciousAuthorValue(author));
    }

    [Theory]
    [InlineData("Proceedings of the International Conference on Software Engineering", null, null, null, null, null, AcademicSourceType.ConferencePaper)]
    [InlineData("Journal of Systems and Software, Vol. 18, No. 3", "Journal of Systems and Software", null, "0164-1212", "18", "3", AcademicSourceType.JournalArticle)]
    [InlineData("Submitted in partial fulfillment of the Master's Thesis", null, null, null, null, null, AcademicSourceType.Thesis)]
    [InlineData("Doctoral Dissertation in Computer Science", null, null, null, null, null, AcademicSourceType.Dissertation)]
    [InlineData("Technical Report TR-2024-09", null, null, null, null, null, AcademicSourceType.TechnicalReport)]
    [InlineData("Ministry of Education National Digital Policy", null, null, null, null, null, AcademicSourceType.GovernmentReport)]
    [InlineData("ISO/IEC 25010 Software Quality Model", null, null, null, null, null, AcademicSourceType.Standard)]
    [InlineData("Chapter 4: Biometric Systems. Edited by K. Smith. ISBN 978-0-12-345678-9", null, "978-0-12-345678-9", null, null, null, AcademicSourceType.BookChapter)]
    [InlineData("Software Architecture Principles. ISBN 978-0-12-345678-9", null, "978-0-12-345678-9", null, null, null, AcademicSourceType.Book)]
    [InlineData("Unclassified informal notes without venue or identifiers.", null, null, null, null, null, AcademicSourceType.Other)]
    public void ClassifySourceType_UsesEvidenceWithoutBlindlyDefaultingToJournalArticle(
        string frontMatter, string? venue, string? isbn, string? issn, string? vol, string? issue, AcademicSourceType expected)
    {
        var actual = BibliographicMetadataExtractor.ClassifySourceType(frontMatter, venue, isbn, issn, vol, issue);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void DocumentChunkingEngine_DoesNotExplodeIntoThousandsOfChunksOnOversizedPages()
    {
        // Reproduces the exact 2,726 / 3,022 chunk defect: 10 PDF pages, each ~3,200 chars as a single paragraph.
        var sentence = "Digital student attendance management systems improve institutional accountability and reduce manual reporting errors. ";
        var pageText = string.Concat(Enumerable.Repeat(sentence, 28)); // ~3,300 chars per page
        var segments = Enumerable.Range(1, 10)
            .Select(p => new ExtractedTextSegment(pageText, PageNumber: p, LocationLabel: $"Page {p}", RelevantHeading: null))
            .ToList();

        var chunks = DocumentChunkingEngine.ChunkSegments(segments, DocumentChunkingOptions.Default);

        // Before Phase 7B.2 fix, this produced ~3,000 chunks (1-char tail stepping!).
        // After fix, 10 pages × ~3,300 chars with 2,000-char target & 300-char overlap should be ~20 chunks!
        Assert.InRange(chunks.Count, 15, 35);
        Assert.All(chunks, c =>
        {
            Assert.Equal(DocumentChunkingEngine.DefaultConfigVersion, c.ChunkingConfigVersion);
            Assert.NotNull(c.PageNumber);
            Assert.True(c.Text.Length >= 80, $"Unexpected tiny tail fragment: {c.Text.Length} chars");
        });
        // Verify sequential ordering and zero consecutive duplicate chunks.
        for (var i = 0; i < chunks.Count; i++)
        {
            Assert.Equal(i, chunks[i].ChunkOrder);
            if (i > 0) Assert.NotEqual(chunks[i - 1].ContentHash, chunks[i].ContentHash);
        }
    }

    [Fact]
    public async Task ReferenceMetadataParser_ParsesPastedBibTexWithMultipleEntriesUnicodeAndPartialMalformedResilience()
    {
        var bib = """
                  @article{sunaryono2019android,
                    title = {{An Android Based Course Attendance System Using Face Recognition}},
                    author = {Sunaryono, Dwi and Siswantoro, Joko and Anggoro, Radityo},
                    journal = {Procedia Computer Science},
                    volume = {161},
                    pages = {123--130},
                    year = {2019},
                    doi = {10.1016/j.procs.2019.11.127}
                  }
                  @misc{malformed_without_comma}
                  @inproceedings{garcia2024campus,
                    title = {Campus Attendance Analytics},
                    author = {Garc{\'i}a, Jos{\'e} and {World Education Organization}},
                    booktitle = {IEEE ICSE},
                    year = {2024}
                  }
                  """;

        var parser = new ReferenceMetadataParser();
        var result = await parser.ParseTextAsync(bib);

        Assert.True(result.Succeeded);
        Assert.Equal("BibTeX", result.FormatName);
        Assert.Equal(2, result.Candidates.Count);
        Assert.Equal(3, result.Candidates[0].Metadata.Authors.Count);
        Assert.Equal("Procedia Computer Science", result.Candidates[0].Metadata.JournalOrConference);
        Assert.Equal(2019, result.Candidates[0].Metadata.PublicationYear);
        Assert.Equal(AcademicSourceType.ConferencePaper, result.Candidates[1].Metadata.SourceType);
    }

    [Fact]
    public async Task ReferenceMetadataParser_ParsesPastedRisWithRepeatedAuthors()
    {
        var ris = """
                  TY  - JOUR
                  TI  - Digital Attendance Tracking in Universities
                  AU  - Mensah, Kwame
                  AU  - Boateng, Akosua
                  JO  - Journal of Academic Computing
                  PY  - 2023
                  VL  - 12
                  IS  - 4
                  SP  - 45
                  EP  - 60
                  DO  - 10.1234/jac.2023.012
                  ER  -
                  """;

        var parser = new ReferenceMetadataParser();
        var result = await parser.ParseTextAsync(ris);

        Assert.True(result.Succeeded);
        Assert.Equal("RIS", result.FormatName);
        Assert.Single(result.Candidates);
        var meta = result.Candidates[0].Metadata;
        Assert.Equal("Digital Attendance Tracking in Universities", meta.Title);
        Assert.Equal(2, meta.Authors.Count);
        Assert.Equal(2023, meta.PublicationYear);
        Assert.Equal("45-60", meta.PageRange);
        Assert.Equal("10.1234/jac.2023.012", meta.Doi);
    }

    [Fact]
    public async Task ReferenceMetadataParser_ParsesPastedApaAndIeeeFormattedCitations()
    {
        var pasted = """
                     1. Mensah, K., & Boateng, A. (2023). Digital attendance management in higher education. Journal of Educational Technology, 14(2), 45-62. https://doi.org/10.1234/jet.2023.014
                     [2] D. Sunaryono and J. Siswantoro, "An Android Based Course Attendance System Using Face Recognition," Procedia Computer Science, vol. 161, pp. 123-130, 2019.
                     """;

        var parser = new ReferenceMetadataParser();
        var result = await parser.ParseTextAsync(pasted);

        Assert.True(result.Succeeded);
        Assert.Equal("Formatted Citation", result.FormatName);
        Assert.Equal(2, result.Candidates.Count);

        var apa = result.Candidates[0].Metadata;
        Assert.Equal("Digital attendance management in higher education", apa.Title);
        Assert.Equal(2023, apa.PublicationYear);
        Assert.Equal(2, apa.Authors.Count);
        Assert.Equal("10.1234/jet.2023.014", apa.Doi);
        Assert.Equal("14", apa.Volume);
        Assert.Equal("2", apa.Issue);
        Assert.Equal("45-62", apa.PageRange);

        var ieee = result.Candidates[1].Metadata;
        Assert.Equal("An Android Based Course Attendance System Using Face Recognition", ieee.Title);
        Assert.Equal(2019, ieee.PublicationYear);
        Assert.Equal(2, ieee.Authors.Count);
        Assert.Equal("161", ieee.Volume);
        Assert.Equal("123-130", ieee.PageRange);
    }

    [Fact]
    public async Task ScholarlyMetadataEnrichmentService_ResolvesDataCiteDoiFallback_AndSurvivesOfflineFailure()
    {
        var handler = new StubHttpMessageHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            if (url.Contains("api.crossref.org/works/10.5281", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            if (url.Contains("api.datacite.org/dois/10.5281", StringComparison.OrdinalIgnoreCase))
            {
                const string json = """
                {
                  "data": {
                    "attributes": {
                      "titles": [{ "title": "University Attendance Dataset 2025" }],
                      "creators": [{ "givenName": "Kwame", "familyName": "Mensah" }],
                      "publicationYear": 2025,
                      "publisher": "Zenodo",
                      "url": "https://zenodo.org/record/12345",
                      "types": { "resourceTypeGeneral": "Dataset" }
                    }
                  }
                }
                """;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            }
            throw new HttpRequestException("Simulated offline network.");
        });

        using var http = new HttpClient(handler);
        var service = new ScholarlyMetadataEnrichmentService(NullLogger<ScholarlyMetadataEnrichmentService>.Instance, http);

        var dataCiteMatches = await service.SearchAsync("10.5281/zenodo.12345");
        Assert.Single(dataCiteMatches);
        Assert.Equal("DataCite", dataCiteMatches[0].ProviderName);
        Assert.Equal("University Attendance Dataset 2025", dataCiteMatches[0].Title);
        Assert.Equal(AcademicSourceType.Dataset, dataCiteMatches[0].SourceType);
        Assert.Equal(2025, dataCiteMatches[0].PublicationYear);

        // Offline resilience: returns empty list without throwing.
        var offlineMatches = await service.SearchAsync("Nonexistent offline query");
        Assert.Empty(offlineMatches);
    }

    [Fact]
    public void SourcesEvidenceViewXaml_ExposesPhase7B2PasteDoiRepairAndExportControls()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SkiliteScholar.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);

        var xaml = File.ReadAllText(Path.Combine(dir!.FullName, "SkiliteScholar.Desktop", "Views", "Pages", "SourcesEvidenceView.xaml"));
        Assert.Contains("TogglePasteOrDoiImportCommand", xaml);
        Assert.Contains("LookupDoiOrTitleCommand", xaml);
        Assert.Contains("PreviewPastedCitationsCommand", xaml);
        Assert.Contains("ReExtractSelectedSourceMetadataCommand", xaml);
        Assert.Contains("LookupMetadataForSelectedSourceCommand", xaml);
        Assert.Contains("ExportBibTexCommand", xaml);
        Assert.Contains("ExportRisCommand", xaml);
        Assert.Contains("CopyFormattedCitationCommand", xaml);
    }

    private string CreatePdf(string fileName, IReadOnlyList<string> lines)
    {
        var path = Path.Combine(_tempDir, fileName);
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(595, 842);
        var y = 780.0;
        foreach (var line in lines)
        {
            page.AddText(line, 11, new PdfPoint(50, y), font);
            y -= 20;
            if (y < 60)
            {
                page = builder.AddPage(595, 842);
                y = 780.0;
            }
        }
        File.WriteAllBytes(path, builder.Build());
        return path;
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}
