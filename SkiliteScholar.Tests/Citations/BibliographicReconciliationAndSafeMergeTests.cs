using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Literature;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Citations;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Sources;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Tests.Helpers;
using Xunit;

namespace SkiliteScholar.Tests.Citations;

public sealed class BibliographicReconciliationAndSafeMergeTests
{
    private static async Task<(
        IsolatedStorageScope Scope,
        CurrentUserContext User,
        Guid ResearcherId,
        Guid WorkspaceId,
        WorkspaceStorageService Storage,
        BibliographicMetadataExtractor Extractor,
        BibliographicIdentityAndQualityService Identity,
        AcademicSourceService SourceSvc,
        UnifiedReferenceLibraryService RefLib,
        ReferenceReconciliationService Reconciliation)> CreateHarnessAsync()
    {
        var scope = new IsolatedStorageScope();
        Directory.CreateDirectory(scope.RootDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(scope.Paths.DatabaseFilePath)!);
        await using (var initDb = await scope.ContextFactory.CreateDbContextAsync())
        {
            await initDb.Database.MigrateAsync();
        }

        var researcherId = Guid.NewGuid();
        var wsId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        await using (var db = await scope.ContextFactory.CreateDbContextAsync())
        {
            db.ResearcherAccounts.Add(new ResearcherAccount
            {
                Id = researcherId,
                NormalizedPhoneNumber = "+233201234567",
                Status = AccountStatus.Active,
                CreatedUtc = now,
                UpdatedUtc = now
            });
            db.Workspaces.Add(new Workspace
            {
                Id = wsId,
                OwnerResearcherId = researcherId,
                Title = "Agri-Cart Research Workspace",
                ShortDescription = "Bibliographic reconciliation test",
                ResearchDiscipline = ResearchDiscipline.SoftwareDevelopment,
                ResearchMode = ResearchMode.Hybrid,
                Status = WorkspaceStatus.Active,
                CreatedUtc = now,
                UpdatedUtc = now
            });
            await db.SaveChangesAsync();
        }

        var user = new CurrentUserContext();
        user.SetAuthenticated(researcherId, "+233201234567", "Dr. Mensah", "DM", null, Guid.NewGuid());
        var storage = new WorkspaceStorageService(scope.Paths, NullLogger<WorkspaceStorageService>.Instance);
        await storage.EnsureWorkspaceDirectoriesAsync(researcherId, wsId);

        var settings = new SettingsService(scope.ContextFactory, TimeProvider.System, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        var memCache = new MemoryCacheService(settings, NullLogger<MemoryCacheService>.Instance);
        var diskCache = new DiskCacheService(scope.Paths, settings, TimeProvider.System, NullLogger<DiskCacheService>.Instance);
        var wsCtx = new WorkspaceContext();
        var wsSvc = new WorkspaceService(scope.ContextFactory, user, wsCtx, storage, null!, memCache, diskCache, TimeProvider.System, NullLogger<WorkspaceService>.Instance);
        var parser = new ReferenceMetadataParser();
        var textExt = new DocumentTextExtractor(NullLogger<DocumentTextExtractor>.Instance);
        var bibExt = new BibliographicMetadataExtractor();
        var identity = new BibliographicIdentityAndQualityService(bibExt);
        var sourceSvc = new AcademicSourceService(scope.ContextFactory, user, wsSvc, storage, textExt, parser, memCache, TimeProvider.System, NullLogger<AcademicSourceService>.Instance);
        var refLib = new UnifiedReferenceLibraryService(scope.ContextFactory, user, parser, TimeProvider.System, NullLogger<UnifiedReferenceLibraryService>.Instance, storage, identity);
        var recon = new ReferenceReconciliationService(scope.ContextFactory, user, sourceSvc, refLib, parser, bibExt, identity, storage, TimeProvider.System, NullLogger<ReferenceReconciliationService>.Instance);

        return (scope, user, researcherId, wsId, storage, bibExt, identity, sourceSvc, refLib, recon);
    }

    [Fact]
    public async Task MetadataExtractor_RejectsContaminatedAuthors_ExtractsMultiLineTitle_Authors_And_SeparatesReferenceDois()
    {
        var h = await CreateHarnessAsync();
        using var _ = h.Scope;

        Assert.True(h.Extractor.IsSuspiciousAuthorValue("Windows"));
        Assert.True(h.Extractor.IsSuspiciousAuthorValue("Microsoft Word"));
        Assert.True(h.Extractor.IsSuspiciousAuthorValue("Administrator"));
        Assert.True(h.Extractor.IsSuspiciousAuthorValue("Microsoft Print to PDF"));
        Assert.False(h.Extractor.IsSuspiciousAuthorValue("K Mohith"));
        Assert.False(h.Extractor.IsSuspiciousAuthorValue("World Health Organization"));

        var samplePaper = Path.Combine(h.Scope.RootDirectory, "agricart.txt");
        await File.WriteAllTextAsync(samplePaper, """
            International Journal of Software Engineering, Vol. 14, Issue 2, pp. 44-59, Published 2024
            Agri-Cart: An Online Marketplace
            for Smallholder Farmers Using Mobile Cloud Architecture
            K Mohith, S Malathi and R Priya
            Department of Computer Science, Anna University, mohith@university.edu
            DOI: 10.1109/IJSE.2024.00123

            Abstract: This paper presents an online agricultural marketplace platform connecting smallholder farmers directly with regional buyers.

            1. Introduction
            Digital marketplaces improve price transparency.

            References
            [1] J. Smith, "Unrelated Supply Chain Paper," 2021. doi: 10.1000/unrelated.ref.9999
            """);

        var extracted = await h.Extractor.ExtractFromFileAsync(samplePaper);
        Assert.Contains("Agri-Cart: An Online Marketplace", extracted.Title);
        Assert.Contains("Smallholder Farmers", extracted.Title);
        Assert.Equal(3, extracted.Authors.Count);
        Assert.Equal(2024, extracted.PublicationYear);
        Assert.Equal("14", extracted.Volume);
        Assert.Equal("2", extracted.Issue);
        Assert.Equal("44-59", extracted.PageRange);

        // Front-matter DOI is eligible for auto-proposal; Reference section DOI is NEVER eligible for auto-proposal
        var frontDoi = extracted.DoiCandidates.Single(d => d.NormalizedDoi == "10.1109/ijse.2024.00123");
        Assert.Equal(DoiCandidateLocation.LabelledFrontMatter, frontDoi.Location);
        Assert.True(frontDoi.IsEligibleForAutoProposal);

        var refDoi = extracted.DoiCandidates.Single(d => d.NormalizedDoi == "10.1000/unrelated.ref.9999");
        Assert.Equal(DoiCandidateLocation.ReferencesOrBibliography, refDoi.Location);
        Assert.False(refDoi.IsEligibleForAutoProposal);

        // Rejected DOIs are excluded on rescan
        var rescanned = await h.Extractor.ExtractFromFileAsync(samplePaper, rejectedNormalizedDois: ["10.1109/ijse.2024.00123"]);
        Assert.DoesNotContain(rescanned.DoiCandidates, d => d.NormalizedDoi == "10.1109/ijse.2024.00123");
    }

    [Fact]
    public void BibliographicIdentity_HandlesAgriCartTypo_ConflictingDoi_And_DifferentPublicationsWithSimilarTitles()
    {
        var ext = new BibliographicMetadataExtractor();
        var id = new BibliographicIdentityAndQualityService(ext);

        // Section 12: Agri-Cart typo ("Framers" vs "Farmers") + suspicious "Windows" author -> ProbableMatch requiring researcher confirmation
        var agriCmp = id.Compare(
            "Agri cart: An Online Marketplace for Framers", ["K Mohith", "S Malathi"], 2024, null, null, null, AcademicSourceType.JournalArticle,
            "Agri-Cart: An Online Marketplace for Farmers", ["Windows"], null, null, null, null, AcademicSourceType.JournalArticle);
        Assert.Equal(PublicationIdentityRelationship.ProbableMatch, agriCmp.Relationship);
        Assert.True(agriCmp.RequiresResearcherConfirmation);

        // Quality assessment flags "Windows" as Invalid / Suspicious
        var windowsQuality = id.AssessQuality(
            "Agri-Cart: An Online Marketplace for Farmers",
            [new ReferenceAuthorInput("Windows", "Windows", null, false, false)],
            null, null, null, null, null, null, AcademicSourceType.JournalArticle,
            new Dictionary<string, MetadataFieldOrigin>());
        Assert.Equal(CitationReadinessStatus.Invalid, windowsQuality.Status);
        Assert.Contains("Windows", windowsQuality.SuspiciousAuthorFlags);

        // Conflicting DOIs -> requires confirmation / never auto-merged
        var doiConflict = id.Compare(
            "Deep Learning for Crop Disease Detection", ["A. Mensah"], 2024, "10.1000/aaa", null, null, AcademicSourceType.JournalArticle,
            "Deep Learning for Crop Disease Detection", ["A. Mensah"], 2024, "10.1000/bbb", null, null, AcademicSourceType.JournalArticle);
        Assert.True(doiConflict.HasConflictingDoi);
        Assert.True(doiConflict.RequiresResearcherConfirmation);
        Assert.NotEqual(PublicationIdentityRelationship.SamePublication, doiConflict.Relationship);

        // Different publications with similar titles (different authors AND different years) -> DifferentPublication
        var diffPub = id.Compare(
            "Smart Agriculture Marketplace Platform", ["K. Boateng"], 2019, null, null, null, AcademicSourceType.JournalArticle,
            "Smart Agriculture Marketplace Platform", ["J. Owusu"], 2024, null, null, null, AcademicSourceType.JournalArticle);
        Assert.Equal(PublicationIdentityRelationship.DifferentPublication, diffPub.Relationship);
    }

    [Fact]
    public async Task AgriCartDuplicateDataRepair_SafeMerge_PreservesPhysicalPaper_Revisions_Citations_Chunks_And_LiteratureMatrix()
    {
        var h = await CreateHarnessAsync();
        using var _ = h.Scope;

        // Reference A: Metadata-only with clean authors
        var refA = await h.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            h.WorkspaceId, null, "Agri cart: An Online Marketplace for Framers", AcademicSourceType.JournalArticle,
            [new ReferenceAuthorInput("K Mohith", "Mohith", "K", false, false), new ReferenceAuthorInput("S Malathi", "Malathi", "S", false, false)],
            2024, null, "International Journal of AgriTech", null, null, null, null, null, null, null, null, null, null, null, null, null, null,
            EvidenceVerificationStatus.Unverified, MetadataProvenance.Manual));

