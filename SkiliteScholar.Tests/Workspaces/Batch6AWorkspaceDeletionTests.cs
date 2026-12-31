using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Domain.Literature;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Workspaces;

/// <summary>
/// Batch 6A.1 tests reproducing FUNC-01 / UX-01 and verifying safe, ownership-enforced,
/// dependency-ordered deletion of populated workspaces (including Restrict-FK sync receipts
/// and Google collection records), impact reporting, session/ownership isolation, cancellation,
/// locked-file handling, and database reload integrity.
/// </summary>
public sealed class Batch6AWorkspaceDeletionTests
{
    private sealed class ControllableClock(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
        public override DateTimeOffset GetUtcNow() => _now;
    }

    private static async Task<(ServiceProvider Host, IWorkspaceService Service, CurrentUserContext User, ITotpService Totp, byte[] Secret, IWorkspaceStorageService Storage, Guid OwnerId, ControllableClock Clock)> CreateHarnessAsync(IsolatedStorageScope scope)
    {
        Directory.CreateDirectory(scope.RootDirectory);
        Directory.CreateDirectory(scope.Paths.DatabaseDirectory);
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            await db.Database.MigrateAsync();
        }

        var clock = new ControllableClock(DateTimeOffset.UtcNow);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructure(scope.Paths);
        services.AddSingleton<TimeProvider>(clock);
        var host = services.BuildServiceProvider();

        var auth = host.GetRequiredService<IAuthenticationService>();
        var totp = host.GetRequiredService<ITotpService>();
        var enrollment = host.GetRequiredService<ITotpEnrollmentService>();
        var currentUser = (CurrentUserContext)host.GetRequiredService<ICurrentUserContext>();
        var svc = host.GetRequiredService<IWorkspaceService>();
        var storage = host.GetRequiredService<IWorkspaceStorageService>();

        var check = await auth.CheckPhoneForRegistrationAsync("GH", $"024{Random.Shared.Next(1000000, 9999999)}");
        var pending = enrollment.StartRegistrationEnrollment(check.NormalizedPhoneNumber!, check.CountryIsoCode, check.CountryDialCode);
        var secret = totp.FromBase32(pending.ManualSetupKey);
        enrollment.VerifyEnrollmentCode(pending.EnrollmentId, totp.ComputeCode(secret, clock.GetUtcNow().UtcDateTime));
        var reg = await auth.CompleteRegistrationAsync(pending.EnrollmentId, false);
        Assert.True(reg.Succeeded);
        clock.Advance(TimeSpan.FromSeconds(35));

