using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Literature;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Infrastructure.Export;

namespace SkiliteScholar.Tests.Export;

/// <summary>
/// Phase 7B.3 — Document Compilation, Citation Resolution, AI Commentary Separation,
/// Duplicate Heading Prevention, Native Word Numbering, Cover Page, Functional TOC,
/// and Document Studio UI Integrity Tests.
/// </summary>
public sealed class Phase7B3CompilationAndExportTests : IDisposable
{
    private readonly string _tempDir;

    public Phase7B3CompilationAndExportTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"skilite-p7b3-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void ResolveEvidenceMarkersInBlocks_ResolvesGenerationSpecificMarkers_DeduplicatesSameRef_AndLeavesUnmappedForReview()
    {
        var refA = Guid.NewGuid();
        var refB = Guid.NewGuid();
        var anchorA = Guid.NewGuid();
        var anchorB = Guid.NewGuid();

        var blocks = new List<StructuredBlock>
        {
            new("paragraph", "Justify",
                Runs: [new StructuredInlineRun("Face recognition improves attendance accuracy [E1, E2] while mobile verification reduces proxy signing [E3]. Unverified claim [E9].")])
        };

        // [E1] and [E2] are two passages from the SAME canonical reference (refA); [E3] is refB; [E9] is unmapped.
        var map = new Dictionary<int, ManuscriptSanitizationAndCitationResolver.ResolvedEvidenceTarget>
        {
            [1] = new(anchorA, refA, "(Sunaryono et al., 2019)"),
            [2] = new(anchorA, refA, "(Sunaryono et al., 2019)"),
            [3] = new(anchorB, refB, "(Mensah & Boateng, 2024)")
        };

        var resolved = ManuscriptSanitizationAndCitationResolver.ResolveEvidenceMarkersInBlocks(blocks, map);
        var runs = resolved[0].Runs!;

        // refA should appear once (deduplicated), refB once, and unmapped [E9] preserved without guessing!
        Assert.Single(runs, r => r.CitationAnchorId == anchorA && r.Text == "(Sunaryono et al., 2019)");
        Assert.Single(runs, r => r.CitationAnchorId == anchorB && r.Text == "(Mensah & Boateng, 2024)");

        var unresolved = ManuscriptSanitizationAndCitationResolver.FindUnresolvedEvidenceMarkers(resolved);
        Assert.Single(unresolved);
        Assert.Equal("[E9]", unresolved[0].Marker);
    }

    [Fact]
    public void SeparateAiCommentaryFromManuscript_RemovesMetaNotes_WithoutTouchingAcademicLimitations()
    {
        var raw = """
                  Digital attendance systems reduce manual register latency across university lecture halls.

                  Limitations of the Study: This pilot evaluation was limited to three faculties over one academic semester.

                  Note on evidence use: The supplied evidence identifiers [E1]-[E5] were referenced from the workspace context. Please verify missing publication dates before submission.
                  """;

        var (clean, commentary) = ManuscriptSanitizationAndCitationResolver.SeparateAiCommentaryFromManuscript(raw);

        Assert.Contains("Digital attendance systems reduce manual register latency", clean);
        Assert.Contains("Limitations of the Study: This pilot evaluation", clean);
        Assert.DoesNotContain("Note on evidence use", clean);
        Assert.Single(commentary);
        Assert.Contains("Note on evidence use", commentary[0]);
    }

    [Fact]
    public void StripDuplicateLeadingHeading_And_GroupConsecutiveListBlocks_FixHeadingsAndNumberedObjectives()
    {
        var rawBlocks = new List<StructuredBlock>
        {
            new("paragraph", "Left", Runs: [new StructuredInlineRun("## 1.4.2 Specific Objectives")]),
            new("numbered_list", "Left", ListItems: [[new StructuredInlineRun("Design a mobile attendance capture module.")]]),
            new("numbered_list", "Left", ListItems: [[new StructuredInlineRun("Implement facial verification for student check-in.")]]),
            new("numbered_list", "Left", ListItems: [[new StructuredInlineRun("Evaluate attendance accuracy across university courses.")]])
        };

        var deduped = ManuscriptSanitizationAndCitationResolver.StripDuplicateLeadingHeading(rawBlocks, "1.4.2", "Specific Objectives");
        Assert.Equal(3, deduped.Count);

        var grouped = ManuscriptSanitizationAndCitationResolver.GroupConsecutiveListBlocks(deduped);
        Assert.Single(grouped);
        Assert.Equal("numbered_list", grouped[0].BlockType);
        Assert.Equal(3, grouped[0].ListItems!.Count);
    }

