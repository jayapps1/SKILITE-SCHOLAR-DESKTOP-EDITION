using System.Text.Json;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Assistant;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Citations;
using SkiliteScholar.Infrastructure.Diagrams;
using SkiliteScholar.Infrastructure.Export;
using SkiliteScholar.Infrastructure.Literature;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Sources;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Infrastructure.Writer;
using SkiliteScholar.Tests.Helpers;
using Xunit;

namespace SkiliteScholar.Tests.Export;

/// <summary>
/// Phase 7B.3B — Project Report Workflow Restructuring and Citation Engine Correction Tests:
/// 1. End-to-end citation style switching (APA -> IEEE -> Numeric+APA -> APA) with persistence,
///    list-item citation rewriting, continuous preview refresh, and DOCX export without regeneration.
/// 2. Selected chapter compilation (Ch 1 only, Ch 2 only, Ch 1 &amp; 2, Entire Report).
/// 3. ExportDocumentsView.xaml structural contract (zero TabControl, zero page sidebar,
///    zero Prev/Next buttons, 4 modern nav sections, ContinuousPreviewPages, Final Document Editor).
/// </summary>
public sealed class Phase7B3BCitationAndRestructureTests
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private sealed class FakeContextSvc : IResearchContextService
    {
        public Task<ResearchContextSnapshot> BuildSnapshotAsync(BuildResearchContextRequest request, CancellationToken ct = default)
        {
            var assembled = new AssembledResearchContext(
                request.WorkspaceId, "Attendance System", request.Mode, request.RequestType, request.UserPrompt,
                request.UserPrompt, null, null, [], [], [], [], [], 100, 6000, false,
                AiProviderKind.OpenAi, "gpt-4o-mini", true, request.RetrievalMode, false, null, DateTime.UtcNow);
            return Task.FromResult(new ResearchContextSnapshot("rev_7b3b", assembled, []));
        }
        public string FormatReadablePreview(ResearchContextSnapshot snapshot) => "Context";
    }

    private sealed class FakeAiGen : IAiGenerationService
    {
        public Task<AiGenerationResponse> GenerateTextAsync(
            string systemInstruction, string userPrompt, Guid? workspaceId = null, string? modelOverride = null,
            int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false, CancellationToken ct = default) =>
            Task.FromResult(new AiGenerationResponse(true, Guid.NewGuid(), "{}", "r1", "gpt-4o-mini", 10, 10, AiUsageMeasurementKind.Estimated, 0m, null, 10, AiErrorCategory.None, null, DateTime.UtcNow));
    }

    [Fact]
    public async Task CitationStyleSwitching_PersistsAcrossReload_UpdatesPreviewAndDocx_WithoutRegeneratingProse()
    {
        using var scope = new IsolatedStorageScope();
        Directory.CreateDirectory(scope.RootDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(scope.Paths.DatabaseFilePath)!);
        await using (var initDb = await scope.ContextFactory.CreateDbContextAsync())
        {
            await initDb.Database.MigrateAsync();
        }

        var user = new CurrentUserContext();
        var researcherId = Guid.NewGuid();
        var workspaceId = Guid.NewGuid();
        var docId = Guid.NewGuid();
        var ch1Id = Guid.NewGuid();
        var ch2Id = Guid.NewGuid();
        var ref1Id = Guid.NewGuid();
        var ref2Id = Guid.NewGuid();
        var anchor1Id = Guid.NewGuid();
        var anchor2Id = Guid.NewGuid();
        var now = DateTime.UtcNow;

        var storage = new WorkspaceStorageService(scope.Paths, NullLogger<WorkspaceStorageService>.Instance);
        await storage.EnsureWorkspaceDirectoriesAsync(researcherId, workspaceId);

        await using (var db = await scope.ContextFactory.CreateDbContextAsync())
        {
            db.ResearcherAccounts.Add(new ResearcherAccount
            {
                Id = researcherId,
                NormalizedPhoneNumber = "+233240009988",
                Status = AccountStatus.Active,
                CreatedUtc = now,
                UpdatedUtc = now
            });
            db.ResearcherProfiles.Add(new ResearcherProfile
            {
                ResearcherId = researcherId,
                FullName = "Kofi Mensah",
                Institution = "Takoradi Technical University",
                Faculty = "Faculty of Applied Sciences",
                Department = "Department of Computer Science",
                ProgrammeOfStudy = "Software Engineering",
                StudentIndexNumber = "TTU/2026/0099",
                SupervisorName = "Dr. Ama Boateng",
                AcademicYear = "2025/2026",
                CreatedUtc = now,
                UpdatedUtc = now
            });
            db.Workspaces.Add(new Workspace
            {
                Id = workspaceId,
                OwnerResearcherId = researcherId,
                Title = "Design and Implementation of a Digital Student Attendance Management System",
                ShortDescription = "Phase 7B.3B citation style switching test",
                ResearchDiscipline = ResearchDiscipline.SoftwareDevelopment,
                ResearchMode = ResearchMode.Hybrid,
                Status = WorkspaceStatus.Active,
                CreatedUtc = now,
                UpdatedUtc = now
            });
            db.AcademicSources.AddRange(
                new AcademicSource
                {
                    Id = ref1Id,
                    WorkspaceId = workspaceId,
                    Title = "Biometric Attendance Frameworks in Higher Education",
                    PublicationYear = 2024,
                    JournalOrConference = "Journal of Academic Systems",
                    Volume = "12",
                    Issue = "2",
                    PageRange = "45-58",
                    SourceType = AcademicSourceType.JournalArticle,
                    VerificationStatus = EvidenceVerificationStatus.Verified,
                    CreatedUtc = now,
                    UpdatedUtc = now,
                    Authors =
                    [
                        new AcademicAuthor { Id = Guid.NewGuid(), DisplayName = "Kofi Mensah", FamilyName = "Mensah", GivenName = "Kofi", DisplayOrder = 0 },
                        new AcademicAuthor { Id = Guid.NewGuid(), DisplayName = "Ama Boateng", FamilyName = "Boateng", GivenName = "Ama", DisplayOrder = 1 }
                    ]
                },
                new AcademicSource
                {
                    Id = ref2Id,
                    WorkspaceId = workspaceId,
                    Title = "Mobile Facial Recognition for Lecture Hall Check-In",
                    PublicationYear = 2019,
                    JournalOrConference = "IEEE Access",
                    Volume = "7",
                    PageRange = "101-112",
                    SourceType = AcademicSourceType.JournalArticle,
                    VerificationStatus = EvidenceVerificationStatus.Verified,
                    CreatedUtc = now,
                    UpdatedUtc = now,
                    Authors =
                    [
                        new AcademicAuthor { Id = Guid.NewGuid(), DisplayName = "Dwi Sunaryono", FamilyName = "Sunaryono", GivenName = "Dwi", DisplayOrder = 0 },
                        new AcademicAuthor { Id = Guid.NewGuid(), DisplayName = "Joko Siswantoro", FamilyName = "Siswantoro", GivenName = "Joko", DisplayOrder = 1 },
                        new AcademicAuthor { Id = Guid.NewGuid(), DisplayName = "Radityo Anggoro", FamilyName = "Anggoro", GivenName = "Radityo", DisplayOrder = 2 }
                    ]
                });

            var ch1Content = new StructuredSectionContent(1,
            [
                new StructuredBlock("paragraph", "Justify", Runs:
                [
                    new StructuredInlineRun("Automated attendance tracking eliminates paper register delays "),
                    new StructuredInlineRun("(Mensah & Boateng, 2024)", CitationAnchorId: anchor1Id),
                    new StructuredInlineRun(".")
                ]),
                new StructuredBlock("bullet_list", "Left", ListItems:
                [
                    [
                        new StructuredInlineRun("Mobile facial verification reduces proxy signing "),
                        new StructuredInlineRun("(Sunaryono et al., 2019)", CitationAnchorId: anchor2Id),
                        new StructuredInlineRun(".")
                    ]
                ])
            ]);

            var ch2Content = new StructuredSectionContent(1,
            [
                new StructuredBlock("paragraph", "Justify", Runs:
                [
                    new StructuredInlineRun("Prior studies confirm strong student adoption of mobile check-in workflows.")
                ])
            ]);

            db.ResearchDocuments.Add(new ResearchDocument
            {
                Id = docId,
                WorkspaceId = workspaceId,
                Title = "Design and Implementation of a Digital Student Attendance Management System",
                CitationStyle = CitationStyleOption.APA,
                CreatedUtc = now,
                UpdatedUtc = now,
                Sections =
                [
                    new ResearchDocumentSection
                    {
                        Id = ch1Id,
                        ResearchDocumentId = docId,
                        Title = "Introduction",
                        DisplayNumber = "Chapter 1",
                        Classification = SectionClassification.Chapter,
                        DisplayOrder = 1,
                        NestingLevel = 0,
                        StructuredContentJson = JsonSerializer.Serialize(ch1Content, JsonOpts),
                        PlainTextSnapshot = "Automated attendance tracking eliminates paper register delays (Mensah & Boateng, 2024).\n\nMobile facial verification reduces proxy signing (Sunaryono et al., 2019).",
                        WordCount = 22,
                        CharacterCount = 155,
                        CreatedUtc = now,
                        UpdatedUtc = now
                    },
                    new ResearchDocumentSection
                    {
                        Id = ch2Id,
                        ResearchDocumentId = docId,
                        Title = "Literature Review",
                        DisplayNumber = "Chapter 2",
                        Classification = SectionClassification.Chapter,
                        DisplayOrder = 2,
                        NestingLevel = 0,
                        StructuredContentJson = JsonSerializer.Serialize(ch2Content, JsonOpts),
                        PlainTextSnapshot = "Prior studies confirm strong student adoption of mobile check-in workflows.",
                        WordCount = 10,
                        CharacterCount = 72,
                        CreatedUtc = now,
                        UpdatedUtc = now
                    }
                ]
            });

            db.DocumentCitationAnchors.AddRange(
                new DocumentCitationAnchor
                {
                    Id = anchor1Id,
                    WorkspaceId = workspaceId,
                    ResearchDocumentId = docId,
                    ResearchDocumentSectionId = ch1Id,
                    ReferenceId = ref1Id,
                    CitationGroupKey = "g1",
                    CreatedUtc = now
                },
                new DocumentCitationAnchor
                {
                    Id = anchor2Id,
                    WorkspaceId = workspaceId,
                    ResearchDocumentId = docId,
                    ResearchDocumentSectionId = ch1Id,
                    ReferenceId = ref2Id,
                    CitationGroupKey = "g2",
                    CreatedUtc = now.AddSeconds(1)
                });

            await db.SaveChangesAsync();
        }

        user.SetAuthenticated(researcherId, "+233240009988", "Kofi Mensah", "KM", null, Guid.NewGuid());

        var policy = new FeatureAccessPolicy(user);
        var formatter = new CitationFormattingEngine();
        var refLib = new UnifiedReferenceLibraryService(scope.ContextFactory, user, new ReferenceMetadataParser(), TimeProvider.System, NullLogger<UnifiedReferenceLibraryService>.Instance);
        var citationSvc = new DocumentCitationService(scope.ContextFactory, user, refLib, formatter, TimeProvider.System);
        var profileSvc = new DocumentExportProfileService(scope.ContextFactory, user, TimeProvider.System);
        var figureSvc = new DocumentFigureService(scope.ContextFactory, user, storage, TimeProvider.System);
        var tableSvc = new DocumentTableService(scope.ContextFactory, user, TimeProvider.System);
        var reviewSvc = new ManuscriptReviewService(scope.ContextFactory, user, policy, citationSvc, new FakeContextSvc(), new FakeAiGen(), null!, TimeProvider.System, NullLogger<ManuscriptReviewService>.Instance);
        var compiler = new AcademicDocumentCompiler(scope.ContextFactory, user, profileSvc, figureSvc, tableSvc, formatter, refLib, reviewSvc, TimeProvider.System);
        var docxExporter = new AcademicDocxExporter();

        async Task<(CompiledDocumentSnapshot Snapshot, string DocxText)> CompileAndExportAsync(string tag)
        {
            // CitationStyleOverride is NULL — compiler MUST honor persisted ResearchDocument.CitationStyle!
            var snap = await compiler.CompileAsync(new ExportCompilationRequest(
                WorkspaceId: workspaceId,
                Scope: ExportScopeKind.CompleteProject,
                CitationStyleOverride: null,
                IncludeCoverPage: false,
                IncludeTableOfContents: false,
                IncludeListOfFigures: false,
                IncludeListOfTables: false,
                IncludeReferences: true));

            var docxPath = Path.Combine(scope.RootDirectory, $"out-{tag}.docx");
            await docxExporter.ExportAsync(snap, docxPath, DocxExportMode.AcademicSubmission, null, CancellationToken.None);
            using var wordDoc = WordprocessingDocument.Open(docxPath, false);
            var body = wordDoc.MainDocumentPart?.Document?.Body;
            Assert.NotNull(body);
            var fullDocxText = string.Join("\n", body.Descendants<Paragraph>().Select(p => p.InnerText));
            return (snap, fullDocxText);
        }

        // 1. Switch to APA and verify prose + list item + bibliography + DOCX
        await citationSvc.SetDocumentCitationStyleAsync(workspaceId, CitationStyleOption.APA);
        Assert.Equal(CitationStyleOption.APA, await citationSvc.GetDocumentCitationStyleAsync(workspaceId));
        var (apaSnap, apaDocx) = await CompileAndExportAsync("apa");
        Assert.Equal(CitationStyleOption.APA, apaSnap.EffectiveCitationStyle);
        Assert.Contains("(Mensah & Boateng, 2024)", apaDocx);
        Assert.Contains("(Sunaryono et al., 2019)", apaDocx);
        Assert.Contains("Automated attendance tracking eliminates paper register delays", apaDocx);

        // 2. Switch to IEEE — NO regeneration; both paragraph and list item rewrite to [1] and [2]!
        await citationSvc.SetDocumentCitationStyleAsync(workspaceId, CitationStyleOption.IEEE);
        Assert.Equal(CitationStyleOption.IEEE, await citationSvc.GetDocumentCitationStyleAsync(workspaceId));
        var (ieeeSnap, ieeeDocx) = await CompileAndExportAsync("ieee");
        Assert.Equal(CitationStyleOption.IEEE, ieeeSnap.EffectiveCitationStyle);
        Assert.Contains("[1]", ieeeDocx);
        Assert.Contains("[2]", ieeeDocx);
        Assert.DoesNotContain("(Mensah & Boateng, 2024)", ieeeDocx);
        Assert.DoesNotContain("(Sunaryono et al., 2019)", ieeeDocx);
        Assert.Contains("Automated attendance tracking eliminates paper register delays", ieeeDocx);

        // 3. Switch to Numeric + APA Bibliography (CitationStyleOption.Numbered)
        await citationSvc.SetDocumentCitationStyleAsync(workspaceId, CitationStyleOption.Numbered);
        Assert.Equal(CitationStyleOption.Numbered, await citationSvc.GetDocumentCitationStyleAsync(workspaceId));
        var (numSnap, numDocx) = await CompileAndExportAsync("numbered");
        Assert.Equal(CitationStyleOption.Numbered, numSnap.EffectiveCitationStyle);
        Assert.Contains("[1]", numDocx);
        Assert.Contains("(2024)", numDocx);

        // 4. Switch back to APA — original APA inline citations restored cleanly
        await citationSvc.SetDocumentCitationStyleAsync(workspaceId, CitationStyleOption.APA);
        var (apaBackSnap, apaBackDocx) = await CompileAndExportAsync("apa-back");
        Assert.Equal(CitationStyleOption.APA, apaBackSnap.EffectiveCitationStyle);
        Assert.Contains("(Mensah & Boateng, 2024)", apaBackDocx);
        Assert.Contains("(Sunaryono et al., 2019)", apaBackDocx);

        // 5. Verify Selected Content compilation (Chapter 1 only, Chapter 2 only, Chapters 1 & 2) without altering master manuscript
        var ch1Only = await compiler.CompileAsync(new ExportCompilationRequest(
            workspaceId, ExportScopeKind.SelectedChapters, SelectedChapterIds: [ch1Id], IncludeCoverPage: false, IncludeTableOfContents: false));
        Assert.Single(ch1Only.Sections);
        Assert.Equal(ch1Id, ch1Only.Sections[0].SectionId);

        var ch2Only = await compiler.CompileAsync(new ExportCompilationRequest(
            workspaceId, ExportScopeKind.SelectedChapters, SelectedChapterIds: [ch2Id], IncludeCoverPage: false, IncludeTableOfContents: false));
        Assert.Single(ch2Only.Sections);
        Assert.Equal(ch2Id, ch2Only.Sections[0].SectionId);

        var bothChapters = await compiler.CompileAsync(new ExportCompilationRequest(
            workspaceId, ExportScopeKind.SelectedChapters, SelectedChapterIds: [ch1Id, ch2Id], IncludeCoverPage: false, IncludeTableOfContents: false));
        Assert.Equal(2, bothChapters.Sections.Count);
    }

    [Fact]
    public void ExportDocumentsView_Phase7B3B_EliminatesTabsAndPageSidebar_AndExposesFourModernNavSections()
    {
        var repoRoot = FindSolutionRoot();
        var xamlPath = Path.Combine(repoRoot, "SkiliteScholar.Desktop", "Views", "Pages", "ExportDocumentsView.xaml");
        Assert.True(File.Exists(xamlPath), $"Expected ExportDocumentsView.xaml at {xamlPath}");

        var xaml = File.ReadAllText(xamlPath);

        // Mandatory removals (Phase 7B.3B)
        Assert.DoesNotContain("<TabControl", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("<TabItem", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("PreviousPageCommand", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("NextPageCommand", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("SelectedPreviewPage", xaml, StringComparison.Ordinal);

        // Mandatory 4 modern primary navigation sections
        Assert.Contains("Structure &amp; Section Editor", xaml, StringComparison.Ordinal);
        Assert.Contains("Final Document Editor", xaml, StringComparison.Ordinal);
        Assert.Contains("A4 Preview &amp; Exports", xaml, StringComparison.Ordinal);
        Assert.Contains("Evidence &amp; Figures", xaml, StringComparison.Ordinal);

        // Continuous A4 scrolling & shared rich-text academic document editor bindings (Phase 7B.3C)
        Assert.Contains("ContinuousPreviewPages", xaml, StringComparison.Ordinal);
        Assert.Contains("controls:AcademicRichDocumentEditor x:Name=\"StructureSectionEditor\"", xaml, StringComparison.Ordinal);
        Assert.Contains("controls:AcademicRichDocumentEditor x:Name=\"FinalDocumentEditor\"", xaml, StringComparison.Ordinal);
        Assert.Contains("UpdateFinalDocumentCommand", xaml, StringComparison.Ordinal);
        Assert.Contains("EditDocumentFromPreviewCommand", xaml, StringComparison.Ordinal);
        Assert.Contains("ExportFinalSubmissionPdfCommand", xaml, StringComparison.Ordinal);
        Assert.Contains("ConfirmInsertCitationCommand", xaml, StringComparison.Ordinal);

        // Zero hardcoded hex colors (theme parity compliance)
        Assert.False(Regex.IsMatch(xaml, @"#[0-9A-Fa-f]{6}\b"), "ExportDocumentsView.xaml must not contain hardcoded hex colors.");

        var editorXamlPath = Path.Combine(repoRoot, "SkiliteScholar.Desktop", "Controls", "AcademicRichDocumentEditor.xaml");
        Assert.True(File.Exists(editorXamlPath), $"Expected shared AcademicRichDocumentEditor.xaml at {editorXamlPath}");
        var editorXaml = File.ReadAllText(editorXamlPath);
        Assert.Contains("RulerCanvas", editorXaml, StringComparison.Ordinal);
        Assert.Contains("FindReplaceBar", editorXaml, StringComparison.Ordinal);
        Assert.Contains("NumberedListCombo", editorXaml, StringComparison.Ordinal);
        Assert.False(Regex.IsMatch(editorXaml, @"#[0-9A-Fa-f]{6}\b"), "AcademicRichDocumentEditor.xaml must not contain hardcoded hex colors.");
    }

    [Fact]
    public void BibliographicMetadataExtractor_CleansLiveAttendanceDbTitleVenueAndAuthorSuperscriptDefects()
    {
        var cleanedTitle1 = BibliographicMetadataExtractor.CleanExtractedTitle(
            "(IJACSA) International Journal of Advanced Computer Science and Applications, 75 | P a g e A Students Attendance System Using QR Code");
        Assert.Equal("A Students Attendance System Using QR Code", cleanedTitle1);

        var cleanedTitle2 = BibliographicMetadataExtractor.CleanExtractedTitle(
            "I.J. Information Engineering and Electronic Business, 2024, 4, 93-104 DOI: 10.5815/ijieeb.2024.04.06 Integrating QR Code to e-Class System");
        Assert.Equal("Integrating QR Code to e-Class System", cleanedTitle2);

        var cleanedTitle3 = BibliographicMetadataExtractor.CleanExtractedTitle(
            "View of Student’s Attendance System Using QR Code");
        Assert.Equal("Student’s Attendance System Using QR Code", cleanedTitle3);

        var cleanedVenue = BibliographicMetadataExtractor.CleanExtractedVenue(
            "COGITO Smart Journal – Vol. 10, No. 1, June 2024. P-ISSN: 2541-2221, E-ISSN: 2477-8079ISSN1978-1520 ◼ 221");
        Assert.Equal("COGITO Smart Journal", cleanedVenue);

        var cleanedAuthors = BibliographicMetadataExtractor.StripAffiliationSuperscripts(
            "Dwi Sunaryonoa, Joko Siswantorob, Radityo Anggoroa");
        Assert.Equal("Dwi Sunaryono, Joko Siswantoro, Radityo Anggoro", cleanedAuthors);
    }

    [Fact]
    public void ExpandInlineMarkdownRuns_ConvertsLeakedMarkdownBoldAndItalic_WhilePreservingCitationAnchors()
    {
        var anchorId = Guid.NewGuid();
        var runs = new List<StructuredInlineRun>
        {
            new("1. **To investigate** existing *attendance* workflows "),
            new("(Mensah & Boateng, 2024)", CitationAnchorId: anchorId)
        };

        var expanded = AcademicDocumentCompiler.ExpandInlineMarkdownRuns(runs);

        Assert.Contains(expanded, r => r.Text == "To investigate" && r.Bold);
        Assert.Contains(expanded, r => r.Text == "attendance" && r.Italic);
        Assert.Single(expanded, r => r.CitationAnchorId == anchorId && r.Text == "(Mensah & Boateng, 2024)");
        Assert.DoesNotContain(expanded, r => r.Text.Contains("**", StringComparison.Ordinal));
    }

    private static string FindSolutionRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SkiliteScholar.sln")) ||
                Directory.Exists(Path.Combine(dir.FullName, "SkiliteScholar.Desktop")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate SkiliteScholarDesktop solution root.");
    }
}
