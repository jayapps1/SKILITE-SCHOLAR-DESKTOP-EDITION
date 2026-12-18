using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QRCoder;
using SkiliteScholar.Cloud.Application.Auth;
using SkiliteScholar.Cloud.Domain;
using SkiliteScholar.Cloud.Infrastructure.Persistence;

namespace SkiliteScholar.Cloud.Infrastructure.Auth;

/// <summary>
/// Server-side RFC 6238 TOTP (HMAC-SHA1, 6 digits, 30-second step) service for Skilite Cloud accounts.
/// Compatible with Google Authenticator, Microsoft Authenticator, 2FAS, and other standard TOTP apps.
/// Enforces:
/// - Independent server-verified phone ownership proof before initial enrollment or recovery reset.
/// - AES-256-GCM encrypted secret storage at rest (never plaintext, never synced from local desktop).
/// - Strict replay protection via LastAcceptedTimeStep.
/// - Attempt limits (5 failed attempts -> 15-minute lockout).
/// </summary>
public sealed class CloudTotpService(
    CloudDbContext db,
    ICloudPhoneNumberNormalizer normalizer,
    IOptions<PhoneVerificationOptions> options,
    TimeProvider timeProvider) : ICloudTotpService
{
    private const string DefaultIssuer = "Skilite Scholar Cloud";
    private const int TotpDigits = 6;
    private const int TotpPeriodSeconds = 30;
    private const int AllowedDriftSteps = 1;
    private const int MaxFailedAttempts = 5;
    private static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan EnrollmentProofMaxAge = TimeSpan.FromMinutes(15);
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public async Task<CloudTotpStatusResponse> GetStatusAsync(string phoneNumber, CancellationToken cancellationToken = default)
    {
        var norm = normalizer.Normalize(phoneNumber);
        if (!norm.IsValid || string.IsNullOrWhiteSpace(norm.NormalizedE164))
        {
            return new CloudTotpStatusResponse(false, null, null, false, 0);
        }

        var phone = norm.NormalizedE164;
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var active = await db.CloudTotpCredentials
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.NormalizedPhoneNumber == phone && c.Status == CloudTotpStatus.Active, cancellationToken)
            .ConfigureAwait(false);

        if (active is null)
        {
            return new CloudTotpStatusResponse(false, phone, null, false, 0);
        }

        var locked = active.LockedUntilUtc.HasValue && active.LockedUntilUtc.Value > utcNow;
        var remainingSec = locked ? Math.Max(1, (int)Math.Ceiling((active.LockedUntilUtc!.Value - utcNow).TotalSeconds)) : 0;
        return new CloudTotpStatusResponse(true, phone, active.EnrolledUtc, locked, remainingSec);
    }

    public async Task<BeginCloudTotpEnrollmentResponse> BeginEnrollmentAsync(
        BeginCloudTotpEnrollmentRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        var norm = normalizer.Normalize(request.PhoneNumber);
        if (!norm.IsValid || string.IsNullOrWhiteSpace(norm.NormalizedE164))
        {
            return new BeginCloudTotpEnrollmentResponse(
                false, null, null, null, null, null, null,
                "INVALID_PHONE", "Enter a valid international phone number.");
        }

        var phone = norm.NormalizedE164;

        // Require independent server-verified online phone ownership before enrolling a cloud authenticator.
        var proofValid = await HasRecentVerifiedPhoneChallengeAsync(phone, request.VerifiedPhoneChallengeId, utcNow, cancellationToken)
            .ConfigureAwait(false);
        if (!proofValid)
        {
            return new BeginCloudTotpEnrollmentResponse(
                false, null, phone, null, null, null, null,
                "ONLINE_VERIFICATION_REQUIRED",
                "Fresh online phone verification is required before enrolling a Skilite Cloud authenticator.");
        }

        // Remove any prior unconfirmed pending enrollments for this phone
        var stalePending = await db.CloudTotpCredentials
            .Where(c => c.NormalizedPhoneNumber == phone && c.Status == CloudTotpStatus.PendingEnrollment)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (stalePending.Count > 0)
        {
            db.CloudTotpCredentials.RemoveRange(stalePending);
        }

        // Generate a brand-new 160-bit cryptographically random secret (independent of any local desktop secret)
        var secretBytes = RandomNumberGenerator.GetBytes(20);
        var manualKey = ToBase32(secretBytes);
        var formattedManualKey = FormatBase32Groups(manualKey);
        var otpAuthUri = BuildOtpAuthUri(DefaultIssuer, phone, manualKey);
        var qrDataUri = RenderQrCodePngDataUri(otpAuthUri);
        var protectedSecret = ProtectSecret(secretBytes);

        var credential = new CloudTotpCredential
        {
            Id = Guid.NewGuid(),
            NormalizedPhoneNumber = phone,
            ExternalSubjectId = request.ExternalSubjectId?.Trim(),
            SecretProtected = protectedSecret,
            Issuer = DefaultIssuer,
            AccountLabel = phone,
            Status = CloudTotpStatus.PendingEnrollment,
            LastAcceptedTimeStep = -1,
            FailedAttemptCount = 0,
            CreatedUtc = utcNow
        };

        db.CloudTotpCredentials.Add(credential);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new BeginCloudTotpEnrollmentResponse(
            true,
            credential.Id,
            phone,
            formattedManualKey,
            otpAuthUri,
            qrDataUri,
            DefaultIssuer);
    }

    public async Task<ConfirmCloudTotpEnrollmentResponse> ConfirmEnrollmentAsync(
        ConfirmCloudTotpEnrollmentRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        var norm = normalizer.Normalize(request.PhoneNumber);
        if (!norm.IsValid || string.IsNullOrWhiteSpace(norm.NormalizedE164))
        {
            return new ConfirmCloudTotpEnrollmentResponse(false, null, null, "INVALID_PHONE", "Invalid phone number.");
        }

        var phone = norm.NormalizedE164;
        var cleanCode = new string((request.Code ?? string.Empty).Where(char.IsDigit).ToArray());
        if (cleanCode.Length != TotpDigits)
        {
            return new ConfirmCloudTotpEnrollmentResponse(false, phone, null, "INVALID_CODE_FORMAT", "Enter the 6-digit code from your authenticator app.");
        }

        var pending = await db.CloudTotpCredentials
            .FirstOrDefaultAsync(
                c => c.Id == request.CredentialId &&
                     c.NormalizedPhoneNumber == phone &&
                     c.Status == CloudTotpStatus.PendingEnrollment,
                cancellationToken)
            .ConfigureAwait(false);

        if (pending is null)
        {
            return new ConfirmCloudTotpEnrollmentResponse(false, phone, null, "ENROLLMENT_NOT_FOUND", "Authenticator setup session expired. Please start setup again.");
        }

        if (pending.FailedAttemptCount >= MaxFailedAttempts)
        {
            pending.Status = CloudTotpStatus.Revoked;
            pending.RevokedUtc = utcNow;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return new ConfirmCloudTotpEnrollmentResponse(false, phone, null, "TOO_MANY_ATTEMPTS", "Too many incorrect setup codes. Please restart authenticator setup.");
        }

        var secretBytes = UnprotectSecret(pending.SecretProtected);
        var (matched, matchedStep, _) = VerifyTotpInternal(secretBytes, cleanCode, utcNow, pending.LastAcceptedTimeStep);
        if (!matched)
        {
            pending.FailedAttemptCount++;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return new ConfirmCloudTotpEnrollmentResponse(false, phone, null, "INVALID_CODE", "That 6-digit code did not match. Check your device clock and try again.");
        }

        // Revoke any previously active cloud authenticator for this phone so only one active credential exists
        var priorActive = await db.CloudTotpCredentials
            .Where(c => c.NormalizedPhoneNumber == phone && c.Status == CloudTotpStatus.Active && c.Id != pending.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        foreach (var old in priorActive)
        {
            old.Status = CloudTotpStatus.Revoked;
            old.RevokedUtc = utcNow;
        }

        pending.Status = CloudTotpStatus.Active;
        pending.EnrolledUtc = utcNow;
        pending.LastUsedUtc = utcNow;
        pending.LastAcceptedTimeStep = matchedStep;
        pending.FailedAttemptCount = 0;
        pending.LockedUntilUtc = null;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new ConfirmCloudTotpEnrollmentResponse(true, phone, utcNow);
    }

    public async Task<VerifyCloudTotpResponse> VerifySignInCodeAsync(
        VerifyCloudTotpRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        var norm = normalizer.Normalize(request.PhoneNumber);
        if (!norm.IsValid || string.IsNullOrWhiteSpace(norm.NormalizedE164))
        {
            return new VerifyCloudTotpResponse(false, null, false, 0, 0, "INVALID_PHONE", "Enter a valid phone number.");
        }

        var phone = norm.NormalizedE164;
        var cleanCode = new string((request.Code ?? string.Empty).Where(char.IsDigit).ToArray());
        if (cleanCode.Length != TotpDigits)
        {
            return new VerifyCloudTotpResponse(false, phone, false, 0, 0, "INVALID_CODE_FORMAT", "Enter the 6-digit code from your authenticator app.");
        }

        var cred = await db.CloudTotpCredentials
            .FirstOrDefaultAsync(c => c.NormalizedPhoneNumber == phone && c.Status == CloudTotpStatus.Active, cancellationToken)
            .ConfigureAwait(false);

        if (cred is null)
        {
            return new VerifyCloudTotpResponse(
                false, phone, false, 0, 0,
                "NOT_ENROLLED",
                "No Skilite Cloud authenticator is enrolled for this phone number. Sign in with an SMS verification code first.");
        }

        if (cred.LockedUntilUtc.HasValue && cred.LockedUntilUtc.Value > utcNow)
        {
            var waitSec = Math.Max(1, (int)Math.Ceiling((cred.LockedUntilUtc.Value - utcNow).TotalSeconds));
            return new VerifyCloudTotpResponse(
                false, phone, false, 0, waitSec,
                "LOCKED_OUT",
                "Too many incorrect authenticator attempts. Wait a few minutes or sign in using a phone verification code.");
        }

        var secretBytes = UnprotectSecret(cred.SecretProtected);
        var (matched, matchedStep, wasReplayed) = VerifyTotpInternal(secretBytes, cleanCode, utcNow, cred.LastAcceptedTimeStep);

        if (wasReplayed)
        {
            return new VerifyCloudTotpResponse(
                false, phone, false,
                Math.Max(0, MaxFailedAttempts - cred.FailedAttemptCount),
                0,
                "CODE_REPLAYED",
                "That 6-digit code was already used. Wait for the next code in your authenticator app.");
        }

        if (!matched)
        {
            cred.FailedAttemptCount++;
            var remaining = Math.Max(0, MaxFailedAttempts - cred.FailedAttemptCount);
            if (remaining == 0)
            {
                cred.LockedUntilUtc = utcNow.Add(LockoutDuration);
                cred.FailedAttemptCount = 0;
            }
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            return new VerifyCloudTotpResponse(
                false, phone, false, remaining,
                remaining == 0 ? (int)LockoutDuration.TotalSeconds : 0,
                remaining == 0 ? "LOCKED_OUT" : "INVALID_CODE",
                remaining == 0
                    ? "Too many incorrect attempts. Your cloud authenticator is temporarily locked; you can still verify using a phone SMS code."
                    : $"Incorrect authenticator code. {remaining} {(remaining == 1 ? "attempt" : "attempts")} remaining.");
        }

        cred.LastAcceptedTimeStep = matchedStep;
        cred.LastUsedUtc = utcNow;
        cred.FailedAttemptCount = 0;
        cred.LockedUntilUtc = null;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new VerifyCloudTotpResponse(true, phone, true, MaxFailedAttempts);
    }

    public async Task<ResetCloudTotpResponse> ResetWithVerifiedPhoneAsync(
        ResetCloudTotpRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        var norm = normalizer.Normalize(request.PhoneNumber);
        if (!norm.IsValid || string.IsNullOrWhiteSpace(norm.NormalizedE164))
        {
            return new ResetCloudTotpResponse(false, "INVALID_PHONE", "Invalid phone number.");
        }

        var phone = norm.NormalizedE164;
        var proofValid = await HasRecentVerifiedPhoneChallengeAsync(phone, request.VerifiedPhoneChallengeId, utcNow, cancellationToken)
            .ConfigureAwait(false);
        if (!proofValid)
        {
            return new ResetCloudTotpResponse(false, "ONLINE_VERIFICATION_REQUIRED", "Fresh phone verification is required to reset your cloud authenticator.");
        }

        var activeCreds = await db.CloudTotpCredentials
            .Where(c => c.NormalizedPhoneNumber == phone && (c.Status == CloudTotpStatus.Active || c.Status == CloudTotpStatus.PendingEnrollment))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (var cred in activeCreds)
        {
            cred.Status = CloudTotpStatus.Revoked;
            cred.RevokedUtc = utcNow;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new ResetCloudTotpResponse(true);
    }

    private async Task<bool> HasRecentVerifiedPhoneChallengeAsync(
        string normalizedPhone,
        Guid challengeId,
        DateTime utcNow,
        CancellationToken ct)
    {
        if (challengeId == Guid.Empty) return false;
        var cutoff = utcNow.Subtract(EnrollmentProofMaxAge);
        return await db.PhoneVerificationChallenges
            .AsNoTracking()
            .AnyAsync(
                c => c.Id == challengeId &&
                     c.NormalizedPhoneNumber == normalizedPhone &&
                     (c.Status == PhoneVerificationStatus.Consumed || c.Status == PhoneVerificationStatus.Verified) &&
                     c.VerifiedUtc.HasValue &&
                     c.VerifiedUtc.Value >= cutoff,
                ct)
            .ConfigureAwait(false);
    }

    public static string ComputeTotpCode(byte[] secret, DateTime utcNow)
    {
        var unixSeconds = new DateTimeOffset(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc)).ToUnixTimeSeconds();
        return ComputeTotpForStep(secret, unixSeconds / TotpPeriodSeconds);
    }

    public static byte[] FromBase32(string base32)
    {
        var clean = new string(base32.ToUpperInvariant().Where(c => Base32Alphabet.Contains(c)).ToArray());
        var output = new List<byte>(clean.Length * 5 / 8);
        int buffer = 0, bitsLeft = 0;
        foreach (var ch in clean)
        {
            buffer = (buffer << 5) | Base32Alphabet.IndexOf(ch);
            bitsLeft += 5;
            if (bitsLeft >= 8)
            {
                bitsLeft -= 8;
                output.Add((byte)((buffer >> bitsLeft) & 0xFF));
            }
        }
        return [.. output];
    }

    private static (bool Matched, long MatchedStep, bool WasReplayed) VerifyTotpInternal(
        byte[] secret,
        string code,
        DateTime utcNow,
        long lastAcceptedStep)
    {
        var unixSeconds = new DateTimeOffset(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc)).ToUnixTimeSeconds();
        var currentStep = unixSeconds / TotpPeriodSeconds;

        for (var offset = -AllowedDriftSteps; offset <= AllowedDriftSteps; offset++)
        {
            var step = currentStep + offset;
            if (step < 0) continue;

            var expected = ComputeTotpForStep(secret, step);
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(code)))
            {
                if (step <= lastAcceptedStep)
                {
                    return (false, step, true);
                }
                return (true, step, false);
            }
        }

        return (false, -1, false);
    }

    private static string ComputeTotpForStep(byte[] secret, long timeStep)
    {
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, timeStep);
        Span<byte> hash = stackalloc byte[20];
        HMACSHA1.HashData(secret, counter, hash);

        var offset = hash[19] & 0x0F;
        var binary =
            ((hash[offset] & 0x7F) << 24) |
            ((hash[offset + 1] & 0xFF) << 16) |
            ((hash[offset + 2] & 0xFF) << 8) |
            (hash[offset + 3] & 0xFF);

        var otp = binary % 1_000_000;
        return otp.ToString("D6");
    }

    private static string ToBase32(byte[] data)
    {
        var sb = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = 0, bitsLeft = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bitsLeft += 8;
            while (bitsLeft >= 5)
            {
                bitsLeft -= 5;
                sb.Append(Base32Alphabet[(buffer >> bitsLeft) & 0x1F]);
            }
        }
        if (bitsLeft > 0)
        {
            sb.Append(Base32Alphabet[(buffer << (5 - bitsLeft)) & 0x1F]);
        }
        return sb.ToString();
    }

    private static string FormatBase32Groups(string base32)
    {
        var sb = new StringBuilder(base32.Length + 8);
        for (var i = 0; i < base32.Length; i++)
        {
            if (i > 0 && i % 4 == 0) sb.Append(' ');
            sb.Append(base32[i]);
        }
        return sb.ToString();
    }

    private static string BuildOtpAuthUri(string issuer, string accountLabel, string base32Secret)
    {
        var encodedLabel = Uri.EscapeDataString($"{issuer}:{accountLabel}");
        var encodedIssuer = Uri.EscapeDataString(issuer);
        return $"otpauth://totp/{encodedLabel}?secret={base32Secret}&issuer={encodedIssuer}&algorithm=SHA1&digits={TotpDigits}&period={TotpPeriodSeconds}";
    }

    private static string RenderQrCodePngDataUri(string otpAuthUri)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(otpAuthUri, QRCodeGenerator.ECCLevel.M);
        using var pngQr = new PngByteQRCode(data);
        var pngBytes = pngQr.GetGraphic(6);
        return "data:image/png;base64," + Convert.ToBase64String(pngBytes);
    }

    private byte[] DeriveProtectionKey()
    {
        var seed = options.Value.InternalAuthSecret;
        if (string.IsNullOrWhiteSpace(seed))
        {
            seed = "skilite-cloud-totp-key-material";
        }
        return SHA256.HashData(Encoding.UTF8.GetBytes("SkiliteCloudTotpAesKeyV1|" + seed));
    }

    private string ProtectSecret(byte[] plaintext)
    {
        var key = DeriveProtectionKey();
        var nonce = RandomNumberGenerator.GetBytes(12);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16))
        {
            aes.Encrypt(nonce, plaintext, ciphertext, tag);
        }

        var combined = new byte[nonce.Length + tag.Length + ciphertext.Length];
        Buffer.BlockCopy(nonce, 0, combined, 0, nonce.Length);
        Buffer.BlockCopy(tag, 0, combined, nonce.Length, tag.Length);
        Buffer.BlockCopy(ciphertext, 0, combined, nonce.Length + tag.Length, ciphertext.Length);
        return Convert.ToBase64String(combined);
    }

    private byte[] UnprotectSecret(string protectedValue)
    {
        var combined = Convert.FromBase64String(protectedValue);
        var nonce = combined[..12];
        var tag = combined[12..28];
        var ciphertext = combined[28..];
        var plaintext = new byte[ciphertext.Length];
        using var aes = new AesGcm(DeriveProtectionKey(), 16);
        aes.Decrypt(nonce, ciphertext, tag, plaintext);
        return plaintext;
    }
}
