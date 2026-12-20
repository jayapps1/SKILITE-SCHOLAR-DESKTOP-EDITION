using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;
using Asp.Versioning;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Serilog;
using SkiliteScholar.Cloud.Api;
using SkiliteScholar.Cloud.Api.Auth;
using SkiliteScholar.Cloud.Application;
using SkiliteScholar.Cloud.Application.Auth;
using SkiliteScholar.Cloud.Domain;
using SkiliteScholar.Cloud.Infrastructure;
using SkiliteScholar.Cloud.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

// Structured logging (never logs Authorization headers, API keys, prompts, or generated text).
builder.Host.UseSerilog((ctx, lc) => lc
    .ReadFrom.Configuration(ctx.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console());

builder.Services.AddCloudInfrastructure(builder.Configuration);

// API versioning (/api/v1/...)
builder.Services.AddApiVersioning(options =>
{
    options.DefaultApiVersion = new ApiVersion(1, 0);
    options.AssumeDefaultVersionWhenUnspecified = true;
    options.ReportApiVersions = true;
});

// Authentication: configurable OpenID Connect JWT Bearer + revocable Desktop Device Session tokens
var oidcAuthority = builder.Configuration["CloudAuth:Authority"];
var oidcAudience = builder.Configuration["CloudAuth:Audience"] ?? "skilite-scholar-cloud-api";
var devSigningKey = builder.Configuration["CloudAuth:DevelopmentSymmetricSigningKey"];

builder.Services
    .AddAuthentication(options =>
    {
        options.DefaultAuthenticateScheme = CloudAuthSchemes.DeviceSession;
        options.DefaultChallengeScheme = CloudAuthSchemes.DeviceSession;
    })
    .AddScheme<AuthenticationSchemeOptions, DeviceSessionAuthenticationHandler>(CloudAuthSchemes.DeviceSession, _ => { })
    .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options =>
    {
        options.MapInboundClaims = false;
        if (!string.IsNullOrWhiteSpace(oidcAuthority))
        {
            options.Authority = oidcAuthority;
            options.Audience = oidcAudience;
            options.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromMinutes(2)
            };
        }
        else if (!string.IsNullOrWhiteSpace(devSigningKey))
        {
            // Isolated Development/Test symmetric JWT validation when no external OIDC IdP is configured.
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = builder.Configuration["CloudAuth:DevelopmentIssuer"] ?? "https://dev-oidc.skilite.local",
                ValidateAudience = true,
                ValidAudience = oidcAudience,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(devSigningKey)),
                ClockSkew = TimeSpan.FromSeconds(15)
            };
        }
    });

builder.Services.AddAuthorizationBuilder()
    .AddPolicy(CloudAuthSchemes.PolicyOidcLink, policy =>
    {
        policy.AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme);
        policy.RequireAuthenticatedUser();
    })
    .AddPolicy(CloudAuthSchemes.PolicyAuthenticatedCloud, policy =>
    {
        policy.AddAuthenticationSchemes(CloudAuthSchemes.DeviceSession, JwtBearerDefaults.AuthenticationScheme);
        policy.RequireAuthenticatedUser();
    });

// Per-account / IP rate limiting
var rateLimitPerMin = builder.Configuration.GetValue("CloudGateway:RateLimitRequestsPerMinute", 60);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, token) =>
    {
        var corrId = context.HttpContext.Items["CorrelationId"]?.ToString() ?? context.HttpContext.TraceIdentifier;
        context.HttpContext.Response.ContentType = "application/json";
        await context.HttpContext.Response.WriteAsJsonAsync(new CloudApiErrorResponse(
            StatusCodes.Status429TooManyRequests,
            "RATE_LIMITED",
            "Too many requests to Skilite Cloud Gateway. Please retry shortly.",
            corrId,
            DateTime.UtcNow), token);
    };

    options.AddPolicy("cloud-gateway", httpContext =>
    {
        var partitionKey = httpContext.User.FindFirstValue(CloudClaimTypes.AccountId)
            ?? httpContext.User.FindFirstValue("sub")
            ?? httpContext.Connection.RemoteIpAddress?.ToString()
            ?? "anonymous";

        return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = Math.Max(1, rateLimitPerMin),
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        });
    });
});

