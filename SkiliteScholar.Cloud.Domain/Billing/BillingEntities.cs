namespace SkiliteScholar.Cloud.Domain.Billing;

/// <summary>
/// Versioned server-managed subscription plan definition so historical invoices remain accurate
/// even if future plan pricing, credit allowances, or model entitlements change.
/// All monetary amounts are stored as integer minor units (pesewas for GHS: GHS 45.00 = 4500).
/// </summary>
public sealed class SubscriptionPlanDefinition
{
    public Guid Id { get; set; }
    public string PlanCode { get; set; } = string.Empty;
    public int Version { get; set; } = 1;
    public CloudPlanTier Tier { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Currency { get; set; } = "GHS";
    public long MonthlyBasePricePesewas { get; set; }
    public long? AnnualBasePricePesewas { get; set; } // Null until annual pricing is explicitly configured
    public int MonthlyCreditAllowance { get; set; }
    public string AllowedModelsCsv { get; set; } = string.Empty;
    public int DailyRequestLimit { get; set; }
    public int MaxTokensPerRequest { get; set; } = 4096;
    public int FutureCloudStorageGb { get; set; }
    public bool PrioritySupport { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime EffectiveFromUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
}

/// <summary>
/// Authoritative server-side subscription state for a CloudAccount.
/// Local desktop research data is never deleted if a subscription expires or is cancelled.
/// </summary>
public sealed class AccountSubscription
{
    public Guid Id { get; set; }
    public Guid CloudAccountId { get; set; }
    public Guid PlanDefinitionId { get; set; }
    public CloudPlanTier PlanTier { get; set; } = CloudPlanTier.Starter;
    public BillingCycle BillingCycle { get; set; } = BillingCycle.Monthly;
    public SubscriptionStatus Status { get; set; } = SubscriptionStatus.Free;
    public DateTime? CurrentPeriodStartUtc { get; set; }
    public DateTime? CurrentPeriodEndUtc { get; set; }
    public DateTime? CurrentCreditPeriodStartUtc { get; set; }
    public DateTime? CurrentCreditPeriodEndUtc { get; set; }
    public DateTime? NextCreditResetUtc { get; set; }
    public int CreditPeriodsAllocatedInTerm { get; set; }
    public DateTime? GracePeriodEndsUtc { get; set; }
    public DateTime? FutureStorageGraceEndsUtc { get; set; } // Phase 6F contract only; no cloud deletion here
    public Guid? ScheduledPlanDefinitionId { get; set; }
    public BillingCycle? ScheduledBillingCycle { get; set; }
    public bool CancelAtPeriodEnd { get; set; }
    public DateTime? CancelledUtc { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public CloudAccount? CloudAccount { get; set; }
    public SubscriptionPlanDefinition? PlanDefinition { get; set; }
}

/// <summary>
/// Configurable, effective-dated tax or service charge rule.
/// Government taxes (e.g. VAT, NHIL, GETFund) are distinguished explicitly from platform service charges.
/// </summary>
public sealed class TaxRuleDefinition
{
    public Guid Id { get; set; }
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public decimal RatePercent { get; set; }
    public long FixedServiceChargePesewas { get; set; }
    public bool IsGovernmentTax { get; set; } = true;
    public TaxPricingMode PricingMode { get; set; } = TaxPricingMode.TaxExclusive;
    public DateTime EffectiveFromUtc { get; set; }
    public DateTime? EffectiveToUtc { get; set; }
    public bool IsActive { get; set; } = true;
    public int DisplayOrder { get; set; }
}

/// <summary>
/// Configurable add-on AI credit package for eligible paid subscribers.
/// Inactive packages cannot be purchased.
/// </summary>
public sealed class CreditPackageDefinition
{
    public Guid Id { get; set; }
    public string PackageCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Currency { get; set; } = "GHS";
    public long BasePricePesewas { get; set; }
    public int CreditAmount { get; set; }
    public int? ExpirationDays { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedUtc { get; set; }
}

/// <summary>
/// Configurable model-based credit consumption rates keeping raw tokens distinct from commercial credits.
/// </summary>
public sealed class ModelCreditRate
{
    public Guid Id { get; set; }
    public string ModelId { get; set; } = string.Empty;
    public ManagedAiOperationType OperationType { get; set; }
    public decimal CreditsPer1KInputTokens { get; set; }
    public decimal CreditsPer1KOutputTokens { get; set; }
    public int MinimumCreditsPerRequest { get; set; } = 1;
    public bool IsActive { get; set; } = true;
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>
/// Server-initiated Paystack payment transaction record with unique reference and fulfilment tracking.
/// Never stores card numbers, PINs, or Mobile Money OTPs.
/// </summary>
public sealed class PaymentTransaction
{
    public Guid Id { get; set; }
    public Guid CloudAccountId { get; set; }
    public string Reference { get; set; } = string.Empty;
    public PaymentPurpose Purpose { get; set; }
    public Guid? TargetPlanDefinitionId { get; set; }
    public Guid? TargetCreditPackageId { get; set; }
    public BillingCycle? TargetBillingCycle { get; set; }
    public string BillingEmail { get; set; } = string.Empty;
    public string Currency { get; set; } = "GHS";
    public long BaseAmountPesewas { get; set; }
    public long TaxAmountPesewas { get; set; }
    public long TotalAmountPesewas { get; set; }
    public string TaxBreakdownJson { get; set; } = "[]";
    public PaymentStatus Status { get; set; } = PaymentStatus.Pending;
    public string EnvironmentMode { get; set; } = "test";
    public string? GatewayAuthorizationUrl { get; set; }
    public string? GatewayTransactionId { get; set; }
    public DateTime? FulfilledUtc { get; set; }
    public string? FailureReason { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public CloudAccount? CloudAccount { get; set; }
}

/// <summary>
/// Persistent deduplication log for incoming payment webhooks so duplicate or reordered events
/// never double-fulfil subscriptions or credit allocations.
/// </summary>
public sealed class PaymentWebhookEvent
{
    public Guid Id { get; set; }
    public string Provider { get; set; } = "Paystack";
    public string EventId { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string Reference { get; set; } = string.Empty;
    public string PayloadHash { get; set; } = string.Empty;
    public string Outcome { get; set; } = string.Empty;
    public DateTime ProcessedUtc { get; set; }
}

/// <summary>
/// Immutable invoice/payment receipt snapshot persisted at fulfilment time.
/// Clearly labeled as an application payment receipt unless formal statutory e-invoicing is enabled.
/// </summary>
public sealed class InvoiceSnapshot
{
    public Guid Id { get; set; }
    public string InvoiceNumber { get; set; } = string.Empty;
    public Guid CloudAccountId { get; set; }
    public Guid PaymentTransactionId { get; set; }
    public string CustomerEmail { get; set; } = string.Empty;
    public string? CustomerName { get; set; }
    public string ItemDescription { get; set; } = string.Empty;
    public string Currency { get; set; } = "GHS";
    public long BasePricePesewas { get; set; }
    public long TotalTaxPesewas { get; set; }
    public long TotalPayablePesewas { get; set; }
    public string TaxLinesJson { get; set; } = "[]";
    public string PaymentReference { get; set; } = string.Empty;
    public DateTime PaidUtc { get; set; }
    public DateTime? BillingPeriodStartUtc { get; set; }
    public DateTime? BillingPeriodEndUtc { get; set; }
    public string ReceiptDisclaimer { get; set; } = "Application payment receipt (not a statutory GRA electronic tax invoice).";
    public DateTime CreatedUtc { get; set; }

    public CloudAccount? CloudAccount { get; set; }
}

/// <summary>
/// Append-only server-side AI credit ledger entry.
/// Authoritative balances are always computed server-side from these entries.
/// </summary>
public sealed class CreditLedgerEntry
{
    public Guid Id { get; set; }
    public Guid CloudAccountId { get; set; }
    public CreditBucketKind Bucket { get; set; }
    public CreditLedgerEntryType EntryType { get; set; }
    public int DeltaCredits { get; set; }
    public string ReferenceKey { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public DateTime? ExpiresUtc { get; set; }
    public DateTime CreatedUtc { get; set; }

    public CloudAccount? CloudAccount { get; set; }
}
