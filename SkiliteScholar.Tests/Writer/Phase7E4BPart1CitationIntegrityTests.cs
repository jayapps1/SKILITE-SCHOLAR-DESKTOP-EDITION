using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Citations;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Infrastructure.Sources;
using SkiliteScholar.Tests.Helpers;
using UglyToad.PdfPig;

namespace SkiliteScholar.Tests.Writer;

public sealed partial class Phase7B5DAcademicDocumentCompilationTests
{
    private static readonly string Part1Root = @"D:\SkiliteScholarDesktop\TestOutputs\Phase7E4B_Part1_CitationIntegrity";
    private const string TajuDoi = "10.31154/cogito.v10i1.636.642-653";
    private const string MasalhaDoi = "10.14569/ijacsa.2014.050310";
    private const string TajuTitle = "Implementing QR code and Geolocation Technologies for the Student Attendance System";
    private const string MasalhaTitle = "A Students Attendance System Using QR Code";

    [Fact]
    public async Task Part1_ApprovedCorrectionSurvivesRestartReprocessingAndAllActualExports()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(scope);
        var reconcile = h.Services.GetRequiredService<IReferenceReconciliationService>();
        var a = await h.RefLib.SaveReferenceAsync(new(h.WorkspaceId, null, TajuTitle, AcademicSourceType.JournalArticle,
            [new("S. W. Taju", "Taju", "S. W."), new("Y. P. Mamahit", "Mamahit", "Y. P."), new("J. A. Pongantung", "Pongantung", "J. A.")],
            PublicationYear: 2024, JournalOrConference: "CogITo Smart Journal", Volume: "10", Issue: "1", PageRange: "221-232", Doi: MasalhaDoi));
        var b = await h.RefLib.SaveReferenceAsync(new(h.WorkspaceId, null, MasalhaTitle, AcademicSourceType.JournalArticle,
            [new("F. Masalha", "Masalha", "F."), new("N. Hirzallah", "Hirzallah", "N.")],
            PublicationYear: 2014, JournalOrConference: "International Journal of Advanced Computer Science and Applications", Volume: "5", Issue: "3", Doi: MasalhaDoi));
        var attachment = Path.Combine(scope.RootDirectory, "synthetic-paper.txt");
        await File.WriteAllTextAsync(attachment, TajuTitle + "\nS. W. Taju\nDOI: " + TajuDoi + "\nAbstract\nAn isolated fixture.\nReferences\n[1] Other work DOI: 10.9999/unrelated");
        var sources = h.Services.GetRequiredService<IAcademicSourceService>();
        await sources.AttachOrReplaceDocumentAsync(h.WorkspaceId, a.Id, attachment, "Isolated Part 1 fixture");
        a = (await h.RefLib.GetByIdAsync(h.WorkspaceId, a.Id))!;
        Assert.Equal(MasalhaDoi, a.Doi);
        var unicode = await h.RefLib.SaveReferenceAsync(new(h.WorkspaceId, null, "Unicode Publication Evidence", AcademicSourceType.JournalArticle,
            [new("Zo\u00eb Garc\u00eda", "Garc\u00eda", "Zo\u00eb")], PublicationYear: 2024, Doi: "10.1000/unicode"));
        var group = await h.CiteSvc.InsertCitationGroupAsync(new(h.WorkspaceId, h.Sec31Id, [a.Id, b.Id, unicode.Id]));
        var currentSection = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec31Id))!;
        await h.DocSvc.SaveSectionContentAsync(new(h.WorkspaceId, currentSection.Id,
            new(1, [new("paragraph", Runs: [new("Prior published work "), new("[99]", CitationAnchorId: group[0].Id)]),
                new("table", TableRows: [new(["Evidence"], [[new("Prior published work "), new("[99]", CitationAnchorId: group[0].Id)]])])]),
            "Prior published work [99]", currentSection.ConcurrencyVersion));
        string attachmentBefore;
        int usageBefore;
        await using (var baselineDb = scope.ContextFactory.CreateDbContext())
        {
            attachmentBefore = JsonSerializer.Serialize(await baselineDb.SourceAttachments.AsNoTracking().Where(item => item.AcademicSourceId == a.Id)
                .Select(item => new { item.Id, item.SourceRevisionId, item.StoredFileName, item.ContentHash }).ToArrayAsync());
            usageBefore = await baselineDb.AiUsageRecords.CountAsync();
        }
        var cache = h.Services.GetRequiredService<IMemoryCacheService>();
        cache.Set("dependent", "old citation", new MemoryCacheEntryOptions { WorkspaceId = h.WorkspaceId, ResearcherId = h.UserId, DependsOnReferenceMetadata = true });
        cache.Set("embedding", "unchanged vector", new MemoryCacheEntryOptions { WorkspaceId = h.WorkspaceId, ResearcherId = h.UserId });
        cache.Set("other-reference-evidence", "unrelated evidence", new MemoryCacheEntryOptions
            { WorkspaceId = h.WorkspaceId, ResearcherId = h.UserId, ReferenceId = b.Id, DependsOnReferenceMetadata = true });
        var request = new ApplyMetadataReviewRequest(h.WorkspaceId, a.Id, a.MetadataRevision,
            new Dictionary<string, string?> { ["doi"] = TajuDoi }, null, MetadataFieldOrigin.ScholarlyProvider,
            true, true, Guid.NewGuid(), "Isolated publisher evidence",
            new(TajuTitle, [new("S. W. Taju", "Taju", "S. W.")], 2024, "CogITo Smart Journal", null, TajuDoi));
        var corrected = await reconcile.ApplyMetadataReviewAsync(request);
        Assert.Equal(a.Id, corrected.Id);
        Assert.Equal(MetadataFieldOrigin.ResearcherConfirmed, corrected.FieldProvenance["doi"]);
        Assert.Equal(TajuDoi, corrected.Doi);
        Assert.Equal("221-232", corrected.PageRange);
        Assert.Equal(MasalhaDoi, (await h.RefLib.GetByIdAsync(h.WorkspaceId, b.Id))!.Doi);
        Assert.False(cache.TryGetValue<string>("dependent", out _, h.WorkspaceId, h.UserId));
        Assert.True(cache.TryGetValue<string>("embedding", out _, h.WorkspaceId, h.UserId));
        Assert.True(cache.TryGetValue<string>("other-reference-evidence", out _, h.WorkspaceId, h.UserId));
        var history = Assert.Single(await reconcile.GetMetadataHistoryAsync(h.WorkspaceId, a.Id));
        Assert.Equal(MasalhaDoi, history.PreviousValues["doi"]);
        Assert.Equal(TajuDoi, history.CurrentValues["doi"]);
        await sources.ReprocessSourceAsync(h.WorkspaceId, a.Id);
        await sources.ReExtractMetadataAsync(h.WorkspaceId, a.Id, preserveManualOverrides: false);
        Assert.Equal(TajuDoi, (await h.RefLib.GetByIdAsync(h.WorkspaceId, a.Id))!.Doi);
        await using (var verifiedDb = scope.ContextFactory.CreateDbContext())
        {
            Assert.Equal(attachmentBefore, JsonSerializer.Serialize(await verifiedDb.SourceAttachments.AsNoTracking().Where(item => item.AcademicSourceId == a.Id)
                .Select(item => new { item.Id, item.SourceRevisionId, item.StoredFileName, item.ContentHash }).ToArrayAsync()));
            Assert.Equal(usageBefore, await verifiedDb.AiUsageRecords.CountAsync());
        }
        var restartedServices = new ServiceCollection();
        restartedServices.AddLogging();
        restartedServices.AddInfrastructure(scope.Paths);
        using var restarted = restartedServices.BuildServiceProvider();
        ((CurrentUserContext)restarted.GetRequiredService<ICurrentUserContext>()).SetAuthenticated(h.UserId, "Fixture", "FX", "+233200000000", null, Guid.NewGuid());
        var reloaded = await restarted.GetRequiredService<IUnifiedReferenceLibraryService>().GetByIdAsync(h.WorkspaceId, a.Id);
        Assert.Equal(TajuDoi, reloaded!.Doi);
        Assert.True(reloaded.HasAttachedDocument);
        Assert.Contains(TajuDoi, h.Services.GetRequiredService<ICitationFormattingEngine>().FormatBibliographyEntry(CitationStyleOption.APA, reloaded));
        var output = Path.Combine(Part1Root, "Artifacts", "Run-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        var compilation = new ExportCompilationRequest(h.WorkspaceId, IncludeCoverPage: false, IncludeTableOfContents: false);
        var docxPath = Path.Combine(output, "ApprovedMetadata.docx");
        var pdfPath = Path.Combine(output, "ApprovedMetadata.pdf");
        Assert.True((await h.Exporter.ExportAsync(new(h.WorkspaceId, compilation, ExportFormat.Docx, docxPath, true, DocxExportMode.EditableResearchDocument))).Succeeded);
        Assert.True((await h.Exporter.ExportAsync(new(h.WorkspaceId, compilation, ExportFormat.Pdf, pdfPath, true))).Succeeded);
        var docxHash = SHA256.HashData(await File.ReadAllBytesAsync(docxPath));
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        XNamespace rel = "http://schemas.openxmlformats.org/package/2006/relationships";
        using (var zip = ZipFile.OpenRead(docxPath))
        {
            using var xmlStream = zip.GetEntry("word/document.xml")!.Open();
            using var relationshipsStream = zip.GetEntry("word/_rels/document.xml.rels")!.Open();
            var document = XDocument.Load(xmlStream);
            var relationships = XDocument.Load(relationshipsStream).Descendants(rel + "Relationship").ToDictionary(e => (string)e.Attribute("Id")!, e => (string)e.Attribute("Target")!);
            foreach (var doi in new[] { TajuDoi, MasalhaDoi })
            {
                var hyperlink = Assert.Single(document.Descendants(w + "hyperlink"), h => string.Concat(h.Descendants(w + "t").Select(t => t.Value)).Contains(doi, StringComparison.OrdinalIgnoreCase));
                var target = relationships[(string)hyperlink.Attribute(r + "id")!];
                Assert.Equal("https://doi.org/" + doi.ToLowerInvariant(), target.ToLowerInvariant());
            }
            Assert.Contains("Garc\u00eda", string.Concat(document.Descendants(w + "t").Select(t => t.Value)));
            var paragraphs = document.Descendants(w + "p").Select(p => string.Concat(p.Descendants(w + "t").Select(t => t.Value))).ToArray();
            var aEntry = Assert.Single(paragraphs, text => text.Contains(TajuTitle, StringComparison.OrdinalIgnoreCase));
            var bEntry = Assert.Single(paragraphs, text => text.Contains(MasalhaTitle, StringComparison.OrdinalIgnoreCase));
            Assert.Contains(TajuDoi, aEntry, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(MasalhaDoi, aEntry, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(MasalhaDoi, bEntry, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("221-232", aEntry);
        }
        using (var pdf = PdfDocument.Open(pdfPath))
        {
            var text = string.Join("\n", pdf.GetPages().Select(p => p.Text));
            Assert.Contains("Garc\u00eda", text);
            Assert.Contains(TajuDoi, text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(MasalhaDoi, text, StringComparison.OrdinalIgnoreCase);
        }
        var bib = await h.RefLib.ExportBibTeXAsync(h.WorkspaceId);
        var ris = await h.RefLib.ExportRisAsync(h.WorkspaceId);
        await File.WriteAllTextAsync(Path.Combine(output, "ApprovedMetadata.bib"), bib);
        await File.WriteAllTextAsync(Path.Combine(output, "ApprovedMetadata.ris"), ris);
        Assert.Contains("Garc\u00eda", bib);
        Assert.Contains("Garc\u00eda", ris);
        Assert.Contains(TajuDoi, bib, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(TajuDoi, ris, StringComparison.OrdinalIgnoreCase);
        var parser = h.Services.GetRequiredService<IReferenceMetadataParser>();
        var importedBib = await parser.ParseFileAsync(Path.Combine(output, "ApprovedMetadata.bib"));
        var importedRis = await parser.ParseFileAsync(Path.Combine(output, "ApprovedMetadata.ris"));
        foreach (var imported in new[] { importedBib, importedRis })
        {
            var parsed = Assert.Single(imported.Candidates, c => c.Metadata.Title == TajuTitle);
            Assert.Equal(TajuDoi, parsed.Metadata.Doi, ignoreCase: true);
            Assert.Equal("221-232", parsed.Metadata.PageRange);
        }
        await h.CiteSvc.SetDocumentCitationStyleAsync(h.WorkspaceId, CitationStyleOption.APA);
        Assert.Equal(docxHash, SHA256.HashData(await File.ReadAllBytesAsync(docxPath)));
        var partial = await h.Compiler.CompileAsync(new(h.WorkspaceId, ExportScopeKind.IndividualSection, h.Sec31Id));
        Assert.Contains(partial.Bibliography, entry => entry.ReferenceId == a.Id && entry.FormattedReference.Contains(TajuDoi));
        foreach (var format in new[] { ExportFormat.Docx, ExportFormat.Pdf })
        {
            var partialPath = Path.Combine(output, "PartialApprovedMetadata." + (format == ExportFormat.Docx ? "docx" : "pdf"));
            Assert.True((await h.Exporter.ExportAsync(new(h.WorkspaceId,
                new(h.WorkspaceId, ExportScopeKind.IndividualSection, h.Sec31Id, IncludeCoverPage: false, IncludeTableOfContents: false),
                format, partialPath, true))).Succeeded);
            if (format == ExportFormat.Docx)
            {
                using var package = ZipFile.OpenRead(partialPath);
                using var partStream = package.GetEntry("word/document.xml")!.Open();
                var documentText = string.Concat(XDocument.Load(partStream).Descendants(w + "t").Select(node => node.Value));
                Assert.Contains(TajuDoi, documentText, StringComparison.OrdinalIgnoreCase);
                Assert.Contains(MasalhaDoi, documentText, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                using var package = PdfDocument.Open(partialPath);
                var documentText = string.Join("\n", package.GetPages().Select(page => page.Text));
                Assert.Contains(TajuDoi, documentText, StringComparison.OrdinalIgnoreCase);
                Assert.Contains(MasalhaDoi, documentText, StringComparison.OrdinalIgnoreCase);
            }
        }

        await File.WriteAllTextAsync(Path.Combine(output, "ExportIntegrityResults.json"), JsonSerializer.Serialize(new
        { ReferenceA = a.Id, ReferenceB = b.Id, CorrectDoiA = TajuDoi, CorrectDoiB = MasalhaDoi, Pages = corrected.PageRange,
          NativeDocxRelationshipsChecked = true, PdfTextChecked = true, BibtexReimportChecked = true, RisReimportChecked = true,
          HistoricalExportUnchanged = true, PartialExportFilesChecked = true, Scope = "Isolated fixture; not the original researcher manuscript" }, new JsonSerializerOptions { WriteIndented = true }));
    }

    [Fact]
    public async Task Part1_IdempotencyProtectionConcurrencyHistoryAndRollbackPreserveConnections()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(scope);
        var reference = await h.AddRefAsync("Evidence Based University Research", "Garcia", "Zoe", 2024);
        var anchors = await h.CiteSvc.InsertCitationGroupAsync(new(h.WorkspaceId, h.Sec31Id, [reference.Id]));
        await h.SaveSectionWithRunsAsync(h.Sec31Id, [("Evidence ", anchors[0])]);
        var service = h.Services.GetRequiredService<IReferenceReconciliationService>();
        var original = reference.Doi;
        var request = new ApplyMetadataReviewRequest(h.WorkspaceId, reference.Id, reference.MetadataRevision,
            new Dictionary<string, string?> { ["doi"] = "10.1000/correct" }, null, MetadataFieldOrigin.ScholarlyProvider,
            true, true, Guid.NewGuid(), "Fixture");
        var updated = await service.ApplyMetadataReviewAsync(request);
        var replay = await service.ApplyMetadataReviewAsync(request);
        Assert.Equal(updated.MetadataRevision, replay.MetadataRevision);
        var revision = Assert.Single(await service.GetMetadataHistoryAsync(h.WorkspaceId, reference.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplyMetadataReviewAsync(request with { OperationId = Guid.NewGuid() }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplyMetadataReviewAsync(request with
        { ExpectedConcurrencyVersion = updated.MetadataRevision, OperationId = Guid.NewGuid(), AllowReplaceProtectedMetadata = false,
          SelectedFieldValues = new Dictionary<string, string?> { ["doi"] = "10.1000/unapproved" } }));
        var rolledBack = await service.RollbackMetadataRevisionAsync(h.WorkspaceId, reference.Id, revision.Id, updated.MetadataRevision);
        Assert.Equal(original, rolledBack.Doi);
        Assert.Equal(2, (await service.GetMetadataHistoryAsync(h.WorkspaceId, reference.Id)).Count);
        await using var db = scope.ContextFactory.CreateDbContext();
        Assert.Equal(reference.Id, (await db.DocumentCitationAnchors.SingleAsync(a => a.Id == anchors[0].Id)).ReferenceId);
        Assert.Equal(2, await db.ReferenceMetadataRevisions.CountAsync());
    }

    [Fact]
    public async Task Part1_FailedHistoryPersistenceRollsBackTheMetadataAndDoesNotReturnSuccess()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(scope);
        var reference = await h.AddRefAsync("Reliable Research Evidence", "Lee", "Mina", 2024);
        await using (var db = scope.ContextFactory.CreateDbContext())
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectMetadataRevision BEFORE INSERT ON ReferenceMetadataRevisions BEGIN SELECT RAISE(ABORT, 'isolated failure fixture'); END;");
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Services.GetRequiredService<IReferenceReconciliationService>().ApplyMetadataReviewAsync(
            new(h.WorkspaceId, reference.Id, reference.MetadataRevision, new Dictionary<string, string?> { ["doi"] = "10.1000/not-saved" },
                null, MetadataFieldOrigin.ScholarlyProvider, true, true)));
        var actual = await h.RefLib.GetByIdAsync(h.WorkspaceId, reference.Id);
        Assert.Equal(reference.Doi, actual!.Doi);
        Assert.Equal(reference.MetadataRevision, actual.MetadataRevision);
    }

    [Theory]
    [InlineData(CitationStyleOption.APA)] [InlineData(CitationStyleOption.IEEE)]
    [InlineData(CitationStyleOption.Harvard)] [InlineData(CitationStyleOption.Vancouver)]
    [InlineData(CitationStyleOption.Chicago)] [InlineData(CitationStyleOption.MLA)]
    [InlineData(CitationStyleOption.Numbered)] [InlineData(CitationStyleOption.NumericApa)]
    public async Task Part1_AllInstalledStylesPreservePublicationIdentityAndMetadata(CitationStyleOption style)
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(scope);
        var a = await h.AddRefAsync(TajuTitle, "Taju", "S. W.", 2024);
        var b = await h.AddRefAsync(MasalhaTitle, "Masalha", "F.", 2014);
        var group = await h.CiteSvc.InsertCitationGroupAsync(new(h.WorkspaceId, h.Sec31Id, [b.Id, a.Id]));
        await h.SaveSectionWithRunsAsync(h.Sec31Id, [("Grouped evidence ", group[0])]);
        await h.CiteSvc.SetDocumentCitationStyleAsync(h.WorkspaceId, style);
        var report = await h.CiteSvc.BuildBibliographyReportAsync(h.WorkspaceId);
        var compiled = await h.Compiler.CompileAsync(new(h.WorkspaceId));
        Assert.Equal(style, compiled.EffectiveCitationStyle);
        Assert.Equal(2, compiled.Bibliography.Count);
        Assert.Equal(2, report.CitedReferences.Count);
        Assert.Contains(compiled.Bibliography, entry => entry.ReferenceId == a.Id && entry.FormattedReference.Contains(a.Doi!));
        Assert.Contains(compiled.Bibliography, entry => entry.ReferenceId == b.Id && entry.FormattedReference.Contains(b.Doi!));
        Assert.Equal(a.Doi, (await h.RefLib.GetByIdAsync(h.WorkspaceId, a.Id))!.Doi);
        Assert.Equal(b.Doi, (await h.RefLib.GetByIdAsync(h.WorkspaceId, b.Id))!.Doi);
    }

    [Theory]
    [InlineData(ResearchDocumentType.FinalYearProjectReport)] [InlineData(ResearchDocumentType.ProjectProposal)]
    [InlineData(ResearchDocumentType.ResearchProposal)] [InlineData(ResearchDocumentType.ResearchReport)]
    [InlineData(ResearchDocumentType.Thesis)] [InlineData(ResearchDocumentType.Dissertation)]
    [InlineData(ResearchDocumentType.CourseworkReport)] [InlineData(ResearchDocumentType.TechnicalReport)]
    [InlineData(ResearchDocumentType.CustomDocument)]
    public async Task Part1_AllInstalledDocumentStagesUseAuthoritativeReferencesInLaterSections(ResearchDocumentType type)
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(scope);
        var targetSectionId = Guid.NewGuid();
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var workspace = await db.Workspaces.SingleAsync(w => w.Id == h.WorkspaceId);
            workspace.DocumentType = type;
            var documentId = (await db.ResearchDocumentSections.SingleAsync(s => s.Id == h.Sec31Id)).ResearchDocumentId;
            var chapterId = Guid.NewGuid();
            var now = DateTime.UtcNow;
            db.ResearchDocumentSections.Add(new ResearchDocumentSection { Id = chapterId, ResearchDocumentId = documentId,
                Title = "Additional Evidence", DisplayNumber = "7", DisplayOrder = 99, NestingLevel = 0, CreatedUtc = now, UpdatedUtc = now });
            db.ResearchDocumentSections.Add(new ResearchDocumentSection { Id = targetSectionId, ResearchDocumentId = documentId,
                ParentSectionId = chapterId, Title = "Custom Appendix - Evidence", DisplayNumber = "7.9", DisplayOrder = 99,
                NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now });
            await db.SaveChangesAsync();
        }
        var reference = await h.AddRefAsync("Methods for Independent Research", "Garcia", "Zoe", 2024);
        var group = await h.CiteSvc.InsertCitationGroupAsync(new(h.WorkspaceId, targetSectionId, [reference.Id]));
        await h.SaveSectionWithRunsAsync(targetSectionId, [("Custom section evidence ", group[0])]);
        var snapshot = await h.Compiler.CompileAsync(new(h.WorkspaceId, ExportScopeKind.IndividualSection, targetSectionId));
        Assert.Contains(snapshot.Bibliography, e => e.ReferenceId == reference.Id && e.FormattedReference.Contains(reference.Doi!));
    }

    [Fact]
    public async Task Part1_ExtractionPreservesBalancedDoiAndRefusesAmbiguousFrontMatterIdentifiers()
    {
        using var scope = new IsolatedStorageScope();
        Directory.CreateDirectory(scope.RootDirectory);
        var path = Path.Combine(scope.RootDirectory, "synthetic-multiple-dois.txt");
        await File.WriteAllTextAsync(path, "A Robust Evidence Assessment Method\nDOI: 10.1000/(alpha)beta\nDOI: 10.1000/second\nAbstract\nStudy details\nReferences\n[1] Other study DOI: 10.1000/unrelated");
        var extracted = await new BibliographicMetadataExtractor().ExtractFromFileAsync(path);
        Assert.Contains(extracted.DoiCandidates, d => d.NormalizedDoi == "10.1000/(alpha)beta");
        Assert.DoesNotContain(extracted.DoiCandidates, d => d.IsEligibleForAutoProposal);
        Assert.Contains(extracted.DoiCandidates, d => d.NormalizedDoi == "10.1000/unrelated" && d.Location == DoiCandidateLocation.ReferencesOrBibliography);
    }
    [Fact]
    public async Task Part1_ConcurrentCorrectionsCommitOnlyOneVersionAndCancellationDoesNotMutate()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(scope);
        var reference = await h.AddRefAsync("Independent Publication Evidence", "Lee", "Mina", 2024);
        var service = h.Services.GetRequiredService<IReferenceReconciliationService>();
        async Task<bool> Apply(string value)
        {
            try
            {
                await service.ApplyMetadataReviewAsync(new(h.WorkspaceId, reference.Id, reference.MetadataRevision,
                    new Dictionary<string, string?> { ["doi"] = value }, null, MetadataFieldOrigin.ScholarlyProvider, true, true, Guid.NewGuid()));
                return true;
            }
            catch (InvalidOperationException) { return false; }
        }
        var results = await Task.WhenAll(Apply("10.1000/concurrent-a"), Apply("10.1000/concurrent-b"));
        Assert.Single(results, success => success);
        Assert.Single(await service.GetMetadataHistoryAsync(h.WorkspaceId, reference.Id));
        var current = (await h.RefLib.GetByIdAsync(h.WorkspaceId, reference.Id))!;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ApplyMetadataReviewAsync(new(h.WorkspaceId,
            reference.Id, current.MetadataRevision, new Dictionary<string, string?> { ["doi"] = "10.1000/cancelled" },
            null, MetadataFieldOrigin.ScholarlyProvider, true, true), cancellation.Token));
        Assert.Equal(current.Doi, (await h.RefLib.GetByIdAsync(h.WorkspaceId, reference.Id))!.Doi);
    }

    [Fact]
    public async Task Part1_CorrectionsCannotCrossWorkspaceOrResearcherBoundaries()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(scope);
        var reference = await h.AddRefAsync("Protected Publication Evidence", "Lee", "Mina", 2024);
        var service = h.Services.GetRequiredService<IReferenceReconciliationService>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplyMetadataReviewAsync(new(h.WorkspaceId,
            Guid.NewGuid(), reference.MetadataRevision, new Dictionary<string, string?> { ["doi"] = "10.1000/foreign" },
            null, MetadataFieldOrigin.ScholarlyProvider, true, true)));
        var otherWorkspace = await h.Services.GetRequiredService<IWorkspaceService>().CreateAsync(new("Separate isolated workspace", null, ResearchMode.Manual));
        var otherReference = await h.RefLib.SaveReferenceAsync(new(otherWorkspace.Id, null, "Different Workspace Publication", AcademicSourceType.JournalArticle,
            [new("Li Chen", "Chen", "Li")], PublicationYear: 2023, Doi: "10.1000/other-workspace"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplyMetadataReviewAsync(new(h.WorkspaceId,
            otherReference.Id, otherReference.MetadataRevision, new Dictionary<string, string?> { ["doi"] = "10.1000/foreign" },
            null, MetadataFieldOrigin.ScholarlyProvider, true, true)));
        var user = (CurrentUserContext)h.Services.GetRequiredService<ICurrentUserContext>();
        user.SetAuthenticated(Guid.NewGuid(), "Different Fixture Researcher", "DF", "+233200000009", null, Guid.NewGuid());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ApplyMetadataReviewAsync(new(h.WorkspaceId,
            reference.Id, reference.MetadataRevision, new Dictionary<string, string?> { ["doi"] = "10.1000/foreign" },
            null, MetadataFieldOrigin.ScholarlyProvider, true, true)));
        await using var db = scope.ContextFactory.CreateDbContext();
        Assert.Equal(reference.Doi, (await db.AcademicSources.SingleAsync(r => r.Id == reference.Id)).Doi);
        Assert.Empty(await db.ReferenceMetadataRevisions.ToListAsync());
    }

    [Fact]
    public async Task Part1_ConfirmedProviderMismatchBlocksExportAndWrongPublicationCorrectionIsRejected()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(scope);
        var reference = await h.RefLib.SaveReferenceAsync(new(h.WorkspaceId, null, TajuTitle, AcademicSourceType.JournalArticle,
            [new("S. W. Taju", "Taju", "S. W.")], PublicationYear: 2024, Doi: MasalhaDoi));
        var anchor = (await h.CiteSvc.InsertCitationGroupAsync(new(h.WorkspaceId, h.Sec31Id, [reference.Id])))[0];
        await h.SaveSectionWithRunsAsync(h.Sec31Id, [("Evidence ", anchor)]);
        reference = (await h.RefLib.GetByIdAsync(h.WorkspaceId, reference.Id))!;
        var candidate = new ScholarlyMetadataCandidateDto("Crossref fixture", MasalhaTitle, AcademicSourceType.JournalArticle,
            [new("F. Masalha", "Masalha", "F.")], 2014, "Fixture journal", null, "5", "3", null, MasalhaDoi, null, null, null, null, .99);
        var cache = h.Services.GetRequiredService<IMemoryCacheService>();
        var doi = AcademicSource.NormalizeDoi(reference.Doi)!;
        cache.Set(CachedPublicationEvidence.Key(reference.Id, reference.MetadataRevision, doi),
            new CachedPublicationEvidence(candidate.ProviderName, doi, reference.MetadataRevision, DateTimeOffset.UtcNow, candidate),
            new MemoryCacheEntryOptions { WorkspaceId = h.WorkspaceId, ResearcherId = h.UserId, DependsOnReferenceMetadata = true });
        var compiled = await h.Compiler.CompileAsync(new(h.WorkspaceId));
        Assert.Contains(compiled.Validation.Issues, issue => issue.Code == "EXP_PUBLICATION_IDENTITY_CONFLICT" && issue.IsBlockingError);
        var service = h.Services.GetRequiredService<IReferenceReconciliationService>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplyMetadataReviewAsync(new(h.WorkspaceId,
            reference.Id, reference.MetadataRevision, new Dictionary<string, string?> { ["title"] = candidate.Title },
            null, MetadataFieldOrigin.ScholarlyProvider, true, true, EvidenceIdentity:
            new(candidate.Title, candidate.Authors, candidate.PublicationYear, candidate.JournalOrConference, null, candidate.Doi))));
        Assert.Equal(TajuTitle, (await h.RefLib.GetByIdAsync(h.WorkspaceId, reference.Id))!.Title);
    }

    [Fact]
    public async Task Part1_ProviderEvidenceCacheIsRevisionScopedAndOfflineDoesNotInvalidatePublication()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(scope);
        var reference = await h.AddRefAsync("Reliable Research Methodology", "Lee", "Mina", 2024);
        var provider = new Part1Provider(new("Crossref fixture", reference.Title, reference.SourceType,
            [new("Mina Lee", "Lee", "Mina")], 2024, reference.JournalOrConference, null, null, null, null, reference.Doi, null, null, null, null, .99));
        var service = h.Services.GetRequiredService<IReferenceReconciliationService>();
        var finder = new ScholarlyCitationFinderService(scope.ContextFactory, h.Services.GetRequiredService<ICurrentUserContext>(),
            h.RefLib, service, provider, h.Services.GetRequiredService<IBibliographicMetadataExtractor>(),
            h.Services.GetRequiredService<IBibliographicIdentityService>(), h.Services.GetRequiredService<ICitationFormattingEngine>(),
            TimeProvider.System, NullLogger<ScholarlyCitationFinderService>.Instance,
            memoryCache: h.Services.GetRequiredService<IMemoryCacheService>());
        await finder.InvestigateReferenceAsync(new(h.WorkspaceId, reference.Id));
        var firstCount = provider.Calls;
        await finder.InvestigateReferenceAsync(new(h.WorkspaceId, reference.Id));
        Assert.Equal(firstCount, provider.Calls);
        await service.ApplyMetadataReviewAsync(new(h.WorkspaceId, reference.Id, reference.MetadataRevision,
            new Dictionary<string, string?> { ["volume"] = "12" }, null, MetadataFieldOrigin.ScholarlyProvider, true, true));
        provider.Offline = true;
        var offline = await finder.InvestigateReferenceAsync(new(h.WorkspaceId, reference.Id));
        Assert.True(provider.Calls > firstCount);
        Assert.False(offline.ExistingDoiConflict);
        Assert.Equal(reference.Doi, (await h.RefLib.GetByIdAsync(h.WorkspaceId, reference.Id))!.Doi);
    }

    [Fact]
    public async Task Part1_InFlightMetadataCacheCannotRepopulateAfterInvalidation()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(scope);
        var cache = h.Services.GetRequiredService<IMemoryCacheService>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = cache.GetOrCreateAsync("in-flight-metadata", async _ => { started.SetResult(); return await finish.Task; },
            new MemoryCacheEntryOptions { WorkspaceId = h.WorkspaceId, ResearcherId = h.UserId, DependsOnReferenceMetadata = true });
        await started.Task;
        cache.InvalidateReferenceMetadata(h.WorkspaceId);
        finish.SetResult("outdated metadata");
        await pending;
        Assert.False(cache.TryGetValue<string>("in-flight-metadata", out _, h.WorkspaceId, h.UserId));
    }


    [Fact]
    public async Task Part1_ArticleNumbersRemainDistinctFromPagesThroughProviderReviewAndRoundtripFiles()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(scope);
        using var http = new HttpClient(new Part1ArticleHandler());
        var provider = new ScholarlyMetadataEnrichmentService(NullLogger<ScholarlyMetadataEnrichmentService>.Instance, http);
        var candidate = await provider.LookupExactDoiAsync("10.1000/article");
        Assert.NotNull(candidate);
        Assert.Null(candidate.PageRange);
        Assert.Equal("e642", candidate.ArticleNumber);
        var reference = await h.RefLib.SaveReferenceAsync(new(h.WorkspaceId, null, candidate.Title, candidate.SourceType,
            candidate.Authors, PublicationYear: candidate.PublicationYear, Doi: candidate.Doi));
        var service = h.Services.GetRequiredService<IReferenceReconciliationService>();
        var proposal = await service.BuildScholarlyCandidateReviewProposalAsync(h.WorkspaceId, reference.Id, candidate);
        Assert.Contains(proposal.FieldDiffs, diff => diff.FieldName == "articleNumber" && diff.ProposedValue == "e642");
        var updated = await service.ApplyMetadataReviewAsync(new(h.WorkspaceId, reference.Id, reference.MetadataRevision,
            new Dictionary<string, string?> { ["articleNumber"] = candidate.ArticleNumber }, null, MetadataFieldOrigin.ScholarlyProvider,
            true, true));
        Assert.Null(updated.PageRange);
        Assert.Equal("e642", updated.ArticleNumber);
        var anchor = (await h.CiteSvc.InsertCitationGroupAsync(new(h.WorkspaceId, h.Sec31Id, [reference.Id])))[0];
        await h.SaveSectionWithRunsAsync(h.Sec31Id, [("Published evidence ", anchor)]);
        foreach (var style in Enum.GetValues<CitationStyleOption>())
        {
            var entry = h.Services.GetRequiredService<ICitationFormattingEngine>().FormatBibliographyEntry(style, updated, 1);
            Assert.Contains("Article e642", entry);
            Assert.DoesNotContain("pp. e642", entry);
        }
        var output = Path.Combine(Part1Root, "Artifacts", "Article-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        var bibPath = Path.Combine(output, "ArticleNumber.bib");
        var risPath = Path.Combine(output, "ArticleNumber.ris");
        var bib = await h.RefLib.ExportBibTeXAsync(h.WorkspaceId);
        var ris = await h.RefLib.ExportRisAsync(h.WorkspaceId);
        Assert.Contains("eid = {e642}", bib);
        Assert.DoesNotContain("pages = {e642}", bib);
        Assert.Contains("C7  - e642", ris);
        Assert.DoesNotContain("SP  - e642", ris);
        await File.WriteAllTextAsync(bibPath, bib);
        await File.WriteAllTextAsync(risPath, ris);
        var parser = h.Services.GetRequiredService<IReferenceMetadataParser>();
        foreach (var path in new[] { bibPath, risPath })
        {
            var parsed = await parser.ParseFileAsync(path);
            Assert.Equal("e642", Assert.Single(parsed.Candidates).Metadata.ArticleNumber);
            Assert.Null(Assert.Single(parsed.Candidates).Metadata.PageRange);
            var preview = await h.RefLib.PreviewImportFileAsync(h.WorkspaceId, path);
            Assert.Equal("e642", Assert.Single(preview.Candidates).ArticleNumber);
        }
        foreach (var format in new[] { ExportFormat.Docx, ExportFormat.Pdf })
            Assert.True((await h.Exporter.ExportAsync(new(h.WorkspaceId, new(h.WorkspaceId), format,
                Path.Combine(output, "ArticleNumber." + (format == ExportFormat.Docx ? "docx" : "pdf")), true))).Succeeded);
    }

    [Fact]
    public async Task Part1_ApprovedFullTitleReplacesContaminationWithoutDerivingPagesFromDoi()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(scope);
        const string title = "Implementation of a radio frequency identification and detection technology based digital class attendance system for university students";
        var source = await h.RefLib.SaveReferenceAsync(new(h.WorkspaceId, null,
            "Journal of Electrical Evidence " + title[..title.IndexOf("university", StringComparison.Ordinal)], AcademicSourceType.JournalArticle,
            [new("Ohanu", "Ohanu")], PublicationYear: 2023, Doi: "10.11591/ijeecs.v32.i2.pp1206-1214"));
        var service = h.Services.GetRequiredService<IReferenceReconciliationService>();
        var corrected = await service.ApplyMetadataReviewAsync(new(h.WorkspaceId, source.Id, source.MetadataRevision,
            new Dictionary<string, string?> { ["title"] = title }, null, MetadataFieldOrigin.ScholarlyProvider, true, true,
            EvidenceIdentity: new(title, [new("Ohanu", "Ohanu")], 2023, null, null, source.Doi)));
        Assert.Equal(title, corrected.Title);
        Assert.Null(corrected.PageRange);
        Assert.Equal(source.Doi, corrected.Doi);
    }

    private sealed class Part1ArticleHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"message":{"DOI":"10.1000/article","title":["Reliable Evidence for Academic Research"],"type":"journal-article",
                    "author":[{"given":"Mina","family":"Lee"}],"issued":{"date-parts":[[2024]]},"article-number":"e642"}}
                    """, System.Text.Encoding.UTF8, "application/json")
            });
    }


    [Fact]
    public async Task Part1_CommittedCorrectionWithReloadFailureIsReportedAsSavedNotRetried()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(scope);
        var reference = await h.AddRefAsync("Durable Publication Metadata", "Lee", "Mina", 2024);
        var service = new ReferenceReconciliationService(scope.ContextFactory,
            h.Services.GetRequiredService<ICurrentUserContext>(), h.Services.GetRequiredService<IAcademicSourceService>(),
            System.Reflection.DispatchProxy.Create<IUnifiedReferenceLibraryService, Part1ReadFailure>(),
            h.Services.GetRequiredService<IReferenceMetadataParser>(), h.Services.GetRequiredService<IBibliographicMetadataExtractor>(),
            h.Services.GetRequiredService<IBibliographicIdentityService>(), h.Services.GetRequiredService<SkiliteScholar.Application.Workspaces.IWorkspaceStorageService>(),
            TimeProvider.System, NullLogger<ReferenceReconciliationService>.Instance);
        var exception = await Assert.ThrowsAsync<ReferenceMetadataSavedRefreshException>(() => service.ApplyMetadataReviewAsync(
            new(h.WorkspaceId, reference.Id, reference.MetadataRevision, new Dictionary<string, string?> { ["doi"] = "10.1000/committed" },
                null, MetadataFieldOrigin.ScholarlyProvider, true, true)));
        Assert.Equal(reference.Id, exception.ReferenceId);
        await using var db = scope.ContextFactory.CreateDbContext();
        Assert.Equal("10.1000/committed", (await db.AcademicSources.SingleAsync(r => r.Id == reference.Id)).Doi);
        Assert.Single(await db.ReferenceMetadataRevisions.ToListAsync());
    }

    public class Part1ReadFailure : System.Reflection.DispatchProxy
    {
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? arguments) =>
            Task.FromException<WorkspaceReferenceDto?>(new IOException("Isolated postcommit reload failure"));
    }


    [Fact]
    public async Task Part1_InventoryDistinguishesGroupMentionsStoredRowsAndVersionSnapshotRecords()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(scope);
        var a = await h.AddRefAsync("Evidence Comparison Methods", "Lee", "Mina", 2024);
        var b = await h.AddRefAsync("Independent Research Methods", "Chen", "Li", 2023);
        var group = await h.CiteSvc.InsertCitationGroupAsync(new(h.WorkspaceId, h.Sec31Id, [a.Id, b.Id]));
        await h.SaveSectionWithRunsAsync(h.Sec31Id, [("First citation ", group[0]), (" and repeated citation ", group[0])]);
        await h.VersionSvc.CreateCheckpointAsync(new(h.WorkspaceId, null, DocumentVersionScope.FullDocument,
            DocumentVersionReason.ManualCheckpoint, "Isolated citation history"));
        var summary = await h.CiteSvc.GetInventorySummaryAsync(h.WorkspaceId, true);
        Assert.Equal(2, summary.StoredAnchorRows);
        Assert.Equal(2, summary.VisibleCitationOccurrences);
        Assert.Equal(4, summary.VisibleWorkOccurrences);
        Assert.Equal(2, summary.UniqueVisiblePublications);
        Assert.Equal(0, summary.DisconnectedAnchorRows);
        Assert.True(summary.HistoricalSnapshotAnchorRecords >= 2);
        var section = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec31Id))!;
        await h.DocSvc.SaveSectionContentAsync(new(h.WorkspaceId, section.Id, StructuredSectionContent.Empty, "", section.ConcurrencyVersion));
        summary = await h.CiteSvc.GetInventorySummaryAsync(h.WorkspaceId, true);
        Assert.Equal(2, summary.StoredAnchorRows);
        Assert.Equal(2, summary.DisconnectedAnchorRows);
        Assert.Equal(0, summary.VisibleCitationOccurrences);
        Assert.Equal(0, summary.BibliographyEntries);
        Assert.True(summary.HistoricalSnapshotAnchorRecords >= 2);
        var disconnected = await h.CiteSvc.ListDisconnectedSectionCitationsAsync(h.WorkspaceId, h.Sec31Id);
        Assert.Equal(group.Select(a => a.Id).Order(), disconnected.Select(a => a.Id).Order());
        Assert.All(disconnected, a => Assert.False(a.IsBroken));
        await h.SaveSectionWithRunsAsync(h.Sec31Id, [("Researcher selected placement ", disconnected[0])]);
        Assert.Empty(await h.CiteSvc.ListDisconnectedSectionCitationsAsync(h.WorkspaceId, h.Sec31Id));
        summary = await h.CiteSvc.GetInventorySummaryAsync(h.WorkspaceId);
        Assert.Equal(2, summary.StoredAnchorRows);
        Assert.Equal(2, summary.VisibleWorkOccurrences);
        Assert.Equal(0, summary.DisconnectedAnchorRows);
        var restored = await h.CiteSvc.ListSectionCitationsAsync(h.WorkspaceId, h.Sec31Id);
        Assert.Equal(group.Select(a => a.Id).Order(), restored.Select(a => a.Id).Order());
    }

    [Fact]
    public async Task Part1_MergingDuplicatesPreservesMetadataAuditHistoryAndCitationIdentity()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(scope);
        var a = await h.AddRefAsync("Consistent Research Publication", "Lee", "Mina", 2024);
        var b = await h.RefLib.SaveReferenceAsync(new(h.WorkspaceId, null, a.Title, a.SourceType,
            [new("Mina Lee", "Lee", "Mina")], PublicationYear: 2024, Doi: a.Doi));
        var service = h.Services.GetRequiredService<IReferenceReconciliationService>();
        await service.ApplyMetadataReviewAsync(new(h.WorkspaceId, b.Id, b.MetadataRevision,
            new Dictionary<string, string?> { ["volume"] = "12" }, null, MetadataFieldOrigin.ScholarlyProvider, true, true));
        var anchor = (await h.CiteSvc.InsertCitationGroupAsync(new(h.WorkspaceId, h.Sec31Id, [b.Id])))[0];
        await h.SaveSectionWithRunsAsync(h.Sec31Id, [("Published work ", anchor)]);
        var result = await h.RefLib.MergeReferencesAsync(h.WorkspaceId, a.Id, [b.Id]);
        Assert.True(result.Succeeded);
        await using var db = scope.ContextFactory.CreateDbContext();
        var history = Assert.Single(await db.ReferenceMetadataRevisions.ToListAsync());
        Assert.Equal(a.Id, history.ReferenceId);
        Assert.Contains(b.Id.ToString("N"), history.Origin);
        Assert.Equal(a.Id, (await db.DocumentCitationAnchors.SingleAsync(row => row.Id == anchor.Id)).ReferenceId);
    }


    [Fact]
    public async Task Part1_AuthorYearCorrectionsFlagNarrativeWithoutRewritingAcceptedProse()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(scope);
        var reference = await h.AddRefAsync("Reliable Publication Evidence", "Lee", "Mina", 2014);
        var anchor = (await h.CiteSvc.InsertCitationGroupAsync(new(h.WorkspaceId, h.Sec31Id, [reference.Id])))[0];
        await h.SaveSectionWithRunsAsync(h.Sec31Id, [("Lee reported this result in 2014. ", anchor)]);
        var original = (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec31Id))!.PlainTextSnapshot;
        await h.Services.GetRequiredService<IReferenceReconciliationService>().ApplyMetadataReviewAsync(new(h.WorkspaceId,
            reference.Id, reference.MetadataRevision, new Dictionary<string, string?> { ["year"] = "2024" },
            [new("Li Chen", "Chen", "Li")], MetadataFieldOrigin.ScholarlyProvider, true, true));
        var health = await h.RecoverySvc.AssessHealthAndPreviewRecoveryAsync(h.WorkspaceId);
        var reviews = health.Findings.Where(finding => finding.ActionKind == RecoveryActionKind.FlagNarrativeMetadataReview).ToArray();
        Assert.Equal(2, reviews.Length);
        Assert.All(reviews, finding => { Assert.False(finding.CanAutoApply); Assert.True(finding.RequiresConfirmation); });
        var compiled = await h.Compiler.CompileAsync(new(h.WorkspaceId));
        Assert.Contains(compiled.Validation.Issues, issue => issue.Code == "EXP_NARRATIVE_METADATA_REVIEW");
        Assert.Equal(original, (await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.Sec31Id))!.PlainTextSnapshot);
    }


    [Theory]
    [InlineData("Software development")] [InlineData("Quantitative study")]
    [InlineData("Qualitative study")] [InlineData("Mixed-methods research")]
    [InlineData("Engineering project")] [InlineData("Literature-based study")]
    [InlineData("Ongoing research")] [InlineData("Custom research profile")]
    public async Task Part1_FreeformResearchProfilesShareTheSameAuthoritativeLifecycle(string profile)
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(scope);
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            db.ResearchStarters.Add(new SkiliteScholar.Domain.ResearchStarter.ResearchStarter
            { Id = Guid.NewGuid(), WorkspaceId = h.WorkspaceId, ProjectType = profile, ProjectTitle = "Isolated publication study",
              CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        var reference = await h.AddRefAsync("Evidence for Research Methodology", "Lee", "Mina", 2024);
        var corrected = await h.Services.GetRequiredService<IReferenceReconciliationService>().ApplyMetadataReviewAsync(new(h.WorkspaceId,
            reference.Id, reference.MetadataRevision, new Dictionary<string, string?> { ["doi"] = "10.1000/profile-evidence" },
            null, MetadataFieldOrigin.ScholarlyProvider, true, true));
        var anchor = (await h.CiteSvc.InsertCitationGroupAsync(new(h.WorkspaceId, h.Sec31Id, [reference.Id])))[0];
        await h.SaveSectionWithRunsAsync(h.Sec31Id, [("Published evidence ", anchor)]);
        var snapshot = await h.Compiler.CompileAsync(new(h.WorkspaceId, ExportScopeKind.IndividualSection, h.Sec31Id));
        Assert.Contains(snapshot.Bibliography, entry => entry.ReferenceId == reference.Id && entry.FormattedReference.Contains(corrected.Doi!));
    }


    [Fact]
    public async Task Part1_NewExportUsesCorrectedMetadataWhileHistoricalFileRemainsUnchanged()
    {
        using var scope = new IsolatedStorageScope();
        var h = await DsamsHarness.CreateAsync(scope);
        var reference = await h.RefLib.SaveReferenceAsync(new(h.WorkspaceId, null, "Historical Export Fixture", AcademicSourceType.JournalArticle,
            [new("Mina Lee", "Lee", "Mina")], PublicationYear: 2024, Doi: "10.1000/old-fixture"));
        var anchor = (await h.CiteSvc.InsertCitationGroupAsync(new(h.WorkspaceId, h.Sec31Id, [reference.Id])))[0];
        await h.SaveSectionWithRunsAsync(h.Sec31Id, [("Published method ", anchor)]);
        var output = Path.Combine(Part1Root, "Artifacts", "History-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        var path = Path.Combine(output, "Historical.docx");
        var request = new DocumentExportRequest(h.WorkspaceId, new(h.WorkspaceId), ExportFormat.Docx, path, true);
        Assert.True((await h.Exporter.ExportAsync(request)).Succeeded);
        var originalHash = SHA256.HashData(await File.ReadAllBytesAsync(path));
        var current = (await h.RefLib.GetByIdAsync(h.WorkspaceId, reference.Id))!;
        await h.Services.GetRequiredService<IReferenceReconciliationService>().ApplyMetadataReviewAsync(new(h.WorkspaceId,
            reference.Id, current.MetadataRevision, new Dictionary<string, string?> { ["doi"] = "10.1000/corrected-fixture" },
            null, MetadataFieldOrigin.ScholarlyProvider, true, true));
        Assert.True((await h.Exporter.ExportAsync(request)).Succeeded);
        Assert.Equal(originalHash, SHA256.HashData(await File.ReadAllBytesAsync(path)));
        var newPath = Assert.Single(Directory.GetFiles(output, "*.docx"), candidate => candidate != path);
        using var package = ZipFile.OpenRead(newPath);
        using var xml = package.GetEntry("word/document.xml")!.Open();
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var text = string.Concat(XDocument.Load(xml).Descendants(w + "t").Select(node => node.Value));
        Assert.Contains("10.1000/corrected-fixture", text);
        Assert.DoesNotContain("10.1000/old-fixture", text);
    }

    private sealed class Part1Provider(ScholarlyMetadataCandidateDto candidate) : IScholarlyMetadataEnrichmentService
    {
        public int Calls { get; private set; }
        public bool Offline { get; set; }
        public Task<ScholarlyMetadataCandidateDto?> LookupExactDoiAsync(string doi, CancellationToken cancellationToken = default)
        {
            Calls++;
            if (Offline) throw new HttpRequestException("Isolated offline fixture");
            return Task.FromResult<ScholarlyMetadataCandidateDto?>(candidate);
        }
        public Task<IReadOnlyList<ScholarlyMetadataCandidateDto>> SearchAsync(string query, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ScholarlyMetadataCandidateDto>>([]);
        public Task<ScholarlyMetadataCandidateDto?> FetchFromPublisherUrlAsync(string url, CancellationToken cancellationToken = default) =>
            Task.FromResult<ScholarlyMetadataCandidateDto?>(null);
    }

}
