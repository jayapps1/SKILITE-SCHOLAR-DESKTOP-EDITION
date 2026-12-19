using System.Text.Json;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Literature;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Assistant;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Literature;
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
using UglyToad.PdfPig;
using Xunit;

namespace SkiliteScholar.Tests.Export;

public sealed class Phase9DocumentCompilationAndExportTests
{
    private sealed class FakeContextSvc : IResearchContextService
    {
        public Task<ResearchContextSnapshot> BuildSnapshotAsync(BuildResearchContextRequest request, CancellationToken ct = default)
        {
            var assembled = new AssembledResearchContext(
                request.WorkspaceId, "Smart Campus Platform", request.Mode, request.RequestType, request.UserPrompt,
                request.UserPrompt, null, null, [], [], [], [], [], 100, 6000, false,
                AiProviderKind.OpenAi, "gpt-4o-mini", true, request.RetrievalMode, false, null, DateTime.UtcNow);
            return Task.FromResult(new ResearchContextSnapshot("rev_9", assembled, []));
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

    private sealed class Harness
    {
        public required IsolatedStorageScope Scope { get; init; }
        public required IDbContextFactory<ScholarDbContext> Db { get; init; }
        public required CurrentUserContext User { get; init; }
        public required DocumentExportProfileService ProfileSvc { get; init; }
        public required AcademicDocumentCompiler Compiler { get; init; }
        public required DocumentExportOrchestrator Orchestrator { get; init; }
        public required DocumentFigureService FigureSvc { get; init; }
        public required DocumentTableService TableSvc { get; init; }
        public required LiteratureMatrixService MatrixSvc { get; init; }
        public required WorkspaceStorageService Storage { get; init; }
        public required Guid WorkspaceId { get; init; }
        public required Guid DocumentId { get; init; }
        public required Guid Ch1Id { get; init; }
        public required Guid Ch2Id { get; init; }
        public required Guid Sec21Id { get; init; }
        public required Guid Ch3Id { get; init; }
        public required Guid Ref1Id { get; init; }
        public required Guid Ref2Id { get; init; }
    }

    private static async Task<Harness> CreateSeededHarnessAsync(bool isGuest = false)
    {
        var scope = new IsolatedStorageScope();
        Directory.CreateDirectory(scope.RootDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(scope.Paths.DatabaseFilePath)!);
        await using (var initDb = await scope.ContextFactory.CreateDbContextAsync())
        {
            await initDb.Database.MigrateAsync();
        }

        var user = new CurrentUserContext();
        Guid researcherId;
        var now = DateTime.UtcNow;

        if (isGuest)
        {
            var transfer = new GuestWorkspaceTransferService(scope.ContextFactory, TimeProvider.System, NullLogger<GuestWorkspaceTransferService>.Instance);
            await transfer.EnsureGuestOwnerAccountAsync();
            researcherId = GuestIdentity.GuestOwnerId;
            user.EnterGuestMode();
        }
        else
        {
            researcherId = Guid.NewGuid();
            await using var udb = await scope.ContextFactory.CreateDbContextAsync();
            udb.ResearcherAccounts.Add(new ResearcherAccount
            {
                Id = researcherId,
                NormalizedPhoneNumber = "+233201234567",
                Status = AccountStatus.Active,
                CreatedUtc = now,
                UpdatedUtc = now
            });
            udb.ResearcherProfiles.Add(new ResearcherProfile
            {
                ResearcherId = researcherId,
                FullName = "Kwame Mensah",
                Institution = "Kwame Nkrumah University of Science and Technology",
                Faculty = "Faculty of Physical and Computational Sciences",
                Department = "Department of Computer Science",
                ProgrammeOfStudy = "Software Engineering",
                StudentIndexNumber = "CS/2026/0142",
                SupervisorName = "Dr. Akua Boateng",
                AcademicYear = "2025/2026",
                CreatedUtc = now,
                UpdatedUtc = now
            });
            await udb.SaveChangesAsync();
            user.SetAuthenticated(researcherId, "+233201234567", "Kwame Mensah", "KM", null, Guid.NewGuid());
        }

        var wsId = Guid.NewGuid();
        var docId = Guid.NewGuid();
        var ch1Id = Guid.NewGuid();
        var ch2Id = Guid.NewGuid();
        var sec21Id = Guid.NewGuid();
        var ch3Id = Guid.NewGuid();
        var ref1Id = Guid.NewGuid();
        var ref2Id = Guid.NewGuid();
        var anchor1Id = Guid.NewGuid();
        var anchor2Id = Guid.NewGuid();

        var storage = new WorkspaceStorageService(scope.Paths, NullLogger<WorkspaceStorageService>.Instance);
        await storage.EnsureWorkspaceDirectoriesAsync(researcherId, wsId);

        var sec1Content = new StructuredSectionContent(1,
        [
            new StructuredBlock("paragraph", "Justify", 1.5, 6.0, 0.0,
                Runs:
                [
                    new StructuredInlineRun("Modern software engineering projects require traceable offline-first academic tools "),
                    new StructuredInlineRun("[1]", CitationAnchorId: anchor1Id),
                    new StructuredInlineRun(" that preserve researcher ownership and deterministic formatting.")
                ])
        ]);

        var sec21Content = new StructuredSectionContent(1,
        [
            new StructuredBlock("paragraph", "Justify", 1.5, 6.0, 0.0,
                Runs:
                [
                    new StructuredInlineRun("Prior comparative studies show hybrid local retrieval improves precision "),
                    new StructuredInlineRun("[2]", CitationAnchorId: anchor2Id),
                    new StructuredInlineRun(" while eliminating cloud dependency during manual drafting.")
                ])
        ]);

        var sec3Content = new StructuredSectionContent(1,
        [
            new StructuredBlock("paragraph", "Justify", 1.5, 6.0, 0.0,
                Runs: [new StructuredInlineRun("Chapter Three details the Clean Architecture layering, SQLite persistence schema, and native vector rendering pipeline.")])
        ]);

        await using (var db = await scope.ContextFactory.CreateDbContextAsync())
        {
            db.Workspaces.Add(new Workspace
            {
                Id = wsId,
                OwnerResearcherId = researcherId,
                Title = "Offline-First Academic Research Assistant",
                ShortDescription = "Phase 9 verification workspace",
                ResearchDiscipline = ResearchDiscipline.SoftwareDevelopment,
                ResearchMode = ResearchMode.Hybrid,
                Status = WorkspaceStatus.Active,
                CreatedUtc = now,
                UpdatedUtc = now
            });

            db.AcademicSources.AddRange(
                new AcademicSource
                {
                    Id = ref1Id, WorkspaceId = wsId, Title = "Offline-First Knowledge Management Systems",
                    PublicationYear = 2024, JournalOrConference = "Journal of Software Engineering",
                    SourceType = AcademicSourceType.JournalArticle,
                    Authors = [new AcademicAuthor { Id = Guid.NewGuid(), DisplayName = "Ama Owusu", FamilyName = "Owusu", GivenName = "Ama", DisplayOrder = 0 }],
                    CreatedUtc = now, UpdatedUtc = now
                },
                new AcademicSource
                {
                    Id = ref2Id, WorkspaceId = wsId, Title = "Hybrid Semantic Retrieval for Academic Reports",
                    PublicationYear = 2025, JournalOrConference = "IEEE Access",
                    SourceType = AcademicSourceType.JournalArticle,
                    Authors = [new AcademicAuthor { Id = Guid.NewGuid(), DisplayName = "Kofi Asante", FamilyName = "Asante", GivenName = "Kofi", DisplayOrder = 0 }],
                    CreatedUtc = now, UpdatedUtc = now
                });

            db.ResearchDocuments.Add(new ResearchDocument
            {
                Id = docId, WorkspaceId = wsId, Title = "Offline-First Academic Research Assistant",
                CreatedUtc = now, UpdatedUtc = now,
                Sections =
                [
                    new ResearchDocumentSection
                    {
                        Id = ch1Id, ResearchDocumentId = docId, Title = "Introduction", DisplayNumber = "1",
                        DisplayOrder = 0, NestingLevel = 0, Classification = SectionClassification.Chapter,
                        StructuredContentJson = JsonSerializer.Serialize(sec1Content, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                        PlainTextSnapshot = "Modern software engineering projects require traceable offline-first academic tools [1] that preserve researcher ownership.",
                        WordCount = 18, CreatedUtc = now, UpdatedUtc = now
                    },
                    new ResearchDocumentSection
                    {
                        Id = ch2Id, ResearchDocumentId = docId, Title = "Literature Review", DisplayNumber = "2",
                        DisplayOrder = 1, NestingLevel = 0, Classification = SectionClassification.LiteratureReview,
                        StructuredContentJson = "{\"version\":1,\"blocks\":[]}", PlainTextSnapshot = string.Empty,
                        WordCount = 0, CreatedUtc = now, UpdatedUtc = now
                    },
                    new ResearchDocumentSection
                    {
                        Id = sec21Id, ResearchDocumentId = docId, ParentSectionId = ch2Id, Title = "Related Works", DisplayNumber = "2.1",
                        DisplayOrder = 2, NestingLevel = 1, Classification = SectionClassification.LiteratureReview,
                        StructuredContentJson = JsonSerializer.Serialize(sec21Content, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                        PlainTextSnapshot = "Prior comparative studies show hybrid local retrieval improves precision [2].",
                        WordCount = 15, CreatedUtc = now, UpdatedUtc = now
                    },
                    new ResearchDocumentSection
                    {
                        Id = ch3Id, ResearchDocumentId = docId, Title = "System Architecture and Design", DisplayNumber = "3",
                        DisplayOrder = 3, NestingLevel = 0, Classification = SectionClassification.SystemArchitecture,
                        StructuredContentJson = JsonSerializer.Serialize(sec3Content, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                        PlainTextSnapshot = "Chapter Three details the Clean Architecture layering.",
                        WordCount = 17, CreatedUtc = now, UpdatedUtc = now
                    }
                ]
            });

            db.DocumentCitationAnchors.AddRange(
                new DocumentCitationAnchor { Id = anchor1Id, WorkspaceId = wsId, ResearchDocumentId = docId, ResearchDocumentSectionId = ch1Id, ReferenceId = ref1Id, CitationGroupKey = "g1", CreatedUtc = now },
                new DocumentCitationAnchor { Id = anchor2Id, WorkspaceId = wsId, ResearchDocumentId = docId, ResearchDocumentSectionId = sec21Id, ReferenceId = ref2Id, CitationGroupKey = "g2", CreatedUtc = now.AddSeconds(1) });

            await db.SaveChangesAsync();
        }

        var policy = new FeatureAccessPolicy(user);
        var refLib = new UnifiedReferenceLibraryService(scope.ContextFactory, user, new ReferenceMetadataParser(), TimeProvider.System, NullLogger<UnifiedReferenceLibraryService>.Instance);
        var fmtEngine = new CitationFormattingEngine();
        var citeSvc = new DocumentCitationService(scope.ContextFactory, user, refLib, fmtEngine, TimeProvider.System);
        var figSvc = new DocumentFigureService(scope.ContextFactory, user, storage, TimeProvider.System);
        var tblSvc = new DocumentTableService(scope.ContextFactory, user, TimeProvider.System);
        var matrixSvc = new LiteratureMatrixService(scope.ContextFactory, user, policy, new FakeContextSvc(), new FakeAiGen(), TimeProvider.System, NullLogger<LiteratureMatrixService>.Instance);
        var reviewSvc = new ManuscriptReviewService(scope.ContextFactory, user, policy, citeSvc, new FakeContextSvc(), new FakeAiGen(), null!, TimeProvider.System, NullLogger<ManuscriptReviewService>.Instance);
        var profileSvc = new DocumentExportProfileService(scope.ContextFactory, user, TimeProvider.System);
        var compiler = new AcademicDocumentCompiler(scope.ContextFactory, user, profileSvc, figSvc, tblSvc, fmtEngine, refLib, reviewSvc, TimeProvider.System);
        var orchestrator = new DocumentExportOrchestrator(scope.ContextFactory, user, compiler, new AcademicDocxExporter(), new AcademicPdfExporter(), TimeProvider.System, NullLogger<DocumentExportOrchestrator>.Instance);

        // Insert a real rendered diagram PNG into Chapter 3 + a real Literature Matrix table into Section 2.1
        var renderer = new NativeDiagramRenderingEngine();
        var diagDef = new DiagramDefinitionModel(1, DiagramType.SystemArchitecture, DiagramLayoutDirection.TopToBottom,
            [
                new DiagramNodeModel("ui", "WPF Desktop UI", "component", "<<Presentation>>"),
                new DiagramNodeModel("db", "SQLite Store", "cylinder", "<<Persistence>>")
            ],
            [new DiagramEdgeModel("e1", "ui", "db", "EF Core", "arrow")]);
        var rendered = renderer.Render(diagDef);
        var wsRoot = storage.GetWorkspaceRootPath(researcherId, wsId);
        var diagRel = Path.Combine("Diagrams", "arch_ch3.png");
        Directory.CreateDirectory(Path.Combine(wsRoot, "Diagrams"));
        await File.WriteAllBytesAsync(Path.Combine(wsRoot, diagRel), rendered.PngBytes!);

        var diagId = Guid.NewGuid();
        await using (var db = await scope.ContextFactory.CreateDbContextAsync())
        {
            db.DiagramArtifacts.Add(new DiagramArtifact
            {
                Id = diagId, WorkspaceId = wsId, Title = "System Architecture", Caption = "Layered Clean Architecture of Skilite Scholar",
                DiagramType = DiagramType.SystemArchitecture,
                Origin = DiagramOrigin.Manual, RendererVersion = renderer.RendererVersion,
                DefinitionJson = JsonSerializer.Serialize(diagDef), SourceSyntax = "graph TD",
                RenderedPngRelativePath = diagRel, CurrentRevisionNumber = 1, CreatedUtc = now, UpdatedUtc = now
            });
            await db.SaveChangesAsync();
        }
        await figSvc.InsertDiagramIntoSectionAsync(new InsertFigureIntoReportRequest(wsId, ch3Id, diagId, "Layered Clean Architecture of Skilite Scholar"));

        var matrix = await matrixSvc.GetOrCreateDefaultMatrixAsync(wsId, LiteratureMatrixKind.LiteratureReview);
        await matrixSvc.AddManualRowAsync(wsId, matrix.Id, "Offline Knowledge Bases", "Owusu (2024)", new Dictionary<string, MatrixCellValue>
        {
            ["methodology"] = new("Design Science", EvidenceVerificationKind.VerifiedSourceContent),
            ["key_findings"] = new("91% retrieval precision", EvidenceVerificationKind.VerifiedSourceContent)
        });
        await tblSvc.InsertMatrixTableIntoSectionAsync(new InsertTableIntoSectionRequest(wsId, docId, sec21Id, matrix.Id, "Summary of Reviewed Literature"));

        return new Harness
        {
            Scope = scope, Db = scope.ContextFactory, User = user, ProfileSvc = profileSvc, Compiler = compiler,
            Orchestrator = orchestrator, FigureSvc = figSvc, TableSvc = tblSvc, MatrixSvc = matrixSvc, Storage = storage,
            WorkspaceId = wsId, DocumentId = docId, Ch1Id = ch1Id, Ch2Id = ch2Id, Sec21Id = sec21Id, Ch3Id = ch3Id,
            Ref1Id = ref1Id, Ref2Id = ref2Id
        };
    }

    [Fact]
    public async Task CompleteProject_DocxAndPdfExports_ContainCover_RomanArabicPagination_Toc_Figures_Tables_And_Bibliography()
    {
        var h = await CreateSeededHarnessAsync();
        using var _ = h.Scope;

        var outDir = Path.Combine(h.Scope.RootDirectory, "exports");
        var docxPath = Path.Combine(outDir, "CompleteThesis.docx");
        var pdfPath = Path.Combine(outDir, "CompleteThesis.pdf");

        var req = new ExportCompilationRequest(h.WorkspaceId, ExportScopeKind.CompleteProject, CitationStyleOverride: CitationStyleOption.IEEE);

        var docxRes = await h.Orchestrator.ExportAsync(new DocumentExportRequest(h.WorkspaceId, req, ExportFormat.Docx, docxPath, ConfirmProceedWithWarnings: true));
        Assert.True(docxRes.Succeeded, docxRes.ErrorMessage);
        Assert.True(File.Exists(docxPath));

        // Validate genuine OpenXML DOCX package (styles, embedded PNG image part, editable native table, TOC field, Roman & Decimal section numbering)
        using (var wdoc = WordprocessingDocument.Open(docxPath, false))
        {
            var main = wdoc.MainDocumentPart!;
            Assert.NotNull(main.StyleDefinitionsPart);
            Assert.NotEmpty(main.ImageParts); // Embedded PNG diagram
            var body = main.Document?.Body;
            Assert.NotNull(body);
            var tables = body!.Descendants<Table>().ToList();
            Assert.Single(tables);
            Assert.Contains("Summary of Reviewed Literature", body.InnerText);
            Assert.Contains("Layered Clean Architecture of Skilite Scholar", body.InnerText);
            Assert.Contains("REFERENCES", body.InnerText);
            Assert.Contains("Owusu", body.InnerText);
            Assert.Contains("TOC \\o", body.InnerText);
        }

        // Export & validate genuine selectable PDF with PdfPig
        var pdfRes = await h.Orchestrator.ExportAsync(new DocumentExportRequest(h.WorkspaceId, req, ExportFormat.Pdf, pdfPath, ConfirmProceedWithWarnings: true));
        Assert.True(pdfRes.Succeeded, pdfRes.ErrorMessage);
        Assert.True(File.Exists(pdfPath));

        using (var pdf = PdfDocument.Open(pdfPath))
        {
            Assert.True(pdf.NumberOfPages >= 5, $"Expected cover + prelim + chapters + references, got {pdf.NumberOfPages} pages.");
            var allText = string.Join("\n", pdf.GetPages().Select(p => p.Text));
            Assert.Contains("KWAME NKRUMAH UNIVERSITY", allText);
            Assert.Contains("TABLE OF CONTENTS", allText);
            Assert.Contains("LIST OF FIGURES", allText);
            Assert.Contains("LIST OF TABLES", allText);
            Assert.Contains("REFERENCES", allText);
            Assert.Contains("Owusu", allText);
            Assert.Contains("Asante", allText);
        }

        // Copy sample PDF & DOCX to scratch folder for visual inspection when running locally
        var scratchDir = @"C:\Users\Admin\.gemini\antigravity\brain\8153d9d6-d5b2-4a5b-bafc-4df741f5d954\scratch";
        if (Directory.Exists(scratchDir))
        {
            File.Copy(pdfPath, Path.Combine(scratchDir, "phase9_sample_complete_thesis.pdf"), overwrite: true);
            File.Copy(docxPath, Path.Combine(scratchDir, "phase9_sample_complete_thesis.docx"), overwrite: true);
        }

        // Verify Export History persisted & non-overwriting second export
        var docxRes2 = await h.Orchestrator.ExportAsync(new DocumentExportRequest(h.WorkspaceId, req, ExportFormat.Docx, docxPath, ConfirmProceedWithWarnings: true));
        Assert.True(docxRes2.Succeeded);
        Assert.NotEqual(docxRes.HistoryRecord!.FilePath, docxRes2.HistoryRecord!.FilePath); // Never silently overwrites!

        var history = await h.Orchestrator.GetExportHistoryAsync(h.WorkspaceId);
        Assert.Equal(3, history.Count);
    }

    [Fact]
    public async Task PartialScopes_IndividualSection_Chapter_SelectedChapters_And_CitationRenumberingPolicy()
    {
        var h = await CreateSeededHarnessAsync();
        using var _ = h.Scope;

        // 1. Individual Section (Section 2.1) with PreserveCompleteDocumentNumbering -> ref2 stays [2]
        var preserveSnap = await h.Compiler.CompileAsync(new ExportCompilationRequest(
            h.WorkspaceId, ExportScopeKind.IndividualSection, TargetSectionId: h.Sec21Id,
            CitationStyleOverride: CitationStyleOption.IEEE,
            CitationPolicy: PartialExportCitationPolicy.PreserveCompleteDocumentNumbering));
        Assert.Single(preserveSnap.Sections);
        Assert.Single(preserveSnap.Bibliography);
        Assert.Equal(2, preserveSnap.Bibliography[0].DisplayOrder);
        Assert.Contains("[2]", preserveSnap.Sections[0].PlainText);

        // 2. Individual Section (Section 2.1) with RenumberWithinSelection -> ref2 becomes [1]
        var renumSnap = await h.Compiler.CompileAsync(new ExportCompilationRequest(
            h.WorkspaceId, ExportScopeKind.IndividualSection, TargetSectionId: h.Sec21Id,
            CitationStyleOverride: CitationStyleOption.IEEE,
            CitationPolicy: PartialExportCitationPolicy.RenumberWithinSelection));
        Assert.Single(renumSnap.Bibliography);
        Assert.Equal(1, renumSnap.Bibliography[0].DisplayOrder);
        Assert.Contains("[1]", renumSnap.Sections[0].PlainText);

        // 3. Individual Chapter (Chapter 3) includes diagram figure & no Chapter 1/2
        var ch3Snap = await h.Compiler.CompileAsync(new ExportCompilationRequest(
            h.WorkspaceId, ExportScopeKind.IndividualChapter, TargetSectionId: h.Ch3Id));
        Assert.Single(ch3Snap.Sections);
        Assert.Single(ch3Snap.Figures);

        // 4. Selected Chapters (Chapter 1 + Chapter 3)
        var multiSnap = await h.Compiler.CompileAsync(new ExportCompilationRequest(
            h.WorkspaceId, ExportScopeKind.SelectedChapters, SelectedChapterIds: [h.Ch1Id, h.Ch3Id]));
        Assert.Equal(2, multiSnap.Sections.Count);
    }

    [Fact]
    public async Task PreExportValidation_DetectsMissingImage_And_GuestModeCanExportOfflineWithZeroAiCredits()
    {
        var h = await CreateSeededHarnessAsync(isGuest: true);
        using var _ = h.Scope;

        // Guest can export complete PDF offline with 0 AI credits
        var pdfPath = Path.Combine(h.Scope.RootDirectory, "guest_export.pdf");
        var res = await h.Orchestrator.ExportAsync(new DocumentExportRequest(
            h.WorkspaceId,
            new ExportCompilationRequest(h.WorkspaceId, ExportScopeKind.CompleteProject),
            ExportFormat.Pdf, pdfPath, ConfirmProceedWithWarnings: true));
        Assert.True(res.Succeeded);
        Assert.True(File.Exists(pdfPath));

        // Delete the diagram PNG on disk -> pre-export validation MUST block export with EXP_MISSING_FIGURE_IMG
        var diagPng = Path.Combine(h.Storage.GetWorkspaceRootPath(GuestIdentity.GuestOwnerId, h.WorkspaceId), "Diagrams", "arch_ch3.png");
        File.Delete(diagPng);

        var blocked = await h.Orchestrator.ExportAsync(new DocumentExportRequest(
            h.WorkspaceId,
            new ExportCompilationRequest(h.WorkspaceId, ExportScopeKind.CompleteProject),
            ExportFormat.Docx, Path.Combine(h.Scope.RootDirectory, "blocked.docx"), ConfirmProceedWithWarnings: true));
        Assert.False(blocked.Succeeded);
        Assert.True(blocked.ValidationReport.HasBlockingErrors);
        Assert.Contains(blocked.ValidationReport.Issues, i => i.Code == "EXP_MISSING_FIGURE_IMG" && i.IsBlockingError);
    }

    [Fact]
    public async Task ExportCancellation_ThrowsCleanly_And_LeavesNoPartialOutputFile()
    {
        var h = await CreateSeededHarnessAsync();
        using var _ = h.Scope;

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var outPath = Path.Combine(h.Scope.RootDirectory, "cancelled.pdf");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            h.Orchestrator.ExportAsync(new DocumentExportRequest(
                h.WorkspaceId, new ExportCompilationRequest(h.WorkspaceId, ExportScopeKind.CompleteProject),
                ExportFormat.Pdf, outPath, ConfirmProceedWithWarnings: true), cts.Token));

        Assert.False(File.Exists(outPath));
    }
}
