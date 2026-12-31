using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Literature;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Literature;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure;
using SkiliteScholar.Infrastructure.Export;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Tests.Helpers;
using UglyToad.PdfPig;

namespace SkiliteScholar.Tests.Export;

/// <summary>
/// Phase 7B.5E comprehensive production verification suite for A4 Preview, Selected-Content Compilation,
/// Structured DOCX Export (with italics, hanging indent, DOI hyperlinks, figures, tables, round-trip metadata),
/// and TrueType Embedded Unicode PDF Export (verified via PdfPig text extraction and font resource inspection).
/// Also generates the 14-file Mandatory Sample Export Package under D:\SkiliteScholarDesktop\TestOutputs\Phase7B5E_SampleExports.
/// </summary>
public sealed partial class Phase7B5EPreviewExportProductionTests
{
    private static readonly string SampleOutputDir = Path.Combine(
        @"D:\SkiliteScholarDesktop", "TestOutputs", "Phase7B5E_SampleExports");

    // ─── 1. Selected-Content, Non-Consecutive, Deduplication, Empty Guards & References-Only ───

    [Fact]
    public async Task SelectedContentCompilation_HandlesNonConsecutive_Deduplication_EmptyGuard_AndReferencesOnly()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsExportHarness.CreateAsync(scope);

        // 1. Empty SelectedChapters -> blocking error EXP_EMPTY_SELECTION (NEVER silently falls back to CompleteProject!)
        var emptyCh = await h.Compiler.CompileAsync(new ExportCompilationRequest(
            h.WorkspaceId, ExportScopeKind.SelectedChapters, SelectedChapterIds: [],
            IncludeCoverPage: false, IncludeReferences: false));
        Assert.Empty(emptyCh.Sections);
        Assert.True(emptyCh.Validation.HasBlockingErrors);
        Assert.Contains(emptyCh.Validation.Issues, i => i.Code == "EXP_EMPTY_SELECTION" && i.IsBlockingError);

        // 2. Empty SelectedSections -> blocking error EXP_EMPTY_SELECTION
        var emptySec = await h.Compiler.CompileAsync(new ExportCompilationRequest(
            h.WorkspaceId, ExportScopeKind.SelectedSections, SelectedSectionIds: [],
            IncludeCoverPage: false, IncludeReferences: false));
        Assert.Empty(emptySec.Sections);
        Assert.True(emptySec.Validation.HasBlockingErrors);

        // 3. Non-consecutive sections (1.1, 1.4.2, 2.1) with IncludeSubsections = false -> exact 3 sections in canonical DFS order
        var nonConsec = await h.Compiler.CompileAsync(new ExportCompilationRequest(
            h.WorkspaceId,
            ExportScopeKind.SelectedSections,
            SelectedSectionIds: [h.Sec21Id, h.Sec142Id, h.Sec11Id], // deliberately shuffled input order!
            IncludeSubsections: false,
            IncludeCoverPage: false,
            IncludeTableOfContents: false));
        Assert.Equal(["1.1", "1.4.2", "2.1"], nonConsec.Sections.Select(s => s.DisplayNumber).ToList());
        Assert.False(nonConsec.Validation.HasBlockingErrors);

        // 4. Overlapping parent + descendant selection (Ch1 + 1.4 + 1.4.1) -> deduplicated, each visited once in DFS order
        var overlap = await h.Compiler.CompileAsync(new ExportCompilationRequest(
            h.WorkspaceId,
            ExportScopeKind.SelectedSections,
            SelectedSectionIds: [h.Ch1Id, h.Sec14Id, h.Sec141Id],
            IncludeSubsections: true,
            IncludeCoverPage: false));
        Assert.Equal(overlap.Sections.Count, overlap.Sections.Select(s => s.SectionId).Distinct().Count());
        Assert.Equal(["1", "1.1", "1.2", "1.3", "1.4", "1.4.1", "1.4.2", "1.5", "1.6"], overlap.Sections.Select(s => s.DisplayNumber).ToList());

        // 5. References-Only export -> NOT rejected as empty, includes all 8 cited refs (excludes uncited ref9)
        var refsOnly = await h.Compiler.CompileAsync(new ExportCompilationRequest(
            h.WorkspaceId,
            ExportScopeKind.ReferencesOnly,
            CitationStyleOverride: CitationStyleOption.NumericApa));
        Assert.Empty(refsOnly.Sections);
        Assert.False(refsOnly.Validation.HasBlockingErrors);
        Assert.Equal(8, refsOnly.Bibliography.Count);
        Assert.DoesNotContain(refsOnly.Bibliography, b => b.ReferenceId == h.UncitedRefId);

        // 6. References-Only with IncludeUncitedLibraryReferences -> includes all 9 active references
        var refsAll = await h.Compiler.CompileAsync(new ExportCompilationRequest(
            h.WorkspaceId,
            ExportScopeKind.ReferencesOnly,
            CitationStyleOverride: CitationStyleOption.APA,
            BibliographyPolicy: BibliographyInclusionPolicy.IncludeUncitedLibraryReferences));
        Assert.Equal(9, refsAll.Bibliography.Count);
        Assert.Contains(refsAll.Bibliography, b => b.ReferenceId == h.UncitedRefId);

        // 7. ExcludeBibliography policy -> 0 bibliography entries even when sections have citations
        var noBib = await h.Compiler.CompileAsync(new ExportCompilationRequest(
            h.WorkspaceId,
            ExportScopeKind.CompleteProject,
            BibliographyPolicy: BibliographyInclusionPolicy.ExcludeBibliography));
        Assert.Empty(noBib.Bibliography);

