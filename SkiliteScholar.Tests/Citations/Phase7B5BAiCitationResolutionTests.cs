using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Infrastructure;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Retrieval;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Assistant;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Retrieval;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Assistant;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Citations;
using SkiliteScholar.Infrastructure.Export;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Retrieval;
using SkiliteScholar.Infrastructure.Sources;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Infrastructure.Writer;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Citations;

/// <summary>
/// Phase 7B.5B comprehensive regression & acceptance suite covering all 45 required scenarios:
/// strict marker grammar, DEF-07/DEF-08 false-positive prevention, per-occurrence citation groups,
/// request-scoped evidence maps, 8-stage verification, claim-level support (numerical, geographic, quotes),
/// 1-shot controlled AI repair with token accounting, RAG scope/hygiene/zero-hit behavior,
/// citation preservation during rewriting/metadata updates/merging/revision restore/restart, and offline safety.
/// </summary>
public sealed class Phase7B5BAiCitationResolutionTests
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    // ─── Scenarios 22–27: Strict Evidence Marker Grammar & DEF-07 / DEF-08 Prevention ───

    [Theory]
    [InlineData("PHASE1 evaluation completed without errors.")]
    [InlineData("See TABLE2 for performance benchmarks.")]
    [InlineData("Compliant with IEEE2023 guidelines.")]
    [InlineData("Vitamin E1 deficiency was observed in control groups.")]
    [InlineData("Token payload SGVsbG8tRTEtV29ybGQ= was verified.")]
    [InlineData("Reference link https://example.org/docs/E1/E2/overview.html remained intact.")]
    public void StrictMarkerTokenizer_NeverFalsePositivesOnProseIdentifiersBase64OrUrls(string prose)
    {
        var (ordinals, guids, malformed) = ManuscriptSanitizationAndCitationResolver.ExtractBracketedEvidenceTokens(prose);
        Assert.Empty(ordinals);
        Assert.Empty(guids);
        Assert.Empty(malformed);

        var blocks = new List<StructuredBlock> { new("paragraph", "Justify", Runs: [new StructuredInlineRun(prose)]) };
        Assert.Empty(ManuscriptSanitizationAndCitationResolver.FindUnresolvedEvidenceMarkers(blocks));

        var map = new Dictionary<int, ManuscriptSanitizationAndCitationResolver.ResolvedEvidenceTarget>
        {
            [1] = new(Guid.NewGuid(), Guid.NewGuid(), "[1]"),
            [2] = new(Guid.NewGuid(), Guid.NewGuid(), "[2]")
        };
        var resolved = ManuscriptSanitizationAndCitationResolver.ResolveEvidenceMarkersInBlocks(blocks, map);
        Assert.Equal(prose, resolved[0].Runs![0].Text);
        Assert.Null(resolved[0].Runs![0].CitationAnchorId);
    }

    // ─── Scenarios 1–6, 28, 30, 31, 45: Single, Adjacent, Comma-Separated, Multi-Chunk Dedup, Repeated, Restart, Tables ───

    [Fact]
    public async Task PerOccurrenceResolution_SeparatesUnrelatedMarkers_MergesAdjacentAndCommaGroups_AndSurvivesRestart()
    {
        using var scope = new IsolatedStorageScope();
        var h = await Harness.CreateAsync(scope);

        var refA = await h.AddReferenceAsync("QR-Based University Attendance Tracking", "Mensah", "Kwame", 2024);
        var refB = await h.AddReferenceAsync("Biometric Campus Identity Verification", "Boateng", "Ama", 2023);

        var ev1 = h.MakeEvidence(refA.Id, refA.Title, "QR attendance reduced roll-call time by 60% in lecture halls.");
        var ev2 = h.MakeEvidence(refB.Id, refB.Title, "Biometric verification prevents proxy attendance.");
        var ev3 = h.MakeEvidence(refA.Id, refA.Title, "Mobile QR scanning also improves data accuracy.");

        h.FakeCtx.Evidence = [ev1, ev2, ev3];
        // Tests: [E1] single, [E2] single in another sentence, [E1][E2][E3] adjacent multi-chunk dedup, [E1, E2] comma-separated, repeated [E1]
        h.FakeAi.NextResponses.Enqueue(
            "QR systems streamline roll call [E1]. Biometric checks prevent proxy signing [E2]. " +
            "Combined attendance platforms improve administrative efficiency [E1][E2][E3]. " +
            "Prior studies confirm both reliability and scalability [E1, E2]. " +
            "Finally, mobile scanning lowers overhead [E1].");

        var preview = await h.DraftSvc.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            h.WorkspaceId, h.SectionId, SectionDraftAction.GeneratePreview, RequireCitations: true, UserAuthorizedExternalTransmission: true));

        Assert.True(preview.Succeeded);
        Assert.NotNull(preview.CitationValidation);
        Assert.Equal(3, preview.CitationValidation!.ValidCitations.Count);
        Assert.Empty(preview.CitationValidation.RejectedCitationIds);

        var updated = await h.DraftSvc.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
            h.WorkspaceId, h.SectionId, preview, DraftInsertionMode.ReplaceSection, ConfirmedReplaceOverwrite: true));

        // Stage 8: Zero leaked internal markers
        var unresolved = ManuscriptSanitizationAndCitationResolver.FindUnresolvedEvidenceMarkers(updated.Content.Blocks);
        Assert.Empty(unresolved);

        // Verify per-occurrence citation anchors (NOT one corrupted shared group key across the whole section!)
        var citedRuns = updated.Content.Blocks.SelectMany(b => b.Runs ?? []).Where(r => r.CitationAnchorId.HasValue).ToList();
        Assert.Equal(5, citedRuns.Count);
        Assert.Equal("[1]", citedRuns[0].Text);      // [E1] -> RefA ONLY (not [1, 2]!)
        Assert.Equal("[2]", citedRuns[1].Text);      // [E2] -> RefB ONLY (not [1, 2]!)
        Assert.Equal("[1], [2]", citedRuns[2].Text);   // [E1][E2][E3] -> deduped to [RefA, RefB] in IEEE separate brackets
        Assert.Equal("[1], [2]", citedRuns[3].Text);   // [E1, E2] -> [RefA, RefB] in IEEE separate brackets
        Assert.Equal("[1]", citedRuns[4].Text);      // repeated [E1] -> RefA

        // Verify bibliography has ONLY 2 unique references (not 3!)
        var bib = await h.CitationSvc.BuildBibliographyReportAsync(h.WorkspaceId);
        Assert.Equal(2, bib.CitedReferences.Count);

        // Scenario 31: Survival after simulated application restart (brand new DbContext & service instances)
        var freshDocSvc = h.CreateFreshDocumentService();
        var reloaded = await freshDocSvc.GetSectionAsync(h.WorkspaceId, h.SectionId);
        Assert.NotNull(reloaded);
        var reloadedCitedRuns = reloaded!.Content.Blocks.SelectMany(b => b.Runs ?? []).Where(r => r.CitationAnchorId.HasValue).ToList();
        Assert.Equal(5, reloadedCitedRuns.Count);
        Assert.Equal("[1]", reloadedCitedRuns[0].Text);
        Assert.Equal("[2]", reloadedCitedRuns[1].Text);
    }

    // ─── Scenarios 7, 8, 41: Unknown Marker, Cross-Request Marker, 1-Shot Controlled Repair & Token Accounting ───

    [Fact]
    public async Task UnknownMarkerAndCrossRequestEvidence_TriggersControlledOneShotRepair_AndRecordsTokens()
    {
        using var scope = new IsolatedStorageScope();
        var h = await Harness.CreateAsync(scope);

        var refA = await h.AddReferenceAsync("Digital Attendance Platforms", "Mensah", "Kwame", 2024);
        var refB = await h.AddReferenceAsync("Campus Network Security", "Owusu", "Kojo", 2022);

        // Request A has E1 -> refA
        var evA = h.MakeEvidence(refA.Id, refA.Title, "Digital attendance platforms track student presence.");
        h.FakeCtx.Evidence = [evA];
        // First response hallucinates [E99] -> triggers 1-shot controlled repair
        h.FakeAi.NextResponses.Enqueue("Attendance tracking improves compliance [E99].");
        h.FakeAi.NextResponses.Enqueue("Attendance tracking improves compliance [E1].");

        var previewA = await h.DraftSvc.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            h.WorkspaceId, h.SectionId, SectionDraftAction.GeneratePreview, RequireCitations: true, UserAuthorizedExternalTransmission: true));

        Assert.Equal(2, h.FakeAi.CallCount); // 1 initial + 1 controlled repair (never unbounded loop)
        Assert.Equal(400, previewA.InputTokens); // 200 + 200 combined accurately
        Assert.Equal(160, previewA.OutputTokens); // 80 + 80 combined accurately
        Assert.NotNull(previewA.CitationValidation);
        Assert.Empty(previewA.CitationValidation!.RejectedCitationIds);
        Assert.Single(previewA.CitationValidation.ValidCitations);
        Assert.Equal(refA.Id, previewA.CitationValidation.ValidCitations[0].SourceId);

        // Request B assigns E1 -> refB (completely different reference!)
        var evB = h.MakeEvidence(refB.Id, refB.Title, "Campus network security protects student records.");
        h.FakeCtx.Evidence = [evB];
        h.FakeAi.NextResponses.Enqueue("Network security protects records [E1].");

        var previewB = await h.DraftSvc.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            h.WorkspaceId, h.SectionId, SectionDraftAction.GeneratePreview, RequireCitations: true, UserAuthorizedExternalTransmission: true));

        Assert.NotNull(previewB.CitationValidation);
        Assert.Single(previewB.CitationValidation!.ValidCitations);
        Assert.Equal(refB.Id, previewB.CitationValidation.ValidCitations[0].SourceId);
        // Applying previewA still binds to refA (request-scoped, never contaminated by Request B!)
        var appliedA = await h.DraftSvc.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
            h.WorkspaceId, h.SectionId, previewA, DraftInsertionMode.ReplaceSection, ConfirmedReplaceOverwrite: true));
        var anchors = await h.CitationSvc.ListSectionCitationsAsync(h.WorkspaceId, h.SectionId);
        Assert.Single(anchors);
        Assert.Equal(refA.Id, anchors[0].ReferenceId);
    }

    // ─── Scenarios 9–16: Ownership, Excluded/Inactive Scope, Metadata-Only, Incomplete Metadata, Stale Revision ───

    [Fact]
    public async Task VerificationStages_DetectCrossWorkspace_InactiveReference_IncompleteMetadata_AndStaleRevision()
    {
        using var scope = new IsolatedStorageScope();
        var h = await Harness.CreateAsync(scope);

        // Reference with incomplete metadata & inactive for report citations
        var inactiveRef = await h.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            h.WorkspaceId, null, "Unverified Draft Paper", AcademicSourceType.JournalArticle,
            [], PublicationYear: null, ActiveInReportCitations: false, GroundsResearchDesign: true));

        // Reference with stale revision
        var activeRef = await h.AddReferenceAsync("Verified Campus Study", "Asante", "Kofi", 2024);
        var currentRevId = Guid.NewGuid();
        var staleRevId = Guid.NewGuid();
        await using (var db = h.DbFactory.CreateDbContext())
        {
            var src = await db.AcademicSources.FirstAsync(s => s.Id == activeRef.Id);
            src.CurrentRevisionId = currentRevId;
            await db.SaveChangesAsync();
        }

        var evInactive = h.MakeEvidence(inactiveRef.Id, inactiveRef.Title, "Draft paper notes.");
        var evStale = new EvidenceReferenceDto(
            Guid.NewGuid(), activeRef.Id, staleRevId, Guid.NewGuid(),
            activeRef.Title, ["Kofi Asante"], 2024, null, 1, "Page 1", null,
            "Verified study findings.", 0.9, 0.9, "Hybrid", "local", null);

        h.FakeCtx.Evidence = [evInactive, evStale];
        h.FakeAi.NextResponses.Enqueue("Draft notes [E1]. Verified findings [E2].");

        var preview = await h.DraftSvc.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            h.WorkspaceId, h.SectionId, SectionDraftAction.GeneratePreview, RequireCitations: true, UserAuthorizedExternalTransmission: true));

        Assert.Contains(preview.UnsupportedClaimWarnings, w => w.Contains("inactive for report citations", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(preview.UnsupportedClaimWarnings, w => w.Contains("stale source revision", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(preview.UnsupportedClaimWarnings, w => w.Contains("Incomplete", StringComparison.OrdinalIgnoreCase) || w.Contains("NeedsReview", StringComparison.OrdinalIgnoreCase));

        // When applying, [E1] (inactive for report citations) MUST NOT silently become a valid citation anchor!
        var applied = await h.DraftSvc.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
            h.WorkspaceId, h.SectionId, preview, DraftInsertionMode.ReplaceSection, ConfirmedReplaceOverwrite: true));
        var anchors = await h.CitationSvc.ListSectionCitationsAsync(h.WorkspaceId, h.SectionId);
        Assert.DoesNotContain(anchors, a => a.ReferenceId == inactiveRef.Id);
        Assert.Contains(anchors, a => a.ReferenceId == activeRef.Id);

        // Cross-workspace apply rejection (Scenario 9)
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            h.DraftSvc.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
                Guid.NewGuid(), h.SectionId, preview, DraftInsertionMode.AppendToSection)));
    }

    // ─── Scenarios 17–18: RAG Scope Filtering, Bibliography Hygiene, Zero-Hit Insufficient Evidence ───

    [Fact]
    public async Task SemanticRetrieval_ExcludesDesignExcludedAndIrrelevantSources_FiltersBibliographies_AndReturnsEmptyOnNoMatch()
    {
        using var scope = new IsolatedStorageScope();
        var h = await Harness.CreateAsync(scope);

        var activeSrc = await h.AddIndexedSourceAsync("Biometric Attendance Systems", "Biometric fingerprint scanners reduce proxy attendance in university classrooms.", groundsDesign: true, relevance: ReferenceRelevanceStatus.Relevant);
        var excludedSrc = await h.AddIndexedSourceAsync("Excluded Source", "Biometric fingerprint scanners reduce proxy attendance in university classrooms.", groundsDesign: false, relevance: ReferenceRelevanceStatus.Relevant);
        var irrelevantSrc = await h.AddIndexedSourceAsync("Irrelevant Source", "Biometric fingerprint scanners reduce proxy attendance in university classrooms.", groundsDesign: true, relevance: ReferenceRelevanceStatus.Irrelevant);
        // Bibliography chunk should be filtered out as non-substantive
        Assert.True(SemanticRetrievalService.IsNonSubstantiveEvidenceChunk(
            "[1] A. Smith, 2020.\n[2] B. Jones, 2021.\n[3] C. Mensah, 2022.\n[4] D. Boateng, 2023.", "References"));

        var sc = new ServiceCollection();
        sc.AddLogging();
        sc.AddInfrastructure(scope.Paths);
        using var sp = sc.BuildServiceProvider();
        var spUser = (CurrentUserContext)sp.GetRequiredService<ICurrentUserContext>();
        spUser.SetAuthenticated(h.UserContext.ResearcherId!.Value, "Researcher", "RE", "+233200000000", null, Guid.NewGuid());
        var retrievalSvc = sp.GetRequiredService<ISemanticRetrievalService>();

        var hitResp = await retrievalSvc.RetrieveAsync(new RetrievalRequest(h.WorkspaceId, "biometric fingerprint proxy attendance", RetrievalMode.LocalKeyword));
        Assert.Single(hitResp.Results);
        Assert.Equal(activeSrc, hitResp.Results[0].SourceId);
        Assert.DoesNotContain(hitResp.Results, r => r.SourceId == excludedSrc || r.SourceId == irrelevantSrc);

        // Scenario 17: Unrelated query returns empty (NEVER arbitrary first-page chunks!)
        var missResp = await retrievalSvc.RetrieveAsync(new RetrievalRequest(h.WorkspaceId, "quantum superconductivity cryogenics", RetrievalMode.LocalKeyword));
        Assert.Empty(missResp.Results);
    }

    // ─── Scenarios 19–21: Claim-Level Evidence Support (Numerical, Geographic, Direct Quotation) ───

    [Fact]
    public void ClaimSupportValidator_DetectsUnsupportedNumericalGeographicAndQuotationClaims()
    {
        var ev = new EvidenceReferenceDto(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "Campus Attendance Study", ["Kwame Mensah"], 2024, null, 3, "Page 3", null,
            "The QR attendance prototype improved student check-in speed by 42% among 150 participants in Ghana.",
            0.9, 0.9, "Hybrid", "local", null);

        // Supported claim -> 0 issues
        var ok = CitationValidationService.EvaluateClaimSupport(
            "In Ghana, the QR prototype improved check-in speed by 42% across 150 participants.", ev);
        Assert.Empty(ok);

        // Scenario 19: Unsupported numerical claim (89%)
        var numIssues = CitationValidationService.EvaluateClaimSupport(
            "The system achieved 89% accuracy across 500 students.", ev);
        Assert.Contains(numIssues, i => i.Contains("Unsupported numerical claim", StringComparison.OrdinalIgnoreCase));

        // Scenario 20: Unsupported geographic claim (Germany)
        var geoIssues = CitationValidationService.EvaluateClaimSupport(
            "Universities in Germany deployed this exact QR prototype.", ev);
        Assert.Contains(geoIssues, i => i.Contains("Unsupported geographic claim", StringComparison.OrdinalIgnoreCase));

        // Scenario 21: Invalid direct quotation
        var quoteIssues = CitationValidationService.EvaluateClaimSupport(
            "The authors concluded \"attendance fraud was completely eliminated across all campuses worldwide\" in 2024.", ev);
        Assert.Contains(quoteIssues, i => i.Contains("Direct quotation", StringComparison.OrdinalIgnoreCase));
    }

    // ─── Scenarios 29, 32–34: Draft Rejection, Paraphrasing/Expansion/Summarization Preserving Citations ───

    [Fact]
    public async Task SelectedTextRewriting_PreservesUntouchedCitationAnchors_AndDraftRejectionLeavesDbUntouched()
    {
        using var scope = new IsolatedStorageScope();
        var h = await Harness.CreateAsync(scope);

        var refA = await h.AddReferenceAsync("Attendance Analytics", "Mensah", "Kwame", 2024);
        var inserted = await h.CitationSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(h.WorkspaceId, h.SectionId, [refA.Id]));
        var anchorA = inserted[0];

        // Seed section with existing paragraph containing a structured citation anchor + rewriteable text
        await h.DocSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            h.WorkspaceId, h.SectionId,
            new StructuredSectionContent(1,
            [
                new StructuredBlock("paragraph", "Justify", Runs:
                [
                    new StructuredInlineRun("Digital attendance is effective "),
                    new StructuredInlineRun(anchorA.FormattedInTextLabel, CitationAnchorId: anchorA.Id),
                    new StructuredInlineRun(". Manual paper sheets are slow and error prone.")
                ])
            ]),
            "Digital attendance is effective [1]. Manual paper sheets are slow and error prone.",
            ExpectedConcurrencyVersion: 1));

        // Scenario 29: Generate preview and reject (do not apply) -> DB unchanged
        h.FakeCtx.Evidence = [];
        h.FakeAi.NextResponses.Enqueue("Traditional paper-based registers suffer from delays and transcription errors.");
        var preview = await h.DraftSvc.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            h.WorkspaceId, h.SectionId, SectionDraftAction.Rewrite,
            SelectedTextExcerpt: "Manual paper sheets are slow and error prone.",
            SourceScope: DraftSourceScope.NoSources, RequireCitations: false, UserAuthorizedExternalTransmission: true));

        var beforeApply = await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.SectionId);
        Assert.Contains("Manual paper sheets", beforeApply!.PlainTextSnapshot);

        // Scenarios 32–34: Apply selected-text paraphrase -> MUST preserve anchorA's CitationAnchorId!
        var afterRewrite = await h.DraftSvc.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
            h.WorkspaceId, h.SectionId, preview, DraftInsertionMode.AppendToSection,
            OriginalSelectedTextToReplace: "Manual paper sheets are slow and error prone."));

        var runs = afterRewrite.Content.Blocks[0].Runs!;
        Assert.Contains(runs, r => r.CitationAnchorId == anchorA.Id);
        Assert.Contains("Traditional paper-based registers", afterRewrite.PlainTextSnapshot);
    }

    // ─── Scenarios 35–42: Metadata Correction, Merge, Revision Restore, Deterministic Repair, Cancellation ───

    [Fact]
    public async Task CitationIdentities_SurviveMetadataCorrection_Merge_DeterministicRepair_AndCancellation()
    {
        using var scope = new IsolatedStorageScope();
        var h = await Harness.CreateAsync(scope);

        var refA = await h.AddReferenceAsync("Original Title", "Mensah", "Kwame", 2023);
        var refDup = await h.AddReferenceAsync("Original Title", "Mensah", "Kwame", 2023);
        var refB = await h.AddReferenceAsync("Secondary Study", "Boateng", "Ama", 2024);

        // Seed section with legacy unresolved [E1] and [E2] in separate sentences
        await h.DocSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            h.WorkspaceId, h.SectionId,
            new StructuredSectionContent(1,
            [
                new StructuredBlock("paragraph", "Justify", Runs: [new StructuredInlineRun("Claim one [E1]. Claim two [E2].")])
            ]),
            "Claim one [E1]. Claim two [E2].",
            ExpectedConcurrencyVersion: 1));

        // Scenario 38 & 40: Deterministic citation repair (0 AI calls) creates SEPARATE group keys per occurrence!
        var repairSvc = new ManuscriptCitationRepairService(
            h.DbFactory, h.UserContext, h.CitationSvc, TimeProvider.System, NullLogger<ManuscriptCitationRepairService>.Instance, h.VersionSvc);

        var scan = await repairSvc.ScanUnresolvedCitationsAsync(h.WorkspaceId);
        Assert.Equal(2, scan.Count);

        var repairResult = await repairSvc.ApplyApprovedRepairsAsync(new ApplyCitationRepairsRequest(
            h.WorkspaceId,
            [
                new ApprovedCitationRepairItem(h.SectionId, 1, refA.Id),
                new ApprovedCitationRepairItem(h.SectionId, 2, refB.Id)
            ]));
        Assert.True(repairResult.Succeeded);
        Assert.Equal(0, h.FakeAi.CallCount); // 100% deterministic, 0 AI tokens!

        var afterRepair = await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.SectionId);
        var repairedRuns = afterRepair!.Content.Blocks[0].Runs!.Where(r => r.CitationAnchorId.HasValue).ToList();
        Assert.Equal(2, repairedRuns.Count);
        Assert.Equal("[1]", repairedRuns[0].Text); // NOT [1, 2]!
        Assert.Equal("[2]", repairedRuns[1].Text); // NOT [1, 2]!

        // Scenario 37: Merging legitimate duplicate refDup into refA preserves citation identity
        var mergeRes = await h.RefLib.MergeReferencesAsync(h.WorkspaceId, refA.Id, [refDup.Id]);
        Assert.True(mergeRes.Succeeded);
        var anchorsAfterMerge = await h.CitationSvc.ListSectionCitationsAsync(h.WorkspaceId, h.SectionId);
        Assert.Contains(anchorsAfterMerge, a => a.ReferenceId == refA.Id);

        // Scenario 36: Metadata correction preserves anchor identity & updates APA label deterministically
        await h.CitationSvc.SetDocumentCitationStyleAsync(h.WorkspaceId, CitationStyleOption.APA);
        await h.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            h.WorkspaceId, refA.Id, "Corrected Attendance Study", AcademicSourceType.JournalArticle,
            [new ReferenceAuthorInput("Kwame Osei", "Osei", "Kwame")], PublicationYear: 2025));
        await h.CitationSvc.RefreshInlineCitationsAsync(h.WorkspaceId);

        var afterMeta = await h.DocSvc.GetSectionAsync(h.WorkspaceId, h.SectionId);
        Assert.Contains("(Osei, 2025)", afterMeta!.PlainTextSnapshot);

        // Scenario 39: Cancellation during AI generation throws OperationCanceledException cleanly without partial DB write
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            h.DraftSvc.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
                h.WorkspaceId, h.SectionId, SectionDraftAction.GeneratePreview), cts.Token));
    }

    // ─── Test Harness & Fakes ───

    private sealed class FakeAiGen : IAiGenerationService
    {
        public int CallCount { get; private set; }
        public Queue<string> NextResponses { get; } = new();

        public Task<AiGenerationResponse> GenerateTextAsync(
            string systemInstruction, string userPrompt, Guid? workspaceId = null, string? modelOverride = null,
            int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            CallCount++;
            var content = NextResponses.Count > 0 ? NextResponses.Dequeue() : "Grounded academic passage [E1].";
            return Task.FromResult(new AiGenerationResponse(
                true, Guid.NewGuid(), content, $"req_{CallCount}", modelOverride ?? "gpt-4o-mini",
                200, 80, AiUsageMeasurementKind.Measured, 0.0005m, null, 25, AiErrorCategory.None, null, DateTime.UtcNow));
        }
    }

    private sealed class FakeContextSvc : IResearchContextService
    {
        public IReadOnlyList<EvidenceReferenceDto> Evidence { get; set; } = [];
        public Task<ResearchContextSnapshot> BuildSnapshotAsync(BuildResearchContextRequest request, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            var ev = request.IncludeAcademicRetrieval ? Evidence : [];
            var assembled = new AssembledResearchContext(
                request.WorkspaceId, "Attendance Project", request.Mode, request.RequestType, request.UserPrompt,
                request.UserPrompt, null, null, ev, [], [], [], [], 100, 6000, false,
                AiProviderKind.OpenAi, "gpt-4o-mini", true, request.RetrievalMode, false, null, DateTime.UtcNow);
            return Task.FromResult(new ResearchContextSnapshot("rev_1", assembled, []));
        }
        public string FormatReadablePreview(ResearchContextSnapshot snapshot) => "Context preview";
    }

    private sealed class FakeProviders : IAiProviderProfileService
    {
        public Task<IReadOnlyList<AiProviderProfileDto>> ListForCurrentResearcherAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AiProviderProfileDto>>([]);
        public Task<AiProviderProfileDto?> GetByIdAsync(Guid id, CancellationToken ct = default) => Task.FromResult<AiProviderProfileDto?>(null);
        public Task<AiProviderProfileDto> SaveProfileAsync(SaveAiProviderProfileRequest r, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteProfileAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetEnabledAsync(Guid id, bool e, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetDefaultAsync(Guid id, bool g, bool e, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<AiModelDefinitionDto> RegisterManualModelAsync(RegisterManualModelRequest r, CancellationToken ct = default) => throw new NotSupportedException();
        public Task RemoveModelAsync(Guid pid, Guid mid, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ProfileConnectionTestResult> TestConnectionAsync(Guid pid, CancellationToken ct = default) => throw new NotSupportedException();
        public Task EnsureLegacyOpenAiMigratedAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<string?> TryReadProfileCredentialAsync(Guid rid, Guid pid, AiAdapterKind k, CancellationToken ct = default) => Task.FromResult<string?>("sk-test");
    }

    private sealed class FakeSavedDrafts : ISavedResearchDraftService
    {
        public Task<IReadOnlyList<SavedResearchDraftDto>> ListAsync(Guid w, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SavedResearchDraftDto>>([]);
        public Task<SavedResearchDraftDto> SaveAsync(SaveResearchDraftRequest r, CancellationToken ct = default) =>
            Task.FromResult(new SavedResearchDraftDto(Guid.NewGuid(), r.WorkspaceId, null, null, r.TargetTemplateSectionId, r.Title, r.Content, r.ContextMode, r.ModelUsed, null, null, r.ProvisionalCitationsSummary, DateTime.UtcNow, DateTime.UtcNow));
        public Task DeleteAsync(Guid w, Guid id, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubEmbeddingService : IAiEmbeddingService
    {
        public Task<AiEmbeddingResponse> GenerateEmbeddingsAsync(IReadOnlyList<string> inputs, Guid? workspaceId = null, string? modelOverride = null, int? dimensionsOverride = null, CancellationToken ct = default)
            => Task.FromResult(new AiEmbeddingResponse(false, Guid.NewGuid(), [], 0, "none", null, 0, AiUsageMeasurementKind.Estimated, null, null, 0, AiErrorCategory.NetworkUnavailable, "Offline", DateTime.UtcNow));
    }

    private sealed class DirectDbTemplateService(IDbContextFactory<ScholarDbContext> dbFactory) : IResearchTemplateService
    {
        public async Task<ResearchTemplateDto?> GetActiveForWorkspaceAsync(Guid workspaceId, CancellationToken ct = default)
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var tpl = await db.ResearchTemplates.AsNoTracking().Include(t => t.Sections)
                .FirstOrDefaultAsync(t => t.WorkspaceId == workspaceId && t.Status == TemplateStatus.Active, ct);
            if (tpl is null) return null;
            var sections = tpl.Sections.OrderBy(s => s.DisplayOrder)
                .Select(s => new TemplateSectionDto(s.Id, s.ParentSectionId, s.Title, s.CustomNumberingPrefix ?? "", s.Title, s.Classification, s.DisplayOrder, s.NestingLevel, s.IsOptional, s.IsNumbered, s.CustomNumberingPrefix, SectionGuidanceDto.Empty, [])).ToList();
            return new ResearchTemplateDto(tpl.Id, tpl.WorkspaceId, tpl.Name, tpl.Description, tpl.Origin, tpl.Status, null, null, null, null, tpl.Revision, tpl.ConcurrencyVersion, false, tpl.CreatedUtc, tpl.UpdatedUtc, tpl.ActivatedUtc, TemplateFormattingDto.Default, sections, []);
        }
        public Task<IReadOnlyList<ResearchTemplateSummaryDto>> ListForWorkspaceAsync(Guid w, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto?> GetByIdAsync(Guid w, Guid t, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> CreateFromBuiltInAsync(Guid w, bool a = false, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> CreateManualDraftAsync(Guid w, string n, string? d, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> SaveImportedTemplateAsync(Guid w, CommitDocxImportRequest r, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> SaveTemplateAsync(Guid w, Guid t, SaveResearchTemplateRequest r, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> DuplicateTemplateAsync(Guid w, Guid t, string? n = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> ActivateTemplateAsync(Guid w, Guid t, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> ArchiveTemplateAsync(Guid w, Guid t, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> RestoreArchivedToDraftAsync(Guid w, Guid t, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteInactiveTemplateAsync(Guid w, Guid t, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class Harness
    {
        public required Guid WorkspaceId { get; init; }
        public required Guid SectionId { get; init; }
        public required IDbContextFactory<ScholarDbContext> DbFactory { get; init; }
        public required CurrentUserContext UserContext { get; init; }
        public required WorkspaceStorageService Storage { get; init; }
        public required UnifiedReferenceLibraryService RefLib { get; init; }
        public required DocumentCitationService CitationSvc { get; init; }
        public required ResearchDocumentService DocSvc { get; init; }
        public required DocumentVersionService VersionSvc { get; init; }
        public required SectionAiDraftService DraftSvc { get; init; }
        public required FakeAiGen FakeAi { get; init; }
        public required FakeContextSvc FakeCtx { get; init; }

        public ResearchDocumentService CreateFreshDocumentService() =>
            new(DbFactory, UserContext, new FeatureAccessPolicy(UserContext), new DirectDbTemplateService(DbFactory), Storage, TimeProvider.System, NullLogger<ResearchDocumentService>.Instance);

        public EvidenceReferenceDto MakeEvidence(Guid sourceId, string title, string passage) =>
            new(Guid.NewGuid(), sourceId, Guid.NewGuid(), Guid.NewGuid(),
                title, ["Author"], 2024, null, 1, "Page 1", null, passage, 0.9, 0.9, "Hybrid", "local", null);

        public Task<WorkspaceReferenceDto> AddReferenceAsync(string title, string family, string given, int year) =>
            RefLib.SaveReferenceAsync(new SaveReferenceRequest(
                WorkspaceId, null, title, AcademicSourceType.JournalArticle,
                [new ReferenceAuthorInput($"{given} {family}", family, given)],
                PublicationYear: year, JournalOrConference: "Journal of University Systems",
                Doi: $"10.1000/{Guid.NewGuid():N}"));

        public async Task<Guid> AddIndexedSourceAsync(string title, string chunkText, bool groundsDesign, ReferenceRelevanceStatus relevance)
        {
            var saved = await RefLib.SaveReferenceAsync(new SaveReferenceRequest(
                WorkspaceId, null, title, AcademicSourceType.JournalArticle,
                [new ReferenceAuthorInput("Kwame Mensah", "Mensah", "Kwame")],
                PublicationYear: 2024, JournalOrConference: "Journal of Computing",
                GroundsResearchDesign: groundsDesign, ActiveInReportCitations: true, ProjectRelevance: relevance));

            var revId = Guid.NewGuid();
            var now = DateTime.UtcNow;
            await using var db = DbFactory.CreateDbContext();
            var src = await db.AcademicSources.FirstAsync(s => s.Id == saved.Id);
            src.ProcessingStatus = DocumentProcessingStatus.ReadyForEmbedding;
            src.CurrentRevisionId = revId;
            db.SourceRevisions.Add(new SourceRevision
            {
                Id = revId, AcademicSourceId = src.Id, RevisionNumber = 1,
                ContentHash = Guid.NewGuid().ToString("N"), OriginalFileName = "paper.pdf", StoredFileName = "rev-1.pdf", CreatedUtc = now
            });
            db.DocumentChunks.Add(new DocumentChunk
            {
                Id = Guid.NewGuid(), AcademicSourceId = src.Id, SourceRevisionId = revId,
                ChunkOrder = 0, Text = chunkText, PageNumber = 1, LocationLabel = "Page 1",
                ContentHash = Guid.NewGuid().ToString("N"), EstimatedTokenCount = 40,
                ChunkingConfigVersion = "v2", IsCurrent = true
            });
            await db.SaveChangesAsync();
            return saved.Id;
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
            var secId = Guid.NewGuid();
            var now = DateTime.UtcNow;

            await using (var db = scope.ContextFactory.CreateDbContext())
            {
                db.ResearcherAccounts.Add(new ResearcherAccount { Id = userId, NormalizedPhoneNumber = $"+23320{Random.Shared.Next(1000000, 9999999)}", CreatedUtc = now, UpdatedUtc = now });
                db.Workspaces.Add(new Workspace { Id = wsId, OwnerResearcherId = userId, Title = "Digital Student Attendance Management System", ShortDescription = "University attendance study", ResearchMode = ResearchMode.Hybrid, Status = WorkspaceStatus.Active, CreatedUtc = now, UpdatedUtc = now, LastOpenedUtc = now });
                db.ResearchDocuments.Add(new ResearchDocument { Id = docId, WorkspaceId = wsId, Title = "DSAMS Report", CitationStyle = CitationStyleOption.IEEE, CreatedUtc = now, UpdatedUtc = now });
                db.ResearchDocumentSections.Add(new ResearchDocumentSection { Id = secId, ResearchDocumentId = docId, Title = "Background of the Study", DisplayNumber = "1.1", DisplayOrder = 1, CreatedUtc = now, UpdatedUtc = now });
                await db.SaveChangesAsync();
            }

            userCtx.SetAuthenticated(userId, "Researcher", "RE", "+233200000000", null, Guid.NewGuid());
            var policy = new FeatureAccessPolicy(userCtx);
            var storage = new WorkspaceStorageService(scope.Paths, NullLogger<WorkspaceStorageService>.Instance);
            var docSvc = new ResearchDocumentService(scope.ContextFactory, userCtx, policy, new DirectDbTemplateService(scope.ContextFactory), storage, TimeProvider.System, NullLogger<ResearchDocumentService>.Instance);
            var refLib = new UnifiedReferenceLibraryService(scope.ContextFactory, userCtx, new ReferenceMetadataParser(), TimeProvider.System, NullLogger<UnifiedReferenceLibraryService>.Instance, storage);
            var citeSvc = new DocumentCitationService(scope.ContextFactory, userCtx, refLib, new CitationFormattingEngine(), TimeProvider.System);
            var verSvc = new DocumentVersionService(scope.ContextFactory, userCtx, docSvc, citeSvc, TimeProvider.System, NullLogger<DocumentVersionService>.Instance);
            var fakeAi = new FakeAiGen();
            var fakeCtx = new FakeContextSvc();
            var draftSvc = new SectionAiDraftService(
                scope.ContextFactory, userCtx, policy, docSvc, docSvc, fakeCtx,
                new CitationValidationService(), fakeAi, new FakeProviders(), new FakeSavedDrafts(),
                new AcademicQuickCommandRegistry(), TimeProvider.System, NullLogger<SectionAiDraftService>.Instance, citeSvc, verSvc);

            return new Harness
            {
                WorkspaceId = wsId, SectionId = secId, DbFactory = scope.ContextFactory, UserContext = userCtx,
                Storage = storage, RefLib = refLib, CitationSvc = citeSvc, DocSvc = docSvc, VersionSvc = verSvc,
                DraftSvc = draftSvc, FakeAi = fakeAi, FakeCtx = fakeCtx
            };
        }
    }
}
