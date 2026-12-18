using SkiliteScholar.Application.Auth;
using SkiliteScholar.Domain.Auth;

namespace SkiliteScholar.Infrastructure.Auth;

/// <summary>
/// Manages manual, inactivity and workstation application locking.
/// Unlocking always requires a fresh valid TOTP code; remembered sessions cannot bypass an active lock.
/// </summary>
public sealed class AccountLockService(
    ICurrentUserContext currentUser,
    IAuthenticationService authenticationService,
    IAuthenticationAuditService auditService,
    TimeProvider timeProvider) : IAccountLockService
{
    private DateTime _lastActivityUtc = timeProvider.GetUtcNow().UtcDateTime;

    public bool IsLocked => currentUser.IsLocked;

    public DateTime LastActivityUtc => _lastActivityUtc;

    public event EventHandler<bool>? LockStateChanged;

    public async Task LockAsync(string reason = "Manual lock", CancellationToken cancellationToken = default)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked)
        {
            return;
        }

        currentUser.SetLocked(true);
        LockStateChanged?.Invoke(this, true);

        await auditService.RecordAsync(
            currentUser.ResearcherId,
            AuthenticationEventType.ApplicationLocked,
            true,
            $"Application locked ({reason}).",
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<AuthActionResult> UnlockWithTotpAsync(string totpCode, CancellationToken cancellationToken = default)
    {
        if (!currentUser.IsAuthenticated)
        {
            return new AuthActionResult(false, "No researcher is signed in.");
        }

        var verification = await authenticationService.VerifyCurrentUserTotpAsync(totpCode, cancellationToken).ConfigureAwait(false);
        if (!verification.Succeeded)
        {
            return verification;
        }

        currentUser.SetLocked(false);
        _lastActivityUtc = timeProvider.GetUtcNow().UtcDateTime;
        LockStateChanged?.Invoke(this, false);

        await auditService.RecordAsync(
            currentUser.ResearcherId,
            AuthenticationEventType.ApplicationUnlocked,
            true,
            "Application unlocked with TOTP.",
            cancellationToken).ConfigureAwait(false);

        return new AuthActionResult(true);
    }

    public void RecordUserActivity()
    {
        if (!currentUser.IsLocked)
        {
            _lastActivityUtc = timeProvider.GetUtcNow().UtcDateTime;
        }
    }

    public void ResetForLogout()
    {
        _lastActivityUtc = timeProvider.GetUtcNow().UtcDateTime;
        LockStateChanged?.Invoke(this, false);
    }
}
