namespace SkiliteScholar.Cloud.Application.Auth;

public sealed record CloudTotpStatusResponse(
    bool HasActiveAuthenticator,
    string? NormalizedPhoneNumber,
    DateTime? EnrolledUtc,
    bool IsLockedOut,
    int LockoutRemainingSeconds);

public sealed record BeginCloudTotpEnrollmentRequest(
    string PhoneNumber,
    Guid VerifiedPhoneChallengeId,
    string? ExternalSubjectId = null);

public sealed record BeginCloudTotpEnrollmentResponse(
    bool Succeeded,
    Guid? CredentialId,
    string? NormalizedPhoneNumber,
    string? ManualSetupKey,
    string? OtpAuthUri,
    string? QrCodeDataUri,
    string? Issuer,
    string? ErrorCode = null,
    string? ErrorMessage = null);

public sealed record ConfirmCloudTotpEnrollmentRequest(
    string PhoneNumber,
    Guid CredentialId,
    string Code);

public sealed record ConfirmCloudTotpEnrollmentResponse(
    bool Succeeded,
    string? NormalizedPhoneNumber,
    DateTime? EnrolledUtc,
    string? ErrorCode = null,
    string? ErrorMessage = null);

public sealed record VerifyCloudTotpRequest(
    string PhoneNumber,
    string Code);

public sealed record VerifyCloudTotpResponse(
    bool Succeeded,
    string? NormalizedPhoneNumber,
    bool AuthenticatedWithCloudTotp,
    int RemainingAttempts,
    int LockoutRemainingSeconds = 0,
    string? ErrorCode = null,
    string? ErrorMessage = null);

public sealed record ResetCloudTotpRequest(
    string PhoneNumber,
    Guid VerifiedPhoneChallengeId);

public sealed record ResetCloudTotpResponse(
    bool Succeeded,
    string? ErrorCode = null,
    string? ErrorMessage = null);

/// <summary>
/// Manages server-side Skilite Cloud TOTP authenticator enrollment, verification, replay protection,
/// attempt lockout, and recovery reset. Completely separate from the local desktop TOTP authenticator.
/// </summary>
public interface ICloudTotpService
{
    Task<CloudTotpStatusResponse> GetStatusAsync(string phoneNumber, CancellationToken cancellationToken = default);

    Task<BeginCloudTotpEnrollmentResponse> BeginEnrollmentAsync(
        BeginCloudTotpEnrollmentRequest request,
        CancellationToken cancellationToken = default);

    Task<ConfirmCloudTotpEnrollmentResponse> ConfirmEnrollmentAsync(
        ConfirmCloudTotpEnrollmentRequest request,
        CancellationToken cancellationToken = default);

    Task<VerifyCloudTotpResponse> VerifySignInCodeAsync(
        VerifyCloudTotpRequest request,
        CancellationToken cancellationToken = default);

    Task<ResetCloudTotpResponse> ResetWithVerifiedPhoneAsync(
        ResetCloudTotpRequest request,
        CancellationToken cancellationToken = default);
}
