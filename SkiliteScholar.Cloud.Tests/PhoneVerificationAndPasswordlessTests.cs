using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SkiliteScholar.Cloud.Application;
using SkiliteScholar.Cloud.Application.Auth;
using SkiliteScholar.Cloud.Domain;
using SkiliteScholar.Cloud.Infrastructure.Auth;
using SkiliteScholar.Cloud.Infrastructure.Persistence;
using SkiliteScholar.Cloud.Infrastructure.Services;
using Xunit;

namespace SkiliteScholar.Cloud.Tests;

public sealed class PhoneVerificationAndPasswordlessTests
{
    private sealed class AdjustableTimeProvider(DateTime startUtc) : TimeProvider
    {
        private DateTime _utc = DateTime.SpecifyKind(startUtc, DateTimeKind.Utc);
        public override DateTimeOffset GetUtcNow() => new(_utc, TimeSpan.Zero);
        public void Advance(TimeSpan delta) => _utc = _utc.Add(delta);
    }

    private static (CloudDbContext Db, PhoneVerificationService Service, DevelopmentSmsInbox Inbox, AdjustableTimeProvider Clock)
        CreateHarness(PhoneVerificationOptions? opts = null)
    {
        var dbOpts = new DbContextOptionsBuilder<CloudDbContext>()
            .UseSqlite("Data Source=:memory:")
            .Options;
        var db = new CloudDbContext(dbOpts);
        db.Database.OpenConnection();
        db.Database.EnsureCreated();

        var clock = new AdjustableTimeProvider(new DateTime(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc));
        var inbox = new DevelopmentSmsInbox();
        var effectiveOpts = opts ?? new PhoneVerificationOptions
        {
            SmsProvider = "Development",
            AllowDevelopmentCodeInspection = true,
            IsProductionEnvironment = false,
            CodeLifetimeSeconds = 300,
            ResendCooldownSeconds = 60,
            MaxVerificationAttempts = 3,
            MaxChallengesPerWindow = 3,
            RateLimitWindowMinutes = 15
        };

        var sms = new ConfigurableSmsDeliveryProvider(
            Options.Create(effectiveOpts),
            inbox,
            clock,
            NullLogger<ConfigurableSmsDeliveryProvider>.Instance);

        var service = new PhoneVerificationService(
            db,
            new CloudPhoneNumberNormalizer(),
            sms,
            Options.Create(effectiveOpts),
            clock);

        return (db, service, inbox, clock);
    }

    [Theory]
    [InlineData("0541234567", "+233", true, "+233541234567")]
    [InlineData("054 123 4567", "+233", true, "+233541234567")]
    [InlineData("+233541234567", "+233", true, "+233541234567")]
    [InlineData("+447911123456", "+233", true, "+447911123456")]
    [InlineData("+14155552671", "+233", true, "+14155552671")]
    [InlineData("05412", "+233", false, null)]
    [InlineData("not-a-phone", "+233", false, null)]
    public void CloudPhoneNumberNormalizer_HandlesGhanaDefaultAndInternationalNumbers(
        string raw, string defaultDial, bool expectedValid, string? expectedE164)
    {
        var normalizer = new CloudPhoneNumberNormalizer();
        var result = normalizer.Normalize(raw, defaultDial);

        Assert.Equal(expectedValid, result.IsValid);
        Assert.Equal(expectedE164, result.NormalizedE164);
    }

    [Fact]
    public async Task PhoneVerification_EnforcesReplayProtection_Expiry_And_AttemptLimits()
    {
        var (db, service, inbox, clock) = CreateHarness();
        await using var _ = db;

        // 1. Start challenge & verify once
        var started = await service.StartChallengeAsync(new StartPhoneVerificationRequest("0541112233", "+233", PhoneVerificationPurpose.Registration));
        Assert.True(started.Succeeded);
        Assert.NotNull(started.ChallengeId);
        Assert.Equal("+233541112233", started.NormalizedPhoneNumber);

        var devRecord = inbox.TryGetLatestForPhone("+233541112233");
        Assert.NotNull(devRecord);
        Assert.Equal(6, devRecord.VerificationCode.Length);

        // Wrong code decrements attempts
        var wrong = await service.VerifyChallengeAsync(new VerifyPhoneCodeRequest(started.ChallengeId.Value, "+233541112233", "000000"));
        Assert.False(wrong.Succeeded);
        Assert.Equal("INVALID_CODE", wrong.ErrorCode);
        Assert.Equal(2, wrong.RemainingAttempts);

        // Correct code succeeds
        var verified = await service.VerifyChallengeAsync(new VerifyPhoneCodeRequest(started.ChallengeId.Value, "+233541112233", devRecord.VerificationCode));
        Assert.True(verified.Succeeded);
        Assert.True(verified.PhoneVerified);

        // Replay of the exact same code is rejected
        var replay = await service.VerifyChallengeAsync(new VerifyPhoneCodeRequest(started.ChallengeId.Value, "+233541112233", devRecord.VerificationCode));
        Assert.False(replay.Succeeded);
        Assert.Equal("CODE_ALREADY_USED", replay.ErrorCode);

        // 2. Expiry enforcement
        clock.Advance(TimeSpan.FromSeconds(70));
        var started2 = await service.StartChallengeAsync(new StartPhoneVerificationRequest("+233541112233", "+233", PhoneVerificationPurpose.SignIn));
        Assert.True(started2.Succeeded);
        var code2 = inbox.TryGetLatestForPhone("+233541112233")!.VerificationCode;

        clock.Advance(TimeSpan.FromMinutes(6));
        var expired = await service.VerifyChallengeAsync(new VerifyPhoneCodeRequest(started2.ChallengeId!.Value, "+233541112233", code2));
        Assert.False(expired.Succeeded);
        Assert.Equal("CODE_EXPIRED", expired.ErrorCode);
    }

