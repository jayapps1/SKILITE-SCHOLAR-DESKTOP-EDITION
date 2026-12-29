using System.Text.Json;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Writer;

namespace SkiliteScholar.Application.Citations;

/// <summary>Local current-manuscript usage policy. Stored disconnected identities are retained separately.</summary>
public sealed record CitationInventorySummaryDto(int StoredAnchorRows, int VisibleCitationOccurrences,
    int VisibleWorkOccurrences, int UniqueVisiblePublications, int DisconnectedAnchorRows,
    int LegacyUnclassifiedAnchorRows, int OutsideActiveSectionsAnchorRows, int BibliographyEntries,
    IReadOnlyDictionary<Guid, int> ReferenceWorkOccurrences, long? HistoricalSnapshotAnchorRecords = null,
    int UnreadableHistoricalSnapshots = 0)
{
    public string SummaryText => $"{StoredAnchorRows} stored links; {VisibleCitationOccurrences} visible citations; " +
        $"{VisibleWorkOccurrences} work mentions; {UniqueVisiblePublications} unique visible publications; " +
        $"{DisconnectedAnchorRows} disconnected links; {BibliographyEntries} bibliography entries; " +
        $"{LegacyUnclassifiedAnchorRows} legacy links with unknown visibility; " +
        (HistoricalSnapshotAnchorRecords.HasValue ? $"{HistoricalSnapshotAnchorRecords} link records in saved version snapshots" : "version history not loaded") +
        (UnreadableHistoricalSnapshots > 0 ? $"; {UnreadableHistoricalSnapshots} unreadable version snapshot(s) require review" : "");
}

public static class CurrentCitationInventory
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static IReadOnlyDictionary<Guid, int> CountWorks(IEnumerable<ResearchDocumentSection> sections,
        IReadOnlyList<DocumentCitationAnchor> anchors) => Analyze(sections, anchors).ReferenceWorkOccurrences;

    public static CitationInventorySummaryDto Analyze(IEnumerable<ResearchDocumentSection> sections,
        IReadOnlyList<DocumentCitationAnchor> anchors)
    {
        var activeSections = sections.Where(s => !s.IsArchivedByTemplateSync).ToArray();
        var activeSectionIds = activeSections.Select(s => s.Id).ToHashSet();
        var represented = new HashSet<Guid>();
        var legacy = new HashSet<Guid>();
        var visibleWorks = new HashSet<Guid>();
        var mentions = 0;
        var workMentions = 0;
        var counts = new Dictionary<Guid, int>();
        var anchorsBySection = anchors.ToLookup(a => a.ResearchDocumentSectionId);
        foreach (var section in activeSections)
        {
            var sectionAnchors = anchorsBySection[section.Id].ToArray();
            if (sectionAnchors.Length == 0) continue;
            StructuredSectionContent? content = null;
            try { content = JsonSerializer.Deserialize<StructuredSectionContent>(section.StructuredContentJson, JsonOptions); }
            catch (JsonException) { }
            if (content?.Blocks is null || (content.Blocks.Count == 0 && !section.LastSavedUtc.HasValue))
            {
                // Legacy content has no authoritative structured representation. Keep this fallback explicit.
                foreach (var anchor in sectionAnchors) legacy.Add(anchor.Id);
                foreach (var anchor in sectionAnchors.Where(a => a.ReferenceId.HasValue)) Add(anchor.ReferenceId!.Value);
                continue;
            }
            var byId = sectionAnchors.ToDictionary(a => a.Id);
            var groups = sectionAnchors.GroupBy(GroupKey).ToDictionary(g => g.Key, g => g.ToArray());
            foreach (var block in content.Blocks)
            {
                if (block.Runs is not null) CountSequence(block.Runs);
                foreach (var item in block.ListItems ?? []) CountSequence(item);
                foreach (var row in block.TableRows ?? [])
                    for (var cell = 0; cell < row.Cells.Count; cell++) CountSequence(row.GetCellRuns(cell));
            }
            void CountSequence(IReadOnlyList<StructuredInlineRun> runs)
            {
                string? previousGroup = null;
                foreach (var run in runs)
                {
                    if (run.CitationAnchorId is not Guid id || !byId.TryGetValue(id, out var anchor))
                    {
                        if (!string.IsNullOrWhiteSpace(run.Text) && run.Text.Trim() != ",") previousGroup = null;
                        continue;
                    }
                    var key = GroupKey(anchor);
                    if (previousGroup == key) continue;
                    mentions++;
                    foreach (var member in groups[key]) represented.Add(member.Id);
                    foreach (var reference in groups[key].Where(a => a.ReferenceId.HasValue).Select(a => a.ReferenceId!.Value).Distinct())
                    { Add(reference); workMentions++; visibleWorks.Add(reference); }
                    previousGroup = key;
                }
            }
        }
        return new(anchors.Count, mentions, workMentions, visibleWorks.Count,
            anchors.Count(a => activeSectionIds.Contains(a.ResearchDocumentSectionId) && !represented.Contains(a.Id) && !legacy.Contains(a.Id)),
            legacy.Count, anchors.Count(a => !activeSectionIds.Contains(a.ResearchDocumentSectionId)), counts.Count, counts);

        void Add(Guid reference) => counts[reference] = counts.GetValueOrDefault(reference) + 1;
    }

    private static string GroupKey(DocumentCitationAnchor anchor) =>
        string.IsNullOrWhiteSpace(anchor.CitationGroupKey) ? anchor.Id.ToString("N") : anchor.CitationGroupKey;
}
