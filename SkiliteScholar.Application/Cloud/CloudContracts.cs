using SkiliteScholar.Application.AI;

namespace SkiliteScholar.Application.Cloud;

public enum CloudConnectionState
{
    Disconnected = 0,
    Connected = 1,
    SessionExpired = 2,
    Offline = 3,
    Error = 4
}

public sealed class CloudGatewayClientOptions
{
    public const string SectionName = "SkiliteCloud";

    /// <summary>
    /// Trusted Skilite Cloud Gateway base URL (e.g. https://api.skilite.example or http://localhost:5280 in local dev).
    /// Arbitrary client-supplied URLs outside this configured gateway are rejected.
    /// </summary>
    public string BaseUrl { get; set; } = "http://localhost:5280";

    /// <summary>
    /// Standards-based OpenID Connect authority for Authorization Code + PKCE desktop sign-in.
    /// No embedded client secret is used.
    /// </summary>
    public string? OidcAuthority { get; set; }
    public string? OidcAuthorizationEndpoint { get; set; }
    public string? OidcTokenEndpoint { get; set; }
    public string OidcClientId { get; set; } = "skilite-scholar-desktop";
    public string OidcScope { get; set; } = "openid profile email";
    public int LoopbackCallbackPort { get; set; } = 48123;
    public int RequestTimeoutSeconds { get; set; } = 45;
}

public sealed record CloudAccountInfoDto(
    Guid CloudAccountId,
    string? Email,
    string? DisplayName,
    string PlanTier,
    string AccountStatus,
    DateTime CreatedUtc);

public sealed record CloudEntitlementInfoDto(
    Guid CloudAccountId,
    string PlanTier,
    string AccountStatus,
    bool ManagedAiEnabled,
    IReadOnlyList<string> AllowedModels,
    int DailyRequestLimit,
    int TodayRequestCount,
    int MaxTokensPerRequest,
    bool CloudStorageEligible,
    int? CreditsAvailable,
    string EntitlementNotice);

public sealed record CloudDeviceInfoDto(
    Guid ConnectionId,
    string DeviceName,
    string Status,
    DateTime IssuedUtc,
    DateTime ExpiresUtc,
    DateTime? LastUsedUtc,
    DateTime? RevokedUtc);

public sealed record CloudConnectionStatusDto(
    CloudConnectionState State,
    bool IsLinked,
    Guid? CloudAccountId,
    Guid? ConnectionId,
    string? Email,
    string? DisplayName,
    string PlanTier,
    bool ManagedAiEnabled,
    DateTime? ExpiresUtc,
    string GatewayBaseUrl,
    string StatusMessage,
    DateTime CheckedUtc);

public sealed record CloudUsageOverviewDto(
    Guid CloudAccountId,
    string PlanTier,
    int TotalRequests,
    int SuccessfulRequests,
    int DeniedOrFailedRequests,
    int TodayRequests,
    int TotalInputTokens,
    int TotalOutputTokens,
    int TotalEmbeddingTokens,
    decimal? TotalEstimatedProviderCostUsd,
    string AccountingNotice);

public sealed record CloudPlanInfoDto(
    string Tier,
    string Name,
    string Tagline,
    bool IncludesManagedAi,
    bool IncludesCloudStorage,
    bool AllowsPersonalApiKey,
    bool CheckoutAvailable,
    string AvailabilityNote,
    IReadOnlyList<string> Highlights);

public sealed record CloudLinkOutcome(
    bool Succeeded,
    CloudConnectionStatusDto Status,
    string? ErrorMessage);

public sealed record CloudConnectionTestOutcome(
    bool Succeeded,
    string Status,
    string Message,
    string PlanTier,
    bool ManagedAiEnabled,
    int AvailableModelsCount,
    DateTime TestedUtc);

public sealed record OidcSignInPrefill(
    string? PhoneNumber = null,
    string? FirstName = null,
    string? LastName = null,
    string? Email = null,
    string PreferredMode = "signin",
    bool ShareProfileHintsWithConsent = false);

public sealed record OidcPkceSignInResult(
    bool Succeeded,
    string? AccessToken,
    string? ErrorMessage);

/// <summary>
/// Performs standards-based Authorization Code + PKCE sign-in via the system browser
/// without any embedded client secret.
/// </summary>
public interface IOidcPkceAuthenticator
{
    bool IsConfigured { get; }
    Task<OidcPkceSignInResult> SignInWithSystemBrowserAsync(CancellationToken cancellationToken = default);
    Task<OidcPkceSignInResult> SignInWithSystemBrowserAsync(OidcSignInPrefill? prefill, CancellationToken cancellationToken = default) =>
        SignInWithSystemBrowserAsync(cancellationToken);
}

public sealed record DevicePopChallengeInfo(
    Guid ChallengeId,
    string Nonce,
    DateTime ExpiresUtc);

/// <summary>
/// Optional unverified local profile metadata shared during cryptographic device enrollment.
/// UnverifiedProfilePhone is NEVER treated as verified phone ownership on the server.
/// </summary>
public sealed record DevicePopProfileHints(
    string? DisplayName = null,
    string? Email = null,
    string? UnverifiedProfilePhone = null);

