using SkiliteScholar.Cloud.Domain;
using SkiliteScholar.Cloud.Domain.Billing;

namespace SkiliteScholar.Cloud.Application.Billing;

public sealed class PaystackOptions
{
    public const string SectionName = "Paystack";

    /// <summary>
    /// Loaded exclusively from protected server configuration / secret manager. Never sent to desktop.
    /// </summary>
    public string? SecretKey { get; set; }
    public string BaseUrl { get; set; } = "https://api.paystack.co";
    public string Currency { get; set; } = "GHS";
    public bool IsTestMode { get; set; } = true;
    public bool UseMockGateway { get; set; } = true;
    public string CallbackUrl { get; set; } = "http://localhost:5280/api/v1/billing/checkout/complete";
    public int GracePeriodDays { get; set; } = 7;
    public bool RolloverUnusedMonthlyCredits { get; set; }
    public TaxPricingMode DefaultTaxMode { get; set; } = TaxPricingMode.TaxExclusive;
    public bool ApplyGhanaStandardTaxes { get; set; } = true;
}

public sealed record TaxLineDto(
    string Code,
    string Name,
    decimal RatePercent,
    long FixedChargePesewas,
    long AmountPesewas,
    bool IsGovernmentTax);

public sealed record TaxQuoteDto(
    string Currency,
    TaxPricingMode PricingMode,
    long BasePricePesewas,
    long TotalTaxPesewas,
    long TotalPayablePesewas,
    IReadOnlyList<TaxLineDto> TaxLines,
    string TaxDisclosure);

public sealed record SubscriptionPlanDto(
    Guid PlanDefinitionId,
    string PlanCode,
    int Version,
    CloudPlanTier Tier,
    string Name,
    string Description,
    string Currency,
    long MonthlyBasePricePesewas,
    long? AnnualBasePricePesewas,
    int MonthlyCreditAllowance,
    IReadOnlyList<string> AllowedModels,
    int DailyRequestLimit,
    int FutureCloudStorageGb,
    bool PrioritySupport,
    bool IsActive);

public sealed record CreditPackageDto(
    Guid PackageId,
    string PackageCode,
    string Name,
    string Description,
    string Currency,
    long BasePricePesewas,
    int CreditAmount,
    int? ExpirationDays,
    bool IsActive);

public sealed record AccountSubscriptionDto(
    Guid SubscriptionId,
    Guid CloudAccountId,
    Guid PlanDefinitionId,
    CloudPlanTier PlanTier,
    string PlanName,
    BillingCycle BillingCycle,
    SubscriptionStatus Status,
    DateTime? CurrentPeriodStartUtc,
    DateTime? CurrentPeriodEndUtc,
    DateTime? GracePeriodEndsUtc,
    Guid? ScheduledPlanDefinitionId,
    string? ScheduledPlanName,
    bool CancelAtPeriodEnd,
    int FutureCloudStorageGb,
    bool PrioritySupport,
    string StorageStatusNote,
    DateTime? NextCreditResetUtc = null,
    DateTime? CurrentCreditPeriodEndUtc = null,
    BillingCycle? ScheduledBillingCycle = null);

public sealed record CreditBalanceDto(
    Guid CloudAccountId,
    int SubscriptionAllocatedCredits,
    int SubscriptionConsumedCredits,
    int SubscriptionRemainingCredits,
    int PurchasedRemainingCredits,
    int ReservedCredits,
    int TotalAvailableCredits,
    DateTime? NextResetUtc,
    string ResetCountdownText,
    string PolicyNote);

public sealed record CheckoutQuoteRequest(
    PaymentPurpose Purpose,
    Guid? PlanDefinitionId = null,
    Guid? CreditPackageId = null,
    BillingCycle BillingCycle = BillingCycle.Monthly);

public sealed record CheckoutQuoteDto(
    PaymentPurpose Purpose,
    string ItemName,
    string Currency,
    TaxQuoteDto TaxQuote,
    bool IsImmediateActivation,
    string SchedulingNote);

public sealed record InitializeCheckoutRequest(
    PaymentPurpose Purpose,
    string BillingEmail,
    Guid? PlanDefinitionId = null,
    Guid? CreditPackageId = null,
    BillingCycle BillingCycle = BillingCycle.Monthly);

