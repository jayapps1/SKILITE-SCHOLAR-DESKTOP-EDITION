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

public sealed class CloudTotpAuthenticatorTests
{
    private sealed class AdjustableClock(DateTime startUtc) : TimeProvider
    {
        private DateTime _utc = DateTime.SpecifyKind(startUtc, DateTimeKind.Utc);
        public override DateTimeOffset GetUtcNow() => new(_utc, TimeSpan.Zero);
        public void Advance(TimeSpan delta) => _utc = _utc.Add(delta);
    }

    private static (CloudDbContext Db, PhoneVerificationService PhoneSvc, CloudTotpService TotpSvc, DevelopmentSmsInbox Inbox, AdjustableClock Clock)
        CreateHarness()
    {
        var dbOpts = new DbContextOptionsBuilder<CloudDbContext>()
            .UseSqlite("Data Source=:memory:")
            .Options;
        var db = new CloudDbContext(dbOpts);
        db.Database.OpenConnection();
        db.Database.EnsureCreated();

        var clock = new AdjustableClock(new DateTime(2026, 12, 18, 14, 0, 0, DateTimeKind.Utc));
        var inbox = new DevelopmentSmsInbox();
        var opts = Options.Create(new PhoneVerificationOptions
        {
            SmsProvider = "Development",
            AllowDevelopmentCodeInspection = true,
            IsProductionEnvironment = false,
            InternalAuthSecret = "test-cloud-totp-secret-material",
            CodeLifetimeSeconds = 300,
            ResendCooldownSeconds = 60,
            MaxVerificationAttempts = 5,
            MaxChallengesPerWindow = 5
        });

        var normalizer = new CloudPhoneNumberNormalizer();
        var sms = new ConfigurableSmsDeliveryProvider(opts, inbox, clock, NullLogger<ConfigurableSmsDeliveryProvider>.Instance);
        var phoneSvc = new PhoneVerificationService(db, normalizer, sms, opts, clock);
        var totpSvc = new CloudTotpService(db, normalizer, opts, clock);

        return (db, phoneSvc, totpSvc, inbox, clock);
    }

    private static async Task<Guid> CompleteVerifiedPhoneChallengeAsync(
        PhoneVerificationService phoneSvc,
        DevelopmentSmsInbox inbox,
        string phone)
    {
        var started = await phoneSvc.StartChallengeAsync(new StartPhoneVerificationRequest(phone, "+233", PhoneVerificationPurpose.Registration));
        Assert.True(started.Succeeded);
        var code = inbox.TryGetLatestForPhone(started.NormalizedPhoneNumber!)!.VerificationCode;
        var verified = await phoneSvc.VerifyChallengeAsync(new VerifyPhoneCodeRequest(started.ChallengeId!.Value, started.NormalizedPhoneNumber!, code));
        Assert.True(verified.Succeeded);
        return started.ChallengeId!.Value;
    }

    [Fact]
    public async Task CloudTotpEnrollment_RequiresIndependentOnlinePhoneVerification()
    {
        var (db, _, totpSvc, _, _) = CreateHarness();
        await using var _ = db;

        // Random/unverified challenge ID must be rejected
        var rejected = await totpSvc.BeginEnrollmentAsync(
            new BeginCloudTotpEnrollmentRequest("+233541234567", Guid.NewGuid()));

        Assert.False(rejected.Succeeded);
        Assert.Equal("ONLINE_VERIFICATION_REQUIRED", rejected.ErrorCode);
        Assert.Null(rejected.ManualSetupKey);
        Assert.Null(rejected.QrCodeDataUri);
    }

