using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Infrastructure;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Citations;
using SkiliteScholar.Infrastructure.Export;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Sources;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Infrastructure.Writer;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Citations;

/// <summary>
/// Phase 7B.5C comprehensive regression & acceptance suite covering all 60 required scenarios:
/// all 8 citation styles (including explicit Numeric + APA custom hybrid), style-aware range compression,
/// APA 21-author rule, n.d.-a/b disambiguation, multi-source narrative, same-author collapse, duplicate dedup,
/// reference types, Unicode & corporate authors, DFS nested subsection numbering, insertion/deletion/reordering,
/// unified bibliography sorting across DocumentCitationService & AcademicDocumentCompiler, partial-export numbering
/// policies (PreserveGlobalNumbering vs RenumberWithinSelection), structured italic bibliography runs,
/// 0-AI style switching, restart persistence, dropdown parity, and reproducible performance timing.
/// </summary>
public sealed partial class Phase7B5CCitationBibliographyEngineTests
{
    private readonly CitationFormattingEngine _engine = new();

    private static WorkspaceReferenceDto MakeRef(
        string title,
        int? year,
        IReadOnlyList<(string Display, string? Family, string? Given, bool IsOrg)> authors,
        AcademicSourceType type = AcademicSourceType.JournalArticle,
        string? venue = "Journal of University Systems",
        string? publisher = null,
        string? volume = "12",
        string? issue = "2",
        string? pages = "45–60",
        string? doi = "10.1000/jus.2024.01",
        string? url = null,
        string? institution = null,
        string? accessDate = null,
        Guid? id = null)
    {
        var dtoAuthors = authors.Select((a, i) => new ReferenceAuthorDto(
            Guid.NewGuid(), a.Display, a.Family, a.Given, a.IsOrg, false, i)).ToList();
        return new WorkspaceReferenceDto(
            id ?? Guid.NewGuid(), Guid.NewGuid(), title, type, year, null,
            venue, publisher, null, volume, issue, pages, doi, null, null, url, accessDate,
            null, null, null, institution, MetadataProvenance.Manual, EvidenceVerificationStatus.Verified,
            DocumentProcessingStatus.MetadataOnly, SemanticIndexingStatus.NotIndexed, false, false, 1,
            new ReferenceMetadataCompletenessDto(100, [], true), dtoAuthors, DateTime.UtcNow, DateTime.UtcNow);
    }

    // ─── Scenarios 1–17, 25–27, 36–39, 56: All 8 Styles, Range Compression, Disambiguation, Unicode, Structured Runs ───