public sealed record InitializeCheckoutResponse(
    bool Succeeded,
    string Reference,
    string? AuthorizationUrl,
    string EnvironmentMode,
    CheckoutQuoteDto? Quote,
    string? ErrorMessage);

public sealed record PaymentVerificationOutcome(
    bool Succeeded,
    string Reference,
    PaymentStatus Status,
    bool WasAlreadyFulfilled,
    Guid? InvoiceId,
    string Message);

public sealed record PaymentTransactionDto(
    Guid Id,
    string Reference,
    PaymentPurpose Purpose,
    string Currency,
    long BaseAmountPesewas,
    long TaxAmountPesewas,
    long TotalAmountPesewas,
    PaymentStatus Status,
    string EnvironmentMode,
    DateTime CreatedUtc,
    DateTime? FulfilledUtc);

public sealed record InvoiceSnapshotDto(
    Guid Id,
    string InvoiceNumber,
    string CustomerEmail,
    string ItemDescription,
    string Currency,
    long BasePricePesewas,
    long TotalTaxPesewas,
    long TotalPayablePesewas,
    IReadOnlyList<TaxLineDto> TaxLines,
    string PaymentReference,
    DateTime PaidUtc,
    DateTime? BillingPeriodStartUtc,
    DateTime? BillingPeriodEndUtc,
    string ReceiptDisclaimer);

public sealed record ModelUsageBreakdownDto(
    string ModelId,
    int RequestCount,
    int InputTokens,
    int OutputTokens,
    int EmbeddingTokens);

public sealed record SubscriptionDashboardDto(
    AccountSubscriptionDto Subscription,
    CreditBalanceDto Credits,
    IReadOnlyList<SubscriptionPlanDto> AvailablePlans,
    IReadOnlyList<CreditPackageDto> AvailableCreditPackages,
    IReadOnlyList<ModelUsageBreakdownDto> UsageByModel,
    IReadOnlyList<PaymentTransactionDto> RecentPayments,
    IReadOnlyList<InvoiceSnapshotDto> RecentInvoices);

public sealed record GatewayInitializeResult(
    bool Succeeded,
    string? AuthorizationUrl,
    string? AccessCode,
    string? ErrorMessage);

public sealed record GatewayVerifyResult(
    bool Succeeded,
    string Status,
    string Reference,
    long AmountPesewas,
    string Currency,
    string EnvironmentMode,
    string? GatewayTransactionId,
    string? ErrorMessage);

public sealed record CreditReservationHandle(
    bool Allowed,
    string ReservationReferenceKey,
    int ReservedCredits,
    CreditBucketKind PrimaryBucket,
    string? ErrorCode,
    string? ErrorMessage);

public interface ITaxCalculationService
{
    Task<TaxQuoteDto> CalculateAsync(long basePricePesewas, string currency, DateTime asOfUtc, TaxPricingMode? modeOverride = null, CancellationToken cancellationToken = default);
}

public interface IPaymentGateway
{
    string ProviderName { get; }
    bool IsTestMode { get; }

    Task<GatewayInitializeResult> InitializeTransactionAsync(
        string reference,
        string email,
        long amountPesewas,
        string currency,
        string callbackUrl,
        IReadOnlyDictionary<string, string> metadata,
        CancellationToken cancellationToken = default);

    Task<GatewayVerifyResult> VerifyTransactionAsync(string reference, CancellationToken cancellationToken = default);

    bool VerifyWebhookSignature(ReadOnlySpan<byte> rawBody, string? signatureHeader);
}

public interface ISubscriptionService
{
    Task<IReadOnlyList<SubscriptionPlanDto>> GetActivePlansAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CreditPackageDto>> GetActiveCreditPackagesAsync(CancellationToken cancellationToken = default);
    Task<AccountSubscriptionDto> GetOrCreateSubscriptionAsync(Guid cloudAccountId, CancellationToken cancellationToken = default);
    Task<AccountSubscriptionDto> ScheduleDowngradeAsync(Guid cloudAccountId, Guid targetPlanDefinitionId, CancellationToken cancellationToken = default);
    Task<AccountSubscriptionDto> CancelAtPeriodEndAsync(Guid cloudAccountId, CancellationToken cancellationToken = default);
    Task<AccountSubscriptionDto> ReactivateSubscriptionAsync(Guid cloudAccountId, CancellationToken cancellationToken = default);
    Task<AccountSubscriptionDto> ProcessPeriodExpirationAsync(Guid cloudAccountId, CancellationToken cancellationToken = default);
    Task<SubscriptionDashboardDto> GetDashboardAsync(Guid cloudAccountId, CancellationToken cancellationToken = default);
}

