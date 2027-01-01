using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Cloud;
using SkiliteScholar.Application.Navigation;
using SkiliteScholar.Desktop.Services;
using SkiliteScholar.Domain.AI;

namespace SkiliteScholar.Desktop.ViewModels.Pages;

public sealed record TaskRoutingRowViewModel(
    AiTaskRole Role,
    string DisplayName,
    string Category,
    string RequiredCapability,
    string Description,
    bool IsIndependentAssignment,
    string RoutingSourceLabel,
    string EffectiveProviderName,
    string EffectiveModelId,
    string ReadinessLabel);

/// <summary>
/// Single authoritative AI Providers platform organized into 4 focused tabs:
/// General Configuration, Independent Task Routing, Saved Providers, and Health &amp; Usage.
/// </summary>
public sealed partial class AiProvidersViewModel : PageViewModel
{
    private readonly IAiProviderRegistry _registry;
    private readonly IAiProviderProfileService _profileService;
    private readonly IAiModelDiscoveryService _discoveryService;
    private readonly IAiModelRoutingService _routingService;
    private readonly ICloudConnectionService _cloudConnection;
    private readonly INavigationService _navigationService;
    private readonly IDialogService _dialogService;
    private readonly INotificationService _notifications;
    private readonly ILogger<AiProvidersViewModel> _logger;
    private readonly IAiProviderHealthService? _healthService;
    private readonly IAiProviderConfigurationService? _aiConfigService;
    private readonly IAiConfigurationChangeNotifier? _configChangeNotifier;
    private CancellationTokenSource? _refreshAllCts;

    public AiProvidersViewModel(
        IAiProviderRegistry registry,
        IAiProviderProfileService profileService,
        IAiModelDiscoveryService discoveryService,
        IAiModelRoutingService routingService,
        ICloudConnectionService cloudConnection,
        INavigationService navigationService,
        IDialogService dialogService,
        INotificationService notifications,
        ILogger<AiProvidersViewModel> logger,
        IAiProviderHealthService? healthService = null,
        IAiProviderConfigurationService? aiConfigService = null,
        IAiConfigurationChangeNotifier? configChangeNotifier = null)
        : base(AppRoutes.AiProviders)
    {
        _registry = registry;
        _profileService = profileService;
        _discoveryService = discoveryService;
        _routingService = routingService;
        _cloudConnection = cloudConnection;
        _navigationService = navigationService;
        _dialogService = dialogService;
        _notifications = notifications;
        _logger = logger;
        _healthService = healthService;
        _aiConfigService = aiConfigService;
        _configChangeNotifier = configChangeNotifier;

        ProviderPresets = _registry.GetDefinitions();
        TaskRoles = Enum.GetValues<AiTaskRole>();
        TaskRoleDescriptors = AiTaskRoleCatalog.GetConfigurableTasks();
        SelectedTaskDescriptor = TaskRoleDescriptors.First();
        SelectedPreset = ProviderPresets.FirstOrDefault(p => p.PresetId == "openai") ?? ProviderPresets.First();
    }

    public IReadOnlyList<AiProviderDefinition> ProviderPresets { get; }
    public IReadOnlyList<AiTaskRole> TaskRoles { get; }
    public IReadOnlyList<AiTaskRoleDescriptor> TaskRoleDescriptors { get; }

    public ObservableCollection<AiProviderProfileDto> Profiles { get; } = [];
    public ObservableCollection<AiProviderProfileDto> EnabledProfiles { get; } = [];
    public ObservableCollection<AiModelDefinitionDto> SelectedProfileModels { get; } = [];
    public ObservableCollection<AiModelDefinitionDto> AvailableGenerationModels { get; } = [];
    public ObservableCollection<AiModelDefinitionDto> AvailableEmbeddingModels { get; } = [];
    public ObservableCollection<AiModelDefinitionDto> AvailableRoutingModels { get; } = [];
    public ObservableCollection<AiModelAssignmentDto> Assignments { get; } = [];
    public ObservableCollection<TaskRoutingRowViewModel> TaskRoutingRows { get; } = [];
    public ObservableCollection<AiProviderHealthSnapshotDto> ProviderHealthSnapshots { get; } = [];
    public ObservableCollection<AiAllowanceWarningDto> ActiveAllowanceWarnings { get; } = [];

    // General AI Configuration state
    [ObservableProperty] public partial AiProviderProfileDto? SelectedGeneralGenProfile { get; set; }
    [ObservableProperty] public partial AiProviderProfileDto? SelectedGeneralEmbProfile { get; set; }
    [ObservableProperty] public partial AiModelDefinitionDto? SelectedActiveGenerationModel { get; set; }
    [ObservableProperty] public partial AiModelDefinitionDto? SelectedActiveEmbeddingModel { get; set; }
    [ObservableProperty] public partial string GeneralGenerationReadiness { get; set; } = "Not verified";
    [ObservableProperty] public partial string GeneralEmbeddingReadiness { get; set; } = "Not verified";
    [ObservableProperty] public partial string UnverifiedModelsNotice { get; set; } = string.Empty;

