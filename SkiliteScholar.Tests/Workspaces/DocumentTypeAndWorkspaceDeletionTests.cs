using System.Collections.Concurrent;
using System.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Sync;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.AI;
using SkiliteScholar.Infrastructure.Assistant;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.ResearchStarter;
using SkiliteScholar.Infrastructure.Retrieval;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Sources;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Infrastructure.Templates;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Tests.Helpers;
using Xunit;

namespace SkiliteScholar.Tests.Workspaces;

public sealed class DocumentTypeAndWorkspaceDeletionTests
{
    private sealed class MutableClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private sealed class InMemoryCredentialStore : ISecureCredentialStore
    {
        private readonly ConcurrentDictionary<(Guid, string), byte[]> _secrets = new();
        private string? _token;
        public Task SaveSecretAsync(Guid ownerId, string key, byte[] secretBytes, CancellationToken ct = default) { _secrets[(ownerId, key)] = (byte[])secretBytes.Clone(); return Task.CompletedTask; }
        public Task<byte[]?> TryReadSecretAsync(Guid ownerId, string key, CancellationToken ct = default) => Task.FromResult(_secrets.TryGetValue((ownerId, key), out var b) ? (byte[])b.Clone() : null);
        public Task<bool> ExistsAsync(Guid ownerId, string key, CancellationToken ct = default) => Task.FromResult(_secrets.ContainsKey((ownerId, key)));
        public Task DeleteSecretAsync(Guid ownerId, string key, CancellationToken ct = default) { _secrets.TryRemove((ownerId, key), out _); return Task.CompletedTask; }
        public Task DeleteAllForOwnerAsync(Guid ownerId, CancellationToken ct = default) { foreach (var k in _secrets.Keys.Where(x => x.Item1 == ownerId).ToList()) _secrets.TryRemove(k, out _); return Task.CompletedTask; }
        public Task SaveRememberedSessionTokenAsync(string token, CancellationToken ct = default) { _token = token; return Task.CompletedTask; }
        public Task<string?> TryReadRememberedSessionTokenAsync(CancellationToken ct = default) => Task.FromResult(_token);
        public Task ClearRememberedSessionTokenAsync(CancellationToken ct = default) { _token = null; return Task.CompletedTask; }
    }

    private sealed class Harness : IDisposable
    {
        public IsolatedStorageScope Scope { get; } = new();
        public MutableClock Clock { get; } = new(new DateTimeOffset(2027, 5, 1, 12, 0, 0, TimeSpan.Zero));
        public CurrentUserContext CurrentUser { get; } = new();
        public WorkspaceContext WorkspaceContext { get; } = new();
        public InMemoryCredentialStore CredStore { get; } = new();
        public TotpService Totp { get; } = new();
        public TotpEnrollmentService Enrollment { get; }
        public AuthenticationService Auth { get; }
        public WorkspaceStorageService Storage { get; }
        public WorkspaceService Workspaces { get; }
        public ResearchTemplateService Templates { get; }
        public ResearchStarterService Starters { get; }
        public ResearchContextEngine ContextEngine { get; }
        public ResearchPromptBuilder PromptBuilder { get; } = new(new ContextBudgetService());