        // Reference B: Uploaded paper with contaminated "Windows" author
        var paperPath = Path.Combine(h.Scope.RootDirectory, "AgriCart_Original.txt");
        await File.WriteAllTextAsync(paperPath, "Agri-Cart: An Online Marketplace for Farmers\nFull text describing farmer-to-buyer orders and inventory tracking.");
        var imported = await h.SourceSvc.ImportFilesAsync(h.WorkspaceId, [paperPath]);
        var refBId = imported[0].AcademicSourceId!.Value;

        // Seed Reference B with suspicious "Windows" author, a citation anchor, and a Literature Matrix row
        var docId = Guid.NewGuid();
        var secId = Guid.NewGuid();
        var matrixId = Guid.NewGuid();
        var matrixRowId = Guid.NewGuid();
        await using (var db = await h.Scope.ContextFactory.CreateDbContextAsync())
        {
            var srcB = await db.AcademicSources.Include(s => s.Authors).FirstAsync(s => s.Id == refBId);
            srcB.Title = "Agri-Cart: An Online Marketplace for Farmers";
            srcB.NormalizedTitle = AcademicSource.NormalizeTitle(srcB.Title);
            db.AcademicAuthors.RemoveRange(srcB.Authors);
            db.AcademicAuthors.Add(new AcademicAuthor { Id = Guid.NewGuid(), AcademicSourceId = refBId, DisplayName = "Windows", DisplayOrder = 0 });

            db.ResearchDocuments.Add(new ResearchDocument
            {
                Id = docId, WorkspaceId = h.WorkspaceId, Title = "Thesis", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow,
                Sections = [new ResearchDocumentSection { Id = secId, ResearchDocumentId = docId, Title = "Literature Review", DisplayOrder = 0, StructuredContentJson = "{\"version\":1,\"blocks\":[]}", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow }]
            });
            db.DocumentCitationAnchors.Add(new DocumentCitationAnchor
            {
                Id = Guid.NewGuid(), WorkspaceId = h.WorkspaceId, ResearchDocumentId = docId, ResearchDocumentSectionId = secId,
                ReferenceId = refBId, CitationGroupKey = "g1", CreatedUtc = DateTime.UtcNow
            });
            db.LiteratureMatrices.Add(new LiteratureMatrix { Id = matrixId, WorkspaceId = h.WorkspaceId, Title = "Lit Matrix", Kind = LiteratureMatrixKind.LiteratureReview });
            db.LiteratureMatrixRows.Add(new LiteratureMatrixRow { Id = matrixRowId, LiteratureMatrixId = matrixId, WorkspaceId = h.WorkspaceId, ReferenceId = refBId, TitleOrSystemName = "Agri-Cart" });
            await db.SaveChangesAsync();
        }

