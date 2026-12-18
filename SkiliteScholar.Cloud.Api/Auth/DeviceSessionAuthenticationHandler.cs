using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using SkiliteScholar.Cloud.Application;

namespace SkiliteScholar.Cloud.Api.Auth;

public static class CloudAuthSchemes
{
    public const string DeviceSession = "SkiliteDevice";
    public const string PolicyOidcLink = "OidcLinkPolicy";
    public const string PolicyAuthenticatedCloud = "AuthenticatedCloudPolicy";
}

public static class CloudClaimTypes
{
    public const string AccountId = "skilite_account_id";
    public const string DeviceConnectionId = "skilite_device_connection_id";
    public const string PlanTier = "skilite_plan_tier";
}

/// <summary>
/// Authenticates linked desktop installations using server-issued, revocable device session tokens.
/// Tokens are validated against SHA-256 hashes in the cloud database; revoked or expired sessions fail immediately.
/// </summary>
public sealed class DeviceSessionAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    ICloudDeviceConnectionService deviceConnections)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? rawToken = null;

        if (Request.Headers.TryGetValue("X-Skilite-Device-Token", out var headerToken) && !string.IsNullOrWhiteSpace(headerToken))
        {
            rawToken = headerToken.ToString().Trim();
        }
        else if (Request.Headers.TryGetValue("Authorization", out var authHeader))
        {
            var val = authHeader.ToString();
            if (val.StartsWith("Device ", StringComparison.OrdinalIgnoreCase))
            {
                rawToken = val["Device ".Length..].Trim();
            }
        }

        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return AuthenticateResult.NoResult();
        }

        var session = await deviceConnections.ValidateSessionTokenAsync(rawToken, Context.RequestAborted).ConfigureAwait(false);
        if (session is null)
        {
            return AuthenticateResult.Fail("Invalid, expired, or revoked desktop device session token.");
        }

        var claims = new List<Claim>
        {
            new(CloudClaimTypes.AccountId, session.CloudAccountId.ToString("D")),
            new(CloudClaimTypes.DeviceConnectionId, session.DeviceConnectionId.ToString("D")),
            new(CloudClaimTypes.PlanTier, session.PlanTier.ToString())
        };

        if (!string.IsNullOrWhiteSpace(session.Email)) claims.Add(new Claim(ClaimTypes.Email, session.Email));
        if (!string.IsNullOrWhiteSpace(session.DisplayName)) claims.Add(new Claim(ClaimTypes.Name, session.DisplayName));

        var identity = new ClaimsIdentity(claims, CloudAuthSchemes.DeviceSession);
        var principal = new ClaimsPrincipal(identity);
        return AuthenticateResult.Success(new AuthenticationTicket(principal, CloudAuthSchemes.DeviceSession));
    }
}
