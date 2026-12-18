namespace SkiliteScholar.Application.Auth;

public sealed record PhoneAvailabilityResult(
    bool IsAvailable,
    string? NormalizedPhoneNumber,
    string CountryIsoCode,
    string CountryDialCode,
    string? ErrorMessage);

public sealed record RegistrationCompletionResult(
    bool Succeeded,
    Guid? ResearcherId,
    IReadOnlyList<string> RecoveryCodes,
    string? ErrorMessage);

public sealed record LoginResult(
    bool Succeeded,
    Guid? ResearcherId,
    bool IsLockedOut,
    TimeSpan? LockoutRemaining,
    string? ErrorMessage);

public sealed record RecoveryStartResult(
    bool Succeeded,
    PendingEnrollmentView? NewEnrollment,
    bool IsLockedOut,
    TimeSpan? LockoutRemaining,
    string? ErrorMessage);

public sealed record RecoveryCompletionResult(
    bool Succeeded,
    IReadOnlyList<string> ReplacementRecoveryCodes,
    string? ErrorMessage);

public sealed record AuthenticatorReplacementResult(
    bool Succeeded,
    string? ErrorMessage);

public sealed record RegenerateRecoveryCodesResult(
    bool Succeeded,
    IReadOnlyList<string> RecoveryCodes,
    string? ErrorMessage);

public sealed record AccountSecurityOverview(
    string NormalizedPhoneNumber,
    int ActiveCredentialVersion,
    DateTime CredentialCreatedUtc,
    int RemainingRecoveryCodes,
    int InactivityLockMinutes,
    IReadOnlyList<SessionSummary> ActiveSessions,
    IReadOnlyList<SecurityActivityItem> RecentActivity);

public interface IAuthenticationService
{
    Task<bool> HasAnyAccountsAsync(CancellationToken cancellationToken = default);

    Task<PhoneAvailabilityResult> CheckPhoneForRegistrationAsync(
        string countryIsoCode,
        string rawPhoneNumber,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically creates the account, profile, preferences, DPAPI-protected TOTP credential,
    /// 10 hashed single-use recovery codes, and authenticated session after enrollment verification.
    /// </summary>
    Task<RegistrationCompletionResult> CompleteRegistrationAsync(
        Guid enrollmentId,
        bool rememberDevice,
        CancellationToken cancellationToken = default);

    Task<LoginResult> LoginAsync(
        string countryIsoCode,
        string rawPhoneNumber,
        string totpCode,
        bool rememberDevice,
        CancellationToken cancellationToken = default);

    Task<AuthActionResult> VerifyCurrentUserTotpAsync(
        string totpCode,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Validates phone + single-use recovery code atomically, creating a restricted recovery enrollment
    /// without granting access to research data until replacement completes.
    /// </summary>
    Task<RecoveryStartResult> BeginRecoveryAsync(
        string countryIsoCode,
        string rawPhoneNumber,
        string recoveryCode,
        CancellationToken cancellationToken = default);

    Task<RecoveryCompletionResult> CompleteRecoveryAsync(
        Guid recoveryEnrollmentId,
        string newTotpCode,
        CancellationToken cancellationToken = default);

    Task<AuthenticatorReplacementResult> CompleteAuthenticatorReplacementAsync(
        Guid replacementEnrollmentId,
        string currentTotpCode,
        string newTotpCode,
        CancellationToken cancellationToken = default);

    Task<RegenerateRecoveryCodesResult> RegenerateRecoveryCodesAsync(
        string freshTotpCode,
        CancellationToken cancellationToken = default);

    Task<AuthActionResult> ChangePhoneNumberAsync(
        string countryIsoCode,
        string newRawPhoneNumber,
        string freshTotpCode,
        CancellationToken cancellationToken = default);

    Task<AuthActionResult> DeleteAccountAsync(
        string freshTotpCode,
        CancellationToken cancellationToken = default);

    Task<AccountSecurityOverview> GetSecurityOverviewAsync(CancellationToken cancellationToken = default);

    Task LogoutAsync(CancellationToken cancellationToken = default);
}