    [ObservableProperty] public partial string ActiveAccessMethodSummary { get; set; } = "Personal API";
    [ObservableProperty] public partial string ActiveGenerationSummary { get; set; } = "Checking active generation provider…";
    [ObservableProperty] public partial string ActiveEmbeddingSummary { get; set; } = "Checking active embedding provider…";
    [ObservableProperty] public partial string CloudHealthSummary { get; set; } = "Not connected to Skilite Cloud.";
    [ObservableProperty] public partial bool HasAllowanceWarnings { get; set; }

    // Unified Refresh All progress state
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRefreshAll))]
    public partial bool IsRefreshingAll { get; set; }
    public bool CanRefreshAll => !IsRefreshingAll;
    [ObservableProperty] public partial string RefreshProgressText { get; set; } = string.Empty;
    [ObservableProperty] public partial string LastRefreshedDisplay { get; set; } = "Not refreshed yet";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedProfile))]
    public partial AiProviderProfileDto? SelectedProfile { get; set; }

    public bool HasSelectedProfile => SelectedProfile is not null;

    // Provider-specific editor state
    [ObservableProperty] public partial Guid? EditingProfileId { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(ShowApiKeyField),
        nameof(ShowBaseUrlField),
        nameof(ShowLocalHttpOption),
        nameof(IsManagedCloudSelected),
        nameof(ApiKeyFieldLabel),
        nameof(ProviderGuidanceText))]
    public partial AiProviderDefinition SelectedPreset { get; set; }

    [ObservableProperty] public partial string ConnectionNameInput { get; set; } = "Personal OpenAI";
    [ObservableProperty] public partial string BaseUrlInput { get; set; } = "https://api.openai.com/v1";
    [ObservableProperty] public partial bool AllowLocalHttpInput { get; set; }
    [ObservableProperty] public partial string PendingApiKeyInput { get; set; } = string.Empty;
    [ObservableProperty] public partial string CloudConnectionHint { get; set; } = "Checking Skilite Cloud status…";

    // Expandable Advanced Configuration
    [ObservableProperty] public partial int TimeoutSecondsInput { get; set; } = 60;
    [ObservableProperty] public partial int MaxRequestTokensInput { get; set; } = 8192;
    [ObservableProperty] public partial int MaxConcurrentRequestsInput { get; set; } = 2;
    [ObservableProperty] public partial string DailyRequestLimitInput { get; set; } = "200";
    [ObservableProperty] public partial string MonthlySpendLimitInput { get; set; } = "25.00";
    [ObservableProperty] public partial bool EnforceLocalLimitsInput { get; set; } = true;

    // Manual model registration
    [ObservableProperty] public partial string ManualModelIdInput { get; set; } = string.Empty;
    [ObservableProperty] public partial string ManualModelNameInput { get; set; } = string.Empty;
    [ObservableProperty] public partial bool ManualSupportsText { get; set; } = true;
    [ObservableProperty] public partial bool ManualSupportsEmbeddings { get; set; }
    [ObservableProperty] public partial bool ManualSupportsStructured { get; set; } = true;
    [ObservableProperty] public partial bool ManualSupportsVision { get; set; }

    // Independent Task Routing editor (human-readable descriptors, never raw enums)
    [ObservableProperty] public partial AiTaskRoleDescriptor SelectedTaskDescriptor { get; set; }
    [ObservableProperty] public partial AiTaskRole SelectedRoutingRole { get; set; } = AiTaskRole.AiDraftGeneration;
    [ObservableProperty] public partial AiProviderProfileDto? SelectedRoutingProfile { get; set; }
    [ObservableProperty] public partial AiModelDefinitionDto? SelectedRoutingModel { get; set; }
    [ObservableProperty] public partial string SelectedRoutingModelId { get; set; } = string.Empty;

    public bool IsManagedCloudSelected => SelectedPreset.IsManagedCloudProvider;
    public bool ShowApiKeyField => !SelectedPreset.IsManagedCloudProvider && !SelectedPreset.IsLocalProvider;
    public bool ShowBaseUrlField => SelectedPreset.AllowsCustomBaseUrl;
    public bool ShowLocalHttpOption => !SelectedPreset.IsManagedCloudProvider;

    public string ApiKeyFieldLabel => SelectedPreset.DefaultAuthMethod switch
    {
        AiAuthMethod.GoogleApiKeyHeader => "Google Gemini API Key (x-goog-api-key header)",
        AiAuthMethod.AnthropicApiKeyHeader => "Anthropic API Key (x-api-key header)",
        _ => $"{SelectedPreset.DisplayName} API Key (Bearer token — stored locally via DPAPI)"
    };

    public string ProviderGuidanceText => SelectedPreset.Description;

    partial void OnSelectedPresetChanged(AiProviderDefinition value)
    {
        if (EditingProfileId is null)
        {
            ConnectionNameInput = value.DisplayName;
            BaseUrlInput = value.DefaultBaseUrl;
            AllowLocalHttpInput = value.IsLocalProvider;
            var rec = AiModelRecommendationPolicy.GetRecommendedDefaults(value.AdapterKind);
            TimeoutSecondsInput = rec.TimeoutSeconds;
            MaxRequestTokensInput = rec.MaxRequestTokens;
            MaxConcurrentRequestsInput = rec.MaxConcurrentRequests;
            DailyRequestLimitInput = rec.DailyRequestLimit?.ToString() ?? string.Empty;
            MonthlySpendLimitInput = rec.MonthlyEstimatedSpendLimitUsd?.ToString("F2") ?? string.Empty;
            EnforceLocalLimitsInput = rec.EnforceLocalLimits;
        }
    }

    partial void OnSelectedGeneralGenProfileChanged(AiProviderProfileDto? value)
    {
        AvailableGenerationModels.Clear();
        SelectedActiveGenerationModel = null;
        UnverifiedModelsNotice = string.Empty;
        if (value is null) return;

        var confirmed = AiModelRecommendationPolicy.FilterConfirmedGenerationModels(value.AdapterKind, value.ProviderPresetId, value.Models);
        foreach (var gm in confirmed) AvailableGenerationModels.Add(gm);

        var unverifiedCount = AiModelRecommendationPolicy.FilterUnverifiedGenerationModels(value.AdapterKind, value.ProviderPresetId, value.Models).Count;
        if (unverifiedCount > 0)
        {
            UnverifiedModelsNotice = $"{unverifiedCount} experimental/unverified model(s) excluded from confirmed general defaults to prevent HTTP 400 compatibility errors.";
        }

        // Preserve persisted GeneralGenerationDefault if it belongs to this profile; else pick top confirmed model.
        var savedGen = Assignments.FirstOrDefault(a => a.TaskRole == AiTaskRole.GeneralGenerationDefault && a.ProviderProfileId == value.Id)?.ModelId;
        SelectedActiveGenerationModel = !string.IsNullOrWhiteSpace(savedGen)
            ? AvailableGenerationModels.FirstOrDefault(m => string.Equals(m.ModelId, savedGen, StringComparison.OrdinalIgnoreCase))
              ?? AvailableGenerationModels.FirstOrDefault()
            : AvailableGenerationModels.FirstOrDefault();
    }

    partial void OnSelectedGeneralEmbProfileChanged(AiProviderProfileDto? value)
    {
        AvailableEmbeddingModels.Clear();
        SelectedActiveEmbeddingModel = null;
        if (value is null) return;

        var embModels = AiModelRecommendationPolicy.FilterAndRankEmbeddingModels(value.AdapterKind, value.Models);
        foreach (var em in embModels) AvailableEmbeddingModels.Add(em);

        var savedEmb = Assignments.FirstOrDefault(a => a.TaskRole == AiTaskRole.GeneralEmbeddingDefault && a.ProviderProfileId == value.Id)?.ModelId;
        SelectedActiveEmbeddingModel = !string.IsNullOrWhiteSpace(savedEmb)
            ? AvailableEmbeddingModels.FirstOrDefault(m => string.Equals(m.ModelId, savedEmb, StringComparison.OrdinalIgnoreCase))
              ?? AvailableEmbeddingModels.FirstOrDefault()
            : AvailableEmbeddingModels.FirstOrDefault();
    }

    partial void OnSelectedProfileChanged(AiProviderProfileDto? value)
    {
        SelectedProfileModels.Clear();
        if (value is null) return;
        foreach (var m in value.Models) SelectedProfileModels.Add(m);
    }

    partial void OnSelectedTaskDescriptorChanged(AiTaskRoleDescriptor value)
    {
        if (value is null) return;
        SelectedRoutingRole = value.Role;
        RefreshAvailableRoutingModels();
    }

    partial void OnSelectedRoutingProfileChanged(AiProviderProfileDto? value) => RefreshAvailableRoutingModels();

    partial void OnSelectedRoutingModelChanged(AiModelDefinitionDto? value)
    {
        if (value is not null) SelectedRoutingModelId = value.ModelId;
    }

    private void RefreshAvailableRoutingModels()
    {
        AvailableRoutingModels.Clear();
        SelectedRoutingModel = null;
        SelectedRoutingModelId = string.Empty;
        if (SelectedRoutingProfile is null) return;

        var desc = SelectedTaskDescriptor ?? AiTaskRoleCatalog.GetDescriptor(SelectedRoutingRole);
        IReadOnlyList<AiModelDefinitionDto> candidates;
        if (desc.InheritsEmbeddingDefault)
        {
            candidates = AiModelRecommendationPolicy.FilterAndRankEmbeddingModels(SelectedRoutingProfile.AdapterKind, SelectedRoutingProfile.Models);
        }
        else if (desc.RequiresNativeImageGeneration)
        {
            candidates = AiModelRecommendationPolicy.FilterNativeImageGenerationModels(SelectedRoutingProfile.AdapterKind, SelectedRoutingProfile.Models);
        }
        else if (desc.RequiresVisionInput)
        {
            candidates = AiModelRecommendationPolicy.FilterConfirmedGenerationModels(SelectedRoutingProfile.AdapterKind, SelectedRoutingProfile.ProviderPresetId, SelectedRoutingProfile.Models)
                .Where(m => m.SupportsImageInput)
                .ToList();
        }
        else
        {
            candidates = AiModelRecommendationPolicy.FilterConfirmedGenerationModels(SelectedRoutingProfile.AdapterKind, SelectedRoutingProfile.ProviderPresetId, SelectedRoutingProfile.Models);
        }

        foreach (var c in candidates) AvailableRoutingModels.Add(c);
        SelectedRoutingModel = AvailableRoutingModels.FirstOrDefault();
        SelectedRoutingModelId = SelectedRoutingModel?.ModelId ?? string.Empty;
    }

    protected override async Task OnNavigatedToAsync() => await LoadAllAsync();

    public override void OnNavigatedFrom()
    {
        PendingApiKeyInput = string.Empty;
        _refreshAllCts?.Cancel();
    }

    [RelayCommand]
    private void OpenPlansBilling() => _navigationService.NavigateTo(AppRoutes.PlansBilling);

    [RelayCommand]
    private void OpenCloudSettings() => _navigationService.NavigateTo(AppRoutes.Settings);

    [RelayCommand]
    private async Task LoadAllAsync()
    {
        await RunBusyAsync(async () =>
        {
            await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
        }, "Loading AI Providers…", "Could not load AI provider connections.", _logger);
    }

    private async Task LoadCoreAsync(bool refreshCloudFromServer, bool refreshBalances)
    {
        var cloud = await _cloudConnection.GetStatusAsync(refreshFromServer: refreshCloudFromServer);
        var normalizedPlan = CloudPlanNameFormatter.Format(cloud.PlanTier);
        CloudConnectionHint = cloud.IsLinked
            ? $"Skilite Cloud linked ({cloud.Email ?? cloud.DisplayName ?? "Account"} · {normalizedPlan} plan). Managed AI uses your server entitlement — no personal API key required."
            : "Skilite Cloud is not connected yet. Connect in Settings or upgrade in Plans & Billing to use Managed Cloud AI.";

        var routes = await _routingService.ListAssignmentsAsync();
        Assignments.Clear();
        foreach (var r in routes) Assignments.Add(r);

        var list = await _profileService.ListForCurrentResearcherAsync();
        var prevId = SelectedProfile?.Id;
        Profiles.Clear();
        EnabledProfiles.Clear();
        foreach (var p in list)
        {
            Profiles.Add(p);
            if (p.IsEnabled) EnabledProfiles.Add(p);
        }

        SelectedProfile = prevId.HasValue ? Profiles.FirstOrDefault(p => p.Id == prevId.Value) : Profiles.FirstOrDefault();

        // Bind General Generation & General Embedding profiles from authoritative assignments / defaults
        var genAssign = Assignments.FirstOrDefault(a => a.TaskRole == AiTaskRole.GeneralGenerationDefault);
        var embAssign = Assignments.FirstOrDefault(a => a.TaskRole == AiTaskRole.GeneralEmbeddingDefault);

        SelectedGeneralGenProfile = (genAssign is not null ? EnabledProfiles.FirstOrDefault(p => p.Id == genAssign.ProviderProfileId) : null)
            ?? EnabledProfiles.FirstOrDefault(p => p.IsDefaultGeneration)
            ?? EnabledProfiles.FirstOrDefault();
        OnSelectedGeneralGenProfileChanged(SelectedGeneralGenProfile);

        SelectedGeneralEmbProfile = (embAssign is not null ? EnabledProfiles.FirstOrDefault(p => p.Id == embAssign.ProviderProfileId) : null)
            ?? EnabledProfiles.FirstOrDefault(p => p.IsDefaultEmbedding)
            ?? SelectedGeneralGenProfile;
        OnSelectedGeneralEmbProfileChanged(SelectedGeneralEmbProfile);

        SelectedRoutingProfile ??= EnabledProfiles.FirstOrDefault() ?? Profiles.FirstOrDefault();
        RefreshAvailableRoutingModels();

        await RefreshHealthDashboardCoreAsync(refreshBalances: refreshBalances);
        await RebuildTaskRoutingRowsAsync();
    }

    private async Task RebuildTaskRoutingRowsAsync()
    {
        TaskRoutingRows.Clear();
        foreach (var desc in TaskRoleDescriptors)
        {
            var resolved = await _routingService.ResolveEffectiveRouteAsync(desc.Role);
            var providerName = resolved?.Profile.ProviderDisplayName ?? "Not configured";
            var modelId = resolved?.ModelId ?? (desc.RequiresNativeImageGeneration ? "No image model assigned" : "Not configured");
            var isCustom = resolved?.IsIndependentAssignment ?? false;
            var sourceLabel = resolved?.RoutingSourceLabel ?? (desc.InheritsEmbeddingDefault ? "General Embedding Default" : "General Default");

            var snap = resolved is not null ? ProviderHealthSnapshots.FirstOrDefault(s => s.ProfileId == resolved.Profile.Id) : null;
            var readiness = resolved is null ? "Not configured"
                : desc.InheritsEmbeddingDefault ? (snap?.EmbeddingReadiness ?? "Not verified")
                : desc.RequiresNativeImageGeneration ? (snap?.ImageGenerationReadiness ?? "Not verified")
                : desc.RequiresVisionInput ? (snap?.VisionReadiness ?? "Available")
                : (snap?.GenerationReadiness ?? "Not verified");

            TaskRoutingRows.Add(new TaskRoutingRowViewModel(
                desc.Role, desc.DisplayName, desc.Category, desc.RequiredCapability, desc.Description,
                isCustom, sourceLabel, providerName, modelId, readiness));
        }
    }

    /// <summary>
    /// Unified Refresh All operation (API-16): tests enabled connections, discovers models,
    /// refreshes balances/quotas, reloads Cloud entitlements, and broadcasts sync across all views.
    /// </summary>
    [RelayCommand]
    private async Task RefreshAllAsync()
    {
        if (IsRefreshingAll) return;
        _refreshAllCts?.Cancel();
        _refreshAllCts = new CancellationTokenSource();
        var ct = _refreshAllCts.Token;

        IsRefreshingAll = true;
        var failures = new List<string>();
        try
        {
            RefreshProgressText = "Checking provider connections…";
            var profiles = await _profileService.ListForCurrentResearcherAsync(ct);
            foreach (var p in profiles.Where(x => x.IsEnabled && x.AdapterKind != AiAdapterKind.SkiliteCloudManaged))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    RefreshProgressText = $"Testing connection for {p.ConnectionName}…";
                    await _profileService.TestConnectionAsync(p.Id, ct);

                    RefreshProgressText = $"Discovering available models for {p.ConnectionName}…";
                    await _discoveryService.DiscoverAndSyncModelsAsync(p.Id, ct);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    failures.Add($"{p.ConnectionName}: {ex.Message}");
                }
            }

            RefreshProgressText = "Refreshing balances, usage, and Skilite Cloud status…";
            await LoadCoreAsync(refreshCloudFromServer: true, refreshBalances: true);
            LastRefreshedDisplay = $"Last updated: {DateTime.Now:HH:mm:ss}";
            _configChangeNotifier?.NotifyChanged("Refresh All completed");

            if (failures.Count == 0)
            {
                RefreshProgressText = "All providers, models, health, and usage refreshed.";
                _notifications.ShowSuccess("AI Platform Refreshed", "Connections, models, health, and usage are up to date.");
            }
            else
            {
                RefreshProgressText = $"Refreshed with {failures.Count} partial failure(s).";
                _notifications.ShowWarning("Partial refresh completed", string.Join(" | ", failures));
            }
        }
        catch (OperationCanceledException)
        {
            RefreshProgressText = "Refresh cancelled.";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Refresh All failed.");
            RefreshProgressText = $"Refresh failed: {ex.Message}";
            _notifications.ShowWarning("Refresh failed", ex.Message);
        }
        finally
        {
            IsRefreshingAll = false;
        }
    }

    [RelayCommand]
    private void CancelRefreshAll() => _refreshAllCts?.Cancel();

    [RelayCommand]
    private async Task RefreshHealthAndUsageAsync() => await RefreshAllAsync();

    [RelayCommand]
    private async Task UsePersonalApiAccessAsync()
    {
        if (_aiConfigService is null) return;
        await _aiConfigService.SetActiveProviderKindAsync(AiProviderKind.OpenAi);
        await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
        _configChangeNotifier?.NotifyChanged("Switched access method to Personal API");
        _notifications.ShowSuccess("AI access method updated", $"Active access method set to {ActiveAccessMethodSummary}.");
    }

    [RelayCommand]
    private async Task UseLocalAiAccessAsync()
    {
        if (_aiConfigService is null) return;
        await _aiConfigService.SetActiveProviderKindAsync(AiProviderKind.Ollama);
        await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
        _configChangeNotifier?.NotifyChanged("Switched access method to Local AI (Ollama)");
        _notifications.ShowSuccess("AI access method updated", "Active access method set to Local AI (Ollama). Requests stay strictly on your local machine.");
    }

    [RelayCommand]
    private async Task UseSkiliteCloudAccessAsync()
    {
        if (_aiConfigService is null) return;
        var status = await _cloudConnection.GetStatusAsync(refreshFromServer: false);
        if (!status.IsLinked)
        {
            _notifications.ShowWarning("Skilite Cloud not connected", "Connect your Skilite Cloud account in General Settings before selecting Managed Cloud AI.");
            return;
        }
        await _aiConfigService.SetActiveProviderKindAsync(AiProviderKind.SkiliteCloud);
        await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
        _configChangeNotifier?.NotifyChanged("Switched access method to Skilite Cloud AI");
        _notifications.ShowSuccess("AI access method updated", "Active access method set to Skilite Cloud AI (Managed Gateway).");
    }

    /// <summary>
    /// Save and Apply General AI Configuration: persists GeneralGenerationDefault and
    /// GeneralEmbeddingDefault, propagates to all inheriting research modules, preserves
    /// explicit independent task assignments, and broadcasts immediate synchronization.
    /// </summary>
    [RelayCommand]
    private async Task SaveActiveModelSelectionsAsync()
    {
        var genProfile = SelectedGeneralGenProfile ?? SelectedProfile;
        var embProfile = SelectedGeneralEmbProfile ?? genProfile;
        if (genProfile is null) return;

        await RunBusyAsync(async () =>
        {
            if (SelectedActiveGenerationModel is not null)
            {
                await _profileService.SetDefaultAsync(genProfile.Id, forGeneration: true, forEmbeddings: false);
                await _routingService.SetAssignmentAsync(new SetAiModelAssignmentRequest(
                    AiTaskRole.GeneralGenerationDefault, genProfile.Id, SelectedActiveGenerationModel.ModelId));
            }

            if (embProfile is not null && SelectedActiveEmbeddingModel is not null)
            {
                try
                {
                    await _profileService.SetDefaultAsync(embProfile.Id, forGeneration: false, forEmbeddings: true);
                    await _routingService.SetAssignmentAsync(new SetAiModelAssignmentRequest(
                        AiTaskRole.GeneralEmbeddingDefault, embProfile.Id, SelectedActiveEmbeddingModel.ModelId));
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Skipping embedding default on provider without embeddings.");
                }
            }

            await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
            _configChangeNotifier?.NotifyChanged("Saved General AI Configuration");
            _notifications.ShowSuccess("Configuration saved and applied",
                $"General default set to {genProfile.ProviderDisplayName} ({SelectedActiveGenerationModel?.ModelId ?? "Auto"}). All inheriting tasks updated; independent assignments preserved.");
        }, "Saving and applying AI configuration…", "Could not save AI configuration.", _logger);
    }

    [RelayCommand]
    private async Task ResetTaskAssignmentAsync(TaskRoutingRowViewModel? row)
    {
        if (row is null || !row.IsIndependentAssignment) return;
        await RunBusyAsync(async () =>
        {
            await _routingService.DeleteAssignmentAsync(row.Role);
            await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
            _notifications.ShowSuccess("Task reset to General Default", $"{row.DisplayName} now inherits General AI Configuration.");
        }, $"Resetting {row.DisplayName}…", "Could not reset task assignment.", _logger);
    }

    [RelayCommand]
    private async Task ResetAllIndependentAssignmentsAsync()
    {
        var confirmed = await _dialogService.ConfirmAsync(
            "Reset all independent task assignments?",
            "All specialized task overrides will be cleared so every research task inherits your General AI Configuration defaults. Your General defaults and saved API keys will remain intact.",
            "Reset All to General Defaults",
            "Cancel",
            isDestructive: true);
        if (!confirmed) return;

        await RunBusyAsync(async () =>
        {
            var count = await _routingService.ResetAllIndependentAssignmentsAsync();
            await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
            _notifications.ShowSuccess("Task routing reset", $"Reset {count} independent task assignment(s) to General Defaults.");
        }, "Resetting independent task assignments…", "Could not reset task assignments.", _logger);
    }

    [RelayCommand]
    private async Task RestoreRecommendedSettingsAsync()
    {
        var confirmed = await _dialogService.ConfirmAsync(
            "Restore recommended settings?",
            $"Reset timeout, token cap, concurrency, and local limit inputs to recommended defaults for {SelectedPreset.DisplayName}?",
            "Restore Defaults",
            "Cancel");
        if (!confirmed) return;

        var rec = AiModelRecommendationPolicy.GetRecommendedDefaults(SelectedPreset.AdapterKind);
        TimeoutSecondsInput = rec.TimeoutSeconds;
        MaxRequestTokensInput = rec.MaxRequestTokens;
        MaxConcurrentRequestsInput = rec.MaxConcurrentRequests;
        DailyRequestLimitInput = rec.DailyRequestLimit?.ToString() ?? string.Empty;
        MonthlySpendLimitInput = rec.MonthlyEstimatedSpendLimitUsd?.ToString("F2") ?? string.Empty;
        EnforceLocalLimitsInput = rec.EnforceLocalLimits;
        _notifications.Show("Recommended settings applied", "Review and click Save Connection to persist the recommended defaults.");
    }

    private async Task RefreshHealthDashboardCoreAsync(bool refreshBalances)
    {
        if (_healthService is null) return;
        var dash = await _healthService.GetDashboardAsync(refreshProviderBalances: refreshBalances);
        ActiveAccessMethodSummary = dash.ActiveAccessMethodLabel;
        ActiveGenerationSummary = dash.ActiveGenerationSummary;
        ActiveEmbeddingSummary = dash.ActiveEmbeddingSummary;
        CloudHealthSummary = dash.CloudConnected
            ? $"Connected · Plan: {dash.CloudPlanDisplayName} · {dash.CloudStatusMessage}"
            : dash.CloudStatusMessage;

        ProviderHealthSnapshots.Clear();
        foreach (var item in dash.PersonalProviders) ProviderHealthSnapshots.Add(item);

        var genSnap = SelectedGeneralGenProfile is not null
            ? ProviderHealthSnapshots.FirstOrDefault(s => s.ProfileId == SelectedGeneralGenProfile.Id)
            : ProviderHealthSnapshots.FirstOrDefault(s => s.IsDefaultGeneration);
        GeneralGenerationReadiness = genSnap?.GenerationReadiness ?? "Not verified";

        var embSnap = SelectedGeneralEmbProfile is not null
            ? ProviderHealthSnapshots.FirstOrDefault(s => s.ProfileId == SelectedGeneralEmbProfile.Id)
            : ProviderHealthSnapshots.FirstOrDefault(s => s.IsDefaultEmbedding);
        GeneralEmbeddingReadiness = embSnap?.EmbeddingReadiness ?? "Not verified";

        ActiveAllowanceWarnings.Clear();
        foreach (var w in dash.ActiveWarnings) ActiveAllowanceWarnings.Add(w);
        HasAllowanceWarnings = ActiveAllowanceWarnings.Count > 0;
    }

    [RelayCommand]
    private void StartNewConnection()
    {
        EditingProfileId = null;
        PendingApiKeyInput = string.Empty;
        ConnectionNameInput = SelectedPreset.DisplayName;
        BaseUrlInput = SelectedPreset.DefaultBaseUrl;
        AllowLocalHttpInput = SelectedPreset.IsLocalProvider;
        var rec = AiModelRecommendationPolicy.GetRecommendedDefaults(SelectedPreset.AdapterKind);
        TimeoutSecondsInput = rec.TimeoutSeconds;
        MaxRequestTokensInput = rec.MaxRequestTokens;
        MaxConcurrentRequestsInput = rec.MaxConcurrentRequests;
        DailyRequestLimitInput = rec.DailyRequestLimit?.ToString() ?? string.Empty;
        MonthlySpendLimitInput = rec.MonthlyEstimatedSpendLimitUsd?.ToString("F2") ?? string.Empty;
        EnforceLocalLimitsInput = rec.EnforceLocalLimits;
    }

    [RelayCommand]
    private void EditConnection(AiProviderProfileDto? profile)
    {
        if (profile is null) return;
        EditingProfileId = profile.Id;
        SelectedPreset = ProviderPresets.FirstOrDefault(p => p.PresetId == profile.ProviderPresetId) ?? ProviderPresets.First();
        ConnectionNameInput = profile.ConnectionName;
        BaseUrlInput = profile.BaseUrl;
        AllowLocalHttpInput = profile.AllowInsecureLocalHttp;
        PendingApiKeyInput = string.Empty;
        TimeoutSecondsInput = profile.TimeoutSeconds;
        MaxRequestTokensInput = profile.MaxRequestTokens;
        MaxConcurrentRequestsInput = profile.MaxConcurrentRequests;
        DailyRequestLimitInput = profile.DailyRequestLimit?.ToString() ?? string.Empty;
        MonthlySpendLimitInput = profile.MonthlyEstimatedSpendLimitUsd?.ToString("F2") ?? string.Empty;
        EnforceLocalLimitsInput = profile.EnforceLocalLimits;
    }

    [RelayCommand]
    private async Task SaveConnectionAsync()
    {
        int? daily = int.TryParse(DailyRequestLimitInput?.Trim(), out var d) && d > 0 ? d : null;
        decimal? spend = decimal.TryParse(MonthlySpendLimitInput?.Trim(), out var s) && s > 0 ? s : null;

        await RunBusyAsync(async () =>
        {
            var saved = await _profileService.SaveProfileAsync(new SaveAiProviderProfileRequest(
                ProfileId: EditingProfileId,
                ConnectionName: ConnectionNameInput,
                ProviderPresetId: SelectedPreset.PresetId,
                AdapterKind: SelectedPreset.AdapterKind,
                AuthMethod: SelectedPreset.DefaultAuthMethod,
                BaseUrl: SelectedPreset.IsManagedCloudProvider ? "managed://skilite-cloud" : BaseUrlInput,
                AllowInsecureLocalHttp: AllowLocalHttpInput,
                NewApiKey: ShowApiKeyField && !string.IsNullOrWhiteSpace(PendingApiKeyInput) ? PendingApiKeyInput : null,
                TimeoutSeconds: TimeoutSecondsInput,
                MaxRequestTokens: MaxRequestTokensInput,
                MaxConcurrentRequests: MaxConcurrentRequestsInput,
                DailyRequestLimit: daily,
                MonthlyEstimatedSpendLimitUsd: spend,
                EnforceLocalLimits: EnforceLocalLimitsInput,
                IsEnabled: true));

            PendingApiKeyInput = string.Empty;
            EditingProfileId = saved.Id;
            await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
            SelectedProfile = Profiles.FirstOrDefault(p => p.Id == saved.Id);
            _configChangeNotifier?.NotifyChanged($"Saved provider {saved.ConnectionName}");
            _notifications.ShowSuccess("AI connection saved", $"Saved \"{saved.ConnectionName}\" ({saved.ProviderDisplayName}).");
        }, "Saving AI connection…", "Could not save AI connection.", _logger);
    }

    [RelayCommand]
    private async Task TestConnectionAsync(AiProviderProfileDto? profile)
    {
        if (profile is null) return;
        await RunBusyAsync(async () =>
        {
            var res = await _profileService.TestConnectionAsync(profile.Id);
            if (res.Succeeded) _notifications.ShowSuccess("Connection verified", res.Message);
            else _notifications.ShowWarning("Connection test failed", res.Message);
            await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
            _configChangeNotifier?.NotifyChanged($"Tested connection {profile.ConnectionName}");
        }, $"Testing {profile.ConnectionName}…", "Connection test failed.", _logger);
    }

    [RelayCommand]
    private async Task DiscoverModelsAsync(AiProviderProfileDto? profile)
    {
        if (profile is null) return;
        await RunBusyAsync(async () =>
        {
            var models = await _discoveryService.DiscoverAndSyncModelsAsync(profile.Id);
            await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
            _configChangeNotifier?.NotifyChanged($"Discovered models for {profile.ConnectionName}");
            _notifications.ShowSuccess("Models discovered", $"Loaded {models.Count} model(s) for \"{profile.ConnectionName}\".");
        }, $"Discovering models for {profile.ConnectionName}…", "Could not discover models (you can also add models manually).", _logger);
    }

    [RelayCommand]
    private async Task ToggleEnabledAsync(AiProviderProfileDto? profile)
    {
        if (profile is null) return;
        await _profileService.SetEnabledAsync(profile.Id, !profile.IsEnabled);
        await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
        _configChangeNotifier?.NotifyChanged($"Toggled {profile.ConnectionName}");
    }

    [RelayCommand]
    private async Task RemoveConnectionAsync(AiProviderProfileDto? profile)
    {
        if (profile is null) return;
        var ok = await _dialogService.ConfirmAsync(
            "Remove AI connection?",
            $"Remove \"{profile.ConnectionName}\" and delete its locally stored API key?",
            "Remove",
            "Cancel",
            isDestructive: true);
        if (!ok) return;

        await _profileService.DeleteProfileAsync(profile.Id);
        if (EditingProfileId == profile.Id) StartNewConnection();
        await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
        _configChangeNotifier?.NotifyChanged($"Removed {profile.ConnectionName}");
        _notifications.Show("Connection removed", $"Removed \"{profile.ConnectionName}\".");
    }

    [RelayCommand]
    private async Task SetDefaultGenerationAsync(AiProviderProfileDto? profile)
    {
        if (profile is null) return;
        await _profileService.SetDefaultAsync(profile.Id, forGeneration: true, forEmbeddings: false);
        var recModel = AiModelRecommendationPolicy.SelectRecommendedGenerationModel(profile.AdapterKind, profile.ProviderPresetId, profile.Models)?.ModelId;
        if (!string.IsNullOrWhiteSpace(recModel))
        {
            await _routingService.SetAssignmentAsync(new SetAiModelAssignmentRequest(AiTaskRole.GeneralGenerationDefault, profile.Id, recModel));
        }
        await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
        _configChangeNotifier?.NotifyChanged("Default generation provider updated");
        _notifications.ShowSuccess("Default generation provider updated", $"\"{profile.ConnectionName}\" is now the default generation connection.");
    }

    [RelayCommand]
    private async Task SetDefaultEmbeddingAsync(AiProviderProfileDto? profile)
    {
        if (profile is null) return;
        try
        {
            await _profileService.SetDefaultAsync(profile.Id, forGeneration: false, forEmbeddings: true);
            var recEmb = AiModelRecommendationPolicy.SelectRecommendedEmbeddingModel(profile.AdapterKind, profile.Models)?.ModelId;
            if (!string.IsNullOrWhiteSpace(recEmb))
            {
                await _routingService.SetAssignmentAsync(new SetAiModelAssignmentRequest(AiTaskRole.GeneralEmbeddingDefault, profile.Id, recEmb));
            }
            await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
            _configChangeNotifier?.NotifyChanged("Default embedding provider updated");
            _notifications.ShowSuccess("Default embedding provider updated", $"\"{profile.ConnectionName}\" is now the default RAG embedding connection.");
        }
        catch (Exception ex)
        {
            _notifications.ShowWarning("Cannot set embedding default", ex.Message);
        }
    }

    [RelayCommand]
    private async Task RegisterManualModelAsync()
    {
        if (SelectedProfile is null || string.IsNullOrWhiteSpace(ManualModelIdInput))
        {
            _notifications.ShowWarning("Select connection & model", "Select a saved provider connection and enter a model identifier.");
            return;
        }

        await RunBusyAsync(async () =>
        {
            await _profileService.RegisterManualModelAsync(new RegisterManualModelRequest(
                SelectedProfile.Id, ManualModelIdInput.Trim(), ManualModelNameInput.Trim(),
                ManualSupportsText, ManualSupportsEmbeddings, ManualSupportsText, ManualSupportsVision, ManualSupportsStructured));
            ManualModelIdInput = string.Empty;
            ManualModelNameInput = string.Empty;
            await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
            _notifications.ShowSuccess("Model registered", "Manual model entry saved with explicit capability flags.");
        }, "Registering model…", "Could not register model.", _logger);
    }

    [RelayCommand]
    private async Task SaveRoutingAssignmentAsync()
    {
        var modelId = !string.IsNullOrWhiteSpace(SelectedRoutingModel?.ModelId)
            ? SelectedRoutingModel.ModelId
            : SelectedRoutingModelId?.Trim();

        if (SelectedRoutingProfile is null || string.IsNullOrWhiteSpace(modelId))
        {
            _notifications.ShowWarning("Incomplete routing", "Select a research task, a provider connection, and a compatible model.");
            return;
        }

        await RunBusyAsync(async () =>
        {
            var role = SelectedTaskDescriptor?.Role ?? SelectedRoutingRole;
            var assigned = await _routingService.SetAssignmentAsync(new SetAiModelAssignmentRequest(
                role, SelectedRoutingProfile.Id, modelId));
            await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
            _notifications.ShowSuccess("Independent task assignment saved",
                $"{AiTaskRoleCatalog.GetDisplayName(assigned.TaskRole)} now routes to {assigned.ConnectionName} ({assigned.ModelId}).");
        }, "Saving independent task assignment…", "Could not save task assignment.", _logger);
    }
}
