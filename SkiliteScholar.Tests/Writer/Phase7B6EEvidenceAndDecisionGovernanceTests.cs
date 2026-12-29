using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Retrieval;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Writer;

/// <summary>
/// Phase 7B.6E automated regression &amp; governance suite covering:
/// - UAT-008: Research evidence inventory (library vs bibliography explanation), section-specific evidence
///   sufficiency (metadata-only vs full-text, objectives vs literature review vs results), and citation concentration advisory.
/// - UAT-009: Researcher decision lifecycle (Propose -> Approve/Edit/Reject/Defer), impact assessment,
///   cross-section technology/methodology/duration/sample-size conflict detection, proposal vs completed findings guard,
///   diagram decision consistency, and literature-comparison false-positive prevention.
/// - End-to-end SectionAiDraftService &amp; ManuscriptRecoveryService zero-AI-credit governance integration.
/// </summary>
public sealed class Phase7B6EEvidenceAndDecisionGovernanceTests
{
    // ─── 1. UAT-008: Evidence Inventory, Section Sufficiency & Citation Concentration ───

    [Fact]
    public void EvidenceInventory_ExplainsNineLibraryVsSevenCitedReferences_AndAssessesConcentration()
    {
        var wsId = Guid.NewGuid();
        var refs = Enumerable.Range(1, 9).Select(i => new WorkspaceReferenceDto(
            Guid.NewGuid(), wsId, $"Paper {i}", AcademicSourceType.JournalArticle, 2023, null, "Journal", null, null, null, null, null,
            $"10.1000/p{i}", null, null, null, null, null, null, null, null,
            default(MetadataProvenance), EvidenceVerificationStatus.Verified,
            DocumentProcessingStatus.ReadyForEmbedding, SemanticIndexingStatus.Indexed,
            HasAttachedDocument: i <= 8, IsEligibleForRagEvidence: i <= 8,
            CitationUsageCount: i <= 7 ? (i <= 2 ? 30 : 8) : 0,
            new ReferenceMetadataCompletenessDto(100, [], true), [], DateTime.UtcNow, DateTime.UtcNow,
            ActiveInReportCitations: i != 9)).ToList();

        var inv = EvidenceSufficiencyAnalyzer.BuildInventory(refs);
        Assert.Equal(9, inv.TotalWorkspaceReferences);
        Assert.Equal(7, inv.ActuallyCitedCount);
        Assert.Equal(2, inv.UncitedLibraryCount);
        Assert.Equal(1, inv.MetadataOnlyCount);
        Assert.Equal(1, inv.ExcludedCount);
        Assert.Contains("7 of 9", inv.LibraryVsBibliographyExplanation);
        Assert.Contains("legitimately", inv.LibraryVsBibliographyExplanation, StringComparison.OrdinalIgnoreCase);

        // Exact UAT-008 concentration pattern: 99 mentions, top 2 sources = 60 mentions (60.6%)
        var counts = new Dictionary<Guid, int>
        {
            [Guid.NewGuid()] = 32,
            [Guid.NewGuid()] = 28,
            [Guid.NewGuid()] = 10,
            [Guid.NewGuid()] = 9,
            [Guid.NewGuid()] = 8,
            [Guid.NewGuid()] = 7,
            [Guid.NewGuid()] = 5
        };
        var conc = EvidenceSufficiencyAnalyzer.AssessCitationConcentration(counts);
        Assert.True(conc.IsConcentrated);
        Assert.Equal(99, conc.TotalCitationMentions);
        Assert.True(conc.TopTwoSourcesSharePercent >= 60.0);

        // Legitimate short section with 1 authoritative source (4 citations) -> NO false warning!
        var shortConc = EvidenceSufficiencyAnalyzer.AssessCitationConcentration(new Dictionary<Guid, int> { [Guid.NewGuid()] = 4 });
        Assert.False(shortConc.IsConcentrated);
    }

