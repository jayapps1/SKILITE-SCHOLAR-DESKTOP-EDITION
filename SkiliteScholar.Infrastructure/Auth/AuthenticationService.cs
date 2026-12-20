using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.Abstractions.Storage;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Auth;

/// <summary>
/// Core passwordless local authentication service (E.164 phone identifier + RFC 6238 TOTP).
/// Enforces atomic time-step consumption (replay prevention), persistent progressive lockout,
/// atomic single-use recovery code redemption, session management and clean logout isolation.
/// </summary>
public sealed class AuthenticationService(
    IDbContextFactory<ScholarDbContext> contextFactory,
    IPhoneNumberNormalizer phoneNormalizer,
    ITotpService totpService,
    ITotpEnrollmentService enrollmentService,
    IRecoveryCodeService recoveryCodeService,
    ISecureCredentialStore credentialStore,
    ISessionService sessionService,
    IAuthenticationAuditService auditService,
    ICurrentUserContext currentUser,
    IWorkspaceContext workspaceContext,
    IResearcherPreferencesService researcherPreferencesService,
    IMemoryCacheService memoryCacheService,
    IDiskCacheService diskCacheService,
    IApplicationPaths paths,
    TimeProvider timeProvider) : IAuthenticationService
{
    public const int MaxFailedAttemptsBeforeLockout = 5;
    public const int MaxRecoveryAttemptsBeforeLockout = 5;

    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _accountLocks = new();
    private readonly TotpEnrollmentService _enrollmentImpl = enrollmentService as TotpEnrollmentService
        ?? throw new InvalidOperationException("TotpEnrollmentService implementation is required.");

    public async Task<bool> HasAnyAccountsAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.ResearcherAccounts
            .AnyAsync(a => a.Status == AccountStatus.Active, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<PhoneAvailabilityResult> CheckPhoneForRegistrationAsync(
        string countryIsoCode,
        string rawPhoneNumber,
        CancellationToken cancellationToken = default)
    {
        var normalized = phoneNormalizer.Normalize(countryIsoCode, rawPhoneNumber);
        if (!normalized.IsValid || normalized.NormalizedE164 is null)
        {
            return new PhoneAvailabilityResult(false, null, normalized.CountryIsoCode, normalized.CountryDialCode, normalized.ErrorMessage);
        }

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var exists = await context.ResearcherAccounts
            .AnyAsync(a => a.NormalizedPhoneNumber == normalized.NormalizedE164, cancellationToken)
            .ConfigureAwait(false);

        if (exists)
        {
            return new PhoneAvailabilityResult(
                false,
                normalized.NormalizedE164,
                normalized.CountryIsoCode,
                normalized.CountryDialCode,
                "An account with this phone number already exists on this computer. Sign in instead.");
        }

        return new PhoneAvailabilityResult(true, normalized.NormalizedE164, normalized.CountryIsoCode, normalized.CountryDialCode, null);
    }

    public async Task<RegistrationCompletionResult> CompleteRegistrationAsync(
        Guid enrollmentId,
        bool rememberDevice,
        CancellationToken cancellationToken = default)
    {
        var pending = _enrollmentImpl.TryTakeVerified(enrollmentId);
        if (pending is null || pending.ExistingResearcherId.HasValue)
        {
            return new RegistrationCompletionResult(false, null, [],
                "Authenticator verification has expired or is incomplete. Please verify a fresh 6-digit code.");
        }

        try
        {
            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            var researcherId = Guid.NewGuid();
            var credKey = $"totp-v1-{Guid.NewGuid():N}";

            var plaintextCodes = recoveryCodeService.GenerateCodes(10);
            var recoveryEntities = plaintextCodes.Select(c => new RecoveryCode
            {
                Id = Guid.NewGuid(),
                ResearcherId = researcherId,
                GenerationVersion = 1,
                CodeHash = recoveryCodeService.HashCode(c),
                IsUsed = false,
                CreatedUtc = utcNow
            }).ToList();

            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var duplicate = await context.ResearcherAccounts
                .AnyAsync(a => a.NormalizedPhoneNumber == pending.NormalizedPhoneNumber, cancellationToken)
                .ConfigureAwait(false);
            if (duplicate)
            {
                return new RegistrationCompletionResult(false, null, [], "An account with this phone number already exists.");
            }

            // Persist encrypted TOTP secret via DPAPI before committing account activation.
            await credentialStore.SaveSecretAsync(researcherId, credKey, pending.SecretBytes, cancellationToken).ConfigureAwait(false);

            var account = new ResearcherAccount
            {
                Id = researcherId,
                NormalizedPhoneNumber = pending.NormalizedPhoneNumber,
                CountryIsoCode = pending.CountryIsoCode,
                CountryDialCode = pending.CountryDialCode,
                Status = AccountStatus.Active,
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow,
                LastAuthenticatedUtc = utcNow
            };

            var profile = new ResearcherProfile
            {
                ResearcherId = researcherId,
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow
            };

            var prefs = ResearcherPreferences.CreateDefault(researcherId, utcNow);

            var credential = new TotpCredential
            {
                Id = Guid.NewGuid(),
                ResearcherId = researcherId,
                CredentialStorageKey = credKey,
                Version = 1,
                IsActive = true,
                LastAcceptedTimeStep = pending.VerifiedTimeStep,
                CreatedUtc = utcNow
            };

            await using var tx = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            context.ResearcherAccounts.Add(account);
            context.ResearcherProfiles.Add(profile);
            context.ResearcherPreferences.Add(prefs);
            context.TotpCredentials.Add(credential);
            context.RecoveryCodes.AddRange(recoveryEntities);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            // Ensure researcher directories exist.
            Directory.CreateDirectory(paths.GetResearcherAvatarDirectory(researcherId));
            Directory.CreateDirectory(paths.GetResearcherPreferencesDirectory(researcherId));
            Directory.CreateDirectory(paths.GetResearcherWorkspacesDirectory(researcherId));

            var session = await sessionService.CreateSessionAsync(researcherId, rememberDevice, cancellationToken).ConfigureAwait(false);
            currentUser.SetAuthenticated(
                researcherId,
                account.NormalizedPhoneNumber,
                profile.GetDisplayName(account.NormalizedPhoneNumber),
                profile.GetInitials(account.NormalizedPhoneNumber),
                null,
                session.SessionId);

            await researcherPreferencesService.LoadForCurrentResearcherAsync(cancellationToken).ConfigureAwait(false);
            await auditService.RecordAsync(researcherId, AuthenticationEventType.AuthenticatorEnrolled, true, "Initial TOTP authenticator enrolled.", cancellationToken).ConfigureAwait(false);
            await auditService.RecordAsync(researcherId, AuthenticationEventType.RegistrationCompleted, true, "Local researcher account created.", cancellationToken).ConfigureAwait(false);

            return new RegistrationCompletionResult(true, researcherId, plaintextCodes, null);
        }
        finally
        {
            Array.Clear(pending.SecretBytes);
        }
    }

    public async Task<LoginResult> LoginAsync(
        string countryIsoCode,
        string rawPhoneNumber,
        string totpCode,
        bool rememberDevice,
        CancellationToken cancellationToken = default)
    {
        var normalized = phoneNormalizer.Normalize(countryIsoCode, rawPhoneNumber);
        if (!normalized.IsValid || normalized.NormalizedE164 is null)
        {
            return new LoginResult(false, null, false, null, normalized.ErrorMessage);
        }

        if (string.IsNullOrWhiteSpace(totpCode))
        {
            return new LoginResult(false, null, false, null, "Enter the 6-digit code from your authenticator app.");
        }

        await using var lookupContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var accountId = await lookupContext.ResearcherAccounts
            .AsNoTracking()
            .Where(a => a.NormalizedPhoneNumber == normalized.NormalizedE164 && a.Status == AccountStatus.Active)
            .Select(a => (Guid?)a.Id)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (!accountId.HasValue)
        {
            await auditService.RecordAsync(null, AuthenticationEventType.LoginFailed, false, "Authentication failed for unrecognised account.", cancellationToken).ConfigureAwait(false);
            return new LoginResult(false, null, false, null, "Authentication failed. Check your phone number and 6-digit authenticator code.");
        }

        var gate = _accountLocks.GetOrAdd(accountId.Value, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var verifyResult = await VerifyAccountTotpCoreAsync(accountId.Value, totpCode, cancellationToken).ConfigureAwait(false);
            if (!verifyResult.Succeeded)
            {
                return new LoginResult(false, null, verifyResult.IsLockedOut, verifyResult.LockoutRemaining, verifyResult.ErrorMessage);
            }

            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var account = await context.ResearcherAccounts
                .Include(a => a.Profile)
                .SingleAsync(a => a.Id == accountId.Value, cancellationToken)
                .ConfigureAwait(false);

            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            account.LastAuthenticatedUtc = utcNow;
            account.UpdatedUtc = utcNow;
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            var session = await sessionService.CreateSessionAsync(account.Id, rememberDevice, cancellationToken).ConfigureAwait(false);
            var profile = account.Profile;
            string? avatarPath = null;
            if (!string.IsNullOrWhiteSpace(profile?.AvatarFileName))
            {
                var candidate = Path.Combine(paths.GetResearcherAvatarDirectory(account.Id), profile.AvatarFileName);
                if (File.Exists(candidate))
                {
                    avatarPath = candidate;
                }
            }

            currentUser.SetAuthenticated(
                account.Id,
                account.NormalizedPhoneNumber,
                profile?.GetDisplayName(account.NormalizedPhoneNumber) ?? account.NormalizedPhoneNumber,
                profile?.GetInitials(account.NormalizedPhoneNumber) ?? "RS",
                avatarPath,
                session.SessionId);

            await researcherPreferencesService.LoadForCurrentResearcherAsync(cancellationToken).ConfigureAwait(false);
            await auditService.RecordAsync(account.Id, AuthenticationEventType.LoginSucceeded, true,
                rememberDevice ? "Signed in with remembered device session." : "Signed in with local session.",
                cancellationToken).ConfigureAwait(false);

            return new LoginResult(true, account.Id, false, null, null);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<AuthActionResult> VerifyCurrentUserTotpAsync(string totpCode, CancellationToken cancellationToken = default)
    {
        if (!currentUser.IsAuthenticated || !currentUser.ResearcherId.HasValue)
        {
            return new AuthActionResult(false, "No researcher is currently signed in.");
        }

        var researcherId = currentUser.ResearcherId.Value;
        var gate = _accountLocks.GetOrAdd(researcherId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await VerifyAccountTotpCoreAsync(researcherId, totpCode, cancellationToken, isAlreadyAuthenticatedSession: true).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<RecoveryStartResult> BeginRecoveryAsync(
        string countryIsoCode,
        string rawPhoneNumber,
        string recoveryCode,
        CancellationToken cancellationToken = default)
    {
        var normalized = phoneNormalizer.Normalize(countryIsoCode, rawPhoneNumber);
        if (!normalized.IsValid || normalized.NormalizedE164 is null)
        {
            return new RecoveryStartResult(false, null, false, null, normalized.ErrorMessage);
        }

        if (string.IsNullOrWhiteSpace(recoveryCode))
        {
            return new RecoveryStartResult(false, null, false, null, "Enter one of your unused single-use recovery codes.");
        }

        await using var lookupContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var accountId = await lookupContext.ResearcherAccounts
            .AsNoTracking()
            .Where(a => a.NormalizedPhoneNumber == normalized.NormalizedE164 && a.Status == AccountStatus.Active)
            .Select(a => (Guid?)a.Id)
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (!accountId.HasValue)
        {
            await auditService.RecordAsync(null, AuthenticationEventType.RecoveryFailed, false, "Recovery failed for unrecognised account.", cancellationToken).ConfigureAwait(false);
            return new RecoveryStartResult(false, null, false, null, "Recovery failed. Check your phone number and recovery code.");
        }

        var gate = _accountLocks.GetOrAdd(accountId.Value, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var account = await context.ResearcherAccounts
                .SingleAsync(a => a.Id == accountId.Value, cancellationToken)
                .ConfigureAwait(false);

            if (account.RecoveryLockoutEndUtc is { } lockUntil && lockUntil > utcNow)
            {
                var remaining = lockUntil - utcNow;
                return new RecoveryStartResult(false, null, true, remaining,
                    $"Too many failed recovery attempts. Try again in {Math.Ceiling(remaining.TotalMinutes)} minute(s).");
            }

            var unusedCodes = await context.RecoveryCodes
                .Where(r => r.ResearcherId == account.Id && !r.IsUsed && r.RevokedUtc == null)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var matched = unusedCodes.FirstOrDefault(r => recoveryCodeService.VerifyCode(recoveryCode, r.CodeHash));
            if (matched is null)
            {
                account.FailedRecoveryAttempts++;
                TimeSpan? lockoutDuration = null;
                if (account.FailedRecoveryAttempts >= MaxRecoveryAttemptsBeforeLockout)
                {
                    var multiplier = Math.Min(account.FailedRecoveryAttempts - MaxRecoveryAttemptsBeforeLockout + 1, 6);
                    lockoutDuration = TimeSpan.FromMinutes(5 * multiplier);
                    account.RecoveryLockoutEndUtc = utcNow.Add(lockoutDuration.Value);
                }

                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await auditService.RecordAsync(account.Id, AuthenticationEventType.RecoveryFailed, false, "Invalid recovery code submitted.", cancellationToken).ConfigureAwait(false);

                return lockoutDuration.HasValue
                    ? new RecoveryStartResult(false, null, true, lockoutDuration, $"Too many failed recovery attempts. Try again in {Math.Ceiling(lockoutDuration.Value.TotalMinutes)} minute(s).")
                    : new RecoveryStartResult(false, null, false, null, "Recovery failed. Check your phone number and recovery code.");
            }

            // Atomically consume the single-use recovery code.
            matched.IsUsed = true;
            matched.UsedUtc = utcNow;
            account.FailedRecoveryAttempts = 0;
            account.RecoveryLockoutEndUtc = null;
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            var enrollment = enrollmentService.StartReplacementEnrollment(account.Id, account.NormalizedPhoneNumber, isRecoverySession: true);
            return new RecoveryStartResult(true, enrollment, false, null, null);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<RecoveryCompletionResult> CompleteRecoveryAsync(
        Guid recoveryEnrollmentId,
        string newTotpCode,
        CancellationToken cancellationToken = default)
    {
        var verify = enrollmentService.VerifyEnrollmentCode(recoveryEnrollmentId, newTotpCode);
        if (!verify.Succeeded)
        {
            return new RecoveryCompletionResult(false, [], verify.ErrorMessage);
        }

        var pending = _enrollmentImpl.TryTakeVerified(recoveryEnrollmentId);
        if (pending is null || !pending.ExistingResearcherId.HasValue || !pending.IsRecoverySession)
        {
            return new RecoveryCompletionResult(false, [], "Recovery session has expired. Please start recovery again.");
        }

        try
        {
            var researcherId = pending.ExistingResearcherId.Value;
            var utcNow = timeProvider.GetUtcNow().UtcDateTime;

            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var account = await context.ResearcherAccounts
                .Include(a => a.Profile)
                .Include(a => a.TotpCredentials)
                .Include(a => a.RecoveryCodes)
                .SingleAsync(a => a.Id == researcherId, cancellationToken)
                .ConfigureAwait(false);

            var nextCredVersion = (account.TotpCredentials.Max(c => (int?)c.Version) ?? 0) + 1;
            var newCredKey = $"totp-v{nextCredVersion}-{Guid.NewGuid():N}";
            await credentialStore.SaveSecretAsync(researcherId, newCredKey, pending.SecretBytes, cancellationToken).ConfigureAwait(false);

            var nextRecoveryVersion = (account.RecoveryCodes.Max(r => (int?)r.GenerationVersion) ?? 0) + 1;
            var newPlaintextCodes = recoveryCodeService.GenerateCodes(10);

            await using var tx = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            var oldKeys = new List<string>();
            foreach (var oldCred in account.TotpCredentials.Where(c => c.IsActive))
            {
                oldCred.IsActive = false;
                oldCred.RevokedUtc = utcNow;
                oldKeys.Add(oldCred.CredentialStorageKey);
            }

            foreach (var oldCode in account.RecoveryCodes.Where(r => !r.IsUsed && r.RevokedUtc == null))
            {
                oldCode.RevokedUtc = utcNow;
            }

            context.TotpCredentials.Add(new TotpCredential
            {
                Id = Guid.NewGuid(),
                ResearcherId = researcherId,
                CredentialStorageKey = newCredKey,
                Version = nextCredVersion,
                IsActive = true,
                LastAcceptedTimeStep = pending.VerifiedTimeStep,
                CreatedUtc = utcNow
            });

            foreach (var code in newPlaintextCodes)
            {
                context.RecoveryCodes.Add(new RecoveryCode
                {
                    Id = Guid.NewGuid(),
                    ResearcherId = researcherId,
                    GenerationVersion = nextRecoveryVersion,
                    CodeHash = recoveryCodeService.HashCode(code),
                    IsUsed = false,
                    CreatedUtc = utcNow
                });
            }

            account.FailedAuthAttempts = 0;
            account.LockoutEndUtc = null;
            account.LastAuthenticatedUtc = utcNow;
            account.UpdatedUtc = utcNow;

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            // Clean up old DPAPI credential files & revoke all previous sessions.
            foreach (var key in oldKeys)
            {
                await credentialStore.DeleteSecretAsync(researcherId, key, cancellationToken).ConfigureAwait(false);
            }

            await sessionService.RevokeAllSessionsAsync(researcherId, cancellationToken).ConfigureAwait(false);
            var session = await sessionService.CreateSessionAsync(researcherId, rememberDevice: false, cancellationToken).ConfigureAwait(false);

            currentUser.SetAuthenticated(
                researcherId,
                account.NormalizedPhoneNumber,
                account.Profile?.GetDisplayName(account.NormalizedPhoneNumber) ?? account.NormalizedPhoneNumber,
                account.Profile?.GetInitials(account.NormalizedPhoneNumber) ?? "RS",
                ResolveAvatarPath(researcherId, account.Profile?.AvatarFileName),
                session.SessionId);

            await researcherPreferencesService.LoadForCurrentResearcherAsync(cancellationToken).ConfigureAwait(false);
            await auditService.RecordAsync(researcherId, AuthenticationEventType.AccountRecovered, true,
                "Account recovered using single-use recovery code; authenticator and recovery codes replaced.", cancellationToken).ConfigureAwait(false);

            return new RecoveryCompletionResult(true, newPlaintextCodes, null);
        }
        finally
        {
            Array.Clear(pending.SecretBytes);
        }
    }

    public async Task<AuthenticatorReplacementResult> CompleteAuthenticatorReplacementAsync(
        Guid replacementEnrollmentId,
        string currentTotpCode,
        string newTotpCode,
        CancellationToken cancellationToken = default)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            return new AuthenticatorReplacementResult(false, "You must be signed in and unlocked to replace your authenticator.");
        }

        var reauth = await VerifyCurrentUserTotpAsync(currentTotpCode, cancellationToken).ConfigureAwait(false);
        if (!reauth.Succeeded)
        {
            return new AuthenticatorReplacementResult(false, reauth.ErrorMessage ?? "Current authenticator verification failed.");
        }

        var verifyNew = enrollmentService.VerifyEnrollmentCode(replacementEnrollmentId, newTotpCode);
        if (!verifyNew.Succeeded)
        {
            return new AuthenticatorReplacementResult(false, verifyNew.ErrorMessage);
        }

        var pending = _enrollmentImpl.TryTakeVerified(replacementEnrollmentId);
        if (pending is null || pending.ExistingResearcherId != currentUser.ResearcherId.Value)
        {
            return new AuthenticatorReplacementResult(false, "Authenticator replacement session expired. Please try again.");
        }

        try
        {
            var researcherId = currentUser.ResearcherId.Value;
            var utcNow = timeProvider.GetUtcNow().UtcDateTime;

            await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var existingCreds = await context.TotpCredentials
                .Where(c => c.ResearcherId == researcherId)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var nextVersion = (existingCreds.Max(c => (int?)c.Version) ?? 0) + 1;
            var newKey = $"totp-v{nextVersion}-{Guid.NewGuid():N}";
            await credentialStore.SaveSecretAsync(researcherId, newKey, pending.SecretBytes, cancellationToken).ConfigureAwait(false);

            var oldKeys = new List<string>();
            foreach (var old in existingCreds.Where(c => c.IsActive))
            {
                old.IsActive = false;
                old.RevokedUtc = utcNow;
                oldKeys.Add(old.CredentialStorageKey);
            }

            context.TotpCredentials.Add(new TotpCredential
            {
                Id = Guid.NewGuid(),
                ResearcherId = researcherId,
                CredentialStorageKey = newKey,
                Version = nextVersion,
                IsActive = true,
                LastAcceptedTimeStep = pending.VerifiedTimeStep,
                CreatedUtc = utcNow
            });

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            foreach (var key in oldKeys)
            {
                await credentialStore.DeleteSecretAsync(researcherId, key, cancellationToken).ConfigureAwait(false);
            }

            // Revoke all previous sessions and issue a fresh non-remembered session.
            await sessionService.RevokeAllSessionsAsync(researcherId, cancellationToken).ConfigureAwait(false);
            var newSession = await sessionService.CreateSessionAsync(researcherId, rememberDevice: false, cancellationToken).ConfigureAwait(false);
            currentUser.SetAuthenticated(
                researcherId,
                currentUser.NormalizedPhoneNumber!,
                currentUser.DisplayName,
                currentUser.Initials,
                currentUser.AvatarFilePath,
                newSession.SessionId);

            await auditService.RecordAsync(researcherId, AuthenticationEventType.AuthenticatorReplaced, true,
                $"Authenticator replaced (credential version {nextVersion}); previous sessions revoked.", cancellationToken).ConfigureAwait(false);

            return new AuthenticatorReplacementResult(true, null);
        }
        finally
        {
            Array.Clear(pending.SecretBytes);
        }
    }

    public async Task<RegenerateRecoveryCodesResult> RegenerateRecoveryCodesAsync(string freshTotpCode, CancellationToken cancellationToken = default)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            return new RegenerateRecoveryCodesResult(false, [], "You must be signed in and unlocked to regenerate recovery codes.");
        }

        var reauth = await VerifyCurrentUserTotpAsync(freshTotpCode, cancellationToken).ConfigureAwait(false);
        if (!reauth.Succeeded)
        {
            return new RegenerateRecoveryCodesResult(false, [], reauth.ErrorMessage);
        }

        var researcherId = currentUser.ResearcherId.Value;
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var newCodes = recoveryCodeService.GenerateCodes(10);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await context.RecoveryCodes
            .Where(r => r.ResearcherId == researcherId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var nextVersion = (existing.Max(r => (int?)r.GenerationVersion) ?? 0) + 1;
        foreach (var old in existing.Where(r => !r.IsUsed && r.RevokedUtc == null))
        {
            old.RevokedUtc = utcNow;
        }

        foreach (var code in newCodes)
        {
            context.RecoveryCodes.Add(new RecoveryCode
            {
                Id = Guid.NewGuid(),
                ResearcherId = researcherId,
                GenerationVersion = nextVersion,
                CodeHash = recoveryCodeService.HashCode(code),
                IsUsed = false,
                CreatedUtc = utcNow
            });
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await auditService.RecordAsync(researcherId, AuthenticationEventType.RecoveryCodesRegenerated, true,
            "Recovery codes regenerated; previous unused codes revoked.", cancellationToken).ConfigureAwait(false);

        return new RegenerateRecoveryCodesResult(true, newCodes, null);
    }

    public async Task<AuthActionResult> ChangePhoneNumberAsync(
        string countryIsoCode,
        string newRawPhoneNumber,
        string freshTotpCode,
        CancellationToken cancellationToken = default)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            return new AuthActionResult(false, "You must be signed in and unlocked to change your phone number.");
        }

        var normalized = phoneNormalizer.Normalize(countryIsoCode, newRawPhoneNumber);
        if (!normalized.IsValid || normalized.NormalizedE164 is null)
        {
            return new AuthActionResult(false, normalized.ErrorMessage);
        }

        var reauth = await VerifyCurrentUserTotpAsync(freshTotpCode, cancellationToken).ConfigureAwait(false);
        if (!reauth.Succeeded)
        {
            return reauth;
        }

        var researcherId = currentUser.ResearcherId.Value;
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var duplicate = await context.ResearcherAccounts
            .AnyAsync(a => a.NormalizedPhoneNumber == normalized.NormalizedE164 && a.Id != researcherId, cancellationToken)
            .ConfigureAwait(false);

        if (duplicate)
        {
            return new AuthActionResult(false, "Another local account is already using this phone number.");
        }

        var account = await context.ResearcherAccounts
            .Include(a => a.Profile)
            .SingleAsync(a => a.Id == researcherId, cancellationToken)
            .ConfigureAwait(false);

        account.NormalizedPhoneNumber = normalized.NormalizedE164;
        account.CountryIsoCode = normalized.CountryIsoCode;
        account.CountryDialCode = normalized.CountryDialCode;
        account.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        currentUser.UpdateProfileSummary(
            account.Profile?.GetDisplayName(account.NormalizedPhoneNumber) ?? account.NormalizedPhoneNumber,
            account.Profile?.GetInitials(account.NormalizedPhoneNumber) ?? "RS",
            currentUser.AvatarFilePath,
            account.NormalizedPhoneNumber);

        await auditService.RecordAsync(researcherId, AuthenticationEventType.PhoneNumberChanged, true,
            "Local phone number identifier updated.", cancellationToken).ConfigureAwait(false);

        return new AuthActionResult(true);
    }

    public async Task<AuthActionResult> DeleteAccountAsync(string freshTotpCode, CancellationToken cancellationToken = default)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            return new AuthActionResult(false, "You must be signed in and unlocked to delete your account.");
        }

        var reauth = await VerifyCurrentUserTotpAsync(freshTotpCode, cancellationToken).ConfigureAwait(false);
        if (!reauth.Succeeded)
        {
            return reauth;
        }

        var researcherId = currentUser.ResearcherId.Value;

        await sessionService.RevokeAllSessionsAsync(researcherId, cancellationToken).ConfigureAwait(false);
        await credentialStore.DeleteAllForOwnerAsync(researcherId, cancellationToken).ConfigureAwait(false);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var account = await context.ResearcherAccounts.SingleOrDefaultAsync(a => a.Id == researcherId, cancellationToken).ConfigureAwait(false);
        if (account is not null)
        {
            context.ResearcherAccounts.Remove(account);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        // Invalidate researcher-scoped caches and remove researcher-only profile/workspace directories.
        memoryCacheService.InvalidateResearcher(researcherId);
        await diskCacheService.InvalidateResearcherAsync(researcherId, cancellationToken).ConfigureAwait(false);
        TryDeleteResearcherDirectory(paths.ProfilesDirectory, paths.GetResearcherProfileDirectory(researcherId));
        TryDeleteResearcherDirectory(paths.WorkspacesDirectory, paths.GetResearcherWorkspacesDirectory(researcherId));

        await auditService.RecordAsync(null, AuthenticationEventType.AccountDeleted, true,
            $"Local researcher account {researcherId:N} deleted.", cancellationToken).ConfigureAwait(false);

        workspaceContext.Clear();
        researcherPreferencesService.ResetToPreAuthentication();
        currentUser.Clear();

        return new AuthActionResult(true);
    }

    public async Task<AccountSecurityOverview> GetSecurityOverviewAsync(CancellationToken cancellationToken = default)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        }

        var researcherId = currentUser.ResearcherId.Value;
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var account = await context.ResearcherAccounts
            .AsNoTracking()
            .SingleAsync(a => a.Id == researcherId, cancellationToken)
            .ConfigureAwait(false);

        var activeCred = await context.TotpCredentials
            .AsNoTracking()
            .Where(c => c.ResearcherId == researcherId && c.IsActive)
            .OrderByDescending(c => c.Version)
            .FirstAsync(cancellationToken)
            .ConfigureAwait(false);

        var remainingCodes = await context.RecoveryCodes
            .CountAsync(r => r.ResearcherId == researcherId && !r.IsUsed && r.RevokedUtc == null, cancellationToken)
            .ConfigureAwait(false);

        var sessions = await sessionService.GetActiveSessionsAsync(researcherId, cancellationToken).ConfigureAwait(false);
        var events = await auditService.GetRecentEventsForCurrentUserAsync(25, cancellationToken).ConfigureAwait(false);
        var prefs = await researcherPreferencesService.LoadForCurrentResearcherAsync(cancellationToken).ConfigureAwait(false);

        return new AccountSecurityOverview(
            account.NormalizedPhoneNumber,
            activeCred.Version,
            activeCred.CreatedUtc,
            remainingCodes,
            prefs.InactivityLockMinutes,
            sessions,
            events);
    }

    public async Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        var researcherId = currentUser.ResearcherId;
        var sessionId = currentUser.ActiveSessionId;

        if (sessionId.HasValue)
        {
            await sessionService.RevokeSessionAsync(sessionId.Value, cancellationToken).ConfigureAwait(false);
        }

        if (researcherId.HasValue)
        {
            memoryCacheService.InvalidateResearcher(researcherId.Value);
            await auditService.RecordAsync(researcherId.Value, AuthenticationEventType.Logout, true,
                "Researcher signed out.", cancellationToken).ConfigureAwait(false);
        }

        workspaceContext.Clear();
        researcherPreferencesService.ResetToPreAuthentication();
        currentUser.Clear();
    }

    private async Task<AuthActionResult> VerifyAccountTotpCoreAsync(
        Guid accountId,
        string totpCode,
        CancellationToken cancellationToken,
        bool isAlreadyAuthenticatedSession = false)
    {
        if (string.IsNullOrWhiteSpace(totpCode))
        {
            return new AuthActionResult(false, "Enter the 6-digit code from your authenticator app.");
        }

        var cleanedInput = totpCode.Replace(" ", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal).Trim();
        if (cleanedInput.Length != 6 || !cleanedInput.All(char.IsAsciiDigit))
        {
            return new AuthActionResult(false, "Authenticator code must be exactly 6 digits.");
        }

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var account = await context.ResearcherAccounts
            .SingleOrDefaultAsync(a => a.Id == accountId && a.Status == AccountStatus.Active, cancellationToken)
            .ConfigureAwait(false);

        if (account is null)
        {
            return new AuthActionResult(false, "Authentication failed.");
        }

        if (account.LockoutEndUtc is { } lockUntil && lockUntil > utcNow)
        {
            var remaining = lockUntil - utcNow;
            return new AuthActionResult(false,
                $"Too many failed attempts. Please wait {Math.Ceiling(remaining.TotalSeconds)} second(s) before trying again.",
                IsLockedOut: true,
                LockoutRemaining: remaining);
        }

        var activeCred = await context.TotpCredentials
            .Where(c => c.ResearcherId == accountId && c.IsActive)
            .OrderByDescending(c => c.Version)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (activeCred is null)
        {
            return new AuthActionResult(false, "Authenticator credential is missing. Use Lost Access to Authenticator to recover.");
        }

        var secretBytes = await credentialStore.TryReadSecretAsync(accountId, activeCred.CredentialStorageKey, cancellationToken).ConfigureAwait(false);
        if (secretBytes is null)
        {
            return new AuthActionResult(false, "Protected authenticator credential could not be unlocked on this Windows account.");
        }

        TotpVerificationResult verification;
        try
        {
            verification = totpService.VerifyCode(secretBytes, totpCode, utcNow, activeCred.LastAcceptedTimeStep);
        }
        finally
        {
            Array.Clear(secretBytes);
        }

        if (!verification.IsValid)
        {
            account.FailedAuthAttempts++;
            account.LastFailedAuthUtc = utcNow;

            TimeSpan? lockoutDuration = null;
            if (account.FailedAuthAttempts >= MaxFailedAttemptsBeforeLockout)
            {
                var step = account.FailedAuthAttempts - MaxFailedAttemptsBeforeLockout;
                var minutes = Math.Min(1 * (1 << Math.Min(step, 4)), 15); // 1m, 2m, 4m, 8m, 15m cap
                lockoutDuration = TimeSpan.FromMinutes(minutes);
                account.LockoutEndUtc = utcNow.Add(lockoutDuration.Value);
            }

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            if (lockoutDuration.HasValue)
            {
                await auditService.RecordAsync(accountId, AuthenticationEventType.AccountLockedOut, false,
                    $"Temporary lockout triggered after {account.FailedAuthAttempts} failed attempts.", cancellationToken).ConfigureAwait(false);

                return new AuthActionResult(
                    false,
                    $"Too many failed attempts. Account temporarily locked for {Math.Ceiling(lockoutDuration.Value.TotalMinutes)} minute(s).",
                    IsLockedOut: true,
                    LockoutRemaining: lockoutDuration);
            }

            await auditService.RecordAsync(accountId, AuthenticationEventType.LoginFailed, false,
                verification.WasReplayed ? "Replayed TOTP code rejected." : "Invalid TOTP code submitted.", cancellationToken).ConfigureAwait(false);

            return new AuthActionResult(false,
                (verification.WasReplayed || isAlreadyAuthenticatedSession) && !string.IsNullOrWhiteSpace(verification.ErrorMessage)
                    ? verification.ErrorMessage
                    : "Authentication failed. Check your phone number and 6-digit authenticator code (ensure your device clock is accurate).");
        }

        // Atomically persist consumed time step and clear failure counters.
        activeCred.LastAcceptedTimeStep = verification.MatchedTimeStep;
        account.FailedAuthAttempts = 0;
        account.LockoutEndUtc = null;
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new AuthActionResult(true);
    }

    private string? ResolveAvatarPath(Guid researcherId, string? avatarFileName)
    {
        if (string.IsNullOrWhiteSpace(avatarFileName))
        {
            return null;
        }

        var path = Path.Combine(paths.GetResearcherAvatarDirectory(researcherId), avatarFileName);
        return File.Exists(path) ? path : null;
    }

    private static void TryDeleteResearcherDirectory(string allowedRoot, string targetDir)
    {
        if (!Directory.Exists(targetDir))
        {
            return;
        }

        DiskCachePathValidator.ValidatePathWithinRoot(allowedRoot, targetDir);
        try
        {
            Directory.Delete(targetDir, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup if a file handle is transiently open.
        }
    }
}
