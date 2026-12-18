using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using SkiliteScholar.Cloud.Application;
using SkiliteScholar.Cloud.Application.Billing;
using SkiliteScholar.Cloud.Application.Storage;
using SkiliteScholar.Cloud.Domain;
using SkiliteScholar.Cloud.Domain.Billing;
using SkiliteScholar.Cloud.Domain.Storage;
using SkiliteScholar.Cloud.Infrastructure.Persistence;
using SkiliteScholar.Cloud.Infrastructure.Storage;

namespace SkiliteScholar.Cloud.Tests;

public sealed class CloudStorageSyncAndBackupTests
{
    private const string TestSigningKey = "skilite-cloud-storage-test-signing-key-32-chars!!";
    private const string TestIssuer = "https://test-oidc.skilite.local";
    private const string TestAudience = "skilite-scholar-cloud-api";

    private sealed class StorageApiFactory : WebApplicationFactory<Program>
    {
        private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"skilite_storage_test_{Guid.NewGuid():N}.db");

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("CloudDatabase:Provider", "Sqlite");
            builder.UseSetting("ConnectionStrings:CloudDatabase", $"Data Source={_dbPath}");
            builder.UseSetting("CloudAuth:Authority", "");
            builder.UseSetting("CloudAuth:Audience", TestAudience);
            builder.UseSetting("CloudAuth:DevelopmentIssuer", TestIssuer);
            builder.UseSetting("CloudAuth:DevelopmentSymmetricSigningKey", TestSigningKey);
            builder.UseSetting("CloudGateway:UpstreamProvider", "Fake");
            builder.UseSetting("CloudGateway:GrantDevTestManagedAiEntitlement", "false");
            builder.UseSetting("Paystack:SecretKey", "sk_test_storage_secret");
            builder.UseSetting("Paystack:UseMockGateway", "true");
            builder.UseSetting("Paystack:IsTestMode", "true");
            builder.UseSetting("CloudStorage:Provider", "Temporary");
            builder.UseSetting("CloudStorage:CompanionStorageGb", "10");
            builder.UseSetting("CloudStorage:PlatinumStorageGb", "50");
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            try { if (File.Exists(_dbPath)) File.Delete(_dbPath); } catch { }
        }
    }

    private static string MintJwt(string sub, string email, string name)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(TestSigningKey));
        var token = new JwtSecurityToken(
            issuer: TestIssuer,
            audience: TestAudience,
            claims: [new Claim("sub", sub), new Claim("email", email), new Claim("name", name)],
            notBefore: DateTime.UtcNow.AddMinutes(-1),
            expires: DateTime.UtcNow.AddMinutes(30),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static async Task<LinkDesktopDeviceResponse> LinkDeviceAsync(HttpClient client, string sub, string email, string deviceName)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/account/devices/link")
        {
            Content = JsonContent.Create(new LinkDesktopDeviceRequest(deviceName, $"fp-{sub}-{deviceName}"))
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", MintJwt(sub, email, sub));
        var resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        return (await resp.Content.ReadFromJsonAsync<LinkDesktopDeviceResponse>())!;
    }

    private static async Task UpgradeToCompanionAsync(HttpClient client, string deviceToken, string email)
    {
        using var plansReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/billing/plans");
        plansReq.Headers.Add("X-Skilite-Device-Token", deviceToken);
        var plans = (await (await client.SendAsync(plansReq)).Content.ReadFromJsonAsync<List<SubscriptionPlanDto>>())!;
        var companion = plans.First(p => p.Tier == CloudPlanTier.Companion);

        using var initReq = new HttpRequestMessage(HttpMethod.Post, "/api/v1/billing/checkout/initialize")
        {
            Content = JsonContent.Create(new InitializeCheckoutRequest(PaymentPurpose.SubscriptionUpgrade, email, companion.PlanDefinitionId))
        };
        initReq.Headers.Add("X-Skilite-Device-Token", deviceToken);
        var init = (await (await client.SendAsync(initReq)).Content.ReadFromJsonAsync<InitializeCheckoutResponse>())!;

        using var verReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/billing/payments/{init.Reference}/verify");
        verReq.Headers.Add("X-Skilite-Device-Token", deviceToken);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(verReq)).StatusCode);
    }

    [Fact]
    public async Task StarterDeniedCloudSync_CompanionFullWorkflow_SecurityConflictsBackupsAndCrossAccountIsolation()
    {
        using var factory = new StorageApiFactory();
        using var client = factory.CreateClient();

        var devA1 = await LinkDeviceAsync(client, "sync-A", "a@uni.edu", "Laptop A1");
        var devA2 = await LinkDeviceAsync(client, "sync-A", "a@uni.edu", "Desktop A2");
        var devB = await LinkDeviceAsync(client, "sync-B", "b@uni.edu", "Laptop B");

        // 1. Starter account is denied cloud sync (403)
        var localWsId = Guid.NewGuid();
        using var starterSync = new HttpRequestMessage(HttpMethod.Post, "/api/v1/storage/workspaces/sync-metadata")
        {
            Content = JsonContent.Create(new SyncWorkspaceMetadataRequest(null, localWsId, "Starter WS", "Desc", "Hybrid", 0, "{\"v\":1}"))
        };
        starterSync.Headers.Add("X-Skilite-Device-Token", devA1.DeviceSessionToken);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(starterSync)).StatusCode);

        // 2. Upgrade Account A to Companion -> 10 GB SI quota (10,000,000,000 bytes)
        await UpgradeToCompanionAsync(client, devA1.DeviceSessionToken, "a@uni.edu");

        using var quotaReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/storage/quota");
        quotaReq.Headers.Add("X-Skilite-Device-Token", devA1.DeviceSessionToken);
        var quota = (await (await client.SendAsync(quotaReq)).Content.ReadFromJsonAsync<CloudStorageQuotaDto>())!;
        Assert.True(quota.CloudStorageEnabled);
        Assert.Equal(10_000_000_000L, quota.AllocatedBytes);

        // 3. Push workspace metadata from Device A1 (Rev 1)
        using var push1 = new HttpRequestMessage(HttpMethod.Post, "/api/v1/storage/workspaces/sync-metadata")
        {
            Content = JsonContent.Create(new SyncWorkspaceMetadataRequest(null, localWsId, "Distributed Systems Thesis", "CS Project", "Hybrid", 0, "{\"aim\":\"Build resilient sync\"}"))
        };
        push1.Headers.Add("X-Skilite-Device-Token", devA1.DeviceSessionToken);
        var push1Resp = await (await client.SendAsync(push1)).Content.ReadFromJsonAsync<SyncWorkspaceMetadataResponse>();
        Assert.True(push1Resp!.Succeeded);
        var cloudWsId = push1Resp.Workspace!.CloudWorkspaceId;
        Assert.Equal(1, push1Resp.Workspace.Revision);

        // 4. Upload academic file with SHA-256 verification
        var fileBytes = Encoding.UTF8.GetBytes("Peer-reviewed software engineering methodology evidence.");
        var fileSha = Convert.ToHexString(SHA256.HashData(fileBytes)).ToLowerInvariant();
        var itemId = Guid.NewGuid();

        using var upReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/storage/workspaces/{cloudWsId:D}/files/upload")
        {
            Content = new ByteArrayContent(fileBytes)
        };
        upReq.Headers.Add("X-Skilite-Device-Token", devA1.DeviceSessionToken);
        upReq.Headers.Add("X-Skilite-Item-Id", itemId.ToString("D"));
        upReq.Headers.Add("X-Skilite-File-Name", "papers/methodology.txt");
        upReq.Headers.Add("X-Skilite-Mime-Type", "text/plain");
        upReq.Headers.Add("X-Skilite-Sha256", fileSha);
        upReq.Headers.Add("X-Skilite-Base-Revision", "0");
        var upResp = await (await client.SendAsync(upReq)).Content.ReadFromJsonAsync<UploadWorkspaceFileResponse>();
        Assert.True(upResp!.Succeeded);
        Assert.Equal(fileSha, upResp.File!.ContentSha256);

        // 5. Reject path traversal & disallowed executable extensions
        using var badPathReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/storage/workspaces/{cloudWsId:D}/files/upload")
        {
            Content = new ByteArrayContent(fileBytes)
        };
        badPathReq.Headers.Add("X-Skilite-Device-Token", devA1.DeviceSessionToken);
        badPathReq.Headers.Add("X-Skilite-File-Name", "../../windows/system32/evil.txt");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(badPathReq)).StatusCode);

        using var badExtReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/storage/workspaces/{cloudWsId:D}/files/upload")
        {
            Content = new ByteArrayContent(fileBytes)
        };
        badExtReq.Headers.Add("X-Skilite-Device-Token", devA1.DeviceSessionToken);
        badExtReq.Headers.Add("X-Skilite-File-Name", "malware.exe");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(badExtReq)).StatusCode);

        // 6. Download from Device A2 & verify SHA-256 header
        using var dlReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/storage/workspaces/{cloudWsId:D}/files/{itemId:D}/download");
        dlReq.Headers.Add("X-Skilite-Device-Token", devA2.DeviceSessionToken);
        var dlResp = await client.SendAsync(dlReq);
        Assert.Equal(HttpStatusCode.OK, dlResp.StatusCode);
        Assert.Equal(fileSha, dlResp.Headers.GetValues("X-Content-Sha256").Single());
        Assert.Equal(fileBytes, await dlResp.Content.ReadAsByteArrayAsync());

        // 7. Multi-device conflict detection (Device A2 pushes stale BaseRevision=0 against Cloud Rev 1)
        using var pushUpdate = new HttpRequestMessage(HttpMethod.Post, "/api/v1/storage/workspaces/sync-metadata")
        {
            Content = JsonContent.Create(new SyncWorkspaceMetadataRequest(cloudWsId, localWsId, "Distributed Systems Thesis", "Updated on A1", "Hybrid", 1, "{\"aim\":\"Updated on A1\"}"))
        };
        pushUpdate.Headers.Add("X-Skilite-Device-Token", devA1.DeviceSessionToken);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(pushUpdate)).StatusCode);

        using var conflictPush = new HttpRequestMessage(HttpMethod.Post, "/api/v1/storage/workspaces/sync-metadata")
        {
            Content = JsonContent.Create(new SyncWorkspaceMetadataRequest(cloudWsId, localWsId, "Distributed Systems Thesis", "Conflicting edit on A2", "Hybrid", 1, "{\"aim\":\"Edited offline on A2\"}"))
        };
        conflictPush.Headers.Add("X-Skilite-Device-Token", devA2.DeviceSessionToken);
        var conflictResp = await client.SendAsync(conflictPush);
        Assert.Equal(HttpStatusCode.Conflict, conflictResp.StatusCode);
        var conflictBody = (await conflictResp.Content.ReadFromJsonAsync<SyncWorkspaceMetadataResponse>())!;
        Assert.True(conflictBody.ConflictDetected);
        Assert.NotNull(conflictBody.Conflict);

        // Resolve conflict explicitly
        using var resolveReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/storage/conflicts/{conflictBody.Conflict!.ConflictId:D}/resolve")
        {
            Content = JsonContent.Create(new ResolveConflictRequest(SyncConflictResolution.KeepCloud))
        };
        resolveReq.Headers.Add("X-Skilite-Device-Token", devA2.DeviceSessionToken);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(resolveReq)).StatusCode);

        // 8. Immutable Backup creation, integrity preview & restore as new workspace
        using var bkpReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/storage/workspaces/{cloudWsId:D}/backups");
        bkpReq.Headers.Add("X-Skilite-Device-Token", devA1.DeviceSessionToken);
        var backup = (await (await client.SendAsync(bkpReq)).Content.ReadFromJsonAsync<CloudBackupDto>())!;
        Assert.Equal(CloudBackupStatus.Completed, backup.Status);
        Assert.Equal(1, backup.FileCount);

        using var prevReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/storage/backups/{backup.BackupId:D}/preview");
        prevReq.Headers.Add("X-Skilite-Device-Token", devA1.DeviceSessionToken);
        var preview = (await (await client.SendAsync(prevReq)).Content.ReadFromJsonAsync<CloudBackupPreviewDto>())!;
        Assert.True(preview.IntegrityVerified);
        Assert.Contains("papers/methodology.txt", preview.IncludedFiles);

        using var restoreReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/storage/backups/{backup.BackupId:D}/restore")
        {
            Content = JsonContent.Create(new { restoreIntoExisting = false, confirmedSafetyBackup = false, newTitleOverride = "Restored Thesis Copy" })
        };
        restoreReq.Headers.Add("X-Skilite-Device-Token", devA1.DeviceSessionToken);
        var restored = (await (await client.SendAsync(restoreReq)).Content.ReadFromJsonAsync<CloudWorkspaceSummaryDto>())!;
        Assert.Equal("Restored Thesis Copy", restored.Title);

        // 9. Cross-account isolation: Account B cannot download Account A's file or preview Account A's backup
        using var crossDl = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/storage/workspaces/{cloudWsId:D}/files/{itemId:D}/download");
        crossDl.Headers.Add("X-Skilite-Device-Token", devB.DeviceSessionToken);
        var crossDlResp = await client.SendAsync(crossDl);
        Assert.True(crossDlResp.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);

        using var crossBkp = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/storage/backups/{backup.BackupId:D}/preview");
        crossBkp.Headers.Add("X-Skilite-Device-Token", devB.DeviceSessionToken);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(crossBkp)).StatusCode);

        // 10. Revoking Device A2 immediately blocks cloud storage access
        using var revReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/account/devices/{devA2.ConnectionId:D}/revoke");
        revReq.Headers.Add("X-Skilite-Device-Token", devA1.DeviceSessionToken);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(revReq)).StatusCode);

        using var revokedAccess = new HttpRequestMessage(HttpMethod.Get, "/api/v1/storage/workspaces");
        revokedAccess.Headers.Add("X-Skilite-Device-Token", devA2.DeviceSessionToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(revokedAccess)).StatusCode);
    }

    [Fact]
    public async Task MultiInstanceDbConcurrency_QuotaReservationsNeverExceedLimitAndGracePeriodPreservesDownloads()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"skilite_quota_conc_{Guid.NewGuid():N}.db");
        try
        {
            var opts = new DbContextOptionsBuilder<CloudDbContext>().UseSqlite($"Data Source={dbPath}").Options;
            Guid acctId;
            await using (var setup = new CloudDbContext(opts))
            {
                await setup.Database.EnsureCreatedAsync();
                var plan = new SubscriptionPlanDefinition
                {
                    Id = Guid.NewGuid(), PlanCode = "tiny-test", Version = 1, Tier = CloudPlanTier.Companion,
                    Name = "Companion", Currency = "GHS", MonthlyBasePricePesewas = 4500, FutureCloudStorageGb = 1,
                    IsActive = true, EffectiveFromUtc = DateTime.UtcNow.AddDays(-1), CreatedUtc = DateTime.UtcNow
                };
                var acct = new CloudAccount { Id = Guid.NewGuid(), IdentityIssuer = TestIssuer, ExternalSubjectId = "conc-1", PlanTier = CloudPlanTier.Companion, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow };
                acctId = acct.Id;
                setup.SubscriptionPlanDefinitions.Add(plan);
                setup.CloudAccounts.Add(acct);
                setup.AccountSubscriptions.Add(new AccountSubscription
                {
                    Id = Guid.NewGuid(), CloudAccountId = acct.Id, PlanDefinitionId = plan.Id,
                    PlanTier = CloudPlanTier.Companion, Status = SubscriptionStatus.Active,
                    CurrentPeriodStartUtc = DateTime.UtcNow.AddDays(-1), CurrentPeriodEndUtc = DateTime.UtcNow.AddDays(29),
                    CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow
                });
                // Pre-fill 950 MB of 1 GB (1,000,000,000 bytes) -> only 50 MB available!
                setup.CloudStorageAccountStates.Add(new CloudStorageAccountState
                {
                    Id = Guid.NewGuid(), CloudAccountId = acct.Id, AllocatedBytes = 1_000_000_000L,
                    ActiveFilesBytes = 950_000_000L, ConcurrencyStamp = Guid.NewGuid(), UpdatedUtc = DateTime.UtcNow
                });
                await setup.SaveChangesAsync();
            }

            // 5 independent DbContext instances concurrently trying to reserve 20 MB each from 50 MB remaining -> at most 2 can succeed (40 MB <= 50 MB)!
            var storageOpts = Options.Create(new CloudStorageOptions { MaxSingleFileBytes = 50_000_000L });
            var tasks = Enumerable.Range(0, 5).Select(async i =>
            {
                await using var localDb = new CloudDbContext(opts);
                var svc = new CloudStorageQuotaService(localDb, storageOpts, TimeProvider.System);
                return await svc.ReserveBytesAsync(acctId, $"conc-res-{i}", 20_000_000L);
            });
            var results = await Task.WhenAll(tasks);
            Assert.True(results.Count(r => r.Allowed) <= 2);
            Assert.True(results.Count(r => r.Allowed) >= 1);

            // Simulate subscription expiration with active grace period -> uploads blocked, downloads still allowed!
            await using (var expDb = new CloudDbContext(opts))
            {
                var sub = await expDb.AccountSubscriptions.FirstAsync(s => s.CloudAccountId == acctId);
                sub.Status = SubscriptionStatus.Expired;
                sub.FutureStorageGraceEndsUtc = DateTime.UtcNow.AddDays(15);
                await expDb.SaveChangesAsync();

                var svc = new CloudStorageQuotaService(expDb, storageOpts, TimeProvider.System);
                var uploadBlocked = await svc.ReserveBytesAsync(acctId, "after-exp", 1024);
                Assert.False(uploadBlocked.Allowed);
                Assert.Equal("STORAGE_NOT_ENTITLED", uploadBlocked.ErrorCode);
                Assert.True(await svc.CanDownloadDuringActiveOrGraceAsync(acctId));
            }
        }
        finally
        {
            try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
        }
    }
}
