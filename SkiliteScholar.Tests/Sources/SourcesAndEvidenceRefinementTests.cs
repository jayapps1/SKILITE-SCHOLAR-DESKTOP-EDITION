using System.Text.RegularExpressions;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Domain.Sources;

namespace SkiliteScholar.Tests.Sources;

/// <summary>
/// Phase 7B — Sources &amp; Evidence UI/UX Refinement automated tests.
/// Covers smart evidence category inference, safe PDF/DOCX promotion eligibility,
/// clean paginated local document reader formatting, APA citation previews,
/// human-readable filter/sort options, and SourcesEvidenceView.xaml structural integrity.
/// </summary>
public sealed class SourcesAndEvidenceRefinementTests
{
    [Theory]
    [InlineData("attendance-system-paper.pdf", ProjectEvidenceCategory.TechnicalDocumentation)]
    [InlineData("architecture-spec.docx", ProjectEvidenceCategory.TechnicalDocumentation)]
    [InlineData("README.md", ProjectEvidenceCategory.TechnicalDocumentation)]
    [InlineData("login-screen.png", ProjectEvidenceCategory.ApplicationScreenshot)]
    [InlineData("dashboard-capture.jpg", ProjectEvidenceCategory.ApplicationScreenshot)]
    [InlineData("er-diagram.svg", ProjectEvidenceCategory.SystemDiagram)]
    [InlineData("schema.sql", ProjectEvidenceCategory.DatabaseSchema)]
    [InlineData("benchmark-results.csv", ProjectEvidenceCategory.TestResult)]
    [InlineData("appsettings.json", ProjectEvidenceCategory.ConfigurationSample)]
    [InlineData("AttendanceController.cs", ProjectEvidenceCategory.SourceCode)]
    [InlineData("StudentService.java", ProjectEvidenceCategory.SourceCode)]
    [InlineData("analyzer.py", ProjectEvidenceCategory.SourceCode)]
    [InlineData("unknown.bin", ProjectEvidenceCategory.Other)]
    public void InferEvidenceCategory_AssignsExpectedCategory_AndNeverMisclassifiesPdfAsSourceCode(
        string fileName,
        ProjectEvidenceCategory expected)
    {
        var inferred = SourcesEvidenceUxHelpers.InferEvidenceCategory(fileName);
        Assert.Equal(expected, inferred);
        if (fileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            Assert.NotEqual(ProjectEvidenceCategory.SourceCode, inferred);
        }
    }

    [Theory]
    [InlineData(".pdf", true)]
    [InlineData("pdf", true)]
    [InlineData(".docx", true)]
    [InlineData(".txt", true)]
    [InlineData(".md", true)]
    [InlineData(".png", false)]
    [InlineData(".cs", false)]
    [InlineData(".sql", false)]
    [InlineData("", false)]
    public void IsPromotableToAcademicSource_IdentifiesDocumentExtensionsAccurately(string extension, bool expected)
    {
        Assert.Equal(expected, SourcesEvidenceUxHelpers.IsPromotableToAcademicSource(extension));
    }

    [Fact]
    public void FormatCleanReaderText_StripsExtractionMarkersByDefault_AndPreservesInRawMode()
    {
        var raw = "--- Page 1 ---\n[Line 1] Digital attendance systems reduce administrative latency.\n\n\n\n[Page 2]\n[Line 2] Empirical findings across universities show strong adoption.";

        var clean = SourcesEvidenceUxHelpers.FormatCleanReaderText(raw, showRawDiagnostics: false);
        Assert.DoesNotContain("--- Page 1 ---", clean);
        Assert.DoesNotContain("[Page 2]", clean);
        Assert.DoesNotContain("[Line 1]", clean);
        Assert.DoesNotContain("[Line 2]", clean);
        Assert.DoesNotContain("\n\n\n", clean);
        Assert.Contains("Digital attendance systems reduce administrative latency.", clean);
        Assert.Contains("Empirical findings across universities show strong adoption.", clean);

        var rawPreserved = SourcesEvidenceUxHelpers.FormatCleanReaderText(raw, showRawDiagnostics: true);
        Assert.Equal(raw, rawPreserved);
    }

