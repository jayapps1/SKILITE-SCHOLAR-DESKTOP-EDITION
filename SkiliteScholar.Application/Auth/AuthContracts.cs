using SkiliteScholar.Domain.Auth;

namespace SkiliteScholar.Application.Auth;

public sealed record TotpVerificationResult(
    bool IsValid,
    long MatchedTimeStep,
    bool WasReplayed,
    string? ErrorMessage);

public interface ITotpService
{
    byte[] GenerateSecret(int byteLength = 20);

    string ToBase32(byte[] secret);

    byte[] FromBase32(string base32Secret);

    string BuildOtpAuthUri(string issuer, string accountLabel, byte[] secret);

    byte[] GenerateQrCodePng(string otpAuthUri);

    string ComputeCode(byte[] secret, DateTime utcNow);

    TotpVerificationResult VerifyCode(
        byte[] secret,
        string? code,
        DateTime utcNow,
        long lastAcceptedTimeStep,
        int allowedDriftSteps = 1);
}

public interface IRecoveryCodeService
{
    IReadOnlyList<string> GenerateCodes(int count = 10);

    string HashCode(string plaintextCode);

    bool VerifyCode(string? plaintextCode, string storedHash);
}

/// <summary>
/// Platform-protected secret store (Windows DPAPI at rest).
/// </summary>
public interface ISecureCredentialStore
{
    Task SaveSecretAsync(Guid ownerId, string key, byte[] secretBytes, CancellationToken cancellationToken = default);

    Task<byte[]?> TryReadSecretAsync(Guid ownerId, string key, CancellationToken cancellationToken = default);

    Task<bool> ExistsAsync(Guid ownerId, string key, CancellationToken cancellationToken = default);

    Task DeleteSecretAsync(Guid ownerId, string key, CancellationToken cancellationToken = default);

    Task DeleteAllForOwnerAsync(Guid ownerId, CancellationToken cancellationToken = default);

    Task SaveRememberedSessionTokenAsync(string token, CancellationToken cancellationToken = default);

    Task<string?> TryReadRememberedSessionTokenAsync(CancellationToken cancellationToken = default);

    Task ClearRememberedSessionTokenAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Ownership-enforced per-researcher AI API credential storage foundation for Phase 6.
/// Never stores keys in plaintext SQLite, logs, source code, or ordinary caches.
/// </summary>
public interface IAiCredentialService
{
    Task SaveProviderApiKeyAsync(Guid researcherId, string providerId, string apiKey, CancellationToken cancellationToken = default);

    Task<bool> HasProviderApiKeyAsync(Guid researcherId, string providerId, CancellationToken cancellationToken = default);

    Task<string?> GetProviderApiKeyAsync(Guid researcherId, string providerId, CancellationToken cancellationToken = default);

    Task DeleteProviderApiKeyAsync(Guid researcherId, string providerId, CancellationToken cancellationToken = default);
}

public sealed record SecurityActivityItem(
    AuthenticationEventType EventType,
    bool Succeeded,
    string Summary,
    DateTime OccurredUtc);

public interface IAuthenticationAuditService
{
    Task RecordAsync(
        Guid? researcherId,
        AuthenticationEventType eventType,
        bool succeeded,
        string summary,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SecurityActivityItem>> GetRecentEventsForCurrentUserAsync(
        int limit = 25,
        CancellationToken cancellationToken = default);
}

public sealed record SessionInfo(Guid SessionId, Guid ResearcherId, bool IsRemembered, DateTime ExpiresUtc);

public sealed record SessionSummary(Guid SessionId, bool IsRemembered, bool IsCurrent, DateTime CreatedUtc, DateTime ExpiresUtc, DateTime LastActivityUtc);

public sealed record SessionValidationResult(Guid SessionId, Guid ResearcherId, string NormalizedPhoneNumber, string DisplayName, string Initials, string? AvatarFilePath);

public interface ISessionService
{
    Task<SessionInfo> CreateSessionAsync(Guid researcherId, bool rememberDevice, CancellationToken cancellationToken = default);

    Task<SessionValidationResult?> TryRestoreRememberedSessionAsync(CancellationToken cancellationToken = default);

    Task RevokeSessionAsync(Guid sessionId, CancellationToken cancellationToken = default);

    Task RevokeAllSessionsAsync(Guid researcherId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SessionSummary>> GetActiveSessionsAsync(Guid researcherId, CancellationToken cancellationToken = default);
}

public sealed record AuthActionResult(bool Succeeded, string? ErrorMessage = null, bool IsLockedOut = false, TimeSpan? LockoutRemaining = null);

public interface IAccountLockService
{
    bool IsLocked { get; }

    event EventHandler<bool>? LockStateChanged;

    Task LockAsync(string reason = "Manual lock", CancellationToken cancellationToken = default);

    Task<AuthActionResult> UnlockWithTotpAsync(string totpCode, CancellationToken cancellationToken = default);

    void RecordUserActivity();

    void ResetForLogout();
}

public sealed record PendingEnrollmentView(
    Guid EnrollmentId,
    string NormalizedPhoneNumber,
    string ManualSetupKey,
    string OtpAuthUri,
    byte[] QrCodePng,
    DateTime ExpiresUtc);

public sealed record EnrollmentVerificationResult(
    bool Succeeded,
    bool IsExpired,
    bool AttemptsExceeded,
    string? ErrorMessage);

public interface ITotpEnrollmentService
{
    PendingEnrollmentView StartRegistrationEnrollment(string normalizedPhone, string countryIso, string countryDialCode);

    PendingEnrollmentView StartReplacementEnrollment(Guid researcherId, string normalizedPhone, bool isRecoverySession = false);

    EnrollmentVerificationResult VerifyEnrollmentCode(Guid enrollmentId, string code);

    PendingEnrollmentView? RegenerateEnrollment(Guid enrollmentId);

    void DiscardEnrollment(Guid enrollmentId);
}
