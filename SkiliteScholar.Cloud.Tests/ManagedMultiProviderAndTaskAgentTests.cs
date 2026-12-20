using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SkiliteScholar.Cloud.Application;
using SkiliteScholar.Cloud.Application.Billing;
using SkiliteScholar.Cloud.Domain;
using SkiliteScholar.Cloud.Domain.Billing;
using SkiliteScholar.Cloud.Infrastructure;
using SkiliteScholar.Cloud.Infrastructure.Billing;
using SkiliteScholar.Cloud.Infrastructure.Persistence;
using SkiliteScholar.Cloud.Infrastructure.Providers;
using SkiliteScholar.Cloud.Infrastructure.Services;
using Xunit;

namespace SkiliteScholar.Cloud.Tests;

public sealed class ManagedMultiProviderAndTaskAgentTests
{
    private sealed class MutableClock(DateTime startUtc) : TimeProvider
    {
        private DateTime _utc = DateTime.SpecifyKind(startUtc, DateTimeKind.Utc);
        public override DateTimeOffset GetUtcNow() => new(_utc, TimeSpan.Zero);
        public void Advance(TimeSpan delta) => _utc = _utc.Add(delta);
    }

    private sealed class DeterministicUpstream : IManagedUpstreamAiProvider
    {
        public string ProviderName => "ManagedMultiProvider";
        public bool IsConfigured => true;
        public List<string> ExecutedModels { get; } = [];
        public bool ShouldFailNext { get; set; }

        public Task<ManagedGenerationResponse> GenerateTextAsync(
            ManagedGenerationRequest request, string correlationId, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            ExecutedModels.Add(request.ModelId);
            if (ShouldFailNext)
            {
                ShouldFailNext = false;
                return Task.FromResult(new ManagedGenerationResponse(false, correlationId, string.Empty, request.ModelId, 0, 0, 0, null, 5, false, "UPSTREAM_ERROR", "Simulated upstream error."));
            }

            return Task.FromResult(new ManagedGenerationResponse(true, correlationId, $"Managed output from {request.ModelId}", request.ModelId, 200, 120, 320, 0.001m, 15, false, null, null));
        }

        public Task<ManagedEmbeddingResponse> GenerateEmbeddingsAsync(
            ManagedEmbeddingRequest request, string correlationId, TimeSpan timeout, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ManagedEmbeddingResponse(true, correlationId, [[0.2f, 0.8f]], 2, request.ModelId, 16, 0.0001m, 8, false, null, null));
    }