        return (host, svc, currentUser, totp, secret, storage, currentUser.ResearcherId!.Value, clock);
    }

    [Fact]
    public async Task Batch6A_DeletePopulatedWorkspace_WithSyncReceiptsGoogleCollectionVersionsAndAnchors_SucceedsCleanly()
    {
        using var scope = new IsolatedStorageScope();
        var (host, svc, _, totp, secret, storage, ownerId, clock) = await CreateHarnessAsync(scope);
        using var _ = host;

        var ws = await svc.CreateAsync(new CreateWorkspaceRequest(
            "Populated Local Research Workspace",
            "Contains sync receipts, Google collection receipts, versions, figures, tables and citations.",
            ResearchMode.Hybrid));

        // Populate a second workspace owned by the same researcher to verify sibling isolation.
        var sibling = await svc.CreateAsync(new CreateWorkspaceRequest(
            "Sibling Preserved Workspace", "Must never be affected by deleting another workspace.", ResearchMode.Hybrid));

        var now = DateTime.UtcNow;
        var docId = Guid.NewGuid();
        var secId = Guid.NewGuid();
        var srcId = Guid.NewGuid();
        var qId = Guid.NewGuid();
        var revId = Guid.NewGuid();
        var respId = Guid.NewGuid();
        var pubId = Guid.NewGuid();
        var opId = Guid.NewGuid();

        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            db.ResearchDocuments.Add(new ResearchDocument
            {
                Id = docId, WorkspaceId = ws.Id, Title = ws.Title, TotalWordCount = 350,
                CreatedUtc = now, UpdatedUtc = now
            });
            db.ResearchDocumentSections.Add(new ResearchDocumentSection
            {
                Id = secId, ResearchDocumentId = docId, Title = "Introduction", DisplayNumber = "1",
                WordCount = 350, PlainTextSnapshot = "Synthetic populated prose.", CreatedUtc = now, UpdatedUtc = now
            });
            db.ResearchDocumentVersions.Add(new ResearchDocumentVersion
            {
                Id = Guid.NewGuid(), WorkspaceId = ws.Id, ResearchDocumentId = docId, Scope = DocumentVersionScope.FullDocument,
                Reason = DocumentVersionReason.PreRestoreBackup, Label = "Protected backup", IsProtected = true,
                WordCount = 350, ContentSnapshotJson = "[]", PlainTextSnapshot = "Synthetic", CitationAnchorsSnapshotJson = "[]", CreatedUtc = now
            });
            db.AcademicSources.Add(new AcademicSource
            {
                Id = srcId, WorkspaceId = ws.Id, Title = "Synthetic Populated Reference", CreatedUtc = now, UpdatedUtc = now
            });
            db.DocumentCitationAnchors.Add(new DocumentCitationAnchor
            {
                Id = Guid.NewGuid(), WorkspaceId = ws.Id, ResearchDocumentId = docId, ResearchDocumentSectionId = secId,
                ReferenceId = srcId, CitationGroupKey = "g1", CreatedUtc = now, UpdatedUtc = now
            });
            db.DocumentFigureAnchors.Add(new DocumentFigureAnchor
            {
                Id = Guid.NewGuid(), WorkspaceId = ws.Id, ResearchDocumentId = docId, ResearchDocumentSectionId = secId,
                Caption = "Figure 1", CreatedUtc = now, UpdatedUtc = now
            });
            db.DocumentTableAnchors.Add(new DocumentTableAnchor
            {
                Id = Guid.NewGuid(), WorkspaceId = ws.Id, ResearchDocumentId = docId, ResearchDocumentSectionId = secId,
                Caption = "Table 1", HeadersJson = "[\"Metric\",\"Value\"]", RowsJson = "[[\"N\",\"42\"]]"
            });

            // All six Restrict-FK tables that previously caused FUNC-01 (FOREIGN KEY constraint failed):
            db.ResearchSynchronizationReceipts.Add(new ResearchSynchronizationReceipt
            {
                Id = Guid.NewGuid(), WorkspaceId = ws.Id, ResearcherId = ownerId, SectionId = secId,
                InputFingerprint = "abc123", ContentHash = "def456", Status = "Completed", OperationPurpose = "ComponentReview", CreatedUtc = now
            });
            db.ResearchQuestionnaires.Add(new ResearchQuestionnaire
            {
                Id = qId, WorkspaceId = ws.Id, Title = "Survey Instrument", CreatedUtc = now, UpdatedUtc = now
            });
            db.QuestionnaireInstrumentRevisions.Add(new QuestionnaireInstrumentRevision
            {
                Id = revId, QuestionnaireId = qId, RevisionNumber = 1, SnapshotJson = "{}", CreatedUtc = now
            });
            db.QuestionnaireRespondents.Add(new QuestionnaireRespondent
            {
                Id = respId, QuestionnaireId = qId, RespondentCode = "R01"
            });
            db.GoogleQuestionnairePublications.Add(new GoogleQuestionnairePublication
            {
                Id = pubId, ResearcherId = ownerId, WorkspaceId = ws.Id, QuestionnaireId = qId, InstrumentRevisionId = revId,
                StructureFingerprint = "sf1", MeasurementFingerprint = "mf1", DestinationAccount = "test@example.invalid",
                CreatedUtc = now, UpdatedUtc = now
            });
            db.GoogleCollectionOperations.Add(new GoogleCollectionOperation
            {
                Id = opId, ResearcherId = ownerId, WorkspaceId = ws.Id, QuestionnaireId = qId, PublicationId = pubId,
                OperationKey = $"op-{Guid.NewGuid():N}", Stage = "Synced", CreatedUtc = now, UpdatedUtc = now
            });
            db.GoogleResponseRevisions.Add(new GoogleResponseRevision
            {
                Id = Guid.NewGuid(), ResearcherId = ownerId, WorkspaceId = ws.Id, QuestionnaireId = qId,
                OperationId = opId, RespondentId = respId, Reason = "Initial import", SourceResourceId = "sheet-1", CreatedUtc = now
            });
            db.GoogleCollectionConflicts.Add(new GoogleCollectionConflict
            {
                Id = Guid.NewGuid(), ResearcherId = ownerId, WorkspaceId = ws.Id, PublicationId = pubId,
                Summary = "Synthetic test conflict", CreatedUtc = now
            });
            db.GooglePublicationBatchReceipts.Add(new GooglePublicationBatchReceipt
            {
                Id = Guid.NewGuid(), ResearcherId = ownerId, WorkspaceId = ws.Id,
                OperationKey = $"batch-{Guid.NewGuid():N}", CreatedUtc = now, UpdatedUtc = now
            });

            await db.SaveChangesAsync();
        }

        // Write a real local file in the workspace directory to verify storage calculation & cleanup.
        var wsFile = Path.Combine(storage.GetWorkspaceRootPath(ownerId, ws.Id), "Documents", "draft.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(wsFile)!);
        await File.WriteAllTextAsync(wsFile, "Synthetic workspace file bytes.");

        // Verify GetDeletionImpactAsync reports accurate non-fabricated counts.
        var impact = await svc.GetDeletionImpactAsync(ws.Id);
        Assert.NotNull(impact);
        Assert.Equal(1, impact.DocumentSectionCount);
        Assert.Equal(350, impact.DocumentWordCount);
        Assert.Equal(1, impact.AcademicSourceCount);
        Assert.Equal(1, impact.QuestionnaireCount);
        Assert.Equal(1, impact.RespondentCount);
        Assert.Equal(1, impact.FigureCount);
        Assert.Equal(1, impact.TableCount);
        Assert.Equal(1, impact.VersionCount);
        Assert.True(impact.LocalStorageBytes > 0);
        Assert.False(impact.IsCloudSyncEnabled);

        // Execute permanent deletion with fresh TOTP.
        var code = totp.ComputeCode(secret, clock.GetUtcNow().UtcDateTime);
        var deletion = await svc.DeletePermanentlyAsync(ws.Id, code, keepWorkspaceFiles: false);
        Assert.True(deletion.Succeeded, deletion.ErrorMessage);
        Assert.True(deletion.DatabaseRecordDeleted);
        Assert.True(deletion.FilesDeletedCompletely);
        Assert.False(Directory.Exists(storage.GetWorkspaceRootPath(ownerId, ws.Id)));

        // Reopen database cleanly and verify zero orphaned workspace records while sibling workspace remains intact.
        await using (var verifyDb = scope.ContextFactory.CreateDbContext())
        {
            Assert.False(await verifyDb.Workspaces.AnyAsync(w => w.Id == ws.Id));
            Assert.True(await verifyDb.Workspaces.AnyAsync(w => w.Id == sibling.Id));
            Assert.Equal(0, await verifyDb.ResearchSynchronizationReceipts.CountAsync(x => x.WorkspaceId == ws.Id));
            Assert.Equal(0, await verifyDb.GoogleQuestionnairePublications.CountAsync(x => x.WorkspaceId == ws.Id));
            Assert.Equal(0, await verifyDb.GoogleCollectionOperations.CountAsync(x => x.WorkspaceId == ws.Id));
            Assert.Equal(0, await verifyDb.GoogleResponseRevisions.CountAsync(x => x.WorkspaceId == ws.Id));
            Assert.Equal(0, await verifyDb.GoogleCollectionConflicts.CountAsync(x => x.WorkspaceId == ws.Id));
            Assert.Equal(0, await verifyDb.GooglePublicationBatchReceipts.CountAsync(x => x.WorkspaceId == ws.Id));
            Assert.Equal(0, await verifyDb.ResearchDocumentVersions.CountAsync(x => x.WorkspaceId == ws.Id));
            Assert.Equal(0, await verifyDb.DocumentFigureAnchors.CountAsync(x => x.WorkspaceId == ws.Id));
            Assert.Equal(0, await verifyDb.DocumentTableAnchors.CountAsync(x => x.WorkspaceId == ws.Id));
            Assert.Equal(0, await verifyDb.DocumentCitationAnchors.CountAsync(x => x.WorkspaceId == ws.Id));
        }

        // Library list reflects deletion automatically.
        var remaining = await svc.ListAsync();
        Assert.Single(remaining);
        Assert.Equal(sibling.Id, remaining[0].Id);
    }

    [Fact]
    public async Task Batch6A_DeleteWorkspace_RejectsLockedSession_CancelledToken_AndForeignWorkspace()
    {
        using var scope = new IsolatedStorageScope();
        var (host, svc, user, totp, secret, _, _, clock) = await CreateHarnessAsync(scope);
        using var _ = host;

        var ws = await svc.CreateAsync(new CreateWorkspaceRequest("Protected Workspace", null, ResearchMode.Hybrid));

        // Cancellation before irreversible operation leaves workspace intact.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            svc.DeletePermanentlyAsync(ws.Id, totp.ComputeCode(secret, clock.GetUtcNow().UtcDateTime), false, cts.Token));
        Assert.NotNull(await svc.GetByIdAsync(ws.Id));

        // Locked session rejects deletion.
        user.SetLocked(true);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            svc.DeletePermanentlyAsync(ws.Id, totp.ComputeCode(secret, clock.GetUtcNow().UtcDateTime)));
        user.SetLocked(false);

        // Foreign / nonexistent workspace returns clean failure.
        var foreignResult = await svc.DeletePermanentlyAsync(Guid.NewGuid(), totp.ComputeCode(secret, clock.GetUtcNow().UtcDateTime));
        Assert.False(foreignResult.Succeeded);
        Assert.False(foreignResult.DatabaseRecordDeleted);
        Assert.NotNull(await svc.GetByIdAsync(ws.Id));
    }

    [Fact]
    public async Task Batch6A_DeleteWorkspace_HandlesLockedFileGracefully_WhileCompletingDatabaseCleanup()
    {
        using var scope = new IsolatedStorageScope();
        var (host, svc, _, totp, secret, storage, ownerId, clock) = await CreateHarnessAsync(scope);
        using var _ = host;

        var ws = await svc.CreateAsync(new CreateWorkspaceRequest("Locked File Workspace", null, ResearchMode.Hybrid));

        var lockedFile = Path.Combine(storage.GetWorkspaceRootPath(ownerId, ws.Id), "Documents", "open-lock.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(lockedFile)!);
        await File.WriteAllTextAsync(lockedFile, "Locked content.");

        WorkspaceDeletionResult deletion;
        using (var lockStream = new FileStream(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            deletion = await svc.DeletePermanentlyAsync(ws.Id, totp.ComputeCode(secret, clock.GetUtcNow().UtcDateTime), keepWorkspaceFiles: false);
        }

        Assert.True(deletion.Succeeded);
        Assert.True(deletion.DatabaseRecordDeleted);
        Assert.False(deletion.FilesDeletedCompletely);
        Assert.True(deletion.RemainingLockedFiles >= 1);
        Assert.False(string.IsNullOrWhiteSpace(deletion.ErrorMessage));
    }
}