        // 1. Duplicate detection recognizes the Agri-Cart typo + Windows match!
        var dupGroups = await h.RefLib.DetectDuplicatesAsync(h.WorkspaceId);
        Assert.Single(dupGroups);
        Assert.Equal(2, dupGroups[0].References.Count);

        // 2. Merge B into canonical surviving A -> physically relocates file, preserves K Mohith & S Malathi, preserves citations/chunks/matrix!
        var mergeResult = await h.RefLib.MergeReferencesAsync(h.WorkspaceId, refA.Id, [refBId]);
        Assert.True(mergeResult.Succeeded);
        Assert.Equal(1, mergeResult.ReassignedCitationsCount);

        // 3. Verify physical paper resolves cleanly on disk for surviving RefA (simulating post-restart Open Original Paper!)
        var resolvedPath = await h.Reconciliation.ResolveOriginalPaperFullPathAsync(h.WorkspaceId, refA.Id);
        Assert.NotNull(resolvedPath);
        Assert.True(File.Exists(resolvedPath));
        Assert.Contains(refA.Id.ToString("D"), resolvedPath);

        // 4. Verify all DB relationships survived and only 1 active canonical reference remains
        await using (var verifyDb = await h.Scope.ContextFactory.CreateDbContextAsync())
        {
            var remaining = await verifyDb.AcademicSources.Include(s => s.Authors).Where(s => s.WorkspaceId == h.WorkspaceId).ToListAsync();
            Assert.Single(remaining);
            Assert.Equal(refA.Id, remaining[0].Id);
            Assert.NotNull(remaining[0].CurrentRevisionId);
            Assert.DoesNotContain(remaining[0].Authors, a => a.DisplayName == "Windows");
            Assert.Contains(remaining[0].Authors, a => a.DisplayName == "K Mohith");

            Assert.Equal(1, await verifyDb.DocumentCitationAnchors.CountAsync(a => a.ReferenceId == refA.Id));
            Assert.True(await verifyDb.DocumentChunks.AnyAsync(c => c.AcademicSourceId == refA.Id));
            Assert.Equal(refA.Id, (await verifyDb.LiteratureMatrixRows.FirstAsync(r => r.Id == matrixRowId)).ReferenceId);
        }
    }

    [Fact]
    public async Task WorkflowA_MetadataFirstAttachment_WorkflowB_PaperFirstImport_DoiRejection_And_StaleProposalRejection()
    {
        var h = await CreateHarnessAsync();
        using var _ = h.Scope;

        // Workflow A: Import BibTeX first (metadata-only), then upload matching paper -> reconciles without creating duplicate
        var metaRef = await h.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            h.WorkspaceId, null, "Offline Semantic Retrieval in Desktop Research Tools", AcademicSourceType.JournalArticle,
            [new ReferenceAuthorInput("Ama Owusu", "Owusu", "Ama", false, false)],
            2025, null, "IEEE Access", null, null, null, null, null, "10.1109/ACCESS.2025.77777", null, null, null, null, null, null, null, null,
            EvidenceVerificationStatus.Unverified, MetadataProvenance.Manual));

        var matchingPaper = Path.Combine(h.Scope.RootDirectory, "owusu2025.txt");
        await File.WriteAllTextAsync(matchingPaper, """
            Offline Semantic Retrieval in Desktop Research Tools
            Ama Owusu
            Published 2025
            DOI: 10.1109/ACCESS.2025.77777
            Abstract: Local SQLite vector search enables private offline academic retrieval.
            """);

        var uploadRes = await h.Reconciliation.UploadPaperWithReconciliationAsync(new CombinedPaperUploadRequest(h.WorkspaceId, matchingPaper));
        Assert.True(uploadRes.Succeeded);
        Assert.Equal(metaRef.Id, uploadRes.ReconciledReferenceId); // Attached to existing metadata-only record!

        // Remove incorrect DOI -> persisted in RejectedDoisJson so rescanning never restores it
        var reloaded = await h.SourceSvc.GetByIdAsync(h.WorkspaceId, metaRef.Id);
        var afterRemove = await h.Reconciliation.RemoveOrReplaceDoiAsync(h.WorkspaceId, metaRef.Id, reloaded!.ConcurrencyVersion, replacementDoi: null);
        Assert.Null(afterRemove.Doi);

        var rescanProposal = await h.Reconciliation.BuildRescanReviewProposalAsync(h.WorkspaceId, metaRef.Id);
        Assert.Contains("10.1109/access.2025.77777", rescanProposal.RejectedDois);
        Assert.DoesNotContain(rescanProposal.DoiCandidates, d => d.NormalizedDoi == "10.1109/access.2025.77777");

        // Stale ConcurrencyVersion proposal MUST be rejected
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Reconciliation.ApplyMetadataReviewAsync(
            new ApplyMetadataReviewRequest(h.WorkspaceId, metaRef.Id, ExpectedConcurrencyVersion: 0,
                new Dictionary<string, string?> { ["title"] = "Stale Overwrite" }, null, MetadataFieldOrigin.ExtractedFrontMatter)));

        // Workflow B: Import cleaner BibTeX metadata onto paper-backed reference via Review Proposal
        var bibProposal = await h.Reconciliation.BuildCitationImportReviewProposalAsync(
            h.WorkspaceId, metaRef.Id,
            "@article{owusu2025, title={Offline Semantic Retrieval in Desktop Research Tools}, author={Ama Owusu}, year={2025}, journal={IEEE Access}, volume={13}, pages={100-115}}",
            "owusu2025.bib", MetadataFieldOrigin.ImportedBibTex);

        var applied = await h.Reconciliation.ApplyMetadataReviewAsync(new ApplyMetadataReviewRequest(
            h.WorkspaceId, metaRef.Id, bibProposal.ExpectedConcurrencyVersion,
            new Dictionary<string, string?> { ["volume"] = "13", ["pageRange"] = "100-115" },
            null, MetadataFieldOrigin.ImportedBibTex, MarkAsResearcherConfirmed: true));
        Assert.Equal("13", applied.Volume);
        Assert.Equal("100-115", applied.PageRange);
    }
}
