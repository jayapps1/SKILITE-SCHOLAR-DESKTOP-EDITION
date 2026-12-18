using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Cloud;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Sync;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Auth;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Cloud;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Settings;
using SkiliteScholar.Infrastructure.Storage;
using SkiliteScholar.Infrastructure.Workspaces;
using SkiliteScholar.Tests.Helpers;

namespace SkiliteScholar.Tests.Cloud;

public sealed class DesktopSyncIntegrationTests
{
    private sealed class InMemoryCredentialStore : ISecureCredentialStore
    {
        private readonly ConcurrentDictionary<(Guid, string), byte[]> _secrets = new();
        private string? _token;
        public Task SaveSecretAsync(Guid ownerId, string key, byte[] secretBytes, CancellationToken ct = default) { _secrets[(ownerId, key)] = (byte[])secretBytes.Clone(); return Task.CompletedTask; }
        public Task<byte[]?> TryReadSecretAsync(Guid ownerId, string key, CancellationToken ct = default) => Task.FromResult(_secrets.TryGetValue((ownerId, key), out var b) ? (byte[])b.Clone() : null);
        public Task<bool> ExistsAsync(Guid ownerId, string key, CancellationToken ct = default) => Task.FromResult(_secrets.ContainsKey((ownerId, key)));
        public Task DeleteSecretAsync(Guid ownerId, string key, CancellationToken ct = default) { _secrets.TryRemove((ownerId, key), out _); return Task.CompletedTask; }
        public Task DeleteAllForOwnerAsync(Guid ownerId, CancellationToken ct = default) { foreach (var k in _secrets.Keys.Where(x => x.Item1 == ownerId).ToList()) _secrets.TryRemove(k, out _); return Task.CompletedTask; }
        public Task SaveRememberedSessionTokenAsync(string token, CancellationToken ct = default) { _token = token; return Task.CompletedTask; }
        public Task<string?> TryReadRememberedSessionTokenAsync(CancellationToken ct = default) => Task.FromResult(_token);
        public Task ClearRememberedSessionTokenAsync(CancellationToken ct = default) { _token = null; return Task.CompletedTask; }
    }

