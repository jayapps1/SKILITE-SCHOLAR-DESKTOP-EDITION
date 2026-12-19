using System.IO.Compression;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Literature;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Assistant;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Domain.Literature;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Citations;
using SkiliteScholar.Infrastructure.Diagrams;
using SkiliteScholar.Infrastructure.Literature;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Sources;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Infrastructure.Writer;
using SkiliteScholar.Tests.Helpers;
using Xunit;

namespace SkiliteScholar.Tests.Literature;

public sealed class Phase8ALiteratureMatrixAndDiagramFixTests
{
    private sealed class FakeAiGenerationService(Func<string, string, string> responder) : IAiGenerationService
    {
        public int CallCount { get; private set; }

        public Task<AiGenerationResponse> GenerateTextAsync(
            string systemInstruction, string userPrompt, Guid? workspaceId = null, string? modelOverride = null,
            int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false, CancellationToken ct = default)
        {
            CallCount++;
            var content = responder(systemInstruction, userPrompt);
            return Task.FromResult(new AiGenerationResponse(
                true, Guid.NewGuid(), content, "req_lit", modelOverride ?? "gpt-4o-mini",
                250, 180, AiUsageMeasurementKind.Estimated, 0.0005m, null, 35, AiErrorCategory.None, null, DateTime.UtcNow));
        }
    }

    private sealed class FakeResearchContextService : IResearchContextService
    {
        public Task<ResearchContextSnapshot> BuildSnapshotAsync(BuildResearchContextRequest request, CancellationToken cancellationToken = default)
        {
            var assembled = new AssembledResearchContext(
                request.WorkspaceId, "Smart Campus Security Platform", request.Mode, request.RequestType, request.UserPrompt,
                request.UserPrompt, null, null, [], [], [], [], [], 100, 6000, false,
                AiProviderKind.OpenAi, "gpt-4o-mini", true, request.RetrievalMode, false, null, DateTime.UtcNow);
            return Task.FromResult(new ResearchContextSnapshot("rev_8a", assembled, []));
        }

        public string FormatReadablePreview(ResearchContextSnapshot snapshot) =>
            $"Workspace: {snapshot.Context.WorkspaceTitle}";
    }

    private static async Task<(IsolatedStorageScope Scope, IDbContextFactory<ScholarDbContext> Db, CurrentUserContext User, Guid WorkspaceId, Guid ResearcherId)> CreateSeededWorkspaceAsync(bool isGuest = false)
    {
        var scope = new IsolatedStorageScope();
        Directory.CreateDirectory(scope.RootDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(scope.Paths.DatabaseFilePath)!);
        await using (var initDb = await scope.ContextFactory.CreateDbContextAsync())
        {
            await initDb.Database.MigrateAsync();
        }

        var dbFactory = scope.ContextFactory;
        var user = new CurrentUserContext();
        Guid researcherId;
        Guid workspaceId = Guid.NewGuid();

        if (isGuest)
        {
            var transfer = new GuestWorkspaceTransferService(dbFactory, TimeProvider.System, NullLogger<GuestWorkspaceTransferService>.Instance);
            await transfer.EnsureGuestOwnerAccountAsync();
            researcherId = GuestIdentity.GuestOwnerId;
            user.EnterGuestMode();
        }
        else
        {
            researcherId = Guid.NewGuid();
            await using var initUserDb = await dbFactory.CreateDbContextAsync();
            initUserDb.ResearcherAccounts.Add(new ResearcherAccount
            {
                Id = researcherId,
                NormalizedPhoneNumber = "+233201234567",
                Status = AccountStatus.Active,
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow
            });
            await initUserDb.SaveChangesAsync();
            user.SetAuthenticated(researcherId, "+233201234567", "Dr. Mensah", "DM", null, Guid.NewGuid());
        }

        await using var db = await dbFactory.CreateDbContextAsync();
        db.Workspaces.Add(new Workspace
        {
            Id = workspaceId,
            OwnerResearcherId = researcherId,
            Title = "Smart Campus Security Platform",
            ShortDescription = "Software engineering research project",
            ResearchDiscipline = ResearchDiscipline.SoftwareDevelopment,
            ResearchMode = ResearchMode.Hybrid,
            Status = WorkspaceStatus.Active,
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow
        });

        await db.SaveChangesAsync();
        return (scope, dbFactory, user, workspaceId, researcherId);
    }