    [Fact]
    public void SectionSufficiency_DistinguishesMetadataOnly_LimitedLiterature_Objectives_AndResults()
    {
        var wsId = Guid.NewGuid();
        var metaOnlyRef = new WorkspaceReferenceDto(
            Guid.NewGuid(), wsId, "Metadata Only Book", AcademicSourceType.Book, 2022, null, null, "Press", null, null, null, null,
            null, "978-0-13-468599-1", null, null, null, null, null, null, null,
            default(MetadataProvenance), EvidenceVerificationStatus.Unverified,
            DocumentProcessingStatus.MetadataOnly, SemanticIndexingStatus.NotIndexed,
            HasAttachedDocument: false, IsEligibleForRagEvidence: false, CitationUsageCount: 0,
            new ReferenceMetadataCompletenessDto(80, [], false), [], DateTime.UtcNow, DateTime.UtcNow);

        // Literature review with 0 retrieved full-text passages -> MissingRelevantEvidence (noting metadata-only limitation)
        var missingLit = EvidenceSufficiencyAnalyzer.AssessSectionSufficiency(
            AcademicSectionPurpose.LiteratureReviewConcepts, [metaOnlyRef], []);
        Assert.Equal(EvidenceSufficiencyStatus.MissingRelevantEvidence, missingLit.Status);
        Assert.Contains("metadata-only", missingLit.Explanation, StringComparison.OrdinalIgnoreCase);

        // Research Objectives with 0 retrieved passages -> SufficientForRequestedScope (no arbitrary citation quota!)
        var objectives = EvidenceSufficiencyAnalyzer.AssessSectionSufficiency(
            AcademicSectionPurpose.ResearchObjectives, [metaOnlyRef], []);
        Assert.Equal(EvidenceSufficiencyStatus.SufficientForRequestedScope, objectives.Status);

        // Results section -> ResearcherInputRequired (requires verified empirical/statistical data)
        var results = EvidenceSufficiencyAnalyzer.AssessSectionSufficiency(
            AcademicSectionPurpose.Results, [metaOnlyRef], []);
        Assert.Equal(EvidenceSufficiencyStatus.ResearcherInputRequired, results.Status);
    }

    // ─── 2. UAT-009: Researcher Decision Lifecycle, Impact Assessment & Conflict Detection ───

    [Fact]
    public void DecisionLifecycle_ProposeApproveRejectDefer_AndAssessImpact()
    {
        var wsId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        // 1. AI proposes MySQL -> stays ProposedByAi, never silently approved!
        var proposed = ResearchDecisionGovernor.ProposeAiDecision(
            wsId, ResearchDecisionCategory.Database, "Database", "MySQL", "Common relational DB", now);
        Assert.Equal(ResearchDecisionState.ProposedByAi, proposed.State);

        // 2. Researcher edits and approves PostgreSQL
        var approved = ResearchDecisionGovernor.ApproveDecision(proposed, "PostgreSQL", now.AddMinutes(2));
        Assert.Equal(ResearchDecisionState.ResearcherApproved, approved.State);
        Assert.Equal("PostgreSQL", approved.Value);
        Assert.Equal("MySQL", approved.PreviousValue);
        Assert.Equal(2, approved.RevisionNumber);

        // 3. Impact assessment identifies affected sections, diagrams, and tables referencing previous value "MySQL"
        var impact = ResearchDecisionGovernor.AssessDecisionChangeImpact(
            approved,
            "MySQL",
            [("3.3 System Design", "The backend stores attendance logs in MySQL."), ("1.1 Background", "Universities track attendance.")],
            [("Proposed Architecture", "flowchart LR\n API --> DB[(MySQL)]")],
            [("Tech Stack Summary", "Backend | Java Spring Boot | MySQL")]);

        Assert.Single(impact.AffectedSectionHeadings);
        Assert.Equal("3.3 System Design", impact.AffectedSectionHeadings[0]);
        Assert.Single(impact.AffectedDiagramTitles);
        Assert.Single(impact.AffectedTableCaptions);

        // 4. Reject and Defer transitions
        var rejected = ResearchDecisionGovernor.RejectDecision(proposed, now);
        Assert.Equal(ResearchDecisionState.Rejected, rejected.State);
        var deferred = ResearchDecisionGovernor.DeferDecision(proposed, now);
        Assert.Equal(ResearchDecisionState.Deferred, deferred.State);
    }