    private sealed class SharedFakeCloudHttpHandler : HttpMessageHandler
    {
        private readonly Dictionary<Guid, (string Title, string? Desc, string Mode, int Rev, string Json)> _cloudWorkspaces = new();
        public bool SimulateOffline { get; set; }
        public string? LastUploadedMetadataJson { get; private set; }
        public int PushCount { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (SimulateOffline) throw new HttpRequestException("Simulated cloud outage");

            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post && path.EndsWith("/api/v1/storage/workspaces/sync-metadata", StringComparison.Ordinal))
            {
                PushCount++;
                var body = await request.Content!.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(body);
                var title = doc.RootElement.GetProperty("title").GetString()!;
                var desc = doc.RootElement.TryGetProperty("shortDescription", out var d) ? d.GetString() : null;
                var mode = doc.RootElement.GetProperty("researchMode").GetString()!;
                var metaJson = doc.RootElement.GetProperty("metadataJson").GetString()!;
                var originId = doc.RootElement.GetProperty("originLocalWorkspaceId").GetGuid();
                LastUploadedMetadataJson = metaJson;

                var cloudId = doc.RootElement.TryGetProperty("cloudWorkspaceId", out var cid) && cid.ValueKind == JsonValueKind.String
                    ? cid.GetGuid()
                    : Guid.NewGuid();
                var rev = _cloudWorkspaces.TryGetValue(cloudId, out var prev) ? prev.Rev + 1 : 1;
                _cloudWorkspaces[cloudId] = (title, desc, mode, rev, metaJson);

                var respObj = new
                {
                    succeeded = true,
                    conflictDetected = false,
                    workspace = new
                    {
                        cloudWorkspaceId = cloudId,
                        originLocalWorkspaceId = originId,
                        title,
                        shortDescription = desc,
                        researchMode = mode,
                        revision = rev,
                        fileCount = 0,
                        totalFileBytes = 0L,
                        unresolvedConflicts = 0,
                        updatedUtc = DateTime.UtcNow
                    }
                };
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(respObj), Encoding.UTF8, "application/json") };
            }

            if (request.Method == HttpMethod.Get && path.EndsWith("/api/v1/storage/workspaces", StringComparison.Ordinal))
            {
                var list = _cloudWorkspaces.Select(kv => new
                {
                    cloudWorkspaceId = kv.Key,
                    originLocalWorkspaceId = kv.Key,
                    title = kv.Value.Title,
                    shortDescription = kv.Value.Desc,
                    researchMode = kv.Value.Mode,
                    revision = kv.Value.Rev,
                    fileCount = 0,
                    totalFileBytes = 0L,
                    unresolvedConflicts = 0,
                    updatedUtc = DateTime.UtcNow
                }).ToList();
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(list), Encoding.UTF8, "application/json") };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private sealed class StubCloudConnection(string token) : ICloudConnectionService
    {
        public Task<CloudConnectionStatusDto> GetStatusAsync(bool refreshFromServer = false, CancellationToken ct = default) =>
            Task.FromResult(new CloudConnectionStatusDto(CloudConnectionState.Connected, true, Guid.NewGuid(), Guid.NewGuid(), "u@uni.edu", "User", "Companion", true, DateTime.UtcNow.AddDays(30), "http://localhost:5280", "OK", DateTime.UtcNow));
        public Task<CloudLinkOutcome> ConnectWithBrowserAsync(string code, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<CloudLinkOutcome> LinkWithVerifiedOidcTokenAsync(string code, string token1, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<CloudConnectionStatusDto> DisconnectAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<CloudConnectionTestOutcome> TestConnectionAsync(CancellationToken ct = default) => throw new NotImplementedException();
        public Task<string?> TryGetProtectedSessionTokenAsync(Guid researcherId, CancellationToken ct = default) => Task.FromResult<string?>(token);
        public Task ClearLocalConnectionForResearcherAsync(Guid researcherId, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static async Task<(IsolatedStorageScope Scope, WorkspaceService Workspaces, DesktopWorkspaceSyncService Sync, Guid ResearcherId)>
        BuildProfileAsync(string phone, SharedFakeCloudHttpHandler sharedCloud)
    {
        var scope = new IsolatedStorageScope();
        var clock = TimeProvider.System;
        new ApplicationDirectoryInitializer(scope.Paths, NullLogger<ApplicationDirectoryInitializer>.Instance).EnsureDirectories();
        await new DatabaseInitializer(scope.Paths, scope.ContextFactory, clock, NullLogger<DatabaseInitializer>.Instance).InitializeAsync();

        var settings = new SettingsService(scope.ContextFactory, clock, NullLogger<SettingsService>.Instance);
        await settings.LoadAsync();
        var mem = new MemoryCacheService(settings, NullLogger<MemoryCacheService>.Instance);
        var disk = new DiskCacheService(scope.Paths, settings, clock, NullLogger<DiskCacheService>.Instance);
        var creds = new InMemoryCredentialStore();
        var totp = new TotpService();
        var enr = new TotpEnrollmentService(totp, clock);
        var user = new CurrentUserContext();
        var wsCtx = new WorkspaceContext();
        var sessions = new SessionService(scope.ContextFactory, creds, scope.Paths, user, clock);
        var audit = new AuthenticationAuditService(scope.ContextFactory, user, clock, NullLogger<AuthenticationAuditService>.Instance);
        var prefs = new ResearcherPreferencesService(scope.ContextFactory, user, clock);
        var auth = new AuthenticationService(scope.ContextFactory, new PhoneNumberNormalizer(), totp, enr, new RecoveryCodeService(), creds, sessions, audit, user, wsCtx, prefs, mem, disk, scope.Paths, clock);

        var check = await auth.CheckPhoneForRegistrationAsync("GH", phone);
        var pend = enr.StartRegistrationEnrollment(check.NormalizedPhoneNumber!, check.CountryIsoCode, check.CountryDialCode);
        var secret = totp.FromBase32(pend.ManualSetupKey);
        enr.VerifyEnrollmentCode(pend.EnrollmentId, totp.ComputeCode(secret, clock.GetUtcNow().UtcDateTime));
        var reg = await auth.CompleteRegistrationAsync(pend.EnrollmentId, false);
        Assert.True(reg.Succeeded);

        var workspaces = new WorkspaceService(scope.ContextFactory, user, wsCtx, new WorkspaceStorageService(scope.Paths, NullLogger<WorkspaceStorageService>.Instance), auth, mem, disk, clock, NullLogger<WorkspaceService>.Instance);
        var sync = new DesktopWorkspaceSyncService(
            scope.ContextFactory, user, workspaces, new StubCloudConnection("skc_shared_account_token"),
            new CloudGatewayClientOptions { BaseUrl = "http://localhost:5280" }, clock,
            NullLogger<DesktopWorkspaceSyncService>.Instance, new HttpClient(sharedCloud) { BaseAddress = new Uri("http://localhost:5280/") });

        return (scope, workspaces, sync, reg.ResearcherId!.Value);
    }

    [Fact]
    public async Task TwoIndependentDesktopProfiles_SyncPrivacyFilteredWorkspace_SkipDuplicateUploads_AndHandleOfflineGracefully()
    {
        var sharedCloud = new SharedFakeCloudHttpHandler();
        var (scopeA, wsServiceA, syncA, _) = await BuildProfileAsync("0549600001", sharedCloud);
        var (scopeB, wsServiceB, syncB, _) = await BuildProfileAsync("0549600002", sharedCloud);
        using var d1 = scopeA;
        using var d2 = scopeB;

        // Profile A creates a workspace with BOTH eligible evidence and a LOCAL-ONLY secret evidence item
        var wsA = await wsServiceA.CreateAsync(new CreateWorkspaceRequest("Cloud Synced Thesis", "Two-device verification", ResearchMode.Hybrid));
        await using (var db = await scopeA.ContextFactory.CreateDbContextAsync())
        {
            db.ProjectEvidenceItems.AddRange(
                new ProjectEvidence { Id = Guid.NewGuid(), WorkspaceId = wsA.Id, Title = "Public Architecture Diagram", OriginalFileName = "arch.png", StoredFileName = "arch.png", FileExtension = ".png", IncludeInAiContext = true, ContainsLikelySecrets = false, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow },
                new ProjectEvidence { Id = Guid.NewGuid(), WorkspaceId = wsA.Id, Title = "LOCAL_ONLY_SECRET_CONFIG", OriginalFileName = "secrets.env", StoredFileName = "secrets.env", FileExtension = ".env", IncludeInAiContext = false, ContainsLikelySecrets = true, CreatedUtc = DateTime.UtcNow, UpdatedUtc = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        // Explicitly enable sync & push from Profile A
        await syncA.EnableWorkspaceSyncAsync(wsA.Id);
        var push = await syncA.SyncWorkspaceNowAsync(wsA.Id);
        Assert.True(push.Succeeded);
        Assert.Equal(LocalWorkspaceSyncStatus.Synchronized, push.ResultingStatus);
        Assert.Contains("Public Architecture Diagram", sharedCloud.LastUploadedMetadataJson);
        Assert.DoesNotContain("LOCAL_ONLY_SECRET_CONFIG", sharedCloud.LastUploadedMetadataJson);

        // Incremental sync skips redundant re-upload when unchanged!
        var pushAgain = await syncA.SyncWorkspaceNowAsync(wsA.Id);
        Assert.True(pushAgain.Succeeded);
        Assert.Equal(0, pushAgain.UploadedItems);
        Assert.Equal(1, sharedCloud.PushCount);

        // Profile B downloads the cloud workspace locally!
        var localIdOnB = await syncB.DownloadCloudWorkspaceAsLocalAsync(push.CloudWorkspaceId!.Value);
        Assert.NotNull(localIdOnB);
        var downloadedWsOnB = await wsServiceB.GetByIdAsync(localIdOnB!.Value);
        Assert.NotNull(downloadedWsOnB);
        Assert.Equal("Cloud Synced Thesis", downloadedWsOnB!.Title);

        // Offline resilience: when cloud goes unreachable, local workspace remains accessible and status becomes Offline
        sharedCloud.SimulateOffline = true;
        await wsServiceA.UpdateAsync(wsA.Id, new UpdateWorkspaceRequest("Cloud Synced Thesis (Offline Edit)", "Edited offline", ResearchMode.Hybrid));
        var offlineOutcome = await syncA.SyncWorkspaceNowAsync(wsA.Id);
        Assert.False(offlineOutcome.Succeeded);
        Assert.Equal(LocalWorkspaceSyncStatus.Offline, offlineOutcome.ResultingStatus);
        Assert.NotNull(await wsServiceA.GetByIdAsync(wsA.Id)); // Local access never blocked!
    }
}
