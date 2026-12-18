namespace SkiliteScholar.Application.Cloud;

public sealed record DesktopSubscriptionPlanDto(
    Guid PlanDefinitionId,
    string PlanCode,
    int Version,
    string Tier,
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
    bool IsActive)
{
    public string MonthlyPriceDisplay => MonthlyBasePricePesewas == 0
        ? "Free"
        : $"{Currency} {MonthlyBasePricePesewas / 100m:N2}/month";

    public bool HasAnnualPricing => AnnualBasePricePesewas.HasValue && AnnualBasePricePesewas.Value > 0;

    public long AnnualSavingsPesewas => HasAnnualPricing && MonthlyBasePricePesewas > 0
        ? Math.Max(0, (MonthlyBasePricePesewas * 12) - AnnualBasePricePesewas!.Value)
        : 0;

    public long AnnualMonthlyEquivalentPesewas => HasAnnualPricing
        ? AnnualBasePricePesewas!.Value / 12
        : 0;

    public string AnnualPriceDisplay => HasAnnualPricing
        ? $"{Currency} {AnnualBasePricePesewas!.Value / 100m:N2}/year"
        : MonthlyPriceDisplay;

    public string AnnualSavingsDisplay => AnnualSavingsPesewas > 0
        ? $"Save {Currency} {AnnualSavingsPesewas / 100m:N0} per year"
        : string.Empty;

    public string AnnualEquivalentNote => HasAnnualPricing
        ? $"Equivalent to {Currency} {AnnualMonthlyEquivalentPesewas / 100m:N2}/mo · billed once yearly ({Currency} {AnnualBasePricePesewas!.Value / 100m:N2})"
        : string.Empty;

    public string StorageEntitlementDisplay => FutureCloudStorageGb > 0
        ? $"{FutureCloudStorageGb} GB cloud workspace sync & backups"
        : "Local workspace storage";
}

public sealed record DesktopCreditPackageDto(
    Guid PackageId,
    string PackageCode,
    string Name,
    string Description,
    string Currency,
    long BasePricePesewas,
    int CreditAmount,
    int? ExpirationDays,
    bool IsActive)
{
    public string PriceDisplay => $"{Currency} {BasePricePesewas / 100m:N2} · {CreditAmount:N0} credits";
}

public sealed record DesktopAccountSubscriptionDto(
    Guid SubscriptionId,
    Guid CloudAccountId,
    Guid PlanDefinitionId,
    string PlanTier,
    string PlanName,
    string BillingCycle,
    string Status,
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
    string? ScheduledBillingCycle = null);

