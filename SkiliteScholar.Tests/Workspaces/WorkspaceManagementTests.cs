using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Dashboard;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Workspaces;

public sealed class WorkspaceManagementTests
{
    private sealed class ControllableClock(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
        public override DateTimeOffset GetUtcNow() => _now;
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

    private sealed class FailingStorageService : IWorkspaceStorageService
    {
        public IReadOnlyList<string> SubdirectoryNames => ["Sources"];
        public string GetWorkspaceRootPath(Guid researcherId, Guid workspaceId) => Path.Combine(Path.GetTempPath(), workspaceId.ToString("N"));
        public Task<string> EnsureWorkspaceDirectoriesAsync(Guid researcherId, Guid workspaceId, CancellationToken ct = default) =>
            Task.FromException<string>(new IOException("Simulated disk failure"));
        public Task<long> CalculateStorageBytesAsync(Guid researcherId, Guid workspaceId, CancellationToken ct = default) => Task.FromResult(0L);
        public Task<WorkspaceDirectoryCleanupResult> DeleteWorkspaceDirectoryAsync(Guid researcherId, Guid workspaceId, CancellationToken ct = default) =>
            Task.FromResult(new WorkspaceDirectoryCleanupResult(true, 0, null));
    }

    private sealed class WorkspaceHarness : IDisposable
    {
        public IsolatedStorageScope Scope { get; } = new();
        public ControllableClock Clock { get; } = new(new DateTimeOffset(2026, 12, 18, 8, 0, 0, TimeSpan.Zero));
        public InMemoryCredentialStore CredStore { get; } = new();
        public TotpService Totp { get; } = new();
        public TotpEnrollmentService Enrollment { get; }
        public CurrentUserContext CurrentUser { get; } = new();
        public WorkspaceContext WorkspaceContext { get; } = new();
        public SettingsService Settings { get; }
        public MemoryCacheService MemoryCache { get; }
        public DiskCacheService DiskCache { get; }
        public WorkspaceStorageService WorkspaceStorage { get; }
        public AuthenticationService Auth { get; }
        public AccountLockService LockService { get; }
        public WorkspaceService Workspaces { get; }
        public DashboardService Dashboard { get; }

        public WorkspaceHarness()
        {
            new ApplicationDirectoryInitializer(Scope.Paths, NullLogger<ApplicationDirectoryInitializer>.Instance).EnsureDirectories();
            new DatabaseInitializer(Scope.Paths, Scope.ContextFactory, Clock, NullLogger<DatabaseInitializer>.Instance)
                .InitializeAsync().GetAwaiter().GetResult();

            Settings = new SettingsService(Scope.ContextFactory, Clock, NullLogger<SettingsService>.Instance);
            Settings.LoadAsync().GetAwaiter().GetResult();
            MemoryCache = new MemoryCacheService(Settings, NullLogger<MemoryCacheService>.Instance);
            DiskCache = new DiskCacheService(Scope.Paths, Settings, Clock, NullLogger<DiskCacheService>.Instance);
            Enrollment = new TotpEnrollmentService(Totp, Clock);
            var sessions = new SessionService(Scope.ContextFactory, CredStore, Scope.Paths, CurrentUser, Clock);
            var audit = new AuthenticationAuditService(Scope.ContextFactory, CurrentUser, Clock, NullLogger<AuthenticationAuditService>.Instance);
            var rPrefs = new ResearcherPreferencesService(Scope.ContextFactory, CurrentUser, Clock);
            WorkspaceStorage = new WorkspaceStorageService(Scope.Paths, NullLogger<WorkspaceStorageService>.Instance);

            Auth = new AuthenticationService(
                Scope.ContextFactory, new PhoneNumberNormalizer(), Totp, Enrollment, new RecoveryCodeService(),
                CredStore, sessions, audit, CurrentUser, WorkspaceContext, rPrefs, MemoryCache, DiskCache, Scope.Paths, Clock);
            LockService = new AccountLockService(CurrentUser, Auth, audit, Clock);

            Workspaces = new WorkspaceService(
                Scope.ContextFactory, CurrentUser, WorkspaceContext, WorkspaceStorage, Auth, MemoryCache, DiskCache, Clock,
                NullLogger<WorkspaceService>.Instance);

            var storageStatus = new StorageStatusService(Scope.Paths, Scope.ContextFactory, NullLogger<StorageStatusService>.Instance);
            Dashboard = new DashboardService(storageStatus, Scope.ContextFactory, CurrentUser, WorkspaceStorage);
        }

        public async Task<(Guid ResearcherId, byte[] Secret)> RegisterAndSignInAsync(string rawPhone)
        {
            var check = await Auth.CheckPhoneForRegistrationAsync("GH", rawPhone);
            var pending = Enrollment.StartRegistrationEnrollment(check.NormalizedPhoneNumber!, check.CountryIsoCode, check.CountryDialCode);
            var secret = Totp.FromBase32(pending.ManualSetupKey);
            Enrollment.VerifyEnrollmentCode(pending.EnrollmentId, Totp.ComputeCode(secret, Clock.GetUtcNow().UtcDateTime));
            var completed = await Auth.CompleteRegistrationAsync(pending.EnrollmentId, false);
            return (completed.ResearcherId!.Value, secret);
        }

        public void Dispose()
        {
            MemoryCache.Dispose();
            Settings.Dispose();
            Scope.Dispose();
        }
    }

    [Fact]
    public async Task CreateEditAndDirectoryInitialization_PreservesIdAndCreatesAllSixSubdirectories()
    {
        using var h = new WorkspaceHarness();
        await h.RegisterAndSignInAsync("0541110001");

        var created = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest(
            "Microservices Testing Study",
            "Evaluating contract testing in .NET systems.",
            ResearchMode.Hybrid));

        Assert.Equal(ResearchDiscipline.SoftwareDevelopment, created.ResearchDiscipline);
        Assert.Equal(WorkspaceStatus.Active, created.Status);
        Assert.Equal(created.Id, h.WorkspaceContext.Current?.Id);

        foreach (var sub in h.WorkspaceStorage.SubdirectoryNames)
        {
            Assert.True(Directory.Exists(Path.Combine(created.StorageDirectoryPath, sub)));
        }

        // Editing title preserves GUID and underlying directory path.
        var updated = await h.Workspaces.UpdateAsync(created.Id, new UpdateWorkspaceRequest(
            "Contract Testing in Microservices",
            "Updated description",
            ResearchMode.Manual));

        Assert.Equal(created.Id, updated.Id);
        Assert.Equal(created.StorageDirectoryPath, updated.StorageDirectoryPath);
        Assert.Equal("Contract Testing in Microservices", updated.Title);
        Assert.Equal(ResearchMode.Manual, updated.ResearchMode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("AB")]
    public async Task Validation_RejectsInvalidTitlesAndInvalidResearchModes(string badTitle)
    {
        using var h = new WorkspaceHarness();
        await h.RegisterAndSignInAsync("0541110002");

        await Assert.ThrowsAsync<ArgumentException>(() =>
            h.Workspaces.CreateAsync(new CreateWorkspaceRequest(badTitle, null, ResearchMode.Manual)));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Valid Title", null, (ResearchMode)99)));
    }

    [Fact]
    public async Task ResearcherOwnershipAndIsolation_BlocksCrossResearcherAccessSearchCacheAndDashboard()
    {
        using var h = new WorkspaceHarness();
        var (rA, secretA) = await h.RegisterAndSignInAsync("0542220001");
        var wsA = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Alpha Thesis", "Distributed caching", ResearchMode.Hybrid));

        // Write a file inside wsA to verify real storage calculation on Dashboard.
        await File.WriteAllBytesAsync(Path.Combine(wsA.StorageDirectoryPath, "Sources", "paper.pdf"), new byte[1024]);
        var dashA = await h.Dashboard.GetSummaryAsync();
        Assert.Equal(1, dashA.WorkspaceCount);
        Assert.Equal(1, dashA.ActiveWorkspaceCount);
        Assert.True(dashA.WorkspaceStorageBytes >= 1024);

        // Logout clears active workspace context.
        await h.Auth.LogoutAsync();
        Assert.False(h.WorkspaceContext.HasWorkspace);
        Assert.Empty(h.WorkspaceContext.Available);

        // Unauthenticated access is rejected.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.Workspaces.ListAsync());

        // Sign in as Researcher B.
        var (rB, secretB) = await h.RegisterAndSignInAsync("0542220002");
        Assert.NotEqual(rA, rB);

        // Researcher B cannot see, search, get, update, archive, or delete Researcher A's workspace.
        Assert.Empty(await h.Workspaces.ListAsync(new WorkspaceQuery(SearchText: "Alpha")));
        Assert.Null(await h.Workspaces.GetByIdAsync(wsA.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.Workspaces.EnsureAuthorizedOwnerAsync(wsA.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.Workspaces.UpdateAsync(wsA.Id, new UpdateWorkspaceRequest("Hijack", null, ResearchMode.Manual)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.Workspaces.ArchiveAsync(wsA.Id));

        h.Clock.Advance(TimeSpan.FromSeconds(35));
        var delAttempt = await h.Workspaces.DeletePermanentlyAsync(wsA.Id, h.Totp.ComputeCode(secretB, h.Clock.GetUtcNow().UtcDateTime));
        Assert.False(delAttempt.Succeeded);

        // Dashboard for Researcher B reports 0 workspaces.
        var dashB = await h.Dashboard.GetSummaryAsync();
        Assert.Equal(0, dashB.WorkspaceCount);

        // Locking blocks workspace operations even for the authenticated owner.
        await h.LockService.LockAsync("Test");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.Workspaces.ListAsync());

        // Sign back in as Researcher A and verify wsA is intact.
        await h.Auth.LogoutAsync();
        h.Clock.Advance(TimeSpan.FromSeconds(35));
        Assert.True((await h.Auth.LoginAsync("GH", "0542220001", h.Totp.ComputeCode(secretA, h.Clock.GetUtcNow().UtcDateTime), false)).Succeeded);
        Assert.NotNull(await h.Workspaces.GetByIdAsync(wsA.Id));
    }

    [Fact]
    public async Task ArchiveRestoreAndPermanentDeletion_EnforcesLifecycleRulesAndFreshTotp()
    {
        using var h = new WorkspaceHarness();
        var (_, secret) = await h.RegisterAndSignInAsync("0543330001");

        var ws = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Compiler Optimisation", null, ResearchMode.Manual));
        Assert.Equal(ws.Id, h.WorkspaceContext.Current?.Id);

        // Archiving active workspace clears active selection and blocks editing.
        var archived = await h.Workspaces.ArchiveAsync(ws.Id);
        Assert.Equal(WorkspaceStatus.Archived, archived.Status);
        Assert.False(h.WorkspaceContext.HasWorkspace);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            h.Workspaces.UpdateAsync(ws.Id, new UpdateWorkspaceRequest("Cannot Edit", null, ResearchMode.Manual)));

        // Restoring allows editing and reopening.
        var restored = await h.Workspaces.RestoreAsync(ws.Id);
        Assert.Equal(WorkspaceStatus.Active, restored.Status);
        var reopened = await h.Workspaces.OpenAsync(ws.Id);
        Assert.Equal(ws.Id, h.WorkspaceContext.Current?.Id);
        Assert.NotNull(reopened.LastOpenedUtc);

        // Permanent deletion rejects invalid TOTP.
        var badDelete = await h.Workspaces.DeletePermanentlyAsync(ws.Id, "000000");
        Assert.False(badDelete.Succeeded);
        Assert.NotNull(await h.Workspaces.GetByIdAsync(ws.Id));

        // Permanent deletion with fresh TOTP removes DB record and workspace folder.
        h.Clock.Advance(TimeSpan.FromSeconds(35));
        var okDelete = await h.Workspaces.DeletePermanentlyAsync(ws.Id, h.Totp.ComputeCode(secret, h.Clock.GetUtcNow().UtcDateTime), keepWorkspaceFiles: false);
        Assert.True(okDelete.Succeeded);
        Assert.True(okDelete.DatabaseRecordDeleted);
        Assert.True(okDelete.FilesDeletedCompletely);
        Assert.False(Directory.Exists(ws.StorageDirectoryPath));
        Assert.False(h.WorkspaceContext.HasWorkspace);
        Assert.Null(await h.Workspaces.GetByIdAsync(ws.Id));
    }

    [Fact]
    public async Task FilesystemCreationFailure_CompensatesByRollingBackDatabaseRecord()
    {
        using var h = new WorkspaceHarness();
        await h.RegisterAndSignInAsync("0544440001");

        var failingWorkspaces = new WorkspaceService(
            h.Scope.ContextFactory, h.CurrentUser, h.WorkspaceContext, new FailingStorageService(),
            h.Auth, h.MemoryCache, h.DiskCache, h.Clock, NullLogger<WorkspaceService>.Instance);

        await Assert.ThrowsAsync<IOException>(() =>
            failingWorkspaces.CreateAsync(new CreateWorkspaceRequest("Should Roll Back", null, ResearchMode.Manual)));

        await using var ctx = await h.Scope.ContextFactory.CreateDbContextAsync();
        Assert.Empty(await ctx.Workspaces.ToListAsync());
    }

    [Fact]
    public async Task RecentWorkspaceOrderingAndSwitching_UpdatesLastOpenedAndDashboardOrder()
    {
        using var h = new WorkspaceHarness();
        await h.RegisterAndSignInAsync("0545550001");

        var ws1 = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("First Study", null, ResearchMode.Manual));
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        var ws2 = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Second Study", null, ResearchMode.AiAssisted));

        // Reopen ws1 later so it becomes the most recently opened workspace.
        h.Clock.Advance(TimeSpan.FromMinutes(5));
        await h.Workspaces.OpenAsync(ws1.Id);

        var dash = await h.Dashboard.GetSummaryAsync();
        Assert.Equal(2, dash.WorkspaceCount);
        Assert.Equal(ws1.Id, dash.RecentWorkspaces[0].Id);
        Assert.Equal(ws2.Id, dash.RecentWorkspaces[1].Id);
    }
}
