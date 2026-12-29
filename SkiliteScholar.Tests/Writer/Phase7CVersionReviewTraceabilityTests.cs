using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Assistant;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Assistant;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Citations;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Sources;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Infrastructure.Writer;
using SkiliteScholar.Tests.Helpers;
using Xunit;

namespace SkiliteScholar.Tests.Writer;

public sealed class Phase7CVersionReviewTraceabilityTests
{
    private sealed class DirectDbTemplateService(IDbContextFactory<ScholarDbContext> dbFactory) : IResearchTemplateService
    {
        public async Task<ResearchTemplateDto?> GetActiveForWorkspaceAsync(Guid workspaceId, CancellationToken ct = default)
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var tpl = await db.ResearchTemplates.AsNoTracking().Include(t => t.Sections)
                .FirstOrDefaultAsync(t => t.WorkspaceId == workspaceId && t.Status == TemplateStatus.Active, ct);
            if (tpl is null) return null;

            var sections = tpl.Sections.OrderBy(s => s.DisplayOrder)
                .Select(s => new TemplateSectionDto(
                    s.Id, s.ParentSectionId, s.Title, s.CustomNumberingPrefix ?? string.Empty,
                    string.IsNullOrWhiteSpace(s.CustomNumberingPrefix) ? s.Title : $"{s.CustomNumberingPrefix} {s.Title}",
                    s.Classification, s.DisplayOrder, s.NestingLevel, s.IsOptional, s.IsNumbered, s.CustomNumberingPrefix,
                    SectionGuidanceDto.Empty, []))
                .ToList();

            return new ResearchTemplateDto(
                tpl.Id, tpl.WorkspaceId, tpl.Name, tpl.Description, tpl.Origin, tpl.Status,
                tpl.OriginalFileName, tpl.StoredFileName, tpl.FileContentHash, tpl.ImportWarningsSummary,
                tpl.Revision, tpl.ConcurrencyVersion, false, tpl.CreatedUtc, tpl.UpdatedUtc, tpl.ActivatedUtc,
                TemplateFormattingDto.Default, sections, []);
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

    private sealed class FakeAiGen : IAiGenerationService
    {
        public int CallCount { get; private set; }
        public Task<AiGenerationResponse> GenerateTextAsync(
            string systemInstruction, string userPrompt, Guid? workspaceId = null, string? modelOverride = null,
            int? maxOutputTokens = null, float? temperature = null, bool expectJsonObject = false, CancellationToken ct = default)
        {
            CallCount++;
            return Task.FromResult(new AiGenerationResponse(
                true, Guid.NewGuid(),
                "- [Academic Tone]: Consider tightening passive constructions in paragraph one | Suggestion: Use active analytical phrasing.\n" +
                "- [Coherence]: Strengthen the transition into the methodology justification | Suggestion: Add a linking topic sentence.",
                "req_rev", modelOverride ?? "gpt-4o-mini", 250, 95, AiUsageMeasurementKind.Estimated, 0.0005m, null, 35,
                AiErrorCategory.None, null, DateTime.UtcNow));
        }
    }

    private sealed class FakeContextSvc : IResearchContextService
    {
        public Task<ResearchContextSnapshot> BuildSnapshotAsync(BuildResearchContextRequest request, CancellationToken ct = default)
        {
            var assembled = new AssembledResearchContext(
                request.WorkspaceId, "Phase 7C Study", request.Mode, request.RequestType, request.UserPrompt,
                request.UserPrompt, null, null, [], [], [], [], [], 100, 6000, false,
                AiProviderKind.OpenAi, "gpt-4o-mini", true, request.RetrievalMode, false, null, DateTime.UtcNow);
            return Task.FromResult(new ResearchContextSnapshot("rev_7c", assembled, []));
        }
        public string FormatReadablePreview(ResearchContextSnapshot snapshot) => "Starter Context Summary";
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

