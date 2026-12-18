using System.Collections.Concurrent;
using SkiliteScholar.Application.Auth;

namespace SkiliteScholar.Infrastructure.Auth;

internal sealed class PendingEnrollmentRecord
{
    public required Guid EnrollmentId { get; init; }
    public Guid? ExistingResearcherId { get; init; }
    public bool IsRecoverySession { get; init; }
    public required string NormalizedPhoneNumber { get; init; }
    public required string CountryIsoCode { get; init; }
    public required string CountryDialCode { get; init; }
    public required byte[] SecretBytes { get; init; }
    public required string ManualSetupKey { get; init; }
    public required string OtpAuthUri { get; init; }
    public required byte[] QrCodePng { get; init; }
    public required DateTime ExpiresUtc { get; init; }
    public int FailedAttempts { get; set; }
    public bool IsVerified { get; set; }
    public long VerifiedTimeStep { get; set; } = -1;
}

/// <summary>
/// Manages short-lived, in-memory pending TOTP enrollments.
/// Abandoned or superseded secrets are cleared from memory and never written to SQLite or logs.
/// </summary>
public sealed class TotpEnrollmentService(
    ITotpService totpService,
    TimeProvider timeProvider,
    TimeSpan? enrollmentLifetime = null,
    int maxVerificationAttempts = 5) : ITotpEnrollmentService
{
    private const string Issuer = "Skilite Scholar";
    private readonly TimeSpan _lifetime = enrollmentLifetime ?? TimeSpan.FromMinutes(10);
    private readonly int _maxAttempts = Math.Max(1, maxVerificationAttempts);
    private readonly ConcurrentDictionary<Guid, PendingEnrollmentRecord> _pending = new();

    public PendingEnrollmentView StartRegistrationEnrollment(string normalizedPhone, string countryIso, string countryDialCode)
    {
        PurgeExpired();
        return CreateRecord(null, isRecovery: false, normalizedPhone, countryIso, countryDialCode);
    }

    public PendingEnrollmentView StartReplacementEnrollment(Guid researcherId, string normalizedPhone, bool isRecoverySession = false)
    {
        PurgeExpired();
        return CreateRecord(researcherId, isRecoverySession, normalizedPhone, "GH", "+233");
    }

    public EnrollmentVerificationResult VerifyEnrollmentCode(Guid enrollmentId, string code)
    {
        PurgeExpired();
        if (!_pending.TryGetValue(enrollmentId, out var record))
        {
            return new EnrollmentVerificationResult(false, IsExpired: true, AttemptsExceeded: false,
                "This authenticator setup session has expired. Please start again.");
        }

        lock (record)
        {
            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            if (record.ExpiresUtc <= utcNow)
            {
                DiscardEnrollment(enrollmentId);
                return new EnrollmentVerificationResult(false, IsExpired: true, AttemptsExceeded: false,
                    "This authenticator setup session has expired. Please regenerate the QR code.");
            }

            if (record.FailedAttempts >= _maxAttempts)
            {
                DiscardEnrollment(enrollmentId);
                return new EnrollmentVerificationResult(false, IsExpired: false, AttemptsExceeded: true,
                    "Too many failed verification attempts. Please regenerate the setup QR code.");
            }

            var result = totpService.VerifyCode(record.SecretBytes, code, utcNow, lastAcceptedTimeStep: -1);
            if (!result.IsValid)
            {
                record.FailedAttempts++;
                if (record.FailedAttempts >= _maxAttempts)
                {
                    DiscardEnrollment(enrollmentId);
                    return new EnrollmentVerificationResult(false, IsExpired: false, AttemptsExceeded: true,
                        "Too many failed verification attempts. Please regenerate the setup QR code.");
                }

                return new EnrollmentVerificationResult(false, IsExpired: false, AttemptsExceeded: false, result.ErrorMessage);
            }

            record.IsVerified = true;
            record.VerifiedTimeStep = result.MatchedTimeStep;
            return new EnrollmentVerificationResult(true, IsExpired: false, AttemptsExceeded: false, null);
        }
    }

    public PendingEnrollmentView? RegenerateEnrollment(Guid enrollmentId)
    {
        if (!_pending.TryRemove(enrollmentId, out var old))
        {
            return null;
        }

        Array.Clear(old.SecretBytes);
        return CreateRecord(old.ExistingResearcherId, old.IsRecoverySession, old.NormalizedPhoneNumber, old.CountryIsoCode, old.CountryDialCode);
    }

    public void DiscardEnrollment(Guid enrollmentId)
    {
        if (_pending.TryRemove(enrollmentId, out var old))
        {
            Array.Clear(old.SecretBytes);
        }
    }

    internal PendingEnrollmentRecord? TryTakeVerified(Guid enrollmentId)
    {
        PurgeExpired();
        if (!_pending.TryGetValue(enrollmentId, out var record))
        {
            return null;
        }

        lock (record)
        {
            if (!record.IsVerified || record.ExpiresUtc <= timeProvider.GetUtcNow().UtcDateTime)
            {
                return null;
            }

            return _pending.TryRemove(enrollmentId, out var removed) ? removed : null;
        }
    }

    internal PendingEnrollmentRecord? TryPeek(Guid enrollmentId)
    {
        PurgeExpired();
        return _pending.TryGetValue(enrollmentId, out var record) ? record : null;
    }

    private PendingEnrollmentView CreateRecord(Guid? existingResearcherId, bool isRecovery, string normalizedPhone, string countryIso, string countryDialCode)
    {
        var secret = totpService.GenerateSecret();
        var base32 = totpService.ToBase32(secret).TrimEnd('=');
        var formattedManualKey = string.Join(' ', Enumerable.Range(0, (base32.Length + 3) / 4)
            .Select(i => base32.Substring(i * 4, Math.Min(4, base32.Length - i * 4))));
        var uri = totpService.BuildOtpAuthUri(Issuer, normalizedPhone, secret);
        var qrPng = totpService.GenerateQrCodePng(uri);
        var expires = timeProvider.GetUtcNow().UtcDateTime.Add(_lifetime);

        var record = new PendingEnrollmentRecord
        {
            EnrollmentId = Guid.NewGuid(),
            ExistingResearcherId = existingResearcherId,
            IsRecoverySession = isRecovery,
            NormalizedPhoneNumber = normalizedPhone,
            CountryIsoCode = countryIso,
            CountryDialCode = countryDialCode,
            SecretBytes = secret,
            ManualSetupKey = formattedManualKey,
            OtpAuthUri = uri,
            QrCodePng = qrPng,
            ExpiresUtc = expires
        };

        _pending[record.EnrollmentId] = record;
        return new PendingEnrollmentView(record.EnrollmentId, normalizedPhone, formattedManualKey, uri, qrPng, expires);
    }

    private void PurgeExpired()
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        foreach (var (id, record) in _pending)
        {
            if (record.ExpiresUtc <= utcNow && _pending.TryRemove(id, out var removed))
            {
                Array.Clear(removed.SecretBytes);
            }
        }
    }
}