public interface ICloudAiGatewayClient
{
    string GatewayBaseUrl { get; }

    Task<(bool Succeeded, Guid ConnectionId, string DeviceSessionToken, DateTime ExpiresUtc, CloudAccountInfoDto? Account, CloudEntitlementInfoDto? Entitlement, string? Error)>
        LinkDeviceAsync(string oidcAccessToken, string deviceName, string deviceFingerprint, CancellationToken cancellationToken = default);

    Task<DevicePopChallengeInfo?> RequestDevicePopChallengeAsync(
        string deviceFingerprint,
        string publicKeyThumbprint,
        CancellationToken cancellationToken = default) => Task.FromResult<DevicePopChallengeInfo?>(null);

    Task<(bool Succeeded, bool IsNewAccount, Guid ConnectionId, string DeviceSessionToken, DateTime ExpiresUtc, CloudAccountInfoDto? Account, CloudEntitlementInfoDto? Entitlement, string? Error)>
        AuthenticateDeviceWithProofOfPossessionAsync(
            Guid challengeId,
            string deviceName,
            string deviceFingerprint,
            string publicKeySpkiBase64,
            string signatureBase64,
            DevicePopProfileHints? profileHints = null,
            CancellationToken cancellationToken = default) =>
        Task.FromResult((false, false, Guid.Empty, string.Empty, default(DateTime), (CloudAccountInfoDto?)null, (CloudEntitlementInfoDto?)null, (string?)"Device key authentication is not supported by this client."));

    Task<CloudAccountInfoDto?> GetAccountProfileAsync(string deviceSessionToken, CancellationToken cancellationToken = default);
    Task<CloudEntitlementInfoDto?> GetEntitlementAsync(string deviceSessionToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CloudDeviceInfoDto>> ListDevicesAsync(string deviceSessionToken, CancellationToken cancellationToken = default);
    Task<bool> RevokeDeviceAsync(string deviceSessionToken, Guid connectionId, CancellationToken cancellationToken = default);
    Task<bool> DisconnectCurrentDeviceAsync(string deviceSessionToken, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AiModelDescriptor>> GetManagedModelsAsync(string deviceSessionToken, CancellationToken cancellationToken = default);
    Task<CloudConnectionTestOutcome> TestConnectionAsync(string deviceSessionToken, CancellationToken cancellationToken = default);

    Task<AiGenerationResponse> GenerateTextAsync(
        string deviceSessionToken,
        AiGenerationRequest request,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);

    Task<AiEmbeddingResponse> GenerateEmbeddingsAsync(
        string deviceSessionToken,
        AiEmbeddingRequest request,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);

    Task<CloudUsageOverviewDto?> GetUsageSummaryAsync(string deviceSessionToken, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CloudPlanInfoDto>> GetPlanCatalogAsync(CancellationToken cancellationToken = default);
}

public interface ICloudConnectionService
{
    Task<CloudConnectionStatusDto> GetStatusAsync(bool refreshFromServer = false, CancellationToken cancellationToken = default);
    Task<CloudLinkOutcome> ConnectWithBrowserAsync(string freshTotpCode, CancellationToken cancellationToken = default);
    Task<CloudLinkOutcome> ConnectWithBrowserAsync(string freshTotpCode, OidcSignInPrefill? prefill, CancellationToken cancellationToken = default) =>
        ConnectWithBrowserAsync(freshTotpCode, cancellationToken);
    Task<CloudLinkOutcome> ConnectOrResumeWithLocalTotpAsync(string freshTotpCode, DevicePopProfileHints? profileHints = null, CancellationToken cancellationToken = default) =>
        ConnectWithBrowserAsync(freshTotpCode, cancellationToken);
    Task<CloudLinkOutcome> LinkWithVerifiedOidcTokenAsync(string freshTotpCode, string oidcAccessToken, CancellationToken cancellationToken = default);
    Task<CloudConnectionStatusDto> DisconnectAsync(CancellationToken cancellationToken = default);
    Task<CloudConnectionTestOutcome> TestConnectionAsync(CancellationToken cancellationToken = default);
    Task<string?> TryGetProtectedSessionTokenAsync(Guid researcherId, CancellationToken cancellationToken = default);
    Task ClearLocalConnectionForResearcherAsync(Guid researcherId, CancellationToken cancellationToken = default);
}

public interface ICloudAccountService
{
    Task<CloudAccountInfoDto?> GetLinkedAccountAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CloudDeviceInfoDto>> ListLinkedDevicesAsync(CancellationToken cancellationToken = default);
    Task<bool> RevokeDeviceAsync(Guid connectionId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CloudPlanInfoDto>> GetPlanCatalogAsync(CancellationToken cancellationToken = default);
}

public interface ICloudEntitlementService
{
    Task<CloudEntitlementInfoDto?> GetCurrentEntitlementAsync(CancellationToken cancellationToken = default);
}

public interface ICloudUsageService
{
    Task<CloudUsageOverviewDto?> GetCurrentUsageSummaryAsync(CancellationToken cancellationToken = default);
}
