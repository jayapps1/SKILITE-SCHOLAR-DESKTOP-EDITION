using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Cloud;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Sync;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Cloud;

/// <summary>
/// Desktop incremental workspace synchronization and backup client.
/// Strictly excludes scholar.db, DPAPI credentials, TOTP secrets, recovery codes, personal API keys,
/// logs, temp files, caches, embedding indexes, and items marked local-only.
/// Never blocks local workspace access when offline or when cloud sync fails.
/// </summary>
public sealed class DesktopWorkspaceSyncService : IDesktopWorkspaceSyncService, IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private readonly IDbContextFactory<ScholarDbContext> _dbFactory;
    private readonly ICurrentUserContext _currentUser;
    private readonly IWorkspaceService _workspaceService;
    private readonly ICloudConnectionService _cloudConnection;
    private readonly string _baseUrl;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DesktopWorkspaceSyncService> _logger;
    private volatile bool _isPaused;

    public DesktopWorkspaceSyncService(
        IDbContextFactory<ScholarDbContext> dbFactory,
        ICurrentUserContext currentUser,
        IWorkspaceService workspaceService,
        ICloudConnectionService cloudConnection,
        CloudGatewayClientOptions options,
        TimeProvider timeProvider,
        ILogger<DesktopWorkspaceSyncService> logger,
        HttpClient? httpClient = null)
    {
        _dbFactory = dbFactory;
        _currentUser = currentUser;
        _workspaceService = workspaceService;
        _cloudConnection = cloudConnection;
        _baseUrl = options.BaseUrl.TrimEnd('/');
        _timeProvider = timeProvider;
        _logger = logger;

        if (httpClient is not null)
        {
            _http = httpClient;
            _ownsHttp = false;
        }
        else
        {
            _http = new HttpClient
            {
                BaseAddress = new Uri(_baseUrl + "/"),
                Timeout = TimeSpan.FromSeconds(Math.Clamp(options.RequestTimeoutSeconds, 15, 180))
            };
            _ownsHttp = true;
        }
    }

    public bool IsSyncPaused => _isPaused;
    public void PauseSync() => _isPaused = true;
    public void ResumeSync() => _isPaused = false;

    public async Task<DesktopStorageDashboardDto?> GetStorageDashboardAsync(CancellationToken cancellationToken = default)
    {
        var token = await TryGetCloudTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token)) return null;

        using var req = CreateRequest(HttpMethod.Get, "api/v1/storage/dashboard", token);
        try
        {
            using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var wire = await resp.Content.ReadFromJsonAsync<StorageDashboardWire>(JsonOpts, cancellationToken).ConfigureAwait(false);
            return wire is null ? null : MapDashboard(wire);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogDebug(ex, "Cloud storage dashboard unavailable (offline).");
            return null;
        }
    }

    public async Task<WorkspaceSyncStateDto> GetWorkspaceSyncStateAsync(Guid localWorkspaceId, CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var map = await db.WorkspaceSyncMappings.AsNoTracking()
            .FirstOrDefaultAsync(m => m.WorkspaceId == localWorkspaceId, cancellationToken)
            .ConfigureAwait(false);
        return map is null
            ? new WorkspaceSyncStateDto(localWorkspaceId, null, false, LocalWorkspaceSyncStatus.LocalOnly, 0, null, null)
            : MapSyncState(map);
    }

    public async Task<IReadOnlyDictionary<Guid, WorkspaceSyncStateDto>> GetWorkspaceSyncStatesAsync(IEnumerable<Guid> localWorkspaceIds, CancellationToken cancellationToken = default)
    {
        var ids = localWorkspaceIds.Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<Guid, WorkspaceSyncStateDto>();

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var list = await db.WorkspaceSyncMappings.AsNoTracking()
            .Where(m => ids.Contains(m.WorkspaceId))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var dict = list.ToDictionary(m => m.WorkspaceId, MapSyncState);
        foreach (var id in ids)
        {
            dict.TryAdd(id, new WorkspaceSyncStateDto(id, null, false, LocalWorkspaceSyncStatus.LocalOnly, 0, null, null));
        }
        return dict;
    }

    public async Task<WorkspaceSyncStateDto> EnableWorkspaceSyncAsync(Guid localWorkspaceId, CancellationToken cancellationToken = default)
    {
        var ws = await _workspaceService.GetByIdAsync(localWorkspaceId, cancellationToken).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Workspace not found for current researcher.");

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var map = await db.WorkspaceSyncMappings.FirstOrDefaultAsync(m => m.WorkspaceId == ws.Id, cancellationToken).ConfigureAwait(false);
        if (map is null)
        {
            map = new WorkspaceSyncMapping
            {
                Id = Guid.NewGuid(),
                WorkspaceId = ws.Id,
                IsSyncEnabled = true,
                Status = LocalWorkspaceSyncStatus.PendingSync,
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow
            };
            db.WorkspaceSyncMappings.Add(map);
        }
        else
        {
            map.IsSyncEnabled = true;
            map.Status = LocalWorkspaceSyncStatus.PendingSync;
            map.LastErrorMessage = null;
            map.UpdatedUtc = utcNow;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return MapSyncState(map);
    }

    public async Task<WorkspaceSyncStateDto> DisableWorkspaceSyncAsync(Guid localWorkspaceId, CancellationToken cancellationToken = default)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var map = await db.WorkspaceSyncMappings.FirstOrDefaultAsync(m => m.WorkspaceId == localWorkspaceId, cancellationToken).ConfigureAwait(false);
        if (map is null)
        {
            return new WorkspaceSyncStateDto(localWorkspaceId, null, false, LocalWorkspaceSyncStatus.LocalOnly, 0, null, null);
        }

        map.IsSyncEnabled = false;
        map.Status = LocalWorkspaceSyncStatus.LocalOnly;
        map.UpdatedUtc = _timeProvider.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return MapSyncState(map);
    }

    public async Task<DesktopSyncOutcome> SyncWorkspaceNowAsync(Guid localWorkspaceId, CancellationToken cancellationToken = default)
    {
        if (_isPaused)
        {
            return new DesktopSyncOutcome(false, false, true, localWorkspaceId, null, 0, 0, LocalWorkspaceSyncStatus.PendingSync, "Synchronization is paused.");
        }

        var ws = await _workspaceService.GetByIdAsync(localWorkspaceId, cancellationToken).ConfigureAwait(false);
        if (ws is null)
        {
            return new DesktopSyncOutcome(false, false, false, localWorkspaceId, null, 0, 0, LocalWorkspaceSyncStatus.Failed, "Workspace not found.");
        }

        var token = await TryGetCloudTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token))
        {
            await UpdateMappingStatusAsync(localWorkspaceId, LocalWorkspaceSyncStatus.Offline, "Skilite Cloud is not connected.", cancellationToken).ConfigureAwait(false);
            return new DesktopSyncOutcome(false, false, false, localWorkspaceId, null, 0, 0, LocalWorkspaceSyncStatus.Offline, "Connect Skilite Cloud to synchronize.");
        }

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var map = await db.WorkspaceSyncMappings.FirstOrDefaultAsync(m => m.WorkspaceId == localWorkspaceId, cancellationToken).ConfigureAwait(false);
        if (map is null || !map.IsSyncEnabled)
        {
            return new DesktopSyncOutcome(false, false, false, localWorkspaceId, null, 0, 0, LocalWorkspaceSyncStatus.LocalOnly, "Cloud synchronization is not enabled for this workspace.");
        }

        // Assemble strictly privacy-filtered eligible workspace snapshot (NO credentials, NO tokens, NO local-only evidence, NO embeddings, NO scholar.db!)
        var snapshotJson = await BuildEligibleWorkspaceSnapshotJsonAsync(db, ws, cancellationToken).ConfigureAwait(false);
        var snapshotHash = Sha256Hex(Encoding.UTF8.GetBytes(snapshotJson));

        // Incremental skip if nothing changed since last successful sync
        if (map.CloudWorkspaceId.HasValue &&
            string.Equals(map.LastSyncedMetadataHash, snapshotHash, StringComparison.OrdinalIgnoreCase) &&
            map.Status == LocalWorkspaceSyncStatus.Synchronized)
        {
            return new DesktopSyncOutcome(true, false, false, localWorkspaceId, map.CloudWorkspaceId, 0, 0, LocalWorkspaceSyncStatus.Synchronized, "Workspace is already up to date.");
        }

        map.Status = LocalWorkspaceSyncStatus.Synchronizing;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        using var req = CreateRequest(HttpMethod.Post, "api/v1/storage/workspaces/sync-metadata", token);
        req.Content = JsonContent.Create(new
        {
            cloudWorkspaceId = map.CloudWorkspaceId,
            originLocalWorkspaceId = ws.Id,
            title = ws.Title,
            shortDescription = ws.ShortDescription,
            researchMode = ws.ResearchMode.ToString(),
            baseRevision = map.LastSyncedRevision,
            metadataJson = snapshotJson
        });

        try
        {
            using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
            var wire = await resp.Content.ReadFromJsonAsync<SyncMetaWire>(JsonOpts, cancellationToken).ConfigureAwait(false);

            if (resp.StatusCode == HttpStatusCode.Conflict || wire is { ConflictDetected: true })
            {
                map.Status = LocalWorkspaceSyncStatus.ConflictDetected;
                map.LastErrorMessage = wire?.ErrorMessage ?? "Multi-device revision conflict detected.";
                map.UpdatedUtc = _timeProvider.GetUtcNow().UtcDateTime;
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return new DesktopSyncOutcome(false, true, false, localWorkspaceId, map.CloudWorkspaceId, 0, 0, LocalWorkspaceSyncStatus.ConflictDetected, map.LastErrorMessage);
            }

            if (resp.StatusCode == HttpStatusCode.Forbidden)
            {
                var status = wire?.ErrorCode == "STORAGE_QUOTA_EXCEEDED" ? LocalWorkspaceSyncStatus.StorageLimitReached : LocalWorkspaceSyncStatus.Failed;
                map.Status = status;
                map.LastErrorMessage = wire?.ErrorMessage ?? "Cloud storage entitlement required.";
                map.UpdatedUtc = _timeProvider.GetUtcNow().UtcDateTime;
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return new DesktopSyncOutcome(false, false, false, localWorkspaceId, map.CloudWorkspaceId, 0, 0, status, map.LastErrorMessage);
            }

            if (!resp.IsSuccessStatusCode || wire?.Workspace is null)
            {
                map.Status = LocalWorkspaceSyncStatus.Failed;
                map.LastErrorMessage = wire?.ErrorMessage ?? $"Sync failed (HTTP {(int)resp.StatusCode}).";
                map.UpdatedUtc = _timeProvider.GetUtcNow().UtcDateTime;
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return new DesktopSyncOutcome(false, false, false, localWorkspaceId, map.CloudWorkspaceId, 0, 0, LocalWorkspaceSyncStatus.Failed, map.LastErrorMessage);
            }

            map.CloudWorkspaceId = wire.Workspace.CloudWorkspaceId;
            map.LastSyncedRevision = wire.Workspace.Revision;
            map.LastSyncedMetadataHash = snapshotHash;
            map.Status = LocalWorkspaceSyncStatus.Synchronized;
            map.LastSyncedUtc = _timeProvider.GetUtcNow().UtcDateTime;
            map.LastErrorMessage = null;
            map.UpdatedUtc = map.LastSyncedUtc.Value;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            return new DesktopSyncOutcome(true, false, false, localWorkspaceId, map.CloudWorkspaceId, 1, 0, LocalWorkspaceSyncStatus.Synchronized,
                $"Workspace \"{ws.Title}\" synchronized (Rev {map.LastSyncedRevision}).");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            map.Status = LocalWorkspaceSyncStatus.Offline;
            map.LastErrorMessage = "Cloud backend unreachable — local changes queued for next sync.";
            map.UpdatedUtc = _timeProvider.GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            return new DesktopSyncOutcome(false, false, false, localWorkspaceId, map.CloudWorkspaceId, 0, 0, LocalWorkspaceSyncStatus.Offline, map.LastErrorMessage);
        }
    }

    public async Task<IReadOnlyList<DesktopSyncOutcome>> SyncAllEnabledWorkspacesAsync(CancellationToken cancellationToken = default)
    {
        if (_isPaused) return [];
        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var enabledIds = await db.WorkspaceSyncMappings.AsNoTracking()
            .Where(m => m.IsSyncEnabled)
            .Select(m => m.WorkspaceId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var outcomes = new List<DesktopSyncOutcome>();
        foreach (var id in enabledIds)
        {
            outcomes.Add(await SyncWorkspaceNowAsync(id, cancellationToken).ConfigureAwait(false));
        }
        return outcomes;
    }

    public async Task<Guid?> DownloadCloudWorkspaceAsLocalAsync(Guid cloudWorkspaceId, CancellationToken cancellationToken = default)
    {
        var token = await TryGetCloudTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token)) return null;

        using var listReq = CreateRequest(HttpMethod.Get, "api/v1/storage/workspaces", token);
        using var listResp = await _http.SendAsync(listReq, cancellationToken).ConfigureAwait(false);
        if (!listResp.IsSuccessStatusCode) return null;

        var workspaces = await listResp.Content.ReadFromJsonAsync<List<CloudWsWire>>(JsonOpts, cancellationToken).ConfigureAwait(false) ?? [];
        var target = workspaces.FirstOrDefault(w => w.CloudWorkspaceId == cloudWorkspaceId);
        if (target is null) return null;

        var mode = Enum.TryParse<ResearchMode>(target.ResearchMode, true, out var parsedMode) ? parsedMode : ResearchMode.Hybrid;
        var created = await _workspaceService.CreateAsync(new CreateWorkspaceRequest(target.Title, target.ShortDescription, mode), cancellationToken).ConfigureAwait(false);

        await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        db.WorkspaceSyncMappings.Add(new WorkspaceSyncMapping
        {
            Id = Guid.NewGuid(),
            WorkspaceId = created.Id,
            CloudWorkspaceId = target.CloudWorkspaceId,
            IsSyncEnabled = true,
            LastSyncedRevision = target.Revision,
            Status = LocalWorkspaceSyncStatus.Synchronized,
            LastSyncedUtc = utcNow,
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return created.Id;
    }

    public async Task<DesktopCloudBackupDto?> CreateCloudBackupAsync(Guid localWorkspaceId, CancellationToken cancellationToken = default)
    {
        var token = await TryGetCloudTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token)) return null;

        var state = await GetWorkspaceSyncStateAsync(localWorkspaceId, cancellationToken).ConfigureAwait(false);
        if (!state.CloudWorkspaceId.HasValue)
        {
            var synced = await SyncWorkspaceNowAsync(localWorkspaceId, cancellationToken).ConfigureAwait(false);
            if (!synced.Succeeded || !synced.CloudWorkspaceId.HasValue) return null;
            state = await GetWorkspaceSyncStateAsync(localWorkspaceId, cancellationToken).ConfigureAwait(false);
        }

        using var req = CreateRequest(HttpMethod.Post, $"api/v1/storage/workspaces/{state.CloudWorkspaceId!.Value:D}/backups", token);
        using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;

        var wire = await resp.Content.ReadFromJsonAsync<BackupWire>(JsonOpts, cancellationToken).ConfigureAwait(false);
        return wire is null ? null : MapBackup(wire);
    }

    public async Task<DesktopCloudWorkspaceDto?> RestoreBackupAsNewCloudWorkspaceAsync(Guid backupId, CancellationToken cancellationToken = default)
    {
        var token = await TryGetCloudTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(token)) return null;

        using var req = CreateRequest(HttpMethod.Post, $"api/v1/storage/backups/{backupId:D}/restore", token);
        req.Content = JsonContent.Create(new { restoreIntoExisting = false, confirmedSafetyBackup = false });
        using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;

        var wire = await resp.Content.ReadFromJsonAsync<CloudWsWire>(JsonOpts, cancellationToken).ConfigureAwait(false);
        return wire is null ? null : MapCloudWs(wire);
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }

    private static async Task<string> BuildEligibleWorkspaceSnapshotJsonAsync(ScholarDbContext db, WorkspaceDto ws, CancellationToken ct)
    {
        // Only export eligible non-sensitive research records (NEVER credentials, tokens, embeddings, or local-only project evidence).
        var starter = await db.ResearchStarters.AsNoTracking()
            .FirstOrDefaultAsync(s => s.WorkspaceId == ws.Id, ct).ConfigureAwait(false);

        var eligibleSources = await db.AcademicSources.AsNoTracking()
            .Where(s => s.WorkspaceId == ws.Id)
            .Select(s => new { s.Id, s.Title, s.PublicationYear, s.Doi })
            .ToListAsync(ct).ConfigureAwait(false);

        var eligibleEvidence = await db.ProjectEvidenceItems.AsNoTracking()
            .Where(e => e.WorkspaceId == ws.Id && e.IncludeInAiContext && !e.ContainsLikelySecrets)
            .Select(e => new { e.Id, e.Title, e.Category })
            .ToListAsync(ct).ConfigureAwait(false);

        var notes = await db.ResearchNotes.AsNoTracking()
            .Where(n => n.WorkspaceId == ws.Id)
            .Select(n => new { n.Id, n.Title, n.Content })
            .ToListAsync(ct).ConfigureAwait(false);

        var drafts = await db.SavedResearchDrafts.AsNoTracking()
            .Where(d => d.WorkspaceId == ws.Id)
            .Select(d => new { d.Id, d.Title, d.Content })
            .ToListAsync(ct).ConfigureAwait(false);

        return JsonSerializer.Serialize(new
        {
            schemaVersion = "1.0",
            workspaceId = ws.Id,
            ws.Title,
            ws.ShortDescription,
            researchMode = ws.ResearchMode.ToString(),
            starter = starter is null ? null : new { starter.ProjectTitle, starter.ProjectDescription, starter.ResearchAim, starter.ContextRevision },
            sources = eligibleSources,
            eligibleProjectEvidence = eligibleEvidence,
            notes,
            savedDrafts = drafts
        }, JsonOpts);
    }

    private async Task UpdateMappingStatusAsync(Guid localWorkspaceId, LocalWorkspaceSyncStatus status, string? error, CancellationToken ct)
    {
        await using var db = await _dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var map = await db.WorkspaceSyncMappings.FirstOrDefaultAsync(m => m.WorkspaceId == localWorkspaceId, ct).ConfigureAwait(false);
        if (map is null) return;
        map.Status = status;
        map.LastErrorMessage = error;
        map.UpdatedUtc = _timeProvider.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private async Task<string?> TryGetCloudTokenAsync(CancellationToken ct)
    {
        if (!_currentUser.IsAuthenticated || _currentUser.IsLocked || !_currentUser.ResearcherId.HasValue) return null;
        return await _cloudConnection.TryGetProtectedSessionTokenAsync(_currentUser.ResearcherId.Value, ct).ConfigureAwait(false);
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string relativePath, string token)
    {
        var req = new HttpRequestMessage(method, new Uri(_baseUrl + "/" + relativePath.TrimStart('/')));
        req.Headers.Add("X-Skilite-Device-Token", token);
        req.Headers.Add("X-Correlation-Id", Guid.NewGuid().ToString("N"));
        return req;
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static WorkspaceSyncStateDto MapSyncState(WorkspaceSyncMapping m) =>
        new(m.WorkspaceId, m.CloudWorkspaceId, m.IsSyncEnabled, m.Status, m.LastSyncedRevision, m.LastSyncedUtc, m.LastErrorMessage);

    private static DesktopCloudWorkspaceDto MapCloudWs(CloudWsWire w) =>
        new(w.CloudWorkspaceId, w.OriginLocalWorkspaceId, w.Title, w.ShortDescription, w.ResearchMode, w.Revision, w.FileCount, w.TotalFileBytes, w.UnresolvedConflicts, w.UpdatedUtc);

    private static DesktopCloudBackupDto MapBackup(BackupWire b) =>
        new(b.BackupId, b.CloudWorkspaceId, b.SchemaVersion, b.WorkspaceTitleSnapshot, FormatBackupStatus(b.Status), b.TotalSizeBytes, b.FileCount, b.RetentionDays, b.ExpiresUtc, b.CreatedUtc);

    private static DesktopStorageDashboardDto MapDashboard(StorageDashboardWire w) => new(
        new DesktopStorageQuotaDto(
            FormatTier(w.Quota.PlanTier), w.Quota.CloudStorageEnabled, w.Quota.IsInGraceRecoveryPeriod, w.Quota.IsOverQuota,
            w.Quota.AllocatedBytes, w.Quota.ActiveFilesBytes, w.Quota.RetainedRevisionsBytes, w.Quota.BackupBytes,
            w.Quota.ReservedBytes, w.Quota.TotalUsedBytes, w.Quota.AvailableBytes, w.Quota.UsagePercent,
            w.Quota.UnitNote, w.Quota.StatusNotice),
        (w.Workspaces ?? []).Select(MapCloudWs).ToList(),
        (w.Backups ?? []).Select(MapBackup).ToList(),
        (w.RecentSyncHistory ?? []).Select(h => new DesktopSyncHistoryDto(h.Id, h.CloudWorkspaceId, h.Direction, h.UploadedCount, h.DownloadedCount, h.ConflictCount, h.Succeeded, h.ErrorSummary, h.CompletedUtc)).ToList(),
        w.MalwareScannerDisclosure,
        w.TransportEncryptionDisclosure);

    private static string FormatTier(int v) => v switch { 1 => "Companion", 2 => "Platinum", _ => "Starter" };
    private static string FormatBackupStatus(int v) => v switch { 1 => "Completed", 2 => "Failed", 3 => "Expired", _ => "Creating" };

    private sealed record QuotaWire(int PlanTier, bool CloudStorageEnabled, bool IsInGraceRecoveryPeriod, bool IsOverQuota, long AllocatedBytes, long ActiveFilesBytes, long RetainedRevisionsBytes, long BackupBytes, long ReservedBytes, long TotalUsedBytes, long AvailableBytes, double UsagePercent, string UnitNote, string StatusNotice);
    private sealed record CloudWsWire(Guid CloudWorkspaceId, Guid OriginLocalWorkspaceId, string Title, string? ShortDescription, string ResearchMode, int Revision, int FileCount, long TotalFileBytes, int UnresolvedConflicts, DateTime UpdatedUtc);
    private sealed record BackupWire(Guid BackupId, Guid CloudWorkspaceId, string SchemaVersion, string WorkspaceTitleSnapshot, int Status, long TotalSizeBytes, int FileCount, int RetentionDays, DateTime ExpiresUtc, DateTime CreatedUtc);
    private sealed record HistoryWire(Guid Id, Guid? CloudWorkspaceId, string Direction, int UploadedCount, int DownloadedCount, int ConflictCount, bool Succeeded, string? ErrorSummary, DateTime CompletedUtc);
    private sealed record StorageDashboardWire(QuotaWire Quota, List<CloudWsWire>? Workspaces, List<BackupWire>? Backups, List<HistoryWire>? RecentSyncHistory, string MalwareScannerDisclosure, string TransportEncryptionDisclosure);
    private sealed record SyncMetaWire(bool Succeeded, bool ConflictDetected, CloudWsWire? Workspace, string? ErrorCode, string? ErrorMessage);
}
