using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;
using SkiliteScholar.Application.Cloud;

namespace SkiliteScholar.Infrastructure.Cloud;

/// <summary>
/// Standards-based OpenID Connect Authorization Code + PKCE (S256) desktop authenticator
/// using the system browser and a loopback redirect listener.
/// Supports OIDC Discovery ({Authority}/.well-known/openid-configuration) as well as explicit endpoints.
/// Uses NO embedded client secret (public native desktop client per RFC 8252).
/// </summary>
public sealed class OidcPkceAuthenticator(CloudGatewayClientOptions options) : IOidcPkceAuthenticator
{
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(options.OidcClientId) &&
        (!string.IsNullOrWhiteSpace(options.OidcAuthority) ||
         (!string.IsNullOrWhiteSpace(options.OidcAuthorizationEndpoint) && !string.IsNullOrWhiteSpace(options.OidcTokenEndpoint)));

    public Task<OidcPkceSignInResult> SignInWithSystemBrowserAsync(CancellationToken cancellationToken = default) =>
        SignInWithSystemBrowserAsync(null, cancellationToken);

    public async Task<OidcPkceSignInResult> SignInWithSystemBrowserAsync(OidcSignInPrefill? prefill, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
        {
            return new OidcPkceSignInResult(
                false,
                null,
                "Online account sign-in is currently unavailable. Please try again later; your Starter plan remains active offline.");
        }

        var (endpointsOk, authEndpoint, tokenEndpoint, endpointErr) = await ResolveEndpointsAsync(cancellationToken).ConfigureAwait(false);
        if (!endpointsOk || string.IsNullOrWhiteSpace(authEndpoint) || string.IsNullOrWhiteSpace(tokenEndpoint))
        {
            return new OidcPkceSignInResult(
                false,
                null,
                endpointErr ?? "Online sign-in service is currently unreachable. Please check your connection and try again.");
        }

        var port = ResolveLoopbackPort(options.LoopbackCallbackPort);
        var redirectUri = $"http://127.0.0.1:{port}/callback/";
        var state = Base64UrlEncode(RandomNumberGenerator.GetBytes(24));
        var codeVerifier = Base64UrlEncode(RandomNumberGenerator.GetBytes(48));
        var codeChallenge = Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));

        var authUrl = BuildAuthorizationUrl(authEndpoint, options, redirectUri, state, codeChallenge, prefill);

        using var listener = new HttpListener();
        listener.Prefixes.Add(redirectUri);
        try
        {
            listener.Start();
        }
        catch (HttpListenerException)
        {
            return new OidcPkceSignInResult(
                false,
                null,
                "Unable to open the local sign-in callback listener on this computer. Please close any conflicting sign-in window and try again.");
        }

        Process.Start(new ProcessStartInfo(authUrl) { UseShellExecute = true });

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromMinutes(3));

        HttpListenerContext callbackContext;
        try
        {
            callbackContext = await listener.GetContextAsync().WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new OidcPkceSignInResult(false, null, "Online sign-in was cancelled or timed out. Your Starter plan remains active.");
        }

        var query = HttpUtility.ParseQueryString(callbackContext.Request.Url?.Query ?? string.Empty);
        var returnedState = query["state"];
        var code = query["code"];
        var error = query["error"];

        var html = string.IsNullOrWhiteSpace(error) && !string.IsNullOrWhiteSpace(code)
            ? "<html><body style='font-family:Segoe UI,sans-serif;padding:28px;color:#0F172A'><h2>Sign-in verified</h2><p>You may close this browser tab and return to Skilite Scholar Desktop to complete your upgrade.</p></body></html>"
            : "<html><body style='font-family:Segoe UI,sans-serif;padding:28px;color:#0F172A'><h2>Sign-in did not complete</h2><p>Return to Skilite Scholar Desktop for details.</p></body></html>";
        var bytes = Encoding.UTF8.GetBytes(html);
        callbackContext.Response.ContentType = "text/html; charset=utf-8";
        callbackContext.Response.ContentLength64 = bytes.Length;
        await callbackContext.Response.OutputStream.WriteAsync(bytes, CancellationToken.None).ConfigureAwait(false);
        callbackContext.Response.OutputStream.Close();

        if (!string.IsNullOrWhiteSpace(error))
        {
            return new OidcPkceSignInResult(false, null, "Online sign-in was cancelled or declined by the identity service.");
        }

        if (!string.Equals(state, returnedState, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(code))
        {
            return new OidcPkceSignInResult(false, null, "Online sign-in verification could not be completed. Please try signing in again.");
        }

        // Exchange authorization code + PKCE code_verifier for access token (public client, zero client_secret!)
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            using var tokenReq = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["client_id"] = options.OidcClientId,
                ["code"] = code,
                ["redirect_uri"] = redirectUri,
                ["code_verifier"] = codeVerifier
            });

            using var tokenResp = await http.PostAsync(tokenEndpoint, tokenReq, cancellationToken).ConfigureAwait(false);
            if (!tokenResp.IsSuccessStatusCode)
            {
                return new OidcPkceSignInResult(false, null, "Online sign-in could not be verified by the identity service. Please try again.");
            }

            using var doc = await tokenResp.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cancellationToken).ConfigureAwait(false);
            var accessToken = doc?.RootElement.TryGetProperty("access_token", out var at) == true ? at.GetString() : null;
            return string.IsNullOrWhiteSpace(accessToken)
                ? new OidcPkceSignInResult(false, null, "Online sign-in did not return a valid session token. Please try again.")
                : new OidcPkceSignInResult(true, accessToken, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new OidcPkceSignInResult(false, null, "Online sign-in service is currently unreachable. Please check your connection and try again.");
        }
    }

    /// <summary>
    /// Builds the standards-compliant OIDC Authorization Code + PKCE (S256) URL.
    /// Transfers only explicitly consented minimal registration/linking hints (phone number, optional name/email).
    /// Never transmits local TOTP secrets, recovery codes, or academic profile fields.
    /// </summary>
    public static string BuildAuthorizationUrl(
        string authEndpoint,
        CloudGatewayClientOptions clientOptions,
        string redirectUri,
        string state,
        string codeChallenge,
        OidcSignInPrefill? prefill)
    {
        var sb = new StringBuilder(authEndpoint);
        sb.Append(authEndpoint.Contains('?') ? '&' : '?');
        sb.Append("response_type=code");
        sb.Append("&client_id=").Append(Uri.EscapeDataString(clientOptions.OidcClientId));
        sb.Append("&redirect_uri=").Append(Uri.EscapeDataString(redirectUri));
        sb.Append("&scope=").Append(Uri.EscapeDataString(clientOptions.OidcScope));
        sb.Append("&state=").Append(Uri.EscapeDataString(state));
        sb.Append("&code_challenge=").Append(Uri.EscapeDataString(codeChallenge));
        sb.Append("&code_challenge_method=S256");

        if (prefill is not null)
        {
            if (string.Equals(prefill.PreferredMode, "register", StringComparison.OrdinalIgnoreCase))
            {
                sb.Append("&skilite_mode=register");
            }

            if (prefill.ShareProfileHintsWithConsent)
            {
                if (!string.IsNullOrWhiteSpace(prefill.PhoneNumber))
                {
                    sb.Append("&login_hint=").Append(Uri.EscapeDataString(prefill.PhoneNumber.Trim()));
                }
                if (!string.IsNullOrWhiteSpace(prefill.FirstName))
                {
                    sb.Append("&skilite_given_name=").Append(Uri.EscapeDataString(prefill.FirstName.Trim()));
                }
                if (!string.IsNullOrWhiteSpace(prefill.LastName))
                {
                    sb.Append("&skilite_family_name=").Append(Uri.EscapeDataString(prefill.LastName.Trim()));
                }
                if (!string.IsNullOrWhiteSpace(prefill.Email))
                {
                    sb.Append("&skilite_email=").Append(Uri.EscapeDataString(prefill.Email.Trim()));
                }
            }
        }

        return sb.ToString();
    }

    private async Task<(bool Ok, string? AuthEndpoint, string? TokenEndpoint, string? Error)> ResolveEndpointsAsync(CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(options.OidcAuthorizationEndpoint) &&
            !string.IsNullOrWhiteSpace(options.OidcTokenEndpoint))
        {
            return (true, options.OidcAuthorizationEndpoint.Trim(), options.OidcTokenEndpoint.Trim(), null);
        }

        var authority = options.OidcAuthority?.Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(authority))
        {
            return (false, null, null, "Online sign-in service is currently unavailable.");
        }

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var resp = await http.GetAsync($"{authority}/.well-known/openid-configuration", ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return (false, null, null, "Online sign-in service is temporarily unavailable. Please verify that the sign-in service is running and try again.");
            }

            using var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: ct).ConfigureAwait(false);
            var auth = doc?.RootElement.TryGetProperty("authorization_endpoint", out var ae) == true ? ae.GetString() : null;
            var tok = doc?.RootElement.TryGetProperty("token_endpoint", out var te) == true ? te.GetString() : null;

            return string.IsNullOrWhiteSpace(auth) || string.IsNullOrWhiteSpace(tok)
                ? (false, null, null, "Online sign-in service metadata is incomplete. Please try again later.")
                : (true, auth, tok, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (false, null, null, "Online sign-in service is currently unreachable. Start the local sign-in service or check your network connection and try again.");
        }
    }

    private static int ResolveLoopbackPort(int preferredPort)
    {
        if (preferredPort is >= 1024 and <= 65535)
        {
            try
            {
                using var probe = new TcpListener(IPAddress.Loopback, preferredPort);
                probe.Start();
                probe.Stop();
                return preferredPort;
            }
            catch (SocketException)
            {
                // Fall back to an ephemeral free loopback port if the preferred port is busy.
            }
        }

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
