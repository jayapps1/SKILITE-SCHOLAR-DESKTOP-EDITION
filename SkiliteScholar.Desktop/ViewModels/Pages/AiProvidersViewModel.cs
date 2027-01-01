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
/// Single authoritative AI Configuration &amp; Providers platform with strict 3-way access-method separation:
/// Personal API (your API keys), Skilite Cloud AI (fully managed commercial service), and Local AI (Ollama).
/// Each access method preserves its saved configuration independently and displays only relevant controls.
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
        PersonalProviderPresets = ProviderPresets.Where(p => !p.IsManagedCloudProvider && !p.IsLocalProvider).ToList();
        TaskRoles = Enum.GetValues<AiTaskRole>();
        TaskRoleDescriptors = AiTaskRoleCatalog.GetConfigurableTasks();
        SelectedTaskDescriptor = TaskRoleDescriptors.First();
        SelectedPreset = PersonalProviderPresets.FirstOrDefault(p => p.PresetId == "gemini")
            ?? PersonalProviderPresets.FirstOrDefault()
            ?? ProviderPresets.First();
    }

    public IReadOnlyList<AiProviderDefinition> ProviderPresets { get; }
    public IReadOnlyList<AiProviderDefinition> PersonalProviderPresets { get; }
    public IReadOnlyList<AiTaskRole> TaskRoles { get; }
    public IReadOnlyList<AiTaskRoleDescriptor> TaskRoleDescriptors { get; }

    public ObservableCollection<AiProviderProfileDto> Profiles { get; } = [];
    public ObservableCollection<AiProviderProfileDto> PersonalProfiles { get; } = [];
    public ObservableCollection<AiProviderProfileDto> EnabledProfiles { get; } = [];
    public ObservableCollection<AiProviderProfileDto> EnabledPersonalProfiles { get; } = [];
    public ObservableCollection<AiModelDefinitionDto> SelectedProfileModels { get; } = [];
    public ObservableCollection<AiModelDefinitionDto> AvailableGenerationModels { get; } = [];
    public ObservableCollection<AiModelDefinitionDto> AvailableEmbeddingModels { get; } = [];
    public ObservableCollection<AiModelDefinitionDto> LocalGenerationModels { get; } = [];
    public ObservableCollection<AiModelDefinitionDto> LocalEmbeddingModels { get; } = [];
    public ObservableCollection<AiModelDefinitionDto> AvailableRoutingModels { get; } = [];
    public ObservableCollection<AiModelAssignmentDto> Assignments { get; } = [];
    public ObservableCollection<TaskRoutingRowViewModel> TaskRoutingRows { get; } = [];
    public ObservableCollection<AiProviderHealthSnapshotDto> ProviderHealthSnapshots { get; } = [];
    public ObservableCollection<AiAllowanceWarningDto> ActiveAllowanceWarnings { get; } = [];

    // Strict 3-way Access-Method Separation (API-20)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPersonalApiMode), nameof(IsSkiliteCloudMode), nameof(IsLocalAiMode), nameof(PersonalCardStatusText), nameof(CloudCardStatusText), nameof(LocalCardStatusText))]
    public partial AiProviderKind ActiveAccessMethod { get; set; } = AiProviderKind.OpenAi;

    public bool IsPersonalApiMode => ActiveAccessMethod is not AiProviderKind.SkiliteCloud and not AiProviderKind.Ollama;
    public bool IsSkiliteCloudMode => ActiveAccessMethod == AiProviderKind.SkiliteCloud;
    public bool IsLocalAiMode => ActiveAccessMethod == AiProviderKind.Ollama;

    public string PersonalCardStatusText => IsPersonalApiMode ? "Active · Your API keys" : "Your API keys";
    public string CloudCardStatusText => IsSkiliteCloudMode ? "Active · Managed AI" : "Managed AI";
    public string LocalCardStatusText => IsLocalAiMode ? "Active · Your computer" : "Your computer";

    // Personal AI Configuration state
    [ObservableProperty] public partial AiProviderProfileDto? SelectedGeneralGenProfile { get; set; }
    [ObservableProperty] public partial AiProviderProfileDto? SelectedGeneralEmbProfile { get; set; }
    [ObservableProperty] public partial AiModelDefinitionDto? SelectedActiveGenerationModel { get; set; }
    [ObservableProperty] public partial AiModelDefinitionDto? SelectedActiveEmbeddingModel { get; set; }
    [ObservableProperty] public partial string SelectedProviderConnectionStatus { get; set; } = "Not Connected";
    [ObservableProperty] public partial string GeneralGenerationReadiness { get; set; } = "Not Tested";
    [ObservableProperty] public partial string GeneralEmbeddingReadiness { get; set; } = "Not Tested";
    [ObservableProperty] public partial string UnverifiedModelsNotice { get; set; } = string.Empty;
    [ObservableProperty] public partial string CustomizedTasksSummary { get; set; } = "All research tasks use your general AI configuration.";
    [ObservableProperty] public partial bool IsProviderEditorOpen { get; set; }

    // Managed Skilite Cloud AI state (completely separated from personal API keys/models)
    [ObservableProperty] public partial bool IsCloudConnected { get; set; }
    [ObservableProperty] public partial bool IsCloudQuotaExhausted { get; set; }
    [ObservableProperty] public partial string CloudConnectionStatusLabel { get; set; } = "Not Connected";
    [ObservableProperty] public partial string CloudAccountDisplay { get; set; } = "Not signed in";
    [ObservableProperty] public partial string CloudPlanDisplay { get; set; } = "Starter (Local)";
    [ObservableProperty] public partial string CloudCreditsDisplay { get; set; } = "Connect your Skilite account to view allowance";
    [ObservableProperty] public partial string CloudCapabilitiesDisplay { get; set; } = "Academic writing, research assistant, and source embeddings according to active plan.";
    [ObservableProperty] public partial string CloudHealthSummary { get; set; } = "Connect your Skilite account to access managed AI.";

    // Local AI (Ollama) state (completely separated from personal keys and Cloud)
    [ObservableProperty] public partial string LocalServerUrlInput { get; set; } = "http://localhost:11434";
    [ObservableProperty] public partial string LocalConnectionStatus { get; set; } = "Not Connected";
    [ObservableProperty] public partial string LocalGuidanceMessage { get; set; } = "Run Ollama locally on your computer with zero external data transmission.";
    [ObservableProperty] public partial AiModelDefinitionDto? SelectedLocalGenerationModel { get; set; }
    [ObservableProperty] public partial AiModelDefinitionDto? SelectedLocalEmbeddingModel { get; set; }

    // Shared Summary & Refresh state
    [ObservableProperty] public partial string ActiveAccessMethodSummary { get; set; } = "Personal API";
    [ObservableProperty] public partial string ActiveGenerationSummary { get; set; } = "Checking active configuration…";
    [ObservableProperty] public partial string ActiveEmbeddingSummary { get; set; } = "Checking active embeddings…";
    [ObservableProperty] public partial bool HasAllowanceWarnings { get; set; }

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

    [ObservableProperty] public partial string ConnectionNameInput { get; set; } = "Google Gemini";
    [ObservableProperty] public partial string BaseUrlInput { get; set; } = "https://generativelanguage.googleapis.com/v1beta";
    [ObservableProperty] public partial bool AllowLocalHttpInput { get; set; }
    [ObservableProperty] public partial string PendingApiKeyInput { get; set; } = string.Empty;
    [ObservableProperty] public partial string CloudConnectionHint { get; set; } = "Checking Skilite Cloud status…";

    // Expandable Advanced Technical Settings
    [ObservableProperty] public partial int TimeoutSecondsInput { get; set; } = 90;
    [ObservableProperty] public partial int MaxRequestTokensInput { get; set; } = 8192;
    [ObservableProperty] public partial int MaxConcurrentRequestsInput { get; set; } = 2;
    [ObservableProperty] public partial string DailyRequestLimitInput { get; set; } = "200";
    [ObservableProperty] public partial string MonthlySpendLimitInput { get; set; } = "25.00";
    [ObservableProperty] public partial bool EnforceLocalLimitsInput { get; set; } = true;

    // Manual model registration (collapsed inside Diagnostics)
    [ObservableProperty] public partial string ManualModelIdInput { get; set; } = string.Empty;
    [ObservableProperty] public partial string ManualModelNameInput { get; set; } = string.Empty;
    [ObservableProperty] public partial bool ManualSupportsText { get; set; } = true;
    [ObservableProperty] public partial bool ManualSupportsEmbeddings { get; set; }
    [ObservableProperty] public partial bool ManualSupportsStructured { get; set; } = true;
    [ObservableProperty] public partial bool ManualSupportsVision { get; set; }

    // Optional Task Customization editor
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
        AiAuthMethod.GoogleApiKeyHeader => "Google Gemini API Key (stored locally via DPAPI)",
        AiAuthMethod.AnthropicApiKeyHeader => "Anthropic API Key (stored locally via DPAPI)",
        _ => $"{SelectedPreset.DisplayName} API Key (stored locally via DPAPI)"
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
        SelectedProviderConnectionStatus = value?.StatusBadgeText ?? "Not Connected";
        if (value is null) return;

        var confirmed = AiModelRecommendationPolicy.FilterConfirmedGenerationModels(value.AdapterKind, value.ProviderPresetId, value.Models);
        foreach (var gm in confirmed) AvailableGenerationModels.Add(gm);

        var unverifiedCount = AiModelRecommendationPolicy.FilterUnverifiedGenerationModels(value.AdapterKind, value.ProviderPresetId, value.Models).Count;
        if (unverifiedCount > 0)
        {
            UnverifiedModelsNotice = $"{unverifiedCount} experimental or unverified model(s) discovered from {value.ProviderDisplayName} are withheld from the default compatible list to prevent API incompatibility errors.";
        }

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
    private void ToggleAddProviderEditor()
    {
        StartNewConnection();
        IsProviderEditorOpen = !IsProviderEditorOpen;
    }

    [RelayCommand]
    private async Task LoadAllAsync()
    {
        await RunBusyAsync(async () =>
        {
            await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
        }, "Loading AI Configuration…", "Could not load AI configuration.", _logger);
    }

    private async Task LoadCoreAsync(bool refreshCloudFromServer, bool refreshBalances)
    {
        if (_aiConfigService is not null)
        {
            ActiveAccessMethod = await _aiConfigService.GetActiveProviderKindAsync();
        }

        var cloud = await _cloudConnection.GetStatusAsync(refreshFromServer: refreshCloudFromServer);
        var normalizedPlan = CloudPlanNameFormatter.Format(cloud.PlanTier);
        IsCloudConnected = cloud.IsLinked && cloud.State == CloudConnectionState.Connected;
        CloudConnectionStatusLabel = IsCloudConnected ? "Connected" : "Not Connected";
        CloudAccountDisplay = cloud.IsLinked ? (cloud.Email ?? cloud.DisplayName ?? "Linked Account") : "Not connected";
        CloudPlanDisplay = normalizedPlan;
        CloudConnectionHint = cloud.IsLinked
            ? $"Skilite Cloud connected ({CloudAccountDisplay} · {normalizedPlan} plan). Provider infrastructure and model routing are managed automatically by Skilite."
            : "Connect your Skilite account in Settings to access managed AI without configuring personal API keys.";

        var routes = await _routingService.ListAssignmentsAsync();
        Assignments.Clear();
        foreach (var r in routes) Assignments.Add(r);

        var list = await _profileService.ListForCurrentResearcherAsync();
        var prevId = SelectedProfile?.Id;
        Profiles.Clear();
        PersonalProfiles.Clear();
        EnabledProfiles.Clear();
        EnabledPersonalProfiles.Clear();

        foreach (var p in list)
        {
            Profiles.Add(p);
            if (p.IsEnabled) EnabledProfiles.Add(p);
            if (p.AdapterKind is not AiAdapterKind.SkiliteCloudManaged and not AiAdapterKind.OllamaLocal)
            {
                PersonalProfiles.Add(p);
                if (p.IsEnabled) EnabledPersonalProfiles.Add(p);
            }
        }

        SelectedProfile = prevId.HasValue ? Profiles.FirstOrDefault(p => p.Id == prevId.Value) : PersonalProfiles.FirstOrDefault() ?? Profiles.FirstOrDefault();

        // Bind Personal API defaults
        var genAssign = Assignments.FirstOrDefault(a => a.TaskRole == AiTaskRole.GeneralGenerationDefault);
        var embAssign = Assignments.FirstOrDefault(a => a.TaskRole == AiTaskRole.GeneralEmbeddingDefault);

        SelectedGeneralGenProfile = (genAssign is not null ? EnabledPersonalProfiles.FirstOrDefault(p => p.Id == genAssign.ProviderProfileId) : null)
            ?? EnabledPersonalProfiles.FirstOrDefault(p => p.IsDefaultGeneration)
            ?? EnabledPersonalProfiles.FirstOrDefault();
        OnSelectedGeneralGenProfileChanged(SelectedGeneralGenProfile);

        SelectedGeneralEmbProfile = (embAssign is not null ? EnabledPersonalProfiles.FirstOrDefault(p => p.Id == embAssign.ProviderProfileId) : null)
            ?? EnabledPersonalProfiles.FirstOrDefault(p => p.IsDefaultEmbedding)
            ?? SelectedGeneralGenProfile;
        OnSelectedGeneralEmbProfileChanged(SelectedGeneralEmbProfile);

        // Bind Local AI (Ollama) state independently
        var ollama = Profiles.FirstOrDefault(p => p.AdapterKind == AiAdapterKind.OllamaLocal);
        LocalGenerationModels.Clear();
        LocalEmbeddingModels.Clear();
        if (ollama is not null)
        {
            LocalServerUrlInput = ollama.BaseUrl;
            LocalConnectionStatus = ollama.StatusBadgeText;
            LocalGuidanceMessage = string.IsNullOrWhiteSpace(ollama.LastConnectionMessage)
                ? "Ollama local runtime configured. Click Connect to verify availability and discover installed models."
                : ollama.LastConnectionMessage;
            foreach (var m in AiModelRecommendationPolicy.FilterConfirmedGenerationModels(AiAdapterKind.OllamaLocal, "ollama", ollama.Models))
                LocalGenerationModels.Add(m);
            foreach (var m in AiModelRecommendationPolicy.FilterAndRankEmbeddingModels(AiAdapterKind.OllamaLocal, ollama.Models))
                LocalEmbeddingModels.Add(m);
            SelectedLocalGenerationModel = LocalGenerationModels.FirstOrDefault();
            SelectedLocalEmbeddingModel = LocalEmbeddingModels.FirstOrDefault();
        }
        else
        {
            LocalConnectionStatus = "Not Connected";
            LocalGuidanceMessage = "Install Ollama (https://ollama.com), pull a local model, and click Connect to run AI privately on your computer.";
        }

        SelectedRoutingProfile ??= EnabledPersonalProfiles.FirstOrDefault() ?? EnabledProfiles.FirstOrDefault();
        RefreshAvailableRoutingModels();

        await RefreshHealthDashboardCoreAsync(refreshBalances: refreshBalances);
        await RebuildTaskRoutingRowsAsync();
    }

    private async Task RebuildTaskRoutingRowsAsync()
    {
        TaskRoutingRows.Clear();
        var customCount = 0;
        foreach (var desc in TaskRoleDescriptors)
        {
            var resolved = await _routingService.ResolveEffectiveRouteAsync(desc.Role);
            var providerName = resolved?.Profile.ProviderDisplayName ?? "Not configured";
            var modelId = resolved?.ModelId ?? (desc.RequiresNativeImageGeneration ? "No image model assigned" : "Not configured");
            var isCustom = resolved?.IsIndependentAssignment ?? false;
            if (isCustom) customCount++;
            var sourceLabel = isCustom
                ? "Custom assignment"
                : (desc.InheritsEmbeddingDefault ? "General Embedding Default" : "General Default");

            var snap = resolved is not null ? ProviderHealthSnapshots.FirstOrDefault(s => s.ProfileId == resolved.Profile.Id) : null;
            var readiness = resolved is null ? "Not configured"
                : desc.InheritsEmbeddingDefault ? (snap?.EmbeddingReadiness ?? "Not Tested")
                : desc.RequiresNativeImageGeneration ? (snap?.ImageGenerationReadiness ?? "Not Tested")
                : desc.RequiresVisionInput ? (snap?.VisionReadiness ?? "Ready")
                : (snap?.GenerationReadiness ?? "Not Tested");

            TaskRoutingRows.Add(new TaskRoutingRowViewModel(
                desc.Role, desc.DisplayName, desc.Category, desc.RequiredCapability, desc.Description,
                isCustom, sourceLabel, providerName, modelId, readiness));
        }

        CustomizedTasksSummary = customCount == 0
            ? "All research tasks use your general AI configuration."
            : $"{customCount} research task(s) customized; all other tasks use your general defaults.";
    }

    /// <summary>
    /// Access-method-aware Refresh All (API-16 / Section 34):
    /// Personal API refreshes personal connections/models/balances; Cloud refreshes account/credits;
    /// Local AI checks Ollama runtime and installed models. Never triggers paid generation.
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
            if (IsSkiliteCloudMode)
            {
                RefreshProgressText = "Refreshing Skilite Cloud account, subscription, and available credits…";
                await LoadCoreAsync(refreshCloudFromServer: true, refreshBalances: false);
            }
            else if (IsLocalAiMode)
            {
                var ollama = Profiles.FirstOrDefault(p => p.AdapterKind == AiAdapterKind.OllamaLocal);
                if (ollama is not null)
                {
                    RefreshProgressText = "Checking local Ollama runtime…";
                    await _profileService.TestConnectionAsync(ollama.Id, ct);
                    RefreshProgressText = "Discovering installed local models…";
                    await _discoveryService.DiscoverAndSyncModelsAsync(ollama.Id, ct);
                }
                await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
            }
            else
            {
                RefreshProgressText = "Checking personal provider connections…";
                var profiles = await _profileService.ListForCurrentResearcherAsync(ct);
                foreach (var p in profiles.Where(x => x.IsEnabled && x.AdapterKind is not AiAdapterKind.SkiliteCloudManaged and not AiAdapterKind.OllamaLocal))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        RefreshProgressText = $"Testing connection for {p.ConnectionName}…";
                        await _profileService.TestConnectionAsync(p.Id, ct);

                        RefreshProgressText = $"Refreshing models for {p.ConnectionName}…";
                        await _discoveryService.DiscoverAndSyncModelsAsync(p.Id, ct);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        failures.Add($"{p.ConnectionName}: {ex.Message}");
                    }
                }

                RefreshProgressText = "Refreshing balances and usage…";
                await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: true);
            }

            LastRefreshedDisplay = $"Last updated: {DateTime.Now:HH:mm:ss}";
            _configChangeNotifier?.NotifyChanged("Refresh completed");

            if (failures.Count == 0)
            {
                RefreshProgressText = "Up to date.";
                _notifications.ShowSuccess("AI Configuration Refreshed", "Connection status, models, and usage are up to date.");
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
            _logger.LogWarning(ex, "Refresh failed.");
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
        ActiveAccessMethod = AiProviderKind.OpenAi;
        if (_aiConfigService is not null)
        {
            await _aiConfigService.SetActiveProviderKindAsync(AiProviderKind.OpenAi);
        }
        await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
        _configChangeNotifier?.NotifyChanged("Switched access method to Personal API");
        _notifications.ShowSuccess("Personal API active", "Skilite Scholar will use your personal AI provider connections.");
    }

    [RelayCommand]
    private async Task UseLocalAiAccessAsync()
    {
        ActiveAccessMethod = AiProviderKind.Ollama;
        if (_aiConfigService is not null)
        {
            await _aiConfigService.SetActiveProviderKindAsync(AiProviderKind.Ollama);
        }
        await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
        _configChangeNotifier?.NotifyChanged("Switched access method to Local AI");
        _notifications.ShowSuccess("Local AI active", "Skilite Scholar will run AI privately via your local Ollama server.");
    }

    [RelayCommand]
    private async Task UseSkiliteCloudAccessAsync()
    {
        ActiveAccessMethod = AiProviderKind.SkiliteCloud;
        if (_aiConfigService is not null)
        {
            await _aiConfigService.SetActiveProviderKindAsync(AiProviderKind.SkiliteCloud);
        }
        await LoadCoreAsync(refreshCloudFromServer: true, refreshBalances: false);
        _configChangeNotifier?.NotifyChanged("Switched access method to Skilite Cloud AI");
        if (IsCloudConnected)
        {
            _notifications.ShowSuccess("Skilite Cloud AI active", "Provider infrastructure and model routing are managed automatically by Skilite.");
        }
        else
        {
            _notifications.Show("Connect Skilite Cloud", "Sign in to your Skilite account to use managed Cloud AI.");
        }
    }

    [RelayCommand]
    private async Task ConnectLocalOllamaAsync()
    {
        await RunBusyAsync(async () =>
        {
            var existing = Profiles.FirstOrDefault(p => p.AdapterKind == AiAdapterKind.OllamaLocal);
            var saved = await _profileService.SaveProfileAsync(new SaveAiProviderProfileRequest(
                ProfileId: existing?.Id,
                ConnectionName: "Ollama (Local AI)",
                ProviderPresetId: "ollama",
                AdapterKind: AiAdapterKind.OllamaLocal,
                AuthMethod: AiAuthMethod.NoneLocal,
                BaseUrl: string.IsNullOrWhiteSpace(LocalServerUrlInput) ? "http://localhost:11434" : LocalServerUrlInput.Trim(),
                AllowInsecureLocalHttp: true,
                NewApiKey: null,
                TimeoutSeconds: 120,
                MaxRequestTokens: 8192,
                MaxConcurrentRequests: 1,
                DailyRequestLimit: null,
                MonthlyEstimatedSpendLimitUsd: null,
                EnforceLocalLimits: false,
                IsEnabled: true));

            var test = await _profileService.TestConnectionAsync(saved.Id);
            if (test.Succeeded)
            {
                await _discoveryService.DiscoverAndSyncModelsAsync(saved.Id);
                _notifications.ShowSuccess("Ollama connected", test.Message);
            }
            else
            {
                _notifications.ShowWarning("Ollama not reachable", test.Message);
            }

            await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
            _configChangeNotifier?.NotifyChanged("Updated Local Ollama connection");
        }, "Connecting to local Ollama server…", "Could not connect to local Ollama server.", _logger);
    }

    [RelayCommand]
    private async Task SaveLocalAiConfigurationAsync()
    {
        var ollama = Profiles.FirstOrDefault(p => p.AdapterKind == AiAdapterKind.OllamaLocal);
        if (ollama is null)
        {
            await ConnectLocalOllamaAsync();
            return;
        }

        await RunBusyAsync(async () =>
        {
            if (SelectedLocalGenerationModel is not null)
            {
                await _profileService.SetDefaultAsync(ollama.Id, forGeneration: true, forEmbeddings: false);
                await _routingService.SetAssignmentAsync(new SetAiModelAssignmentRequest(
                    AiTaskRole.GeneralGenerationDefault, ollama.Id, SelectedLocalGenerationModel.ModelId));
            }
            if (SelectedLocalEmbeddingModel is not null)
            {
                await _profileService.SetDefaultAsync(ollama.Id, forGeneration: false, forEmbeddings: true);
                await _routingService.SetAssignmentAsync(new SetAiModelAssignmentRequest(
                    AiTaskRole.GeneralEmbeddingDefault, ollama.Id, SelectedLocalEmbeddingModel.ModelId));
            }
            await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
            _configChangeNotifier?.NotifyChanged("Saved Local AI configuration");
            _notifications.ShowSuccess("Local AI configuration saved", "Your local Ollama defaults have been saved.");
        }, "Saving Local AI configuration…", "Could not save Local AI configuration.", _logger);
    }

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
            _notifications.ShowSuccess("Configuration saved",
                $"Default model set to {genProfile.ProviderDisplayName} ({SelectedActiveGenerationModel?.ModelId ?? "Auto"}). All compatible tasks updated.");
        }, "Saving AI configuration…", "Could not save AI configuration.", _logger);
    }

    [RelayCommand]
    private async Task ResetTaskAssignmentAsync(TaskRoutingRowViewModel? row)
    {
        if (row is null || !row.IsIndependentAssignment) return;
        await RunBusyAsync(async () =>
        {
            await _routingService.DeleteAssignmentAsync(row.Role);
            await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
            _notifications.ShowSuccess("Task reset", $"{row.DisplayName} now uses your general AI defaults.");
        }, $"Resetting {row.DisplayName}…", "Could not reset task assignment.", _logger);
    }

    [RelayCommand]
    private async Task ResetAllIndependentAssignmentsAsync()
    {
        var confirmed = await _dialogService.ConfirmAsync(
            "Reset all task customizations?",
            "All custom task assignments will be cleared so every research task uses your general AI configuration. Your general defaults and saved API keys remain intact.",
            "Reset All to General Defaults",
            "Cancel",
            isDestructive: true);
        if (!confirmed) return;

        await RunBusyAsync(async () =>
        {
            var count = await _routingService.ResetAllIndependentAssignmentsAsync();
            await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
            _notifications.ShowSuccess("Task customizations reset", $"Reset {count} custom task assignment(s) to general defaults.");
        }, "Resetting task customizations…", "Could not reset task customizations.", _logger);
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
        _notifications.Show("Recommended settings applied", "Click Save Connection to persist the recommended defaults.");
    }

    private async Task RefreshHealthDashboardCoreAsync(bool refreshBalances)
    {
        if (_healthService is null) return;
        var dash = await _healthService.GetDashboardAsync(refreshProviderBalances: refreshBalances);
        ActiveAccessMethodSummary = dash.ActiveAccessMethodLabel;
        ActiveGenerationSummary = dash.ActiveGenerationSummary;
        ActiveEmbeddingSummary = dash.ActiveEmbeddingSummary;

        IsCloudConnected = dash.CloudConnected;
        CloudConnectionStatusLabel = dash.CloudConnected ? "Connected" : "Not Connected";
        CloudPlanDisplay = dash.CloudPlanDisplayName;
        IsCloudQuotaExhausted = dash.CloudConnected && dash.CloudDailyRequestLimit > 0 && dash.CloudTodayRequests >= dash.CloudDailyRequestLimit;
        CloudCreditsDisplay = dash.CloudConnected
            ? (dash.CloudDailyRequestLimit > 0
                ? $"{Math.Max(0, dash.CloudDailyRequestLimit - dash.CloudTodayRequests)} of {dash.CloudDailyRequestLimit} daily requests remaining"
                : dash.CloudStatusMessage)
            : "Connect your Skilite account to view available credits";
        CloudCapabilitiesDisplay = dash.CloudManagedAiEnabled
            ? "Academic writing, research assistant, literature review, and managed embeddings (routing managed by Skilite)."
            : "Upgrade or connect an eligible plan to enable Managed Cloud AI.";
        CloudHealthSummary = dash.CloudStatusMessage;

        ProviderHealthSnapshots.Clear();
        foreach (var item in dash.PersonalProviders.Where(p => p.AdapterKind != AiAdapterKind.OllamaLocal))
            ProviderHealthSnapshots.Add(item);

        var genSnap = SelectedGeneralGenProfile is not null
            ? ProviderHealthSnapshots.FirstOrDefault(s => s.ProfileId == SelectedGeneralGenProfile.Id)
            : ProviderHealthSnapshots.FirstOrDefault(s => s.IsDefaultGeneration);
        GeneralGenerationReadiness = genSnap?.GenerationReadiness ?? "Not Tested";
        if (genSnap is not null) SelectedProviderConnectionStatus = genSnap.ConnectionReadiness;

        var embSnap = SelectedGeneralEmbProfile is not null
            ? ProviderHealthSnapshots.FirstOrDefault(s => s.ProfileId == SelectedGeneralEmbProfile.Id)
            : ProviderHealthSnapshots.FirstOrDefault(s => s.IsDefaultEmbedding);
        GeneralEmbeddingReadiness = embSnap?.EmbeddingReadiness ?? "Not Tested";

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
        IsProviderEditorOpen = true;
        EditingProfileId = profile.Id;
        SelectedPreset = PersonalProviderPresets.FirstOrDefault(p => p.PresetId == profile.ProviderPresetId)
            ?? ProviderPresets.FirstOrDefault(p => p.PresetId == profile.ProviderPresetId)
            ?? ProviderPresets.First();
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
            IsProviderEditorOpen = false;
            await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
            SelectedProfile = Profiles.FirstOrDefault(p => p.Id == saved.Id);
            _configChangeNotifier?.NotifyChanged($"Saved provider {saved.ConnectionName}");
            _notifications.ShowSuccess("Provider saved", $"Saved \"{saved.ConnectionName}\". Click Test Connection to verify.");
        }, "Saving provider…", "Could not save provider connection.", _logger);
    }

    [RelayCommand]
    private async Task TestConnectionAsync(AiProviderProfileDto? profile)
    {
        if (profile is null) return;
        await RunBusyAsync(async () =>
        {
            var res = await _profileService.TestConnectionAsync(profile.Id);
            if (res.Succeeded) _notifications.ShowSuccess("Connected", $"{profile.ConnectionName} is connected.");
            else _notifications.ShowWarning("Connection Failed", res.Message);
            await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
            _configChangeNotifier?.NotifyChanged($"Tested connection {profile.ConnectionName}");
        }, $"Connecting to {profile.ConnectionName}…", "Connection test failed.", _logger);
    }

    [RelayCommand]
    private async Task DiscoverModelsAsync(AiProviderProfileDto? profile)
    {
        if (profile is null) return;
        await RunBusyAsync(async () =>
        {
            var models = await _discoveryService.DiscoverAndSyncModelsAsync(profile.Id);
            await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
            _configChangeNotifier?.NotifyChanged($"Refreshed models for {profile.ConnectionName}");
            _notifications.ShowSuccess("Models refreshed", $"Discovered {models.Count} model(s) for \"{profile.ConnectionName}\".");
        }, $"Refreshing models for {profile.ConnectionName}…", "Could not refresh models.", _logger);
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
            "Remove AI provider?",
            $"Remove \"{profile.ConnectionName}\" and delete its locally stored API key? Any task assignments using this provider will revert to your remaining default.",
            "Remove",
            "Cancel",
            isDestructive: true);
        if (!ok) return;

        await _profileService.DeleteProfileAsync(profile.Id);
        if (EditingProfileId == profile.Id) StartNewConnection();
        await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
        _configChangeNotifier?.NotifyChanged($"Removed {profile.ConnectionName}");
        _notifications.Show("Provider removed", $"Removed \"{profile.ConnectionName}\".");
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
        _notifications.ShowSuccess("General default updated", $"\"{profile.ConnectionName}\" is now your default AI provider.");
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
            _notifications.ShowSuccess("Embedding default updated", $"\"{profile.ConnectionName}\" is now your default embedding provider.");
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
            _notifications.ShowWarning("Select provider & model", "Select a saved provider and enter a model identifier.");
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
            _notifications.ShowSuccess("Model registered", "Manual model entry saved.");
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
            _notifications.ShowWarning("Incomplete customization", "Select a research task, a provider, and a compatible model.");
            return;
        }

        await RunBusyAsync(async () =>
        {
            var role = SelectedTaskDescriptor?.Role ?? SelectedRoutingRole;
            var assigned = await _routingService.SetAssignmentAsync(new SetAiModelAssignmentRequest(
                role, SelectedRoutingProfile.Id, modelId));
            await LoadCoreAsync(refreshCloudFromServer: false, refreshBalances: false);
            _notifications.ShowSuccess("Task customization saved",
                $"{AiTaskRoleCatalog.GetDisplayName(assigned.TaskRole)} now uses {assigned.ConnectionName} ({assigned.ModelId}).");
        }, "Saving task customization…", "Could not save task customization.", _logger);
    }
}
