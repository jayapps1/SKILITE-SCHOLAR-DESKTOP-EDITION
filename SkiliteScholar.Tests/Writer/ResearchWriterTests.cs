using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Assistant;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Infrastructure.Writer;
using SkiliteScholar.Tests.Helpers;
using Xunit;

namespace SkiliteScholar.Tests.Writer;

public sealed class ResearchWriterTests
{
    private sealed class DirectDbTemplateService(IDbContextFactory<ScholarDbContext> dbFactory) : IResearchTemplateService
    {
        public async Task<ResearchTemplateDto?> GetActiveForWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken = default)
        {
            await using var db = await dbFactory.CreateDbContextAsync(cancellationToken);
            var tpl = await db.ResearchTemplates
                .AsNoTracking()
                .Include(t => t.Sections)
                .FirstOrDefaultAsync(t => t.WorkspaceId == workspaceId && t.Status == TemplateStatus.Active, cancellationToken);
            if (tpl is null) return null;

            var sections = tpl.Sections
                .OrderBy(s => s.DisplayOrder)
                .Select(s => new TemplateSectionDto(
                    s.Id,
                    s.ParentSectionId,
                    s.Title,
                    s.CustomNumberingPrefix ?? string.Empty,
                    string.IsNullOrWhiteSpace(s.CustomNumberingPrefix) ? s.Title : $"{s.CustomNumberingPrefix} {s.Title}",
                    s.Classification,
                    s.DisplayOrder,
                    s.NestingLevel,
                    s.IsOptional,
                    s.IsNumbered,
                    s.CustomNumberingPrefix,
                    SectionGuidanceDto.Empty,
                    []))
                .ToList();

            return new ResearchTemplateDto(
                tpl.Id, tpl.WorkspaceId, tpl.Name, tpl.Description, tpl.Origin, tpl.Status,
                tpl.OriginalFileName, tpl.StoredFileName, tpl.FileContentHash, tpl.ImportWarningsSummary,
                tpl.Revision, tpl.ConcurrencyVersion, false, tpl.CreatedUtc, tpl.UpdatedUtc, tpl.ActivatedUtc,
                TemplateFormattingDto.Default, sections, []);
        }

