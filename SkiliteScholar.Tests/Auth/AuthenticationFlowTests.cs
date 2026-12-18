using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Auth;

public sealed class AuthenticationFlowTests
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
        private string? _rememberedToken;

        public Task SaveSecretAsync(Guid ownerId, string key, byte[] secretBytes, CancellationToken ct = default)
        {
            _secrets[(ownerId, key)] = (byte[])secretBytes.Clone();
            return Task.CompletedTask;
        }

        public Task<byte[]?> TryReadSecretAsync(Guid ownerId, string key, CancellationToken ct = default) =>
            Task.FromResult(_secrets.TryGetValue((ownerId, key), out var data) ? (byte[])data.Clone() : null);

        public Task<bool> ExistsAsync(Guid ownerId, string key, CancellationToken ct = default) =>
            Task.FromResult(_secrets.ContainsKey((ownerId, key)));

        public Task DeleteSecretAsync(Guid ownerId, string key, CancellationToken ct = default)
        {
            _secrets.TryRemove((ownerId, key), out _);
            return Task.CompletedTask;
        }

        public Task DeleteAllForOwnerAsync(Guid ownerId, CancellationToken ct = default)
        {
            foreach (var k in _secrets.Keys.Where(k => k.Item1 == ownerId).ToList())
            {
                _secrets.TryRemove(k, out _);
            }

            return Task.CompletedTask;
        }

        public Task SaveRememberedSessionTokenAsync(string token, CancellationToken ct = default)
        {
            _rememberedToken = token;
            return Task.CompletedTask;
        }

        public Task<string?> TryReadRememberedSessionTokenAsync(CancellationToken ct = default) =>
            Task.FromResult(_rememberedToken);

        public Task ClearRememberedSessionTokenAsync(CancellationToken ct = default)
        {
            _rememberedToken = null;
            return Task.CompletedTask;
        }
    }

    private sealed class AuthHarness : IDisposable
    {
        public IsolatedStorageScope Scope { get; } = new();
        public ControllableClock Clock { get; } = new(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero));
        public InMemoryCredentialStore CredStore { get; } = new();
        public TotpService Totp { get; } = new();
        public TotpEnrollmentService Enrollment { get; }
        public RecoveryCodeService RecoveryCodes { get; } = new();
        public CurrentUserContext CurrentUser { get; } = new();
        public WorkspaceContext Workspaces { get; } = new();
        public SettingsService Settings { get; }
        public MemoryCacheService MemoryCache { get; }
        public DiskCacheService DiskCache { get; }
        public SessionService Sessions { get; }
        public AuthenticationAuditService Audit { get; }
        public ResearcherPreferencesService ResearcherPrefs { get; }
        public UserProfileService Profiles { get; }
        public AuthenticationService Auth { get; }
        public AccountLockService LockService { get; }
        public AiCredentialService AiCreds { get; }

        public AuthHarness()
        {
            new ApplicationDirectoryInitializer(Scope.Paths, NullLogger<ApplicationDirectoryInitializer>.Instance).EnsureDirectories();
            new DatabaseInitializer(Scope.Paths, Scope.ContextFactory, Clock, NullLogger<DatabaseInitializer>.Instance)
                .InitializeAsync().GetAwaiter().GetResult();

            Settings = new SettingsService(Scope.ContextFactory, Clock, NullLogger<SettingsService>.Instance);
            Settings.LoadAsync().GetAwaiter().GetResult();
            MemoryCache = new MemoryCacheService(Settings, NullLogger<MemoryCacheService>.Instance);
            DiskCache = new DiskCacheService(Scope.Paths, Settings, Clock, NullLogger<DiskCacheService>.Instance);
            Enrollment = new TotpEnrollmentService(Totp, Clock);
            Sessions = new SessionService(Scope.ContextFactory, CredStore, Scope.Paths, CurrentUser, Clock);
            Audit = new AuthenticationAuditService(Scope.ContextFactory, CurrentUser, Clock, NullLogger<AuthenticationAuditService>.Instance);
            ResearcherPrefs = new ResearcherPreferencesService(Scope.ContextFactory, CurrentUser, Clock);
            Profiles = new UserProfileService(Scope.ContextFactory, CurrentUser, Scope.Paths, Clock);
            Auth = new AuthenticationService(
                Scope.ContextFactory, new PhoneNumberNormalizer(), Totp, Enrollment, RecoveryCodes,
                CredStore, Sessions, Audit, CurrentUser, Workspaces, ResearcherPrefs, MemoryCache, DiskCache, Scope.Paths, Clock);
            LockService = new AccountLockService(CurrentUser, Auth, Audit, Clock);
            AiCreds = new AiCredentialService(CurrentUser, CredStore);
        }

        public async Task<(Guid ResearcherId, byte[] Secret, IReadOnlyList<string> RecoveryCodes)> RegisterResearcherAsync(
            string rawPhone,
            bool rememberDevice = false)
        {
            var check = await Auth.CheckPhoneForRegistrationAsync("GH", rawPhone);
            Assert.True(check.IsAvailable, check.ErrorMessage);

            var pending = Enrollment.StartRegistrationEnrollment(check.NormalizedPhoneNumber!, check.CountryIsoCode, check.CountryDialCode);
            var secret = Totp.FromBase32(pending.ManualSetupKey);
            var code = Totp.ComputeCode(secret, Clock.GetUtcNow().UtcDateTime);

            var verify = Enrollment.VerifyEnrollmentCode(pending.EnrollmentId, code);
            Assert.True(verify.Succeeded, verify.ErrorMessage);

            var completion = await Auth.CompleteRegistrationAsync(pending.EnrollmentId, rememberDevice);
            Assert.True(completion.Succeeded, completion.ErrorMessage);

            return (completion.ResearcherId!.Value, secret, completion.RecoveryCodes);
        }

        public void Dispose()
        {
            MemoryCache.Dispose();
            Settings.Dispose();
            Scope.Dispose();
        }
    }

    [Fact]
    public async Task Registration_EnforcesUniqueNormalizedPhoneAndSupportsStartupRouting()
    {
        using var h = new AuthHarness();
        Assert.False(await h.Auth.HasAnyAccountsAsync());

        var (_, _, codes) = await h.RegisterResearcherAsync("0541234567");
        Assert.Equal(10, codes.Count);
        Assert.True(await h.Auth.HasAnyAccountsAsync());
        Assert.True(h.CurrentUser.IsAuthenticated);

        // Duplicate phone in different format is rejected.
        var dup = await h.Auth.CheckPhoneForRegistrationAsync("GH", "+233 54 123 4567");
        Assert.False(dup.IsAvailable);
    }

    [Fact]
    public async Task Login_PreventsConcurrentReplayAndEnforcesTemporaryLockoutAndExpiration()
    {
        using var h = new AuthHarness();
        var (_, secret, _) = await h.RegisterResearcherAsync("0541112222");
        await h.Auth.LogoutAsync();

        // Advance to next 30s time step.
        h.Clock.Advance(TimeSpan.FromSeconds(35));
        var validCode = h.Totp.ComputeCode(secret, h.Clock.GetUtcNow().UtcDateTime);

        // Launch 8 concurrent logins with the same TOTP code — exactly 1 must succeed!
        var concurrent = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => h.Auth.LoginAsync("GH", "0541112222", validCode, rememberDevice: false)));
        Assert.Equal(1, concurrent.Count(r => r.Succeeded));

        // Logout and trigger 5 failed attempts -> temporary lockout.
        await h.Auth.LogoutAsync();
        LoginResult last = null!;
        for (var i = 0; i < 5; i++)
        {
            last = await h.Auth.LoginAsync("GH", "0541112222", "999999", rememberDevice: false);
            Assert.False(last.Succeeded);
        }

        Assert.True(last.IsLockedOut);
        Assert.NotNull(last.LockoutRemaining);

        // Valid code during lockout is still rejected.
        h.Clock.Advance(TimeSpan.FromSeconds(30));
        var freshDuringLockout = h.Totp.ComputeCode(secret, h.Clock.GetUtcNow().UtcDateTime);
        var blocked = await h.Auth.LoginAsync("GH", "0541112222", freshDuringLockout, rememberDevice: false);
        Assert.False(blocked.Succeeded);
        Assert.True(blocked.IsLockedOut);

        // Advance past lockout expiration -> valid code succeeds and resets failure counters.
        h.Clock.Advance(TimeSpan.FromMinutes(2));
        var freshAfterLockout = h.Totp.ComputeCode(secret, h.Clock.GetUtcNow().UtcDateTime);
        var ok = await h.Auth.LoginAsync("GH", "0541112222", freshAfterLockout, rememberDevice: false);
        Assert.True(ok.Succeeded);
    }

    [Fact]
    public async Task Recovery_EnforcesSingleUseConcurrentRedemptionAndReplacesCredentialsAndSessions()
    {
        using var h = new AuthHarness();
        var (_, oldSecret, oldCodes) = await h.RegisterResearcherAsync("0543334444", rememberDevice: true);
        await h.Auth.LogoutAsync();

        // Concurrent redemption of the same recovery code: exactly 1 must succeed.
        var recoveryAttempts = await Task.WhenAll(Enumerable.Range(0, 6)
            .Select(_ => h.Auth.BeginRecoveryAsync("GH", "0543334444", oldCodes[0])));

        var winner = recoveryAttempts.Single(r => r.Succeeded);
        Assert.NotNull(winner.NewEnrollment);
        Assert.False(h.CurrentUser.IsAuthenticated); // Restricted recovery session does not grant access yet!

        // Complete recovery with a code from the new TOTP secret.
        var newSecret = h.Totp.FromBase32(winner.NewEnrollment!.ManualSetupKey);
        var newCode = h.Totp.ComputeCode(newSecret, h.Clock.GetUtcNow().UtcDateTime);
        var completed = await h.Auth.CompleteRecoveryAsync(winner.NewEnrollment.EnrollmentId, newCode);

        Assert.True(completed.Succeeded, completed.ErrorMessage);
        Assert.Equal(10, completed.ReplacementRecoveryCodes.Count);
        Assert.True(h.CurrentUser.IsAuthenticated);

        // Old TOTP secret no longer works, and old unused recovery codes are revoked.
        await h.Auth.LogoutAsync();
        h.Clock.Advance(TimeSpan.FromSeconds(35));
        var oldTotpCode = h.Totp.ComputeCode(oldSecret, h.Clock.GetUtcNow().UtcDateTime);
        Assert.False((await h.Auth.LoginAsync("GH", "0543334444", oldTotpCode, false)).Succeeded);
        Assert.False((await h.Auth.BeginRecoveryAsync("GH", "0543334444", oldCodes[1])).Succeeded);

        // New TOTP secret works.
        var nextNewCode = h.Totp.ComputeCode(newSecret, h.Clock.GetUtcNow().UtcDateTime);
        Assert.True((await h.Auth.LoginAsync("GH", "0543334444", nextNewCode, false)).Succeeded);
    }

    [Fact]
    public async Task RememberedSession_RestoresBeforeExpiryExpiresAfterSevenDaysAndCanBeRevoked()
    {
        using var h = new AuthHarness();
        var (researcherId, _, _) = await h.RegisterResearcherAsync("0545556666", rememberDevice: true);

        var restored = await h.Sessions.TryRestoreRememberedSessionAsync();
        Assert.NotNull(restored);
        Assert.Equal(researcherId, restored!.ResearcherId);

        // Advance past 7-day maximum remembered lifetime -> expired!
        h.Clock.Advance(TimeSpan.FromDays(8));
        Assert.Null(await h.Sessions.TryRestoreRememberedSessionAsync());

        // Create fresh remembered session and explicitly revoke it.
        var session = await h.Sessions.CreateSessionAsync(researcherId, rememberDevice: true);
        Assert.NotNull(await h.Sessions.TryRestoreRememberedSessionAsync());
        await h.Sessions.RevokeSessionAsync(session.SessionId);
        Assert.Null(await h.Sessions.TryRestoreRememberedSessionAsync());
    }

    [Fact]
    public async Task ApplicationLock_BlocksProtectedServicesAndRequiresFreshTotpToUnlock()
    {
        using var h = new AuthHarness();
        var (_, secret, _) = await h.RegisterResearcherAsync("0547778888", rememberDevice: true);

        await h.LockService.LockAsync("Test lock");
        Assert.True(h.LockService.IsLocked);
        Assert.True(h.CurrentUser.IsLocked);

        // Protected profile service rejects access while locked!
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => h.Profiles.GetCurrentProfileAsync());

        // Invalid code fails to unlock.
        Assert.False((await h.LockService.UnlockWithTotpAsync("000000")).Succeeded);
        Assert.True(h.LockService.IsLocked);

        // Fresh valid TOTP unlocks cleanly.
        h.Clock.Advance(TimeSpan.FromSeconds(35));
        var freshCode = h.Totp.ComputeCode(secret, h.Clock.GetUtcNow().UtcDateTime);
        Assert.True((await h.LockService.UnlockWithTotpAsync(freshCode)).Succeeded);
        Assert.False(h.LockService.IsLocked);
        Assert.NotNull(await h.Profiles.GetCurrentProfileAsync());
    }

    [Fact]
    public async Task AccountDeletion_RemovesOnlyTargetResearcherAndPreservesSecondResearcher()
    {
        using var h = new AuthHarness();
        var (r1, secret1, _) = await h.RegisterResearcherAsync("0540001111");
        await h.Auth.LogoutAsync();
        var (r2, secret2, _) = await h.RegisterResearcherAsync("0540002222");
        await h.Auth.LogoutAsync();

        // Sign back in as Researcher 1 and delete account with fresh TOTP.
        h.Clock.Advance(TimeSpan.FromSeconds(35));
        var login1 = await h.Auth.LoginAsync("GH", "0540001111", h.Totp.ComputeCode(secret1, h.Clock.GetUtcNow().UtcDateTime), false);
        Assert.True(login1.Succeeded);

        h.Clock.Advance(TimeSpan.FromSeconds(35));
        var deleted = await h.Auth.DeleteAccountAsync(h.Totp.ComputeCode(secret1, h.Clock.GetUtcNow().UtcDateTime));
        Assert.True(deleted.Succeeded, deleted.ErrorMessage);
        Assert.False(h.CurrentUser.IsAuthenticated);

        // Researcher 2 can still sign in cleanly.
        h.Clock.Advance(TimeSpan.FromSeconds(35));
        var login2 = await h.Auth.LoginAsync("GH", "0540002222", h.Totp.ComputeCode(secret2, h.Clock.GetUtcNow().UtcDateTime), false);
        Assert.True(login2.Succeeded);
        Assert.Equal(r2, h.CurrentUser.ResearcherId);
    }
}
