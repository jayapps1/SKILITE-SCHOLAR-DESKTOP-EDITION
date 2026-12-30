using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Retrieval;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Writer;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Writer;

/// <summary>
/// Phase 7B.6B automated regression &amp; integrity suite covering:
/// - Provider-aware completion status mapping across OpenAI, Gemini, Anthropic, Ollama, timeouts, cancellations &amp; empty responses.
/// - Deterministic academic completeness detection (including exact UAT-002 "Interview transcripts will" fixture) without false positives.
/// - Adaptive output-token budgeting.
/// - Overlap-aware deterministic continuation merging and request-scoped [E#] citation isolation.
/// - End-to-end SectionAiDraftService truncation guard, ContinueDraftPreviewAsync, bounded auto-continuation, and concurrency protection.
/// - Historical ManuscriptRecoveryService incomplete-content scanning and AcademicDocumentCompiler EXP_INCOMPLETE_CONTENT export readiness warning.
/// </summary>
public sealed partial class Phase7B6BAiCompletenessAndContinuationTests
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    // ─── 1. Provider Finish Reason & Completion Status Mapping ───

    [Theory]
    [InlineData("stop", true, AiErrorCategory.None, "Complete academic sentence.", null, AiCompletionStatus.Completed)]
    [InlineData("end_turn", true, AiErrorCategory.None, "Complete academic sentence.", null, AiCompletionStatus.Completed)]
    [InlineData("STOP", true, AiErrorCategory.None, "Complete academic sentence.", null, AiCompletionStatus.Completed)]
    [InlineData("length", true, AiErrorCategory.None, "Interview transcripts will", null, AiCompletionStatus.OutputLimitReached)]
    [InlineData("max_tokens", true, AiErrorCategory.None, "Interview transcripts will", null, AiCompletionStatus.OutputLimitReached)]
    [InlineData("MAX_TOKENS", true, AiErrorCategory.None, "Interview transcripts will", null, AiCompletionStatus.OutputLimitReached)]
    [InlineData("content_filter", true, AiErrorCategory.None, "Partial", null, AiCompletionStatus.ContentFiltered)]
    [InlineData("SAFETY", true, AiErrorCategory.None, "Partial", null, AiCompletionStatus.ContentFiltered)]
    [InlineData("refusal", true, AiErrorCategory.None, "Partial", null, AiCompletionStatus.ContentFiltered)]
    [InlineData("stop", true, AiErrorCategory.None, "   ", null, AiCompletionStatus.InvalidResponse)]
    [InlineData(null, true, AiErrorCategory.None, "Some text.", null, AiCompletionStatus.UnknownTermination)]
    [InlineData("weird_vendor_code", true, AiErrorCategory.None, "Some text.", null, AiCompletionStatus.UnknownTermination)]
    [InlineData("stop", true, AiErrorCategory.None, "Partial stream", false, AiCompletionStatus.Interrupted)]
    [InlineData(null, false, AiErrorCategory.Cancelled, "", null, AiCompletionStatus.Cancelled)]
    [InlineData(null, false, AiErrorCategory.Timeout, "", null, AiCompletionStatus.TimedOut)]
    [InlineData(null, false, AiErrorCategory.NetworkUnavailable, "", null, AiCompletionStatus.Interrupted)]
    [InlineData(null, false, AiErrorCategory.ProviderError, "", null, AiCompletionStatus.ProviderError)]
    public void ProviderFinishReasonMapper_MapsAllProviderStatesAccurately(
        string? finishReason,
        bool succeeded,
        AiErrorCategory errorCategory,
        string content,
        bool? streamCompleted,
        AiCompletionStatus expected)
    {
        var (status, _) = AiCompletionStatusMapper.MapProviderFinishReason(
            finishReason, succeeded, errorCategory, content, streamCompleted);
        Assert.Equal(expected, status);
    }

    // ─── 2. Academic Completeness Detection (UAT-002 & Unfinished Structures + Zero False Positives) ───

    [Theory]
    [InlineData("3.2.4 Sampling, Instrument Validation and Data Management\n\nInterview transcripts will")]
    [InlineData("The results of the analysis indicate that")]
    [InlineData("The following procedures include:")]
    [InlineData("Data collected from respondents will be analysed using")]
    [InlineData("The participants emphasized that \"attendance verification remains")]
    [InlineData("```csharp\npublic void VerifyAttendance()")]
    [InlineData("| Method | Description |\n| --- | --- |\n| QR Code | Fast")]
    public void CompletenessAnalyzer_DetectsAbruptAndUnfinishedAcademicEndings(string draft)
    {
        var assessment = AcademicCompletenessAnalyzer.AssessDraft(
            draft, AiCompletionStatus.Completed, "stop", targetWordCount: null, "3.2 Data Collection Methods");

        Assert.False(assessment.IsComplete);
        Assert.True(assessment.IsGrammaticallyIncomplete);
        Assert.NotEmpty(assessment.Findings);
        Assert.NotNull(assessment.LastIncompleteExcerpt);
    }

    [Theory]
    [InlineData("## 1.4 Specific Objectives\n\n- Design a QR-based attendance verification workflow\n- Evaluate system usability across three university faculties")]
    [InlineData("### 1.5 Research Questions\n\n1. How does QR code verification reduce proxy attendance?\n2. What factors influence lecturer adoption?")]
    [InlineData("Figure 3.1: System Architecture Overview")]
    [InlineData("The accuracy metric is defined as F1 = 2 * (P * R) / (P + R)")]
    [InlineData("Previous studies confirmed significant efficiency gains (Masalha & Hirzallah, 2014).")]
    [InlineData("Prior work demonstrated reliable QR authentication [1].")]
    [InlineData("Masalha, F., & Hirzallah, N. (2014). A students attendance system using QR code. IJACSA, 5(3), 75-79.")]
    public void CompletenessAnalyzer_AvoidsFalsePositivesOnLegitimateAcademicStructures(string validContent)
    {
        var assessment = AcademicCompletenessAnalyzer.AssessDraft(
            validContent, AiCompletionStatus.Completed, "stop", targetWordCount: 500, "Test Section");

        Assert.True(assessment.IsComplete);
        Assert.False(assessment.IsGrammaticallyIncomplete);
        Assert.False(assessment.IsTechnicallyTruncated);
    }

    // ─── 3. Adaptive Output-Token Budgeting ───

    [Fact]
    public void AdaptiveTokenBudgeting_ProvidesHeadroomForMethodologyAndRespectsModelCap()
    {
        var reqBalanced = new SectionAiDraftRequest(Guid.NewGuid(), Guid.NewGuid(), WritingDepth: AcademicWritingDepth.Balanced);
        var genericBudget = SectionAiDraftService.ComputeMaxOutputTokens(reqBalanced, SectionClassification.Custom);
        var methodologyBudget = SectionAiDraftService.ComputeMaxOutputTokens(reqBalanced, SectionClassification.Methodology);

        Assert.True(genericBudget >= 1800, $"Expected Balanced generic budget >= 1800, got {genericBudget}");
        Assert.True(methodologyBudget > genericBudget, "Methodology section should receive extra structural headroom");

        var reqTarget = new SectionAiDraftRequest(Guid.NewGuid(), Guid.NewGuid(), TargetWordCount: 1200);
        var targetBudget = SectionAiDraftService.ComputeMaxOutputTokens(reqTarget, SectionClassification.LiteratureReview);
        Assert.True(targetBudget >= 2400);

        var cappedBudget = SectionAiDraftService.ComputeMaxOutputTokens(reqTarget, SectionClassification.LiteratureReview, modelMaxOutputTokens: 2048);
        Assert.Equal(2048, cappedBudget);
    }

    // ─── 4. Overlap-Aware Continuation Merging & Request-Scoped Citation Isolation ───

    [Fact]
    public void ContinuationMergeEngine_MergesUnfinishedSentenceStripsDuplicateHeadingsAndPreservesTerminology()
    {
        // 4a. Overlapping unfinished sentence (UAT-002 exact phrase)
        var existing = "### 3.2.4 Sampling, Instrument Validation and Data Management\n\nQualitative data will be gathered via semi-structured interviews. Interview transcripts will";
        var contWithOverlap = "### 3.2.4 Sampling, Instrument Validation and Data Management\n\nInterview transcripts will be transcribed verbatim and coded thematically using NVivo.";

        var merged = ContinuationMergeEngine.Merge(existing, contWithOverlap);
        Assert.True(merged.OverlapDetected);
        Assert.DoesNotContain("Interview transcripts will Interview transcripts will", merged.CombinedContent);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(merged.CombinedContent, "3\\.2\\.4 Sampling"));
        Assert.EndsWith("coded thematically using NVivo.", merged.CombinedContent);

        // 4b. Seamless continuation without repetition
        var contClean = "be anonymized prior to thematic analysis.";
        var mergedClean = ContinuationMergeEngine.Merge("Interview transcripts will", contClean);
        Assert.Equal("Interview transcripts will be anonymized prior to thematic analysis.", mergedClean.CombinedContent);

        // 4c. Empty continuation preserves existing draft untouched
        var mergedEmpty = ContinuationMergeEngine.Merge(existing, "   ");
        Assert.Equal(existing, mergedEmpty.CombinedContent);
        Assert.NotEmpty(mergedEmpty.Warnings);
    }

    [Fact]
    public void RemapContinuationEvidenceMarkers_IsolatesRequestScopedMarkersWithoutCollision()
    {
        var sourceA = Guid.NewGuid();
        var sourceB = Guid.NewGuid();
        var chunkA = Guid.NewGuid();
        var chunkB = Guid.NewGuid();

        var existingEvidence = new List<EvidenceReferenceDto>
        {
            new(Guid.NewGuid(), sourceA, Guid.NewGuid(), chunkA, "Masalha 2014", ["Fadi Masalha"], 2014, "10.14569/IJACSA.2014.050310", 75, "p. 75", null, "QR attendance improves speed.", 0.9, 0.9, "Hybrid", "mock", null)
        };

        // In continuation request B, [E1] points to a DIFFERENT source (sourceB)!
        var continuationEvidence = new List<EvidenceReferenceDto>
        {
            new(Guid.NewGuid(), sourceB, Guid.NewGuid(), chunkB, "Taju 2024", ["Semmy Wellem Taju"], 2024, "10.31154/cogito.v10i1.636.642-653", 221, "p. 221", null, "Geolocation prevents proxy check-ins.", 0.92, 0.92, "Hybrid", "mock", null)
        };

        var remapped = SectionAiDraftService.RemapContinuationEvidenceMarkers(
            "Geolocation checks further reduce proxy attendance [E1].",
            continuationEvidence,
            existingEvidence);

        // [E1] from continuation MUST be remapped to [E2] so it never collides with Masalha 2014 ([E1])!
        Assert.Equal("Geolocation checks further reduce proxy attendance [E2].", remapped);
        Assert.Equal(2, existingEvidence.Count);
        Assert.Equal(sourceA, existingEvidence[0].SourceId);
        Assert.Equal(sourceB, existingEvidence[1].SourceId);
    }

    // ─── 5. Historical Manuscript Recovery & Pre-Export Validation on UAT-002 Fixture ───

    [Fact]
    public async Task HistoricalManuscriptScan_AndExportValidation_DetectUat002IncompleteSentenceAndPreserveCompletedFinalParagraph()
    {
        using var scope = new IsolatedStorageScope();
        var h = await WriterHarness.CreateAsync(scope);

        // Persist the exact UAT-002 defect inside Section 3.2 (internal heading 3.2.4 ending with "Interview transcripts will")
        var incompleteBlocks = new StructuredSectionContent(1,
        [
            new StructuredBlock("heading3", "Left", Runs: [new StructuredInlineRun("3.2.4 Sampling, Instrument Validation and Data Management")]),
            new StructuredBlock("paragraph", "Left", Runs: [new StructuredInlineRun("Interview transcripts will")])
        ]);

        var saveRes = await h.DocSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            h.WorkspaceId,
            h.Sec32Id,
            incompleteBlocks,
            "3.2.4 Sampling, Instrument Validation and Data Management\n\nInterview transcripts will",
            ExpectedConcurrencyVersion: 1));
        Assert.True(saveRes.Succeeded);

        // 1. Historical Manuscript Recovery Scan MUST detect FlagIncompleteContent pointing to 3.2.4 (0 AI credits, non-destructive)
        var health = await h.RecoverySvc.AssessHealthAndPreviewRecoveryAsync(h.WorkspaceId);
        var incompleteFinding = Assert.Single(health.Findings, f => f.ActionKind == RecoveryActionKind.FlagIncompleteContent);
        Assert.Equal(RecoveryFindingSeverity.Critical, incompleteFinding.Severity);
        Assert.Contains("3.2.4", incompleteFinding.SectionHeading);
        Assert.Contains("Interview transcripts will", incompleteFinding.ExistingPreview);
        Assert.False(incompleteFinding.CanAutoApply);

        // 2. AcademicDocumentCompiler MUST emit EXP_INCOMPLETE_CONTENT warning while still permitting draft compilation
        var compiledIncomplete = await h.Compiler.CompileAsync(new ExportCompilationRequest(
            h.WorkspaceId,
            ExportScopeKind.CompleteProject));
        Assert.Contains(compiledIncomplete.Validation.Issues, i =>
            i.Code == "EXP_INCOMPLETE_CONTENT" && i.Message.Contains("3.2.4"));

        // 3. Complete the sentence (including Unicode characters) and verify warning clears + final paragraph preserved
        var completeBlocks = new StructuredSectionContent(1,
        [
            new StructuredBlock("heading3", "Left", Runs: [new StructuredInlineRun("3.2.4 Sampling, Instrument Validation and Data Management")]),
            new StructuredBlock("paragraph", "Left", Runs: [new StructuredInlineRun("Interview transcripts will be transcribed verbatim, anonymised, and coded thematically — ensuring rigorous auditability across naïve and expert cohorts.")])
        ]);

        var saveFixed = await h.DocSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            h.WorkspaceId,
            h.Sec32Id,
            completeBlocks,
            "3.2.4 Sampling, Instrument Validation and Data Management\n\nInterview transcripts will be transcribed verbatim, anonymised, and coded thematically — ensuring rigorous auditability across naïve and expert cohorts.",
            ExpectedConcurrencyVersion: saveRes.NewConcurrencyVersion));
        Assert.True(saveFixed.Succeeded);

        var healthAfter = await h.RecoverySvc.AssessHealthAndPreviewRecoveryAsync(h.WorkspaceId);
        Assert.DoesNotContain(healthAfter.Findings, f => f.ActionKind == RecoveryActionKind.FlagIncompleteContent);

        var compiledComplete = await h.Compiler.CompileAsync(new ExportCompilationRequest(
            h.WorkspaceId,
            ExportScopeKind.CompleteProject));
        Assert.DoesNotContain(compiledComplete.Validation.Issues, i => i.Code == "EXP_INCOMPLETE_CONTENT");
        Assert.Contains("naïve and expert cohorts.", compiledComplete.Sections.Single().PlainText);
    }

    // ─── 6. End-to-End SectionAiDraftService: Truncation Guard, Continue Writing, Auto-Continue Bound & Stale Concurrency ───

    [Fact]
    public async Task SectionAiDraftService_GuardsTruncatedDraft_ContinuesCleanly_RespectsAutoContinueBound_AndBlocksStaleApply()
    {
        using var scope = new IsolatedStorageScope();
        var responses = new Queue<AiGenerationResponse>(
        [
            // Call 1: Truncated at output limit (UAT-002 style)
            new AiGenerationResponse(
                true, Guid.NewGuid(),
                "### 3.2.4 Sampling, Instrument Validation and Data Management\n\nInterview transcripts will",
                "req-1", "mock-gpt", 400, 1100, AiUsageMeasurementKind.Measured, 0.002m, null, 120,
                AiErrorCategory.None, null, DateTime.UtcNow,
                AiCompletionStatus.OutputLimitReached, "length", "Output limit reached.", 1100),
            // Call 2: Clean continuation completing the sentence
            new AiGenerationResponse(
                true, Guid.NewGuid(),
                "Interview transcripts will be transcribed verbatim and validated with participants to ensure trustworthiness.",
                "req-2", "mock-gpt", 350, 220, AiUsageMeasurementKind.Measured, 0.001m, null, 90,
                AiErrorCategory.None, null, DateTime.UtcNow,
                AiCompletionStatus.Completed, "stop", null, 1800)
        ]);

        var h = await WriterHarness.CreateAsync(scope, new QueuedFakeAiGenerationService(responses));
        var baseReq = new SectionAiDraftRequest(
            h.WorkspaceId,
            h.Sec32Id,
            Action: SectionDraftAction.GeneratePreview,
            SourceScope: DraftSourceScope.NoSources,
            UserAuthorizedExternalTransmission: true,
            AutoContinueOnOutputLimit: false);

        // 1. Initial generation hits output limit -> flagged incomplete, cannot be silently applied!
        var truncatedPreview = await h.DraftSvc.GenerateDraftPreviewAsync(baseReq);
        Assert.True(truncatedPreview.Succeeded);
        Assert.Equal(AiCompletionStatus.OutputLimitReached, truncatedPreview.CompletionStatus);
        Assert.True(truncatedPreview.IsIncompleteOrTruncated);
        Assert.True(truncatedPreview.CanContinueWriting);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            h.DraftSvc.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
                h.WorkspaceId, h.Sec32Id, truncatedPreview, DraftInsertionMode.ReplaceSection,
                ConfirmedReplaceOverwrite: true, ExplicitAcceptIncompleteDraft: false)));

        // 2. Continue Writing merges overlap cleanly, accumulates tokens, and marks Completed
        var continuedPreview = await h.DraftSvc.ContinueDraftPreviewAsync(
            new ContinueSectionDraftRequest(h.WorkspaceId, h.Sec32Id, truncatedPreview, baseReq));

        Assert.True(continuedPreview.Succeeded);
        Assert.Equal(AiCompletionStatus.Completed, continuedPreview.CompletionStatus);
        Assert.False(continuedPreview.IsIncompleteOrTruncated);
        Assert.Equal(1, continuedPreview.ContinuationAttemptsUsed);
        Assert.Equal(750, continuedPreview.InputTokens);
        Assert.Equal(1320, continuedPreview.OutputTokens);
        Assert.DoesNotContain("Interview transcripts will Interview transcripts will", continuedPreview.GeneratedContent);
        Assert.EndsWith("ensure trustworthiness.", continuedPreview.GeneratedContent);

        // 3. Apply completed continuation succeeds cleanly
        var applied = await h.DraftSvc.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
            h.WorkspaceId, h.Sec32Id, continuedPreview, DraftInsertionMode.ReplaceSection,
            ConfirmedReplaceOverwrite: true));
        Assert.Contains("ensure trustworthiness.", applied.PlainTextSnapshot);

        // 4. Stale continuation preview (outdated concurrency version) MUST be rejected!
        await Assert.ThrowsAsync<DocumentConcurrencyException>(() =>
            h.DraftSvc.ApplyPreviewToSectionAsync(new ApplyDraftPreviewRequest(
                h.WorkspaceId, h.Sec32Id, continuedPreview, DraftInsertionMode.ReplaceSection,
                ConfirmedReplaceOverwrite: true)));
    }

    [Fact]
    public async Task SectionAiDraftService_AutoContinueOnOutputLimit_RespectsMaxAttemptBound()
    {
        using var scope = new IsolatedStorageScope();
        var responses = new Queue<AiGenerationResponse>(
        [
            new AiGenerationResponse(true, Guid.NewGuid(), "First segment about data collection will", "r1", "mock-gpt", 100, 100, AiUsageMeasurementKind.Measured, 0.001m, null, 10, AiErrorCategory.None, null, DateTime.UtcNow, AiCompletionStatus.OutputLimitReached, "length", "limit", 100),
            new AiGenerationResponse(true, Guid.NewGuid(), "cover survey administration and participant recruitment which", "r2", "mock-gpt", 100, 100, AiUsageMeasurementKind.Measured, 0.001m, null, 10, AiErrorCategory.None, null, DateTime.UtcNow, AiCompletionStatus.OutputLimitReached, "length", "limit", 100),
            new AiGenerationResponse(true, Guid.NewGuid(), "ensures representative coverage across faculties.", "r3", "mock-gpt", 100, 80, AiUsageMeasurementKind.Measured, 0.001m, null, 10, AiErrorCategory.None, null, DateTime.UtcNow, AiCompletionStatus.Completed, "stop", null, 100)
        ]);

        var fakeAi = new QueuedFakeAiGenerationService(responses);
        var h = await WriterHarness.CreateAsync(scope, fakeAi);

        var req = new SectionAiDraftRequest(
            h.WorkspaceId,
            h.Sec32Id,
            SourceScope: DraftSourceScope.NoSources,
            UserAuthorizedExternalTransmission: true,
            AutoContinueOnOutputLimit: true,
            MaxAutoContinuationAttempts: 2);

        var preview = await h.DraftSvc.GenerateDraftPreviewAsync(req);
        Assert.True(preview.Succeeded);
        Assert.Equal(AiCompletionStatus.Completed, preview.CompletionStatus);
        Assert.Equal(2, preview.ContinuationAttemptsUsed);
        Assert.Equal(3, fakeAi.CallCount);
        Assert.EndsWith("coverage across faculties.", preview.GeneratedContent);
    }

    // ─── Test Doubles & Isolated Harness ───

    private sealed class QueuedFakeAiGenerationService(Queue<AiGenerationResponse> responses) : IAiGenerationService
    {
        public int CallCount { get; private set; }

        public Task<AiGenerationResponse> GenerateTextAsync(
            string systemInstruction, string userPrompt, Guid? workspaceId = null, string? modelOverride = null,
            int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CallCount++;
            return Task.FromResult(responses.Dequeue());
        }

        public Task<AiGenerationResponse> GenerateTextAsync(
            AiExecutionRouteOverride? routeOverride, string systemInstruction, string userPrompt, Guid? workspaceId = null,
            int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false,
            CancellationToken cancellationToken = default) =>
            GenerateTextAsync(systemInstruction, userPrompt, workspaceId, routeOverride?.ModelId, maxOutputTokens, temperature, expectJsonObject, cancellationToken);

        public Task<AiGenerationResponse> GenerateTextAsync(
            AiExecutionRouteOverride? routeOverride, string systemInstruction, string userPrompt,
            IReadOnlyList<AiImageAttachment>? imageAttachments, Guid? workspaceId = null,
            int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false,
            CancellationToken cancellationToken = default) =>
            GenerateTextAsync(systemInstruction, userPrompt, workspaceId, routeOverride?.ModelId, maxOutputTokens, temperature, expectJsonObject, cancellationToken);
    }

    private sealed class WriterHarness
    {
        public required ICurrentUserContext User { get; init; }
        public required Guid WorkspaceId { get; init; }
        public required Guid Sec32Id { get; init; }
        public required IResearchDocumentService DocSvc { get; init; }
        public required IManuscriptRecoveryService RecoverySvc { get; init; }
        public required IAcademicDocumentCompiler Compiler { get; init; }
        public required ISectionAiDraftService DraftSvc { get; init; }

        public static async Task<WriterHarness> CreateAsync(IsolatedStorageScope scope, IAiGenerationService? fakeAi = null,
            Action<IServiceCollection>? configure = null)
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
            var sec32Id = Guid.NewGuid();
            var now = DateTime.UtcNow;

            await using (var db = scope.ContextFactory.CreateDbContext())
            {
                db.ResearcherAccounts.Add(new ResearcherAccount { Id = userId, NormalizedPhoneNumber = $"+23320{Random.Shared.Next(1000000, 9999999)}", CreatedUtc = now, UpdatedUtc = now });
                db.Workspaces.Add(new Workspace { Id = wsId, OwnerResearcherId = userId, Title = "Digital Student Attendance Management System", ShortDescription = "Phase 7B.6B UAT-002 fixture", ResearchMode = ResearchMode.Hybrid, Status = WorkspaceStatus.Active, CreatedUtc = now, UpdatedUtc = now, LastOpenedUtc = now });
                db.ResearchDocuments.Add(new ResearchDocument { Id = docId, WorkspaceId = wsId, Title = "Design and Implementation of a Digital Student Attendance Management System for Universities", CitationStyle = CitationStyleOption.NumericApa, CreatedUtc = now, UpdatedUtc = now });
                db.ResearchDocumentSections.Add(new ResearchDocumentSection { Id = sec32Id, ResearchDocumentId = docId, Title = "Data Collection Methods", DisplayNumber = "3.2", DisplayOrder = 0, NestingLevel = 1, Classification = SectionClassification.Methodology, CreatedUtc = now, UpdatedUtc = now });
                await db.SaveChangesAsync();
            }

            var sc = new ServiceCollection();
            sc.AddLogging();
            sc.AddInfrastructure(scope.Paths);
            if (fakeAi is not null)
            {
                sc.AddSingleton<IAiGenerationService>(fakeAi);
            }
            configure?.Invoke(sc);
            var sp = sc.BuildServiceProvider();

            var userCtx = (CurrentUserContext)sp.GetRequiredService<ICurrentUserContext>();
            userCtx.SetAuthenticated(userId, "Researcher", "RE", "+233200000000", null, Guid.NewGuid());

            return new WriterHarness
            {
                User = userCtx,
                WorkspaceId = wsId,
                Sec32Id = sec32Id,
                DocSvc = sp.GetRequiredService<IResearchDocumentService>(),
                RecoverySvc = sp.GetRequiredService<IManuscriptRecoveryService>(),
                Compiler = sp.GetRequiredService<IAcademicDocumentCompiler>(),
                DraftSvc = sp.GetRequiredService<ISectionAiDraftService>()
            };
        }
    }
}
