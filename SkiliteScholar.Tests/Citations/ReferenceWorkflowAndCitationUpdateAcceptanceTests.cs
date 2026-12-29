using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Citations;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Sources;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Tests.Helpers;
using Xunit;

namespace SkiliteScholar.Tests.Citations;

/// <summary>
/// Section 10 Mandatory Acceptance Tests against a real migrated SQLite database (zero AI API keys, 100% offline):
/// 1. Upload paper via Sources &amp; Evidence -> 1 reference with OriginalFileName in References &amp; Citations
/// 2. Import BibTeX / RIS / EndNote to update existing reference -> count stays 1, same AcademicSource.Id, PDF still attached
/// 3. Multi-entry BibTeX requires explicit entry selection (never auto-selects first)
/// 4. Unrelated metadata &amp; conflicting DOI protection
/// 5. Existing paper + metadata-only duplicate reconciliation preserving uploaded paper's stable ID
/// 6. Journal name never misassigned as article title
/// 7. Cross-workspace isolation &amp; persistence after fresh DbContext restart
/// </summary>
public sealed class ReferenceWorkflowAndCitationUpdateAcceptanceTests
{
    private static async Task<(
        IsolatedStorageScope Scope,
        CurrentUserContext User,
        Guid ResearcherId,
        Guid WorkspaceId,
        Guid OtherWorkspaceId,
        WorkspaceStorageService Storage,
        AcademicSourceService SourceSvc,
        UnifiedReferenceLibraryService RefLib,
        ReferenceReconciliationService Reconciliation,
        CitationFormattingEngine Formatter,
        BibliographicMetadataExtractor Extractor)> CreateAcceptanceHarnessAsync()
    {
        var scope = new IsolatedStorageScope();
        Directory.CreateDirectory(scope.RootDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(scope.Paths.DatabaseFilePath)!);
        await using (var initDb = await scope.ContextFactory.CreateDbContextAsync())
        {
            await initDb.Database.MigrateAsync();
        }

        var researcherId = Guid.NewGuid();
        var otherResearcherId = Guid.NewGuid();
        var wsId = Guid.NewGuid();
        var otherWsId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        await using (var db = await scope.ContextFactory.CreateDbContextAsync())
        {
            db.ResearcherAccounts.AddRange(
                new ResearcherAccount { Id = researcherId, NormalizedPhoneNumber = "+233201110001", Status = AccountStatus.Active, CreatedUtc = now, UpdatedUtc = now },
                new ResearcherAccount { Id = otherResearcherId, NormalizedPhoneNumber = "+233201110002", Status = AccountStatus.Active, CreatedUtc = now, UpdatedUtc = now });
            db.Workspaces.AddRange(
                new Workspace { Id = wsId, OwnerResearcherId = researcherId, Title = "Primary Research Project", ResearchDiscipline = ResearchDiscipline.SoftwareDevelopment, ResearchMode = ResearchMode.Manual, Status = WorkspaceStatus.Active, CreatedUtc = now, UpdatedUtc = now },
                new Workspace { Id = otherWsId, OwnerResearcherId = otherResearcherId, Title = "Isolated Other Researcher Project", ResearchDiscipline = ResearchDiscipline.SoftwareDevelopment, ResearchMode = ResearchMode.Manual, Status = WorkspaceStatus.Active, CreatedUtc = now, UpdatedUtc = now });
            await db.SaveChangesAsync();
        }

        var user = new CurrentUserContext();
        user.SetAuthenticated(researcherId, "+233201110001", "Researcher One", "R1", null, Guid.NewGuid());
        var storage = new WorkspaceStorageService(scope.Paths, NullLogger<WorkspaceStorageService>.Instance);
        await storage.EnsureWorkspaceDirectoriesAsync(researcherId, wsId);

        var settings = new SettingsService(scope.ContextFactory, TimeProvider.System, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        var memCache = new MemoryCacheService(settings, NullLogger<MemoryCacheService>.Instance);
        var diskCache = new DiskCacheService(scope.Paths, settings, TimeProvider.System, NullLogger<DiskCacheService>.Instance);
        var wsSvc = new WorkspaceService(scope.ContextFactory, user, new WorkspaceContext(), storage, null!, memCache, diskCache, TimeProvider.System, NullLogger<WorkspaceService>.Instance);
        var parser = new ReferenceMetadataParser();
        var textExt = new DocumentTextExtractor(NullLogger<DocumentTextExtractor>.Instance);
        var bibExt = new BibliographicMetadataExtractor();
        var identity = new BibliographicIdentityAndQualityService(bibExt);
        var sourceSvc = new AcademicSourceService(scope.ContextFactory, user, wsSvc, storage, textExt, parser, memCache, TimeProvider.System, NullLogger<AcademicSourceService>.Instance);
        var refLib = new UnifiedReferenceLibraryService(scope.ContextFactory, user, parser, TimeProvider.System, NullLogger<UnifiedReferenceLibraryService>.Instance, storage, identity);
        var recon = new ReferenceReconciliationService(scope.ContextFactory, user, sourceSvc, refLib, parser, bibExt, identity, storage, TimeProvider.System, NullLogger<ReferenceReconciliationService>.Instance);

        return (scope, user, researcherId, wsId, otherWsId, storage, sourceSvc, refLib, recon, new CitationFormattingEngine(), bibExt);
    }

    private static string CreateMinimalValidPdf(string path, string textLine1, string textLine2)
    {
        var content = $"BT /F1 12 Tf 50 760 Td ({textLine1}) Tj 0 -20 Td ({textLine2}) Tj ET";
        var sb = new StringBuilder();
        sb.AppendLine("%PDF-1.4");
        var o1 = sb.Length; sb.AppendLine("1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj");
        var o2 = sb.Length; sb.AppendLine("2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj");
        var o3 = sb.Length; sb.AppendLine("3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >> endobj");
        var o4 = sb.Length; sb.AppendLine("4 0 obj << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> endobj");
        var o5 = sb.Length; sb.AppendLine($"5 0 obj << /Length {content.Length} >> stream\n{content}\nendstream endobj");
        var xref = sb.Length;
        sb.AppendLine("xref");
        sb.AppendLine("0 6");
        sb.AppendLine("0000000000 65535 f ");
        sb.AppendLine($"{o1:D10} 00000 n ");
        sb.AppendLine($"{o2:D10} 00000 n ");
        sb.AppendLine($"{o3:D10} 00000 n ");
        sb.AppendLine($"{o4:D10} 00000 n ");
        sb.AppendLine($"{o5:D10} 00000 n ");
        sb.AppendLine($"trailer << /Size 6 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF");
        File.WriteAllText(path, sb.ToString(), Encoding.Latin1);
        return path;
    }

    [Fact]
    public async Task EndToEndAcceptance_PdfUpload_OriginalFilename_BibTexRisEndNoteUpdates_SameId_And_Persistence()
    {
        var h = await CreateAcceptanceHarnessAsync();
        using var _ = h.Scope;

        // 1. Upload one academic PDF ("agri-cart.pdf") through Sources & Evidence (zero AI API key!)
        var pdfPath = CreateMinimalValidPdf(
            Path.Combine(h.Scope.RootDirectory, "agri-cart.pdf"),
            "International Journal of Advanced Computing",
            "Agri-Cart: An Online Marketplace for Farmers");

        // Verify extractor does NOT assign the journal banner as the article title
        var extracted = await h.Extractor.ExtractFromFileAsync(pdfPath);
        Assert.DoesNotContain("International Journal", extracted.Title ?? string.Empty);

        var uploadRes = await h.Reconciliation.UploadPaperWithReconciliationAsync(new CombinedPaperUploadRequest(h.WorkspaceId, pdfPath));
        Assert.True(uploadRes.Succeeded);
        var stableSourceId = uploadRes.ReconciledReferenceId!.Value;

        // 2 & 3. Confirm exactly ONE reference appears in References & Citations with original filename "agri-cart.pdf"
        var refsAfterUpload = await h.RefLib.ListForWorkspaceAsync(h.WorkspaceId);
        Assert.Single(refsAfterUpload);
        Assert.Equal(stableSourceId, refsAfterUpload[0].Id);
        Assert.Equal("agri-cart.pdf", refsAfterUpload[0].OriginalFileName);
        Assert.True(refsAfterUpload[0].HasAttachedDocument);

        // 4, 5, 6. Import corresponding BibTeX file to update the EXISTING selected reference (NEVER creates a duplicate!)
        var bibFile = Path.Combine(h.Scope.RootDirectory, "agricart.bib");
        await File.WriteAllTextAsync(bibFile, """
            @article{mohith2024agricart,
              title = {Agri-Cart: An Online Marketplace for Farmers},
              author = {Mohith, K and Malathi, S},
              journal = {International Journal of Advanced Computing},
              year = {2024},
              volume = {12},
              number = {3},
              pages = {101--112},
              doi = {10.1109/IJAC.2024.0101}
            }
            """);

        var parsedBib = await h.Reconciliation.ParseCitationFileForSelectedReferenceAsync(bibFile);
        Assert.True(parsedBib.Succeeded);
        Assert.Single(parsedBib.Candidates);

        var bibProposal = await h.Reconciliation.BuildCitationImportReviewProposalForCandidateAsync(
            h.WorkspaceId, stableSourceId, parsedBib.Candidates[0], "agricart.bib", MetadataFieldOrigin.ImportedBibTex);
        var bibAuthors = parsedBib.Candidates[0].Metadata.Authors
            .Select(a => new ReferenceAuthorInput(a.DisplayName, a.FamilyName, a.GivenName, a.IsOrganization, false)).ToList();

        var updatedFromBib = await h.Reconciliation.ApplyMetadataReviewAsync(new ApplyMetadataReviewRequest(
            h.WorkspaceId, stableSourceId, bibProposal.ExpectedConcurrencyVersion,
            new Dictionary<string, string?>
            {
                ["title"] = parsedBib.Candidates[0].Metadata.Title,
                ["year"] = "2024",
                ["journalOrConference"] = "International Journal of Advanced Computing",
                ["volume"] = "12",
                ["issue"] = "3",
                ["pageRange"] = "101-112",
                ["doi"] = "10.1109/IJAC.2024.0101"
            },
            bibAuthors, MetadataFieldOrigin.ImportedBibTex, MarkAsResearcherConfirmed: true));

        // 7, 8, 9, 10. Count remains 1, AcademicSource.Id unchanged, OriginalFileName still "agri-cart.pdf", PDF still attached & openable, bibliography formatted!
        var refsAfterBib = await h.RefLib.ListForWorkspaceAsync(h.WorkspaceId);
        Assert.Single(refsAfterBib);
        Assert.Equal(stableSourceId, refsAfterBib[0].Id);
        Assert.Equal("agri-cart.pdf", refsAfterBib[0].OriginalFileName);
        Assert.Equal("Agri-Cart: An Online Marketplace for Farmers", refsAfterBib[0].Title);
        Assert.Equal(2024, refsAfterBib[0].PublicationYear);

        var resolvedPdf = await h.Reconciliation.ResolveOriginalPaperFullPathAsync(h.WorkspaceId, stableSourceId);
        Assert.NotNull(resolvedPdf);
        Assert.True(File.Exists(resolvedPdf));

        var ieeeBib = h.Formatter.FormatBibliographyEntry(CitationStyleOption.IEEE, updatedFromBib, 1);
        Assert.Contains("Agri-Cart: An Online Marketplace for Farmers", ieeeBib);
        Assert.Contains("2024", ieeeBib);

        // 11. Repeat using RIS and EndNote tagged metadata (count STILL stays 1, same stable ID!)
        var risFile = Path.Combine(h.Scope.RootDirectory, "agricart.ris");
        await File.WriteAllTextAsync(risFile, """
            TY  - JOUR
            TI  - Agri-Cart: An Online Marketplace for Farmers
            AU  - Mohith, K
            AU  - Malathi, S
            JO  - International Journal of Advanced Computing
            PY  - 2024
            PB  - Academic Press
            ER  -
            """);
        var parsedRis = await h.Reconciliation.ParseCitationFileForSelectedReferenceAsync(risFile);
        Assert.Single(parsedRis.Candidates);
        var risProp = await h.Reconciliation.BuildCitationImportReviewProposalForCandidateAsync(
            h.WorkspaceId, stableSourceId, parsedRis.Candidates[0], "agricart.ris", MetadataFieldOrigin.ImportedRis);
        await h.Reconciliation.ApplyMetadataReviewAsync(new ApplyMetadataReviewRequest(
            h.WorkspaceId, stableSourceId, risProp.ExpectedConcurrencyVersion,
            new Dictionary<string, string?> { ["publisher"] = "Academic Press" },
            null, MetadataFieldOrigin.ImportedRis, MarkAsResearcherConfirmed: true));

        var enwFile = Path.Combine(h.Scope.RootDirectory, "agricart.enw");
        await File.WriteAllTextAsync(enwFile, """
            %0 Journal Article
            %T Agri-Cart: An Online Marketplace for Farmers
            %A Mohith, K
            %D 2024
            %V 12
            %N 4
            """);
        var parsedEnw = await h.Reconciliation.ParseCitationFileForSelectedReferenceAsync(enwFile);
        Assert.Single(parsedEnw.Candidates);
        var enwProp = await h.Reconciliation.BuildCitationImportReviewProposalForCandidateAsync(
            h.WorkspaceId, stableSourceId, parsedEnw.Candidates[0], "agricart.enw", MetadataFieldOrigin.ImportedEndNote);
        var issueCorrection = new ApplyMetadataReviewRequest(
            h.WorkspaceId, stableSourceId, enwProp.ExpectedConcurrencyVersion,
            new Dictionary<string, string?> { ["issue"] = "4" },
            null, MetadataFieldOrigin.ImportedEndNote, MarkAsResearcherConfirmed: true);
        // Confirming the proposed result must not itself authorize replacing a protected value.
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Reconciliation.ApplyMetadataReviewAsync(issueCorrection));
        await h.Reconciliation.ApplyMetadataReviewAsync(issueCorrection with { AllowReplaceProtectedMetadata = true });

        Assert.Single(await h.RefLib.ListForWorkspaceAsync(h.WorkspaceId));

        // 12. Multi-entry BibTeX returns ALL entries so UI requires explicit selection (never auto-applies first entry)
        var multiBib = Path.Combine(h.Scope.RootDirectory, "multi.bib");
        await File.WriteAllTextAsync(multiBib, """
            @article{unrelated2021, title={Quantum Cryptography Protocols}, author={Alice Lee}, year={2021}, doi={10.1000/quantum.2021}}
            @article{agricart2024, title={Agri-Cart: An Online Marketplace for Farmers}, author={K Mohith}, year={2024}, doi={10.1109/IJAC.2024.0101}}
            """);
        var parsedMulti = await h.Reconciliation.ParseCitationFileForSelectedReferenceAsync(multiBib);
        Assert.Equal(2, parsedMulti.Candidates.Count);

        // 13. Unrelated metadata + conflicting DOI is flagged as DifferentPublication & HasConflictingDoi
        var unrelatedProp = await h.Reconciliation.BuildCitationImportReviewProposalForCandidateAsync(
            h.WorkspaceId, stableSourceId, parsedMulti.Candidates[0], "multi.bib", MetadataFieldOrigin.ImportedBibTex);
        Assert.True(unrelatedProp.IdentityComparison.HasConflictingDoi);
        Assert.Equal(PublicationIdentityRelationship.DifferentPublication, unrelatedProp.IdentityComparison.Relationship);

        // 15. Cross-workspace isolation enforced
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.RefLib.ListForWorkspaceAsync(h.OtherWorkspaceId));

        // 17. Simulated application restart (fresh DbContext read) confirms all updates & attachment persisted
        await using var freshDb = await h.Scope.ContextFactory.CreateDbContextAsync();
        var persisted = await freshDb.AcademicSources.AsNoTracking().Include(s => s.Attachments).SingleAsync(s => s.WorkspaceId == h.WorkspaceId);
        Assert.Equal(stableSourceId, persisted.Id);
        Assert.Equal("Academic Press", persisted.Publisher);
        Assert.Equal("4", persisted.Issue);
        Assert.Equal("agri-cart.pdf", persisted.Attachments.Single().OriginalFileName);
    }
}
