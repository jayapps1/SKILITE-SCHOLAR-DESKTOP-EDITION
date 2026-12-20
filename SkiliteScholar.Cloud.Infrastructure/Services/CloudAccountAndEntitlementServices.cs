using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkiliteScholar.Cloud.Application;
using SkiliteScholar.Cloud.Domain;
using SkiliteScholar.Cloud.Infrastructure.Persistence;

namespace SkiliteScholar.Cloud.Infrastructure.Services;

/// <summary>
/// Manages verified CloudAccount identities, desktop device linking, session validation,
/// and revocation. Identity is strictly derived from server-validated OIDC/JWT claims.
/// </summary>
public sealed class CloudIdentityAndLinkingService(
    CloudDbContext db,
    IOptions<CloudGatewayOptions> options,
    TimeProvider timeProvider) : ICloudIdentityService, ICloudDeviceConnectionService
{
    public async Task<CloudAccountProfileDto> EnsureAccountForVerifiedIdentityAsync(
        VerifiedOnlineIdentity identity,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (string.IsNullOrWhiteSpace(identity.Issuer) || string.IsNullOrWhiteSpace(identity.SubjectId))
        {
            throw new InvalidOperationException("Verified online identity must include both Issuer and SubjectId.");
        }

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var account = await db.CloudAccounts
            .Include(a => a.Entitlement)
            .FirstOrDefaultAsync(
                a => a.IdentityIssuer == identity.Issuer && a.ExternalSubjectId == identity.SubjectId,
                cancellationToken)
            .ConfigureAwait(false);

        if (account is null)
        {
            var opts = options.Value;
            // Managed AI is denied by default on Starter. Only isolated Dev/Test with Fake provider may opt-in.
            var grantDevTest = opts.GrantDevTestManagedAiEntitlement &&
                               string.Equals(opts.UpstreamProvider, "Fake", StringComparison.OrdinalIgnoreCase);

            var tier = grantDevTest ? CloudPlanTier.Companion : CloudPlanTier.Starter;
            var allowedModels = grantDevTest
                ? string.Join(",", opts.AllowedGenerationModels.Concat(opts.AllowedEmbeddingModels).Distinct(StringComparer.OrdinalIgnoreCase))
                : string.Empty;

            var verifiedPhone = identity.PhoneNumberVerified && !string.IsNullOrWhiteSpace(identity.PhoneNumber)
                ? identity.PhoneNumber.Trim()
                : null;

            // Never automatically merge accounts solely because displayed phone numbers match.
            if (!string.IsNullOrWhiteSpace(verifiedPhone))
            {
                var duplicatePhoneOwner = await db.CloudAccounts
                    .AsNoTracking()
                    .AnyAsync(a => a.NormalizedPhoneNumber == verifiedPhone, cancellationToken)
                    .ConfigureAwait(false);
                if (duplicatePhoneOwner)
                {
                    throw new InvalidOperationException(
                        "An online account with this verified phone number already exists under a different identity. Sign in to the existing account instead of creating a duplicate.");
                }
            }

            account = new CloudAccount
            {
                Id = Guid.NewGuid(),
                IdentityIssuer = identity.Issuer.Trim(),
                ExternalSubjectId = identity.SubjectId.Trim(),
                NormalizedPhoneNumber = verifiedPhone,
                PhoneVerified = verifiedPhone is not null,
                PhoneVerifiedUtc = verifiedPhone is not null ? utcNow : null,
                FirstName = identity.FirstName?.Trim(),
                LastName = identity.LastName?.Trim(),
                Email = identity.Email?.Trim(),
                DisplayName = identity.DisplayName?.Trim(),
                TermsAcceptedUtc = utcNow,
                PlanTier = tier,
                Status = CloudAccountStatus.Active,
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow,
                Entitlement = new CloudEntitlement
                {
                    Id = Guid.NewGuid(),
                    PlanTier = tier,
                    ManagedAiEnabled = grantDevTest,
                    AllowedModelsCsv = allowedModels,
                    DailyRequestLimit = grantDevTest ? 200 : 0,
                    MaxTokensPerRequest = 4096,
                    CloudStorageEligible = false,
                    CreditsAvailable = null, // Credit ledger is Phase 6E; never fabricate balances
                    UpdatedUtc = utcNow
                }
            };

            db.CloudAccounts.Add(account);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var changed = false;
            if (!string.IsNullOrWhiteSpace(identity.Email) && account.Email != identity.Email.Trim())
            {
                account.Email = identity.Email.Trim();
                changed = true;
            }
            if (!string.IsNullOrWhiteSpace(identity.DisplayName) && account.DisplayName != identity.DisplayName.Trim())
            {
                account.DisplayName = identity.DisplayName.Trim();
                changed = true;
            }
            if (!string.IsNullOrWhiteSpace(identity.FirstName) && account.FirstName != identity.FirstName.Trim())
            {
                account.FirstName = identity.FirstName.Trim();
                changed = true;
            }
            if (!string.IsNullOrWhiteSpace(identity.LastName) && account.LastName != identity.LastName.Trim())
            {
                account.LastName = identity.LastName.Trim();
                changed = true;
            }
            // Only the trusted OIDC IdP claim phone_number_verified=true can set server-side PhoneVerified.
            if (identity.PhoneNumberVerified && !string.IsNullOrWhiteSpace(identity.PhoneNumber))
            {
                var verifiedPhone = identity.PhoneNumber.Trim();
                if (!string.Equals(account.NormalizedPhoneNumber, verifiedPhone, StringComparison.Ordinal))
                {
                    var ownedByOther = await db.CloudAccounts
                        .AsNoTracking()
                        .AnyAsync(a => a.NormalizedPhoneNumber == verifiedPhone && a.Id != account.Id, cancellationToken)
                        .ConfigureAwait(false);
                    if (ownedByOther)
                    {
                        throw new InvalidOperationException("This phone number is already verified on another cloud account.");
                    }

                    account.NormalizedPhoneNumber = verifiedPhone;
                    account.PhoneVerified = true;
                    account.PhoneVerifiedUtc = utcNow;
                    changed = true;
                }
                else if (!account.PhoneVerified)
                {
                    account.PhoneVerified = true;
                    account.PhoneVerifiedUtc = utcNow;
                    changed = true;
                }
            }
            if (changed)
            {
                account.UpdatedUtc = utcNow;
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        return MapProfile(account);
    }

    public async Task<CloudAccountProfileDto?> GetProfileAsync(Guid cloudAccountId, CancellationToken cancellationToken = default)
    {
        var account = await db.CloudAccounts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == cloudAccountId, cancellationToken)
            .ConfigureAwait(false);
        return account is null ? null : MapProfile(account);
    }

    public async Task<LinkDesktopDeviceResponse> LinkDeviceAsync(
        VerifiedOnlineIdentity identity,
        LinkDesktopDeviceRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.DeviceName) || string.IsNullOrWhiteSpace(request.DeviceFingerprint))
        {
            throw new ArgumentException("DeviceName and DeviceFingerprint are required.");
        }

        var profile = await EnsureAccountForVerifiedIdentityAsync(identity, cancellationToken).ConfigureAwait(false);
        if (profile.Status != CloudAccountStatus.Active)
        {
            throw new UnauthorizedAccessException("This cloud account is not active.");
        }

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var rawToken = $"skc_{Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant()}";
        var tokenHash = Sha256Hex(rawToken);
        var fpHash = Sha256Hex(request.DeviceFingerprint.Trim());
        var lifetimeDays = Math.Clamp(options.Value.DeviceSessionLifetimeDays, 1, 90);

        var connection = new DesktopDeviceConnection
        {
            Id = Guid.NewGuid(),
            CloudAccountId = profile.CloudAccountId,
            DeviceName = request.DeviceName.Trim()[..Math.Min(160, request.DeviceName.Trim().Length)],
            DeviceFingerprintHash = fpHash,
            AccessTokenHash = tokenHash,
            IssuedUtc = utcNow,
            ExpiresUtc = utcNow.AddDays(lifetimeDays),
            LastUsedUtc = utcNow,
            Status = DeviceConnectionStatus.Active
        };

        db.DesktopDeviceConnections.Add(connection);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var entitlementService = new CloudEntitlementService(db, options, timeProvider);
        var entitlement = await entitlementService.GetEntitlementAsync(profile.CloudAccountId, cancellationToken).ConfigureAwait(false);

        return new LinkDesktopDeviceResponse(connection.Id, rawToken, connection.ExpiresUtc, profile, entitlement);
    }

    public async Task<ValidatedDeviceSession?> ValidateSessionTokenAsync(
        string rawSessionToken,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rawSessionToken)) return null;

        var tokenHash = Sha256Hex(rawSessionToken.Trim());
        var conn = await db.DesktopDeviceConnections
            .Include(c => c.CloudAccount)
            .FirstOrDefaultAsync(c => c.AccessTokenHash == tokenHash, cancellationToken)
            .ConfigureAwait(false);

        if (conn is null || conn.CloudAccount is null) return null;
        if (conn.Status != DeviceConnectionStatus.Active) return null;
        if (conn.CloudAccount.Status != CloudAccountStatus.Active) return null;

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        if (conn.ExpiresUtc <= utcNow)
        {
            conn.Status = DeviceConnectionStatus.Expired;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        conn.LastUsedUtc = utcNow;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new ValidatedDeviceSession(
            conn.CloudAccountId,
            conn.Id,
            conn.CloudAccount.Email,
            conn.CloudAccount.DisplayName,
            conn.CloudAccount.PlanTier);
    }

    public async Task<IReadOnlyList<CloudDeviceConnectionDto>> ListConnectionsAsync(
        Guid cloudAccountId,
        CancellationToken cancellationToken = default)
    {
        return await db.DesktopDeviceConnections
            .AsNoTracking()
            .Where(c => c.CloudAccountId == cloudAccountId)
            .OrderByDescending(c => c.IssuedUtc)
            .Select(c => new CloudDeviceConnectionDto(
                c.Id, c.DeviceName, c.Status, c.IssuedUtc, c.ExpiresUtc, c.LastUsedUtc, c.RevokedUtc))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<bool> RevokeConnectionAsync(
        Guid cloudAccountId,
        Guid connectionId,
        CancellationToken cancellationToken = default)
    {
        var conn = await db.DesktopDeviceConnections
            .FirstOrDefaultAsync(c => c.Id == connectionId && c.CloudAccountId == cloudAccountId, cancellationToken)
            .ConfigureAwait(false);

        if (conn is null) return false;
        if (conn.Status == DeviceConnectionStatus.Revoked) return true;

        conn.Status = DeviceConnectionStatus.Revoked;
        conn.RevokedUtc = timeProvider.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    public static string Sha256Hex(string input) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();

    private static CloudAccountProfileDto MapProfile(CloudAccount a) =>
        new(a.Id, a.Email, a.DisplayName, a.PlanTier, a.Status, a.CreatedUtc, a.NormalizedPhoneNumber, a.PhoneVerified);
}

/// <summary>
/// Server-authoritative entitlement evaluation.
/// Never trusts subscription tier or allowlist values supplied by desktop clients.
/// </summary>
public sealed class CloudEntitlementService(
    CloudDbContext db,
    IOptions<CloudGatewayOptions> options,
    TimeProvider timeProvider) : ICloudEntitlementEvaluator
{
    public async Task<CloudEntitlementDto> GetEntitlementAsync(Guid cloudAccountId, CancellationToken cancellationToken = default)
    {
        var account = await db.CloudAccounts
            .AsNoTracking()
            .Include(a => a.Entitlement)
            .FirstOrDefaultAsync(a => a.Id == cloudAccountId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Cloud account not found.");

        var todayStart = timeProvider.GetUtcNow().UtcDateTime.Date;
        var todayCount = await db.ManagedAiUsageRecords
            .AsNoTracking()
            .CountAsync(u => u.CloudAccountId == cloudAccountId && u.CreatedUtc >= todayStart && u.Status == ManagedAiRequestStatus.Succeeded, cancellationToken)
            .ConfigureAwait(false);

        var ent = account.Entitlement;
        if (ent is null)
        {
            return new CloudEntitlementDto(
                account.Id, account.PlanTier, account.Status, false, [], 0, todayCount, 4096, false, null,
                "Managed Cloud AI is disabled on this account. Personal API key access remains available.");
        }

        // Intersect account-allowed models with server-global allowlist so server policy always wins,
        // and include operator-assigned TaskRoutes models for the subscriber's entitled plan tier.
        var serverAllowlist = new HashSet<string>(
            options.Value.AllowedGenerationModels.Concat(options.Value.AllowedEmbeddingModels),
            StringComparer.OrdinalIgnoreCase);

        var planTaskModels = new List<string>();
        if (ent.ManagedAiEnabled && account.Status == CloudAccountStatus.Active)
        {
            foreach (var rule in options.Value.TaskRoutes.Values)
            {
                if (ent.PlanTier is CloudPlanTier.Companion or CloudPlanTier.Platinum && !string.IsNullOrWhiteSpace(rule.CompanionModelId))
                    planTaskModels.Add(rule.CompanionModelId.Trim());
                if (ent.PlanTier == CloudPlanTier.Platinum && !string.IsNullOrWhiteSpace(rule.PlatinumModelId))
                    planTaskModels.Add(rule.PlatinumModelId.Trim());
            }
        }

        var effectiveModels = ent.GetAllowedModels()
            .Concat(planTaskModels)
            .Where(m => serverAllowlist.Contains(m))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var notice = ent.ManagedAiEnabled && account.Status == CloudAccountStatus.Active
            ? $"Managed Cloud AI enabled ({ent.PlanTier} plan)."
            : "Managed Cloud AI is not included on the Starter plan. Use your Personal/Local AI providers or upgrade in Plans & Billing.";

        return new CloudEntitlementDto(
            account.Id,
            ent.PlanTier,
            account.Status,
            ent.ManagedAiEnabled && account.Status == CloudAccountStatus.Active,
            effectiveModels,
            ent.DailyRequestLimit,
            todayCount,
            ent.MaxTokensPerRequest,
            ent.CloudStorageEligible,
            ent.CreditsAvailable,
            notice);
    }

    public async Task<(bool Allowed, string? ErrorCode, string? Message, CloudEntitlementDto Entitlement)> EvaluateManagedAiAccessAsync(
        Guid cloudAccountId,
        string requestedModelId,
        bool isEmbedding,
        int? requestedMaxTokens,
        CancellationToken cancellationToken = default)
    {
        var ent = await GetEntitlementAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);

        if (ent.AccountStatus != CloudAccountStatus.Active)
        {
            return (false, "ACCOUNT_INACTIVE", "Cloud account is suspended or revoked.", ent);
        }

        if (!ent.ManagedAiEnabled)
        {
            return (false, "ENTITLEMENT_REQUIRED", "Managed Cloud AI is not enabled on your current plan. Personal API access remains available.", ent);
        }

        var serverPool = isEmbedding ? options.Value.AllowedEmbeddingModels : options.Value.AllowedGenerationModels;
        if (string.IsNullOrWhiteSpace(requestedModelId) ||
            !serverPool.Contains(requestedModelId.Trim(), StringComparer.OrdinalIgnoreCase) ||
            !ent.AllowedModels.Contains(requestedModelId.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            return (false, "MODEL_NOT_ALLOWED", $"Model \"{requestedModelId}\" is not in the server-approved managed model allowlist for your plan.", ent);
        }

        if (ent.DailyRequestLimit > 0 && ent.TodayRequestCount >= ent.DailyRequestLimit)
        {
            return (false, "DAILY_LIMIT_REACHED", $"Daily managed AI request limit ({ent.DailyRequestLimit}) has been reached.", ent);
        }

        if (requestedMaxTokens.HasValue && requestedMaxTokens.Value > ent.MaxTokensPerRequest)
        {
            return (false, "TOKEN_LIMIT_EXCEEDED", $"Requested max tokens ({requestedMaxTokens.Value}) exceeds your plan limit ({ent.MaxTokensPerRequest}).", ent);
        }

        return (true, null, null, ent);
    }
}

public sealed class UsageReservationAndLedgerService(
    CloudDbContext db,
    TimeProvider timeProvider) : IUsageReservationService, ICloudUsageLedgerService
{
    public async Task<Guid> ReserveAsync(Guid cloudAccountId, string idempotencyKey, int estimatedTokens, CancellationToken cancellationToken = default)
    {
        var reservation = new UsageReservation
        {
            Id = Guid.NewGuid(),
            CloudAccountId = cloudAccountId,
            IdempotencyKey = idempotencyKey,
            EstimatedTokens = Math.Max(0, estimatedTokens),
            Status = UsageReservationStatus.Reserved,
            CreatedUtc = timeProvider.GetUtcNow().UtcDateTime
        };

        db.UsageReservations.Add(reservation);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return reservation.Id;
    }

    public async Task ReconcileAsync(Guid reservationId, int actualTokens, CancellationToken cancellationToken = default)
    {
        var reservation = await db.UsageReservations.FirstOrDefaultAsync(r => r.Id == reservationId, cancellationToken).ConfigureAwait(false);
        if (reservation is null) return;
        reservation.ActualTokens = Math.Max(0, actualTokens);
        reservation.Status = UsageReservationStatus.Reconciled;
        reservation.ReconciledUtc = timeProvider.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task ReleaseAsync(Guid reservationId, CancellationToken cancellationToken = default)
    {
        var reservation = await db.UsageReservations.FirstOrDefaultAsync(r => r.Id == reservationId, cancellationToken).ConfigureAwait(false);
        if (reservation is null) return;
        reservation.Status = UsageReservationStatus.Released;
        reservation.ReconciledUtc = timeProvider.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<CloudUsageSummaryDto> GetSummaryAsync(Guid cloudAccountId, CancellationToken cancellationToken = default)
    {
        var account = await db.CloudAccounts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == cloudAccountId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Cloud account not found.");

        var records = await db.ManagedAiUsageRecords.AsNoTracking()
            .Where(u => u.CloudAccountId == cloudAccountId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var todayStart = timeProvider.GetUtcNow().UtcDateTime.Date;
        var hasCosts = records.Any(r => r.EstimatedProviderCostUsd.HasValue);

        return new CloudUsageSummaryDto(
            CloudAccountId: cloudAccountId,
            PlanTier: account.PlanTier,
            TotalRequests: records.Count,
            SuccessfulRequests: records.Count(r => r.Status == ManagedAiRequestStatus.Succeeded),
            DeniedOrFailedRequests: records.Count(r => r.Status != ManagedAiRequestStatus.Succeeded),
            TodayRequests: records.Count(r => r.CreatedUtc >= todayStart && r.Status == ManagedAiRequestStatus.Succeeded),
            TotalInputTokens: records.Sum(r => r.InputTokens),
            TotalOutputTokens: records.Sum(r => r.OutputTokens),
            TotalEmbeddingTokens: records.Sum(r => r.EmbeddingTokens),
            TotalEstimatedProviderCostUsd: hasCosts ? records.Sum(r => r.EstimatedProviderCostUsd ?? 0m) : null,
            AccountingNotice: "Managed Cloud usage is recorded authoritatively on the server and tracked separately from Personal API usage.");
    }
}
