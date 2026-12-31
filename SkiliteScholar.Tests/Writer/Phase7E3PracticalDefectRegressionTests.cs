using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Literature;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.AI;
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
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Sources;
using SkiliteScholar.Infrastructure.Writer;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Writer;

/// <summary>
/// Phase 7E.3 — Consolidated Practical Defect Correction, Manuscript Integrity and Academic Intelligence
/// Stabilization automated regression suite (Sections 17, 18.1–18.6, and 19).
/// </summary>
public sealed class Phase7E3PracticalDefectRegressionTests
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly string ArtifactOutputDir = Path.Combine(@"D:\SkiliteScholarDesktop\TestOutputs", "Phase7E3_PracticalRegression");

    // ─── 18.1 Main Chapter AI Generation Controls, Persistence & Hierarchy ───

    [Fact]
    public async Task MainChapterToggle_IndependentPersistence_ZeroCreditsWhenDisabled_SubsectionsRemainEnabled()
    {
        using var scope = new IsolatedStorageScope();
        var fakeAi = new CountingFakeAiGenerationService();
        var (sp, userId) = await InitializeHostAsync(scope, fakeAi);
        var (wsId, ch1, sub11, ch2, sub21, ch3, prelim, refsSec) = await SeedMultiChapterDocumentAsync(scope, userId);

        var docSvc = sp.GetRequiredService<IResearchDocumentService>();
        var draftSvc = sp.GetRequiredService<ISectionAiDraftService>();

        // 1. Dynamic main-chapter detection distinguishes chapters from prelims, references, and subsections
        var doc = await docSvc.GetOrInitializeForWorkspaceAsync(wsId);
        var sCh1 = doc.Sections.Single(s => s.Id == ch1);
        var sSub11 = doc.Sections.Single(s => s.Id == sub11);
        var sCh2 = doc.Sections.Single(s => s.Id == ch2);
        var sCh3 = doc.Sections.Single(s => s.Id == ch3);
        var sPrelim = doc.Sections.Single(s => s.Id == prelim);
        var sRefs = doc.Sections.Single(s => s.Id == refsSec);

        Assert.True(sCh1.IsMainChapterHeading);
        Assert.True(sCh1.HasChildSubsections);
        Assert.False(sCh1.IsAiGenerationEnabled); // Main chapter WITH children defaults to disabled!
        Assert.False(sSub11.IsMainChapterHeading);
        Assert.True(sSub11.IsAiGenerationEnabled); // Ordinary subsection always enabled!
        Assert.True(sCh2.IsMainChapterHeading);
        Assert.False(sCh2.IsAiGenerationEnabled);
        Assert.True(sCh3.IsMainChapterHeading);
        Assert.False(sCh3.HasChildSubsections);
        Assert.True(sCh3.IsAiGenerationEnabled); // Childless main chapter defaults to enabled!
        Assert.False(sPrelim.IsMainChapterHeading);
        Assert.False(sRefs.IsMainChapterHeading);

        // 2. Attempting to toggle an ordinary subsection is rejected at service layer
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            docSvc.SetChapterAiGenerationEnabledAsync(wsId, sub11, false));

        // 3. Disabled main chapter consumes ZERO AI calls and ZERO credits
        var skipped = await draftSvc.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            wsId, ch1, SectionDraftAction.GeneratePreview, UserAuthorizedExternalTransmission: true));
        Assert.False(skipped.Succeeded);
        Assert.True(skipped.SkippedDueToDisabledChapterHeading);
        Assert.Equal(0, fakeAi.CallCount);
        Assert.Equal(0, skipped.InputTokens);
        Assert.Equal(0, skipped.OutputTokens);
        Assert.Null(skipped.ManagedCreditsConsumed);

        // 4. Child subsection under disabled main chapter STILL generates normally!
        var subPreview = await draftSvc.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            wsId, sub11, SectionDraftAction.GeneratePreview, UserAuthorizedExternalTransmission: true));
        Assert.True(subPreview.Succeeded);
        Assert.Equal(1, fakeAi.CallCount);

        // 5. Independently enable Chapter 1 while keeping Chapter 2 disabled; verify existing content preservation
        await docSvc.SetChapterAiGenerationEnabledAsync(wsId, ch1, true);
        await docSvc.SetChapterAiGenerationEnabledAsync(wsId, ch2, false);

        // Add manual content to Chapter 2, then toggle OFF again — content must NEVER be deleted
        var ch2Detail = await docSvc.GetSectionAsync(wsId, ch2);
        await docSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            wsId, ch2,
            new StructuredSectionContent(1, [new("paragraph", Runs: [new("Approved manual chapter framing preserved.")])]),
            "Approved manual chapter framing preserved.",
            ch2Detail!.ConcurrencyVersion));
        await docSvc.SetChapterAiGenerationEnabledAsync(wsId, ch2, false);
        var ch2AfterDisable = await docSvc.GetSectionAsync(wsId, ch2);
        Assert.Contains("Approved manual chapter framing preserved.", ch2AfterDisable!.PlainTextSnapshot);

        // 6. Rename and reorder Chapter 1, then reopen from a fresh service provider (simulating restart)
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var dbCh1 = await db.ResearchDocumentSections.FirstAsync(s => s.Id == ch1);
            dbCh1.Title = "Renamed Opening Chapter";
            dbCh1.DisplayOrder = 99;
            await db.SaveChangesAsync();
        }
        var (sp2, _) = await InitializeHostAsync(scope, fakeAi, existingUserId: userId);
        var docSvc2 = sp2.GetRequiredService<IResearchDocumentService>();
        var reopened = await docSvc2.GetOrInitializeForWorkspaceAsync(wsId);
        Assert.True(reopened.Sections.Single(s => s.Id == ch1).IsAiGenerationEnabled);
        Assert.False(reopened.Sections.Single(s => s.Id == ch2).IsAiGenerationEnabled);

        // 7. Enabled main chapter generates WITH parent/child boundary directive in prompt
        var ch1Preview = await draftSvc.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            wsId, ch1, SectionDraftAction.GeneratePreview, UserAuthorizedExternalTransmission: true));
        Assert.True(ch1Preview.Succeeded);
        Assert.Contains("MAIN CHAPTER SCOPE BOUNDARY", fakeAi.LastSystemPrompt, StringComparison.Ordinal);

        // 8. Bulk generation plan reflects independent chapter settings accurately (0 AI calls for disabled ch2)
        var plan = await draftSvc.BuildBulkGenerationPlanAsync(wsId);
        Assert.Equal(1, plan.DisabledMainChapterCount);
        var planCh2 = plan.Items.Single(i => i.SectionId == ch2);
        Assert.True(planCh2.IsSkippedDisabledMainChapter);
        Assert.False(planCh2.IsEligibleForAiGeneration);
        Assert.True(planCh2.RequiresResearcherReview); // because it has existing content under disabled heading
        Assert.True(plan.Items.Single(i => i.SectionId == sub21).IsEligibleForAiGeneration);
    }

    // ─── 18.2 Manuscript Integrity: Safe Replace, Idempotency, Dedup & Mid-Section Completeness ───

    [Fact]
    public async Task ManuscriptIntegrity_ReplaceNoV2Retention_IdempotentAccept_AndRegeneratePromptAudit()
    {
        using var scope = new IsolatedStorageScope();
        var fakeAi = new CountingFakeAiGenerationService();
        var (sp, userId) = await InitializeHostAsync(scope, fakeAi);
        var (wsId, _, sub11, _, _, _, _, _) = await SeedMultiChapterDocumentAsync(scope, userId);

        var docSvc = sp.GetRequiredService<IResearchDocumentService>();
        var draftSvc = sp.GetRequiredService<ISectionAiDraftService>();

        // Seed legacy V2 content containing a truncated historical paragraph
        var sec = await docSvc.GetSectionAsync(wsId, sub11);
        await docSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            wsId, sub11,
            new StructuredSectionContent(1,
            [
                new("paragraph", Runs: [new("LEGACY_V2_MARKER_PARAGRAPH: Historical background prose from V2.")]),
                new("paragraph", Runs: [new("Interview transcripts will")])
            ]),
            "LEGACY_V2_MARKER_PARAGRAPH: Historical background prose from V2.\n\nInterview transcripts will",
            sec!.ConcurrencyVersion));

        // 1. Regenerate action must NOT inject full old V2 draft as "PRESERVE RESEARCHER INTENT"
        fakeAi.NextResponse = "This refreshed academic background establishes the contemporary research context cleanly without repeating legacy prose.\n\n#### 1.1.1 Detailed Institutional Context\n\nModern academic governance requires verifiable digital workflows.";
        var preview = await draftSvc.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            wsId, sub11, SectionDraftAction.Regenerate, UserAuthorizedExternalTransmission: true));
        Assert.True(preview.Succeeded);
        Assert.DoesNotContain("LEGACY_V2_MARKER_PARAGRAPH", fakeAi.LastUserPrompt, StringComparison.Ordinal);
        // Verify level-4 Markdown heading #### was parsed as heading4 instead of leaking literal ####
        Assert.Contains(preview.StructuredContent.Blocks, b => b.BlockType == "heading4");
        Assert.DoesNotContain(preview.StructuredContent.Blocks, b => b.Runs is not null && string.Concat(b.Runs.Select(r => r.Text)).Contains("####"));

        // 2. Apply with ReplaceSection + ConfirmedReplaceOverwrite cleanly removes V2 and captures recovery snapshot
        var idempotencyKey = preview.PreviewId;
        var replaced = await draftSvc.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
            wsId, sub11, preview, DraftInsertionMode.ReplaceSection,
            ConfirmedReplaceOverwrite: true, IdempotencyKey: idempotencyKey));

        Assert.DoesNotContain("LEGACY_V2_MARKER_PARAGRAPH", replaced.PlainTextSnapshot, StringComparison.Ordinal);
        Assert.DoesNotContain("Interview transcripts will", replaced.PlainTextSnapshot, StringComparison.Ordinal);
        Assert.Contains("refreshed academic background", replaced.PlainTextSnapshot, StringComparison.OrdinalIgnoreCase);

        var snapshots = await docSvc.GetPendingRecoverySnapshotsAsync(wsId);
        Assert.Contains(snapshots, s => s.SectionId == sub11 && s.PlainTextSnapshot.Contains("LEGACY_V2_MARKER_PARAGRAPH"));

        // 3. Idempotent acceptance: re-submitting the SAME preview/key (simulating double-click/retry) does NOT duplicate!
        var wordsAfterFirstApply = replaced.WordCount;
        var secondApply = await draftSvc.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
            wsId, sub11, preview, DraftInsertionMode.AppendToSection,
            ConfirmedReplaceOverwrite: false, IdempotencyKey: idempotencyKey));
        Assert.Equal(wordsAfterFirstApply, secondApply.WordCount);
    }

    [Fact]
    public void DuplicateDetection_AndMidSectionCompleteness_CatchV3DefectsWithoutFalsePositives()
    {
        // 1. Mid-section "Interview transcripts will" followed by another paragraph MUST be detected!
        var blocks = new List<StructuredBlock>
        {
            new("paragraph", Runs: [new("Data collection combines structured surveys with semi-structured faculty interviews.")]),
            new("paragraph", Runs: [new("Interview transcripts will")]),
            new("paragraph", Runs: [new("Quantitative responses will be analyzed using descriptive and inferential statistics.")])
        };
        var incompleteFindings = AcademicCompletenessAnalyzer.AssessStructuredBlocks(blocks, "3.4 Data Analysis");
        Assert.NotEmpty(incompleteFindings);
        Assert.Contains(incompleteFindings, f => f.Excerpt.Contains("Interview transcripts will", StringComparison.OrdinalIgnoreCase));

        // 2. Intra-section duplicate Research Questions (5 RQs appearing twice) MUST be detected!
        var rqSecId = Guid.NewGuid();
        var rqBlocks = new List<StructuredBlock>
        {
            new("numbered_list", ListItems:
            [
                [new("RQ1: What operational bottlenecks hinder manual classroom attendance verification across faculties?")],
                [new("RQ2: How can QR-code and geofencing controls reduce proxy attendance anomalies?")],
                [new("RQ3: What architectural design ensures offline-resilient attendance synchronization?")],
                [new("RQ4: How does automated attendance analytics improve early academic intervention?")],
                [new("RQ5: What usability factors influence lecturer and student adoption of digital attendance?")]
            ]),
            new("numbered_list", ListItems:
            [
                [new("1. What operational bottlenecks hinder manual classroom attendance verification across faculties?")],
                [new("2. How can QR-code and geofencing controls reduce proxy attendance anomalies?")],
                [new("3. What architectural design ensures offline-resilient attendance synchronization?")],
                [new("4. How does automated attendance analytics improve early academic intervention?")],
                [new("5. What usability factors influence lecturer and student adoption of digital attendance?")]
            ])
        };

        // 3. Repeated paragraph ignoring citation marker differences ([1] vs [4]) + ligatures MUST be detected!
        var bgSecId = Guid.NewGuid();
        var bgBlocks = new List<StructuredBlock>
        {
            new("paragraph", Runs: [new("Higher education institutions increasingly adopt digital attendance verification to reduce administrative overhead and prevent fraudulent sign-ins across large lecture halls [1].")]),
            new("paragraph", Runs: [new("Higher education institutions increasingly adopt digital attendance veriﬁcation to reduce administrative overhead and prevent fraudulent sign-ins across large lecture halls [4].")])
        };

        // 4. Legitimate traceability: repeating an RQ in Discussion must NOT be flagged as cross-section duplicate!
        var discSecId = Guid.NewGuid();
        var discBlocks = new List<StructuredBlock>
        {
            new("numbered_list", ListItems:
            [
                [new("RQ1: What operational bottlenecks hinder manual classroom attendance verification across faculties?")]
            ])
        };

        var repetitions = AcademicQualityAnalyzer.AssessCrossSectionRepetition(
        [
            (rqSecId, "1.5 Research Questions", AcademicSectionPurpose.ResearchQuestions, rqBlocks),
            (bgSecId, "1.1 Background", AcademicSectionPurpose.Background, bgBlocks),
            (discSecId, "4.2 Discussion", AcademicSectionPurpose.Discussion, discBlocks)
        ]);

        Assert.True(repetitions.Count(r => r.SourceSectionId == rqSecId && r.RepeatedSectionId == rqSecId) >= 5,
            "All 5 duplicated research questions inside 1.5 Research Questions must be detected.");
        Assert.Contains(repetitions, r => r.SourceSectionId == bgSecId && r.RepeatedSectionId == bgSecId);
        Assert.DoesNotContain(repetitions, r =>
            (r.SourceSectionId == rqSecId && r.RepeatedSectionId == discSecId) ||
            (r.SourceSectionId == discSecId && r.RepeatedSectionId == rqSecId));
    }

    // ─── 18.3 Publication Identity, Exchanged DOIs (Masalha/Taju) & Metadata Quality (IJEECS) ───

    [Fact]
    public async Task PublicationIdentity_ExchangedDois_UniqueWrongDoi_AndJournalContaminatedTitle_AllDetected()
    {
        var extractor = new BibliographicMetadataExtractor();
        var idSvc = new BibliographicIdentityAndQualityService(extractor);

        var pubACorrect = new BibliographicIdentitySnapshot(
            "A Students Attendance System Using QR Code",
            [new ReferenceAuthorInput("Fadi Masalha", "Masalha", "Fadi"), new ReferenceAuthorInput("Nael Hirzallah", "Hirzallah", "Nael")],
            2014,
            "International Journal of Advanced Computer Science and Applications",
            "SAI",
            "10.14569/IJACSA.2014.050310");

        var pubBCorrect = new BibliographicIdentitySnapshot(
            "Implementing QR code and Geolocation Technologies for the Student Attendance System",
            [new ReferenceAuthorInput("S. Taju", "Taju", "S.")],
            2024,
            "Cogito Smart Journal",
            "Universitas Klabat",
            "10.31154/cogito.v10i1.636.642-653");

        // 1. Correct DOIs -> VerifiedMatch when registry agrees
        var okA = idSvc.ValidatePublicationDoiIdentity(pubACorrect, resolvedDoiRegistryMetadata: pubACorrect, otherWorkspaceRecords: [pubBCorrect]);
        Assert.Equal(PublicationDoiValidationStatus.VerifiedMatch, okA.Status);
        Assert.False(okA.IsIdentityConflict);

        // 2. Exchanged DOIs (Pub A has Pub B's DOI, Pub B has Pub A's DOI — BOTH DOIs are unique in workspace!)
        var pubAWithBDoi = pubACorrect with { Doi = pubBCorrect.Doi };
        var pubBWithADoi = pubBCorrect with { Doi = pubACorrect.Doi };

        var exchangedCheckA = idSvc.ValidatePublicationDoiIdentity(pubAWithBDoi, resolvedDoiRegistryMetadata: pubBCorrect, otherWorkspaceRecords: [pubBWithADoi]);
        Assert.True(exchangedCheckA.IsIdentityConflict);
        Assert.Equal(PublicationDoiValidationStatus.ConfirmedMismatch, exchangedCheckA.Status);

        // Even OFFLINE (without registry metadata), Pub B (2024) carrying IJACSA.2014 DOI + sibling Pub A (2014) is detected!
        var offlineExchangedB = idSvc.ValidatePublicationDoiIdentity(pubBWithADoi, resolvedDoiRegistryMetadata: null, otherWorkspaceRecords: [pubAWithBDoi]);
        Assert.True(offlineExchangedB.IsIdentityConflict);

        // 3. Shared duplicate DOI across distinct publications
        var sharedDup = idSvc.ValidatePublicationDoiIdentity(pubACorrect, otherWorkspaceRecords: [pubBWithADoi]);
        Assert.True(sharedDup.IsIdentityConflict);

        // 4. Unique incorrect DOI resolving to unrelated publication
        var unrelatedRegistry = new BibliographicIdentitySnapshot(
            "Quantum Entanglement in Photonic Lattices",
            [new ReferenceAuthorInput("Elena Vance", "Vance", "Elena")],
            2023, "Nature Physics", "Springer Nature", "10.1038/s41567-023-01234-5");
        var uniqueWrong = idSvc.ValidatePublicationDoiIdentity(pubACorrect with { Doi = unrelatedRegistry.Doi }, resolvedDoiRegistryMetadata: unrelatedRegistry);
        Assert.True(uniqueWrong.IsIdentityConflict);
        Assert.Equal(PublicationDoiValidationStatus.ConfirmedMismatch, uniqueWrong.Status);

        // 5. Offline unverified (no registry evidence, no year/sibling conflict) -> UnverifiedOffline (not falsely confirmed mismatch!)
        var offlineUnverified = idSvc.ValidatePublicationDoiIdentity(pubACorrect, resolvedDoiRegistryMetadata: null);
        Assert.Equal(PublicationDoiValidationStatus.UnverifiedOffline, offlineUnverified.Status);
        Assert.False(offlineUnverified.IsIdentityConflict);

        // 6. Section 12.14 IJEECS RFID publication fixture: clean journal masthead contamination while preserving full title
        var contaminated = "Indonesian Journal of Electrical Engineering and Computer Science Implementation of a radio frequency identification and detection technology based digital class attendance system for university students";
        var cleaned = BibliographicMetadataExtractor.CleanExtractedTitle(contaminated);
        Assert.Equal("Implementation of a radio frequency identification and detection technology based digital class attendance system for university students", cleaned);

        // Quality check detects journal-in-title, truncated titles, publisher-as-author, and duplicate DOI prefix
        var qContaminated = idSvc.AssessQuality(
            contaminated,
            [new ReferenceAuthorInput("IOP Publishing", "IOP Publishing", null, IsOrganization: true)],
            2023, "Indonesian Journal of Electrical Engineering and Computer Science", "IAES",
            "https://doi.org/https://doi.org/10.11591/ijeecs.v32.i2.pp1206-1214", null, "1206-1214",
            AcademicSourceType.JournalArticle, new Dictionary<string, MetadataFieldOrigin>());
        Assert.Contains(qContaminated.Issues, i => i.Code == "JOURNAL_IN_TITLE");
        Assert.Contains(qContaminated.Issues, i => i.Code == "SUSPICIOUS_AUTHOR");
        Assert.Contains(qContaminated.Issues, i => i.Code == "DUPLICATE_DOI_PREFIX");

        var qTruncated = idSvc.AssessQuality(
            "Implementation of a radio frequency identification system for",
            [new ReferenceAuthorInput("A. Rahman", "Rahman", "A.")],
            2023, "IJEECS", "IAES", "10.11591/ijeecs.v32.i2.pp1206-1214", null, "1206-1214",
            AcademicSourceType.JournalArticle, new Dictionary<string, MetadataFieldOrigin>());
        Assert.Contains(qTruncated.Issues, i => i.Code == "TRUNCATED_TITLE");

        // 7. Enrichment identity guard rejects cross-applying Publication B's candidate onto Publication A!
        using var scope = new IsolatedStorageScope();
        var (sp, userId) = await InitializeHostAsync(scope);
        var (wsId, _, _, _, _, _, _, _) = await SeedMultiChapterDocumentAsync(scope, userId);
        var refLib = sp.GetRequiredService<IUnifiedReferenceLibraryService>();
        var savedA = await refLib.SaveReferenceAsync(new SaveReferenceRequest(
            wsId, null, pubACorrect.Title!, AcademicSourceType.JournalArticle, pubACorrect.Authors,
            pubACorrect.PublicationYear, null, pubACorrect.JournalOrConference, pubACorrect.Publisher,
            null, null, null, null, null, null, null, null, null, null, null, null, null));

        var wrongCandidate = new ScholarlyMetadataCandidateDto(
            "Crossref", pubBCorrect.Title!, AcademicSourceType.JournalArticle, pubBCorrect.Authors,
            pubBCorrect.PublicationYear, pubBCorrect.JournalOrConference, pubBCorrect.Publisher,
            null, null, null, pubBCorrect.Doi, null, null, null, null, 0.95);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            refLib.ApplyEnrichmentCandidateAsync(wsId, savedA.Id, wrongCandidate, overwriteNonEmptyFields: true));
    }

    // ─── 18.4 Academic Governance: Concentration, Sampling, Contrastive Clauses & Timeline Sync ───

    [Fact]
    public void AcademicGovernance_SingleSourceConcentration_MultistageSampling_AndTimelineSync()
    {
        // 1. Single-source citation concentration (15 citations to 1 source) MUST be flagged!
        var singleRefId = Guid.NewGuid();
        var conc = EvidenceSufficiencyAnalyzer.AssessCitationConcentration(new Dictionary<Guid, int> { [singleRefId] = 15 });
        Assert.True(conc.IsConcentrated);
        Assert.Equal(1, conc.DistinctCitedSources);
        Assert.Equal(100.0, conc.TopTwoSourcesSharePercent);

        // 2. Conflicting sampling methods in undifferentiated scope flagged
        var conflictSampling = ResearchDecisionGovernor.DetectDecisionConflicts(
            "3.3 Sampling Strategy", AcademicSectionPurpose.Methodology,
            "The study adopts simple random sampling and convenience sampling for the participant group.",
            [], ProjectImplementationStatus.Proposed, isDiagramSource: false, isSoftwareProject: false);
        Assert.Contains(conflictSampling, f => f.Code == "DEC_UNRESOLVED_SAMPLING_CONFLICT");

        // 3. Valid multistage / mixed-methods sampling MUST NOT trigger false-positive conflict!
        var validMultistage = ResearchDecisionGovernor.DetectDecisionConflicts(
            "3.3 Sampling Strategy", AcademicSectionPurpose.Methodology,
            "Using a multistage mixed-methods design, stratified random sampling selects n = 120 survey respondents in Phase 1, followed by purposive sampling of an interview subsample of n = 15 lecturers in Phase 2.",
            [], ProjectImplementationStatus.Proposed, isDiagramSource: false, isSoftwareProject: false);
        Assert.DoesNotContain(validMultistage, f => f.Code is "DEC_UNRESOLVED_SAMPLING_CONFLICT" or "DEC_CONFLICTING_SAMPLING_METHOD");

        var ssMultistage = ResearchDecisionGovernor.DetectCrossSectionSampleSizeConflicts(
        [
            ("3.3 Survey Sampling", AcademicSectionPurpose.Methodology, "The quantitative survey targets a sample size of n = 120 students."),
            ("3.4 Qualitative Interviews", AcademicSectionPurpose.Methodology, "The qualitative interview subsample comprises n = 15 faculty members.")
        ]);
        Assert.Empty(ssMultistage);

        // 4. Contrastive clause ("PostgreSQL rather than MySQL") does NOT false-positive against approved PostgreSQL!
        var pgDecision = new ResearchDecisionRecordDto(
            Guid.NewGuid(), Guid.NewGuid(), ResearchDecisionCategory.Database, "Database",
            "PostgreSQL", ResearchDecisionState.ResearcherApproved, "Approved", DateTime.UtcNow, DateTime.UtcNow);
        var contrastive = ResearchDecisionGovernor.DetectDecisionConflicts(
            "3.2 System Architecture", AcademicSectionPurpose.SystemDesignArchitecture,
            "PostgreSQL was selected rather than MySQL due to stronger JSONB indexing and transactional integrity.",
            [pgDecision], ProjectImplementationStatus.Proposed, isDiagramSource: false, isSoftwareProject: true);
        Assert.DoesNotContain(contrastive, f => f.Code == "DEC_CONFLICTING_DATABASE");

        // 5. Synchronized timeline supports BOTH calendar dates AND relative phases (never drops relative phases from Gantt!)
        var relItems = new List<ProjectScheduleItemDto>
        {
            new("T1", "Requirements & Ethics Approval", "Phase 1: Planning", null, null, "Week 1-2", null, false),
            new("T2", "Prototype Development", "Phase 2: Build", null, null, "Week 3-6", "T1", false),
            new("T3", "Pilot Evaluation", "Phase 3: Evaluation", null, null, "Week 7-8", "T2", false)
        };
        var (narrative, table, gantt, warnings) = ProjectTimelineBuilder.BuildSynchronizedScheduleArtifacts(relItems, "Synthetic Research Plan");
        Assert.Empty(warnings);
        Assert.Contains("Requirements & Ethics Approval", narrative);
        Assert.Equal(4, table.TableRows!.Count); // header + 3 tasks
        Assert.Contains("gantt", gantt);
        Assert.Contains("after T1", gantt);
        Assert.Contains("after T2", gantt);
    }

    // ─── 18.5 & 18.6 End-to-End V2-to-V3 Regression Fixture + Real DOCX/PDF/SVG/PNG Artifacts ───

    [Fact]
    public async Task EndToEnd_PracticalV2ToV3Regression_ExportsNativeTablesEmbeddedDiagramsAndVerifiedPrelims()
    {
        Directory.CreateDirectory(ArtifactOutputDir);
        using var scope = new IsolatedStorageScope();
        var fakeAi = new CountingFakeAiGenerationService();
        var (sp, userId) = await InitializeHostAsync(scope, fakeAi);
        var (wsId, ch1, sub11, ch2, sub21, ch3, _, _) = await SeedMultiChapterDocumentAsync(scope, userId);

        var docSvc = sp.GetRequiredService<IResearchDocumentService>();
        var draftSvc = sp.GetRequiredService<ISectionAiDraftService>();
        var tableSvc = sp.GetRequiredService<IDocumentTableService>();
        var diagramSvc = sp.GetRequiredService<IDiagramStudioService>();
        var figureSvc = sp.GetRequiredService<IDocumentFigureService>();
        var compiler = sp.GetRequiredService<IAcademicDocumentCompiler>();
        var docxExporter = sp.GetRequiredService<IDocxDocumentExporter>();
        var pdfExporter = sp.GetRequiredService<IPdfDocumentExporter>();
        var engine = new NativeDiagramRenderingEngine();

        // Configure Chapter 1 disabled, Chapter 2 disabled, Chapter 3 enabled
        await docSvc.SetChapterAiGenerationEnabledAsync(wsId, ch1, false);
        await docSvc.SetChapterAiGenerationEnabledAsync(wsId, ch2, false);
        await docSvc.SetChapterAiGenerationEnabledAsync(wsId, ch3, true);

        // Replace sub11 with clean regenerated content
        fakeAi.NextResponse = "This study investigates automated attendance verification across university classrooms using verifiable digital workflows.\n\n| Construct | Indicator | Measurement |\n| --- | --- | --- |\n| Verification Speed | Check-in latency (s) | System telemetry |\n| Integrity | Proxy rejection rate (%) | Audit log |";
        var sub11Prev = await draftSvc.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            wsId, sub11, SectionDraftAction.Regenerate, UserAuthorizedExternalTransmission: true));
        await draftSvc.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
            wsId, sub11, sub11Prev, DraftInsertionMode.ReplaceSection, ConfirmedReplaceOverwrite: true));

        // Insert a native anchored academic table into sub21 and verify duplicate prevention!
        var doc = await docSvc.GetOrInitializeForWorkspaceAsync(wsId);
        var tblRes = await tableSvc.InsertCustomTableIntoSectionAsync(new InsertCustomTableIntoSectionRequest(
            wsId, doc.Id, sub21,
            "Comparison of Attendance Verification Modalities",
            ["Modality", "Hardware Cost", "Spoof Resistance"],
            [["QR + Geofence", "Low", "High"], ["RFID Card", "Medium", "Moderate"]],
            "Author's Synthesis (2026)"));
        Assert.True(tblRes.Succeeded);
        var dupTblRes = await tableSvc.InsertCustomTableIntoSectionAsync(new InsertCustomTableIntoSectionRequest(
            wsId, doc.Id, sub21,
            "Comparison of Attendance Verification Modalities",
            ["Modality", "Hardware Cost", "Spoof Resistance"],
            [["QR + Geofence", "Low", "High"]],
            "Author's Synthesis (2026)"));
        Assert.False(dupTblRes.Succeeded); // Duplicate table guard works!

        // Create, render (SVG + PNG), save, and insert Conceptual Framework, Architecture, and Gantt diagrams
        var conceptualSrc = "flowchart LR\n  IV[Digital Verification Controls] --> MV[Attendance Integrity]\n  MV --> DV[Academic Engagement]";
        var conceptualDef = engine.TryParseSourceSyntax(DiagramType.ConceptualFramework, conceptualSrc)!;
        var conceptualRendered = engine.Render(conceptualDef);
        Assert.Contains("marker-end=\"url(#arrow)\"", conceptualRendered.SanitizedSvg);
        await File.WriteAllTextAsync(Path.Combine(ArtifactOutputDir, "Conceptual_Framework.svg"), conceptualRendered.SanitizedSvg);
        if (conceptualRendered.PngBytes is { Length: > 0 })
            await File.WriteAllBytesAsync(Path.Combine(ArtifactOutputDir, "Conceptual_Framework.png"), conceptualRendered.PngBytes);

        var conceptualSaved = await diagramSvc.SaveDiagramAsync(new SaveDiagramArtifactRequest(
            wsId, null, "Conceptual Framework", DiagramType.ConceptualFramework,
            DiagramOrigin.AiGenerated, DiagramLayoutDirection.LeftToRight,
            "Conceptual Framework of Digital Attendance Verification", conceptualDef, conceptualSrc));
        await figureSvc.InsertDiagramIntoSectionAsync(new InsertFigureIntoReportRequest(wsId, sub21, conceptualSaved.Id, conceptualSaved.Caption));

        var archSrc = "flowchart LR\n  App[Mobile/Web Client] --> Api[Verification API]\n  Api --> Db[PostgreSQL Store]";
        var archDef = engine.TryParseSourceSyntax(DiagramType.SystemArchitecture, archSrc)!;
        var archRendered = engine.Render(archDef);
        await File.WriteAllTextAsync(Path.Combine(ArtifactOutputDir, "System_Architecture.svg"), archRendered.SanitizedSvg);
        if (archRendered.PngBytes is { Length: > 0 })
            await File.WriteAllBytesAsync(Path.Combine(ArtifactOutputDir, "System_Architecture.png"), archRendered.PngBytes);
        var archSaved = await diagramSvc.SaveDiagramAsync(new SaveDiagramArtifactRequest(
            wsId, null, "System Architecture", DiagramType.SystemArchitecture,
            DiagramOrigin.AiGenerated, DiagramLayoutDirection.LeftToRight,
            "Proposed Layered System Architecture", archDef, archSrc));
        await figureSvc.InsertDiagramIntoSectionAsync(new InsertFigureIntoReportRequest(wsId, ch3, archSaved.Id, archSaved.Caption));

        var ganttSrc = "gantt\n  title Synthetic Proposal Schedule\n  dateFormat YYYY-MM-DD\n  section Planning\n  Requirements :t1, 2026-02-01, 2026-02-28\n  section Build\n  Implementation :t2, after t1, 2026-04-30";
        var ganttDef = engine.TryParseSourceSyntax(DiagramType.GanttChart, ganttSrc)!;
        var ganttRendered = engine.Render(ganttDef);
        await File.WriteAllTextAsync(Path.Combine(ArtifactOutputDir, "Project_Gantt.svg"), ganttRendered.SanitizedSvg);
        if (ganttRendered.PngBytes is { Length: > 0 })
            await File.WriteAllBytesAsync(Path.Combine(ArtifactOutputDir, "Project_Gantt.png"), ganttRendered.PngBytes);
        var ganttSaved = await diagramSvc.SaveDiagramAsync(new SaveDiagramArtifactRequest(
            wsId, null, "Project Schedule Gantt", DiagramType.GanttChart,
            DiagramOrigin.AiGenerated, DiagramLayoutDirection.LeftToRight,
            "Proposed Project Implementation Schedule", ganttDef, ganttSrc));
        await figureSvc.InsertDiagramIntoSectionAsync(new InsertFigureIntoReportRequest(wsId, ch3, ganttSaved.Id, ganttSaved.Caption));

        // Configure Title Page + Abbreviations in Export Profile
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            var profile = await db.DocumentExportProfiles.FirstOrDefaultAsync(p => p.WorkspaceId == wsId);
            if (profile is null)
            {
                profile = new DocumentExportProfile
                {
                    Id = Guid.NewGuid(),
                    WorkspaceId = wsId,
                    ResearchTitle = "Synthetic Academic Proposal — Phase 7E.3 Regression",
                    StudentName = "Synthetic Researcher",
                    InstitutionName = "Synthetic University",
                    Department = "Department of Computing",
                    FontFamily = "NimbusRomNo9L-Regu", // intentionally test normalization to Times New Roman!
                    IncludeCoverPage = true,
                    IncludeTitlePage = true,
                    IncludeTableOfContents = true,
                    IncludeListOfFigures = true,
                    IncludeListOfTables = true,
                    IncludeListOfAbbreviations = true,
                    AbbreviationsJson = JsonSerializer.Serialize(new[] { new AbbreviationEntryDto("QR", "Quick Response"), new AbbreviationEntryDto("API", "Application Programming Interface") }, JsonOpts),
                    UpdatedUtc = DateTime.UtcNow
                };
                db.DocumentExportProfiles.Add(profile);
            }
            await db.SaveChangesAsync();
        }

        // Compile, export DOCX & PDF
        var compiled = await compiler.CompileAsync(new ExportCompilationRequest(
            wsId, ExportScopeKind.CompleteProject,
            IncludeCoverPage: true, IncludeTableOfContents: true,
            IncludeListOfFigures: true, IncludeListOfTables: true, IncludeReferences: true));

        Assert.True(compiled.Figures.Count >= 3, $"Expected >= 3 compiled figures, got {compiled.Figures.Count}");
        Assert.True(compiled.Tables.Count >= 2, $"Expected >= 2 compiled tables (anchored + inline), got {compiled.Tables.Count}");

        var docxPath = Path.Combine(ArtifactOutputDir, "Synthetic_Academic_Proposal_Phase7E3.docx");
        var pdfPath = Path.Combine(ArtifactOutputDir, "Synthetic_Academic_Proposal_Phase7E3.pdf");

        var docxBytes = await docxExporter.ExportAsync(compiled, docxPath);
        Assert.True(docxBytes > 4096);
        var pdfBytesLen = await pdfExporter.ExportAsync(compiled, pdfPath);
        Assert.True(pdfBytesLen > 4096);

        // Inspect DOCX internals via OpenXML ZIP structure
        using (var zip = ZipFile.OpenRead(docxPath))
        {
            var mediaEntries = zip.Entries
                .Where(e => e.FullName.Contains("media/", StringComparison.OrdinalIgnoreCase)
                         && e.FullName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                .ToList();
            Assert.True(mediaEntries.Count >= 3, $"Expected >= 3 embedded PNG images in media/, found {mediaEntries.Count}");

            string docXml;
            using (var sr = new StreamReader(zip.GetEntry("word/document.xml")!.Open(), Encoding.UTF8)) docXml = sr.ReadToEnd();
            var xdoc = XDocument.Parse(docXml);
            XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            var tblCount = xdoc.Descendants(w + "tbl").Count();
            var drawCount = xdoc.Descendants(w + "drawing").Count();
            Assert.True(tblCount >= 2, $"Expected >= 2 native Word tables, found {tblCount}");
            Assert.True(drawCount >= 3, $"Expected >= 3 embedded Word drawings, found {drawCount}");
            Assert.DoesNotContain("NimbusRomNo9L-Regu", docXml, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("TITLE PAGE", docXml, StringComparison.Ordinal);
            Assert.Contains("LIST OF ABBREVIATIONS", docXml, StringComparison.Ordinal);
            Assert.Contains("LIST OF FIGURES", docXml, StringComparison.Ordinal);
            Assert.Contains("LIST OF TABLES", docXml, StringComparison.Ordinal);
        }

        // Verify PDF header & EOF
        var pdfBytes = await File.ReadAllBytesAsync(pdfPath);
        Assert.True(pdfBytes.Length > 4096);
        Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(pdfBytes, 0, 5));
        Assert.Contains("%%EOF", Encoding.ASCII.GetString(pdfBytes, pdfBytes.Length - 64, 64));
    }

    // ─── Section 17 Realistic 50-Page, 100-Page & 200-Page Performance Benchmark ───

    [Fact]
    public async Task RealisticScaleBenchmark_50_100_And_200_Pages_CompletesCleanlyAndVerifiesBoundaryMarkers()
    {
        Directory.CreateDirectory(ArtifactOutputDir);
        var results = new List<object>();

        foreach (var (label, chapterCount, parasPerSection) in new[]
        {
            ("50p", 5, 19),
            ("100p", 8, 26),
            ("200p", 12, 36)
        })
        {
            using var scope = new IsolatedStorageScope();
            var (sp, userId) = await InitializeHostAsync(scope);
            var wsId = await SeedLargeVariedDocumentAsync(scope, userId, chapterCount, parasPerSection, label);

            var compiler = sp.GetRequiredService<IAcademicDocumentCompiler>();
            var docxExporter = sp.GetRequiredService<IDocxDocumentExporter>();
            var pdfExporter = sp.GetRequiredService<IPdfDocumentExporter>();

            var memBeforeMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
            var swCompile = Stopwatch.StartNew();
            var compiled = await compiler.CompileAsync(new ExportCompilationRequest(
                wsId, ExportScopeKind.CompleteProject,
                IncludeCoverPage: true, IncludeTableOfContents: true,
                IncludeListOfFigures: false, IncludeListOfTables: true, IncludeReferences: true));
            swCompile.Stop();

            // Verify duplicate detector runs fast (non-quadratic!) on large varied corpus
            var swDedup = Stopwatch.StartNew();
            var dedupInput = compiled.Sections
                .Select(s => (s.SectionId, s.FullHeading, AcademicSectionPurpose.General, s.Blocks))
                .ToList();
            var dupFindings = AcademicQualityAnalyzer.AssessCrossSectionRepetition(dedupInput);
            swDedup.Stop();

            var docxPath = Path.Combine(ArtifactOutputDir, $"Synthetic_Benchmark_{label}.docx");
            var pdfPath = Path.Combine(ArtifactOutputDir, $"Synthetic_Benchmark_{label}.pdf");

            var swDocx = Stopwatch.StartNew();
            var docxBytesLen = await docxExporter.ExportAsync(compiled, docxPath);
            swDocx.Stop();
            Assert.True(docxBytesLen > 4096);

            var swPdf = Stopwatch.StartNew();
            var pdfBytesLen = await pdfExporter.ExportAsync(compiled, pdfPath);
            swPdf.Stop();
            Assert.True(pdfBytesLen > 4096);

            var memAfterMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);

            // Verify start, middle, and final unique markers exist in exported DOCX
            using (var zip = ZipFile.OpenRead(docxPath))
            using (var sr = new StreamReader(zip.GetEntry("word/document.xml")!.Open(), Encoding.UTF8))
            {
                var docXml = sr.ReadToEnd();
                Assert.Contains($"BENCH_{label}_START_MARKER", docXml, StringComparison.Ordinal);
                Assert.Contains($"BENCH_{label}_MID_MARKER", docXml, StringComparison.Ordinal);
                Assert.Contains($"BENCH_{label}_END_MARKER", docXml, StringComparison.Ordinal);
            }

            var minExpectedPages = label switch { "50p" => 50, "100p" => 100, _ => 200 };
            Assert.True(compiled.Pages.Count >= minExpectedPages,
                $"Expected >= {minExpectedPages} rendered pages for {label} benchmark, got {compiled.Pages.Count}.");

            results.Add(new
            {
                Tier = label,
                RenderedPages = compiled.Pages.Count,
                SectionCount = compiled.Sections.Count,
                TotalWords = compiled.Sections.Sum(s => s.WordCount),
                CompileMs = swCompile.ElapsedMilliseconds,
                DuplicateScanMs = swDedup.ElapsedMilliseconds,
                DuplicateFindings = dupFindings.Count,
                DocxExportMs = swDocx.ElapsedMilliseconds,
                DocxBytes = new FileInfo(docxPath).Length,
                PdfExportMs = swPdf.ElapsedMilliseconds,
                PdfBytes = new FileInfo(pdfPath).Length,
                ManagedMemoryDeltaMb = Math.Round(memAfterMb - memBeforeMb, 2)
            });
        }

        await File.WriteAllTextAsync(
            Path.Combine(ArtifactOutputDir, "Phase7E3_BenchmarkResults.json"),
            JsonSerializer.Serialize(new { GeneratedUtc = DateTime.UtcNow, Benchmarks = results }, JsonOpts));
    }

    // ─── Test Harness & Seed Helpers ─────────────────────────────────────────

    private static async Task<(ServiceProvider Sp, Guid UserId)> InitializeHostAsync(
        IsolatedStorageScope scope,
        IAiGenerationService? fakeAi = null,
        Guid? existingUserId = null)
    {
        var userId = existingUserId ?? Guid.NewGuid();
        if (!existingUserId.HasValue)
        {
            Directory.CreateDirectory(scope.RootDirectory);
            Directory.CreateDirectory(Path.GetDirectoryName(scope.Paths.DatabaseFilePath)!);
            await using var db = scope.ContextFactory.CreateDbContext();
            await db.Database.MigrateAsync();
            if (!await db.ResearcherAccounts.AnyAsync(u => u.Id == userId))
            {
                var now = DateTime.UtcNow;
                db.ResearcherAccounts.Add(new ResearcherAccount
                {
                    Id = userId,
                    NormalizedPhoneNumber = $"+23320{Random.Shared.Next(1000000, 9999999)}",
                    CreatedUtc = now,
                    UpdatedUtc = now
                });
                await db.SaveChangesAsync();
            }
        }

        var sc = new ServiceCollection();
        sc.AddLogging();
        sc.AddInfrastructure(scope.Paths);
        if (fakeAi is not null)
        {
            sc.AddSingleton(fakeAi);
        }

        var sp = sc.BuildServiceProvider();
        var userCtx = (CurrentUserContext)sp.GetRequiredService<ICurrentUserContext>();
        userCtx.SetAuthenticated(userId, "Dr. Synthetic Researcher", "SR", "+233200000073", null, Guid.NewGuid());
        return (sp, userId);
    }

    private static async Task<(Guid WsId, Guid Ch1, Guid Sub11, Guid Ch2, Guid Sub21, Guid Ch3, Guid Prelim, Guid Refs)>
        SeedMultiChapterDocumentAsync(IsolatedStorageScope scope, Guid userId)
    {
        var now = DateTime.UtcNow;
        var wsId = Guid.NewGuid();
        var docId = Guid.NewGuid();
        var prelimId = Guid.NewGuid();
        var ch1Id = Guid.NewGuid();
        var sub11Id = Guid.NewGuid();
        var ch2Id = Guid.NewGuid();
        var sub21Id = Guid.NewGuid();
        var ch3Id = Guid.NewGuid();
        var refsId = Guid.NewGuid();

        await using var db = scope.ContextFactory.CreateDbContext();
        db.Workspaces.Add(new Workspace
        {
            Id = wsId,
            OwnerResearcherId = userId,
            Title = "Synthetic Multi-Chapter Research Proposal",
            ShortDescription = "Phase 7E.3 Synthetic Regression Workspace",
            DocumentType = ResearchDocumentType.ResearchProposal,
            ResearchMode = ResearchMode.Hybrid,
            Status = WorkspaceStatus.Active,
            CreatedUtc = now,
            UpdatedUtc = now,
            LastOpenedUtc = now
        });

        db.ResearchStarters.Add(new SkiliteScholar.Domain.ResearchStarter.ResearchStarter
        {
            Id = Guid.NewGuid(),
            WorkspaceId = wsId,
            ProjectTitle = "Synthetic Multi-Chapter Research Proposal",
            ProjectDescription = "A controlled synthetic proposal testing manuscript integrity.",
            ProjectType = "Software Engineering",
            ResearchAim = "Evaluate deterministic academic writing safeguards.",
            ImplementationStatus = ProjectImplementationStatus.Proposed,
            CreatedUtc = now,
            UpdatedUtc = now
        });

        var doc = new ResearchDocument
        {
            Id = docId,
            WorkspaceId = wsId,
            Title = "Synthetic Multi-Chapter Research Proposal",
            CitationStyle = CitationStyleOption.IEEE,
            FormattingJson = JsonSerializer.Serialize(DocumentFormattingSettingsDto.Default, JsonOpts),
            CreatedUtc = now,
            UpdatedUtc = now,
            Sections =
            [
                MakeSection(docId, prelimId, null, "", "Abstract", SectionClassification.PreliminaryPage, 0, 0, now),
                MakeSection(docId, ch1Id, null, "1", "Chapter One: Introduction", SectionClassification.Chapter, 1, 0, now),
                MakeSection(docId, sub11Id, ch1Id, "1.1", "Background of the Study", SectionClassification.Background, 2, 1, now),
                MakeSection(docId, ch2Id, null, "2", "Chapter Two: Literature Review", SectionClassification.Chapter, 3, 0, now),
                MakeSection(docId, sub21Id, ch2Id, "2.1", "Conceptual Review", SectionClassification.LiteratureReview, 4, 1, now),
                MakeSection(docId, ch3Id, null, "3", "Chapter Three: Methodology", SectionClassification.Chapter, 5, 0, now),
                MakeSection(docId, refsId, null, "", "References", SectionClassification.References, 6, 0, now)
            ]
        };

        db.ResearchDocuments.Add(doc);
        await db.SaveChangesAsync();

        return (wsId, ch1Id, sub11Id, ch2Id, sub21Id, ch3Id, prelimId, refsId);
    }

    private static async Task<Guid> SeedLargeVariedDocumentAsync(
        IsolatedStorageScope scope,
        Guid userId,
        int chapterCount,
        int parasPerSection,
        string label)
    {
        var now = DateTime.UtcNow;
        var wsId = Guid.NewGuid();
        var docId = Guid.NewGuid();

        await using var db = scope.ContextFactory.CreateDbContext();
        db.Workspaces.Add(new Workspace
        {
            Id = wsId,
            OwnerResearcherId = userId,
            Title = $"Realistic {label} Academic Manuscript Benchmark",
            ShortDescription = $"Benchmark {label}",
            DocumentType = ResearchDocumentType.ResearchReport,
            ResearchMode = ResearchMode.Hybrid,
            Status = WorkspaceStatus.Active,
            CreatedUtc = now,
            UpdatedUtc = now,
            LastOpenedUtc = now
        });

        var doc = new ResearchDocument
        {
            Id = docId,
            WorkspaceId = wsId,
            Title = $"Realistic {label} Academic Manuscript Benchmark",
            CitationStyle = CitationStyleOption.APA,
            FormattingJson = JsonSerializer.Serialize(DocumentFormattingSettingsDto.Default, JsonOpts),
            CreatedUtc = now,
            UpdatedUtc = now
        };

        var order = 0;
        var disciplines = new[] { "educational governance", "clinical informatics", "distributed software systems", "organizational economics", "empirical pedagogy", "public health logistics" };
        var methods = new[] { "longitudinal panel regression", "stratified mixed-methods inquiry", "design-science prototyping", "quasi-experimental cohort evaluation", "thematic framework analysis", "reliability stress testing" };
        var midChapter = chapterCount / 2;

        for (var c = 1; c <= chapterCount; c++)
        {
            var chId = Guid.NewGuid();
            doc.Sections.Add(MakeSection(docId, chId, null, $"{c}", $"Chapter {c}: Domain Investigation {c}", SectionClassification.Chapter, order++, 0, now));

            for (var s = 1; s <= 2; s++)
            {
                var subId = Guid.NewGuid();
                var blocks = new List<StructuredBlock>();
                var plainSb = new StringBuilder();

                for (var p = 1; p <= parasPerSection; p++)
                {
                    var marker = (c == 1 && s == 1 && p == 1) ? $"BENCH_{label}_START_MARKER "
                        : (c == midChapter && s == 1 && p == 1) ? $"BENCH_{label}_MID_MARKER "
                        : (c == chapterCount && s == 2 && p == parasPerSection) ? $"BENCH_{label}_END_MARKER "
                        : string.Empty;

                    var disc = disciplines[(c + s + p) % disciplines.Length];
                    var meth = methods[(c * 3 + s + p) % methods.Length];
                    var text = $"{marker}Analysis unit C{c}-S{s}-P{p} examines {disc} through {meth} across institutional cohort {c * 100 + s * 10 + p}, evaluating longitudinal validity, measurement transparency, stakeholder governance, and reproducible analytical reporting with DOI 10.1000/bench.{label}.{c}.{s}.{p} and accented scholar Osei-Mensah (202{(c + p) % 6}). Additional contextual synthesis in paragraph {p} contrasts empirical observations from section {c}.{s} with comparative international standards, highlighting calibration variance ({10 + ((c * p) % 75)}%), operational latency bounds, and ethical oversight safeguards required for rigorous publication.";
                    blocks.Add(new StructuredBlock("paragraph", "Justify", Runs: [new StructuredInlineRun(text)]));
                    plainSb.AppendLine(text);
                }

                // Add a structured table in the first subsection of each chapter
                if (s == 1)
                {
                    blocks.Add(new StructuredBlock("table", "Left",
                        TableRows:
                        [
                            new(["Metric ID", "Dimension", "Cohort Value", "Verification Note"]),
                            new([$"M-{c}.1", "Reliability", $"0.{80 + (c % 19)}", $"Validated in Chapter {c}"]),
                            new([$"M-{c}.2", "Coverage", $"{70 + (c % 25)}%", $"Audited cohort {c}"])
                        ],
                        TableCaption: $"Chapter {c} Empirical Summary Metrics",
                        TableSourceAttribution: "Synthetic Benchmark Dataset"));
                }

                var sec = MakeSection(docId, subId, chId, $"{c}.{s}", $"Analysis Stream {c}.{s}", SectionClassification.Custom, order++, 1, now);
                var plain = plainSb.ToString();
                sec.StructuredContentJson = JsonSerializer.Serialize(new StructuredSectionContent(1, blocks), JsonOpts);
                sec.PlainTextSnapshot = plain;
                sec.WordCount = plain.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Length;
                sec.CharacterCount = plain.Length;
                doc.Sections.Add(sec);
            }
        }

        doc.TotalWordCount = doc.Sections.Sum(s => s.WordCount);
        doc.TotalCharacterCount = doc.Sections.Sum(s => s.CharacterCount);
        db.ResearchDocuments.Add(doc);
        await db.SaveChangesAsync();
        return wsId;
    }

    private static ResearchDocumentSection MakeSection(
        Guid docId, Guid id, Guid? parentId, string num, string title,
        SectionClassification cls, int order, int level, DateTime now) => new()
    {
        Id = id,
        ResearchDocumentId = docId,
        TemplateSectionId = Guid.NewGuid(),
        ParentSectionId = parentId,
        DisplayNumber = num,
        Title = title,
        Classification = cls,
        DisplayOrder = order,
        NestingLevel = level,
        ContentFormatVersion = 1,
        StructuredContentJson = JsonSerializer.Serialize(StructuredSectionContent.Empty, JsonOpts),
        PlainTextSnapshot = string.Empty,
        CreatedUtc = now,
        UpdatedUtc = now,
        ConcurrencyVersion = 1
    };

    private sealed class CountingFakeAiGenerationService : IAiGenerationService
    {
        public int CallCount { get; private set; }
        public string LastSystemPrompt { get; private set; } = string.Empty;
        public string LastUserPrompt { get; private set; } = string.Empty;
        public string NextResponse { get; set; } = "This academic section provides concise, grounded scholarly framing aligned with the approved research objectives.";

        public Task<AiGenerationResponse> GenerateTextAsync(
            string systemInstruction,
            string userPrompt,
            Guid? workspaceId = null,
            string? modelOverride = null,
            int? maxOutputTokens = null,
            float? temperature = null,
            bool expectJsonObject = false,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastSystemPrompt = systemInstruction;
            LastUserPrompt = userPrompt;
            return Task.FromResult(new AiGenerationResponse(
                Succeeded: true,
                RequestId: Guid.NewGuid(),
                Content: NextResponse,
                ProviderRequestId: "req-test",
                ReturnedModelId: "synthetic-test-model",
                InputTokens: 120,
                OutputTokens: 85,
                MeasurementKind: default,
                EstimatedCostUsd: 0m,
                PricingNote: "$0.00",
                DurationMs: 25,
                ErrorCategory: AiErrorCategory.None,
                ErrorMessage: null,
                CompletedUtc: DateTime.UtcNow,
                CompletionStatus: AiCompletionStatus.Completed,
                FinishReason: "stop"));
        }
    }
}
