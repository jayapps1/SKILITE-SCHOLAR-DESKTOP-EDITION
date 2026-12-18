using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SkiliteScholar.Cloud.Application;
using SkiliteScholar.Cloud.Application.Billing;
using SkiliteScholar.Cloud.Domain;
using SkiliteScholar.Cloud.Domain.Billing;
using SkiliteScholar.Cloud.Infrastructure.Persistence;

namespace SkiliteScholar.Cloud.Infrastructure.Billing;

/// <summary>
/// Server-authoritative Subscription, Checkout, Paystack Verification/Webhook, Invoice,
/// and Phase 6G Admin Policy preparation services.
/// </summary>
public sealed class SubscriptionAndBillingService(
    CloudDbContext db,
    ITaxCalculationService taxService,
    IPaymentGateway paymentGateway,
    ICreditLedgerService creditLedger,
    IOptions<PaystackOptions> paystackOptions,
    TimeProvider timeProvider,
    ILogger<SubscriptionAndBillingService> logger)
    : ISubscriptionService, ICheckoutService, IPaymentVerificationService, IInvoiceService, IAdminCommercialPolicyContract
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public async Task EnsureSeedDataAsync(CancellationToken ct = default)
    {
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        if (!await db.SubscriptionPlanDefinitions.AnyAsync(ct).ConfigureAwait(false))
        {
            db.SubscriptionPlanDefinitions.AddRange(
                new SubscriptionPlanDefinition
                {
                    Id = Guid.Parse("11111111-1111-1111-1111-111111111101"),
                    PlanCode = "starter",
                    Version = 1,
                    Tier = CloudPlanTier.Starter,
                    Name = "Starter",
                    Description = "Free offline-first research desktop with Personal API key support.",
                    Currency = "GHS",
                    MonthlyBasePricePesewas = 0,
                    AnnualBasePricePesewas = null,
                    MonthlyCreditAllowance = 0,
                    AllowedModelsCsv = string.Empty,
                    DailyRequestLimit = 0,
                    MaxTokensPerRequest = 4096,
                    FutureCloudStorageGb = 0,
                    PrioritySupport = false,
                    IsActive = true,
                    EffectiveFromUtc = utcNow.AddDays(-1),
                    CreatedUtc = utcNow
                },
                new SubscriptionPlanDefinition
                {
                    Id = Guid.Parse("11111111-1111-1111-1111-111111111102"),
                    PlanCode = "companion",
                    Version = 1,
                    Tier = CloudPlanTier.Companion,
                    Name = "Companion",
                    Description = "Managed Skilite Cloud AI gateway with configurable monthly credit allowance and proposed 10 GB future cloud storage.",
                    Currency = "GHS",
                    MonthlyBasePricePesewas = 4500,  // Proposed base price: GHS 45.00/month
                    AnnualBasePricePesewas = 45000,  // Proposed annual price: GHS 450.00/year (saves GHS 90.00)
                    MonthlyCreditAllowance = 500,    // Configurable default; adjustable in backend
                    AllowedModelsCsv = "gpt-4o-mini,text-embedding-3-small",
                    DailyRequestLimit = 200,
                    MaxTokensPerRequest = 4096,
                    FutureCloudStorageGb = 10,
                    PrioritySupport = false,
                    IsActive = true,
                    EffectiveFromUtc = utcNow.AddDays(-1),
                    CreatedUtc = utcNow
                },
                new SubscriptionPlanDefinition
                {
                    Id = Guid.Parse("11111111-1111-1111-1111-111111111103"),
                    PlanCode = "platinum",
                    Version = 1,
                    Tier = CloudPlanTier.Platinum,
                    Name = "Platinum",
                    Description = "Higher configurable AI credit allowance, advanced managed models, priority support, and proposed 50 GB future cloud storage.",
                    Currency = "GHS",
                    MonthlyBasePricePesewas = 12000,  // Proposed base price: GHS 120.00/month
                    AnnualBasePricePesewas = 120000,  // Proposed annual price: GHS 1,200.00/year (saves GHS 240.00)
                    MonthlyCreditAllowance = 1500,    // Configurable default
                    AllowedModelsCsv = "gpt-4o-mini,gpt-4.1-mini,text-embedding-3-small",
                    DailyRequestLimit = 600,
                    MaxTokensPerRequest = 8192,
                    FutureCloudStorageGb = 50,
                    PrioritySupport = true,
                    IsActive = true,
                    EffectiveFromUtc = utcNow.AddDays(-1),
                    CreatedUtc = utcNow
                });
        }

        if (!await db.TaxRuleDefinitions.AnyAsync(ct).ConfigureAwait(false) && paystackOptions.Value.ApplyGhanaStandardTaxes)
        {
            // Configurable Ghana standard-rate statutory tax components (subject to actual registration status).
            db.TaxRuleDefinitions.AddRange(
                new TaxRuleDefinition { Id = Guid.NewGuid(), Code = "NHIL", Name = "National Health Insurance Levy (NHIL)", RatePercent = 2.5m, IsGovernmentTax = true, PricingMode = TaxPricingMode.TaxExclusive, EffectiveFromUtc = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), IsActive = true, DisplayOrder = 1 },
                new TaxRuleDefinition { Id = Guid.NewGuid(), Code = "GETFUND", Name = "GETFund Levy", RatePercent = 2.5m, IsGovernmentTax = true, PricingMode = TaxPricingMode.TaxExclusive, EffectiveFromUtc = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), IsActive = true, DisplayOrder = 2 },
                new TaxRuleDefinition { Id = Guid.NewGuid(), Code = "VAT", Name = "Value Added Tax (VAT)", RatePercent = 15.0m, IsGovernmentTax = true, PricingMode = TaxPricingMode.TaxExclusive, EffectiveFromUtc = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), IsActive = true, DisplayOrder = 3 });
        }

        if (!await db.CreditPackageDefinitions.AnyAsync(ct).ConfigureAwait(false))
        {
            // Sample configurable credit packages for test mode (marked configurable; prices/quantities adjustable by admin in Phase 6G).
            db.CreditPackageDefinitions.AddRange(
                new CreditPackageDefinition
                {
                    Id = Guid.Parse("22222222-2222-2222-2222-222222222201"),
                    PackageCode = "credits-pack-s",
                    Name = "Add-On Credits Pack (Configurable S)",
                    Description = "Configurable additional managed AI credits for paid subscribers.",
                    Currency = "GHS",
                    BasePricePesewas = 2000,
                    CreditAmount = 250,
                    ExpirationDays = 180,
                    IsActive = true,
                    CreatedUtc = utcNow
                },
                new CreditPackageDefinition
                {
                    Id = Guid.Parse("22222222-2222-2222-2222-222222222202"),
                    PackageCode = "credits-pack-m",
                    Name = "Add-On Credits Pack (Configurable M)",
                    Description = "Configurable larger add-on managed AI credit bundle for paid subscribers.",
                    Currency = "GHS",
                    BasePricePesewas = 5000,
                    CreditAmount = 700,
                    ExpirationDays = 180,
                    IsActive = true,
                    CreatedUtc = utcNow
                });
        }

        if (!await db.ModelCreditRates.AnyAsync(ct).ConfigureAwait(false))
        {
            db.ModelCreditRates.AddRange(
                new ModelCreditRate { Id = Guid.NewGuid(), ModelId = "gpt-4o-mini", OperationType = ManagedAiOperationType.TextGeneration, CreditsPer1KInputTokens = 1.0m, CreditsPer1KOutputTokens = 2.0m, MinimumCreditsPerRequest = 1, IsActive = true, UpdatedUtc = utcNow },
                new ModelCreditRate { Id = Guid.NewGuid(), ModelId = "gpt-4.1-mini", OperationType = ManagedAiOperationType.TextGeneration, CreditsPer1KInputTokens = 1.5m, CreditsPer1KOutputTokens = 3.0m, MinimumCreditsPerRequest = 2, IsActive = true, UpdatedUtc = utcNow },
                new ModelCreditRate { Id = Guid.NewGuid(), ModelId = "text-embedding-3-small", OperationType = ManagedAiOperationType.EmbeddingGeneration, CreditsPer1KInputTokens = 0.25m, CreditsPer1KOutputTokens = 0m, MinimumCreditsPerRequest = 1, IsActive = true, UpdatedUtc = utcNow });
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        // Idempotently backfill proposed annual base prices on existing v1 Companion/Platinum seed rows without altering historical invoices.
        var comp = await db.SubscriptionPlanDefinitions.FirstOrDefaultAsync(
            p => p.PlanCode == "companion" && p.Version == 1 && p.AnnualBasePricePesewas == null, ct).ConfigureAwait(false);
        if (comp is not null) comp.AnnualBasePricePesewas = 45000;

        var plat = await db.SubscriptionPlanDefinitions.FirstOrDefaultAsync(
            p => p.PlanCode == "platinum" && p.Version == 1 && p.AnnualBasePricePesewas == null, ct).ConfigureAwait(false);
        if (plat is not null) plat.AnnualBasePricePesewas = 120000;

        if (comp is not null || plat is not null)
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }

    public async Task<IReadOnlyList<SubscriptionPlanDto>> GetActivePlansAsync(CancellationToken cancellationToken = default)
    {
        await EnsureSeedDataAsync(cancellationToken).ConfigureAwait(false);
        var plans = await db.SubscriptionPlanDefinitions.AsNoTracking()
            .Where(p => p.IsActive)
            .OrderBy(p => p.Tier)
            .ThenByDescending(p => p.Version)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return plans.Select(MapPlan).ToList();
    }

    public async Task<IReadOnlyList<CreditPackageDto>> GetActiveCreditPackagesAsync(CancellationToken cancellationToken = default)
    {
        await EnsureSeedDataAsync(cancellationToken).ConfigureAwait(false);
        var packs = await db.CreditPackageDefinitions.AsNoTracking()
            .Where(p => p.IsActive)
            .OrderBy(p => p.BasePricePesewas)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return packs.Select(p => new CreditPackageDto(p.Id, p.PackageCode, p.Name, p.Description, p.Currency, p.BasePricePesewas, p.CreditAmount, p.ExpirationDays, p.IsActive)).ToList();
    }

    public async Task<AccountSubscriptionDto> GetOrCreateSubscriptionAsync(Guid cloudAccountId, CancellationToken cancellationToken = default)
    {
        await EnsureSeedDataAsync(cancellationToken).ConfigureAwait(false);
        var sub = await GetOrCreateSubscriptionEntityAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);
        return await MapSubscriptionDtoAsync(sub, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AccountSubscriptionDto> ScheduleDowngradeAsync(Guid cloudAccountId, Guid targetPlanDefinitionId, CancellationToken cancellationToken = default)
    {
        await EnsureSeedDataAsync(cancellationToken).ConfigureAwait(false);
        var sub = await GetOrCreateSubscriptionEntityAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);
        var target = await db.SubscriptionPlanDefinitions.FirstOrDefaultAsync(p => p.Id == targetPlanDefinitionId && p.IsActive, cancellationToken).ConfigureAwait(false)
            ?? throw new ArgumentException("Target subscription plan was not found or is inactive.");

        if (target.Tier >= sub.PlanTier)
        {
            throw new ArgumentException("Use Upgrade checkout to move to a higher plan tier.");
        }

        // Schedule downgrade for next billing period by default.
        sub.ScheduledPlanDefinitionId = target.Id;
        sub.CancelAtPeriodEnd = target.Tier == CloudPlanTier.Starter;
        if (sub.CancelAtPeriodEnd && sub.Status == SubscriptionStatus.Active)
        {
            sub.Status = SubscriptionStatus.CancelAtPeriodEnd;
        }
        sub.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return await MapSubscriptionDtoAsync(sub, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AccountSubscriptionDto> CancelAtPeriodEndAsync(Guid cloudAccountId, CancellationToken cancellationToken = default)
    {
        var sub = await GetOrCreateSubscriptionEntityAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);
        if (sub.PlanTier == CloudPlanTier.Starter || sub.Status == SubscriptionStatus.Free)
        {
            throw new InvalidOperationException("Starter plan is free and does not require cancellation.");
        }

        sub.CancelAtPeriodEnd = true;
        sub.Status = SubscriptionStatus.CancelAtPeriodEnd;
        sub.CancelledUtc = timeProvider.GetUtcNow().UtcDateTime;
        sub.UpdatedUtc = sub.CancelledUtc.Value;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return await MapSubscriptionDtoAsync(sub, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AccountSubscriptionDto> ReactivateSubscriptionAsync(Guid cloudAccountId, CancellationToken cancellationToken = default)
    {
        var sub = await GetOrCreateSubscriptionEntityAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        if (sub.Status != SubscriptionStatus.CancelAtPeriodEnd || (sub.CurrentPeriodEndUtc.HasValue && sub.CurrentPeriodEndUtc.Value <= utcNow))
        {
            throw new InvalidOperationException("Only an active subscription scheduled for cancellation before period end can be reactivated without a new payment.");
        }

        sub.CancelAtPeriodEnd = false;
        sub.ScheduledPlanDefinitionId = null;
        sub.CancelledUtc = null;
        sub.Status = SubscriptionStatus.Active;
        sub.UpdatedUtc = utcNow;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return await MapSubscriptionDtoAsync(sub, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AccountSubscriptionDto> ProcessPeriodExpirationAsync(Guid cloudAccountId, CancellationToken cancellationToken = default)
    {
        var sub = await GetOrCreateSubscriptionEntityAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        // Automatically process elapsed monthly credit periods for paid Annual subscribers (12 monthly resets within paid annual term).
        await EnsureAnnualMonthlyCreditAllocationAsync(sub, utcNow, cancellationToken).ConfigureAwait(false);

        if (sub.CurrentPeriodEndUtc.HasValue && sub.CurrentPeriodEndUtc.Value <= utcNow &&
            sub.Status is SubscriptionStatus.Active or SubscriptionStatus.CancelAtPeriodEnd or SubscriptionStatus.PastDue)
        {
            await creditLedger.ExpireElapsedSubscriptionCreditsAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);

            if (sub.CancelAtPeriodEnd)
            {
                var starter = await db.SubscriptionPlanDefinitions.FirstAsync(p => p.Tier == CloudPlanTier.Starter && p.IsActive, cancellationToken).ConfigureAwait(false);
                sub.PlanDefinitionId = starter.Id;
                sub.PlanTier = CloudPlanTier.Starter;
                sub.Status = SubscriptionStatus.Cancelled;
                sub.CancelAtPeriodEnd = false;
                sub.ScheduledPlanDefinitionId = null;
                sub.ScheduledBillingCycle = null;
                sub.NextCreditResetUtc = null;
                sub.FutureStorageGraceEndsUtc = utcNow.AddDays(Math.Max(7, paystackOptions.Value.GracePeriodDays));
                await SyncCloudEntitlementAsync(cloudAccountId, starter, enabled: false, cancellationToken).ConfigureAwait(false);
            }
            else if (sub.GracePeriodEndsUtc is null || sub.GracePeriodEndsUtc.Value > utcNow)
            {
                // Non-payment / missed renewal: enter PastDue grace period WITHOUT allocating any new unpaid monthly credits!
                sub.Status = SubscriptionStatus.PastDue;
                sub.GracePeriodEndsUtc ??= utcNow.AddDays(Math.Max(1, paystackOptions.Value.GracePeriodDays));
                sub.NextCreditResetUtc = null;
            }
            else
            {
                // Grace period elapsed -> expire paid entitlement (purchased credits & local research files are preserved!).
                var starter = await db.SubscriptionPlanDefinitions.FirstAsync(p => p.Tier == CloudPlanTier.Starter && p.IsActive, cancellationToken).ConfigureAwait(false);
                sub.PlanDefinitionId = starter.Id;
                sub.PlanTier = CloudPlanTier.Starter;
                sub.Status = SubscriptionStatus.Expired;
                sub.NextCreditResetUtc = null;
                sub.FutureStorageGraceEndsUtc = utcNow.AddDays(30);
                await SyncCloudEntitlementAsync(cloudAccountId, starter, enabled: false, cancellationToken).ConfigureAwait(false);
            }

            sub.UpdatedUtc = utcNow;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return await MapSubscriptionDtoAsync(sub, cancellationToken).ConfigureAwait(false);
    }

    public async Task<SubscriptionDashboardDto> GetDashboardAsync(Guid cloudAccountId, CancellationToken cancellationToken = default)
    {
        await EnsureSeedDataAsync(cancellationToken).ConfigureAwait(false);
        var sub = await ProcessPeriodExpirationAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);
        var credits = await creditLedger.GetBalanceAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);
        var plans = await GetActivePlansAsync(cancellationToken).ConfigureAwait(false);
        var packages = await GetActiveCreditPackagesAsync(cancellationToken).ConfigureAwait(false);

        var usageRecords = await db.ManagedAiUsageRecords.AsNoTracking()
            .Where(u => u.CloudAccountId == cloudAccountId && u.Status == ManagedAiRequestStatus.Succeeded)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var usageByModel = usageRecords
            .GroupBy(u => u.ExecutedModelId ?? u.RequestedModelId)
            .Select(g => new ModelUsageBreakdownDto(g.Key, g.Count(), g.Sum(x => x.InputTokens), g.Sum(x => x.OutputTokens), g.Sum(x => x.EmbeddingTokens)))
            .OrderByDescending(m => m.RequestCount)
            .ToList();

        var payments = await db.PaymentTransactions.AsNoTracking()
            .Where(p => p.CloudAccountId == cloudAccountId)
            .OrderByDescending(p => p.CreatedUtc)
            .Take(20)
            .Select(p => new PaymentTransactionDto(p.Id, p.Reference, p.Purpose, p.Currency, p.BaseAmountPesewas, p.TaxAmountPesewas, p.TotalAmountPesewas, p.Status, p.EnvironmentMode, p.CreatedUtc, p.FulfilledUtc))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var invoices = await ListForAccountAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);

        return new SubscriptionDashboardDto(sub, credits, plans, packages, usageByModel, payments, invoices);
    }

    public async Task<CheckoutQuoteDto> BuildQuoteAsync(Guid cloudAccountId, CheckoutQuoteRequest request, CancellationToken cancellationToken = default)
    {
        await EnsureSeedDataAsync(cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var sub = await GetOrCreateSubscriptionEntityAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);

        if (request.Purpose == PaymentPurpose.CreditPackagePurchase)
        {
            if (sub.PlanTier == CloudPlanTier.Starter || sub.Status is not (SubscriptionStatus.Active or SubscriptionStatus.CancelAtPeriodEnd))
            {
                throw new InvalidOperationException("Additional AI credit packages are available to active paid subscribers (Companion or Platinum).");
            }

            var pack = await db.CreditPackageDefinitions.AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == request.CreditPackageId && p.IsActive, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new ArgumentException("Selected credit package is unavailable or inactive.");

            var quote = await taxService.CalculateAsync(pack.BasePricePesewas, pack.Currency, utcNow, null, cancellationToken).ConfigureAwait(false);
            return new CheckoutQuoteDto(request.Purpose, $"{pack.Name} ({pack.CreditAmount:N0} credits)", pack.Currency, quote, true,
                "Credits are added immediately after verified Paystack payment.");
        }

        var plan = await db.SubscriptionPlanDefinitions.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == request.PlanDefinitionId && p.IsActive, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new ArgumentException("Selected subscription plan was not found or is inactive.");

        if (plan.Tier == CloudPlanTier.Starter)
        {
            throw new ArgumentException("Starter is free and does not require checkout.");
        }

        long basePrice;
        if (request.BillingCycle == BillingCycle.Annual)
        {
            if (!plan.AnnualBasePricePesewas.HasValue)
            {
                throw new InvalidOperationException("Annual billing pricing has not been configured for this plan yet.");
            }
            basePrice = plan.AnnualBasePricePesewas.Value;
        }
        else
        {
            basePrice = plan.MonthlyBasePricePesewas;
        }

        var taxQuote = await taxService.CalculateAsync(basePrice, plan.Currency, utcNow, null, cancellationToken).ConfigureAwait(false);
        var isStarterToPaid = sub.PlanTier == CloudPlanTier.Starter || sub.Status is SubscriptionStatus.Free or SubscriptionStatus.Expired or SubscriptionStatus.Cancelled;
        var note = isStarterToPaid
            ? "Immediate activation after verified Paystack payment."
            : "Scheduled for your next billing period (paid-to-paid proration is not enabled in this release).";

        return new CheckoutQuoteDto(request.Purpose, $"{plan.Name} ({request.BillingCycle})", plan.Currency, taxQuote, isStarterToPaid, note);
    }

    public async Task<InitializeCheckoutResponse> InitializeCheckoutAsync(
        Guid cloudAccountId,
        InitializeCheckoutRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.BillingEmail) || !request.BillingEmail.Contains('@'))
        {
            return new InitializeCheckoutResponse(false, string.Empty, null, paymentGateway.IsTestMode ? "test" : "live", null, "A valid billing email address is required for Paystack checkout.");
        }

        var quote = await BuildQuoteAsync(cloudAccountId, new CheckoutQuoteRequest(request.Purpose, request.PlanDefinitionId, request.CreditPackageId, request.BillingCycle), cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var reference = $"SKL_{utcNow:yyyyMMddHHmmss}_{Guid.NewGuid():N}"[..36];
        var envMode = paymentGateway.IsTestMode ? "test" : "live";

        var tx = new PaymentTransaction
        {
            Id = Guid.NewGuid(),
            CloudAccountId = cloudAccountId,
            Reference = reference,
            Purpose = request.Purpose,
            TargetPlanDefinitionId = request.PlanDefinitionId,
            TargetCreditPackageId = request.CreditPackageId,
            TargetBillingCycle = request.BillingCycle,
            BillingEmail = request.BillingEmail.Trim(),
            Currency = quote.Currency,
            BaseAmountPesewas = quote.TaxQuote.BasePricePesewas,
            TaxAmountPesewas = quote.TaxQuote.TotalTaxPesewas,
            TotalAmountPesewas = quote.TaxQuote.TotalPayablePesewas,
            TaxBreakdownJson = JsonSerializer.Serialize(quote.TaxQuote.TaxLines, JsonOpts),
            Status = PaymentStatus.Pending,
            EnvironmentMode = envMode,
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        };

        var init = await paymentGateway.InitializeTransactionAsync(
            reference,
            tx.BillingEmail,
            tx.TotalAmountPesewas,
            tx.Currency,
            paystackOptions.Value.CallbackUrl,
            new Dictionary<string, string>
            {
                ["cloud_account_id"] = cloudAccountId.ToString("D"),
                ["purpose"] = request.Purpose.ToString(),
                ["environment"] = envMode
            },
            cancellationToken).ConfigureAwait(false);

        if (!init.Succeeded)
        {
            tx.Status = PaymentStatus.Failed;
            tx.FailureReason = init.ErrorMessage;
            db.PaymentTransactions.Add(tx);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return new InitializeCheckoutResponse(false, reference, null, envMode, quote, init.ErrorMessage);
        }

        tx.GatewayAuthorizationUrl = init.AuthorizationUrl;
        db.PaymentTransactions.Add(tx);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new InitializeCheckoutResponse(true, reference, init.AuthorizationUrl, envMode, quote, null);
    }

    public async Task<PaymentVerificationOutcome> VerifyAndFulfilAsync(Guid cloudAccountId, string reference, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            return new PaymentVerificationOutcome(false, string.Empty, PaymentStatus.Failed, false, null, "Payment reference is required.");
        }

        var tx = await db.PaymentTransactions
            .FirstOrDefaultAsync(p => p.Reference == reference.Trim() && p.CloudAccountId == cloudAccountId, cancellationToken)
            .ConfigureAwait(false);

        if (tx is null)
        {
            return new PaymentVerificationOutcome(false, reference, PaymentStatus.Failed, false, null, "Payment transaction was not found for this account.");
        }

        return await VerifyAndFulfilTransactionCoreAsync(tx, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PaymentVerificationOutcome> ProcessWebhookAsync(
        ReadOnlyMemory<byte> rawBody,
        string? signatureHeader,
        CancellationToken cancellationToken = default)
    {
        if (!paymentGateway.VerifyWebhookSignature(rawBody.Span, signatureHeader))
        {
            logger.LogWarning("Rejected Paystack webhook with invalid HMAC-SHA512 signature.");
            return new PaymentVerificationOutcome(false, string.Empty, PaymentStatus.Failed, false, null, "Invalid webhook signature.");
        }

        using var doc = JsonDocument.Parse(rawBody);
        var eventType = doc.RootElement.TryGetProperty("event", out var ev) ? ev.GetString() ?? "unknown" : "unknown";
        var data = doc.RootElement.TryGetProperty("data", out var d) ? d : default;
        var reference = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("reference", out var rf) ? rf.GetString() ?? string.Empty : string.Empty;
        var eventId = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("id", out var idEl)
            ? $"{eventType}:{idEl}:{reference}"
            : $"{eventType}:{Convert.ToHexString(SHA256.HashData(rawBody.Span)).ToLowerInvariant()}";

        // Persistent webhook deduplication
        var alreadyProcessed = await db.PaymentWebhookEvents.AsNoTracking()
            .AnyAsync(w => w.Provider == "Paystack" && w.EventId == eventId, cancellationToken)
            .ConfigureAwait(false);
        if (alreadyProcessed)
        {
            return new PaymentVerificationOutcome(true, reference, PaymentStatus.Succeeded, true, null, "Duplicate webhook event ignored idempotently.");
        }

        var payloadHash = Convert.ToHexString(SHA256.HashData(rawBody.Span)).ToLowerInvariant();
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        if (string.IsNullOrWhiteSpace(reference))
        {
            db.PaymentWebhookEvents.Add(new PaymentWebhookEvent { Id = Guid.NewGuid(), EventId = eventId, EventType = eventType, Reference = "", PayloadHash = payloadHash, Outcome = "IgnoredNoReference", ProcessedUtc = utcNow });
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return new PaymentVerificationOutcome(false, string.Empty, PaymentStatus.Failed, false, null, "Webhook payload missing transaction reference.");
        }

        var tx = await db.PaymentTransactions.FirstOrDefaultAsync(p => p.Reference == reference, cancellationToken).ConfigureAwait(false);
        if (tx is null)
        {
            db.PaymentWebhookEvents.Add(new PaymentWebhookEvent { Id = Guid.NewGuid(), EventId = eventId, EventType = eventType, Reference = reference, PayloadHash = payloadHash, Outcome = "UnknownReference", ProcessedUtc = utcNow });
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return new PaymentVerificationOutcome(false, reference, PaymentStatus.Failed, false, null, "Transaction reference not recognized.");
        }

        PaymentVerificationOutcome outcome;
        if (eventType.Equals("charge.success", StringComparison.OrdinalIgnoreCase))
        {
            outcome = await VerifyAndFulfilTransactionCoreAsync(tx, cancellationToken).ConfigureAwait(false);
        }
        else if (eventType.Contains("refund", StringComparison.OrdinalIgnoreCase))
        {
            outcome = await ReconcileRefundOrReversalAsync(reference, PaymentStatus.Refunded, $"Webhook {eventType}", cancellationToken).ConfigureAwait(false);
        }
        else if (eventType.Contains("chargeback", StringComparison.OrdinalIgnoreCase) || eventType.Contains("dispute", StringComparison.OrdinalIgnoreCase))
        {
            outcome = await ReconcileRefundOrReversalAsync(reference, PaymentStatus.Chargeback, $"Webhook {eventType}", cancellationToken).ConfigureAwait(false);
        }
        else
        {
            outcome = new PaymentVerificationOutcome(true, reference, tx.Status, false, null, $"Recorded non-fulfilment event {eventType}.");
        }

        db.PaymentWebhookEvents.Add(new PaymentWebhookEvent
        {
            Id = Guid.NewGuid(),
            EventId = eventId,
            EventType = eventType,
            Reference = reference,
            PayloadHash = payloadHash,
            Outcome = outcome.Succeeded ? "Processed" : outcome.Message,
            ProcessedUtc = utcNow
        });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return outcome;
    }

    public async Task<PaymentVerificationOutcome> ReconcileRefundOrReversalAsync(
        string reference,
        PaymentStatus adjustmentStatus,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var tx = await db.PaymentTransactions.FirstOrDefaultAsync(p => p.Reference == reference, cancellationToken).ConfigureAwait(false);
        if (tx is null)
        {
            return new PaymentVerificationOutcome(false, reference, PaymentStatus.Failed, false, null, "Transaction not found.");
        }

        tx.Status = adjustmentStatus;
        tx.FailureReason = reason;
        tx.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;

        if (tx.Purpose == PaymentPurpose.CreditPackagePurchase && tx.TargetCreditPackageId.HasValue)
        {
            var pack = await db.CreditPackageDefinitions.AsNoTracking().FirstOrDefaultAsync(p => p.Id == tx.TargetCreditPackageId.Value, cancellationToken).ConfigureAwait(false);
            if (pack is not null)
            {
                await creditLedger.ReverseCreditsForRefundAsync(tx.CloudAccountId, pack.CreditAmount, $"refund:{tx.Reference}", reason, cancellationToken).ConfigureAwait(false);
            }
        }
        else if (tx.Purpose is PaymentPurpose.SubscriptionUpgrade or PaymentPurpose.SubscriptionRenewal)
        {
            var sub = await GetOrCreateSubscriptionEntityAsync(tx.CloudAccountId, cancellationToken).ConfigureAwait(false);
            sub.Status = adjustmentStatus == PaymentStatus.Chargeback ? SubscriptionStatus.Suspended : SubscriptionStatus.Cancelled;
            var starter = await db.SubscriptionPlanDefinitions.FirstAsync(p => p.Tier == CloudPlanTier.Starter && p.IsActive, cancellationToken).ConfigureAwait(false);
            await SyncCloudEntitlementAsync(tx.CloudAccountId, starter, enabled: false, cancellationToken).ConfigureAwait(false);
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new PaymentVerificationOutcome(true, reference, adjustmentStatus, false, null, $"Transaction reconciled as {adjustmentStatus}.");
    }

    public async Task<InvoiceSnapshotDto> CreateImmutableInvoiceAsync(
        PaymentTransaction tx,
        string itemDescription,
        DateTime? periodStartUtc,
        DateTime? periodEndUtc,
        CancellationToken cancellationToken = default)
    {
        var existing = await db.InvoiceSnapshots.AsNoTracking()
            .FirstOrDefaultAsync(i => i.PaymentTransactionId == tx.Id, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null) return MapInvoice(existing);

        var acct = await db.CloudAccounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == tx.CloudAccountId, cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var invoiceNum = $"INV-{utcNow:yyyyMMdd}-{tx.Id.ToString("N")[..8].ToUpperInvariant()}";

        var inv = new InvoiceSnapshot
        {
            Id = Guid.NewGuid(),
            InvoiceNumber = invoiceNum,
            CloudAccountId = tx.CloudAccountId,
            PaymentTransactionId = tx.Id,
            CustomerEmail = tx.BillingEmail,
            CustomerName = acct?.DisplayName,
            ItemDescription = itemDescription,
            Currency = tx.Currency,
            BasePricePesewas = tx.BaseAmountPesewas,
            TotalTaxPesewas = tx.TaxAmountPesewas,
            TotalPayablePesewas = tx.TotalAmountPesewas,
            TaxLinesJson = tx.TaxBreakdownJson,
            PaymentReference = tx.Reference,
            PaidUtc = tx.FulfilledUtc ?? utcNow,
            BillingPeriodStartUtc = periodStartUtc,
            BillingPeriodEndUtc = periodEndUtc,
            CreatedUtc = utcNow
        };

        db.InvoiceSnapshots.Add(inv);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return MapInvoice(inv);
    }

    public async Task<IReadOnlyList<InvoiceSnapshotDto>> ListForAccountAsync(Guid cloudAccountId, CancellationToken cancellationToken = default)
    {
        var list = await db.InvoiceSnapshots.AsNoTracking()
            .Where(i => i.CloudAccountId == cloudAccountId)
            .OrderByDescending(i => i.PaidUtc)
            .Take(25)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return list.Select(MapInvoice).ToList();
    }

    public async Task<(string FileName, string Content)?> RenderDownloadableReceiptAsync(Guid cloudAccountId, Guid invoiceId, CancellationToken cancellationToken = default)
    {
        var inv = await db.InvoiceSnapshots.AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == invoiceId && i.CloudAccountId == cloudAccountId, cancellationToken)
            .ConfigureAwait(false);
        if (inv is null) return null;

        var dto = MapInvoice(inv);
        var sb = new StringBuilder();
        sb.AppendLine("============================================================");
        sb.AppendLine("            SKILITE SCHOLAR — PAYMENT RECEIPT               ");
        sb.AppendLine("============================================================");
        sb.AppendLine($"Invoice Number : {dto.InvoiceNumber}");
        sb.AppendLine($"Payment Ref    : {dto.PaymentReference}");
        sb.AppendLine($"Paid (UTC)     : {dto.PaidUtc:yyyy-MM-dd HH:mm:ss} UTC");
        sb.AppendLine($"Customer Email : {dto.CustomerEmail}");
        sb.AppendLine($"Item           : {dto.ItemDescription}");
        if (dto.BillingPeriodStartUtc.HasValue && dto.BillingPeriodEndUtc.HasValue)
        {
            sb.AppendLine($"Billing Period : {dto.BillingPeriodStartUtc:yyyy-MM-dd} to {dto.BillingPeriodEndUtc:yyyy-MM-dd}");
        }
        sb.AppendLine("------------------------------------------------------------");
        sb.AppendLine($"Base Price     : {dto.Currency} {dto.BasePricePesewas / 100m:N2}");
        foreach (var line in dto.TaxLines)
        {
            var tag = line.IsGovernmentTax ? "Tax" : "Service Charge";
            sb.AppendLine($"  {line.Name} ({line.RatePercent:0.##}% {tag}): {dto.Currency} {line.AmountPesewas / 100m:N2}");
        }
        sb.AppendLine($"Total Tax      : {dto.Currency} {dto.TotalTaxPesewas / 100m:N2}");
        sb.AppendLine($"TOTAL PAID     : {dto.Currency} {dto.TotalPayablePesewas / 100m:N2}");
        sb.AppendLine("------------------------------------------------------------");
        sb.AppendLine(dto.ReceiptDisclaimer);
        sb.AppendLine("============================================================");

        return ($"{dto.InvoiceNumber}.txt", sb.ToString());
    }

    // Phase 6G Future Admin Policy preparation (server-side only; not exposed on researcher endpoints)
    public async Task<SubscriptionPlanDto> UpsertPlanDefinitionAsync(SubscriptionPlanDefinition plan, CancellationToken cancellationToken = default)
    {
        db.SubscriptionPlanDefinitions.Add(plan);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return MapPlan(plan);
    }

    public async Task UpsertTaxRuleAsync(TaxRuleDefinition rule, CancellationToken cancellationToken = default)
    {
        db.TaxRuleDefinitions.Add(rule);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UpsertCreditPackageAsync(CreditPackageDefinition package, CancellationToken cancellationToken = default)
    {
        db.CreditPackageDefinitions.Add(package);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task UpsertModelCreditRateAsync(ModelCreditRate rate, CancellationToken cancellationToken = default)
    {
        db.ModelCreditRates.Add(rate);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<PaymentVerificationOutcome> VerifyAndFulfilTransactionCoreAsync(PaymentTransaction tx, CancellationToken ct)
    {
        if (tx.Status == PaymentStatus.Succeeded && tx.FulfilledUtc.HasValue)
        {
            var existingInv = await db.InvoiceSnapshots.AsNoTracking().FirstOrDefaultAsync(i => i.PaymentTransactionId == tx.Id, ct).ConfigureAwait(false);
            return new PaymentVerificationOutcome(true, tx.Reference, PaymentStatus.Succeeded, true, existingInv?.Id, "Payment was already verified and fulfilled.");
        }

        // Independently verify with Paystack before granting ANY paid value!
        var verify = await paymentGateway.VerifyTransactionAsync(tx.Reference, ct).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        if (!verify.Succeeded)
        {
            tx.Status = PaymentStatus.Failed;
            tx.FailureReason = verify.ErrorMessage ?? $"Gateway status: {verify.Status}";
            tx.UpdatedUtc = utcNow;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return new PaymentVerificationOutcome(false, tx.Reference, PaymentStatus.Failed, false, null, tx.FailureReason);
        }

        // Strict validation: amount, currency, and environment must match the server-created transaction!
        if (verify.AmountPesewas != tx.TotalAmountPesewas ||
            !string.Equals(verify.Currency, tx.Currency, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(verify.EnvironmentMode, tx.EnvironmentMode, StringComparison.OrdinalIgnoreCase))
        {
            tx.Status = PaymentStatus.Failed;
            tx.FailureReason = $"Payment validation mismatch (expected {tx.Currency} {tx.TotalAmountPesewas} [{tx.EnvironmentMode}], got {verify.Currency} {verify.AmountPesewas} [{verify.EnvironmentMode}]).";
            tx.UpdatedUtc = utcNow;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            logger.LogWarning("Rejected Paystack payment {Reference} due to amount/currency/environment mismatch.", tx.Reference);
            return new PaymentVerificationOutcome(false, tx.Reference, PaymentStatus.Failed, false, null, tx.FailureReason);
        }

        tx.Status = PaymentStatus.Succeeded;
        tx.GatewayTransactionId = verify.GatewayTransactionId;
        tx.FulfilledUtc = utcNow;
        tx.UpdatedUtc = utcNow;

        string itemDesc;
        DateTime? periodStart = null;
        DateTime? periodEnd = null;

        if (tx.Purpose == PaymentPurpose.CreditPackagePurchase)
        {
            var pack = await db.CreditPackageDefinitions.AsNoTracking().FirstAsync(p => p.Id == tx.TargetCreditPackageId, ct).ConfigureAwait(false);
            DateTime? exp = pack.ExpirationDays.HasValue ? utcNow.AddDays(pack.ExpirationDays.Value) : null;
            await creditLedger.AllocatePurchasedCreditsAsync(tx.CloudAccountId, pack.CreditAmount, tx.Reference, exp, ct).ConfigureAwait(false);
            itemDesc = $"{pack.Name} ({pack.CreditAmount:N0} AI credits)";
        }
        else
        {
            var plan = await db.SubscriptionPlanDefinitions.FirstAsync(p => p.Id == tx.TargetPlanDefinitionId, ct).ConfigureAwait(false);
            var sub = await GetOrCreateSubscriptionEntityAsync(tx.CloudAccountId, ct).ConfigureAwait(false);
            var months = tx.TargetBillingCycle == BillingCycle.Annual ? 12 : 1;

            var isStarterOrExpired = sub.PlanTier == CloudPlanTier.Starter || sub.Status is SubscriptionStatus.Free or SubscriptionStatus.Expired or SubscriptionStatus.Cancelled or SubscriptionStatus.PastDue;
            if (isStarterOrExpired || tx.Purpose == PaymentPurpose.SubscriptionRenewal)
            {
                var billingCycle = tx.TargetBillingCycle ?? BillingCycle.Monthly;
                periodStart = sub.CurrentPeriodEndUtc.HasValue && sub.CurrentPeriodEndUtc.Value > utcNow ? sub.CurrentPeriodEndUtc.Value : utcNow;
                periodEnd = AddCalendarMonthsUtc(periodStart.Value, months);

                var firstCreditEnd = AddCalendarMonthsUtc(periodStart.Value, 1);
                if (firstCreditEnd > periodEnd.Value) firstCreditEnd = periodEnd.Value;

                sub.PlanDefinitionId = plan.Id;
                sub.PlanTier = plan.Tier;
                sub.BillingCycle = billingCycle;
                sub.Status = SubscriptionStatus.Active;
                sub.CurrentPeriodStartUtc = periodStart;
                sub.CurrentPeriodEndUtc = periodEnd;
                sub.CurrentCreditPeriodStartUtc = periodStart;
                sub.CurrentCreditPeriodEndUtc = firstCreditEnd;
                sub.NextCreditResetUtc = firstCreditEnd;
                sub.CreditPeriodsAllocatedInTerm = 1;
                sub.GracePeriodEndsUtc = null;
                sub.CancelAtPeriodEnd = false;
                sub.ScheduledPlanDefinitionId = null;
                sub.ScheduledBillingCycle = null;
                sub.UpdatedUtc = utcNow;

                await creditLedger.ExpireElapsedSubscriptionCreditsAsync(tx.CloudAccountId, ct).ConfigureAwait(false);
                await SyncCloudEntitlementAsync(tx.CloudAccountId, plan, enabled: true, ct).ConfigureAwait(false);

                // Annual subscriptions allocate Month 1 of 12 now; Months 2..12 allocate automatically at each calendar-month boundary.
                var allocKey = billingCycle == BillingCycle.Annual
                    ? $"annual:{sub.Id:N}:{periodStart.Value:yyyyMMddHHmmss}:m0"
                    : $"sub:{tx.Reference}";
                await creditLedger.AllocateSubscriptionCreditsAsync(tx.CloudAccountId, plan.MonthlyCreditAllowance, allocKey, firstCreditEnd, ct).ConfigureAwait(false);
            }
            else
            {
                // Paid-to-paid plan or billing-interval change scheduled for next billing period by default.
                sub.ScheduledPlanDefinitionId = plan.Id;
                sub.ScheduledBillingCycle = tx.TargetBillingCycle ?? BillingCycle.Monthly;
                sub.UpdatedUtc = utcNow;
                periodStart = sub.CurrentPeriodEndUtc ?? utcNow;
                periodEnd = AddCalendarMonthsUtc(periodStart.Value, months);
            }

            itemDesc = $"{plan.Name} Subscription ({tx.TargetBillingCycle ?? BillingCycle.Monthly})";
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        var invoice = await CreateImmutableInvoiceAsync(tx, itemDesc, periodStart, periodEnd, ct).ConfigureAwait(false);

        return new PaymentVerificationOutcome(true, tx.Reference, PaymentStatus.Succeeded, false, invoice.Id, "Payment verified and fulfilled.");
    }

    private async Task<AccountSubscription> GetOrCreateSubscriptionEntityAsync(Guid cloudAccountId, CancellationToken ct)
    {
        var sub = await db.AccountSubscriptions
            .Include(s => s.PlanDefinition)
            .FirstOrDefaultAsync(s => s.CloudAccountId == cloudAccountId, ct)
            .ConfigureAwait(false);

        if (sub is not null) return sub;

        var starter = await db.SubscriptionPlanDefinitions.FirstAsync(p => p.Tier == CloudPlanTier.Starter && p.IsActive, ct).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        sub = new AccountSubscription
        {
            Id = Guid.NewGuid(),
            CloudAccountId = cloudAccountId,
            PlanDefinitionId = starter.Id,
            PlanDefinition = starter,
            PlanTier = CloudPlanTier.Starter,
            BillingCycle = BillingCycle.Monthly,
            Status = SubscriptionStatus.Free,
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        };
        db.AccountSubscriptions.Add(sub);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return sub;
    }

    private async Task SyncCloudEntitlementAsync(Guid cloudAccountId, SubscriptionPlanDefinition plan, bool enabled, CancellationToken ct)
    {
        var account = await db.CloudAccounts.Include(a => a.Entitlement).FirstOrDefaultAsync(a => a.Id == cloudAccountId, ct).ConfigureAwait(false);
        if (account is null) return;

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        account.PlanTier = enabled ? plan.Tier : CloudPlanTier.Starter;
        account.UpdatedUtc = utcNow;

        if (account.Entitlement is null)
        {
            account.Entitlement = new CloudEntitlement { Id = Guid.NewGuid(), CloudAccountId = cloudAccountId };
            db.CloudEntitlements.Add(account.Entitlement);
        }

        account.Entitlement.PlanTier = account.PlanTier;
        account.Entitlement.ManagedAiEnabled = enabled && plan.Tier != CloudPlanTier.Starter;
        account.Entitlement.AllowedModelsCsv = enabled ? plan.AllowedModelsCsv : string.Empty;
        account.Entitlement.DailyRequestLimit = enabled ? plan.DailyRequestLimit : 0;
        account.Entitlement.MaxTokensPerRequest = plan.MaxTokensPerRequest;
        account.Entitlement.CloudStorageEligible = enabled && plan.FutureCloudStorageGb > 0;
        account.Entitlement.UpdatedUtc = utcNow;
    }

    private async Task<AccountSubscriptionDto> MapSubscriptionDtoAsync(AccountSubscription sub, CancellationToken ct)
    {
        var plan = sub.PlanDefinition ?? await db.SubscriptionPlanDefinitions.AsNoTracking().FirstAsync(p => p.Id == sub.PlanDefinitionId, ct).ConfigureAwait(false);
        string? schedName = null;
        if (sub.ScheduledPlanDefinitionId.HasValue)
        {
            schedName = await db.SubscriptionPlanDefinitions.AsNoTracking()
                .Where(p => p.Id == sub.ScheduledPlanDefinitionId.Value)
                .Select(p => p.Name)
                .FirstOrDefaultAsync(ct)
                .ConfigureAwait(false);
        }

        var storageNote = plan.FutureCloudStorageGb > 0
            ? $"{plan.FutureCloudStorageGb} GB cloud workspace sync & backups included."
            : "Local workspace storage only (Starter plan).";

        return new AccountSubscriptionDto(
            sub.Id, sub.CloudAccountId, sub.PlanDefinitionId, sub.PlanTier, plan.Name,
            sub.BillingCycle, sub.Status, sub.CurrentPeriodStartUtc, sub.CurrentPeriodEndUtc,
            sub.GracePeriodEndsUtc, sub.ScheduledPlanDefinitionId, schedName, sub.CancelAtPeriodEnd,
            plan.FutureCloudStorageGb, plan.PrioritySupport, storageNote,
            sub.NextCreditResetUtc ?? sub.CurrentCreditPeriodEndUtc ?? sub.CurrentPeriodEndUtc,
            sub.CurrentCreditPeriodEndUtc ?? sub.CurrentPeriodEndUtc,
            sub.ScheduledBillingCycle);
    }

    /// <summary>
    /// Deterministic UTC calendar-month addition anchored from the subscription term start date,
    /// handling month-end (e.g., Jan 31 -> Feb 28/29 -> Mar 31) and leap years cleanly without drift.
    /// </summary>
    public static DateTime AddCalendarMonthsUtc(DateTime anchorUtc, int months)
    {
        var utcAnchor = DateTime.SpecifyKind(anchorUtc, DateTimeKind.Utc);
        return DateTime.SpecifyKind(utcAnchor.AddMonths(months), DateTimeKind.Utc);
    }

    /// <summary>
    /// Automatically grants the current monthly credit allocation for an active Annual subscriber
    /// across their 12 paid monthly credit periods without requiring monthly sign-in.
    /// Idempotent per (subscriptionId, termStart, monthIndex) so restarts or concurrent requests never double-grant.
    /// Never grants credits outside the paid 12-month term.
    /// </summary>
    private async Task EnsureAnnualMonthlyCreditAllocationAsync(AccountSubscription sub, DateTime utcNow, CancellationToken ct)
    {
        if (sub.BillingCycle != BillingCycle.Annual ||
            sub.PlanTier == CloudPlanTier.Starter ||
            sub.Status is not (SubscriptionStatus.Active or SubscriptionStatus.CancelAtPeriodEnd) ||
            !sub.CurrentPeriodStartUtc.HasValue ||
            !sub.CurrentPeriodEndUtc.HasValue)
        {
            return;
        }

        var termStart = sub.CurrentPeriodStartUtc.Value;
        var termEnd = sub.CurrentPeriodEndUtc.Value;
        if (utcNow < termStart || utcNow >= termEnd)
        {
            return;
        }

        // Determine current 0-based credit month index (0..11) from termStart
        var currentMonthIndex = 0;
        for (var m = 1; m < 12; m++)
        {
            var boundary = AddCalendarMonthsUtc(termStart, m);
            if (boundary <= utcNow && boundary < termEnd)
            {
                currentMonthIndex = m;
            }
            else
            {
                break;
            }
        }

        var creditStart = AddCalendarMonthsUtc(termStart, currentMonthIndex);
        var creditEnd = AddCalendarMonthsUtc(termStart, currentMonthIndex + 1);
        if (creditEnd > termEnd) creditEnd = termEnd;

        var plan = sub.PlanDefinition ?? await db.SubscriptionPlanDefinitions.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == sub.PlanDefinitionId, ct).ConfigureAwait(false);
        if (plan is null || plan.MonthlyCreditAllowance <= 0) return;

        // Expire any unused subscription credits from elapsed prior periods (purchased credits remain untouched!)
        await creditLedger.ExpireElapsedSubscriptionCreditsAsync(sub.CloudAccountId, ct).ConfigureAwait(false);

        var periodKey = $"annual:{sub.Id:N}:{termStart:yyyyMMddHHmmss}:m{currentMonthIndex}";
        await creditLedger.AllocateSubscriptionCreditsAsync(
            sub.CloudAccountId,
            plan.MonthlyCreditAllowance,
            periodKey,
            creditEnd,
            ct).ConfigureAwait(false);

        var nextReset = currentMonthIndex < 11 && creditEnd < termEnd ? creditEnd : (DateTime?)null;
        if (sub.CurrentCreditPeriodStartUtc != creditStart ||
            sub.CurrentCreditPeriodEndUtc != creditEnd ||
            sub.NextCreditResetUtc != nextReset ||
            sub.CreditPeriodsAllocatedInTerm < currentMonthIndex + 1)
        {
            sub.CurrentCreditPeriodStartUtc = creditStart;
            sub.CurrentCreditPeriodEndUtc = creditEnd;
            sub.NextCreditResetUtc = nextReset;
            sub.CreditPeriodsAllocatedInTerm = Math.Max(sub.CreditPeriodsAllocatedInTerm, currentMonthIndex + 1);
            sub.UpdatedUtc = utcNow;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }

    private static SubscriptionPlanDto MapPlan(SubscriptionPlanDefinition p) => new(
        p.Id, p.PlanCode, p.Version, p.Tier, p.Name, p.Description, p.Currency,
        p.MonthlyBasePricePesewas, p.AnnualBasePricePesewas, p.MonthlyCreditAllowance,
        string.IsNullOrWhiteSpace(p.AllowedModelsCsv) ? [] : p.AllowedModelsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        p.DailyRequestLimit, p.FutureCloudStorageGb, p.PrioritySupport, p.IsActive);

    private static InvoiceSnapshotDto MapInvoice(InvoiceSnapshot inv)
    {
        var lines = string.IsNullOrWhiteSpace(inv.TaxLinesJson)
            ? []
            : JsonSerializer.Deserialize<List<TaxLineDto>>(inv.TaxLinesJson, JsonOpts) ?? [];
        return new InvoiceSnapshotDto(
            inv.Id, inv.InvoiceNumber, inv.CustomerEmail, inv.ItemDescription, inv.Currency,
            inv.BasePricePesewas, inv.TotalTaxPesewas, inv.TotalPayablePesewas, lines,
            inv.PaymentReference, inv.PaidUtc, inv.BillingPeriodStartUtc, inv.BillingPeriodEndUtc, inv.ReceiptDisclaimer);
    }
}