    [Fact]
    public async Task VerifiedPaymentActivatesManagedAi_RoutesTaskAgentsByPlanTier_AndSettlesCredits()
    {
        var dbOpts = new DbContextOptionsBuilder<CloudDbContext>().UseSqlite("Data Source=:memory:").Options;
        await using var db = new CloudDbContext(dbOpts);
        await db.Database.OpenConnectionAsync();
        await db.Database.EnsureCreatedAsync();

        var clock = new MutableClock(new DateTime(2027, 3, 1, 10, 0, 0, DateTimeKind.Utc));
        var payOpts = Options.Create(new PaystackOptions { IsTestMode = true, UseMockGateway = true, ApplyGhanaStandardTaxes = true });
        var gwOpts = Options.Create(new CloudGatewayOptions
        {
            UpstreamProvider = "Multi",
            GrantDevTestManagedAiEntitlement = false,
            AllowedGenerationModels = ["deepseek-chat", "gpt-4o-mini", "gpt-4.1-mini", "claude-sonnet-4-5"],
            TaskRoutes = new Dictionary<string, ManagedTaskRouteRule>(StringComparer.OrdinalIgnoreCase)
            {
                ["LiteratureReview"] = new() { DisplayName = "Literature Review Agent", Provider = "DeepSeek", CompanionModelId = "deepseek-chat", PlatinumModelId = "claude-sonnet-4-5", CreditMultiplier = 0.8 },
                ["DiagramDesign"] = new() { DisplayName = "Diagram Design Agent", Provider = "OpenAI", CompanionModelId = "gpt-4o-mini", PlatinumModelId = "gpt-4.1-mini", CreditMultiplier = 1.0 }
            }
        });

        var identity = new CloudIdentityAndLinkingService(db, gwOpts, clock);
        var ledger = new CreditLedgerService(db, clock);
        var tax = new TaxCalculationService(db, payOpts);
        var billing = new SubscriptionAndBillingService(db, tax, new MockPaystackPaymentGateway(payOpts), ledger, payOpts, clock, NullLogger<SubscriptionAndBillingService>.Instance);
        var entitlements = new CloudEntitlementService(db, gwOpts, clock);
        var reservations = new UsageReservationAndLedgerService(db, clock);
        var upstream = new DeterministicUpstream();
        var gateway = new ManagedAiGatewayService(db, entitlements, reservations, ledger, upstream, gwOpts, clock, NullLogger<ManagedAiGatewayService>.Instance);

        var acct = await identity.EnsureAccountForVerifiedIdentityAsync(new VerifiedOnlineIdentity("urn:skilite:test", "sub-paid-1", "scholar@uni.edu", "Paid Scholar"));

        // Before payment: Starter account is denied managed AI
        var deniedBefore = await gateway.GenerateTextAsync(acct.CloudAccountId, null,
            new ManagedGenerationRequest("idem-before", "auto", ManagedAiOperationType.LiteratureReview, "Sys", "Review", TaskKey: "LiteratureReview"), "corr-1");
        Assert.False(deniedBefore.Succeeded);

        // Complete verified Companion checkout (test mode)
        var plans = await billing.GetActivePlansAsync();
        var companion = plans.First(p => p.Tier == CloudPlanTier.Companion);
        var init = await billing.InitializeCheckoutAsync(acct.CloudAccountId,
            new InitializeCheckoutRequest(PaymentPurpose.SubscriptionUpgrade, "scholar@uni.edu", companion.PlanDefinitionId, null, BillingCycle.Monthly));
        var verified = await billing.VerifyAndFulfilAsync(acct.CloudAccountId, init.Reference);
        Assert.True(verified.Succeeded);

        var balanceBefore = await ledger.GetBalanceAsync(acct.CloudAccountId);
        Assert.True(balanceBefore.TotalAvailableCredits > 0);

        // Managed AI executes with "auto" + TaskKey="LiteratureReview" -> resolves Companion's assigned "deepseek-chat" with ONE upstream call!
        var okRes = await gateway.GenerateTextAsync(acct.CloudAccountId, null,
            new ManagedGenerationRequest("idem-lit-1", "auto", ManagedAiOperationType.LiteratureReview, "Sys", "Compare papers", TaskKey: "LiteratureReview"), "corr-2");
        Assert.True(okRes.Succeeded);
        Assert.Equal("deepseek-chat", okRes.ExecutedModelId);
        Assert.Single(upstream.ExecutedModels);

        var balanceAfter = await ledger.GetBalanceAsync(acct.CloudAccountId);
        Assert.True(balanceAfter.TotalAvailableCredits < balanceBefore.TotalAvailableCredits);

        // Failed upstream call releases reservation cleanly (no net credit loss)
        upstream.ShouldFailNext = true;
        var failRes = await gateway.GenerateTextAsync(acct.CloudAccountId, null,
            new ManagedGenerationRequest("idem-fail-1", "auto", ManagedAiOperationType.DiagramDesign, "Sys", "Draw UML", TaskKey: "DiagramDesign"), "corr-3");
        Assert.False(failRes.Succeeded);
        var balanceAfterFail = await ledger.GetBalanceAsync(acct.CloudAccountId);
        Assert.Equal(balanceAfter.TotalAvailableCredits, balanceAfterFail.TotalAvailableCredits);

        // Task routes endpoint reflects operator-configured assignments
        var routes = await gateway.GetTaskRoutesAsync(acct.CloudAccountId);
        Assert.Contains(routes, r => r.TaskKey == "LiteratureReview" && r.AssignedModelId == "deepseek-chat");
    }

    [Fact]
    public async Task CompositeManagedUpstream_NeverRoutesUnrecognizedModelsToOpenAi_AndReportsUnconfiguredHonestly()
    {
        var opts = Options.Create(new CloudGatewayOptions { UpstreamProvider = "Multi" }); // No keys set
        var composite = new CompositeManagedUpstreamAiProvider(
            new ManagedOpenAiUpstreamProvider(opts),
            new ManagedGeminiUpstreamProvider(opts),
            new ManagedAnthropicUpstreamProvider(opts),
            new ManagedDeepSeekUpstreamProvider(opts));

        Assert.False(composite.IsConfigured);

        // Unrecognized model must NOT fall back to OpenAI!
        var unknown = await composite.GenerateTextAsync(
            new ManagedGenerationRequest("k1", "totally-unknown-model-xyz", ManagedAiOperationType.TextGeneration, "Sys", "Hi"),
            "c1", TimeSpan.FromSeconds(10));
        Assert.False(unknown.Succeeded);
        Assert.Equal("UNSUPPORTED_MODEL", unknown.ErrorCode);

        // Known DeepSeek model without server key returns honest UPSTREAM_NOT_CONFIGURED
        var dsUnconfigured = await composite.GenerateTextAsync(
            new ManagedGenerationRequest("k2", "deepseek-chat", ManagedAiOperationType.TextGeneration, "Sys", "Hi"),
            "c2", TimeSpan.FromSeconds(10));
        Assert.False(dsUnconfigured.Succeeded);
        Assert.Equal("UPSTREAM_NOT_CONFIGURED", dsUnconfigured.ErrorCode);
    }

    [Fact]
    public void ProductionEnvironment_PreventsAccidentalFakeUpstreamSelection()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ASPNETCORE_ENVIRONMENT"] = "Production",
                ["CloudGateway:UpstreamProvider"] = "Fake"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddCloudInfrastructure(config);
        using var sp = services.BuildServiceProvider();

        var upstream = sp.GetRequiredService<IManagedUpstreamAiProvider>();
        Assert.IsType<CompositeManagedUpstreamAiProvider>(upstream);
        Assert.False(upstream.IsConfigured);
    }
}
