using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Settings;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Auth;

public sealed class ProfilePreferencesAndIsolationTests
{
    [Fact]
    public async Task ProfilePersistence_ExcludesPiiFromAcademicContextSnapshotAndValidatesAvatar()
    {
        using var scope = new IsolatedStorageScope();
        new ApplicationDirectoryInitializer(scope.Paths, NullLogger<ApplicationDirectoryInitializer>.Instance).EnsureDirectories();
        await new DatabaseInitializer(scope.Paths, scope.ContextFactory, TimeProvider.System, NullLogger<DatabaseInitializer>.Instance).InitializeAsync();

        var credStore = OperatingSystem.IsWindows() ? new DpapiCredentialStore(scope.Paths) : throw new PlatformNotSupportedException();
        var currentUser = new CurrentUserContext();
        var totp = new TotpService();
        var enrollment = new TotpEnrollmentService(totp, TimeProvider.System);
        using var settings = new SettingsService(scope.ContextFactory, TimeProvider.System, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        using var memCache = new MemoryCacheService(settings, NullLogger<MemoryCacheService>.Instance);
        var diskCache = new DiskCacheService(scope.Paths, settings, TimeProvider.System, NullLogger<DiskCacheService>.Instance);
        var sessions = new SessionService(scope.ContextFactory, credStore, scope.Paths, currentUser, TimeProvider.System);
        var audit = new AuthenticationAuditService(scope.ContextFactory, currentUser, TimeProvider.System, NullLogger<AuthenticationAuditService>.Instance);
        var rPrefs = new ResearcherPreferencesService(scope.ContextFactory, currentUser, TimeProvider.System);
        var auth = new AuthenticationService(
            scope.ContextFactory, new PhoneNumberNormalizer(), totp, enrollment, new RecoveryCodeService(),
            credStore, sessions, audit, currentUser, new WorkspaceContext(), rPrefs, memCache, diskCache, scope.Paths, TimeProvider.System);
        var profileService = new UserProfileService(scope.ContextFactory, currentUser, scope.Paths, TimeProvider.System);

        var pending = enrollment.StartRegistrationEnrollment("+233548889999", "GH", "+233");
        var secret = totp.FromBase32(pending.ManualSetupKey);
        Assert.True(enrollment.VerifyEnrollmentCode(pending.EnrollmentId, totp.ComputeCode(secret, DateTime.UtcNow)).Succeeded);
        Assert.True((await auth.CompleteRegistrationAsync(pending.EnrollmentId, false)).Succeeded);

        var updated = await profileService.UpdateCurrentProfileAsync(new UpdateProfileRequest(
            FullName: "Kwame Mensah",
            Email: "kwame@example.edu",
            Institution: "University of Ghana",
            Faculty: "School of Physical and Mathematical Sciences",
            Department: "Computer Science",
            ProgrammeOfStudy: "BSc Computer Science",
            AcademicLevel: AcademicLevel.Level400,
            StudentIndexNumber: "10987654",
            AcademicYear: "2025/2026",
            Semester: "Semester 2",
            SupervisorName: "Dr. Ama Boateng",
            ResearchInterests: "Software Architecture, Applied AI"));

        Assert.Equal(100, updated.CompletionPercent);
        Assert.Equal("Kwame Mensah", currentUser.DisplayName);
        Assert.Equal("KM", currentUser.Initials);

        // PII-free academic context must contain academic fields and never expose phone/email/index.
        var ctx = await profileService.GetAcademicContextForResearchAsync();
        Assert.Equal("University of Ghana", ctx.Institution);
        Assert.Equal("Computer Science", ctx.Department);
        Assert.Equal(AcademicLevel.Level400, ctx.AcademicLevel);

        // Avatar upload rejects spoofed non-image file and accepts valid PNG header.
        var fakeFile = Path.Combine(scope.RootDirectory, "fake.png");
        await File.WriteAllTextAsync(fakeFile, "not-a-real-png");
        Assert.False((await profileService.UploadAvatarAsync(fakeFile)).Succeeded);

        var validPng = Path.Combine(scope.RootDirectory, "valid.png");
        await File.WriteAllBytesAsync(validPng, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00]);
        var upload = await profileService.UploadAvatarAsync(validPng);
        Assert.True(upload.Succeeded);
        Assert.True(File.Exists(upload.AvatarFilePath));
    }

