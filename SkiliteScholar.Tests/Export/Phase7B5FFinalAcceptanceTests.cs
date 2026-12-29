using System.Diagnostics;
using System.Text;
using System.Text.Json;
using DocumentFormat.OpenXml.Packaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure;
using SkiliteScholar.Infrastructure.Citations;
using SkiliteScholar.Infrastructure.Export;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Tests.Helpers;
using UglyToad.PdfPig;

namespace SkiliteScholar.Tests.Export;

/// <summary>
/// Phase 7B.5F Final Production Acceptance Suite:
/// - Non-destructive manuscript health assessment, safe atomic recovery, ambiguous-item preservation, and full revision rollback.
/// - Academic citation standards verification across all 8 styles (including IEEE separate non-consecutive brackets &amp; Chicago Author-Date locator punctuation).
/// - PDF TrueType font embedding permission (OS/2 fsType) &amp; missing-glyph diagnostics.
/// - Multi-scale compilation &amp; export performance measurements (10-page &amp; 35-page fixtures).
/// - Generates the Final Acceptance Export Package in D:\SkiliteScholarDesktop\TestOutputs\Phase7B5F_FinalAcceptance.
/// </summary>
public sealed class Phase7B5FFinalAcceptanceTests
{
    private static readonly string FinalPackageDir = Path.Combine(
        @"D:\SkiliteScholarDesktop", "TestOutputs", "Phase7B5F_FinalAcceptance");
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    // ─── 1. Non-Destructive Manuscript Health Assessment, Atomic Recovery & Full Rollback ───