        public Harness()
        {
            new ApplicationDirectoryInitializer(Scope.Paths, NullLogger<ApplicationDirectoryInitializer>.Instance).EnsureDirectories();
            new DatabaseInitializer(Scope.Paths, Scope.ContextFactory, Clock, NullLogger<DatabaseInitializer>.Instance)
                .InitializeAsync().GetAwaiter().GetResult();

            var settings = new SettingsService(Scope.ContextFactory, Clock, NullLogger<SettingsService>.Instance);
            settings.LoadAsync().GetAwaiter().GetResult();
            var memCache = new MemoryCacheService(settings, NullLogger<MemoryCacheService>.Instance);
            var diskCache = new DiskCacheService(Scope.Paths, settings, Clock, NullLogger<DiskCacheService>.Instance);
            Enrollment = new TotpEnrollmentService(Totp, Clock);
            var sessions = new SessionService(Scope.ContextFactory, CredStore, Scope.Paths, CurrentUser, Clock);
            var audit = new AuthenticationAuditService(Scope.ContextFactory, CurrentUser, Clock, NullLogger<AuthenticationAuditService>.Instance);
            var rPrefs = new ResearcherPreferencesService(Scope.ContextFactory, CurrentUser, Clock);
            Storage = new WorkspaceStorageService(Scope.Paths, NullLogger<WorkspaceStorageService>.Instance);

            Auth = new AuthenticationService(
                Scope.ContextFactory, new PhoneNumberNormalizer(), Totp, Enrollment, new RecoveryCodeService(),
                CredStore, sessions, audit, CurrentUser, WorkspaceContext, rPrefs, memCache, diskCache, Scope.Paths, Clock);
            var profiles = new UserProfileService(Scope.ContextFactory, CurrentUser, Scope.Paths, Clock, memCache);
            Workspaces = new WorkspaceService(
                Scope.ContextFactory, CurrentUser, WorkspaceContext, Storage, Auth, memCache, diskCache, Clock,
                NullLogger<WorkspaceService>.Instance);

            Starters = new ResearchStarterService(Scope.ContextFactory, CurrentUser, Workspaces, memCache, Clock, NullLogger<ResearchStarterService>.Instance);
            var starterCtx = new ResearchStarterContextService(Starters, profiles, CurrentUser, memCache, Clock);
            Templates = new ResearchTemplateService(Scope.ContextFactory, CurrentUser, Workspaces, Storage, memCache, Clock, NullLogger<ResearchTemplateService>.Instance);
            var tplCtx = new ResearchTemplateContextService(Templates, Starters, CurrentUser, memCache, Clock);
            var extractor = new DocumentTextExtractor(NullLogger<DocumentTextExtractor>.Instance);
            var sources = new AcademicSourceService(Scope.ContextFactory, CurrentUser, Workspaces, Storage, extractor, new ReferenceMetadataParser(), memCache, Clock, NullLogger<AcademicSourceService>.Instance);
            var aiCreds = new AiCredentialService(CurrentUser, CredStore);
            var aiConfig = new AiProviderConfigurationService(Scope.ContextFactory, CurrentUser, aiCreds, memCache, Clock, NullLogger<AiProviderConfigurationService>.Instance);
            var catalog = new AiModelCatalogService([], aiConfig, aiCreds, CurrentUser, memCache, NullLogger<AiModelCatalogService>.Instance);
            var usage = new AiUsageAndPolicyService(Scope.ContextFactory, CurrentUser, Workspaces, Clock);
            var aiExec = new AiExecutionService([], aiConfig, catalog, aiCreds, usage, usage, CurrentUser, Clock, NullLogger<AiExecutionService>.Instance);
            var retrieval = new SemanticRetrievalService(Scope.ContextFactory, CurrentUser, Workspaces, Storage, aiConfig, aiExec, memCache);

            ContextEngine = new ResearchContextEngine(
                Scope.ContextFactory, CurrentUser, Workspaces, starterCtx, tplCtx, retrieval, sources, aiConfig, new ContextBudgetService(), Clock);
        }

        public async Task<(Guid ResearcherId, byte[] Secret)> RegisterAsync(string phone)
        {
            var check = await Auth.CheckPhoneForRegistrationAsync("GH", phone);
            var pending = Enrollment.StartRegistrationEnrollment(check.NormalizedPhoneNumber!, check.CountryIsoCode, check.CountryDialCode);
            var secret = Totp.FromBase32(pending.ManualSetupKey);
            Enrollment.VerifyEnrollmentCode(pending.EnrollmentId, Totp.ComputeCode(secret, Clock.GetUtcNow().UtcDateTime));
            var res = await Auth.CompleteRegistrationAsync(pending.EnrollmentId, false);
            Assert.True(res.Succeeded, res.ErrorMessage);
            return (res.ResearcherId!.Value, secret);
        }

