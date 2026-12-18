using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Cloud;

namespace SkiliteScholar.Infrastructure.Cloud;

/// <summary>
/// Desktop client for Phase 6E Subscription, Paystack Hosted Checkout, Invoice Receipt, and Credit Dashboard endpoints.
/// Never stores Paystack secrets locally and never activates subscriptions from browser redirects alone.
/// </summary>
public sealed class CloudBillingService : ICloudBillingService, IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private readonly ICurrentUserContext _currentUser;
    private readonly ICloudConnectionService _cloudConnection;
    private readonly string _baseUrl;
    private readonly HttpClient _http;
    private readonly ILogger<CloudBillingService> _logger;

    public CloudBillingService(
        ICurrentUserContext currentUser,
        ICloudConnectionService cloudConnection,
        CloudGatewayClientOptions options,
        ILogger<CloudBillingService> logger)
    {
        _currentUser = currentUser;
        _cloudConnection = cloudConnection;
        _baseUrl = options.BaseUrl.TrimEnd('/');
        _logger = logger;
        _http = new HttpClient
        {
            BaseAddress = new Uri(_baseUrl + "/"),
            Timeout = TimeSpan.FromSeconds(Math.Clamp(options.RequestTimeoutSeconds, 10, 120))
        };
    }

    public async Task<DesktopSubscriptionDashboardDto?> GetDashboardAsync(CancellationToken cancellationToken = default)
    {
        var token = await TryGetTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token)) return null;

        using var req = CreateRequest(HttpMethod.Get, "api/v1/billing/dashboard", token);
        try
        {
            using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            var wire = await resp.Content.ReadFromJsonAsync<DashboardWire>(JsonOpts, cancellationToken).ConfigureAwait(false);
            return wire is null ? null : MapDashboard(wire);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogDebug(ex, "Cloud billing dashboard unavailable (cloud offline).");
            return null;
        }
    }

    public Task<DesktopCheckoutQuoteDto?> GetQuoteAsync(
        Guid? planDefinitionId, Guid? creditPackageId, bool isRenewal = false, CancellationToken cancellationToken = default) =>
        GetQuoteAsync(planDefinitionId, creditPackageId, isRenewal, isAnnual: false, cancellationToken);

    public async Task<DesktopCheckoutQuoteDto?> GetQuoteAsync(
        Guid? planDefinitionId, Guid? creditPackageId, bool isRenewal, bool isAnnual, CancellationToken cancellationToken = default)
    {
        var token = await TryGetTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token)) return null;

        var purpose = creditPackageId.HasValue ? 2 : (isRenewal ? 1 : 0);
        using var req = CreateRequest(HttpMethod.Post, "api/v1/billing/quote", token);
        req.Content = JsonContent.Create(new
        {
            purpose,
            planDefinitionId,
            creditPackageId,
            billingCycle = isAnnual ? 1 : 0
        });

        try
        {
            using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            var wire = await resp.Content.ReadFromJsonAsync<FullQuoteWire>(JsonOpts, cancellationToken).ConfigureAwait(false);
            if (wire?.TaxQuote is null) return null;

            var lines = (wire.TaxQuote.TaxLines ?? [])
                .Select(l => new DesktopTaxLineDto(l.Code, l.Name, l.RatePercent, l.FixedChargePesewas, l.AmountPesewas, l.IsGovernmentTax))
                .ToList();

            return new DesktopCheckoutQuoteDto(
                wire.ItemName, wire.Currency, wire.TaxQuote.BasePricePesewas, wire.TaxQuote.TotalTaxPesewas,
                wire.TaxQuote.TotalPayablePesewas, lines, wire.TaxQuote.TaxDisclosure ?? string.Empty, wire.SchedulingNote ?? string.Empty);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogDebug(ex, "Could not fetch server checkout quote (cloud offline).");
            return null;
        }
    }

    public Task<DesktopCheckoutLaunchResult> InitializeSubscriptionCheckoutAsync(
        Guid planDefinitionId, string billingEmail, bool isRenewal = false, CancellationToken cancellationToken = default) =>
        InitializeSubscriptionCheckoutAsync(planDefinitionId, billingEmail, isRenewal, isAnnual: false, cancellationToken);

    public Task<DesktopCheckoutLaunchResult> InitializeSubscriptionCheckoutAsync(
        Guid planDefinitionId, string billingEmail, bool isRenewal, bool isAnnual, CancellationToken cancellationToken = default) =>
        InitializeCheckoutCoreAsync(new
        {
            purpose = isRenewal ? 1 : 0,
            billingEmail,
            planDefinitionId,
            billingCycle = isAnnual ? 1 : 0
        }, cancellationToken);

    public Task<DesktopCheckoutLaunchResult> InitializeCreditPackageCheckoutAsync(
        Guid creditPackageId, string billingEmail, CancellationToken cancellationToken = default) =>
        InitializeCheckoutCoreAsync(new
        {
            purpose = 2,
            billingEmail,
            creditPackageId,
            billingCycle = 0
        }, cancellationToken);

    public async Task<DesktopPaymentVerifyResult> VerifyPaymentAsync(string reference, CancellationToken cancellationToken = default)
    {
        var token = await TryGetTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token))
        {
            return new DesktopPaymentVerifyResult(false, reference, "Disconnected", false, "Connect Skilite Cloud before verifying payment.");
        }

        using var req = CreateRequest(HttpMethod.Post, $"api/v1/billing/payments/{Uri.EscapeDataString(reference)}/verify", token);
        using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
        var wire = await resp.Content.ReadFromJsonAsync<VerifyWire>(JsonOpts, cancellationToken).ConfigureAwait(false);
        if (wire is null)
        {
            return new DesktopPaymentVerifyResult(false, reference, "Failed", false, $"HTTP {(int)resp.StatusCode}");
        }

        return new DesktopPaymentVerifyResult(wire.Succeeded, wire.Reference, wire.Status.ToString(), wire.WasAlreadyFulfilled, wire.Message);
    }

    public async Task<bool> ScheduleDowngradeAsync(Guid targetPlanDefinitionId, CancellationToken cancellationToken = default)
    {
        var token = await TryGetTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token)) return false;

        using var req = CreateRequest(HttpMethod.Post, "api/v1/billing/subscription/downgrade", token);
        req.Content = JsonContent.Create(new { targetPlanDefinitionId });
        using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> CancelAtPeriodEndAsync(CancellationToken cancellationToken = default)
    {
        var token = await TryGetTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token)) return false;

        using var req = CreateRequest(HttpMethod.Post, "api/v1/billing/subscription/cancel", token);
        using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> ReactivateAsync(CancellationToken cancellationToken = default)
    {
        var token = await TryGetTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token)) return false;

        using var req = CreateRequest(HttpMethod.Post, "api/v1/billing/subscription/reactivate", token);
        using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
        return resp.IsSuccessStatusCode;
    }

    public async Task<(string FileName, string Content)?> DownloadReceiptAsync(Guid invoiceId, CancellationToken cancellationToken = default)
    {
        var token = await TryGetTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token)) return null;

        using var req = CreateRequest(HttpMethod.Get, $"api/v1/billing/invoices/{invoiceId:D}/receipt", token);
        using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;

        var content = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return ($"skilite-receipt-{invoiceId:N}.txt", content);
    }

    public void Dispose() => _http.Dispose();

    private async Task<DesktopCheckoutLaunchResult> InitializeCheckoutCoreAsync(object body, CancellationToken ct)
    {
        var token = await TryGetTokenAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token))
        {
            return new DesktopCheckoutLaunchResult(false, "", null, "test", 0, "GHS", "Connect Skilite Cloud before starting checkout.");
        }

        using var req = CreateRequest(HttpMethod.Post, "api/v1/billing/checkout/initialize", token);
        req.Content = JsonContent.Create(body);
        try
        {
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            var wire = await resp.Content.ReadFromJsonAsync<InitWire>(JsonOpts, ct).ConfigureAwait(false);
            if (wire is null)
            {
                return new DesktopCheckoutLaunchResult(false, "", null, "test", 0, "GHS", $"Checkout failed (HTTP {(int)resp.StatusCode}).");
            }

            return new DesktopCheckoutLaunchResult(
                wire.Succeeded, wire.Reference, wire.AuthorizationUrl, wire.EnvironmentMode,
                wire.Quote?.TaxQuote?.TotalPayablePesewas ?? 0, wire.Quote?.Currency ?? "GHS", wire.ErrorMessage);
        }
        catch (HttpRequestException)
        {
            return new DesktopCheckoutLaunchResult(false, "", null, "test", 0, "GHS", "Skilite Cloud backend is offline.");
        }
    }

    private async Task<string?> TryGetTokenAsync(CancellationToken ct)
    {
        if (!_currentUser.IsAuthenticated || _currentUser.IsLocked || !_currentUser.ResearcherId.HasValue) return null;
        return await _cloudConnection.TryGetProtectedSessionTokenAsync(_currentUser.ResearcherId.Value, ct).ConfigureAwait(false);
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string relativePath, string token)
    {
        var req = new HttpRequestMessage(method, new Uri(_baseUrl + "/" + relativePath.TrimStart('/')));
        req.Headers.Add("X-Skilite-Device-Token", token);
        req.Headers.Add("X-Correlation-Id", Guid.NewGuid().ToString("N"));
        return req;
    }

    private static DesktopSubscriptionDashboardDto MapDashboard(DashboardWire w) => new(
        new DesktopAccountSubscriptionDto(
            w.Subscription.SubscriptionId, w.Subscription.CloudAccountId, w.Subscription.PlanDefinitionId,
            FormatPlanTier(w.Subscription.PlanTier), w.Subscription.PlanName, FormatBillingCycle(w.Subscription.BillingCycle),
            FormatSubStatus(w.Subscription.Status), w.Subscription.CurrentPeriodStartUtc, w.Subscription.CurrentPeriodEndUtc,
            w.Subscription.GracePeriodEndsUtc, w.Subscription.ScheduledPlanDefinitionId, w.Subscription.ScheduledPlanName,
            w.Subscription.CancelAtPeriodEnd, w.Subscription.FutureCloudStorageGb, w.Subscription.PrioritySupport,
            w.Subscription.StorageStatusNote, w.Subscription.NextCreditResetUtc, w.Subscription.CurrentCreditPeriodEndUtc,
            w.Subscription.ScheduledBillingCycle.HasValue ? FormatBillingCycle(w.Subscription.ScheduledBillingCycle.Value) : null),
        new DesktopCreditBalanceDto(
            w.Credits.CloudAccountId, w.Credits.SubscriptionAllocatedCredits, w.Credits.SubscriptionConsumedCredits,
            w.Credits.SubscriptionRemainingCredits, w.Credits.PurchasedRemainingCredits, w.Credits.ReservedCredits,
            w.Credits.TotalAvailableCredits, w.Credits.NextResetUtc, w.Credits.ResetCountdownText, w.Credits.PolicyNote),
        (w.AvailablePlans ?? []).Select(p => new DesktopSubscriptionPlanDto(
            p.PlanDefinitionId, p.PlanCode, p.Version, FormatPlanTier(p.Tier), p.Name, p.Description, p.Currency,
            p.MonthlyBasePricePesewas, p.AnnualBasePricePesewas, p.MonthlyCreditAllowance, p.AllowedModels ?? [],
            p.DailyRequestLimit, p.FutureCloudStorageGb, p.PrioritySupport, p.IsActive)).ToList(),
        (w.AvailableCreditPackages ?? []).Select(c => new DesktopCreditPackageDto(
            c.PackageId, c.PackageCode, c.Name, c.Description, c.Currency, c.BasePricePesewas, c.CreditAmount, c.ExpirationDays, c.IsActive)).ToList(),
        (w.UsageByModel ?? []).Select(u => new DesktopModelUsageDto(u.ModelId, u.RequestCount, u.InputTokens, u.OutputTokens, u.EmbeddingTokens)).ToList(),
        (w.RecentPayments ?? []).Select(p => new DesktopPaymentDto(
            p.Id, p.Reference, FormatPurpose(p.Purpose), p.Currency, p.BaseAmountPesewas, p.TaxAmountPesewas,
            p.TotalAmountPesewas, FormatPaymentStatus(p.Status), p.EnvironmentMode, p.CreatedUtc, p.FulfilledUtc)).ToList(),
        (w.RecentInvoices ?? []).Select(i => new DesktopInvoiceDto(
            i.Id, i.InvoiceNumber, i.CustomerEmail, i.ItemDescription, i.Currency, i.BasePricePesewas,
            i.TotalTaxPesewas, i.TotalPayablePesewas, i.PaymentReference, i.PaidUtc, i.ReceiptDisclaimer)).ToList());

    private static string FormatPlanTier(int v) => v switch { 1 => "Companion", 2 => "Platinum", _ => "Starter" };
    private static string FormatBillingCycle(int v) => v == 1 ? "Annual" : "Monthly";
    private static string FormatSubStatus(int v) => v switch { 1 => "PendingPayment", 2 => "Active", 3 => "PastDue", 4 => "CancelAtPeriodEnd", 5 => "Cancelled", 6 => "Expired", 7 => "Suspended", _ => "Free" };
    private static string FormatPurpose(int v) => v switch { 1 => "Subscription Renewal", 2 => "Credit Package", _ => "Subscription Upgrade" };
    private static string FormatPaymentStatus(int v) => v switch { 1 => "Succeeded", 2 => "Failed", 3 => "Refunded", 4 => "Reversed", 5 => "Chargeback", _ => "Pending" };

    private sealed record SubWire(Guid SubscriptionId, Guid CloudAccountId, Guid PlanDefinitionId, int PlanTier, string PlanName, int BillingCycle, int Status, DateTime? CurrentPeriodStartUtc, DateTime? CurrentPeriodEndUtc, DateTime? GracePeriodEndsUtc, Guid? ScheduledPlanDefinitionId, string? ScheduledPlanName, bool CancelAtPeriodEnd, int FutureCloudStorageGb, bool PrioritySupport, string StorageStatusNote, DateTime? NextCreditResetUtc = null, DateTime? CurrentCreditPeriodEndUtc = null, int? ScheduledBillingCycle = null);
    private sealed record CreditWire(Guid CloudAccountId, int SubscriptionAllocatedCredits, int SubscriptionConsumedCredits, int SubscriptionRemainingCredits, int PurchasedRemainingCredits, int ReservedCredits, int TotalAvailableCredits, DateTime? NextResetUtc, string ResetCountdownText, string PolicyNote);
    private sealed record PlanWire(Guid PlanDefinitionId, string PlanCode, int Version, int Tier, string Name, string Description, string Currency, long MonthlyBasePricePesewas, long? AnnualBasePricePesewas, int MonthlyCreditAllowance, List<string>? AllowedModels, int DailyRequestLimit, int FutureCloudStorageGb, bool PrioritySupport, bool IsActive);
    private sealed record PackWire(Guid PackageId, string PackageCode, string Name, string Description, string Currency, long BasePricePesewas, int CreditAmount, int? ExpirationDays, bool IsActive);
    private sealed record UsageModelWire(string ModelId, int RequestCount, int InputTokens, int OutputTokens, int EmbeddingTokens);
    private sealed record PayWire(Guid Id, string Reference, int Purpose, string Currency, long BaseAmountPesewas, long TaxAmountPesewas, long TotalAmountPesewas, int Status, string EnvironmentMode, DateTime CreatedUtc, DateTime? FulfilledUtc);
    private sealed record InvWire(Guid Id, string InvoiceNumber, string CustomerEmail, string ItemDescription, string Currency, long BasePricePesewas, long TotalTaxPesewas, long TotalPayablePesewas, string PaymentReference, DateTime PaidUtc, string ReceiptDisclaimer);
    private sealed record DashboardWire(SubWire Subscription, CreditWire Credits, List<PlanWire>? AvailablePlans, List<PackWire>? AvailableCreditPackages, List<UsageModelWire>? UsageByModel, List<PayWire>? RecentPayments, List<InvWire>? RecentInvoices);
    private sealed record TaxLineWire(string Code, string Name, decimal RatePercent, long FixedChargePesewas, long AmountPesewas, bool IsGovernmentTax);
    private sealed record FullTaxQuoteWire(long BasePricePesewas, long TotalTaxPesewas, long TotalPayablePesewas, List<TaxLineWire>? TaxLines, string? TaxDisclosure);
    private sealed record FullQuoteWire(string ItemName, string Currency, FullTaxQuoteWire? TaxQuote, string? SchedulingNote);
    private sealed record TaxQuoteWire(long TotalPayablePesewas);
    private sealed record QuoteWire(string Currency, TaxQuoteWire? TaxQuote);
    private sealed record InitWire(bool Succeeded, string Reference, string? AuthorizationUrl, string EnvironmentMode, QuoteWire? Quote, string? ErrorMessage);
    private sealed record VerifyWire(bool Succeeded, string Reference, int Status, bool WasAlreadyFulfilled, string Message);
}
