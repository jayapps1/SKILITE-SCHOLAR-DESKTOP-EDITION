using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure;
using SkiliteScholar.Infrastructure.Citations;
using SkiliteScholar.Infrastructure.Diagrams;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Writer;

/// <summary>
/// Phase 7D — Academic Quality, Institutional Compliance and Submission Acceptance regression suite.
/// Covers discipline-neutrality, research-stage governance, citation style matrix across all 8 styles,
/// institutional template compliance &amp; submission preflight, and controlled synthetic Proposal +
/// Completed Research Report DOCX/PDF exports.
/// </summary>
public sealed partial class Phase7DAcademicQualityAndComplianceTests
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    // ─── 1. Discipline-Neutrality Across Non-Software & Software Studies ──────

    [Fact]
    public void DisciplineNeutrality_NonSoftwareBusinessAndEducation_NoSoftwareLeakage()
    {
        Assert.False(ResearchDecisionGovernor.IsSoftwareEngineeringProject("Business Management Empirical Study"));
        Assert.False(ResearchDecisionGovernor.IsSoftwareEngineeringProject("Education Curriculum Evaluation"));
        Assert.False(ResearchDecisionGovernor.IsSoftwareEngineeringProject("Social Science Qualitative Research"));
        Assert.False(ResearchDecisionGovernor.IsSoftwareEngineeringProject("Literature-Based Systematic Review"));
        Assert.False(ResearchDecisionGovernor.IsSoftwareEngineeringProject(null));

        Assert.True(ResearchDecisionGovernor.IsSoftwareEngineeringProject("Software Engineering Web Application"));
        Assert.True(ResearchDecisionGovernor.IsSoftwareEngineeringProject("Information Technology Project"));
        Assert.True(ResearchDecisionGovernor.IsSoftwareEngineeringProject("Business Study", technologyStack: "React + PostgreSQL"));

        // AI writing directives for non-software disciplines must not inject software architecture/implementation jargon
        var propDirective = ResearchDocumentTypeMetadata.GetAiWritingDirective(ResearchDocumentType.ResearchProposal, isSoftwareProject: false);
        Assert.DoesNotContain("architecture", propDirective, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("planned research methodology", propDirective, StringComparison.OrdinalIgnoreCase);

        var repDirective = ResearchDocumentTypeMetadata.GetAiWritingDirective(ResearchDocumentType.ResearchReport, isSoftwareProject: false);
        Assert.DoesNotContain("architecture", repDirective, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("empirical data collection", repDirective, StringComparison.OrdinalIgnoreCase);

        // Section purpose classification must not misclassify non-software headings into software-only purposes
        Assert.Equal(AcademicSectionPurpose.LiteratureReviewConcepts,
            AcademicContentPlanner.ClassifyPurpose(SectionClassification.LiteratureReview, "2.2 Empirical Review of Pedagogical Interventions", isSoftwareProject: false));
        Assert.Equal(AcademicSectionPurpose.General,
            AcademicContentPlanner.ClassifyPurpose(SectionClassification.Custom, "3.3 Curriculum Development Process", isSoftwareProject: false));
        Assert.Equal(AcademicSectionPurpose.Results,
            AcademicContentPlanner.ClassifyPurpose(SectionClassification.Results, "4.2 Hypothesis Testing and Statistical Evaluation", isSoftwareProject: false));

        // Even in software projects, "Curriculum Development" and "Hypothesis Testing" must not map to software Implementation
        Assert.NotEqual(AcademicSectionPurpose.Implementation,
            AcademicContentPlanner.ClassifyPurpose(SectionClassification.Custom, "Curriculum Development", isSoftwareProject: true));
        Assert.NotEqual(AcademicSectionPurpose.Implementation,
            AcademicContentPlanner.ClassifyPurpose(SectionClassification.Custom, "Hypothesis Testing", isSoftwareProject: true));

        // Non-software plans must not recommend software-only artefacts
        var nonSwPlan = AcademicContentPlanner.BuildPlan(
            SectionClassification.SystemArchitecture,
            "3.1 Analytical Design",
            AcademicVisualPreference.Automatic,
            isSoftwareProject: false);
        Assert.DoesNotContain(AcademicArtefactKind.ArchitectureDiagram, nonSwPlan.RecommendedArtefacts);
        Assert.DoesNotContain(AcademicArtefactKind.EntityRelationshipDiagram, nonSwPlan.RecommendedArtefacts);
        Assert.DoesNotContain(AcademicArtefactKind.FunctionalRequirementsTable, nonSwPlan.RecommendedArtefacts);

        // Non-software decision conflict checks must not trigger database/mobile-platform software rules
        var nonSwConflicts = ResearchDecisionGovernor.DetectDecisionConflicts(
            "3.1 Data Storage and Survey Tools",
            AcademicSectionPurpose.Methodology,
            "Institutional records exported from Oracle Database will be analyzed qualitatively alongside mobile application usage logs.",
            decisions: [],
            implementationStatus: ProjectImplementationStatus.Proposed,
            isDiagramSource: false,
            isSoftwareProject: false);
        Assert.DoesNotContain(nonSwConflicts, c => c.Code is "DEC_UNCONFIRMED_DATABASE" or "DEC_UNCONFIRMED_PLATFORM");
    }

    // ─── 2. Research Stage Awareness, Historical UAT-002 & False-Positive Protection ───

    [Fact]
    public void ResearchStageAwareness_ProposalVsCompleted_QuestionnaireInRq_SdlcConflation_AndUat002()
    {
        // A. Proposal-stage fabricated completed empirical claims MUST be flagged
        var fabricatedProposalText = "Interviews were conducted with 30 participants and respondents reported that 85% preferred digital attendance. Testing showed that the prototype achieved 94.5% accuracy.";
        var proposalConflicts = ResearchDecisionGovernor.DetectDecisionConflicts(
            "3.4 Data Collection and Evaluation",
            AcademicSectionPurpose.Methodology,
            fabricatedProposalText,
            decisions: [],
            implementationStatus: ProjectImplementationStatus.Proposed,
            isDiagramSource: false,
            isSoftwareProject: true);
        Assert.Contains(proposalConflicts, c => c.Code == "DEC_PROPOSAL_COMPLETED_CLAIM");

        // B. Proposal-stage prospective/planned wording MUST NOT be flagged as fabricated results
        var plannedProposalText = "Semi-structured interviews will be conducted with purposively sampled participants, and statistical analysis is expected to reveal adoption patterns. The proposed 6-month timeline covers design and evaluation across a total of 500 schools.";
        var plannedConflicts = ResearchDecisionGovernor.DetectDecisionConflicts(
            "3.4 Planned Data Collection",
            AcademicSectionPurpose.Methodology,
            plannedProposalText,
            decisions: [],
            implementationStatus: ProjectImplementationStatus.Proposed,
            isDiagramSource: false,
            isSoftwareProject: false);
        Assert.DoesNotContain(plannedConflicts, c => c.Code is "DEC_PROPOSAL_COMPLETED_CLAIM" or "DEC_UNCONFIRMED_DURATION");

        // C. Cited prior literature in Chapter 1 MUST NOT be flagged as fabricated proposal results (inline [E1], [1], or Author-Year)
        var citedPriorLit = "Prior empirical evaluation in secondary institutions demonstrated that respondents reported lower absenteeism [E1]. Similarly, (Masalha, 2020) documented that testing showed a 92% reduction in proxy attendance [2].";
        var citedConflicts = ResearchDecisionGovernor.DetectDecisionConflicts(
            "1.1 Background of the Study",
            AcademicSectionPurpose.Background,
            citedPriorLit,
            decisions: [],
            implementationStatus: ProjectImplementationStatus.Proposed,
            isDiagramSource: false,
            isSoftwareProject: true);
        Assert.DoesNotContain(citedConflicts, c => c.Code == "DEC_PROPOSAL_COMPLETED_CLAIM");

        // D. Questionnaire items placed inside Research Questions MUST be flagged
        var rqWithSurveyItems = "1. What is your age?\n2. On a scale of 1 to 5, how strongly agree are you with digital learning?";
        var rqConflicts = ResearchDecisionGovernor.DetectDecisionConflicts(
            "1.5 Research Questions",
            AcademicSectionPurpose.ResearchQuestions,
            rqWithSurveyItems,
            decisions: [],
            implementationStatus: ProjectImplementationStatus.Proposed,
            isDiagramSource: false,
            isSoftwareProject: false);
        Assert.Contains(rqConflicts, c => c.Code == "DEC_QUESTIONNAIRE_IN_RQ");

        // E. Research Methodology vs. Software Development Methodology (SDLC) conflation MUST be flagged
        var conflatedMeth = "For this study, the research methodology is Agile Scrum to iteratively build modules.";
        var methConflicts = ResearchDecisionGovernor.DetectDecisionConflicts(
            "3.1 Research Methodology",
            AcademicSectionPurpose.Methodology,
            conflatedMeth,
            decisions: [],
            implementationStatus: ProjectImplementationStatus.Proposed,
            isDiagramSource: false,
            isSoftwareProject: true);
        Assert.Contains(methConflicts, c => c.Code == "DEC_METHODOLOGY_SDLC_CONFLATION");

        // F. Historical UAT-002 negative regression fixture: abruptly terminated sentence "Interview transcripts will"
        var uat002Blocks = new List<StructuredBlock>
        {
            new("paragraph", Runs: [new StructuredInlineRun("Qualitative data will be coded thematically using NVivo. Interview transcripts will")])
        };
        var uat002Findings = AcademicCompletenessAnalyzer.AssessStructuredBlocks(uat002Blocks, "3.5 Data Analysis");
        Assert.Contains(uat002Findings, f => f.IsCritical);

        // G. Proposal-stage concise background overview with 2 prospective statements must NOT false-positive as placeholder writing
        var proposalBgBlocks = new List<StructuredBlock>
        {
            new("paragraph", Runs: [new StructuredInlineRun("Higher education institutions increasingly adopt digital governance systems to improve accountability across academic departments. This section will outline the institutional context, historical attendance challenges, and policy drivers motivating the proposed inquiry. The following concepts will be examined in detail within the broader empirical framework of higher education administration and organizational effectiveness across sub-Saharan universities.")])
        };
        var bgPlaceholder = AcademicQualityAnalyzer.DetectPlaceholderWriting(proposalBgBlocks, "1.1 Background", AcademicSectionPurpose.Background, isProposalStage: true);
        Assert.Null(bgPlaceholder);
    }

    // ─── 3. Citation Style Verification Matrix Across All 8 Supported Styles ──

    [Fact]
    public void CitationFormattingEngine_AllEightStyles_EdgeCasesAndDoiNormalization()
    {
        var engine = new CitationFormattingEngine();

        var journalWithFullDoi = MakeRef(
            title: "Biometric Attendance Governance in Higher Education",
            sourceType: AcademicSourceType.JournalArticle,
            authors: [Author("Masalha", "Fadi", 0), Author("Hirzallah", "Nael", 1)],
            year: 2020,
            container: "International Journal of Advanced Computer Science",
            volume: "11", issue: "4", pages: "120-128",
            doi: "https://doi.org/10.14569/IJACSA.2020.0110417");

        var bookWithEdition = MakeRef(
            title: "Research Design: Qualitative, Quantitative, and Mixed Methods Approaches",
            sourceType: AcademicSourceType.Book,
            authors: [Author("Creswell", "John", 0)],
            year: 2023,
            publisher: "SAGE Publications",
            edition: "6th");

        var confPaper = MakeRef(
            title: "Offline-First Synchronization for Academic Desktop Tools",
            sourceType: AcademicSourceType.ConferencePaper,
            authors: [Author("Mensah", "Kwame", 0), Author("Agyemang", "Abena", 1), Author("Boateng", "Kofi", 2)],
            year: 2024,
            container: "IEEE International Conference on Software Engineering",
            pages: "45-52",
            doi: "10.1109/ICSE.2024.00012");

        var websiteWithAccess = MakeRef(
            title: "Guidelines for Institutional Research Ethics",
            sourceType: AcademicSourceType.Website,
            authors: [OrgAuthor("World Health Organization", 0)],
            year: null,
            publisher: "WHO",
            url: "https://www.who.int/ethics/research",
            accessDate: "2026-03-10");

        var mononymousBook = MakeRef(
            title: "Nicomachean Ethics",
            sourceType: AcademicSourceType.Book,
            authors: [new ReferenceAuthorDto(Guid.NewGuid(), "Aristotle", "Aristotle", null, false, false, 0)],
            year: 2009,
            publisher: "Oxford University Press");

        var datasetRef = MakeRef(
            title: "Synthetic Attendance Benchmark Corpus",
            sourceType: AcademicSourceType.Dataset,
            authors: [Author("Adams", "Esi", 0)],
            year: 2025,
            publisher: "Zenodo",
            doi: "10.5281/zenodo.123456");

        var softwareRef = MakeRef(
            title: "Skilite Scholar Statistical Engine",
            sourceType: AcademicSourceType.SoftwareDocumentation,
            authors: [Author("Osei", "Yaw", 0)],
            year: 2026,
            publisher: "Skilite Research",
            url: "https://example.org/skilite-stats");

        // 1. DOI double-prefix guard across ALL 8 styles
        foreach (CitationStyleOption style in Enum.GetValues<CitationStyleOption>())
        {
            var entry = engine.FormatBibliographyEntry(style, journalWithFullDoi, assignedNumber: 1);
            Assert.DoesNotContain("https://doi.org/https://doi.org/", entry, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("doi: https://doi.org/", entry, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("doi:https://doi.org/", entry, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("10.14569/IJACSA.2020.0110417", entry);
        }

        // 2. APA 7th: Edition formatting (no double period), [Data set], [Computer software], alphabetical multi-source parenthetical sorting
        var apaBook = engine.FormatBibliographyEntry(CitationStyleOption.APA, bookWithEdition);
        Assert.Contains("Approaches (6th ed.).", apaBook);
        Assert.DoesNotContain(". (6th ed.)", apaBook);
        Assert.Contains("[Data set].", engine.FormatBibliographyEntry(CitationStyleOption.APA, datasetRef));
        Assert.Contains("[Computer software].", engine.FormatBibliographyEntry(CitationStyleOption.APA, softwareRef));
        var apaGroup = engine.FormatInTextCitationGroup(CitationStyleOption.APA,
            [(confPaper, null, null, null), (datasetRef, null, null, null)]);
        Assert.Equal("(Adams, 2025; Mensah et al., 2024)", apaGroup);

        // 3. IEEE: Book spacing (no missing space / double space), Conference "in Proc.", Dataset/Software descriptors
        var ieeeBook = engine.FormatBibliographyEntry(CitationStyleOption.IEEE, bookWithEdition, assignedNumber: 2);
        Assert.Contains("Approaches. SAGE Publications, 2023.", ieeeBook);
        Assert.DoesNotContain("  ", ieeeBook);
        var ieeeConf = engine.FormatBibliographyEntry(CitationStyleOption.IEEE, confPaper, assignedNumber: 3);
        Assert.Contains("in Proc. IEEE International Conference", ieeeConf);
        Assert.Contains("[Dataset]", engine.FormatBibliographyEntry(CitationStyleOption.IEEE, datasetRef, assignedNumber: 4));
        Assert.Contains("[Software]", engine.FormatBibliographyEntry(CitationStyleOption.IEEE, softwareRef, assignedNumber: 5));

        // 4. Chicago: 3 authors listed fully (not collapsed to et al.), direct order for 2nd/3rd authors, standalone book unquoted, no "et al.."
        var chicagoConf = engine.FormatBibliographyEntry(CitationStyleOption.Chicago, confPaper);
        Assert.Contains("Mensah, Kwame, Abena Agyemang, and Kofi Boateng.", chicagoConf);
        var chicagoBook = engine.FormatBibliographyEntry(CitationStyleOption.Chicago, bookWithEdition);
        Assert.DoesNotContain("\"Research Design", chicagoBook);
        var elevenAuthors = Enumerable.Range(1, 11).Select(i => Author($"Author{i}", $"First{i}", i - 1)).ToList();
        var manyAuthorRef = MakeRef("Large Consortium Study", AcademicSourceType.JournalArticle, elevenAuthors, 2024, container: "Nature");
        var chicagoMany = engine.FormatBibliographyEntry(CitationStyleOption.Chicago, manyAuthorRef);
        Assert.Contains("et al. 2024.", chicagoMany);
        Assert.DoesNotContain("et al..", chicagoMany);

        // 5. MLA 9: Preserves locator without year, omits "n.d." for undated website, standalone book unquoted, no "et al.."
        Assert.Equal("(Creswell 42)", engine.FormatInTextCitationGroup(CitationStyleOption.MLA, [(bookWithEdition, null, null, "42")]));
        Assert.Equal("Creswell (42-45)", engine.FormatInTextCitationGroup(CitationStyleOption.MLA, [(bookWithEdition, null, null, "42-45")], isNarrative: true));
        var mlaWeb = engine.FormatBibliographyEntry(CitationStyleOption.MLA, websiteWithAccess);
        Assert.DoesNotContain("n.d.", mlaWeb);
        var mlaMany = engine.FormatBibliographyEntry(CitationStyleOption.MLA, manyAuthorRef);
        Assert.DoesNotContain("et al..", mlaMany);
        Assert.DoesNotContain("\"Nicomachean Ethics", engine.FormatBibliographyEntry(CitationStyleOption.MLA, mononymousBook));

        // 6. Harvard: Standalone book unquoted; article single-quoted
        Assert.DoesNotContain("'Research Design", engine.FormatBibliographyEntry(CitationStyleOption.Harvard, bookWithEdition));
        Assert.Contains("'Biometric Attendance Governance", engine.FormatBibliographyEntry(CitationStyleOption.Harvard, journalWithFullDoi));

        // 7. Vancouver (ICMJE): Website URL + AccessDate, locator preserved, NO italic runs on journal name
        var vancWeb = engine.FormatBibliographyEntry(CitationStyleOption.Vancouver, websiteWithAccess, assignedNumber: 6);
        Assert.Contains("Available from: https://www.who.int/ethics/research", vancWeb);
        Assert.Contains("[cited 2026-03-10]", vancWeb);
        Assert.Equal("(1 p. 15)", engine.FormatInTextCitationGroup(CitationStyleOption.Vancouver, [(journalWithFullDoi, 1, null, "p. 15")]));
        var vancRuns = engine.FormatBibliographyEntryRuns(CitationStyleOption.Vancouver, journalWithFullDoi, assignedNumber: 1);
        Assert.All(vancRuns, run => Assert.False(run.Italic));

        // 8. Mononymous + Corporate authors in-text
        Assert.Equal("(Aristotle, 2009)", engine.FormatInTextCitationGroup(CitationStyleOption.APA, [(mononymousBook, null, null, null)]));
        Assert.Equal("(World Health Organization, n.d.)", engine.FormatInTextCitationGroup(CitationStyleOption.APA, [(websiteWithAccess, null, null, null)]));
    }

    // ─── 4. Institutional Template Compliance & Submission Preflight ──────────

    [Fact]
    public async Task SubmissionPreflight_DetectsTemplateDeviations_EmptyPrelims_Watermark_TitleMismatch_AndDecisionConflicts()
    {
        using var scope = new IsolatedStorageScope();
        var (sp, userId) = await InitializeHostAsync(scope);
        var wsId = await SeedPreflightFixtureAsync(scope, userId);

        var compiler = sp.GetRequiredService<IAcademicDocumentCompiler>();
        var sw = Stopwatch.StartNew();
        var compiled = await compiler.CompileAsync(new ExportCompilationRequest(
            WorkspaceId: wsId,
            Scope: ExportScopeKind.CompleteProject,
            IncludeCoverPage: true,
            IncludeTableOfContents: true,
            IncludeReferences: true,
            IncludeDraftWatermark: true));
        sw.Stop();

        var codes = compiled.Validation.Issues.Select(i => i.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Institutional template compliance advisories
        Assert.Contains("EXP_TEMPLATE_FONT_DEVIATION", codes);
        Assert.Contains("EXP_TEMPLATE_FONTSIZE_DEVIATION", codes);
        Assert.Contains("EXP_TEMPLATE_LINESPACING_DEVIATION", codes);
        Assert.Contains("EXP_TEMPLATE_MARGIN_DEVIATION", codes);
        Assert.Contains("EXP_TEMPLATE_PAPER_DEVIATION", codes);
        Assert.Contains("EXP_TEMPLATE_MISSING_SECTION", codes);

        // Cover, preliminary pages, and watermark readiness advisories
        Assert.Contains("EXP_COVER_TITLE_MISMATCH", codes);
        Assert.Contains("EXP_COVER_LOGO_MISSING", codes);
        Assert.Contains("EXP_EMPTY_PRELIM_PAGE", codes);
        Assert.Contains("EXP_DRAFT_WATERMARK_ACTIVE", codes);

        // Research decision governance advisory surfaced in preflight
        Assert.Contains("DEC_PROPOSAL_COMPLETED_CLAIM", codes);

        // None of these academic/template advisories should block draft export
        Assert.False(compiled.Validation.HasBlockingErrors);
        Assert.True(sw.ElapsedMilliseconds < 5000, $"Preflight compilation took too long: {sw.ElapsedMilliseconds} ms");
    }

    // ─── 5. Controlled Synthetic Submission Artifacts (Proposal + Completed Report) ───

    [Fact]
    public async Task ControlledSubmissionArtifacts_ProposalAndCompletedReport_ExportDocxPdfAndComplianceReports()
    {
        using var scope = new IsolatedStorageScope();
        var (sp, userId) = await InitializeHostAsync(scope);

        var compiler = sp.GetRequiredService<IAcademicDocumentCompiler>();
        var docxExporter = sp.GetRequiredService<IDocxDocumentExporter>();
        var pdfExporter = sp.GetRequiredService<IPdfDocumentExporter>();

        var outputDir = Path.Combine(@"D:\SkiliteScholarDesktop\TestOutputs", "Phase7D_SubmissionAcceptance");
        Directory.CreateDirectory(outputDir);

        // 1. Controlled Synthetic Academic Proposal (Education / Mixed-Methods, APA 7th, Proposed Stage)
        var propWsId = await SeedSyntheticProposalAsync(scope, sp, userId);
        var swPropCompile = Stopwatch.StartNew();
        var propCompiled = await compiler.CompileAsync(new ExportCompilationRequest(
            WorkspaceId: propWsId,
            Scope: ExportScopeKind.CompleteProject,
            CitationStyleOverride: CitationStyleOption.APA,
            IncludeCoverPage: true,
            IncludeTableOfContents: true,
            IncludeListOfFigures: true,
            IncludeListOfTables: true,
            IncludeReferences: true,
            IncludeDraftWatermark: false));
        swPropCompile.Stop();

        var propDocxPath = Path.Combine(outputDir, "Synthetic_Academic_Proposal_Education.docx");
        var propPdfPath = Path.Combine(outputDir, "Synthetic_Academic_Proposal_Education.pdf");

        var swPropDocx = Stopwatch.StartNew();
        await docxExporter.ExportAsync(propCompiled, propDocxPath);
        swPropDocx.Stop();

        var swPropPdf = Stopwatch.StartNew();
        await pdfExporter.ExportAsync(propCompiled, propPdfPath);
        swPropPdf.Stop();

        Assert.True(File.Exists(propDocxPath));
        Assert.True(File.Exists(propPdfPath));
        Assert.False(propCompiled.Validation.HasBlockingErrors);
        Assert.DoesNotContain(propCompiled.Validation.Issues, i => i.Code.StartsWith("EXP_TEMPLATE_", StringComparison.Ordinal));
        Assert.DoesNotContain(propCompiled.Validation.Issues, i => i.Code == "DEC_PROPOSAL_COMPLETED_CLAIM");

        var propXmlStats = InspectDocxOpenXml(propDocxPath);
        Assert.True(propXmlStats.TableCount >= 1);
        Assert.True(propXmlStats.DrawingCount >= 1);
        Assert.Contains("Times New Roman", propXmlStats.DocumentXml);
        Assert.DoesNotContain("NimbusRomNo9L-Regu", propXmlStats.DocumentXml);
        Assert.DoesNotContain("NimbusRomNo9L-Regu", propXmlStats.StylesXml);
        AssertValidPdfBytes(propPdfPath);

        // 2. Controlled Synthetic Completed Research Report (Software Engineering, IEEE, Completed Stage)
        var repWsId = await SeedSyntheticCompletedReportAsync(scope, sp, userId);
        var swRepCompile = Stopwatch.StartNew();
        var repCompiled = await compiler.CompileAsync(new ExportCompilationRequest(
            WorkspaceId: repWsId,
            Scope: ExportScopeKind.CompleteProject,
            CitationStyleOverride: CitationStyleOption.IEEE,
            IncludeCoverPage: true,
            IncludeTableOfContents: true,
            IncludeListOfFigures: true,
            IncludeListOfTables: true,
            IncludeReferences: true,
            IncludeDraftWatermark: false));
        swRepCompile.Stop();

        var repDocxPath = Path.Combine(outputDir, "Synthetic_Completed_Research_Report_SoftwareEng.docx");
        var repPdfPath = Path.Combine(outputDir, "Synthetic_Completed_Research_Report_SoftwareEng.pdf");

        var swRepDocx = Stopwatch.StartNew();
        await docxExporter.ExportAsync(repCompiled, repDocxPath);
        swRepDocx.Stop();

        var swRepPdf = Stopwatch.StartNew();
        await pdfExporter.ExportAsync(repCompiled, repPdfPath);
        swRepPdf.Stop();

        Assert.True(File.Exists(repDocxPath));
        Assert.True(File.Exists(repPdfPath));
        Assert.False(repCompiled.Validation.HasBlockingErrors);
        Assert.DoesNotContain(repCompiled.Validation.Issues, i => i.Code.StartsWith("EXP_TEMPLATE_", StringComparison.Ordinal));

        var repXmlStats = InspectDocxOpenXml(repDocxPath);
        Assert.True(repXmlStats.TableCount >= 2);
        Assert.True(repXmlStats.DrawingCount >= 2);
        Assert.Contains("Times New Roman", repXmlStats.DocumentXml);
        Assert.DoesNotContain("NimbusRomNo9L-Regu", repXmlStats.DocumentXml);
        AssertValidPdfBytes(repPdfPath);

        var summary = new
        {
            GeneratedUtc = DateTimeOffset.UtcNow,
            Notice = "CONTROLLED SYNTHETIC TEST FIXTURES ONLY — NOT REAL RESEARCH SUBMISSIONS",
            Proposal = new
            {
                Discipline = "Education / Mixed-Methods (Non-Software)",
                CitationStyle = "APA 7th",
                PageCount = propCompiled.Pages.Count,
                SectionCount = propCompiled.Sections.Count,
                TableCount = propXmlStats.TableCount,
                DrawingCount = propXmlStats.DrawingCount,
                CompileMs = swPropCompile.ElapsedMilliseconds,
                DocxMs = swPropDocx.ElapsedMilliseconds,
                PdfMs = swPropPdf.ElapsedMilliseconds,
                BlockingErrors = propCompiled.Validation.BlockingErrorCount,
                Warnings = propCompiled.Validation.WarningCount,
                DocxBytes = new FileInfo(propDocxPath).Length,
                PdfBytes = new FileInfo(propPdfPath).Length
            },
            CompletedReport = new
            {
                Discipline = "Software Engineering",
                CitationStyle = "IEEE",
                PageCount = repCompiled.Pages.Count,
                SectionCount = repCompiled.Sections.Count,
                TableCount = repXmlStats.TableCount,
                DrawingCount = repXmlStats.DrawingCount,
                CompileMs = swRepCompile.ElapsedMilliseconds,
                DocxMs = swRepDocx.ElapsedMilliseconds,
                PdfMs = swRepPdf.ElapsedMilliseconds,
                BlockingErrors = repCompiled.Validation.BlockingErrorCount,
                Warnings = repCompiled.Validation.WarningCount,
                DocxBytes = new FileInfo(repDocxPath).Length,
                PdfBytes = new FileInfo(repPdfPath).Length
            }
        };

        await File.WriteAllTextAsync(
            Path.Combine(outputDir, "Phase7D_Preflight_And_Compliance_Summary.json"),
            JsonSerializer.Serialize(summary, JsonOpts));
    }

    // ─── Helpers ──────────────────────────────────────────────────────────────

    private static async Task<(ServiceProvider Sp, Guid UserId)> InitializeHostAsync(IsolatedStorageScope scope)
    {
        Directory.CreateDirectory(scope.RootDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(scope.Paths.DatabaseFilePath)!);
        await using (var initDb = scope.ContextFactory.CreateDbContext())
        {
            await initDb.Database.MigrateAsync();
        }

        var userId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            db.ResearcherAccounts.Add(new ResearcherAccount
            {
                Id = userId,
                NormalizedPhoneNumber = $"+23320{Random.Shared.Next(1000000, 9999999)}",
                CreatedUtc = now,
                UpdatedUtc = now
            });
            await db.SaveChangesAsync();
        }

        var sc = new ServiceCollection();
        sc.AddLogging();
        sc.AddInfrastructure(scope.Paths);
        var sp = sc.BuildServiceProvider();

        var userCtx = (CurrentUserContext)sp.GetRequiredService<ICurrentUserContext>();
        userCtx.SetAuthenticated(userId, "Phase 7D Researcher", "PR", "+233200000074", null, Guid.NewGuid());
        return (sp, userId);
    }

    private static async Task<Guid> SeedPreflightFixtureAsync(IsolatedStorageScope scope, Guid userId)
    {
        var wsId = Guid.NewGuid();
        var docId = Guid.NewGuid();
        var tplId = Guid.NewGuid();
        var tplSec1Id = Guid.NewGuid();
        var now = DateTime.UtcNow;

        await using var db = scope.ContextFactory.CreateDbContext();
        db.Workspaces.Add(new Workspace
        {
            Id = wsId,
            OwnerResearcherId = userId,
            Title = "Synthetic Compliance Workspace",
            ShortDescription = "Phase 7D preflight fixture",
            DocumentType = ResearchDocumentType.ResearchProposal,
            ResearchMode = ResearchMode.Hybrid,
            Status = WorkspaceStatus.Active,
            CreatedUtc = now,
            UpdatedUtc = now,
            LastOpenedUtc = now
        });

        var tpl = new ResearchTemplate
        {
            Id = tplId,
            WorkspaceId = wsId,
            Name = "Synthetic University Standard",
            Status = TemplateStatus.Active,
            Formatting = TemplateFormattingOptions.CreateDefault(),
            CreatedUtc = now,
            UpdatedUtc = now
        };
        tpl.Sections.Add(new ResearchTemplateSection
        {
            Id = tplSec1Id,
            ResearchTemplateId = tplId,
            Title = "Chapter 1: Introduction",
            Classification = SectionClassification.Background,
            DisplayOrder = 0,
            NestingLevel = 0,
            IsOptional = false,
            CreatedUtc = now,
            UpdatedUtc = now
        });
        tpl.Sections.Add(new ResearchTemplateSection
        {
            Id = Guid.NewGuid(),
            ResearchTemplateId = tplId,
            Title = "Ethical Considerations",
            Classification = SectionClassification.Methodology,
            DisplayOrder = 1,
            NestingLevel = 0,
            IsOptional = false,
            CreatedUtc = now,
            UpdatedUtc = now
        });
        db.ResearchTemplates.Add(tpl);

        db.ResearchStarters.Add(new SkiliteScholar.Domain.ResearchStarter.ResearchStarter
        {
            Id = Guid.NewGuid(),
            WorkspaceId = wsId,
            ProjectTitle = "Synthetic Compliance Workspace",
            ProjectType = "Education Qualitative Study",
            ImplementationStatus = ProjectImplementationStatus.Proposed,
            CreatedUtc = now,
            UpdatedUtc = now
        });

        db.ResearchDocuments.Add(new ResearchDocument
        {
            Id = docId,
            WorkspaceId = wsId,
            Title = "Synthetic Compliance Manuscript",
            CitationStyle = CitationStyleOption.APA,
            CreatedUtc = now,
            UpdatedUtc = now
        });

        var prose = "Interviews were conducted with 40 teachers and respondents reported significant improvements in classroom engagement.";
        db.ResearchDocumentSections.Add(new ResearchDocumentSection
        {
            Id = Guid.NewGuid(),
            ResearchDocumentId = docId,
            TemplateSectionId = tplSec1Id,
            DisplayNumber = "1",
            Title = "Chapter 1: Introduction",
            Classification = SectionClassification.Background,
            DisplayOrder = 0,
            NestingLevel = 0,
            StructuredContentJson = JsonSerializer.Serialize(new StructuredSectionContent(1,
            [
                new("paragraph", Runs: [new StructuredInlineRun(prose)])
            ]), JsonOpts),
            PlainTextSnapshot = prose,
            WordCount = 15,
            ConcurrencyVersion = 1,
            CreatedUtc = now,
            UpdatedUtc = now
        });

        db.DocumentExportProfiles.Add(new DocumentExportProfile
        {
            Id = Guid.NewGuid(),
            WorkspaceId = wsId,
            InstitutionName = "Synthetic State University",
            InstitutionLogoRelativePath = @"D:\NonExistent\missing_logo.png",
            ResearchTitle = "Mismatched Cover Title",
            StudentName = "Synthetic Student",
            FontFamily = "Calibri",
            BodyFontSizePt = 11.0,
            LineSpacing = 2.0,
            PaperSize = PaperSizeKind.Letter,
            Orientation = PageOrientationKind.Portrait,
            MarginTopInches = 0.5,
            MarginBottomInches = 1.0,
            MarginLeftInches = 0.75,
            MarginRightInches = 1.0,
            IncludeCoverPage = true,
            IncludeAbstract = true,
            AbstractText = string.Empty,
            IncludeDraftWatermark = true,
            UpdatedUtc = now
        });

        await db.SaveChangesAsync();
        return wsId;
    }

    private static async Task<Guid> SeedSyntheticProposalAsync(IsolatedStorageScope scope, ServiceProvider sp, Guid userId)
    {
        var wsId = Guid.NewGuid();
        var docId = Guid.NewGuid();
        var ch1Id = Guid.NewGuid();
        var ch2Id = Guid.NewGuid();
        var ch3Id = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var projectTitle = "Evaluating Blended Learning Adoption in Secondary Schools (Synthetic Fixture)";

        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            db.Workspaces.Add(new Workspace
            {
                Id = wsId,
                OwnerResearcherId = userId,
                Title = "Synthetic Blended Learning Proposal (Test Fixture)",
                ShortDescription = "Phase 7D non-software proposal fixture",
                DocumentType = ResearchDocumentType.ResearchProposal,
                ResearchMode = ResearchMode.Hybrid,
                Status = WorkspaceStatus.Active,
                CreatedUtc = now,
                UpdatedUtc = now,
                LastOpenedUtc = now
            });
            db.ResearchTemplates.Add(new ResearchTemplate
            {
                Id = Guid.NewGuid(),
                WorkspaceId = wsId,
                Name = "Standard Institutional Proposal Template",
                Status = TemplateStatus.Active,
                Formatting = TemplateFormattingOptions.CreateDefault(),
                CreatedUtc = now,
                UpdatedUtc = now
            });
            db.ResearchStarters.Add(new SkiliteScholar.Domain.ResearchStarter.ResearchStarter
            {
                Id = Guid.NewGuid(),
                WorkspaceId = wsId,
                ProjectTitle = projectTitle,
                ProjectType = "Education Mixed-Methods Research",
                ResearchMethodology = "Convergent Parallel Mixed-Methods",
                ImplementationStatus = ProjectImplementationStatus.Proposed,
                CreatedUtc = now,
                UpdatedUtc = now
            });
            db.ResearchDocuments.Add(new ResearchDocument
            {
                Id = docId,
                WorkspaceId = wsId,
                Title = projectTitle,
                CitationStyle = CitationStyleOption.APA,
                CreatedUtc = now,
                UpdatedUtc = now
            });
            db.ResearchDocumentSections.AddRange(
                new ResearchDocumentSection { Id = ch1Id, ResearchDocumentId = docId, DisplayNumber = "1", Title = "Introduction", Classification = SectionClassification.Background, DisplayOrder = 0, NestingLevel = 0, CreatedUtc = now, UpdatedUtc = now },
                new ResearchDocumentSection
                {
                    Id = ch2Id,
                    ResearchDocumentId = docId,
                    DisplayNumber = "2",
                    Title = "Conceptual Framework and Literature Review",
                    Classification = SectionClassification.LiteratureReview,
                    DisplayOrder = 1,
                    NestingLevel = 0,
                    StructuredContentJson = JsonSerializer.Serialize(new StructuredSectionContent(1,
                    [
                        new("paragraph", Runs: [new StructuredInlineRun("Table 2.1 summarizes the key pedagogical constructs that will guide the proposed mixed-methods investigation.")]),
                        new("table",
                            TableRows:
                            [
                                new(["Construct", "Operational Indicator", "Planned Instrument"]),
                                new(["Teacher Readiness", "Digital pedagogy self-efficacy", "Structured Questionnaire"]),
                                new(["Student Engagement", "Active participation and completion", "Classroom Observation & Focus Groups"])
                            ],
                            TableCaption: "Conceptual Framework Constructs (Synthetic Education Proposal Fixture)",
                            TableSourceAttribution: "Source: Phase 7D Synthetic Test Fixture")
                    ]), JsonOpts),
                    PlainTextSnapshot = "Table 2.1 summarizes the key pedagogical constructs that will guide the proposed mixed-methods investigation.",
                    WordCount = 34,
                    ConcurrencyVersion = 1,
                    CreatedUtc = now,
                    UpdatedUtc = now
                },
                new ResearchDocumentSection
                {
                    Id = ch3Id,
                    ResearchDocumentId = docId,
                    DisplayNumber = "3",
                    Title = "Proposed Research Methodology and Schedule",
                    Classification = SectionClassification.Methodology,
                    DisplayOrder = 2,
                    NestingLevel = 0,
                    StructuredContentJson = JsonSerializer.Serialize(new StructuredSectionContent(1,
                    [
                        new("heading2", Runs: [new StructuredInlineRun("3.1 Research Design and Sampling")]),
                        new("paragraph", Runs: [new StructuredInlineRun("A convergent parallel mixed-methods design is proposed. Surveys and semi-structured interviews will be administered after ethics approval to capture both statistical trends and lived educator experiences.")])
                    ]), JsonOpts),
                    PlainTextSnapshot = "A convergent parallel mixed-methods design is proposed.",
                    WordCount = 30,
                    ConcurrencyVersion = 1,
                    CreatedUtc = now,
                    UpdatedUtc = now
                });
            db.DocumentExportProfiles.Add(new DocumentExportProfile
            {
                Id = Guid.NewGuid(),
                WorkspaceId = wsId,
                InstitutionName = "Synthetic University of Education",
                Faculty = "Faculty of Educational Studies",
                Department = "Department of Curriculum & Instruction",
                Programme = "M.Phil. Educational Leadership",
                ResearchTitle = projectTitle,
                StudentName = "Synthetic Proposal Candidate",
                SupervisorName = "Dr. Synthetic Supervisor",
                AcademicYear = "2026/2027",
                FontFamily = "Times New Roman",
                BodyFontSizePt = 12.0,
                LineSpacing = 1.5,
                PaperSize = PaperSizeKind.A4,
                Orientation = PageOrientationKind.Portrait,
                MarginTopInches = 1.0,
                MarginBottomInches = 1.0,
                MarginLeftInches = 1.5,
                MarginRightInches = 1.0,
                IncludeCoverPage = true,
                IncludeAbstract = true,
                AbstractText = "This controlled synthetic research proposal outlines a planned mixed-methods investigation into blended learning adoption. No real empirical data are claimed.",
                IncludeTableOfContents = true,
                IncludeListOfFigures = true,
                IncludeListOfTables = true,
                IncludeReferences = true,
                IncludeDraftWatermark = false,
                UpdatedUtc = now
            });
            await db.SaveChangesAsync();
        }

        // Insert verified reference + real citation anchor in Chapter 1
        var refLib = sp.GetRequiredService<IUnifiedReferenceLibraryService>();
        var citeSvc = sp.GetRequiredService<IDocumentCitationService>();
        var docSvc = sp.GetRequiredService<IResearchDocumentService>();

        var src = await refLib.SaveReferenceAsync(new SaveReferenceRequest(
            wsId, null, "Blended Learning Outcomes in Secondary Education", AcademicSourceType.JournalArticle,
            [
                new ReferenceAuthorInput("Kwame Mensah", "Mensah", "Kwame"),
                new ReferenceAuthorInput("Abena Boateng", "Boateng", "Abena")
            ],
            PublicationYear: 2023,
            JournalOrConference: "Journal of Educational Technology Research",
            Volume: "18", Issue: "2", PageRange: "44-61",
            Doi: "10.1000/synthetic.jetr.2023.182"));
        var anchors = await citeSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(wsId, ch1Id, [src.Id]));
        var anchor = anchors[0];
        var curCh1 = await docSvc.GetSectionAsync(wsId, ch1Id);
        await docSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            wsId, ch1Id,
            new StructuredSectionContent(1,
            [
                new("paragraph", Runs:
                [
                    new StructuredInlineRun("This synthetic academic proposal fixture investigates blended learning adoption in secondary schools, building on prior empirical evidence "),
                    new StructuredInlineRun(anchor.FormattedInTextLabel, CitationAnchorId: anchor.Id),
                    new StructuredInlineRun(". All planned data collection and analysis activities will be executed following institutional ethical clearance.")
                ])
            ]),
            "This synthetic academic proposal fixture investigates blended learning adoption in secondary schools.",
            curCh1!.ConcurrencyVersion));

        // Add Gantt schedule diagram in Chapter 3
        var diagramSvc = sp.GetRequiredService<IDiagramStudioService>();
        var figureSvc = sp.GetRequiredService<IDocumentFigureService>();
        var engine = new NativeDiagramRenderingEngine();
        var ganttSrc = "gantt\n  title Proposed Research Schedule (Synthetic)\n  section Proposal & Ethics\n  Ethics Approval :t1, 2026-09-01, 3w\n  section Fieldwork\n  Data Collection :t2, 2026-10-01, 6w\n  Analysis & Writeup :t3, 2026-11-15, 6w";
        var gantt = await diagramSvc.SaveDiagramAsync(new SaveDiagramArtifactRequest(
            wsId, null, "Proposed Research Timeline", DiagramType.Flowchart,
            DiagramOrigin.Manual, DiagramLayoutDirection.LeftToRight,
            "Proposed Research Schedule (Gantt — Synthetic Fixture)",
            engine.TryParseSourceSyntax(DiagramType.Flowchart, ganttSrc)!, ganttSrc));
        await figureSvc.InsertDiagramIntoSectionAsync(new InsertFigureIntoReportRequest(
            wsId, ch3Id, gantt.Id, gantt.Caption, InsertCrossReferenceSentence: true));

        return wsId;
    }

    private static async Task<Guid> SeedSyntheticCompletedReportAsync(IsolatedStorageScope scope, ServiceProvider sp, Guid userId)
    {
        var wsId = Guid.NewGuid();
        var docId = Guid.NewGuid();
        var ch1Id = Guid.NewGuid();
        var ch3Id = Guid.NewGuid();
        var ch4Id = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var projectTitle = "Offline-First Academic Manuscript Compilation Engine (Synthetic Completed Report)";

        var reqRows = new List<StructuredTableRow> { new(["Req ID", "Specification", "Verification Outcome"]) };
        for (var i = 1; i <= 18; i++)
        {
            reqRows.Add(new([$"FR-{i:D2}", $"Synthetic requirement {i} verifying deterministic multi-page pagination and font fidelity.", "Passed (Synthetic Fixture)"]));
        }

        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            db.Workspaces.Add(new Workspace
            {
                Id = wsId,
                OwnerResearcherId = userId,
                Title = "Synthetic Completed Software Engineering Report (Test Fixture)",
                ShortDescription = "Phase 7D software engineering completed report fixture",
                DocumentType = ResearchDocumentType.FinalYearProjectReport,
                ResearchMode = ResearchMode.Hybrid,
                Status = WorkspaceStatus.Active,
                CreatedUtc = now,
                UpdatedUtc = now,
                LastOpenedUtc = now
            });
            db.ResearchTemplates.Add(new ResearchTemplate
            {
                Id = Guid.NewGuid(),
                WorkspaceId = wsId,
                Name = "Standard Engineering Report Template",
                Status = TemplateStatus.Active,
                Formatting = TemplateFormattingOptions.CreateDefault(),
                CreatedUtc = now,
                UpdatedUtc = now
            });
            db.ResearchStarters.Add(new SkiliteScholar.Domain.ResearchStarter.ResearchStarter
            {
                Id = Guid.NewGuid(),
                WorkspaceId = wsId,
                ProjectTitle = projectTitle,
                ProjectType = "Software Engineering Desktop Application",
                TechnologyStack = ".NET 10, WPF, SQLite, Open XML SDK",
                SoftwareDevelopmentMethodology = "Iterative Agile",
                ImplementationStatus = ProjectImplementationStatus.EvaluatedAndCompleted,
                CreatedUtc = now,
                UpdatedUtc = now
            });
            db.ResearchDocuments.Add(new ResearchDocument
            {
                Id = docId,
                WorkspaceId = wsId,
                Title = projectTitle,
                CitationStyle = CitationStyleOption.IEEE,
                CreatedUtc = now,
                UpdatedUtc = now
            });
            db.ResearchDocumentSections.AddRange(
                new ResearchDocumentSection { Id = ch1Id, ResearchDocumentId = docId, DisplayNumber = "1", Title = "Introduction and Objectives", Classification = SectionClassification.Background, DisplayOrder = 0, NestingLevel = 0, CreatedUtc = now, UpdatedUtc = now },
                new ResearchDocumentSection
                {
                    Id = ch3Id,
                    ResearchDocumentId = docId,
                    DisplayNumber = "3",
                    Title = "System Architecture and Requirements",
                    Classification = SectionClassification.SystemArchitecture,
                    DisplayOrder = 1,
                    NestingLevel = 0,
                    StructuredContentJson = JsonSerializer.Serialize(new StructuredSectionContent(1,
                    [
                        new("paragraph", Runs: [new StructuredInlineRun("The implemented architecture separates domain rules, deterministic compilation, and Open XML/PDF exporters.")]),
                        new("table", TableRows: reqRows, TableCaption: "Verified Functional Requirements Matrix (18 Rows — Synthetic)", TableSourceAttribution: "Source: Phase 7D Synthetic Fixture")
                    ]), JsonOpts),
                    PlainTextSnapshot = "The implemented architecture separates domain rules, deterministic compilation, and exporters.",
                    WordCount = 24,
                    ConcurrencyVersion = 1,
                    CreatedUtc = now,
                    UpdatedUtc = now
                },
                new ResearchDocumentSection
                {
                    Id = ch4Id,
                    ResearchDocumentId = docId,
                    DisplayNumber = "4",
                    Title = "Evaluation Results and Discussion",
                    Classification = SectionClassification.Results,
                    DisplayOrder = 2,
                    NestingLevel = 0,
                    StructuredContentJson = JsonSerializer.Serialize(new StructuredSectionContent(1,
                    [
                        new("paragraph", Runs: [new StructuredInlineRun("Table 4.1 reports the synthetic benchmark measurements recorded from the controlled test suite (n = 30 synthetic trials).")]),
                        new("table",
                            TableRows:
                            [
                                new(["Evaluation Criterion", "Mean (1-5)", "SD"]),
                                new(["Citation Accuracy", "4.85", "0.22"]),
                                new(["Table Pagination Clarity", "4.72", "0.31"])
                            ],
                            TableCaption: "Synthetic Statistical Evaluation Summary (n = 30)",
                            TableSourceAttribution: "Source: Controlled Synthetic Test Fixture")
                    ]), JsonOpts),
                    PlainTextSnapshot = "Table 4.1 reports the synthetic benchmark measurements recorded from the controlled test suite.",
                    WordCount = 28,
                    ConcurrencyVersion = 1,
                    CreatedUtc = now,
                    UpdatedUtc = now
                });
            db.DocumentExportProfiles.Add(new DocumentExportProfile
            {
                Id = Guid.NewGuid(),
                WorkspaceId = wsId,
                InstitutionName = "Synthetic Institute of Technology",
                Faculty = "Faculty of Computing",
                Department = "Department of Software Engineering",
                Programme = "B.Sc. Software Engineering",
                ResearchTitle = projectTitle,
                StudentName = "Synthetic Engineering Candidate",
                SupervisorName = "Prof. Synthetic Advisor",
                AcademicYear = "2026/2027",
                FontFamily = "Times New Roman",
                BodyFontSizePt = 12.0,
                LineSpacing = 1.5,
                PaperSize = PaperSizeKind.A4,
                Orientation = PageOrientationKind.Portrait,
                MarginTopInches = 1.0,
                MarginBottomInches = 1.0,
                MarginLeftInches = 1.5,
                MarginRightInches = 1.0,
                IncludeCoverPage = true,
                IncludeAbstract = true,
                AbstractText = "This synthetic completed software engineering report demonstrates end-to-end IEEE formatting, native Word tables, architecture diagrams, and statistical figures.",
                IncludeTableOfContents = true,
                IncludeListOfFigures = true,
                IncludeListOfTables = true,
                IncludeReferences = true,
                IncludeDraftWatermark = false,
                UpdatedUtc = now
            });
            await db.SaveChangesAsync();
        }

        var refLib = sp.GetRequiredService<IUnifiedReferenceLibraryService>();
        var citeSvc = sp.GetRequiredService<IDocumentCitationService>();
        var docSvc = sp.GetRequiredService<IResearchDocumentService>();

        var src = await refLib.SaveReferenceAsync(new SaveReferenceRequest(
            wsId, null, "Deterministic Document Compilation for Academic Publishing", AcademicSourceType.ConferencePaper,
            [
                new ReferenceAuthorInput("Yaw Osei", "Osei", "Yaw"),
                new ReferenceAuthorInput("Kwame Mensah", "Mensah", "Kwame")
            ],
            PublicationYear: 2024,
            JournalOrConference: "IEEE International Conference on Document Engineering",
            PageRange: "88-96",
            Doi: "10.1109/SYNTH.2024.00088"));
        var anchors = await citeSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(wsId, ch1Id, [src.Id]));
        var anchor = anchors[0];
        var curCh1 = await docSvc.GetSectionAsync(wsId, ch1Id);
        await docSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            wsId, ch1Id,
            new StructuredSectionContent(1,
            [
                new("paragraph", Runs:
                [
                    new StructuredInlineRun("This synthetic completed software engineering report validates deterministic compilation "),
                    new StructuredInlineRun(anchor.FormattedInTextLabel, CitationAnchorId: anchor.Id),
                    new StructuredInlineRun(", IEEE citation formatting, multi-page requirements tables, and architecture diagrams.")
                ])
            ]),
            "This synthetic completed software engineering report validates deterministic compilation.",
            curCh1!.ConcurrencyVersion));

        var diagramSvc = sp.GetRequiredService<IDiagramStudioService>();
        var figureSvc = sp.GetRequiredService<IDocumentFigureService>();
        var engine = new NativeDiagramRenderingEngine();
        var archSrc = "flowchart LR\n  UI[WPF Writer] --> Comp[Academic Compiler]\n  Comp --> Docx[Open XML Exporter]\n  Comp --> Pdf[PDF Exporter]";
        var arch = await diagramSvc.SaveDiagramAsync(new SaveDiagramArtifactRequest(
            wsId, null, "Compilation Architecture", DiagramType.SystemArchitecture,
            DiagramOrigin.Manual, DiagramLayoutDirection.LeftToRight,
            "System Architecture Pipeline (Synthetic Fixture)",
            engine.TryParseSourceSyntax(DiagramType.SystemArchitecture, archSrc)!, archSrc));
        await figureSvc.InsertDiagramIntoSectionAsync(new InsertFigureIntoReportRequest(
            wsId, ch3Id, arch.Id, arch.Caption, InsertCrossReferenceSentence: true));

        var erSrc = "erDiagram\n  DOCUMENT ||--o{ SECTION : contains\n  SECTION ||--o{ CITATION_ANCHOR : cites\n  REFERENCE ||--o{ CITATION_ANCHOR : resolves";
        var er = await diagramSvc.SaveDiagramAsync(new SaveDiagramArtifactRequest(
            wsId, null, "Manuscript Data Model", DiagramType.EntityRelationshipDiagram,
            DiagramOrigin.Manual, DiagramLayoutDirection.LeftToRight,
            "Entity-Relationship Data Model (Synthetic Fixture)",
            engine.TryParseSourceSyntax(DiagramType.EntityRelationshipDiagram, erSrc)!, erSrc));
        await figureSvc.InsertDiagramIntoSectionAsync(new InsertFigureIntoReportRequest(
            wsId, ch4Id, er.Id, er.Caption, InsertCrossReferenceSentence: true));

        return wsId;
    }

    private static (int TableCount, int DrawingCount, string DocumentXml, string StylesXml) InspectDocxOpenXml(string docxPath)
    {
        using var zip = ZipFile.OpenRead(docxPath);
        var docEntry = zip.GetEntry("word/document.xml") ?? throw new InvalidOperationException("Missing word/document.xml");
        var stylesEntry = zip.GetEntry("word/styles.xml");

        string docXml;
        using (var sr = new StreamReader(docEntry.Open(), Encoding.UTF8)) docXml = sr.ReadToEnd();
        string stylesXml = string.Empty;
        if (stylesEntry is not null)
        {
            using var sr = new StreamReader(stylesEntry.Open(), Encoding.UTF8);
            stylesXml = sr.ReadToEnd();
        }

        var xdoc = XDocument.Parse(docXml);
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var tables = xdoc.Descendants(w + "tbl").Count();
        var drawings = xdoc.Descendants(w + "drawing").Count();
        return (tables, drawings, docXml, stylesXml);
    }

    private static void AssertValidPdfBytes(string pdfPath)
    {
        var bytes = File.ReadAllBytes(pdfPath);
        Assert.True(bytes.Length > 2048, $"PDF unexpectedly small: {bytes.Length} bytes");
        var header = Encoding.ASCII.GetString(bytes, 0, Math.Min(8, bytes.Length));
        Assert.StartsWith("%PDF-", header, StringComparison.Ordinal);
        var tail = Encoding.ASCII.GetString(bytes, Math.Max(0, bytes.Length - 64), Math.Min(64, bytes.Length));
        Assert.Contains("%%EOF", tail, StringComparison.Ordinal);
    }

    private static ReferenceAuthorDto Author(string family, string given, int order) =>
        new(Guid.NewGuid(), $"{given} {family}", family, given, false, false, order);

    private static ReferenceAuthorDto OrgAuthor(string name, int order) =>
        new(Guid.NewGuid(), name, name, null, true, false, order);

    private static WorkspaceReferenceDto MakeRef(
        string title,
        AcademicSourceType sourceType,
        IReadOnlyList<ReferenceAuthorDto> authors,
        int? year,
        string? container = null,
        string? volume = null,
        string? issue = null,
        string? pages = null,
        string? publisher = null,
        string? edition = null,
        string? doi = null,
        string? url = null,
        string? accessDate = null)
    {
        var now = DateTime.UtcNow;
        return new WorkspaceReferenceDto(
            Id: Guid.NewGuid(),
            WorkspaceId: Guid.NewGuid(),
            Title: title,
            SourceType: sourceType,
            PublicationYear: year,
            PublicationDate: null,
            JournalOrConference: container,
            Publisher: publisher,
            Edition: edition,
            Volume: volume,
            Issue: issue,
            PageRange: pages,
            Doi: doi,
            Isbn: null,
            Issn: null,
            Url: url,
            AccessDate: accessDate,
            Abstract: null,
            Keywords: null,
            Language: null,
            Institution: null,
            MetadataProvenance: MetadataProvenance.Manual,
            VerificationStatus: EvidenceVerificationStatus.Verified,
            ProcessingStatus: DocumentProcessingStatus.TextExtracted,
            SemanticIndexingStatus: SemanticIndexingStatus.Indexed,
            HasAttachedDocument: false,
            IsEligibleForRagEvidence: true,
            CitationUsageCount: 1,
            Completeness: new ReferenceMetadataCompletenessDto(100, [], true),
            Authors: authors,
            CreatedUtc: now,
            UpdatedUtc: now,
            CitationKey: "Key1");
    }
}
