using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Cloud;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Desktop.Services;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public enum CheckoutFlowStage
{
    Idle = 0,
    LinkAccountInline = 1,
    ReviewOrder = 2,
    PendingPayment = 3,
    VerifiedSuccess = 4,
    FailedOrCancelled = 5
}

public enum PlanCardActionKind
{
    Current = 0,
    Upgrade = 1,
    Downgrade = 2
}

/// <summary>
/// Context-sensitive plan comparison card exposing only the single applicable action for the user's current plan.
/// </summary>
public sealed record PlanCardItem(
    DesktopSubscriptionPlanDto Plan,
    bool IsCurrentPlan,
    bool IsRecommended,
    PlanCardActionKind ActionKind,
    string ActionLabel,
    bool IsActionEnabled,
    IReadOnlyList<string> Highlights,
    bool IsAnnualSelected = false)
{
    public string Name => Plan.Tier.Equals("Starter", StringComparison.OrdinalIgnoreCase)
        ? Plan.Name
        : $"{Plan.Name} — {(IsAnnualSelected ? "Annual" : "Monthly")}";
    public string MonthlyPriceDisplay => IsAnnualSelected && Plan.HasAnnualPricing
        ? Plan.AnnualPriceDisplay
        : Plan.MonthlyPriceDisplay;
    public string SavingsBadgeText => IsAnnualSelected ? Plan.AnnualSavingsDisplay : string.Empty;
    public bool HasSavingsBadge => !string.IsNullOrEmpty(SavingsBadgeText);
    public string AnnualEquivalentNote => IsAnnualSelected ? Plan.AnnualEquivalentNote : string.Empty;
    public bool HasAnnualEquivalentNote => !string.IsNullOrEmpty(AnnualEquivalentNote);
    public string Description => Plan.Description;
    public string StorageEntitlementDisplay => Plan.StorageEntitlementDisplay;
    public string BadgeText => IsCurrentPlan ? "Current Plan" : (IsRecommended ? "Recommended" : string.Empty);
    public bool HasBadge => !string.IsNullOrEmpty(BadgeText);
}

/// <summary>
/// Customer-facing Plans &amp; Billing module modeled on the Skilite Scholar billing experience.
/// Defaults cleanly to Starter without cloud nagging, hides irrelevant paid billing widgets on Starter,
/// provides context-sensitive plan buttons, inline online account linking preserving the selected plan,
/// and authoritative server-quoted Paystack checkout.
/// </summary>
public sealed partial class PlansBillingViewModel : PageViewModel
{
    private readonly ICloudConnectionService _cloudConnection;
    private readonly ICloudBillingService _billingService;
    private readonly INavigationService _navigationService;
    private readonly IDialogService _dialogService;
    private readonly INotificationService _notifications;
    private readonly ILogger<PlansBillingViewModel> _logger;
    private readonly ICurrentUserContext? _currentUser;
    private readonly IUserProfileService? _userProfile;

    public PlansBillingViewModel(
        ICloudConnectionService cloudConnection,
        ICloudBillingService billingService,
        INavigationService navigationService,
        IDialogService dialogService,
        INotificationService notifications,
        ILogger<PlansBillingViewModel> logger,
        ICurrentUserContext? currentUser = null,
        IUserProfileService? userProfile = null)
        : base(AppRoutes.PlansBilling)
    {
        _cloudConnection = cloudConnection;
        _billingService = billingService;
        _navigationService = navigationService;
        _dialogService = dialogService;
        _notifications = notifications;
        _logger = logger;
        _currentUser = currentUser;
        _userProfile = userProfile;

        ApplyStarterDefaults();
    }

    public ObservableCollection<PlanCardItem> PlanCards { get; } = [];
    public ObservableCollection<DesktopCreditPackageDto> CreditPackages { get; } = [];
    public ObservableCollection<DesktopTaxLineDto> CheckoutTaxLines { get; } = [];
    public ObservableCollection<DesktopPaymentDto> Payments { get; } = [];
    public ObservableCollection<DesktopInvoiceDto> Invoices { get; } = [];