    private sealed class Harness
    {
        public required IDbContextFactory<ScholarDbContext> DbFactory { get; init; }
        public required CurrentUserContext UserContext { get; init; }
        public required ResearchDocumentService DocSvc { get; init; }
        public required UnifiedReferenceLibraryService RefLib { get; init; }
        public required DocumentCitationService CiteSvc { get; init; }
        public required DocumentVersionService VersionSvc { get; init; }
        public required ManuscriptReviewService ReviewSvc { get; init; }
        public required ResearchTraceabilityService TraceSvc { get; init; }
        public required FakeAiGen FakeAi { get; init; }
        public required WorkspaceStorageService Storage { get; init; }
    }

    private static Harness CreateHarness(IsolatedStorageScope scope)
    {
        Directory.CreateDirectory(scope.RootDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(scope.Paths.DatabaseFilePath)!);
        using (var db = scope.ContextFactory.CreateDbContext()) db.Database.Migrate();

        var userCtx = new CurrentUserContext();
        var policy = new FeatureAccessPolicy(userCtx);
        var storage = new WorkspaceStorageService(scope.Paths, NullLogger<WorkspaceStorageService>.Instance);
        var tplSvc = new DirectDbTemplateService(scope.ContextFactory);
        var docSvc = new ResearchDocumentService(scope.ContextFactory, userCtx, policy, tplSvc, storage, TimeProvider.System, NullLogger<ResearchDocumentService>.Instance);
        var refLib = new UnifiedReferenceLibraryService(scope.ContextFactory, userCtx, new ReferenceMetadataParser(), TimeProvider.System, NullLogger<UnifiedReferenceLibraryService>.Instance);
        var citeSvc = new DocumentCitationService(scope.ContextFactory, userCtx, refLib, new CitationFormattingEngine(), TimeProvider.System);
        var versionSvc = new DocumentVersionService(scope.ContextFactory, userCtx, docSvc, citeSvc, TimeProvider.System, NullLogger<DocumentVersionService>.Instance);
        var fakeAi = new FakeAiGen();
        var reviewSvc = new ManuscriptReviewService(scope.ContextFactory, userCtx, policy, citeSvc, new FakeContextSvc(), fakeAi, new FakeProviders(), TimeProvider.System, NullLogger<ManuscriptReviewService>.Instance);
        var traceSvc = new ResearchTraceabilityService(scope.ContextFactory, userCtx, TimeProvider.System);

        return new Harness
        {
            DbFactory = scope.ContextFactory,
            UserContext = userCtx,
            DocSvc = docSvc,
            RefLib = refLib,
            CiteSvc = citeSvc,
            VersionSvc = versionSvc,
            ReviewSvc = reviewSvc,
            TraceSvc = traceSvc,
            FakeAi = fakeAi,
            Storage = storage
        };
    }