    [Fact]
    public async Task PhoneVerification_EnforcesResendCooldown_And_RateLimit()
    {
        var (db, service, _, clock) = CreateHarness();
        await using var _ = db;

        var c1 = await service.StartChallengeAsync(new StartPhoneVerificationRequest("+233542223344"));
        Assert.True(c1.Succeeded);

        // Immediate resend blocked by cooldown
        var blockedCooldown = await service.StartChallengeAsync(new StartPhoneVerificationRequest("+233542223344"));
        Assert.False(blockedCooldown.Succeeded);
        Assert.Equal("RESEND_COOLDOWN", blockedCooldown.ErrorCode);

        clock.Advance(TimeSpan.FromSeconds(65));
        Assert.True((await service.StartChallengeAsync(new StartPhoneVerificationRequest("+233542223344"))).Succeeded);

        clock.Advance(TimeSpan.FromSeconds(65));
        Assert.True((await service.StartChallengeAsync(new StartPhoneVerificationRequest("+233542223344"))).Succeeded);

        // 4th challenge within 15-minute window is rate limited
        clock.Advance(TimeSpan.FromSeconds(65));
        var rateLimited = await service.StartChallengeAsync(new StartPhoneVerificationRequest("+233542223344"));
        Assert.False(rateLimited.Succeeded);
        Assert.Equal("RATE_LIMITED", rateLimited.ErrorCode);
    }

    [Fact]
    public async Task ProductionSmsGuard_BlocksDevelopmentProvider_And_FailsClosedWhenUnconfigured()
    {
        // Development provider must be rejected in Production
        var (db1, prodDevService, _, _) = CreateHarness(new PhoneVerificationOptions
        {
            SmsProvider = "Development",
            IsProductionEnvironment = true
        });
        await using (db1)
        {
            var res = await prodDevService.StartChallengeAsync(new StartPhoneVerificationRequest("+233543334455"));
            Assert.False(res.Succeeded);
            Assert.Equal("SMS_DELIVERY_FAILED", res.ErrorCode);
        }

        // Configured provider without live authorization / HTTPS endpoint must fail securely
        var (db2, unconfiguredProd, _, _) = CreateHarness(new PhoneVerificationOptions
        {
            SmsProvider = "Configured",
            AuthorizeLiveSmsDelivery = false,
            IsProductionEnvironment = true
        });
        await using (db2)
        {
            var res = await unconfiguredProd.StartChallengeAsync(new StartPhoneVerificationRequest("+233543334455"));
            Assert.False(res.Succeeded);
            Assert.Equal("SMS_DELIVERY_FAILED", res.ErrorCode);
        }
    }

    [Fact]
    public async Task CloudIdentity_PreventsDuplicatePhoneAccounts_NeverAutoMerges_And_RevokesDevices()
    {
        var (db, _, _, clock) = CreateHarness();
        await using var _ = db;

        var identitySvc = new CloudIdentityAndLinkingService(
            db,
            Options.Create(new CloudGatewayOptions { GrantDevTestManagedAiEntitlement = false }),
            clock);

        var id1 = new VerifiedOnlineIdentity(
            "http://localhost:8085/realms/skilite-dev",
            "sub-user-1",
            null,
            "Ama Osei",
            "+233549998877",
            PhoneNumberVerified: true,
            FirstName: "Ama",
            LastName: "Osei");

        var linked = await identitySvc.LinkDeviceAsync(id1, new LinkDesktopDeviceRequest("Laptop-A", "fp-a"));
        Assert.Equal("+233549998877", linked.Account.NormalizedPhoneNumber);
        Assert.True(linked.Account.PhoneVerified);
        Assert.Equal(CloudPlanTier.Starter, linked.Account.PlanTier);

        // Distinct subject attempting to claim the same verified phone must be rejected (no auto-merge)
        var duplicateSubject = new VerifiedOnlineIdentity(
            "http://localhost:8085/realms/skilite-dev",
            "sub-user-2",
            null,
            "Imposter",
            "+233549998877",
            PhoneNumberVerified: true);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            identitySvc.EnsureAccountForVerifiedIdentityAsync(duplicateSubject));

        // Revoked device token must immediately fail session validation
        var validBefore = await identitySvc.ValidateSessionTokenAsync(linked.DeviceSessionToken);
        Assert.NotNull(validBefore);

        Assert.True(await identitySvc.RevokeConnectionAsync(linked.Account.CloudAccountId, linked.ConnectionId));
        var validAfter = await identitySvc.ValidateSessionTokenAsync(linked.DeviceSessionToken);
        Assert.Null(validAfter);
    }
}
