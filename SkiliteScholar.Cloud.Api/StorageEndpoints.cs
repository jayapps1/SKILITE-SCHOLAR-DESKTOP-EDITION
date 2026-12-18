using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using SkiliteScholar.Cloud.Api.Auth;
using SkiliteScholar.Cloud.Application;
using SkiliteScholar.Cloud.Application.Storage;
using SkiliteScholar.Cloud.Domain.Storage;

namespace SkiliteScholar.Cloud.Api;

public static class StorageEndpoints
{
    public sealed record RestoreBackupRequest(bool RestoreIntoExisting, bool ConfirmedSafetyBackup, string? NewTitleOverride = null);

    public static void MapStorageEndpoints(this RouteGroupBuilder v1)
    {
        var storage = v1.MapGroup("/storage").RequireAuthorization(CloudAuthSchemes.PolicyAuthenticatedCloud);

        storage.MapGet("/dashboard", async (HttpContext http, ICloudIdentityService idSvc, IWorkspaceSyncService sync, CancellationToken ct) =>
        {
            var acct = await ResolveAccountIdAsync(http.User, idSvc, ct);
            return acct.HasValue ? Results.Ok(await sync.GetStorageDashboardAsync(acct.Value, ct)) : Results.Unauthorized();
        });

        storage.MapGet("/quota", async (HttpContext http, ICloudIdentityService idSvc, ICloudStorageQuotaService quota, CancellationToken ct) =>
        {
            var acct = await ResolveAccountIdAsync(http.User, idSvc, ct);
            return acct.HasValue ? Results.Ok(await quota.GetQuotaAsync(acct.Value, ct)) : Results.Unauthorized();
        });

        storage.MapGet("/workspaces", async (HttpContext http, ICloudIdentityService idSvc, ICloudWorkspaceService wsSvc, CancellationToken ct) =>
        {
            var acct = await ResolveAccountIdAsync(http.User, idSvc, ct);
            return acct.HasValue ? Results.Ok(await wsSvc.ListWorkspacesAsync(acct.Value, ct)) : Results.Unauthorized();
        });

        storage.MapGet("/workspaces/{cloudWorkspaceId:guid}/metadata", async (Guid cloudWorkspaceId, HttpContext http, ICloudIdentityService idSvc, ICloudWorkspaceService wsSvc, CancellationToken ct) =>
        {
            var acct = await ResolveAccountIdAsync(http.User, idSvc, ct);
            if (!acct.HasValue) return Results.Unauthorized();
            var json = await wsSvc.GetWorkspaceMetadataJsonAsync(acct.Value, cloudWorkspaceId, ct);
            return json is null ? Results.NotFound() : Results.Text(json, "application/json; charset=utf-8");
        });

        storage.MapPost("/workspaces/sync-metadata", async (
            SyncWorkspaceMetadataRequest request,
            HttpContext http,
            ICloudIdentityService idSvc,
            IWorkspaceSyncService sync,
            CancellationToken ct) =>
        {
            var acct = await ResolveAccountIdAsync(http.User, idSvc, ct);
            if (!acct.HasValue) return Results.Unauthorized();
            var devId = TryGetDeviceId(http.User);
            var res = await sync.SyncWorkspaceMetadataAsync(acct.Value, devId, request, ct);
            if (res.ConflictDetected) return Results.Conflict(res);
            if (!res.Succeeded && res.ErrorCode == "STORAGE_NOT_ENTITLED") return Results.Json(res, statusCode: StatusCodes.Status403Forbidden);
            return res.Succeeded ? Results.Ok(res) : Results.BadRequest(res);
        });

        storage.MapGet("/workspaces/{cloudWorkspaceId:guid}/files", async (Guid cloudWorkspaceId, HttpContext http, ICloudIdentityService idSvc, ICloudWorkspaceService wsSvc, CancellationToken ct) =>
        {
            var acct = await ResolveAccountIdAsync(http.User, idSvc, ct);
            if (!acct.HasValue) return Results.Unauthorized();
            return Results.Ok(await wsSvc.ListFilesAsync(acct.Value, cloudWorkspaceId, includeDeleted: true, ct));
        });

        storage.MapPost("/workspaces/{cloudWorkspaceId:guid}/files/upload", async (
            Guid cloudWorkspaceId,
            HttpContext http,
            ICloudIdentityService idSvc,
            ICloudWorkspaceService wsSvc,
            CancellationToken ct) =>
        {
            var acct = await ResolveAccountIdAsync(http.User, idSvc, ct);
            if (!acct.HasValue) return Results.Unauthorized();

            var stableItemRaw = http.Request.Headers["X-Skilite-Item-Id"].FirstOrDefault();
            var fileName = http.Request.Headers["X-Skilite-File-Name"].FirstOrDefault() ?? string.Empty;
            var mime = http.Request.Headers["X-Skilite-Mime-Type"].FirstOrDefault() ?? "application/octet-stream";
            var expectedSha = http.Request.Headers["X-Skilite-Sha256"].FirstOrDefault() ?? string.Empty;
            var baseRev = int.TryParse(http.Request.Headers["X-Skilite-Base-Revision"].FirstOrDefault(), out var br) ? br : 0;
            var category = Enum.TryParse<CloudObjectCategory>(http.Request.Headers["X-Skilite-Category"].FirstOrDefault(), true, out var cat)
                ? cat
                : CloudObjectCategory.AcademicSource;
            var stableItemId = Guid.TryParse(stableItemRaw, out var sid) ? sid : Guid.NewGuid();

            var req = new UploadWorkspaceFileRequest(cloudWorkspaceId, stableItemId, category, fileName, mime, baseRev, expectedSha);
            var res = await wsSvc.UploadFileAsync(acct.Value, TryGetDeviceId(http.User), req, http.Request.Body, ct);

            if (res.ConflictDetected) return Results.Conflict(res);
            if (!res.Succeeded && res.ErrorCode is "STORAGE_NOT_ENTITLED" or "STORAGE_QUOTA_EXCEEDED")
            {
                return Results.Json(res, statusCode: StatusCodes.Status403Forbidden);
            }
            return res.Succeeded ? Results.Ok(res) : Results.BadRequest(res);
        });

        storage.MapGet("/workspaces/{cloudWorkspaceId:guid}/files/{stableItemId:guid}/download", async (
            Guid cloudWorkspaceId,
            Guid stableItemId,
            HttpContext http,
            ICloudIdentityService idSvc,
            ICloudWorkspaceService wsSvc,
            CancellationToken ct) =>
        {
            var acct = await ResolveAccountIdAsync(http.User, idSvc, ct);
            if (!acct.HasValue) return Results.Unauthorized();

            var file = await wsSvc.DownloadFileAsync(acct.Value, cloudWorkspaceId, stableItemId, ct);
            if (file is null) return Results.NotFound();

            http.Response.Headers["X-Content-Sha256"] = file.Value.Sha256;
            return Results.File(file.Value.Content, file.Value.MimeType, Path.GetFileName(file.Value.FileName));
        });

        storage.MapDelete("/workspaces/{cloudWorkspaceId:guid}/files/{stableItemId:guid}", async (
            Guid cloudWorkspaceId,
            Guid stableItemId,
            HttpContext http,
            ICloudIdentityService idSvc,
            ICloudWorkspaceService wsSvc,
            CancellationToken ct) =>
        {
            var acct = await ResolveAccountIdAsync(http.User, idSvc, ct);
            if (!acct.HasValue) return Results.Unauthorized();

            var deleted = await wsSvc.DeleteFileTombstoneAsync(acct.Value, TryGetDeviceId(http.User), cloudWorkspaceId, stableItemId, ct);
            return deleted ? Results.Ok(new { deleted = true, stableItemId }) : Results.NotFound();
        });

        storage.MapGet("/workspaces/{cloudWorkspaceId:guid}/conflicts", async (Guid cloudWorkspaceId, HttpContext http, ICloudIdentityService idSvc, ISyncConflictService conflicts, CancellationToken ct) =>
        {
            var acct = await ResolveAccountIdAsync(http.User, idSvc, ct);
            return acct.HasValue ? Results.Ok(await conflicts.ListConflictsAsync(acct.Value, cloudWorkspaceId, ct)) : Results.Unauthorized();
        });

        storage.MapPost("/conflicts/{conflictId:guid}/resolve", async (Guid conflictId, ResolveConflictRequest request, HttpContext http, ICloudIdentityService idSvc, ISyncConflictService conflicts, CancellationToken ct) =>
        {
            var acct = await ResolveAccountIdAsync(http.User, idSvc, ct);
            if (!acct.HasValue) return Results.Unauthorized();
            var resolved = await conflicts.ResolveConflictAsync(acct.Value, conflictId, request, ct);
            return resolved is null ? Results.NotFound() : Results.Ok(resolved);
        });

        storage.MapGet("/workspaces/{cloudWorkspaceId:guid}/backups", async (Guid cloudWorkspaceId, HttpContext http, ICloudIdentityService idSvc, ICloudBackupService backups, CancellationToken ct) =>
        {
            var acct = await ResolveAccountIdAsync(http.User, idSvc, ct);
            return acct.HasValue ? Results.Ok(await backups.ListBackupsAsync(acct.Value, cloudWorkspaceId, ct)) : Results.Unauthorized();
        });

        storage.MapPost("/workspaces/{cloudWorkspaceId:guid}/backups", async (Guid cloudWorkspaceId, HttpContext http, ICloudIdentityService idSvc, ICloudBackupService backups, CancellationToken ct) =>
        {
            var acct = await ResolveAccountIdAsync(http.User, idSvc, ct);
            if (!acct.HasValue) return Results.Unauthorized();
            return Results.Ok(await backups.CreateBackupAsync(acct.Value, cloudWorkspaceId, ct));
        });

        storage.MapGet("/backups/{backupId:guid}/preview", async (Guid backupId, HttpContext http, ICloudIdentityService idSvc, ICloudBackupService backups, CancellationToken ct) =>
        {
            var acct = await ResolveAccountIdAsync(http.User, idSvc, ct);
            if (!acct.HasValue) return Results.Unauthorized();
            var preview = await backups.PreviewBackupAsync(acct.Value, backupId, ct);
            return preview is null ? Results.NotFound() : Results.Ok(preview);
        });

        storage.MapGet("/backups/{backupId:guid}/download", async (Guid backupId, HttpContext http, ICloudIdentityService idSvc, ICloudBackupService backups, CancellationToken ct) =>
        {
            var acct = await ResolveAccountIdAsync(http.User, idSvc, ct);
            if (!acct.HasValue) return Results.Unauthorized();
            var dl = await backups.DownloadBackupAsync(acct.Value, backupId, ct);
            if (dl is null) return Results.NotFound();
            http.Response.Headers["X-Content-Sha256"] = dl.Value.Sha256;
            return Results.File(dl.Value.Content, "application/zip", dl.Value.FileName);
        });

        storage.MapPost("/backups/{backupId:guid}/restore", async (Guid backupId, RestoreBackupRequest request, HttpContext http, ICloudIdentityService idSvc, ICloudRestoreService restore, CancellationToken ct) =>
        {
            var acct = await ResolveAccountIdAsync(http.User, idSvc, ct);
            if (!acct.HasValue) return Results.Unauthorized();
            var restored = request.RestoreIntoExisting
                ? await restore.RestoreIntoExistingWorkspaceAsync(acct.Value, backupId, request.ConfirmedSafetyBackup, ct)
                : await restore.RestoreAsNewWorkspaceAsync(acct.Value, backupId, request.NewTitleOverride, ct);
            return Results.Ok(restored);
        });

        storage.MapGet("/history", async (HttpContext http, ICloudIdentityService idSvc, IWorkspaceSyncService sync, CancellationToken ct) =>
        {
            var acct = await ResolveAccountIdAsync(http.User, idSvc, ct);
            return acct.HasValue ? Results.Ok(await sync.GetSyncHistoryAsync(acct.Value, ct)) : Results.Unauthorized();
        });
    }

    private static Guid? TryGetDeviceId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(CloudClaimTypes.DeviceConnectionId), out var id) ? id : null;

    private static async Task<Guid?> ResolveAccountIdAsync(ClaimsPrincipal user, ICloudIdentityService identityService, CancellationToken ct)
    {
        if (Guid.TryParse(user.FindFirstValue(CloudClaimTypes.AccountId), out var accountId)) return accountId;
        var subClaim = user.FindFirst("sub") ?? user.FindFirst(ClaimTypes.NameIdentifier);
        var sub = subClaim?.Value;
        var iss = user.FindFirstValue("iss") ?? subClaim?.Issuer;
        if (string.IsNullOrWhiteSpace(iss)
            || string.Equals(iss, ClaimsIdentity.DefaultIssuer, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(sub))
        {
            return null;
        }
        var profile = await identityService.EnsureAccountForVerifiedIdentityAsync(
            new VerifiedOnlineIdentity(iss, sub, user.FindFirstValue("email"), user.FindFirstValue("name")), ct);
        return profile.CloudAccountId;
    }
}
