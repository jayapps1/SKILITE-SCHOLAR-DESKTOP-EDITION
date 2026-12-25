using System.Text.Json;
using DocumentFormat.OpenXml;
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
using SkiliteScholar.Domain.Analysis;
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
using Xunit;
using A = DocumentFormat.OpenXml.Drawing;

namespace SkiliteScholar.Tests.Export;

/// <summary>
/// Phase 6 automated verification suite covering Two-Way &amp; Three-Way Comparison,
/// Structural Matching, Paragraph/Word Diffs, Conflict Detection, Selective Merge Actions,
/// Manual Conflict Resolution, Citation &amp; Statistical Protection, Table &amp; Figure Comparison,
/// Supervisor Feedback, Saved Sessions, Concurrency Guards, Revision Restoration, and Offline Export.
/// </summary>
public sealed class DocumentComparisonAndMergeTests
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private static readonly byte[] PngA = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
    private static readonly byte[] PngB = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAEklEQVR42mNk+M9QzwAEjDAGACcBA/+8+98PAAAAAElFTkSuQmCC");

    private sealed class FakeContextSvc : IResearchContextService
    {
        public Task<ResearchContextSnapshot> BuildSnapshotAsync(BuildResearchContextRequest request, CancellationToken ct = default)
        {
            var assembled = new AssembledResearchContext(
                request.WorkspaceId, "Phase 6 Test", request.Mode, request.RequestType, request.UserPrompt,
                request.UserPrompt, null, null, [], [], [], [], [], 100, 6000, false,
                AiProviderKind.OpenAi, "gpt-4o-mini", true, request.RetrievalMode, false, null, DateTime.UtcNow);
            return Task.FromResult(new ResearchContextSnapshot("rev_p6", assembled, []));
        }
        public string FormatReadablePreview(ResearchContextSnapshot snapshot) => "Context";
    }

    private sealed class FakeAiGen : IAiGenerationService
    {
        public Task<AiGenerationResponse> GenerateTextAsync(
            string systemInstruction, string userPrompt, Guid? workspaceId = null, string? modelOverride = null,
            int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false, CancellationToken ct = default) =>
            Task.FromResult(new AiGenerationResponse(true, Guid.NewGuid(),
                "Reconciled academic paragraph preserving exact citations and statistical metrics.",
                "r1", "gpt-4o-mini", 10, 15, AiUsageMeasurementKind.Estimated, 0m, null, 10, AiErrorCategory.None, null, DateTime.UtcNow));
    }

    private sealed class Harness : IDisposable
    {
        public required IsolatedStorageScope Scope { get; init; }
        public required IDbContextFactory<ScholarDbContext> Db { get; init; }
        public required CurrentUserContext User { get; init; }
        public required DocumentExportOrchestrator Orchestrator { get; init; }
        public required DocxRoundTripService RoundTrip { get; init; }
        public required DocumentComparisonService Comparison { get; init; }
        public required DocumentVersionService VersionSvc { get; init; }
        public required Guid ResearcherId { get; init; }
        public required Guid WorkspaceId { get; init; }
        public required Guid SecondWorkspaceId { get; init; }
        public required Guid DocumentId { get; init; }
        public required Guid Ch1Id { get; init; }
        public required Guid Ch2Id { get; init; }
        public required Guid Ch3Id { get; init; }
        public required Guid Ref1Id { get; init; }
        public required Guid AnalysisRunId { get; init; }
        public required Guid TraceLinkId { get; init; }

        public void Dispose() => Scope.Dispose();
    }

    private static async Task<Harness> CreateHarnessAsync()
    {
        var scope = new IsolatedStorageScope();
        Directory.CreateDirectory(scope.RootDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(scope.Paths.DatabaseFilePath)!);
        await using (var initDb = await scope.ContextFactory.CreateDbContextAsync())
        {
            await initDb.Database.MigrateAsync();
        }

        var now = DateTime.UtcNow;
        var researcherId = Guid.NewGuid();
        var wsId = Guid.NewGuid();
        var ws2Id = Guid.NewGuid();
        var docId = Guid.NewGuid();
        var doc2Id = Guid.NewGuid();
        var ch1Id = Guid.NewGuid();
        var ch2Id = Guid.NewGuid();
        var ch3Id = Guid.NewGuid();
        var ref1Id = Guid.NewGuid();
        var citAnchor1Id = Guid.NewGuid();
        var statTableId = Guid.NewGuid();
        var diagId = Guid.NewGuid();
        var figAnchorId = Guid.NewGuid();
        var analysisRunId = Guid.NewGuid();
        var traceLinkId = Guid.NewGuid();

        var storage = new WorkspaceStorageService(scope.Paths, NullLogger<WorkspaceStorageService>.Instance);
        await storage.EnsureWorkspaceDirectoriesAsync(researcherId, wsId);
        var wsRoot = storage.GetWorkspaceRootPath(researcherId, wsId);
        var pngRelPath = Path.Combine("Diagrams", "arch_p6.png");
        Directory.CreateDirectory(Path.Combine(wsRoot, "Diagrams"));
        await File.WriteAllBytesAsync(Path.Combine(wsRoot, pngRelPath), PngA);

        var ch1Content = new StructuredSectionContent(1,
        [
            new StructuredBlock("paragraph", "Justify", Runs:
            [
                new StructuredInlineRun("First sentence establishes context "),
                new StructuredInlineRun("(Mensah, 2025)", CitationAnchorId: citAnchor1Id),
                new StructuredInlineRun(". Second sentence defines scope.")
            ]),
            new StructuredBlock("paragraph", "Justify", Runs:
            [
                new StructuredInlineRun("Paragraph two describes the software engineering problem clearly.")
            ])
        ]);
        var ch2Content = new StructuredSectionContent(1,
        [
            new StructuredBlock("paragraph", "Justify", Runs:
            [
                new StructuredInlineRun("Literature review paragraph one covers prior telemetry frameworks.")
            ]),
            new StructuredBlock("paragraph", "Justify", Runs:
            [
                new StructuredInlineRun("Literature review paragraph two summarizes empirical evaluation gaps.")
            ])
        ]);
        var ch3Content = new StructuredSectionContent(1,
        [
            new StructuredBlock("paragraph", "Justify", Runs:
            [
                new StructuredInlineRun("Results paragraph introduces the descriptive usability table.")
            ])
        ]);

        await using (var db = await scope.ContextFactory.CreateDbContextAsync())
        {
            db.ResearcherAccounts.Add(new ResearcherAccount
            {
                Id = researcherId, NormalizedPhoneNumber = "+233201112233", Status = AccountStatus.Active, CreatedUtc = now, UpdatedUtc = now
            });
            db.Workspaces.AddRange(
                new Workspace
                {
                    Id = wsId, OwnerResearcherId = researcherId, Title = "Phase 6 Comparison Study",
                    ShortDescription = "Three-way merge test", ResearchDiscipline = ResearchDiscipline.SoftwareDevelopment,
                    ResearchMode = ResearchMode.Manual, Status = WorkspaceStatus.Active, CreatedUtc = now, UpdatedUtc = now
                },
                new Workspace
                {
                    Id = ws2Id, OwnerResearcherId = researcherId, Title = "Isolated Workspace B",
                    ShortDescription = "Isolation check", ResearchDiscipline = ResearchDiscipline.SoftwareDevelopment,
                    ResearchMode = ResearchMode.Manual, Status = WorkspaceStatus.Active, CreatedUtc = now, UpdatedUtc = now
                });

            db.AcademicSources.Add(new AcademicSource
            {
                Id = ref1Id, WorkspaceId = wsId, Title = "Telemetry Architecture", SourceType = AcademicSourceType.JournalArticle,
                PublicationYear = 2025, JournalOrConference = "IEEE Software", CreatedUtc = now, UpdatedUtc = now,
                Authors = [new AcademicAuthor { Id = Guid.NewGuid(), AcademicSourceId = ref1Id, DisplayName = "Kwame Mensah", FamilyName = "Mensah", GivenName = "Kwame", DisplayOrder = 0 }]
            });

            db.ResearchDocuments.AddRange(
                new ResearchDocument
                {
                    Id = docId, WorkspaceId = wsId, Title = "Phase 6 Comparison Study", CitationStyle = CitationStyleOption.APA,
                    TotalWordCount = 42, TotalCharacterCount = 310, ConcurrencyVersion = 2, CreatedUtc = now, UpdatedUtc = now,
                    Sections =
                    [
                        new ResearchDocumentSection
                        {
                            Id = ch1Id, ResearchDocumentId = docId, DisplayNumber = "1", Title = "Introduction",
                            DisplayOrder = 1, NestingLevel = 0, Classification = SectionClassification.Chapter,
                            StructuredContentJson = JsonSerializer.Serialize(ch1Content, JsonOpts),
                            PlainTextSnapshot = "First sentence establishes context (Mensah, 2025). Second sentence defines scope.\n\nParagraph two describes the software engineering problem clearly.",
                            WordCount = 19, CharacterCount = 148, CreatedUtc = now, UpdatedUtc = now
                        },
                        new ResearchDocumentSection
                        {
                            Id = ch2Id, ResearchDocumentId = docId, DisplayNumber = "2", Title = "Literature Review",
                            DisplayOrder = 2, NestingLevel = 0, Classification = SectionClassification.LiteratureReview,
                            StructuredContentJson = JsonSerializer.Serialize(ch2Content, JsonOpts),
                            PlainTextSnapshot = "Literature review paragraph one covers prior telemetry frameworks.\n\nLiterature review paragraph two summarizes empirical evaluation gaps.",
                            WordCount = 16, CharacterCount = 134, CreatedUtc = now, UpdatedUtc = now
                        },
                        new ResearchDocumentSection
                        {
                            Id = ch3Id, ResearchDocumentId = docId, DisplayNumber = "3", Title = "Results",
                            DisplayOrder = 3, NestingLevel = 0, Classification = SectionClassification.Chapter,
                            StructuredContentJson = JsonSerializer.Serialize(ch3Content, JsonOpts),
                            PlainTextSnapshot = "Results paragraph introduces the descriptive usability table.",
                            WordCount = 7, CharacterCount = 60, CreatedUtc = now, UpdatedUtc = now
                        }
                    ]
                },
                new ResearchDocument
                {
                    Id = doc2Id, WorkspaceId = ws2Id, Title = "Workspace B Doc", CreatedUtc = now, UpdatedUtc = now,
                    Sections =
                    [
                        new ResearchDocumentSection
                        {
                            Id = Guid.NewGuid(), ResearchDocumentId = doc2Id, DisplayNumber = "1", Title = "Overview",
                            DisplayOrder = 1, NestingLevel = 0, Classification = SectionClassification.Chapter,
                            StructuredContentJson = JsonSerializer.Serialize(StructuredSectionContent.Empty, JsonOpts),
                            PlainTextSnapshot = "Workspace B text.", WordCount = 3, CreatedUtc = now, UpdatedUtc = now
                        }
                    ]
                });

            db.DocumentCitationAnchors.Add(new DocumentCitationAnchor
            {
                Id = citAnchor1Id, WorkspaceId = wsId, ResearchDocumentId = docId, ResearchDocumentSectionId = ch1Id,
                ReferenceId = ref1Id, CitationGroupKey = "Mensah2025", PositionOrder = 1, CreatedUtc = now, UpdatedUtc = now
            });

            db.DiagramArtifacts.Add(new DiagramArtifact
            {
                Id = diagId, WorkspaceId = wsId, Title = "Pipeline", Caption = "Telemetry Architecture",
                DiagramType = DiagramType.SystemArchitecture, Origin = DiagramOrigin.Manual, RendererVersion = "2.0",
                DefinitionJson = "{}", SourceSyntax = "graph TD", RenderedPngRelativePath = pngRelPath,
                CurrentRevisionNumber = 1, CreatedUtc = now, UpdatedUtc = now
            });

            db.DocumentFigureAnchors.Add(new DocumentFigureAnchor
            {
                Id = figAnchorId, WorkspaceId = wsId, ResearchDocumentId = docId, ResearchDocumentSectionId = ch1Id,
                DiagramArtifactId = diagId, CrossReferenceKey = "fig_1", Caption = "Telemetry Architecture",
                SourceAttribution = "Author (2026)", PositionOrder = 1, CreatedUtc = now, UpdatedUtc = now
            });

            db.DocumentTableAnchors.Add(new DocumentTableAnchor
            {
                Id = statTableId, WorkspaceId = wsId, ResearchDocumentId = docId, ResearchDocumentSectionId = ch3Id,
                CrossReferenceKey = "tbl_stat", Caption = "Descriptive Statistics of Usability",
                SourceAttribution = "Skilite Scholar Statistical Engine",
                HeadersJson = JsonSerializer.Serialize(new[] { "Metric", "N", "Mean", "SD" }, JsonOpts),
                RowsJson = JsonSerializer.Serialize(new[]
                {
                    new[] { "Usability", "120", "4.35", "0.62" },
                    new[] { "Latency", "120", "4.10", "0.74" }
                }, JsonOpts),
                PositionOrder = 1, CreatedUtc = now, UpdatedUtc = now
            });

            db.ResearchAnalysisRuns.Add(new ResearchAnalysisRun
            {
                Id = analysisRunId, WorkspaceId = wsId, ResearcherId = researcherId, QuestionnaireId = Guid.NewGuid(),
                DatasetRevisionAtRun = 1, Title = "Usability Run", Method = AnalysisMethodKind.DescriptiveSummary,
                SelectedVariablesJson = "[\"Usability\"]", ParametersJson = "{}", ResultsJson = "{\"mean\":4.35}",
                ChartConfigJson = "{}", LinkedObjectiveIdsJson = "[]", LinkedResearchQuestionIdsJson = "[]", CreatedUtc = now
            });

            db.ResearchTraceabilityLinks.Add(new ResearchTraceabilityLink
            {
                Id = traceLinkId, WorkspaceId = wsId, ObjectiveId = Guid.NewGuid(), SectionId = ch1Id,
                RequirementLabel = "Obj 1", FindingOrConclusionSummary = "Context claim.", CreatedUtc = now, UpdatedUtc = now
            });

            await db.SaveChangesAsync();
        }

        var user = new CurrentUserContext();
        user.SetAuthenticated(researcherId, "+233201112233", "Ama Boateng", "AB", null, Guid.NewGuid());

        var profileSvc = new DocumentExportProfileService(scope.ContextFactory, user, TimeProvider.System);
        var figSvc = new DocumentFigureService(scope.ContextFactory, user, storage, TimeProvider.System);
        var tblSvc = new DocumentTableService(scope.ContextFactory, user, TimeProvider.System);
        var citFmt = new CitationFormattingEngine();
        var refLib = new UnifiedReferenceLibraryService(scope.ContextFactory, user, new ReferenceMetadataParser(), TimeProvider.System, NullLogger<UnifiedReferenceLibraryService>.Instance);
        var policy = new FeatureAccessPolicy(user);
        var citSvc = new DocumentCitationService(scope.ContextFactory, user, refLib, citFmt, TimeProvider.System);
        var reviewSvc = new ManuscriptReviewService(scope.ContextFactory, user, policy, citSvc, new FakeContextSvc(), new FakeAiGen(), null!, TimeProvider.System, NullLogger<ManuscriptReviewService>.Instance);
        var versionSvc = new DocumentVersionService(scope.ContextFactory, user, null!, citSvc, TimeProvider.System, NullLogger<DocumentVersionService>.Instance);
        var compiler = new AcademicDocumentCompiler(scope.ContextFactory, user, profileSvc, figSvc, tblSvc, citFmt, refLib, reviewSvc, TimeProvider.System);
        var orchestrator = new DocumentExportOrchestrator(scope.ContextFactory, user, compiler, new AcademicDocxExporter(), new AcademicPdfExporter(), TimeProvider.System, NullLogger<DocumentExportOrchestrator>.Instance);
        var roundTrip = new DocxRoundTripService(scope.ContextFactory, user, versionSvc, TimeProvider.System, NullLogger<DocxRoundTripService>.Instance);
        var comparison = new DocumentComparisonService(scope.ContextFactory, user, policy, roundTrip, versionSvc, new FakeAiGen(), TimeProvider.System, NullLogger<DocumentComparisonService>.Instance);

        return new Harness
        {
            Scope = scope, Db = scope.ContextFactory, User = user, Orchestrator = orchestrator,
            RoundTrip = roundTrip, Comparison = comparison, VersionSvc = versionSvc,
            ResearcherId = researcherId, WorkspaceId = wsId, SecondWorkspaceId = ws2Id,
            DocumentId = docId, Ch1Id = ch1Id, Ch2Id = ch2Id, Ch3Id = ch3Id,
            Ref1Id = ref1Id, AnalysisRunId = analysisRunId, TraceLinkId = traceLinkId
        };
    }

    private static async Task<string> ExportEditableAsync(Harness h, string name = "base.docx")
    {
        var path = Path.Combine(h.Scope.RootDirectory, name);
        var req = new ExportCompilationRequest(h.WorkspaceId, ExportScopeKind.CompleteProject,
            IncludeCoverPage: false, IncludeTableOfContents: false, IncludeListOfFigures: false, IncludeListOfTables: false);
        var res = await h.Orchestrator.ExportAsync(new DocumentExportRequest(
            h.WorkspaceId, req, ExportFormat.Docx, path, ConfirmProceedWithWarnings: true, ExportMode: DocxExportMode.EditableResearchDocument));
        Assert.True(res.Succeeded, res.ErrorMessage);
        return res.HistoryRecord!.FilePath;
    }

    private static async Task UpdateCurrentSectionAsync(Harness h, Guid sectionId, params string[] paragraphs)
    {
        await using var db = await h.Db.CreateDbContextAsync();
        var doc = await db.ResearchDocuments.Include(d => d.Sections).FirstAsync(d => d.Id == h.DocumentId);
        var sec = doc.Sections.First(s => s.Id == sectionId);
        var blocks = paragraphs.Select(p => new StructuredBlock("paragraph", "Justify", Runs: [new StructuredInlineRun(p)])).ToList();
        sec.StructuredContentJson = JsonSerializer.Serialize(new StructuredSectionContent(1, blocks), JsonOpts);
        sec.PlainTextSnapshot = string.Join("\n\n", paragraphs);
        sec.ConcurrencyVersion++;
        doc.ConcurrencyVersion++;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task IdenticalDocuments_ProduceZeroSubstantiveChanges_AndWordDiffWorks()
    {
        using var h = await CreateHarnessAsync();
        var path = await ExportEditableAsync(h);

        var cmp = await h.Comparison.CompareWithExternalDocxAsync(new CompareExternalDocxRequest(h.WorkspaceId, path));
        Assert.True(cmp.Succeeded);
        Assert.Equal(DocumentComparisonMode.ThreeWay, cmp.EffectiveMode);
        Assert.Equal(0, cmp.SubstantiveChangeCount);
        Assert.Equal(0, cmp.ConflictCount);

        var tokens = h.Comparison.ComputeWordDiff("Telemetry improves reliability quickly", "Telemetry significantly improves reliability");
        Assert.Contains(tokens, t => t.Kind == "Added" && t.Text.Contains("significantly"));
        Assert.Contains(tokens, t => t.Kind == "Removed" && t.Text.Contains("quickly"));
    }

    [Fact]
    public async Task ThreeWayComparison_IndependentEdits_IdenticalConcurrentEdits_Conflicts_DeleteVsModify_AndMergeCommit()
    {
        using var h = await CreateHarnessAsync();
        var path = await ExportEditableAsync(h);

        // Current Skilite edits:
        // - Ch1 P0: edit first sentence (disjoint from External's edit to second sentence -> BothChangedIndependently!)
        // - Ch1 P1: identical edit made by both sides -> BothChangedIdentically (no duplication!)
        // - Ch2 P0: conflicting edit -> ConflictingModification!
        // - Ch2 P1: deleted in Current while modified in External -> DeleteVsModifyConflict!
        await UpdateCurrentSectionAsync(h, h.Ch1Id,
            "Revised first sentence establishes context (Mensah, 2025). Second sentence defines scope.",
            "Both sides updated paragraph two identically.");
        await UpdateCurrentSectionAsync(h, h.Ch2Id,
            "Current manuscript rewrote literature paragraph one completely.");

        // External Word edits:
        using (var doc = WordprocessingDocument.Open(path, true))
        {
            var body = doc.MainDocumentPart!.Document!.Body!;
            foreach (var p in body.Elements<Paragraph>().ToList())
            {
                if (p.InnerText.Contains("First sentence establishes context"))
                {
                    p.RemoveAllChildren<Run>();
                    p.AppendChild(new Run(new Text("First sentence establishes context (Mensah, 2025). Supervisor refined second sentence scope.")));
                }
                else if (p.InnerText.Contains("Paragraph two describes"))
                {
                    p.RemoveAllChildren<Run>();
                    p.AppendChild(new Run(new Text("Both sides updated paragraph two identically.")));
                }
                else if (p.InnerText.Contains("Literature review paragraph one"))
                {
                    p.RemoveAllChildren<Run>();
                    p.AppendChild(new Run(new Text("Supervisor rewrote literature paragraph one differently.")));
                }
                else if (p.InnerText.Contains("Literature review paragraph two"))
                {
                    p.RemoveAllChildren<Run>();
                    p.AppendChild(new Run(new Text("Supervisor expanded literature paragraph two with new findings.")));
                }
            }
            doc.MainDocumentPart.Document.Save();
        }

        var cmp = await h.Comparison.CompareWithExternalDocxAsync(new CompareExternalDocxRequest(h.WorkspaceId, path));
        Assert.True(cmp.Succeeded);
        Assert.Equal(DocumentComparisonMode.ThreeWay, cmp.EffectiveMode);

        var ch1 = cmp.Sections.First(s => s.TargetSectionId == h.Ch1Id);
        var ch2 = cmp.Sections.First(s => s.TargetSectionId == h.Ch2Id);

        Assert.Equal(ThreeWayChangeKind.BothChangedIndependently, ch1.Paragraphs[0].ChangeKind);
        Assert.Contains("Revised first sentence", ch1.Paragraphs[0].ProposedMergedText);
        Assert.Contains("Supervisor refined second sentence", ch1.Paragraphs[0].ProposedMergedText);
        Assert.Equal(ThreeWayChangeKind.BothChangedIdentically, ch1.Paragraphs[1].ChangeKind);

        Assert.Equal(ThreeWayChangeKind.ConflictingModification, ch2.Paragraphs[0].ChangeKind);
        Assert.True(ch2.Paragraphs[0].IsBlockedFromBulkAccept);
        Assert.Equal(ThreeWayChangeKind.DeleteVsModifyConflict, ch2.Paragraphs[1].ChangeKind);
        Assert.True(ch2.Paragraphs[1].IsBlockedFromBulkAccept);

        // Bulk-accept alone MUST still be blocked by unresolved conflicts
        var blockedPreview = await h.Comparison.BuildMergePreviewAsync(new MergePreviewRequest(
            h.WorkspaceId, path, TrackedChangeImportMode.AcceptFinalVisible, [], BulkAcceptSafeNonConflicting: true));
        Assert.False(blockedPreview.CanCommit);
        Assert.Equal(2, blockedPreview.UnresolvedConflictCount);

        // Provide explicit manual resolution for Ch2 P0 and KeepCurrent for Ch2 P1
        var decisions = new List<MergeChangeDecisionDto>
        {
            new(ch2.Paragraphs[0].ChangeKey, MergeDecisionKind.ManualResolution, "Manually reconciled literature paragraph one combining both viewpoints."),
            new(ch2.Paragraphs[1].ChangeKey, MergeDecisionKind.KeepCurrent)
        };

        var commit = await h.Comparison.CommitMergeAsync(new CommitDocumentMergeRequest(
            h.WorkspaceId, path, cmp.CurrentDocumentConcurrencyVersion,
            TrackedChangeImportMode.AcceptFinalVisible, decisions, BulkAcceptSafeNonConflicting: true));

        Assert.True(commit.Succeeded, commit.ErrorMessage);
        Assert.NotNull(commit.MergeHistoryId);
        Assert.NotNull(commit.PreMergeVersionId);
        Assert.NotNull(commit.PostMergeVersionId);
        Assert.Equal(1, commit.ManualResolutionCount);

        // Verify merged content persisted + merged document exports cleanly + pre-merge version restores cleanly
        await using (var db = await h.Db.CreateDbContextAsync())
        {
            var mergedCh1 = await db.ResearchDocumentSections.FirstAsync(s => s.Id == h.Ch1Id);
            var mergedCh2 = await db.ResearchDocumentSections.FirstAsync(s => s.Id == h.Ch2Id);
            Assert.Contains("Revised first sentence", mergedCh1.PlainTextSnapshot);
            Assert.Contains("Supervisor refined second sentence", mergedCh1.PlainTextSnapshot);
            Assert.Contains("Manually reconciled literature paragraph one", mergedCh2.PlainTextSnapshot);
        }

        // Export the merged manuscript cleanly
        var postExport = await ExportEditableAsync(h, "merged_export.docx");
        Assert.True(File.Exists(postExport));

        // Restore pre-merge revision without losing merge history
        var restore = await h.VersionSvc.RestoreDocumentVersionAsync(h.WorkspaceId, commit.PreMergeVersionId!.Value);
        Assert.True(restore.Succeeded);

        var history = await h.Comparison.ListMergeHistoryAsync(h.WorkspaceId);
        Assert.Single(history);

        // Two-way revision comparison works between saved versions
        var revCmp = await h.Comparison.CompareRevisionsAsync(new CompareRevisionsRequest(h.WorkspaceId, commit.PreMergeVersionId.Value, commit.PostMergeVersionId));
        Assert.True(revCmp.Succeeded);
        Assert.Equal(DocumentComparisonMode.TwoWay, revCmp.EffectiveMode);
        Assert.True(revCmp.TotalChanges > 0);
    }

    [Fact]
    public async Task LegacySnapshotWithoutBaselineText_FallsBackSafelyToTwoWayComparison()
    {
        using var h = await CreateHarnessAsync();
        var path = await ExportEditableAsync(h);

        // Simulate older Phase 5 snapshot that lacked BaselineFullContentJson
        await using (var db = await h.Db.CreateDbContextAsync())
        {
            var snap = await db.DocumentExportSnapshots.FirstAsync(s => s.WorkspaceId == h.WorkspaceId);
            snap.BaselineFullContentJson = string.Empty;
            await db.SaveChangesAsync();
        }

        var cmp = await h.Comparison.CompareWithExternalDocxAsync(new CompareExternalDocxRequest(h.WorkspaceId, path));
        Assert.True(cmp.Succeeded);
        Assert.Equal(DocumentComparisonMode.TwoWay, cmp.EffectiveMode);
        Assert.Contains("predates full baseline text capture", cmp.ModeExplanation, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StructuralRenameReorder_MovedParagraph_TablesFiguresStats_CommentsAndTrackedChanges()
    {
        using var h = await CreateHarnessAsync();
        var path = await ExportEditableAsync(h);

        using (var doc = WordprocessingDocument.Open(path, true))
        {
            var mp = doc.MainDocumentPart!;
            var body = mp.Document!.Body!;

            // Add a Word comment
            var cPart = mp.AddNewPart<WordprocessingCommentsPart>();
            cPart.Comments = new Comments(new Comment(new Paragraph(new Run(new Text("Verify p-value and sample size."))))
            {
                Id = "1", Author = "Prof. Kofi", Date = new DateTime(2026, 12, 24, 9, 0, 0, DateTimeKind.Utc)
            });
            cPart.Comments.Save();

            // Rename Ch2 heading, add tracked change + comment on Ch2, swap paragraphs in Ch1 (moved paragraph)
            foreach (var p in body.Elements<Paragraph>().ToList())
            {
                if (p.InnerText.Contains("Literature Review"))
                {
                    p.Descendants<Text>().First().Text = "2 Critical Literature Review";
                }
                else if (p.InnerText.Contains("Literature review paragraph one"))
                {
                    p.AppendChild(new Run(new CommentReference { Id = "1" }));
                    p.AppendChild(new InsertedRun(new Run(new Text(" [Tracked addition]"))) { Id = "20", Author = "Prof. Kofi" });
                }
            }

            // Tamper statistical table value & add a row
            var tbl = body.Elements<Table>().First();
            foreach (var t in tbl.Descendants<Text>())
            {
                if (t.Text == "4.35") t.Text = "4.95";
            }
            tbl.AppendChild(new TableRow(
                new TableCell(new Paragraph(new Run(new Text("Reliability")))),
                new TableCell(new Paragraph(new Run(new Text("120")))),
                new TableCell(new Paragraph(new Run(new Text("4.22")))),
                new TableCell(new Paragraph(new Run(new Text("0.55"))))));

            // Replace embedded figure PNG bytes with PngB
            var imgPart = mp.ImageParts.First();
            using (var ms = new MemoryStream(PngB)) imgPart.FeedData(ms);

            mp.Document.Save();
        }

        var cmp = await h.Comparison.CompareWithExternalDocxAsync(new CompareExternalDocxRequest(h.WorkspaceId, path));
        Assert.True(cmp.Succeeded);
        Assert.Contains(cmp.StructuralChanges, s => s.ChangeType == "RenamedSection" && s.TargetSectionId == h.Ch2Id);
        Assert.Equal(1, cmp.StatisticalDiscrepancyCount);
        Assert.Contains(cmp.TableChanges, t => t.AddedRows == 1 && t.ModifiedCells >= 1 && t.IsStatisticalTable);
        Assert.Contains(cmp.FigureChanges, f => f.Status == "ReplacedImage");
        Assert.Single(cmp.SupervisorComments);
        Assert.Single(cmp.TrackedChanges);

        // Sync supervisor feedback, update status, and verify clean shareable summary excludes internal GUIDs
        var fb = await h.Comparison.SyncAndListSupervisorFeedbackAsync(h.WorkspaceId, cmp.SupervisorComments);
        Assert.Single(fb);
        var updated = await h.Comparison.UpdateSupervisorFeedbackAsync(new UpdateSupervisorFeedbackRequest(
            h.WorkspaceId, fb[0].Id, SupervisorFeedbackStatus.Addressed, "Verified against Research Analysis Run 1."));
        Assert.Equal(SupervisorFeedbackStatus.Addressed, updated.Status);

        var summary = await h.Comparison.GenerateSupervisorCorrectionSummaryAsync(h.WorkspaceId);
        Assert.Contains("Prof. Kofi", summary);
        Assert.Contains("Verified against Research Analysis Run 1.", summary);
        Assert.DoesNotContain(h.WorkspaceId.ToString("D"), summary);
        Assert.DoesNotContain(fb[0].Id.ToString("D"), summary);

        // Saved ResearchAnalysisRun remains untouched
        await using var db = await h.Db.CreateDbContextAsync();
        var run = await db.ResearchAnalysisRuns.FirstAsync(r => r.Id == h.AnalysisRunId);
        Assert.Contains("4.35", run.ResultsJson);
    }

    [Fact]
    public async Task ConcurrentManuscriptChange_BlocksStaleMerge_AndSavedSessionsDetectStaleness()
    {
        using var h = await CreateHarnessAsync();
        var path = await ExportEditableAsync(h);

        var cmp = await h.Comparison.CompareWithExternalDocxAsync(new CompareExternalDocxRequest(h.WorkspaceId, path));
        var saved = await h.Comparison.SaveComparisonSessionAsync(new SaveComparisonSessionRequest(
            h.WorkspaceId, null, "Draft Review Session", cmp.EffectiveMode, cmp.BaselineExportSnapshotId,
            path, cmp.ExternalSourceLabel, cmp.ExternalFileSha256, cmp.CurrentDocumentConcurrencyVersion, []));
        Assert.False(saved.IsStaleAgainstCurrentManuscript);

        // Concurrent edit increments ConcurrencyVersion
        await UpdateCurrentSectionAsync(h, h.Ch3Id, "Edited concurrently in Skilite Scholar.");

        var loaded = await h.Comparison.LoadComparisonSessionAsync(h.WorkspaceId, saved.Id);
        Assert.NotNull(loaded);
        Assert.True(loaded!.Summary.IsStaleAgainstCurrentManuscript);

        var staleCommit = await h.Comparison.CommitMergeAsync(new CommitDocumentMergeRequest(
            h.WorkspaceId, path, cmp.CurrentDocumentConcurrencyVersion, TrackedChangeImportMode.AcceptFinalVisible, []));
        Assert.False(staleCommit.Succeeded);
        Assert.Contains("modified since comparison started", staleCommit.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CrossWorkspaceIsolation_AndAiReconciliationSuggestionWorkProperly()
    {
        using var h = await CreateHarnessAsync();
        var ws1Path = await ExportEditableAsync(h);

        // Compare Workspace 1 file inside Workspace 2 -> treated as external Two-Way, zero cross-workspace leakage
        var cmpWs2 = await h.Comparison.CompareWithExternalDocxAsync(new CompareExternalDocxRequest(h.SecondWorkspaceId, ws1Path));
        Assert.True(cmpWs2.Succeeded);
        Assert.True(cmpWs2.HasCrossWorkspaceMetadata);
        Assert.Equal(DocumentComparisonMode.TwoWay, cmpWs2.EffectiveMode);
        Assert.Null(cmpWs2.BaselineExportSnapshotId);

        // Optional AI reconciliation returns reviewable suggestion without mutating DB
        var aiRes = await h.Comparison.SuggestAiReconciliationAsync(new AiReconciliationSuggestionRequest(
            h.WorkspaceId, "1 Introduction", "Base", "Current wording", "Supervisor wording", "Clarify scope"));
        Assert.True(aiRes.Succeeded);
        Assert.Contains("Reconciled academic paragraph", aiRes.SuggestedText);
    }
}
