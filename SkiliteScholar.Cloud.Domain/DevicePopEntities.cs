namespace SkiliteScholar.Cloud.Domain;

/// <summary>
/// Short-lived, single-use server nonce for asymmetric ECDSA P-256 Proof-of-Possession
/// device enrollment and reconnection. Consumed immediately on use to prevent replay.
/// </summary>
public sealed class DevicePopChallenge
{
    public Guid Id { get; set; }
    public string Nonce { get; set; } = string.Empty;
    public string DeviceFingerprintHash { get; set; } = string.Empty;
    public string PublicKeyThumbprint { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public bool IsConsumed { get; set; }
    public DateTime? ConsumedUtc { get; set; }
}