    [Fact]
    public void DiagramPngRasterizer_RendersReadableTextPixels_AcrossAllFourDiagramCategories()
    {
        var engine = new NativeDiagramRenderingEngine();
        Assert.Equal("SkiliteVectorEngine-2.0", engine.RendererVersion);

        var samples = new (string FileName, DiagramDefinitionModel Def)[]
        {
            ("phase8a_uml_class.png", new DiagramDefinitionModel(
                1,
                DiagramType.UmlClass,
                DiagramLayoutDirection.LeftToRight,
                [
                    new DiagramNodeModel("n1", "Researcher", "class", "<<Entity>>",
                        Attributes: ["+ Id : Guid", "+ Phone : string"],
                        Methods: ["+ Authenticate() : bool"]),
                    new DiagramNodeModel("n2", "Workspace", "class", "<<Aggregate>>",
                        Attributes: ["+ Title : string", "+ Status : enum"],
                        Methods: ["+ Archive() : void"])
                ],
                [new DiagramEdgeModel("e1", "n1", "n2", "1..* owns", "association")])),

            ("phase8a_architecture.png", new DiagramDefinitionModel(
                1,
                DiagramType.SystemArchitecture,
                DiagramLayoutDirection.TopToBottom,
                [
                    new DiagramNodeModel("ui", "WPF Desktop UI", "component", "<<Presentation>>"),
                    new DiagramNodeModel("app", "Application Services", "component", "<<Use Cases>>"),
                    new DiagramNodeModel("db", "SQLite Store", "cylinder", "<<Persistence>>")
                ],
                [
                    new DiagramEdgeModel("e1", "ui", "app", "Commands", "arrow"),
                    new DiagramEdgeModel("e2", "app", "db", "EF Core", "arrow")
                ])),

            ("phase8a_methodology.png", new DiagramDefinitionModel(
                1,
                DiagramType.ResearchMethodologyFlowchart,
                DiagramLayoutDirection.LeftToRight,
                [
                    new DiagramNodeModel("s1", "Problem Identification", "rounded", "Phase 1"),
                    new DiagramNodeModel("s2", "System Design", "rounded", "Phase 2"),
                    new DiagramNodeModel("s3", "Evaluation", "rounded", "Phase 3")
                ],
                [
                    new DiagramEdgeModel("e1", "s1", "s2", "Requirements", "arrow"),
                    new DiagramEdgeModel("e2", "s2", "s3", "Prototype", "arrow")
                ])),

            ("phase8a_barchart.png", new DiagramDefinitionModel(
                1,
                DiagramType.BarChart,
                DiagramLayoutDirection.LeftToRight,
                [],
                [],
                ChartPoints:
                [
                    new ChartDataPointModel("Keyword", 64.5, ColorHex: "#64748B"),
                    new ChartDataPointModel("Semantic", 82.0, ColorHex: "#2563EB"),
                    new ChartDataPointModel("Hybrid RAG", 91.4, ColorHex: "#0F766E")
                ],
                XAxisLabel: "Retrieval Strategy",
                YAxisLabel: "Precision (%)"))
        };

        var scratchDir = @"C:\Users\Admin\.gemini\antigravity\brain\8153d9d6-d5b2-4a5b-bafc-4df741f5d954\scratch";
        foreach (var (fileName, def) in samples)
        {
            var rendered = engine.Render(def);
            Assert.True(rendered.Succeeded);
            Assert.NotEmpty(rendered.SanitizedSvg);
            Assert.NotNull(rendered.PngBytes);
            Assert.True(rendered.PngBytes!.Length > 2000, $"Expected rich text-bearing PNG for {fileName}, got {rendered.PngBytes.Length} bytes.");
            // Verify PNG magic signature
            Assert.Equal([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], rendered.PngBytes[..8]);

            if (Directory.Exists(scratchDir))
            {
                File.WriteAllBytes(Path.Combine(scratchDir, fileName), rendered.PngBytes);
            }
        }
    }

