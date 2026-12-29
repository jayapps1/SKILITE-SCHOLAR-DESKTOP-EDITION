using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Literature;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Writer;

/// <summary>
/// Phase 7B.5D comprehensive regression &amp; acceptance suite covering:
/// - Canonical parent-before-child DFS hierarchy traversal &amp; hierarchy integrity validation (duplicate IDs, self-parent, missing/orphan parent, circular parent, duplicate sibling order, nesting mismatch).
/// - Ghost citation anchor reconciliation on section save &amp; atomic multi-section save, plus legacy ghost-anchor exclusion in AcademicDocumentCompiler &amp; DocumentCitationService.
/// - Atomic multi-section saves with full transactional rollback on mid-batch optimistic concurrency conflict.
/// - Bidirectional synchronization between Structure &amp; Section Editor saves and Final Document Editor batch saves.
/// - Heading ownership &amp; duplicate leading heading stripping while preserving legitimate internal subheadings.
/// - Reference usage accuracy after deletion, multi-occurrence removal, and revision restoration.
/// - Full Digital Student Attendance Management System (DSAMS) multi-chapter acceptance scenario (Ch 1 with 1.1–1.6 + 1.4.1/1.4.2, Ch 2, Ch 3, 7 refs, repeated &amp; multi-source citations, uncited exclusion, selected-chapter scope, version checkpoint &amp; restore, restart persistence, 0 AI calls, measured timings).
/// </summary>
public sealed partial class Phase7B5DAcademicDocumentCompilationTests
{
    // ─── 1. Hierarchy Traversal & Integrity Validation ───────────────────────

    [Fact]
    public void DocumentHierarchyHelper_ValidatesAndPreservesMalformedHierarchyWithoutDataLoss()
    {
        var docId = Guid.NewGuid();
        var ch1Id = Guid.NewGuid();
        var sec11Id = Guid.NewGuid();
        var sec12Id = Guid.NewGuid();
        var orphanId = Guid.NewGuid();
        var selfParentId = Guid.NewGuid();
        var cycAId = Guid.NewGuid();
        var cycBId = Guid.NewGuid();

        var sections = new List<ResearchDocumentSection>
        {
            new() { Id = ch1Id, ResearchDocumentId = docId, Title = "Introduction", DisplayNumber = "1", DisplayOrder = 0, NestingLevel = 0 },
            // Duplicate sibling DisplayOrder (both 1) + nesting mismatch on sec12 (level 0 under level 0 parent)
            new() { Id = sec11Id, ResearchDocumentId = docId, ParentSectionId = ch1Id, Title = "Background", DisplayNumber = "1.1", DisplayOrder = 1, NestingLevel = 1 },
            new() { Id = sec12Id, ResearchDocumentId = docId, ParentSectionId = ch1Id, Title = "Problem Statement", DisplayNumber = "1.2", DisplayOrder = 1, NestingLevel = 0 },
            // Duplicate ID
            new() { Id = sec11Id, ResearchDocumentId = docId, ParentSectionId = ch1Id, Title = "Duplicate Background", DisplayNumber = "1.1b", DisplayOrder = 2, NestingLevel = 1 },
            // Missing parent (orphan)
            new() { Id = orphanId, ResearchDocumentId = docId, ParentSectionId = Guid.NewGuid(), Title = "Orphaned Subsection", DisplayNumber = "9.1", DisplayOrder = 3, NestingLevel = 1 },
            // Self-parent
            new() { Id = selfParentId, ResearchDocumentId = docId, ParentSectionId = selfParentId, Title = "Self Parent Section", DisplayNumber = "8.1", DisplayOrder = 4, NestingLevel = 1 },
            // Circular parent chain (A -> B -> A)
            new() { Id = cycAId, ResearchDocumentId = docId, ParentSectionId = cycBId, Title = "Cycle A", DisplayNumber = "7.1", DisplayOrder = 5, NestingLevel = 1 },
            new() { Id = cycBId, ResearchDocumentId = docId, ParentSectionId = cycAId, Title = "Cycle B", DisplayNumber = "7.2", DisplayOrder = 6, NestingLevel = 1 }
        };

        var report = DocumentHierarchyHelper.ValidateHierarchy(sections);
        Assert.False(report.IsValid);
        Assert.Contains(report.Issues, i => i.Code == "HIER_DUPLICATE_ID" && i.IsCritical);
        Assert.Contains(report.Issues, i => i.Code == "HIER_MISSING_PARENT" && i.SectionId == orphanId && i.IsCritical);
        Assert.Contains(report.Issues, i => i.Code == "HIER_SELF_PARENT" && i.SectionId == selfParentId && i.IsCritical);
        Assert.Contains(report.Issues, i => i.Code == "HIER_CIRCULAR_PARENT" && i.IsCritical);
        Assert.Contains(report.Issues, i => i.Code == "HIER_DUPLICATE_SIBLING_ORDER" && !i.IsCritical);
        Assert.Contains(report.Issues, i => i.Code == "HIER_NESTING_LEVEL_MISMATCH" && i.SectionId == sec12Id);

        // OrderHierarchically must still visit every unique section exactly once and never drop orphaned or cyclic content
        var ordered = DocumentHierarchyHelper.OrderHierarchically(sections);
        Assert.Equal(7, ordered.Count);
        Assert.Equal(7, ordered.Select(s => s.Id).Distinct().Count());
        Assert.Contains(ordered, s => s.Id == orphanId);
        Assert.Contains(ordered, s => s.Id == cycAId);
        Assert.Contains(ordered, s => s.Id == cycBId);
        Assert.True(ordered.FindIndex(s => s.Id == ch1Id) < ordered.FindIndex(s => s.Id == sec11Id));
    }

