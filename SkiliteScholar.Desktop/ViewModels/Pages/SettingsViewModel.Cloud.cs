using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Cloud;
using SkiliteScholar.Domain.AI;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class SettingsViewModel
{
    public ObservableCollection<CloudPlanInfoDto> SubscriptionPlans { get; } = [];
    public ObservableCollection<string> CloudAllowedModels { get; } = [];

    [ObservableProperty] public partial string ActiveAiAccessMethodLabel { get; set; } = "Personal API";
    [ObservableProperty] public partial bool IsUsingSkiliteCloudAi { get; set; }

    [ObservableProperty] public partial bool IsCloudLinked { get; set; }
    [ObservableProperty] public partial bool IsCloudBusy { get; set; }
    [ObservableProperty] public partial string CloudConnectionStatusLabel { get; set; } = "Disconnected";
    [ObservableProperty] public partial string CloudConnectionDetail { get; set; } = "Not connected to Skilite Cloud. Offline research and Personal API remain fully available.";
    [ObservableProperty] public partial string CloudLinkedAccountText { get; set; } = "Not linked";
    [ObservableProperty] public partial string CloudPlanTierText { get; set; } = "Starter (Local)";
    [ObservableProperty] public partial string CloudManagedAiAvailabilityText { get; set; } = "Unavailable — link a Skilite Cloud account with a Companion or Platinum entitlement.";
    [ObservableProperty] public partial string CloudUsageOverviewText { get; set; } = "Connect Skilite Cloud to view authoritative server-side managed usage (tracked separately from Personal API usage).";
    [ObservableProperty] public partial string CloudGatewayUrlText { get; set; } = string.Empty;
    [ObservableProperty] public partial string CloudLinkTotpCode { get; set; } = string.Empty;

    private async Task LoadCloudStateAsync()
    {
        try
        {
            var activeKind = await _aiConfigService.GetActiveProviderKindAsync();
            IsUsingSkiliteCloudAi = activeKind == AiProviderKind.SkiliteCloud;
            ActiveAiAccessMethodLabel = await ResolveActiveAccessMethodLabelAsync(IsUsingSkiliteCloudAi);

            var status = await _cloudConnectionService.GetStatusAsync(refreshFromServer: false);
            ApplyCloudStatus(status);

            var plans = await _cloudAccountService.GetPlanCatalogAsync();
            SubscriptionPlans.Clear();
            foreach (var p in plans) SubscriptionPlans.Add(p);

            if (status.IsLinked && status.State == CloudConnectionState.Connected)
            {
                await RefreshCloudUsageAndEntitlementsAsync();
            }
        }
        catch (UnauthorizedAccessException)
        {
            // Expected when Settings is viewed before signing in.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load Skilite Cloud status (offline mode remains active).");
        }
    }

    private void ClearPendingCloudInputs() => CloudLinkTotpCode = string.Empty;

    private void ApplyCloudStatus(CloudConnectionStatusDto status)
    {
        IsCloudLinked = status.IsLinked;
        CloudGatewayUrlText = status.GatewayBaseUrl;
        CloudConnectionStatusLabel = status.State switch
        {
            CloudConnectionState.Connected => "Connected",
            CloudConnectionState.SessionExpired => "Session Expired / Revoked",
            CloudConnectionState.Offline => "Cloud Offline",
            CloudConnectionState.Error => "Connection Error",
            _ => "Disconnected"
        };
        CloudConnectionDetail = status.StatusMessage;
        CloudLinkedAccountText = status.IsLinked
            ? $"{status.DisplayName ?? status.Email ?? "Linked Cloud Account"}{(string.IsNullOrWhiteSpace(status.Email) ? string.Empty : $" ({status.Email})")}"
            : "Not linked";
        CloudPlanTierText = SkiliteScholar.Application.AI.CloudPlanNameFormatter.Format(status.PlanTier);
        CloudManagedAiAvailabilityText = status.ManagedAiEnabled
            ? "Enabled (Server-entitled managed AI ready)"
            : "Not entitled on current plan (Personal API remains available)";
    }

    private async Task RefreshCloudUsageAndEntitlementsAsync()
    {
        try
        {
            var ent = await _cloudEntitlementService.GetCurrentEntitlementAsync();
            CloudAllowedModels.Clear();
            if (ent is not null)
            {
                var normalizedPlan = SkiliteScholar.Application.AI.CloudPlanNameFormatter.Format(ent.PlanTier);
                CloudPlanTierText = normalizedPlan;
                CloudManagedAiAvailabilityText = ent.ManagedAiEnabled
                    ? $"Enabled ({normalizedPlan} · {ent.TodayRequestCount}/{ent.DailyRequestLimit} daily requests used)"
                    : ent.EntitlementNotice;
                foreach (var m in ent.AllowedModels) CloudAllowedModels.Add(m);
            }

            var usage = await _cloudUsageService.GetCurrentUsageSummaryAsync();
            if (usage is not null)
            {
                CloudUsageOverviewText =
                    $"Server-recorded Managed AI usage: {usage.TotalRequests} total requests ({usage.SuccessfulRequests} succeeded, {usage.TodayRequests} today) · " +
                    $"In: {usage.TotalInputTokens:N0} · Out: {usage.TotalOutputTokens:N0} · Emb: {usage.TotalEmbeddingTokens:N0} tokens. " +
                    usage.AccountingNotice;
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not refresh cloud usage/entitlements (cloud may be offline).");
        }
    }

    private async Task<string> ResolveActiveAccessMethodLabelAsync(bool isCloud)
    {
        if (isCloud) return "Skilite Cloud AI (Managed Gateway)";
        if (_aiProfileService is not null)
        {
            var profiles = await _aiProfileService.ListForCurrentResearcherAsync();
            var activePersonal = profiles
                .Where(p => p.IsEnabled && p.AdapterKind != AiAdapterKind.SkiliteCloudManaged)
                .OrderByDescending(p => p.IsDefaultGeneration)
                .FirstOrDefault();
            if (activePersonal is not null)
                return $"Personal API ({activePersonal.ProviderDisplayName})";
        }
        return HasAiApiKeyConfigured ? "Personal API (OpenAI)" : "Personal API (Not configured)";
    }

    [RelayCommand]
    private async Task UsePersonalApiAsync()
    {
        if (!IsUsingSkiliteCloudAi) return;
        await _aiConfigService.SetActiveProviderKindAsync(AiProviderKind.OpenAi);
        IsUsingSkiliteCloudAi = false;
        ActiveAiAccessMethodLabel = await ResolveActiveAccessMethodLabelAsync(false);
        _notifications.ShowSuccess("AI access method updated", $"Switched to {ActiveAiAccessMethodLabel}. Your personal provider configuration and local usage tracking will be used.");
    }

    [RelayCommand]
    private async Task UseSkiliteCloudAiAsync()
    {
        if (IsUsingSkiliteCloudAi) return;
        if (!IsCloudLinked)
        {
            _notifications.ShowWarning("Skilite Cloud not connected", "Connect and verify your Skilite Cloud account before switching to Managed Cloud AI.");
            return;
        }

        var confirmed = await _dialogService.ConfirmAsync(
            "Switch to Skilite Cloud AI?",
            "AI requests will be routed through the managed Skilite Cloud Gateway under your linked cloud account's server-side entitlement. You can switch back to Personal API at any time.",
            "Use Skilite Cloud AI",
            "Cancel");
        if (!confirmed) return;

        await _aiConfigService.SetActiveProviderKindAsync(AiProviderKind.SkiliteCloud);
        IsUsingSkiliteCloudAi = true;
        ActiveAiAccessMethodLabel = "Skilite Cloud AI (Managed Gateway)";
        _notifications.ShowSuccess("AI access method updated", "Switched to Skilite Cloud AI (Managed Gateway).");
    }

    [RelayCommand]
    private async Task ConnectSkiliteCloudAsync()
    {
        if (string.IsNullOrWhiteSpace(CloudLinkTotpCode))
        {
            _notifications.ShowWarning("Fresh verification required", "Enter your current 6-digit authenticator code before linking Skilite Cloud.");
            return;
        }

        IsCloudBusy = true;
        try
        {
            var outcome = await _cloudConnectionService.ConnectWithBrowserAsync(CloudLinkTotpCode.Trim());
            CloudLinkTotpCode = string.Empty;
            ApplyCloudStatus(outcome.Status);

            if (outcome.Succeeded)
            {
                await RefreshCloudUsageAndEntitlementsAsync();
                _notifications.ShowSuccess("Skilite Cloud connected", "Your desktop installation is now linked to your verified online account.");
            }
            else
            {
                _notifications.ShowWarning("Cloud connection notice", outcome.ErrorMessage ?? "Could not complete Skilite Cloud sign-in.");
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Skilite Cloud connect failed.");
            _notifications.ShowError("Cloud connection failed", ex.Message);
        }
        finally
        {
            IsCloudBusy = false;
        }
    }

    [RelayCommand]
    private async Task DisconnectSkiliteCloudAsync()
    {
        var confirmed = await _dialogService.ConfirmAsync(
            "Disconnect Skilite Cloud?",
            "Revoke this device's Skilite Cloud session and remove the stored cloud token? All local research data and Personal API settings remain untouched.",
            "Disconnect",
            "Cancel",
            isDestructive: true);
        if (!confirmed) return;

        IsCloudBusy = true;
        try
        {
            var status = await _cloudConnectionService.DisconnectAsync();
            ApplyCloudStatus(status);
            CloudAllowedModels.Clear();
            CloudUsageOverviewText = "Disconnected from Skilite Cloud.";

            if (IsUsingSkiliteCloudAi)
            {
                await _aiConfigService.SetActiveProviderKindAsync(AiProviderKind.OpenAi);
                IsUsingSkiliteCloudAi = false;
                ActiveAiAccessMethodLabel = "Personal API (OpenAI)";
            }

            _notifications.Show("Skilite Cloud disconnected", "Device session revoked and local cloud token removed.");
        }
        finally
        {
            IsCloudBusy = false;
        }
    }

    [RelayCommand]
    private async Task RefreshCloudStatusAsync()
    {
        IsCloudBusy = true;
        try
        {
            var status = await _cloudConnectionService.GetStatusAsync(refreshFromServer: true);
            ApplyCloudStatus(status);
            if (status.IsLinked && status.State == CloudConnectionState.Connected)
            {
                await RefreshCloudUsageAndEntitlementsAsync();
            }
        }
        finally
        {
            IsCloudBusy = false;
        }
    }

    [RelayCommand]
    private async Task TestCloudConnectionAsync()
    {
        IsCloudBusy = true;
        try
        {
            var res = await _cloudConnectionService.TestConnectionAsync();
            if (res.Succeeded)
            {
                _notifications.ShowSuccess("Skilite Cloud test succeeded", res.Message);
            }
            else
            {
                _notifications.ShowWarning("Skilite Cloud test notice", res.Message);
            }
            await RefreshCloudStatusAsync();
        }
        finally
        {
            IsCloudBusy = false;
        }
    }
}
