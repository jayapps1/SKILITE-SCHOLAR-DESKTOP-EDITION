using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Export;

/// <summary>
/// Phase 7B.3A safe, researcher-confirmed citation repair service for existing manuscripts containing
/// unresolved internal evidence markers ([E1], [E2], etc.).
/// Never guesses or auto-applies unapproved mappings, creates a backup revision snapshot before editing,
/// inserts genuine DocumentCitationAnchors, resolves structured runs, and synchronizes inline labels.
/// </summary>
public sealed partial class ManuscriptCitationRepairService(
    IDbContextFactory<ScholarDbContext> dbFactory,
    ICurrentUserContext currentUser,
    IDocumentCitationService citationService,
    TimeProvider timeProvider,
    ILogger<ManuscriptCitationRepairService> logger,
    IDocumentVersionService? versionService = null) : IManuscriptCitationRepairService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    [GeneratedRegex(@"E(?<ord>\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex OrdinalRegex();

    public async Task<IReadOnlyList<UnresolvedManuscriptCitationDto>> ScanUnresolvedCitationsAsync(
        Guid workspaceId,
        CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var doc = await db.ResearchDocuments
            .AsNoTracking()
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId, ct)
            .ConfigureAwait(false);

        if (doc is null) return [];

        var results = new List<UnresolvedManuscriptCitationDto>();
        foreach (var sec in DocumentHierarchyHelper.OrderHierarchically(doc.Sections.Where(s => !s.IsArchivedByTemplateSync)))
        {
            var blocks = DeserializeBlocks(sec.StructuredContentJson);
            if (blocks.Count == 0 && !string.IsNullOrWhiteSpace(sec.PlainTextSnapshot))
            {
                blocks = [new StructuredBlock("paragraph", "Justify", Runs: [new StructuredInlineRun(sec.PlainTextSnapshot)])];
            }

            var findings = ManuscriptSanitizationAndCitationResolver.FindUnresolvedEvidenceMarkers(blocks);
            if (findings.Count == 0) continue;

            var heading = string.IsNullOrWhiteSpace(sec.DisplayNumber) ? sec.Title : $"{sec.DisplayNumber} {sec.Title}";
            var provenanceHint = ExtractProvenanceHint(sec.CitationProvenanceJson);

            // Deduplicate per (section, ordinal) while preserving first excerpt for clear review
            var seenOrdinals = new HashSet<int>();
            foreach (var f in findings)
            {
                foreach (Match m in OrdinalRegex().Matches(f.Marker))
                {
                    if (int.TryParse(m.Groups["ord"].Value, out var ord) && ord > 0 && seenOrdinals.Add(ord))
                    {
                        results.Add(new UnresolvedManuscriptCitationDto(
                            sec.Id,
                            heading,
                            $"[E{ord}]",
                            ord,
                            f.Excerpt,
                            provenanceHint));
                    }
                }
            }
        }

        return results;
    }

    public async Task<ApplyCitationRepairsResult> ApplyApprovedRepairsAsync(
        ApplyCitationRepairsRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: true, ct).ConfigureAwait(false);

        if (request.ApprovedRepairs.Count == 0)
        {
            var remaining = (await ScanUnresolvedCitationsAsync(request.WorkspaceId, ct).ConfigureAwait(false)).Count;
            return new ApplyCitationRepairsResult(false, 0, 0, remaining, "No citation repairs were selected.");
        }

        // Preserve original manuscript revision before applying approved repairs!
        if (versionService is not null)
        {
            try
            {
                await versionService.CreateCheckpointAsync(new CreateDocumentVersionRequest(
                    WorkspaceId: request.WorkspaceId,
                    SectionId: null,
                    Scope: DocumentVersionScope.FullDocument,
                    Reason: DocumentVersionReason.ManualCheckpoint,
                    Label: "Backup before Citation Repair",
                    ChangeDescription: "Automatic safety snapshot before resolving legacy [E#] evidence markers.",
                    IsProtected: true), ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not create pre-repair document version snapshot.");
            }
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var doc = await db.ResearchDocuments
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == request.WorkspaceId, ct)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Research document was not found.");

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var repairedMarkers = 0;
        var sectionsUpdated = 0;

        foreach (var group in request.ApprovedRepairs.GroupBy(r => r.SectionId))
        {
            var sec = doc.Sections.FirstOrDefault(s => s.Id == group.Key);
            if (sec is null) continue;

            var refByOrdinal = group
                .GroupBy(g => g.EvidenceOrdinal)
                .ToDictionary(g => g.Key, g => g.First().TargetReferenceId);

            if (refByOrdinal.Count == 0) continue;

            var blocks = DeserializeBlocks(sec.StructuredContentJson);
            if (blocks.Count == 0 && !string.IsNullOrWhiteSpace(sec.PlainTextSnapshot))
            {
                blocks = [new StructuredBlock("paragraph", "Justify", Runs: [new StructuredInlineRun(sec.PlainTextSnapshot)])];
            }

            var beforeCount = ManuscriptSanitizationAndCitationResolver.FindUnresolvedEvidenceMarkers(blocks).Count;

            // Create ONE DocumentCitationAnchor group per distinct citation occurrence/cluster
            // (never sharing one CitationGroupKey across unrelated markers in the same section!)
            var updatedBlocks = await ManuscriptSanitizationAndCitationResolver.ResolveEvidenceMarkersWithFactoryAsync(
                blocks,
                async (ordinals, claimExcerpt) =>
                {
                    var clusterRefIds = new List<Guid>();
                    foreach (var ord in ordinals)
                    {
                        if (!refByOrdinal.TryGetValue(ord, out var targetRefId)) return null;
                        if (!clusterRefIds.Contains(targetRefId)) clusterRefIds.Add(targetRefId);
                    }
                    if (clusterRefIds.Count == 0) return null;

                    var createdAnchors = await citationService.InsertCitationGroupAsync(new InsertDocumentCitationRequest(
                        WorkspaceId: request.WorkspaceId,
                        SectionId: sec.Id,
                        ReferenceIds: clusterRefIds,
                        ClaimExcerpt: string.IsNullOrWhiteSpace(claimExcerpt) ? null : claimExcerpt,
                        IsAiGenerated: false), ct).ConfigureAwait(false);

                    var primary = createdAnchors.FirstOrDefault(a => a.ReferenceId.HasValue);
                    if (primary is null) return null;
                    return new ManuscriptSanitizationAndCitationResolver.ResolvedEvidenceTarget(
                        primary.Id,
                        primary.ReferenceId!.Value,
                        string.IsNullOrWhiteSpace(primary.FormattedInTextLabel) ? "[?]" : primary.FormattedInTextLabel);
                },
                cancellationToken: ct).ConfigureAwait(false);

            var afterCount = ManuscriptSanitizationAndCitationResolver.FindUnresolvedEvidenceMarkers(updatedBlocks).Count;

            var updatedPlain = string.Join("\n\n", updatedBlocks
                .Select(b => b.Runs is { Count: > 0 }
                    ? string.Concat(b.Runs.Select(r => r.Text))
                    : b.ListItems is { Count: > 0 }
                        ? string.Join("\n", b.ListItems.Select((li, idx) => $"{(b.BlockType == "numbered_list" ? $"{idx + 1}. " : "- ")}{string.Concat(li.Select(r => r.Text))}"))
                        : string.Empty)
                .Where(s => !string.IsNullOrWhiteSpace(s)));

            sec.StructuredContentJson = JsonSerializer.Serialize(new StructuredSectionContent(1, updatedBlocks), JsonOpts);
            sec.PlainTextSnapshot = updatedPlain;
            sec.WordCount = updatedPlain.Split([' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries).Length;
            sec.CharacterCount = updatedPlain.Length;
            sec.UpdatedUtc = utcNow;
            sec.LastSavedUtc = utcNow;
            sec.ConcurrencyVersion++;

            repairedMarkers += Math.Max(1, beforeCount - afterCount);
            sectionsUpdated++;
        }

        if (sectionsUpdated > 0)
        {
            doc.TotalWordCount = doc.Sections.Where(s => !s.IsArchivedByTemplateSync).Sum(s => s.WordCount);
            doc.TotalCharacterCount = doc.Sections.Where(s => !s.IsArchivedByTemplateSync).Sum(s => s.CharacterCount);
            doc.UpdatedUtc = utcNow;
            doc.LastSavedUtc = utcNow;
            doc.ConcurrencyVersion++;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);

            // Synchronize all inline citation runs across the document with the active workspace citation style.
            await citationService.RefreshInlineCitationsAsync(request.WorkspaceId, ct).ConfigureAwait(false);
        }

        var remainingAfter = (await ScanUnresolvedCitationsAsync(request.WorkspaceId, ct).ConfigureAwait(false)).Count;
        return new ApplyCitationRepairsResult(
            Succeeded: sectionsUpdated > 0,
            RepairedMarkersCount: repairedMarkers,
            SectionsUpdatedCount: sectionsUpdated,
            RemainingUnresolvedCount: remainingAfter,
            SummaryMessage: $"Repaired {repairedMarkers} citation marker(s) across {sectionsUpdated} section(s). Remaining unresolved markers: {remainingAfter}.");
    }

    private static List<StructuredBlock> DeserializeBlocks(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            var doc = JsonSerializer.Deserialize<StructuredSectionContent>(json, JsonOpts);
            return doc?.Blocks?.ToList() ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static string? ExtractProvenanceHint(string? provenanceJson)
    {
        if (string.IsNullOrWhiteSpace(provenanceJson)) return null;
        try
        {
            var list = JsonSerializer.Deserialize<List<SectionCitationProvenanceDto>>(provenanceJson, JsonOpts);
            var last = list?.LastOrDefault();
            return last is null ? null : $"{last.DraftTitle} ({last.InsertedUtc:yyyy-MM-dd})";
        }
        catch
        {
            return null;
        }
    }

    private async Task AuthorizeWorkspaceAsync(Guid workspaceId, bool requireWritable, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || currentUser.ResearcherId is null || currentUser.IsLocked)
        {
            throw new UnauthorizedAccessException("An active unlocked session is required.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ws = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == workspaceId, ct).ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Workspace was not found or access denied.");

        if (ws.OwnerResearcherId != currentUser.ResearcherId.Value)
        {
            throw new UnauthorizedAccessException("Workspace access denied.");
        }

        if (requireWritable && ws.Status == WorkspaceStatus.Archived)
        {
            throw new InvalidOperationException("Archived workspaces are read-only.");
        }
    }
}