var app = builder.Build();

// Ensure isolated cloud schema exists and stays upgraded at startup (never touches desktop SQLite DB).
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<CloudDbContext>();
    await db.Database.EnsureCreatedAsync();
    if (db.Database.IsSqlite())
    {
        await EnsurePasswordlessPhoneSchemaSqliteAsync(db);
    }
}

// Correlation ID middleware
app.Use(async (context, next) =>
{
    var correlationId = context.Request.Headers["X-Correlation-Id"].FirstOrDefault();
    if (string.IsNullOrWhiteSpace(correlationId) || correlationId.Length > 100)
    {
        correlationId = Guid.NewGuid().ToString("N");
    }
    context.Items["CorrelationId"] = correlationId;
    context.Response.Headers["X-Correlation-Id"] = correlationId;
    await next();
});

// Centralized exception handling returning standardized CloudApiErrorResponse
app.UseExceptionHandler(errApp =>
{
    errApp.Run(async context =>
    {
        var corrId = context.Items["CorrelationId"]?.ToString() ?? context.TraceIdentifier;
        var feature = context.Features.Get<IExceptionHandlerFeature>();
        var ex = feature?.Error;

        var (status, code, msg) = ex switch
        {
            UnauthorizedAccessException => (StatusCodes.Status401Unauthorized, "UNAUTHORIZED", ex.Message),
            ArgumentException => (StatusCodes.Status400BadRequest, "INVALID_REQUEST", ex.Message),
            OperationCanceledException => (499, "REQUEST_CANCELLED", "Request was cancelled."),
            _ => (StatusCodes.Status500InternalServerError, "INTERNAL_ERROR", "An unexpected server error occurred.")
        };

        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new CloudApiErrorResponse(status, code, msg, corrId, DateTime.UtcNow));
    });
});

if (!app.Environment.IsDevelopment() && !app.Environment.IsEnvironment("Testing"))
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

// Health endpoints
app.MapGet("/health/live", () => Results.Ok(new
{
    status = "Healthy",
    service = "SkiliteScholar.Cloud.Api",
    timestampUtc = DateTime.UtcNow
}));

app.MapGet("/health/ready", async (CloudDbContext db, CancellationToken ct) =>
{
    var canConnect = await db.Database.CanConnectAsync(ct);
    return canConnect
        ? Results.Ok(new { status = "Ready", database = "Connected", timestampUtc = DateTime.UtcNow })
        : Results.Json(new { status = "Unhealthy", database = "Disconnected", timestampUtc = DateTime.UtcNow }, statusCode: StatusCodes.Status503ServiceUnavailable);
});

var versionSet = app.NewApiVersionSet()
    .HasApiVersion(new ApiVersion(1, 0))
    .ReportApiVersions()
    .Build();

var v1 = app.MapGroup("/api/v{version:apiVersion}")
    .WithApiVersionSet(versionSet)
    .RequireRateLimiting("cloud-gateway");

// Public subscription plan descriptions (no payment/checkout in Phase 6D)
v1.MapGet("/plans", () => Results.Ok(GetPlanCatalog()));

// Link desktop installation using server-validated OIDC/JWT claims only
v1.MapPost("/account/devices/link", async (
    HttpContext http,
    LinkDesktopDeviceRequest request,
    ICloudDeviceConnectionService connections,
    CancellationToken ct) =>
{
    var identity = ExtractVerifiedOnlineIdentity(http.User);
    if (identity is null)
    {
        return ErrorResult(http, StatusCodes.Status401Unauthorized, "INVALID_IDENTITY_CLAIMS", "Verified OIDC issuer and subject claims are required.");
    }

    var linked = await connections.LinkDeviceAsync(identity, request, ct);
    return Results.Ok(linked);
}).RequireAuthorization(CloudAuthSchemes.PolicyOidcLink);