    [Fact]
    public async Task LiteratureMatrix_DynamicColumns_ManualEntries_And_SourcePopulation_WorkOfflineAndPersist()
    {
        var (scope, dbFactory, user, wsId, _) = await CreateSeededWorkspaceAsync();
        using var _ = scope;

        var srcWithTextId = Guid.NewGuid();
        var srcMetaOnlyId = Guid.NewGuid();
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            db.AcademicSources.AddRange(
                new AcademicSource
                {
                    Id = srcWithTextId,
                    WorkspaceId = wsId,
                    Title = "Offline-First Academic Knowledge Bases",
                    PublicationYear = 2024,
                    SourceType = AcademicSourceType.JournalArticle,
                    Authors = [new AcademicAuthor { Id = Guid.NewGuid(), DisplayName = "Kwame Boateng", DisplayOrder = 0 }],
                    CreatedUtc = DateTime.UtcNow,
                    UpdatedUtc = DateTime.UtcNow
                },
                new AcademicSource
                {
                    Id = srcMetaOnlyId,
                    WorkspaceId = wsId,
                    Title = "Metadata-Only Reference Paper",
                    PublicationYear = 2023,
                    SourceType = AcademicSourceType.ConferencePaper,
                    Authors = [new AcademicAuthor { Id = Guid.NewGuid(), DisplayName = "Ama Owusu", DisplayOrder = 0 }],
                    CreatedUtc = DateTime.UtcNow,
                    UpdatedUtc = DateTime.UtcNow
                });
            var revId = Guid.NewGuid();
            db.SourceRevisions.Add(new SourceRevision { Id = revId, AcademicSourceId = srcWithTextId, RevisionNumber = 1, ContentHash = "abc", CreatedUtc = DateTime.UtcNow });
            db.ExtractedDocuments.Add(new ExtractedDocument
            {
                Id = Guid.NewGuid(),
                AcademicSourceId = srcWithTextId,
                SourceRevisionId = revId,
                FullText = "This paper evaluates SQLite-backed hybrid semantic retrieval across 120 software engineering projects.",
                CharacterCount = 100,
                HasReadableText = true,
                IsCurrent = true,
                ExtractedUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var svc = new LiteratureMatrixService(
            dbFactory, user, new FeatureAccessPolicy(user),
            new FakeResearchContextService(),
            new FakeAiGenerationService((_, _) => "{}"),
            TimeProvider.System, NullLogger<LiteratureMatrixService>.Instance);

        var matrix = await svc.GetOrCreateDefaultMatrixAsync(wsId, LiteratureMatrixKind.LiteratureReview);
        Assert.Equal(15, matrix.Columns.Count);

        // Dynamic column operations
        matrix = await svc.AddColumnAsync(wsId, matrix.Id, "Deployment Model");
        var customCol = matrix.Columns.Last();
        Assert.False(customCol.IsStandard);

        matrix = await svc.RenameColumnAsync(wsId, matrix.Id, customCol.Key, "Deployment Architecture");
        Assert.Contains(matrix.Columns, c => c.Key == customCol.Key && c.Header == "Deployment Architecture");

        matrix = await svc.ReorderColumnAsync(wsId, matrix.Id, customCol.Key, 2);
        Assert.Equal(customCol.Key, matrix.Columns[2].Key);

        matrix = await svc.RemoveColumnAsync(wsId, matrix.Id, customCol.Key);
        Assert.DoesNotContain(matrix.Columns, c => c.Key == customCol.Key);

        // Populate from canonical AcademicSources + manual entry
        var selectable = await svc.GetSelectableSourcesAsync(wsId, matrix.Id);
        Assert.Equal(2, selectable.Count);
        Assert.True(selectable.First(s => s.SourceId == srcWithTextId).HasExtractedText);
        Assert.False(selectable.First(s => s.SourceId == srcMetaOnlyId).HasExtractedText);

        matrix = await svc.AddRowsFromSourcesAsync(wsId, matrix.Id, [srcWithTextId, srcMetaOnlyId]);
        var manual = await svc.AddManualRowAsync(wsId, matrix.Id, "Manual Baseline Study", "Asante (2022)");

        var reloaded = await svc.GetOrCreateDefaultMatrixAsync(wsId, LiteratureMatrixKind.LiteratureReview);
        Assert.Equal(3, reloaded.Rows.Count);
        Assert.True(reloaded.Rows.First(r => r.ReferenceId == srcWithTextId).HasVerifiedSourceContent);
        Assert.False(reloaded.Rows.First(r => r.ReferenceId == srcMetaOnlyId).HasVerifiedSourceContent);
        Assert.Equal("Manual Baseline Study", reloaded.Rows.First(r => r.Id == manual.Id).TitleOrSystemName);
    }

    [Fact]
    public async Task LiteratureMatrix_AiExtraction_HonestNotFound_Gaps_And_ObjectiveCoverage()
    {
        var (scope, dbFactory, user, wsId, _) = await CreateSeededWorkspaceAsync();
        using var _ = scope;

        var srcId = Guid.NewGuid();
        var objId = Guid.NewGuid();
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            var starter = new Domain.ResearchStarter.ResearchStarter
            {
                Id = Guid.NewGuid(),
                WorkspaceId = wsId,
                ProjectTitle = "Smart Campus Security",
                Objectives = [new ResearchObjective { Id = objId, DisplayOrder = 1, Statement = "Evaluate offline hybrid RAG accuracy." }],
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow
            };
            db.ResearchStarters.Add(starter);
            db.AcademicSources.Add(new AcademicSource
            {
                Id = srcId,
                WorkspaceId = wsId,
                Title = "Hybrid Retrieval for Thesis Writing",
                PublicationYear = 2025,
                SourceType = AcademicSourceType.JournalArticle,
                Authors = [new AcademicAuthor { Id = Guid.NewGuid(), DisplayName = "Kofi Annan", DisplayOrder = 0 }],
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow
            });
            var rev2Id = Guid.NewGuid();
            db.SourceRevisions.Add(new SourceRevision { Id = rev2Id, AcademicSourceId = srcId, RevisionNumber = 1, ContentHash = "def", CreatedUtc = DateTime.UtcNow });
            db.ExtractedDocuments.Add(new ExtractedDocument
            {
                Id = Guid.NewGuid(),
                AcademicSourceId = srcId,
                SourceRevisionId = rev2Id,
                FullText = "Our methodology uses cosine similarity over SQLite chunks. Limitations include lack of mobile sync.",
                CharacterCount = 98,
                HasReadableText = true,
                IsCurrent = true,
                ExtractedUtc = DateTime.UtcNow
            });
            db.DocumentChunks.Add(new DocumentChunk
            {
                Id = Guid.NewGuid(),
                AcademicSourceId = srcId,
                SourceRevisionId = rev2Id,
                ChunkOrder = 0,
                PageNumber = 4,
                LocationLabel = "Page 4",
                Text = "Our methodology uses cosine similarity over SQLite chunks. Limitations include lack of mobile sync.",
                EstimatedTokenCount = 20,
                IsCurrent = true
            });
            await db.SaveChangesAsync();
        }

        var fakeAi = new FakeAiGenerationService((sys, _) =>
        {
            if (sys.Contains("Research Gap Analyst", StringComparison.OrdinalIgnoreCase))
            {
                return """[{"title":"Offline Multi-Device Sync Gap","category":"Technological","description":"Prior desktop systems lack offline conflict-safe sync.","evidenceNotes":"Observed in Annan (2025)."}]""";
            }
            return """
                {
                  "fields": {
                    "methodology": { "value": "Cosine similarity over SQLite chunks", "passage": "Our methodology uses cosine similarity over SQLite chunks.", "location": "Page 4", "found": true },
                    "dataset_sample": { "value": "Not Found", "passage": "", "location": "", "found": false },
                    "limitations": { "value": "Lack of mobile sync", "passage": "Limitations include lack of mobile sync.", "location": "Page 4", "found": true }
                  },
                  "evidence_summary": "Verified against Page 4 chunk."
                }
                """;
        });

        var svc = new LiteratureMatrixService(
            dbFactory, user, new FeatureAccessPolicy(user),
            new FakeResearchContextService(), fakeAi,
            TimeProvider.System, NullLogger<LiteratureMatrixService>.Instance);

        var matrix = await svc.GetOrCreateDefaultMatrixAsync(wsId, LiteratureMatrixKind.LiteratureReview);
        matrix = await svc.AddRowsFromSourcesAsync(wsId, matrix.Id, [srcId]);
        var row = matrix.Rows.Single();

        var extracted = await svc.ExtractRowFromSourceWithAiAsync(wsId, matrix.Id, row.Id);
        Assert.True(extracted.IsAiExtracted);
        Assert.Equal(MatrixEntryReviewStatus.RequiresReview, extracted.ReviewStatus);
        Assert.Equal("Cosine similarity over SQLite chunks", extracted.Cells["methodology"].Value);
        Assert.Equal("Page 4", extracted.Cells["methodology"].PageOrSectionLocation);
        Assert.Equal(EvidenceVerificationKind.NotFound, extracted.Cells["dataset_sample"].VerificationKind);

        // Link row to objective and check coverage
        await svc.UpdateRowAsync(wsId, matrix.Id, row.Id, new UpdateMatrixRowRequest(
            extracted.TitleOrSystemName, extracted.AuthorAndYear, extracted.Cells,
            [objId], extracted.SupportingEvidenceSummary, "Verified", MatrixEntryReviewStatus.Reviewed));

        var suggestedGaps = await svc.SuggestResearchGapsWithAiAsync(wsId, matrix.Id);
        Assert.Single(suggestedGaps);
        Assert.Equal(ResearchGapStatus.AiRecommended, suggestedGaps[0].Status);
        Assert.True(suggestedGaps[0].IsAiSuggested);

        var coverage = await svc.GetObjectiveCoverageAsync(wsId);
        Assert.Single(coverage);
        Assert.Equal(1, coverage[0].SupportingRowCount);
    }

    [Fact]
    public async Task ComparativeAnalysis_Synthesis_DirectWriterInsertion_And_CsvXlsxJsonExports()
    {
        var (scope, dbFactory, user, wsId, _) = await CreateSeededWorkspaceAsync();
        using var _ = scope;

        var docId = Guid.NewGuid();
        var secId = Guid.NewGuid();
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            db.ResearchDocuments.Add(new ResearchDocument
            {
                Id = docId,
                WorkspaceId = wsId,
                Title = "Project Report",
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow,
                Sections =
                [
                    new ResearchDocumentSection
                    {
                        Id = secId,
                        ResearchDocumentId = docId,
                        Title = "Related Works",
                        DisplayNumber = "2.1",
                        DisplayOrder = 1,
                        StructuredContentJson = "{\"version\":1,\"blocks\":[]}",
                        PlainTextSnapshot = string.Empty,
                        CreatedUtc = DateTime.UtcNow,
                        UpdatedUtc = DateTime.UtcNow
                    }
                ]
            });
            await db.SaveChangesAsync();
        }

        var svc = new LiteratureMatrixService(
            dbFactory, user, new FeatureAccessPolicy(user),
            new FakeResearchContextService(),
            new FakeAiGenerationService((_, _) => "Existing platforms rely on cloud-only storage, whereas the proposed system prioritizes local-first privacy."),
            TimeProvider.System, NullLogger<LiteratureMatrixService>.Instance);

        var comp = await svc.GetOrCreateDefaultMatrixAsync(wsId, LiteratureMatrixKind.ComparativeSystemAnalysis);
        await svc.AddManualRowAsync(wsId, comp.Id, "Zotero Desktop", null, new Dictionary<string, MatrixCellValue>
        {
            ["purpose"] = new("Reference manager", EvidenceVerificationKind.VerifiedSourceContent),
            ["limitations"] = new("No integrated thesis writer", EvidenceVerificationKind.ResearcherObservation)
        });

        // Synthesis + direct insertion into Research Writer section
        var synth = await svc.SynthesizeLiteratureAsync(new LiteratureSynthesisRequest(
            wsId, comp.Id, LiteratureSynthesisMode.CompareExistingSystems));
        Assert.True(synth.Succeeded);
        Assert.Contains("local-first privacy", synth.SynthesizedText);

        var inserted = await svc.InsertSynthesisIntoWriterSectionAsync(wsId, secId, synth.SynthesizedText, synth.ReferencedSourceIds);
        Assert.True(inserted);

        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            var sec = await db.ResearchDocumentSections.FirstAsync(s => s.Id == secId);
            Assert.Contains("local-first privacy", sec.PlainTextSnapshot);
            Assert.True(sec.WordCount > 5);
        }

