using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure;
using SkiliteScholar.Infrastructure.Writer;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Writer;

/// <summary>
/// Phase 7B.6C-D automated regression &amp; acceptance suite covering:
/// - Dynamic academic section classification &amp; content planning across disciplines &amp; visual preferences.
/// - UAT-003: Missing promised table/figure detection in draft preview, ManuscriptRecoveryService, and AcademicDocumentCompiler.
/// - UAT-005: Descriptive placeholder writing detection vs legitimate objectives/substantive prose.
/// - UAT-006: Cross-section repetition assessment while protecting objectives and terminology.
/// - Structured table validation, duplicate row cleanup, and native OpenXML DOCX table export.
/// - Editable Mermaid diagram extraction, syntax validation, and security directive blocking.
/// - Deterministic project schedule &amp; Gantt chart generation without inventing unapproved durations.
/// - End-to-end SectionAiDraftService integration with ContentPlan, QualityReport, tables, and ProposedDiagrams.
/// </summary>
public sealed class Phase7B6CDAcademicIntelligenceAndVisualsTests
{
    // ─── 1. Dynamic Academic Section Classification & Content Planning ───

    [Theory]
    [InlineData(SectionClassification.Background, "1.1 Background of the Study", AcademicSectionPurpose.Background)]
    [InlineData(SectionClassification.ProblemStatement, "1.2 Statement of the Problem", AcademicSectionPurpose.ProblemStatement)]
    [InlineData(SectionClassification.Custom, "1.3 Justification and Significance", AcademicSectionPurpose.Justification)]
    [InlineData(SectionClassification.ResearchObjectives, "1.4 Research Objectives", AcademicSectionPurpose.ResearchObjectives)]
    [InlineData(SectionClassification.ResearchQuestions, "1.5 Research Questions", AcademicSectionPurpose.ResearchQuestions)]
    [InlineData(SectionClassification.LiteratureReview, "2.2 Review of Relevant Concepts", AcademicSectionPurpose.LiteratureReviewConcepts)]
    [InlineData(SectionClassification.LiteratureReview, "2.3 Review of Existing Systems", AcademicSectionPurpose.ExistingSystemsComparison)]
    [InlineData(SectionClassification.LiteratureReview, "2.4 Conceptual Framework", AcademicSectionPurpose.ConceptualFramework)]
    [InlineData(SectionClassification.Methodology, "3.2 Data Collection Methods", AcademicSectionPurpose.Methodology)]
    [InlineData(SectionClassification.SystemArchitecture, "3.3 System Design and Architecture", AcademicSectionPurpose.SystemDesignArchitecture)]
    [InlineData(SectionClassification.Custom, "3.4 Functional and Non-Functional Requirements", AcademicSectionPurpose.RequirementsSpecification)]
    [InlineData(SectionClassification.Custom, "4.1 Project Implementation Schedule and Gantt Chart", AcademicSectionPurpose.ProjectScheduleTimeline)]
    [InlineData(SectionClassification.Results, "4.2 Results and Statistical Findings", AcademicSectionPurpose.Results)]
    [InlineData(SectionClassification.Conclusion, "5.1 Conclusion and Recommendations", AcademicSectionPurpose.Conclusion)]
    public void SectionClassifier_DynamicallyClassifiesAcrossHeadingsAndCustomTemplates(
        SectionClassification classification,
        string heading,
        AcademicSectionPurpose expected)
    {
        var actual = AcademicContentPlanner.ClassifyPurpose(classification, heading);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ContentPlanner_TextOnlyForbidsPromisingVisuals_AndAutomaticRecommendsAppropriateArtefacts()
    {
        var textOnlyPlan = AcademicContentPlanner.BuildPlan(
            SectionClassification.LiteratureReview, "2.4 Conceptual Framework", AcademicVisualPreference.TextOnly);
        Assert.Empty(textOnlyPlan.RecommendedArtefacts);
        var textOnlyPrompt = AcademicContentPlanner.BuildPromptDirective(textOnlyPlan);
        Assert.Contains("TEXT-ONLY MODE", textOnlyPrompt);

        var autoPlan = AcademicContentPlanner.BuildPlan(
            SectionClassification.LiteratureReview, "2.4 Conceptual Framework", AcademicVisualPreference.Automatic);
        Assert.Contains(AcademicArtefactKind.ConceptualFrameworkDiagram, autoPlan.RecommendedArtefacts);
        Assert.Contains(AcademicArtefactKind.ConceptualFrameworkTable, autoPlan.RecommendedArtefacts);
    }

    // ─── 2. UAT-003 Missing Promised Table / Figure Detection ───

    [Fact]
    public void MissingArtefactDetector_FlagsUat003PromisedTable_AllowsActualTable_AndAvoidsExternalQuoteFalsePositives()
    {
        // UAT-003 exact phrase with NO table block
        var missingBlocks = new List<StructuredBlock>
        {
            new("paragraph", "Left", Runs: [new("The table below summarises the proposed constructs and their relationships.")])
        };
        var findings = AcademicQualityAnalyzer.DetectMissingArtefacts(missingBlocks, "2.4 Conceptual Framework");
        var finding = Assert.Single(findings);
        Assert.Equal("Structured Table", finding.ExpectedArtefactType);

        // Once a real structured table block is present -> ZERO missing-artefact warnings!
        var withTableBlocks = new List<StructuredBlock>(missingBlocks)
        {
            new("table", "Left", TableRows:
            [
                new(["Construct", "Role"]),
                new(["QR Verification", "Input authenticity"])
            ])
        };
        Assert.Empty(AcademicQualityAnalyzer.DetectMissingArtefacts(withTableBlocks, "2.4 Conceptual Framework"));

        // External citation quote mentioning another paper's Table 1 -> ZERO false positive!
        var quotedBlocks = new List<StructuredBlock>
        {
            new("paragraph", "Left", Runs: [new("According to Masalha et al. (2014), as shown in Table 1 of their study, scan latency averaged 1.4 seconds.")])
        };
        Assert.Empty(AcademicQualityAnalyzer.DetectMissingArtefacts(quotedBlocks, "2.3 Existing Systems"));
    }

    // ─── 3. UAT-005 Descriptive Placeholder Writing Detection ───

    [Fact]
    public void PlaceholderDetector_FlagsShortPromissoryConceptReview_AndAllowsConciseObjectives()
    {
        var weakBlocks = new List<StructuredBlock>
        {
            new("paragraph", "Left", Runs: [new("This section will discuss the main concepts related to digital attendance management. The following concepts will be examined in detail, including authentication, mobile check-in, and institutional reporting. This section aims to explain how these elements relate to university administration.")])
        };

        var finding = AcademicQualityAnalyzer.DetectPlaceholderWriting(
            weakBlocks, "2.2 Review of Relevant Concepts", AcademicSectionPurpose.LiteratureReviewConcepts);
        Assert.NotNull(finding);
        Assert.True(finding!.PromissoryPhraseCount >= 2);

        // Concise Research Objectives MUST NOT be flagged as placeholder writing!
        var objFinding = AcademicQualityAnalyzer.DetectPlaceholderWriting(
            weakBlocks, "1.4 Research Objectives", AcademicSectionPurpose.ResearchObjectives);
        Assert.Null(objFinding);
    }

    // ─── 4. UAT-006 Cross-Section Repetition Assessment ───

    [Fact]
    public void RepetitionAnalyzer_DetectsRepeatedExplanationsAcrossSections_WhileProtectingObjectives()
    {
        var repeatedPara = "Manual paper-based attendance registers in universities suffer from frequent proxy signing, damaged sheets, slow administrative aggregation, and high error rates when lecturers compile semester eligibility reports across large cohorts.";
        var sec1 = Guid.NewGuid();
        var sec2 = Guid.NewGuid();
        var secObj = Guid.NewGuid();

        var findings = AcademicQualityAnalyzer.AssessCrossSectionRepetition(
        [
            (sec1, "1.1 Background of the Study", AcademicSectionPurpose.Background,
                [new StructuredBlock("paragraph", "Left", Runs: [new(repeatedPara)])]),
            (sec2, "1.2 Problem Statement", AcademicSectionPurpose.ProblemStatement,
                [new StructuredBlock("paragraph", "Left", Runs: [new(repeatedPara)])]),
            (secObj, "1.4 Research Objectives", AcademicSectionPurpose.ResearchObjectives,
                [new StructuredBlock("paragraph", "Left", Runs: [new(repeatedPara)])])
        ]);

        var rep = Assert.Single(findings);
        Assert.Equal("1.1 Background of the Study", rep.SourceSectionHeading);
        Assert.Equal("1.2 Problem Statement", rep.RepeatedSectionHeading);
        Assert.True(rep.SimilarityScore >= 0.90);
    }

    // ─── 5. Structured Table Validation & Mermaid Security Validation ───

    [Fact]
    public void StructuredTableValidator_NormalizesColumnsRemovesDuplicatesAndFlagsHeaderOnlyTables()
    {
        var rawTable = new StructuredBlock("table", "Left", TableRows:
        [
            new(["System", "Technology", "Limitation"]),
            new(["Masalha (2014) [1]", "QR Code"]), // short row -> padded
            new(["Masalha (2014) [1]", "QR Code", ""]), // exact duplicate after padding -> removed
            new(["Taju (2024) [2]", "QR + GPS", "Indoor GPS drift"])
        ]);

        var res = StructuredTableValidator.ValidateAndNormalize(rawTable);
        Assert.True(res.IsValid);
        Assert.Equal(3, res.ColumnCount);
        Assert.Equal(2, res.DataRowCount); // header + 2 unique data rows
        Assert.Contains(res.Issues, i => i.Contains("Normalized 1 row", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(res.Issues, i => i.Contains("Removed 1 exact duplicate", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("[1]", res.NormalizedBlock.TableRows![1].Cells[0]); // citation preserved!

        // Header-only truncated table -> invalid!
        var truncatedTable = new StructuredBlock("table", "Left", TableRows: [new(["ID", "Requirement"])]);
        var truncRes = StructuredTableValidator.ValidateAndNormalize(truncatedTable);
        Assert.False(truncRes.IsValid);
    }

    [Fact]
    public void MermaidDiagramValidator_AcceptsValidDiagrams_AndBlocksUnsafeScriptOrInitDirectives()
    {
        var validFlow = """
            flowchart LR
                A[Student Mobile App] --> B[QR Verification API]
                B --> C[(Attendance Database)]
            """;
        var ok = MermaidDiagramValidator.Validate(validFlow);
        Assert.True(ok.IsValid);
        Assert.True(ok.IsSafe);
        Assert.Equal("flowchart", ok.DetectedDiagramType);

        var unsafeDiagram = """
            flowchart TD
                A[Node] --> B[Target]
                click A href "javascript:alert(1)"
            """;
        var blocked = MermaidDiagramValidator.Validate(unsafeDiagram);
        Assert.False(blocked.IsSafe);
        Assert.False(blocked.IsValid);

        var unsupported = "unknownDiagramType\n  a -> b";
        var badType = MermaidDiagramValidator.Validate(unsupported);
        Assert.False(badType.IsValid);
    }

    // ─── 6. Project Timeline & Editable Gantt Chart Builder ───

    [Fact]
    public void ProjectTimelineBuilder_GeneratesSynchronizedTableAndGantt_AndNeverInventsUnapprovedDates()
    {
        // Empty schedule -> warns rather than inventing a 12-month duration!
        var (_, emptyGantt, emptyWarnings) = ProjectTimelineBuilder.BuildScheduleAndGantt([], "Attendance Study");
        Assert.Equal(string.Empty, emptyGantt);
        Assert.NotEmpty(emptyWarnings);

        var approvedItems = new List<ProjectScheduleItemDto>
        {
            new("T1", "Requirements Analysis", "Phase 1", new DateOnly(2026, 1, 10), new DateOnly(2026, 2, 1)),
            new("T2", "System Architecture & Implementation", "Phase 2", new DateOnly(2026, 2, 2), new DateOnly(2026, 3, 20), DependsOnTaskId: "T1"),
            new("M1", "Pilot Deployment", "Phase 3", new DateOnly(2026, 3, 25), new DateOnly(2026, 3, 25), DependsOnTaskId: "T2", IsMilestone: true)
        };

        var (table, gantt, warnings) = ProjectTimelineBuilder.BuildScheduleAndGantt(approvedItems, "Attendance System Schedule");
        Assert.Empty(warnings);
        Assert.Equal(4, table.TableRows!.Count); // header + 3 tasks
        Assert.Contains("gantt", gantt);
        Assert.Contains("after T1", gantt);
        Assert.Contains("milestone", gantt);
        Assert.True(MermaidDiagramValidator.Validate(gantt).IsValid);
    }

    // ─── 7. End-to-End Integration: SectionAiDraftService, ManuscriptRecovery, Compiler & Native DOCX Table Export ───

    [Fact]
    public async Task EndToEnd_StructuredTableAndDiagramGeneration_MissingArtefactDiagnostics_AndNativeDocxTableExport()
    {
        using var scope = new IsolatedStorageScope();
        var responses = new Queue<AiGenerationResponse>(
        [
            // Call 1: Conceptual Framework with prose + valid Markdown table + editable Mermaid diagram
            new AiGenerationResponse(
                true, Guid.NewGuid(),
                """
                The conceptual framework connects authentication inputs to verifiable attendance outcomes. The table below summarises the proposed constructs and their relationships.

                | Construct | Dimension | Expected Outcome |
                | --- | --- | --- |
                | Dynamic QR Token | Time-bound verification | Reduces proxy attendance |
                | Audit Log Store | Immutable check-in record | Enables real-time reporting |

                ```mermaid
                flowchart LR
                    QR[Dynamic QR Token] --> VER[Verification Service]
                    VER --> LOG[(Audit Log Store)]
                ```
                """,
                "req-cf-1", "mock-gpt", 500, 300, AiUsageMeasurementKind.Measured, 0.001m, null, 80,
                AiErrorCategory.None, null, DateTime.UtcNow, AiCompletionStatus.Completed, "stop", null, 1800),

            // Call 2: UAT-003 defect simulation — promises table below but omits table
            new AiGenerationResponse(
                true, Guid.NewGuid(),
                "The table below summarises the proposed constructs and their relationships across institutional workflows.",
                "req-cf-2", "mock-gpt", 200, 80, AiUsageMeasurementKind.Measured, 0.001m, null, 40,
                AiErrorCategory.None, null, DateTime.UtcNow, AiCompletionStatus.Completed, "stop", null, 1800)
        ]);

        var h = await IntelligenceHarness.CreateAsync(scope, new QueuedAi(responses));

        // 1. Valid structured draft produces normalized table, validated editable Mermaid proposal, and ReadyForResearcherReview
        var req = new SectionAiDraftRequest(
            h.WorkspaceId, h.Sec24Id,
            SourceScope: DraftSourceScope.NoSources,
            UserAuthorizedExternalTransmission: true,
            VisualPreference: AcademicVisualPreference.Automatic);

        var preview1 = await h.DraftSvc.GenerateDraftPreviewAsync(req);
        Assert.True(preview1.Succeeded);
        Assert.NotNull(preview1.ContentPlan);
        Assert.Equal(AcademicSectionPurpose.ConceptualFramework, preview1.ContentPlan!.Purpose);
        Assert.Contains(preview1.StructuredContent.Blocks, b => b.BlockType == "table");
        Assert.NotNull(preview1.ProposedDiagrams);
        var diagramProposal = Assert.Single(preview1.ProposedDiagrams!);
        Assert.True(diagramProposal.IsValidSyntax);
        Assert.True(diagramProposal.IsSafeForRendering);
        Assert.Contains("flowchart LR", diagramProposal.EditableMermaidSource);
        Assert.Equal(AcademicQualityStatus.ReadyForResearcherReview, preview1.QualityReport!.Status);

        // Apply preview1 and export to DOCX -> verify native Word <w:tbl> element is exported!
        await h.DraftSvc.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
            h.WorkspaceId, h.Sec24Id, preview1, DraftInsertionMode.ReplaceSection, ConfirmedReplaceOverwrite: true));

        var snapshot = await h.Compiler.CompileAsync(new ExportCompilationRequest(h.WorkspaceId, ExportScopeKind.CompleteProject));
        Assert.DoesNotContain(snapshot.Validation.Issues, i => i.Code == "EXP_MISSING_ARTEFACT");

        var docxPath = Path.Combine(scope.RootDirectory, "phase7b6cd_table_export.docx");
        await h.DocxExporter.ExportAsync(snapshot, docxPath);
        Assert.True(File.Exists(docxPath));
        using (var wdoc = WordprocessingDocument.Open(docxPath, false))
        {
            var body = wdoc.MainDocumentPart?.Document?.Body;
            Assert.NotNull(body);
            var wordTables = body!.Descendants<Table>().ToList();
            Assert.NotEmpty(wordTables);
            Assert.Contains("Dynamic QR Token", wordTables[0].InnerText);
        }

        // 2. Missing promised table (UAT-003) -> flagged in preview QualityReport, ManuscriptRecoveryService, AND Compiler!
        var preview2 = await h.DraftSvc.GenerateDraftPreviewAsync(req);
        Assert.True(preview2.HasMissingPromisedArtefacts);
        Assert.Equal(AcademicQualityStatus.MissingStructuredContent, preview2.QualityReport!.Status);

        await h.DraftSvc.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
            h.WorkspaceId, h.Sec24Id, preview2, DraftInsertionMode.ReplaceSection, ConfirmedReplaceOverwrite: true));

        var health = await h.RecoverySvc.AssessHealthAndPreviewRecoveryAsync(h.WorkspaceId);
        Assert.Contains(health.Findings, f => f.ActionKind == RecoveryActionKind.FlagMissingArtefact);

        var compiledMissing = await h.Compiler.CompileAsync(new ExportCompilationRequest(h.WorkspaceId, ExportScopeKind.CompleteProject));
        Assert.Contains(compiledMissing.Validation.Issues, i => i.Code == "EXP_MISSING_ARTEFACT");
    }

    // ─── Test Doubles & Isolated Harness ───

    private sealed class QueuedAi(Queue<AiGenerationResponse> queue) : IAiGenerationService
    {
        public Task<AiGenerationResponse> GenerateTextAsync(string systemInstruction, string userPrompt, Guid? workspaceId = null, string? modelOverride = null, int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false, CancellationToken cancellationToken = default) =>
            Task.FromResult(queue.Dequeue());

        public Task<AiGenerationResponse> GenerateTextAsync(AiExecutionRouteOverride? routeOverride, string systemInstruction, string userPrompt, Guid? workspaceId = null, int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false, CancellationToken cancellationToken = default) =>
            Task.FromResult(queue.Dequeue());

        public Task<AiGenerationResponse> GenerateTextAsync(AiExecutionRouteOverride? routeOverride, string systemInstruction, string userPrompt, IReadOnlyList<AiImageAttachment>? imageAttachments, Guid? workspaceId = null, int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false, CancellationToken cancellationToken = default) =>
            Task.FromResult(queue.Dequeue());
    }

    private sealed class IntelligenceHarness
    {
        public required Guid WorkspaceId { get; init; }
        public required Guid Sec24Id { get; init; }
        public required ISectionAiDraftService DraftSvc { get; init; }
        public required IManuscriptRecoveryService RecoverySvc { get; init; }
        public required IAcademicDocumentCompiler Compiler { get; init; }
        public required IDocxDocumentExporter DocxExporter { get; init; }

        public static async Task<IntelligenceHarness> CreateAsync(IsolatedStorageScope scope, IAiGenerationService fakeAi)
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
            var sec24Id = Guid.NewGuid();
            var now = DateTime.UtcNow;

            await using (var db = scope.ContextFactory.CreateDbContext())
            {
                db.ResearcherAccounts.Add(new ResearcherAccount { Id = userId, NormalizedPhoneNumber = $"+23320{Random.Shared.Next(1000000, 9999999)}", CreatedUtc = now, UpdatedUtc = now });
                db.Workspaces.Add(new Workspace { Id = wsId, OwnerResearcherId = userId, Title = "Academic Intelligence Fixture", ShortDescription = "Phase 7B.6C-D fixture", ResearchMode = ResearchMode.Hybrid, Status = WorkspaceStatus.Active, CreatedUtc = now, UpdatedUtc = now, LastOpenedUtc = now });
                db.ResearchDocuments.Add(new ResearchDocument { Id = docId, WorkspaceId = wsId, Title = "Academic Intelligence Test Report", CitationStyle = CitationStyleOption.NumericApa, CreatedUtc = now, UpdatedUtc = now });
                db.ResearchDocumentSections.Add(new ResearchDocumentSection { Id = sec24Id, ResearchDocumentId = docId, Title = "Conceptual Framework", DisplayNumber = "2.4", DisplayOrder = 0, NestingLevel = 1, Classification = SectionClassification.LiteratureReview, CreatedUtc = now, UpdatedUtc = now });
                await db.SaveChangesAsync();
            }

            var sc = new ServiceCollection();
            sc.AddLogging();
            sc.AddInfrastructure(scope.Paths);
            sc.AddSingleton<IAiGenerationService>(fakeAi);
            var sp = sc.BuildServiceProvider();

            var userCtx = (CurrentUserContext)sp.GetRequiredService<ICurrentUserContext>();
            userCtx.SetAuthenticated(userId, "Researcher", "RE", "+233200000000", null, Guid.NewGuid());

            return new IntelligenceHarness
            {
                WorkspaceId = wsId,
                Sec24Id = sec24Id,
                DraftSvc = sp.GetRequiredService<ISectionAiDraftService>(),
                RecoverySvc = sp.GetRequiredService<IManuscriptRecoveryService>(),
                Compiler = sp.GetRequiredService<IAcademicDocumentCompiler>(),
                DocxExporter = sp.GetRequiredService<IDocxDocumentExporter>()
            };
        }
    }
}
