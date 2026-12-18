namespace SkiliteScholar.Cloud.Domain;

public enum PhoneVerificationPurpose
{
    SignIn = 0,
    Registration = 1,
    AccountRecovery = 2,
    DeviceLink = 3
}

public enum PhoneVerificationStatus
{
    Pending = 0,
    Verified = 1,
    Consumed = 2,
    Expired = 3,
    Locked = 4
}

/// <summary>
/// Server-controlled SMS OTP verification challenge.
/// Verification codes are stored exclusively as salted SHA-256 hashes (never plaintext).
/// Challenges enforce expiration, attempt limits, resend cooldowns, and single-use replay protection.
/// </summary>
public sealed class PhoneVerificationChallenge
{
    public Guid Id { get; set; }
    public string NormalizedPhoneNumber { get; set; } = string.Empty;
    public PhoneVerificationPurpose Purpose { get; set; }
    public string CodeHash { get; set; } = string.Empty;
    public string Salt { get; set; } = string.Empty;
    public int AttemptCount { get; set; }
    public int MaxAttempts { get; set; } = 5;
    public PhoneVerificationStatus Status { get; set; } = PhoneVerificationStatus.Pending;
    public DateTime CreatedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public DateTime ResendAvailableUtc { get; set; }
    public DateTime? VerifiedUtc { get; set; }
    public DateTime? ConsumedUtc { get; set; }
    public string? DeliveryProvider { get; set; }
    public string? ClientContextHash { get; set; }
}
