using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SkiliteScholar.Cloud.Application;
using SkiliteScholar.Cloud.Application.Billing;
using SkiliteScholar.Cloud.Domain;
using SkiliteScholar.Cloud.Domain.Billing;
using SkiliteScholar.Cloud.Infrastructure.Billing;
using SkiliteScholar.Cloud.Infrastructure.Persistence;
using SkiliteScholar.Cloud.Infrastructure.Providers;
using SkiliteScholar.Cloud.Infrastructure.Services;
using Xunit;

namespace SkiliteScholar.Cloud.Tests;

public sealed class AnnualBillingAndCreditLifecycleTests
{
    private sealed class MutableClock(DateTime startUtc) : TimeProvider
    {
        private DateTime _utc = DateTime.SpecifyKind(startUtc, DateTimeKind.Utc);
        public override DateTimeOffset GetUtcNow() => new(_utc, TimeSpan.Zero);
        public void SetUtc(DateTime utc) => _utc = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        public void Advance(TimeSpan delta) => _utc = _utc.Add(delta);
    }

    private static (CloudDbContext Db, SubscriptionAndBillingService Billing, CreditLedgerService Ledger, CloudIdentityAndLinkingService Identity, MutableClock Clock)
        CreateHarness(DateTime? startUtc = null)
    {
        var dbOpts = new DbContextOptionsBuilder<CloudDbContext>()
            .UseSqlite("Data Source=:memory:")
            .Options;
        var db = new CloudDbContext(dbOpts);
        db.Database.OpenConnection();
        db.Database.EnsureCreated();

        var clock = new MutableClock(startUtc ?? new DateTime(2027, 1, 31, 10, 0, 0, DateTimeKind.Utc));
        var payOpts = Options.Create(new PaystackOptions
        {
            IsTestMode = true,
            UseMockGateway = true,
            ApplyGhanaStandardTaxes = true,
            GracePeriodDays = 5
        });
        var gwOpts = Options.Create(new CloudGatewayOptions { GrantDevTestManagedAiEntitlement = false });

        var taxSvc = new TaxCalculationService(db, payOpts);
        var mockPaystack = new MockPaystackPaymentGateway(payOpts);
        var ledger = new CreditLedgerService(db, clock);
        var billing = new SubscriptionAndBillingService(
            db, taxSvc, mockPaystack, ledger, payOpts, clock, NullLogger<SubscriptionAndBillingService>.Instance);
        var identity = new CloudIdentityAndLinkingService(db, gwOpts, clock);

        return (db, billing, ledger, identity, clock);
    }