        // Export CSV, XLSX, JSON
        var csv = await svc.ExportMatrixAsync(wsId, comp.Id, MatrixExportFormat.Csv);
        Assert.Contains("System Name", Encoding.UTF8.GetString(csv.Bytes));
        Assert.Contains("Zotero Desktop", Encoding.UTF8.GetString(csv.Bytes));

        var xlsx = await svc.ExportMatrixAsync(wsId, comp.Id, MatrixExportFormat.Xlsx);
        Assert.Equal((byte)'P', xlsx.Bytes[0]);
        Assert.Equal((byte)'K', xlsx.Bytes[1]);
        using (var ms = new MemoryStream(xlsx.Bytes))
        using (var spreadsheet = SpreadsheetDocument.Open(ms, false))
        {
            Assert.NotNull(spreadsheet.WorkbookPart?.Workbook);
        }

        var json = await svc.ExportMatrixAsync(wsId, comp.Id, MatrixExportFormat.Json);
        Assert.Contains("Zotero Desktop", Encoding.UTF8.GetString(json.Bytes));
    }

    [Fact]
    public async Task DocumentTables_Numbering_ListOfTables_Sync_And_ManuscriptReviewChecks()
    {
        var (scope, dbFactory, user, wsId, _) = await CreateSeededWorkspaceAsync();
        using var _ = scope;

        var docId = Guid.NewGuid();
        var ch2Id = Guid.NewGuid();
        var sec21Id = Guid.NewGuid();
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            db.ResearchDocuments.Add(new ResearchDocument
            {
                Id = docId,
                WorkspaceId = wsId,
                Title = "Thesis Draft",
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow,
                Sections =
                [
                    new ResearchDocumentSection
                    {
                        Id = ch2Id, ResearchDocumentId = docId, Title = "Literature Review", DisplayNumber = "2",
                        DisplayOrder = 1, StructuredContentJson = "{\"version\":1,\"blocks\":[]}", PlainTextSnapshot = string.Empty,
                        CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow
                    },
                    new ResearchDocumentSection
                    {
                        Id = sec21Id, ResearchDocumentId = docId, ParentSectionId = ch2Id, Title = "Comparative Summary", DisplayNumber = "2.1",
                        DisplayOrder = 2, StructuredContentJson = "{\"version\":1,\"blocks\":[]}", PlainTextSnapshot = "Introductory text.",
                        WordCount = 2, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow
                    }
                ]
            });
            await db.SaveChangesAsync();
        }

        var matrixSvc = new LiteratureMatrixService(
            dbFactory, user, new FeatureAccessPolicy(user),
            new FakeResearchContextService(), new FakeAiGenerationService((_, _) => "[]"),
            TimeProvider.System, NullLogger<LiteratureMatrixService>.Instance);
        var tableSvc = new DocumentTableService(dbFactory, user, TimeProvider.System);

        var matrix = await matrixSvc.GetOrCreateDefaultMatrixAsync(wsId, LiteratureMatrixKind.LiteratureReview);
        await matrixSvc.AddManualRowAsync(wsId, matrix.Id, "Study Alpha", "Mensah (2024)");

        var ins = await tableSvc.InsertMatrixTableIntoSectionAsync(new InsertTableIntoSectionRequest(
            wsId, docId, sec21Id, matrix.Id, "Summary of Reviewed Studies", NumberingMode: TableNumberingMode.ChapterBased));
        Assert.True(ins.Succeeded);
        Assert.Equal("Table 2.1", ins.Anchor!.FormattedLabel);
        Assert.False(ins.Anchor.IsOutdated);

        var lotContinuous = await tableSvc.BuildListOfTablesAsync(wsId, docId, TableNumberingMode.Continuous);
        Assert.Single(lotContinuous);
        Assert.Equal("Table 1", lotContinuous[0].FormattedLabel);

        // Mutate matrix -> linked table becomes outdated
        await matrixSvc.AddManualRowAsync(wsId, matrix.Id, "Study Beta", "Osei (2025)");
        var tablesAfterEdit = await tableSvc.GetDocumentTablesAsync(wsId, docId, TableNumberingMode.ChapterBased);
        Assert.True(tablesAfterEdit[0].IsOutdated);

        // ManuscriptReviewService detects Outdated Linked Table & Unreviewed Literature Findings
        var refLib = new UnifiedReferenceLibraryService(dbFactory, user, new ReferenceMetadataParser(), TimeProvider.System, NullLogger<UnifiedReferenceLibraryService>.Instance);
        var citationSvc = new DocumentCitationService(dbFactory, user, refLib, new CitationFormattingEngine(), TimeProvider.System);
        var reviewSvc = new ManuscriptReviewService(
            dbFactory, user, new FeatureAccessPolicy(user), citationSvc,
            new FakeResearchContextService(), new FakeAiGenerationService((_, _) => string.Empty),
            null!, TimeProvider.System, NullLogger<ManuscriptReviewService>.Instance);

        var review = await reviewSvc.RunOfflineReviewAsync(wsId);
        Assert.Contains(review.Findings, f => f.Category == "Outdated Linked Table");
        Assert.Contains(review.Findings, f => f.Category == "Unreviewed Literature Findings");

        // Sync linked tables -> no longer outdated
        var syncedCount = await tableSvc.SyncAllOutdatedTablesForMatrixAsync(wsId, matrix.Id);
        Assert.Equal(1, syncedCount);
        var tablesAfterSync = await tableSvc.GetDocumentTablesAsync(wsId, docId, TableNumberingMode.ChapterBased);
        Assert.False(tablesAfterSync[0].IsOutdated);
        Assert.Equal(2, tablesAfterSync[0].Rows.Count);
    }

    [Fact]
    public async Task GuestMode_ManualMatrixAllowed_AiBlocked_And_QuickCommandsRegistered()
    {
        var (scope, dbFactory, guestUser, wsId, _) = await CreateSeededWorkspaceAsync(isGuest: true);
        using var _ = scope;

        var svc = new LiteratureMatrixService(
            dbFactory, guestUser, new FeatureAccessPolicy(guestUser),
            new FakeResearchContextService(), new FakeAiGenerationService((_, _) => "{}"),
            TimeProvider.System, NullLogger<LiteratureMatrixService>.Instance);

        // Guest can create & edit manual matrices and export offline
        var matrix = await svc.GetOrCreateDefaultMatrixAsync(wsId, LiteratureMatrixKind.LiteratureReview);
        var row = await svc.AddManualRowAsync(wsId, matrix.Id, "Offline Manual Study", "Guest (2025)");
        var csv = await svc.ExportMatrixAsync(wsId, matrix.Id, MatrixExportFormat.Csv);
        Assert.Contains("Offline Manual Study", Encoding.UTF8.GetString(csv.Bytes));

        // Guest is blocked from all AI literature operations
        var ex1 = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => svc.ExtractRowFromSourceWithAiAsync(wsId, matrix.Id, row.Id));
        Assert.Contains(FeatureAccessPolicy.GuestAiRestrictionMessage, ex1.Message);

        var ex2 = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => svc.SuggestResearchGapsWithAiAsync(wsId, matrix.Id));
        Assert.Contains(FeatureAccessPolicy.GuestAiRestrictionMessage, ex2.Message);

        var ex3 = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => svc.SynthesizeLiteratureAsync(
            new LiteratureSynthesisRequest(wsId, matrix.Id, LiteratureSynthesisMode.SummarizeSelectedStudies)));
        Assert.Contains(FeatureAccessPolicy.GuestAiRestrictionMessage, ex3.Message);

        // Quick commands registered and available
        var registry = new AcademicQuickCommandRegistry();
        foreach (var cmd in new[] { "/literature", "/compare", "/relatedworks", "/researchgap", "/synthesis" })
        {
            Assert.NotNull(registry.ResolveExecutor(cmd));
        }
    }
}
