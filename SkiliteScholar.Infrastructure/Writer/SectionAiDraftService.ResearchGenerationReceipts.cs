using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Domain.Workspaces;

namespace SkiliteScholar.Infrastructure.Writer;

public sealed partial class SectionAiDraftService
{
    private sealed record ComponentGenerationClaim(Guid Id, Guid Actor, SectionAiDraftPreviewDto? Completed);

    /// <summary>Claim before external execution; an ambiguous provider outcome is never automatically submitted again.</summary>
    private async Task<ComponentGenerationClaim> ClaimComponentGenerationAsync(SectionAiDraftRequest request, string researchFingerprint,
        int sectionVersion, Guid? profile, string? model, CancellationToken ct)
    {
        var actor = currentUser.ResearcherId ?? throw new UnauthorizedAccessException();
        var serialized = JsonSerializer.Serialize(new { Request = request with { ResearchGenerationOperationId = null }, researchFingerprint, sectionVersion, profile, model }, JsonOpts);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(serialized)); var hash = Convert.ToHexString(bytes);
        var id = request.ResearchGenerationOperationId ?? new Guid(bytes[..16]);
        if (id == Guid.Empty) throw new ArgumentException("A valid research generation operation is required.");
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !await db.Workspaces.AnyAsync(w => w.Id == request.WorkspaceId && w.OwnerResearcherId == actor && w.Status == WorkspaceStatus.Active, ct).ConfigureAwait(false))
            throw new UnauthorizedAccessException("The unlocked researcher no longer owns this active workspace.");
        var existing = await db.ResearchSynchronizationReceipts.SingleOrDefaultAsync(r => r.Id == id, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            if (existing.OperationPurpose != "ComponentGeneration" || existing.WorkspaceId != request.WorkspaceId || existing.ResearcherId != actor
                || existing.SectionId != request.SectionId || existing.ContentHash != hash)
                throw new InvalidOperationException("This generation operation belongs to different inputs. Review the current context before starting a new request.");
            if (existing.Status != "Completed") throw new InvalidOperationException("This generation is running or its provider outcome is uncertain. Recover the existing draft and review provider usage before explicitly starting another paid request.");
            var preview = JsonSerializer.Deserialize<SectionAiDraftPreviewDto>(existing.PayloadJson, JsonOpts)
                ?? throw new InvalidOperationException("The saved generation needs recovery review; no new provider request was sent.");
            if (currentUser.ResearcherId != actor || currentUser.IsLocked) throw new UnauthorizedAccessException("The researcher changed while recovering generation.");
            return new(id, actor, preview with { ReusedGenerationReceipt = true, CostLabel = "Recovered existing generation; no new AI request. Original usage is retained." });
        }
        db.ResearchSynchronizationReceipts.Add(new ResearchSynchronizationReceipt { Id = id, WorkspaceId = request.WorkspaceId,
            ResearcherId = actor, SectionId = request.SectionId, SectionVersion = sectionVersion, InputFingerprint = researchFingerprint,
            ContentHash = hash, OperationPurpose = "ComponentGeneration", Status = "Generating", CreatedUtc = timeProvider.GetUtcNow().UtcDateTime, UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime });
        if (currentUser.ResearcherId != actor || currentUser.IsLocked) throw new UnauthorizedAccessException("The researcher changed before generation.");
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        if (currentUser.ResearcherId != actor || currentUser.IsLocked) throw new UnauthorizedAccessException("The researcher changed before generation.");
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return new(id, actor, null);
    }

    private async Task<SectionAiDraftPreviewDto> CompleteComponentGenerationAsync(ComponentGenerationClaim? claim, SectionAiDraftPreviewDto preview, CancellationToken ct)
    {
        if (claim is null) return preview;
        if (currentUser.ResearcherId != claim.Actor || currentUser.IsLocked || !currentUser.IsAuthenticated)
            throw new UnauthorizedAccessException("The researcher changed during generation. Recover this draft from the original owned workspace.");
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var receipt = await db.ResearchSynchronizationReceipts.SingleAsync(r => r.Id == claim.Id && r.ResearcherId == claim.Actor && r.WorkspaceId == preview.WorkspaceId, ct).ConfigureAwait(false);
        receipt.PayloadJson = JsonSerializer.Serialize(preview, JsonOpts); receipt.Status = "Completed"; receipt.Version++;
        receipt.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return preview;
    }
}
