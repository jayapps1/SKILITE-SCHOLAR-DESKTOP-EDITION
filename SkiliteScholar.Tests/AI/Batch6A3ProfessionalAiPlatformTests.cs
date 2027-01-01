using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Infrastructure;
using SkiliteScholar.Tests.Helpers;
using Xunit;

namespace SkiliteScholar.Tests.AI;

/// <summary>
/// Batch 6A.3 automated verification covering:
/// - API-19: Legacy incompatible assignment (antigravity-preview-05-2026) safely reconciled to GeneralGenerationDefault
/// - API-20: Strict access-method separation (Personal API vs Skilite Cloud AI vs Local AI) preserving saved credentials
/// - API-21 / API-22: Commercial connection status &amp; simplified capability readiness terminology
/// </summary>
public sealed class Batch6A3ProfessionalAiPlatformTests
{
    private static async Task<(ServiceProvider Host, Guid ResearcherId)> CreateRealDiHarnessAsync(IsolatedStorageScope scope)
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
        user.SetAuthenticated(researcherId, "Batch6A3 Researcher", "B3", "+233200000063", null, Guid.NewGuid());
        return (host, researcherId);
    }

    [Fact]
    public async Task Batch6A3_LegacyAntigravityAssignment_IsSafelyReconciledToGeneralDefault()
    {
        using var scope = new IsolatedStorageScope();
        var (host, researcherId) = await CreateRealDiHarnessAsync(scope);
        using var _ = host;

        var profiles = host.GetRequiredService<IAiProviderProfileService>();
        var routing = host.GetRequiredService<IAiModelRoutingService>();

        var gemini = await profiles.SaveProfileAsync(new SaveAiProviderProfileRequest(
            null, "Google Gemini", "gemini", AiAdapterKind.GeminiNative, AiAuthMethod.GoogleApiKeyHeader,
            "https://generativelanguage.googleapis.com/v1beta", false, "AIzaFakeKey1234567890",
            90, 8192, 2, 200, 25m, true, true));
        await profiles.SetDefaultAsync(gemini.Id, forGeneration: true, forEmbeddings: true);

        // Save valid GeneralGenerationDefault = gemini-2.5-pro
        await routing.SetAssignmentAsync(new SetAiModelAssignmentRequest(AiTaskRole.GeneralGenerationDefault, gemini.Id, "gemini-2.5-pro"));

        // Seed a legacy obsolete AiDraftGeneration row pointing to antigravity-preview-05-2026 directly in SQLite
        await using (var db = scope.ContextFactory.CreateDbContext())
        {
            db.AiModelAssignments.Add(new AiModelAssignment
            {
                Id = Guid.NewGuid(),
                ResearcherId = researcherId,
                WorkspaceId = null,
                TaskRole = AiTaskRole.AiDraftGeneration,
                ProviderProfileId = gemini.Id,
                ModelId = "antigravity-preview-05-2026",
                ProviderConfigurationRevision = 1,
                UpdatedUtc = DateTime.UtcNow.AddDays(-1)
            });
            await db.SaveChangesAsync();
        }

        // Effective route for Writer (AiDraftGeneration) must reconcile to gemini-2.5-pro, NEVER antigravity-preview-05-2026!
        var effective = await routing.ResolveEffectiveRouteAsync(AiTaskRole.AiDraftGeneration);
        Assert.NotNull(effective);
        Assert.Equal("gemini-2.5-pro", effective!.ModelId);
        Assert.False(effective.IsIndependentAssignment);
    }

    [Fact]
    public async Task Batch6A3_AccessMethodSwitching_IsolatesCloudFromPersonalCredentials_AndPreservesSavedConfigs()
    {
        using var scope = new IsolatedStorageScope();
        var (host, _) = await CreateRealDiHarnessAsync(scope);
        using var _ = host;

        var profiles = host.GetRequiredService<IAiProviderProfileService>();
        var routing = host.GetRequiredService<IAiModelRoutingService>();
        var cfg = host.GetRequiredService<IAiProviderConfigurationService>();

        var gemini = await profiles.SaveProfileAsync(new SaveAiProviderProfileRequest(
            null, "Google Gemini", "gemini", AiAdapterKind.GeminiNative, AiAuthMethod.GoogleApiKeyHeader,
            "https://generativelanguage.googleapis.com/v1beta", false, "AIzaFakeKey1234567890",
            90, 8192, 2, 200, 25m, true, true));
        await profiles.SetDefaultAsync(gemini.Id, forGeneration: true, forEmbeddings: true);
        await routing.SetAssignmentAsync(new SetAiModelAssignmentRequest(AiTaskRole.GeneralGenerationDefault, gemini.Id, "gemini-2.5-flash"));

        // 1. Personal API active -> resolves Google Gemini
        await cfg.SetActiveProviderKindAsync(AiProviderKind.OpenAi);
        var personalRoute = await routing.ResolveEffectiveRouteAsync(AiTaskRole.AiDraftGeneration);
        Assert.Equal(AiAdapterKind.GeminiNative, personalRoute?.Profile.AdapterKind);
        Assert.Equal("gemini-2.5-flash", personalRoute?.ModelId);

        // 2. Switch to Skilite Cloud AI -> personal Gemini credentials must NOT be used!
        await cfg.SetActiveProviderKindAsync(AiProviderKind.SkiliteCloud);
        var cloudRoute = await routing.ResolveEffectiveRouteAsync(AiTaskRole.AiDraftGeneration);
        Assert.Null(cloudRoute); // No managed cloud profile linked -> never silently uses personal Gemini!

        // 3. Switch back to Personal API -> saved Gemini configuration & model selection remain intact!
        await cfg.SetActiveProviderKindAsync(AiProviderKind.OpenAi);
        var restoredRoute = await routing.ResolveEffectiveRouteAsync(AiTaskRole.AiDraftGeneration);
        Assert.Equal(AiAdapterKind.GeminiNative, restoredRoute?.Profile.AdapterKind);
        Assert.Equal("gemini-2.5-flash", restoredRoute?.ModelId);
    }

    [Fact]
    public void Batch6A3_ProviderConnectionStatus_UsesClearCommercialTerminology()
    {
        AiProviderProfileDto Make(bool enabled, AiConnectionStatus status) => new(
            Guid.NewGuid(), Guid.NewGuid(), "Google Gemini", "gemini", "Google Gemini",
            AiAdapterKind.GeminiNative, AiAuthMethod.GoogleApiKeyHeader,
            "https://generativelanguage.googleapis.com/v1beta", false, true, "AIz***",
            90, 8192, 2, 200, 25m, true, enabled, true, false, status, null, null, 1, []);

        Assert.Equal("Connected", Make(true, AiConnectionStatus.ConnectionSuccessful).StatusBadgeText);
        Assert.Equal("Not Connected", Make(true, AiConnectionStatus.ConfiguredNotTested).StatusBadgeText);
        Assert.Equal("Connection Failed", Make(true, AiConnectionStatus.AuthenticationFailed).StatusBadgeText);
        Assert.Equal("Disabled", Make(false, AiConnectionStatus.ConnectionSuccessful).StatusBadgeText);
        Assert.Equal("General default", Make(true, AiConnectionStatus.ConnectionSuccessful).RoleSummaryText);
    }
}