// Standards-based ECDSA P-256 Proof-of-Possession device enrollment & reconnection (no local TOTP secret uploaded!)
v1.MapPost("/account/devices/challenge", async (
    DevicePopChallengeRequest request,
    IDeviceProofOfPossessionService popService,
    CancellationToken ct) =>
{
    var challenge = await popService.CreateChallengeAsync(request, ct);
    return Results.Ok(challenge);
});

v1.MapPost("/account/devices/authenticate-key", async (
    DevicePopAuthenticateRequest request,
    IDeviceProofOfPossessionService popService,
    CancellationToken ct) =>
{
    var result = await popService.EnrollOrAuthenticateDeviceAsync(request, ct);
    return result.Succeeded ? Results.Ok(result) : Results.Unauthorized();
});

// Authenticated account profile
v1.MapGet("/account/me", async (
    HttpContext http,
    ICloudIdentityService identityService,
    CancellationToken ct) =>
{
    var accountId = await ResolveCloudAccountIdAsync(http.User, identityService, ct);
    if (!accountId.HasValue) return ErrorResult(http, StatusCodes.Status401Unauthorized, "UNAUTHORIZED", "Valid cloud authentication required.");

    var profile = await identityService.GetProfileAsync(accountId.Value, ct);
    return profile is null
        ? ErrorResult(http, StatusCodes.Status404NotFound, "ACCOUNT_NOT_FOUND", "Cloud account not found.")
        : Results.Ok(profile);
}).RequireAuthorization(CloudAuthSchemes.PolicyAuthenticatedCloud);

// Authoritative server-side entitlements
v1.MapGet("/account/entitlements", async (
    HttpContext http,
    ICloudIdentityService identityService,
    ICloudEntitlementEvaluator entitlements,
    CancellationToken ct) =>
{
    var accountId = await ResolveCloudAccountIdAsync(http.User, identityService, ct);
    if (!accountId.HasValue) return ErrorResult(http, StatusCodes.Status401Unauthorized, "UNAUTHORIZED", "Valid cloud authentication required.");

    var ent = await entitlements.GetEntitlementAsync(accountId.Value, ct);
    return Results.Ok(ent);
}).RequireAuthorization(CloudAuthSchemes.PolicyAuthenticatedCloud);

// List linked desktop devices for this account
v1.MapGet("/account/devices", async (
    HttpContext http,
    ICloudIdentityService identityService,
    ICloudDeviceConnectionService connections,
    CancellationToken ct) =>
{
    var accountId = await ResolveCloudAccountIdAsync(http.User, identityService, ct);
    if (!accountId.HasValue) return ErrorResult(http, StatusCodes.Status401Unauthorized, "UNAUTHORIZED", "Valid cloud authentication required.");

    var list = await connections.ListConnectionsAsync(accountId.Value, ct);
    return Results.Ok(list);
}).RequireAuthorization(CloudAuthSchemes.PolicyAuthenticatedCloud);

// Revoke a specific linked desktop device (account-isolated)
v1.MapPost("/account/devices/{connectionId:guid}/revoke", async (
    Guid connectionId,
    HttpContext http,
    ICloudIdentityService identityService,
    ICloudDeviceConnectionService connections,
    CancellationToken ct) =>
{
    var accountId = await ResolveCloudAccountIdAsync(http.User, identityService, ct);
    if (!accountId.HasValue) return ErrorResult(http, StatusCodes.Status401Unauthorized, "UNAUTHORIZED", "Valid cloud authentication required.");

    var revoked = await connections.RevokeConnectionAsync(accountId.Value, connectionId, ct);
    return revoked
        ? Results.Ok(new { revoked = true, connectionId })
        : ErrorResult(http, StatusCodes.Status404NotFound, "DEVICE_NOT_FOUND", "Device connection not found for this account.");
}).RequireAuthorization(CloudAuthSchemes.PolicyAuthenticatedCloud);