        public Task<IReadOnlyList<ResearchTemplateSummaryDto>> ListForWorkspaceAsync(Guid workspaceId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto?> GetByIdAsync(Guid workspaceId, Guid templateId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> CreateFromBuiltInAsync(Guid workspaceId, bool activateImmediately = false, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> CreateManualDraftAsync(Guid workspaceId, string name, string? description, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> SaveImportedTemplateAsync(Guid workspaceId, CommitDocxImportRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> SaveTemplateAsync(Guid workspaceId, Guid templateId, SaveResearchTemplateRequest request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> DuplicateTemplateAsync(Guid workspaceId, Guid templateId, string? newName = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> ActivateTemplateAsync(Guid workspaceId, Guid templateId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> ArchiveTemplateAsync(Guid workspaceId, Guid templateId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ResearchTemplateDto> RestoreArchivedToDraftAsync(Guid workspaceId, Guid templateId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DeleteInactiveTemplateAsync(Guid workspaceId, Guid templateId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static (IDbContextFactory<ScholarDbContext> DbFactory, CurrentUserContext UserContext, FeatureAccessPolicy Policy, WorkspaceStorageService Storage, ResearchDocumentService Service) CreateHarness(IsolatedStorageScope scope)
    {
        Directory.CreateDirectory(scope.RootDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(scope.Paths.DatabaseFilePath)!);
        using (var db = scope.ContextFactory.CreateDbContext())
        {
            db.Database.Migrate();
        }

        var userCtx = new CurrentUserContext();
        var policy = new FeatureAccessPolicy(userCtx);
        var storage = new WorkspaceStorageService(scope.Paths, NullLogger<WorkspaceStorageService>.Instance);
        var templateService = new DirectDbTemplateService(scope.ContextFactory);
        var service = new ResearchDocumentService(
            scope.ContextFactory,
            userCtx,
            policy,
            templateService,
            storage,
            TimeProvider.System,
            NullLogger<ResearchDocumentService>.Instance);
        return (scope.ContextFactory, userCtx, policy, storage, service);
    }

    private static async Task<(ResearcherAccount User, Workspace Workspace, ResearchTemplate Template, List<ResearchTemplateSection> Sections)> SeedWorkspaceWithTemplateAsync(
        IDbContextFactory<ScholarDbContext> dbFactory,
        WorkspaceStorageService storage,
        bool isGuest = false)
    {
        await using var db = dbFactory.CreateDbContext();
        var now = DateTime.UtcNow;

        ResearcherAccount user;
        Guid ownerId;
        if (isGuest)
        {
            var transfer = new GuestWorkspaceTransferService(dbFactory, TimeProvider.System, NullLogger<GuestWorkspaceTransferService>.Instance);
            await transfer.EnsureGuestOwnerAccountAsync();
            ownerId = GuestIdentity.GuestOwnerId;
            user = await db.ResearcherAccounts.SingleAsync(r => r.Id == ownerId);
        }
        else
        {
            ownerId = Guid.NewGuid();
            user = new ResearcherAccount
            {
                Id = ownerId,
                NormalizedPhoneNumber = $"+23320{Random.Shared.Next(1000000, 9999999)}",
                CreatedUtc = now,
                UpdatedUtc = now
            };
            db.ResearcherAccounts.Add(user);
        }

        var ws = new Workspace
        {
            Id = Guid.NewGuid(),
            OwnerResearcherId = ownerId,
            Title = "Distributed Academic Search Engine",
            ShortDescription = "Software engineering research project",
            ResearchMode = ResearchMode.Hybrid,
            Status = WorkspaceStatus.Active,
            CreatedUtc = now,
            UpdatedUtc = now,
            LastOpenedUtc = now
        };
        db.Workspaces.Add(ws);
        await storage.EnsureWorkspaceDirectoriesAsync(ownerId, ws.Id);

        var tplId = Guid.NewGuid();
        var ch1Id = Guid.NewGuid();
        var sec11Id = Guid.NewGuid();
        var sec12Id = Guid.NewGuid();
        var refId = Guid.NewGuid();

        var tpl = new ResearchTemplate
        {
            Id = tplId,
            WorkspaceId = ws.Id,
            Name = "Custom Institutional Software Engineering Template",
            Origin = TemplateOrigin.ImportedPdf,
            Status = TemplateStatus.Active,
            Revision = 1,
            CreatedUtc = now,
            UpdatedUtc = now
        };

        var sections = new List<ResearchTemplateSection>
        {
            new() { Id = Guid.NewGuid(), ResearchTemplateId = tplId, IsNumbered = false, Title = "Abstract", Classification = SectionClassification.PreliminaryPage, DisplayOrder = 0, NestingLevel = 0, CreatedUtc = now, UpdatedUtc = now },
            new() { Id = ch1Id, ResearchTemplateId = tplId, CustomNumberingPrefix = "1", Title = "Introduction", Classification = SectionClassification.Chapter, DisplayOrder = 1, NestingLevel = 0, CreatedUtc = now, UpdatedUtc = now },
            new() { Id = sec11Id, ResearchTemplateId = tplId, ParentSectionId = ch1Id, CustomNumberingPrefix = "1.1", Title = "Background of the Study", Classification = SectionClassification.Background, DisplayOrder = 2, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
            new() { Id = sec12Id, ResearchTemplateId = tplId, ParentSectionId = ch1Id, CustomNumberingPrefix = "1.2", Title = "Problem Statement", Classification = SectionClassification.ProblemStatement, DisplayOrder = 3, NestingLevel = 1, CreatedUtc = now, UpdatedUtc = now },
            new() { Id = refId, ResearchTemplateId = tplId, IsNumbered = false, Title = "References", Classification = SectionClassification.References, DisplayOrder = 4, NestingLevel = 0, CreatedUtc = now, UpdatedUtc = now }
        };

        db.ResearchTemplates.Add(tpl);
        db.ResearchTemplateSections.AddRange(sections);
        await db.SaveChangesAsync();

        return (user, ws, tpl, sections);
    }

    private static void SignInUser(CurrentUserContext userCtx, Guid id, string phone, string displayName) =>
        userCtx.SetAuthenticated(id, phone, displayName, "AM", null, Guid.NewGuid());

    [Fact]
    public async Task Document_InitializesFromActiveTemplate_PreservesNestedHierarchy_AndPersistsStructuredContent()
    {
        using var scope = new IsolatedStorageScope();
        var (dbFactory, userCtx, _, storage, service) = CreateHarness(scope);
        var (user, ws, tpl, _) = await SeedWorkspaceWithTemplateAsync(dbFactory, storage);
        SignInUser(userCtx, user.Id, user.NormalizedPhoneNumber, "Dr. Ama Mensah");

        var doc = await service.GetOrInitializeForWorkspaceAsync(ws.Id);

        Assert.Equal(ws.Title, doc.Title);
        Assert.Equal(tpl.Id, doc.ActiveTemplateId);
        Assert.Equal(tpl.Revision, doc.ActiveTemplateRevision);
        Assert.Equal(5, doc.Sections.Count);
        Assert.False(doc.HasTemplateUpdateAvailable);

        var ch1 = doc.Sections.Single(s => s.Title == "Introduction");
        var sec11 = doc.Sections.Single(s => s.Title == "Background of the Study");
        Assert.Equal(ch1.Id, sec11.ParentSectionId);
        Assert.Equal("1.1", sec11.DisplayNumber);

        // Save structured rich-text content (heading, bold/italic runs, bullet list, table)
        var content = new StructuredSectionContent(1,
        [
            new StructuredBlock("heading2", "Left", Runs: [new StructuredInlineRun("Research Context", Bold: true)]),
            new StructuredBlock("paragraph", "Justify", Runs:
            [
                new StructuredInlineRun("Modern software engineering teams require "),
                new StructuredInlineRun("reproducible", Italic: true),
                new StructuredInlineRun(" academic documentation.")
            ]),
            new StructuredBlock("bullet_list", "Left", ListItems:
            [
                [new StructuredInlineRun("Offline persistence")],
                [new StructuredInlineRun("Template fidelity")]
            ]),
            new StructuredBlock("table", "Left", TableRows:
            [
                new StructuredTableRow(["Metric", "Target"]),
                new StructuredTableRow(["Latency", "< 50ms"])
            ])
        ]);

        var plain = "Research Context\nModern software engineering teams require reproducible academic documentation.\nOffline persistence\nTemplate fidelity";
        var saved = await service.SaveSectionContentAsync(new SaveSectionContentRequest(ws.Id, sec11.Id, content, plain, ExpectedConcurrencyVersion: 1));

        Assert.Equal(2, saved.NewConcurrencyVersion);
        Assert.True(saved.SectionWordCount >= 14);
        Assert.Equal(saved.SectionWordCount, saved.DocumentTotalWordCount);

        // Reload and verify structured content + auto-transition to InProgress persisted to SQLite
        var reloaded = await service.GetSectionAsync(ws.Id, sec11.Id);
        Assert.NotNull(reloaded);
        Assert.Equal(SectionCompletionStatus.InProgress, reloaded.CompletionStatus);
        Assert.Equal(4, reloaded.Content.Blocks.Count);
        Assert.Equal("table", reloaded.Content.Blocks[3].BlockType);
        Assert.Equal(2, reloaded.Content.Blocks[3].TableRows!.Count);
    }

    [Fact]
    public async Task TemplateSync_PreservesWrittenContentOnRename_AndRequiresConfirmationToArchiveRemovedContent()
    {
        using var scope = new IsolatedStorageScope();
        var (dbFactory, userCtx, _, storage, service) = CreateHarness(scope);
        var (user, ws, tpl, _) = await SeedWorkspaceWithTemplateAsync(dbFactory, storage);
        SignInUser(userCtx, user.Id, user.NormalizedPhoneNumber, "Dr. Ama Mensah");

        var doc = await service.GetOrInitializeForWorkspaceAsync(ws.Id);
        var bgSec = doc.Sections.Single(s => s.Title == "Background of the Study");
        var probSec = doc.Sections.Single(s => s.Title == "Problem Statement");

        // Write prose into both sections
        await service.SaveSectionContentAsync(new SaveSectionContentRequest(
            ws.Id, bgSec.Id,
            new StructuredSectionContent(1, [new StructuredBlock("paragraph", "Left", Runs: [new StructuredInlineRun("Preserved background prose.")])]),
            "Preserved background prose.", 1));

        await service.SaveSectionContentAsync(new SaveSectionContentRequest(
            ws.Id, probSec.Id,
            new StructuredSectionContent(1, [new StructuredBlock("paragraph", "Left", Runs: [new StructuredInlineRun("Important problem statement text.")])]),
            "Important problem statement text.", 1));

        // Modify the active template: rename Background, remove Problem Statement, add Methodology, bump revision
        await using (var db = dbFactory.CreateDbContext())
        {
            var dbTpl = await db.ResearchTemplates.Include(t => t.Sections).SingleAsync(t => t.Id == tpl.Id);
            dbTpl.Sections.Single(s => s.Title == "Background of the Study").Title = "Study Context and Background";
            var removed = dbTpl.Sections.Single(s => s.Title == "Problem Statement");
            db.ResearchTemplateSections.Remove(removed);
            db.ResearchTemplateSections.Add(new ResearchTemplateSection
            {
                Id = Guid.NewGuid(),
                ResearchTemplateId = tpl.Id,
                CustomNumberingPrefix = "2",
                Title = "Research Methodology",
                Classification = SectionClassification.Methodology,
                DisplayOrder = 5,
                NestingLevel = 0,
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow
            });
            dbTpl.Revision = 2;
            await db.SaveChangesAsync();
        }

        // Preview detects the removed section with written content
        var preview = await service.PreviewTemplateSyncAsync(ws.Id);
        Assert.True(preview.HasChanges);
        Assert.Equal(1, preview.SectionsToAdd);
        Assert.Equal(1, preview.SectionsToRenameOrReorder);
        Assert.Equal(1, preview.SectionsToArchiveWithContent);
        Assert.Contains("Problem Statement", preview.AffectedRemovedSectionTitles);

        // Unconfirmed sync MUST be rejected to prevent silent content loss
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SyncWithActiveTemplateAsync(ws.Id, confirmArchiveRemovedSections: false));

        // Confirmed sync renames Background (keeping prose), adds Methodology, and archives Problem Statement (keeping prose)
        var synced = await service.SyncWithActiveTemplateAsync(ws.Id, confirmArchiveRemovedSections: true);
        Assert.Equal(2, synced.ActiveTemplateRevision);
        Assert.Contains(synced.Sections, s => s.Title == "Study Context and Background" && !s.IsArchivedByTemplateSync);
        Assert.Contains(synced.Sections, s => s.Title == "Research Methodology" && !s.IsArchivedByTemplateSync);

        var archivedProb = synced.Sections.Single(s => s.Id == probSec.Id);
        Assert.True(archivedProb.IsArchivedByTemplateSync);

        var bgDetail = await service.GetSectionAsync(ws.Id, bgSec.Id);
        var probDetail = await service.GetSectionAsync(ws.Id, probSec.Id);
        Assert.Equal("Preserved background prose.", bgDetail!.PlainTextSnapshot);
        Assert.Equal("Important problem statement text.", probDetail!.PlainTextSnapshot);
    }

    [Fact]
    public async Task SavedAiDraft_AppendAndConfirmedReplace_PreserveCitationProvenance_AndBridgeContextWorks()
    {
        using var scope = new IsolatedStorageScope();
        var (dbFactory, userCtx, _, storage, service) = CreateHarness(scope);
        var (user, ws, _, _) = await SeedWorkspaceWithTemplateAsync(dbFactory, storage);
        SignInUser(userCtx, user.Id, user.NormalizedPhoneNumber, "Dr. Ama Mensah");

        var doc = await service.GetOrInitializeForWorkspaceAsync(ws.Id);
        var intro = doc.Sections.Single(s => s.Title == "Introduction");

        await service.SaveSectionContentAsync(new SaveSectionContentRequest(
            ws.Id, intro.Id,
            new StructuredSectionContent(1, [new StructuredBlock("paragraph", "Left", Runs: [new StructuredInlineRun("Initial manual paragraph.")])]),
            "Initial manual paragraph.", 1));

        var draftId = Guid.NewGuid();
        await using (var db = dbFactory.CreateDbContext())
        {
            db.SavedResearchDrafts.Add(new SavedResearchDraft
            {
                Id = draftId,
                WorkspaceId = ws.Id,
                ResearcherId = user.Id,
                Title = "Grounded Introduction Draft",
                Content = "AI-assisted literature synthesis citing [E1] and [E2].",
                ProvisionalCitationsSummary = "[E1] Mensah (2024); [E2] Boateng (2025)",
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        // Append keeps manual paragraph + adds draft + records provenance
        var appended = await service.InsertSavedDraftAsync(new InsertSavedDraftRequest(
            ws.Id, intro.Id, draftId, DraftInsertionMode.AppendToSection, ConfirmedReplaceOverwrite: false));
        Assert.Contains("Initial manual paragraph.", appended.PlainTextSnapshot);
        Assert.Contains("AI-assisted literature synthesis", appended.PlainTextSnapshot);
        Assert.Single(appended.CitationProvenance);
        Assert.Equal("[E1] Mensah (2024); [E2] Boateng (2025)", appended.CitationProvenance[0].CitationsJson);

        // Unconfirmed replace is rejected
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.InsertSavedDraftAsync(new InsertSavedDraftRequest(
                ws.Id, intro.Id, draftId, DraftInsertionMode.ReplaceSection, ConfirmedReplaceOverwrite: false)));

        // Confirmed replace overwrites safely and retains provenance
        var replaced = await service.InsertSavedDraftAsync(new InsertSavedDraftRequest(
            ws.Id, intro.Id, draftId, DraftInsertionMode.ReplaceSection, ConfirmedReplaceOverwrite: true));
        Assert.DoesNotContain("Initial manual paragraph.", replaced.PlainTextSnapshot);
        Assert.Contains("AI-assisted literature synthesis", replaced.PlainTextSnapshot);

        // Phase 7B AI extension point exposes section context cleanly
        var bridge = await service.BuildSectionBridgeContextAsync(ws.Id, intro.Id);
        Assert.NotNull(bridge);
        Assert.Equal(intro.Id, bridge.SectionId);
        Assert.NotEmpty(bridge.ExistingCitations);
    }

    [Fact]
    public async Task CrashRecoverySnapshot_AndOptimisticConcurrency_WorkCorrectly()
    {
        using var scope = new IsolatedStorageScope();
        var (dbFactory, userCtx, _, storage, service) = CreateHarness(scope);
        var (user, ws, _, _) = await SeedWorkspaceWithTemplateAsync(dbFactory, storage);
        SignInUser(userCtx, user.Id, user.NormalizedPhoneNumber, "Dr. Ama Mensah");

        var doc = await service.GetOrInitializeForWorkspaceAsync(ws.Id);
        var sec = doc.Sections.First();

        // Capture a crash recovery snapshot
        var snapContent = new StructuredSectionContent(1, [new StructuredBlock("paragraph", "Left", Runs: [new StructuredInlineRun("Recovered draft after sudden shutdown.")])]);
        await service.SaveRecoverySnapshotAsync(ws.Id, sec.Id, snapContent, "Recovered draft after sudden shutdown.");

        var pending = await service.GetPendingRecoverySnapshotsAsync(ws.Id);
        Assert.Single(pending);
        Assert.Equal(5, pending[0].WordCount);

        // Optimistic concurrency rejects stale version
        await Assert.ThrowsAsync<DocumentConcurrencyException>(() =>
            service.SaveSectionContentAsync(new SaveSectionContentRequest(ws.Id, sec.Id, snapContent, "Recovered draft after sudden shutdown.", ExpectedConcurrencyVersion: 99)));

        // Valid save commits and clears pending recovery snapshot
        await service.SaveSectionContentAsync(new SaveSectionContentRequest(ws.Id, sec.Id, snapContent, "Recovered draft after sudden shutdown.", ExpectedConcurrencyVersion: 1));
        Assert.Empty(await service.GetPendingRecoverySnapshotsAsync(ws.Id));
    }

    [Fact]
    public async Task GuestMode_AllowsManualWriting_BlocksAiDraftInsertion_AndPreservesDocumentOnGuestTransfer()
    {
        using var scope = new IsolatedStorageScope();
        var (dbFactory, userCtx, _, storage, service) = CreateHarness(scope);
        var (_, guestWs, _, _) = await SeedWorkspaceWithTemplateAsync(dbFactory, storage, isGuest: true);
        userCtx.EnterGuestMode();

        // Guest can initialize and manually write & save
        var doc = await service.GetOrInitializeForWorkspaceAsync(guestWs.Id);
        var sec = doc.Sections.First();
        var manual = new StructuredSectionContent(1, [new StructuredBlock("paragraph", "Left", Runs: [new StructuredInlineRun("Offline guest research abstract.")])]);
        var saved = await service.SaveSectionContentAsync(new SaveSectionContentRequest(guestWs.Id, sec.Id, manual, "Offline guest research abstract.", 1));
        Assert.Equal(4, saved.SectionWordCount);

        // Guest cannot insert AI drafts
        var ex = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.InsertSavedDraftAsync(new InsertSavedDraftRequest(guestWs.Id, sec.Id, Guid.NewGuid(), DraftInsertionMode.AppendToSection)));
        Assert.Equal(FeatureAccessPolicy.GuestAiRestrictionMessage, ex.Message);

        // Transfer guest workspace to a newly registered Starter researcher
        var starterId = Guid.NewGuid();
        await using (var db = dbFactory.CreateDbContext())
        {
            db.ResearcherAccounts.Add(new ResearcherAccount
            {
                Id = starterId,
                NormalizedPhoneNumber = "+233241234567",
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        var transfer = new GuestWorkspaceTransferService(dbFactory, TimeProvider.System, NullLogger<GuestWorkspaceTransferService>.Instance);
        var transferred = await transfer.TransferGuestWorkspacesToResearcherAsync(starterId);
        Assert.Equal(1, transferred.TransferredCount);

        // Sign in as the Starter researcher and verify written ResearchDocument was preserved
        SignInUser(userCtx, starterId, "+233241234567", "Kwame Boateng");
        var starterDetail = await service.GetSectionAsync(guestWs.Id, sec.Id);
        Assert.NotNull(starterDetail);
        Assert.Equal("Offline guest research abstract.", starterDetail.PlainTextSnapshot);
    }

    [Fact]
    public async Task SecurityAndLifecycle_EnforcesOwnership_ArchivedReadOnly_LockedSession_AndImageValidation()
    {
        using var scope = new IsolatedStorageScope();
        var (dbFactory, userCtx, _, storage, service) = CreateHarness(scope);
        var (owner, ws, _, _) = await SeedWorkspaceWithTemplateAsync(dbFactory, storage);
        SignInUser(userCtx, owner.Id, owner.NormalizedPhoneNumber, "Dr. Ama Mensah");

        var doc = await service.GetOrInitializeForWorkspaceAsync(ws.Id);
        var sec = doc.Sections.First();

        // Image validation: disguised text file with .png extension must be rejected
        var fakePng = Path.Combine(scope.RootDirectory, "fake.png");
        await File.WriteAllTextAsync(fakePng, "NOT A REAL PNG FILE");
        var invalidImg = await service.ImportValidatedImageAssetAsync(ws.Id, fakePng);
        Assert.False(invalidImg.Succeeded);

        // Image validation: valid PNG magic bytes must succeed and copy to WriterImages
        var validPng = Path.Combine(scope.RootDirectory, "diagram.png");
        await File.WriteAllBytesAsync(validPng, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00]);
        var importedImg = await service.ImportValidatedImageAssetAsync(ws.Id, validPng);
        Assert.True(importedImg.Succeeded);
        Assert.True(File.Exists(importedImg.FullFilePath));

        // Another researcher cannot access the workspace document
        SignInUser(userCtx, Guid.NewGuid(), "+233209999999", "Other Researcher");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetOrInitializeForWorkspaceAsync(ws.Id));

        // Locked session cannot access the workspace document
        SignInUser(userCtx, owner.Id, owner.NormalizedPhoneNumber, "Dr. Ama Mensah");
        userCtx.SetLocked(true);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetOrInitializeForWorkspaceAsync(ws.Id));
        userCtx.SetLocked(false);

        // Archived workspace allows read but blocks writes
        await using (var db = dbFactory.CreateDbContext())
        {
            var dbWs = await db.Workspaces.SingleAsync(w => w.Id == ws.Id);
            dbWs.Status = WorkspaceStatus.Archived;
            dbWs.ArchivedUtc = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }

        var archivedDoc = await service.GetOrInitializeForWorkspaceAsync(ws.Id);
        Assert.True(archivedDoc.IsWorkspaceArchived);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SaveSectionContentAsync(new SaveSectionContentRequest(
                ws.Id, sec.Id, new StructuredSectionContent(1, []), "Blocked edit", 1)));
    }
}
