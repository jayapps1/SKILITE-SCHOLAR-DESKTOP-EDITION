namespace SkiliteScholar.Cloud.Application.Auth;

public sealed record DevicePopChallengeRequest(
    string DeviceFingerprint,
    string PublicKeyThumbprint);

public sealed record DevicePopChallengeResponse(
    Guid ChallengeId,
    string Nonce,
    DateTime ExpiresUtc);

/// <summary>
/// Cryptographic Proof-of-Possession device enrollment or reconnection request.
/// UnverifiedProfilePhone is stored strictly as unverified profile metadata and is NEVER
/// treated as verified phone ownership or used to attach an existing cloud account.
/// </summary>
public sealed record DevicePopAuthenticateRequest(
    Guid ChallengeId,
    string DeviceName,
    string DeviceFingerprint,
    string PublicKeySpkiBase64,
    string SignatureBase64,
    string? DisplayName = null,
    string? Email = null,
    string? UnverifiedProfilePhone = null);

public sealed record DevicePopAuthenticateResponse(
    bool Succeeded,
    bool IsNewCloudAccount,
    Guid? ConnectionId,
    string? DeviceSessionToken,
    DateTime? ExpiresUtc,
    CloudAccountProfileDto? Account,
    CloudEntitlementDto? Entitlement,
    string? ErrorCode = null,
    string? ErrorMessage = null);

public interface IDeviceProofOfPossessionService
{
    Task<DevicePopChallengeResponse> CreateChallengeAsync(
        DevicePopChallengeRequest request,
        CancellationToken cancellationToken = default);

    Task<DevicePopAuthenticateResponse> EnrollOrAuthenticateDeviceAsync(
        DevicePopAuthenticateRequest request,
        CancellationToken cancellationToken = default);
}