    private static async Task<(Guid UserId, Guid WorkspaceId, ResearchDocumentDto Doc, Guid ObjectiveId, Guid QuestionId)> SeedWorkspaceAsync(Harness h, bool isGuest = false)
    {
        var now = DateTime.UtcNow;
        Guid userId;
        if (isGuest)
        {
            var transfer = new GuestWorkspaceTransferService(h.DbFactory, TimeProvider.System, NullLogger<GuestWorkspaceTransferService>.Instance);
            await transfer.EnsureGuestOwnerAccountAsync();
            userId = GuestIdentity.GuestOwnerId;
        }
        else
        {
            userId = Guid.NewGuid();
            await using var db = h.DbFactory.CreateDbContext();
            db.ResearcherAccounts.Add(new ResearcherAccount
            {
                Id = userId,
                NormalizedPhoneNumber = $"+23320{Random.Shared.Next(1000000, 9999999)}",
                CreatedUtc = now,
                UpdatedUtc = now
            });
            await db.SaveChangesAsync();
        }

        var wsId = Guid.NewGuid();
        var tplId = Guid.NewGuid();
        var objId = Guid.NewGuid();
        var qId = Guid.NewGuid();

        await using (var db = h.DbFactory.CreateDbContext())
        {
            db.Workspaces.Add(new Workspace
            {
                Id = wsId,
                OwnerResearcherId = userId,
                Title = "Offline Academic Writing Architecture",
                ShortDescription = "Phase 7C verification workspace",
                ResearchMode = ResearchMode.Hybrid,
                Status = WorkspaceStatus.Active,
                CreatedUtc = now,
                UpdatedUtc = now,
                LastOpenedUtc = now
            });

            var starter = new Domain.ResearchStarter.ResearchStarter
            {
                Id = Guid.NewGuid(),
                WorkspaceId = wsId,
                ProjectTitle = "Different Starter Title For Conflict Check",
                ProblemDescription = "Manual citation management is error-prone.",
                CreatedUtc = now,
                UpdatedUtc = now
            };
            starter.Objectives.Add(new ResearchObjective { Id = objId, ResearchStarterId = starter.Id, Statement = "Design a deterministic live citation engine.", DisplayOrder = 0 });
            starter.Questions.Add(new ResearchQuestion { Id = qId, ResearchStarterId = starter.Id, QuestionText = "How can inline citations update safely across styles?", DisplayOrder = 0 });
            db.ResearchStarters.Add(starter);

            db.ResearchTemplates.Add(new ResearchTemplate
            {
                Id = tplId,
                WorkspaceId = wsId,
                Name = "Software Thesis Template",
                Origin = TemplateOrigin.Manual,
                Status = TemplateStatus.Active,
                Revision = 1,
                CreatedUtc = now,
                UpdatedUtc = now
            });

            db.ResearchTemplateSections.AddRange(
                new ResearchTemplateSection { Id = Guid.NewGuid(), ResearchTemplateId = tplId, CustomNumberingPrefix = "1", Title = "Introduction", Classification = SectionClassification.Background, DisplayOrder = 0, NestingLevel = 0, IsOptional = false, CreatedUtc = now, UpdatedUtc = now },
                new ResearchTemplateSection { Id = Guid.NewGuid(), ResearchTemplateId = tplId, CustomNumberingPrefix = "2", Title = "Methodology", Classification = SectionClassification.Methodology, DisplayOrder = 1, NestingLevel = 0, IsOptional = false, CreatedUtc = now, UpdatedUtc = now },
                new ResearchTemplateSection { Id = Guid.NewGuid(), ResearchTemplateId = tplId, CustomNumberingPrefix = "A", Title = "Appendix A", Classification = SectionClassification.Appendix, DisplayOrder = 2, NestingLevel = 0, IsOptional = true, CreatedUtc = now, UpdatedUtc = now }
            );
            await db.SaveChangesAsync();
        }

        await h.Storage.EnsureWorkspaceDirectoriesAsync(userId, wsId);
        if (isGuest) h.UserContext.EnterGuestMode();
        else h.UserContext.SetAuthenticated(userId, "+233201112222", "Dr. Ama Mensah", "AM", null, Guid.NewGuid());

        var doc = await h.DocSvc.GetOrInitializeForWorkspaceAsync(wsId);
        return (userId, wsId, doc, objId, qId);
    }

    [Fact]
    public async Task LiveInlineCitationReRendering_UpdatesInlineRunsOnStyleChange_AndMetadataUpdate_WithoutRewritingProse()
    {
        using var scope = new IsolatedStorageScope();
        var h = CreateHarness(scope);
        var (_, wsId, doc, _, _) = await SeedWorkspaceAsync(h);
        var sec1 = doc.Sections[0];

        var ref1 = await h.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            wsId, null, "Deterministic Citation Anchors", AcademicSourceType.JournalArticle,
            [new ReferenceAuthorInput("Ama Mensah", "Mensah", "Ama")], PublicationYear: 2024, JournalOrConference: "IEEE Software"));

        var anchors = await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(wsId, sec1.Id, [ref1.Id]));
        var anchor = anchors.Single();
        Assert.Equal("[1]", anchor.FormattedInTextLabel);