public sealed record DesktopCreditBalanceDto(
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

public sealed record DesktopModelUsageDto(
    string ModelId,
    int RequestCount,
    int InputTokens,
    int OutputTokens,
    int EmbeddingTokens);

public sealed record DesktopPaymentDto(
    Guid Id,
    string Reference,
    string Purpose,
    string Currency,
    long BaseAmountPesewas,
    long TaxAmountPesewas,
    long TotalAmountPesewas,
    string Status,
    string EnvironmentMode,
    DateTime CreatedUtc,
    DateTime? FulfilledUtc)
{
    public string TotalDisplay => $"{Currency} {TotalAmountPesewas / 100m:N2}";
}

public sealed record DesktopInvoiceDto(
    Guid Id,
    string InvoiceNumber,
    string CustomerEmail,
    string ItemDescription,
    string Currency,
    long BasePricePesewas,
    long TotalTaxPesewas,
    long TotalPayablePesewas,
    string PaymentReference,
    DateTime PaidUtc,
    string ReceiptDisclaimer)
{
    public string TotalDisplay => $"{Currency} {TotalPayablePesewas / 100m:N2}";
}

public sealed record DesktopSubscriptionDashboardDto(
    DesktopAccountSubscriptionDto Subscription,
    DesktopCreditBalanceDto Credits,
    IReadOnlyList<DesktopSubscriptionPlanDto> AvailablePlans,
    IReadOnlyList<DesktopCreditPackageDto> AvailableCreditPackages,
    IReadOnlyList<DesktopModelUsageDto> UsageByModel,
    IReadOnlyList<DesktopPaymentDto> RecentPayments,
    IReadOnlyList<DesktopInvoiceDto> RecentInvoices);

public sealed record DesktopCheckoutLaunchResult(
    bool Succeeded,
    string Reference,
    string? AuthorizationUrl,
    string EnvironmentMode,
    long TotalPayablePesewas,
    string Currency,
    string? ErrorMessage);

public sealed record DesktopPaymentVerifyResult(
    bool Succeeded,
    string Reference,
    string Status,
    bool WasAlreadyFulfilled,
    string Message);

public sealed record DesktopTaxLineDto(
    string Code,
    string Name,
    decimal RatePercent,
    long FixedChargePesewas,
    long AmountPesewas,
    bool IsGovernmentTax)
{
    public string DisplayLine => IsGovernmentTax
        ? $"{Name} ({RatePercent:0.##}%): GHS {AmountPesewas / 100m:N2}"
        : $"{Name}: GHS {AmountPesewas / 100m:N2}";
}

public sealed record DesktopCheckoutQuoteDto(
    string ItemName,
    string Currency,
    long BasePricePesewas,
    long TotalTaxPesewas,
    long TotalPayablePesewas,
    IReadOnlyList<DesktopTaxLineDto> TaxLines,
    string TaxDisclosure,
    string SchedulingNote)
{
    public string BasePriceDisplay => $"{Currency} {BasePricePesewas / 100m:N2}";
    public string TotalTaxDisplay => $"{Currency} {TotalTaxPesewas / 100m:N2}";
    public string TotalPayableDisplay => $"{Currency} {TotalPayablePesewas / 100m:N2}";
}

public interface ICloudBillingService
{
    Task<DesktopSubscriptionDashboardDto?> GetDashboardAsync(CancellationToken cancellationToken = default);
    Task<DesktopCheckoutQuoteDto?> GetQuoteAsync(Guid? planDefinitionId, Guid? creditPackageId, bool isRenewal = false, CancellationToken cancellationToken = default);
    Task<DesktopCheckoutQuoteDto?> GetQuoteAsync(Guid? planDefinitionId, Guid? creditPackageId, bool isRenewal, bool isAnnual, CancellationToken cancellationToken = default) =>
        GetQuoteAsync(planDefinitionId, creditPackageId, isRenewal, cancellationToken);
    Task<DesktopCheckoutLaunchResult> InitializeSubscriptionCheckoutAsync(Guid planDefinitionId, string billingEmail, bool isRenewal = false, CancellationToken cancellationToken = default);
    Task<DesktopCheckoutLaunchResult> InitializeSubscriptionCheckoutAsync(Guid planDefinitionId, string billingEmail, bool isRenewal, bool isAnnual, CancellationToken cancellationToken = default) =>
        InitializeSubscriptionCheckoutAsync(planDefinitionId, billingEmail, isRenewal, cancellationToken);
    Task<DesktopCheckoutLaunchResult> InitializeCreditPackageCheckoutAsync(Guid creditPackageId, string billingEmail, CancellationToken cancellationToken = default);
    Task<DesktopPaymentVerifyResult> VerifyPaymentAsync(string reference, CancellationToken cancellationToken = default);
    Task<bool> ScheduleDowngradeAsync(Guid targetPlanDefinitionId, CancellationToken cancellationToken = default);
    Task<bool> CancelAtPeriodEndAsync(CancellationToken cancellationToken = default);
    Task<bool> ReactivateAsync(CancellationToken cancellationToken = default);
    Task<(string FileName, string Content)?> DownloadReceiptAsync(Guid invoiceId, CancellationToken cancellationToken = default);
}
