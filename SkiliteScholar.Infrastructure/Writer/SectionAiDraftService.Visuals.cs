using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Writer;

namespace SkiliteScholar.Infrastructure.Writer;

public sealed partial class SectionAiDraftService
{
    private sealed record VisualTransmission(byte[]? Bytes, string? MimeType, bool Excluded = false);

    private async Task<VisualTransmission> ReadVisualTransmissionAsync(Guid workspaceId, Guid owner,
        DraftVisualAttachmentDto visual, CancellationToken ct)
    {
        if (visualWorkspaceStorage is null) throw new InvalidOperationException("Managed visual storage is unavailable.");
        if (visual.WorkspaceId != workspaceId) throw new UnauthorizedAccessException("Visual evidence belongs to another workspace.");
        var root = visualWorkspaceStorage.GetWorkspaceRootPath(owner, workspaceId);
        var original = await VisualAssetSafety.ReadVerifiedAsync(root, visual, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var evidence = await db.ProjectEvidenceItems.AsNoTracking().FirstOrDefaultAsync(e => e.WorkspaceId == workspaceId
            && e.ContentHash == visual.ContentSha256, ct).ConfigureAwait(false);
        if (evidence is not null && (!evidence.IncludeInAiContext || evidence.ContainsLikelySecrets ||
            evidence.LifecycleStatus != SkiliteScholar.Domain.Sources.SourceLifecycleStatus.Active))
            return new(null, null, Excluded: true);
        if (visual.MimeType is "image/png" or "image/jpeg" or "image/webp") return new(original, visual.MimeType);
        var metadata = VisualAttachmentService.ReadVisualMetadata(evidence?.VisualMetadataJson);
        if (metadata?.ExportRepresentationRelativePath is null || metadata.ExportRepresentationSha256 is null) return new(null, null);
        var full = SkiliteScholar.Infrastructure.Caching.DiskCachePathValidator.ValidatePathWithinRoot(root,
            Path.Combine(root, metadata.ExportRepresentationRelativePath));
        var representation = visual with { RelativeWorkspacePath = metadata.ExportRepresentationRelativePath, FullLocalPath = full,
            FileName = "derived.png", MimeType = "image/png", ContentSha256 = metadata.ExportRepresentationSha256,
            SizeBytes = new FileInfo(full).Length, WidthPx = metadata.ExportWidthPx, HeightPx = metadata.ExportHeightPx };
        return new(await VisualAssetSafety.ReadVerifiedAsync(root, representation, ct).ConfigureAwait(false), "image/png");
    }

    private static string VisualContextRevision(string contextHash, IReadOnlyList<DraftVisualAttachmentDto>? visuals)
    {
        if (visuals is not { Count: > 0 }) return contextHash;
        var metadata = visuals.Select(v => new { v.AttachmentId, v.ContentSha256, v.Classification, v.EvidenceStatus,
            v.UsageMode, v.Title, v.Description, v.FigureCaption, v.SourceAttribution, v.OriginalSourceEvidenceId }).ToArray();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(contextHash + JsonSerializer.Serialize(metadata))));
    }
}
