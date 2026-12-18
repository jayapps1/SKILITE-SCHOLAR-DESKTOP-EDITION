using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using SkiliteScholar.Cloud.Application;
using SkiliteScholar.Cloud.Domain;

namespace SkiliteScholar.Cloud.Tests;

public sealed class CloudGatewayIntegrationTests
{
    private const string TestSigningKey = "skilite-cloud-test-only-signing-key-at-least-32-chars!!";
    private const string TestIssuer = "https://test-oidc.skilite.local";
    private const string TestAudience = "skilite-scholar-cloud-api";

    private sealed class CloudApiFactory : WebApplicationFactory<Program>
    {
        private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"skilite_cloud_test_{Guid.NewGuid():N}.db");
        private readonly bool _grantDevEntitlement;
        private readonly int _rateLimitPerMinute;
        private readonly int _maxRequestChars;

        public CloudApiFactory(bool grantDevEntitlement = false, int rateLimitPerMinute = 100, int maxRequestChars = 48_000)
        {
            _grantDevEntitlement = grantDevEntitlement;
            _rateLimitPerMinute = rateLimitPerMinute;
            _maxRequestChars = maxRequestChars;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("CloudDatabase:Provider", "Sqlite");
            builder.UseSetting("ConnectionStrings:CloudDatabase", $"Data Source={_dbPath}");
            builder.UseSetting("CloudAuth:Authority", "");
            builder.UseSetting("CloudAuth:Audience", TestAudience);
            builder.UseSetting("CloudAuth:DevelopmentIssuer", TestIssuer);
            builder.UseSetting("CloudAuth:DevelopmentSymmetricSigningKey", TestSigningKey);
            builder.UseSetting("CloudGateway:UpstreamProvider", "Fake");
            builder.UseSetting("CloudGateway:OpenAiApiKey", "sk-server-secret-must-never-leak-9999");
            builder.UseSetting("CloudGateway:GrantDevTestManagedAiEntitlement", _grantDevEntitlement.ToString());
            builder.UseSetting("CloudGateway:RateLimitRequestsPerMinute", _rateLimitPerMinute.ToString());
            builder.UseSetting("CloudGateway:MaxRequestCharacters", _maxRequestChars.ToString());
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            try { if (File.Exists(_dbPath)) File.Delete(_dbPath); } catch { /* ignore cleanup lock */ }
        }
    }

    private static string MintOidcJwt(string subject, string email, string name, DateTime? expiresUtc = null)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestSigningKey));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var exp = expiresUtc ?? DateTime.UtcNow.AddMinutes(15);

        var token = new JwtSecurityToken(
            issuer: TestIssuer,
            audience: TestAudience,
            claims:
            [
                new Claim("sub", subject),
                new Claim("email", email),
                new Claim("name", name)
            ],
            notBefore: exp.AddMinutes(-20),
            expires: exp,
            signingCredentials: creds);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    [Fact]
    public async Task HealthAndPlansEndpoints_RespondCleanlyWithoutAuth()
    {
        using var factory = new CloudApiFactory();
        using var client = factory.CreateClient();

        var live = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);

        var ready = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);

        var plans = await client.GetFromJsonAsync<List<SubscriptionPlanDescriptionDto>>("/api/v1/plans");
        Assert.NotNull(plans);
        Assert.Equal(3, plans!.Count);
        Assert.All(plans, p => Assert.False(p.CheckoutAvailable));
    }

    [Fact]
    public async Task Auth_RejectsMissingInvalidAndExpiredTokens()
    {
        using var factory = new CloudApiFactory();
        using var client = factory.CreateClient();

        // Missing auth
        var unauth = await client.GetAsync("/api/v1/account/me");
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        // Invalid device token
        using var badDevice = new HttpRequestMessage(HttpMethod.Get, "/api/v1/account/me");
        badDevice.Headers.Add("X-Skilite-Device-Token", "skc_invalid_token");
        var badDeviceResp = await client.SendAsync(badDevice);
        Assert.Equal(HttpStatusCode.Unauthorized, badDeviceResp.StatusCode);

        // Expired OIDC JWT
        var expiredJwt = MintOidcJwt("user-exp", "exp@example.edu", "Expired User", DateTime.UtcNow.AddMinutes(-5));
        using var expReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/account/devices/link")
        {
            Content = JsonContent.Create(new LinkDesktopDeviceRequest("Lab PC", "fp-1"))
        };
        expReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", expiredJwt);
        var expResp = await client.SendAsync(expReq);
        Assert.Equal(HttpStatusCode.Unauthorized, expResp.StatusCode);
    }

    [Fact]
    public async Task StarterAccount_DeniedManagedAiByDefault()
    {
        using var factory = new CloudApiFactory(grantDevEntitlement: false);
        using var client = factory.CreateClient();

        var jwt = MintOidcJwt("starter-001", "starter@example.edu", "Starter Researcher");
        using var linkReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/account/devices/link")
        {
            Content = JsonContent.Create(new LinkDesktopDeviceRequest("Laptop", "fp-starter"))
        };
        linkReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        var linkResp = await client.SendAsync(linkReq);
        Assert.Equal(HttpStatusCode.OK, linkResp.StatusCode);

        var linked = await linkResp.Content.ReadFromJsonAsync<LinkDesktopDeviceResponse>();
        Assert.NotNull(linked);
        Assert.Equal(CloudPlanTier.Starter, linked!.Entitlement.PlanTier);
        Assert.False(linked.Entitlement.ManagedAiEnabled);

        using var genReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ai/generate")
        {
            Content = JsonContent.Create(new ManagedGenerationRequest(
                "idem-starter-1", "gpt-4o-mini", ManagedAiOperationType.TextGeneration, "System", "Hello"))
        };
        genReq.Headers.Add("X-Skilite-Device-Token", linked.DeviceSessionToken);
        var genResp = await client.SendAsync(genReq);
        Assert.Equal(HttpStatusCode.Forbidden, genResp.StatusCode);

        var body = await genResp.Content.ReadFromJsonAsync<ManagedGenerationResponse>();
        Assert.NotNull(body);
        Assert.Equal("ENTITLEMENT_REQUIRED", body!.ErrorCode);
    }

    [Fact]
    public async Task EntitledAccount_EnforcesAllowlistSizeLimitIdempotencyUsageAttributionAndRevocation()
    {
        using var factory = new CloudApiFactory(grantDevEntitlement: true, maxRequestChars: 200);
        using var client = factory.CreateClient();

        // Link Account A
        var jwtA = MintOidcJwt("comp-A", "a@example.edu", "Researcher A");
        using var linkReqA = new HttpRequestMessage(HttpMethod.Post, "/api/v1/account/devices/link")
        {
            Content = JsonContent.Create(new LinkDesktopDeviceRequest("Workstation A", "fp-a"))
        };
        linkReqA.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwtA);
        var linkedA = await (await client.SendAsync(linkReqA)).Content.ReadFromJsonAsync<LinkDesktopDeviceResponse>();
        Assert.NotNull(linkedA);
        Assert.True(linkedA!.Entitlement.ManagedAiEnabled);

        // 1. Model allowlist enforcement
        using var badModelReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ai/generate")
        {
            Content = JsonContent.Create(new ManagedGenerationRequest("idem-bad-model", "gpt-99-unapproved", ManagedAiOperationType.TextGeneration, "Sys", "Prompt"))
        };
        badModelReq.Headers.Add("X-Skilite-Device-Token", linkedA.DeviceSessionToken);
        var badModelResp = await client.SendAsync(badModelReq);
        Assert.Equal(HttpStatusCode.Forbidden, badModelResp.StatusCode);

        // 2. Request size limit enforcement
        using var bigReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ai/generate")
        {
            Content = JsonContent.Create(new ManagedGenerationRequest("idem-too-big", "gpt-4o-mini", ManagedAiOperationType.TextGeneration, "Sys", new string('X', 300)))
        };
        bigReq.Headers.Add("X-Skilite-Device-Token", linkedA.DeviceSessionToken);
        var bigResp = await client.SendAsync(bigReq);
        Assert.Equal(HttpStatusCode.BadRequest, bigResp.StatusCode);

        // 3. Valid managed generation + server API key never leaked
        using var okReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ai/generate")
        {
            Content = JsonContent.Create(new ManagedGenerationRequest("idem-ok-1", "gpt-4o-mini", ManagedAiOperationType.TextGeneration, "Sys", "Explain clean architecture"))
        };
        okReq.Headers.Add("X-Skilite-Device-Token", linkedA.DeviceSessionToken);
        var okResp = await client.SendAsync(okReq);
        Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);
        var rawText = await okResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain("sk-server-secret-must-never-leak-9999", rawText);

        // 4. Duplicate IdempotencyKey protection (409 Conflict, no duplicate attribution)
        using var dupReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ai/generate")
        {
            Content = JsonContent.Create(new ManagedGenerationRequest("idem-ok-1", "gpt-4o-mini", ManagedAiOperationType.TextGeneration, "Sys", "Explain clean architecture"))
        };
        dupReq.Headers.Add("X-Skilite-Device-Token", linkedA.DeviceSessionToken);
        var dupResp = await client.SendAsync(dupReq);
        Assert.Equal(HttpStatusCode.Conflict, dupResp.StatusCode);

        // 5. Usage attribution on Account A
        using var usageReqA = new HttpRequestMessage(HttpMethod.Get, "/api/v1/usage/summary");
        usageReqA.Headers.Add("X-Skilite-Device-Token", linkedA.DeviceSessionToken);
        var usageA = await (await client.SendAsync(usageReqA)).Content.ReadFromJsonAsync<CloudUsageSummaryDto>();
        Assert.NotNull(usageA);
        Assert.Equal(1, usageA!.SuccessfulRequests);

        // 6. Account isolation: Account B cannot see Account A's usage or revoke Account A's device
        var jwtB = MintOidcJwt("comp-B", "b@example.edu", "Researcher B");
        using var linkReqB = new HttpRequestMessage(HttpMethod.Post, "/api/v1/account/devices/link")
        {
            Content = JsonContent.Create(new LinkDesktopDeviceRequest("Workstation B", "fp-b"))
        };
        linkReqB.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwtB);
        var linkedB = await (await client.SendAsync(linkReqB)).Content.ReadFromJsonAsync<LinkDesktopDeviceResponse>();
        Assert.NotNull(linkedB);

        using var revokeCrossReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/account/devices/{linkedA.ConnectionId:D}/revoke");
        revokeCrossReq.Headers.Add("X-Skilite-Device-Token", linkedB!.DeviceSessionToken);
        var revokeCrossResp = await client.SendAsync(revokeCrossReq);
        Assert.Equal(HttpStatusCode.NotFound, revokeCrossResp.StatusCode);

        // 7. Self-revocation invalidates Account A's device session immediately
        using var revokeSelfReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/account/devices/{linkedA.ConnectionId:D}/revoke");
        revokeSelfReq.Headers.Add("X-Skilite-Device-Token", linkedA.DeviceSessionToken);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(revokeSelfReq)).StatusCode);

        using var afterRevoke = new HttpRequestMessage(HttpMethod.Get, "/api/v1/account/me");
        afterRevoke.Headers.Add("X-Skilite-Device-Token", linkedA.DeviceSessionToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(afterRevoke)).StatusCode);
    }

    [Fact]
    public async Task RateLimiting_Returns429WhenLimitExceeded()
    {
        using var factory = new CloudApiFactory(grantDevEntitlement: true, rateLimitPerMinute: 2);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/plans")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/plans")).StatusCode);
        var limited = await client.GetAsync("/api/v1/plans");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
    }
}
