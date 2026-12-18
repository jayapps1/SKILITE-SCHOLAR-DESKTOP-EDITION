using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using SkiliteScholar.Cloud.Api.Auth;
using SkiliteScholar.Cloud.Application;
using SkiliteScholar.Cloud.Application.Billing;

namespace SkiliteScholar.Cloud.Api;

public static class BillingEndpoints
{
    public sealed record ScheduleDowngradeRequest(Guid TargetPlanDefinitionId);

    public static void MapBillingEndpoints(this RouteGroupBuilder v1)
    {
        var billing = v1.MapGroup("/billing").RequireAuthorization(CloudAuthSchemes.PolicyAuthenticatedCloud);

        billing.MapGet("/dashboard", async (
            HttpContext http,
            ICloudIdentityService identityService,
            ISubscriptionService subscriptions,
            CancellationToken ct) =>
        {
            var accountId = await ResolveAccountIdAsync(http.User, identityService, ct);
            if (!accountId.HasValue) return Results.Unauthorized();
            return Results.Ok(await subscriptions.GetDashboardAsync(accountId.Value, ct));
        });

        billing.MapGet("/plans", async (ISubscriptionService subscriptions, CancellationToken ct) =>
            Results.Ok(await subscriptions.GetActivePlansAsync(ct)));

        billing.MapGet("/credit-packages", async (ISubscriptionService subscriptions, CancellationToken ct) =>
            Results.Ok(await subscriptions.GetActiveCreditPackagesAsync(ct)));

        billing.MapPost("/quote", async (
            HttpContext http,
            CheckoutQuoteRequest request,
            ICloudIdentityService identityService,
            ICheckoutService checkout,
            CancellationToken ct) =>
        {
            var accountId = await ResolveAccountIdAsync(http.User, identityService, ct);
            if (!accountId.HasValue) return Results.Unauthorized();
            return Results.Ok(await checkout.BuildQuoteAsync(accountId.Value, request, ct));
        });

        billing.MapPost("/checkout/initialize", async (
            HttpContext http,
            InitializeCheckoutRequest request,
            ICloudIdentityService identityService,
            ICheckoutService checkout,
            CancellationToken ct) =>
        {
            var accountId = await ResolveAccountIdAsync(http.User, identityService, ct);
            if (!accountId.HasValue) return Results.Unauthorized();
            var result = await checkout.InitializeCheckoutAsync(accountId.Value, request, ct);
            return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
        });

        billing.MapPost("/payments/{reference}/verify", async (
            string reference,
            HttpContext http,
            ICloudIdentityService identityService,
            IPaymentVerificationService verification,
            CancellationToken ct) =>
        {
            var accountId = await ResolveAccountIdAsync(http.User, identityService, ct);
            if (!accountId.HasValue) return Results.Unauthorized();
            var result = await verification.VerifyAndFulfilAsync(accountId.Value, reference, ct);
            return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
        });

        billing.MapPost("/subscription/downgrade", async (
            HttpContext http,
            ScheduleDowngradeRequest request,
            ICloudIdentityService identityService,
            ISubscriptionService subscriptions,
            CancellationToken ct) =>
        {
            var accountId = await ResolveAccountIdAsync(http.User, identityService, ct);
            if (!accountId.HasValue) return Results.Unauthorized();
            return Results.Ok(await subscriptions.ScheduleDowngradeAsync(accountId.Value, request.TargetPlanDefinitionId, ct));
        });

        billing.MapPost("/subscription/cancel", async (
            HttpContext http,
            ICloudIdentityService identityService,
            ISubscriptionService subscriptions,
            CancellationToken ct) =>
        {
            var accountId = await ResolveAccountIdAsync(http.User, identityService, ct);
            if (!accountId.HasValue) return Results.Unauthorized();
            return Results.Ok(await subscriptions.CancelAtPeriodEndAsync(accountId.Value, ct));
        });

        billing.MapPost("/subscription/reactivate", async (
            HttpContext http,
            ICloudIdentityService identityService,
            ISubscriptionService subscriptions,
            CancellationToken ct) =>
        {
            var accountId = await ResolveAccountIdAsync(http.User, identityService, ct);
            if (!accountId.HasValue) return Results.Unauthorized();
            return Results.Ok(await subscriptions.ReactivateSubscriptionAsync(accountId.Value, ct));
        });

        billing.MapGet("/invoices/{invoiceId:guid}/receipt", async (
            Guid invoiceId,
            HttpContext http,
            ICloudIdentityService identityService,
            IInvoiceService invoices,
            CancellationToken ct) =>
        {
            var accountId = await ResolveAccountIdAsync(http.User, identityService, ct);
            if (!accountId.HasValue) return Results.Unauthorized();
            var receipt = await invoices.RenderDownloadableReceiptAsync(accountId.Value, invoiceId, ct);
            if (receipt is null) return Results.NotFound();
            return Results.Text(receipt.Value.Content, "text/plain; charset=utf-8");
        });

        // Hosted checkout return landing page (NEVER activates subscription on redirect alone!)
        v1.MapGet("/billing/checkout/complete", () => Results.Content(
            "<html><body style='font-family:Segoe UI,sans-serif;padding:24px'><h2>Checkout Submitted</h2>" +
            "<p>Return to Skilite Scholar Desktop and click <b>Verify Payment / Refresh Subscription</b>. " +
            "Your subscription or credits activate only after server-side Paystack verification.</p></body></html>",
            "text/html; charset=utf-8"));

        // Paystack Webhook endpoint: validates exact raw body bytes against HMAC-SHA512 X-Paystack-Signature.
        v1.MapPost("/webhooks/paystack", async (
            HttpContext http,
            IPaymentVerificationService verification,
            CancellationToken ct) =>
        {
            using var ms = new MemoryStream();
            await http.Request.Body.CopyToAsync(ms, ct);
            var rawBytes = ms.ToArray();
            var signature = http.Request.Headers["X-Paystack-Signature"].FirstOrDefault();

            var outcome = await verification.ProcessWebhookAsync(rawBytes, signature, ct);
            if (!outcome.Succeeded && outcome.Message.Contains("signature", StringComparison.OrdinalIgnoreCase))
            {
                return Results.Unauthorized();
            }

            return Results.Ok(outcome);
        });
    }

    private static async Task<Guid?> ResolveAccountIdAsync(ClaimsPrincipal user, ICloudIdentityService identityService, CancellationToken ct)
    {
        if (Guid.TryParse(user.FindFirstValue(CloudClaimTypes.AccountId), out var accountId))
        {
            return accountId;
        }

        var subClaim = user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier);
        var sub = subClaim?.Value;
        var iss = user.FindFirstValue("iss") ?? subClaim?.Issuer;
        if (string.IsNullOrWhiteSpace(iss)
            || string.Equals(iss, ClaimsIdentity.DefaultIssuer, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(sub))
        {
            return null;
        }

        var profile = await identityService.EnsureAccountForVerifiedIdentityAsync(
            new VerifiedOnlineIdentity(iss, sub, user.FindFirstValue("email"), user.FindFirstValue("name")), ct);
        return profile.CloudAccountId;
    }
}