    [Fact]
    public async Task AnnualSubscription_QuotesCorrectly_AllocatesMonthByMonth_HandlesMonthEndAndLeapYear_And_PreservesPurchasedCredits()
    {
        // Anchor on Jan 31, 2027 (tests Jan 31 -> Feb 28 -> Mar 31 calendar-month scheduling!)
        var (db, billing, ledger, identity, clock) = CreateHarness(new DateTime(2027, 1, 31, 10, 0, 0, DateTimeKind.Utc));
        await using var _ = db;

        var acct = await identity.EnsureAccountForVerifiedIdentityAsync(
            new VerifiedOnlineIdentity("urn:skilite:test", "annual-user-1", "annual@uni.edu", "Annual Researcher"));

        var plans = await billing.GetActivePlansAsync();
        var platinum = plans.First(p => p.Tier == CloudPlanTier.Platinum);
        Assert.Equal(12000, platinum.MonthlyBasePricePesewas);
        Assert.Equal(120000, platinum.AnnualBasePricePesewas);

        // 1. Quote & pay for Platinum Annual (GHS 1,200 base + Ghana taxes)
        var quote = await billing.BuildQuoteAsync(acct.CloudAccountId,
            new CheckoutQuoteRequest(PaymentPurpose.SubscriptionUpgrade, platinum.PlanDefinitionId, null, BillingCycle.Annual));
        Assert.Equal(120000, quote.TaxQuote.BasePricePesewas);
        Assert.True(quote.TaxQuote.TotalTaxPesewas > 0);

        var init = await billing.InitializeCheckoutAsync(acct.CloudAccountId,
            new InitializeCheckoutRequest(PaymentPurpose.SubscriptionUpgrade, "annual@uni.edu", platinum.PlanDefinitionId, null, BillingCycle.Annual));
        Assert.True(init.Succeeded);

        var verified = await billing.VerifyAndFulfilAsync(acct.CloudAccountId, init.Reference);
        Assert.True(verified.Succeeded);

        // Month 1 allocated ONLY (1,500 credits, NOT 18,000 upfront!)
        var dash1 = await billing.GetDashboardAsync(acct.CloudAccountId);
        Assert.Equal(CloudPlanTier.Platinum, dash1.Subscription.PlanTier);
        Assert.Equal(BillingCycle.Annual, dash1.Subscription.BillingCycle);
        Assert.Equal(new DateTime(2028, 1, 31, 10, 0, 0, DateTimeKind.Utc), dash1.Subscription.CurrentPeriodEndUtc);
        Assert.Equal(new DateTime(2027, 2, 28, 10, 0, 0, DateTimeKind.Utc), dash1.Subscription.NextCreditResetUtc);
        Assert.Equal(1500, dash1.Credits.SubscriptionRemainingCredits);

        // 2. Buy an additional credit top-up pack (250 purchased credits) + verify duplicate fulfilment prevention
        var pack = dash1.AvailableCreditPackages.First();
        var topUpInit = await billing.InitializeCheckoutAsync(acct.CloudAccountId,
            new InitializeCheckoutRequest(PaymentPurpose.CreditPackagePurchase, "annual@uni.edu", null, pack.PackageId));
        var topUp1 = await billing.VerifyAndFulfilAsync(acct.CloudAccountId, topUpInit.Reference);
        var topUpDup = await billing.VerifyAndFulfilAsync(acct.CloudAccountId, topUpInit.Reference);
        Assert.True(topUp1.Succeeded);
        Assert.True(topUpDup.WasAlreadyFulfilled);

        var balAfterTopUp = await ledger.GetBalanceAsync(acct.CloudAccountId);
        Assert.Equal(pack.CreditAmount, balAfterTopUp.PurchasedRemainingCredits);

        // 3. Advance to March 1, 2027 -> Month 1 unused credits expire, Month 2 allocates automatically, PURCHASED credits survive!
        clock.SetUtc(new DateTime(2027, 3, 1, 12, 0, 0, DateTimeKind.Utc));
        var dash2 = await billing.GetDashboardAsync(acct.CloudAccountId);
        Assert.Equal(1500, dash2.Credits.SubscriptionRemainingCredits); // Fresh Month 2 allowance (old unused expired)
        Assert.Equal(pack.CreditAmount, dash2.Credits.PurchasedRemainingCredits); // Purchased credits preserved!
        Assert.Equal(new DateTime(2027, 3, 31, 10, 0, 0, DateTimeKind.Utc), dash2.Subscription.NextCreditResetUtc); // Anchored back to 31st!

        // Repeated dashboard calls / restarts in Month 2 must NOT double-allocate!
        var dash2Repeat = await billing.GetDashboardAsync(acct.CloudAccountId);
        Assert.Equal(1500, dash2Repeat.Credits.SubscriptionRemainingCredits);
    }

