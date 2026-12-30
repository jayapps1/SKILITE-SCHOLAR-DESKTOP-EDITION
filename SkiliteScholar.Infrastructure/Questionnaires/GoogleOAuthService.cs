using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Questionnaires;

namespace SkiliteScholar.Infrastructure.Questionnaires;

/// <summary>
/// Browser-based Google OAuth 2.0 Authorization Code + PKCE (S256) service for native Windows desktop
/// using centrally managed OAuth client configuration supplied by the deployment environment.
///
/// Security model:
/// - Native desktop OAuth clients are treated as public clients (PKCE + loopback redirect + OAuth state).
/// - Access and refresh tokens are encrypted per local researcher profile via Windows DPAPI
///   (<see cref="ISecureCredentialStore"/>), completely isolated between local researchers and independent
///   of the local phone-number + TOTP authentication system.
/// - Requests read-only Forms/Sheets access by default; app-file writes require explicit opt-in.
/// - Never logs access tokens, refresh tokens, client secrets, or personal respondent details.
/// - Gracefully falls back to offline operation when centrally managed configuration is absent or offline.
/// </summary>
public sealed class GoogleOAuthService(
    GoogleOAuthOptions options,
    ICurrentUserContext currentUser,
    ISecureCredentialStore credentialStore,
    HttpClient httpClient,
    TimeProvider timeProvider,
    ILogger<GoogleOAuthService> logger,
    Func<string, Task>? browserLauncher = null) : IGoogleOAuthService
{
    private const string CredentialKey = "google-oauth-token-v1";
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private sealed record StoredGoogleTokenRecord(
        string AccessToken,
        string? RefreshToken,
        DateTime ExpiresUtc,
        string? ConnectedEmail,
        List<string> GrantedScopes);

    public async Task<GoogleConnectionStatusDto> GetConnectionStatusAsync(CancellationToken cancellationToken = default)
    {
        if (!options.IsConfigured)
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

        if (!TryGetAuthorizedResearcherId(out var researcherId))
        {
            return new GoogleConnectionStatusDto(
                true, false, null, [], null, false,
                "Sign in to your local Skilite Scholar profile first.",
                GoogleIntegrationState.NotConnected);
        }

        var stored = await ReadStoredTokenAsync(researcherId, cancellationToken).ConfigureAwait(false);
        EnsureSameResearcher(researcherId);
        if (stored is null)
        {
            return new GoogleConnectionStatusDto(
                true, false, null, [], null, false,
                "Not connected. Sign in with your Google account to import authorised Google Forms or Sheets.",
                GoogleIntegrationState.NotConnected);
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var isExpired = stored.ExpiresUtc <= now.AddMinutes(1);
        var hasRefresh = !string.IsNullOrWhiteSpace(stored.RefreshToken);
        var state = !isExpired || hasRefresh
            ? GoogleIntegrationState.Connected
            : GoogleIntegrationState.ConnectionExpired;
        var msg = state == GoogleIntegrationState.Connected
            ? (!isExpired
                ? $"Connected as {stored.ConnectedEmail ?? "Google account"}."
                : $"Connected as {stored.ConnectedEmail ?? "Google account"} (session will refresh automatically).")
            : "Your Google connection has expired. Click Reconnect to authorise again.";

        return new GoogleConnectionStatusDto(
            IsClientConfigured: true,
            IsConnected: state == GoogleIntegrationState.Connected,
            ConnectedEmail: stored.ConnectedEmail,
            GrantedScopes: stored.GrantedScopes,
            AccessTokenExpiresUtc: stored.ExpiresUtc,
            HasRefreshToken: hasRefresh,
            StatusMessage: msg,
            State: state);
    }

    public async Task<GoogleSignInResult> SignInAsync(
        GoogleScopeSelection requestedScopes,
        CancellationToken cancellationToken = default)
    {
        if (!options.IsConfigured)
        {
            return new GoogleSignInResult(false, null, [], GoogleOAuthOptions.IntegrationUnavailableMessage);
        }

        var researcherId = RequireAuthorizedResearcherId();
        var existing = await ReadStoredTokenAsync(researcherId, cancellationToken).ConfigureAwait(false);

        // Incremental scope merge: keep previously granted read-only scopes when adding a new Google scope.
        var scopeList = GoogleOAuthScopes.BuildScopeList(requestedScopes).ToHashSet(StringComparer.Ordinal);
        if (existing is not null)
        {
            foreach (var prev in existing.GrantedScopes) scopeList.Add(prev);
        }

        var codeVerifier = GenerateBase64UrlRandom(48);
        var codeChallenge = ComputeS256Challenge(codeVerifier);
        var expectedState = GenerateBase64UrlRandom(24);

        var port = options.LoopbackPort > 0 ? options.LoopbackPort : AllocateEphemeralLoopbackPort();
        var redirectUri = $"http://127.0.0.1:{port}/callback/";

        using var listener = new HttpListener();
        listener.Prefixes.Add(redirectUri);
        listener.Start();

        var authUrl = BuildAuthorizationUrl(
            options.AuthorizationEndpoint,
            options.ClientId!,
            redirectUri,
            scopeList,
            expectedState,
            codeChallenge);

        try
        {
            var launcher = browserLauncher ?? LaunchSystemBrowserAsync;
            await launcher(authUrl).ConfigureAwait(false);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(options.SignInTimeout);

            var callback = await WaitForLoopbackCallbackAsync(listener, timeoutCts.Token).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(callback.Error))
            {
                return new GoogleSignInResult(false, null, [],
                    "Google authorization was not completed. Please retry or review consent in the system browser.");
            }

            if (!ValidateOAuthState(expectedState, callback.State))
            {
                logger.LogWarning("Rejected Google OAuth callback due to state mismatch for researcher {ResearcherId}", researcherId);
                return new GoogleSignInResult(false, null, [],
                    "Google sign-in security check failed (OAuth state mismatch). Please try again.");
            }

            if (string.IsNullOrWhiteSpace(callback.Code))
            {
                return new GoogleSignInResult(false, null, [],
                    "Google did not return an authorization code. Please try again.");
            }

            var tokenRecord = await ExchangeAuthorizationCodeAsync(
                callback.Code, codeVerifier, redirectUri, scopeList.ToList(), existing?.RefreshToken, existing?.ConnectedEmail, cancellationToken).ConfigureAwait(false);

            EnsureSameResearcher(researcherId);
            await SaveStoredTokenAsync(researcherId, tokenRecord, cancellationToken).ConfigureAwait(false);
            EnsureSameResearcher(researcherId);
            logger.LogInformation("Connected Google account for researcher {ResearcherId} with {ScopeCount} scope(s)",
                researcherId, tokenRecord.GrantedScopes.Count);

            return new GoogleSignInResult(true, tokenRecord.ConnectedEmail, tokenRecord.GrantedScopes, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new GoogleSignInResult(false, null, [], "Google sign-in timed out before completion. Please try again.");
        }
        catch (OperationCanceledException)
        {
            return new GoogleSignInResult(false, null, [], "Google sign-in was cancelled.");
        }
        catch (Exception ex)
        {
            logger.LogWarning("Google OAuth sign-in failed for researcher {ResearcherId}; category {ErrorCategory}", researcherId, ex.GetType().Name);
            return new GoogleSignInResult(false, null, [], "Could not complete Google sign-in. Reconnect using the system browser.");
        }
        finally
        {
            if (listener.IsListening) listener.Stop();
        }
    }

    public async Task<string> GetValidAccessTokenAsync(
        GoogleScopeSelection requiredScopes,
        CancellationToken cancellationToken = default)
    {
        if (!options.IsConfigured)
        {
            throw new InvalidOperationException("Google OAuth Desktop client is not configured.");
        }

        var researcherId = RequireAuthorizedResearcherId();
        var stored = await ReadStoredTokenAsync(researcherId, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Google account is not connected. Click 'Sign in with Google' first.");

        var required = GoogleOAuthScopes.BuildScopeList(requiredScopes)
            .Where(s => s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (required.Any(r => !GoogleOAuthScopes.Covers(stored.GrantedScopes, r)))
        {
            throw new UnauthorizedAccessException(
                "Additional Google permission is required for this operation. Reconnect and explicitly authorize the requested access.");
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (stored.ExpiresUtc > now.AddMinutes(2))
        {
            EnsureSameResearcher(researcherId);
            return stored.AccessToken;
        }

        if (string.IsNullOrWhiteSpace(stored.RefreshToken))
        {
            throw new UnauthorizedAccessException("Google access session has expired. Please reconnect your Google account.");
        }

        var refreshed = await RefreshAccessTokenAsync(stored, cancellationToken).ConfigureAwait(false);
        EnsureSameResearcher(researcherId);
        await SaveStoredTokenAsync(researcherId, refreshed, cancellationToken).ConfigureAwait(false);
        EnsureSameResearcher(researcherId);
        if (required.Any(r => !GoogleOAuthScopes.Covers(refreshed.GrantedScopes, r)))
            throw new UnauthorizedAccessException("Google no longer grants the permissions required for this operation. Reconnect and review consent.");
        return refreshed.AccessToken;
    }

    public async Task DisconnectAndRevokeAsync(CancellationToken cancellationToken = default)
    {
        var researcherId = RequireAuthorizedResearcherId();
        var stored = await ReadStoredTokenAsync(researcherId, cancellationToken).ConfigureAwait(false);

        if (stored is not null)
        {
            var tokenToRevoke = !string.IsNullOrWhiteSpace(stored.RefreshToken) ? stored.RefreshToken : stored.AccessToken;
            try
            {
                using var content = new FormUrlEncodedContent([new KeyValuePair<string, string>("token", tokenToRevoke)]);
                using var response = await httpClient.PostAsync(options.RevocationEndpoint, content, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
            {
                // Still delete local DPAPI credentials even if offline during revoke!
                logger.LogDebug("Google remote revocation was not confirmed; clearing the captured researcher's local protected credentials. Category {Category}", ex.GetType().Name);
            }
        }

        await credentialStore.DeleteSecretAsync(researcherId, CredentialKey, CancellationToken.None).ConfigureAwait(false);
        logger.LogInformation("Disconnected Google credentials for researcher {ResearcherId}", researcherId);
    }

    /// <summary>
    /// Performs a live, non-destructive verification of Google authentication, token refresh,
    /// granted read-only scopes, Google API reachability, and optional access to a specific Form or Sheet.
    /// Explicitly distinguishes Google authentication status from resource-level authorization.
    /// </summary>
    public async Task<GoogleConnectionTestResult> TestConnectionAsync(
        string? optionalFormUrlOrId = null,
        string? optionalSpreadsheetUrlOrId = null,
        CancellationToken cancellationToken = default)
    {
        var wasAuthorized = TryGetAuthorizedResearcherId(out var actor);
        var result = await TestConnectionCoreAsync(optionalFormUrlOrId, optionalSpreadsheetUrlOrId, cancellationToken).ConfigureAwait(false);
        if (wasAuthorized) EnsureSameResearcher(actor);
        return result;
    }

    private async Task<GoogleConnectionTestResult> TestConnectionCoreAsync(
        string? optionalFormUrlOrId, string? optionalSpreadsheetUrlOrId, CancellationToken cancellationToken)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        if (!options.IsConfigured)
        {
            return new GoogleConnectionTestResult(
                Succeeded: false,
                ResultingState: GoogleIntegrationState.IntegrationUnavailable,
                AuthenticationVerified: false,
                ResourceAccessVerified: null,
                ConnectedEmail: null,
                GrantedScopes: [],
                SummaryMessage: GoogleOAuthOptions.IntegrationUnavailableMessage,
                DetailMessage: null,
                TestedUtc: utcNow);
        }

        if (!TryGetAuthorizedResearcherId(out var researcherId))
        {
            return new GoogleConnectionTestResult(
                false, GoogleIntegrationState.NotConnected, false, null, null, [],
                "Sign in to your local Skilite Scholar profile before testing Google connectivity.", null, utcNow);
        }

        var stored = await ReadStoredTokenAsync(researcherId, cancellationToken).ConfigureAwait(false);
        if (stored is null)
        {
            return new GoogleConnectionTestResult(
                false, GoogleIntegrationState.NotConnected, false, null, null, [],
                "No Google account is connected yet. Click 'Connect Google Account' first.", null, utcNow);
        }

        // 1. Obtain a live access token (refreshing automatically if expired).
        string accessToken;
        try
        {
            if (stored.ExpiresUtc <= utcNow.AddMinutes(2))
            {
                if (string.IsNullOrWhiteSpace(stored.RefreshToken))
                {
                    return new GoogleConnectionTestResult(
                        false, GoogleIntegrationState.ConnectionExpired, false, null, stored.ConnectedEmail, stored.GrantedScopes,
                        "Your Google access session has expired. Click Reconnect to sign in again.", null, utcNow);
                }

                stored = await RefreshAccessTokenAsync(stored, cancellationToken).ConfigureAwait(false);
                await SaveStoredTokenAsync(researcherId, stored, cancellationToken).ConfigureAwait(false);
            }
            accessToken = stored.AccessToken;
        }
        catch (OperationCanceledException)
        {
            return new GoogleConnectionTestResult(
                false, GoogleIntegrationState.ConnectionFailed, false, null, stored.ConnectedEmail, stored.GrantedScopes,
                "Connection verification was cancelled.", null, utcNow);
        }
        catch (UnauthorizedAccessException)
        {
            return new GoogleConnectionTestResult(
                false, GoogleIntegrationState.AccessRevoked, false, null, stored.ConnectedEmail, stored.GrantedScopes,
                "Google access appears to have been revoked or expired. Click Reconnect to authorise again.", null, utcNow);
        }
        catch (HttpRequestException)
        {
            return new GoogleConnectionTestResult(
                false, GoogleIntegrationState.ConnectionFailed, false, null, stored.ConnectedEmail, stored.GrantedScopes,
                "Could not reach Google servers. Check your internet connection; previously imported research data remains available offline.", null, utcNow);
        }

        // 2. Live non-destructive check against Google UserInfo endpoint to confirm token has not been revoked remotely.
        string? verifiedEmail = stored.ConnectedEmail;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, options.UserInfoEndpoint);
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            using var resp = await httpClient.SendAsync(req, cancellationToken).ConfigureAwait(false);

            if (resp.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new GoogleConnectionTestResult(
                    false, GoogleIntegrationState.AccessRevoked, false, null, stored.ConnectedEmail, stored.GrantedScopes,
                    "Google rejected the saved access token (access may have been revoked). Click Reconnect to sign in again.", null, utcNow);
            }

            if (!resp.IsSuccessStatusCode)
            {
                return new GoogleConnectionTestResult(
                    false, GoogleIntegrationState.ConnectionFailed, false, null, stored.ConnectedEmail, stored.GrantedScopes,
                    $"Google verification service returned HTTP {(int)resp.StatusCode}. Please try again shortly.", null, utcNow);
            }

            var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("email", out var em) && !string.IsNullOrWhiteSpace(em.GetString()))
            {
                verifiedEmail = em.GetString();
            }
        }
        catch (OperationCanceledException)
        {
            return new GoogleConnectionTestResult(
                false, GoogleIntegrationState.ConnectionFailed, false, null, stored.ConnectedEmail, stored.GrantedScopes,
                "Connection verification was cancelled.", null, utcNow);
        }
        catch (HttpRequestException)
        {
            return new GoogleConnectionTestResult(
                false, GoogleIntegrationState.ConnectionFailed, false, null, stored.ConnectedEmail, stored.GrantedScopes,
                "Network error while contacting Google services. Previously imported research data remains accessible offline.", null, utcNow);
        }

        // 3. Check granted read-only permissions.
        var hasForms = GoogleOAuthScopes.Covers(stored.GrantedScopes, GoogleOAuthScopes.FormsBodyReadOnly) &&
                       GoogleOAuthScopes.Covers(stored.GrantedScopes, GoogleOAuthScopes.FormsResponsesReadOnly);
        var hasSheets = GoogleOAuthScopes.Covers(stored.GrantedScopes, GoogleOAuthScopes.SpreadsheetsReadOnly);
        if (!hasForms && !hasSheets)
        {
            return new GoogleConnectionTestResult(
                false, GoogleIntegrationState.AccessRevoked, true, null, verifiedEmail, stored.GrantedScopes,
                "Google sign-in succeeded, but required read-only Forms/Sheets permissions were not granted. Click Reconnect to grant access.", null, utcNow);
        }

        // 4. Optional non-destructive resource-level permission verification (distinguishing auth vs resource access!).
        if (!string.IsNullOrWhiteSpace(optionalFormUrlOrId))
        {
            if (!GoogleFormsAndSheetsService.TryParseGoogleFormId(optionalFormUrlOrId, out var formId, out var parseErr))
            {
                return new GoogleConnectionTestResult(
                    false, GoogleIntegrationState.Connected, true, false, verifiedEmail, stored.GrantedScopes,
                    "Google authentication succeeded, but the selected Google Form link is not valid for API access.", parseErr, utcNow);
            }

            return await VerifyResourceEndpointAsync(
                $"https://forms.googleapis.com/v1/forms/{Uri.EscapeDataString(formId)}?fields=formId,info.title",
                "Google Form", accessToken, verifiedEmail, stored.GrantedScopes, utcNow, cancellationToken).ConfigureAwait(false);
        }

        if (!string.IsNullOrWhiteSpace(optionalSpreadsheetUrlOrId))
        {
            if (!GoogleFormsAndSheetsService.TryParseGoogleSpreadsheetId(optionalSpreadsheetUrlOrId, out var sheetId, out var parseErr))
            {
                return new GoogleConnectionTestResult(
                    false, GoogleIntegrationState.Connected, true, false, verifiedEmail, stored.GrantedScopes,
                    "Google authentication succeeded, but the selected Google Sheet link is not valid.", parseErr, utcNow);
            }

            return await VerifyResourceEndpointAsync(
                $"https://sheets.googleapis.com/v4/spreadsheets/{Uri.EscapeDataString(sheetId)}?fields=spreadsheetId,properties.title",
                "Google Sheet", accessToken, verifiedEmail, stored.GrantedScopes, utcNow, cancellationToken).ConfigureAwait(false);
        }

        var scopeLabels = new List<string>();
        if (hasForms) scopeLabels.Add("Google Forms (read-only)");
        if (hasSheets) scopeLabels.Add("Google Sheets (read-only)");

        return new GoogleConnectionTestResult(
            Succeeded: true,
            ResultingState: GoogleIntegrationState.Connected,
            AuthenticationVerified: true,
            ResourceAccessVerified: null,
            ConnectedEmail: verifiedEmail,
            GrantedScopes: stored.GrantedScopes,
            SummaryMessage: $"Verified live Google connection for {verifiedEmail ?? "your Google account"}.",
            DetailMessage: $"Authorised permissions: {string.Join(", ", scopeLabels)}.",
            TestedUtc: utcNow);
    }

    private async Task<GoogleConnectionTestResult> VerifyResourceEndpointAsync(
        string url,
        string resourceLabel,
        string accessToken,
        string? verifiedEmail,
        IReadOnlyList<string> grantedScopes,
        DateTime utcNow,
        CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            using var resp = await httpClient.SendAsync(req, ct).ConfigureAwait(false);

            if (resp.IsSuccessStatusCode)
            {
                return new GoogleConnectionTestResult(
                    true, GoogleIntegrationState.Connected, true, true, verifiedEmail, grantedScopes,
                    $"Google authentication and read-only access to the selected {resourceLabel} succeeded.", null, utcNow);
            }

            if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            {
                return new GoogleConnectionTestResult(
                    false, GoogleIntegrationState.Connected, AuthenticationVerified: true, ResourceAccessVerified: false,
                    verifiedEmail, grantedScopes,
                    $"Google authentication succeeded for {verifiedEmail ?? "your account"}, but you do not have permission to access this {resourceLabel} (or it does not exist).",
                    "Ask the resource owner to share it with your connected Google account.", utcNow);
            }

            if (resp.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new GoogleConnectionTestResult(
                    false, GoogleIntegrationState.AccessRevoked, false, false, verifiedEmail, grantedScopes,
                    "Google access was revoked or expired. Click Reconnect to sign in again.", null, utcNow);
            }

            return new GoogleConnectionTestResult(
                false, GoogleIntegrationState.ConnectionFailed, true, false, verifiedEmail, grantedScopes,
                $"Google authentication succeeded, but {resourceLabel} verification returned HTTP {(int)resp.StatusCode}.", null, utcNow);
        }
        catch (OperationCanceledException)
        {
            return new GoogleConnectionTestResult(
                false, GoogleIntegrationState.ConnectionFailed, true, false, verifiedEmail, grantedScopes,
                $"{resourceLabel} verification was cancelled.", null, utcNow);
        }
        catch (HttpRequestException)
        {
            return new GoogleConnectionTestResult(
                false, GoogleIntegrationState.ConnectionFailed, true, false, verifiedEmail, grantedScopes,
                $"Network interruption while verifying {resourceLabel} access.", null, utcNow);
        }
    }

    public static bool ValidateOAuthState(string expectedState, string? returnedState)
    {
        if (string.IsNullOrWhiteSpace(expectedState) || string.IsNullOrWhiteSpace(returnedState)) return false;
        var a = Encoding.UTF8.GetBytes(expectedState);
        var b = Encoding.UTF8.GetBytes(returnedState);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    public static string ComputeS256Challenge(string codeVerifier)
    {
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier));
        return Base64UrlEncode(hash);
    }

    private async Task<StoredGoogleTokenRecord> ExchangeAuthorizationCodeAsync(
        string code,
        string codeVerifier,
        string redirectUri,
        List<string> requestedScopes,
        string? fallbackRefreshToken,
        string? fallbackAccountEmail,
        CancellationToken ct)
    {
        var form = new List<KeyValuePair<string, string>>
        {
            new("client_id", options.ClientId!),
            new("code", code),
            new("code_verifier", codeVerifier),
            new("grant_type", "authorization_code"),
            new("redirect_uri", redirectUri)
        };
        if (!string.IsNullOrWhiteSpace(options.ClientSecret))
        {
            form.Add(new("client_secret", options.ClientSecret));
        }

        using var resp = await httpClient.PostAsync(options.TokenEndpoint, new FormUrlEncodedContent(form), ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Google token exchange failed (HTTP {(int)resp.StatusCode}).");
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var accessToken = root.GetProperty("access_token").GetString()
            ?? throw new InvalidOperationException("Google token response did not include an access token.");
        var refreshToken = root.TryGetProperty("refresh_token", out var rt) && !string.IsNullOrWhiteSpace(rt.GetString())
            ? rt.GetString()
            : fallbackRefreshToken;
        var expiresIn = root.TryGetProperty("expires_in", out var exp) && exp.TryGetInt32(out var secs) ? secs : 3600;
        var grantedScopes = root.TryGetProperty("scope", out var sc) && !string.IsNullOrWhiteSpace(sc.GetString())
            ? sc.GetString()!.Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : requestedScopes;

        var email = await TryFetchUserEmailAsync(accessToken, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        // Google may omit a new refresh token. Reuse the previous credential only after
        // independently confirming the same account; never combine accounts on reconnect.
        if (!root.TryGetProperty("refresh_token", out var returnedRefresh) || string.IsNullOrWhiteSpace(returnedRefresh.GetString()))
            refreshToken = !string.IsNullOrWhiteSpace(email) && string.Equals(email, fallbackAccountEmail, StringComparison.OrdinalIgnoreCase)
                ? fallbackRefreshToken : null;
        return new StoredGoogleTokenRecord(
            accessToken,
            refreshToken,
            timeProvider.GetUtcNow().UtcDateTime.AddSeconds(expiresIn),
            email,
            grantedScopes);
    }

    private async Task<StoredGoogleTokenRecord> RefreshAccessTokenAsync(StoredGoogleTokenRecord existing, CancellationToken ct)
    {
        var form = new List<KeyValuePair<string, string>>
        {
            new("client_id", options.ClientId!),
            new("refresh_token", existing.RefreshToken!),
            new("grant_type", "refresh_token")
        };
        if (!string.IsNullOrWhiteSpace(options.ClientSecret))
        {
            form.Add(new("client_secret", options.ClientSecret));
        }

        using var resp = await httpClient.PostAsync(options.TokenEndpoint, new FormUrlEncodedContent(form), ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            throw new UnauthorizedAccessException("Google access was revoked or expired. Please reconnect your Google account.");
        }

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var accessToken = root.GetProperty("access_token").GetString()
            ?? throw new UnauthorizedAccessException("Google refresh response did not return an access token.");
        var expiresIn = root.TryGetProperty("expires_in", out var exp) && exp.TryGetInt32(out var secs) ? secs : 3600;
        var scopes = root.TryGetProperty("scope", out var sc) && !string.IsNullOrWhiteSpace(sc.GetString())
            ? sc.GetString()!.Split(' ', StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : existing.GrantedScopes;

        return existing with
        {
            AccessToken = accessToken,
            ExpiresUtc = timeProvider.GetUtcNow().UtcDateTime.AddSeconds(expiresIn),
            GrantedScopes = scopes
        };
    }

    private async Task<string?> TryFetchUserEmailAsync(string accessToken, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, options.UserInfoEndpoint);
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
            using var resp = await httpClient.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("email", out var em) ? em.GetString() : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private async Task<StoredGoogleTokenRecord?> ReadStoredTokenAsync(Guid researcherId, CancellationToken ct)
    {
        var bytes = await credentialStore.TryReadSecretAsync(researcherId, CredentialKey, ct).ConfigureAwait(false);
        if (bytes is null || bytes.Length == 0) return null;
        try
        {
            return JsonSerializer.Deserialize<StoredGoogleTokenRecord>(bytes, JsonOpts);
        }
        catch
        {
            return null;
        }
    }

    private Task SaveStoredTokenAsync(Guid researcherId, StoredGoogleTokenRecord record, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(record, JsonOpts);
        return credentialStore.SaveSecretAsync(researcherId, CredentialKey, bytes, ct);
    }

    private bool TryGetAuthorizedResearcherId(out Guid researcherId)
    {
        if (currentUser.IsAuthenticated && !currentUser.IsLocked && currentUser.ResearcherId.HasValue)
        {
            researcherId = currentUser.ResearcherId.Value;
            return true;
        }
        researcherId = Guid.Empty;
        return false;
    }

    private void EnsureSameResearcher(Guid expected)
    {
        if (RequireAuthorizedResearcherId() != expected)
            throw new UnauthorizedAccessException("The active researcher changed. Reconnect Google in the intended researcher profile.");
    }

    private Guid RequireAuthorizedResearcherId()
    {
        if (!TryGetAuthorizedResearcherId(out var id))
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked local researcher profile is required.");
        }
        return id;
    }

    private static string BuildAuthorizationUrl(
        string authEndpoint,
        string clientId,
        string redirectUri,
        IEnumerable<string> scopes,
        string state,
        string codeChallenge)
    {
        var qs = new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri,
            ["response_type"] = "code",
            ["scope"] = string.Join(' ', scopes),
            ["state"] = state,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256",
            ["access_type"] = "offline",
            ["include_granted_scopes"] = "true",
            ["prompt"] = "consent"
        };
        var query = string.Join('&', qs.Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
        return $"{authEndpoint}?{query}";
    }

    private static async Task<(string? Code, string? State, string? Error)> WaitForLoopbackCallbackAsync(
        HttpListener listener,
        CancellationToken ct)
    {
        using var reg = ct.Register(() =>
        {
            try { if (listener.IsListening) listener.Stop(); } catch { }
        });

        HttpListenerContext ctx;
        try
        {
            ctx = await listener.GetContextAsync().ConfigureAwait(false);
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            throw new OperationCanceledException(ct);
        }

        var query = ctx.Request.QueryString;
        var code = query["code"];
        var state = query["state"];
        var error = query["error"];

        var html = string.IsNullOrWhiteSpace(error)
            ? "<html><body style='font-family:Segoe UI,sans-serif;padding:32px'><h2>Skilite Scholar connected to Google</h2><p>You may close this browser tab and return to Skilite Scholar Desktop.</p></body></html>"
            : $"<html><body style='font-family:Segoe UI,sans-serif;padding:32px'><h2>Google authorization cancelled</h2><p>{WebUtility.HtmlEncode(error)}</p></body></html>";

        var buffer = Encoding.UTF8.GetBytes(html);
        ctx.Response.ContentType = "text/html; charset=utf-8";
        ctx.Response.ContentLength64 = buffer.Length;
        await ctx.Response.OutputStream.WriteAsync(buffer, ct).ConfigureAwait(false);
        ctx.Response.OutputStream.Close();

        return (code, state, error);
    }

    private static Task LaunchSystemBrowserAsync(string url)
    {
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        return Task.CompletedTask;
    }

    private static int AllocateEphemeralLoopbackPort()
    {
        using var tcp = new TcpListener(IPAddress.Loopback, 0);
        tcp.Start();
        var port = ((IPEndPoint)tcp.LocalEndpoint).Port;
        tcp.Stop();
        return port;
    }

    private static string GenerateBase64UrlRandom(int byteCount)
    {
        var bytes = RandomNumberGenerator.GetBytes(byteCount);
        return Base64UrlEncode(bytes);
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
