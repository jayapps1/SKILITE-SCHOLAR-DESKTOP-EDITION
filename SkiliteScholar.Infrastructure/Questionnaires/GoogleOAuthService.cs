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
/// Browser-based Google OAuth 2.0 Authorization Code + PKCE (S256) service for native Windows desktop.
/// Stores tokens encrypted via Windows DPAPI (<see cref="ISecureCredentialStore"/>) isolated strictly
/// per local researcher profile, completely independent of local TOTP authentication.
/// Requests only minimal read-only Forms/Sheets scopes and never logs secrets or tokens.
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
                StatusMessage: "Google OAuth Desktop Client ID is not configured. Set SKILITE_GOOGLE_OAUTH_CLIENT_ID (see docs/GOOGLE_FORMS_SHEETS_SETUP.md).");
        }

        if (!TryGetAuthorizedResearcherId(out var researcherId))
        {
            return new GoogleConnectionStatusDto(true, false, null, [], null, false, "Sign in to your local Skilite Scholar profile first.");
        }

        var stored = await ReadStoredTokenAsync(researcherId, cancellationToken).ConfigureAwait(false);
        if (stored is null)
        {
            return new GoogleConnectionStatusDto(true, false, null, [], null, false, "Not connected to Google.");
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var isExpired = stored.ExpiresUtc <= now.AddMinutes(1);
        var msg = !isExpired
            ? $"Connected as {stored.ConnectedEmail ?? "Google account"}."
            : !string.IsNullOrWhiteSpace(stored.RefreshToken)
                ? $"Connected as {stored.ConnectedEmail ?? "Google account"} (token will refresh automatically)."
                : "Google session expired. Please reconnect.";

        return new GoogleConnectionStatusDto(
            IsClientConfigured: true,
            IsConnected: !isExpired || !string.IsNullOrWhiteSpace(stored.RefreshToken),
            ConnectedEmail: stored.ConnectedEmail,
            GrantedScopes: stored.GrantedScopes,
            AccessTokenExpiresUtc: stored.ExpiresUtc,
            HasRefreshToken: !string.IsNullOrWhiteSpace(stored.RefreshToken),
            StatusMessage: msg);
    }

    public async Task<GoogleSignInResult> SignInAsync(
        GoogleScopeSelection requestedScopes,
        CancellationToken cancellationToken = default)
    {
        if (!options.IsConfigured)
        {
            return new GoogleSignInResult(false, null, [],
                "Google OAuth Desktop client is not configured. Configure SKILITE_GOOGLE_OAUTH_CLIENT_ID before signing in.");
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
                    $"Google authorization was not completed: {callback.Error}.");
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
                callback.Code, codeVerifier, redirectUri, scopeList.ToList(), existing?.RefreshToken, cancellationToken).ConfigureAwait(false);

            await SaveStoredTokenAsync(researcherId, tokenRecord, cancellationToken).ConfigureAwait(false);
            logger.LogInformation("Connected Google account for researcher {ResearcherId} with {ScopeCount} read-only scope(s)",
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
            logger.LogWarning(ex, "Google OAuth sign-in failed for researcher {ResearcherId}", researcherId);
            return new GoogleSignInResult(false, null, [], $"Could not complete Google sign-in: {ex.Message}");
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

        if (required.Any(r => !stored.GrantedScopes.Contains(r, StringComparer.OrdinalIgnoreCase)))
        {
            throw new UnauthorizedAccessException(
                "Additional read-only Google permission is required for this resource. Click 'Sign in with Google' to authorize it.");
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (stored.ExpiresUtc > now.AddMinutes(2))
        {
            return stored.AccessToken;
        }

        if (string.IsNullOrWhiteSpace(stored.RefreshToken))
        {
            throw new UnauthorizedAccessException("Google access session has expired. Please reconnect your Google account.");
        }

        var refreshed = await RefreshAccessTokenAsync(stored, cancellationToken).ConfigureAwait(false);
        await SaveStoredTokenAsync(researcherId, refreshed, cancellationToken).ConfigureAwait(false);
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
                await httpClient.PostAsync(options.RevocationEndpoint, content, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Still delete local DPAPI credentials even if offline during revoke!
                logger.LogDebug(ex, "Best-effort Google token revocation did not reach Google endpoint; clearing local DPAPI credentials.");
            }
        }

        await credentialStore.DeleteSecretAsync(researcherId, CredentialKey, cancellationToken).ConfigureAwait(false);
        logger.LogInformation("Disconnected Google credentials for researcher {ResearcherId}", researcherId);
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