    [Fact]
    public void BuildReaderPages_UsesLocationOffsetsWhenAvailable_AndFallsBackToCleanParagraphPages()
    {
        var fullText = "Page 1 content about attendance tracking. " +
                       "--- Page 2 ---\nPage 2 content about biometric verification.";
        var page2Offset = fullText.IndexOf("--- Page 2 ---", StringComparison.Ordinal);
        var locations = new List<DocumentLocationEntry>
        {
            new("Page 1", 1, null, 0),
            new("Page 2", 2, null, page2Offset)
        };

        var pages = SourcesEvidenceUxHelpers.BuildReaderPages(fullText, locations, showRawDiagnostics: false);
        Assert.Equal(2, pages.Count);
        Assert.Equal(1, pages[0].PageNumber);
        Assert.Contains("attendance tracking", pages[0].Content);
        Assert.Equal(2, pages[1].PageNumber);
        Assert.Contains("biometric verification", pages[1].Content);
        Assert.DoesNotContain("--- Page 2 ---", pages[1].Content);

        // Paragraph fallback for long text without location offsets
        var longText = string.Join("\n\n", Enumerable.Range(1, 20).Select(i => $"Paragraph {i}: " + new string('a', 260)));
        var fallbackPages = SourcesEvidenceUxHelpers.BuildReaderPages(longText, [], showRawDiagnostics: false);
        Assert.True(fallbackPages.Count >= 2);
        Assert.Equal("Page 1", fallbackPages[0].Label);
    }

    [Fact]
    public void FormatCitationPreview_ProducesReadableApaStyleReference()
    {
        var detail = new AcademicSourceDetailDto(
            Id: Guid.NewGuid(),
            WorkspaceId: Guid.NewGuid(),
            Title: "Digital Attendance Systems in Higher Education",
            PublicationYear: 2025,
            PublicationDate: null,
            SourceType: AcademicSourceType.JournalArticle,
            JournalOrConference: "Journal of Software Engineering Education",
            Publisher: "Academic Press",
            Edition: null,
            Volume: "14",
            Issue: "2",
            PageRange: "45-62",
            Doi: "10.1234/jsee.2025.014",
            Isbn: null,
            Issn: null,
            Url: null,
            Abstract: "An empirical study.",
            Keywords: null,
            Language: "English",
            Institution: null,
            AccessDate: null,
            UserNotes: null,
            MetadataProvenance: MetadataProvenance.Manual,
            ProcessingStatus: DocumentProcessingStatus.ReadyForEmbedding,
            ProcessingError: null,
            SemanticIndexingStatus: SemanticIndexingStatus.Indexed,
            LifecycleStatus: SourceLifecycleStatus.Active,
            CurrentRevisionId: null,
            IsCitedInDocuments: false,
            IsWorkspaceArchived: false,
            ConcurrencyVersion: 1,
            CreatedUtc: DateTime.UtcNow,
            UpdatedUtc: DateTime.UtcNow,
            ManagedFileFullPath: null,
            Authors:
            [
                new AcademicAuthorDto(Guid.NewGuid(), "Mensah, K.", "Mensah", "K.", false, 0),
                new AcademicAuthorDto(Guid.NewGuid(), "Boateng, A.", "Boateng", "A.", false, 1)
            ],
            Tags: ["attendance", "university"],
            Attachments: [],
            Revisions: [],
            CurrentExtractedDocument: null,
            CurrentChunkCount: 4);

        var citation = SourcesEvidenceUxHelpers.FormatCitationPreview(detail);
        Assert.Contains("Mensah, K., Boateng, A. (2025).", citation);
        Assert.Contains("Digital Attendance Systems in Higher Education.", citation);
        Assert.Contains("Journal of Software Engineering Education, 14(2), 45-62.", citation);
        Assert.Contains("https://doi.org/10.1234/jsee.2025.014", citation);
    }

