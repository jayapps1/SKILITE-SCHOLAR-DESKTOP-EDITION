namespace SkiliteScholar.Cloud.Domain.Billing;

public enum SubscriptionStatus
{
    Free = 0,
    PendingPayment = 1,
    Active = 2,
    PastDue = 3,
    CancelAtPeriodEnd = 4,
    Cancelled = 5,
    Expired = 6,
    Suspended = 7
}

public enum BillingCycle
{
    Monthly = 0,
    Annual = 1
}

public enum PaymentStatus
{
    Pending = 0,
    Succeeded = 1,
    Failed = 2,
    Refunded = 3,
    Reversed = 4,
    Chargeback = 5
}

public enum PaymentPurpose
{
    SubscriptionUpgrade = 0,
    SubscriptionRenewal = 1,
    CreditPackagePurchase = 2
}

public enum TaxPricingMode
{
    TaxExclusive = 0,
    TaxInclusive = 1,
    TaxExempt = 2
}

public enum CreditLedgerEntryType
{
    SubscriptionAllocation = 0,
    PurchasedAllocation = 1,
    Reservation = 2,
    SettledUsage = 3,
    ReservationRelease = 4,
    Expiration = 5,
    RefundAdjustment = 6,
    AdminAdjustment = 7
}

public enum CreditBucketKind
{
    Subscription = 0,
    Purchased = 1
}