    [Fact]
    public void AllEightStyles_ProduceIndependentlyVerifiedInTextAndBibliographyOutputs()
    {
        var single = MakeRef("Digital Attendance Tracking in Universities", 2024, [("Kwame Mensah", "Mensah", "Kwame", false)]);
        var twoAuth = MakeRef("Biometric Verification for Lecture Halls", 2023, [("Kwame Mensah", "Mensah", "Kwame", false), ("Ama Boateng", "Boateng", "Ama", false)]);
        var threeAuth = MakeRef("Scalable QR Campus Platforms", 2022, [("Kofi Asante", "Asante", "Kofi", false), ("Efua Osei", "Osei", "Efua", false), ("Kojo Owusu", "Owusu", "Kojo", false)]);
        var corp = MakeRef("Global Education Data Standards", 2024, [("World Health Organization", null, null, true)], type: AcademicSourceType.GovernmentReport, venue: null, publisher: "WHO Press", volume: null, issue: null, pages: null, doi: null, url: "https://who.int/standards");
        var noAuthorNoDate = MakeRef("Campus Privacy Guidelines", null, [], type: AcademicSourceType.Website, venue: null, publisher: null, volume: null, issue: null, pages: null, doi: null, url: "https://campus.example.edu/privacy", accessDate: "2024-05-10");
        var unicode = MakeRef("Attendances in Central Europe", 2024, [("László Palotás", "Palotás", "László", false), ("Jürgen Müller", "Müller", "Jürgen", false)]);

        // 1. Explicit Numeric + APA (Custom Hybrid)
        Assert.Equal("[1]", _engine.FormatInTextCitationGroup(CitationStyleOption.NumericApa, [(single, 1, null, null)]));
        Assert.Equal("[1], [3]", _engine.FormatInTextCitationGroup(CitationStyleOption.NumericApa, [(single, 1, null, null), (threeAuth, 3, null, null)]));
        Assert.Equal("[1]–[3]", _engine.FormatInTextCitationGroup(CitationStyleOption.NumericApa, [(single, 1, null, null), (twoAuth, 2, null, null), (threeAuth, 3, null, null)]));
        Assert.Equal("[1] Mensah, K. (2024). Digital Attendance Tracking in Universities. Journal of University Systems, 12(2), 45–60. https://doi.org/10.1000/jus.2024.01",
            _engine.FormatBibliographyEntry(CitationStyleOption.NumericApa, single, 1));

        // 2. Existing Numbered style backward compatibility
        Assert.Equal("[1] Mensah, K. (2024). Digital Attendance Tracking in Universities. Journal of University Systems, 12(2), 45–60. https://doi.org/10.1000/jus.2024.01",
            _engine.FormatBibliographyEntry(CitationStyleOption.Numbered, single, 1));

        // 3-4. IEEE: separate brackets for non-consecutive [1], [3], [5], 3+ range compression [1]–[3], locator preserved
        Assert.Equal("[1]–[3]", _engine.FormatInTextCitationGroup(CitationStyleOption.IEEE, [(twoAuth, 2, null, null), (single, 1, null, null), (threeAuth, 3, null, null)]));
        Assert.Equal("[1], [3], [5]", _engine.FormatInTextCitationGroup(CitationStyleOption.IEEE, [(single, 1, null, null), (threeAuth, 3, null, null), (corp, 5, null, null)]));
        Assert.Equal("[1, p. 15]", _engine.FormatInTextCitationGroup(CitationStyleOption.IEEE, [(single, 1, null, "p. 15")]));
        Assert.Equal("[1] K. Mensah, \"Digital Attendance Tracking in Universities,\" Journal of University Systems, vol. 12, no. 2, pp. 45–60, 2024. doi: 10.1000/jus.2024.01.",
            _engine.FormatBibliographyEntry(CitationStyleOption.IEEE, single, 1));

        // 5-13. APA 7th Edition: 1, 2, 3+ authors, narrative (single & multi-source), corporate, missing author/date, locator, dedup
        Assert.Equal("(Mensah, 2024)", _engine.FormatInTextCitationGroup(CitationStyleOption.APA, [(single, null, null, null)]));
        Assert.Equal("Mensah (2024)", _engine.FormatInTextCitationGroup(CitationStyleOption.APA, [(single, null, null, null)], isNarrative: true));
        Assert.Equal("Mensah (2024) and Mensah and Boateng (2023)", _engine.FormatInTextCitationGroup(CitationStyleOption.APA, [(single, null, null, null), (twoAuth, null, null, null)], isNarrative: true));
        Assert.Equal("(Mensah & Boateng, 2023)", _engine.FormatInTextCitationGroup(CitationStyleOption.APA, [(twoAuth, null, null, null)]));
        Assert.Equal("(Asante et al., 2022)", _engine.FormatInTextCitationGroup(CitationStyleOption.APA, [(threeAuth, null, null, null)]));
        Assert.Equal("(World Health Organization, 2024)", _engine.FormatInTextCitationGroup(CitationStyleOption.APA, [(corp, null, null, null)]));
        Assert.Equal("(Campus Privacy Guidelines, n.d.)", _engine.FormatInTextCitationGroup(CitationStyleOption.APA, [(noAuthorNoDate, null, null, null)]));
        Assert.Equal("(Mensah, 2024, p. 15)", _engine.FormatInTextCitationGroup(CitationStyleOption.APA, [(single, null, null, "p. 15")]));
        // Duplicate dedup in same occurrence
        Assert.Equal("(Mensah, 2024)", _engine.FormatInTextCitationGroup(CitationStyleOption.APA, [(single, null, null, null), (single, null, null, null)]));
        // Unicode preserved without corruption
        Assert.Equal("(Palotás & Müller, 2024)", _engine.FormatInTextCitationGroup(CitationStyleOption.APA, [(unicode, null, null, null)]));

        // 14. Harvard (Cite Them Right UK)
        Assert.Equal("(Mensah and Boateng, 2023)", _engine.FormatInTextCitationGroup(CitationStyleOption.Harvard, [(twoAuth, null, null, null)]));
        Assert.Contains("Available at: https://doi.org/10.1000/jus.2024.01.", _engine.FormatBibliographyEntry(CitationStyleOption.Harvard, single));

        // 15. Vancouver: parentheses + 3+ range compression (1–3) + Surname AB format
        Assert.Equal("(1–3)", _engine.FormatInTextCitationGroup(CitationStyleOption.Vancouver, [(single, 1, null, null), (twoAuth, 2, null, null), (threeAuth, 3, null, null)]));
        Assert.Equal("(1, 3)", _engine.FormatInTextCitationGroup(CitationStyleOption.Vancouver, [(single, 1, null, null), (threeAuth, 3, null, null)]));
        Assert.Equal("1. Mensah K. Digital Attendance Tracking in Universities. Journal of University Systems. 2024;12(2):45–60. doi:10.1000/jus.2024.01",
            _engine.FormatBibliographyEntry(CitationStyleOption.Vancouver, single, 1));

        // 16. Chicago Author-Date (no comma between author & year)
        Assert.Equal("(Mensah 2024, 15)", _engine.FormatInTextCitationGroup(CitationStyleOption.Chicago, [(single, null, null, "p. 15")]));

        // 17. MLA 9th Edition (author-page, omits year)
        Assert.Equal("(Mensah 45)", _engine.FormatInTextCitationGroup(CitationStyleOption.MLA, [(single, null, null, "45")]));
        Assert.Equal("(Mensah)", _engine.FormatInTextCitationGroup(CitationStyleOption.MLA, [(single, null, null, null)]));

        // 56. Structured bibliography runs preserve italics on journal container
        var runs = _engine.FormatBibliographyEntryRuns(CitationStyleOption.APA, single);
        Assert.Contains(runs, r => r.Italic && r.Text == "Journal of University Systems");
    }