// Disconnect the current desktop device session
v1.MapPost("/account/devices/disconnect", async (
    HttpContext http,
    ICloudIdentityService identityService,
    ICloudDeviceConnectionService connections,
    CancellationToken ct) =>
{
    var accountId = await ResolveCloudAccountIdAsync(http.User, identityService, ct);
    var connIdRaw = http.User.FindFirstValue(CloudClaimTypes.DeviceConnectionId);
    if (!accountId.HasValue || !Guid.TryParse(connIdRaw, out var connId))
    {
        return ErrorResult(http, StatusCodes.Status400BadRequest, "NO_ACTIVE_DEVICE_SESSION", "No active desktop device session to disconnect.");
    }

    await connections.RevokeConnectionAsync(accountId.Value, connId, ct);
    return Results.Ok(new { disconnected = true, connectionId = connId });
}).RequireAuthorization(CloudAuthSchemes.PolicyAuthenticatedCloud);

// Server-allowlisted managed models
v1.MapGet("/ai/models", async (
    HttpContext http,
    ICloudIdentityService identityService,
    IManagedAiGatewayService gateway,
    CancellationToken ct) =>
{
    var accountId = await ResolveCloudAccountIdAsync(http.User, identityService, ct);
    if (!accountId.HasValue) return ErrorResult(http, StatusCodes.Status401Unauthorized, "UNAUTHORIZED", "Valid cloud authentication required.");

    var models = await gateway.GetAllowedModelsAsync(accountId.Value, ct);
    return Results.Ok(models);
}).RequireAuthorization(CloudAuthSchemes.PolicyAuthenticatedCloud);

// Server-configured task-specific research agent routes (plan-aware)
v1.MapGet("/ai/task-routes", async (
    HttpContext http,
    ICloudIdentityService identityService,
    IManagedAiGatewayService gateway,
    CancellationToken ct) =>
{
    var accountId = await ResolveCloudAccountIdAsync(http.User, identityService, ct);
    if (!accountId.HasValue) return ErrorResult(http, StatusCodes.Status401Unauthorized, "UNAUTHORIZED", "Valid cloud authentication required.");

    var routes = await gateway.GetTaskRoutesAsync(accountId.Value, ct);
    return Results.Ok(routes);
}).RequireAuthorization(CloudAuthSchemes.PolicyAuthenticatedCloud);

// Gateway connectivity & entitlement test
v1.MapPost("/ai/connection-test", async (
    HttpContext http,
    ICloudIdentityService identityService,
    IManagedAiGatewayService gateway,
    CancellationToken ct) =>
{
    var accountId = await ResolveCloudAccountIdAsync(http.User, identityService, ct);
    if (!accountId.HasValue) return ErrorResult(http, StatusCodes.Status401Unauthorized, "UNAUTHORIZED", "Valid cloud authentication required.");

    var connId = TryGetDeviceConnectionId(http.User);
    var corrId = GetCorrelationId(http);
    var result = await gateway.TestConnectionAsync(accountId.Value, connId, corrId, ct);
    return Results.Ok(result);
}).RequireAuthorization(CloudAuthSchemes.PolicyAuthenticatedCloud);

// Managed text generation (chat, writing refinement, draft preparation)
v1.MapPost("/ai/generate", async (
    HttpContext http,
    ManagedGenerationRequest request,
    ICloudIdentityService identityService,
    IManagedAiGatewayService gateway,
    CancellationToken ct) =>
{
    var accountId = await ResolveCloudAccountIdAsync(http.User, identityService, ct);
    if (!accountId.HasValue) return ErrorResult(http, StatusCodes.Status401Unauthorized, "UNAUTHORIZED", "Valid cloud authentication required.");

    var connId = TryGetDeviceConnectionId(http.User);
    var corrId = GetCorrelationId(http);
    var result = await gateway.GenerateTextAsync(accountId.Value, connId, request, corrId, ct);

    if (!result.Succeeded)
    {
        var status = MapGatewayErrorToStatus(result.ErrorCode);
        return Results.Json(result, statusCode: status);
    }

    return Results.Ok(result);
}).RequireAuthorization(CloudAuthSchemes.PolicyAuthenticatedCloud);