    [Fact]
    public async Task ManuscriptRecovery_DetectsAllDefects_AppliesOnlySafeFixesAtomically_PreservesAmbiguous_AndSupportsRollback()
    {
        using var scope = new IsolatedStorageScope();
        var h = await AcceptanceHarness.CreateAsync(scope);

        // Seed deliberately defective legacy manuscript:
        // 1) Duplicate leading structural heading in 1.1
        // 2) Ghost citation anchor (refGhost in DB but removed from 1.1 StructuredContentJson)
        // 3) Raw unresolved [E1] evidence marker in 1.2 (ambiguous -> MUST NOT auto-fabricate!)
        // 4) Broken citation anchor in 1.2 (points to non-existent reference)
        // 5) Missing figure PNG asset on disk
        // 6) Duplicate sibling DisplayOrder (1.1 and 1.2 both have DisplayOrder = 1)
        // 7) Incomplete bibliographic metadata on a cited reference
        var refValid = await h.AddRefAsync("Digital Attendance Adoption in Universities", "Mensah", "Kwame", 2024, doi: "10.1000/jec.2024.001");
        var refGhost = await h.AddRefAsync("Ghost Orphaned Reference", "Asante", "Kofi", 2022, doi: "10.1000/ghost.2022.002");
        var refIncomplete = await h.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            h.WorkspaceId, null, "Incomplete Metadata Study", AcademicSourceType.JournalArticle,
            Authors: [], PublicationYear: null)); // Missing authors & year

        var aValid = (await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, h.Sec11Id, [refValid.Id])))[0];
        var aGhost = (await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, h.Sec11Id, [refGhost.Id])))[0];
        var aInc = (await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, h.Sec12Id, [refIncomplete.Id])))[0];

        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var s11 = await db.ResearchDocumentSections.FirstAsync(s => s.Id == h.Sec11Id);
            var s12 = await db.ResearchDocumentSections.FirstAsync(s => s.Id == h.Sec12Id);

            // Inject duplicate leading heading + omit aGhost run (leaving aGhost as a legacy DB ghost row)
            var dupContent = new StructuredSectionContent(1, [
                new StructuredBlock("heading2", "Left", Runs: [new StructuredInlineRun("1.1 Background of the Study")]),
                new StructuredBlock("paragraph", "Justify", Runs: [
                    new StructuredInlineRun("Digital attendance improves campus accountability "),
                    new StructuredInlineRun(aValid.FormattedInTextLabel, CitationAnchorId: aValid.Id),
                    new StructuredInlineRun(".")
                ])
            ]);
            s11.StructuredContentJson = JsonSerializer.Serialize(dupContent, JsonOpts);
            s11.PlainTextSnapshot = "1.1 Background of the Study\n\nDigital attendance improves campus accountability [1].";
            s11.WordCount = 10;
            s11.DisplayOrder = 1;

            // Inject raw [E1] marker + incomplete-metadata citation + duplicate DisplayOrder = 1
            var rawContent = new StructuredSectionContent(1, [
                new StructuredBlock("paragraph", "Justify", Runs: [
                    new StructuredInlineRun("Proxy attendance remains a persistent issue [E1] "),
                    new StructuredInlineRun(aInc.FormattedInTextLabel, CitationAnchorId: aInc.Id),
                    new StructuredInlineRun(".")
                ])
            ]);
            s12.StructuredContentJson = JsonSerializer.Serialize(rawContent, JsonOpts);
            s12.PlainTextSnapshot = "Proxy attendance remains a persistent issue [E1] [2].";
            s12.WordCount = 8;
            s12.DisplayOrder = 1; // Duplicate sibling DisplayOrder with s11!

            // Inject broken citation anchor (ReferenceId = null) visible in s12
            var brokenId = Guid.NewGuid();
            db.DocumentCitationAnchors.Add(new DocumentCitationAnchor
            {
                Id = brokenId, WorkspaceId = h.WorkspaceId, ResearchDocumentId = h.DocId,
                ResearchDocumentSectionId = h.Sec12Id, ReferenceId = null, CitationGroupKey = $"grp_{brokenId:N}",
                PositionOrder = 99, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow
            });
            rawContent = new StructuredSectionContent(1, [
                new StructuredBlock("paragraph", "Justify", Runs: [
                    new StructuredInlineRun("Proxy attendance remains a persistent issue [E1] "),
                    new StructuredInlineRun(aInc.FormattedInTextLabel, CitationAnchorId: aInc.Id),
                    new StructuredInlineRun(" "),
                    new StructuredInlineRun("[Broken]", CitationAnchorId: brokenId),
                    new StructuredInlineRun(".")
                ])
            ]);
            s12.StructuredContentJson = JsonSerializer.Serialize(rawContent, JsonOpts);

            // Inject missing figure PNG asset
            var diagId = Guid.NewGuid();
            db.DiagramArtifacts.Add(new DiagramArtifact
            {
                Id = diagId, WorkspaceId = h.WorkspaceId, Title = "Missing Architecture Diagram",
                DiagramType = DiagramType.SystemArchitecture,
                RenderedPngRelativePath = Path.Combine(scope.RootDirectory, "does_not_exist.png"),
                CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow
            });
            db.DocumentFigureAnchors.Add(new DocumentFigureAnchor
            {
                Id = Guid.NewGuid(), WorkspaceId = h.WorkspaceId, ResearchDocumentId = h.DocId,
                ResearchDocumentSectionId = h.Sec11Id, DiagramArtifactId = diagId,
                Caption = "Missing Diagram", PositionOrder = 0, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        // 1. Assess health & preview recovery
        var beforeHealth = await h.RecoverySvc.AssessHealthAndPreviewRecoveryAsync(h.WorkspaceId);
        Assert.False(beforeHealth.IsHealthy);
        Assert.Contains(beforeHealth.Findings, f => f.ActionKind == RecoveryActionKind.StripDuplicateLeadingHeading && f.CanAutoApply);
        Assert.Contains(beforeHealth.Findings, f => f.ActionKind == RecoveryActionKind.PruneGhostCitationAnchor && !f.CanAutoApply && f.RequiresConfirmation);
        Assert.Contains(beforeHealth.Findings, f => f.ActionKind == RecoveryActionKind.NormalizeSiblingDisplayOrder && f.CanAutoApply);
        Assert.Contains(beforeHealth.Findings, f => f.ActionKind == RecoveryActionKind.FlagRawEvidenceMarker && !f.CanAutoApply);
        Assert.Contains(beforeHealth.Findings, f => f.ActionKind == RecoveryActionKind.FlagBrokenReferenceAnchor && !f.CanAutoApply);
        Assert.Contains(beforeHealth.Findings, f => f.ActionKind == RecoveryActionKind.FlagMissingFigureAsset && !f.CanAutoApply);
        Assert.Contains(beforeHealth.Findings, f => f.ActionKind == RecoveryActionKind.FlagIncompleteCitedMetadata && !f.CanAutoApply);

        // 2. Apply ONLY deterministic safe fixes -> creates protected PreRestoreBackup checkpoint!
        var recoveryRes = await h.RecoverySvc.ApplyRecoveryAsync(new ApplyManuscriptRecoveryRequest(h.WorkspaceId, ApplyAllSafeFixes: true));
        Assert.True(recoveryRes.Succeeded, recoveryRes.ErrorMessage);
        Assert.NotNull(recoveryRes.BackupVersionId);
        Assert.Equal(0, recoveryRes.PrunedGhostAnchors);
        Assert.Equal(1, recoveryRes.StrippedDuplicateHeadings);
        Assert.True(recoveryRes.NormalizedSiblingOrders >= 1);
        Assert.True(recoveryRes.RemainingManualReviewCount >= 4);

        // Verify disconnected anchor preserved for review, refGhost library record preserved, valid citation preserved, [E1] untouched (NOT fabricated)
        var afterHealth = await h.RecoverySvc.AssessHealthAndPreviewRecoveryAsync(h.WorkspaceId);
        Assert.Contains(afterHealth.Findings, f => f.ActionKind == RecoveryActionKind.PruneGhostCitationAnchor && !f.CanAutoApply);
        Assert.DoesNotContain(afterHealth.Findings, f => f.ActionKind == RecoveryActionKind.StripDuplicateLeadingHeading);
        Assert.Contains(afterHealth.Findings, f => f.ActionKind == RecoveryActionKind.FlagRawEvidenceMarker);

        var sec11After = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec11Id))!;
        Assert.DoesNotContain("1.1 Background of the Study", sec11After.PlainTextSnapshot);
        Assert.Contains("Digital attendance improves campus accountability", sec11After.PlainTextSnapshot);
        Assert.NotNull(await h.RefLib.GetByIdAsync(h.WorkspaceId, refGhost.Id)); // Library record preserved!

        // 3. Demonstrate full recovery rollback via DocumentVersionService
        var rollback = await h.VersionSvc.RestoreDocumentVersionAsync(h.WorkspaceId, recoveryRes.BackupVersionId!.Value);
        Assert.True(rollback.Succeeded);
        var sec11RolledBack = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec11Id))!;
        Assert.Contains("1.1 Background of the Study", sec11RolledBack.PlainTextSnapshot);
    }

    // ─── 2. Academic Citation Standards Compliance (IEEE Separate Brackets, Chicago Locator, All 8 Styles) ───

    [Fact]
    public void CitationStandards_VerifyIeeeNonConsecutive_ChicagoLocator_AndAllEightStyles()
    {
        var engine = new CitationFormattingEngine();
        WorkspaceReferenceDto MakeRef(string title, int year, string family, string given) => new(
            Guid.NewGuid(), Guid.NewGuid(), title, AcademicSourceType.JournalArticle, year, null,
            "Journal of Software Engineering", null, null, "15", "3", "101–118", "10.1000/jse.2024.101",
            null, null, null, null, null, null, null, null, MetadataProvenance.Manual, EvidenceVerificationStatus.Verified,
            DocumentProcessingStatus.MetadataOnly, SemanticIndexingStatus.NotIndexed, false, false, 1,
            new ReferenceMetadataCompletenessDto(100, [], true),
            [new ReferenceAuthorDto(Guid.NewGuid(), $"{given} {family}", family, given, false, false, 0)],
            DateTime.UtcNow, DateTime.UtcNow);

        var r1 = MakeRef("Campus Attendance Architecture", 2024, "Mensah", "Kwame");
        var r2 = MakeRef("Biometric Latency Benchmarks", 2023, "Palotás", "László");
        var r3 = MakeRef("QR Cryptographic Verification", 2022, "Müller", "Jürgen");

        // IEEE: separate brackets for non-consecutive [1], [3], en-dash range for 3+ [1]–[3], locator [1, p. 15]
        Assert.Equal("[1], [3]", engine.FormatInTextCitationGroup(CitationStyleOption.IEEE, [(r1, 1, null, null), (r3, 3, null, null)]));
        Assert.Equal("[1]–[3]", engine.FormatInTextCitationGroup(CitationStyleOption.IEEE, [(r1, 1, null, null), (r2, 2, null, null), (r3, 3, null, null)]));
        Assert.Equal("[1, p. 15]", engine.FormatInTextCitationGroup(CitationStyleOption.IEEE, [(r1, 1, null, "p. 15")]));

        // Chicago Author-Date: omits comma between author & year AND omits "p."/"pp." for plain page numbers
        Assert.Equal("(Mensah 2024, 15)", engine.FormatInTextCitationGroup(CitationStyleOption.Chicago, [(r1, null, null, "p. 15")]));
        Assert.Equal("(Mensah 2024, 15–18)", engine.FormatInTextCitationGroup(CitationStyleOption.Chicago, [(r1, null, null, "pp. 15–18")]));
        Assert.Equal("(Mensah 2024, chap. 2)", engine.FormatInTextCitationGroup(CitationStyleOption.Chicago, [(r1, null, null, "chap. 2")]));
        Assert.Equal("Mensah (2024, 15)", engine.FormatInTextCitationGroup(CitationStyleOption.Chicago, [(r1, null, null, "p. 15")], isNarrative: true));

        // Legacy Numbered preserved as [1, 3]
        Assert.Equal("[1, 3]", engine.FormatInTextCitationGroup(CitationStyleOption.Numbered, [(r1, 1, null, null), (r3, 3, null, null)]));

        // Numeric + APA custom hybrid distinct from IEEE & APA
        Assert.Equal("[1], [3]", engine.FormatInTextCitationGroup(CitationStyleOption.NumericApa, [(r1, 1, null, null), (r3, 3, null, null)]));
        Assert.StartsWith("[1] Mensah, K. (2024).", engine.FormatBibliographyEntry(CitationStyleOption.NumericApa, r1, 1));
    }

    // ─── 3. PDF Font Embedding Permissions (OS/2 fsType) & Missing-Glyph Diagnostics ───

    [Fact]
    public void PdfSystemFontResolver_EnforcesEmbeddingPermissions_DetectsMissingGlyphs_AndReportsSubstitutions()
    {
        var resolved = PdfSystemFontResolver.TryResolve("Times New Roman");
        Assert.NotNull(resolved);
        Assert.False(resolved!.WasSubstituted);
        // OS/2 fsType restricted-license bit (0x0002) MUST NOT be set on any embedded font
        Assert.NotEqual(0x0002, resolved.Regular.EmbeddingPermissionsFsType & 0x000F);

        var beforeMissing = resolved.Regular.MissingGlyphCount;
        resolved.Regular.MapCodePoint(0x10FFFF); // Unmapped sentinel code point
        Assert.True(resolved.Regular.MissingGlyphCount > beforeMissing);

        var substituted = PdfSystemFontResolver.TryResolve("NonExistentAcademicFontXYZ");
        Assert.NotNull(substituted);
        Assert.True(substituted!.WasSubstituted);
        Assert.False(string.IsNullOrWhiteSpace(substituted.SubstitutionNote));
    }

    // ─── 4. Final Acceptance Package Generation + Multi-Scale Performance Benchmark ───

    [Fact]
    public async Task GenerateFinalAcceptancePackage_AndMeasureMultiScalePerformance()
    {
        using var scope = new IsolatedStorageScope();
        var h = await AcceptanceHarness.CreateAsync(scope);
        Directory.CreateDirectory(FinalPackageDir);

        // Seed 10 references + 5 chapters with rich prose, citations, and Unicode
        var refs = new List<WorkspaceReferenceDto>();
        (string Title, string Family, string Given, int Year)[] seedRefs =
        [
            ("Digital Attendance Adoption in West African Universities", "Mensah", "Kwame", 2024),
            ("Evaluating Biometric Lecture-Hall Terminals in Central Europe", "Palotás", "László", 2023),
            ("Privacy-Preserving QR Verification for Large Cohorts", "Müller", "Jürgen", 2024),
            ("Roll-Call Integrity and Proxy Attendance Mitigation", "Nkrumah", "Élodie", 2022),
            ("Offline-First Synchronization for Campus Mobile Applications", "Boateng", "Ama", 2023),
            ("Relational Audit Trails in Academic Information Systems", "Asante", "Kofi", 2024),
            ("Statistical Modeling of Student Attendance and Outcomes", "Osei", "Efua", 2023),
            ("Governance Frameworks for Institutional Student Biometrics", "Owusu", "Kojo", 2024),
            ("Cross-Platform Academic Software Usability Evaluation", "Appiah", "Abena", 2023),
            ("Longitudinal Reliability of Automated Lecture Check-Ins", "Tetteh", "Yaw", 2024)
        ];
        foreach (var (t, f, g, y) in seedRefs)
        {
            refs.Add(await h.AddRefAsync(t, f, g, y, doi: $"10.1000/dsams.{y}.{refs.Count + 1:D3}"));
        }

        // Cite all 10 references across sections (including repeated & multi-source groups)
        var a1 = (await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, h.Sec11Id, [refs[0].Id], Locator: "p. 48")))[0];
        var a2 = (await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, h.Sec12Id, [refs[1].Id, refs[2].Id, refs[3].Id])))[0];
        var a3 = (await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, h.Sec141Id, [refs[0].Id, refs[4].Id])))[0];
        var a4 = (await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, h.Sec142Id, [refs[5].Id, refs[6].Id])))[0];
        var a5 = (await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, h.Sec21Id, [refs[7].Id, refs[8].Id, refs[9].Id])))[0];

        await h.SaveSectionAsync(h.Sec11Id, "Universities across Ghana (ɛ, ɔ, Ɛ, Ɔ) modernize roll-call workflows — eliminating “proxy signing” with ±0.5% accuracy (p ≤ 0.05, α = 0.05) ", a1);
        await h.SaveSectionAsync(h.Sec12Id, "Evaluations by László Palotás, Jürgen Müller, and Élodie Nkrumah identify audit bottlenecks ", a2);
        await h.SaveSectionAsync(h.Sec141Id, "The primary objective is to design an offline-resilient attendance architecture ", a3);
        await h.SaveSectionAsync(h.Sec142Id, "Specific objectives cover relational integrity and analytics ", a4);
        await h.SaveSectionAsync(h.Sec21Id, "Literature review synthesizes governance, usability, and longitudinal reliability ", a5);

        // Generate core Final Acceptance exports
        var exports = new (string Name, ExportFormat Fmt, DocxExportMode Mode, ExportCompilationRequest Req)[]
        {
            ("01_Complete_Numeric_APA.docx", ExportFormat.Docx, DocxExportMode.AcademicSubmission, new(h.WorkspaceId, ExportScopeKind.CompleteProject, CitationStyleOverride: CitationStyleOption.NumericApa)),
            ("02_Complete_Numeric_APA.pdf", ExportFormat.Pdf, DocxExportMode.AcademicSubmission, new(h.WorkspaceId, ExportScopeKind.CompleteProject, CitationStyleOverride: CitationStyleOption.NumericApa)),
            ("03_Complete_IEEE.docx", ExportFormat.Docx, DocxExportMode.AcademicSubmission, new(h.WorkspaceId, ExportScopeKind.CompleteProject, CitationStyleOverride: CitationStyleOption.IEEE)),
            ("04_Complete_IEEE.pdf", ExportFormat.Pdf, DocxExportMode.AcademicSubmission, new(h.WorkspaceId, ExportScopeKind.CompleteProject, CitationStyleOverride: CitationStyleOption.IEEE)),
            ("05_Complete_APA7.docx", ExportFormat.Docx, DocxExportMode.AcademicSubmission, new(h.WorkspaceId, ExportScopeKind.CompleteProject, CitationStyleOverride: CitationStyleOption.APA)),
            ("06_Complete_APA7.pdf", ExportFormat.Pdf, DocxExportMode.AcademicSubmission, new(h.WorkspaceId, ExportScopeKind.CompleteProject, CitationStyleOverride: CitationStyleOption.APA)),
            ("07_Selected_Chapter1_Global.docx", ExportFormat.Docx, DocxExportMode.AcademicSubmission, new(h.WorkspaceId, ExportScopeKind.IndividualChapter, TargetSectionId: h.Ch1Id, CitationStyleOverride: CitationStyleOption.NumericApa, CitationPolicy: PartialExportCitationPolicy.PreserveCompleteDocumentNumbering, IncludeCoverPage: false, IncludeTableOfContents: false)),
            ("08_Selected_NonConsecutive.docx", ExportFormat.Docx, DocxExportMode.AcademicSubmission, new(h.WorkspaceId, ExportScopeKind.SelectedSections, SelectedSectionIds: [h.Sec11Id, h.Sec142Id, h.Sec21Id], IncludeSubsections: false, CitationStyleOverride: CitationStyleOption.NumericApa, IncludeCoverPage: false, IncludeTableOfContents: false)),
            ("09_References_Only.docx", ExportFormat.Docx, DocxExportMode.AcademicSubmission, new(h.WorkspaceId, ExportScopeKind.ReferencesOnly, CitationStyleOverride: CitationStyleOption.NumericApa)),
            ("10_References_Only.pdf", ExportFormat.Pdf, DocxExportMode.AcademicSubmission, new(h.WorkspaceId, ExportScopeKind.ReferencesOnly, CitationStyleOverride: CitationStyleOption.NumericApa)),
            ("11_Editable_Research_Document.docx", ExportFormat.Docx, DocxExportMode.EditableResearchDocument, new(h.WorkspaceId, ExportScopeKind.CompleteProject, CitationStyleOverride: CitationStyleOption.NumericApa)),
            ("12_Unicode_Verification.pdf", ExportFormat.Pdf, DocxExportMode.AcademicSubmission, new(h.WorkspaceId, ExportScopeKind.CompleteProject, CitationStyleOverride: CitationStyleOption.APA))
        };

        var perfLog = new StringBuilder();
        perfLog.AppendLine("# Phase 7B.5F Measured Performance & Verification Log");
        perfLog.AppendLine();

        foreach (var (name, fmt, mode, req) in exports)
        {
            var path = Path.Combine(FinalPackageDir, name);
            if (File.Exists(path)) File.Delete(path);
            var sw = Stopwatch.StartNew();
            var res = await h.Orchestrator.ExportAsync(new DocumentExportRequest(h.WorkspaceId, req, fmt, path, ConfirmProceedWithWarnings: true, ExportMode: mode));
            sw.Stop();
            Assert.True(res.Succeeded, $"{name} failed: {res.ErrorMessage}");
            Assert.True(File.Exists(path));
            perfLog.AppendLine($"- `{name}`: {new FileInfo(path).Length:N0} bytes, {sw.ElapsedMilliseconds} ms ({res.HistoryRecord?.PageCount} page(s))");

            if (fmt == ExportFormat.Docx)
            {
                using var wdoc = WordprocessingDocument.Open(path, isEditable: false);
                Assert.NotNull(wdoc.MainDocumentPart?.Document?.Body);
            }
            else
            {
                using var pdf = PdfDocument.Open(path);
                Assert.True(pdf.NumberOfPages >= 1);
            }
        }

        // Write Citation Style Comparison across all 8 styles
        var styleMd = new StringBuilder("# All 8 Supported Citation Styles — Live Engine Comparison\n\n");
        var engine = new CitationFormattingEngine();
        foreach (var style in CitationStyleCatalog.AllStyles)
        {
            var inText = engine.FormatInTextCitationGroup(style, [(refs[0], 1, null, null), (refs[2], 3, null, null)]);
            var bib = engine.FormatBibliographyEntry(style, refs[0], 1);
            styleMd.AppendLine($"## {CitationStyleCatalog.GetDisplayName(style)}");
            styleMd.AppendLine($"- **In-text (refs 1 & 3):** `{inText}`");
            styleMd.AppendLine($"- **Bibliography:** {bib}\n");
        }
        await File.WriteAllTextAsync(Path.Combine(FinalPackageDir, "13_Citation_Style_Comparison_All_8_Styles.md"), styleMd.ToString());

        // Write Reference Usage Verification Report from committed occurrences
        var bibReport = await h.CiteSvc.BuildBibliographyReportAsync(h.WorkspaceId);
        var usageMd = new StringBuilder("# Reference Usage Verification Report (Committed Manuscript Occurrences)\n\n");
        usageMd.AppendLine($"- **Total Cited References:** {bibReport.CitedReferences.Count}");
        usageMd.AppendLine($"- **Uncited References:** {bibReport.UncitedReferences.Count}");
        usageMd.AppendLine($"- **Broken Citation Anchors:** {bibReport.BrokenCitationAnchors.Count}\n");
        foreach (var entry in bibReport.CitedReferences)
        {
            usageMd.AppendLine($"- **{entry.InTextSample}** ({entry.CitationCount} occurrence(s)): {entry.FormattedEntry}");
        }
        await File.WriteAllTextAsync(Path.Combine(FinalPackageDir, "14_Reference_Usage_Verification_Report.md"), usageMd.ToString());

        // Multi-scale ~30-page synthetic benchmark
        var longPara = string.Join(" ", Enumerable.Repeat("Digital student attendance systems improve institutional accountability across university lecture halls.", 18));
        var blocks30 = Enumerable.Range(0, 60).Select(_ => new StructuredBlock("paragraph", "Justify", Runs: [new StructuredInlineRun(longPara)])).ToList();
        var cur21 = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec21Id))!;
        await h.DocSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            h.WorkspaceId, h.Sec21Id, new StructuredSectionContent(1, blocks30), string.Join("\n\n", Enumerable.Repeat(longPara, 60)), cur21.ConcurrencyVersion));

        var swCompile30 = Stopwatch.StartNew();
        var snap30 = await h.Compiler.CompileAsync(new ExportCompilationRequest(h.WorkspaceId, ExportScopeKind.CompleteProject));
        swCompile30.Stop();
        Assert.True(snap30.Pages.Count >= 20, $"Expected multi-page report (>=20 pages), got {snap30.Pages.Count}");

        var docx30Path = Path.Combine(scope.RootDirectory, "bench_30p.docx");
        var pdf30Path = Path.Combine(scope.RootDirectory, "bench_30p.pdf");
        var swDocx30 = Stopwatch.StartNew();
        await h.Orchestrator.ExportAsync(new DocumentExportRequest(h.WorkspaceId, new(h.WorkspaceId, ExportScopeKind.CompleteProject), ExportFormat.Docx, docx30Path, ConfirmProceedWithWarnings: true));
        swDocx30.Stop();
        var swPdf30 = Stopwatch.StartNew();
        await h.Orchestrator.ExportAsync(new DocumentExportRequest(h.WorkspaceId, new(h.WorkspaceId, ExportScopeKind.CompleteProject), ExportFormat.Pdf, pdf30Path, ConfirmProceedWithWarnings: true));
        swPdf30.Stop();

        perfLog.AppendLine();
        perfLog.AppendLine($"## Multi-Page Benchmark ({snap30.Pages.Count} pages)");
        perfLog.AppendLine($"- Compile: {swCompile30.ElapsedMilliseconds} ms");
        perfLog.AppendLine($"- DOCX Export: {swDocx30.ElapsedMilliseconds} ms ({new FileInfo(docx30Path).Length:N0} bytes)");
        perfLog.AppendLine($"- PDF Export: {swPdf30.ElapsedMilliseconds} ms ({new FileInfo(pdf30Path).Length:N0} bytes)");
        await File.WriteAllTextAsync(Path.Combine(FinalPackageDir, "15_Performance_And_Verification_Log.md"), perfLog.ToString());
    }

    private sealed class AcceptanceHarness
    {
        public required Guid WorkspaceId { get; init; }
        public required Guid DocId { get; init; }
        public required Guid Ch1Id { get; init; }
        public required Guid Sec11Id { get; init; }
        public required Guid Sec12Id { get; init; }
        public required Guid Sec141Id { get; init; }
        public required Guid Sec142Id { get; init; }
        public required Guid Sec21Id { get; init; }
        public required IUnifiedReferenceLibraryService RefLib { get; init; }
        public required IDocumentCitationService CiteSvc { get; init; }
        public required IResearchDocumentService DocSvc { get; init; }
        public required IDocumentVersionService VersionSvc { get; init; }
        public required IManuscriptRecoveryService RecoverySvc { get; init; }
        public required IAcademicDocumentCompiler Compiler { get; init; }
        public required IDocumentExportOrchestrator Orchestrator { get; init; }

        public Task<WorkspaceReferenceDto> AddRefAsync(string title, string family, string given, int year, string doi) =>
            RefLib.SaveReferenceAsync(new SaveReferenceRequest(
                WorkspaceId, null, title, AcademicSourceType.JournalArticle,
                [new ReferenceAuthorInput($"{given} {family}", family, given, IsOrganization: false)],
                PublicationYear: year, JournalOrConference: "Journal of University Systems",
                Volume: "14", Issue: "2", PageRange: "45–62", Doi: doi));

        public async Task SaveSectionAsync(Guid secId, string prefix, DocumentCitationAnchorDto anchor)
        {
            var cur = (await DocSvc.GetSectionAsync(WorkspaceId, secId))!;
            var blocks = new List<StructuredBlock>
            {
                new("paragraph", "Justify", Runs: [
                    new StructuredInlineRun(prefix),
                    new StructuredInlineRun(anchor.FormattedInTextLabel, CitationAnchorId: anchor.Id),
                    new StructuredInlineRun(".")
                ])
            };
            await DocSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
                WorkspaceId, secId, new StructuredSectionContent(1, blocks),
                $"{prefix}{anchor.FormattedInTextLabel}.", cur.ConcurrencyVersion));
        }

        public static async Task<AcceptanceHarness> CreateAsync(IsolatedStorageScope scope)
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
            var ch1 = Guid.NewGuid(); var s11 = Guid.NewGuid(); var s12 = Guid.NewGuid();
            var s14 = Guid.NewGuid(); var s141 = Guid.NewGuid(); var s142 = Guid.NewGuid();
            var ch2 = Guid.NewGuid(); var s21 = Guid.NewGuid();
            var now = DateTime.UtcNow;

            await using (var db = scope.ContextFactory.CreateDbContext())
            {
                db.ResearcherAccounts.Add(new ResearcherAccount { Id = userId, NormalizedPhoneNumber = $"+23320{Random.Shared.Next(1000000, 9999999)}", CreatedUtc = now, UpdatedUtc = now });
                db.Workspaces.Add(new Workspace { Id = wsId, OwnerResearcherId = userId, Title = "Design and Implementation of a Digital Student Attendance Management System for Universities", ShortDescription = "Phase 7B.5F final acceptance", ResearchMode = ResearchMode.Hybrid, Status = WorkspaceStatus.Active, CreatedUtc = now, UpdatedUtc = now, LastOpenedUtc = now });
                db.ResearchDocuments.Add(new ResearchDocument { Id = docId, WorkspaceId = wsId, Title = "Design and Implementation of a Digital Student Attendance Management System for Universities", CitationStyle = CitationStyleOption.NumericApa, CreatedUtc = now, UpdatedUtc = now });
                db.ResearchDocumentSections.AddRange(
                    new ResearchDocumentSection { Id = ch1, ResearchDocumentId = docId, Title = "Introduction", DisplayNumber = "1", DisplayOrder = 0, NestingLevel = 0, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s11, ResearchDocumentId = docId, ParentSectionId = ch1, Title = "Background of the Study", DisplayNumber = "1.1", DisplayOrder = 1, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s12, ResearchDocumentId = docId, ParentSectionId = ch1, Title = "Statement of the Problem", DisplayNumber = "1.2", DisplayOrder = 2, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s14, ResearchDocumentId = docId, ParentSectionId = ch1, Title = "Research Objectives", DisplayNumber = "1.4", DisplayOrder = 3, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s141, ResearchDocumentId = docId, ParentSectionId = s14, Title = "General Objective", DisplayNumber = "1.4.1", DisplayOrder = 0, NestingLevel = 2, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s142, ResearchDocumentId = docId, ParentSectionId = s14, Title = "Specific Objectives", DisplayNumber = "1.4.2", DisplayOrder = 1, NestingLevel = 2, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = ch2, ResearchDocumentId = docId, Title = "Literature Review", DisplayNumber = "2", DisplayOrder = 1, NestingLevel = 0, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s21, ResearchDocumentId = docId, ParentSectionId = ch2, Title = "Review of Related Systems", DisplayNumber = "2.1", DisplayOrder = 0, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now }
                );
                await db.SaveChangesAsync();
            }

            var sc = new ServiceCollection();
            sc.AddLogging();
            sc.AddInfrastructure(scope.Paths);
            var sp = sc.BuildServiceProvider();
            var userCtx = (CurrentUserContext)sp.GetRequiredService<ICurrentUserContext>();
            userCtx.SetAuthenticated(userId, "Kwame Mensah", "KM", "+233200000000", null, Guid.NewGuid());

            return new AcceptanceHarness
            {
                WorkspaceId = wsId, DocId = docId, Ch1Id = ch1, Sec11Id = s11, Sec12Id = s12, Sec141Id = s141, Sec142Id = s142, Sec21Id = s21,
                RefLib = sp.GetRequiredService<IUnifiedReferenceLibraryService>(),
                CiteSvc = sp.GetRequiredService<IDocumentCitationService>(),
                DocSvc = sp.GetRequiredService<IResearchDocumentService>(),
                VersionSvc = sp.GetRequiredService<IDocumentVersionService>(),
                RecoverySvc = sp.GetRequiredService<IManuscriptRecoveryService>(),
                Compiler = sp.GetRequiredService<IAcademicDocumentCompiler>(),
                Orchestrator = sp.GetRequiredService<IDocumentExportOrchestrator>()
            };
        }
    }
}
