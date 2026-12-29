using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Literature;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure;
using SkiliteScholar.Infrastructure.AI.Adapters;
using SkiliteScholar.Infrastructure.Diagrams;
using SkiliteScholar.Infrastructure.Writer;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Stabilization;

/// <summary>
/// Phase 7C Final Regression, System Stabilization, Performance &amp; Data Integrity suite.
/// Covers:
/// 1. Historical workspace &amp; older serialized record compatibility (missing optional DTO fields, legacy fonts, legacy JSON).
/// 2. Strict researcher-profile isolation for draft generation checkpoints (rejects unauthenticated/cross-researcher access).
/// 3. Semantic diagram rendering fidelity for Gantt (time axis, horizontal bars, milestones), ER (entities, attributes, cardinality),
///    and Sequence (actors, activation bars, self-message loops) in both SVG and PNG.
/// 4. Incremental SSE streaming (OpenAiCompatibleAdapter) &amp; NDJSON streaming (OllamaLocalAdapter), terminal event detection,
///    and partial response preservation on mid-stream interruption.
/// 5. Repeatable synthetic performance benchmarks across Small (5p), 50-page, 100-page, and 200-page manuscripts with
///    compilation, DOCX export, PDF export, and managed memory measurements.
/// </summary>
public sealed class Phase7CStabilizationAndPerformanceTests
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    // ─── 1. Historical Workspace & Older Serialized Record Compatibility ───

    [Fact]
    public async Task HistoricalWorkspaceCompatibility_LoadsLegacyJsonFontsAndReferences_WithoutDataLoss()
    {
        using var scope = new IsolatedStorageScope();
        Directory.CreateDirectory(scope.RootDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(scope.Paths.DatabaseFilePath)!);
        await using (var initDb = scope.ContextFactory.CreateDbContext())
        {
            await initDb.Database.MigrateAsync();
        }

        var userId = Guid.NewGuid();
        var wsId = Guid.NewGuid();
        var docId = Guid.NewGuid();
        var sec1Id = Guid.NewGuid();
        var secEmptyId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        // Seed a legacy workspace with pre-Phase-7B.7 serialized JSON (no TableAnchorId/TableCaption/AnalysisRunId fields,
        // empty "{}" JSON on an untouched section, legacy NimbusRomNo9L-Regu font in DocumentExportProfile & FormattingJson,
        // and pre-enrichment AcademicSource with minimal metadata)
        var legacyStructuredJson = """
            {"version":1,"blocks":[
              {"blockType":"paragraph","alignment":"Justify","lineSpacing":1.5,"spaceAfterPt":6.0,"leftIndentPt":0.0,"runs":[{"text":"Legacy accepted paragraph with Unicode café — naïve résumé.","bold":false,"italic":false}]},
              {"blockType":"table","alignment":"Left","lineSpacing":1.15,"spaceAfterPt":6.0,"leftIndentPt":0.0,"tableRows":[{"cells":["Factor","Legacy Score"]},{"cells":["Reliability","98%"]}]}
            ]}
            """;

        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            db.ResearcherAccounts.Add(new ResearcherAccount { Id = userId, NormalizedPhoneNumber = $"+23320{Random.Shared.Next(1000000, 9999999)}", CreatedUtc = now, UpdatedUtc = now });
            db.Workspaces.Add(new Workspace { Id = wsId, OwnerResearcherId = userId, Title = "Historical Legacy Workspace", ShortDescription = "Pre-7B.7 fixture", ResearchMode = ResearchMode.Hybrid, Status = WorkspaceStatus.Active, CreatedUtc = now, UpdatedUtc = now, LastOpenedUtc = now });
            db.ResearchStarters.Add(new SkiliteScholar.Domain.ResearchStarter.ResearchStarter
            {
                Id = Guid.NewGuid(), WorkspaceId = wsId, ProjectTitle = "Historical Legacy Workspace",
                TechnologyStack = "Java Spring Boot, PostgreSQL", CreatedUtc = now, UpdatedUtc = now
            });
            db.ResearchDocuments.Add(new ResearchDocument
            {
                Id = docId, WorkspaceId = wsId, Title = "Legacy Thesis",
                FormattingJson = """{"fontFamily":"NimbusRomNo9L-Regu","bodyFontSizePt":12,"lineSpacing":1.5,"paragraphSpacingAfterPt":6,"paperAppearance":0}""",
                CreatedUtc = now, UpdatedUtc = now
            });
            db.ResearchDocumentSections.AddRange(
                new ResearchDocumentSection
                {
                    Id = sec1Id, ResearchDocumentId = docId, Title = "Introduction", DisplayNumber = "1", DisplayOrder = 0, NestingLevel = 0,
                    Classification = SectionClassification.Chapter, StructuredContentJson = legacyStructuredJson,
                    PlainTextSnapshot = "Legacy accepted paragraph with Unicode café — naïve résumé.", WordCount = 8, CreatedUtc = now, UpdatedUtc = now
                },
                new ResearchDocumentSection
                {
                    Id = secEmptyId, ResearchDocumentId = docId, Title = "Empty Legacy Section", DisplayNumber = "2", DisplayOrder = 1, NestingLevel = 0,
                    Classification = SectionClassification.Methodology, StructuredContentJson = "{}", PlainTextSnapshot = string.Empty, WordCount = 0, CreatedUtc = now, UpdatedUtc = now
                });
            db.DocumentExportProfiles.Add(new DocumentExportProfile
            {
                Id = Guid.NewGuid(), WorkspaceId = wsId, ResearchTitle = "Legacy Thesis",
                FontFamily = "NimbusRomNo9L-Regu", BodyFontSizePt = 12, LineSpacing = 1.5,
                CreatedUtc = now, UpdatedUtc = now
            });
            db.AcademicSources.Add(new AcademicSource
            {
                Id = Guid.NewGuid(), WorkspaceId = wsId, Title = "Pre-Enrichment Historical Paper",
                SourceType = AcademicSourceType.JournalArticle, PublicationYear = 2021,
                CreatedUtc = now, UpdatedUtc = now
            });
            await db.SaveChangesAsync();
        }

        var sc = new ServiceCollection();
        sc.AddLogging();
        sc.AddInfrastructure(scope.Paths);
        var sp = sc.BuildServiceProvider();
        var userCtx = (CurrentUserContext)sp.GetRequiredService<ICurrentUserContext>();
        userCtx.SetAuthenticated(userId, "Legacy Researcher", "LR", "+233200000010", null, Guid.NewGuid());

        // 1. Load legacy document & export profile -> NimbusRomNo9L-Regu normalized cleanly to Times New Roman
        var docSvc = sp.GetRequiredService<IResearchDocumentService>();
        var doc = await docSvc.GetOrInitializeForWorkspaceAsync(wsId);
        Assert.Equal("Times New Roman", doc.Formatting.FontFamily);

        var profileSvc = sp.GetRequiredService<IDocumentExportProfileService>();
        var profile = await profileSvc.GetOrInitializeProfileAsync(wsId);
        Assert.Equal("Times New Roman", profile.FontFamily);

        // 2. Inserting a new custom table into the empty "{}" legacy section succeeds without null-blocks crash
        var tableSvc = sp.GetRequiredService<IDocumentTableService>();
        var insertRes = await tableSvc.InsertCustomTableIntoSectionAsync(new InsertCustomTableIntoSectionRequest(
            wsId, docId, secEmptyId, "Added Legacy-Compatible Table", ["Col A", "Col B"], [["Val 1", "Val 2"]]));
        Assert.True(insertRes.Succeeded);

        // 3. Compile, DOCX export, and PDF export preserve legacy Unicode prose & legacy inline table
        var compiler = sp.GetRequiredService<IAcademicDocumentCompiler>();
        var snap = await compiler.CompileAsync(new ExportCompilationRequest(wsId, ExportScopeKind.CompleteProject));
        Assert.True(snap.Pages.Count >= 1);

        var docxPath = Path.Combine(scope.RootDirectory, "legacy_compat.docx");
        var pdfPath = Path.Combine(scope.RootDirectory, "legacy_compat.pdf");
        await sp.GetRequiredService<IDocxDocumentExporter>().ExportAsync(snap, docxPath);
        await sp.GetRequiredService<IPdfDocumentExporter>().ExportAsync(snap, pdfPath);

        using (var zip = ZipFile.OpenRead(docxPath))
        {
            var docXml = ReadZipEntry(zip, "word/document.xml");
            var stylesXml = ReadZipEntry(zip, "word/styles.xml");
            Assert.Contains("café — naïve résumé", docXml);
            Assert.Contains("Legacy Score", docXml);
            Assert.DoesNotContain("NimbusRomNo9L-Regu", stylesXml, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("NimbusRomNo9L-Regu", docXml, StringComparison.OrdinalIgnoreCase);
        }

        // 4. SQLite PRAGMA integrity_check passes cleanly
        await using (var checkDb = scope.ContextFactory.CreateDbContext())
        {
            var conn = checkDb.Database.GetDbConnection();
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA integrity_check;";
            var result = (string?)await cmd.ExecuteScalarAsync();
            Assert.Equal("ok", result);
        }
    }

    // ─── 2. Strict Researcher Profile Isolation for Draft Checkpoints ───

    [Fact]
    public async Task DraftCheckpointStore_EnforcesStrictResearcherIsolation_AndRejectsUnauthenticatedSessions()
    {
        using var scope = new IsolatedStorageScope();
        var sc = new ServiceCollection();
        sc.AddLogging();
        sc.AddInfrastructure(scope.Paths);
        var sp = sc.BuildServiceProvider();

        var userCtx = (CurrentUserContext)sp.GetRequiredService<ICurrentUserContext>();
        var store = sp.GetRequiredService<IDraftGenerationCheckpointStore>();
        var wsId = Guid.NewGuid();
        var secId = Guid.NewGuid();
        var researcherA = Guid.NewGuid();
        var researcherB = Guid.NewGuid();

        // Unauthenticated session must be rejected on Save and return null/empty on Read
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            store.SaveCheckpointAsync(CreateCheckpoint(wsId, secId, researcherA, "Secret draft A")));
        Assert.Null(await store.GetLatestCheckpointAsync(wsId, secId));
        Assert.Empty(await store.ListWorkspaceCheckpointsAsync(wsId));

        // Researcher A saves checkpoint
        userCtx.SetAuthenticated(researcherA, "Researcher A", "RA", "+233200000011", null, Guid.NewGuid());
        await store.SaveCheckpointAsync(CreateCheckpoint(wsId, secId, researcherA, "Confidential partial draft by A"));
        var loadedA = await store.GetLatestCheckpointAsync(wsId, secId);
        Assert.NotNull(loadedA);
        Assert.Equal("Confidential partial draft by A", loadedA!.AccumulatedContent);
        Assert.Equal(researcherA, loadedA.ResearcherId);

        // Switch active session to Researcher B: cannot read Researcher A's checkpoint or save A's checkpoint under B
        userCtx.SetAuthenticated(researcherB, "Researcher B", "RB", "+233200000012", null, Guid.NewGuid());
        Assert.Null(await store.GetLatestCheckpointAsync(wsId, secId));
        Assert.Empty(await store.ListWorkspaceCheckpointsAsync(wsId));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            store.SaveCheckpointAsync(CreateCheckpoint(wsId, secId, researcherA, "Cross-researcher hijack attempt")));
    }

    // ─── 3. Semantic Diagram Rendering Fidelity (Gantt, ER, Sequence) ───

    [Fact]
    public void SemanticDiagramRenderer_PreservesGanttTimeline_ErAttributesCardinality_AndSequenceActorsLifelines()
    {
        var engine = new NativeDiagramRenderingEngine();

        // 3a. True Gantt chart: horizontal time axis (W0..W), activity lanes, start-to-end duration bars, diamond milestone
        var ganttSrc = """
            gantt
              title Synthetic Research Schedule
              section Phase 1
              Literature Review :done, t1, 2026-01-01, 3w
              System Design :active, t2, 2026-01-22, 4w
              Proposal Defense :milestone, m1, 2026-02-19, 1d
            """;
        var ganttDef = engine.TryParseSourceSyntax(DiagramType.GanttChart, ganttSrc);
        Assert.NotNull(ganttDef);
        Assert.Equal(DiagramType.GanttChart, ganttDef!.DiagramType);
        Assert.Equal(3, ganttDef.ChartPoints!.Count);
        var ganttRendered = engine.Render(ganttDef, includePng: true);
        Assert.True(ganttRendered.Succeeded);
        Assert.Contains("W0", ganttRendered.SanitizedSvg);
        Assert.Contains("Literature Review", ganttRendered.SanitizedSvg);
        Assert.Contains("<polygon", ganttRendered.SanitizedSvg); // diamond milestone!
        Assert.NotNull(ganttRendered.PngBytes);
        Assert.True(ganttRendered.PngBytes!.Length > 1000);

        // 3b. True ER diagram: entity boxes with parsed attributes & cardinality labels
        var erSrc = """
            erDiagram
              STUDENT {
                uuid student_id PK
                string full_name
              }
              ATTENDANCE {
                uuid attendance_id PK
                uuid student_id FK
              }
              STUDENT ||--o{ ATTENDANCE : records
            """;
        var erDef = engine.TryParseSourceSyntax(DiagramType.EntityRelationshipDiagram, erSrc);
        Assert.NotNull(erDef);
        Assert.Equal(2, erDef!.Nodes.Count);
        Assert.All(erDef.Nodes, n => Assert.Equal("entity", n.Shape));
        Assert.Contains(erDef.Nodes, n => n.Attributes is { Count: 2 } && n.Attributes.Any(a => a.Contains("student_id PK")));
        var rel = Assert.Single(erDef.Edges);
        Assert.Equal("1", rel.SourceMultiplicity);
        Assert.Equal("0..*", rel.TargetMultiplicity);
        var erRendered = engine.Render(erDef, includePng: true);
        Assert.True(erRendered.Succeeded);
        Assert.Contains("student_id PK", erRendered.SanitizedSvg);
        Assert.Contains("0..*", erRendered.SanitizedSvg);
        Assert.NotNull(erRendered.PngBytes);

        // 3c. True Sequence diagram: stick-figure actor, dashed lifelines, activation bars, self-message loop
        var seqSrc = """
            sequenceDiagram
              actor R as Researcher
              participant S as ScholarAPI
              R->>S: Submit Draft
              S->>S: Validate Citations
              S-->>R: Return Verified Draft
            """;
        var seqDef = engine.TryParseSourceSyntax(DiagramType.UmlSequence, seqSrc);
        Assert.NotNull(seqDef);
        Assert.Contains(seqDef!.Nodes, n => n.Id == "R" && n.Shape == "actor");
        Assert.Equal(3, seqDef.Edges.Count);
        var seqRendered = engine.Render(seqDef, includePng: true);
        Assert.True(seqRendered.Succeeded);
        Assert.Contains("<circle", seqRendered.SanitizedSvg); // actor head
        Assert.Contains("Validate Citations", seqRendered.SanitizedSvg);
        Assert.Contains("<path d=\"M", seqRendered.SanitizedSvg); // self-message loop
        Assert.NotNull(seqRendered.PngBytes);
    }

    // ─── 4. Incremental SSE & NDJSON Streaming + Mid-Stream Interruption Recovery ───

    [Fact]
    public async Task StreamingAdapters_ParseOpenAiSseAndOllamaNdjson_AndPreservePartialOnInterruption()
    {
        // 4a. OpenAI-compatible SSE stream with [DONE] and usage chunk
        var ssePayload = string.Join("\n",
        [
            "data: {\"id\":\"chatcmpl-7c\",\"model\":\"gpt-4o-mini\",\"choices\":[{\"delta\":{\"content\":\"Academic \"}}]}",
            "data: {\"id\":\"chatcmpl-7c\",\"model\":\"gpt-4o-mini\",\"choices\":[{\"delta\":{\"content\":\"streaming works.\"},\"finish_reason\":\"stop\"}]}",
            "data: {\"id\":\"chatcmpl-7c\",\"model\":\"gpt-4o-mini\",\"choices\":[],\"usage\":{\"prompt_tokens\":42,\"completion_tokens\":18}}",
            "data: [DONE]"
        ]);

        var openAiAdapter = new OpenAiCompatibleAdapter(
            AiAdapterKind.OpenAiCompatible,
            TimeProvider.System,
            _ => new HttpClient(new StubHttpMessageHandler(ssePayload, "text/event-stream")));

        var profile = new AiProviderProfileDto(
            Guid.NewGuid(), Guid.NewGuid(), "openai", "OpenAI", "Test OpenAI",
            AiAdapterKind.OpenAiCompatible, AiAuthMethod.BearerApiKey,
            "https://api.openai.com/v1", false, true, "sk-***", 30, 2, 2000, null, null,
            true, true, true, true, AiConnectionStatus.ConnectionSuccessful, null, DateTime.UtcNow, 1, []);
        var req = new AiGenerationRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), AiOperationType.TextGeneration, "gpt-4o-mini", "sys", "usr", 500, 0.2f, false);

        var receivedDeltas = new List<string>();
        var res = await openAiAdapter.GenerateTextStreamingAsync(
            profile, "sk-test", req, TimeSpan.FromSeconds(15),
            (delta, _) => { receivedDeltas.Add(delta); return Task.CompletedTask; });

        Assert.True(res.Succeeded);
        Assert.Equal("Academic streaming works.", res.Content);
        Assert.Equal(2, receivedDeltas.Count);
        Assert.Equal(42, res.InputTokens);
        Assert.Equal(18, res.OutputTokens);
        Assert.Equal(AiCompletionStatus.Completed, res.CompletionStatus);

        // 4b. OpenAI-compatible SSE stream missing [DONE] -> classified as Interrupted/Incomplete while preserving text!
        var interruptedSse = "data: {\"id\":\"chatcmpl-cut\",\"model\":\"gpt-4o-mini\",\"choices\":[{\"delta\":{\"content\":\"Partial academic paragraph before drop\"}}]}\n";
        var openAiCutAdapter = new OpenAiCompatibleAdapter(
            AiAdapterKind.OpenAiCompatible,
            TimeProvider.System,
            _ => new HttpClient(new StubHttpMessageHandler(interruptedSse, "text/event-stream")));
        var cutRes = await openAiCutAdapter.GenerateTextStreamingAsync(
            profile, "sk-test", req, TimeSpan.FromSeconds(15),
            (_, _) => Task.CompletedTask);
        Assert.Equal("Partial academic paragraph before drop", cutRes.Content);
        Assert.NotEqual(AiCompletionStatus.Completed, cutRes.CompletionStatus);

        // 4c. Ollama NDJSON streaming
        var ndjsonPayload = string.Join("\n",
        [
            "{\"model\":\"llama3.1:8b\",\"message\":{\"role\":\"assistant\",\"content\":\"Local \"},\"done\":false}",
            "{\"model\":\"llama3.1:8b\",\"message\":{\"role\":\"assistant\",\"content\":\"Ollama stream.\"},\"done\":true,\"done_reason\":\"stop\",\"prompt_eval_count\":30,\"eval_count\":12}"
        ]);
        var ollamaAdapter = new OllamaLocalAdapter(
            TimeProvider.System,
            _ => new HttpClient(new StubHttpMessageHandler(ndjsonPayload, "application/x-ndjson")));
        var ollamaProfile = profile with { AdapterKind = AiAdapterKind.OllamaLocal, BaseUrl = "http://localhost:11434", AllowInsecureLocalHttp = true };
        var ollamaDeltas = new List<string>();
        var ollamaRes = await ollamaAdapter.GenerateTextStreamingAsync(
            ollamaProfile, null, req with { ModelId = "llama3.1:8b" }, TimeSpan.FromSeconds(15),
            (d, _) => { ollamaDeltas.Add(d); return Task.CompletedTask; });

        Assert.True(ollamaRes.Succeeded);
        Assert.Equal("Local Ollama stream.", ollamaRes.Content);
        Assert.Equal(2, ollamaDeltas.Count);
        Assert.Equal(30, ollamaRes.InputTokens);
        Assert.Equal(12, ollamaRes.OutputTokens);
        Assert.Equal(AiCompletionStatus.Completed, ollamaRes.CompletionStatus);
    }

    // ─── 5. Performance Benchmarks: Small (5p), 50-Page, 100-Page, and 200-Page Synthetic Manuscripts ───

    [Fact]
    public async Task PerformanceBenchmarks_Small50p100pAnd200pManuscripts_CompileDocxAndPdfWithinBounds()
    {
        var exportDir = Path.Combine(@"D:\SkiliteScholarDesktop\TestOutputs", "Phase7C_StabilizationExports");
        Directory.CreateDirectory(exportDir);

        var tiers = new (string Name, int TargetParagraphs, int TableRows)[]
        {
            ("Small_5p", 18, 6),
            ("Medium_50p", 170, 20),
            ("Large_100p", 340, 30),
            ("ExtraLarge_200p", 680, 40)
        };

        var benchmarkRows = new List<object>();

        foreach (var (tierName, paraCount, tableRowCount) in tiers)
        {
            using var scope = new IsolatedStorageScope();
            Directory.CreateDirectory(scope.RootDirectory);
            Directory.CreateDirectory(Path.GetDirectoryName(scope.Paths.DatabaseFilePath)!);
            await using (var initDb = scope.ContextFactory.CreateDbContext())
            {
                await initDb.Database.MigrateAsync();
            }

            var userId = Guid.NewGuid();
            var wsId = Guid.NewGuid();
            var docId = Guid.NewGuid();
            var now = DateTime.UtcNow;

            await using (var db = scope.ContextFactory.CreateDbContext())
            {
                db.ResearcherAccounts.Add(new ResearcherAccount { Id = userId, NormalizedPhoneNumber = $"+23320{Random.Shared.Next(1000000, 9999999)}", CreatedUtc = now, UpdatedUtc = now });
                db.Workspaces.Add(new Workspace { Id = wsId, OwnerResearcherId = userId, Title = $"Benchmark {tierName}", ShortDescription = "Phase 7C synthetic performance fixture", ResearchMode = ResearchMode.Hybrid, Status = WorkspaceStatus.Active, CreatedUtc = now, UpdatedUtc = now, LastOpenedUtc = now });
                db.ResearchDocuments.Add(new ResearchDocument { Id = docId, WorkspaceId = wsId, Title = $"Synthetic Benchmark {tierName}", CitationStyle = CitationStyleOption.IEEE, CreatedUtc = now, UpdatedUtc = now });

                const int chapterCount = 5;
                var parasPerChapter = Math.Max(1, paraCount / chapterCount);
                for (var ch = 1; ch <= chapterCount; ch++)
                {
                    var blocks = new List<StructuredBlock>();
                    var plainSb = new StringBuilder();
                    for (var p = 1; p <= parasPerChapter; p++)
                    {
                        var text = $"Chapter {ch}, Paragraph {p}: Synthetic academic discourse evaluating scalable document compilation, deterministic pagination, citation consistency, and Unicode rendering (café, naïve, —) across structured research manuscripts without consuming external AI credits. This controlled benchmark paragraph supplies realistic line-wrapping density for A4 margins and Times New Roman 12pt body typography.";
                        blocks.Add(new StructuredBlock("paragraph", "Justify", Runs: [new StructuredInlineRun(text)]));
                        plainSb.AppendLine(text);
                    }

                    if (ch == 3)
                    {
                        var rows = new List<StructuredTableRow> { new(["Req ID", "Specification", "Status", "DOI Reference"]) };
                        for (var r = 1; r <= tableRowCount; r++)
                        {
                            rows.Add(new([$"R-{r:D3}", $"Synthetic benchmark requirement {r} verifying multi-page table pagination.", "Verified", $"https://doi.org/10.1000/bench.{r:D3}"]));
                        }
                        blocks.Add(new StructuredBlock("table", TableRows: rows, TableCaption: $"Benchmark Matrix ({tableRowCount} rows)", TableSourceAttribution: "Source: Phase 7C Synthetic Benchmark"));
                    }

                    var plain = plainSb.ToString();
                    db.ResearchDocumentSections.Add(new ResearchDocumentSection
                    {
                        Id = Guid.NewGuid(),
                        ResearchDocumentId = docId,
                        Title = $"Synthetic Chapter {ch}",
                        DisplayNumber = ch.ToString(),
                        DisplayOrder = ch - 1,
                        NestingLevel = 0,
                        Classification = SectionClassification.Chapter,
                        StructuredContentJson = JsonSerializer.Serialize(new StructuredSectionContent(1, blocks), JsonOpts),
                        PlainTextSnapshot = plain,
                        WordCount = plain.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Length,
                        CharacterCount = plain.Length,
                        CreatedUtc = now,
                        UpdatedUtc = now
                    });
                }
                await db.SaveChangesAsync();
            }

            var sc = new ServiceCollection();
            sc.AddLogging();
            sc.AddInfrastructure(scope.Paths);
            var sp = sc.BuildServiceProvider();
            var userCtx = (CurrentUserContext)sp.GetRequiredService<ICurrentUserContext>();
            userCtx.SetAuthenticated(userId, "Benchmark Runner", "BR", "+233200000099", null, Guid.NewGuid());

            var compiler = sp.GetRequiredService<IAcademicDocumentCompiler>();
            var docxExporter = sp.GetRequiredService<IDocxDocumentExporter>();
            var pdfExporter = sp.GetRequiredService<IPdfDocumentExporter>();

            var memBefore = GC.GetTotalMemory(forceFullCollection: true);
            var swCompile = Stopwatch.StartNew();
            var snap = await compiler.CompileAsync(new ExportCompilationRequest(wsId, ExportScopeKind.CompleteProject));
            swCompile.Stop();

            var docxPath = tierName == "Small_5p"
                ? Path.Combine(exportDir, "Phase7C_SyntheticSmall_5p.docx")
                : Path.Combine(scope.RootDirectory, $"{tierName}.docx");
            var pdfPath = tierName == "Small_5p"
                ? Path.Combine(exportDir, "Phase7C_SyntheticSmall_5p.pdf")
                : Path.Combine(scope.RootDirectory, $"{tierName}.pdf");

            var swDocx = Stopwatch.StartNew();
            await docxExporter.ExportAsync(snap, docxPath);
            swDocx.Stop();

            var swPdf = Stopwatch.StartNew();
            await pdfExporter.ExportAsync(snap, pdfPath);
            swPdf.Stop();
            var memAfter = GC.GetTotalMemory(forceFullCollection: false);

            Assert.True(File.Exists(docxPath));
            Assert.True(File.Exists(pdfPath));
            Assert.True(snap.Pages.Count >= 4);

            // Guard against severe regressions even on 200-page documents
            Assert.True(swCompile.ElapsedMilliseconds < 15_000, $"{tierName} compile took {swCompile.ElapsedMilliseconds}ms");
            Assert.True(swDocx.ElapsedMilliseconds < 15_000, $"{tierName} DOCX export took {swDocx.ElapsedMilliseconds}ms");
            Assert.True(swPdf.ElapsedMilliseconds < 30_000, $"{tierName} PDF export took {swPdf.ElapsedMilliseconds}ms");

            benchmarkRows.Add(new
            {
                Tier = tierName,
                Pages = snap.Pages.Count,
                CompileMs = swCompile.ElapsedMilliseconds,
                DocxExportMs = swDocx.ElapsedMilliseconds,
                PdfExportMs = swPdf.ElapsedMilliseconds,
                DocxBytes = new FileInfo(docxPath).Length,
                PdfBytes = new FileInfo(pdfPath).Length,
                ManagedDeltaMb = Math.Round(Math.Max(0, memAfter - memBefore) / (1024.0 * 1024.0), 2)
            });
        }

        var reportJson = JsonSerializer.Serialize(new
        {
            Environment = new
            {
                Os = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                Framework = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                CpuCount = System.Environment.ProcessorCount,
                MeasuredUtc = DateTime.UtcNow
            },
            Benchmarks = benchmarkRows
        }, new JsonSerializerOptions { WriteIndented = true });

        await File.WriteAllTextAsync(Path.Combine(exportDir, "Phase7C_BenchmarkResults.json"), reportJson);
    }

    private static DraftGenerationCheckpointDto CreateCheckpoint(Guid wsId, Guid secId, Guid researcherId, string content) =>
        new(Guid.NewGuid(), wsId, secId, "3.2 Architecture", SectionDraftAction.GeneratePreview, content, [],
            "mock-gpt", "Mock", AiCompletionStatus.Interrupted, null, "Interrupted", true, 3, false, 1,
            DateTime.UtcNow, DateTime.UtcNow, researcherId);

    private static string ReadZipEntry(ZipArchive zip, string entryPath)
    {
        var entry = zip.GetEntry(entryPath) ?? throw new InvalidOperationException($"Missing ZIP entry '{entryPath}'");
        using var sr = new StreamReader(entry.Open(), Encoding.UTF8);
        return sr.ReadToEnd();
    }

    private sealed class StubHttpMessageHandler(string payload, string mediaType) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8)
            };
            resp.Content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
            return Task.FromResult(resp);
        }
    }
}