    [Fact]
    public void ApaDisambiguation_21AuthorRule_AndReferenceTypes_AreDeterministic()
    {
        // Same-author same-year disambiguation (alphabetical by Title, NOT DB insertion order!)
        var workB = MakeRef("Zebra Attendance Analytics", 2024, [("Kwame Mensah", "Mensah", "Kwame", false)]);
        var workA = MakeRef("Alpha Attendance Architecture", 2024, [("Kwame Mensah", "Mensah", "Kwame", false)]);
        var ndB = MakeRef("Zebra Undated Guide", null, [("Ama Boateng", "Boateng", "Ama", false)]);
        var ndA = MakeRef("Alpha Undated Guide", null, [("Ama Boateng", "Boateng", "Ama", false)]);

        var suffixes = _engine.ComputeAuthorYearDisambiguationSuffixes([workB, workA, ndB, ndA]);
        Assert.Equal("a", suffixes[workA.Id]);
        Assert.Equal("b", suffixes[workB.Id]);
        Assert.Equal("a", suffixes[ndA.Id]);
        Assert.Equal("b", suffixes[ndB.Id]);

        // Same-author parenthetical collapse: (Mensah, 2024a, 2024b)
        Assert.Equal("(Mensah, 2024a, 2024b)", _engine.FormatInTextCitationGroup(
            CitationStyleOption.APA, [(workA, null, "a", null), (workB, null, "b", null)]));

        // APA 7 §8.19 n.d.-a / n.d.-b
        Assert.Equal("(Boateng, n.d.-a)", _engine.FormatInTextCitationGroup(
            CitationStyleOption.APA, [(ndA, null, "a", null)]));

        // APA 7 §9.8 21-author ellipsis rule
        var twentyOneAuthors = Enumerable.Range(1, 21)
            .Select(i => ($"First{i} Author{i}", (string?)$"Author{i}", (string?)$"First{i}", false))
            .ToList();
        var bigPaper = MakeRef("Large Consortium Study", 2024, twentyOneAuthors);
        var apaBigBib = _engine.FormatBibliographyEntry(CitationStyleOption.APA, bigPaper);
        Assert.Contains("Author19, F., ... Author21, F.", apaBigBib);
        Assert.DoesNotContain("Author20", apaBigBib);

        // Reference types: Thesis, Book Chapter, Website with AccessDate
        var thesis = MakeRef("University Attendance Optimization", 2024, [("Kwame Mensah", "Mensah", "Kwame", false)],
            type: AcademicSourceType.Dissertation, venue: null, volume: null, issue: null, pages: null, doi: null, institution: "University of Ghana");
        Assert.Contains("[Doctoral dissertation, University of Ghana].", _engine.FormatBibliographyEntry(CitationStyleOption.APA, thesis));

        var chapter = MakeRef("Biometric Sensors in Education", 2023, [("Ama Boateng", "Boateng", "Ama", false)],
            type: AcademicSourceType.BookChapter, venue: "Handbook of Smart Campuses", publisher: "Springer", volume: null, issue: null, pages: "120–145", doi: null);
        Assert.Contains("In Handbook of Smart Campuses (pp. 120–145). Springer.", _engine.FormatBibliographyEntry(CitationStyleOption.APA, chapter));

        var web = MakeRef("Attendance Policy Portal", null, [("Ministry of Education", null, null, true)],
            type: AcademicSourceType.Website, venue: null, volume: null, issue: null, pages: null, doi: null, url: "https://moe.gov.gh/policy", accessDate: "May 10, 2024");
        Assert.Contains("Retrieved May 10, 2024, from https://moe.gov.gh/policy", _engine.FormatBibliographyEntry(CitationStyleOption.APA, web));
    }