// Managed embeddings
v1.MapPost("/ai/embeddings", async (
    HttpContext http,
    ManagedEmbeddingRequest request,
    ICloudIdentityService identityService,
    IManagedAiGatewayService gateway,
    CancellationToken ct) =>
{
    var accountId = await ResolveCloudAccountIdAsync(http.User, identityService, ct);
    if (!accountId.HasValue) return ErrorResult(http, StatusCodes.Status401Unauthorized, "UNAUTHORIZED", "Valid cloud authentication required.");

    var connId = TryGetDeviceConnectionId(http.User);
    var corrId = GetCorrelationId(http);
    var result = await gateway.GenerateEmbeddingsAsync(accountId.Value, connId, request, corrId, ct);

    if (!result.Succeeded)
    {
        var status = MapGatewayErrorToStatus(result.ErrorCode);
        return Results.Json(result, statusCode: status);
    }

    return Results.Ok(result);
}).RequireAuthorization(CloudAuthSchemes.PolicyAuthenticatedCloud);

// Authoritative server-side managed usage summary
v1.MapGet("/usage/summary", async (
    HttpContext http,
    ICloudIdentityService identityService,
    ICloudUsageLedgerService usageService,
    CancellationToken ct) =>
{
    var accountId = await ResolveCloudAccountIdAsync(http.User, identityService, ct);
    if (!accountId.HasValue) return ErrorResult(http, StatusCodes.Status401Unauthorized, "UNAUTHORIZED", "Valid cloud authentication required.");

    var summary = await usageService.GetSummaryAsync(accountId.Value, ct);
    return Results.Ok(summary);
}).RequireAuthorization(CloudAuthSchemes.PolicyAuthenticatedCloud);

// Phase 6E: Subscriptions, Paystack Payments, Taxes, Invoices & AI Credits
v1.MapBillingEndpoints();

// Phase 6F: Cloud Storage, Workspace Synchronization & Backups
v1.MapStorageEndpoints();

// Passwordless Cloud Phone Verification (Keycloak SPI integration + dev-only inbox)
v1.MapPhoneVerificationEndpoints(app.Environment);

app.Run();

static string GetCorrelationId(HttpContext http) =>
    http.Items["CorrelationId"]?.ToString() ?? http.TraceIdentifier;

static Guid? TryGetDeviceConnectionId(ClaimsPrincipal user) =>
    Guid.TryParse(user.FindFirstValue(CloudClaimTypes.DeviceConnectionId), out var id) ? id : null;

static VerifiedOnlineIdentity? ExtractVerifiedOnlineIdentity(ClaimsPrincipal user)
{
    var subClaim = user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier);
    var sub = subClaim?.Value;
    var iss = user.FindFirstValue("iss") ?? subClaim?.Issuer;
    if (string.IsNullOrWhiteSpace(iss)
        || string.Equals(iss, ClaimsIdentity.DefaultIssuer, StringComparison.Ordinal)
        || string.IsNullOrWhiteSpace(sub))
    {
        return null;
    }

    var email = user.FindFirstValue("email") ?? user.FindFirstValue(ClaimTypes.Email);
    var name = user.FindFirstValue("name") ?? user.FindFirstValue(ClaimTypes.Name);
    var firstName = user.FindFirstValue("given_name") ?? user.FindFirstValue(ClaimTypes.GivenName);
    var lastName = user.FindFirstValue("family_name") ?? user.FindFirstValue(ClaimTypes.Surname);
    var phone = user.FindFirstValue("phone_number");
    var phoneVerifiedRaw = user.FindFirstValue("phone_number_verified");
    var phoneVerified = string.Equals(phoneVerifiedRaw, "true", StringComparison.OrdinalIgnoreCase);

    return new VerifiedOnlineIdentity(iss, sub, email, name, phone, phoneVerified, firstName, lastName);
}

