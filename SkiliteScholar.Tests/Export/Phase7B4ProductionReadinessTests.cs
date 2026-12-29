using System.Text.Json;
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
/// Phase 7B.4 — Production Readiness Regression Tests targeting the exact confirmed defects
/// from the exported "Digital Student Attendance Management System.docx" and live database:
/// 1. Deterministic hierarchical parent-before-child ordering with sibling-relative DisplayOrder.
/// 2. Prevention of empty duplicate subsection headings (1.4.1 / 1.4.2 inside 1.4).
/// 3. Full CitationGroupKey preservation ([5, 4, 6] never truncated to [5]), IEEE ascending sort,
///    adjacent duplicate citation collapsing ([2], [2] -> [2]), and ghost bibliography exclusion.
/// 4. Explicit OpenXML Times New Roman font declarations and KeepNext heading protection.
/// 5. Cycle/orphan safety in DocumentHierarchyHelper and PAPER • OPEN ACCESS title cleaning.
/// </summary>
public sealed class Phase7B4ProductionReadinessTests
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private sealed class FakeContextSvc : IResearchContextService
    {
        public Task<ResearchContextSnapshot> BuildSnapshotAsync(BuildResearchContextRequest request, CancellationToken ct = default)
        {
            var assembled = new AssembledResearchContext(
                request.WorkspaceId, "Attendance", request.Mode, request.RequestType, request.UserPrompt,
                request.UserPrompt, null, null, [], [], [], [], [], 100, 6000, false,
                AiProviderKind.OpenAi, "gpt-4o-mini", true, request.RetrievalMode, false, null, DateTime.UtcNow);
            return Task.FromResult(new ResearchContextSnapshot("rev_7b4", assembled, []));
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
    public async Task HierarchicalOrdering_CitationGroupPreservation_Dedup_GhostBibFilter_AndDocxFonts()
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
        var s11Id = Guid.NewGuid();
        var s12Id = Guid.NewGuid();
        var s13Id = Guid.NewGuid();
        var s14Id = Guid.NewGuid();
        var s141Id = Guid.NewGuid();
        var s142Id = Guid.NewGuid();
        var s15Id = Guid.NewGuid();
        var s16Id = Guid.NewGuid();

        var ref1Id = Guid.NewGuid();
        var ref2Id = Guid.NewGuid();
        var ref3Id = Guid.NewGuid();
        var ghostRefId = Guid.NewGuid();

        var ancMulti1 = Guid.NewGuid();
        var ancMulti2 = Guid.NewGuid();
        var ancMulti3 = Guid.NewGuid();
        var ancDupA = Guid.NewGuid();
        var ancDupB = Guid.NewGuid();
        var ancGhost = Guid.NewGuid();
        var now = DateTime.UtcNow;

        var storage = new WorkspaceStorageService(scope.Paths, NullLogger<WorkspaceStorageService>.Instance);
        await storage.EnsureWorkspaceDirectoriesAsync(researcherId, workspaceId);

        await using (var db = await scope.ContextFactory.CreateDbContextAsync())
        {
            db.ResearcherAccounts.Add(new ResearcherAccount
            {
                Id = researcherId, NormalizedPhoneNumber = "+233240007744", Status = AccountStatus.Active, CreatedUtc = now, UpdatedUtc = now
            });
            db.Workspaces.Add(new Workspace
            {
                Id = workspaceId, OwnerResearcherId = researcherId,
                Title = "Digital Student Attendance Management System",
                ResearchDiscipline = ResearchDiscipline.SoftwareDevelopment,
                ResearchMode = ResearchMode.Hybrid, Status = WorkspaceStatus.Active,
                CreatedUtc = now, UpdatedUtc = now
            });

            db.AcademicSources.AddRange(
                new AcademicSource
                {
                    Id = ref1Id, WorkspaceId = workspaceId, Title = "Biometric Attendance Framework", PublicationYear = 2024,
                    SourceType = AcademicSourceType.JournalArticle, CreatedUtc = now, UpdatedUtc = now,
                    Authors = [new AcademicAuthor { Id = Guid.NewGuid(), DisplayName = "Kofi Mensah", FamilyName = "Mensah", GivenName = "Kofi", DisplayOrder = 0 }]
                },
                new AcademicSource
                {
                    Id = ref2Id, WorkspaceId = workspaceId, Title = "QR Code University Check-In", PublicationYear = 2023,
                    SourceType = AcademicSourceType.JournalArticle, CreatedUtc = now, UpdatedUtc = now,
                    Authors = [new AcademicAuthor { Id = Guid.NewGuid(), DisplayName = "Ama Boateng", FamilyName = "Boateng", GivenName = "Ama", DisplayOrder = 0 }]
                },
                new AcademicSource
                {
                    Id = ref3Id, WorkspaceId = workspaceId, Title = "RFID Lecture Hall Attendance", PublicationYear = 2022,
                    SourceType = AcademicSourceType.JournalArticle, CreatedUtc = now, UpdatedUtc = now,
                    Authors = [new AcademicAuthor { Id = Guid.NewGuid(), DisplayName = "Yaw Owusu", FamilyName = "Owusu", GivenName = "Yaw", DisplayOrder = 0 }]
                },
                new AcademicSource
                {
                    Id = ghostRefId, WorkspaceId = workspaceId, Title = "Unreferenced Ghost Paper Should Not Appear", PublicationYear = 2025,
                    SourceType = AcademicSourceType.JournalArticle, CreatedUtc = now, UpdatedUtc = now,
                    Authors = [new AcademicAuthor { Id = Guid.NewGuid(), DisplayName = "Ghost Author", FamilyName = "Author", GivenName = "Ghost", DisplayOrder = 0 }]
                });

            // Multi-source citation group on ONE run (reproduces [5, 4, 6] -> [5] bug) + adjacent duplicate runs [2], [2]
            var s11Content = new StructuredSectionContent(1,
            [
                new StructuredBlock("paragraph", "Justify", Runs:
                [
                    new StructuredInlineRun("Digital attendance improves reliability "),
                    new StructuredInlineRun("[3, 1, 2]", CitationAnchorId: ancMulti1),
                    new StructuredInlineRun(". Repeated adjacent citations collapse "),
                    new StructuredInlineRun("[2]", CitationAnchorId: ancDupA),
                    new StructuredInlineRun(", "),
                    new StructuredInlineRun("[2]", CitationAnchorId: ancDupB),
                    new StructuredInlineRun(".")
                ])
            ]);

            // 1.4 Main Objectives embeds 1.4.1 & 1.4.2 in its body while empty template child nodes 1.4.1 & 1.4.2 also exist!
            var s14Content = new StructuredSectionContent(1,
            [
                new StructuredBlock("paragraph", "Justify", Runs: [new StructuredInlineRun("1.4.1 General Objective: Design and implement a digital attendance system.")]),
                new StructuredBlock("paragraph", "Justify", Runs: [new StructuredInlineRun("1.4.2 Specific Objectives: Investigate, design, implement, and evaluate.")])
            ]);

            db.ResearchDocuments.Add(new ResearchDocument
            {
                Id = docId, WorkspaceId = workspaceId,
                Title = "Digital Student Attendance Management System",
                CitationStyle = CitationStyleOption.IEEE,
                CreatedUtc = now, UpdatedUtc = now,
                Sections =
                [
                    // Exact sibling-relative DisplayOrder pattern that broke flat sorting!
                    new ResearchDocumentSection { Id = ch1Id, ResearchDocumentId = docId, ParentSectionId = null, DisplayOrder = 1, NestingLevel = 0, DisplayNumber = "", Title = "Chapter 1: Introduction", Classification = SectionClassification.Chapter, StructuredContentJson = "{\"version\":1,\"blocks\":[]}", PlainTextSnapshot = "", WordCount = 0, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s11Id, ResearchDocumentId = docId, ParentSectionId = ch1Id, DisplayOrder = 0, NestingLevel = 1, DisplayNumber = "1.1", Title = "Background to the Study", Classification = SectionClassification.Chapter, StructuredContentJson = JsonSerializer.Serialize(s11Content, JsonOpts), PlainTextSnapshot = "Digital attendance improves reliability.", WordCount = 12, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s12Id, ResearchDocumentId = docId, ParentSectionId = ch1Id, DisplayOrder = 1, NestingLevel = 1, DisplayNumber = "1.2", Title = "Statement of the Problem", Classification = SectionClassification.Chapter, StructuredContentJson = "{\"version\":1,\"blocks\":[{\"blockType\":\"paragraph\",\"runs\":[{\"text\":\"Problem prose.\"}]}]}", PlainTextSnapshot = "Problem prose.", WordCount = 2, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s13Id, ResearchDocumentId = docId, ParentSectionId = ch1Id, DisplayOrder = 2, NestingLevel = 1, DisplayNumber = "1.3", Title = "Justification / Rationale", Classification = SectionClassification.Chapter, StructuredContentJson = "{\"version\":1,\"blocks\":[{\"blockType\":\"paragraph\",\"runs\":[{\"text\":\"Rationale prose.\"}]}]}", PlainTextSnapshot = "Rationale prose.", WordCount = 2, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s14Id, ResearchDocumentId = docId, ParentSectionId = ch1Id, DisplayOrder = 3, NestingLevel = 1, DisplayNumber = "1.4", Title = "Main Objectives", Classification = SectionClassification.Chapter, StructuredContentJson = JsonSerializer.Serialize(s14Content, JsonOpts), PlainTextSnapshot = "1.4.1 General Objective: Design and implement.\n\n1.4.2 Specific Objectives: Investigate and evaluate.", WordCount = 14, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s141Id, ResearchDocumentId = docId, ParentSectionId = s14Id, DisplayOrder = 0, NestingLevel = 2, DisplayNumber = "1.4.1", Title = "General Objective", Classification = SectionClassification.Chapter, StructuredContentJson = "{\"version\":1,\"blocks\":[]}", PlainTextSnapshot = "", WordCount = 0, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s142Id, ResearchDocumentId = docId, ParentSectionId = s14Id, DisplayOrder = 1, NestingLevel = 2, DisplayNumber = "1.4.2", Title = "Speciﬁc Objectives", Classification = SectionClassification.Chapter, StructuredContentJson = "{\"version\":1,\"blocks\":[]}", PlainTextSnapshot = "", WordCount = 0, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s15Id, ResearchDocumentId = docId, ParentSectionId = ch1Id, DisplayOrder = 4, NestingLevel = 1, DisplayNumber = "1.5", Title = "Research Questions", Classification = SectionClassification.Chapter, StructuredContentJson = "{\"version\":1,\"blocks\":[{\"blockType\":\"paragraph\",\"runs\":[{\"text\":\"RQ prose.\"}]}]}", PlainTextSnapshot = "RQ prose.", WordCount = 2, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s16Id, ResearchDocumentId = docId, ParentSectionId = ch1Id, DisplayOrder = 5, NestingLevel = 1, DisplayNumber = "1.6", Title = "Scope of the Project", Classification = SectionClassification.Chapter, StructuredContentJson = "{\"version\":1,\"blocks\":[{\"blockType\":\"paragraph\",\"runs\":[{\"text\":\"Scope prose.\"}]}]}", PlainTextSnapshot = "Scope prose.", WordCount = 2, CreatedUtc = now, UpdatedUtc = now }
                ]
            });

            // Shared CitationGroupKey for 3 references (unsorted order ref3, ref1, ref2) + duplicate ref2 anchors + 1 unreferenced ghost anchor
            db.DocumentCitationAnchors.AddRange(
                new DocumentCitationAnchor { Id = ancMulti1, WorkspaceId = workspaceId, ResearchDocumentId = docId, ResearchDocumentSectionId = s11Id, ReferenceId = ref3Id, CitationGroupKey = "grp_multi", PositionOrder = 0, CreatedUtc = now },
                new DocumentCitationAnchor { Id = ancMulti2, WorkspaceId = workspaceId, ResearchDocumentId = docId, ResearchDocumentSectionId = s11Id, ReferenceId = ref1Id, CitationGroupKey = "grp_multi", PositionOrder = 1, CreatedUtc = now.AddMilliseconds(10) },
                new DocumentCitationAnchor { Id = ancMulti3, WorkspaceId = workspaceId, ResearchDocumentId = docId, ResearchDocumentSectionId = s11Id, ReferenceId = ref2Id, CitationGroupKey = "grp_multi", PositionOrder = 2, CreatedUtc = now.AddMilliseconds(20) },
                new DocumentCitationAnchor { Id = ancDupA, WorkspaceId = workspaceId, ResearchDocumentId = docId, ResearchDocumentSectionId = s11Id, ReferenceId = ref2Id, CitationGroupKey = "grp_dup_a", PositionOrder = 3, CreatedUtc = now.AddMilliseconds(30) },
                new DocumentCitationAnchor { Id = ancDupB, WorkspaceId = workspaceId, ResearchDocumentId = docId, ResearchDocumentSectionId = s11Id, ReferenceId = ref2Id, CitationGroupKey = "grp_dup_b", PositionOrder = 4, CreatedUtc = now.AddMilliseconds(40) },
                new DocumentCitationAnchor { Id = ancGhost, WorkspaceId = workspaceId, ResearchDocumentId = docId, ResearchDocumentSectionId = s11Id, ReferenceId = ghostRefId, CitationGroupKey = "grp_ghost", PositionOrder = 5, CreatedUtc = now.AddMilliseconds(50) });

            await db.SaveChangesAsync();
        }

        user.SetAuthenticated(researcherId, "+233240007744", "Kofi Mensah", "KM", null, Guid.NewGuid());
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

        var snap = await compiler.CompileAsync(new ExportCompilationRequest(
            workspaceId, ExportScopeKind.CompleteProject, CitationStyleOverride: CitationStyleOption.IEEE,
            IncludeCoverPage: false, IncludeTableOfContents: false, IncludeReferences: true));

        // 1. Assert exact parent-before-child hierarchical order & NO empty duplicate 1.4.1 / 1.4.2 headings!
        var headings = snap.Sections.Select(s => s.FullHeading).ToList();
        Assert.Equal(
            [
                "Chapter 1: Introduction",
                "1.1 Background to the Study",
                "1.2 Statement of the Problem",
                "1.3 Justification / Rationale",
                "1.4 Main Objectives",
                "1.5 Research Questions",
                "1.6 Scope of the Project"
            ],
            headings);

        // 2. Assert ghost unreferenced paper is EXCLUDED from bibliography (only 3 visibly cited refs!)
        Assert.Equal(3, snap.Bibliography.Count);
        Assert.DoesNotContain(snap.Bibliography, b => b.FormattedReference.Contains("Unreferenced Ghost Paper"));

        // 3. Export DOCX and verify OpenXML structure, citation preservation, dedup, font declaration & KeepNext
        var docxPath = Path.Combine(scope.RootDirectory, "phase7b4-verified.docx");
        await docxExporter.ExportAsync(snap, docxPath, DocxExportMode.AcademicSubmission, null, CancellationToken.None);

        using var wordDoc = WordprocessingDocument.Open(docxPath, false);
        var body = wordDoc.MainDocumentPart?.Document?.Body;
        Assert.NotNull(body);
        var paragraphs = body.Descendants<Paragraph>().ToList();
        var fullText = string.Join("\n", paragraphs.Select(p => p.InnerText));

        // Multi-source citation group preserved ALL 3 refs, sorted ascending, and compressed per IEEE range rules [1]–[3]
        Assert.Contains("[1]–[3]", fullText);
        // Adjacent duplicate [2], [2] collapsed cleanly — never "[2], [2]" or "[3], [3]"!
        Assert.DoesNotContain("[2], [2]", fullText);
        Assert.DoesNotContain("[3], [3]", fullText);
        Assert.DoesNotContain("Unreferenced Ghost Paper", fullText);

        // Every Heading paragraph has KeepNext and declares Times New Roman explicitly
        var headingParas = paragraphs.Where(p => p.ParagraphProperties?.ParagraphStyleId?.Val?.Value?.StartsWith("Heading") == true).ToList();
        Assert.NotEmpty(headingParas);
        Assert.All(headingParas, hp => Assert.NotNull(hp.ParagraphProperties?.KeepNext));
        Assert.Contains(body.Descendants<RunFonts>(), rf => rf.Ascii?.Value == "Times New Roman" && rf.ComplexScript?.Value == "Times New Roman");
    }

    [Fact]
    public void DocumentHierarchyHelper_HandlesCycles_Orphans_AndPreventsDuplicates()
    {
        var aId = Guid.NewGuid();
        var bId = Guid.NewGuid();
        var orphanId = Guid.NewGuid();
        var missingParentId = Guid.NewGuid();

        var list = new List<ResearchDocumentSection>
        {
            new() { Id = aId, ParentSectionId = bId, DisplayOrder = 0, Title = "Cycle A" },
            new() { Id = bId, ParentSectionId = aId, DisplayOrder = 1, Title = "Cycle B" },
            new() { Id = orphanId, ParentSectionId = missingParentId, DisplayOrder = 0, Title = "Orphan Section" }
        };

        var ordered = DocumentHierarchyHelper.OrderHierarchically(list);
        Assert.Equal(3, ordered.Count);
        Assert.Equal(3, ordered.Select(s => s.Id).Distinct().Count());
    }

    [Fact]
    public void BibliographicMetadataExtractor_StripsPaperOpenAccessAndJournalPrefixes()
    {
        var cleaned1 = BibliographicMetadataExtractor.CleanExtractedTitle(
            "PAPER • OPEN ACCESS Design and development of student attendance system using QR-Code for UiTM Cawangan Terengganu");
        Assert.Equal("Design and development of student attendance system using QR-Code for UiTM Cawangan Terengganu", cleaned1);

        var cleaned2 = BibliographicMetadataExtractor.CleanExtractedTitle(
            "Indonesian Journal of Electrical Engineering and Computer Science Implementation of a radio frequency identification and detection technology based digital class attendance system");
        Assert.Equal("Implementation of a radio frequency identification and detection technology based digital class attendance system", cleaned2);
    }
}
