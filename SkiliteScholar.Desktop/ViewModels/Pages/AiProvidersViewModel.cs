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

/// <summary>
/// Dedicated AI Providers page supporting multiple saved connections per provider,
/// provider-specific dynamic configuration forms, live model discovery, manual model registration,
/// and independent task-level model routing (generation vs RAG embeddings).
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
        IAiProviderConfigurationService? aiConfigService = null)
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

        ProviderPresets = _registry.GetDefinitions();
        TaskRoles = Enum.GetValues<AiTaskRole>();
        SelectedPreset = ProviderPresets.FirstOrDefault(p => p.PresetId == "openai") ?? ProviderPresets.First();
    }

    public IReadOnlyList<AiProviderDefinition> ProviderPresets { get; }
    public IReadOnlyList<AiTaskRole> TaskRoles { get; }

    public ObservableCollection<AiProviderProfileDto> Profiles { get; } = [];
    public ObservableCollection<AiModelDefinitionDto> SelectedProfileModels { get; } = [];
    public ObservableCollection<AiModelDefinitionDto> AvailableGenerationModels { get; } = [];
    public ObservableCollection<AiModelDefinitionDto> AvailableEmbeddingModels { get; } = [];
    public ObservableCollection<AiModelAssignmentDto> Assignments { get; } = [];
    public ObservableCollection<AiProviderHealthSnapshotDto> ProviderHealthSnapshots { get; } = [];
    public ObservableCollection<AiAllowanceWarningDto> ActiveAllowanceWarnings { get; } = [];

    [ObservableProperty] public partial AiModelDefinitionDto? SelectedActiveGenerationModel { get; set; }
    [ObservableProperty] public partial AiModelDefinitionDto? SelectedActiveEmbeddingModel { get; set; }
    [ObservableProperty] public partial string ActiveAccessMethodSummary { get; set; } = "Personal API";
    [ObservableProperty] public partial string ActiveGenerationSummary { get; set; } = "Checking active generation provider…";
    [ObservableProperty] public partial string ActiveEmbeddingSummary { get; set; } = "Checking active embedding provider…";
    [ObservableProperty] public partial string CloudHealthSummary { get; set; } = "Not connected to Skilite Cloud.";
    [ObservableProperty] public partial bool HasAllowanceWarnings { get; set; }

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
    [ObservableProperty] public partial int MaxRequestTokensInput { get; set; } = 4096;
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

    // Independent model routing editor
    [ObservableProperty] public partial AiTaskRole SelectedRoutingRole { get; set; } = AiTaskRole.ResearchAssistant;
    [ObservableProperty] public partial AiProviderProfileDto? SelectedRoutingProfile { get; set; }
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
        }
    }

    partial void OnSelectedProfileChanged(AiProviderProfileDto? value)
    {
        SelectedProfileModels.Clear();
        AvailableGenerationModels.Clear();
        AvailableEmbeddingModels.Clear();
        SelectedActiveGenerationModel = null;
        SelectedActiveEmbeddingModel = null;
        if (value is null) return;
        foreach (var m in value.Models) SelectedProfileModels.Add(m);

        var genModels = AiModelRecommendationPolicy.FilterAndRankGenerationModels(value.AdapterKind, value.ProviderPresetId, value.Models);
        foreach (var gm in genModels) AvailableGenerationModels.Add(gm);
        SelectedActiveGenerationModel = AvailableGenerationModels.FirstOrDefault();

        var embModels = AiModelRecommendationPolicy.FilterAndRankEmbeddingModels(value.AdapterKind, value.Models);
        foreach (var em in embModels) AvailableEmbeddingModels.Add(em);
        SelectedActiveEmbeddingModel = AvailableEmbeddingModels.FirstOrDefault();
    }

    partial void OnSelectedRoutingProfileChanged(AiProviderProfileDto? value)
    {
        if (value is null) return;
        var suggested = SelectedRoutingRole == AiTaskRole.RagEmbeddings
            ? value.Models.FirstOrDefault(m => m.SupportsEmbeddings)?.ModelId
            : value.Models.FirstOrDefault(m => m.SupportsTextGeneration)?.ModelId;
        SelectedRoutingModelId = suggested ?? value.Models.FirstOrDefault()?.ModelId ?? string.Empty;
    }

    protected override async Task OnNavigatedToAsync() => await LoadAllAsync();

    public override void OnNavigatedFrom()
    {
        PendingApiKeyInput = string.Empty;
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
            var cloud = await _cloudConnection.GetStatusAsync(refreshFromServer: false);
            var normalizedPlan = CloudPlanNameFormatter.Format(cloud.PlanTier);
            CloudConnectionHint = cloud.IsLinked
                ? $"Skilite Cloud linked ({cloud.Email ?? cloud.DisplayName ?? "Account"} · {normalizedPlan} plan). Managed AI uses your server entitlement — no personal API key required."
                : "Skilite Cloud is not connected yet. Connect in Settings or upgrade in Plans & Billing to use Managed Cloud AI.";

            var list = await _profileService.ListForCurrentResearcherAsync();
            var prevId = SelectedProfile?.Id;
            Profiles.Clear();
            foreach (var p in list) Profiles.Add(p);
            SelectedProfile = prevId.HasValue ? Profiles.FirstOrDefault(p => p.Id == prevId.Value) : Profiles.FirstOrDefault();
            SelectedRoutingProfile ??= Profiles.FirstOrDefault();

            var routes = await _routingService.ListAssignmentsAsync();
            Assignments.Clear();
            foreach (var r in routes) Assignments.Add(r);

            await RefreshHealthDashboardCoreAsync(refreshBalances: false);
        }, "Loading AI Providers…", "Could not load AI provider connections.", _logger);
    }

    [RelayCommand]
    private async Task UsePersonalApiAccessAsync()
    {
        if (_aiConfigService is null) return;
        await _aiConfigService.SetActiveProviderKindAsync(AiProviderKind.OpenAi);
        await RefreshHealthDashboardCoreAsync(refreshBalances: false);
        _notifications.ShowSuccess("AI access method updated", $"Active access method set to {ActiveAccessMethodSummary}.");
    }

    [RelayCommand]
    private async Task UseLocalAiAccessAsync()
    {
        if (_aiConfigService is null) return;
        await _aiConfigService.SetActiveProviderKindAsync(AiProviderKind.Ollama);
        await RefreshHealthDashboardCoreAsync(refreshBalances: false);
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
        await RefreshHealthDashboardCoreAsync(refreshBalances: false);
        _notifications.ShowSuccess("AI access method updated", "Active access method set to Skilite Cloud AI (Managed Gateway).");
    }

    [RelayCommand]
    private async Task SaveActiveModelSelectionsAsync()
    {
        if (SelectedProfile is null) return;
        await RunBusyAsync(async () =>
        {
            if (SelectedActiveGenerationModel is not null)
            {
                await _routingService.SetAssignmentAsync(new SetAiModelAssignmentRequest(AiTaskRole.ResearchAssistant, SelectedProfile.Id, SelectedActiveGenerationModel.ModelId));
                await _routingService.SetAssignmentAsync(new SetAiModelAssignmentRequest(AiTaskRole.AiDraftGeneration, SelectedProfile.Id, SelectedActiveGenerationModel.ModelId));
            }
            if (SelectedActiveEmbeddingModel is not null)
            {
                await _routingService.SetAssignmentAsync(new SetAiModelAssignmentRequest(AiTaskRole.RagEmbeddings, SelectedProfile.Id, SelectedActiveEmbeddingModel.ModelId));
            }
            await LoadAllAsync();
            _notifications.ShowSuccess("Active models saved", $"Saved generation/embedding model selection for \"{SelectedProfile.ConnectionName}\".");
        }, "Saving active model selections…", "Could not save model selections.", _logger);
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

    [RelayCommand]
    private async Task RefreshHealthAndUsageAsync()
    {
        await RunBusyAsync(() => RefreshHealthDashboardCoreAsync(refreshBalances: true),
            "Refreshing provider health & usage…", "Could not refresh provider health.", _logger);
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
        TimeoutSecondsInput = 60;
        MaxRequestTokensInput = 4096;
        MaxConcurrentRequestsInput = 2;
        DailyRequestLimitInput = "200";
        MonthlySpendLimitInput = "25.00";
        EnforceLocalLimitsInput = true;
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
            await LoadAllAsync();
            SelectedProfile = Profiles.FirstOrDefault(p => p.Id == saved.Id);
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
            await LoadAllAsync();
        }, $"Testing {profile.ConnectionName}…", "Connection test failed.", _logger);
    }

    [RelayCommand]
    private async Task DiscoverModelsAsync(AiProviderProfileDto? profile)
    {
        if (profile is null) return;
        await RunBusyAsync(async () =>
        {
            var models = await _discoveryService.DiscoverAndSyncModelsAsync(profile.Id);
            await LoadAllAsync();
            _notifications.ShowSuccess("Models discovered", $"Loaded {models.Count} model(s) for \"{profile.ConnectionName}\".");
        }, $"Discovering models for {profile.ConnectionName}…", "Could not discover models (you can also add models manually).", _logger);
    }

    [RelayCommand]
    private async Task ToggleEnabledAsync(AiProviderProfileDto? profile)
    {
        if (profile is null) return;
        await _profileService.SetEnabledAsync(profile.Id, !profile.IsEnabled);
        await LoadAllAsync();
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
        await LoadAllAsync();
        _notifications.Show("Connection removed", $"Removed \"{profile.ConnectionName}\".");
    }

    [RelayCommand]
    private async Task SetDefaultGenerationAsync(AiProviderProfileDto? profile)
    {
        if (profile is null) return;
        await _profileService.SetDefaultAsync(profile.Id, forGeneration: true, forEmbeddings: false);
        await LoadAllAsync();
        _notifications.ShowSuccess("Default generation provider updated", $"\"{profile.ConnectionName}\" is now the default generation connection.");
    }

    [RelayCommand]
    private async Task SetDefaultEmbeddingAsync(AiProviderProfileDto? profile)
    {
        if (profile is null) return;
        try
        {
            await _profileService.SetDefaultAsync(profile.Id, forGeneration: false, forEmbeddings: true);
            await LoadAllAsync();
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
            await LoadAllAsync();
            _notifications.ShowSuccess("Model registered", "Manual model entry saved with explicit capability flags.");
        }, "Registering model…", "Could not register model.", _logger);
    }

    [RelayCommand]
    private async Task SaveRoutingAssignmentAsync()
    {
        if (SelectedRoutingProfile is null || string.IsNullOrWhiteSpace(SelectedRoutingModelId))
        {
            _notifications.ShowWarning("Incomplete routing", "Select both a provider connection and a model identifier.");
            return;
        }

        await RunBusyAsync(async () =>
        {
            var assigned = await _routingService.SetAssignmentAsync(new SetAiModelAssignmentRequest(
                SelectedRoutingRole, SelectedRoutingProfile.Id, SelectedRoutingModelId.Trim()));
            await LoadAllAsync();
            _notifications.ShowSuccess("Model route saved", $"{assigned.TaskRole} now routes to {assigned.ConnectionName} ({assigned.ModelId}).");
        }, "Saving model route…", "Could not save model routing assignment.", _logger);
    }
}