static async Task<Guid?> ResolveCloudAccountIdAsync(ClaimsPrincipal user, ICloudIdentityService identityService, CancellationToken ct)
{
    if (Guid.TryParse(user.FindFirstValue(CloudClaimTypes.AccountId), out var accountId))
    {
        return accountId;
    }

    var oidc = ExtractVerifiedOnlineIdentity(user);
    if (oidc is null) return null;

    var profile = await identityService.EnsureAccountForVerifiedIdentityAsync(oidc, ct);
    return profile.CloudAccountId;
}

static IResult ErrorResult(HttpContext http, int statusCode, string errorCode, string message) =>
    Results.Json(new CloudApiErrorResponse(statusCode, errorCode, message, GetCorrelationId(http), DateTime.UtcNow), statusCode: statusCode);

static int MapGatewayErrorToStatus(string? errorCode) => errorCode switch
{
    "ENTITLEMENT_REQUIRED" or "ACCOUNT_INACTIVE" or "MODEL_NOT_ALLOWED" or "INSUFFICIENT_CREDITS" => StatusCodes.Status403Forbidden,
    "DAILY_LIMIT_REACHED" => StatusCodes.Status429TooManyRequests,
    "DUPLICATE_REQUEST" => StatusCodes.Status409Conflict,
    "REQUEST_SIZE_INVALID" or "BATCH_SIZE_INVALID" or "TOKEN_LIMIT_EXCEEDED" => StatusCodes.Status400BadRequest,
    "UPSTREAM_TIMEOUT" => StatusCodes.Status504GatewayTimeout,
    _ => StatusCodes.Status502BadGateway
};

static IReadOnlyList<SubscriptionPlanDescriptionDto> GetPlanCatalog() =>
[
    new(
        CloudPlanTier.Starter,
        "Starter",
        "Offline-first academic research desktop with full Personal API support.",
        IncludesManagedAi: false,
        IncludesCloudStorage: false,
        AllowsPersonalApiKey: true,
        CheckoutAvailable: false,
        AvailabilityNote: "Included free. Online account linking is optional.",
        Highlights:
        [
            "Full offline workspaces, Research Starter, and PDF/DOCX template engine",
            "Local Academic Source Library, Project Evidence, and local SQLite RAG",
            "Connect your own OpenAI Personal API key at any time"
        ]),
    new(
        CloudPlanTier.Companion,
        "Companion",
        "Managed Skilite Cloud AI gateway for researchers without managing vendor API keys.",
        IncludesManagedAi: true,
        IncludesCloudStorage: false,
        AllowsPersonalApiKey: true,
        CheckoutAvailable: false,
        AvailabilityNote: "Upgrades and billing are unavailable until Phase 6E.",
        Highlights:
        [
            "Server-managed AI generation, writing refinement, and embeddings",
            "Authoritative server usage tracking and credit ledger (Phase 6E)",
            "All Starter offline and Personal API capabilities included"
        ]),
    new(
        CloudPlanTier.Platinum,
        "Platinum",
        "Managed Cloud AI plus future encrypted cloud backup and workspace synchronization.",
        IncludesManagedAi: true,
        IncludesCloudStorage: true,
        AllowsPersonalApiKey: true,
        CheckoutAvailable: false,
        AvailabilityNote: "Upgrades activate in Phase 6E; cloud sync activates in Phase 6F.",
        Highlights:
        [
            "Expanded managed AI model allowlist and higher daily limits",
            "Future cloud workspace backup & synchronization (Phase 6F)",
            "All Starter and Companion capabilities included"
        ])
];

