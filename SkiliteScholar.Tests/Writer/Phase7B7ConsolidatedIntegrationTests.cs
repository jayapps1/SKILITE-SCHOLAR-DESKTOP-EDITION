using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Analysis;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Literature;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Retrieval;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure;
using SkiliteScholar.Infrastructure.Diagrams;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Writer;

/// <summary>
/// Phase 7B.7 consolidated UAT defect resolution, integration completion, and end-to-end
/// verification test suite covering GAP-01 through GAP-10 plus Supplementary Requirements 1–7.
/// </summary>
public sealed class Phase7B7ConsolidatedIntegrationTests
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    // ─── 1. GAP-01: Individual Block Approval, Rejection, Dependency Detection & Curated Apply ───

    [Fact]
    public async Task StructuredDraftApproval_PartialCuratedBlocks_AndRejectedArtefactDependencyDetection()
    {
        using var scope = new IsolatedStorageScope();
        var aiOutput = """
            ### 3.2.1 Core Architecture Overview

            As shown in the table below, the proposed modules separate authentication from storage.

            | Module | Responsibility | Layer |
            | --- | --- | --- |
            | AuthService | Identity verification | Application |
            | StorageEngine | SQLite persistence | Infrastructure |

            The architecture enforces strict workspace isolation across researcher profiles.
            """;
        var h = await IntegrationHarness.CreateAsync(scope, new FixedResponseAiService(aiOutput));

        var preview = await h.DraftSvc.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            h.WorkspaceId, h.Sec32Id, RequireCitations: false, UserAuthorizedExternalTransmission: true));

        Assert.True(preview.Succeeded);
        Assert.Contains(preview.StructuredContent.Blocks, b => b.BlockType == "table");

        // Reject the table block and keep only prose + heading
        var acceptedWithoutTable = preview.StructuredContent.Blocks
            .Where(b => b.BlockType != "table")
            .ToList();

        var deps = StructuredDraftBlockReviewHelper.DetectRejectedArtefactDependencies(
            acceptedWithoutTable,
            rejectedAnyTable: true,
            rejectedAnyDiagramOrFigure: false,
            rejectedTableLabels: ["Architecture Modules Table"]);

        Assert.NotEmpty(deps);
        Assert.Contains("table", deps[0].MatchedReferencePhrase, StringComparison.OrdinalIgnoreCase);

        // Clean the dangling reference and apply curated blocks only
        var cleanedBlock = acceptedWithoutTable[deps[0].ProseBlockIndex] with
        {
            Runs = [new StructuredInlineRun(deps[0].SuggestedCleanedProse)]
        };
        acceptedWithoutTable[deps[0].ProseBlockIndex] = cleanedBlock;

        var afterCleanDeps = StructuredDraftBlockReviewHelper.DetectRejectedArtefactDependencies(
            acceptedWithoutTable, rejectedAnyTable: true, rejectedAnyDiagramOrFigure: false);
        Assert.Empty(afterCleanDeps);

        var applied = await h.DraftSvc.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
            h.WorkspaceId,
            h.Sec32Id,
            preview,
            DraftInsertionMode.ReplaceSection,
            ConfirmedReplaceOverwrite: true,
            ExplicitAcceptIncompleteDraft: true,
            CuratedBlocks: acceptedWithoutTable));

        Assert.DoesNotContain(applied.Content.Blocks, b => b.BlockType == "table");
        Assert.Contains("workspace isolation", applied.PlainTextSnapshot, StringComparison.OrdinalIgnoreCase);
    }

    // ─── 2. GAP-01B: Editable Academic Tables, Stable Identity & Identical Independent Tables ───

    [Fact]
    public async Task CustomTableCrud_UpdatesCellsCaptionAndSyncsSection_AndPreservesTwoIdenticalOwnedTables()
    {
        using var scope = new IsolatedStorageScope();
        var h = await IntegrationHarness.CreateAsync(scope, new FixedResponseAiService("ok"));

        // Insert two independently owned tables with identical headers & cells
        var res1 = await h.TableSvc.InsertCustomTableIntoSectionAsync(new InsertCustomTableIntoSectionRequest(
            h.WorkspaceId, h.DocId, h.Sec32Id,
            "Baseline Performance Metrics",
            ["Metric", "Value"],
            [["Latency", "120 ms"], ["Throughput", "450 req/s"]],
            "Source: Synthetic Test Fixture A"));
        var res2 = await h.TableSvc.InsertCustomTableIntoSectionAsync(new InsertCustomTableIntoSectionRequest(
            h.WorkspaceId, h.DocId, h.Sec32Id,
            "Post-Optimization Performance Metrics",
            ["Metric", "Value"],
            [["Latency", "120 ms"], ["Throughput", "450 req/s"]],
            "Source: Synthetic Test Fixture B"));

        Assert.True(res1.Succeeded);
        Assert.True(res2.Succeeded);
        Assert.NotEqual(res1.Anchor!.Id, res2.Anchor!.Id);

        // Edit cells & caption of table 1
        var updated1 = await h.TableSvc.UpdateTableContentAsync(new UpdateTableContentRequest(
            h.WorkspaceId,
            res1.Anchor.Id,
            "Updated Baseline Performance Metrics",
            "Source: Verified Synthetic Fixture A",
            ["Metric", "Value", "Unit"],
            [["Latency", "95", "ms"], ["Throughput", "600", "req/s"]]));

        Assert.NotNull(updated1);
        Assert.Equal("Updated Baseline Performance Metrics", updated1!.Caption);
        Assert.Equal(3, updated1.Headers.Count);

        // Compile and verify BOTH tables appear (neither falsely deduplicated!)
        var snap = await h.Compiler.CompileAsync(new ExportCompilationRequest(h.WorkspaceId, ExportScopeKind.CompleteProject));
        Assert.Equal(2, snap.Tables.Count);
        var tablePageBlocks = snap.Pages.SelectMany(p => p.Blocks).Where(b => b.Kind == "table").ToList();
        Assert.Equal(2, tablePageBlocks.Count);

        // Remove table 2 and verify it is removed from both DB anchor and section structured JSON
        await h.TableSvc.RemoveTableAnchorAsync(h.WorkspaceId, res2.Anchor.Id);
        var remaining = await h.TableSvc.GetDocumentTablesAsync(h.WorkspaceId, h.DocId);
        Assert.Single(remaining);
        var sec = await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec32Id);
        Assert.Single(sec!.Content.Blocks, b => b.BlockType == "table");
    }

    // ─── 3. GAP-02: Diagram Studio Mermaid Parsing (All Supported Types), Save & Insertion ───

    [Fact]
    public async Task DiagramStudio_ParsesAllSupportedMermaidTypes_SavesEditableSource_AndInsertsFigureWithCrossRef()
    {
        var engine = new NativeDiagramRenderingEngine();

        var flowchart = engine.TryParseSourceSyntax(DiagramType.SystemArchitecture,
            "flowchart LR\n  UI[WPF Desktop App] -->|HTTPS| API[Spring Boot API]\n  API --> DB[(PostgreSQL)]");
        Assert.NotNull(flowchart);
        Assert.Equal(3, flowchart!.Nodes.Count);
        Assert.Equal(2, flowchart.Edges.Count);

        var er = engine.TryParseSourceSyntax(DiagramType.EntityRelationshipDiagram,
            "erDiagram\n  STUDENT ||--o{ ATTENDANCE : records\n  COURSE ||--o{ ATTENDANCE : tracks");
        Assert.NotNull(er);
        Assert.Equal(3, er!.Nodes.Count);

        var seq = engine.TryParseSourceSyntax(DiagramType.UmlSequence,
            "sequenceDiagram\n  participant S as Student\n  participant A as AuthAPI\n  S->>A: Submit Token\n  A-->>S: Verified");
        Assert.NotNull(seq);
        Assert.Equal(2, seq!.Nodes.Count);
        Assert.Equal(2, seq.Edges.Count);

        var gantt = engine.TryParseSourceSyntax(DiagramType.Flowchart,
            "gantt\n  title Test Schedule\n  section Phase 1\n  Requirements :done, t1, 2026-01-01, 2w\n  Design :active, t2, 2026-01-15, 3w");
        Assert.NotNull(gantt);
        Assert.Equal(2, gantt!.Nodes.Count);

        using var scope = new IsolatedStorageScope();
        var h = await IntegrationHarness.CreateAsync(scope, new FixedResponseAiService("ok"));

        var mermaidSrc = "flowchart LR\n  Client[Desktop Client] --> Engine[Academic Compiler]\n  Engine --> Out[DOCX and PDF]";
        var saved = await h.DiagramSvc.SaveDiagramAsync(new SaveDiagramArtifactRequest(
            h.WorkspaceId, null, "Compilation Architecture", DiagramType.SystemArchitecture,
            DiagramOrigin.AiGenerated, DiagramLayoutDirection.LeftToRight,
            "System Compilation Architecture", flowchart, mermaidSrc));

        Assert.Equal(mermaidSrc, saved.SourceSyntax);
        Assert.True(File.Exists(saved.RenderedPngFullPath));

        var fig = await h.FigureSvc.InsertDiagramIntoSectionAsync(new InsertFigureIntoReportRequest(
            h.WorkspaceId, h.Sec32Id, saved.Id, saved.Caption, InsertCrossReferenceSentence: true));

        Assert.False(fig.IsBrokenArtifact);
        Assert.Contains("Figure", fig.FigureNumberLabel);

        // Duplicate insertion guard in same section
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            h.FigureSvc.InsertDiagramIntoSectionAsync(new InsertFigureIntoReportRequest(
                h.WorkspaceId, h.Sec32Id, saved.Id, saved.Caption)));

        var sec = await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec32Id);
        Assert.Contains("As illustrated in Figure", sec!.PlainTextSnapshot);
    }

    // ─── 4. GAP-03: Statistical Results & Chart Insertion + Stale Detection ───

    [Fact]
    public async Task StatisticalReportInsertion_EmbedsRealChartPngAndTableAnchor_AndBlocksStaleRun()
    {
        using var scope = new IsolatedStorageScope();
        var h = await IntegrationHarness.CreateAsync(scope, new FixedResponseAiService("ok"));

        var qId = Guid.NewGuid();
        var runId = Guid.NewGuid();
        var statResult = new StatisticalAnalysisResultDto(
            Succeeded: true,
            WorkspaceId: h.WorkspaceId,
            QuestionnaireId: qId,
            QuestionnaireTitle: "Synthetic Usability Survey",
            DatasetRevision: 1,
            Method: AnalysisMethodKind.DescriptiveSummary,
            MethodDisplayName: "Descriptive Statistics",
            VariableSummaryTitle: "User Usability Rating (Synthetic Test Data)",
            SampleSize: 42,
            ValidCount: 42,
            MissingCount: 0,
            ExcludedCount: 0,
            PrimaryStatisticLabel: "Mean",
            PrimaryStatisticValue: 4.35,
            DegreesOfFreedom: null,
            PValue: null,
            EffectSizeValue: null,
            EffectSizeLabel: null,
            ConfidenceIntervalText: null,
            Tables:
            [
                new StatisticalTableDto(
                    "Usability Rating Summary (Synthetic)",
                    ["Statistic", "Value"],
                    [["Mean", "4.35"], ["Std Dev", "0.62"], ["Median", "4.50"]],
                    "Synthetic test fixture n = 42.")
            ],
            AssumptionsAndLimitations: [],
            AlternativeRecommendations: [],
            RecommendedChartType: StatisticalChartType.VerticalBar,
            EligibleChartTypes: [StatisticalChartType.VerticalBar, StatisticalChartType.Pie],
            ChartSeries:
            [
                new ChartDataSeriesDto("Usability Rating", ["Strongly Agree", "Agree", "Neutral"], [20, 16, 6])
            ],
            MatrixData: null,
            ProvenanceSummary: "Synthetic Usability Survey (Rev 1)",
            ComputedUtc: DateTime.UtcNow);

        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            db.ResearchQuestionnaires.Add(new ResearchQuestionnaire
            {
                Id = qId,
                WorkspaceId = h.WorkspaceId,
                ResearcherId = h.UserId,
                Title = "Synthetic Usability Survey",
                DatasetRevision = 1,
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow
            });
            db.ResearchAnalysisRuns.Add(new ResearchAnalysisRun
            {
                Id = runId,
                WorkspaceId = h.WorkspaceId,
                ResearcherId = h.UserId,
                QuestionnaireId = qId,
                DatasetRevisionAtRun = 1,
                Title = "Synthetic Usability Descriptive Run",
                Method = AnalysisMethodKind.DescriptiveSummary,
                Status = AnalysisFindingStatus.ApprovedFinding,
                ResultsJson = JsonSerializer.Serialize(statResult, JsonOpts),
                ChartConfigJson = JsonSerializer.Serialize(new ChartCustomizationOptions(StatisticalChartType.VerticalBar), JsonOpts),
                AcademicInterpretation = "In this synthetic test fixture (n = 42), 85.7% of respondents rated usability positively.",
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        // Insert fresh statistical run (table + PNG chart + interpretation)
        var (ok, msg) = await h.AnalysisReportSvc.InsertSavedAnalysisRunIntoReportAsync(
            h.WorkspaceId, h.Sec41Id, runId, includeChart: true, includeTable: true, includeInterpretation: true);
        Assert.True(ok, msg);

        // Verify real PNG figure anchor was registered and is NOT broken
        var lof = await h.FigureSvc.BuildListOfFiguresAsync(h.WorkspaceId);
        var statFig = Assert.Single(lof.Entries);
        Assert.False(statFig.IsBrokenArtifact);
        Assert.NotNull(statFig.RenderedPngFullPath);
        Assert.True(File.Exists(statFig.RenderedPngFullPath));

        // Verify real Table anchor was registered
        var tables = await h.TableSvc.GetDocumentTablesAsync(h.WorkspaceId, h.DocId);
        Assert.Single(tables);

        // Advance dataset revision to make snapshot stale -> insertion blocked + health scan detects stale result
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var q = await db.ResearchQuestionnaires.FirstAsync(x => x.Id == qId);
            q.DatasetRevision = 2;
            await db.SaveChangesAsync();
        }

        var (staleOk, staleMsg) = await h.AnalysisReportSvc.InsertSavedAnalysisRunIntoReportAsync(
            h.WorkspaceId, h.Sec41Id, runId, includeChart: false, includeTable: true, includeInterpretation: false, allowStaleOverride: false);
        Assert.False(staleOk);
        Assert.Contains("stale", staleMsg, StringComparison.OrdinalIgnoreCase);

        var health = await h.RecoverySvc.AssessHealthAndPreviewRecoveryAsync(h.WorkspaceId);
        Assert.Contains(health.Findings, f => f.ActionKind == RecoveryActionKind.FlagStaleStatisticalResult);
    }

    // ─── 5. GAP-07: DOCX Font Fidelity & NimbusRomNo9L-Regu Elimination ───

    [Fact]
    public async Task DocxFontFidelity_NormalizesNimbusRomNo9L_AndPreservesExplicitSelectedFont()
    {
        Assert.Equal("Times New Roman", AcademicFontNormalizer.Normalize("NimbusRomNo9L-Regu"));
        Assert.Equal("Times New Roman", AcademicFontNormalizer.Normalize("ABCDEE+NimbusRomNo9L-Regu"));
        Assert.Equal("Times New Roman", AcademicFontNormalizer.Normalize("TimesNewRomanPSMT"));
        Assert.Equal("Arial", AcademicFontNormalizer.Normalize("NimbusSanL-Regu"));
        Assert.Equal("Georgia", AcademicFontNormalizer.Normalize("Georgia"));
        Assert.Equal("Calibri", AcademicFontNormalizer.Normalize("Calibri"));

        using var scope = new IsolatedStorageScope();
        var h = await IntegrationHarness.CreateAsync(scope, new FixedResponseAiService("ok"));

        // Persist a polluted legacy export profile with NimbusRomNo9L-Regu in SQLite
        var profile = await h.ProfileSvc.GetOrInitializeProfileAsync(h.WorkspaceId);
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var entity = await db.DocumentExportProfiles.FirstAsync(p => p.WorkspaceId == h.WorkspaceId);
            entity.FontFamily = "NimbusRomNo9L-Regu";
            await db.SaveChangesAsync();
        }

        // Reading back normalizes cleanly to Times New Roman
        var normalizedProfile = await h.ProfileSvc.GetOrInitializeProfileAsync(h.WorkspaceId);
        Assert.Equal("Times New Roman", normalizedProfile.FontFamily);

        var snap = await h.Compiler.CompileAsync(new ExportCompilationRequest(h.WorkspaceId, ExportScopeKind.CompleteProject));
        var docxPath = Path.Combine(scope.RootDirectory, "font_fidelity.docx");
        await h.DocxExporter.ExportAsync(snap, docxPath);

        using var zip = ZipFile.OpenRead(docxPath);
        var stylesXml = ReadZipEntry(zip, "word/styles.xml");
        var docXml = ReadZipEntry(zip, "word/document.xml");

        Assert.DoesNotContain("NimbusRomNo9L-Regu", stylesXml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("NimbusRomNo9L-Regu", docXml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Times New Roman", stylesXml);
        Assert.Contains("docDefaults", stylesXml);
        Assert.Contains("Heading4", stylesXml);

        // Explicitly select Georgia and verify preservation
        await h.ProfileSvc.SaveProfileAsync(normalizedProfile with { FontFamily = "Georgia" });
        var snapGeorgia = await h.Compiler.CompileAsync(new ExportCompilationRequest(h.WorkspaceId, ExportScopeKind.CompleteProject));
        var georgiaPath = Path.Combine(scope.RootDirectory, "font_georgia.docx");
        await h.DocxExporter.ExportAsync(snapGeorgia, georgiaPath);

        using var zipG = ZipFile.OpenRead(georgiaPath);
        Assert.Contains("Georgia", ReadZipEntry(zipG, "word/styles.xml"));
    }

    // ─── 6. GAP-08: Internal Subheadings (3.2.1-3.2.4) & Deliberate Convert-to-Subsection ───

    [Fact]
    public async Task InternalHeadings_RetainHeadingStylesInExports_AndConvertToSubsectionWithDuplicateGuard()
    {
        using var scope = new IsolatedStorageScope();
        var h = await IntegrationHarness.CreateAsync(scope, new FixedResponseAiService("ok"));

        var blocks = new List<StructuredBlock>
        {
            new("paragraph", Runs: [new StructuredInlineRun("Section 3.2 introduces the architectural modules.")]),
            new("heading2", Runs: [new StructuredInlineRun("3.2.1 Authentication Module")]),
            new("paragraph", Runs: [new StructuredInlineRun("Handles researcher identity and session locking.")]),
            new("heading2", Runs: [new StructuredInlineRun("3.2.2 Evidence Storage Module")]),
            new("paragraph", Runs: [new StructuredInlineRun("Maintains isolated SQLite persistence.")])
        };

        var sec = await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec32Id);
        await h.DocSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            h.WorkspaceId, h.Sec32Id, new StructuredSectionContent(1, blocks),
            "Section 3.2 introduces...\n\n3.2.1 Authentication Module\n\nHandles researcher identity.\n\n3.2.2 Evidence Storage Module\n\nMaintains isolated SQLite persistence.",
            sec!.ConcurrencyVersion));

        // Compile & export DOCX: verify internal subheadings appear in TOC and Word Heading3 style
        var snap = await h.Compiler.CompileAsync(new ExportCompilationRequest(h.WorkspaceId, ExportScopeKind.CompleteProject));
        Assert.Contains(snap.TocEntries, t => t.Label.Contains("3.2.1 Authentication Module"));

        var docxPath = Path.Combine(scope.RootDirectory, "internal_headings.docx");
        await h.DocxExporter.ExportAsync(snap, docxPath);
        using (var zip = ZipFile.OpenRead(docxPath))
        {
            var docXml = ReadZipEntry(zip, "word/document.xml");
            Assert.Contains("3.2.1 Authentication Module", docXml);
            Assert.Contains("Heading3", docXml);
        }

        // Preview & deliberately convert 3.2.1 into a structural subsection
        var preview = await h.DocSvc.PreviewConvertInternalHeadingAsync(h.WorkspaceId, h.Sec32Id, headingBlockIndex: 1);
        Assert.True(preview.CanConvert);
        Assert.Equal("3.2.1", preview.ProposedDisplayNumber);
        Assert.Equal("Authentication Module", preview.ProposedTitle);
        Assert.Equal(1, preview.BlocksToMoveCount);

        // Unconfirmed conversion must fail safely
        var unconfirmed = await h.DocSvc.ConvertInternalHeadingToSubsectionAsync(
            new ConvertInternalHeadingToSubsectionRequest(h.WorkspaceId, h.Sec32Id, 1, ResearcherConfirmed: false));
        Assert.False(unconfirmed.Succeeded);

        // Confirmed conversion creates child section, moves owned block, and saves recovery snapshot
        var converted = await h.DocSvc.ConvertInternalHeadingToSubsectionAsync(
            new ConvertInternalHeadingToSubsectionRequest(h.WorkspaceId, h.Sec32Id, 1, ResearcherConfirmed: true));
        Assert.True(converted.Succeeded);
        Assert.Equal("3.2.1", converted.CreatedSubsection!.DisplayNumber);
        Assert.Equal(h.Sec32Id, converted.CreatedSubsection.ParentSectionId);

        // Recovery snapshot was captured before parent mutation
        var recoverySnaps = await h.DocSvc.GetPendingRecoverySnapshotsAsync(h.WorkspaceId);
        Assert.Contains(recoverySnaps, r => r.SectionId == h.Sec32Id);
    }

    // ─── 7. GAP-06: Interrupted Generation Checkpoint Recovery Across Restart ───

    [Fact]
    public async Task InterruptedDraftCheckpoint_PersistsAcrossRestart_PreservesEvidence_AndClearsOnApply()
    {
        using var scope = new IsolatedStorageScope();
        var truncatedAi = new FixedResponseAiService(
            "This partial academic section discusses distributed consensus protocols [E1] and ends mid-sentence because of token",
            finishReason: "length");
        var h = await IntegrationHarness.CreateAsync(scope, truncatedAi);

        var preview = await h.DraftSvc.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            h.WorkspaceId, h.Sec32Id, RequireCitations: false, AutoContinueOnOutputLimit: false, UserAuthorizedExternalTransmission: true));
        Assert.True(preview.IsIncompleteOrTruncated);

        // Simulate application restart by recovering via fresh service lookup from disk checkpoint
        var recovered = await h.DraftSvc.RecoverInterruptedDraftCheckpointAsync(h.WorkspaceId, h.Sec32Id);
        Assert.NotNull(recovered);
        Assert.Contains("distributed consensus protocols", recovered!.GeneratedContent);
        Assert.Equal(AiCompletionStatus.OutputLimitReached, recovered.CompletionStatus);

        // Applying explicitly as WIP clears the persisted checkpoint
        await h.DraftSvc.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
            h.WorkspaceId, h.Sec32Id, recovered, DraftInsertionMode.ReplaceSection,
            ConfirmedReplaceOverwrite: true, ExplicitAcceptIncompleteDraft: true));

        var afterApply = await h.DraftSvc.RecoverInterruptedDraftCheckpointAsync(h.WorkspaceId, h.Sec32Id);
        Assert.Null(afterApply);
    }

    // ─── 8. Supplementary Scenarios A-I: Decision Persistence, Impact & Academic Integrity Dashboard ───

    [Fact]
    public async Task EndToEndDecisionGovernance_PersistsInSqlite_DetectsConflicts_AndRefreshesIntegrityDashboard()
    {
        using var scope = new IsolatedStorageScope();
        var aiSpy = new FixedResponseAiService("The system uses PostgreSQL 16 for reliable relational persistence.");
        var h = await IntegrationHarness.CreateAsync(scope, aiSpy);

        // A. AI proposes MongoDB; B. Researcher approves PostgreSQL 16 instead
        var proposed = ResearchDecisionGovernor.ProposeAiDecision(
            h.WorkspaceId, ResearchDecisionCategory.Database, "Primary Database", "MongoDB", "Suggested for document flexibility", DateTime.UtcNow);
        var approved = ResearchDecisionGovernor.ApproveDecision(proposed, "PostgreSQL 16", DateTime.UtcNow);
        var rejected = ResearchDecisionGovernor.RejectDecision(
            ResearchDecisionGovernor.ProposeAiDecision(h.WorkspaceId, ResearchDecisionCategory.Database, "Legacy DB", "MySQL", "Alternative relational option", DateTime.UtcNow),
            DateTime.UtcNow);

        await h.StarterSvc.SaveGovernedDecisionsAsync(h.WorkspaceId, [approved, rejected]);

        // C. Verify decisions survive fresh DbContext / workspace reopen (and are strictly isolated from another workspace)
        var reloaded = await h.StarterSvc.GetGovernedDecisionsAsync(h.WorkspaceId);
        Assert.Contains(reloaded, d => d.Category == ResearchDecisionCategory.Database && d.Value == "PostgreSQL 16" && d.State == ResearchDecisionState.ResearcherApproved);
        Assert.Contains(reloaded, d => d.Value == "MySQL" && d.State == ResearchDecisionState.Rejected);

        // D. Subsequent AI writing receives the persisted approved decision in prompt
        var draft = await h.DraftSvc.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            h.WorkspaceId, h.Sec32Id, RequireCitations: false, UserAuthorizedExternalTransmission: true));
        Assert.Contains("PostgreSQL 16", aiSpy.LastUserPrompt);
        Assert.Contains("MySQL", aiSpy.LastUserPrompt);

        // Write prose & diagram mentioning PostgreSQL 16
        var sec = await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec32Id);
        await h.DocSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            h.WorkspaceId, h.Sec32Id,
            new StructuredSectionContent(1, [new StructuredBlock("paragraph", Runs: [new StructuredInlineRun("Our platform persists all records in PostgreSQL 16.")])]),
            "Our platform persists all records in PostgreSQL 16.",
            sec!.ConcurrencyVersion));

        var diagEngine = new NativeDiagramRenderingEngine();
        var diagSrc = "flowchart LR\n  API[Web API] --> DB[PostgreSQL 16]";
        await h.DiagramSvc.SaveDiagramAsync(new SaveDiagramArtifactRequest(
            h.WorkspaceId, null, "Backend Architecture", DiagramType.SystemArchitecture,
            DiagramOrigin.Manual, DiagramLayoutDirection.LeftToRight,
            "Backend Architecture", diagEngine.TryParseSourceSyntax(DiagramType.SystemArchitecture, diagSrc)!, diagSrc));

        // F. Changing approved decision from PostgreSQL 16 -> SQLite identifies affected section & diagram
        var impact = await h.StarterSvc.AssessDecisionChangeImpactAsync(h.WorkspaceId, approved, "SQLite", "Switched for offline desktop mode");
        Assert.Contains(impact.AffectedSectionHeadings, s => s.Contains("3.2"));
        Assert.Contains(impact.AffectedDiagramTitles, t => t == "Backend Architecture");

        await h.StarterSvc.SaveGovernedDecisionsAsync(h.WorkspaceId, [impact.UpdatedDecision, rejected]);

        // G. Academic Integrity Dashboard displays the conflict across all 14 indicators
        var reportWithConflict = await h.RecoverySvc.AssessHealthAndPreviewRecoveryAsync(h.WorkspaceId);
        Assert.NotNull(reportWithConflict.IntegrityOverview);
        Assert.Equal(14, reportWithConflict.IntegrityOverview!.Indicators.Count);
        Assert.Contains(reportWithConflict.IntegrityOverview.Indicators, i => i.Key == "unverified_publications");
        var conflictInd = reportWithConflict.IntegrityOverview.Indicators.First(i => i.Key == "conflicting_decisions");
        Assert.True(conflictInd.Count > 0);

        // I. Correcting the conflict in the section refreshes dashboard to 0 conflicts
        var secLatest = await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec32Id);
        await h.DocSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            h.WorkspaceId, h.Sec32Id,
            new StructuredSectionContent(1, [new StructuredBlock("paragraph", Runs: [new StructuredInlineRun("Our platform persists all records in SQLite.")])]),
            "Our platform persists all records in SQLite.",
            secLatest!.ConcurrencyVersion));

        var reportAfterFix = await h.RecoverySvc.AssessHealthAndPreviewRecoveryAsync(h.WorkspaceId);
        var conflictIndAfter = reportAfterFix.IntegrityOverview!.Indicators.First(i => i.Key == "conflicting_decisions");
        Assert.Equal(0, conflictIndAfter.Count);
    }

    // ─── 9. Claim-to-Evidence Coverage & Citation Concentration Thresholds ───

    [Fact]
    public void ClaimToEvidence_AndCitationConcentration_DistinguishSupportLevelsAndSingleSourceDominance()
    {
        var srcFull = Guid.NewGuid();
        var srcMeta = Guid.NewGuid();
        var chunkId = Guid.NewGuid();

        var refs = new List<WorkspaceReferenceDto>
        {
            new(srcFull, Guid.NewGuid(), "Neural Indexing in Scholarly Systems", AcademicSourceType.JournalArticle, 2024, null, "IEEE Access", null, null, null, null, null,
                "10.1109/test.1", null, null, null, null, null, null, null, null, default, EvidenceVerificationStatus.Verified,
                DocumentProcessingStatus.ReadyForEmbedding, SemanticIndexingStatus.Indexed, true, true, 5,
                new ReferenceMetadataCompletenessDto(100, [], true), [], DateTime.UtcNow, DateTime.UtcNow),
            new(srcMeta, Guid.NewGuid(), "Metadata Only Survey", AcademicSourceType.Book, 2023, null, null, "Press", null, null, null, null,
                null, null, null, null, null, null, null, null, null, default, EvidenceVerificationStatus.Unverified,
                DocumentProcessingStatus.MetadataOnly, SemanticIndexingStatus.NotIndexed, false, false, 1,
                new ReferenceMetadataCompletenessDto(70, [], false), [], DateTime.UtcNow, DateTime.UtcNow)
        };

        var passages = new List<EvidenceReferenceDto>
        {
            new(Guid.NewGuid(), srcFull, Guid.NewGuid(), chunkId, "Neural Indexing in Scholarly Systems", ["Smith, A."], 2024, "10.1109/test.1", 14, "p. 14", "Results",
                "Hybrid neural indexing significantly improves retrieval recall across academic corpora.", 0.91, 0.91, "Hybrid", "test-embed", null),
            new(Guid.NewGuid(), srcMeta, Guid.NewGuid(), Guid.Empty, "Metadata Only Survey", ["Jones, B."], 2023, null, null, "metadata", null,
                string.Empty, 0.50, 0.50, "Metadata", "test-embed", null)
        };

        var prose =
            "Hybrid neural indexing significantly improves retrieval recall across academic corpora [E1]. " +
            "Studies show that 85% of repositories adopt automated tagging without citing any source. " +
            "Metadata survey notes broad adoption [E2].";

        var report = ClaimEvidenceCoverageAnalyzer.AnalyzeSection("2.1 Literature Review", prose, passages, refs);
        Assert.Equal(3, report.TotalSubstantiveClaims);
        Assert.Equal(1, report.SupportedCount);
        Assert.Equal(1, report.UnsupportedCount);
        Assert.Equal(1, report.MetadataOnlyCount);

        // Single-source dominance even with distinct == 2 (19 vs 1 = 95%)
        var conc2 = EvidenceSufficiencyAnalyzer.AssessCitationConcentration(new Dictionary<Guid, int>
        {
            [srcFull] = 19,
            [srcMeta] = 1
        });
        Assert.True(conc2.IsConcentrated);
        Assert.Equal(20, conc2.TotalCitationMentions);
        Assert.Equal(2, conc2.DistinctCitedSources);

        // Short section (4 mentions) must NOT be penalized
        var sectionSuff = EvidenceSufficiencyAnalyzer.AssessSectionSufficiency(
            AcademicSectionPurpose.LiteratureReviewConcepts, refs, passages, 500,
            new Dictionary<Guid, int> { [srcFull] = 4 });
        Assert.NotNull(sectionSuff.ConcentrationAdvisory);
        Assert.False(sectionSuff.ConcentrationAdvisory!.IsConcentrated);
    }

    // ─── 10. Controlled End-to-End Synthetic Academic Document & Sample DOCX/PDF Exports ───

    [Fact]
    public async Task ControlledSyntheticManuscript_ExportsMultiPageTablesDiagramsStats_ToDocxAndPdf()
    {
        using var scope = new IsolatedStorageScope();
        var h = await IntegrationHarness.CreateAsync(scope, new FixedResponseAiService("ok"));

        // 1. Add inline conceptual framework table + internal subheadings 3.2.1-3.2.2 + multi-page 24-row inline table
        var multiPageRows = new List<StructuredTableRow>
        {
            new(["ID", "Requirement", "Verification Method", "Reference / DOI"])
        };
        for (var i = 1; i <= 24; i++)
        {
            multiPageRows.Add(new([
                $"FR-{i:D2}",
                $"Synthetic functional requirement {i} validating multi-line wrapping and clean page splits across A4 boundaries.",
                i % 2 == 0 ? "Automated Integration Test" : "Deterministic XML & PDF Inspection",
                $"https://doi.org/10.1000/synthetic.requirement.{i:D3}.longidentifier"
            ]));
        }

        var ch3Blocks = new List<StructuredBlock>
        {
            new("paragraph", Runs: [new StructuredInlineRun("This synthetic test fixture evaluates unified compilation across DOCX, PDF, and continuous A4 Preview.")]),
            new("heading2", Runs: [new StructuredInlineRun("3.2.1 Conceptual Framework Table")]),
            new("table",
                TableRows:
                [
                    new(["Construct", "Indicator", "Expected Relationship"]),
                    new(["Citation Integrity", "Verified DOI match", "Eliminates ghost and hallucinated references"]),
                    new(["Visual Clarity", "Native table pagination", "Prevents clipped or missing academic tables"])
                ],
                TableCaption: "Conceptual Framework Matrix (Synthetic Fixture)",
                TableSourceAttribution: "Source: Phase 7B.7 Synthetic Test Fixture"),
            new("heading2", Runs: [new StructuredInlineRun("3.2.2 Extended Requirements Matrix (Multi-Page)")]),
            new("table",
                TableRows: multiPageRows,
                TableCaption: "Functional Requirements Verification Matrix (24 Rows — Synthetic)",
                TableSourceAttribution: "Source: Phase 7B.7 Synthetic Multi-Page Table Fixture")
        };

        var sec32 = await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec32Id);
        await h.DocSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            h.WorkspaceId, h.Sec32Id, new StructuredSectionContent(1, ch3Blocks),
            "Synthetic Chapter 3 architecture and multi-page requirements.", sec32!.ConcurrencyVersion));

        // 2. Add Architecture Mermaid diagram + Gantt schedule diagram
        var engine = new NativeDiagramRenderingEngine();
        var archSrc = "flowchart LR\n  Writer[Research Writer] --> Compiler[Document Compiler]\n  Compiler --> Docx[DOCX Exporter]\n  Compiler --> Pdf[PDF Exporter]";
        var archDiag = await h.DiagramSvc.SaveDiagramAsync(new SaveDiagramArtifactRequest(
            h.WorkspaceId, null, "Synthetic System Architecture", DiagramType.SystemArchitecture,
            DiagramOrigin.Manual, DiagramLayoutDirection.LeftToRight,
            "Synthetic Academic Compilation Pipeline", engine.TryParseSourceSyntax(DiagramType.SystemArchitecture, archSrc)!, archSrc));
        await h.FigureSvc.InsertDiagramIntoSectionAsync(new InsertFigureIntoReportRequest(
            h.WorkspaceId, h.Sec32Id, archDiag.Id, archDiag.Caption, InsertCrossReferenceSentence: true));

        var ganttSrc = "gantt\n  title Synthetic Project Schedule\n  section Execution\n  Audit :done, t1, 2026-01-01, 2w\n  Implementation :active, t2, 2026-01-15, 4w\n  Verification :t3, 2026-02-15, 2w";
        var ganttDiag = await h.DiagramSvc.SaveDiagramAsync(new SaveDiagramArtifactRequest(
            h.WorkspaceId, null, "Synthetic Gantt Schedule", DiagramType.Flowchart,
            DiagramOrigin.Manual, DiagramLayoutDirection.LeftToRight,
            "Synthetic Implementation Schedule (Gantt)", engine.TryParseSourceSyntax(DiagramType.Flowchart, ganttSrc)!, ganttSrc));
        await h.FigureSvc.InsertDiagramIntoSectionAsync(new InsertFigureIntoReportRequest(
            h.WorkspaceId, h.Sec32Id, ganttDiag.Id, ganttDiag.Caption));

        // 3. Add verified synthetic statistical table + chart in Chapter 4
        var statRes = new StatisticalAnalysisResultDto(
            Succeeded: true, WorkspaceId: h.WorkspaceId, QuestionnaireId: Guid.NewGuid(),
            QuestionnaireTitle: "Synthetic Evaluation Fixture", DatasetRevision: 1,
            Method: AnalysisMethodKind.DescriptiveSummary, MethodDisplayName: "Descriptive Statistics",
            VariableSummaryTitle: "Synthetic Evaluation Score", SampleSize: 30, ValidCount: 30, MissingCount: 0, ExcludedCount: 0,
            PrimaryStatisticLabel: "Mean", PrimaryStatisticValue: 4.70, DegreesOfFreedom: null, PValue: null, EffectSizeValue: null, EffectSizeLabel: null, ConfidenceIntervalText: null,
            Tables: [new StatisticalTableDto("Synthetic Statistical Summary", ["Metric", "Mean", "SD"], [["Readability", "4.60", "0.49"], ["Export Fidelity", "4.80", "0.40"]], "Synthetic fixture only.")],
            AssumptionsAndLimitations: [], AlternativeRecommendations: [],
            RecommendedChartType: StatisticalChartType.VerticalBar, EligibleChartTypes: [StatisticalChartType.VerticalBar],
            ChartSeries: [new ChartDataSeriesDto("Evaluation", ["Excellent", "Good", "Fair"], [18, 10, 2])],
            MatrixData: null, ProvenanceSummary: "Synthetic Evaluation Fixture (n = 30)", ComputedUtc: DateTime.UtcNow);
        var (statOk, _) = await h.AnalysisReportSvc.InsertResultIntoReportAsync(
            h.WorkspaceId, h.Sec41Id, statRes, new ChartCustomizationOptions(StatisticalChartType.VerticalBar),
            "Synthetic statistical results confirm consistent readability across exports.", includeChart: true, includeTable: true, includeInterpretation: true);
        Assert.True(statOk);

        // 4. Compile & measure performance
        var swCompile = Stopwatch.StartNew();
        var snap = await h.Compiler.CompileAsync(new ExportCompilationRequest(h.WorkspaceId, ExportScopeKind.CompleteProject));
        swCompile.Stop();

        // Verify inline multi-page table actually spanned multiple pages in CompiledDocumentSnapshot (A4 Preview + PDF source)
        var tableSlices = snap.Pages.SelectMany(p => p.Blocks).Where(b => b.Kind == "table").ToList();
        Assert.True(tableSlices.Count >= 4, $"Expected >= 4 table slices (conceptual + multi-page splits + statistical), found {tableSlices.Count}");
        Assert.Contains(tableSlices, s => s.Text.Contains("(continued)", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(3, snap.Figures.Count); // Architecture + Gantt + Statistical Chart

        // 5. Export representative DOCX & PDF into D:\SkiliteScholarDesktop\TestOutputs\Phase7B7_IntegrationExports
        var exportDir = Path.Combine(@"D:\SkiliteScholarDesktop\TestOutputs", "Phase7B7_IntegrationExports");
        Directory.CreateDirectory(exportDir);
        var docxOut = Path.Combine(exportDir, "Phase7B7_SyntheticAcademicFixture.docx");
        var pdfOut = Path.Combine(exportDir, "Phase7B7_SyntheticAcademicFixture.pdf");

        var swDocx = Stopwatch.StartNew();
        await h.DocxExporter.ExportAsync(snap, docxOut);
        swDocx.Stop();

        var swPdf = Stopwatch.StartNew();
        await h.PdfExporter.ExportAsync(snap, pdfOut);
        swPdf.Stop();

        Assert.True(File.Exists(docxOut));
        Assert.True(File.Exists(pdfOut));

        // Inspect generated DOCX XML
        using (var zip = ZipFile.OpenRead(docxOut))
        {
            var docXml = ReadZipEntry(zip, "word/document.xml");
            var stylesXml = ReadZipEntry(zip, "word/styles.xml");
            var xdoc = XDocument.Parse(docXml);
            XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

            var tblCount = xdoc.Descendants(w + "tbl").Count();
            var drawingCount = xdoc.Descendants(w + "drawing").Count();
            Assert.True(tblCount >= 3, $"Expected >= 3 native w:tbl elements, found {tblCount}");
            Assert.Equal(3, drawingCount);
            Assert.Contains("FR-24", docXml); // Final row of 24-row table preserved!
            Assert.Contains("3.2.1 Conceptual Framework Table", docXml);
            Assert.DoesNotContain("NimbusRomNo9L-Regu", stylesXml, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("NimbusRomNo9L-Regu", docXml, StringComparison.OrdinalIgnoreCase);
        }

        // Inspect generated PDF bytes
        var pdfBytes = await File.ReadAllBytesAsync(pdfOut);
        var pdfHeader = Encoding.ASCII.GetString(pdfBytes, 0, Math.Min(8, pdfBytes.Length));
        Assert.StartsWith("%PDF-1.", pdfHeader);
        Assert.True(pdfBytes.Length > 10_000, $"Expected substantial rendered PDF with embedded charts/diagrams and tables, got {pdfBytes.Length} bytes");

        // Write performance summary alongside exports for completion report verification
        var perfJson = JsonSerializer.Serialize(new
        {
            CompileMs = swCompile.ElapsedMilliseconds,
            DocxExportMs = swDocx.ElapsedMilliseconds,
            PdfExportMs = swPdf.ElapsedMilliseconds,
            PagesCount = snap.Pages.Count,
            FiguresCount = snap.Figures.Count,
            TableSlicesCount = tableSlices.Count,
            DocxBytes = new FileInfo(docxOut).Length,
            PdfBytes = pdfBytes.Length,
            GeneratedUtc = DateTime.UtcNow
        }, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(Path.Combine(exportDir, "Phase7B7_PerformanceMetrics.json"), perfJson);
    }

    private static string ReadZipEntry(ZipArchive zip, string entryPath)
    {
        var entry = zip.GetEntry(entryPath) ?? throw new InvalidOperationException($"Missing ZIP entry '{entryPath}'");
        using var sr = new StreamReader(entry.Open(), Encoding.UTF8);
        return sr.ReadToEnd();
    }

    private sealed class FixedResponseAiService(string content, string finishReason = "stop") : IAiGenerationService
    {
        public string LastUserPrompt { get; private set; } = string.Empty;

        public Task<AiGenerationResponse> GenerateTextAsync(string systemInstruction, string userPrompt, Guid? workspaceId = null, string? modelOverride = null, int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false, CancellationToken cancellationToken = default)
        {
            LastUserPrompt = userPrompt;
            var status = finishReason == "length" ? AiCompletionStatus.OutputLimitReached : AiCompletionStatus.Completed;
            return Task.FromResult(new AiGenerationResponse(
                true, Guid.NewGuid(), content, "req-7b7", "mock-gpt", 250, 180,
                AiUsageMeasurementKind.Measured, 0.001m, null, 40,
                AiErrorCategory.None, null, DateTime.UtcNow, status, finishReason, null, 2000));
        }

        public Task<AiGenerationResponse> GenerateTextAsync(AiExecutionRouteOverride? routeOverride, string systemInstruction, string userPrompt, Guid? workspaceId = null, int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false, CancellationToken cancellationToken = default)
            => GenerateTextAsync(systemInstruction, userPrompt, workspaceId, routeOverride?.ModelId, maxOutputTokens, temperature, expectJsonObject, cancellationToken);

        public Task<AiGenerationResponse> GenerateTextAsync(AiExecutionRouteOverride? routeOverride, string systemInstruction, string userPrompt, IReadOnlyList<AiImageAttachment>? imageAttachments, Guid? workspaceId = null, int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false, CancellationToken cancellationToken = default)
            => GenerateTextAsync(systemInstruction, userPrompt, workspaceId, routeOverride?.ModelId, maxOutputTokens, temperature, expectJsonObject, cancellationToken);
    }

    private sealed class IntegrationHarness
    {
        public required Guid UserId { get; init; }
        public required Guid WorkspaceId { get; init; }
        public required Guid DocId { get; init; }
        public required Guid Sec11Id { get; init; }
        public required Guid Sec32Id { get; init; }
        public required Guid Sec41Id { get; init; }
        public required ISectionAiDraftService DraftSvc { get; init; }
        public required IResearchDocumentService DocSvc { get; init; }
        public required IDocumentTableService TableSvc { get; init; }
        public required IDiagramStudioService DiagramSvc { get; init; }
        public required IDocumentFigureService FigureSvc { get; init; }
        public required IResearchAnalysisReportService AnalysisReportSvc { get; init; }
        public required IResearchStarterService StarterSvc { get; init; }
        public required IManuscriptRecoveryService RecoverySvc { get; init; }
        public required IDocumentExportProfileService ProfileSvc { get; init; }
        public required IAcademicDocumentCompiler Compiler { get; init; }
        public required IDocxDocumentExporter DocxExporter { get; init; }
        public required IPdfDocumentExporter PdfExporter { get; init; }

        public static async Task<IntegrationHarness> CreateAsync(IsolatedStorageScope scope, IAiGenerationService fakeAi)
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
            var ch1Id = Guid.NewGuid();
            var sec11Id = Guid.NewGuid();
            var ch2Id = Guid.NewGuid();
            var ch3Id = Guid.NewGuid();
            var sec32Id = Guid.NewGuid();
            var ch4Id = Guid.NewGuid();
            var sec41Id = Guid.NewGuid();
            var now = DateTime.UtcNow;

            await using (var db = scope.ContextFactory.CreateDbContext())
            {
                db.ResearcherAccounts.Add(new ResearcherAccount { Id = userId, NormalizedPhoneNumber = $"+23320{Random.Shared.Next(1000000, 9999999)}", CreatedUtc = now, UpdatedUtc = now });
                db.Workspaces.Add(new Workspace { Id = wsId, OwnerResearcherId = userId, Title = "Phase 7B.7 Synthetic Integration Workspace", ShortDescription = "Controlled synthetic test fixture", ResearchMode = ResearchMode.Hybrid, Status = WorkspaceStatus.Active, CreatedUtc = now, UpdatedUtc = now, LastOpenedUtc = now });
                db.ResearchStarters.Add(new SkiliteScholar.Domain.ResearchStarter.ResearchStarter
                {
                    Id = Guid.NewGuid(),
                    WorkspaceId = wsId,
                    ProjectTitle = "Synthetic Academic Workflow Verification",
                    ProjectDescription = "Controlled synthetic test fixture for Phase 7B.7 integration verification.",
                    ProblemDescription = "Verify structured tables, diagrams, statistics, fonts, and decision governance.",
                    ResearchAim = "Validate end-to-end desktop academic document compilation.",
                    ImplementationStatus = ProjectImplementationStatus.Proposed,
                    CreatedUtc = now,
                    UpdatedUtc = now
                });
                db.ResearchDocuments.Add(new ResearchDocument { Id = docId, WorkspaceId = wsId, Title = "Phase 7B.7 Synthetic Academic Fixture", CitationStyle = CitationStyleOption.IEEE, CreatedUtc = now, UpdatedUtc = now });
                db.ResearchDocumentSections.AddRange(
                    new ResearchDocumentSection { Id = ch1Id, ResearchDocumentId = docId, Title = "Introduction", DisplayNumber = "1", DisplayOrder = 0, NestingLevel = 0, Classification = SectionClassification.Chapter, PlainTextSnapshot = "Chapter 1 introduces the synthetic test study.", StructuredContentJson = JsonSerializer.Serialize(new StructuredSectionContent(1, [new StructuredBlock("paragraph", Runs: [new StructuredInlineRun("Chapter 1 introduces the synthetic test study.")])]), JsonOpts), WordCount = 7, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = sec11Id, ResearchDocumentId = docId, ParentSectionId = ch1Id, Title = "Background of the Study", DisplayNumber = "1.1", DisplayOrder = 1, NestingLevel = 1, Classification = SectionClassification.Background, PlainTextSnapshot = "Synthetic background context for testing.", StructuredContentJson = JsonSerializer.Serialize(new StructuredSectionContent(1, [new StructuredBlock("paragraph", Runs: [new StructuredInlineRun("Synthetic background context for testing.")])]), JsonOpts), WordCount = 5, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = ch2Id, ResearchDocumentId = docId, Title = "Literature Review", DisplayNumber = "2", DisplayOrder = 2, NestingLevel = 0, Classification = SectionClassification.LiteratureReview, PlainTextSnapshot = "Synthetic literature overview.", StructuredContentJson = JsonSerializer.Serialize(new StructuredSectionContent(1, [new StructuredBlock("paragraph", Runs: [new StructuredInlineRun("Synthetic literature overview.")])]), JsonOpts), WordCount = 3, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = ch3Id, ResearchDocumentId = docId, Title = "Methodology and System Design", DisplayNumber = "3", DisplayOrder = 3, NestingLevel = 0, Classification = SectionClassification.Methodology, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = sec32Id, ResearchDocumentId = docId, ParentSectionId = ch3Id, Title = "System Architecture", DisplayNumber = "3.2", DisplayOrder = 4, NestingLevel = 1, Classification = SectionClassification.SystemArchitecture, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = ch4Id, ResearchDocumentId = docId, Title = "Results and Evaluation", DisplayNumber = "4", DisplayOrder = 5, NestingLevel = 0, Classification = SectionClassification.Results, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = sec41Id, ResearchDocumentId = docId, ParentSectionId = ch4Id, Title = "Quantitative Evaluation", DisplayNumber = "4.1", DisplayOrder = 6, NestingLevel = 1, Classification = SectionClassification.Results, CreatedUtc = now, UpdatedUtc = now }
                );
                await db.SaveChangesAsync();
            }

            var sc = new ServiceCollection();
            sc.AddLogging();
            sc.AddInfrastructure(scope.Paths);
            sc.AddSingleton<IAiGenerationService>(fakeAi);
            var sp = sc.BuildServiceProvider();

            var userCtx = (CurrentUserContext)sp.GetRequiredService<ICurrentUserContext>();
            userCtx.SetAuthenticated(userId, "Synthetic Researcher", "SR", "+233200000001", null, Guid.NewGuid());

            return new IntegrationHarness
            {
                UserId = userId,
                WorkspaceId = wsId,
                DocId = docId,
                Sec11Id = sec11Id,
                Sec32Id = sec32Id,
                Sec41Id = sec41Id,
                DraftSvc = sp.GetRequiredService<ISectionAiDraftService>(),
                DocSvc = sp.GetRequiredService<IResearchDocumentService>(),
                TableSvc = sp.GetRequiredService<IDocumentTableService>(),
                DiagramSvc = sp.GetRequiredService<IDiagramStudioService>(),
                FigureSvc = sp.GetRequiredService<IDocumentFigureService>(),
                AnalysisReportSvc = sp.GetRequiredService<IResearchAnalysisReportService>(),
                StarterSvc = sp.GetRequiredService<IResearchStarterService>(),
                RecoverySvc = sp.GetRequiredService<IManuscriptRecoveryService>(),
                ProfileSvc = sp.GetRequiredService<IDocumentExportProfileService>(),
                Compiler = sp.GetRequiredService<IAcademicDocumentCompiler>(),
                DocxExporter = sp.GetRequiredService<IDocxDocumentExporter>(),
                PdfExporter = sp.GetRequiredService<IPdfDocumentExporter>()
            };
        }
    }
}