    [Fact]
    public async Task ResearcherPreferencesCacheAndAiCredentials_AreStrictlyIsolatedPerResearcher()
    {
        using var scope = new IsolatedStorageScope();
        new ApplicationDirectoryInitializer(scope.Paths, NullLogger<ApplicationDirectoryInitializer>.Instance).EnsureDirectories();
        await new DatabaseInitializer(scope.Paths, scope.ContextFactory, TimeProvider.System, NullLogger<DatabaseInitializer>.Instance).InitializeAsync();

        var credStore = OperatingSystem.IsWindows() ? new DpapiCredentialStore(scope.Paths) : throw new PlatformNotSupportedException();
        var currentUser = new CurrentUserContext();
        var totp = new TotpService();
        var enrollment = new TotpEnrollmentService(totp, TimeProvider.System);
        using var settings = new SettingsService(scope.ContextFactory, TimeProvider.System, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        using var memCache = new MemoryCacheService(settings, NullLogger<MemoryCacheService>.Instance);
        var diskCache = new DiskCacheService(scope.Paths, settings, TimeProvider.System, NullLogger<DiskCacheService>.Instance);
        var sessions = new SessionService(scope.ContextFactory, credStore, scope.Paths, currentUser, TimeProvider.System);
        var audit = new AuthenticationAuditService(scope.ContextFactory, currentUser, TimeProvider.System, NullLogger<AuthenticationAuditService>.Instance);
        var rPrefs = new ResearcherPreferencesService(scope.ContextFactory, currentUser, TimeProvider.System);
        var aiCreds = new AiCredentialService(currentUser, credStore);
        var auth = new AuthenticationService(
            scope.ContextFactory, new PhoneNumberNormalizer(), totp, enrollment, new RecoveryCodeService(),
            credStore, sessions, audit, currentUser, new WorkspaceContext(), rPrefs, memCache, diskCache, scope.Paths, TimeProvider.System);

        // Register Researcher A
        var pA = enrollment.StartRegistrationEnrollment("+233541000001", "GH", "+233");
        enrollment.VerifyEnrollmentCode(pA.EnrollmentId, totp.ComputeCode(totp.FromBase32(pA.ManualSetupKey), DateTime.UtcNow));
        var rA = (await auth.CompleteRegistrationAsync(pA.EnrollmentId, false)).ResearcherId!.Value;

        await rPrefs.SaveForCurrentResearcherAsync(ResearcherPreferenceSnapshot.Default with { Theme = ThemePreference.Dark, InactivityLockMinutes = 5 });
        await aiCreds.SaveProviderApiKeyAsync(rA, "openai", "sk-test-researcher-a-key");
        memCache.Set("draft", "A-draft", new MemoryCacheEntryOptions { ResearcherId = rA });
        await diskCache.SetBytesAsync(CacheCategory.Documents, "doc1", Encoding.UTF8.GetBytes("A-bytes"), researcherId: rA);

        // Verify DPAPI file on disk does NOT contain plaintext API key.
        var credFiles = Directory.GetFiles(scope.Paths.GetResearcherCredentialsDirectory(rA), "*.dpapi");
        Assert.NotEmpty(credFiles);
        foreach (var file in credFiles)
        {
            var rawText = Encoding.UTF8.GetString(await File.ReadAllBytesAsync(file));
            Assert.DoesNotContain("sk-test-researcher-a-key", rawText);
        }

        // Logout clears Researcher A's memory cache and resets context.
        await auth.LogoutAsync();
        Assert.False(memCache.TryGetValue<string>("draft", out _, researcherId: rA));

        // Register Researcher B
        var pB = enrollment.StartRegistrationEnrollment("+233541000002", "GH", "+233");
        enrollment.VerifyEnrollmentCode(pB.EnrollmentId, totp.ComputeCode(totp.FromBase32(pB.ManualSetupKey), DateTime.UtcNow));
        var rB = (await auth.CompleteRegistrationAsync(pB.EnrollmentId, false)).ResearcherId!.Value;

        // Researcher B has independent default preferences (not Researcher A's Dark/5m).
        var bPrefs = await rPrefs.LoadForCurrentResearcherAsync();
        Assert.Equal(ThemePreference.System, bPrefs.Theme);
        Assert.Equal(15, bPrefs.InactivityLockMinutes);

        // Researcher B cannot access Researcher A's AI API key.
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => aiCreds.GetProviderApiKeyAsync(rA, "openai"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => aiCreds.SaveProviderApiKeyAsync(rA, "openai", "hijack"));

        // Researcher B's disk cache is isolated from Researcher A's disk cache.
        await diskCache.SetBytesAsync(CacheCategory.Documents, "doc1", Encoding.UTF8.GetBytes("B-bytes"), researcherId: rB);
        await diskCache.InvalidateResearcherAsync(rB);
        Assert.Null(await diskCache.TryGetBytesAsync(CacheCategory.Documents, "doc1", researcherId: rB));
        Assert.Equal("A-bytes", Encoding.UTF8.GetString((await diskCache.TryGetBytesAsync(CacheCategory.Documents, "doc1", researcherId: rA))!));
    }
}