static async Task EnsurePasswordlessPhoneSchemaSqliteAsync(CloudDbContext db)
{
    await db.Database.ExecuteSqlRawAsync("""
        CREATE TABLE IF NOT EXISTS "PhoneVerificationChallenges" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_PhoneVerificationChallenges" PRIMARY KEY,
            "NormalizedPhoneNumber" TEXT NOT NULL,
            "Purpose" INTEGER NOT NULL,
            "CodeHash" TEXT NOT NULL,
            "Salt" TEXT NOT NULL,
            "AttemptCount" INTEGER NOT NULL,
            "MaxAttempts" INTEGER NOT NULL,
            "Status" INTEGER NOT NULL,
            "CreatedUtc" TEXT NOT NULL,
            "ExpiresUtc" TEXT NOT NULL,
            "ResendAvailableUtc" TEXT NOT NULL,
            "VerifiedUtc" TEXT NULL,
            "ConsumedUtc" TEXT NULL,
            "DeliveryProvider" TEXT NULL,
            "ClientContextHash" TEXT NULL
        );
        CREATE INDEX IF NOT EXISTS "IX_PhoneVerificationChallenges_NormalizedPhoneNumber_CreatedUtc"
            ON "PhoneVerificationChallenges" ("NormalizedPhoneNumber", "CreatedUtc");
        CREATE INDEX IF NOT EXISTS "IX_PhoneVerificationChallenges_NormalizedPhoneNumber_Status"
            ON "PhoneVerificationChallenges" ("NormalizedPhoneNumber", "Status");
        CREATE TABLE IF NOT EXISTS "CloudTotpCredentials" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_CloudTotpCredentials" PRIMARY KEY,
            "NormalizedPhoneNumber" TEXT NOT NULL,
            "ExternalSubjectId" TEXT NULL,
            "SecretProtected" TEXT NOT NULL,
            "Issuer" TEXT NOT NULL,
            "AccountLabel" TEXT NOT NULL,
            "Status" INTEGER NOT NULL,
            "LastAcceptedTimeStep" INTEGER NOT NULL,
            "FailedAttemptCount" INTEGER NOT NULL,
            "LockedUntilUtc" TEXT NULL,
            "CreatedUtc" TEXT NOT NULL,
            "EnrolledUtc" TEXT NULL,
            "LastUsedUtc" TEXT NULL,
            "RevokedUtc" TEXT NULL
        );
        CREATE INDEX IF NOT EXISTS "IX_CloudTotpCredentials_NormalizedPhoneNumber_Status"
            ON "CloudTotpCredentials" ("NormalizedPhoneNumber", "Status");
        CREATE TABLE IF NOT EXISTS "DevicePopChallenges" (
            "Id" TEXT NOT NULL CONSTRAINT "PK_DevicePopChallenges" PRIMARY KEY,
            "Nonce" TEXT NOT NULL,
            "DeviceFingerprintHash" TEXT NOT NULL,
            "PublicKeyThumbprint" TEXT NOT NULL,
            "CreatedUtc" TEXT NOT NULL,
            "ExpiresUtc" TEXT NOT NULL,
            "IsConsumed" INTEGER NOT NULL,
            "ConsumedUtc" TEXT NULL
        );
        CREATE INDEX IF NOT EXISTS "IX_DevicePopChallenges_PublicKeyThumbprint_CreatedUtc"
            ON "DevicePopChallenges" ("PublicKeyThumbprint", "CreatedUtc");
        """);

    var existingCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var conn = db.Database.GetDbConnection();
    if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
    await using (var cmd = conn.CreateCommand())
    {
        cmd.CommandText = "PRAGMA table_info('CloudAccounts');";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            existingCols.Add(reader.GetString(1));
        }
    }

    var additiveCols = new (string Name, string Sql)[]
    {
        ("NormalizedPhoneNumber", "ALTER TABLE \"CloudAccounts\" ADD COLUMN \"NormalizedPhoneNumber\" TEXT NULL;"),
        ("UnverifiedProfilePhone", "ALTER TABLE \"CloudAccounts\" ADD COLUMN \"UnverifiedProfilePhone\" TEXT NULL;"),
        ("PhoneVerified", "ALTER TABLE \"CloudAccounts\" ADD COLUMN \"PhoneVerified\" INTEGER NOT NULL DEFAULT 0;"),
        ("PhoneVerifiedUtc", "ALTER TABLE \"CloudAccounts\" ADD COLUMN \"PhoneVerifiedUtc\" TEXT NULL;"),
        ("FirstName", "ALTER TABLE \"CloudAccounts\" ADD COLUMN \"FirstName\" TEXT NULL;"),
        ("LastName", "ALTER TABLE \"CloudAccounts\" ADD COLUMN \"LastName\" TEXT NULL;"),
        ("TermsAcceptedUtc", "ALTER TABLE \"CloudAccounts\" ADD COLUMN \"TermsAcceptedUtc\" TEXT NULL;")
    };

    foreach (var (name, sql) in additiveCols)
    {
        if (!existingCols.Contains(name))
        {
            await db.Database.ExecuteSqlRawAsync(sql);
        }
    }

    await db.Database.ExecuteSqlRawAsync("""
        CREATE UNIQUE INDEX IF NOT EXISTS "IX_CloudAccounts_NormalizedPhoneNumber"
            ON "CloudAccounts" ("NormalizedPhoneNumber")
            WHERE "NormalizedPhoneNumber" IS NOT NULL;
        """);

    var devCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    await using (var cmd = conn.CreateCommand())
    {
        cmd.CommandText = "PRAGMA table_info('DesktopDeviceConnections');";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            devCols.Add(reader.GetString(1));
        }
    }

    if (!devCols.Contains("PublicKeySpkiBase64"))
    {
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"DesktopDeviceConnections\" ADD COLUMN \"PublicKeySpkiBase64\" TEXT NULL;");
    }
    if (!devCols.Contains("PublicKeyThumbprint"))
    {
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"DesktopDeviceConnections\" ADD COLUMN \"PublicKeyThumbprint\" TEXT NULL;");
    }

    await db.Database.ExecuteSqlRawAsync("""
        CREATE UNIQUE INDEX IF NOT EXISTS "IX_DesktopDeviceConnections_PublicKeyThumbprint"
            ON "DesktopDeviceConnections" ("PublicKeyThumbprint")
            WHERE "PublicKeyThumbprint" IS NOT NULL;
        """);

    var subCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    await using (var cmd = conn.CreateCommand())
    {
        cmd.CommandText = "PRAGMA table_info('AccountSubscriptions');";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            subCols.Add(reader.GetString(1));
        }
    }

    var subAdditiveCols = new (string Name, string Sql)[]
    {
        ("CurrentCreditPeriodStartUtc", "ALTER TABLE \"AccountSubscriptions\" ADD COLUMN \"CurrentCreditPeriodStartUtc\" TEXT NULL;"),
        ("CurrentCreditPeriodEndUtc", "ALTER TABLE \"AccountSubscriptions\" ADD COLUMN \"CurrentCreditPeriodEndUtc\" TEXT NULL;"),
        ("NextCreditResetUtc", "ALTER TABLE \"AccountSubscriptions\" ADD COLUMN \"NextCreditResetUtc\" TEXT NULL;"),
        ("CreditPeriodsAllocatedInTerm", "ALTER TABLE \"AccountSubscriptions\" ADD COLUMN \"CreditPeriodsAllocatedInTerm\" INTEGER NOT NULL DEFAULT 0;"),
        ("ScheduledBillingCycle", "ALTER TABLE \"AccountSubscriptions\" ADD COLUMN \"ScheduledBillingCycle\" INTEGER NULL;")
    };

    foreach (var (name, sql) in subAdditiveCols)
    {
        if (!subCols.Contains(name))
        {
            await db.Database.ExecuteSqlRawAsync(sql);
        }
    }
}

public partial class Program;