    [Fact]
    public async Task AcademicDocxExporter_EmitsCoverPage_NativeWordNumbering_UpdateableTocField_AndRoundTripMetadata()
    {
        var workspaceId = Guid.NewGuid();
        var docId = Guid.NewGuid();
        var sec1Id = Guid.NewGuid();
        var sec2Id = Guid.NewGuid();

        var profile = new DocumentExportProfileDto(
            Id: Guid.NewGuid(),
            WorkspaceId: workspaceId,
            InstitutionName: "Takoradi Technical University",
            InstitutionLogoRelativePath: string.Empty,
            Faculty: "Faculty of Applied Sciences",
            Department: "Department of Computer Science",
            Programme: "BTech Software Engineering",
            ResearchTitle: "Design and Implementation of a Digital Student Attendance Management System for Universities",
            StudentName: "Kofi Mensah",
            IndexNumber: "TTU/2026/001",
            SupervisorName: "Dr. A. Boateng",
            AcademicYear: "2025/2026",
            Qualification: "Bachelor of Technology",
            SubmissionDate: "May 2026",
            PaperSize: PaperSizeKind.A4,
            Orientation: PageOrientationKind.Portrait,
            MarginTopInches: 1.0,
            MarginBottomInches: 1.0,
            MarginLeftInches: 1.25,
            MarginRightInches: 1.0,
            FontFamily: "Times New Roman",
            BodyFontSizePt: 12.0,
            LineSpacing: 1.5,
            ParagraphSpacingAfterPt: 6.0,
            FirstLineIndentInches: 0.0,
            HeadingDepthForToc: 3,
            FormattingSource: FormattingSourceKind.InstitutionalPreset,
            PresetName: "Institutional",
            PreliminaryStartPage: 1,
            MainStartPage: 1,
            HeaderText: string.Empty,
            FooterText: string.Empty,
            ShowPageBorder: false,
            ChapterPageBreaks: true,
            IncludeCoverPage: true,
            IncludeTitlePage: false,
            IncludeDeclaration: false,
            IncludeCertification: false,
            IncludeDedication: false,
            IncludeAcknowledgements: false,
            IncludeAbstract: false,
            IncludeTableOfContents: true,
            IncludeListOfFigures: false,
            IncludeListOfTables: false,
            IncludeListOfAbbreviations: false,
            IncludeReferences: true,
            IncludeAppendices: false,
            IncludeDraftWatermark: false,
            DeclarationText: string.Empty,
            CertificationText: string.Empty,
            DedicationText: string.Empty,
            AcknowledgementsText: string.Empty,
            AbstractText: string.Empty,
            Abbreviations: [],
            UpdatedUtc: DateTimeOffset.UtcNow);

        var req = new ExportCompilationRequest(
            WorkspaceId: workspaceId,
            Scope: ExportScopeKind.CompleteProject,
            CitationStyleOverride: CitationStyleOption.APA,
            IncludeCoverPage: true,
            IncludeTableOfContents: true,
            IncludeListOfFigures: false,
            IncludeListOfTables: false,
            IncludeReferences: true,
            IncludeAppendices: false);

        var sections = new List<CompiledSectionItem>
        {
            new(sec1Id, null, "1", "Introduction", "1 Introduction", 0, SectionClassification.Chapter,
                [new StructuredBlock("paragraph", "Justify", Runs: [new StructuredInlineRun("Attendance tracking is essential for university governance (Sunaryono et al., 2019).")])],
                "Attendance tracking is essential.", 10, 1),
            new(sec2Id, sec1Id, "1.4.2", "Specific Objectives", "1.4.2 Specific Objectives", 1, SectionClassification.Chapter,
                [
                    new StructuredBlock("numbered_list", "Left", ListItems:
                    [
                        [new StructuredInlineRun("Design a digital attendance platform.")],
                        [new StructuredInlineRun("Integrate biometric verification.")],
                        [new StructuredInlineRun("Validate reporting accuracy.")]
                    ])
                ],
                "Design a digital attendance platform.", 15, 1)
        };

        var bib = new List<CompiledBibliographyEntry>
        {
            new(Guid.NewGuid(), 1, "Sunaryono, D., Siswantoro, J., & Anggoro, R. (2019). An android based course attendance system using face recognition. Procedia Computer Science, 161, 123-130.", "[1]")
        };

        var toc = new List<CompiledTocEntry>
        {
            new(sec1Id, "1 Introduction", 0, "1", 1, IsPreliminary: false),
            new(sec2Id, "1.4.2 Specific Objectives", 1, "1", 1, IsPreliminary: false)
        };

        var snapshot = new CompiledDocumentSnapshot(
            Guid.NewGuid(), workspaceId, docId, 1, "Attendance Workspace",
            profile.ResearchTitle, "Complete Academic Project", CitationStyleOption.APA,
            PartialExportCitationPolicy.PreserveCompleteDocumentNumbering, DateTimeOffset.UtcNow,
            profile, req, new ExportValidationReportDto(false, 0, 0, []),
            sections, toc, [], [], bib, []);

        var manifest = new DocxRoundTripManifest(
            "1.0", Guid.NewGuid(), workspaceId, docId, 1, null, 0,
            CitationStyleOption.APA, ExportScopeKind.CompleteProject, DateTimeOffset.UtcNow,
            [new DocxManifestSectionEntry(sec1Id, null, "1", "Introduction", "1 Introduction", "sk_sec_1", 0, 10, "hash1", []),
             new DocxManifestSectionEntry(sec2Id, sec1Id, "1.4.2", "Specific Objectives", "1.4.2 Specific Objectives", "sk_sec_2", 1, 15, "hash2", [])],
            [], [], []);

        var outPath = Path.Combine(_tempDir, "attendance_report.docx");
        var exporter = new AcademicDocxExporter();
        var bytes = await exporter.ExportAsync(snapshot, outPath, DocxExportMode.EditableResearchDocument, manifest);
        Assert.True(bytes > 0);
        Assert.True(File.Exists(outPath));

        using var wordDoc = WordprocessingDocument.Open(outPath, isEditable: false);
        var main = wordDoc.MainDocumentPart!;
        var bodyText = main.Document!.Body!.InnerText;

        // 1. Cover page IS present in exported DOCX body
        Assert.Contains("TAKORADI TECHNICAL UNIVERSITY", bodyText);
        Assert.Contains("DESIGN AND IMPLEMENTATION OF A DIGITAL STUDENT ATTENDANCE MANAGEMENT SYSTEM FOR UNIVERSITIES", bodyText);
        Assert.Contains("BY Kofi Mensah", bodyText);

        // 2. Native Word NumberingDefinitionsPart exists & all 3 objective items share a native decimal NumberingId (no literal "1. " prefix)
        Assert.NotNull(main.NumberingDefinitionsPart);
        var orderedParas = main.Document.Body.Elements<Paragraph>()
            .Where(p => p.ParagraphProperties?.NumberingProperties?.NumberingId?.Val?.Value >= 2)
            .ToList();
        Assert.Equal(3, orderedParas.Count);
        Assert.Single(orderedParas.Select(p => p.ParagraphProperties!.NumberingProperties!.NumberingId!.Val!.Value).Distinct());
        Assert.DoesNotContain("1. Design", orderedParas[0].InnerText);

        // 3. Functional native Word TOC field AND DocumentSettingsPart UpdateFieldsOnOpen = true
        var fieldCodes = main.Document.Body.Descendants<FieldCode>().Select(f => f.Text).ToList();
        Assert.Contains(fieldCodes, f => f.Contains("TOC \\o", StringComparison.Ordinal));
        Assert.NotNull(main.DocumentSettingsPart);
        var updateFields = main.DocumentSettingsPart!.Settings!.Elements<UpdateFieldsOnOpen>().FirstOrDefault();
        Assert.NotNull(updateFields);
        Assert.True(updateFields!.Val?.Value ?? false);

        // 4. Round-trip Custom XML Part preserved in EditableResearchDocument mode
        Assert.NotEmpty(main.CustomXmlParts);
    }

