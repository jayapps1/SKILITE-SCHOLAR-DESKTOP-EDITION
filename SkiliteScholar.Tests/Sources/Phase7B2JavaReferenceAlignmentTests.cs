using System.Text;
using System.Text.RegularExpressions;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Infrastructure.Citations;
using SkiliteScholar.Infrastructure.Sources;

namespace SkiliteScholar.Tests.Sources;

/// <summary>
/// Phase 7B.2 — Mandatory Java Web Reference Library Alignment tests.
/// Verifies 7-style citation formatting (parenthetical &amp; narrative), XXE-safe EndNote XML import,
/// Creative Commons licence URL title rejection, reference scopes/relevance/citation-key persistence,
/// and ReferencesCitationsView.xaml structural &amp; theme integrity.
/// </summary>
public sealed class Phase7B2JavaReferenceAlignmentTests : IDisposable
{
    private readonly string _tempDir;

    public Phase7B2JavaReferenceAlignmentTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"skilite-p7b2-java-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public async Task BibliographicExtractor_RejectsCreativeCommonsLicenceUrlAsTitle()
    {
        var txtPath = Path.Combine(_tempDir, "cc_licence_paper.txt");
        await File.WriteAllTextAsync(txtPath, string.Join('\n',
        [
            "https://creativecommons.org/licenses/by/4.0/",
            "Open access article distributed under the Creative Commons Attribution License",
            "Design of a Digital Student Attendance Management System for Universities",
            "Kwame Mensah, Akosua Boateng",
            "Journal of Software Engineering Education, Vol. 12, No. 3, 2024",
            "DOI: 10.1234/jsee.2024.099"
        ]), Encoding.UTF8);

        var extractor = new BibliographicMetadataExtractor();
        var meta = await extractor.ExtractFromFileAsync(txtPath);

        Assert.NotNull(meta.Title);
        Assert.DoesNotContain("creativecommons.org", meta.Title, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Design of a Digital Student Attendance Management System for Universities", meta.Title);
        Assert.Equal(2, meta.Authors.Count);
        Assert.Equal(2024, meta.PublicationYear);
    }

    [Fact]
    public void CitationFormattingEngine_SupportsAllSevenStylesWithParentheticalAndNarrativeInText()
    {
        var engine = new CitationFormattingEngine();
        var reference = new WorkspaceReferenceDto(
            Id: Guid.NewGuid(),
            WorkspaceId: Guid.NewGuid(),
            Title: "Digital Student Attendance Management in Universities",
            SourceType: AcademicSourceType.JournalArticle,
            PublicationYear: 2024,
            PublicationDate: null,
            JournalOrConference: "Journal of Academic Computing",
            Publisher: "Academic Press",
            Edition: null,
            Volume: "14",
            Issue: "2",
            PageRange: "45-62",
            Doi: "10.1234/jac.2024.014",
            Isbn: null,
            Issn: null,
            Url: null,
            AccessDate: null,
            Abstract: null,
            Keywords: null,
            Language: "English",
            Institution: null,
            MetadataProvenance: MetadataProvenance.Manual,
            VerificationStatus: EvidenceVerificationStatus.Verified,
            ProcessingStatus: DocumentProcessingStatus.ReadyForEmbedding,
            SemanticIndexingStatus: SemanticIndexingStatus.Indexed,
            HasAttachedDocument: true,
            IsEligibleForRagEvidence: true,
            CitationUsageCount: 1,
            Completeness: new ReferenceMetadataCompletenessDto(100, [], true),
            Authors:
            [
                new ReferenceAuthorDto(Guid.NewGuid(), "Kwame Mensah", "Mensah", "Kwame", false, false, 0),
                new ReferenceAuthorDto(Guid.NewGuid(), "Akosua Boateng", "Boateng", "Akosua", false, false, 1)
            ],
            CreatedUtc: DateTime.UtcNow,
            UpdatedUtc: DateTime.UtcNow,
            OriginalFileName: "mensah2024.pdf",
            CitationKey: "mensah2024digital");

        var items = new[] { (reference, (int?)1, (string?)null, (string?)"p. 48") };

        // APA 7th
        Assert.Equal("(Mensah & Boateng, 2024, p. 48)", engine.FormatInTextCitationGroup(CitationStyleOption.APA, items, isNarrative: false));
        Assert.Equal("Mensah and Boateng (2024, p. 48)", engine.FormatInTextCitationGroup(CitationStyleOption.APA, items, isNarrative: true));

        // Harvard
        Assert.Equal("(Mensah and Boateng, 2024, p. 48)", engine.FormatInTextCitationGroup(CitationStyleOption.Harvard, items, isNarrative: false));

        // Chicago Author-Date (no comma between author and year; omits "p." before plain page numbers)
        Assert.Equal("(Mensah and Boateng 2024, 48)", engine.FormatInTextCitationGroup(CitationStyleOption.Chicago, items, isNarrative: false));
        Assert.Equal("Mensah and Boateng (2024, 48)", engine.FormatInTextCitationGroup(CitationStyleOption.Chicago, items, isNarrative: true));
        Assert.Contains("Mensah, Kwame, and Akosua Boateng. 2024.", engine.FormatBibliographyEntry(CitationStyleOption.Chicago, reference));

        // MLA 9 (author + page, no year)
        Assert.Equal("(Mensah and Boateng p. 48)", engine.FormatInTextCitationGroup(CitationStyleOption.MLA, items, isNarrative: false));
        Assert.Equal("Mensah and Boateng (p. 48)", engine.FormatInTextCitationGroup(CitationStyleOption.MLA, items, isNarrative: true));
        Assert.Contains("vol. 14, no. 2, 2024, pp. 45-62.", engine.FormatBibliographyEntry(CitationStyleOption.MLA, reference));

        // IEEE, Vancouver, Custom Numbered
        Assert.Equal("[1, p. 48]", engine.FormatInTextCitationGroup(CitationStyleOption.IEEE, items));
        Assert.Equal("(1 p. 48)", engine.FormatInTextCitationGroup(CitationStyleOption.Vancouver, items));
        Assert.StartsWith("[1] Mensah, K., & Boateng, A. (2024).", engine.FormatBibliographyEntry(CitationStyleOption.Numbered, reference, 1));
    }

    [Fact]
    public async Task ReferenceMetadataParser_ParsesValidEndNoteXml_AndRejectsXxeDtdPayloads()
    {
        const string validXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <xml>
              <records>
                <record>
                  <ref-type name="Journal Article">17</ref-type>
                  <contributors>
                    <authors>
                      <author>Sunaryono, Dwi</author>
                      <author>Siswantoro, Joko</author>
                    </authors>
                  </contributors>
                  <titles>
                    <title>An Android Based Course Attendance System Using Face Recognition</title>
                    <secondary-title>Procedia Computer Science</secondary-title>
                  </titles>
                  <dates><year>2019</year></dates>
                  <volume>161</volume>
                  <pages>123-130</pages>
                  <electronic-resource-num>10.1016/j.procs.2019.11.127</electronic-resource-num>
                  <label>sunaryono2019android</label>
                </record>
              </records>
            </xml>
            """;

        var parser = new ReferenceMetadataParser();
        var parsed = await parser.ParseTextAsync(validXml, "endnote_xml");

        Assert.True(parsed.Succeeded);
        Assert.Equal("EndNote XML", parsed.FormatName);
        Assert.Single(parsed.Candidates);
        var meta = parsed.Candidates[0].Metadata;
        Assert.Equal("An Android Based Course Attendance System Using Face Recognition", meta.Title);
        Assert.Equal(2, meta.Authors.Count);
        Assert.Equal(2019, meta.PublicationYear);
        Assert.Equal("Procedia Computer Science", meta.JournalOrConference);
        Assert.Equal("10.1016/j.procs.2019.11.127", meta.Doi);
        Assert.Equal("sunaryono2019android", parsed.Candidates[0].CitationKey);

        // XXE DTD security check
        const string xxeXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE foo [ <!ENTITY xxe SYSTEM "file:///C:/Windows/win.ini"> ]>
            <xml><records><record><titles><title>&xxe;</title></titles></record></records></xml>
            """;
        var xxeResult = await parser.ParseTextAsync(xxeXml, "endnote_xml");
        Assert.False(xxeResult.Succeeded);
    }

    [Fact]
    public void ReferenceScopeMetadata_PersistsScopesRelevanceAndCitationKeyWithoutPollutingUserTags()
    {
        var source = new AcademicSource
        {
            Id = Guid.NewGuid(),
            Title = "An Android Based Course Attendance System",
            PublicationYear = 2019,
            Authors = [new AcademicAuthor { DisplayName = "Dwi Sunaryono", FamilyName = "Sunaryono", GivenName = "Dwi", DisplayOrder = 0 }]
        };

        var defaultKey = ReferenceScopeMetadata.GenerateDefaultCitationKey(source);
        Assert.Equal("sunaryono2019android", defaultKey);

        var sysTags = ReferenceScopeMetadata.BuildSystemTags(
            source.Id,
            citationKey: "sunaryono2019face",
            groundsResearchDesign: true,
            activeInReportCitations: false,
            relevance: ReferenceRelevanceStatus.Relevant);

        source.Tags.AddRange(sysTags);
        source.Tags.Add(new SourceTag { Id = Guid.NewGuid(), AcademicSourceId = source.Id, Name = "attendance", NormalizedName = "attendance" });

        var read = ReferenceScopeMetadata.ReadFromSource(source);
        Assert.Equal("sunaryono2019face", read.CitationKey);
        Assert.True(read.GroundsResearchDesign);
        Assert.False(read.ActiveInReportCitations);
        Assert.Equal(ReferenceRelevanceStatus.Relevant, read.Relevance);

        var userTags = ReferenceScopeMetadata.FilterUserTags(source.Tags.Select(t => t.Name));
        Assert.Single(userTags);
        Assert.Equal("attendance", userTags[0]);
    }

    [Fact]
    public void ReferencesCitationsViewXaml_ContainsJavaAlignedMetricsReviewDialogAndZeroHardcodedHexes()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SkiliteScholar.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);

