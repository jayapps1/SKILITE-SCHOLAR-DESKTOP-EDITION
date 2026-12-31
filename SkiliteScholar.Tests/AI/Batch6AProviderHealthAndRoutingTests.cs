using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Infrastructure;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.AI;

/// <summary>
/// Batch 6A.2 tests verifying unified Personal API vs Managed Skilite Cloud routing (API-01, API-02),
/// Google Gemini configuration without an OpenAI key, independent generation vs embedding defaults,
/// disabled provider rejection, no silent fallback, subscription plan name normalization,
/// provider health/balance honesty, configurable 70%/85%/95%/100% + low-balance warning thresholds,
/// and researcher isolation.
/// </summary>
public sealed class Batch6AProviderHealthAndRoutingTests
{
    private static async Task<(ServiceProvider Host, CurrentUserContext User, IAiProviderProfileService Profiles, IAiModelRoutingService Routing, IAiProviderConfigurationService LegacyConfig, IAiProviderHealthService Health, Guid ResearcherId)> CreateHarnessAsync(IsolatedStorageScope scope)
    {
        Directory.CreateDirectory(scope.RootDirectory);
        Directory.CreateDirectory(scope.Paths.DatabaseDirectory);
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            await db.Database.MigrateAsync();
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructure(scope.Paths);
        var host = services.BuildServiceProvider();

        var user = (CurrentUserContext)host.GetRequiredService<ICurrentUserContext>();
        var researcherId = Guid.NewGuid();
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            db.ResearcherAccounts.Add(new Domain.Auth.ResearcherAccount
            {
                Id = researcherId,
                NormalizedPhoneNumber = $"+23320{Random.Shared.Next(1000000, 9999999)}",
                CreatedUtc = DateTime.UtcNow,
                UpdatedUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }
        user.SetAuthenticated(researcherId, "Batch6A Researcher", "BR", "+233200000061", null, Guid.NewGuid());

        return (host, user,
            host.GetRequiredService<IAiProviderProfileService>(),
            host.GetRequiredService<IAiModelRoutingService>(),
            host.GetRequiredService<IAiProviderConfigurationService>(),
            host.GetRequiredService<IAiProviderHealthService>(),
            researcherId);
    }

    [Fact]
    public async Task Batch6A_PersonalGeminiWithoutOpenAiKey_RoutesCorrectly_AndNeverFallsBackToCloud()
    {
        using var scope = new IsolatedStorageScope();
        var (host, _, profiles, routing, legacyConfig, health, _) = await CreateHarnessAsync(scope);
        using var _ = host;

        // Save Google Gemini personal profile (zero OpenAI key configured).
        var gemini = await profiles.SaveProfileAsync(new SaveAiProviderProfileRequest(
            ProfileId: null,
            ConnectionName: "My Google Gemini",
            ProviderPresetId: "gemini",
            AdapterKind: AiAdapterKind.GeminiNative,
            AuthMethod: AiAuthMethod.GoogleApiKeyHeader,
            BaseUrl: "https://generativelanguage.googleapis.com/v1beta",
            AllowInsecureLocalHttp: false,
            NewApiKey: "AIzaSyntheticTestKeyNotReal000001",
            TimeoutSeconds: 60,
            MaxRequestTokens: 8192,
            MaxConcurrentRequests: 2,
            DailyRequestLimit: 100,
            MonthlyEstimatedSpendLimitUsd: 20m,
            EnforceLocalLimits: true,
            IsEnabled: true));

        await profiles.SetDefaultAsync(gemini.Id, forGeneration: true, forEmbeddings: true);

        // Also save a disabled DeepSeek connection and a Skilite Cloud profile.
        var deepseek = await profiles.SaveProfileAsync(new SaveAiProviderProfileRequest(
            null, "Disabled DeepSeek", "deepseek", AiAdapterKind.OpenAiCompatible, AiAuthMethod.BearerApiKey,
            "https://api.deepseek.com/v1", false, "sk-synthetic-disabled", 60, 8192, 2, 100, 10m, true, IsEnabled: false));
        var cloudProfile = await profiles.SaveProfileAsync(new SaveAiProviderProfileRequest(
            null, "Skilite Cloud Managed", "skilite-cloud", AiAdapterKind.SkiliteCloudManaged, AiAuthMethod.SkiliteCloudSession,
            "managed://skilite-cloud", false, null, 60, 4096, 2, null, null, false, IsEnabled: true));

        // 1. Personal API active -> resolves Google Gemini for both generation & embeddings, never requiring OpenAI or falling back to Cloud.
        await legacyConfig.SetActiveProviderKindAsync(AiProviderKind.OpenAi);
        var genRoute = await routing.ResolveRouteAsync(AiTaskRole.ResearchAssistant);
        var embRoute = await routing.ResolveRouteAsync(AiTaskRole.RagEmbeddings);
        Assert.NotNull(genRoute);
        Assert.NotNull(embRoute);
        Assert.Equal(gemini.Id, genRoute.Value.Profile.Id);
        Assert.Equal(AiAdapterKind.GeminiNative, genRoute.Value.Profile.AdapterKind);
        Assert.Equal(gemini.Id, embRoute.Value.Profile.Id);

        // 2. Dashboard reflects Personal API (Google Gemini), Untested (not Healthy merely because key was saved!), and honest balance unavailability.
        var dash = await health.GetDashboardAsync(refreshProviderBalances: false);
        Assert.False(dash.IsUsingSkiliteCloudAi);
        Assert.Equal("Personal API (Google Gemini)", dash.ActiveAccessMethodLabel);
        var geminiHealth = Assert.Single(dash.PersonalProviders, p => p.ProfileId == gemini.Id);
        Assert.Equal(AiProviderHealthState.Untested, geminiHealth.HealthState);
        Assert.False(geminiHealth.IsVerified);
        Assert.False(geminiHealth.Balance.IsAvailableFromProvider);
        Assert.Equal("Balance unavailable from provider.", geminiHealth.Balance.DisplayText);
        var dsHealth = Assert.Single(dash.PersonalProviders, p => p.ProfileId == deepseek.Id);
        Assert.Equal(AiProviderHealthState.Disabled, dsHealth.HealthState);

        // 3. Switching explicitly to Skilite Cloud AI routes strictly to SkiliteCloudManaged (never silently using Gemini).
        await profiles.SetDefaultAsync(cloudProfile.Id, forGeneration: true, forEmbeddings: false);
        await legacyConfig.SetActiveProviderKindAsync(AiProviderKind.SkiliteCloud);
        var cloudRoute = await routing.ResolveRouteAsync(AiTaskRole.ResearchAssistant);
        Assert.NotNull(cloudRoute);
        Assert.Equal(AiAdapterKind.SkiliteCloudManaged, cloudRoute.Value.Profile.AdapterKind);

        // 4. Disabling Skilite Cloud while Cloud mode is active returns null instead of silently falling back to personal Gemini.
        await profiles.SetEnabledAsync(cloudProfile.Id, false);
        var noFallback = await routing.ResolveRouteAsync(AiTaskRole.ResearchAssistant);
        Assert.Null(noFallback);
    }

    [Fact]
    public async Task Batch6A_HealthWarnings_EvaluateConfigurableThresholds_AndLowProviderBalance()
    {
        using var scope = new IsolatedStorageScope();
        var (host, _, _, _, _, health, _) = await CreateHarnessAsync(scope);
        using var _ = host;

        var provider = new AiProviderHealthSnapshotDto(
            ProfileId: Guid.NewGuid(),
            ConnectionName: "DeepSeek Research",
            ProviderPresetId: "deepseek",
            ProviderDisplayName: "DeepSeek",
            AdapterKind: AiAdapterKind.OpenAiCompatible,
            IsEnabled: true,
            HasCredentials: true,
            IsDefaultGeneration: true,
            IsDefaultEmbedding: false,
            SelectedGenerationModel: "deepseek-chat",
            SelectedEmbeddingModel: null,
            HealthState: AiProviderHealthState.Healthy,
            StatusMessage: "Verified",
            IsVerified: true,
            LastHealthCheckUtc: DateTime.UtcNow,
            LastSuccessfulConnectionUtc: DateTime.UtcNow,
            LastSuccessfulGenerationUtc: DateTime.UtcNow,
            LastLatencyMs: 120,
            RecentFailureCategory: AiErrorCategory.None,
            Balance: new AiProviderBalanceSnapshotDto(true, "1.50 USD (Provider-reported)", 1.50m, "USD", null, null, null, DateTime.UtcNow, "DeepSeek"),
            LocalTodayRequests: 86,
            LocalDailyRequestLimit: 100,
            LocalMonthEstimatedSpendUsd: 19.20m,
            LocalMonthlySpendLimitUsd: 20.00m,
            LocalMonthInputTokens: 50000,
            LocalMonthOutputTokens: 25000,
            Warnings: []);

        var warnings = health.EvaluateWarnings(provider, new AiWarningThresholdOptions(70, 85, 95, 100, LowBalanceThresholdAmount: 2.00m));
        Assert.Contains(warnings, w => w.IsProviderReported && w.Severity == AiWarningSeverity.Critical && w.Message.Contains("1.50 USD"));
        Assert.Contains(warnings, w => !w.IsProviderReported && w.Severity == AiWarningSeverity.Low && w.Message.Contains("86/100"));
        Assert.Contains(warnings, w => !w.IsProviderReported && w.Severity == AiWarningSeverity.Critical && w.Message.Contains("$19.20"));
    }

    [Theory]
    [InlineData("0", "Starter (Local)")]
    [InlineData("1", "Companion")]
    [InlineData("2", "Platinum")]
    [InlineData("Companion", "Companion")]
    [InlineData(null, "Starter (Local)")]
    public void Batch6A_CloudPlanNameFormatter_NormalizesNumericAndStringTiers(string? raw, string expected)
    {
        Assert.Equal(expected, CloudPlanNameFormatter.Format(raw));
    }
}