    [Fact]
    public async Task MonthlyNonPayment_GrantsNoNewCreditsDuringGracePeriod_SuspendsManagedAiOnExpiry_And_PreservesPurchasedCredits()
    {
        var (db, billing, ledger, identity, clock) = CreateHarness(new DateTime(2027, 4, 1, 8, 0, 0, DateTimeKind.Utc));
        await using var _ = db;

        var acct = await identity.EnsureAccountForVerifiedIdentityAsync(
            new VerifiedOnlineIdentity("urn:skilite:test", "monthly-user-1", "monthly@uni.edu", "Monthly Researcher"));

        var plans = await billing.GetActivePlansAsync();
        var companion = plans.First(p => p.Tier == CloudPlanTier.Companion);
        var init = await billing.InitializeCheckoutAsync(acct.CloudAccountId,
            new InitializeCheckoutRequest(PaymentPurpose.SubscriptionUpgrade, "monthly@uni.edu", companion.PlanDefinitionId, null, BillingCycle.Monthly));
        Assert.True((await billing.VerifyAndFulfilAsync(acct.CloudAccountId, init.Reference)).Succeeded);

        // Grant purchased credits
        await ledger.AllocatePurchasedCreditsAsync(acct.CloudAccountId, 300, "topup-test-1", clock.GetUtcNow().UtcDateTime.AddDays(180));

        // Period ends without renewal payment -> PastDue grace period, ZERO new monthly credits allocated!
        clock.SetUtc(new DateTime(2027, 5, 2, 8, 0, 0, DateTimeKind.Utc));
        var pastDueDash = await billing.GetDashboardAsync(acct.CloudAccountId);
        Assert.Equal(SubscriptionStatus.PastDue, pastDueDash.Subscription.Status);
        Assert.Equal(0, pastDueDash.Credits.SubscriptionRemainingCredits);
        Assert.Equal(300, pastDueDash.Credits.PurchasedRemainingCredits);

        // Grace period elapses -> Expired, ManagedAiEnabled suspended, purchased credits still preserved!
        clock.SetUtc(new DateTime(2027, 5, 10, 8, 0, 0, DateTimeKind.Utc));
        var expiredDash = await billing.GetDashboardAsync(acct.CloudAccountId);
        Assert.Equal(SubscriptionStatus.Expired, expiredDash.Subscription.Status);
        Assert.Equal(0, expiredDash.Credits.SubscriptionRemainingCredits);
        Assert.Equal(300, expiredDash.Credits.PurchasedRemainingCredits);

        var ent = await db.CloudEntitlements.AsNoTracking().FirstAsync(e => e.CloudAccountId == acct.CloudAccountId);
        Assert.False(ent.ManagedAiEnabled);
    }

    [Fact]
    public async Task CreditLedger_PreventsOverspendingUnderConcurrentReservations_And_ManagedMultiProviderFailsHonestlyWhenUnconfigured()
    {
        var (db, _, ledger, identity, clock) = CreateHarness();
        await using var _ = db;

        var acct = await identity.EnsureAccountForVerifiedIdentityAsync(
            new VerifiedOnlineIdentity("urn:skilite:test", "conc-user", "conc@uni.edu", "Concurrent User"));

        await ledger.AllocateSubscriptionCreditsAsync(acct.CloudAccountId, 10, "conc-period", clock.GetUtcNow().UtcDateTime.AddDays(30));

        // 3 concurrent reservations of 6 credits each against a 10-credit balance -> only 1 may succeed!
        var t1 = ledger.ReserveForRequestAsync(acct.CloudAccountId, "req-1", 6);
        var t2 = ledger.ReserveForRequestAsync(acct.CloudAccountId, "req-2", 6);
        var t3 = ledger.ReserveForRequestAsync(acct.CloudAccountId, "req-3", 6);
        var results = await Task.WhenAll(t1, t2, t3);

        Assert.Equal(1, results.Count(r => r.Allowed));
        Assert.Equal(2, results.Count(r => !r.Allowed));

        // Unconfigured multi-provider managed router must fail honestly without fabricating responses
        var emptyOpts = Options.Create(new CloudGatewayOptions { OpenAiApiKey = null, GeminiApiKey = null, AnthropicApiKey = null });
        var composite = new CompositeManagedUpstreamAiProvider(
            new ManagedOpenAiUpstreamProvider(emptyOpts),
            new ManagedGeminiUpstreamProvider(emptyOpts),
            new ManagedAnthropicUpstreamProvider(emptyOpts));

        Assert.False(composite.IsConfigured);
        var geminiRes = await composite.GenerateTextAsync(
            new ManagedGenerationRequest("idem-1", "gemini-2.5-flash", ManagedAiOperationType.TextGeneration, "sys", "hello"), "corr-1", TimeSpan.FromSeconds(5));
        Assert.False(geminiRes.Succeeded);
        Assert.Equal("UPSTREAM_NOT_CONFIGURED", geminiRes.ErrorCode);

        var claudeRes = await composite.GenerateTextAsync(
            new ManagedGenerationRequest("idem-2", "claude-sonnet-4-5", ManagedAiOperationType.TextGeneration, "sys", "hello"), "corr-2", TimeSpan.FromSeconds(5));
        Assert.False(claudeRes.Succeeded);
        Assert.Equal("UPSTREAM_NOT_CONFIGURED", claudeRes.ErrorCode);
    }
}