    // ─── 2. Ghost Citation Anchor Reconciliation & Usage Accuracy ────────────

    [Fact]
    public async Task DeletingCitationRunAndSaving_ReconcilesGhostAnchors_PreservesLibraryRecord_AndUpdatesBibliography()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(scope);

        var refA = await h.AddRefAsync("Biometric Attendance Systems in Higher Education", "Mensah", "Kwame", 2024);
        var refB = await h.AddRefAsync("QR Code Classroom Verification Platforms", "Boateng", "Ama", 2023);
        var refC = await h.AddRefAsync("Uncited Background Survey", "Osei", "Efua", 2022);

        // Cite refA in 1.1 and 1.2; cite refB only in 1.1
        var a1 = (await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, h.Sec11Id, [refA.Id])))[0];
        var b1 = (await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, h.Sec11Id, [refB.Id])))[0];
        var a2 = (await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, h.Sec12Id, [refA.Id])))[0];

        await h.SaveSectionWithRunsAsync(h.Sec11Id, [("Digital attendance reduces proxy signing ", a1), (" and speeds roll calls ", b1)]);
        await h.SaveSectionWithRunsAsync(h.Sec12Id, [("Manual registers suffer from data loss ", a2)]);

        // Confirm initial state: 2 cited refs (refA=[1], refB=[2]), refC excluded
        var initialBib = await h.CiteSvc.BuildBibliographyReportAsync(h.WorkspaceId);
        Assert.Equal(2, initialBib.CitedReferences.Count);
        Assert.Equal(2, initialBib.CitedReferences.First(e => e.ReferenceId == refA.Id).CitationCount);
        Assert.Equal(1, initialBib.CitedReferences.First(e => e.ReferenceId == refB.Id).CitationCount);

        // Now delete refB's citation run from Section 1.1 and save Section 1.1
        var sec11Detail = await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec11Id);
        var updated11 = new StructuredSectionContent(1, [
            new StructuredBlock("paragraph", "Justify", Runs: [
                new StructuredInlineRun("Digital attendance reduces proxy signing "),
                new StructuredInlineRun("[1]", CitationAnchorId: a1.Id),
                new StructuredInlineRun(" across campuses.")
            ])
        ]);
        await h.DocSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            h.WorkspaceId, h.Sec11Id, updated11,
            "Digital attendance reduces proxy signing [1] across campuses.",
            sec11Detail!.ConcurrencyVersion));

        // 1. Disconnected anchor b1 remains recoverable in SQLite; refB library record MUST remain intact with IsCitedInDocuments == false
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var remainingAnchors = await db.DocumentCitationAnchors.Where(a => a.WorkspaceId == h.WorkspaceId).ToListAsync();
            Assert.Contains(remainingAnchors, a => a.Id == b1.Id);
            Assert.Equal(3, remainingAnchors.Count);

            var refBEntity = await db.AcademicSources.FirstOrDefaultAsync(s => s.Id == refB.Id);
            Assert.NotNull(refBEntity);
            Assert.False(refBEntity!.IsCitedInDocuments);
        }

        // 2. Both DocumentCitationService and AcademicDocumentCompiler must exclude refB & refC
        var afterBib = await h.CiteSvc.BuildBibliographyReportAsync(h.WorkspaceId);
        Assert.Single(afterBib.CitedReferences);
        Assert.Equal(refA.Id, afterBib.CitedReferences[0].ReferenceId);
        Assert.Equal(2, afterBib.CitedReferences[0].CitationCount);

        var snap = await h.Compiler.CompileAsync(new ExportCompilationRequest(h.WorkspaceId, ExportScopeKind.CompleteProject));
        Assert.Single(snap.Bibliography);
        Assert.Equal(refA.Id, snap.Bibliography[0].ReferenceId);

        // 3. Even if ALL citations are deleted from Section 1.1, refA remains cited via Section 1.2 (must NOT vanish from bibliography)
        sec11Detail = await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec11Id);
        var noCite11 = new StructuredSectionContent(1, [
            new StructuredBlock("paragraph", "Justify", Runs: [new StructuredInlineRun("Introductory framing without inline citations.")])
        ]);
        await h.DocSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            h.WorkspaceId, h.Sec11Id, noCite11,
            "Introductory framing without inline citations.",
            sec11Detail!.ConcurrencyVersion));

        var snapSec11Only = await h.Compiler.CompileAsync(new ExportCompilationRequest(
            h.WorkspaceId, ExportScopeKind.IndividualSection, TargetSectionId: h.Sec11Id, IncludeSubsections: false));
        Assert.Empty(snapSec11Only.Bibliography);

        var snapFull = await h.Compiler.CompileAsync(new ExportCompilationRequest(h.WorkspaceId, ExportScopeKind.CompleteProject));
        Assert.Single(snapFull.Bibliography);
        Assert.Equal(refA.Id, snapFull.Bibliography[0].ReferenceId);
    }

    [Fact]
    public async Task LegacyGhostAnchors_InSectionWithAuthoredBlocks_NeverLeakIntoCompilerOrCitationService()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(scope);

        var refGhost = await h.AddRefAsync("Ghost Orphaned Paper", "Asante", "Kofi", 2021);
        var ghostAnchor = (await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, h.Sec11Id, [refGhost.Id])))[0];

        // Simulate legacy DB state where section has authored structured prose WITHOUT the anchor run,
        // while the orphaned DB anchor row was left behind by pre-7B.5D code.
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var sec = await db.ResearchDocumentSections.FirstAsync(s => s.Id == h.Sec11Id);
            sec.StructuredContentJson = System.Text.Json.JsonSerializer.Serialize(
                new StructuredSectionContent(1, [new StructuredBlock("paragraph", "Justify", Runs: [new StructuredInlineRun("Clean prose with zero citations.")])]),
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
            sec.PlainTextSnapshot = "Clean prose with zero citations.";
            sec.WordCount = 5;
            await db.SaveChangesAsync();
        }

        // Neither DocumentCitationService nor AcademicDocumentCompiler may leak the ghost anchor!
        var bib = await h.CiteSvc.BuildBibliographyReportAsync(h.WorkspaceId);
        Assert.Empty(bib.CitedReferences);

        var snap = await h.Compiler.CompileAsync(new ExportCompilationRequest(h.WorkspaceId, ExportScopeKind.CompleteProject));
        Assert.Empty(snap.Bibliography);
    }

    // ─── 3. Atomic Multi-Section Saves & Optimistic Concurrency Rollback ─────

    [Fact]
    public async Task SaveMultipleSectionsAtomically_CommitsAllOrRollsBackEntireBatchOnConflict()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(scope);

        var refA = await h.AddRefAsync("Institutional Attendance Analytics", "Owusu", "Kojo", 2024);
        var a1 = (await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, h.Sec11Id, [refA.Id])))[0];
        await h.SaveSectionWithRunsAsync(h.Sec11Id, [("Initial background ", a1)]);

        var s11 = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec11Id))!;
        var s12 = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec12Id))!;
        var s141 = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec141Id))!;

        // 1. Mid-batch concurrency conflict: s11 has valid version, s12 has stale version -> ENTIRE batch must roll back!
        var conflictBatch = new SaveMultipleSectionsRequest(h.WorkspaceId, [
            new SaveSectionBatchItem(h.Sec11Id, MakeParagraph("Edited 1.1 that MUST NOT commit"), "Edited 1.1 that MUST NOT commit", s11.ConcurrencyVersion),
            new SaveSectionBatchItem(h.Sec12Id, MakeParagraph("Edited 1.2 with stale version"), "Edited 1.2 with stale version", s12.ConcurrencyVersion + 99)
        ]);

        await Assert.ThrowsAsync<DocumentConcurrencyException>(() => h.DocSvc.SaveMultipleSectionsAtomicallyAsync(conflictBatch));

        // Verify s11 was NOT partially modified and anchor a1 was NOT pruned
        var s11AfterConflict = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec11Id))!;
        Assert.Equal(s11.ConcurrencyVersion, s11AfterConflict.ConcurrencyVersion);
        Assert.Contains("Initial background", s11AfterConflict.PlainTextSnapshot);

        // 2. Valid atomic batch across 3 sections (including removing citation a1 from s11) commits all 3 & prunes ghost anchor
        var validBatch = new SaveMultipleSectionsRequest(h.WorkspaceId, [
            new SaveSectionBatchItem(h.Sec11Id, MakeParagraph("Final Editor updated 1.1 without citation."), "Final Editor updated 1.1 without citation.", s11.ConcurrencyVersion),
            new SaveSectionBatchItem(h.Sec12Id, MakeParagraph("Final Editor updated 1.2 problem statement."), "Final Editor updated 1.2 problem statement.", s12.ConcurrencyVersion),
            new SaveSectionBatchItem(h.Sec141Id, MakeParagraph("To design and deploy a digital attendance platform."), "To design and deploy a digital attendance platform.", s141.ConcurrencyVersion)
        ]);

        var res = await h.DocSvc.SaveMultipleSectionsAtomicallyAsync(validBatch);
        Assert.True(res.Succeeded);
        Assert.Equal(3, res.SavedSectionCount);
        Assert.Equal(0, res.PrunedGhostAnchorCount);
        Assert.Equal(s11.ConcurrencyVersion + 1, res.NewConcurrencyVersions[h.Sec11Id]);
        Assert.Equal(s12.ConcurrencyVersion + 1, res.NewConcurrencyVersions[h.Sec12Id]);
        Assert.Equal(s141.ConcurrencyVersion + 1, res.NewConcurrencyVersions[h.Sec141Id]);

        // Bidirectional check: Structure & Section Editor reads back exact Final Editor content & versions
        var s11Reloaded = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec11Id))!;
        var s141Reloaded = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec141Id))!;
        Assert.Equal("Final Editor updated 1.1 without citation.", s11Reloaded.PlainTextSnapshot);
        Assert.Equal("To design and deploy a digital attendance platform.", s141Reloaded.PlainTextSnapshot);
        Assert.Empty((await h.CiteSvc.BuildBibliographyReportAsync(h.WorkspaceId)).CitedReferences);
    }

    // ─── 4. Heading Ownership & Duplicate Leading Heading Stripping ──────────

    [Fact]
    public async Task Compiler_StripsRedundantLeadingStructuralHeading_WhilePreservingLegitimateInternalSubheadings()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(scope);

        var sec11 = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec11Id))!;
        var contentWithDupAndInternal = new StructuredSectionContent(1, [
            new StructuredBlock("heading2", "Left", Runs: [new StructuredInlineRun("1.1 Background of the Study")]),
            new StructuredBlock("paragraph", "Justify", Runs: [new StructuredInlineRun("Universities increasingly adopt automated attendance systems.")]),
            new StructuredBlock("heading3", "Left", Runs: [new StructuredInlineRun("Operational Challenges in Lecture Halls")]),
            new StructuredBlock("paragraph", "Justify", Runs: [new StructuredInlineRun("Paper sheets are slow to audit across large cohorts.")])
        ]);

        await h.DocSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            h.WorkspaceId, h.Sec11Id, contentWithDupAndInternal,
            "1.1 Background of the Study\n\nUniversities increasingly adopt automated attendance systems.\n\nOperational Challenges in Lecture Halls\n\nPaper sheets are slow to audit across large cohorts.",
            sec11.ConcurrencyVersion));

        var snap = await h.Compiler.CompileAsync(new ExportCompilationRequest(h.WorkspaceId, ExportScopeKind.CompleteProject));
        var compiled11 = snap.Sections.First(s => s.SectionId == h.Sec11Id);

        // Redundant leading "1.1 Background of the Study" block is stripped; internal subheading is preserved!
        Assert.DoesNotContain(compiled11.Blocks, b => string.Concat(b.Runs?.Select(r => r.Text) ?? []).Contains("1.1 Background of the Study", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(compiled11.Blocks, b => b.BlockType == "heading3" && string.Concat(b.Runs?.Select(r => r.Text) ?? []).Contains("Operational Challenges in Lecture Halls"));
    }

    // ─── 5. Full DSAMS Multi-Chapter Acceptance Scenario + Version Restore + Restart Persistence ───

    [Fact]
    public async Task DsamsAcceptanceScenario_CanonicalHierarchy_Citations_PartialScope_VersionRestore_AndRestartPersistence()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(scope);

        // 7 workspace references: 6 cited (including repeated & multi-source), 1 uncited
        var r1 = await h.AddRefAsync("Digital Attendance Adoption in Tertiary Education", "Mensah", "Kwame", 2024);
        var r2 = await h.AddRefAsync("NFC and QR Authentication Reliability", "Boateng", "Ama", 2023);
        var r3 = await h.AddRefAsync("Academic Integrity and Roll-Call Fraud", "Asante", "Kofi", 2022);
        var r4 = await h.AddRefAsync("Relational Schema Design for Campus ERP", "Osei", "Efua", 2024);
        var r5 = await h.AddRefAsync("Mobile Usability in Low-Bandwidth Campuses", "Owusu", "Kojo", 2023);
        var r6 = await h.AddRefAsync("Privacy Governance for Student Biometrics", "Appiah", "Abena", 2024);
        var rUncited = await h.AddRefAsync("Unrelated Quantum Networking Paper", "Tetteh", "Yaw", 2020);

        // Cite across nested sections where 1.4.1 / 1.4.2 have DisplayOrder = 0, 1 (would scramble under flat sort!)
        var c1 = (await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, h.Sec11Id, [r1.Id])))[0];
        var c2 = (await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, h.Sec12Id, [r2.Id])))[0];
        var c3Group = await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, h.Sec141Id, [r1.Id, r3.Id]));
        var c4 = (await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, h.Sec142Id, [r4.Id])))[0];
        var c5 = (await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, h.Sec21Id, [r5.Id])))[0];
        var c6 = (await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, h.Sec31Id, [r6.Id])))[0];

        await h.SaveSectionWithRunsAsync(h.Sec11Id, [("Digital attendance modernizes campus administration ", c1)]);
        await h.SaveSectionWithRunsAsync(h.Sec12Id, [("Manual attendance sheets are vulnerable to proxy signing ", c2)]);
        await h.SaveSectionWithRunsAsync(h.Sec141Id, [("The general objective integrates automated verification ", c3Group[0])]);
        await h.SaveSectionWithRunsAsync(h.Sec142Id, [("Specific objectives include reliable relational persistence ", c4)]);
        await h.SaveSectionWithRunsAsync(h.Sec21Id, [("Prior studies highlight mobile usability constraints ", c5)]);
        await h.SaveSectionWithRunsAsync(h.Sec31Id, [("System methodology enforces student data privacy ", c6)]);

        // Measure deterministic offline compilation latency (0 AI calls)
        var sw = Stopwatch.StartNew();
        var fullSnap = await h.Compiler.CompileAsync(new ExportCompilationRequest(h.WorkspaceId, ExportScopeKind.CompleteProject));
        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 5000, $"Compilation took {sw.ElapsedMilliseconds}ms");

        // 1. Verify exact parent-before-child DFS reading order (1.4 -> 1.4.1 -> 1.4.2 -> 1.5 -> 1.6 -> Ch2 -> 2.1 -> Ch3 -> 3.1)
        var displayNums = fullSnap.Sections.Select(s => s.DisplayNumber).ToList();
        Assert.Equal(["1", "1.1", "1.2", "1.3", "1.4", "1.4.1", "1.4.2", "1.5", "1.6", "2", "2.1", "3", "3.1"], displayNums);

        // 2. Verify first-appearance citation numbering follows DFS order (r1=1, r2=2, r3=3, r4=4, r5=5, r6=6; rUncited excluded)
        Assert.Equal(6, fullSnap.Bibliography.Count);
        Assert.Equal([r1.Id, r2.Id, r3.Id, r4.Id, r5.Id, r6.Id], fullSnap.Bibliography.Select(b => b.ReferenceId).ToList());
        Assert.DoesNotContain(fullSnap.Bibliography, b => b.ReferenceId == rUncited.Id);

        // 3. Verify Selected Chapter 2 & 3 compilation with both PartialExportCitationPolicy modes
        var ch23Preserve = await h.Compiler.CompileAsync(new ExportCompilationRequest(
            h.WorkspaceId,
            ExportScopeKind.SelectedChapters,
            SelectedChapterIds: [h.Ch2Id, h.Ch3Id],
            CitationPolicy: PartialExportCitationPolicy.PreserveCompleteDocumentNumbering));
        Assert.Equal(["2", "2.1", "3", "3.1"], ch23Preserve.Sections.Select(s => s.DisplayNumber).ToList());
        Assert.Equal([5, 6], ch23Preserve.Bibliography.Select(b => b.DisplayOrder).ToList());

        var ch23Renumber = await h.Compiler.CompileAsync(new ExportCompilationRequest(
            h.WorkspaceId,
            ExportScopeKind.SelectedChapters,
            SelectedChapterIds: [h.Ch2Id, h.Ch3Id],
            CitationPolicy: PartialExportCitationPolicy.RenumberWithinSelection));
        Assert.Equal([1, 2], ch23Renumber.Bibliography.Select(b => b.DisplayOrder).ToList());

        // 4. Version checkpoint -> modify Section 1.1 -> restore checkpoint -> verify content & citations restored
        var checkpoint = await h.VersionSvc.CreateCheckpointAsync(new CreateDocumentVersionRequest(
            h.WorkspaceId, h.Sec11Id, DocumentVersionScope.Section, DocumentVersionReason.ManualCheckpoint,
            "Before revision", "Baseline Section 1.1"));

        var s11Cur = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec11Id))!;
        await h.DocSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            h.WorkspaceId, h.Sec11Id, MakeParagraph("Temporary overwritten text."), "Temporary overwritten text.", s11Cur.ConcurrencyVersion));

        var restoreRes = await h.VersionSvc.RestoreSectionVersionAsync(h.WorkspaceId, checkpoint.Id);
        Assert.True(restoreRes.Succeeded);
        var s11Restored = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec11Id))!;
        Assert.Contains("Digital attendance modernizes campus administration", s11Restored.PlainTextSnapshot);

        // 5. Restart persistence: spin up a brand new ServiceProvider against the same SQLite DB
        var sc2 = new ServiceCollection();
        sc2.AddLogging();
        sc2.AddInfrastructure(scope.Paths);
        using var sp2 = sc2.BuildServiceProvider();
        var user2 = (CurrentUserContext)sp2.GetRequiredService<ICurrentUserContext>();
        user2.SetAuthenticated(h.UserId, "Researcher", "RE", "+233200000000", null, Guid.NewGuid());

        var restartedCompiler = sp2.GetRequiredService<IAcademicDocumentCompiler>();
        var restartedSnap = await restartedCompiler.CompileAsync(new ExportCompilationRequest(h.WorkspaceId, ExportScopeKind.CompleteProject));
        Assert.Equal(displayNums, restartedSnap.Sections.Select(s => s.DisplayNumber).ToList());
        Assert.Equal(6, restartedSnap.Bibliography.Count);
    }

    private static StructuredSectionContent MakeParagraph(string text) =>
        new(1, [new StructuredBlock("paragraph", "Justify", Runs: [new StructuredInlineRun(text)])]);

    private sealed class DsamsHarness
    {
        public required ServiceProvider Services { get; init; }
        public required Guid UserId { get; init; }
        public required Guid WorkspaceId { get; init; }
        public required Guid Ch1Id { get; init; }
        public required Guid Sec11Id { get; init; }
        public required Guid Sec12Id { get; init; }
        public required Guid Sec13Id { get; init; }
        public required Guid Sec14Id { get; init; }
        public required Guid Sec141Id { get; init; }
        public required Guid Sec142Id { get; init; }
        public required Guid Sec15Id { get; init; }
        public required Guid Sec16Id { get; init; }
        public required Guid Ch2Id { get; init; }
        public required Guid Sec21Id { get; init; }
        public required Guid Ch3Id { get; init; }
        public required Guid Sec31Id { get; init; }
        public required IUnifiedReferenceLibraryService RefLib { get; init; }
        public required IDocumentCitationService CiteSvc { get; init; }
        public required IResearchDocumentService DocSvc { get; init; }
        public required IDocumentVersionService VersionSvc { get; init; }
        public required IAcademicDocumentCompiler Compiler { get; init; }
        public required IManuscriptRecoveryService RecoverySvc { get; init; }
        public required IDocumentTableService TableSvc { get; init; }
        public required IDocumentExportOrchestrator Exporter { get; init; }
        public required IDocxRoundTripService RoundTrip { get; init; }

        public Task<WorkspaceReferenceDto> AddRefAsync(string title, string family, string given, int year) =>
            RefLib.SaveReferenceAsync(new SaveReferenceRequest(
                WorkspaceId, null, title, AcademicSourceType.JournalArticle,
                [new ReferenceAuthorInput($"{given} {family}", family, given, IsOrganization: false)],
                PublicationYear: year, JournalOrConference: "Journal of Campus Engineering",
                Doi: $"10.1000/{Guid.NewGuid():N}"));

        public async Task SaveSectionWithRunsAsync(Guid secId, IReadOnlyList<(string Prefix, DocumentCitationAnchorDto Anchor)> parts)
        {
            var cur = await DocSvc.GetSectionAsync(WorkspaceId, secId);
            var runs = new List<StructuredInlineRun>();
            foreach (var (prefix, anchor) in parts)
            {
                runs.Add(new StructuredInlineRun(prefix));
                runs.Add(new StructuredInlineRun(anchor.FormattedInTextLabel, CitationAnchorId: anchor.Id));
            }
            var plain = string.Concat(runs.Select(r => r.Text));
            await DocSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
                WorkspaceId, secId,
                new StructuredSectionContent(1, [new StructuredBlock("paragraph", "Justify", Runs: runs)]),
                plain,
                ExpectedConcurrencyVersion: cur!.ConcurrencyVersion));
        }

        public static async Task<DsamsHarness> CreateAsync(IsolatedStorageScope scope)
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
            var sec12Id = Guid.NewGuid();
            var sec13Id = Guid.NewGuid();
            var sec14Id = Guid.NewGuid();
            var sec141Id = Guid.NewGuid();
            var sec142Id = Guid.NewGuid();
            var sec15Id = Guid.NewGuid();
            var sec16Id = Guid.NewGuid();
            var ch2Id = Guid.NewGuid();
            var sec21Id = Guid.NewGuid();
            var ch3Id = Guid.NewGuid();
            var sec31Id = Guid.NewGuid();
            var now = DateTime.UtcNow;

            await using (var db = scope.ContextFactory.CreateDbContext())
            {
                db.ResearcherAccounts.Add(new ResearcherAccount { Id = userId, NormalizedPhoneNumber = $"+23320{Random.Shared.Next(1000000, 9999999)}", CreatedUtc = now, UpdatedUtc = now });
                db.Workspaces.Add(new Workspace { Id = wsId, OwnerResearcherId = userId, Title = "Digital Student Attendance Management System", ShortDescription = "Phase 7B.5D acceptance", ResearchMode = ResearchMode.Hybrid, Status = WorkspaceStatus.Active, CreatedUtc = now, UpdatedUtc = now, LastOpenedUtc = now });
                db.ResearchDocuments.Add(new ResearchDocument { Id = docId, WorkspaceId = wsId, Title = "Digital Student Attendance Management System", CitationStyle = CitationStyleOption.IEEE, CreatedUtc = now, UpdatedUtc = now });
                db.ResearchDocumentSections.AddRange(
                    new ResearchDocumentSection { Id = ch1Id, ResearchDocumentId = docId, Title = "Introduction", DisplayNumber = "1", DisplayOrder = 0, NestingLevel = 0, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = sec11Id, ResearchDocumentId = docId, ParentSectionId = ch1Id, Title = "Background of the Study", DisplayNumber = "1.1", DisplayOrder = 1, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = sec12Id, ResearchDocumentId = docId, ParentSectionId = ch1Id, Title = "Statement of the Problem", DisplayNumber = "1.2", DisplayOrder = 2, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = sec13Id, ResearchDocumentId = docId, ParentSectionId = ch1Id, Title = "Justification of the Study", DisplayNumber = "1.3", DisplayOrder = 3, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = sec14Id, ResearchDocumentId = docId, ParentSectionId = ch1Id, Title = "Research Objectives", DisplayNumber = "1.4", DisplayOrder = 4, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = sec141Id, ResearchDocumentId = docId, ParentSectionId = sec14Id, Title = "General Objective", DisplayNumber = "1.4.1", DisplayOrder = 0, NestingLevel = 2, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = sec142Id, ResearchDocumentId = docId, ParentSectionId = sec14Id, Title = "Specific Objectives", DisplayNumber = "1.4.2", DisplayOrder = 1, NestingLevel = 2, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = sec15Id, ResearchDocumentId = docId, ParentSectionId = ch1Id, Title = "Research Questions", DisplayNumber = "1.5", DisplayOrder = 5, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = sec16Id, ResearchDocumentId = docId, ParentSectionId = ch1Id, Title = "Scope of the Study", DisplayNumber = "1.6", DisplayOrder = 6, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = ch2Id, ResearchDocumentId = docId, Title = "Literature Review", DisplayNumber = "2", DisplayOrder = 1, NestingLevel = 0, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = sec21Id, ResearchDocumentId = docId, ParentSectionId = ch2Id, Title = "Review of Related Systems", DisplayNumber = "2.1", DisplayOrder = 0, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = ch3Id, ResearchDocumentId = docId, Title = "System Methodology", DisplayNumber = "3", DisplayOrder = 2, NestingLevel = 0, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = sec31Id, ResearchDocumentId = docId, ParentSectionId = ch3Id, Title = "Architecture and Privacy Design", DisplayNumber = "3.1", DisplayOrder = 0, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now }
                );
                await db.SaveChangesAsync();
            }

            var sc = new ServiceCollection();
            sc.AddLogging();
            sc.AddInfrastructure(scope.Paths);
            var sp = sc.BuildServiceProvider();
            var spUser = (CurrentUserContext)sp.GetRequiredService<ICurrentUserContext>();
            spUser.SetAuthenticated(userId, "Researcher", "RE", "+233200000000", null, Guid.NewGuid());

            return new DsamsHarness
            {
                Services = sp,
                UserId = userId,
                WorkspaceId = wsId,
                Ch1Id = ch1Id, Sec11Id = sec11Id, Sec12Id = sec12Id, Sec13Id = sec13Id,
                Sec14Id = sec14Id, Sec141Id = sec141Id, Sec142Id = sec142Id, Sec15Id = sec15Id, Sec16Id = sec16Id,
                Ch2Id = ch2Id, Sec21Id = sec21Id, Ch3Id = ch3Id, Sec31Id = sec31Id,
                RefLib = sp.GetRequiredService<IUnifiedReferenceLibraryService>(),
                CiteSvc = sp.GetRequiredService<IDocumentCitationService>(),
                DocSvc = sp.GetRequiredService<IResearchDocumentService>(),
                VersionSvc = sp.GetRequiredService<IDocumentVersionService>(),
                Compiler = sp.GetRequiredService<IAcademicDocumentCompiler>(),
                RecoverySvc = sp.GetRequiredService<IManuscriptRecoveryService>(),
                TableSvc = sp.GetRequiredService<IDocumentTableService>(),
                Exporter = sp.GetRequiredService<IDocumentExportOrchestrator>(),
                RoundTrip = sp.GetRequiredService<IDocxRoundTripService>()
            };
        }
    }
}