    [Fact]
    public void DecisionConflictDetector_CatchesUnapprovedTechMethodologyDurationProposalFindings_AndProtectsLiteratureComparisons()
    {
        var wsId = Guid.NewGuid();
        var starterProfile = new ResearchStarterExtendedProfileDto(
            TechnologyStack: "React, TypeScript, Java Spring Boot",
            SoftwareDevelopmentMethodology: "Agile iterative development",
            ImplementationStatus: ProjectImplementationStatus.Proposed,
            GovernedDecisions:
            [
                new ResearchDecisionRecordDto(Guid.NewGuid(), wsId, ResearchDecisionCategory.Database, "Database", "PostgreSQL", ResearchDecisionState.ResearcherApproved, "Explicit Researcher Approval", DateTime.UtcNow, DateTime.UtcNow)
            ]);

        var decisions = ResearchDecisionGovernor.ExtractEffectiveDecisions(wsId, starterProfile);

        // 1. System Design prose introducing conflicting DB (MySQL), unapproved mobile app, Waterfall, 12-month duration, and completed findings
        var badDraft = "The system uses MySQL with a companion mobile app developed via Waterfall over a twelve-month duration. The results revealed a 95% reduction in proxy attendance.";
        var conflicts = ResearchDecisionGovernor.DetectDecisionConflicts(
            "3.3 System Design", AcademicSectionPurpose.SystemDesignArchitecture, badDraft, decisions, ProjectImplementationStatus.Proposed);

        Assert.Contains(conflicts, c => c.Code == "DEC_CONFLICTING_DATABASE" && c.ConflictingValue == "MySQL");
        Assert.Contains(conflicts, c => c.Code == "DEC_UNCONFIRMED_PLATFORM");
        Assert.Contains(conflicts, c => c.Code == "DEC_CONFLICTING_METHODOLOGY" && c.ConflictingValue == "Waterfall");
        Assert.Contains(conflicts, c => c.Code == "DEC_UNCONFIRMED_DURATION");
        Assert.Contains(conflicts, c => c.Code == "DEC_PROPOSAL_COMPLETED_CLAIM");

        // 2. Architecture Mermaid diagram silently introducing MySQL -> caught!
        var diagConflicts = ResearchDecisionGovernor.DetectDecisionConflicts(
            "Proposed Architecture", AcademicSectionPurpose.SystemDesignArchitecture,
            "flowchart LR\n  React --> SpringBoot\n  SpringBoot --> DB[(MySQL)]",
            decisions, ProjectImplementationStatus.Proposed, isDiagramSource: true);
        Assert.Contains(diagConflicts, c => c.Code == "DEC_CONFLICTING_DATABASE");

        // 3. Literature Review comparing existing systems using MySQL / Android app -> ZERO false positives!
        var litReview = "According to Masalha et al. (2014), existing systems frequently relied on MySQL and a companion mobile app built with Waterfall.";
        var litConflicts = ResearchDecisionGovernor.DetectDecisionConflicts(
            "2.3 Existing Systems", AcademicSectionPurpose.ExistingSystemsComparison, litReview, decisions, ProjectImplementationStatus.Proposed);
        Assert.Empty(litConflicts);

        // 4. Cross-section sample size conflict (n = 120 vs n = 250) -> caught!
        var ssConflicts = ResearchDecisionGovernor.DetectCrossSectionSampleSizeConflicts(
        [
            ("1.6 Scope", AcademicSectionPurpose.General, "The study will sample a total of 120 students."),
            ("3.2 Methodology", AcademicSectionPurpose.Methodology, "Data will be gathered from a sample size of 250 students.")
        ]);
        var ss = Assert.Single(ssConflicts);
        Assert.Equal("DEC_CONFLICTING_SAMPLE_SIZE", ss.Code);
    }

    // ─── 3. End-to-End Integration: SectionAiDraftService & ManuscriptRecoveryService (0 AI credits for scan) ───

