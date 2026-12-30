using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Domain.ResearchStarter;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.ResearchStarter;

/// <summary>Lifecycle decisions reuse alignment history; canonical rows and historical relationship GUIDs are never deleted.</summary>
internal static class CanonicalResearchLifecycle
{
    internal const string Method = "Research component lifecycle";
    internal static async Task<HashSet<(AlignmentComponentKind Kind, Guid Id)>> ArchivedAsync(ScholarDbContext db, Guid workspace, CancellationToken ct)
    {
        var rows = await db.ResearchAlignmentEntries.AsNoTracking().Where(e => e.WorkspaceId == workspace && e.Method == Method
            && e.TargetId != null).ToListAsync(ct).ConfigureAwait(false);
        var states = rows.ToDictionary(e => (e.Kind, e.TargetId!.Value), e => e.Status);
        foreach (var entry in db.ResearchAlignmentEntries.Local.Where(e => e.WorkspaceId == workspace && e.Method == Method && e.TargetId.HasValue))
            states[(entry.Kind, entry.TargetId!.Value)] = entry.Status;
        return states.Where(e => e.Value == AlignmentReviewStatus.Superseded).Select(e => e.Key).ToHashSet();
    }

    internal static async Task<ResearchStarterDto> ActiveDtoAsync(ScholarDbContext db, ResearchStarterDto dto, CancellationToken ct)
    {
        var archived = await ArchivedAsync(db, dto.WorkspaceId, ct).ConfigureAwait(false);
        var objectives = dto.Objectives.Where(o => !archived.Contains((AlignmentComponentKind.Objective, o.Id))).ToArray();
        var aim = archived.Contains((AlignmentComponentKind.Aim, dto.Id)) ? null : dto.ResearchAim;
        var missing = dto.Readiness.MissingRequirements.ToList();
        if (objectives.Length == 0 && !missing.Contains("At least one specific research objective.")) missing.Add("At least one specific research objective.");
        if (aim is null && dto.ResearchAim is not null) missing.Add("An active approved research aim.");
        return dto with { ResearchAim = aim, Objectives = objectives, Readiness = new(missing.Count == 0, missing),
            Questions = dto.Questions.Where(q => !archived.Contains((AlignmentComponentKind.Question, q.Id))).ToArray() };
    }

    internal static bool IsArchivedTracked(ScholarDbContext db, AlignmentComponentKind kind, Guid id) =>
        db.ResearchAlignmentEntries.Local.Any(e => e.Method == Method && e.Kind == kind && e.TargetId == id && e.Status == AlignmentReviewStatus.Superseded);

    /// <summary>Read projections may filter a detached graph; mutation/history paths retain every stored identity.</summary>
    internal static async Task FilterDetachedGraphAsync(ScholarDbContext db, Domain.ResearchStarter.ResearchStarter? starter, Guid workspace, CancellationToken ct)
    {
        if (starter is null) return;
        if (db.Entry(starter).State != EntityState.Detached) throw new InvalidOperationException("Active research projections must use a detached canonical graph.");
        var archived = await ArchivedAsync(db, workspace, ct).ConfigureAwait(false);
        foreach (var objective in starter.Objectives.Where(o => archived.Contains((AlignmentComponentKind.Objective, o.Id))).ToArray()) starter.Objectives.Remove(objective);
        foreach (var question in starter.Questions.Where(q => archived.Contains((AlignmentComponentKind.Question, q.Id))).ToArray()) starter.Questions.Remove(question);
        if (archived.Contains((AlignmentComponentKind.Aim, starter.Id))) starter.ResearchAim = null;
    }

    internal static void SetTracked(ScholarDbContext db, Guid workspace, Guid actor, AlignmentComponentKind kind,
        Guid id, string wording, bool archived, DateTime now, string reason)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"lifecycle:{kind}:{id:N}")));
        var entry = db.ResearchAlignmentEntries.Local.SingleOrDefault(e => e.WorkspaceId == workspace && e.ResearcherId == actor && e.DecisionKey == key);
        if (entry is null)
        {
            entry = new() { Id = Guid.NewGuid(), WorkspaceId = workspace, ResearcherId = actor, Kind = kind, TargetId = id,
                DecisionKey = key, Method = Method, CreatedUtc = now };
            db.ResearchAlignmentEntries.Add(entry);
        }
        else if (archived == (entry.Status == AlignmentReviewStatus.Superseded)) return;
        db.ResearchAlignmentRevisions.Add(new() { Id = Guid.NewGuid(), WorkspaceId = workspace, ResearcherId = actor, EntryId = entry.Id,
            Reason = reason, SnapshotJson = JsonSerializer.Serialize(new { Prior = entry, Archived = archived, ComponentId = id, Kind = kind, Wording = wording }), CreatedUtc = now });
        entry.Text = wording; entry.Explanation = reason; entry.Status = archived ? AlignmentReviewStatus.Superseded : AlignmentReviewStatus.Manual;
        entry.DetailsJson = JsonSerializer.Serialize(new AlignmentSuggestion(kind, wording, reason, TargetId: id), ResearchAlignmentService.Json);
        entry.Version++; entry.UpdatedUtc = now;
    }
}
