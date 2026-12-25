using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Questionnaires;

namespace SkiliteScholar.Infrastructure.Questionnaires;

/// <summary>
/// Manages explicit, revocable, Windows DPAPI-encrypted linking between the currently authenticated
/// local desktop researcher and an authorised Skilite Java Platform account.
///
/// Security boundaries:
/// - Never links accounts solely by matching local phone numbers or emails; requires real Java server
///   credential (and optional TOTP) authentication.
/// - Tokens are stored encrypted per local researcher profile via <see cref="ISecureCredentialStore"/>,
///   isolated strictly across local researchers and completely separate from local TOTP login.
/// - Production endpoints must use HTTPS; HTTP is permitted only for explicitly configured loopback hosts.
/// </summary>
public sealed class JavaPlatformLinkService(
    JavaIntegrationBackendOptions options,
    ICurrentUserContext currentUser,
    ISecureCredentialStore credentialStore,
    HttpClient httpClient,
    TimeProvider timeProvider,
    ILogger<JavaPlatformLinkService> logger) : IJavaPlatformLinkService
{
    private const string LinkCredentialKey = "java-platform-link-v1";
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private sealed record StoredJavaLinkRecord(
        string AccessToken,
        string? RefreshToken,
        DateTime ExpiresUtc,
        string? LinkedEmail);

    public async Task<JavaPlatformLinkStatusDto> GetLinkStatusAsync(CancellationToken cancellationToken = default)
    {
        if (!options.TryGetValidatedBaseUri(out var baseUri, out var uriErr))
        {
            return new JavaPlatformLinkStatusDto(false, false, false, null, null, uriErr);
        }

        var (reachable, googleConfigured) = await ProbeBackendAvailabilityAsync(baseUri!, cancellationToken).ConfigureAwait(false);
        if (!reachable)
        {
            return new JavaPlatformLinkStatusDto(
                IsBackendReachable: false,
                IsGoogleConfiguredOnBackend: false,
                IsLinked: false,
                LinkedEmail: null,
                AccessTokenExpiresUtc: null,
                StatusMessage: "The Skilite Google integration backend is currently unavailable. Previously imported datasets and Excel/CSV imports remain available offline.");
        }

        if (!TryGetLocalResearcherId(out var researcherId))
        {
            return new JavaPlatformLinkStatusDto(true, googleConfigured, false, null, null,
                "Sign in to your local Skilite Scholar Desktop profile first.");
        }

        var stored = await ReadStoredAsync(researcherId, cancellationToken).ConfigureAwait(false);
        if (stored is null)
        {
            return new JavaPlatformLinkStatusDto(true, googleConfigured, false, null, null,
                googleConfigured
                    ? "Link your Skilite Platform account to connect Google Forms & Sheets."
                    : GoogleOAuthOptions.IntegrationUnavailableMessage);
        }

        return new JavaPlatformLinkStatusDto(
            IsBackendReachable: true,
            IsGoogleConfiguredOnBackend: googleConfigured,
            IsLinked: true,
            LinkedEmail: stored.LinkedEmail,
            AccessTokenExpiresUtc: stored.ExpiresUtc,
            StatusMessage: $"Linked to Skilite Platform account {stored.LinkedEmail ?? "(verified)"}.");
    }

    public async Task<JavaPlatformLinkResult> LinkWithCredentialsAsync(
        string email,
        string password,
        string? totpCode = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            return new JavaPlatformLinkResult(false, null, false, "Enter your Skilite Platform email and password to link your account.");
        }

        if (!options.TryGetValidatedBaseUri(out var baseUri, out var uriErr))
        {
            return new JavaPlatformLinkResult(false, null, false, uriErr);
        }

        var researcherId = RequireLocalResearcherId();

        try
        {
            var payload = string.IsNullOrWhiteSpace(totpCode)
                ? (object)new { email = email.Trim(), authenticationMethod = "PASSWORD", password }
                : new { email = email.Trim(), authenticationMethod = "PASSWORD_AND_TOTP", password, totpCode = totpCode.Trim() };

            using var content = new StringContent(JsonSerializer.Serialize(payload, JsonOpts), Encoding.UTF8, "application/json");
            using var resp = await httpClient.PostAsync($"{baseUri}/api/v1/auth/login", content, cancellationToken).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
            {
                if (body.Contains("TOTP", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(totpCode))
                {
                    return new JavaPlatformLinkResult(false, null, RequiresTotpCode: true,
                        "Enter the 6-digit authenticator code for your Skilite Platform account.");
                }

                return new JavaPlatformLinkResult(false, null, false,
                    resp.StatusCode == HttpStatusCode.Unauthorized
                        ? "Invalid Skilite Platform email, password, or authenticator code."
                        : $"Could not link Skilite Platform account (HTTP {(int)resp.StatusCode}).");
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var accessToken = root.TryGetProperty("accessToken", out var at) ? at.GetString() : null;
            if (string.IsNullOrWhiteSpace(accessToken))
            {
                return new JavaPlatformLinkResult(false, null, false, "Skilite Platform did not return a valid session token.");
            }

            var refreshToken = root.TryGetProperty("refreshToken", out var rt) ? rt.GetString() : null;
            var expiresIn = root.TryGetProperty("expiresIn", out var exp) && exp.TryGetInt64(out var secs) ? secs : 900;
            var resolvedEmail = root.TryGetProperty("user", out var u) && u.TryGetProperty("email", out var em)
                ? em.GetString() ?? email.Trim()
                : email.Trim();

            var record = new StoredJavaLinkRecord(
                accessToken,
                refreshToken,
                timeProvider.GetUtcNow().UtcDateTime.AddSeconds(Math.Max(60, expiresIn)),
                resolvedEmail);

            await SaveStoredAsync(researcherId, record, cancellationToken).ConfigureAwait(false);
            logger.LogInformation("Linked local researcher {ResearcherId} to Skilite Java Platform account", researcherId);
            return new JavaPlatformLinkResult(true, resolvedEmail, false, null);
        }
        catch (OperationCanceledException)
        {
            return new JavaPlatformLinkResult(false, null, false, "Account linking was cancelled.");
        }
        catch (HttpRequestException)
        {
            return new JavaPlatformLinkResult(false, null, false,
                "Could not reach the Skilite Platform backend. Check that it is running or continue using offline Excel/CSV imports.");
        }
    }

    public async Task<string> GetValidPlatformAccessTokenAsync(CancellationToken cancellationToken = default)
    {
        if (!options.TryGetValidatedBaseUri(out var baseUri, out var uriErr))
        {
            throw new InvalidOperationException(uriErr ?? "Java backend endpoint is invalid.");
        }

        var researcherId = RequireLocalResearcherId();
        var stored = await ReadStoredAsync(researcherId, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Account linking required. Link your Skilite Platform account first.");

        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (stored.ExpiresUtc > now.AddSeconds(45))
        {
            return stored.AccessToken;
        }

        if (string.IsNullOrWhiteSpace(stored.RefreshToken))
        {
            throw new UnauthorizedAccessException("Your Skilite Platform link has expired. Re-link your account to continue.");
        }

        using var content = new StringContent(
            JsonSerializer.Serialize(new { refreshToken = stored.RefreshToken }, JsonOpts),
            Encoding.UTF8, "application/json");
        using var resp = await httpClient.PostAsync($"{baseUri}/api/v1/auth/refresh", content, cancellationToken).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            await credentialStore.DeleteSecretAsync(researcherId, LinkCredentialKey, CancellationToken.None).ConfigureAwait(false);
            throw new UnauthorizedAccessException("Your Skilite Platform session expired or was revoked. Re-link your account to continue.");
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var newAccess = root.GetProperty("accessToken").GetString()!;
        var newRefresh = root.TryGetProperty("refreshToken", out var rt) && !string.IsNullOrWhiteSpace(rt.GetString())
            ? rt.GetString()
            : stored.RefreshToken;
        var expiresIn = root.TryGetProperty("expiresIn", out var exp) && exp.TryGetInt64(out var secs) ? secs : 900;

        var updated = stored with
        {
            AccessToken = newAccess,
            RefreshToken = newRefresh,
            ExpiresUtc = now.AddSeconds(Math.Max(60, expiresIn))
        };
        await SaveStoredAsync(researcherId, updated, cancellationToken).ConfigureAwait(false);
        return updated.AccessToken;
    }

    public async Task UnlinkAsync(CancellationToken cancellationToken = default)
    {
        var researcherId = RequireLocalResearcherId();
        var stored = await ReadStoredAsync(researcherId, cancellationToken).ConfigureAwait(false);

        if (stored is not null && !string.IsNullOrWhiteSpace(stored.RefreshToken) &&
            options.TryGetValidatedBaseUri(out var baseUri, out _))
        {
            try
            {
                using var content = new StringContent(
                    JsonSerializer.Serialize(new { refreshToken = stored.RefreshToken }, JsonOpts),
                    Encoding.UTF8, "application/json");
                await httpClient.PostAsync($"{baseUri}/api/v1/auth/logout", content, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "Best-effort Java platform logout did not reach server; clearing local DPAPI credentials.");
            }
        }

        await credentialStore.DeleteSecretAsync(researcherId, LinkCredentialKey, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<(bool Reachable, bool GoogleConfigured)> ProbeBackendAvailabilityAsync(Uri baseUri, CancellationToken ct)
    {
        try
        {
            using var resp = await httpClient.GetAsync($"{baseUri}/api/v1/integrations/google/desktop/availability", ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return (false, false);
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            var configured = doc.RootElement.TryGetProperty("configured", out var c) && c.ValueKind == JsonValueKind.True;
            return (true, configured);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (false, false);
        }
    }

    private async Task<StoredJavaLinkRecord?> ReadStoredAsync(Guid researcherId, CancellationToken ct)
    {
        var bytes = await credentialStore.TryReadSecretAsync(researcherId, LinkCredentialKey, ct).ConfigureAwait(false);
        if (bytes is null || bytes.Length == 0) return null;
        try { return JsonSerializer.Deserialize<StoredJavaLinkRecord>(bytes, JsonOpts); }
        catch { return null; }
    }

    private Task SaveStoredAsync(Guid researcherId, StoredJavaLinkRecord record, CancellationToken ct) =>
        credentialStore.SaveSecretAsync(researcherId, LinkCredentialKey, JsonSerializer.SerializeToUtf8Bytes(record, JsonOpts), ct);

    private bool TryGetLocalResearcherId(out Guid researcherId)
    {
        if (currentUser.IsAuthenticated && !currentUser.IsLocked && currentUser.ResearcherId.HasValue)
        {
            researcherId = currentUser.ResearcherId.Value;
            return true;
        }
        researcherId = Guid.Empty;
        return false;
    }

    private Guid RequireLocalResearcherId() =>
        TryGetLocalResearcherId(out var id)
            ? id
            : throw new UnauthorizedAccessException("An authenticated, unlocked local researcher profile is required.");
}

/// <summary>
/// Shared Java-backed implementation of <see cref="IGoogleOAuthService"/> (Phase 2B).
/// Delegates Google OAuth consent, token storage, refresh, revocation, and live verification to the
/// existing Java backend so the desktop app never embeds Google Client Secrets or holds Google tokens.
/// Falls back cleanly to direct desktop OAuth when <see cref="GoogleOAuthOptions.IsConfigured"/> is set locally.
/// </summary>
public sealed class JavaBackedGoogleOAuthService(
    JavaIntegrationBackendOptions backendOptions,
    IJavaPlatformLinkService platformLink,
    GoogleOAuthService directFallbackOAuth,
    GoogleOAuthOptions directOptions,
    HttpClient httpClient,
    TimeProvider timeProvider,
    ILogger<JavaBackedGoogleOAuthService> logger,
    Func<string, Task>? browserLauncher = null) : IGoogleOAuthService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private bool UseDirectDesktopOAuth => directOptions.IsConfigured;

    public async Task<GoogleConnectionStatusDto> GetConnectionStatusAsync(CancellationToken cancellationToken = default)
    {
        if (UseDirectDesktopOAuth)
        {
            return await directFallbackOAuth.GetConnectionStatusAsync(cancellationToken).ConfigureAwait(false);
        }

        if (!backendOptions.TryGetValidatedBaseUri(out var baseUri, out var uriErr))
        {
            return new GoogleConnectionStatusDto(false, false, null, [], null, false, uriErr, GoogleIntegrationState.IntegrationUnavailable);
        }

        var linkStatus = await platformLink.GetLinkStatusAsync(cancellationToken).ConfigureAwait(false);
        if (!linkStatus.IsBackendReachable)
        {
            return new GoogleConnectionStatusDto(
                IsClientConfigured: false,
                IsConnected: false,
                ConnectedEmail: null,
                GrantedScopes: [],
                AccessTokenExpiresUtc: null,
                HasRefreshToken: false,
                StatusMessage: linkStatus.StatusMessage,
                State: GoogleIntegrationState.BackendUnavailable);
        }

        if (!linkStatus.IsGoogleConfiguredOnBackend)
        {
            return new GoogleConnectionStatusDto(
                IsClientConfigured: false,
                IsConnected: false,
                ConnectedEmail: null,
                GrantedScopes: [],
                AccessTokenExpiresUtc: null,
                HasRefreshToken: false,
                StatusMessage: GoogleOAuthOptions.IntegrationUnavailableMessage,
                State: GoogleIntegrationState.IntegrationUnavailable);
        }

        if (!linkStatus.IsLinked)
        {
            return new GoogleConnectionStatusDto(
                IsClientConfigured: true,
                IsConnected: false,
                ConnectedEmail: null,
                GrantedScopes: [],
                AccessTokenExpiresUtc: null,
                HasRefreshToken: false,
                StatusMessage: "Link your Skilite Platform account to connect Google Forms & Sheets.",
                State: GoogleIntegrationState.AccountLinkingRequired);
        }

        try
        {
            var jwt = await platformLink.GetValidPlatformAccessTokenAsync(cancellationToken).ConfigureAwait(false);
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{baseUri}/api/v1/integrations/google");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
            using var resp = await httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);

            if (resp.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new GoogleConnectionStatusDto(true, false, null, [], null, false,
                    "Your Skilite Platform link expired. Re-link your account to continue.",
                    GoogleIntegrationState.AccountLinkingRequired);
            }

            if (!resp.IsSuccessStatusCode)
            {
                return new GoogleConnectionStatusDto(true, false, null, [], null, false,
                    $"Could not check Google status (HTTP {(int)resp.StatusCode}).",
                    GoogleIntegrationState.ConnectionFailed);
            }

            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var configured = root.TryGetProperty("configured", out var cfg) && cfg.ValueKind == JsonValueKind.True;
            if (!configured)
            {
                return new GoogleConnectionStatusDto(false, false, null, [], null, false,
                    GoogleOAuthOptions.IntegrationUnavailableMessage, GoogleIntegrationState.IntegrationUnavailable);
            }

            if (!root.TryGetProperty("connection", out var conn) || conn.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                return new GoogleConnectionStatusDto(true, false, null, [], null, false,
                    "Not connected. Click Connect Google Account to authorise read-only Forms & Sheets access.",
                    GoogleIntegrationState.NotConnected);
            }

            var statusStr = conn.TryGetProperty("status", out var st) ? st.GetString() : null;
            var email = conn.TryGetProperty("account_email", out var em) ? em.GetString()
                : conn.TryGetProperty("accountEmail", out var em2) ? em2.GetString() : null;

            return statusStr?.ToUpperInvariant() switch
            {
                "CONNECTED" => new GoogleConnectionStatusDto(
                    true, true, email,
                    [GoogleOAuthScopes.FormsBodyReadOnly, GoogleOAuthScopes.FormsResponsesReadOnly, GoogleOAuthScopes.SpreadsheetsReadOnly],
                    null, true,
                    $"Connected as {email ?? "Google account"} via Skilite Platform.",
                    GoogleIntegrationState.Connected),
                "RECONNECT_REQUIRED" => new GoogleConnectionStatusDto(
                    true, false, email, [], null, false,
                    "Google access expired or was revoked. Click Reconnect to authorise again.",
                    GoogleIntegrationState.AccessRevoked),
                _ => new GoogleConnectionStatusDto(
                    true, false, null, [], null, false,
                    "Not connected. Click Connect Google Account to authorise read-only Forms & Sheets access.",
                    GoogleIntegrationState.NotConnected)
            };
        }
        catch (UnauthorizedAccessException ex)
        {
            return new GoogleConnectionStatusDto(true, false, null, [], null, false, ex.Message, GoogleIntegrationState.AccountLinkingRequired);
        }
        catch (HttpRequestException)
        {
            return new GoogleConnectionStatusDto(false, false, null, [], null, false,
                "The Skilite Google integration backend is currently unavailable.", GoogleIntegrationState.BackendUnavailable);
        }
    }

    public async Task<GoogleSignInResult> SignInAsync(
        GoogleScopeSelection requestedScopes,
        CancellationToken cancellationToken = default)
    {
        if (UseDirectDesktopOAuth)
        {
            return await directFallbackOAuth.SignInAsync(requestedScopes, cancellationToken).ConfigureAwait(false);
        }

        if (!backendOptions.TryGetValidatedBaseUri(out var baseUri, out var uriErr))
        {
            return new GoogleSignInResult(false, null, [], uriErr);
        }

        try
        {
            var jwt = await platformLink.GetValidPlatformAccessTokenAsync(cancellationToken).ConfigureAwait(false);

            using var ticketReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUri}/api/v1/integrations/google/desktop/authorize/ticket");
            ticketReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
            using var ticketResp = await httpClient.SendAsync(ticketReq, cancellationToken).ConfigureAwait(false);
            var ticketBody = await ticketResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (!ticketResp.IsSuccessStatusCode)
            {
                return new GoogleSignInResult(false, null, [],
                    ticketResp.StatusCode == HttpStatusCode.ServiceUnavailable
                        ? GoogleOAuthOptions.IntegrationUnavailableMessage
                        : $"Could not initiate Google authorisation (HTTP {(int)ticketResp.StatusCode}).");
            }

            using var ticketDoc = JsonDocument.Parse(ticketBody);
            var launchUrl = ticketDoc.RootElement.GetProperty("launchUrl").GetString()
                ?? throw new InvalidOperationException("Java backend did not return a desktop launch URL.");

            var launcher = browserLauncher ?? (url => { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); return Task.CompletedTask; });
            await launcher(launchUrl).ConfigureAwait(false);

            // Poll Java Google connection status until CONNECTED or timeout/cancellation.
            var deadline = timeProvider.GetUtcNow().UtcDateTime.Add(backendOptions.OAuthPollTimeout);
            while (timeProvider.GetUtcNow().UtcDateTime < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Delay(backendOptions.OAuthPollInterval, cancellationToken).ConfigureAwait(false);

                var status = await GetConnectionStatusAsync(cancellationToken).ConfigureAwait(false);
                if (status.State == GoogleIntegrationState.Connected)
                {
                    return new GoogleSignInResult(true, status.ConnectedEmail, status.GrantedScopes, null);
                }
            }

            return new GoogleSignInResult(false, null, [],
                "Google authorisation timed out before completion. If you approved access in your browser, click Test Connection.");
        }
        catch (OperationCanceledException)
        {
            return new GoogleSignInResult(false, null, [], "Google sign-in was cancelled.");
        }
        catch (UnauthorizedAccessException ex)
        {
            return new GoogleSignInResult(false, null, [], ex.Message);
        }
        catch (HttpRequestException)
        {
            return new GoogleSignInResult(false, null, [],
                "Could not reach the Skilite Platform backend. Previously imported datasets remain accessible offline.");
        }
    }

    public async Task<string> GetValidAccessTokenAsync(
        GoogleScopeSelection requiredScopes,
        CancellationToken cancellationToken = default)
    {
        if (UseDirectDesktopOAuth)
        {
            return await directFallbackOAuth.GetValidAccessTokenAsync(requiredScopes, cancellationToken).ConfigureAwait(false);
        }

        // In Java-backed mode, Google access tokens NEVER leave the Java backend; return the Java platform JWT
        // strictly for calling Java's desktop Google proxy endpoints.
        return await platformLink.GetValidPlatformAccessTokenAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<GoogleConnectionTestResult> TestConnectionAsync(
        string? optionalFormUrlOrId = null,
        string? optionalSpreadsheetUrlOrId = null,
        CancellationToken cancellationToken = default)
    {
        if (UseDirectDesktopOAuth)
        {
            return await directFallbackOAuth.TestConnectionAsync(optionalFormUrlOrId, optionalSpreadsheetUrlOrId, cancellationToken).ConfigureAwait(false);
        }

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        if (!backendOptions.TryGetValidatedBaseUri(out var baseUri, out var uriErr))
        {
            return new GoogleConnectionTestResult(false, GoogleIntegrationState.IntegrationUnavailable, false, null, null, [],
                uriErr ?? GoogleOAuthOptions.IntegrationUnavailableMessage, null, utcNow);
        }

        var linkStatus = await platformLink.GetLinkStatusAsync(cancellationToken).ConfigureAwait(false);
        if (!linkStatus.IsBackendReachable)
        {
            return new GoogleConnectionTestResult(false, GoogleIntegrationState.BackendUnavailable, false, null, null, [],
                "Skilite Platform backend is unreachable. Check that the Java backend is running or continue offline with Excel/CSV.", null, utcNow);
        }

        if (!linkStatus.IsGoogleConfiguredOnBackend)
        {
            return new GoogleConnectionTestResult(false, GoogleIntegrationState.IntegrationUnavailable, false, null, null, [],
                GoogleOAuthOptions.IntegrationUnavailableMessage, null, utcNow);
        }

        if (!linkStatus.IsLinked)
        {
            return new GoogleConnectionTestResult(false, GoogleIntegrationState.AccountLinkingRequired, false, null, null, [],
                "Java backend is reachable, but your Skilite Platform account is not linked yet. Link your account before connecting Google.", null, utcNow);
        }

        try
        {
            var jwt = await platformLink.GetValidPlatformAccessTokenAsync(cancellationToken).ConfigureAwait(false);
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUri}/api/v1/integrations/google/desktop/test")
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new { formLink = optionalFormUrlOrId, sheetLink = optionalSpreadsheetUrlOrId }, JsonOpts),
                    Encoding.UTF8, "application/json")
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);

            using var resp = await httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (resp.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new GoogleConnectionTestResult(false, GoogleIntegrationState.AccountLinkingRequired, false, null, null, [],
                    "Skilite Platform session expired. Re-link your account to verify Google access.", null, utcNow);
            }

            if (!resp.IsSuccessStatusCode)
            {
                return new GoogleConnectionTestResult(false, GoogleIntegrationState.ConnectionFailed, false, null, null, [],
                    $"Google verification request failed (HTTP {(int)resp.StatusCode}).", null, utcNow);
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var succeeded = root.TryGetProperty("succeeded", out var s) && s.ValueKind == JsonValueKind.True;
            var authOk = root.TryGetProperty("authenticationVerified", out var av) && av.ValueKind == JsonValueKind.True;
            bool? resOk = root.TryGetProperty("resourceAccessVerified", out var rv) && rv.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? rv.GetBoolean()
                : null;
            var stateStr = root.TryGetProperty("state", out var st) ? st.GetString() : null;
            var state = Enum.TryParse<GoogleIntegrationState>(stateStr, ignoreCase: true, out var parsed)
                ? parsed
                : (succeeded ? GoogleIntegrationState.Connected : GoogleIntegrationState.ConnectionFailed);
            var email = root.TryGetProperty("email", out var em) ? em.GetString() : null;
            var summary = root.TryGetProperty("summaryMessage", out var sm) ? sm.GetString() ?? string.Empty : string.Empty;
            var detail = root.TryGetProperty("detailMessage", out var dm) ? dm.GetString() : null;
            var scopes = root.TryGetProperty("grantedScopes", out var sc) && sc.ValueKind == JsonValueKind.Array
                ? sc.EnumerateArray().Select(x => x.GetString() ?? string.Empty).Where(x => !string.IsNullOrWhiteSpace(x)).ToList()
                : new List<string>();

            return new GoogleConnectionTestResult(succeeded, state, authOk, resOk, email, scopes, summary, detail, utcNow);
        }
        catch (OperationCanceledException)
        {
            return new GoogleConnectionTestResult(false, GoogleIntegrationState.ConnectionFailed, false, null, null, [],
                "Google connection test was cancelled.", null, utcNow);
        }
        catch (HttpRequestException)
        {
            return new GoogleConnectionTestResult(false, GoogleIntegrationState.BackendUnavailable, false, null, null, [],
                "Could not reach the Skilite Platform backend during connection verification.", null, utcNow);
        }
    }

    public async Task DisconnectAndRevokeAsync(CancellationToken cancellationToken = default)
    {
        if (UseDirectDesktopOAuth)
        {
            await directFallbackOAuth.DisconnectAndRevokeAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!backendOptions.TryGetValidatedBaseUri(out var baseUri, out _)) return;

        try
        {
            var jwt = await platformLink.GetValidPlatformAccessTokenAsync(cancellationToken).ConfigureAwait(false);
            using var req = new HttpRequestMessage(HttpMethod.Delete, $"{baseUri}/api/v1/integrations/google");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
            await httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);
            logger.LogInformation("Disconnected Google integration via Skilite Java Platform backend");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Could not reach Java backend during Google disconnect; local datasets remain untouched.");
        }
    }
}
