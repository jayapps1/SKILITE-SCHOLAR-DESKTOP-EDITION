using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkiliteScholar.Cloud.Application;
using SkiliteScholar.Cloud.Application.Auth;
using SkiliteScholar.Cloud.Domain;
using SkiliteScholar.Cloud.Infrastructure.Persistence;
using SkiliteScholar.Cloud.Infrastructure.Services;

namespace SkiliteScholar.Cloud.Infrastructure.Auth;

/// <summary>
/// Standards-based ECDSA P-256 (ES256) Proof-of-Possession device enrollment and authentication.
/// Security guarantees:
/// - Verifies cryptographic possession of a DPAPI-protected desktop device private key via a single-use server nonce.
/// - Never accepts or stores local desktop TOTP secrets.
/// - Never trusts desktop claims of remote phone/TOTP verification (PhoneVerified remains false for device-enrolled accounts).
/// - Never attaches an existing cloud account or subscription solely by matching a locally supplied phone number or email.
/// - Newly enrolled device keys receive a unique server-generated cloud identity on Starter; paid entitlements remain strictly server-authorized.
/// - Reconnecting with an already-registered, non-revoked device key securely resumes the existing cloud account and subscription.
/// </summary>
public sealed class DeviceProofOfPossessionService(
    CloudDbContext db,
    IOptions<CloudGatewayOptions> gatewayOptions,
    TimeProvider timeProvider) : IDeviceProofOfPossessionService
{
    public const string DevicePopIssuer = "urn:skilite:device-pop";
    private static readonly TimeSpan ChallengeLifetime = TimeSpan.FromSeconds(120);

    public async Task<DevicePopChallengeResponse> CreateChallengeAsync(
        DevicePopChallengeRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.DeviceFingerprint) || string.IsNullOrWhiteSpace(request.PublicKeyThumbprint))
        {
            throw new ArgumentException("DeviceFingerprint and PublicKeyThumbprint are required.");
        }

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var challenge = new DevicePopChallenge
        {
            Id = Guid.NewGuid(),
            Nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)),
            DeviceFingerprintHash = Sha256Hex(request.DeviceFingerprint.Trim()),
            PublicKeyThumbprint = request.PublicKeyThumbprint.Trim().ToUpperInvariant(),
            CreatedUtc = utcNow,
            ExpiresUtc = utcNow.Add(ChallengeLifetime),
            IsConsumed = false
        };

        db.DevicePopChallenges.Add(challenge);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new DevicePopChallengeResponse(challenge.Id, challenge.Nonce, challenge.ExpiresUtc);
    }

    public async Task<DevicePopAuthenticateResponse> EnrollOrAuthenticateDeviceAsync(
        DevicePopAuthenticateRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ChallengeId == Guid.Empty ||
            string.IsNullOrWhiteSpace(request.DeviceName) ||
            string.IsNullOrWhiteSpace(request.DeviceFingerprint) ||
            string.IsNullOrWhiteSpace(request.PublicKeySpkiBase64) ||
            string.IsNullOrWhiteSpace(request.SignatureBase64))
        {
            return Fail("INVALID_REQUEST", "Complete cryptographic device proof parameters are required.");
        }

        byte[] spkiBytes;
        byte[] sigBytes;
        try
        {
            spkiBytes = Convert.FromBase64String(request.PublicKeySpkiBase64.Trim());
            sigBytes = Convert.FromBase64String(request.SignatureBase64.Trim());
        }
        catch (FormatException)
        {
            return Fail("INVALID_KEY_OR_SIGNATURE", "Device public key or signature encoding is invalid.");
        }

        var computedThumbprint = Convert.ToHexString(SHA256.HashData(spkiBytes));
        var fingerprintHash = Sha256Hex(request.DeviceFingerprint.Trim());
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        var challenge = await db.DevicePopChallenges
            .FirstOrDefaultAsync(c => c.Id == request.ChallengeId, cancellationToken)
            .ConfigureAwait(false);

        if (challenge is null)
        {
            return Fail("CHALLENGE_NOT_FOUND", "Device authentication challenge was not found.");
        }

        if (challenge.IsConsumed)
        {
            return Fail("CHALLENGE_REPLAYED", "Device authentication challenge has already been used.");
        }

        if (challenge.ExpiresUtc <= utcNow)
        {
            challenge.IsConsumed = true;
            challenge.ConsumedUtc = utcNow;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return Fail("CHALLENGE_EXPIRED", "Device authentication challenge expired. Please try again.");
        }

        if (!string.Equals(challenge.DeviceFingerprintHash, fingerprintHash, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(challenge.PublicKeyThumbprint, computedThumbprint, StringComparison.OrdinalIgnoreCase))
        {
            return Fail("CHALLENGE_MISMATCH", "Device proof does not match the issued challenge.");
        }

        // Consume immediately before signature check to prevent oracle/replay abuse
        challenge.IsConsumed = true;
        challenge.ConsumedUtc = utcNow;

        bool signatureValid;
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(spkiBytes, out _);
            if (ecdsa.KeySize != 256)
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return Fail("UNSUPPORTED_KEY_ALGORITHM", "Only NIST P-256 (ECDSA) device keys are supported.");
            }

            var canonicalPayload = BuildCanonicalPayload(challenge.Id, challenge.Nonce, fingerprintHash, computedThumbprint);
            signatureValid = ecdsa.VerifyData(
                Encoding.UTF8.GetBytes(canonicalPayload),
                sigBytes,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (CryptographicException)
        {
            signatureValid = false;
        }

        if (!signatureValid)
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return Fail("INVALID_SIGNATURE", "Cryptographic proof of device key possession failed.");
        }

        var lifetimeDays = Math.Clamp(gatewayOptions.Value.DeviceSessionLifetimeDays, 1, 90);
        var rawToken = $"skl_dev_{Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant()}";
        var tokenHash = Sha256Hex(rawToken);

        // Look up existing device registration strictly by cryptographic PublicKeyThumbprint (NEVER by phone number!)
        var existingDevice = await db.DesktopDeviceConnections
            .Include(d => d.CloudAccount)
            .ThenInclude(a => a!.Entitlement)
            .FirstOrDefaultAsync(d => d.PublicKeyThumbprint == computedThumbprint, cancellationToken)
            .ConfigureAwait(false);

        if (existingDevice is not null)
        {
            if (existingDevice.Status == DeviceConnectionStatus.Revoked)
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return Fail("DEVICE_REVOKED", "This desktop device connection was revoked. Use independent account sign-in or recovery to reconnect.");
            }

            if (existingDevice.CloudAccount is null || existingDevice.CloudAccount.Status != CloudAccountStatus.Active)
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return Fail("ACCOUNT_INACTIVE", "This Skilite Cloud account is not active.");
            }

            // Reconnect authorized device: rotate session token and preserve existing CloudAccount & subscription!
            existingDevice.DeviceName = request.DeviceName.Trim();
            existingDevice.DeviceFingerprintHash = fingerprintHash;
            existingDevice.AccessTokenHash = tokenHash;
            existingDevice.Status = DeviceConnectionStatus.Active;
            existingDevice.IssuedUtc = utcNow;
            existingDevice.ExpiresUtc = utcNow.AddDays(lifetimeDays);
            existingDevice.LastUsedUtc = utcNow;
            existingDevice.RevokedUtc = null;

            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            var account = existingDevice.CloudAccount;
            var entitlement = await new CloudEntitlementService(db, gatewayOptions, timeProvider)
                .GetEntitlementAsync(account.Id, cancellationToken)
                .ConfigureAwait(false);

            return new DevicePopAuthenticateResponse(
                true,
                IsNewCloudAccount: false,
                existingDevice.Id,
                rawToken,
                existingDevice.ExpiresUtc,
                MapProfile(account),
                entitlement);
        }

        // New device key enrollment -> create a brand-new server-generated cloud identity on Starter.
        // Local phone is stored strictly as UnverifiedProfilePhone (PhoneVerified = false).
        // Never searches or attaches existing accounts by phone number!
        var newAccount = new CloudAccount
        {
            Id = Guid.NewGuid(),
            IdentityIssuer = DevicePopIssuer,
            ExternalSubjectId = $"dev_{Guid.NewGuid():N}",
            NormalizedPhoneNumber = null, // Remains null until independent server-side phone verification occurs
            UnverifiedProfilePhone = string.IsNullOrWhiteSpace(request.UnverifiedProfilePhone)
                ? null
                : request.UnverifiedProfilePhone.Trim(),
            PhoneVerified = false,
            PhoneVerifiedUtc = null,
            DisplayName = string.IsNullOrWhiteSpace(request.DisplayName) ? null : request.DisplayName.Trim(),
            Email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim(),
            TermsAcceptedUtc = utcNow,
            PlanTier = CloudPlanTier.Starter,
            Status = CloudAccountStatus.Active,
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow,
            Entitlement = new CloudEntitlement
            {
                Id = Guid.NewGuid(),
                PlanTier = CloudPlanTier.Starter,
                ManagedAiEnabled = false,
                AllowedModelsCsv = string.Empty,
                DailyRequestLimit = 0,
                MaxTokensPerRequest = 4096,
                CloudStorageEligible = false,
                CreditsAvailable = null,
                UpdatedUtc = utcNow
            }
        };

        var newDevice = new DesktopDeviceConnection
        {
            Id = Guid.NewGuid(),
            CloudAccountId = newAccount.Id,
            DeviceName = request.DeviceName.Trim(),
            DeviceFingerprintHash = fingerprintHash,
            AccessTokenHash = tokenHash,
            PublicKeySpkiBase64 = request.PublicKeySpkiBase64.Trim(),
            PublicKeyThumbprint = computedThumbprint,
            IssuedUtc = utcNow,
            ExpiresUtc = utcNow.AddDays(lifetimeDays),
            LastUsedUtc = utcNow,
            Status = DeviceConnectionStatus.Active
        };

        db.CloudAccounts.Add(newAccount);
        db.DesktopDeviceConnections.Add(newDevice);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var newEntitlement = await new CloudEntitlementService(db, gatewayOptions, timeProvider)
            .GetEntitlementAsync(newAccount.Id, cancellationToken)
            .ConfigureAwait(false);

        return new DevicePopAuthenticateResponse(
            true,
            IsNewCloudAccount: true,
            newDevice.Id,
            rawToken,
            newDevice.ExpiresUtc,
            MapProfile(newAccount),
            newEntitlement);
    }

    public static string BuildCanonicalPayload(Guid challengeId, string nonce, string deviceFingerprintHash, string publicKeyThumbprint) =>
        $"{challengeId:D}|{nonce}|{deviceFingerprintHash}|{publicKeyThumbprint}";

    private static string Sha256Hex(string input) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();

    private static CloudAccountProfileDto MapProfile(CloudAccount a) =>
        new(a.Id, a.Email, a.DisplayName, a.PlanTier, a.Status, a.CreatedUtc, a.NormalizedPhoneNumber, a.PhoneVerified);

    private static DevicePopAuthenticateResponse Fail(string code, string message) =>
        new(false, false, null, null, null, null, null, code, message);
}