    public IReadOnlyList<string> BillingIntervals { get; } = ["Monthly", "Yearly"];
    private IReadOnlyList<DesktopSubscriptionPlanDto> _cachedServerPlans = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMonthlyBillingSelected), nameof(SelectedBillingCycleDisplay))]
    public partial bool IsYearlyBillingSelected { get; set; }

    public bool IsMonthlyBillingSelected => !IsYearlyBillingSelected;
    public string SelectedBillingCycleDisplay => IsYearlyBillingSelected ? "Annual" : "Monthly";

    public bool IsGuestMode => _currentUser?.IsGuest == true;
    public bool ShowRegisteredBillingContent => !IsGuestMode;
    public string GuestRestrictionBannerText => FeatureAccessPolicy.GuestAiRestrictionMessage;

    [ObservableProperty] public partial string NextCreditResetText { get; set; } = string.Empty;
    [ObservableProperty] public partial bool IsSubscriptionExpired { get; set; }
    [ObservableProperty] public partial bool IsCreditsLowOrExhausted { get; set; }
    [ObservableProperty] public partial string ActiveBillingCycleLabel { get; set; } = "Monthly";

    // Current subscription overview
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStarterPlan), nameof(ShowPaidSubscriptionDetails))]
    public partial string CurrentPlanTier { get; set; } = "Starter";

    [ObservableProperty] public partial string CurrentPlanName { get; set; } = "Starter";
    [ObservableProperty] public partial string SubscriptionStatusText { get; set; } = "Free";
    [ObservableProperty] public partial string CurrentPlanSummaryText { get; set; } = "Full offline academic research, local workspaces, and Personal or Local AI providers included free.";
    [ObservableProperty] public partial bool IsCloudLinked { get; set; }
    [ObservableProperty] public partial string RenewalDateText { get; set; } = string.Empty;
    [ObservableProperty] public partial string ResetCountdownText { get; set; } = string.Empty;
    [ObservableProperty] public partial string StorageEntitlementText { get; set; } = "Local workspace storage";

    [ObservableProperty] public partial int AllocatedCredits { get; set; }
    [ObservableProperty] public partial int RemainingCredits { get; set; }
    [ObservableProperty] public partial int PurchasedCredits { get; set; }
    [ObservableProperty] public partial int ReservedCredits { get; set; }
    [ObservableProperty] public partial double CreditUsagePercent { get; set; }
    [ObservableProperty] public partial bool CanCancelSubscription { get; set; }
    [ObservableProperty] public partial bool CanReactivateSubscription { get; set; }
    [ObservableProperty] public partial bool HasPaymentsOrInvoices { get; set; }

    public bool IsStarterPlan => string.Equals(CurrentPlanTier, "Starter", StringComparison.OrdinalIgnoreCase);
    public bool ShowPaidSubscriptionDetails => !IsStarterPlan;

    // Inline linking + Dedicated Checkout Review state
    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(IsCheckoutPanelOpen),
        nameof(IsInlineLinkStage),
        nameof(IsCheckoutReviewStage),
        nameof(IsCheckoutPendingStage),
        nameof(IsCheckoutResultStage))]
    public partial CheckoutFlowStage CheckoutStage { get; set; } = CheckoutFlowStage.Idle;

    [ObservableProperty] public partial DesktopSubscriptionPlanDto? SelectedPlanForCheckout { get; set; }
    [ObservableProperty] public partial DesktopCreditPackageDto? SelectedPackageForCheckout { get; set; }
    [ObservableProperty] public partial string SelectedBillingInterval { get; set; } = "Monthly";
    [ObservableProperty] public partial string InlineLinkTotpCode { get; set; } = string.Empty;
    [ObservableProperty] public partial string? InlineLinkStatusMessage { get; set; }
    [ObservableProperty] public partial bool ConsentShareLocalProfileHints { get; set; } = true;
    [ObservableProperty] public partial bool PreferCloudRegistrationMode { get; set; } = true;
    [ObservableProperty] public partial string LocalPrefillPhoneDisplay { get; set; } = string.Empty;

    [ObservableProperty] public partial string CheckoutItemTitle { get; set; } = string.Empty;
    [ObservableProperty] public partial string CheckoutBasePriceText { get; set; } = string.Empty;
    [ObservableProperty] public partial string CheckoutDiscountText { get; set; } = "None applied";
    [ObservableProperty] public partial string CheckoutTotalTaxText { get; set; } = string.Empty;
    [ObservableProperty] public partial string CheckoutFinalPayableText { get; set; } = string.Empty;
    [ObservableProperty] public partial string CheckoutTaxDisclosureText { get; set; } = string.Empty;
    [ObservableProperty] public partial string CheckoutRenewalTermsText { get; set; } = "Billed monthly via Paystack (Ghanaian Mobile Money & Cards). You may cancel at period end anytime; local research files are never deleted.";
    [ObservableProperty] public partial string BillingEmailInput { get; set; } = string.Empty;
    [ObservableProperty] public partial string ActivePaymentReference { get; set; } = string.Empty;
    [ObservableProperty] public partial string CheckoutResultMessage { get; set; } = string.Empty;

    public bool IsCheckoutPanelOpen => CheckoutStage != CheckoutFlowStage.Idle;
    public bool IsInlineLinkStage => CheckoutStage == CheckoutFlowStage.LinkAccountInline;
    public bool IsCheckoutReviewStage => CheckoutStage == CheckoutFlowStage.ReviewOrder;
    public bool IsCheckoutPendingStage => CheckoutStage == CheckoutFlowStage.PendingPayment;
    public bool IsCheckoutResultStage => CheckoutStage is CheckoutFlowStage.VerifiedSuccess or CheckoutFlowStage.FailedOrCancelled;

    protected override async Task OnNavigatedToAsync() => await RefreshAllAsync();

    public override void OnNavigatedFrom()
    {
        InlineLinkTotpCode = string.Empty;
    }

    [RelayCommand]
    private void SelectMonthlyBilling()
    {
        if (!IsYearlyBillingSelected) return;
        IsYearlyBillingSelected = false;
        SelectedBillingInterval = "Monthly";
        RebuildPlanCards(_cachedServerPlans, CurrentPlanTier);
    }

    [RelayCommand]
    private void SelectYearlyBilling()
    {
        if (IsYearlyBillingSelected) return;
        IsYearlyBillingSelected = true;
        SelectedBillingInterval = "Yearly";
        RebuildPlanCards(_cachedServerPlans, CurrentPlanTier);
    }

    [RelayCommand]
    private void OpenAiProviders() => _navigationService.NavigateTo(AppRoutes.AiProviders);

    [RelayCommand]
    private async Task RefreshAllAsync()
    {
        await RunBusyAsync(async () =>
        {
            var status = await _cloudConnection.GetStatusAsync(refreshFromServer: false);
            IsCloudLinked = status.IsLinked && status.State == CloudConnectionState.Connected;

            if (string.IsNullOrWhiteSpace(BillingEmailInput) && !string.IsNullOrWhiteSpace(status.Email))
            {
                BillingEmailInput = status.Email;
            }

            if (IsCloudLinked)
            {
                var dash = await _billingService.GetDashboardAsync();
                if (dash is not null)
                {
                    ApplyDashboard(dash);
                    return;
                }
            }

            ApplyStarterDefaults();
        }, "Refreshing plan details…", "Unable to reach billing service; your Starter plan remains active offline.", _logger);
    }

    [RelayCommand]
    private async Task ExecutePlanCardActionAsync(PlanCardItem? card)
    {
        if (card is null || !card.IsActionEnabled || card.ActionKind == PlanCardActionKind.Current)
        {
            return;
        }

        if (card.ActionKind == PlanCardActionKind.Downgrade)
        {
            await ScheduleDowngradeCoreAsync(card.Plan);
            return;
        }

        // Upgrade selected: preserve selected plan & billing interval across inline confirmation!
        if (IsGuestMode)
        {
            _notifications.ShowWarning("Free Starter account required", FeatureAccessPolicy.GuestAiRestrictionMessage);
            return;
        }

        SelectedPackageForCheckout = null;
        SelectedPlanForCheckout = card.Plan;
        CheckoutItemTitle = $"{card.Plan.Name} — {SelectedBillingCycleDisplay}";
        InlineLinkStatusMessage = null;

        if (!IsCloudLinked)
        {
            LocalPrefillPhoneDisplay = _currentUser?.NormalizedPhoneNumber ?? string.Empty;
            CheckoutStage = CheckoutFlowStage.LinkAccountInline;
            return;
        }

        await EnterCheckoutReviewAsync();
    }

    [RelayCommand]
    private async Task BeginCreditPackageCheckoutAsync(DesktopCreditPackageDto? pack)
    {
        if (pack is null) return;
        SelectedPlanForCheckout = null;
        SelectedPackageForCheckout = pack;
        CheckoutItemTitle = $"{pack.Name} ({pack.CreditAmount:N0} AI Credits)";
        await EnterCheckoutReviewAsync();
    }

    [RelayCommand]
    private async Task CompleteInlineAccountLinkingAsync()
    {
        if (string.IsNullOrWhiteSpace(InlineLinkTotpCode))
        {
            InlineLinkStatusMessage = "Confirm your identity using the existing Skilite Scholar authenticator code.";
            return;
        }

        await RunBusyAsync(async () =>
        {
            var hints = await BuildDevicePopProfileHintsAsync();
            var outcome = await _cloudConnection.ConnectOrResumeWithLocalTotpAsync(InlineLinkTotpCode.Trim(), hints);
            InlineLinkTotpCode = string.Empty;

            if (!outcome.Succeeded)
            {
                InlineLinkStatusMessage = outcome.ErrorMessage ?? "Could not confirm your identity or connect to Skilite Cloud. Your Starter plan remains active.";
                return;
            }

            await FinalizeLinkedAccountAndContinueCheckoutAsync(outcome);
        }, "Confirming identity & preparing checkout…", "Could not complete identity confirmation.", _logger);
    }

    [RelayCommand]
    private async Task LinkExistingCloudAccountViaBrowserAsync()
    {
        if (string.IsNullOrWhiteSpace(InlineLinkTotpCode))
        {
            InlineLinkStatusMessage = "Enter your existing 6-digit Skilite Scholar authenticator code first, then choose Sign in from another device.";
            return;
        }

        await RunBusyAsync(async () =>
        {
            var prefill = await BuildConsentedOidcPrefillAsync();
            var outcome = await _cloudConnection.ConnectWithBrowserAsync(InlineLinkTotpCode.Trim(), prefill);
            InlineLinkTotpCode = string.Empty;

            if (!outcome.Succeeded)
            {
                InlineLinkStatusMessage = outcome.ErrorMessage ?? "Online sign-in could not be completed. Your Starter plan remains active.";
                return;
            }

            await FinalizeLinkedAccountAndContinueCheckoutAsync(outcome);
        }, "Signing in to existing Skilite Cloud account…", "Could not complete online sign-in.", _logger);
    }

    private async Task FinalizeLinkedAccountAndContinueCheckoutAsync(CloudLinkOutcome outcome)
    {
        IsCloudLinked = true;
        if (!string.IsNullOrWhiteSpace(outcome.Status.Email) && string.IsNullOrWhiteSpace(BillingEmailInput))
        {
            BillingEmailInput = outcome.Status.Email;
        }

        var dash = await _billingService.GetDashboardAsync();
        if (dash is not null)
        {
            ApplyDashboard(dash);
            if (SelectedPlanForCheckout is not null)
            {
                var matched = dash.AvailablePlans.FirstOrDefault(p =>
                    string.Equals(p.Tier, SelectedPlanForCheckout.Tier, StringComparison.OrdinalIgnoreCase));
                if (matched is not null) SelectedPlanForCheckout = matched;
            }
        }

        await EnterCheckoutReviewAsync();
    }

    private async Task<DevicePopProfileHints> BuildDevicePopProfileHintsAsync()
    {
        string? phone = _currentUser?.NormalizedPhoneNumber;
        string? displayName = _currentUser?.DisplayName;
        string? email = null;

        if (_userProfile is not null)
        {
            try
            {
                var profile = await _userProfile.GetCurrentProfileAsync();
                phone ??= profile.NormalizedPhoneNumber;
                if (!string.IsNullOrWhiteSpace(profile.FullName)) displayName = profile.FullName;
                email = profile.Email;
                if (string.IsNullOrWhiteSpace(BillingEmailInput) && !string.IsNullOrWhiteSpace(profile.Email))
                {
                    BillingEmailInput = profile.Email;
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not load optional local profile details; continuing with current user context.");
            }
        }

        return new DevicePopProfileHints(displayName, email, phone);
    }

    private async Task<OidcSignInPrefill> BuildConsentedOidcPrefillAsync()
    {
        var preferredMode = PreferCloudRegistrationMode ? "register" : "signin";
        if (!ConsentShareLocalProfileHints)
        {
            return new OidcSignInPrefill(PreferredMode: preferredMode, ShareProfileHintsWithConsent: false);
        }

        string? phone = _currentUser?.NormalizedPhoneNumber;
        string? firstName = null;
        string? lastName = null;
        string? email = null;

        if (_userProfile is not null)
        {
            try
            {
                var profile = await _userProfile.GetCurrentProfileAsync();
                phone ??= profile.NormalizedPhoneNumber;
                email = profile.Email;
                if (!string.IsNullOrWhiteSpace(profile.FullName))
                {
                    var parts = profile.FullName.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                    firstName = parts.Length > 0 ? parts[0] : null;
                    lastName = parts.Length > 1 ? parts[1] : null;
                }

                if (string.IsNullOrWhiteSpace(BillingEmailInput) && !string.IsNullOrWhiteSpace(profile.Email))
                {
                    BillingEmailInput = profile.Email;
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not read optional local profile details for prefill; continuing with phone number only.");
            }
        }

        return new OidcSignInPrefill(
            PhoneNumber: phone,
            FirstName: firstName,
            LastName: lastName,
            Email: email,
            PreferredMode: preferredMode,
            ShareProfileHintsWithConsent: true);
    }

    [RelayCommand]
    private void CancelCheckoutFlow()
    {
        CheckoutStage = CheckoutFlowStage.Idle;
        SelectedPlanForCheckout = null;
        SelectedPackageForCheckout = null;
        InlineLinkTotpCode = string.Empty;
        InlineLinkStatusMessage = null;
        CheckoutTaxLines.Clear();
        CheckoutResultMessage = string.Empty;
    }

    [RelayCommand]
    private async Task LaunchPaystackCheckoutAsync()
    {
        if (string.IsNullOrWhiteSpace(BillingEmailInput) || !BillingEmailInput.Contains('@'))
        {
            _notifications.ShowWarning("Billing email required", "Enter a valid billing email address for Paystack checkout and your receipt.");
            return;
        }

        await RunBusyAsync(async () =>
        {
            DesktopCheckoutLaunchResult res;
            if (SelectedPlanForCheckout is not null)
            {
                var isRenewal = string.Equals(CurrentPlanTier, SelectedPlanForCheckout.Tier, StringComparison.OrdinalIgnoreCase) || IsSubscriptionExpired;
                res = await _billingService.InitializeSubscriptionCheckoutAsync(
                    SelectedPlanForCheckout.PlanDefinitionId,
                    BillingEmailInput.Trim(),
                    isRenewal,
                    isAnnual: IsYearlyBillingSelected);
            }
            else if (SelectedPackageForCheckout is not null)
            {
                res = await _billingService.InitializeCreditPackageCheckoutAsync(SelectedPackageForCheckout.PackageId, BillingEmailInput.Trim());
            }
            else
            {
                return;
            }

            if (!res.Succeeded || string.IsNullOrWhiteSpace(res.AuthorizationUrl))
            {
                CheckoutStage = CheckoutFlowStage.FailedOrCancelled;
                CheckoutResultMessage = res.ErrorMessage ?? "Checkout could not be initialized. Your current plan has not changed.";
                return;
            }

            ActivePaymentReference = res.Reference;
            CheckoutFinalPayableText = $"{res.Currency} {res.TotalPayablePesewas / 100m:N2}";
            CheckoutStage = CheckoutFlowStage.PendingPayment;

            Process.Start(new ProcessStartInfo(res.AuthorizationUrl) { UseShellExecute = true });
            _notifications.Show("Paystack checkout opened", "Complete payment in your browser, then return here and click Verify Payment.");
        }, "Preparing Paystack checkout…", "Could not start Paystack checkout.", _logger);
    }

    [RelayCommand]
    private async Task VerifyActivePaymentAsync()
    {
        if (string.IsNullOrWhiteSpace(ActivePaymentReference))
        {
            _notifications.ShowWarning("Payment reference missing", "Start a checkout first or enter your payment reference.");
            return;
        }

        await RunBusyAsync(async () =>
        {
            var res = await _billingService.VerifyPaymentAsync(ActivePaymentReference.Trim());
            if (res.Succeeded)
            {
                CheckoutStage = CheckoutFlowStage.VerifiedSuccess;
                CheckoutResultMessage = $"Payment verified ({res.Reference}). Your plan and entitlements have been updated immediately.";
                _notifications.ShowSuccess("Subscription updated", res.Message);
                await RefreshAllAsync();
            }
            else
            {
                CheckoutStage = CheckoutFlowStage.FailedOrCancelled;
                CheckoutResultMessage = $"Payment was not completed ({res.Message}). Your {CurrentPlanName} plan remains active.";
                _notifications.ShowWarning("Payment not completed", res.Message);
            }
        }, "Verifying payment with server…", "Could not verify payment.", _logger);
    }

    [RelayCommand]
    private async Task CancelSubscriptionAsync()
    {
        var ok = await _dialogService.ConfirmAsync(
            "Cancel subscription at period end?",
            "Your paid access remains active until the end of your current billing period. Your local workspaces, sources, and Personal AI providers remain untouched.",
            "Cancel at Period End",
            "Keep Subscription",
            isDestructive: true);
        if (!ok) return;

        if (await _billingService.CancelAtPeriodEndAsync())
        {
            _notifications.Show("Cancellation scheduled", "Your subscription will not renew at the end of the current period.");
            await RefreshAllAsync();
        }
    }

    [RelayCommand]
    private async Task ReactivateSubscriptionAsync()
    {
        if (await _billingService.ReactivateAsync())
        {
            _notifications.ShowSuccess("Subscription reactivated", "Your subscription will continue renewing normally.");
            await RefreshAllAsync();
        }
    }

    [RelayCommand]
    private async Task DownloadReceiptAsync(DesktopInvoiceDto? invoice)
    {
        if (invoice is null) return;
        var receipt = await _billingService.DownloadReceiptAsync(invoice.Id);
        if (receipt is null)
        {
            _notifications.ShowWarning("Receipt unavailable", "Could not download payment receipt.");
            return;
        }

        var dlg = new SaveFileDialog { FileName = $"{invoice.InvoiceNumber}.txt", Filter = "Text Receipt (*.txt)|*.txt" };
        if (dlg.ShowDialog() == true)
        {
            await File.WriteAllTextAsync(dlg.FileName, receipt.Value.Content);
            _notifications.ShowSuccess("Receipt saved", $"Saved receipt to {dlg.FileName}");
        }
    }

    private async Task EnterCheckoutReviewAsync()
    {
        CheckoutTaxLines.Clear();
        DesktopCheckoutQuoteDto? quote = null;

        if (SelectedPlanForCheckout is not null && SelectedPlanForCheckout.PlanDefinitionId != Guid.Empty)
        {
            var isRenewal = string.Equals(CurrentPlanTier, SelectedPlanForCheckout.Tier, StringComparison.OrdinalIgnoreCase) || IsSubscriptionExpired;
            quote = await _billingService.GetQuoteAsync(SelectedPlanForCheckout.PlanDefinitionId, null, isRenewal, isAnnual: IsYearlyBillingSelected);
        }
        else if (SelectedPackageForCheckout is not null)
        {
            quote = await _billingService.GetQuoteAsync(null, SelectedPackageForCheckout.PackageId);
        }

        if (quote is not null)
        {
            CheckoutItemTitle = quote.ItemName;
            CheckoutBasePriceText = quote.BasePriceDisplay;
            CheckoutTotalTaxText = quote.TotalTaxDisplay;
            CheckoutFinalPayableText = quote.TotalPayableDisplay;
            CheckoutTaxDisclosureText = quote.TaxDisclosure;
            var annualNote = IsYearlyBillingSelected && SelectedPlanForCheckout is not null
                ? "Payment is collected once for the entire year; monthly AI credits reset automatically each month across all 12 months. "
                : string.Empty;
            CheckoutRenewalTermsText = string.IsNullOrWhiteSpace(quote.SchedulingNote)
                ? $"{annualNote}Billed via Paystack (Ghanaian Mobile Money & Cards)."
                : $"{annualNote}{quote.SchedulingNote} Billed via Paystack (Ghanaian Mobile Money & Cards).";
            foreach (var line in quote.TaxLines) CheckoutTaxLines.Add(line);
        }
        else if (SelectedPlanForCheckout is not null)
        {
            var pesewas = IsYearlyBillingSelected && SelectedPlanForCheckout.AnnualBasePricePesewas.HasValue
                ? SelectedPlanForCheckout.AnnualBasePricePesewas.Value
                : SelectedPlanForCheckout.MonthlyBasePricePesewas;
            CheckoutBasePriceText = $"{SelectedPlanForCheckout.Currency} {pesewas / 100m:N2}";
            CheckoutTotalTaxText = "Calculated by server at checkout";
            CheckoutFinalPayableText = $"{CheckoutBasePriceText} + applicable taxes";
            CheckoutTaxDisclosureText = "Connect to the billing server to preview exact statutory tax lines before payment.";
        }

        CheckoutStage = CheckoutFlowStage.ReviewOrder;
    }

    private async Task ScheduleDowngradeCoreAsync(DesktopSubscriptionPlanDto targetPlan)
    {
        var ok = await _dialogService.ConfirmAsync(
            $"Downgrade to {targetPlan.Name}?",
            $"Your subscription will switch to {targetPlan.Name} at the end of your current billing period. Your local research workspaces and files are never deleted.",
            $"Downgrade to {targetPlan.Name}",
            "Cancel");
        if (!ok) return;

        if (await _billingService.ScheduleDowngradeAsync(targetPlan.PlanDefinitionId))
        {
            _notifications.ShowSuccess("Downgrade scheduled", $"Your account will move to {targetPlan.Name} at the end of this billing period.");
            await RefreshAllAsync();
        }
    }

    private void ApplyDashboard(DesktopSubscriptionDashboardDto dash)
    {
        CurrentPlanTier = dash.Subscription.PlanTier;
        CurrentPlanName = dash.Subscription.PlanName;
        SubscriptionStatusText = dash.Subscription.CancelAtPeriodEnd
            ? "Cancels at period end"
            : dash.Subscription.Status;
        CurrentPlanSummaryText = IsStarterPlan
            ? "Full offline academic research, local workspaces, and Personal or Local AI providers included free."
            : $"{dash.Subscription.PlanName} plan active with Managed Skilite Cloud AI and cloud workspace sync.";

        ActiveBillingCycleLabel = dash.Subscription.BillingCycle;
        IsSubscriptionExpired = string.Equals(dash.Subscription.Status, "Expired", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(dash.Subscription.Status, "PastDue", StringComparison.OrdinalIgnoreCase);

        RenewalDateText = dash.Subscription.CurrentPeriodEndUtc?.ToLocalTime().ToString("dd MMMM yyyy") ?? string.Empty;
        NextCreditResetText = (dash.Subscription.NextCreditResetUtc ?? dash.Credits.NextResetUtc)?.ToLocalTime().ToString("dd MMMM yyyy") ?? string.Empty;
        ResetCountdownText = !string.IsNullOrEmpty(NextCreditResetText)
            ? $"{NextCreditResetText} ({dash.Credits.ResetCountdownText})"
            : dash.Credits.ResetCountdownText;
        StorageEntitlementText = dash.Subscription.StorageStatusNote;

        AllocatedCredits = dash.Credits.SubscriptionAllocatedCredits;
        RemainingCredits = dash.Credits.SubscriptionRemainingCredits;
        PurchasedCredits = dash.Credits.PurchasedRemainingCredits;
        ReservedCredits = dash.Credits.ReservedCredits;
        CreditUsagePercent = dash.Credits.SubscriptionAllocatedCredits > 0
            ? Math.Clamp((double)dash.Credits.SubscriptionConsumedCredits / dash.Credits.SubscriptionAllocatedCredits * 100.0, 0, 100)
            : 0;
        IsCreditsLowOrExhausted = !IsStarterPlan && !IsSubscriptionExpired &&
                                  (dash.Credits.TotalAvailableCredits <= 25 || (AllocatedCredits > 0 && RemainingCredits <= AllocatedCredits * 0.1));

        CanCancelSubscription = !IsStarterPlan && dash.Subscription.Status == "Active";
        CanReactivateSubscription = !IsStarterPlan && dash.Subscription.Status == "CancelAtPeriodEnd";

        _cachedServerPlans = dash.AvailablePlans;
        RebuildPlanCards(dash.AvailablePlans, CurrentPlanTier);

        CreditPackages.Clear();
        if (!IsStarterPlan)
        {
            foreach (var c in dash.AvailableCreditPackages) CreditPackages.Add(c);
        }

        Payments.Clear();
        foreach (var p in dash.RecentPayments) Payments.Add(p);
        Invoices.Clear();
        foreach (var i in dash.RecentInvoices) Invoices.Add(i);
        HasPaymentsOrInvoices = Payments.Count > 0 || Invoices.Count > 0;
    }

    private void ApplyStarterDefaults()
    {
        CurrentPlanTier = "Starter";
        CurrentPlanName = "Starter";
        SubscriptionStatusText = "Free";
        CurrentPlanSummaryText = "Full offline academic research, local workspaces, and Personal or Local AI providers included free.";
        RenewalDateText = string.Empty;
        ResetCountdownText = string.Empty;
        StorageEntitlementText = "Local workspace storage";
        AllocatedCredits = 0;
        RemainingCredits = 0;
        PurchasedCredits = 0;
        ReservedCredits = 0;
        CreditUsagePercent = 0;
        CanCancelSubscription = false;
        CanReactivateSubscription = false;
        CreditPackages.Clear();
        Payments.Clear();
        Invoices.Clear();
        HasPaymentsOrInvoices = false;

        var defaultPlans = new List<DesktopSubscriptionPlanDto>
        {
            new(Guid.Empty, "starter", 1, "Starter", "Starter", "Offline-first desktop research with full Personal & Local AI support.", "GHS", 0, null, 0, [], 0, 0, false, true),
            new(Guid.Empty, "companion", 1, "Companion", "Companion", "Managed Skilite Cloud AI, monthly AI credits, and 10 GB cloud workspace sync & backups.", "GHS", 4500, 45000, 500, ["gpt-4o-mini", "text-embedding-3-small"], 200, 10, false, true),
            new(Guid.Empty, "platinum", 1, "Platinum", "Platinum", "Higher monthly AI credit allowance, advanced managed models, priority support, and 50 GB cloud storage.", "GHS", 12000, 120000, 1500, ["gpt-4o-mini", "gpt-4.1-mini", "text-embedding-3-small"], 600, 50, true, true)
        };
        _cachedServerPlans = defaultPlans;
        RebuildPlanCards(defaultPlans, "Starter");
    }

    private void RebuildPlanCards(IReadOnlyList<DesktopSubscriptionPlanDto> plans, string currentTier)
    {
        PlanCards.Clear();
        var currentRank = TierRank(currentTier);

        foreach (var plan in plans.OrderBy(p => TierRank(p.Tier)))
        {
            var rank = TierRank(plan.Tier);
            PlanCardActionKind kind;
            string label;
            bool enabled;

            if (rank == currentRank)
            {
                kind = PlanCardActionKind.Current;
                label = "Current Plan";
                enabled = false;
            }
            else if (rank > currentRank)
            {
                kind = PlanCardActionKind.Upgrade;
                label = $"Upgrade to {plan.Name}";
                enabled = true;
            }
            else
            {
                kind = PlanCardActionKind.Downgrade;
                label = $"Downgrade to {plan.Name}";
                enabled = true;
            }

            PlanCards.Add(new PlanCardItem(
                plan,
                IsCurrentPlan: rank == currentRank,
                IsRecommended: string.Equals(plan.Tier, "Companion", StringComparison.OrdinalIgnoreCase),
                ActionKind: kind,
                ActionLabel: label,
                IsActionEnabled: enabled,
                Highlights: BuildHighlights(plan),
                IsAnnualSelected: IsYearlyBillingSelected));
        }
    }

    private static int TierRank(string tier) => tier.Trim().ToLowerInvariant() switch
    {
        "companion" => 1,
        "platinum" => 2,
        _ => 0
    };

    private static IReadOnlyList<string> BuildHighlights(DesktopSubscriptionPlanDto p) => p.Tier.ToLowerInvariant() switch
    {
        "companion" =>
        [
            "Managed Skilite Cloud AI gateway (no vendor API key needed)",
            $"{p.MonthlyCreditAllowance:N0} monthly AI credits + add-on credit packs",
            $"{p.FutureCloudStorageGb} GB cloud workspace sync & immutable backups",
            "Includes all Starter offline & Personal AI capabilities"
        ],
        "platinum" =>
        [
            "Advanced managed AI models & highest request limits",
            $"{p.MonthlyCreditAllowance:N0} monthly AI credits + add-on credit packs",
            $"{p.FutureCloudStorageGb} GB cloud workspace sync & 90-day backups",
            "Priority academic support"
        ],
        _ =>
        [
            "Unlimited local workspaces, Research Starter & PDF/DOCX templates",
            "Local Academic Source Library, Project Evidence & local RAG",
            "Connect your own OpenAI, Gemini, Anthropic, Compatible, or Ollama AI",
            "No online account or payment required"
        ]
    };
}
