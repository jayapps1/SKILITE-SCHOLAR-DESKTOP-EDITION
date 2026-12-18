using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using SkiliteScholar.Cloud.Application;
using SkiliteScholar.Cloud.Application.Billing;
using SkiliteScholar.Cloud.Domain;
using SkiliteScholar.Cloud.Domain.Billing;
using SkiliteScholar.Cloud.Infrastructure.Billing;
using SkiliteScholar.Cloud.Infrastructure.Persistence;

namespace SkiliteScholar.Cloud.Tests;

public sealed class BillingAndCreditsTests
{
    private const string TestSigningKey = "skilite-cloud-billing-test-signing-key-32-chars!!";
    private const string TestIssuer = "https://test-oidc.skilite.local";
    private const string TestAudience = "skilite-scholar-cloud-api";
    private const string TestPaystackSecret = "sk_test_mock_secret_only_for_unit_tests";

    private sealed class BillingApiFactory : WebApplicationFactory<Program>
    {
        private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"skilite_billing_test_{Guid.NewGuid():N}.db");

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
            builder.UseSetting("CloudGateway:GrantDevTestManagedAiEntitlement", "false");
            builder.UseSetting("Paystack:SecretKey", TestPaystackSecret);
            builder.UseSetting("Paystack:UseMockGateway", "true");
            builder.UseSetting("Paystack:IsTestMode", "true");
            builder.UseSetting("Paystack:ApplyGhanaStandardTaxes", "true");
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            try { if (File.Exists(_dbPath)) File.Delete(_dbPath); } catch { }
        }
    }

    private sealed class ControllableClock(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
        public override DateTimeOffset GetUtcNow() => _now;
    }

    private static string MintJwt(string sub, string email, string name)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestSigningKey));
        var token = new JwtSecurityToken(
            issuer: TestIssuer,
            audience: TestAudience,
            claims: [new Claim("sub", sub), new Claim("email", email), new Claim("name", name)],
            notBefore: DateTime.UtcNow.AddMinutes(-1),
            expires: DateTime.UtcNow.AddMinutes(30),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static string ComputePaystackSignature(byte[] rawBody, string secret)
    {
        var hash = HMACSHA512.HashData(Encoding.UTF8.GetBytes(secret), rawBody);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static async Task<LinkDesktopDeviceResponse> LinkUserAsync(HttpClient client, string sub, string email, string name)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/account/devices/link")
        {
            Content = JsonContent.Create(new LinkDesktopDeviceRequest("Test PC", $"fp-{sub}"))
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", MintJwt(sub, email, name));
        var resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        return (await resp.Content.ReadFromJsonAsync<LinkDesktopDeviceResponse>())!;
    }

    [Fact]
    public async Task TaxCalculation_HandlesExclusiveInclusiveExemptAndDeterministicRounding()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"skilite_tax_{Guid.NewGuid():N}.db");
        try
        {
            var opts = new DbContextOptionsBuilder<CloudDbContext>().UseSqlite($"Data Source={dbPath}").Options;
            await using var db = new CloudDbContext(opts);
            await db.Database.EnsureCreatedAsync();

            var now = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
            db.TaxRuleDefinitions.AddRange(
                new TaxRuleDefinition { Id = Guid.NewGuid(), Code = "NHIL", Name = "NHIL", RatePercent = 2.5m, IsGovernmentTax = true, EffectiveFromUtc = now.AddYears(-1), IsActive = true, DisplayOrder = 1 },
                new TaxRuleDefinition { Id = Guid.NewGuid(), Code = "GETFUND", Name = "GETFund", RatePercent = 2.5m, IsGovernmentTax = true, EffectiveFromUtc = now.AddYears(-1), IsActive = true, DisplayOrder = 2 },
                new TaxRuleDefinition { Id = Guid.NewGuid(), Code = "VAT", Name = "VAT", RatePercent = 15.0m, IsGovernmentTax = true, EffectiveFromUtc = now.AddYears(-1), IsActive = true, DisplayOrder = 3 });
            await db.SaveChangesAsync();

            var svc = new TaxCalculationService(db, Options.Create(new PaystackOptions { DefaultTaxMode = TaxPricingMode.TaxExclusive }));

            // GHS 45.00 = 4500 pesewas -> 2.5% (113) + 2.5% (113) + 15% (675) = 901 pesewas tax, 5401 total
            var excl = await svc.CalculateAsync(4500, "GHS", now, TaxPricingMode.TaxExclusive);
            Assert.Equal(4500, excl.BasePricePesewas);
            Assert.Equal(901, excl.TotalTaxPesewas);
            Assert.Equal(5401, excl.TotalPayablePesewas);
            Assert.Equal(3, excl.TaxLines.Count);

            // TaxInclusive: Base + Tax must reconcile to exact input total
            var incl = await svc.CalculateAsync(5400, "GHS", now, TaxPricingMode.TaxInclusive);
            Assert.Equal(5400, incl.TotalPayablePesewas);
            Assert.Equal(incl.TotalPayablePesewas, incl.BasePricePesewas + incl.TotalTaxPesewas);

            // TaxExempt: zero tax
            var exempt = await svc.CalculateAsync(4500, "GHS", now, TaxPricingMode.TaxExempt);
            Assert.Equal(0, exempt.TotalTaxPesewas);
            Assert.Equal(4500, exempt.TotalPayablePesewas);
        }
        finally
        {
            try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
        }
    }

    [Fact]
    public async Task PaystackWebhookCheckoutLifecycle_EnforcesSignatureIdempotencyCreditsInvoicesAndIsolation()
    {
        using var factory = new BillingApiFactory();
        using var client = factory.CreateClient();

        var userA = await LinkUserAsync(client, "bill-A", "a@uni.edu", "Researcher A");
        var userB = await LinkUserAsync(client, "bill-B", "b@uni.edu", "Researcher B");

        // 1. Fetch dashboard (Starter free)
        using var dashReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/billing/dashboard");
        dashReq.Headers.Add("X-Skilite-Device-Token", userA.DeviceSessionToken);
        var dash = await (await client.SendAsync(dashReq)).Content.ReadFromJsonAsync<SubscriptionDashboardDto>();
        Assert.NotNull(dash);
        Assert.Equal(CloudPlanTier.Starter, dash!.Subscription.PlanTier);
        var companion = dash.AvailablePlans.First(p => p.Tier == CloudPlanTier.Companion);
        var starter = dash.AvailablePlans.First(p => p.Tier == CloudPlanTier.Starter);

        // 2. Initialize Paystack test checkout for Companion
        using var initReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/billing/checkout/initialize")
        {
            Content = JsonContent.Create(new InitializeCheckoutRequest(PaymentPurpose.SubscriptionUpgrade, "a@uni.edu", companion.PlanDefinitionId))
        };
        initReq.Headers.Add("X-Skilite-Device-Token", userA.DeviceSessionToken);
        var initResp = await client.SendAsync(initReq);
        Assert.Equal(HttpStatusCode.OK, initResp.StatusCode);
        var init = (await initResp.Content.ReadFromJsonAsync<InitializeCheckoutResponse>())!;
        Assert.True(init.Succeeded);
        Assert.Equal("test", init.EnvironmentMode);

        // 3. Invalid webhook signature MUST be rejected (401)
        var webhookPayload = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            @event = "charge.success",
            data = new { id = 99001, reference = init.Reference, status = "success" }
        }));
        using var badHook = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/paystack")
        {
            Content = new ByteArrayContent(webhookPayload)
        };
        badHook.Headers.Add("X-Paystack-Signature", "deadbeef_invalid_signature");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(badHook)).StatusCode);

        // 4. Valid HMAC-SHA512 webhook activates Companion, allocates credits, and creates immutable invoice
        var validSig = ComputePaystackSignature(webhookPayload, TestPaystackSecret);
        using var goodHook = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/paystack")
        {
            Content = new ByteArrayContent(webhookPayload)
        };
        goodHook.Headers.Add("X-Paystack-Signature", validSig);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(goodHook)).StatusCode);

        // 5. Duplicate webhook replay must NOT double-allocate credits!
        using var dupHook = new HttpRequestMessage(HttpMethod.Post, "/api/v1/webhooks/paystack")
        {
            Content = new ByteArrayContent(webhookPayload)
        };
        dupHook.Headers.Add("X-Paystack-Signature", validSig);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(dupHook)).StatusCode);

        // Verify Companion active, exact 1x credits (500), and 1 immutable invoice
        using var dashReq2 = new HttpRequestMessage(HttpMethod.Get, "/api/v1/billing/dashboard");
        dashReq2.Headers.Add("X-Skilite-Device-Token", userA.DeviceSessionToken);
        var dash2 = (await (await client.SendAsync(dashReq2)).Content.ReadFromJsonAsync<SubscriptionDashboardDto>())!;
        Assert.Equal(CloudPlanTier.Companion, dash2.Subscription.PlanTier);
        Assert.Equal(SubscriptionStatus.Active, dash2.Subscription.Status);
        Assert.Equal(500, dash2.Credits.SubscriptionRemainingCredits);
        Assert.Single(dash2.RecentInvoices);

        // 6. Cross-account isolation: User B cannot download User A's receipt or verify User A's payment
        var invId = dash2.RecentInvoices[0].Id;
        using var crossReceipt = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/billing/invoices/{invId:D}/receipt");
        crossReceipt.Headers.Add("X-Skilite-Device-Token", userB.DeviceSessionToken);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(crossReceipt)).StatusCode);

        // User A can download their own receipt
        using var ownReceipt = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/billing/invoices/{invId:D}/receipt");
        ownReceipt.Headers.Add("X-Skilite-Device-Token", userA.DeviceSessionToken);
        var receiptResp = await client.SendAsync(ownReceipt);
        Assert.Equal(HttpStatusCode.OK, receiptResp.StatusCode);
        Assert.Contains(init.Reference, await receiptResp.Content.ReadAsStringAsync());

        // 7. Buy additional credit package (separate Purchased bucket)
        var pack = dash2.AvailableCreditPackages.First();
        using var packInitReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/billing/checkout/initialize")
        {
            Content = JsonContent.Create(new InitializeCheckoutRequest(PaymentPurpose.CreditPackagePurchase, "a@uni.edu", CreditPackageId: pack.PackageId))
        };
        packInitReq.Headers.Add("X-Skilite-Device-Token", userA.DeviceSessionToken);
        var packInit = (await (await client.SendAsync(packInitReq)).Content.ReadFromJsonAsync<InitializeCheckoutResponse>())!;

        using var packVerifyReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/billing/payments/{packInit.Reference}/verify");
        packVerifyReq.Headers.Add("X-Skilite-Device-Token", userA.DeviceSessionToken);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(packVerifyReq)).StatusCode);

        using var dashReq3 = new HttpRequestMessage(HttpMethod.Get, "/api/v1/billing/dashboard");
        dashReq3.Headers.Add("X-Skilite-Device-Token", userA.DeviceSessionToken);
        var dash3 = (await (await client.SendAsync(dashReq3)).Content.ReadFromJsonAsync<SubscriptionDashboardDto>())!;
        Assert.Equal(pack.CreditAmount, dash3.Credits.PurchasedRemainingCredits);

        // 8. Cancel at period end & Reactivate
        using var cancelReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/billing/subscription/cancel");
        cancelReq.Headers.Add("X-Skilite-Device-Token", userA.DeviceSessionToken);
        var cancelled = (await (await client.SendAsync(cancelReq)).Content.ReadFromJsonAsync<AccountSubscriptionDto>())!;
        Assert.Equal(SubscriptionStatus.CancelAtPeriodEnd, cancelled.Status);

        using var reactReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/billing/subscription/reactivate");
        reactReq.Headers.Add("X-Skilite-Device-Token", userA.DeviceSessionToken);
        var reactivated = (await (await client.SendAsync(reactReq)).Content.ReadFromJsonAsync<AccountSubscriptionDto>())!;
        Assert.Equal(SubscriptionStatus.Active, reactivated.Status);

        // 9. Schedule downgrade to Starter
        using var downReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/billing/subscription/downgrade")
        {
            Content = JsonContent.Create(new { targetPlanDefinitionId = starter.PlanDefinitionId })
        };
        downReq.Headers.Add("X-Skilite-Device-Token", userA.DeviceSessionToken);
        var downgraded = (await (await client.SendAsync(downReq)).Content.ReadFromJsonAsync<AccountSubscriptionDto>())!;
        Assert.Equal(starter.PlanDefinitionId, downgraded.ScheduledPlanDefinitionId);
    }

    [Fact]
    public async Task PaymentVerification_RejectsTamperedAmountWithoutGrantingPaidAccess()
    {
        using var factory = new BillingApiFactory();
        using var client = factory.CreateClient();

        var user = await LinkUserAsync(client, "tamper-1", "t@uni.edu", "Tamper Test");
        using var plansReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/billing/plans");
        plansReq.Headers.Add("X-Skilite-Device-Token", user.DeviceSessionToken);
        var plans = (await (await client.SendAsync(plansReq)).Content.ReadFromJsonAsync<List<SubscriptionPlanDto>>())!;
        var companion = plans.First(p => p.Tier == CloudPlanTier.Companion);

        using var initReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/billing/checkout/initialize")
        {
            Content = JsonContent.Create(new InitializeCheckoutRequest(PaymentPurpose.SubscriptionUpgrade, "t@uni.edu", companion.PlanDefinitionId))
        };
        initReq.Headers.Add("X-Skilite-Device-Token", user.DeviceSessionToken);
        var init = (await (await client.SendAsync(initReq)).Content.ReadFromJsonAsync<InitializeCheckoutResponse>())!;

        // Simulate Paystack reporting a mismatched (underpaid) amount of 100 pesewas
        var mockGw = factory.Services.GetRequiredService<MockPaystackPaymentGateway>();
        mockGw.SetSimulatedOutcome(init.Reference, "success", amountPesewas: 100, currency: "GHS", envMode: "test");

        using var verReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/billing/payments/{init.Reference}/verify");
        verReq.Headers.Add("X-Skilite-Device-Token", user.DeviceSessionToken);
        var verResp = await client.SendAsync(verReq);
        Assert.Equal(HttpStatusCode.BadRequest, verResp.StatusCode);

        // Verify account remains on Starter with 0 credits
        using var dashReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/billing/dashboard");
        dashReq.Headers.Add("X-Skilite-Device-Token", user.DeviceSessionToken);
        var dash = (await (await client.SendAsync(dashReq)).Content.ReadFromJsonAsync<SubscriptionDashboardDto>())!;
        Assert.Equal(CloudPlanTier.Starter, dash.Subscription.PlanTier);
        Assert.Equal(0, dash.Credits.TotalAvailableCredits);
    }

    [Fact]
    public async Task CreditLedger_PreventsConcurrentOverspendingReconcilesAndExpiresMonthlyCredits()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"skilite_ledger_{Guid.NewGuid():N}.db");
        try
        {
            var clock = new ControllableClock(new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));
            var opts = new DbContextOptionsBuilder<CloudDbContext>().UseSqlite($"Data Source={dbPath}").Options;
            await using (var setup = new CloudDbContext(opts))
            {
                await setup.Database.EnsureCreatedAsync();
                var acct = new CloudAccount { Id = Guid.NewGuid(), IdentityIssuer = TestIssuer, ExternalSubjectId = "ledger-1", CreatedUtc = clock.GetUtcNow().UtcDateTime, UpdatedUtc = clock.GetUtcNow().UtcDateTime };
                setup.CloudAccounts.Add(acct);
                await setup.SaveChangesAsync();

                var ledger = new CreditLedgerService(setup, clock);
                await ledger.AllocateSubscriptionCreditsAsync(acct.Id, 10, "period-2026-06", clock.GetUtcNow().UtcDateTime.AddDays(30));
                await ledger.AllocatePurchasedCreditsAsync(acct.Id, 5, "pay-ref-001", null);

                // Concurrent spending prevention: 6 parallel tasks each attempting to reserve 4 credits from 15 total -> at most 3 can succeed (12 <= 15)!
                var tasks = Enumerable.Range(0, 6).Select(async i =>
                {
                    await using var localDb = new CloudDbContext(opts);
                    var localLedger = new CreditLedgerService(localDb, clock);
                    return await localLedger.ReserveForRequestAsync(acct.Id, $"conc-{i}", 4);
                });
                var results = await Task.WhenAll(tasks);
                Assert.Equal(3, results.Count(r => r.Allowed));
                Assert.Equal(3, results.Count(r => !r.Allowed && r.ErrorCode == "INSUFFICIENT_CREDITS"));

                // Reconcile one reservation (actual 1 credit used -> 3 unused credits released back)
                var firstAllowed = results.First(r => r.Allowed);
                await ledger.ReconcileUsageAsync(acct.Id, firstAllowed, "gpt-4o-mini", ManagedAiOperationType.TextGeneration, 200, 100);
                foreach (var other in results.Where(r => r.Allowed && r.ReservationReferenceKey != firstAllowed.ReservationReferenceKey))
                {
                    await ledger.ReleaseReservationAsync(acct.Id, other);
                }

                var afterReconcile = await ledger.GetBalanceAsync(acct.Id);
                Assert.Equal(9, afterReconcile.SubscriptionRemainingCredits);
                Assert.Equal(5, afterReconcile.PurchasedRemainingCredits);

                // Advance clock past 30-day billing period -> unused 9 monthly credits expire, purchased 5 remain intact!
                clock.Advance(TimeSpan.FromDays(31));
                var afterExpiry = await ledger.GetBalanceAsync(acct.Id);
                Assert.Equal(0, afterExpiry.SubscriptionRemainingCredits);
                Assert.Equal(5, afterExpiry.PurchasedRemainingCredits);
            }
        }
        finally
        {
            try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
        }
    }
}
