namespace SkiliteScholar.Cloud.Domain;

public enum CloudTotpStatus
{
    PendingEnrollment = 0,
    Active = 1,
    Disabled = 2,
    Revoked = 3
}

/// <summary>
/// Server-managed Cloud Authenticator (RFC 6238 TOTP) credential bound to a verified Skilite Cloud phone identity.
/// Completely independent of the local desktop authenticator: local desktop TOTP secrets are NEVER uploaded or synced here.
/// </summary>
public sealed class CloudTotpCredential
{
    public Guid Id { get; set; }
    public string NormalizedPhoneNumber { get; set; } = string.Empty;
    public string? ExternalSubjectId { get; set; }

    /// <summary>
    /// AES-256-GCM encrypted TOTP secret bytes (base64 encoded nonce + tag + ciphertext). Never stored plaintext.
    /// </summary>
    public string SecretProtected { get; set; } = string.Empty;

    public string Issuer { get; set; } = "Skilite Scholar Cloud";
    public string AccountLabel { get; set; } = string.Empty;
    public CloudTotpStatus Status { get; set; } = CloudTotpStatus.PendingEnrollment;

    /// <summary>
    /// Strict replay protection: any code from a 30-second time step &lt;= LastAcceptedTimeStep is rejected.
    /// </summary>
    public long LastAcceptedTimeStep { get; set; } = -1;

    public int FailedAttemptCount { get; set; }
    public DateTime? LockedUntilUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? EnrolledUtc { get; set; }
    public DateTime? LastUsedUtc { get; set; }
    public DateTime? RevokedUtc { get; set; }
}
