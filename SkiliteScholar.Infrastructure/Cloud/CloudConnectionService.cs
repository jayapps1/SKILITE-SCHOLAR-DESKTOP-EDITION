using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Cloud;

namespace SkiliteScholar.Infrastructure.Cloud;

/// <summary>
/// Manages local-to-cloud account linking, Windows DPAPI protected session storage per researcher,
/// fresh local TOTP verification before linking, disconnect/revocation, and offline resilience.
/// Never transmits local TOTP secrets, recovery codes, or personal OpenAI API keys to the cloud.
/// </summary>
public sealed class CloudConnectionService(
    ICurrentUserContext currentUser,
    ISecureCredentialStore credentialStore,
    IAuthenticationService authenticationService,
    ICloudAiGatewayClient gatewayClient,
    IOidcPkceAuthenticator oidcAuthenticator,
    TimeProvider timeProvider,
    ILogger<CloudConnectionService> logger)
    : ICloudConnectionService, ICloudAccountService, ICloudEntitlementService, ICloudUsageService
{
    private const string DeviceTokenKey = "ai-provider-skilite-cloud";
    private const string LinkMetadataKey = "cloud-link-metadata";
    private const string DevicePopPrivateKeyKey = "cloud-device-pop-ecdsa-p256";

    private sealed record StoredCloudLinkMeta(
        Guid CloudAccountId,
        Guid ConnectionId,
        string? Email,
        string? DisplayName,
        string LastKnownPlanTier,
        bool LastKnownManagedAiEnabled,
        DateTime ExpiresUtc,
        DateTime LinkedUtc);

    public async Task<CloudConnectionStatusDto> GetStatusAsync(bool refreshFromServer = false, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            return DisconnectedStatus("Sign in to your local researcher profile to manage Skilite Cloud.", now);
        }

        var researcherId = currentUser.ResearcherId.Value;
        var token = await TryGetProtectedSessionTokenAsync(researcherId, cancellationToken).ConfigureAwait(false);
        var meta = await ReadMetadataAsync(researcherId, cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(token) || meta is null)
        {
            return DisconnectedStatus("Not connected to Skilite Cloud. Offline research and Personal API remain fully available.", now);
        }

        if (meta.ExpiresUtc <= now)
        {
            return new CloudConnectionStatusDto(
                CloudConnectionState.SessionExpired, true, meta.CloudAccountId, meta.ConnectionId,
                meta.Email, meta.DisplayName, meta.LastKnownPlanTier, false, meta.ExpiresUtc,
                gatewayClient.GatewayBaseUrl, "Skilite Cloud session has expired. Reconnect your account.", now);
        }

        if (!refreshFromServer)
        {
            return new CloudConnectionStatusDto(
                CloudConnectionState.Connected, true, meta.CloudAccountId, meta.ConnectionId,
                meta.Email, meta.DisplayName, meta.LastKnownPlanTier, meta.LastKnownManagedAiEnabled,
                meta.ExpiresUtc, gatewayClient.GatewayBaseUrl,
                $"Linked to {meta.Email ?? meta.DisplayName ?? "Skilite Cloud"} ({meta.LastKnownPlanTier} plan).", now);
        }

        try
        {
            var profile = await gatewayClient.GetAccountProfileAsync(token, cancellationToken).ConfigureAwait(false);
            var ent = await gatewayClient.GetEntitlementAsync(token, cancellationToken).ConfigureAwait(false);

            if (profile is null || ent is null)
            {
                return new CloudConnectionStatusDto(
                    CloudConnectionState.Error, true, meta.CloudAccountId, meta.ConnectionId,
                    meta.Email, meta.DisplayName, meta.LastKnownPlanTier, false, meta.ExpiresUtc,
                    gatewayClient.GatewayBaseUrl, "Could not retrieve cloud account status from server.", now);
            }

            var updated = meta with
            {
                Email = profile.Email,
                DisplayName = profile.DisplayName,
                LastKnownPlanTier = ent.PlanTier,
                LastKnownManagedAiEnabled = ent.ManagedAiEnabled
            };
            await SaveMetadataAsync(researcherId, updated, cancellationToken).ConfigureAwait(false);

            return new CloudConnectionStatusDto(
                CloudConnectionState.Connected, true, profile.CloudAccountId, meta.ConnectionId,
                profile.Email, profile.DisplayName, ent.PlanTier, ent.ManagedAiEnabled,
                meta.ExpiresUtc, gatewayClient.GatewayBaseUrl, ent.EntitlementNotice, now);
        }
        catch (UnauthorizedAccessException)
        {
            return new CloudConnectionStatusDto(
                CloudConnectionState.SessionExpired, true, meta.CloudAccountId, meta.ConnectionId,
                meta.Email, meta.DisplayName, meta.LastKnownPlanTier, false, meta.ExpiresUtc,
                gatewayClient.GatewayBaseUrl, "Cloud session was revoked or expired on the server. Reconnect your account.", now);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new CloudConnectionStatusDto(
                CloudConnectionState.Offline, true, meta.CloudAccountId, meta.ConnectionId,
                meta.Email, meta.DisplayName, meta.LastKnownPlanTier, false, meta.ExpiresUtc,
                gatewayClient.GatewayBaseUrl, "Skilite Cloud backend is offline. Local offline research and Personal API continue working normally.", now);
        }
    }

    public Task<CloudLinkOutcome> ConnectWithBrowserAsync(string freshTotpCode, CancellationToken cancellationToken = default) =>
        ConnectWithBrowserAsync(freshTotpCode, null, cancellationToken);

    public async Task<CloudLinkOutcome> ConnectWithBrowserAsync(
        string freshTotpCode,
        OidcSignInPrefill? prefill,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var (okLocal, localErr) = await VerifyFreshLocalTotpAsync(freshTotpCode, cancellationToken).ConfigureAwait(false);
        if (!okLocal)
        {
            return new CloudLinkOutcome(false, await GetStatusAsync(false, cancellationToken).ConfigureAwait(false), localErr);
        }

        var oidc = await oidcAuthenticator.SignInWithSystemBrowserAsync(prefill, cancellationToken).ConfigureAwait(false);
        if (!oidc.Succeeded || string.IsNullOrWhiteSpace(oidc.AccessToken))
        {
            return new CloudLinkOutcome(false, await GetStatusAsync(false, cancellationToken).ConfigureAwait(false),
                oidc.ErrorMessage ?? "Online sign-in did not complete.");
        }

        return await CompleteLinkWithVerifiedOidcTokenInternalAsync(oidc.AccessToken, now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Streamlined authorized-device cloud connection using the researcher's existing local Google Authenticator TOTP
    /// for local desktop confirmation, followed by standards-based ECDSA P-256 Proof-of-Possession with Skilite Cloud.
    /// Never uploads the local TOTP secret or claims remote phone verification.
    /// </summary>
    public async Task<CloudLinkOutcome> ConnectOrResumeWithLocalTotpAsync(
        string freshTotpCode,
        DevicePopProfileHints? profileHints = null,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var (okLocal, localErr) = await VerifyFreshLocalTotpAsync(freshTotpCode, cancellationToken).ConfigureAwait(false);
        if (!okLocal)
        {
            return new CloudLinkOutcome(false, await GetStatusAsync(false, cancellationToken).ConfigureAwait(false), localErr);
        }

        var researcherId = EnsureAuthenticatedResearcher();

        // If this authorized device already holds a valid, server-active session, resume immediately!
        var existingStatus = await GetStatusAsync(refreshFromServer: true, cancellationToken).ConfigureAwait(false);
        if (existingStatus.State == CloudConnectionState.Connected && existingStatus.IsLinked)
        {
            return new CloudLinkOutcome(true, existingStatus, null);
        }

        // Load or create a per-researcher ECDSA P-256 device keypair protected by Windows DPAPI.
        using var ecdsa = await LoadOrCreateDeviceKeyPairAsync(researcherId, cancellationToken).ConfigureAwait(false);
        var spkiBytes = ecdsa.ExportSubjectPublicKeyInfo();
        var spkiBase64 = Convert.ToBase64String(spkiBytes);
        var thumbprint = Convert.ToHexString(SHA256.HashData(spkiBytes));

        var deviceName = $"{Environment.MachineName} (Skilite Scholar Desktop)";
        var fingerprint = $"{Environment.MachineName}:{researcherId:N}";
        var fingerprintHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint))).ToLowerInvariant();

        var challenge = await gatewayClient.RequestDevicePopChallengeAsync(fingerprint, thumbprint, cancellationToken).ConfigureAwait(false);
        if (challenge is null || challenge.ChallengeId == Guid.Empty || string.IsNullOrWhiteSpace(challenge.Nonce))
        {
            return new CloudLinkOutcome(
                false,
                await GetStatusAsync(false, cancellationToken).ConfigureAwait(false),
                "Unable to reach Skilite Cloud right now. Ensure Skilite Cloud is running and try again; your Starter plan remains active offline.");
        }

        var canonicalPayload = $"{challenge.ChallengeId:D}|{challenge.Nonce}|{fingerprintHash}|{thumbprint}";
        var signatureBytes = ecdsa.SignData(
            Encoding.UTF8.GetBytes(canonicalPayload),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var signatureBase64 = Convert.ToBase64String(signatureBytes);

        var authResult = await gatewayClient.AuthenticateDeviceWithProofOfPossessionAsync(
            challenge.ChallengeId,
            deviceName,
            fingerprint,
            spkiBase64,
            signatureBase64,
            profileHints,
            cancellationToken).ConfigureAwait(false);

        if (!authResult.Succeeded || authResult.Account is null || authResult.Entitlement is null)
        {
            return new CloudLinkOutcome(
                false,
                await GetStatusAsync(false, cancellationToken).ConfigureAwait(false),
                authResult.Error ?? "Could not establish an authenticated cloud device connection.");
        }

        await credentialStore.SaveSecretAsync(researcherId, DeviceTokenKey, Encoding.UTF8.GetBytes(authResult.DeviceSessionToken), cancellationToken).ConfigureAwait(false);
        await SaveMetadataAsync(researcherId, new StoredCloudLinkMeta(
            authResult.Account.CloudAccountId,
            authResult.ConnectionId,
            authResult.Account.Email,
            authResult.Account.DisplayName,
            authResult.Entitlement.PlanTier,
            authResult.Entitlement.ManagedAiEnabled,
            authResult.ExpiresUtc,
            now), cancellationToken).ConfigureAwait(false);

        logger.LogInformation(
            "Researcher {ResearcherId} established cryptographic device session {ConnectionId} for cloud account {CloudAccountId} (IsNew={IsNew}).",
            researcherId, authResult.ConnectionId, authResult.Account.CloudAccountId, authResult.IsNewAccount);

        var connectedStatus = new CloudConnectionStatusDto(
            CloudConnectionState.Connected, true, authResult.Account.CloudAccountId, authResult.ConnectionId,
            authResult.Account.Email, authResult.Account.DisplayName, authResult.Entitlement.PlanTier,
            authResult.Entitlement.ManagedAiEnabled, authResult.ExpiresUtc, gatewayClient.GatewayBaseUrl,
            authResult.Entitlement.EntitlementNotice, now);

        return new CloudLinkOutcome(true, connectedStatus, null);
    }

    private async Task<ECDsa> LoadOrCreateDeviceKeyPairAsync(Guid researcherId, CancellationToken ct)
    {
        var existingBytes = await credentialStore.TryReadSecretAsync(researcherId, DevicePopPrivateKeyKey, ct).ConfigureAwait(false);
        if (existingBytes is { Length: > 0 })
        {
            try
            {
                var loaded = ECDsa.Create();
                loaded.ImportPkcs8PrivateKey(existingBytes, out _);
                return loaded;
            }
            catch (CryptographicException)
            {
                // Key material corrupted; fall through to regenerate safely.
            }
        }

        var created = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var pkcs8 = created.ExportPkcs8PrivateKey();
        await credentialStore.SaveSecretAsync(researcherId, DevicePopPrivateKeyKey, pkcs8, ct).ConfigureAwait(false);
        return created;
    }

    public async Task<CloudLinkOutcome> LinkWithVerifiedOidcTokenAsync(
        string freshTotpCode,
        string oidcAccessToken,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var (okLocal, localErr) = await VerifyFreshLocalTotpAsync(freshTotpCode, cancellationToken).ConfigureAwait(false);
        if (!okLocal)
        {
            return new CloudLinkOutcome(false, await GetStatusAsync(false, cancellationToken).ConfigureAwait(false), localErr);
        }

        return await CompleteLinkWithVerifiedOidcTokenInternalAsync(oidcAccessToken, now, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CloudConnectionStatusDto> DisconnectAsync(CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        var token = await TryGetProtectedSessionTokenAsync(researcherId, cancellationToken).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(token))
        {
            await gatewayClient.DisconnectCurrentDeviceAsync(token, cancellationToken).ConfigureAwait(false);
        }

        await ClearLocalConnectionForResearcherAsync(researcherId, cancellationToken).ConfigureAwait(false);
        logger.LogInformation("Researcher {ResearcherId} disconnected Skilite Cloud device session.", researcherId);
        return DisconnectedStatus("Disconnected from Skilite Cloud. Local research data remains safely on this device.", timeProvider.GetUtcNow().UtcDateTime);
    }

    public async Task<CloudConnectionTestOutcome> TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        var token = await TryGetProtectedSessionTokenAsync(researcherId, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token))
        {
            return new CloudConnectionTestOutcome(false, "Not Connected", "Connect a Skilite Cloud account first.", "Starter", false, 0, timeProvider.GetUtcNow().UtcDateTime);
        }

        return await gatewayClient.TestConnectionAsync(token, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string?> TryGetProtectedSessionTokenAsync(Guid researcherId, CancellationToken cancellationToken = default)
    {
        var bytes = await credentialStore.TryReadSecretAsync(researcherId, DeviceTokenKey, cancellationToken).ConfigureAwait(false);
        return bytes is null || bytes.Length == 0 ? null : Encoding.UTF8.GetString(bytes);
    }

    public async Task ClearLocalConnectionForResearcherAsync(Guid researcherId, CancellationToken cancellationToken = default)
    {
        await credentialStore.DeleteSecretAsync(researcherId, DeviceTokenKey, cancellationToken).ConfigureAwait(false);
        await credentialStore.DeleteSecretAsync(researcherId, LinkMetadataKey, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CloudAccountInfoDto?> GetLinkedAccountAsync(CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        var token = await TryGetProtectedSessionTokenAsync(researcherId, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token)) return null;
        return await gatewayClient.GetAccountProfileAsync(token, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<CloudDeviceInfoDto>> ListLinkedDevicesAsync(CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        var token = await TryGetProtectedSessionTokenAsync(researcherId, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token)) return [];
        return await gatewayClient.ListDevicesAsync(token, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> RevokeDeviceAsync(Guid connectionId, CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        var token = await TryGetProtectedSessionTokenAsync(researcherId, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token)) return false;

        var meta = await ReadMetadataAsync(researcherId, cancellationToken).ConfigureAwait(false);
        var ok = await gatewayClient.RevokeDeviceAsync(token, connectionId, cancellationToken).ConfigureAwait(false);
        if (ok && meta?.ConnectionId == connectionId)
        {
            await ClearLocalConnectionForResearcherAsync(researcherId, cancellationToken).ConfigureAwait(false);
        }
        return ok;
    }

    public Task<IReadOnlyList<CloudPlanInfoDto>> GetPlanCatalogAsync(CancellationToken cancellationToken = default) =>
        gatewayClient.GetPlanCatalogAsync(cancellationToken);

    public async Task<CloudEntitlementInfoDto?> GetCurrentEntitlementAsync(CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        var token = await TryGetProtectedSessionTokenAsync(researcherId, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token)) return null;
        return await gatewayClient.GetEntitlementAsync(token, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CloudUsageOverviewDto?> GetCurrentUsageSummaryAsync(CancellationToken cancellationToken = default)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        var token = await TryGetProtectedSessionTokenAsync(researcherId, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token)) return null;
        return await gatewayClient.GetUsageSummaryAsync(token, cancellationToken).ConfigureAwait(false);
    }

    private async Task<CloudLinkOutcome> CompleteLinkWithVerifiedOidcTokenInternalAsync(
        string oidcAccessToken, DateTime now, CancellationToken cancellationToken)
    {
        var researcherId = EnsureAuthenticatedResearcher();
        var deviceName = $"{Environment.MachineName} (Skilite Scholar Desktop)";
        var fingerprint = $"{Environment.MachineName}:{researcherId:N}";

        var linked = await gatewayClient.LinkDeviceAsync(oidcAccessToken, deviceName, fingerprint, cancellationToken).ConfigureAwait(false);
        if (!linked.Succeeded || linked.Account is null || linked.Entitlement is null)
        {
            return new CloudLinkOutcome(false, await GetStatusAsync(false, cancellationToken).ConfigureAwait(false),
                linked.Error ?? "Could not link desktop device to Skilite Cloud.");
        }

        // Store session token & non-secret link metadata encrypted per researcher via Windows DPAPI.
        await credentialStore.SaveSecretAsync(researcherId, DeviceTokenKey, Encoding.UTF8.GetBytes(linked.DeviceSessionToken), cancellationToken).ConfigureAwait(false);
        await SaveMetadataAsync(researcherId, new StoredCloudLinkMeta(
            linked.Account.CloudAccountId,
            linked.ConnectionId,
            linked.Account.Email,
            linked.Account.DisplayName,
            linked.Entitlement.PlanTier,
            linked.Entitlement.ManagedAiEnabled,
            linked.ExpiresUtc,
            now), cancellationToken).ConfigureAwait(false);

        logger.LogInformation("Researcher {ResearcherId} linked desktop connection {ConnectionId} to cloud account {CloudAccountId}.",
            researcherId, linked.ConnectionId, linked.Account.CloudAccountId);

        var status = new CloudConnectionStatusDto(
            CloudConnectionState.Connected, true, linked.Account.CloudAccountId, linked.ConnectionId,
            linked.Account.Email, linked.Account.DisplayName, linked.Entitlement.PlanTier,
            linked.Entitlement.ManagedAiEnabled, linked.ExpiresUtc, gatewayClient.GatewayBaseUrl,
            linked.Entitlement.EntitlementNotice, now);

        return new CloudLinkOutcome(true, status, null);
    }

    private async Task<(bool Ok, string? Error)> VerifyFreshLocalTotpAsync(string freshTotpCode, CancellationToken cancellationToken)
    {
        EnsureAuthenticatedResearcher();
        if (string.IsNullOrWhiteSpace(freshTotpCode))
        {
            return (false, "Enter your current 6-digit authenticator code to authorize linking Skilite Cloud.");
        }

        var verification = await authenticationService.VerifyCurrentUserTotpAsync(freshTotpCode.Trim(), cancellationToken).ConfigureAwait(false);
        return verification.Succeeded
            ? (true, null)
            : (false, verification.ErrorMessage ?? "Invalid authenticator code. Fresh local verification is required before linking Skilite Cloud.");
    }

    private async Task<StoredCloudLinkMeta?> ReadMetadataAsync(Guid researcherId, CancellationToken ct)
    {
        var bytes = await credentialStore.TryReadSecretAsync(researcherId, LinkMetadataKey, ct).ConfigureAwait(false);
        if (bytes is null || bytes.Length == 0) return null;
        try { return JsonSerializer.Deserialize<StoredCloudLinkMeta>(bytes); }
        catch { return null; }
    }

    private Task SaveMetadataAsync(Guid researcherId, StoredCloudLinkMeta meta, CancellationToken ct) =>
        credentialStore.SaveSecretAsync(researcherId, LinkMetadataKey, JsonSerializer.SerializeToUtf8Bytes(meta), ct);

    private Guid EnsureAuthenticatedResearcher()
    {
        if (currentUser.IsGuest)
        {
            throw new UnauthorizedAccessException(FeatureAccessPolicy.GuestAiRestrictionMessage);
        }

        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        }
        return currentUser.ResearcherId.Value;
    }

    private CloudConnectionStatusDto DisconnectedStatus(string message, DateTime now) =>
        new(CloudConnectionState.Disconnected, false, null, null, null, null, "Starter", false, null, gatewayClient.GatewayBaseUrl, message, now);
}
