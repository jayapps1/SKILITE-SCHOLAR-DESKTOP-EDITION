using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SkiliteScholar.Cloud.Application.Storage;
using SkiliteScholar.Cloud.Domain;
using SkiliteScholar.Cloud.Domain.Storage;
using SkiliteScholar.Cloud.Infrastructure.Persistence;

namespace SkiliteScholar.Cloud.Infrastructure.Storage;

/// <summary>
/// Server-authoritative Cloud Workspace Sync, File Storage, Multi-Device Conflict Resolution,
/// Immutable Backup, and Verified Restore services.
/// Enforces strict account isolation, server-controlled object keys, path-traversal protection,
/// intra-account deduplication (never cross-account), and SHA-256 content integrity.
/// </summary>
public sealed class CloudWorkspaceSyncAndBackupService(
    CloudDbContext db,
    ICloudObjectStorageService objectStorage,
    ICloudStorageQuotaService quotaService,
    IMalwareScannerService malwareScanner,
    IOptions<CloudStorageOptions> options,
    TimeProvider timeProvider,
    ILogger<CloudWorkspaceSyncAndBackupService> logger)
    : ICloudWorkspaceService, IWorkspaceSyncService, ISyncConflictService, ICloudBackupService, ICloudRestoreService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<CloudWorkspaceSummaryDto>> ListWorkspacesAsync(Guid cloudAccountId, CancellationToken cancellationToken = default)
    {
        var workspaces = await db.CloudWorkspaces.AsNoTracking()
            .Include(w => w.Files)
            .Where(w => w.CloudAccountId == cloudAccountId && !w.IsDeleted)
            .OrderByDescending(w => w.UpdatedUtc)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var conflictCounts = await db.SyncConflictRecords.AsNoTracking()
            .Where(c => c.CloudAccountId == cloudAccountId && c.Resolution == SyncConflictResolution.Unresolved)
            .GroupBy(c => c.CloudWorkspaceId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, cancellationToken)
            .ConfigureAwait(false);

        return workspaces.Select(w => MapWorkspace(w, conflictCounts.GetValueOrDefault(w.Id))).ToList();
    }

    public async Task<CloudWorkspaceSummaryDto?> GetWorkspaceAsync(Guid cloudAccountId, Guid cloudWorkspaceId, CancellationToken cancellationToken = default)
    {
        var w = await db.CloudWorkspaces.AsNoTracking()
            .Include(x => x.Files)
            .FirstOrDefaultAsync(x => x.Id == cloudWorkspaceId && x.CloudAccountId == cloudAccountId, cancellationToken)
            .ConfigureAwait(false);
        if (w is null) return null;

        var conflicts = await db.SyncConflictRecords.AsNoTracking()
            .CountAsync(c => c.CloudWorkspaceId == w.Id && c.Resolution == SyncConflictResolution.Unresolved, cancellationToken)
            .ConfigureAwait(false);
        return MapWorkspace(w, conflicts);
    }

    public async Task<string?> GetWorkspaceMetadataJsonAsync(Guid cloudAccountId, Guid cloudWorkspaceId, CancellationToken cancellationToken = default)
    {
        return await db.CloudWorkspaces.AsNoTracking()
            .Where(x => x.Id == cloudWorkspaceId && x.CloudAccountId == cloudAccountId)
            .Select(x => x.MetadataJson)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<CloudWorkspaceFileDto>> ListFilesAsync(Guid cloudAccountId, Guid cloudWorkspaceId, bool includeDeleted = true, CancellationToken cancellationToken = default)
    {
        var owns = await db.CloudWorkspaces.AsNoTracking()
            .AnyAsync(w => w.Id == cloudWorkspaceId && w.CloudAccountId == cloudAccountId, cancellationToken)
            .ConfigureAwait(false);
        if (!owns) throw new UnauthorizedAccessException("Cloud workspace not found for this account.");

        var q = db.CloudWorkspaceFiles.AsNoTracking()
            .Where(f => f.CloudWorkspaceId == cloudWorkspaceId && f.CloudAccountId == cloudAccountId);
        if (!includeDeleted) q = q.Where(f => !f.IsDeleted);

        var files = await q.OrderBy(f => f.RelativeLogicalName).ToListAsync(cancellationToken).ConfigureAwait(false);
        return files.Select(MapFile).ToList();
    }

    public async Task<SyncWorkspaceMetadataResponse> SyncWorkspaceMetadataAsync(
        Guid cloudAccountId,
        Guid? deviceConnectionId,
        SyncWorkspaceMetadataRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var quota = await quotaService.GetQuotaAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);
        if (!quota.CloudStorageEnabled)
        {
            return new SyncWorkspaceMetadataResponse(false, false, null, null, "STORAGE_NOT_ENTITLED", quota.StatusNotice);
        }

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var metadataJson = string.IsNullOrWhiteSpace(request.MetadataJson) ? "{}" : request.MetadataJson;
        var metadataHash = Sha256Hex(Encoding.UTF8.GetBytes(metadataJson));

        CloudWorkspaceRecord? ws = null;
        if (request.CloudWorkspaceId.HasValue)
        {
            ws = await db.CloudWorkspaces.Include(x => x.Files)
                .FirstOrDefaultAsync(x => x.Id == request.CloudWorkspaceId.Value && x.CloudAccountId == cloudAccountId, cancellationToken)
                .ConfigureAwait(false);
        }

        ws ??= await db.CloudWorkspaces.Include(x => x.Files)
            .FirstOrDefaultAsync(x => x.CloudAccountId == cloudAccountId && x.OriginLocalWorkspaceId == request.OriginLocalWorkspaceId, cancellationToken)
            .ConfigureAwait(false);

        if (ws is null)
        {
            ws = new CloudWorkspaceRecord
            {
                Id = Guid.NewGuid(),
                CloudAccountId = cloudAccountId,
                OriginLocalWorkspaceId = request.OriginLocalWorkspaceId,
                Title = request.Title.Trim(),
                ShortDescription = request.ShortDescription?.Trim(),
                ResearchMode = string.IsNullOrWhiteSpace(request.ResearchMode) ? "Hybrid" : request.ResearchMode.Trim(),
                Revision = 1,
                MetadataJson = metadataJson,
                MetadataSha256 = metadataHash,
                LastSyncedByDeviceId = deviceConnectionId,
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow
            };
            db.CloudWorkspaces.Add(ws);
            db.CloudSyncOperationLogs.Add(new CloudSyncOperationLog
            {
                Id = Guid.NewGuid(), CloudAccountId = cloudAccountId, CloudWorkspaceId = ws.Id,
                DeviceConnectionId = deviceConnectionId, Direction = "PushMetadata", UploadedCount = 1, Succeeded = true, CompletedUtc = utcNow
            });
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return new SyncWorkspaceMetadataResponse(true, false, MapWorkspace(ws, 0), null, null, null);
        }

        // Incremental no-op when content hash matches
        if (string.Equals(ws.MetadataSha256, metadataHash, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(ws.Title, request.Title.Trim(), StringComparison.Ordinal))
        {
            return new SyncWorkspaceMetadataResponse(true, false, MapWorkspace(ws, 0), null, null, null);
        }

        // Multi-device conflict detection: never silently overwrite newer cloud revision!
        if (request.BaseRevision < ws.Revision)
        {
            var conflict = new SyncConflictRecord
            {
                Id = Guid.NewGuid(),
                CloudWorkspaceId = ws.Id,
                CloudAccountId = cloudAccountId,
                StableItemId = ws.OriginLocalWorkspaceId,
                ItemLabel = $"Workspace Metadata ({ws.Title})",
                LocalRevision = request.BaseRevision,
                CloudRevision = ws.Revision,
                LocalPreview = Truncate(metadataJson, 400),
                CloudPreview = Truncate(ws.MetadataJson, 400),
                Resolution = SyncConflictResolution.Unresolved,
                DetectedUtc = utcNow
            };
            db.SyncConflictRecords.Add(conflict);
            db.CloudSyncOperationLogs.Add(new CloudSyncOperationLog
            {
                Id = Guid.NewGuid(), CloudAccountId = cloudAccountId, CloudWorkspaceId = ws.Id,
                DeviceConnectionId = deviceConnectionId, Direction = "PushMetadata", ConflictCount = 1, Succeeded = false,
                ErrorSummary = $"Revision conflict: local base {request.BaseRevision} < cloud {ws.Revision}.", CompletedUtc = utcNow
            });
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            return new SyncWorkspaceMetadataResponse(false, true, MapWorkspace(ws, 1), MapConflict(conflict), "SYNC_CONFLICT",
                $"Workspace \"{ws.Title}\" was modified on another device (cloud revision {ws.Revision}). Resolve the conflict without losing either version.");
        }

        ws.Title = request.Title.Trim();
        ws.ShortDescription = request.ShortDescription?.Trim();
        ws.ResearchMode = string.IsNullOrWhiteSpace(request.ResearchMode) ? ws.ResearchMode : request.ResearchMode.Trim();
        ws.MetadataJson = metadataJson;
        ws.MetadataSha256 = metadataHash;
        ws.Revision++;
        ws.LastSyncedByDeviceId = deviceConnectionId;
        ws.UpdatedUtc = utcNow;

        db.CloudSyncOperationLogs.Add(new CloudSyncOperationLog
        {
            Id = Guid.NewGuid(), CloudAccountId = cloudAccountId, CloudWorkspaceId = ws.Id,
            DeviceConnectionId = deviceConnectionId, Direction = "PushMetadata", UploadedCount = 1, Succeeded = true, CompletedUtc = utcNow
        });
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new SyncWorkspaceMetadataResponse(true, false, MapWorkspace(ws, 0), null, null, null);
    }

    public async Task<UploadWorkspaceFileResponse> UploadFileAsync(
        Guid cloudAccountId,
        Guid? deviceConnectionId,
        UploadWorkspaceFileRequest request,
        Stream contentStream,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(contentStream);

        // 1. Validate workspace ownership
        var ws = await db.CloudWorkspaces
            .FirstOrDefaultAsync(w => w.Id == request.CloudWorkspaceId && w.CloudAccountId == cloudAccountId && !w.IsDeleted, cancellationToken)
            .ConfigureAwait(false);
        if (ws is null)
        {
            return new UploadWorkspaceFileResponse(false, false, false, null, null, "WORKSPACE_NOT_FOUND", "Cloud workspace not found for this account.");
        }

        // 2. Validate safe relative filename & extension (reject path traversal & disallowed binaries)
        var (nameValid, cleanName, nameErr) = ValidateSafeLogicalName(request.RelativeLogicalName);
        if (!nameValid)
        {
            return new UploadWorkspaceFileResponse(false, false, false, null, null, "INVALID_FILE_NAME", nameErr);
        }

        // 3. Buffer bounded stream to measure authoritative server-side size & SHA-256 (never trust client size!)
        using var ms = new MemoryStream();
        var maxBytes = options.Value.MaxSingleFileBytes;
        var buffer = new byte[81920];
        long actualSize = 0;
        int read;
        while ((read = await contentStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            actualSize += read;
            if (actualSize > maxBytes)
            {
                return new UploadWorkspaceFileResponse(false, false, false, null, null, "FILE_TOO_LARGE",
                    $"Uploaded file exceeds server limit of {maxBytes / 1_000_000:N0} MB.");
            }
            await ms.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        var actualSha = Sha256Hex(ms.ToArray());
        if (!string.IsNullOrWhiteSpace(request.ExpectedSha256) &&
            !string.Equals(request.ExpectedSha256.Trim(), actualSha, StringComparison.OrdinalIgnoreCase))
        {
            return new UploadWorkspaceFileResponse(false, false, false, null, null, "HASH_MISMATCH",
                "Uploaded content failed SHA-256 integrity verification.");
        }

        // 4. Extensible malware scan check
        ms.Position = 0;
        var scan = await malwareScanner.ScanAsync(ms, cleanName, cancellationToken).ConfigureAwait(false);
        if (scan.Status == MalwareScanStatus.Quarantined)
        {
            return new UploadWorkspaceFileResponse(false, false, false, null, null, "MALWARE_QUARANTINED", scan.Detail);
        }

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        // 5. Check existing file record for incremental no-op or revision conflict
        var existingFile = await db.CloudWorkspaceFiles
            .FirstOrDefaultAsync(f => f.CloudWorkspaceId == ws.Id && f.CloudAccountId == cloudAccountId && f.StableItemId == request.StableItemId, cancellationToken)
            .ConfigureAwait(false);

        if (existingFile is not null && !existingFile.IsDeleted &&
            string.Equals(existingFile.ContentSha256, actualSha, StringComparison.OrdinalIgnoreCase))
        {
            return new UploadWorkspaceFileResponse(true, false, true, MapFile(existingFile), null, null, null);
        }

        // Server-controlled object key scoped STRICTLY to this CloudAccountId (prevents cross-account dedup leakage!)
        var objectKey = $"acct/{cloudAccountId:N}/obj/{actualSha}";
        var alreadyExistsInAccount = await db.CloudWorkspaceFiles.AsNoTracking()
            .AnyAsync(f => f.CloudAccountId == cloudAccountId && f.CurrentObjectKey == objectKey && !f.IsDeleted, cancellationToken)
            .ConfigureAwait(false);

        if (existingFile is not null && request.BaseRevision < existingFile.CurrentRevision)
        {
            // Preserve conflicting upload in object storage so researcher never loses work!
            var conflictKey = $"acct/{cloudAccountId:N}/conflicts/{Guid.NewGuid():N}_{actualSha}";
            ms.Position = 0;
            await objectStorage.PutObjectAsync(conflictKey, ms, cancellationToken).ConfigureAwait(false);

            var conflict = new SyncConflictRecord
            {
                Id = Guid.NewGuid(),
                CloudWorkspaceId = ws.Id,
                CloudAccountId = cloudAccountId,
                StableItemId = request.StableItemId,
                ItemLabel = cleanName,
                LocalRevision = request.BaseRevision,
                CloudRevision = existingFile.CurrentRevision,
                LocalPreview = $"Local upload ({actualSize:N0} bytes, SHA {actualSha[..12]}…)",
                CloudPreview = $"Cloud revision {existingFile.CurrentRevision} ({existingFile.SizeBytes:N0} bytes, SHA {existingFile.ContentSha256[..12]}…)",
                LocalObjectKey = conflictKey,
                CloudObjectKey = existingFile.CurrentObjectKey,
                Resolution = SyncConflictResolution.Unresolved,
                DetectedUtc = utcNow
            };
            db.SyncConflictRecords.Add(conflict);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            return new UploadWorkspaceFileResponse(false, true, false, MapFile(existingFile), MapConflict(conflict), "SYNC_CONFLICT",
                $"File \"{cleanName}\" has a newer cloud revision ({existingFile.CurrentRevision}). Resolve conflict safely.");
        }

        // 6. Transactional DB-backed quota reservation before writing object storage!
        var bytesToReserve = alreadyExistsInAccount ? 0 : actualSize;
        var resKey = string.IsNullOrWhiteSpace(request.ReservationKey) ? $"up:{ws.Id:N}:{request.StableItemId:N}:{Guid.NewGuid():N}" : request.ReservationKey.Trim();
        var reservation = await quotaService.ReserveBytesAsync(cloudAccountId, resKey, bytesToReserve, cancellationToken).ConfigureAwait(false);
        if (!reservation.Allowed)
        {
            return new UploadWorkspaceFileResponse(false, false, false, null, null, reservation.ErrorCode, reservation.ErrorMessage);
        }

        try
        {
            if (!alreadyExistsInAccount || !await objectStorage.ExistsAsync(objectKey, cancellationToken).ConfigureAwait(false))
            {
                ms.Position = 0;
                await objectStorage.PutObjectAsync(objectKey, ms, cancellationToken).ConfigureAwait(false);
            }

            long retainedRevDelta = 0;
            if (existingFile is null)
            {
                existingFile = new CloudWorkspaceFile
                {
                    Id = Guid.NewGuid(),
                    CloudWorkspaceId = ws.Id,
                    CloudAccountId = cloudAccountId,
                    StableItemId = request.StableItemId,
                    Category = request.Category,
                    RelativeLogicalName = cleanName,
                    MimeType = string.IsNullOrWhiteSpace(request.MimeType) ? "application/octet-stream" : request.MimeType.Trim(),
                    CurrentRevision = 1,
                    CurrentObjectKey = objectKey,
                    ContentSha256 = actualSha,
                    SizeBytes = actualSize,
                    ScanStatus = scan.Status,
                    LastUpdatedByDeviceId = deviceConnectionId,
                    CreatedUtc = utcNow,
                    UpdatedUtc = utcNow
                };
                db.CloudWorkspaceFiles.Add(existingFile);
            }
            else
            {
                // Retain previous revision metadata
                db.CloudFileRevisions.Add(new CloudFileRevision
                {
                    Id = Guid.NewGuid(),
                    CloudWorkspaceFileId = existingFile.Id,
                    CloudAccountId = cloudAccountId,
                    RevisionNumber = existingFile.CurrentRevision,
                    ObjectKey = existingFile.CurrentObjectKey,
                    ContentSha256 = existingFile.ContentSha256,
                    SizeBytes = existingFile.SizeBytes,
                    CreatedByDeviceId = existingFile.LastUpdatedByDeviceId,
                    CreatedUtc = existingFile.UpdatedUtc
                });
                retainedRevDelta = existingFile.SizeBytes;

                existingFile.RelativeLogicalName = cleanName;
                existingFile.CurrentRevision++;
                existingFile.CurrentObjectKey = objectKey;
                existingFile.ContentSha256 = actualSha;
                existingFile.SizeBytes = actualSize;
                existingFile.ScanStatus = scan.Status;
                existingFile.IsDeleted = false;
                existingFile.DeletedUtc = null;
                existingFile.LastUpdatedByDeviceId = deviceConnectionId;
                existingFile.UpdatedUtc = utcNow;
            }

            ws.UpdatedUtc = utcNow;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await quotaService.CommitReservationAsync(cloudAccountId, reservation.ReservationId, bytesToReserve, isBackup: false, retainedRevDelta, cancellationToken).ConfigureAwait(false);

            return new UploadWorkspaceFileResponse(true, false, alreadyExistsInAccount, MapFile(existingFile), null, null, null);
        }
        catch (Exception ex)
        {
            await quotaService.ReleaseReservationAsync(cloudAccountId, reservation.ReservationId, CancellationToken.None).ConfigureAwait(false);
            logger.LogWarning(ex, "Cloud file upload failed for account {AccountId}; quota reservation released.", cloudAccountId);
            throw;
        }
    }

    public async Task<(Stream Content, string FileName, string MimeType, string Sha256)?> DownloadFileAsync(
        Guid cloudAccountId, Guid cloudWorkspaceId, Guid stableItemId, CancellationToken cancellationToken = default)
    {
        if (!await quotaService.CanDownloadDuringActiveOrGraceAsync(cloudAccountId, cancellationToken).ConfigureAwait(false))
        {
            throw new UnauthorizedAccessException("Cloud download is not permitted for this account.");
        }

        var file = await db.CloudWorkspaceFiles.AsNoTracking()
            .FirstOrDefaultAsync(f => f.CloudWorkspaceId == cloudWorkspaceId && f.CloudAccountId == cloudAccountId && f.StableItemId == stableItemId && !f.IsDeleted, cancellationToken)
            .ConfigureAwait(false);
        if (file is null) return null;

        var stream = await objectStorage.OpenReadAsync(file.CurrentObjectKey, cancellationToken).ConfigureAwait(false);
        return stream is null ? null : (stream, file.RelativeLogicalName, file.MimeType, file.ContentSha256);
    }

    public async Task<bool> DeleteFileTombstoneAsync(Guid cloudAccountId, Guid? deviceConnectionId, Guid cloudWorkspaceId, Guid stableItemId, CancellationToken cancellationToken = default)
    {
        var file = await db.CloudWorkspaceFiles
            .FirstOrDefaultAsync(f => f.CloudWorkspaceId == cloudWorkspaceId && f.CloudAccountId == cloudAccountId && f.StableItemId == stableItemId, cancellationToken)
            .ConfigureAwait(false);
        if (file is null || file.IsDeleted) return false;

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        file.IsDeleted = true;
        file.DeletedUtc = utcNow;
        file.CurrentRevision++;
        file.LastUpdatedByDeviceId = deviceConnectionId;
        file.UpdatedUtc = utcNow;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        await quotaService.RecordDeletionReclaimedBytesAsync(cloudAccountId, file.SizeBytes, 0, cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<IReadOnlyList<SyncConflictDto>> ListConflictsAsync(Guid cloudAccountId, Guid cloudWorkspaceId, CancellationToken cancellationToken = default)
    {
        var list = await db.SyncConflictRecords.AsNoTracking()
            .Where(c => c.CloudAccountId == cloudAccountId && c.CloudWorkspaceId == cloudWorkspaceId)
            .OrderByDescending(c => c.DetectedUtc)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return list.Select(MapConflict).ToList();
    }

    public async Task<SyncConflictDto?> ResolveConflictAsync(Guid cloudAccountId, Guid conflictId, ResolveConflictRequest request, CancellationToken cancellationToken = default)
    {
        var conflict = await db.SyncConflictRecords
            .FirstOrDefaultAsync(c => c.Id == conflictId && c.CloudAccountId == cloudAccountId, cancellationToken)
            .ConfigureAwait(false);
        if (conflict is null) return null;

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        if (request.Resolution == SyncConflictResolution.KeepLocal && !string.IsNullOrWhiteSpace(request.MergedMetadataJson))
        {
            var ws = await db.CloudWorkspaces.FirstOrDefaultAsync(w => w.Id == conflict.CloudWorkspaceId && w.CloudAccountId == cloudAccountId, cancellationToken).ConfigureAwait(false);
            if (ws is not null)
            {
                ws.MetadataJson = request.MergedMetadataJson;
                ws.MetadataSha256 = Sha256Hex(Encoding.UTF8.GetBytes(request.MergedMetadataJson));
                ws.Revision++;
                ws.UpdatedUtc = utcNow;
            }
        }
        else if (request.Resolution == SyncConflictResolution.KeepBoth && !string.IsNullOrWhiteSpace(conflict.LocalObjectKey))
        {
            // Keep both: create a sibling copy preserving the conflicting file without overwriting cloud file!
            var origFile = await db.CloudWorkspaceFiles.AsNoTracking()
                .FirstOrDefaultAsync(f => f.CloudWorkspaceId == conflict.CloudWorkspaceId && f.StableItemId == conflict.StableItemId, cancellationToken)
                .ConfigureAwait(false);
            if (origFile is not null)
            {
                var ext = Path.GetExtension(origFile.RelativeLogicalName);
                var stem = Path.GetFileNameWithoutExtension(origFile.RelativeLogicalName);
                db.CloudWorkspaceFiles.Add(new CloudWorkspaceFile
                {
                    Id = Guid.NewGuid(),
                    CloudWorkspaceId = conflict.CloudWorkspaceId,
                    CloudAccountId = cloudAccountId,
                    StableItemId = Guid.NewGuid(),
                    Category = origFile.Category,
                    RelativeLogicalName = $"{stem}_conflict_{utcNow:yyyyMMddHHmmss}{ext}",
                    MimeType = origFile.MimeType,
                    CurrentRevision = 1,
                    CurrentObjectKey = conflict.LocalObjectKey,
                    ContentSha256 = Sha256Hex(Encoding.UTF8.GetBytes(conflict.LocalObjectKey)),
                    SizeBytes = origFile.SizeBytes,
                    ScanStatus = MalwareScanStatus.NotConfigured,
                    CreatedUtc = utcNow,
                    UpdatedUtc = utcNow
                });
            }
        }

        conflict.Resolution = request.Resolution;
        conflict.ResolvedUtc = utcNow;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return MapConflict(conflict);
    }

    public async Task<CloudBackupDto> CreateBackupAsync(Guid cloudAccountId, Guid cloudWorkspaceId, CancellationToken cancellationToken = default)
    {
        var ws = await db.CloudWorkspaces.AsNoTracking()
            .Include(w => w.Files)
            .FirstOrDefaultAsync(w => w.Id == cloudWorkspaceId && w.CloudAccountId == cloudAccountId && !w.IsDeleted, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Cloud workspace not found for this account.");

        var quota = await quotaService.GetQuotaAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);
        if (!quota.CloudStorageEnabled)
        {
            throw new InvalidOperationException(quota.StatusNotice);
        }

        var activeFiles = ws.Files.Where(f => !f.IsDeleted).ToList();
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var backupId = Guid.NewGuid();

        using var archiveMs = new MemoryStream();
        var manifestEntries = new List<BackupManifestEntry>();

        using (var zip = new ZipArchive(archiveMs, ZipArchiveMode.Create, leaveOpen: true))
        {
            // 1. Store workspace metadata JSON (never credentials, tokens, or SQLite DB)
            var metaEntry = zip.CreateEntry("workspace-metadata.json", CompressionLevel.Optimal);
            await using (var s = metaEntry.Open())
            await using (var sw = new StreamWriter(s, Encoding.UTF8))
            {
                await sw.WriteAsync(ws.MetadataJson).ConfigureAwait(false);
            }

            // 2. Store every active eligible workspace file
            foreach (var f in activeFiles)
            {
                await using var fileStream = await objectStorage.OpenReadAsync(f.CurrentObjectKey, cancellationToken).ConfigureAwait(false);
                if (fileStream is null) continue;

                var entryName = $"files/{f.StableItemId:N}_{Path.GetFileName(f.RelativeLogicalName)}";
                var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
                await using (var es = entry.Open())
                {
                    await fileStream.CopyToAsync(es, cancellationToken).ConfigureAwait(false);
                }

                manifestEntries.Add(new BackupManifestEntry(f.StableItemId, f.RelativeLogicalName, f.Category.ToString(), f.MimeType, f.SizeBytes, f.ContentSha256, entryName));
            }

            var manifest = new BackupManifest("1.0", backupId, ws.Id, ws.Title, ws.ShortDescription, ws.ResearchMode, utcNow, manifestEntries);
            var manifestJson = JsonSerializer.Serialize(manifest, JsonOpts);
            var manifestEntry = zip.CreateEntry("manifest.json", CompressionLevel.Optimal);
            await using (var msStream = manifestEntry.Open())
            await using (var sw = new StreamWriter(msStream, Encoding.UTF8))
            {
                await sw.WriteAsync(manifestJson).ConfigureAwait(false);
            }
        }

        var archiveBytes = archiveMs.ToArray();
        var manifestObj = new BackupManifest("1.0", backupId, ws.Id, ws.Title, ws.ShortDescription, ws.ResearchMode, utcNow, manifestEntries);
        var manifestPayload = JsonSerializer.Serialize(manifestObj, JsonOpts);
        var manifestSha = Sha256Hex(Encoding.UTF8.GetBytes(manifestPayload));
        var archiveSha = Sha256Hex(archiveBytes);

        // Reserve backup storage quota transactionally
        var res = await quotaService.ReserveBytesAsync(cloudAccountId, $"bkp:{backupId:N}", archiveBytes.LongLength, cancellationToken).ConfigureAwait(false);
        if (!res.Allowed)
        {
            throw new InvalidOperationException(res.ErrorMessage ?? "Insufficient cloud storage quota for backup.");
        }

        var archiveKey = $"acct/{cloudAccountId:N}/backups/{backupId:N}.zip";
        try
        {
            archiveMs.Position = 0;
            await objectStorage.PutObjectAsync(archiveKey, archiveMs, cancellationToken).ConfigureAwait(false);

            var retentionDays = quota.PlanTier == CloudPlanTier.Platinum
                ? options.Value.PlatinumBackupRetentionDays
                : options.Value.CompanionBackupRetentionDays;

            var record = new CloudBackupRecord
            {
                Id = backupId,
                CloudWorkspaceId = ws.Id,
                CloudAccountId = cloudAccountId,
                SchemaVersion = "1.0",
                WorkspaceTitleSnapshot = ws.Title,
                Status = CloudBackupStatus.Completed,
                ManifestJson = manifestPayload,
                ManifestSha256 = manifestSha,
                ArchiveObjectKey = archiveKey,
                ArchiveSha256 = archiveSha,
                TotalSizeBytes = archiveBytes.LongLength,
                FileCount = manifestEntries.Count,
                RetentionDays = retentionDays,
                ExpiresUtc = utcNow.AddDays(retentionDays),
                CreatedUtc = utcNow
            };
            db.CloudBackupRecords.Add(record);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await quotaService.CommitReservationAsync(cloudAccountId, res.ReservationId, archiveBytes.LongLength, isBackup: true, 0, cancellationToken).ConfigureAwait(false);

            return MapBackup(record);
        }
        catch
        {
            await quotaService.ReleaseReservationAsync(cloudAccountId, res.ReservationId, CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<IReadOnlyList<CloudBackupDto>> ListBackupsAsync(Guid cloudAccountId, Guid? cloudWorkspaceId = null, CancellationToken cancellationToken = default)
    {
        var q = db.CloudBackupRecords.AsNoTracking().Where(b => b.CloudAccountId == cloudAccountId);
        if (cloudWorkspaceId.HasValue) q = q.Where(b => b.CloudWorkspaceId == cloudWorkspaceId.Value);
        var list = await q.OrderByDescending(b => b.CreatedUtc).Take(50).ToListAsync(cancellationToken).ConfigureAwait(false);
        return list.Select(MapBackup).ToList();
    }

    public async Task<CloudBackupPreviewDto?> PreviewBackupAsync(Guid cloudAccountId, Guid backupId, CancellationToken cancellationToken = default)
    {
        var b = await db.CloudBackupRecords.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == backupId && x.CloudAccountId == cloudAccountId, cancellationToken)
            .ConfigureAwait(false);
        if (b is null) return null;

        var verified = await VerifyBackupArchiveIntegrityAsync(b, cancellationToken).ConfigureAwait(false);
        var manifest = JsonSerializer.Deserialize<BackupManifest>(b.ManifestJson, JsonOpts);
        var files = manifest?.Files.Select(f => f.RelativeLogicalName).ToList() ?? [];

        return new CloudBackupPreviewDto(
            MapBackup(b),
            verified,
            files,
            verified ? "Backup archive SHA-256 and manifest integrity verified." : "WARNING: Backup archive integrity verification failed!");
    }

    public async Task<(Stream Content, string FileName, string Sha256)?> DownloadBackupAsync(Guid cloudAccountId, Guid backupId, CancellationToken cancellationToken = default)
    {
        if (!await quotaService.CanDownloadDuringActiveOrGraceAsync(cloudAccountId, cancellationToken).ConfigureAwait(false))
        {
            throw new UnauthorizedAccessException("Backup download is not permitted.");
        }

        var b = await db.CloudBackupRecords.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == backupId && x.CloudAccountId == cloudAccountId, cancellationToken)
            .ConfigureAwait(false);
        if (b is null) return null;

        var stream = await objectStorage.OpenReadAsync(b.ArchiveObjectKey, cancellationToken).ConfigureAwait(false);
        return stream is null ? null : (stream, $"skilite-backup-{b.Id:N}.zip", b.ArchiveSha256);
    }

    public async Task<CloudWorkspaceSummaryDto> RestoreAsNewWorkspaceAsync(Guid cloudAccountId, Guid backupId, string? newTitleOverride = null, CancellationToken cancellationToken = default)
    {
        var b = await db.CloudBackupRecords.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == backupId && x.CloudAccountId == cloudAccountId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Backup not found for this account.");

        if (!await VerifyBackupArchiveIntegrityAsync(b, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("Backup integrity check failed; restoration aborted to protect workspace data.");
        }

        var manifest = JsonSerializer.Deserialize<BackupManifest>(b.ManifestJson, JsonOpts)
            ?? throw new InvalidOperationException("Backup manifest could not be parsed.");

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var metadataJson = await ReadMetadataFromBackupAsync(b, cancellationToken).ConfigureAwait(false);
        var restoredWs = new CloudWorkspaceRecord
        {
            Id = Guid.NewGuid(),
            CloudAccountId = cloudAccountId,
            OriginLocalWorkspaceId = Guid.NewGuid(),
            Title = string.IsNullOrWhiteSpace(newTitleOverride) ? $"{manifest.WorkspaceTitle} (Restored {utcNow:yyyy-MM-dd})" : newTitleOverride.Trim(),
            ShortDescription = manifest.ShortDescription,
            ResearchMode = manifest.ResearchMode,
            Revision = 1,
            MetadataJson = metadataJson,
            MetadataSha256 = Sha256Hex(Encoding.UTF8.GetBytes(metadataJson)),
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        };
        db.CloudWorkspaces.Add(restoredWs);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return MapWorkspace(restoredWs, 0);
    }

    public async Task<CloudWorkspaceSummaryDto> RestoreIntoExistingWorkspaceAsync(Guid cloudAccountId, Guid backupId, bool confirmedSafetyBackup, CancellationToken cancellationToken = default)
    {
        if (!confirmedSafetyBackup)
        {
            throw new InvalidOperationException("Restoring into an existing workspace requires explicit confirmation and an automatic safety backup.");
        }

        var b = await db.CloudBackupRecords.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == backupId && x.CloudAccountId == cloudAccountId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Backup not found for this account.");

        if (!await VerifyBackupArchiveIntegrityAsync(b, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("Backup integrity check failed; restoration aborted.");
        }

        // Create an automatic safety backup of the current workspace before overwriting!
        await CreateBackupAsync(cloudAccountId, b.CloudWorkspaceId, cancellationToken).ConfigureAwait(false);

        var ws = await db.CloudWorkspaces.Include(w => w.Files)
            .FirstAsync(w => w.Id == b.CloudWorkspaceId && w.CloudAccountId == cloudAccountId, cancellationToken)
            .ConfigureAwait(false);

        var metadataJson = await ReadMetadataFromBackupAsync(b, cancellationToken).ConfigureAwait(false);
        ws.MetadataJson = metadataJson;
        ws.MetadataSha256 = Sha256Hex(Encoding.UTF8.GetBytes(metadataJson));
        ws.Revision++;
        ws.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return MapWorkspace(ws, 0);
    }

    public async Task<IReadOnlyList<CloudSyncHistoryDto>> GetSyncHistoryAsync(Guid cloudAccountId, CancellationToken cancellationToken = default)
    {
        return await db.CloudSyncOperationLogs.AsNoTracking()
            .Where(l => l.CloudAccountId == cloudAccountId)
            .OrderByDescending(l => l.CompletedUtc)
            .Take(30)
            .Select(l => new CloudSyncHistoryDto(l.Id, l.CloudWorkspaceId, l.Direction, l.UploadedCount, l.DownloadedCount, l.ConflictCount, l.Succeeded, l.ErrorSummary, l.CompletedUtc))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<CloudStorageDashboardDto> GetStorageDashboardAsync(Guid cloudAccountId, CancellationToken cancellationToken = default)
    {
        var quota = await quotaService.GetQuotaAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);
        var workspaces = await ListWorkspacesAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);
        var backups = await ListBackupsAsync(cloudAccountId, null, cancellationToken).ConfigureAwait(false);
        var history = await GetSyncHistoryAsync(cloudAccountId, cancellationToken).ConfigureAwait(false);

        return new CloudStorageDashboardDto(
            quota,
            workspaces,
            backups,
            history,
            malwareScanner.DisclosureMessage,
            "Data in transit uses HTTPS in production; S3-compatible storage supports AES-256 encryption at rest (server-managed, not client end-to-end encryption).");
    }

    private async Task<bool> VerifyBackupArchiveIntegrityAsync(CloudBackupRecord b, CancellationToken ct)
    {
        var manifestShaCheck = Sha256Hex(Encoding.UTF8.GetBytes(b.ManifestJson));
        if (!string.Equals(manifestShaCheck, b.ManifestSha256, StringComparison.OrdinalIgnoreCase)) return false;

        await using var stream = await objectStorage.OpenReadAsync(b.ArchiveObjectKey, ct).ConfigureAwait(false);
        if (stream is null) return false;

        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, ct).ConfigureAwait(false);
        var actualSha = Sha256Hex(ms.ToArray());
        return string.Equals(actualSha, b.ArchiveSha256, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<string> ReadMetadataFromBackupAsync(CloudBackupRecord b, CancellationToken ct)
    {
        await using var stream = await objectStorage.OpenReadAsync(b.ArchiveObjectKey, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Backup archive missing from object storage.");

        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        long totalExtracted = 0;
        foreach (var e in zip.Entries)
        {
            totalExtracted += e.Length;
            if (totalExtracted > options.Value.MaxArchiveExtractionBytes)
            {
                throw new InvalidOperationException("Backup archive exceeds safe extraction size limit.");
            }
        }

        var metaEntry = zip.GetEntry("workspace-metadata.json");
        if (metaEntry is null) return "{}";
        await using var es = metaEntry.Open();
        using var sr = new StreamReader(es, Encoding.UTF8);
        return await sr.ReadToEndAsync(ct).ConfigureAwait(false);
    }

    private (bool Valid, string CleanName, string? Error) ValidateSafeLogicalName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return (false, string.Empty, "File name is required.");
        }

        var normalized = rawName.Replace('\\', '/').Trim();
        if (normalized.Contains("..", StringComparison.Ordinal) ||
            normalized.StartsWith('/') ||
            normalized.Contains(':', StringComparison.Ordinal) ||
            normalized.Any(char.IsControl))
        {
            return (false, string.Empty, "File path contains disallowed traversal or control characters.");
        }

        var ext = Path.GetExtension(normalized);
        if (string.IsNullOrWhiteSpace(ext) || !options.Value.AllowedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
        {
            return (false, string.Empty, $"File extension \"{ext}\" is not allowed for cloud research storage.");
        }

        return (true, normalized, null);
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    private static CloudWorkspaceSummaryDto MapWorkspace(CloudWorkspaceRecord w, int unresolvedConflicts) => new(
        w.Id, w.OriginLocalWorkspaceId, w.Title, w.ShortDescription, w.ResearchMode,
        w.Revision, w.MetadataSha256,
        w.Files.Count(f => !f.IsDeleted),
        w.Files.Where(f => !f.IsDeleted).Sum(f => f.SizeBytes),
        unresolvedConflicts, w.IsDeleted, w.UpdatedUtc);

    private static CloudWorkspaceFileDto MapFile(CloudWorkspaceFile f) => new(
        f.Id, f.CloudWorkspaceId, f.StableItemId, f.Category, f.RelativeLogicalName, f.MimeType,
        f.CurrentRevision, f.ContentSha256, f.SizeBytes, f.ScanStatus, f.IsDeleted, f.UpdatedUtc);

    private static SyncConflictDto MapConflict(SyncConflictRecord c) => new(
        c.Id, c.CloudWorkspaceId, c.StableItemId, c.ItemLabel, c.LocalRevision, c.CloudRevision,
        c.LocalPreview, c.CloudPreview, c.Resolution, c.DetectedUtc, c.ResolvedUtc);

    private static CloudBackupDto MapBackup(CloudBackupRecord b) => new(
        b.Id, b.CloudWorkspaceId, b.SchemaVersion, b.WorkspaceTitleSnapshot, b.Status,
        b.ManifestSha256, b.ArchiveSha256, b.TotalSizeBytes, b.FileCount, b.RetentionDays, b.ExpiresUtc, b.CreatedUtc);

    private sealed record BackupManifestEntry(Guid StableItemId, string RelativeLogicalName, string Category, string MimeType, long SizeBytes, string Sha256, string ArchiveEntryPath);
    private sealed record BackupManifest(string SchemaVersion, Guid BackupId, Guid CloudWorkspaceId, string WorkspaceTitle, string? ShortDescription, string ResearchMode, DateTime CreatedUtc, List<BackupManifestEntry> Files);
}