    [Fact]
    public async Task EndToEnd_DraftPreviewAndHistoricalRecovery_FlagUnconfirmedDecisionsWithoutMutatingManuscript()
    {
        using var scope = new IsolatedStorageScope();
        var fakeAi = new StaticAi("""
            The proposed platform uses Java Spring Boot and React backed by MySQL over a twelve-month duration.

            ```mermaid
            flowchart LR
                UI[React App] --> API[Spring Boot API]
                API --> DB[(MySQL)]
            ```
            """);

        var h = await GovernanceHarness.CreateAsync(scope, fakeAi);

        var preview = await h.DraftSvc.GenerateDraftPreviewAsync(new SectionAiDraftRequest(
            h.WorkspaceId, h.Sec33Id,
            SourceScope: DraftSourceScope.NoSources,
            UserAuthorizedExternalTransmission: true));

        Assert.True(preview.Succeeded);
        Assert.NotNull(preview.EvidenceSufficiency);
        Assert.NotNull(preview.DecisionConflicts);
        Assert.Contains(preview.DecisionConflicts!, c => c.Code == "DEC_UNCONFIRMED_DATABASE");
        Assert.Contains(preview.DecisionConflicts!, c => c.Code == "DEC_UNCONFIRMED_DURATION");
        Assert.Contains("RESEARCHER DECISION GOVERNANCE", fakeAi.LastUserPrompt);

        // Save to section and run non-destructive ManuscriptRecoveryService scan (0 AI credits)
        await h.DraftSvc.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
            h.WorkspaceId, h.Sec33Id, preview, DraftInsertionMode.ReplaceSection, ConfirmedReplaceOverwrite: true));

        var health = await h.RecoverySvc.AssessHealthAndPreviewRecoveryAsync(h.WorkspaceId);
        Assert.Contains(health.Findings, f => f.ActionKind == RecoveryActionKind.FlagUnconfirmedDecisionConflict);
        Assert.All(health.Findings.Where(f => f.ActionKind == RecoveryActionKind.FlagUnconfirmedDecisionConflict),
            f => Assert.False(f.CanAutoApply)); // never auto-rewrites manuscript!
    }

    // ─── Test Doubles & Isolated Harness ───

    private sealed class StaticAi(string content) : IAiGenerationService
    {
        public string LastUserPrompt { get; private set; } = string.Empty;

        public Task<AiGenerationResponse> GenerateTextAsync(string systemInstruction, string userPrompt, Guid? workspaceId = null, string? modelOverride = null, int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false, CancellationToken cancellationToken = default)
        {
            LastUserPrompt = userPrompt;
            return Task.FromResult(new AiGenerationResponse(
                true, Guid.NewGuid(), content, "req-gov", "mock-gpt", 300, 150,
                AiUsageMeasurementKind.Measured, 0.001m, null, 50,
                AiErrorCategory.None, null, DateTime.UtcNow, AiCompletionStatus.Completed, "stop", null, 1800));
        }

        public Task<AiGenerationResponse> GenerateTextAsync(AiExecutionRouteOverride? routeOverride, string systemInstruction, string userPrompt, Guid? workspaceId = null, int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false, CancellationToken cancellationToken = default) =>
            GenerateTextAsync(systemInstruction, userPrompt, workspaceId, routeOverride?.ModelId, maxOutputTokens, temperature, expectJsonObject, cancellationToken);

        public Task<AiGenerationResponse> GenerateTextAsync(AiExecutionRouteOverride? routeOverride, string systemInstruction, string userPrompt, IReadOnlyList<AiImageAttachment>? imageAttachments, Guid? workspaceId = null, int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false, CancellationToken cancellationToken = default) =>
            GenerateTextAsync(systemInstruction, userPrompt, workspaceId, routeOverride?.ModelId, maxOutputTokens, temperature, expectJsonObject, cancellationToken);
    }

    private sealed class GovernanceHarness
    {
        public required Guid WorkspaceId { get; init; }
        public required Guid Sec33Id { get; init; }
        public required ISectionAiDraftService DraftSvc { get; init; }
        public required IManuscriptRecoveryService RecoverySvc { get; init; }

        public static async Task<GovernanceHarness> CreateAsync(IsolatedStorageScope scope, IAiGenerationService fakeAi)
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
            var sec33Id = Guid.NewGuid();
            var now = DateTime.UtcNow;

            await using (var db = scope.ContextFactory.CreateDbContext())
            {
                db.ResearcherAccounts.Add(new ResearcherAccount { Id = userId, NormalizedPhoneNumber = $"+23320{Random.Shared.Next(1000000, 9999999)}", CreatedUtc = now, UpdatedUtc = now });
                db.Workspaces.Add(new Workspace { Id = wsId, OwnerResearcherId = userId, Title = "Governance Fixture Workspace", ShortDescription = "Phase 7B.6E fixture", ResearchMode = ResearchMode.Hybrid, Status = WorkspaceStatus.Active, CreatedUtc = now, UpdatedUtc = now, LastOpenedUtc = now });
                db.ResearchStarters.Add(new SkiliteScholar.Domain.ResearchStarter.ResearchStarter
                {
                    Id = Guid.NewGuid(),
                    WorkspaceId = wsId,
                    ProjectTitle = "Digital Student Attendance Management System",
                    TechnologyStack = "React, TypeScript, Java Spring Boot",
                    SoftwareDevelopmentMethodology = "Agile iterative development",
                    ImplementationStatus = ProjectImplementationStatus.Proposed,
                    CreatedUtc = now,
                    UpdatedUtc = now
                });
                db.ResearchDocuments.Add(new ResearchDocument { Id = docId, WorkspaceId = wsId, Title = "Governance Proposal", CitationStyle = CitationStyleOption.NumericApa, CreatedUtc = now, UpdatedUtc = now });
                db.ResearchDocumentSections.Add(new ResearchDocumentSection { Id = sec33Id, ResearchDocumentId = docId, Title = "System Design and Architecture", DisplayNumber = "3.3", DisplayOrder = 0, NestingLevel = 1, Classification = SectionClassification.SystemArchitecture, CreatedUtc = now, UpdatedUtc = now });
                await db.SaveChangesAsync();
            }

            var sc = new ServiceCollection();
            sc.AddLogging();
            sc.AddInfrastructure(scope.Paths);
            sc.AddSingleton<IAiGenerationService>(fakeAi);
            var sp = sc.BuildServiceProvider();

            var userCtx = (CurrentUserContext)sp.GetRequiredService<ICurrentUserContext>();
            userCtx.SetAuthenticated(userId, "Researcher", "RE", "+233200000000", null, Guid.NewGuid());

            return new GovernanceHarness
            {
                WorkspaceId = wsId,
                Sec33Id = sec33Id,
                DraftSvc = sp.GetRequiredService<ISectionAiDraftService>(),
                RecoverySvc = sp.GetRequiredService<IManuscriptRecoveryService>()
            };
        }
    }
}