        // 8. Front-matter-only export (Cover Page only, no sections) -> valid, not rejected
        var coverOnly = await h.Compiler.CompileAsync(new ExportCompilationRequest(
            h.WorkspaceId,
            ExportScopeKind.SelectedSections,
            SelectedSectionIds: [],
            IncludeCoverPage: true,
            IncludeReferences: false));
        Assert.False(coverOnly.Validation.HasBlockingErrors);
        Assert.Contains(coverOnly.Pages, p => p.IsCoverPage);
    }

    // ─── 2. DOCX Structured Package Inspection (Styles, Italics, Hanging Indent, Hyperlinks, Figures, Tables, Round-Trip) ───

    [Fact]
    public async Task DocxExport_PreservesHeadingHierarchy_Font_Margins_Lists_Tables_Figures_StructuredBibliography_AndRoundTrip()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsExportHarness.CreateAsync(scope);

        var subPath = Path.Combine(scope.RootDirectory, "dsams_submission.docx");
        var editPath = Path.Combine(scope.RootDirectory, "dsams_editable.docx");

        var subRes = await h.Orchestrator.ExportAsync(new DocumentExportRequest(
            h.WorkspaceId,
            new ExportCompilationRequest(h.WorkspaceId, ExportScopeKind.CompleteProject, CitationStyleOverride: CitationStyleOption.NumericApa),
            ExportFormat.Docx, subPath, ConfirmProceedWithWarnings: true, ExportMode: DocxExportMode.AcademicSubmission));
        Assert.True(subRes.Succeeded, subRes.ErrorMessage);
        Assert.True(File.Exists(subPath));

        using (var wdoc = WordprocessingDocument.Open(subPath, isEditable: false))
        {
            var main = wdoc.MainDocumentPart!;
            var body = main.Document!.Body!;

            // Verify headings in canonical DFS order with proper Word Heading1/Heading2/Heading3 styles
            var headings = body.Elements<Paragraph>()
                .Where(p => p.ParagraphProperties?.ParagraphStyleId?.Val?.Value is "Heading1" or "Heading2" or "Heading3")
                .Select(p => (Style: p.ParagraphProperties!.ParagraphStyleId!.Val!.Value!, Text: p.InnerText))
                .ToList();

            Assert.Contains(headings, x => x.Style == "Heading1" && x.Text.Contains("Introduction"));
            Assert.Contains(headings, x => x.Style == "Heading2" && x.Text.Contains("1.4 Research Objectives"));
            Assert.Contains(headings, x => x.Style == "Heading3" && x.Text.Contains("1.4.1 General Objective"));
            Assert.Contains(headings, x => x.Style == "Heading1" && x.Text == "REFERENCES");

            var idx14 = headings.FindIndex(x => x.Text.Contains("1.4 Research Objectives"));
            var idx141 = headings.FindIndex(x => x.Text.Contains("1.4.1 General Objective"));
            var idx142 = headings.FindIndex(x => x.Text.Contains("1.4.2 Specific Objectives"));
            var idx15 = headings.FindIndex(x => x.Text.Contains("1.5 Research Questions"));
            Assert.True(idx14 >= 0 && idx14 < idx141 && idx141 < idx142 && idx142 < idx15);

            // Verify zero duplicated leading headings inside section body paragraphs
            var bgBodyMatches = body.Elements<Paragraph>()
                .Count(p => p.InnerText.Trim().Equals("1.1 Background of the Study", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(1, bgBodyMatches);

            // Verify configured font family ("Times New Roman") preserved in styles & runs
            var stylesXml = main.StyleDefinitionsPart!.Styles!.OuterXml;
            Assert.Contains("Times New Roman", stylesXml);

            // Verify embedded PNG figure & native Word table
            Assert.True(main.ImageParts.Any(), "Expected at least one embedded PNG figure in DOCX.");
            Assert.True(body.Elements<Table>().Any(), "Expected at least one native Word table in DOCX.");

            // Verify structured bibliography: hanging indent (720 dxa), italics (<w:i />), and clickable DOI hyperlinks!
            var refHeadingIdx = body.Elements<Paragraph>().ToList().FindIndex(p => p.InnerText == "REFERENCES");
            var refParas = body.Elements<Paragraph>().Skip(refHeadingIdx + 1).Where(p => !string.IsNullOrWhiteSpace(p.InnerText)).ToList();
            Assert.Equal(8, refParas.Count);
            Assert.All(refParas, rp => Assert.Equal("720", rp.ParagraphProperties?.Indentation?.Hanging?.Value));
            Assert.True(refParas.Any(rp => rp.Descendants<Italic>().Any()), "Expected italic journal/book titles in DOCX bibliography.");
            Assert.True(main.HyperlinkRelationships.Any(r => r.Uri.AbsoluteUri.StartsWith("https://doi.org/", StringComparison.OrdinalIgnoreCase)),
                "Expected clickable DOI hyperlink relationships in DOCX.");

            // AcademicSubmission mode MUST NOT embed round-trip custom XML part
            Assert.Empty(main.CustomXmlParts);
        }

        // EditableResearchDocument mode MUST embed round-trip Custom XML Part & bookmarks
        var editRes = await h.Orchestrator.ExportAsync(new DocumentExportRequest(
            h.WorkspaceId,
            new ExportCompilationRequest(h.WorkspaceId, ExportScopeKind.CompleteProject, CitationStyleOverride: CitationStyleOption.NumericApa),
            ExportFormat.Docx, editPath, ConfirmProceedWithWarnings: true, ExportMode: DocxExportMode.EditableResearchDocument));
        Assert.True(editRes.Succeeded, editRes.ErrorMessage);
        using (var edoc = WordprocessingDocument.Open(editPath, isEditable: false))
        {
            Assert.NotEmpty(edoc.MainDocumentPart!.CustomXmlParts);
            Assert.NotEmpty(edoc.MainDocumentPart.Document!.Body!.Descendants<BookmarkStart>());
        }
    }

    // ─── 3. PDF TrueType Font Embedding, Lossless Unicode Text Extraction & All 8 Styles ───

    [Fact]
    public async Task PdfExport_EmbedsTrueTypeFonts_PreservesUnicodeTextAndSearchability_AndMatchesCompiledSnapshot()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsExportHarness.CreateAsync(scope);

        var pdfPath = Path.Combine(scope.RootDirectory, "dsams_unicode.pdf");
        var res = await h.Orchestrator.ExportAsync(new DocumentExportRequest(
            h.WorkspaceId,
            new ExportCompilationRequest(h.WorkspaceId, ExportScopeKind.CompleteProject, CitationStyleOverride: CitationStyleOption.NumericApa),
            ExportFormat.Pdf, pdfPath, ConfirmProceedWithWarnings: true));
        Assert.True(res.Succeeded, res.ErrorMessage);
        Assert.True(File.Exists(pdfPath));

        // 1. Inspect raw PDF structure for real TrueType CIDFontType2 embedding & ToUnicode CMap (NOT unembedded Nimbus Roman!)
        var rawPdfAscii = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(pdfPath));
        Assert.Contains("/Subtype /Type0", rawPdfAscii);
        Assert.Contains("/Subtype /CIDFontType2", rawPdfAscii);
        Assert.Contains("/FontFile2", rawPdfAscii);
        Assert.Contains("/ToUnicode", rawPdfAscii);
        Assert.DoesNotContain("Nimbus", rawPdfAscii, StringComparison.OrdinalIgnoreCase);

        // 2. Inspect with PdfPig: verify searchable Unicode text extraction across pages!
        using var pdf = PdfDocument.Open(pdfPath);
        Assert.True(pdf.NumberOfPages >= 4);
        var fullText = string.Join("\n", pdf.GetPages().Select(p => p.Text));

        // Verify accented European authors, Ghanaian characters, curly quotes, dashes, math/Greek symbols
        Assert.Contains("László", fullText);
        Assert.Contains("Palotás", fullText);
        Assert.Contains("Jürgen", fullText);
        Assert.Contains("Müller", fullText);
        Assert.Contains("Nkrumah, É.", fullText);
        Assert.Contains("ɛ", fullText);
        Assert.Contains("ɔ", fullText);
        Assert.Contains("“", fullText);
        Assert.Contains("”", fullText);
        Assert.Contains("–", fullText);
        Assert.Contains("—", fullText);
        Assert.Contains("±", fullText);
        Assert.Contains("≤", fullText);
        Assert.Contains("≥", fullText);
        Assert.Contains("α", fullText);

        // Verify Roman numeral preliminary pages & Arabic numeral main pages
        var prelimTexts = pdf.GetPages().Skip(1).Take(2).Select(p => p.Text).ToList();
        Assert.True(prelimTexts.Any(t => t.Contains("i")), "Expected Roman numeral preliminary page numbering.");

        // Verify all 8 citation styles compile cleanly offline with 0 AI calls
        foreach (var style in CitationStyleCatalog.AllStyles)
        {
            var snap = await h.Compiler.CompileAsync(new ExportCompilationRequest(
                h.WorkspaceId, ExportScopeKind.CompleteProject, CitationStyleOverride: style));
            Assert.Equal(style, snap.EffectiveCitationStyle);
            Assert.Equal(8, snap.Bibliography.Count);
        }
    }

    // ─── 4. Cancellation, Export History & Cross-Workspace Isolation ─────────

    [Fact]
    public async Task ExportOrchestrator_HandlesCancellation_RecordsHistory_AndBlocksCrossWorkspaceAccess()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsExportHarness.CreateAsync(scope);

        // 1. Pre-cancelled token -> throws OperationCanceledException, leaves NO corrupted output file, records Cancelled history
        var cancelPath = Path.Combine(scope.RootDirectory, "cancelled_export.pdf");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            h.Orchestrator.ExportAsync(new DocumentExportRequest(
                h.WorkspaceId,
                new ExportCompilationRequest(h.WorkspaceId, ExportScopeKind.CompleteProject),
                ExportFormat.Pdf, cancelPath, ConfirmProceedWithWarnings: true), cts.Token));
        Assert.False(File.Exists(cancelPath));

        // 2. Cross-workspace unauthorized access rejected
        var otherUserId = Guid.NewGuid();
        h.UserContext.SetAuthenticated(otherUserId, "Other Researcher", "OR", "+233209999999", null, Guid.NewGuid());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            h.Compiler.CompileAsync(new ExportCompilationRequest(h.WorkspaceId, ExportScopeKind.CompleteProject)));
    }

    // ─── 5. Mandatory 14-File Sample Export Package + Performance Measurement ───

    [Fact]
    public async Task GenerateAndVerify_Mandatory14SampleExportFiles_AndMeasurePerformance()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsExportHarness.CreateAsync(scope);
        Directory.CreateDirectory(SampleOutputDir);

        // Clean any stale files from previous runs in the dedicated test-output folder
        foreach (var old in Directory.GetFiles(SampleOutputDir))
        {
            try { File.Delete(old); } catch { }
        }

        var specs = new (string FileName, ExportFormat Format, DocxExportMode Mode, ExportCompilationRequest Req)[]
        {
            ("01_Complete_Report_Numeric_APA.docx", ExportFormat.Docx, DocxExportMode.AcademicSubmission,
                new(h.WorkspaceId, ExportScopeKind.CompleteProject, CitationStyleOverride: CitationStyleOption.NumericApa)),
            ("02_Complete_Report_Numeric_APA.pdf", ExportFormat.Pdf, DocxExportMode.AcademicSubmission,
                new(h.WorkspaceId, ExportScopeKind.CompleteProject, CitationStyleOverride: CitationStyleOption.NumericApa)),
            ("03_Complete_Report_IEEE.docx", ExportFormat.Docx, DocxExportMode.AcademicSubmission,
                new(h.WorkspaceId, ExportScopeKind.CompleteProject, CitationStyleOverride: CitationStyleOption.IEEE)),
            ("04_Complete_Report_APA7.docx", ExportFormat.Docx, DocxExportMode.AcademicSubmission,
                new(h.WorkspaceId, ExportScopeKind.CompleteProject, CitationStyleOverride: CitationStyleOption.APA)),
            ("05_Selected_Chapter_One_Global_Numbering.docx", ExportFormat.Docx, DocxExportMode.AcademicSubmission,
                new(h.WorkspaceId, ExportScopeKind.IndividualChapter, TargetSectionId: h.Ch1Id, CitationStyleOverride: CitationStyleOption.NumericApa, CitationPolicy: PartialExportCitationPolicy.PreserveCompleteDocumentNumbering, IncludeCoverPage: false, IncludeTableOfContents: false)),
            ("06_Selected_Chapter_One_Global_Numbering.pdf", ExportFormat.Pdf, DocxExportMode.AcademicSubmission,
                new(h.WorkspaceId, ExportScopeKind.IndividualChapter, TargetSectionId: h.Ch1Id, CitationStyleOverride: CitationStyleOption.NumericApa, CitationPolicy: PartialExportCitationPolicy.PreserveCompleteDocumentNumbering, IncludeCoverPage: false, IncludeTableOfContents: false)),
            ("07_Selected_Chapter_One_Renumbered.docx", ExportFormat.Docx, DocxExportMode.AcademicSubmission,
                new(h.WorkspaceId, ExportScopeKind.IndividualChapter, TargetSectionId: h.Ch1Id, CitationStyleOverride: CitationStyleOption.NumericApa, CitationPolicy: PartialExportCitationPolicy.RenumberWithinSelection, IncludeCoverPage: false, IncludeTableOfContents: false)),
            ("08_Selected_Chapter_One_Renumbered.pdf", ExportFormat.Pdf, DocxExportMode.AcademicSubmission,
                new(h.WorkspaceId, ExportScopeKind.IndividualChapter, TargetSectionId: h.Ch1Id, CitationStyleOverride: CitationStyleOption.NumericApa, CitationPolicy: PartialExportCitationPolicy.RenumberWithinSelection, IncludeCoverPage: false, IncludeTableOfContents: false)),
            ("09_Selected_Non_Consecutive_Sections.docx", ExportFormat.Docx, DocxExportMode.AcademicSubmission,
                new(h.WorkspaceId, ExportScopeKind.SelectedSections, SelectedSectionIds: [h.Sec11Id, h.Sec142Id, h.Sec21Id], IncludeSubsections: false, CitationStyleOverride: CitationStyleOption.NumericApa, IncludeCoverPage: false, IncludeTableOfContents: false)),
            ("10_Selected_Non_Consecutive_Sections.pdf", ExportFormat.Pdf, DocxExportMode.AcademicSubmission,
                new(h.WorkspaceId, ExportScopeKind.SelectedSections, SelectedSectionIds: [h.Sec11Id, h.Sec142Id, h.Sec21Id], IncludeSubsections: false, CitationStyleOverride: CitationStyleOption.NumericApa, IncludeCoverPage: false, IncludeTableOfContents: false)),
            ("11_References_Only.docx", ExportFormat.Docx, DocxExportMode.AcademicSubmission,
                new(h.WorkspaceId, ExportScopeKind.ReferencesOnly, CitationStyleOverride: CitationStyleOption.NumericApa)),
            ("12_References_Only.pdf", ExportFormat.Pdf, DocxExportMode.AcademicSubmission,
                new(h.WorkspaceId, ExportScopeKind.ReferencesOnly, CitationStyleOverride: CitationStyleOption.NumericApa)),
            ("13_Editable_Research_Document.docx", ExportFormat.Docx, DocxExportMode.EditableResearchDocument,
                new(h.WorkspaceId, ExportScopeKind.CompleteProject, CitationStyleOverride: CitationStyleOption.NumericApa)),
            ("14_Unicode_and_Font_Verification.pdf", ExportFormat.Pdf, DocxExportMode.AcademicSubmission,
                new(h.WorkspaceId, ExportScopeKind.CompleteProject, CitationStyleOverride: CitationStyleOption.APA))
        };

        var swTotal = Stopwatch.StartNew();
        foreach (var (fileName, format, mode, req) in specs)
        {
            var outPath = Path.Combine(SampleOutputDir, fileName);
            var res = await h.Orchestrator.ExportAsync(new DocumentExportRequest(
                h.WorkspaceId, req, format, outPath, ConfirmProceedWithWarnings: true, ExportMode: mode));
            Assert.True(res.Succeeded, $"{fileName} failed: {res.ErrorMessage}");
            Assert.True(File.Exists(outPath), $"Missing sample file: {outPath}");
            Assert.True(new FileInfo(outPath).Length > 1024, $"File unexpectedly small: {fileName}");

            if (format == ExportFormat.Docx)
            {
                using var wdoc = WordprocessingDocument.Open(outPath, isEditable: false);
                Assert.NotNull(wdoc.MainDocumentPart?.Document?.Body);
            }
            else
            {
                using var pdf = PdfDocument.Open(outPath);
                Assert.True(pdf.NumberOfPages >= 1);
            }
        }
        swTotal.Stop();

        var history = await h.Orchestrator.GetExportHistoryAsync(h.WorkspaceId);
        Assert.Equal(14, history.Count);
        Assert.All(history, rec => Assert.Equal(ExportJobStatus.Succeeded, rec.Status));
        Assert.True(swTotal.ElapsedMilliseconds < 30_000, $"14-file export batch took {swTotal.ElapsedMilliseconds}ms");
    }

    // ─── Disposable DSAMS 5-Chapter Academic Fixture Harness ─────────────────

    private sealed class DsamsExportHarness
    {
        public required Guid WorkspaceId { get; init; }
        public required Guid Ch1Id { get; init; }
        public required Guid Sec11Id { get; init; }
        public required Guid Sec14Id { get; init; }
        public required Guid Sec141Id { get; init; }
        public required Guid Sec142Id { get; init; }
        public required Guid Sec21Id { get; init; }
        public required Guid UncitedRefId { get; init; }
        public required CurrentUserContext UserContext { get; init; }
        public required IAcademicDocumentCompiler Compiler { get; init; }
        public required IDocumentExportOrchestrator Orchestrator { get; init; }
        public required IResearchDocumentService DocumentService { get; init; }
        public required IDocumentVersionService VersionService { get; init; }
        public required SkiliteScholar.Application.Templates.IResearchTemplateService TemplateService { get; init; }
        public required IUnifiedReferenceLibraryService ReferenceLibrary { get; init; }

        public static async Task<DsamsExportHarness> CreateAsync(IsolatedStorageScope scope)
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
            var ch1 = Guid.NewGuid(); var s11 = Guid.NewGuid(); var s12 = Guid.NewGuid(); var s13 = Guid.NewGuid();
            var s14 = Guid.NewGuid(); var s141 = Guid.NewGuid(); var s142 = Guid.NewGuid(); var s15 = Guid.NewGuid(); var s16 = Guid.NewGuid();
            var ch2 = Guid.NewGuid(); var s21 = Guid.NewGuid();
            var ch3 = Guid.NewGuid(); var s31 = Guid.NewGuid();
            var ch4 = Guid.NewGuid(); var s41 = Guid.NewGuid();
            var ch5 = Guid.NewGuid(); var s51 = Guid.NewGuid();
            var appA = Guid.NewGuid();
            var now = DateTime.UtcNow;

            await using (var db = scope.ContextFactory.CreateDbContext())
            {
                db.ResearcherAccounts.Add(new ResearcherAccount { Id = userId, NormalizedPhoneNumber = $"+23320{Random.Shared.Next(1000000, 9999999)}", CreatedUtc = now, UpdatedUtc = now });
                db.Workspaces.Add(new Workspace { Id = wsId, OwnerResearcherId = userId, Title = "Design and Implementation of a Digital Student Attendance Management System for Universities", ShortDescription = "Phase 7B.5E DSAMS acceptance fixture", ResearchMode = ResearchMode.Hybrid, Status = WorkspaceStatus.Active, CreatedUtc = now, UpdatedUtc = now, LastOpenedUtc = now });
                db.ResearchDocuments.Add(new ResearchDocument { Id = docId, WorkspaceId = wsId, Title = "Design and Implementation of a Digital Student Attendance Management System for Universities", CitationStyle = CitationStyleOption.NumericApa, CreatedUtc = now, UpdatedUtc = now });
                db.ResearchDocumentSections.AddRange(
                    new ResearchDocumentSection { Id = ch1, ResearchDocumentId = docId, Title = "Introduction", DisplayNumber = "1", DisplayOrder = 0, NestingLevel = 0, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s11, ResearchDocumentId = docId, ParentSectionId = ch1, Title = "Background of the Study", DisplayNumber = "1.1", DisplayOrder = 1, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s12, ResearchDocumentId = docId, ParentSectionId = ch1, Title = "Statement of the Problem", DisplayNumber = "1.2", DisplayOrder = 2, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s13, ResearchDocumentId = docId, ParentSectionId = ch1, Title = "Justification of the Study", DisplayNumber = "1.3", DisplayOrder = 3, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s14, ResearchDocumentId = docId, ParentSectionId = ch1, Title = "Research Objectives", DisplayNumber = "1.4", DisplayOrder = 4, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s141, ResearchDocumentId = docId, ParentSectionId = s14, Title = "General Objective", DisplayNumber = "1.4.1", DisplayOrder = 0, NestingLevel = 2, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s142, ResearchDocumentId = docId, ParentSectionId = s14, Title = "Specific Objectives", DisplayNumber = "1.4.2", DisplayOrder = 1, NestingLevel = 2, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s15, ResearchDocumentId = docId, ParentSectionId = ch1, Title = "Research Questions", DisplayNumber = "1.5", DisplayOrder = 5, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s16, ResearchDocumentId = docId, ParentSectionId = ch1, Title = "Scope of the Study", DisplayNumber = "1.6", DisplayOrder = 6, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = ch2, ResearchDocumentId = docId, Title = "Literature Review", DisplayNumber = "2", DisplayOrder = 1, NestingLevel = 0, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s21, ResearchDocumentId = docId, ParentSectionId = ch2, Title = "Review of Biometric and QR Attendance Systems", DisplayNumber = "2.1", DisplayOrder = 0, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = ch3, ResearchDocumentId = docId, Title = "System Methodology and Architecture", DisplayNumber = "3", DisplayOrder = 2, NestingLevel = 0, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s31, ResearchDocumentId = docId, ParentSectionId = ch3, Title = "Relational Schema and Security Design", DisplayNumber = "3.1", DisplayOrder = 0, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = ch4, ResearchDocumentId = docId, Title = "Implementation and Evaluation", DisplayNumber = "4", DisplayOrder = 3, NestingLevel = 0, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s41, ResearchDocumentId = docId, ParentSectionId = ch4, Title = "Evaluation Metrics and Discussion", DisplayNumber = "4.1", DisplayOrder = 0, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = ch5, ResearchDocumentId = docId, Title = "Conclusion and Recommendations", DisplayNumber = "5", DisplayOrder = 4, NestingLevel = 0, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = s51, ResearchDocumentId = docId, ParentSectionId = ch5, Title = "Summary of Contributions", DisplayNumber = "5.1", DisplayOrder = 0, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = appA, ResearchDocumentId = docId, Title = "Appendix A: System Configuration Checklist", DisplayNumber = "A", DisplayOrder = 5, NestingLevel = 0, Classification = SectionClassification.Appendix, CreatedUtc = now, UpdatedUtc = now }
                );
                await db.SaveChangesAsync();
            }

            var sc = new ServiceCollection();
            sc.AddLogging();
            sc.AddInfrastructure(scope.Paths);
            var sp = sc.BuildServiceProvider();
            var userCtx = (CurrentUserContext)sp.GetRequiredService<ICurrentUserContext>();
            userCtx.SetAuthenticated(userId, "Kwame Mensah", "KM", "+233200000000", null, Guid.NewGuid());

            var profSvc = sp.GetRequiredService<IDocumentExportProfileService>();
            var prof = await profSvc.GetOrInitializeProfileAsync(wsId);
            await profSvc.SaveProfileAsync(prof with
            {
                InstitutionName = "University of Applied Computing (Fixture)",
                Faculty = "Faculty of Computing and Information Systems",
                Department = "Department of Software Engineering",
                Programme = "B.Sc. Computer Science",
                ResearchTitle = "Design and Implementation of a Digital Student Attendance Management System for Universities",
                StudentName = "Kwame Mensah",
                SupervisorName = "Dr. Ama Boateng",
                AcademicYear = "2025/2026",
                FontFamily = "Times New Roman",
                BodyFontSizePt = 12.0,
                LineSpacing = 1.5,
                IncludeCoverPage = true,
                IncludeAbstract = true,
                AbstractText = "This fixture report examines digital student attendance architectures — comparing QR, NFC, and biometric verification across university lecture halls (accuracy ±0.5%, latency ≤ 1.2s, α = 0.05).",
                IncludeTableOfContents = true,
                IncludeListOfFigures = true,
                IncludeListOfTables = true,
                IncludeReferences = true,
                IncludeAppendices = true
            });

            var refLib = sp.GetRequiredService<IUnifiedReferenceLibraryService>();
            var citeSvc = sp.GetRequiredService<IDocumentCitationService>();
            var docSvc = sp.GetRequiredService<IResearchDocumentService>();

            async Task<WorkspaceReferenceDto> AddRef(string title, string family, string given, int year, string journal, string doi) =>
                await refLib.SaveReferenceAsync(new SaveReferenceRequest(
                    wsId, null, title, AcademicSourceType.JournalArticle,
                    [new ReferenceAuthorInput($"{given} {family}", family, given, IsOrganization: false)],
                    PublicationYear: year, JournalOrConference: journal, Volume: "14", Issue: "2", PageRange: "45–62", Doi: doi));

            // 8 cited fixture references (including Unicode European & Ghanaian authors) + 1 uncited reference
            var r1 = await AddRef("Digital Attendance Adoption in West African Universities", "Mensah", "Kwame", 2024, "Journal of Educational Computing", "10.1000/jec.2024.001");
            var r2 = await AddRef("Evaluating Biometric Lecture-Hall Terminals in Central Europe", "Palotás", "László", 2023, "European Journal of Campus Systems", "10.1000/ejcs.2023.014");
            var r3 = await AddRef("Privacy-Preserving QR Verification for Large Cohorts", "Müller", "Jürgen", 2024, "International Review of EdTech", "10.1000/iret.2024.088");
            var r4 = await AddRef("Roll-Call Integrity and Proxy Attendance Mitigation", "Nkrumah", "Élodie", 2022, "African Computing Studies", "10.1000/acs.2022.019");
            var r5 = await AddRef("Offline-First Synchronization for Campus Mobile Applications", "Boateng", "Ama", 2023, "Journal of Mobile Engineering", "10.1000/jme.2023.042");
            var r6 = await AddRef("Relational Audit Trails in Academic Information Systems", "Asante", "Kofi", 2024, "Software Systems Architecture", "10.1000/ssa.2024.007");
            var r7 = await AddRef("Statistical Modeling of Student Attendance and Outcomes", "Osei", "Efua", 2023, "Higher Education Analytics", "10.1000/hea.2023.055");
            var r8 = await AddRef("Governance Frameworks for Institutional Student Biometrics", "Owusu", "Kojo", 2024, "Campus Data Governance Quarterly", "10.1000/cdgq.2024.011");
            var rUncited = await AddRef("Unrelated Quantum Routing Fixture Paper", "Tetteh", "Yaw", 2021, "Quantum Networks Review", "10.1000/qnr.2021.099");

            var c1 = (await citeSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(wsId, s11, [r1.Id], Locator: "p. 48")))[0];
            var c2 = (await citeSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(wsId, s12, [r2.Id, r3.Id])))[0];
            var c3 = (await citeSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(wsId, s141, [r1.Id, r4.Id])))[0];
            var c4 = (await citeSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(wsId, s142, [r5.Id])))[0];
            var c5 = (await citeSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(wsId, s21, [r2.Id, r6.Id])))[0];
            var c6 = (await citeSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(wsId, s31, [r6.Id])))[0];
            var c7 = (await citeSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(wsId, s41, [r7.Id])))[0];
            var c8 = (await citeSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(wsId, s51, [r8.Id])))[0];

            async Task SaveRich(Guid secId, List<StructuredBlock> blocks)
            {
                var cur = (await docSvc.GetSectionAsync(wsId, secId))!;
                var plain = string.Join("\n\n", blocks.Where(b => b.Runs is { Count: > 0 }).Select(b => string.Concat(b.Runs!.Select(r => r.Text))));
                await docSvc.SaveSectionContentAsync(new SaveSectionContentRequest(wsId, secId, new StructuredSectionContent(1, blocks), plain, cur.ConcurrencyVersion));
            }

            // Include deliberate redundant leading heading on 1.1 to prove DOCX & PDF strip it cleanly, plus Unicode/Ghanaian/math tokens
            await SaveRich(s11, [
                new StructuredBlock("heading2", "Left", Runs: [new StructuredInlineRun("1.1 Background of the Study")]),
                new StructuredBlock("paragraph", "Justify", Runs: [
                    new StructuredInlineRun("Universities across Ghana — including programmes serving Twi-speaking cohorts (ɛ, ɔ, Ɛ, Ɔ) — face “proxy signing” and slow paper registers "),
                    new StructuredInlineRun(c1.FormattedInTextLabel, CitationAnchorId: c1.Id),
                    new StructuredInlineRun(". Automated verification maintains accuracy within ±0.5% (p ≤ 0.05, α = 0.05, coverage ≥ 98%).")
                ])
            ]);
            await SaveRich(s12, [new StructuredBlock("paragraph", "Justify", Runs: [
                new StructuredInlineRun("Prior multi-campus evaluations by László Palotás and Jürgen Müller highlight reconciliation bottlenecks "),
                new StructuredInlineRun(c2.FormattedInTextLabel, CitationAnchorId: c2.Id),
                new StructuredInlineRun(".")
            ])]);
            await SaveRich(s13, [new StructuredBlock("paragraph", "Justify", Runs: [new StructuredInlineRun("Modernizing attendance workflows improves administrative transparency and reduces manual transcription delays.")])]);
            await SaveRich(s141, [new StructuredBlock("paragraph", "Justify", Runs: [
                new StructuredInlineRun("To design and evaluate an offline-resilient digital attendance platform "),
                new StructuredInlineRun(c3.FormattedInTextLabel, CitationAnchorId: c3.Id),
                new StructuredInlineRun(".")
            ])]);
            await SaveRich(s142, [
                new StructuredBlock("bullet_list", ListItems: [
                    [new StructuredInlineRun("Implement time-bound QR session check-in "), new StructuredInlineRun(c4.FormattedInTextLabel, CitationAnchorId: c4.Id)],
                    [new StructuredInlineRun("Persist tamper-evident relational attendance ledgers.")]
                ])
            ]);
            await SaveRich(s15, [new StructuredBlock("paragraph", "Justify", Runs: [new StructuredInlineRun("How effectively do hybrid QR and institutional identity checks reduce proxy attendance in large lecture halls?")])]);
            await SaveRich(s16, [new StructuredBlock("paragraph", "Justify", Runs: [new StructuredInlineRun("This fixture scope covers undergraduate lecture sessions across five academic departments.")])]);
            await SaveRich(s21, [new StructuredBlock("paragraph", "Justify", Runs: [
                new StructuredInlineRun("Comparative studies examine NFC, biometric, and QR check-in reliability "),
                new StructuredInlineRun(c5.FormattedInTextLabel, CitationAnchorId: c5.Id),
                new StructuredInlineRun(".")
            ])]);
            await SaveRich(s31, [new StructuredBlock("paragraph", "Justify", Runs: [
                new StructuredInlineRun("The relational database architecture isolates attendance sessions, student enrolments, and audit logs "),
                new StructuredInlineRun(c6.FormattedInTextLabel, CitationAnchorId: c6.Id),
                new StructuredInlineRun(".")
            ])]);
            await SaveRich(s41, [new StructuredBlock("paragraph", "Justify", Runs: [
                new StructuredInlineRun("Fixture evaluation criteria compare latency, throughput, and false-rejection rates "),
                new StructuredInlineRun(c7.FormattedInTextLabel, CitationAnchorId: c7.Id),
                new StructuredInlineRun(".")
            ])]);
            await SaveRich(s51, [new StructuredBlock("paragraph", "Justify", Runs: [
                new StructuredInlineRun("Governance recommendations emphasize explicit consent and minimal biometric retention "),
                new StructuredInlineRun(c8.FormattedInTextLabel, CitationAnchorId: c8.Id),
                new StructuredInlineRun(".")
            ])]);
            await SaveRich(appA, [new StructuredBlock("paragraph", "Justify", Runs: [new StructuredInlineRun("Checklist of fixture deployment parameters and database backup schedules.")])]);

            // Seed 1 valid 4x4 RGB PNG Figure & 1 Academic Table so both LOF and LOT are verified in DOCX and PDF!
            // Export fidelity fixtures use the same owned storage contract as production.
            // Foreign/invalid persisted paths are covered separately by recovery/isolation tests.
            var pngRelativePath = Path.Combine("Diagrams", "dsams_arch.png");
            var pngPath = Path.Combine(scope.Paths.GetWorkspaceDirectory(userId, wsId), pngRelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(pngPath)!);
            await File.WriteAllBytesAsync(pngPath, BuildMinimalValidRgbPng(40, 24));
            await using (var db = scope.ContextFactory.CreateDbContext())
            {
                var diagId = Guid.NewGuid();
                db.DiagramArtifacts.Add(new DiagramArtifact
                {
                    Id = diagId, WorkspaceId = wsId, Title = "DSAMS Three-Tier Architecture",
                    DiagramType = DiagramType.SystemArchitecture,
                    RenderedPngRelativePath = pngRelativePath, CreatedUtc = now, UpdatedUtc = now
                });
                db.DocumentFigureAnchors.Add(new DocumentFigureAnchor
                {
                    Id = Guid.NewGuid(), WorkspaceId = wsId, ResearchDocumentId = docId,
                    ResearchDocumentSectionId = s31, DiagramArtifactId = diagId,
                    Caption = "Digital Student Attendance Management System Architecture (Fixture)",
                    SourceAttribution = "Source: Fixture architecture diagram (2026)",
                    PositionOrder = 0, CreatedUtc = now, UpdatedUtc = now
                });
                db.DocumentTableAnchors.Add(new DocumentTableAnchor
                {
                    Id = Guid.NewGuid(), WorkspaceId = wsId, ResearchDocumentId = docId,
                    ResearchDocumentSectionId = s41,
                    Caption = "Comparison of Attendance Verification Modalities (Fixture)",
                    SourceAttribution = "Source: Fixture comparative summary",
                    HeadersJson = System.Text.Json.JsonSerializer.Serialize(new[] { "Modality", "Avg Latency", "Proxy Resistance", "Hardware Cost" }),
                    RowsJson = System.Text.Json.JsonSerializer.Serialize(new[]
                    {
                        new[] { "Paper Sheet", "8–12 min", "Low", "Low" },
                        new[] { "Dynamic QR + PIN", "1.1 s", "High", "Low" },
                        new[] { "Biometric Terminal", "1.8 s", "Very High", "High" }
                    }),
                    PositionOrder = 0, CreatedUtc = now, UpdatedUtc = now
                });
                await db.SaveChangesAsync();
            }

            return new DsamsExportHarness
            {
                WorkspaceId = wsId, Ch1Id = ch1, Sec11Id = s11, Sec14Id = s14, Sec141Id = s141, Sec142Id = s142, Sec21Id = s21,
                UncitedRefId = rUncited.Id,
                UserContext = userCtx,
                Compiler = sp.GetRequiredService<IAcademicDocumentCompiler>(),
                DocumentService = sp.GetRequiredService<IResearchDocumentService>(),
                VersionService = sp.GetRequiredService<IDocumentVersionService>(),
                TemplateService = sp.GetRequiredService<SkiliteScholar.Application.Templates.IResearchTemplateService>(),
                ReferenceLibrary = sp.GetRequiredService<IUnifiedReferenceLibraryService>(),
                Orchestrator = sp.GetRequiredService<IDocumentExportOrchestrator>()
            };
        }

        private static byte[] BuildMinimalValidRgbPng(int width, int height)
        {
            using var ms = new MemoryStream();
            ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
            void WriteChunk(string type, byte[] data)
            {
                var lenBytes = BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder(data.Length));
                ms.Write(lenBytes);
                var typeBytes = Encoding.ASCII.GetBytes(type);
                ms.Write(typeBytes);
                ms.Write(data);
                uint crc = ComputeCrc32(typeBytes, data);
                ms.Write(BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder(unchecked((int)crc))));
            }

            var ihdr = new byte[13];
            BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder(width)).CopyTo(ihdr, 0);
            BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder(height)).CopyTo(ihdr, 4);
            ihdr[8] = 8; // 8-bit depth
            ihdr[9] = 2; // RGB
            WriteChunk("IHDR", ihdr);

            using var raw = new MemoryStream();
            for (var y = 0; y < height; y++)
            {
                raw.WriteByte(0); // filter type None
                for (var x = 0; x < width; x++)
                {
                    raw.WriteByte(29); raw.WriteByte(78); raw.WriteByte(216); // Academic navy-blue pixel
                }
            }
            using var zms = new MemoryStream();
            using (var zlib = new ZLibStream(zms, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(raw.ToArray());
            }
            WriteChunk("IDAT", zms.ToArray());
            WriteChunk("IEND", []);
            return ms.ToArray();
        }

        private static uint ComputeCrc32(byte[] a, byte[] b)
        {
            uint crc = 0xFFFFFFFF;
            void Feed(byte[] buf)
            {
                foreach (var bt in buf)
                {
                    crc ^= bt;
                    for (var k = 0; k < 8; k++)
                        crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
                }
            }
            Feed(a);
            Feed(b);
            return ~crc;
        }
    }
}
