using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Cloud;
using SkiliteScholar.Domain.Auth;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Workspaces;
using Xunit;

namespace SkiliteScholar.Tests.Auth;

public sealed class GuestAccessAndFeaturePolicyTests
{
    private sealed class InMemorySecretStore : ISecureCredentialStore
    {
        private readonly Dictionary<(Guid, string), byte[]> _store = [];
        public Task SaveSecretAsync(Guid ownerId, string key, byte[] secretBytes, CancellationToken ct = default)
        { _store[(ownerId, key)] = (byte[])secretBytes.Clone(); return Task.CompletedTask; }
        public Task<byte[]?> TryReadSecretAsync(Guid ownerId, string key, CancellationToken ct = default) =>
            Task.FromResult(_store.TryGetValue((ownerId, key), out var b) ? (byte[])b.Clone() : null);
        public Task<bool> ExistsAsync(Guid ownerId, string key, CancellationToken ct = default) =>
            Task.FromResult(_store.ContainsKey((ownerId, key)));
        public Task DeleteSecretAsync(Guid ownerId, string key, CancellationToken ct = default)
        { _store.Remove((ownerId, key)); return Task.CompletedTask; }
        public Task DeleteAllForOwnerAsync(Guid ownerId, CancellationToken ct = default) => Task.CompletedTask;
        public Task SaveRememberedSessionTokenAsync(string token, CancellationToken ct = default) => Task.CompletedTask;
        public Task<string?> TryReadRememberedSessionTokenAsync(CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task ClearRememberedSessionTokenAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class TestDbFactory(DbContextOptions<ScholarDbContext> options) : IDbContextFactory<ScholarDbContext>
    {
        public ScholarDbContext CreateDbContext() => new(options);
    }

    [Fact]
    public async Task GuestMode_AllowsManualResearch_BlocksAllAiAndCredentials_WithRequiredMessage()
    {
        var userCtx = new CurrentUserContext();
        userCtx.EnterGuestMode();

        Assert.True(userCtx.IsAuthenticated);
        Assert.True(userCtx.IsGuest);
        Assert.False(userCtx.IsRegisteredResearcher);

        var policy = new FeatureAccessPolicy(userCtx);

        // Manual offline research features are allowed
        Assert.True(policy.Evaluate(AppFeature.ManualWorkspaces).IsAllowed);
        Assert.True(policy.Evaluate(AppFeature.ManualTemplates).IsAllowed);
        Assert.True(policy.Evaluate(AppFeature.SourceImportAndKeywordSearch).IsAllowed);

        // ALL AI operations & paid upgrades are blocked with the exact required message
        var restricted = new[]
        {
            AppFeature.PersonalAiProviders,
            AppFeature.LocalAiProviders,
            AppFeature.AiResearchAssistant,
            AppFeature.SemanticRagEmbeddings,
            AppFeature.ManagedCloudAi,
            AppFeature.PaidUpgradeCheckout,
            AppFeature.CreditTopUpPurchase
        };

        foreach (var feature in restricted)
        {
            var decision = policy.Evaluate(feature);
            Assert.False(decision.IsAllowed);
            Assert.True(decision.RequiresRegistration);
            Assert.Equal("Create your free Starter account to unlock AI-assisted research.", decision.DenialReason);
        }

        // Service-level enforcement: AiCredentialService rejects Guest credential storage
        var credService = new AiCredentialService(userCtx, new InMemorySecretStore());
        var ex = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            credService.SaveProviderApiKeyAsync(GuestIdentity.GuestOwnerId, "openai", "sk-test-blocked"));
        Assert.Equal("Create your free Starter account to unlock AI-assisted research.", ex.Message);
    }

    [Fact]
    public void FeatureAccessPolicy_EnforcesStarter_Companion_Platinum_Locked_And_ExpiredStates()
    {
        var userCtx = new CurrentUserContext();
        var policy = new FeatureAccessPolicy(userCtx);

        // Unauthenticated
        Assert.False(policy.Evaluate(AppFeature.ManualWorkspaces).IsAllowed);

        // Registered Starter: unlocks Personal & Local AI + AI Assistant + RAG + Upgrade, denies Managed Cloud AI
        userCtx.SetAuthenticated(Guid.NewGuid(), "+233541234567", "Ama", "AM", null, Guid.NewGuid());
        Assert.True(policy.Evaluate(AppFeature.PersonalAiProviders).IsAllowed);
        Assert.True(policy.Evaluate(AppFeature.LocalAiProviders).IsAllowed);
        Assert.True(policy.Evaluate(AppFeature.AiResearchAssistant).IsAllowed);
        Assert.True(policy.Evaluate(AppFeature.SemanticRagEmbeddings).IsAllowed);
        Assert.False(policy.Evaluate(AppFeature.ManagedCloudAi).IsAllowed);
        Assert.False(policy.Evaluate(AppFeature.CreditTopUpPurchase).IsAllowed);

        // Companion & Platinum: unlock Managed Cloud AI & Credit Top-Ups
        Assert.True(policy.Evaluate(AppFeature.ManagedCloudAi, "Companion", "Active").IsAllowed);
        Assert.True(policy.Evaluate(AppFeature.CreditTopUpPurchase, "Platinum", "Active").IsAllowed);

        // Expired subscription: suspends Managed Cloud AI while preserving Personal/Local AI & local work
        Assert.False(policy.Evaluate(AppFeature.ManagedCloudAi, "Companion", "Expired").IsAllowed);
        Assert.True(policy.Evaluate(AppFeature.PersonalAiProviders, "Companion", "Expired").IsAllowed);
        Assert.True(policy.Evaluate(AppFeature.ManualWorkspaces, "Companion", "Expired").IsAllowed);

        // Locked session: blocks everything until unlocked
        userCtx.SetLocked(true);
        Assert.False(policy.Evaluate(AppFeature.ManualWorkspaces).IsAllowed);
        Assert.False(policy.Evaluate(AppFeature.PersonalAiProviders).IsAllowed);
    }