        // Save structured section content containing a live CitationAnchorId run alongside prose
        await h.DocSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            wsId, sec1.Id,
            new StructuredSectionContent(1,
            [
                new StructuredBlock("paragraph", "Left", Runs:
                [
                    new StructuredInlineRun("As demonstrated by "),
                    new StructuredInlineRun("[1]", CitationAnchorId: anchor.Id),
                    new StructuredInlineRun(", structured anchors survive style switching.")
                ])
            ]),
            "As demonstrated by [1], structured anchors survive style switching.", 1));

        // Switch from IEEE to APA 7th -> inline run MUST automatically update to (Mensah, 2024)!
        await h.CiteSvc.SetDocumentCitationStyleAsync(wsId, CitationStyleOption.APA);
        var afterApa = await h.DocSvc.GetSectionAsync(wsId, sec1.Id);
        Assert.Equal("As demonstrated by (Mensah, 2024), structured anchors survive style switching.", afterApa!.PlainTextSnapshot);
        Assert.Equal(anchor.Id, afterApa.Content.Blocks[0].Runs![1].CitationAnchorId);

        // Update reference year to 2025 & refresh -> inline run updates to (Mensah, 2025)!
        await h.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            wsId, ref1.Id, "Deterministic Citation Anchors", AcademicSourceType.JournalArticle,
            [new ReferenceAuthorInput("Ama Mensah", "Mensah", "Ama")], PublicationYear: 2025, JournalOrConference: "IEEE Software"));
        var updatedCount = await h.CiteSvc.RefreshInlineCitationsAsync(wsId);
        Assert.Equal(1, updatedCount);

        var afterMeta = await h.DocSvc.GetSectionAsync(wsId, sec1.Id);
        Assert.Contains("(Mensah, 2025)", afterMeta!.PlainTextSnapshot);
    }

    [Fact]
    public async Task DocumentVersionHistory_CheckpointDiffRestore_PreservesHistory_ValidatesCitations_AndProtectsCheckpoints()
    {
        using var scope = new IsolatedStorageScope();
        var h = CreateHarness(scope);
        var (_, wsId, doc, _, _) = await SeedWorkspaceAsync(h);
        var sec1 = doc.Sections[0];

        var ref1 = await h.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            wsId, null, "Historical Source", AcademicSourceType.JournalArticle,
            [new ReferenceAuthorInput("Kwame Boateng", "Boateng", "Kwame")], PublicationYear: 2023));
        var insertedV1 = await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(wsId, sec1.Id, [ref1.Id]));

        await h.DocSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            wsId, sec1.Id,
            new StructuredSectionContent(1, [new StructuredBlock("paragraph", "Left", Runs: [
                new StructuredInlineRun("Version one original prose "),
                new StructuredInlineRun(insertedV1[0].FormattedInTextLabel, CitationAnchorId: insertedV1[0].Id),
                new StructuredInlineRun(".")
            ])]),
            "Version one original prose.", 1));

        // 1. Manual protected checkpoint
        var cp1 = await h.VersionSvc.CreateCheckpointAsync(new CreateDocumentVersionRequest(
            wsId, sec1.Id, DocumentVersionScope.Section, DocumentVersionReason.ManualCheckpoint, "V1 Baseline", IsProtected: true));
        Assert.True(cp1.IsProtected);

        // 2. Edit section & verify diff comparison
        await h.DocSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            wsId, sec1.Id,
            new StructuredSectionContent(1, [new StructuredBlock("paragraph", "Left", Runs: [new StructuredInlineRun("Version two modified prose.")])]),
            "Version two modified prose.", 2));

        var diff = await h.VersionSvc.CompareWithCurrentAsync(wsId, cp1.Id);
        Assert.True(diff.AddedLinesCount >= 1);
        Assert.True(diff.RemovedLinesCount >= 1);

        // 3. Delete cited reference before restoring -> historical citation MUST be preserved as unresolved (never silently discarded!)
        await h.RefLib.DeleteReferenceAsync(wsId, ref1.Id, forceDeleteCited: true);

        var restore = await h.VersionSvc.RestoreSectionVersionAsync(wsId, cp1.Id);
        Assert.True(restore.Succeeded);
        Assert.Equal(1, restore.UnresolvedHistoricalCitationsCount);
        Assert.NotEmpty(restore.Warnings);

        var restoredSec = await h.DocSvc.GetSectionAsync(wsId, sec1.Id);
        Assert.Equal("Version one original prose [Broken Citation].", restoredSec!.PlainTextSnapshot);

        // Intervening history preserved (V1 Baseline + PreRestoreBackup + RestoredVersion = 3 versions)
        var allVersions = await h.VersionSvc.ListVersionsAsync(wsId, sec1.Id);
        Assert.True(allVersions.Count >= 3);

        // 4. Retention policy prunes unprotected auto-versions while NEVER deleting protected manual checkpoints!
        var pruned = await h.VersionSvc.ApplyRetentionPolicyAsync(wsId, maxUnprotectedVersionsToKeep: 1);
        Assert.True(pruned >= 1);
        var remaining = await h.VersionSvc.ListVersionsAsync(wsId, sec1.Id);
        Assert.Contains(remaining, v => v.Id == cp1.Id && v.IsProtected);
    }

    [Fact]
    public async Task ManuscriptReview_OfflineChecks_OutdatedFlagging_AiReview_AndGuestRestrictions()
    {
        using var scope = new IsolatedStorageScope();
        var h = CreateHarness(scope);
        var (_, wsId, doc, _, _) = await SeedWorkspaceAsync(h);
        var sec1 = doc.Sections[0];

        // Write text with undefined acronym (QXZR x2) and repeated sentence; leave sec2 empty (required) and Appendix A empty (optional)
        var text = "The QXZR engine processes software research artifacts reliably across local desktop nodes. " +
                   "The QXZR engine processes software research artifacts reliably across local desktop nodes. " +
                   "This architecture demonstrates deterministic offline validation.";
        await h.DocSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            wsId, sec1.Id,
            new StructuredSectionContent(1, [new StructuredBlock("paragraph", "Left", Runs: [new StructuredInlineRun(text)])]),
            text, 1));

        // 1. Offline deterministic review (0 AI credits)
        var review = await h.ReviewSvc.RunOfflineReviewAsync(wsId, ManuscriptReviewScope.FullManuscript);
        Assert.Equal(0, h.FakeAi.CallCount);
        Assert.Contains(review.Findings, f => f.Category == "Empty Required Section" && f.SectionHeading.Contains("Methodology"));
        Assert.DoesNotContain(review.Findings, f => f.Category == "Empty Required Section" && f.SectionHeading.Contains("Appendix A")); // Optional excluded!
        Assert.Contains(review.Findings, f => f.Category == "Undefined Abbreviation" && f.Explanation.Contains("QXZR"));
        Assert.Contains(review.Findings, f => f.Category == "Excessive Repetition");
        Assert.Contains(review.Findings, f => f.Category == "Conflicting Project Title");
        Assert.Contains(review.Findings, f => f.Category == "Objective Coverage Gap");

        // 2. Editing sec1 automatically flags open sec1 findings as Outdated!
        await h.DocSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            wsId, sec1.Id,
            new StructuredSectionContent(1, [new StructuredBlock("paragraph", "Left", Runs: [new StructuredInlineRun("Revised clean academic prose.")])]),
            "Revised clean academic prose.", 2));

        var afterEdit = await h.ReviewSvc.ListFindingsAsync(wsId);
        Assert.Contains(afterEdit, f => f.SectionId == sec1.Id && f.IsPotentiallyOutdated);

        // 3. Resolve & dismiss finding workflow
        var firstFinding = afterEdit.First();
        var resolved = await h.ReviewSvc.MarkFindingResolvedAsync(wsId, firstFinding.Id);
        Assert.Equal(ReviewFindingStatus.Resolved, resolved.Status);

        // 4. Optional AI review adds non-destructive recommendations without altering manuscript text
        var aiReview = await h.ReviewSvc.RunAiReviewAsync(new RunAiManuscriptReviewRequest(
            wsId, sec1.Id, ManuscriptReviewScope.Section, UserAuthorizedExternalTransmission: true));
        Assert.Equal(1, h.FakeAi.CallCount);
        Assert.Contains(aiReview.Findings, f => f.DetectionMethod == ReviewDetectionMethod.AiRecommendation);
        Assert.Equal("Revised clean academic prose.", (await h.DocSvc.GetSectionAsync(wsId, sec1.Id))!.PlainTextSnapshot);

        // 5. Guest Mode is blocked from AI review with exact message
        h.UserContext.EnterGuestMode();
        var ex = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            h.ReviewSvc.RunAiReviewAsync(new RunAiManuscriptReviewRequest(wsId, sec1.Id, ManuscriptReviewScope.Section, true)));
        Assert.Equal(FeatureAccessPolicy.GuestAiRestrictionMessage, ex.Message);
    }

    [Fact]
    public async Task TraceabilityProgressAndGuestTransfer_CalculateRealMetrics_AndPreserveDataOnTransfer()
    {
        using var scope = new IsolatedStorageScope();
        var h = CreateHarness(scope);
        var (_, guestWsId, doc, objId, qId) = await SeedWorkspaceAsync(h, isGuest: true);
        var sec1 = doc.Sections[0];

        // Guest can run offline review, create traceability links, and create version checkpoints
        var guestRef = await h.RefLib.SaveReferenceAsync(new SaveReferenceRequest(
            guestWsId, null, "Guest Software Study", AcademicSourceType.JournalArticle,
            [new ReferenceAuthorInput("Efua Darko", "Darko", "Efua")], PublicationYear: 2025));
        var insertedGuest = await h.CiteSvc.InsertCitationGroupAsync(new InsertDocumentCitationRequest(guestWsId, sec1.Id, [guestRef.Id]));

        await h.DocSvc.SaveSectionContentAsync(new SaveSectionContentRequest(
            guestWsId, sec1.Id,
            new StructuredSectionContent(1, [new StructuredBlock("paragraph", "Left", Runs: [
                new StructuredInlineRun("Guest written introduction text "),
                new StructuredInlineRun(insertedGuest[0].FormattedInTextLabel, CitationAnchorId: insertedGuest[0].Id),
                new StructuredInlineRun(".")
            ])]),
            "Guest written introduction text.", 1, SectionCompletionStatus.DraftComplete));

        await h.TraceSvc.SaveLinkAsync(new SaveTraceabilityLinkRequest(
            guestWsId, null, objId, qId, sec1.Id, guestRef.Id, RequirementLabel: "FR-01 Live Citations"));
        await h.VersionSvc.CreateCheckpointAsync(new CreateDocumentVersionRequest(
            guestWsId, sec1.Id, DocumentVersionScope.Section, DocumentVersionReason.ManualCheckpoint, "Guest Checkpoint"));

        var progress = await h.TraceSvc.GetDocumentProgressAsync(guestWsId);
        Assert.Equal(2, progress.RequiredSectionsCount); // Intro + Methodology (Appendix A is optional!)
        Assert.Equal(1, progress.OptionalSectionsCount);
        Assert.Equal(1, progress.CompletedRequiredSectionsCount);
        Assert.Equal(1, progress.EmptyRequiredSectionsCount);
        Assert.Equal(1, progress.CitedReferencesCount);
        Assert.Equal(1, progress.TotalObjectivesCount);
        Assert.Equal(1, progress.CoveredObjectivesCount);

        // Transfer guest workspace to a newly registered Starter researcher -> versions & traceability links survive!
        var starterId = Guid.NewGuid();
        await using (var db = h.DbFactory.CreateDbContext())
        {
            db.ResearcherAccounts.Add(new ResearcherAccount { Id = starterId, NormalizedPhoneNumber = "+233241234567", CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        var transfer = new GuestWorkspaceTransferService(h.DbFactory, TimeProvider.System, NullLogger<GuestWorkspaceTransferService>.Instance);
        await transfer.TransferGuestWorkspacesToResearcherAsync(starterId);

        h.UserContext.SetAuthenticated(starterId, "+233241234567", "Kwame Boateng", "KB", null, Guid.NewGuid());
        Assert.Single(await h.TraceSvc.ListMatrixAsync(guestWsId));
        Assert.Single(await h.VersionSvc.ListVersionsAsync(guestWsId, sec1.Id));

        // Locked session & another researcher are strictly blocked
        h.UserContext.SetLocked(true);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.TraceSvc.GetDocumentProgressAsync(guestWsId));
        h.UserContext.SetLocked(false);

        h.UserContext.SetAuthenticated(Guid.NewGuid(), "+233209999999", "Other", "OT", null, Guid.NewGuid());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.VersionSvc.ListVersionsAsync(guestWsId));
    }
}