    [Fact]
    public void ExportDocumentsViewXaml_MeetsPhase7B3DocumentStudioContracts()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SkiliteScholar.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);

        var xaml = File.ReadAllText(Path.Combine(dir!.FullName, "SkiliteScholar.Desktop", "Views", "Pages", "ExportDocumentsView.xaml"));
        var vm = File.ReadAllText(Path.Combine(dir.FullName, "SkiliteScholar.Desktop", "ViewModels", "Pages", "ExportDocumentsViewModel.cs"));

        Assert.DoesNotMatch(new Regex(@"#[0-9A-Fa-f]{6,8}\b"), xaml);
        Assert.Contains("EnumDisplayItemTemplate", xaml);
        Assert.Contains("IsEntireProjectSelected", xaml);
        Assert.Contains("IsSelectedContentMode", xaml);
        Assert.Contains("ShowSingleSectionSelector", xaml);
        Assert.Contains("ShowMultiChapterSelector", xaml);
        Assert.Contains("ToggleConfigPanelCommand", xaml);
        Assert.Contains("ToggleValidationPanelCommand", xaml);
        Assert.Contains("OpenCitationRepairDialogCommand", xaml);
        Assert.Contains("ApplyApprovedCitationRepairsCommand", xaml);
        Assert.Contains("ExportDraftDocxCommand", xaml);
        Assert.Contains("ExportFinalSubmissionDocxCommand", xaml);
        Assert.Contains("SyncWorkspaceCitationStyleCommand", xaml);
        Assert.Contains("FitPageZoomCommand", xaml);
        Assert.Contains("FitWidthZoomCommand", xaml);
        Assert.Contains("OpenLastExportedDocumentCommand", xaml);
        Assert.Contains("PreviewPageStatusBarText", xaml);

        // Internal page banner must no longer be printed inside PreviewPageRenderedText
        Assert.DoesNotContain("[Page {value.PhysicalPageIndex} | Display Number:", vm);
    }
}
