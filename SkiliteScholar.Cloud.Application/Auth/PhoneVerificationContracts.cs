using SkiliteScholar.Cloud.Domain;

namespace SkiliteScholar.Cloud.Application.Auth;

public sealed class PhoneVerificationOptions
{
    public const string SectionName = "PhoneVerification";

    /// <summary>
    /// SMS delivery provider mode: "Development" (dev/test only) or "Configured" (production SMS gateway).
    /// Fails securely in non-Development environments when not properly configured.
    /// </summary>
    public string SmsProvider { get; set; } = "Development";

    /// <summary>
    /// Allows inspecting generated test codes via the restricted dev-only endpoint.
    /// Ignored and strictly disabled outside Development.
    /// </summary>
    public bool AllowDevelopmentCodeInspection { get; set; } = false;

    /// <summary>
    /// Explicit authorization flag required before any live SMS gateway transmission occurs.
    /// </summary>
    public bool AuthorizeLiveSmsDelivery { get; set; } = false;

    /// <summary>
    /// Production SMS provider webhook/API URL and bearer credential (loaded from protected server secrets).
    /// </summary>
    public string? SmsGatewayEndpoint { get; set; }
    public string? SmsGatewayApiKey { get; set; }
    public string SmsSenderId { get; set; } = "SkiliteSch";

    /// <summary>
    /// Shared secret authenticating Keycloak SPI extension calls to Cloud API phone verification endpoints.
    /// </summary>
    public string InternalAuthSecret { get; set; } = "skilite-dev-internal-phone-auth-secret";

    public int CodeLength { get; set; } = 6;
    public int CodeLifetimeSeconds { get; set; } = 300;
    public int ResendCooldownSeconds { get; set; } = 60;
    public int MaxVerificationAttempts { get; set; } = 5;
    public int MaxChallengesPerWindow { get; set; } = 5;
    public int RateLimitWindowMinutes { get; set; } = 15;
    public bool IsProductionEnvironment { get; set; } = false;
}

public sealed record PhoneNormalizationResult(
    bool IsValid,
    string? NormalizedE164,
    string? CountryCode,
    string? ErrorMessage);

public interface ICloudPhoneNumberNormalizer
{
    PhoneNormalizationResult Normalize(string? rawPhoneNumber, string defaultCountryDialCode = "+233");
}

public sealed record SmsDeliveryRequest(
    string NormalizedPhoneNumber,
    string VerificationCode,
    PhoneVerificationPurpose Purpose,
    TimeSpan CodeLifetime);

public sealed record SmsDeliveryResult(
    bool Succeeded,
    string ProviderName,
    string? ExternalMessageId = null,
    string? ErrorMessage = null);

public interface ISmsDeliveryProvider
{
    string ProviderName { get; }
    Task<SmsDeliveryResult> SendVerificationCodeAsync(SmsDeliveryRequest request, CancellationToken cancellationToken = default);
}

public sealed record DevSmsRecord(
    Guid ChallengeId,
    string NormalizedPhoneNumber,
    string VerificationCode,
    PhoneVerificationPurpose Purpose,
    DateTime CreatedUtc,
    DateTime ExpiresUtc);

/// <summary>
/// Restricted development-only inbox for retrieving randomly generated test OTP codes without SMS credits.
/// Never exposed in production or in authentication API responses.
/// </summary>
public interface IDevelopmentSmsInbox
{
    void Record(DevSmsRecord record);
    DevSmsRecord? TryGetLatestForPhone(string normalizedPhoneNumber);
}

public sealed record StartPhoneVerificationRequest(
    string PhoneNumber,
    string DefaultCountryDialCode = "+233",
    PhoneVerificationPurpose Purpose = PhoneVerificationPurpose.SignIn,
    string? ClientContextKey = null);

public sealed record StartPhoneVerificationResponse(
    bool Succeeded,
    Guid? ChallengeId,
    string? NormalizedPhoneNumber,
    string? MaskedPhoneNumber,
    int ExpiresInSeconds,
    int ResendCooldownSeconds,
    string? ErrorCode = null,
    string? ErrorMessage = null);

public sealed record VerifyPhoneCodeRequest(
    Guid ChallengeId,
    string PhoneNumber,
    string Code);

public sealed record VerifyPhoneCodeResponse(
    bool Succeeded,
    string? NormalizedPhoneNumber,
    bool PhoneVerified,
    DateTime? VerifiedUtc,
    int RemainingAttempts,
    string? ErrorCode = null,
    string? ErrorMessage = null);

public interface IPhoneVerificationService
{
    Task<StartPhoneVerificationResponse> StartChallengeAsync(
        StartPhoneVerificationRequest request,
        CancellationToken cancellationToken = default);

    Task<VerifyPhoneCodeResponse> VerifyChallengeAsync(
        VerifyPhoneCodeRequest request,
        CancellationToken cancellationToken = default);
}
