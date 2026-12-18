using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using SkiliteScholar.Cloud.Application.Auth;

namespace SkiliteScholar.Cloud.Api;

public static class PhoneVerificationEndpoints
{
    public static void MapPhoneVerificationEndpoints(this RouteGroupBuilder v1, IWebHostEnvironment environment)
    {
        var group = v1.MapGroup("/auth/phone-verification");

        group.MapPost("/start", async (
            HttpContext http,
            StartPhoneVerificationRequest request,
            IPhoneVerificationService verification,
            IOptions<PhoneVerificationOptions> options,
            CancellationToken ct) =>
        {
            if (!IsAuthorizedInternalCaller(http, options.Value))
            {
                return Results.Unauthorized();
            }

            var result = await verification.StartChallengeAsync(request, ct);
            return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
        });

        group.MapPost("/verify", async (
            HttpContext http,
            VerifyPhoneCodeRequest request,
            IPhoneVerificationService verification,
            IOptions<PhoneVerificationOptions> options,
            CancellationToken ct) =>
        {
            if (!IsAuthorizedInternalCaller(http, options.Value))
            {
                return Results.Unauthorized();
            }

            var result = await verification.VerifyChallengeAsync(request, ct);
            return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
        });

        // Cloud Authenticator App (TOTP) endpoints — completely separate from local desktop TOTP.
        var totp = v1.MapGroup("/auth/cloud-authenticator");

        totp.MapGet("/status", async (
            HttpContext http,
            string phone,
            ICloudTotpService totpService,
            IOptions<PhoneVerificationOptions> options,
            CancellationToken ct) =>
        {
            if (!IsAuthorizedInternalCaller(http, options.Value)) return Results.Unauthorized();
            return Results.Ok(await totpService.GetStatusAsync(phone, ct));
        });

        totp.MapPost("/enroll/start", async (
            HttpContext http,
            BeginCloudTotpEnrollmentRequest request,
            ICloudTotpService totpService,
            IOptions<PhoneVerificationOptions> options,
            CancellationToken ct) =>
        {
            if (!IsAuthorizedInternalCaller(http, options.Value)) return Results.Unauthorized();
            var result = await totpService.BeginEnrollmentAsync(request, ct);
            return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
        });

        totp.MapPost("/enroll/confirm", async (
            HttpContext http,
            ConfirmCloudTotpEnrollmentRequest request,
            ICloudTotpService totpService,
            IOptions<PhoneVerificationOptions> options,
            CancellationToken ct) =>
        {
            if (!IsAuthorizedInternalCaller(http, options.Value)) return Results.Unauthorized();
            var result = await totpService.ConfirmEnrollmentAsync(request, ct);
            return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
        });

        totp.MapPost("/verify", async (
            HttpContext http,
            VerifyCloudTotpRequest request,
            ICloudTotpService totpService,
            IOptions<PhoneVerificationOptions> options,
            CancellationToken ct) =>
        {
            if (!IsAuthorizedInternalCaller(http, options.Value)) return Results.Unauthorized();
            var result = await totpService.VerifySignInCodeAsync(request, ct);
            return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
        });

        totp.MapPost("/reset", async (
            HttpContext http,
            ResetCloudTotpRequest request,
            ICloudTotpService totpService,
            IOptions<PhoneVerificationOptions> options,
            CancellationToken ct) =>
        {
            if (!IsAuthorizedInternalCaller(http, options.Value)) return Results.Unauthorized();
            var result = await totpService.ResetWithVerifiedPhoneAsync(request, ct);
            return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
        });

        // Restricted Development-only test code inspection endpoint.
        // Never registered outside Development; never exposes test codes in auth responses.
        if (environment.IsDevelopment())
        {
            v1.MapGet("/dev/phone-verification/latest", (
                HttpContext http,
                string phone,
                ICloudPhoneNumberNormalizer normalizer,
                IDevelopmentSmsInbox devInbox,
                IOptions<PhoneVerificationOptions> options) =>
            {
                if (!options.Value.AllowDevelopmentCodeInspection || options.Value.IsProductionEnvironment)
                {
                    return Results.NotFound();
                }

                // Only permit loopback requests for local developer inspection.
                var remoteIp = http.Connection.RemoteIpAddress;
                if (remoteIp is not null && !System.Net.IPAddress.IsLoopback(remoteIp))
                {
                    return Results.Forbid();
                }

                var norm = normalizer.Normalize(phone);
                if (!norm.IsValid || string.IsNullOrWhiteSpace(norm.NormalizedE164))
                {
                    return Results.BadRequest(new { error = "Invalid phone number." });
                }

                var latest = devInbox.TryGetLatestForPhone(norm.NormalizedE164);
                if (latest is null)
                {
                    return Results.NotFound(new { error = "No development verification code found for this phone number." });
                }

                return Results.Ok(new
                {
                    environment = "Development",
                    phoneNumber = latest.NormalizedPhoneNumber,
                    verificationCode = latest.VerificationCode,
                    purpose = latest.Purpose.ToString(),
                    createdUtc = latest.CreatedUtc,
                    expiresUtc = latest.ExpiresUtc
                });
            });
        }
    }

    private static bool IsAuthorizedInternalCaller(HttpContext http, PhoneVerificationOptions opts)
    {
        if (string.IsNullOrWhiteSpace(opts.InternalAuthSecret))
        {
            return false;
        }

        if (!http.Request.Headers.TryGetValue("X-Skilite-Internal-Auth", out var provided) ||
            string.IsNullOrWhiteSpace(provided))
        {
            return false;
        }

        var expectedBytes = Encoding.UTF8.GetBytes(opts.InternalAuthSecret);
        var actualBytes = Encoding.UTF8.GetBytes(provided.ToString().Trim());
        return expectedBytes.Length == actualBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }
}