        var xaml = File.ReadAllText(Path.Combine(dir!.FullName, "SkiliteScholar.Desktop", "Views", "Pages", "ReferencesCitationsView.xaml"));

        Assert.DoesNotMatch(new Regex(@"#[0-9A-Fa-f]{6,8}\b"), xaml);
        Assert.Contains("TotalReferencesCount", xaml);
        Assert.Contains("ActiveResearchDesignCount", xaml);
        Assert.Contains("ActiveReportCitationsCount", xaml);
        Assert.Contains("NeedsMetadataReviewCount", xaml);
        Assert.Contains("IsReviewDialogOpen", xaml);
        Assert.Contains("CompareMetadataForSelectedCommand", xaml);
        Assert.Contains("ApplyAllAvailableMetadataProposalCommand", xaml);
        Assert.Contains("SaveReviewDialogCommand", xaml);
        Assert.Contains("BulkRescanAllPdfsCommand", xaml);
        Assert.Contains("ExportEndNoteXmlCommand", xaml);
        Assert.Contains("ExportSelectedReferenceCommand", xaml);
        Assert.Contains("EditGroundsResearchDesign", xaml);
        Assert.Contains("EditActiveInReportCitations", xaml);
        Assert.Contains("EditProjectRelevance", xaml);
        Assert.Contains("EditCitationKey", xaml);
    }
}