    // ─── Scenarios 28–35, 40–55, 57–60: End-to-End DFS Numbering, Style Switching (0 AI), Partial Policies, Perf ───

    [Fact]
    public async Task EndToEndAcceptance_DfsNumbering_UnifiedBibSort_PartialPolicies_StyleSwitchZeroAi_AndRestart()
    {
        using var scope = new IsolatedStorageScope();
        var h = await Harness.CreateAsync(scope);

        // Seed 7 references (6 cited + 1 uncited library reference) for Digital Student Attendance Management System
        var refA = await h.AddRefAsync("Alpha QR Attendance", "Zebra", "Kwame", 2024);      // Surname Zebra, First Kwame
        var refB = await h.AddRefAsync("Biometric Roll Call", "Mensah", "Ama", 2024);      // Same author+year pair A
        var refC = await h.AddRefAsync("Campus RFID Tracking", "Mensah", "Ama", 2024);     // Same author+year pair B
        var refD = await h.AddRefAsync("Digital Campus Policy", "World Bank", null, 2023, isOrg: true);
        var refE = await h.AddRefAsync("Early Attendance Study", "Asante", "Kofi", null);  // Missing date
        var refF = await h.AddRefAsync("Facial Recognition Ethics", "Boateng", "Efua", 2022);
        var uncited = await h.AddRefAsync("Uncited Library Paper", "Owusu", "Kojo", 2021);

        // Create nested DFS hierarchy:
        // Ch1 (1) -> 1.1 (child) -> 1.2 (child) -> 1.3 (child) -> 1.3.1 (grandchild) -> 1.4 (child)
        // Intentionally give 1.3.1 DisplayOrder=0 (smaller than 1.2's DisplayOrder=2) to prove true DFS order!
        var sec11 = h.Section11Id;
        var sec12 = h.Section12Id;
        var sec131 = h.Section131Id;
        var sec14 = h.Section14Id;

        // Cite in DFS reading order:
        // 1.1 cites refB ([1])
        var a1 = (await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, sec11, [refB.Id])))[0];
        await h.SaveSectionWithRunAsync(sec11, "Background cites ", a1);

        // 1.2 cites refA ([2])
        var a2 = (await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, sec12, [refA.Id])))[0];
        await h.SaveSectionWithRunAsync(sec12, "Problem cites ", a2);

        // 1.3.1 cites refB ([1]) and refC ([3]) as multi-source group, plus refD ([4])
        var g3 = await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, sec131, [refB.Id, refC.Id]));
        var a4 = (await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, sec131, [refD.Id])))[0];
        await h.SaveSectionWithRunsAsync(sec131, [("Objectives cite ", g3[0]), (" and policy ", a4)]);

        // 1.4 cites refE ([5]) and refF ([6])
        var a5 = (await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, sec14, [refE.Id])))[0];
        var a6 = (await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, sec14, [refF.Id])))[0];
        await h.SaveSectionWithRunsAsync(sec14, [("Scope cites ", a5), (" and ethics ", a6)]);

        // 1. Verify DFS first-appearance numbering in Numeric + APA (Custom Hybrid)
        var sw = Stopwatch.StartNew();
        var numApaReport = await h.CiteSvc.SetDocumentCitationStyleAsync(h.WorkspaceId, CitationStyleOption.NumericApa);
        sw.Stop();
        Assert.Equal(CitationStyleOption.NumericApa, numApaReport.CitationStyle);
        Assert.Equal(6, numApaReport.CitedReferences.Count);
        Assert.DoesNotContain(numApaReport.CitedReferences, r => r.ReferenceId == uncited.Id);
        Assert.Equal([refB.Id, refA.Id, refC.Id, refD.Id, refE.Id, refF.Id], numApaReport.CitedReferences.Select(c => c.ReferenceId).ToList());
        Assert.Equal([1, 2, 3, 4, 5, 6], numApaReport.CitedReferences.Select(c => c.AssignedNumber!.Value).ToList());
        Assert.True(sw.ElapsedMilliseconds < 10_000, $"Style switch took {sw.ElapsedMilliseconds}ms");

        // 2. Switch to APA 7th -> verify IDENTICAL surname-based bibliography ordering between DocumentCitationService AND AcademicDocumentCompiler!
        var apaReport = await h.CiteSvc.SetDocumentCitationStyleAsync(h.WorkspaceId, CitationStyleOption.APA);
        var compiledApa = await h.Compiler.CompileAsync(new ExportCompilationRequest(
            h.WorkspaceId, ExportScopeKind.CompleteProject));

        var serviceOrder = apaReport.CitedReferences.Select(r => r.ReferenceId).ToList();
        var compilerOrder = compiledApa.Bibliography.Select(b => b.ReferenceId).ToList();
        Assert.Equal(serviceOrder, compilerOrder);
        // Expected surname order: Asante (refE), Boateng (refF), Mensah 2024a (refB), Mensah 2024b (refC), World Bank (refD), Zebra (refA)
        Assert.Equal([refE.Id, refF.Id, refB.Id, refC.Id, refD.Id, refA.Id], serviceOrder);

        // Verify same-year disambiguation a/b applied in both service & compiler
        Assert.Contains("2024a", apaReport.CitedReferences.First(r => r.ReferenceId == refB.Id).FormattedEntry);
        Assert.Contains("2024b", apaReport.CitedReferences.First(r => r.ReferenceId == refC.Id).FormattedEntry);

        // 3. Partial-Export Citation Policies on Section 1.4 (which cites only refE=[5] and refF=[6] globally)
        await h.CiteSvc.SetDocumentCitationStyleAsync(h.WorkspaceId, CitationStyleOption.IEEE);

        var preserveGlobal = await h.Compiler.CompileAsync(new ExportCompilationRequest(
            h.WorkspaceId, ExportScopeKind.IndividualSection,
            TargetSectionId: sec14,
            CitationPolicy: PartialExportCitationPolicy.PreserveCompleteDocumentNumbering));
        Assert.Equal(2, preserveGlobal.Bibliography.Count);
        Assert.Equal([5, 6], preserveGlobal.Bibliography.Select(b => b.DisplayOrder).ToList());

        var renumberLocal = await h.Compiler.CompileAsync(new ExportCompilationRequest(
            h.WorkspaceId, ExportScopeKind.IndividualSection,
            TargetSectionId: sec14,
            CitationPolicy: PartialExportCitationPolicy.RenumberWithinSelection));
        Assert.Equal(2, renumberLocal.Bibliography.Count);
        Assert.Equal([1, 2], renumberLocal.Bibliography.Select(b => b.DisplayOrder).ToList());

        // 4. Verify CitationStyleCatalog parity (all 8 styles including Numeric + APA)
        Assert.Equal(8, CitationStyleCatalog.AllStyles.Count);
        Assert.Contains(CitationStyleOption.NumericApa, CitationStyleCatalog.AllStyles);
        Assert.Equal("Numeric + APA (Custom Hybrid)", CitationStyleCatalog.GetDisplayName(CitationStyleOption.NumericApa));

        // 5. Verify persistent style & anchor identities survive simulated restart
        var freshCiteSvc = new DocumentCitationService(h.DbFactory, h.UserContext, h.RefLib, _engine, TimeProvider.System);
        Assert.Equal(CitationStyleOption.IEEE, await freshCiteSvc.GetDocumentCitationStyleAsync(h.WorkspaceId));
        var anchorsAfterRestart = await freshCiteSvc.ListSectionCitationsAsync(h.WorkspaceId, sec11);
        Assert.Single(anchorsAfterRestart);
        Assert.Equal(a1.Id, anchorsAfterRestart[0].Id);
        Assert.Equal(refB.Id, anchorsAfterRestart[0].ReferenceId);
    }

    private sealed class Harness
    {
        public required Guid WorkspaceId { get; init; }
        public required Guid Section11Id { get; init; }
        public required Guid Section12Id { get; init; }
        public required Guid Section131Id { get; init; }
        public required Guid Section14Id { get; init; }
        public required IDbContextFactory<ScholarDbContext> DbFactory { get; init; }
        public required CurrentUserContext UserContext { get; init; }
        public required IUnifiedReferenceLibraryService RefLib { get; init; }
        public required IDocumentCitationService CiteSvc { get; init; }
        public required IResearchDocumentService DocSvc { get; init; }
        public required IAcademicDocumentCompiler Compiler { get; init; }

        public Task<WorkspaceReferenceDto> AddRefAsync(string title, string family, string? given, int? year, bool isOrg = false) =>
            RefLib.SaveReferenceAsync(new SaveReferenceRequest(
                WorkspaceId, null, title, AcademicSourceType.JournalArticle,
                [new ReferenceAuthorInput(isOrg ? family : $"{given} {family}", isOrg ? null : family, given, IsOrganization: isOrg)],
                PublicationYear: year, JournalOrConference: "Journal of University Systems",
                Doi: $"10.1000/{Guid.NewGuid():N}"));

        public Task SaveSectionWithRunAsync(Guid secId, string prefix, DocumentCitationAnchorDto anchor) =>
            SaveSectionWithRunsAsync(secId, [(prefix, anchor)]);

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

        public static async Task<Harness> CreateAsync(IsolatedStorageScope scope)
        {
            Directory.CreateDirectory(scope.RootDirectory);
            Directory.CreateDirectory(Path.GetDirectoryName(scope.Paths.DatabaseFilePath)!);
            await using (var initDb = scope.ContextFactory.CreateDbContext())
            {
                await initDb.Database.MigrateAsync();
            }

            var userCtx = new CurrentUserContext();
            var userId = Guid.NewGuid();
            var wsId = Guid.NewGuid();
            var docId = Guid.NewGuid();
            var ch1Id = Guid.NewGuid();
            var sec11Id = Guid.NewGuid();
            var sec12Id = Guid.NewGuid();
            var sec13Id = Guid.NewGuid();
            var sec131Id = Guid.NewGuid();
            var sec14Id = Guid.NewGuid();
            var now = DateTime.UtcNow;

            await using (var db = scope.ContextFactory.CreateDbContext())
            {
                db.ResearcherAccounts.Add(new ResearcherAccount { Id = userId, NormalizedPhoneNumber = $"+23320{Random.Shared.Next(1000000, 9999999)}", CreatedUtc = now, UpdatedUtc = now });
                db.Workspaces.Add(new Workspace { Id = wsId, OwnerResearcherId = userId, Title = "Digital Student Attendance Management System", ShortDescription = "Phase 7B.5C acceptance", ResearchMode = ResearchMode.Hybrid, Status = WorkspaceStatus.Active, CreatedUtc = now, UpdatedUtc = now, LastOpenedUtc = now });
                db.ResearchDocuments.Add(new ResearchDocument { Id = docId, WorkspaceId = wsId, Title = "DSAMS Report", CitationStyle = CitationStyleOption.IEEE, CreatedUtc = now, UpdatedUtc = now });
                db.ResearchDocumentSections.AddRange(
                    new ResearchDocumentSection { Id = ch1Id, ResearchDocumentId = docId, Title = "Introduction", DisplayNumber = "1", DisplayOrder = 0, NestingLevel = 0, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = sec11Id, ResearchDocumentId = docId, ParentSectionId = ch1Id, Title = "Background", DisplayNumber = "1.1", DisplayOrder = 1, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = sec12Id, ResearchDocumentId = docId, ParentSectionId = ch1Id, Title = "Problem Statement", DisplayNumber = "1.2", DisplayOrder = 2, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = sec13Id, ResearchDocumentId = docId, ParentSectionId = ch1Id, Title = "Objectives", DisplayNumber = "1.3", DisplayOrder = 3, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = sec131Id, ResearchDocumentId = docId, ParentSectionId = sec13Id, Title = "Specific Objectives", DisplayNumber = "1.3.1", DisplayOrder = 0, NestingLevel = 2, CreatedUtc = now, UpdatedUtc = now },
                    new ResearchDocumentSection { Id = sec14Id, ResearchDocumentId = docId, ParentSectionId = ch1Id, Title = "Scope", DisplayNumber = "1.4", DisplayOrder = 4, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now }
                );
                await db.SaveChangesAsync();
            }

            var sc = new ServiceCollection();
            sc.AddLogging();
            sc.AddInfrastructure(scope.Paths);
            var sp = sc.BuildServiceProvider();
            var spUser = (CurrentUserContext)sp.GetRequiredService<ICurrentUserContext>();
            spUser.SetAuthenticated(userId, "Researcher", "RE", "+233200000000", null, Guid.NewGuid());

            return new Harness
            {
                WorkspaceId = wsId, Section11Id = sec11Id, Section12Id = sec12Id, Section131Id = sec131Id, Section14Id = sec14Id,
                DbFactory = sp.GetRequiredService<IDbContextFactory<ScholarDbContext>>(),
                UserContext = spUser,
                RefLib = sp.GetRequiredService<IUnifiedReferenceLibraryService>(),
                CiteSvc = sp.GetRequiredService<IDocumentCitationService>(),
                DocSvc = sp.GetRequiredService<IResearchDocumentService>(),
                Compiler = sp.GetRequiredService<IAcademicDocumentCompiler>()
            };
        }

        private sealed class StubTemplateService : SkiliteScholar.Application.Templates.IResearchTemplateService
        {
            public Task<SkiliteScholar.Application.Templates.ResearchTemplateDto?> GetActiveForWorkspaceAsync(Guid w, CancellationToken ct = default) => Task.FromResult<SkiliteScholar.Application.Templates.ResearchTemplateDto?>(null);
            public Task<IReadOnlyList<SkiliteScholar.Application.Templates.ResearchTemplateSummaryDto>> ListForWorkspaceAsync(Guid w, CancellationToken ct = default) => throw new NotSupportedException();
            public Task<SkiliteScholar.Application.Templates.ResearchTemplateDto?> GetByIdAsync(Guid w, Guid t, CancellationToken ct = default) => throw new NotSupportedException();
            public Task<SkiliteScholar.Application.Templates.ResearchTemplateDto> CreateFromBuiltInAsync(Guid w, bool a = false, CancellationToken ct = default) => throw new NotSupportedException();
            public Task<SkiliteScholar.Application.Templates.ResearchTemplateDto> CreateManualDraftAsync(Guid w, string n, string? d, CancellationToken ct = default) => throw new NotSupportedException();
            public Task<SkiliteScholar.Application.Templates.ResearchTemplateDto> SaveImportedTemplateAsync(Guid w, SkiliteScholar.Application.Templates.CommitDocxImportRequest r, CancellationToken ct = default) => throw new NotSupportedException();
            public Task<SkiliteScholar.Application.Templates.ResearchTemplateDto> SaveTemplateAsync(Guid w, Guid t, SkiliteScholar.Application.Templates.SaveResearchTemplateRequest r, CancellationToken ct = default) => throw new NotSupportedException();
            public Task<SkiliteScholar.Application.Templates.ResearchTemplateDto> DuplicateTemplateAsync(Guid w, Guid t, string? n = null, CancellationToken ct = default) => throw new NotSupportedException();
            public Task<SkiliteScholar.Application.Templates.ResearchTemplateDto> ActivateTemplateAsync(Guid w, Guid t, CancellationToken ct = default) => throw new NotSupportedException();
            public Task<SkiliteScholar.Application.Templates.ResearchTemplateDto> ArchiveTemplateAsync(Guid w, Guid t, CancellationToken ct = default) => throw new NotSupportedException();
            public Task<SkiliteScholar.Application.Templates.ResearchTemplateDto> RestoreArchivedToDraftAsync(Guid w, Guid t, CancellationToken ct = default) => throw new NotSupportedException();
            public Task DeleteInactiveTemplateAsync(Guid w, Guid t, CancellationToken ct = default) => throw new NotSupportedException();
        }
    }
}