    [Fact]
    public async Task GuestWorkspaceTransfer_ReassignsGuestWorkspacesTransactionally_WithoutExposingOtherResearchers()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"skilite_guest_tx_{Guid.NewGuid():N}.db");
        try
        {
            var opts = new DbContextOptionsBuilder<ScholarDbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;
            var factory = new TestDbFactory(opts);

            await using (var initDb = factory.CreateDbContext())
            {
                await initDb.Database.EnsureCreatedAsync();
            }

            var transferSvc = new GuestWorkspaceTransferService(
                factory, TimeProvider.System, NullLogger<GuestWorkspaceTransferService>.Instance);

            await transferSvc.EnsureGuestOwnerAccountAsync();

            var existingOtherId = Guid.NewGuid();
            var newStarterId = Guid.NewGuid();
            var now = DateTime.UtcNow;

            await using (var seedDb = factory.CreateDbContext())
            {
                seedDb.ResearcherAccounts.AddRange(
                    new ResearcherAccount { Id = existingOtherId, NormalizedPhoneNumber = "+233540000011", CreatedUtc = now, UpdatedUtc = now },
                    new ResearcherAccount { Id = newStarterId, NormalizedPhoneNumber = "+233540000022", CreatedUtc = now, UpdatedUtc = now });

                seedDb.Workspaces.AddRange(
                    new Workspace { Id = Guid.NewGuid(), OwnerResearcherId = GuestIdentity.GuestOwnerId, Title = "Guest Thesis Draft", CreatedUtc = now, UpdatedUtc = now },
                    new Workspace { Id = Guid.NewGuid(), OwnerResearcherId = existingOtherId, Title = "Private Registered Researcher Thesis", CreatedUtc = now, UpdatedUtc = now });
                await seedDb.SaveChangesAsync();
            }

            Assert.Equal(1, await transferSvc.GetGuestWorkspaceCountAsync());

            var result = await transferSvc.TransferGuestWorkspacesToResearcherAsync(newStarterId);
            Assert.True(result.Succeeded);
            Assert.Equal(1, result.TransferredCount);
            Assert.Equal(0, await transferSvc.GetGuestWorkspaceCountAsync());

            await using var verifyDb = factory.CreateDbContext();
            var transferred = await verifyDb.Workspaces.Where(w => w.OwnerResearcherId == newStarterId).ToListAsync();
            var otherOwned = await verifyDb.Workspaces.Where(w => w.OwnerResearcherId == existingOtherId).ToListAsync();
            Assert.Single(transferred);
            Assert.Equal("Guest Thesis Draft", transferred[0].Title);
            Assert.Single(otherOwned);
            Assert.Equal("Private Registered Researcher Thesis", otherOwned[0].Title);
        }
        finally
        {
            try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
        }
    }

    [Fact]
    public void AnnualPricingHelpers_ComputeAccurateSavingsAndDiscloseAnnualBilling()
    {
        var companion = new DesktopSubscriptionPlanDto(
            Guid.NewGuid(), "companion", 1, "Companion", "Companion", "Managed AI", "GHS",
            MonthlyBasePricePesewas: 4500, AnnualBasePricePesewas: 45000,
            MonthlyCreditAllowance: 500, ["gpt-4o-mini"], 200, 10, false, true);

        Assert.Equal(9000, companion.AnnualSavingsPesewas);
        Assert.Equal("GHS 450.00/year", companion.AnnualPriceDisplay);
        Assert.Contains("Save GHS 90", companion.AnnualSavingsDisplay);
        Assert.Contains("billed once yearly", companion.AnnualEquivalentNote);

        var platinum = new DesktopSubscriptionPlanDto(
            Guid.NewGuid(), "platinum", 1, "Platinum", "Platinum", "Advanced Managed AI", "GHS",
            MonthlyBasePricePesewas: 12000, AnnualBasePricePesewas: 120000,
            MonthlyCreditAllowance: 1500, ["gpt-4o-mini", "gpt-4.1-mini"], 600, 50, true, true);

        Assert.Equal(24000, platinum.AnnualSavingsPesewas);
        Assert.Equal("GHS 1,200.00/year", platinum.AnnualPriceDisplay);
        Assert.Contains("Save GHS 240", platinum.AnnualSavingsDisplay);
    }
}
