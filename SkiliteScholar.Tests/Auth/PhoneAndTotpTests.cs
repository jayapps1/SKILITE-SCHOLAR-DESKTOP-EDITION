using System.Text;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Infrastructure.Auth;

namespace SkiliteScholar.Tests.Auth;

public sealed class PhoneAndTotpTests
{
    private sealed class ControllableClock(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
        public override DateTimeOffset GetUtcNow() => _now;
    }

    [Theory]
    [InlineData("GH", "0541234567", "+233541234567")]
    [InlineData("GH", "054 123 4567", "+233541234567")]
    [InlineData("GH", "541234567", "+233541234567")]
    [InlineData("GH", "+233541234567", "+233541234567")]
    [InlineData("GH", "+233 0541234567", "+233541234567")]
    [InlineData("GB", "07700900123", "+447700900123")]
    [InlineData("US", "202-555-0199", "+12025550199")]
    [InlineData("OTHER", "+4915123456789", "+4915123456789")]
    public void PhoneNumberNormalizer_NormalizesValidNumbersToE164(string countryIso, string raw, string expected)
    {
        var normalizer = new PhoneNumberNormalizer();
        var result = normalizer.Normalize(countryIso, raw);

        Assert.True(result.IsValid, result.ErrorMessage);
        Assert.Equal(expected, result.NormalizedE164);
    }

    [Theory]
    [InlineData("GH", "")]
    [InlineData("GH", "123")]
    [InlineData("GH", "054-ABC-4567")]
    [InlineData("OTHER", "not-a-phone")]
    [InlineData("OTHER", "+0123456789")]
    public void PhoneNumberNormalizer_RejectsInvalidPhoneNumbers(string countryIso, string raw)
    {
        var normalizer = new PhoneNumberNormalizer();
        var result = normalizer.Normalize(countryIso, raw);

        Assert.False(result.IsValid);
        Assert.Null(result.NormalizedE164);
    }

    [Theory]
    // RFC 6238 Appendix B SHA-1 test vectors (6-digit truncation of the 8-digit vectors)
    [InlineData(59L, "287082")]
    [InlineData(1111111109L, "081804")]
    [InlineData(1111111111L, "050471")]
    [InlineData(1234567890L, "005924")]
    [InlineData(2000000000L, "279037")]
    public void TotpService_MatchesRfc6238Sha1TestVectors(long unixSeconds, string expectedSixDigitCode)
    {
        var service = new TotpService();
        var rfcSecret = Encoding.ASCII.GetBytes("12345678901234567890");
        var utc = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).UtcDateTime;

        var computed = service.ComputeCode(rfcSecret, utc);
        Assert.Equal(expectedSixDigitCode, computed);

        var verify = service.VerifyCode(rfcSecret, expectedSixDigitCode, utc, lastAcceptedTimeStep: -1);
        Assert.True(verify.IsValid);
        Assert.Equal(unixSeconds / 30, verify.MatchedTimeStep);
    }

    [Fact]
    public void TotpService_EnforcesClockToleranceAndReplayPrevention()
    {
        var service = new TotpService();
        var secret = service.GenerateSecret();
        var baseTime = new DateTime(2026, 12, 17, 12, 0, 15, DateTimeKind.Utc);
        var codeAtT0 = service.ComputeCode(secret, baseTime);

        // Within ±1 step (30s later) succeeds.
        var withinTolerance = service.VerifyCode(secret, codeAtT0, baseTime.AddSeconds(30), lastAcceptedTimeStep: -1, allowedDriftSteps: 1);
        Assert.True(withinTolerance.IsValid);

        // Replaying the same time step is rejected.
        var replayed = service.VerifyCode(secret, codeAtT0, baseTime.AddSeconds(30), lastAcceptedTimeStep: withinTolerance.MatchedTimeStep, allowedDriftSteps: 1);
        Assert.False(replayed.IsValid);
        Assert.True(replayed.WasReplayed);

        // Outside ±1 step (90s later = 3 steps) is rejected as expired.
        var expired = service.VerifyCode(secret, codeAtT0, baseTime.AddSeconds(90), lastAcceptedTimeStep: -1, allowedDriftSteps: 1);
        Assert.False(expired.IsValid);
        Assert.False(expired.WasReplayed);
    }

    [Fact]
    public void TotpService_GeneratesLocalQrCodePng()
    {
        var service = new TotpService();
        var secret = service.GenerateSecret();
        var uri = service.BuildOtpAuthUri("Skilite Scholar", "+233541234567", secret);

        Assert.StartsWith("otpauth://totp/", uri);
        var png = service.GenerateQrCodePng(uri);
        Assert.True(png.Length > 100);
        // PNG magic header
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, png[..4]);
    }

    [Fact]
    public void TotpEnrollmentService_ExpiresPendingEnrollmentsAndLimitsFailedAttempts()
    {
        var clock = new ControllableClock(new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero));
        var totp = new TotpService();
        var enrollmentService = new TotpEnrollmentService(totp, clock, enrollmentLifetime: TimeSpan.FromMinutes(5), maxVerificationAttempts: 3);

        var pending = enrollmentService.StartRegistrationEnrollment("+233541234567", "GH", "+233");

        // Advance past expiration.
        clock.Advance(TimeSpan.FromMinutes(6));
        var expiredResult = enrollmentService.VerifyEnrollmentCode(pending.EnrollmentId, "000000");
        Assert.False(expiredResult.Succeeded);
        Assert.True(expiredResult.IsExpired);

        // Fresh enrollment fails after 3 invalid attempts.
        var pending2 = enrollmentService.StartRegistrationEnrollment("+233541234567", "GH", "+233");
        Assert.False(enrollmentService.VerifyEnrollmentCode(pending2.EnrollmentId, "000000").AttemptsExceeded);
        Assert.False(enrollmentService.VerifyEnrollmentCode(pending2.EnrollmentId, "000000").AttemptsExceeded);
        Assert.True(enrollmentService.VerifyEnrollmentCode(pending2.EnrollmentId, "000000").AttemptsExceeded);
    }

    [Fact]
    public void RecoveryCodeService_GeneratesTenUniqueCodesAndVerifiesPbkdf2Hashes()
    {
        var service = new RecoveryCodeService();
        var codes = service.GenerateCodes(10);

        Assert.Equal(10, codes.Count);
        Assert.Equal(10, codes.Distinct().Count());

        var hash = service.HashCode(codes[0]);
        Assert.DoesNotContain(codes[0], hash, StringComparison.OrdinalIgnoreCase);
        Assert.True(service.VerifyCode(codes[0], hash));
        Assert.True(service.VerifyCode(codes[0].ToLowerInvariant().Replace("-", " "), hash));
        Assert.False(service.VerifyCode(codes[1], hash));
    }
}
