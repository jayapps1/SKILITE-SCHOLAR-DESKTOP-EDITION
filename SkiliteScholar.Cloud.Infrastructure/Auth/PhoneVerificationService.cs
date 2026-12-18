using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkiliteScholar.Cloud.Application.Auth;
using SkiliteScholar.Cloud.Domain;
using SkiliteScholar.Cloud.Infrastructure.Persistence;

namespace SkiliteScholar.Cloud.Infrastructure.Auth;

/// <summary>
/// Server-controlled SMS OTP phone verification service.
/// Enforces E.164 normalization, cryptographically random short-lived codes, salted SHA-256 hashing,
/// resend cooldowns, sliding-window rate limiting, attempt lockouts, and single-use replay protection.
/// </summary>
public sealed class PhoneVerificationService(
    CloudDbContext db,
    ICloudPhoneNumberNormalizer normalizer,
    ISmsDeliveryProvider smsProvider,
    IOptions<PhoneVerificationOptions> options,
    TimeProvider timeProvider) : IPhoneVerificationService
{
    public async Task<StartPhoneVerificationResponse> StartChallengeAsync(
        StartPhoneVerificationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var opts = options.Value;
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        var norm = normalizer.Normalize(request.PhoneNumber, request.DefaultCountryDialCode);
        if (!norm.IsValid || string.IsNullOrWhiteSpace(norm.NormalizedE164))
        {
            return new StartPhoneVerificationResponse(
                false, null, null, null, 0, 0,
                "INVALID_PHONE",
                norm.ErrorMessage ?? "Enter a valid international phone number.");
        }

        var phone = norm.NormalizedE164;

        // 1. Resend cooldown check
        var latest = await db.PhoneVerificationChallenges
            .Where(c => c.NormalizedPhoneNumber == phone)
            .OrderByDescending(c => c.CreatedUtc)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (latest is not null && latest.ResendAvailableUtc > utcNow && latest.Status == PhoneVerificationStatus.Pending)
        {
            var waitSeconds = Math.Max(1, (int)Math.Ceiling((latest.ResendAvailableUtc - utcNow).TotalSeconds));
            return new StartPhoneVerificationResponse(
                false,
                latest.Id,
                phone,
                ConfigurableSmsDeliveryProvider.MaskPhone(phone),
                Math.Max(0, (int)(latest.ExpiresUtc - utcNow).TotalSeconds),
                waitSeconds,
                "RESEND_COOLDOWN",
                $"Please wait {waitSeconds} seconds before requesting a new verification code.");
        }

        // 2. Sliding-window rate limit check
        var windowStart = utcNow.AddMinutes(-Math.Max(1, opts.RateLimitWindowMinutes));
        var recentCount = await db.PhoneVerificationChallenges
            .CountAsync(c => c.NormalizedPhoneNumber == phone && c.CreatedUtc >= windowStart, cancellationToken)
            .ConfigureAwait(false);

        if (recentCount >= Math.Max(1, opts.MaxChallengesPerWindow))
        {
            return new StartPhoneVerificationResponse(
                false, null, phone, ConfigurableSmsDeliveryProvider.MaskPhone(phone), 0, opts.ResendCooldownSeconds,
                "RATE_LIMITED",
                "Too many verification requests for this phone number. Please wait a few minutes and try again.");
        }

        // 3. Expire any previous pending challenges for this phone so only the latest code is valid
        var activePending = await db.PhoneVerificationChallenges
            .Where(c => c.NormalizedPhoneNumber == phone && c.Status == PhoneVerificationStatus.Pending)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var prior in activePending)
        {
            prior.Status = PhoneVerificationStatus.Expired;
        }

        // 4. Generate cryptographically random 6-digit code (never a static/universal code)
        var codeLength = Math.Clamp(opts.CodeLength, 6, 8);
        var code = GenerateRandomNumericCode(codeLength);
        var salt = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        var codeHash = ComputeSaltedHash(phone, code, salt);

        var lifetime = TimeSpan.FromSeconds(Math.Max(60, opts.CodeLifetimeSeconds));
        var cooldown = Math.Max(15, opts.ResendCooldownSeconds);

        var delivery = await smsProvider.SendVerificationCodeAsync(
            new SmsDeliveryRequest(phone, code, request.Purpose, lifetime),
            cancellationToken).ConfigureAwait(false);

        if (!delivery.Succeeded)
        {
            return new StartPhoneVerificationResponse(
                false, null, phone, ConfigurableSmsDeliveryProvider.MaskPhone(phone), 0, 0,
                "SMS_DELIVERY_FAILED",
                delivery.ErrorMessage ?? "Verification code could not be sent. Please try again later.");
        }

        var challenge = new PhoneVerificationChallenge
        {
            Id = Guid.NewGuid(),
            NormalizedPhoneNumber = phone,
            Purpose = request.Purpose,
            CodeHash = codeHash,
            Salt = salt,
            AttemptCount = 0,
            MaxAttempts = Math.Max(1, opts.MaxVerificationAttempts),
            Status = PhoneVerificationStatus.Pending,
            CreatedUtc = utcNow,
            ExpiresUtc = utcNow.Add(lifetime),
            ResendAvailableUtc = utcNow.AddSeconds(cooldown),
            DeliveryProvider = delivery.ProviderName,
            ClientContextHash = string.IsNullOrWhiteSpace(request.ClientContextKey)
                ? null
                : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.ClientContextKey.Trim())))
        };

        db.PhoneVerificationChallenges.Add(challenge);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new StartPhoneVerificationResponse(
            true,
            challenge.Id,
            phone,
            ConfigurableSmsDeliveryProvider.MaskPhone(phone),
            (int)lifetime.TotalSeconds,
            cooldown);
    }

    public async Task<VerifyPhoneCodeResponse> VerifyChallengeAsync(
        VerifyPhoneCodeRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        var norm = normalizer.Normalize(request.PhoneNumber);
        if (!norm.IsValid || string.IsNullOrWhiteSpace(norm.NormalizedE164))
        {
            return new VerifyPhoneCodeResponse(false, null, false, null, 0, "INVALID_PHONE", "Enter a valid phone number.");
        }

        var phone = norm.NormalizedE164;
        var cleanCode = new string((request.Code ?? string.Empty).Where(char.IsDigit).ToArray());
        if (cleanCode.Length < 6)
        {
            return new VerifyPhoneCodeResponse(false, phone, false, null, 0, "INVALID_CODE_FORMAT", "Enter the 6-digit verification code.");
        }

        var challenge = await db.PhoneVerificationChallenges
            .FirstOrDefaultAsync(c => c.Id == request.ChallengeId && c.NormalizedPhoneNumber == phone, cancellationToken)
            .ConfigureAwait(false);

        if (challenge is null)
        {
            return new VerifyPhoneCodeResponse(false, phone, false, null, 0, "CHALLENGE_NOT_FOUND", "Verification session not found. Request a new code.");
        }

        // Single-use replay protection
        if (challenge.Status is PhoneVerificationStatus.Consumed or PhoneVerificationStatus.Verified)
        {
            return new VerifyPhoneCodeResponse(false, phone, false, null, 0, "CODE_ALREADY_USED", "This verification code has already been used. Request a new code.");
        }

        if (challenge.Status == PhoneVerificationStatus.Locked || challenge.AttemptCount >= challenge.MaxAttempts)
        {
            challenge.Status = PhoneVerificationStatus.Locked;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return new VerifyPhoneCodeResponse(false, phone, false, null, 0, "TOO_MANY_ATTEMPTS", "Too many incorrect attempts. Request a new verification code.");
        }

        if (challenge.Status == PhoneVerificationStatus.Expired || challenge.ExpiresUtc <= utcNow)
        {
            challenge.Status = PhoneVerificationStatus.Expired;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return new VerifyPhoneCodeResponse(false, phone, false, null, 0, "CODE_EXPIRED", "This verification code has expired. Request a new code.");
        }

        var expectedBytes = Convert.FromHexString(challenge.CodeHash);
        var actualBytes = Convert.FromHexString(ComputeSaltedHash(phone, cleanCode, challenge.Salt));
        var isMatch = CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);

        if (!isMatch)
        {
            challenge.AttemptCount++;
            var remaining = Math.Max(0, challenge.MaxAttempts - challenge.AttemptCount);
            if (remaining == 0)
            {
                challenge.Status = PhoneVerificationStatus.Locked;
            }
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            return new VerifyPhoneCodeResponse(
                false,
                phone,
                false,
                null,
                remaining,
                remaining == 0 ? "TOO_MANY_ATTEMPTS" : "INVALID_CODE",
                remaining == 0
                    ? "Too many incorrect attempts. Request a new verification code."
                    : $"Incorrect verification code. {remaining} {(remaining == 1 ? "attempt" : "attempts")} remaining.");
        }

        // Mark verified and immediately consumed to prevent any replay
        challenge.Status = PhoneVerificationStatus.Consumed;
        challenge.VerifiedUtc = utcNow;
        challenge.ConsumedUtc = utcNow;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new VerifyPhoneCodeResponse(
            true,
            phone,
            true,
            utcNow,
            Math.Max(0, challenge.MaxAttempts - challenge.AttemptCount));
    }

    private static string GenerateRandomNumericCode(int digits)
    {
        var max = (int)Math.Pow(10, digits);
        var value = RandomNumberGenerator.GetInt32(0, max);
        return value.ToString($"D{digits}");
    }

    private static string ComputeSaltedHash(string normalizedPhone, string code, string salt)
    {
        var input = Encoding.UTF8.GetBytes($"{normalizedPhone}|{code}|{salt}");
        return Convert.ToHexString(SHA256.HashData(input));
    }
}