public interface ICheckoutService
{
    Task<CheckoutQuoteDto> BuildQuoteAsync(Guid cloudAccountId, CheckoutQuoteRequest request, CancellationToken cancellationToken = default);
    Task<InitializeCheckoutResponse> InitializeCheckoutAsync(Guid cloudAccountId, InitializeCheckoutRequest request, CancellationToken cancellationToken = default);
}

public interface IPaymentVerificationService
{
    Task<PaymentVerificationOutcome> VerifyAndFulfilAsync(Guid cloudAccountId, string reference, CancellationToken cancellationToken = default);
    Task<PaymentVerificationOutcome> ProcessWebhookAsync(ReadOnlyMemory<byte> rawBody, string? signatureHeader, CancellationToken cancellationToken = default);
    Task<PaymentVerificationOutcome> ReconcileRefundOrReversalAsync(string reference, PaymentStatus adjustmentStatus, string reason, CancellationToken cancellationToken = default);
}

public interface IInvoiceService
{
    Task<InvoiceSnapshotDto> CreateImmutableInvoiceAsync(PaymentTransaction tx, string itemDescription, DateTime? periodStartUtc, DateTime? periodEndUtc, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<InvoiceSnapshotDto>> ListForAccountAsync(Guid cloudAccountId, CancellationToken cancellationToken = default);
    Task<(string FileName, string Content)?> RenderDownloadableReceiptAsync(Guid cloudAccountId, Guid invoiceId, CancellationToken cancellationToken = default);
}

public interface ICreditLedgerService
{
    Task<CreditBalanceDto> GetBalanceAsync(Guid cloudAccountId, CancellationToken cancellationToken = default);
    Task AllocateSubscriptionCreditsAsync(Guid cloudAccountId, int credits, string periodReferenceKey, DateTime periodEndUtc, CancellationToken cancellationToken = default);
    Task AllocatePurchasedCreditsAsync(Guid cloudAccountId, int credits, string paymentReference, DateTime? expiresUtc, CancellationToken cancellationToken = default);
    Task<int> ExpireElapsedSubscriptionCreditsAsync(Guid cloudAccountId, CancellationToken cancellationToken = default);
    Task<int> EstimateRequiredCreditsAsync(string modelId, ManagedAiOperationType op, int estimatedInputTokens, int estimatedOutputTokens, CancellationToken cancellationToken = default);
    Task<CreditReservationHandle> ReserveForRequestAsync(Guid cloudAccountId, string requestIdempotencyKey, int conservativeCredits, CancellationToken cancellationToken = default);
    Task ReconcileUsageAsync(Guid cloudAccountId, CreditReservationHandle handle, string modelId, ManagedAiOperationType op, int actualInputTokens, int actualOutputTokens, CancellationToken cancellationToken = default);
    Task ReleaseReservationAsync(Guid cloudAccountId, CreditReservationHandle handle, CancellationToken cancellationToken = default);
    Task ReverseCreditsForRefundAsync(Guid cloudAccountId, int creditsToDeduct, string refundReferenceKey, string reason, CancellationToken cancellationToken = default);
}

/// <summary>
/// Phase 6G future administration contract prepared server-side.
/// Explicitly NOT exposed on researcher-accessible endpoints during Phase 6E.
/// </summary>
public interface IAdminCommercialPolicyContract
{
    Task<SubscriptionPlanDto> UpsertPlanDefinitionAsync(SubscriptionPlanDefinition plan, CancellationToken cancellationToken = default);
    Task UpsertTaxRuleAsync(TaxRuleDefinition rule, CancellationToken cancellationToken = default);
    Task UpsertCreditPackageAsync(CreditPackageDefinition package, CancellationToken cancellationToken = default);
    Task UpsertModelCreditRateAsync(ModelCreditRate rate, CancellationToken cancellationToken = default);
}
