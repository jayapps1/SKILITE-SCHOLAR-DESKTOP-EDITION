using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using SkiliteScholar.Application.Cloud;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class SettingsViewModel
{
    public ObservableCollection<DesktopSubscriptionPlanDto> BillingPlans { get; } = [];
    public ObservableCollection<DesktopCreditPackageDto> BillingCreditPackages { get; } = [];
    public ObservableCollection<DesktopModelUsageDto> BillingUsageByModel { get; } = [];
    public ObservableCollection<DesktopPaymentDto> BillingPayments { get; } = [];
    public ObservableCollection<DesktopInvoiceDto> BillingInvoices { get; } = [];

    [ObservableProperty] public partial bool HasBillingDashboard { get; set; }
    [ObservableProperty] public partial string BillingPlanName { get; set; } = "Starter";
    [ObservableProperty] public partial string BillingStatusText { get; set; } = "Free (Offline-first)";
    [ObservableProperty] public partial string BillingRenewalDateText { get; set; } = "—";
    [ObservableProperty] public partial string BillingResetCountdownText { get; set; } = "No active paid billing cycle";
    [ObservableProperty] public partial string BillingStorageEntitlementText { get; set; } = "Local workspace storage only. Upgrade to Companion or Platinum for cloud workspace sync and backups.";
    [ObservableProperty] public partial int BillingAllocatedCredits { get; set; }
    [ObservableProperty] public partial int BillingRemainingCredits { get; set; }
    [ObservableProperty] public partial int BillingPurchasedCredits { get; set; }
    [ObservableProperty] public partial int BillingReservedCredits { get; set; }
    [ObservableProperty] public partial double BillingCreditUsagePercent { get; set; }
    [ObservableProperty] public partial string BillingEmailInput { get; set; } = string.Empty;
    [ObservableProperty] public partial string PendingPaymentReference { get; set; } = string.Empty;
    [ObservableProperty] public partial bool CanCancelSubscription { get; set; }
    [ObservableProperty] public partial bool CanReactivateSubscription { get; set; }

    private async Task LoadBillingDashboardAsync()
    {
        try
        {
            var dash = await _cloudBillingService.GetDashboardAsync();
            if (dash is null)
            {
                HasBillingDashboard = false;
                return;
            }

            HasBillingDashboard = true;
            BillingPlanName = dash.Subscription.PlanName;
            BillingStatusText = dash.Subscription.CancelAtPeriodEnd
                ? $"{dash.Subscription.Status} (cancels at period end)"
                : dash.Subscription.Status;
            BillingRenewalDateText = dash.Subscription.CurrentPeriodEndUtc.HasValue
                ? dash.Subscription.CurrentPeriodEndUtc.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm")
                : "No renewal scheduled";
            BillingResetCountdownText = dash.Credits.ResetCountdownText;
            BillingStorageEntitlementText = dash.Subscription.StorageStatusNote;

            BillingAllocatedCredits = dash.Credits.SubscriptionAllocatedCredits;
            BillingRemainingCredits = dash.Credits.SubscriptionRemainingCredits;
            BillingPurchasedCredits = dash.Credits.PurchasedRemainingCredits;
            BillingReservedCredits = dash.Credits.ReservedCredits;
            BillingCreditUsagePercent = dash.Credits.SubscriptionAllocatedCredits > 0
                ? Math.Clamp((double)dash.Credits.SubscriptionConsumedCredits / dash.Credits.SubscriptionAllocatedCredits * 100.0, 0, 100)
                : 0;

            CanCancelSubscription = dash.Subscription.Status == "Active" && dash.Subscription.PlanTier != "Starter";
            CanReactivateSubscription = dash.Subscription.Status == "CancelAtPeriodEnd";

            BillingPlans.Clear();
            foreach (var p in dash.AvailablePlans) BillingPlans.Add(p);

            BillingCreditPackages.Clear();
            foreach (var c in dash.AvailableCreditPackages) BillingCreditPackages.Add(c);

            BillingUsageByModel.Clear();
            foreach (var u in dash.UsageByModel) BillingUsageByModel.Add(u);

            BillingPayments.Clear();
            foreach (var p in dash.RecentPayments) BillingPayments.Add(p);

            BillingInvoices.Clear();
            foreach (var i in dash.RecentInvoices) BillingInvoices.Add(i);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not load subscription dashboard.");
            HasBillingDashboard = false;
        }
    }

    [RelayCommand]
    private async Task RefreshSubscriptionDashboardAsync()
    {
        await RefreshCloudStatusAsync();
        await LoadBillingDashboardAsync();
    }

    [RelayCommand]
    private async Task UpgradeToPlanAsync(DesktopSubscriptionPlanDto? plan)
    {
        if (plan is null || plan.MonthlyBasePricePesewas == 0) return;
        if (string.IsNullOrWhiteSpace(BillingEmailInput) || !BillingEmailInput.Contains('@'))
        {
            _notifications.ShowWarning("Billing email required", "Enter a billing email address for Paystack checkout and your payment receipt.");
            return;
        }

        IsCloudBusy = true;
        try
        {
            var isRenewal = string.Equals(BillingPlanName, plan.Name, StringComparison.OrdinalIgnoreCase);
            var res = await _cloudBillingService.InitializeSubscriptionCheckoutAsync(plan.PlanDefinitionId, BillingEmailInput.Trim(), isRenewal);
            if (!res.Succeeded || string.IsNullOrWhiteSpace(res.AuthorizationUrl))
            {
                _notifications.ShowWarning("Checkout notice", res.ErrorMessage ?? "Could not initialize Paystack checkout.");
                return;
            }

            PendingPaymentReference = res.Reference;
            Process.Start(new ProcessStartInfo(res.AuthorizationUrl) { UseShellExecute = true });
            _notifications.Show("Paystack checkout opened", $"Complete payment in your browser ({res.EnvironmentMode} mode), then click Verify Payment for reference {res.Reference}.");
        }
        finally
        {
            IsCloudBusy = false;
        }
    }

    [RelayCommand]
    private async Task BuyCreditPackageAsync(DesktopCreditPackageDto? pack)
    {
        if (pack is null) return;
        if (string.IsNullOrWhiteSpace(BillingEmailInput) || !BillingEmailInput.Contains('@'))
        {
            _notifications.ShowWarning("Billing email required", "Enter a billing email address for Paystack checkout.");
            return;
        }

        IsCloudBusy = true;
        try
        {
            var res = await _cloudBillingService.InitializeCreditPackageCheckoutAsync(pack.PackageId, BillingEmailInput.Trim());
            if (!res.Succeeded || string.IsNullOrWhiteSpace(res.AuthorizationUrl))
            {
                _notifications.ShowWarning("Credit purchase notice", res.ErrorMessage ?? "Could not initialize credit purchase.");
                return;
            }

            PendingPaymentReference = res.Reference;
            Process.Start(new ProcessStartInfo(res.AuthorizationUrl) { UseShellExecute = true });
            _notifications.Show("Paystack checkout opened", $"Complete payment in your browser, then click Verify Payment for reference {res.Reference}.");
        }
        finally
        {
            IsCloudBusy = false;
        }
    }

    [RelayCommand]
    private async Task VerifyPendingPaymentAsync()
    {
        if (string.IsNullOrWhiteSpace(PendingPaymentReference))
        {
            _notifications.ShowWarning("No payment reference", "Enter or initialize a payment reference to verify with the server.");
            return;
        }

        IsCloudBusy = true;
        try
        {
            var res = await _cloudBillingService.VerifyPaymentAsync(PendingPaymentReference.Trim());
            if (res.Succeeded)
            {
                _notifications.ShowSuccess("Payment verified", res.Message);
                await RefreshSubscriptionDashboardAsync();
            }
            else
            {
                _notifications.ShowWarning("Payment verification", res.Message);
            }
        }
        finally
        {
            IsCloudBusy = false;
        }
    }

    [RelayCommand]
    private async Task ScheduleDowngradeToPlanAsync(DesktopSubscriptionPlanDto? plan)
    {
        if (plan is null) return;
        var ok = await _dialogService.ConfirmAsync(
            "Schedule plan downgrade?",
            $"Schedule downgrade to {plan.Name} at the end of your current billing period? Your local research files are never deleted.",
            "Schedule Downgrade",
            "Cancel");
        if (!ok) return;

        if (await _cloudBillingService.ScheduleDowngradeAsync(plan.PlanDefinitionId))
        {
            _notifications.ShowSuccess("Downgrade scheduled", $"Your account will transition to {plan.Name} at the next billing period.");
            await LoadBillingDashboardAsync();
        }
    }

    [RelayCommand]
    private async Task CancelSubscriptionAsync()
    {
        var ok = await _dialogService.ConfirmAsync(
            "Cancel subscription at period end?",
            "Your paid access remains active until the end of the current billing period. Your local workspaces, sources, and Personal API access remain untouched.",
            "Cancel at Period End",
            "Keep Subscription",
            isDestructive: true);
        if (!ok) return;

        if (await _cloudBillingService.CancelAtPeriodEndAsync())
        {
            _notifications.Show("Cancellation scheduled", "Subscription will not renew at the end of the current period.");
            await LoadBillingDashboardAsync();
        }
    }

    [RelayCommand]
    private async Task ReactivateSubscriptionAsync()
    {
        if (await _cloudBillingService.ReactivateAsync())
        {
            _notifications.ShowSuccess("Subscription reactivated", "Scheduled cancellation has been cleared.");
            await LoadBillingDashboardAsync();
        }
    }

    [RelayCommand]
    private async Task DownloadInvoiceReceiptAsync(DesktopInvoiceDto? invoice)
    {
        if (invoice is null) return;
        var receipt = await _cloudBillingService.DownloadReceiptAsync(invoice.Id);
        if (receipt is null)
        {
            _notifications.ShowWarning("Receipt unavailable", "Could not download payment receipt.");
            return;
        }

        var dlg = new SaveFileDialog
        {
            FileName = $"{invoice.InvoiceNumber}.txt",
            Filter = "Text Receipt (*.txt)|*.txt"
        };
        if (dlg.ShowDialog() == true)
        {
            await File.WriteAllTextAsync(dlg.FileName, receipt.Value.Content);
            _notifications.ShowSuccess("Receipt saved", $"Saved payment receipt to {dlg.FileName}");
        }
    }
}