    [Fact]
    public async Task CloudTotp_Enrollment_SignInWithoutSms_ReplayProtection_And_Lockout()
    {
        var (db, phoneSvc, totpSvc, inbox, clock) = CreateHarness();
        await using var _ = db;

        const string phone = "+233547771122";
        var verifiedChallengeId = await CompleteVerifiedPhoneChallengeAsync(phoneSvc, inbox, phone);

        // 1. Begin enrollment -> generates standard otpauth URI, Base32 manual key, and PNG QR code
        var begin = await totpSvc.BeginEnrollmentAsync(new BeginCloudTotpEnrollmentRequest(phone, verifiedChallengeId, "kc-sub-1"));
        Assert.True(begin.Succeeded);
        Assert.NotNull(begin.CredentialId);
        Assert.NotNull(begin.ManualSetupKey);
        Assert.StartsWith("otpauth://totp/", begin.OtpAuthUri);
        Assert.Contains("Skilite%20Scholar%20Cloud", begin.OtpAuthUri);
        Assert.StartsWith("data:image/png;base64,", begin.QrCodeDataUri);

        // Not active until confirmed with valid 6-digit code
        var statusBefore = await totpSvc.GetStatusAsync(phone);
        Assert.False(statusBefore.HasActiveAuthenticator);

        // 2. Confirm enrollment with valid code computed from the manual setup key
        var secretBytes = CloudTotpService.FromBase32(begin.ManualSetupKey!);
        var enrollCode = CloudTotpService.ComputeTotpCode(secretBytes, clock.GetUtcNow().UtcDateTime);
        var confirmed = await totpSvc.ConfirmEnrollmentAsync(new ConfirmCloudTotpEnrollmentRequest(phone, begin.CredentialId!.Value, enrollCode));
        Assert.True(confirmed.Succeeded);

        var statusAfter = await totpSvc.GetStatusAsync(phone);
        Assert.True(statusAfter.HasActiveAuthenticator);
        Assert.False(statusAfter.IsLockedOut);

        // 3. Replaying the exact same enrollment code in the same 30s step is rejected
        var replay = await totpSvc.VerifySignInCodeAsync(new VerifyCloudTotpRequest(phone, enrollCode));
        Assert.False(replay.Succeeded);
        Assert.Equal("CODE_REPLAYED", replay.ErrorCode);

        // 4. Advance 35s to next time window -> passwordless sign-in succeeds WITHOUT sending any SMS!
        clock.Advance(TimeSpan.FromSeconds(35));
        var nextCode = CloudTotpService.ComputeTotpCode(secretBytes, clock.GetUtcNow().UtcDateTime);
        var signIn = await totpSvc.VerifySignInCodeAsync(new VerifyCloudTotpRequest(phone, nextCode));
        Assert.True(signIn.Succeeded);
        Assert.True(signIn.AuthenticatedWithCloudTotp);

        // 5. 5 consecutive wrong codes trigger temporary lockout
        clock.Advance(TimeSpan.FromSeconds(35));
        for (var i = 0; i < 4; i++)
        {
            var bad = await totpSvc.VerifySignInCodeAsync(new VerifyCloudTotpRequest(phone, "000000"));
            Assert.False(bad.Succeeded);
            Assert.Equal("INVALID_CODE", bad.ErrorCode);
        }

        var fifthBad = await totpSvc.VerifySignInCodeAsync(new VerifyCloudTotpRequest(phone, "000000"));
        Assert.False(fifthBad.Succeeded);
        Assert.Equal("LOCKED_OUT", fifthBad.ErrorCode);
        Assert.True(fifthBad.LockoutRemainingSeconds > 0);
    }

    [Fact]
    public async Task CloudTotp_RecoveryReset_PreservesExistingLinkedDevicesAndSubscriptions()
    {
        var (db, phoneSvc, totpSvc, inbox, clock) = CreateHarness();
        await using var _ = db;

        const string phone = "+233548882233";

        // Existing cloud account + linked desktop device
        var identitySvc = new CloudIdentityAndLinkingService(
            db, Options.Create(new CloudGatewayOptions { GrantDevTestManagedAiEntitlement = false }), clock);
        var linked = await identitySvc.LinkDeviceAsync(
            new VerifiedOnlineIdentity("http://localhost:8085/realms/skilite-dev", "sub-existing", null, "Kojo", phone, true),
            new LinkDesktopDeviceRequest("Research-PC", "fp-01"));

        // Enroll cloud authenticator
        var c1 = await CompleteVerifiedPhoneChallengeAsync(phoneSvc, inbox, phone);
        var begin = await totpSvc.BeginEnrollmentAsync(new BeginCloudTotpEnrollmentRequest(phone, c1));
        var secretBytes = CloudTotpService.FromBase32(begin.ManualSetupKey!);
        var code = CloudTotpService.ComputeTotpCode(secretBytes, clock.GetUtcNow().UtcDateTime);
        Assert.True((await totpSvc.ConfirmEnrollmentAsync(new ConfirmCloudTotpEnrollmentRequest(phone, begin.CredentialId!.Value, code))).Succeeded);
        Assert.True((await totpSvc.GetStatusAsync(phone)).HasActiveAuthenticator);

        // Perform recovery reset with a fresh verified phone challenge
        clock.Advance(TimeSpan.FromSeconds(75));
        var c2 = await CompleteVerifiedPhoneChallengeAsync(phoneSvc, inbox, phone);
        var reset = await totpSvc.ResetWithVerifiedPhoneAsync(new ResetCloudTotpRequest(phone, c2));
        Assert.True(reset.Succeeded);
        Assert.False((await totpSvc.GetStatusAsync(phone)).HasActiveAuthenticator);

        // Existing linked desktop device session remains valid and untouched!
        var sessionStillValid = await identitySvc.ValidateSessionTokenAsync(linked.DeviceSessionToken);
        Assert.NotNull(sessionStillValid);
        Assert.Equal(linked.Account.CloudAccountId, sessionStillValid!.CloudAccountId);
    }
}
