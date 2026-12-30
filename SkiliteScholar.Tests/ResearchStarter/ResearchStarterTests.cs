using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.ResearchStarter;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.ResearchStarter;

public sealed partial class ResearchStarterTests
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

    private sealed class StarterHarness : IDisposable
    {
        public IsolatedStorageScope Scope { get; } = new();
        public ControllableClock Clock { get; } = new(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
        public InMemoryCredentialStore CredStore { get; } = new();
        public TotpService Totp { get; } = new();
        public TotpEnrollmentService Enrollment { get; }
        public CurrentUserContext CurrentUser { get; } = new();
        public WorkspaceContext WorkspaceContext { get; } = new();
        public SettingsService Settings { get; }
        public MemoryCacheService MemoryCache { get; }
        public DiskCacheService DiskCache { get; }
        public AuthenticationService Auth { get; }
        public AccountLockService LockService { get; }
        public UserProfileService Profiles { get; }
        public WorkspaceService Workspaces { get; }
        public ResearchStarterService Starters { get; }
        public ResearchStarterContextService Contexts { get; }

        public StarterHarness()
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
            var wsStorage = new WorkspaceStorageService(Scope.Paths, NullLogger<WorkspaceStorageService>.Instance);

            Auth = new AuthenticationService(
                Scope.ContextFactory, new PhoneNumberNormalizer(), Totp, Enrollment, new RecoveryCodeService(),
                CredStore, sessions, audit, CurrentUser, WorkspaceContext, rPrefs, MemoryCache, DiskCache, Scope.Paths, Clock);
            LockService = new AccountLockService(CurrentUser, Auth, audit, Clock);
            Profiles = new UserProfileService(Scope.ContextFactory, CurrentUser, Scope.Paths, Clock, MemoryCache);
            Workspaces = new WorkspaceService(
                Scope.ContextFactory, CurrentUser, WorkspaceContext, wsStorage, Auth, MemoryCache, DiskCache, Clock,
                NullLogger<WorkspaceService>.Instance);
            Starters = new ResearchStarterService(
                Scope.ContextFactory, CurrentUser, Workspaces, MemoryCache, Clock, NullLogger<ResearchStarterService>.Instance);
            Contexts = new ResearchStarterContextService(Starters, Profiles, CurrentUser, MemoryCache, Clock);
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
    public void CustomFieldValueValidator_ValidatesAllNineTypesAndSafelyChecksTypeConversion()
    {
        Assert.True(CustomFieldValueValidator.ValidateAndNormalize(CustomFieldType.SingleLineText, "Hello", true).IsValid);
        Assert.True(CustomFieldValueValidator.ValidateAndNormalize(CustomFieldType.MultilineText, "Line 1\nLine 2", true).IsValid);
        Assert.True(CustomFieldValueValidator.ValidateAndNormalize(CustomFieldType.Integer, "42", true).IsValid);
        Assert.False(CustomFieldValueValidator.ValidateAndNormalize(CustomFieldType.Integer, "42.5", true).IsValid);
        Assert.True(CustomFieldValueValidator.ValidateAndNormalize(CustomFieldType.Decimal, "3.14", true).IsValid);
        Assert.True(CustomFieldValueValidator.ValidateAndNormalize(CustomFieldType.Date, "2026-12-18", true).IsValid);
        Assert.False(CustomFieldValueValidator.ValidateAndNormalize(CustomFieldType.Date, "not-a-date", true).IsValid);
        Assert.Equal("true", CustomFieldValueValidator.ValidateAndNormalize(CustomFieldType.Boolean, "yes", true).NormalizedValue);
        Assert.True(CustomFieldValueValidator.ValidateAndNormalize(CustomFieldType.SingleChoice, "SQLite", true, ["SQLite", "PostgreSQL"]).IsValid);
        Assert.False(CustomFieldValueValidator.ValidateAndNormalize(CustomFieldType.SingleChoice, "Oracle", true, ["SQLite", "PostgreSQL"]).IsValid);
        Assert.True(CustomFieldValueValidator.ValidateAndNormalize(CustomFieldType.MultipleChoice, "C#, Python", true, ["C#", "Python", "Java"]).IsValid);
        Assert.True(CustomFieldValueValidator.ValidateAndNormalize(CustomFieldType.List, "Auth, Caching, Export", true).IsValid);

        // Incompatible conversion flags RequiresConfirmation rather than silently discarding data.
        var incompatible = CustomFieldValueValidator.EvaluateTypeConversion(CustomFieldType.SingleLineText, CustomFieldType.Integer, "Clean Architecture");
        Assert.False(incompatible.IsCompatible);
        Assert.True(incompatible.RequiresConfirmation);
        Assert.NotNull(incompatible.WarningMessage);

        // Compatible conversion migrates cleanly.
        var compatible = CustomFieldValueValidator.EvaluateTypeConversion(CustomFieldType.SingleLineText, CustomFieldType.Integer, "100");
        Assert.True(compatible.IsCompatible);
        Assert.Equal("100", compatible.ConvertedValue);
    }

    [Fact]
    public async Task ResearchStarter_SeedsFromWorkspaceSyncsTitlePersistsObjectivesQuestionsCustomFieldsAndReadiness()
    {
        using var h = new StarterHarness();
        await h.RegisterAndSignInAsync("0546000001");
        var ws = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Initial Project", "Initial workspace description.", ResearchMode.Hybrid));

        Assert.Equal(ResearchStarterStatus.NotStarted, await h.Starters.GetStatusAsync(ws.Id));

        var draft = await h.Starters.CreateOrGetDraftAsync(ws.Id);
        Assert.Equal("Initial Project", draft.ProjectTitle);
        Assert.Equal("Initial workspace description.", draft.ProjectDescription);
        Assert.False(draft.Readiness.IsReady);
        Assert.NotEmpty(draft.Readiness.MissingRequirements);

        var obj1Id = Guid.NewGuid();
        var obj2Id = Guid.NewGuid();

        var saveRequest = new SaveResearchStarterRequest(
            ProjectTitle: "Offline Academic Research Assistant",
            ProjectDescription: "A standalone Windows WPF desktop application for software development academic projects.",
            ProjectType: "Windows Desktop Application",
            TargetUsers: "Undergraduate and postgraduate software engineering students",
            ProposedSolution: "Clean Architecture WPF app with local SQLite and structured research workflows.",
            ProblemDescription: "Students struggle to organise academic sources, project specifications and diagrams consistently offline.",
            ExistingSituation: "Manual Word files and scattered folders.",
            CurrentChallenges: "Inconsistent formatting and lost references.",
            AffectedStakeholders: "Students and project supervisors",
            ProposedImprovement: "Unified local desktop workspace with structured briefs.",
            Significance: "Improves thesis quality and offline reliability.",
            ResearchAim: "To design, implement and evaluate an offline desktop research assistant for software development projects.",
            Scope: "Single-researcher Windows desktop environment.",
            Limitations: "Requires Windows 10 or later.",
            Assumptions: "Researchers maintain local backups.",
            ExpectedOutcomes: "Working desktop application with automated verification.",
            LastCompletedStep: 6,
            ExpectedConcurrencyVersion: draft.ConcurrencyVersion,
            WritingPreferences: WritingPreferencesDto.Default,
            Objectives:
            [
                new(obj1Id, "To design a modular offline architecture for academic project management.", "Design", 0),
                new(obj2Id, "To evaluate usability and local storage performance.", "Evaluation", 1)
            ],
            Questions:
            [
                new(Guid.NewGuid(), "How can local caching improve desktop responsiveness without risking research data?", 0, [obj1Id, obj2Id])
            ],
            CustomFields:
            [
                new(Guid.NewGuid(), "Programming Language", "Primary language", CustomFieldType.SingleChoice, "C#", null, true, 0, true, CustomFieldStatus.Active,
                    [new(Guid.NewGuid(), "C#", 0), new(Guid.NewGuid(), "Java", 1)]),
                new(Guid.NewGuid(), "Internal Budget Notes", "Private note excluded from AI", CustomFieldType.SingleLineText, "Private only", null, false, 1, false, CustomFieldStatus.Active, [])
            ]);

        var ready = await h.Starters.MarkReadyAsync(ws.Id, saveRequest);

        Assert.Equal(ResearchStarterStatus.Ready, ready.Status);
        Assert.True(ready.Readiness.IsReady);
        Assert.Equal(2, ready.Objectives.Count);
        Assert.Equal(obj1Id, ready.Objectives[0].Id);
        Assert.Single(ready.Questions);
        Assert.Equal(2, ready.Questions[0].RelatedObjectiveIds.Count);
        Assert.True(ready.ContextRevision > draft.ContextRevision);

        // Workspace title must synchronize atomically!
        var updatedWs = await h.Workspaces.GetByIdAsync(ws.Id);
        Assert.Equal("Offline Academic Research Assistant", updatedWs!.Title);

        // Optimistic concurrency rejects stale version.
        await Assert.ThrowsAsync<ResearchStarterConcurrencyException>(() =>
            h.Starters.SaveDraftAsync(ws.Id, saveRequest with { ExpectedConcurrencyVersion = draft.ConcurrencyVersion }));
    }

    [Fact]
    public async Task DuplicateCustomFieldName_IsRejectedCaseInsensitively()
    {
        using var h = new StarterHarness();
        await h.RegisterAndSignInAsync("0546000002");
        var ws = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Field Uniqueness Test", null, ResearchMode.Manual));
        var draft = await h.Starters.CreateOrGetDraftAsync(ws.Id);

        var dupRequest = new SaveResearchStarterRequest(
            draft.ProjectTitle, "Substantive project description here.", null, null, null,
            "Substantive problem description here.", null, null, null, null, null,
            "Substantive research aim here.", null, null, null, null,
            5, draft.ConcurrencyVersion, WritingPreferencesDto.Default,
            [new(Guid.NewGuid(), "Objective 1", null, 0)], [],
            [
                new(Guid.NewGuid(), "Database Engine", null, CustomFieldType.SingleLineText, "SQLite", null, false, 0, true, CustomFieldStatus.Active, []),
                new(Guid.NewGuid(), "  database   engine ", null, CustomFieldType.SingleLineText, "PostgreSQL", null, false, 1, true, CustomFieldStatus.Active, [])
            ]);

        await Assert.ThrowsAsync<ArgumentException>(() => h.Starters.SaveDraftAsync(ws.Id, dupRequest));
    }

    [Fact]
    public async Task ContextSnapshot_ExcludesPiiFiltersAiEligibleFieldsAndIncrementsRevisionOnEdit()
    {
        using var h = new StarterHarness();
        await h.RegisterAndSignInAsync("0546000003");

        await h.Profiles.UpdateCurrentProfileAsync(new UpdateProfileRequest(
            FullName: "Ama Serwaa",
            Email: "secret.ama@example.edu",
            Institution: "KNUST",
            Faculty: "Faculty of Physical and Computational Sciences",
            Department: "Computer Science",
            ProgrammeOfStudy: "MSc Software Engineering",
            AcademicLevel: AcademicLevel.Postgraduate,
            StudentIndexNumber: "PG-99887766",
            AcademicYear: "2025/2026",
            Semester: "1",
            SupervisorName: "Prof. K. Osei",
            ResearchInterests: "Distributed Systems"));

        var ws = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Context Privacy Study", "Testing PII exclusion", ResearchMode.Hybrid));
        var draft = await h.Starters.CreateOrGetDraftAsync(ws.Id);

        var saved = await h.Starters.SaveDraftAsync(ws.Id, new SaveResearchStarterRequest(
            "Context Privacy Study", "Detailed description of the software system.", "Desktop", null, null,
            "Detailed problem notes for the project.", null, null, null, null, null,
            "To build a privacy-preserving local context engine.", null, null, null, null,
            6, draft.ConcurrencyVersion, WritingPreferencesDto.Default,
            [new(Guid.NewGuid(), "Verify PII exclusion", null, 0)], [],
            [
                new(Guid.NewGuid(), "Architecture", null, CustomFieldType.SingleLineText, "Clean Architecture", null, false, 0, IncludeInAiContext: true, CustomFieldStatus.Active, []),
                new(Guid.NewGuid(), "Excluded Field", null, CustomFieldType.SingleLineText, "DO-NOT-SEND", null, false, 1, IncludeInAiContext: false, CustomFieldStatus.Active, [])
            ]));

        var snapshot = await h.Contexts.BuildSnapshotAsync(ws.Id);
        Assert.NotNull(snapshot);
        Assert.Equal(saved.ContextRevision, snapshot!.ContextRevision);
        Assert.Equal("KNUST", snapshot.AcademicContext.Institution);
        Assert.Single(snapshot.IncludedCustomFields);
        Assert.Equal("Architecture", snapshot.IncludedCustomFields[0].Name);

        var text = h.Contexts.FormatAsReadableText(snapshot);
        var json = h.Contexts.FormatAsJson(snapshot);

        // PII and excluded fields must NEVER appear in context text or JSON!
        Assert.DoesNotContain("+233546000003", text);
        Assert.DoesNotContain("secret.ama@example.edu", text);
        Assert.DoesNotContain("PG-99887766", text);
        Assert.DoesNotContain("DO-NOT-SEND", text);
        Assert.DoesNotContain("secret.ama@example.edu", json);
        Assert.DoesNotContain("PG-99887766", json);
        Assert.DoesNotContain("DO-NOT-SEND", json);
    }

    [Fact]
    public async Task OwnershipArchivedReadOnlyLockedAndCascadeDeletion_AreStrictlyEnforced()
    {
        using var h = new StarterHarness();
        var (_, secretA) = await h.RegisterAndSignInAsync("0546000004");
        var wsA = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Researcher A Project", null, ResearchMode.Manual));
        var draftA = await h.Starters.CreateOrGetDraftAsync(wsA.Id);

        // Archiving workspace makes Research Starter read-only.
        await h.Workspaces.ArchiveAsync(wsA.Id);
        var readArchived = await h.Starters.GetForWorkspaceAsync(wsA.Id);
        Assert.True(readArchived!.IsWorkspaceArchived);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            h.Starters.SaveDraftAsync(wsA.Id, new SaveResearchStarterRequest(
                "Attempt Edit", null, null, null, null, null, null, null, null, null, null, null, null, null, null, null,
                1, draftA.ConcurrencyVersion, WritingPreferencesDto.Default, [], [], [])));

        await h.Workspaces.RestoreAsync(wsA.Id);

        // Locking blocks access.
        await h.LockService.LockAsync("Test");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.Starters.GetForWorkspaceAsync(wsA.Id));

        // Researcher B cannot access Researcher A's Research Starter or Context Snapshot.
        await h.Auth.LogoutAsync();
        await h.RegisterAndSignInAsync("0546000005");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.Starters.GetForWorkspaceAsync(wsA.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.Contexts.BuildSnapshotAsync(wsA.Id));

        // Sign back in as Researcher A and delete workspace -> Research Starter cascades cleanly!
        await h.Auth.LogoutAsync();
        h.Clock.Advance(TimeSpan.FromSeconds(35));
        Assert.True((await h.Auth.LoginAsync("GH", "0546000004", h.Totp.ComputeCode(secretA, h.Clock.GetUtcNow().UtcDateTime), false)).Succeeded);
        h.Clock.Advance(TimeSpan.FromSeconds(35));
        var deleted = await h.Workspaces.DeletePermanentlyAsync(wsA.Id, h.Totp.ComputeCode(secretA, h.Clock.GetUtcNow().UtcDateTime));
        Assert.True(deleted.Succeeded);

        await using var ctx = await h.Scope.ContextFactory.CreateDbContextAsync();
        Assert.Empty(await ctx.ResearchStarters.Where(s => s.WorkspaceId == wsA.Id).ToListAsync());
    }
}