        public void Dispose() => Scope.Dispose();
    }

    [Fact]
    public async Task DocumentTypesPersist_AndBuiltInTemplatesAdaptWithoutForcingFiveChapters()
    {
        using var h = new Harness();
        await h.RegisterAsync("0205000001");

        // Create Project Proposal, Final-Year Project Report, Coursework Report, and Thesis workspaces
        var proposalWs = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Smart Transit Proposal", "Planned transit app", ResearchMode.Hybrid, ResearchDocumentType.ProjectProposal));
        var fypWs = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Clinic Records System", "Completed FYP", ResearchMode.Hybrid, ResearchDocumentType.FinalYearProjectReport));
        var cwWs = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Distributed Cache Lab", "Coursework", ResearchMode.Manual, ResearchDocumentType.CourseworkReport));
        var thesisWs = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Federated Learning Thesis", "MSc Thesis", ResearchMode.Hybrid, ResearchDocumentType.Thesis));

        Assert.Equal(ResearchDocumentType.ProjectProposal, (await h.Workspaces.GetByIdAsync(proposalWs.Id))!.DocumentType);
        Assert.Equal(ResearchDocumentType.FinalYearProjectReport, (await h.Workspaces.GetByIdAsync(fypWs.Id))!.DocumentType);

        // Built-in templates adapt to each document type (not a universal 5-chapter structure!)
        var propTpl = await h.Templates.CreateFromBuiltInAsync(proposalWs.Id, activateImmediately: true);
        var fypTpl = await h.Templates.CreateFromBuiltInAsync(fypWs.Id, activateImmediately: true);
        var cwTpl = await h.Templates.CreateFromBuiltInAsync(cwWs.Id, activateImmediately: true);
        var thesisTpl = await h.Templates.CreateFromBuiltInAsync(thesisWs.Id, activateImmediately: true);

        Assert.Contains(propTpl.Sections, s => s.Title.Contains("Work Plan", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(propTpl.Sections, s => s.Title.Contains("Budget", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(propTpl.Sections, s => s.Title.Equals("Implementation and Testing", StringComparison.OrdinalIgnoreCase));

        Assert.Contains(fypTpl.Sections, s => s.Title.Equals("Implementation and Testing", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(3, cwTpl.Sections.Count(s => s.Classification == SectionClassification.Chapter));
        Assert.Equal(6, thesisTpl.Sections.Count(s => s.Classification == SectionClassification.Chapter));

        // Manual template source preserves researcher structure without adding default chapters
        var manualTpl = await h.Templates.CreateManualDraftAsync(proposalWs.Id, "Institutional Custom Proposal", "Custom");
        Assert.Equal(TemplateOrigin.Manual, manualTpl.Origin);
        Assert.Empty(manualTpl.Sections);
    }

    [Fact]
    public async Task ResearchContextAndPrompts_DifferentiateProposalFromCompletedReport()
    {
        using var h = new Harness();
        await h.RegisterAsync("0205000002");

        var propWs = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("AI Tutor Proposal", "Planned tutor", ResearchMode.Hybrid, ResearchDocumentType.ResearchProposal));
        var fypWs = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Inventory App FYP", "Completed app", ResearchMode.Hybrid, ResearchDocumentType.FinalYearProjectReport));

        var propCtx = await h.ContextEngine.BuildContextAsync(new BuildResearchContextRequest(propWs.Id, "Draft methodology"));
        var fypCtx = await h.ContextEngine.BuildContextAsync(new BuildResearchContextRequest(fypWs.Id, "Draft methodology"));

        Assert.Equal(ResearchDocumentType.ResearchProposal, propCtx.DocumentType);
        Assert.Equal(ResearchDocumentType.FinalYearProjectReport, fypCtx.DocumentType);

        var propPrompt = h.PromptBuilder.BuildPrompt(propCtx);
        var fypPrompt = h.PromptBuilder.BuildPrompt(fypCtx);

        Assert.Contains("PLANNED RESEARCH / PROPOSAL", propPrompt.SystemPrompt);
        Assert.Contains("NEVER fabricate completed implementation details", propPrompt.SystemPrompt);
        Assert.Contains("EVIDENCE-BASED ACADEMIC DOCUMENT", fypPrompt.SystemPrompt);
    }

    [Fact]
    public async Task PermanentDeletion_EnforcesFreshTotp_RejectsInvalidExpiredReplayed_CleansUpDependents_AndProtectsCloudBackups()
    {
        using var h = new Harness();
        var (r1Id, r1Secret) = await h.RegisterAsync("0205000003");
        var ws = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Disposable Project", "To delete", ResearchMode.Hybrid));
        await h.Templates.CreateFromBuiltInAsync(ws.Id, activateImmediately: true);
        await h.Starters.CreateOrGetDraftAsync(ws.Id);

        // Mark workspace as cloud-linked locally (verifies local sync cleanup & non-destructive remote notice)
        await using (var db = await h.Scope.ContextFactory.CreateDbContextAsync())
        {
            db.WorkspaceSyncMappings.Add(new WorkspaceSyncMapping
            {
                Id = Guid.NewGuid(),
                WorkspaceId = ws.Id,
                IsSyncEnabled = true,
                CreatedUtc = h.Clock.GetUtcNow().UtcDateTime,
                UpdatedUtc = h.Clock.GetUtcNow().UtcDateTime
            });
            await db.SaveChangesAsync();
        }

        // 1. Malformed code rejected without burning lockout
        var badFormat = await h.Workspaces.DeletePermanentlyAsync(ws.Id, "123");
        Assert.False(badFormat.Succeeded);
        Assert.Contains("6-digit", badFormat.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // 2. Expired code (3 steps in the past) rejected with explicit expired message
        var expiredCode = h.Totp.ComputeCode(r1Secret, h.Clock.GetUtcNow().UtcDateTime.AddSeconds(-95));
        var expiredRes = await h.Workspaces.DeletePermanentlyAsync(ws.Id, expiredCode);
        Assert.False(expiredRes.Succeeded);
        Assert.Contains("expired", expiredRes.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // 3. Invalid code rejected
        var invalidRes = await h.Workspaces.DeletePermanentlyAsync(ws.Id, "000000");
        Assert.False(invalidRes.Succeeded);

        // 4. Advance clock to fresh step & delete successfully
        h.Clock.Advance(TimeSpan.FromSeconds(35));
        var freshCode = h.Totp.ComputeCode(r1Secret, h.Clock.GetUtcNow().UtcDateTime);
        var okRes = await h.Workspaces.DeletePermanentlyAsync(ws.Id, freshCode);
        Assert.True(okRes.Succeeded, okRes.ErrorMessage);
        Assert.True(okRes.DatabaseRecordDeleted);
        Assert.True(okRes.FilesDeletedCompletely);
        Assert.Contains("remote cloud backups", okRes.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // 5. Replaying the same freshCode on another workspace is rejected!
        var ws2 = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Second Project", null, ResearchMode.Hybrid));
        var replayRes = await h.Workspaces.DeletePermanentlyAsync(ws2.Id, freshCode);
        Assert.False(replayRes.Succeeded);
        Assert.Contains("already been used", replayRes.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // 6. Verify all dependent records for ws were cleaned up while ws2 remains intact
        await using (var verifyDb = await h.Scope.ContextFactory.CreateDbContextAsync())
        {
            Assert.False(await verifyDb.Workspaces.AnyAsync(w => w.Id == ws.Id));
            Assert.False(await verifyDb.ResearchTemplates.AnyAsync(t => t.WorkspaceId == ws.Id));
            Assert.False(await verifyDb.ResearchStarters.AnyAsync(s => s.WorkspaceId == ws.Id));
            Assert.False(await verifyDb.WorkspaceSyncMappings.AnyAsync(m => m.WorkspaceId == ws.Id));
            Assert.True(await verifyDb.Workspaces.AnyAsync(w => w.Id == ws2.Id));
        }

        // 7. Researcher ownership isolation: Researcher 2 cannot delete Researcher 1's ws2
        var (_, r2Secret) = await h.RegisterAsync("0205000004");
        h.Clock.Advance(TimeSpan.FromSeconds(35));
        var r2Code = h.Totp.ComputeCode(r2Secret, h.Clock.GetUtcNow().UtcDateTime);
        var crossAttempt = await h.Workspaces.DeletePermanentlyAsync(ws2.Id, r2Code);
        Assert.False(crossAttempt.Succeeded);
        Assert.Contains("not owned", crossAttempt.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GuestWorkspaceDeletion_WorksWithoutTotpCredential_AndLockedFileRecoveryReportsCleanly()
    {
        using var h = new Harness();
        h.CurrentUser.EnterGuestMode();

        var guestWs = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Guest Draft Workspace", "Offline guest work", ResearchMode.Manual, ResearchDocumentType.CourseworkReport));

        // Reject missing/wrong confirmation
        var wrongConfirm = await h.Workspaces.DeletePermanentlyAsync(guestWs.Id, "wrong");
        Assert.False(wrongConfirm.Succeeded);
        Assert.Contains("DELETE", wrongConfirm.ErrorMessage);

        // Lock a file inside the guest workspace directory to verify recoverable partial-cleanup reporting
        var lockedPath = Path.Combine(guestWs.StorageDirectoryPath, "Sources", "locked.txt");
        await File.WriteAllTextAsync(lockedPath, "in-use file");
        using (var lockStream = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var res = await h.Workspaces.DeletePermanentlyAsync(guestWs.Id, "DELETE");
            Assert.True(res.Succeeded);
            Assert.True(res.DatabaseRecordDeleted);
            Assert.False(res.FilesDeletedCompletely);
            Assert.True(res.RemainingLockedFiles >= 1);
            Assert.Contains("in use", res.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        }

        // After releasing lock, directory cleanup succeeds cleanly
        var retryCleanup = await h.Storage.DeleteWorkspaceDirectoryAsync(GuestIdentity.GuestOwnerId, guestWs.Id);
        Assert.True(retryCleanup.Succeeded);
    }

    [Fact]
    public void WorkspacesAndWriterViews_UseResponsiveModalDeletionDialog_AndFriendlyEnumFormatting()
    {
        var wsXamlPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "SkiliteScholar.Desktop", "Views", "Pages", "WorkspacesView.xaml"));
        var wsCodeBehindPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "SkiliteScholar.Desktop", "Views", "Pages", "WorkspacesView.xaml.cs"));
        var writerXamlPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "SkiliteScholar.Desktop", "Views", "Pages", "ResearchWriterView.xaml"));

        var wsXaml = File.ReadAllText(wsXamlPath);
        var wsCodeBehind = File.ReadAllText(wsCodeBehindPath);
        var writerXaml = File.ReadAllText(writerXamlPath);

        // Responsive 3-row Grid modal (Fixed Header / Scrollable Body / Fixed Footer)
        Assert.Contains("ArchiveInsteadOfDeleteCommand", wsXaml);
        Assert.Contains("ConfirmPermanentDeletionChecked", wsXaml);
        Assert.Contains("CanConfirmPermanentDelete", wsXaml);
        Assert.Contains("IsCancel=\"True\"", wsXaml);
        Assert.Contains("Close deletion dialog", wsXaml);
        Assert.Contains("DismissPageErrorCommand", wsXaml);
        Assert.Contains("does not create a complete restorable", wsXaml);
        Assert.DoesNotContain("Title=\"Deletion verification\"", wsXaml);
        Assert.Contains("Key.Escape", wsCodeBehind);
        Assert.Contains("EditorDocumentType", wsXaml);
        Assert.Contains("GoToResearchTemplatesCommand", wsXaml);
        Assert.DoesNotContain("EditorTemplateChoice", wsXaml);
        Assert.Contains("EnumDisplayItemTemplate", writerXaml);
    }
}