    [Fact]
    public void HumanReadableDisplayOptions_CoverAllEnumsAndFriendlySortLabels()
    {
        var sortOptions = SourcesEvidenceUxHelpers.CreateSourceSortOptions();
        Assert.Contains(sortOptions, o => o.Value == "UpdatedDesc" && o.Label == "Recently Updated");
        Assert.Contains(sortOptions, o => o.Value == "TitleAsc" && o.Label == "Title (A–Z)");

        var typeFilters = SourcesEvidenceUxHelpers.CreateSourceTypeFilterOptions();
        Assert.Null(typeFilters[0].Value);
        Assert.Equal("All Source Types", typeFilters[0].Label);
        Assert.Equal(Enum.GetValues<AcademicSourceType>().Length + 1, typeFilters.Count);

        var evidenceFilters = SourcesEvidenceUxHelpers.CreateEvidenceCategoryFilterOptions();
        Assert.Null(evidenceFilters[0].Value);
        Assert.Equal("All Categories", evidenceFilters[0].Label);
        Assert.Equal(Enum.GetValues<ProjectEvidenceCategory>().Length + 1, evidenceFilters.Count);

        Assert.Equal("Full Text Ready", SourcesEvidenceUxHelpers.FormatProcessingStatus(DocumentProcessingStatus.ReadyForEmbedding));
        Assert.Equal("Reindex Needed", SourcesEvidenceUxHelpers.FormatSemanticStatus(SemanticIndexingStatus.Stale));
        Assert.Equal("Needs Review", SourcesEvidenceUxHelpers.FormatVerificationStatus(EvidenceVerificationStatus.NeedsReview));
    }

    [Fact]
    public void SourcesEvidenceViewXaml_FollowsPhase7BUxAndThemeIntegrityContracts()
    {
        var repoRoot = FindRepoRoot();
        var xamlPath = Path.Combine(repoRoot, "SkiliteScholar.Desktop", "Views", "Pages", "SourcesEvidenceView.xaml");
        Assert.True(File.Exists(xamlPath), $"Expected view at {xamlPath}");

        var xaml = File.ReadAllText(xamlPath);

        // No hardcoded hex colors in the view — must use Light/Dark theme tokens.
        Assert.DoesNotMatch(new Regex(@"#[0-9A-Fa-f]{6,8}\b"), xaml);

        // Read-only overview + explicit Edit Metadata toggle.
        Assert.Contains("BeginEditSourceMetadataCommand", xaml);
        Assert.Contains("IsSourceReadOnlyMode", xaml);
        Assert.Contains("IsEditingSourceMetadata", xaml);

        // Collapsible details panel & Clear Filters.
        Assert.Contains("ToggleDetailsPanelCommand", xaml);
        Assert.Contains("ClearSourceFiltersCommand", xaml);
        Assert.Contains("ClearEvidenceFiltersCommand", xaml);

        // Clean paginated local document reader with default PDF viewer & optional raw markers.
        Assert.Contains("PreviousReaderPageCommand", xaml);
        Assert.Contains("NextReaderPageCommand", xaml);
        Assert.Contains("ReaderZoomInCommand", xaml);
        Assert.Contains("SearchWithinReaderCommand", xaml);
        Assert.Contains("OpenOriginalSourceFileCommand", xaml);
        Assert.Contains("ShowRawExtractionDiagnostics", xaml);

        // Safe misclassified PDF correction workflow on Project Evidence.
        Assert.Contains("ImportEvidenceAsAcademicSourceCommand", xaml);
        Assert.Contains("CanImportEvidenceAsAcademicSource", xaml);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SkiliteScholar.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not locate SkiliteScholar.sln from test output directory.");
    }
}
