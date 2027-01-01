using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Domain.AI;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed partial class SettingsViewModel
{
    public IReadOnlyList<AiProviderDescriptor> AiProviders { get; private set; } = [];
    public ObservableCollection<string> AvailableGenerationModels { get; } = [];
    public ObservableCollection<string> AvailableEmbeddingModels { get; } = [];
    public ObservableCollection<AiModelUsageBreakdown> UsageByModel { get; } = [];
    public ObservableCollection<AiUsageRecordDto> RecentUsageRecords { get; } = [];

    public IReadOnlyList<string> UsageRangeOptions { get; } = ["Last 7 days", "Last 30 days", "All time"];

    public string AiPrivacyNotice => $"{AiPrivacyPolicy.LocalOnlyNotice} {AiPrivacyPolicy.PersonalDataExclusionNotice}";
    public string AiDpapiNotice => AiPrivacyPolicy.DpapiLimitationNotice;

    [ObservableProperty] public partial AiProviderDescriptor? SelectedAiProvider { get; set; }
    [ObservableProperty] public partial bool HasAiApiKeyConfigured { get; set; }
    [ObservableProperty] public partial string AiCredentialStatusText { get; set; } = "Not Configured";
    [ObservableProperty] public partial string AiConnectionStatusLabel { get; set; } = "Not Configured";
    [ObservableProperty] public partial string AiConnectionStatusDetail { get; set; } = "Enter your personal OpenAI API key to enable optional AI features.";
    [ObservableProperty] public partial string PendingApiKeyInput { get; set; } = string.Empty;

    [ObservableProperty] public partial string SelectedGenerationModel { get; set; } = AiProviderConfiguration.DefaultGenerationModel;
    [ObservableProperty] public partial string SelectedEmbeddingModel { get; set; } = AiProviderConfiguration.DefaultEmbeddingModel;
    [ObservableProperty] public partial int AiEmbeddingModelRevision { get; set; } = 1;
    [ObservableProperty] public partial int AiRequestTimeoutSeconds { get; set; } = AiProviderConfiguration.DefaultTimeoutSeconds;
    [ObservableProperty] public partial int AiMaxRequestTokens { get; set; } = AiProviderConfiguration.DefaultMaxRequestTokens;
    [ObservableProperty] public partial int AiMaxConcurrentRequests { get; set; } = AiProviderConfiguration.DefaultMaxConcurrentRequests;
    [ObservableProperty] public partial string AiDailyRequestLimitText { get; set; } = "200";
    [ObservableProperty] public partial string AiMonthlySpendLimitText { get; set; } = "25.00";
    [ObservableProperty] public partial bool AiEnforceLocalLimits { get; set; } = true;

    [ObservableProperty] public partial bool IsAiTesting { get; set; }
    [ObservableProperty] public partial string SelectedUsageRange { get; set; } = "Last 30 days";
    [ObservableProperty] public partial int UsageTotalRequests { get; set; }
    [ObservableProperty] public partial int UsageSuccessfulRequests { get; set; }
    [ObservableProperty] public partial int UsageFailedRequests { get; set; }
    [ObservableProperty] public partial int UsageInputTokens { get; set; }
    [ObservableProperty] public partial int UsageOutputTokens { get; set; }
    [ObservableProperty] public partial int UsageEmbeddingTokens { get; set; }
    [ObservableProperty] public partial int UsageTodayRequests { get; set; }
    [ObservableProperty] public partial int UsageMonthRequests { get; set; }
    [ObservableProperty] public partial string UsageMonthSpendText { get; set; } = "—";
    [ObservableProperty] public partial string UsagePricingDisclaimer { get; set; } = "Token counts reflect provider-reported usage where available. Cost figures are local estimates only, not official provider bills.";

    public event EventHandler? ClearApiKeyBoxRequested;

    partial void OnSelectedUsageRangeChanged(string value)
    {
        if (!_isApplying)
        {
            _ = RefreshAiUsageAsync();
        }
    }

    private void InitializeAiDefaults()
    {
        AiProviders = _aiConfigService.GetSupportedProviders();
        SelectedAiProvider = AiProviders.FirstOrDefault(p => p.Kind == AiProviderKind.OpenAi);
        PopulateModelLists(_aiModelCatalogService.GetKnownFallbackModels(AiProviderKind.OpenAi));
    }

    private async Task LoadAiSettingsAndUsageAsync()
    {
        try
        {
            var cfg = await _aiConfigService.GetForCurrentResearcherAsync(AiProviderKind.OpenAi);
            ApplyAiConfiguration(cfg);

            // Batch 6A.3 (API-20 / UX-12): Access-method-aware authoritative AI Research Configuration summary.
            // Never displays Personal API models while Skilite Cloud AI is active, and never uses alphabetical FirstOrDefault.
            var activeKind = await _aiConfigService.GetActiveProviderKindAsync();
            if (activeKind == AiProviderKind.SkiliteCloud)
            {
                if (_aiHealthService is not null)
                {
                    var dash = await _aiHealthService.GetDashboardAsync(refreshProviderBalances: false);
                    HasAiApiKeyConfigured = dash.CloudConnected;
                    AiCredentialStatusText = dash.CloudConnected
                        ? $"Skilite Cloud AI · Plan: {dash.CloudPlanDisplayName} · Automatic (managed by Skilite)"
                        : "Skilite Cloud AI · Not Connected";
                    AiConnectionStatusLabel = dash.CloudConnected ? "Connected" : "Not Connected";
                    AiConnectionStatusDetail = dash.CloudStatusMessage;
                    SelectedGenerationModel = "Automatic (managed by Skilite)";
                    SelectedEmbeddingModel = "Automatic (managed by Skilite)";
                }
                else
                {
                    AiCredentialStatusText = "Skilite Cloud AI · Automatic (managed by Skilite)";
                    SelectedGenerationModel = "Automatic (managed by Skilite)";
                    SelectedEmbeddingModel = "Automatic (managed by Skilite)";
                }
            }
            else if (_aiProfileService is not null)
            {
                var profiles = await _aiProfileService.ListForCurrentResearcherAsync();
                var genRoute = _aiRoutingService is not null
                    ? await _aiRoutingService.ResolveEffectiveRouteAsync(AiTaskRole.GeneralGenerationDefault)
                    : null;
                var embRoute = _aiRoutingService is not null
                    ? await _aiRoutingService.ResolveEffectiveRouteAsync(AiTaskRole.GeneralEmbeddingDefault)
                    : null;

                var activePersonal = genRoute?.Profile
                    ?? profiles.Where(p => p.IsEnabled &&
                                           (activeKind == AiProviderKind.Ollama
                                               ? p.AdapterKind == AiAdapterKind.OllamaLocal
                                               : p.AdapterKind != AiAdapterKind.SkiliteCloudManaged))
                        .OrderByDescending(p => p.IsDefaultGeneration)
                        .FirstOrDefault();

                if (activePersonal is not null && (activePersonal.HasCredentialConfigured || activePersonal.AdapterKind == AiAdapterKind.OllamaLocal))
                {
                    HasAiApiKeyConfigured = activePersonal.HasCredentialConfigured || activePersonal.AdapterKind == AiAdapterKind.OllamaLocal;
                    AiCredentialStatusText = activePersonal.AdapterKind == AiAdapterKind.OllamaLocal
                        ? $"Local AI ({activePersonal.ProviderDisplayName} · {activePersonal.BaseUrl})"
                        : $"Personal API ({activePersonal.ProviderDisplayName} · {activePersonal.MaskedCredentialHint ?? "••••••••"})";

                    var genModel = genRoute?.ModelId
                        ?? AiModelRecommendationPolicy.SelectRecommendedGenerationModel(activePersonal.AdapterKind, activePersonal.ProviderPresetId, activePersonal.Models)?.ModelId;
                    if (!string.IsNullOrWhiteSpace(genModel))
                    {
                        SelectedGenerationModel = genModel;
                        EnsureModelInCollection(AvailableGenerationModels, genModel);
                    }

                    var embProfile = embRoute?.Profile
                        ?? profiles.FirstOrDefault(p => p.IsEnabled && p.IsDefaultEmbedding && p.AdapterKind != AiAdapterKind.SkiliteCloudManaged)
                        ?? activePersonal;
                    var embModel = embRoute?.ModelId
                        ?? AiModelRecommendationPolicy.SelectRecommendedEmbeddingModel(embProfile.AdapterKind, embProfile.Models)?.ModelId;
                    if (!string.IsNullOrWhiteSpace(embModel))
                    {
                        SelectedEmbeddingModel = embModel;
                        EnsureModelInCollection(AvailableEmbeddingModels, embModel);
                    }

                    if (_aiHealthService is not null)
                    {
                        var dash = await _aiHealthService.GetDashboardAsync(refreshProviderBalances: false);
                        var snap = dash.PersonalProviders.FirstOrDefault(s => s.ProfileId == activePersonal.Id);
                        AiConnectionStatusLabel = snap is not null
                            ? $"{snap.ConnectionReadiness} · Generation: {snap.GenerationReadiness}"
                            : activePersonal.StatusBadgeText;
                        AiConnectionStatusDetail = dash.ActiveWarnings.FirstOrDefault()?.Message
                            ?? (string.IsNullOrWhiteSpace(activePersonal.LastConnectionMessage)
                                ? $"{activePersonal.ConnectionName} saved locally."
                                : activePersonal.LastConnectionMessage);
                    }
                    else
                    {
                        AiConnectionStatusLabel = activePersonal.StatusBadgeText;
                        AiConnectionStatusDetail = string.IsNullOrWhiteSpace(activePersonal.LastConnectionMessage)
                            ? $"{activePersonal.ConnectionName} saved locally."
                            : activePersonal.LastConnectionMessage;
                    }
                }
            }

            await RefreshAiUsageAsync();
        }
        catch (UnauthorizedAccessException)
        {
            // Expected when Settings is opened before authentication or while locked.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load AI configuration.");
        }
    }

    private void ClearPendingApiKeyInput()
    {
        PendingApiKeyInput = string.Empty;
        ClearApiKeyBoxRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyAiConfiguration(AiProviderConfigurationDto cfg)
    {
        HasAiApiKeyConfigured = cfg.HasApiKeyConfigured;
        AiCredentialStatusText = cfg.HasApiKeyConfigured
            ? $"Configured ({cfg.MaskedKeyHint ?? "••••••••"}) — Encrypted via Windows DPAPI"
            : "Not Configured";

        AiConnectionStatusLabel = FormatConnectionStatus(cfg.LastConnectionStatus);
        AiConnectionStatusDetail = string.IsNullOrWhiteSpace(cfg.LastConnectionMessage)
            ? (cfg.HasApiKeyConfigured ? "Saved. Run a connection test to verify access." : "No personal API key configured. Manual offline research works without AI.")
            : cfg.LastConnectionMessage;

        SelectedGenerationModel = cfg.GenerationModelId;
        SelectedEmbeddingModel = cfg.EmbeddingModelId;
        AiEmbeddingModelRevision = cfg.EmbeddingModelRevision;
        AiRequestTimeoutSeconds = cfg.RequestTimeoutSeconds;
        AiMaxRequestTokens = cfg.MaxRequestTokens;
        AiMaxConcurrentRequests = cfg.MaxConcurrentRequests;
        AiDailyRequestLimitText = cfg.DailyRequestLimit?.ToString() ?? string.Empty;
        AiMonthlySpendLimitText = cfg.MonthlyEstimatedSpendLimitUsd?.ToString("F2") ?? string.Empty;
        AiEnforceLocalLimits = cfg.EnforceLocalLimits;

        EnsureModelInCollection(AvailableGenerationModels, cfg.GenerationModelId);
        EnsureModelInCollection(AvailableEmbeddingModels, cfg.EmbeddingModelId);
    }

    [RelayCommand]
    private async Task SaveAiConfigurationAsync()
    {
        if (SelectedAiProvider is not { IsImplementedInCurrentRelease: true })
        {
            _notifications.ShowWarning("Manage AI Providers", "Configure OpenAI, Gemini, Anthropic, Ollama, and compatible providers on the AI Providers page.");
            return;
        }

        int? dailyLimit = int.TryParse(AiDailyRequestLimitText?.Trim(), out var dl) && dl > 0 ? dl : null;
        decimal? monthlyLimit = decimal.TryParse(AiMonthlySpendLimitText?.Trim(), out var ml) && ml > 0 ? ml : null;
        int? embDims = SelectedEmbeddingModel.StartsWith("text-embedding-3-large", StringComparison.OrdinalIgnoreCase) ? 3072
            : SelectedEmbeddingModel.StartsWith("text-embedding-3-small", StringComparison.OrdinalIgnoreCase) ? 1536
            : null;

        await RunBusyAsync(async () =>
        {
            var req = new SaveAiConfigurationRequest(
                ProviderKind: SelectedAiProvider.Kind,
                GenerationModelId: SelectedGenerationModel,
                EmbeddingModelId: SelectedEmbeddingModel,
                EmbeddingDimensions: embDims,
                RequestTimeoutSeconds: AiRequestTimeoutSeconds,
                MaxRequestTokens: AiMaxRequestTokens,
                MaxConcurrentRequests: AiMaxConcurrentRequests,
                DailyRequestLimit: dailyLimit,
                MonthlyEstimatedSpendLimitUsd: monthlyLimit,
                EnforceLocalLimits: AiEnforceLocalLimits,
                NewApiKey: string.IsNullOrWhiteSpace(PendingApiKeyInput) ? null : PendingApiKeyInput);

            var saved = await _aiConfigService.SaveForCurrentResearcherAsync(req);
            ClearPendingApiKeyInput();
            ApplyAiConfiguration(saved);
            _notifications.ShowSuccess("AI configuration saved", "Your protected AI preferences were saved locally. Run a connection test to verify provider access.");
        }, "Saving AI configuration…", "Could not save AI configuration.", _logger);
    }

    [RelayCommand]
    private async Task RemoveAiCredentialsAsync()
    {
        if (!HasAiApiKeyConfigured) return;

        var confirmed = await _dialogService.ConfirmAsync(
            "Remove personal API key?",
            "Remove your saved OpenAI API key from Windows protected storage? Manual offline research features will continue working normally.",
            "Remove API Key",
            "Cancel",
            isDestructive: true);
        if (!confirmed) return;

        await RunBusyAsync(async () =>
        {
            var updated = await _aiConfigService.RemoveCredentialsForCurrentResearcherAsync(AiProviderKind.OpenAi);
            ClearPendingApiKeyInput();
            ApplyAiConfiguration(updated);
            _notifications.Show("API key removed", "Your personal OpenAI API key has been deleted from local protected storage.");
        }, "Removing API credentials…", "Could not remove API credentials.", _logger);
    }

    [RelayCommand]
    private async Task RefreshAiModelsAsync()
    {
        IsAiTesting = true;
        try
        {
            var result = await _aiConnectionTestService.TestCredentialAndModelsAsync(AiProviderKind.OpenAi);
            if (result.Succeeded)
            {
                var models = await _aiModelCatalogService.GetModelsAsync(forceRefresh: false, AiProviderKind.OpenAi);
                PopulateModelLists(models);
                _notifications.ShowSuccess("Models refreshed", result.SummaryMessage);
            }
            else
            {
                _notifications.ShowWarning("Model refresh notice", result.SummaryMessage);
            }

            await LoadAiSettingsAndUsageAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Model refresh failed.");
            _notifications.ShowError("Model refresh failed", ex.Message);
        }
        finally
        {
            IsAiTesting = false;
        }
    }

    [RelayCommand]
    private async Task TestAiGenerationAsync()
    {
        IsAiTesting = true;
        try
        {
            var res = await _aiConnectionTestService.TestGenerationAsync(AiProviderKind.OpenAi);
            if (res.Succeeded)
            {
                _notifications.ShowSuccess("Generation test passed", res.SummaryMessage);
            }
            else
            {
                _notifications.ShowError("Generation test failed", res.SummaryMessage);
            }
            await LoadAiSettingsAndUsageAsync();
        }
        finally
        {
            IsAiTesting = false;
        }
    }

    [RelayCommand]
    private async Task TestAiEmbeddingAsync()
    {
        IsAiTesting = true;
        try
        {
            var res = await _aiConnectionTestService.TestEmbeddingAsync(AiProviderKind.OpenAi);
            if (res.Succeeded)
            {
                _notifications.ShowSuccess("Embedding test passed", res.SummaryMessage);
            }
            else
            {
                _notifications.ShowError("Embedding test failed", res.SummaryMessage);
            }
            await LoadAiSettingsAndUsageAsync();
        }
        finally
        {
            IsAiTesting = false;
        }
    }

    [RelayCommand]
    private async Task RefreshAiUsageAsync()
    {
        try
        {
            DateTime? fromUtc = SelectedUsageRange switch
            {
                "Last 7 days" => DateTime.UtcNow.AddDays(-7),
                "Last 30 days" => DateTime.UtcNow.AddDays(-30),
                _ => null
            };

            var summary = await _aiUsageService.GetSummaryForCurrentResearcherAsync(fromUtc, null, null);
            UsageTotalRequests = summary.TotalRequests;
            UsageSuccessfulRequests = summary.SuccessfulRequests;
            UsageFailedRequests = summary.FailedRequests;
            UsageInputTokens = summary.TotalInputTokens;
            UsageOutputTokens = summary.TotalOutputTokens;
            UsageEmbeddingTokens = summary.TotalEmbeddingTokens;
            UsageTodayRequests = summary.TodayRequests;
            UsageMonthRequests = summary.MonthRequests;
            UsageMonthSpendText = summary.MonthEstimatedCostUsd.HasValue
                ? $"${summary.MonthEstimatedCostUsd.Value:F4} (est.)"
                : "Unavailable";

            UsageByModel.Clear();
            foreach (var m in summary.ByModel) UsageByModel.Add(m);

            var recent = await _aiUsageService.GetRecentRecordsAsync(25, fromUtc, null, null);
            RecentUsageRecords.Clear();
            foreach (var r in recent) RecentUsageRecords.Add(r);
        }
        catch (UnauthorizedAccessException)
        {
            // Ignore when unauthenticated
        }
    }

    private void PopulateModelLists(IReadOnlyList<AiModelDescriptor> models)
    {
        AvailableGenerationModels.Clear();
        AvailableEmbeddingModels.Clear();

        foreach (var m in models)
        {
            if (m.Capability == AiModelCapability.TextGeneration)
                AvailableGenerationModels.Add(m.ModelId);
            else if (m.Capability == AiModelCapability.Embedding)
                AvailableEmbeddingModels.Add(m.ModelId);
        }

        EnsureModelInCollection(AvailableGenerationModels, SelectedGenerationModel);
        EnsureModelInCollection(AvailableEmbeddingModels, SelectedEmbeddingModel);
    }

    private static void EnsureModelInCollection(ObservableCollection<string> list, string? modelId)
    {
        if (!string.IsNullOrWhiteSpace(modelId) && !list.Contains(modelId))
        {
            list.Insert(0, modelId);
        }
    }

    private static string FormatConnectionStatus(AiConnectionStatus status) => status switch
    {
        AiConnectionStatus.NotConfigured => "Not Configured",
        AiConnectionStatus.ConfiguredNotTested => "Configured — Not Tested",
        AiConnectionStatus.ConnectionSuccessful => "Connection Successful",
        AiConnectionStatus.AuthenticationFailed => "Authentication Failed",
        AiConnectionStatus.InsufficientAccess => "Insufficient Access",
        AiConnectionStatus.RateLimited => "Rate Limited",
        AiConnectionStatus.NetworkUnavailable => "Network Unavailable",
        AiConnectionStatus.ModelUnavailable => "Model Unavailable",
        _ => "Not Configured"
    };
}
