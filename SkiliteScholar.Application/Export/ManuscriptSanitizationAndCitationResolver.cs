using System.Text;
using System.Text.RegularExpressions;
using SkiliteScholar.Application.Writer;

namespace SkiliteScholar.Application.Export;

/// <summary>
/// Phase 7B.3 deterministic manuscript hygiene, AI commentary separation, duplicate-heading prevention,
/// consecutive list grouping, and generation-specific [E#] -> structured citation anchor resolution.
/// Pure and deterministic so every rule is covered by automated acceptance tests.
/// </summary>
public static partial class ManuscriptSanitizationAndCitationResolver
{
    public sealed record ResolvedEvidenceTarget(Guid AnchorId, Guid ReferenceId, string FormattedInTextLabel);

    public sealed record UnresolvedMarkerFinding(string Marker, string Excerpt);

    [GeneratedRegex(@"\[(?<inner>\s*E\d+(?:\s*[,;]\s*E\d+)*\s*)\]", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex EvidenceGroupRegex();

    [GeneratedRegex(@"E(?<ord>\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex SingleOrdinalRegex();

    [GeneratedRegex(@"^\s*(?:#{1,6}\s*|\*{1,2})?(?:note\s+on\s+evidence\s+use|note\s+on\s+supplied\s+evidence|evidence\s+identifiers?\s+(?:used|supplied)|workspace\s+context\s+note|ai\s+generation\s+note|internal\s+validation\s+note)\s*[:\-—]", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex AiMetaCommentaryParagraphRegex();

    [GeneratedRegex(@"[^\p{L}\p{N}]+", RegexOptions.Compiled)]
    private static partial Regex NonAlphaNumRegex();

    /// <summary>
    /// Separates obvious trailing/standalone AI meta-commentary paragraphs (e.g. "Note on evidence use: ...")
    /// from genuine academic manuscript prose without removing legitimate academic discussions of limitations.
    /// </summary>
    public static (string CleanManuscript, IReadOnlyList<string> ExtractedCommentary) SeparateAiCommentaryFromManuscript(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText)) return (string.Empty, []);

        var paragraphs = rawText
            .Replace("\r\n", "\n")
            .Replace('\r', '\n')
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries);

        var clean = new List<string>();
        var commentary = new List<string>();

        foreach (var rawPara in paragraphs)
        {
            var trimmed = rawPara.Trim();
            if (trimmed.Length == 0) continue;

            if (AiMetaCommentaryParagraphRegex().IsMatch(trimmed))
            {
                commentary.Add(trimmed);
            }
            else
            {
                clean.Add(trimmed);
            }
        }

        return (string.Join("\n\n", clean), commentary);
    }

    /// <summary>
    /// Resolves generation-specific [E1], [E2], [E1, E2] markers inside structured blocks into
    /// structured <see cref="StructuredInlineRun"/> runs carrying <see cref="StructuredInlineRun.CitationAnchorId"/>.
    /// Unmapped markers are NEVER guessed or silently deleted — they remain visible for validation/repair.
    /// </summary>
    public static IReadOnlyList<StructuredBlock> ResolveEvidenceMarkersInBlocks(
        IReadOnlyList<StructuredBlock> blocks,
        IReadOnlyDictionary<int, ResolvedEvidenceTarget> ordinalMap)
    {
        if (blocks.Count == 0 || ordinalMap.Count == 0) return blocks;

        var result = new List<StructuredBlock>(blocks.Count);
        foreach (var block in blocks)
        {
            if (block.Runs is { Count: > 0 })
            {
                result.Add(block with { Runs = ResolveRuns(block.Runs, ordinalMap) });
            }
            else if (block.ListItems is { Count: > 0 })
            {
                var updatedItems = block.ListItems.Select(item => ResolveRuns(item, ordinalMap)).ToList();
                result.Add(block with { ListItems = updatedItems });
            }
            else
            {
                result.Add(block);
            }
        }

        return result;
    }

    private static IReadOnlyList<StructuredInlineRun> ResolveRuns(
        IReadOnlyList<StructuredInlineRun> runs,
        IReadOnlyDictionary<int, ResolvedEvidenceTarget> ordinalMap)
    {
        var output = new List<StructuredInlineRun>();
        foreach (var run in runs)
        {
            if (run.CitationAnchorId.HasValue || string.IsNullOrEmpty(run.Text))
            {
                output.Add(run);
                continue;
            }

            var matches = EvidenceGroupRegex().Matches(run.Text);
            if (matches.Count == 0)
            {
                output.Add(run);
                continue;
            }

            var pos = 0;
            foreach (Match m in matches)
            {
                if (m.Index > pos)
                {
                    output.Add(run with { Text = run.Text[pos..m.Index] });
                }

                var ordinals = SingleOrdinalRegex().Matches(m.Groups["inner"].Value)
                    .Select(om => int.TryParse(om.Groups["ord"].Value, out var o) ? o : -1)
                    .Where(o => o > 0)
                    .ToList();

                var allResolved = ordinals.Count > 0 && ordinals.All(ordinalMap.ContainsKey);
                if (allResolved)
                {
                    // Deduplicate multiple evidence passages pointing to the same canonical reference.
                    var seenRefIds = new HashSet<Guid>();
                    var resolvedTargets = new List<ResolvedEvidenceTarget>();
                    foreach (var ord in ordinals)
                    {
                        var target = ordinalMap[ord];
                        if (seenRefIds.Add(target.ReferenceId))
                        {
                            resolvedTargets.Add(target);
                        }
                    }

                    for (var i = 0; i < resolvedTargets.Count; i++)
                    {
                        if (i > 0) output.Add(new StructuredInlineRun(" "));
                        var t = resolvedTargets[i];
                        output.Add(new StructuredInlineRun(t.FormattedInTextLabel, CitationAnchorId: t.AnchorId));
                    }
                }
                else
                {
                    // Never guess or silently delete unmapped markers!
                    output.Add(run with { Text = m.Value });
                }

                pos = m.Index + m.Length;
            }

            if (pos < run.Text.Length)
            {
                output.Add(run with { Text = run.Text[pos..] });
            }
        }

        return output;
    }

    /// <summary>
    /// Scans structured blocks for any unresolved internal evidence markers such as [E1], [E2], [E1, E2].
    /// Used by pre-export validation to block silent academic submission export of raw evidence IDs.
    /// </summary>
    public static IReadOnlyList<UnresolvedMarkerFinding> FindUnresolvedEvidenceMarkers(IReadOnlyList<StructuredBlock> blocks)
    {
        var findings = new List<UnresolvedMarkerFinding>();
        void ScanText(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            foreach (Match m in EvidenceGroupRegex().Matches(text))
            {
                var start = Math.Max(0, m.Index - 25);
                var len = Math.Min(text.Length - start, 80);
                var excerpt = text.Substring(start, len).Replace('\n', ' ').Trim();
                findings.Add(new UnresolvedMarkerFinding(m.Value, excerpt));
            }
        }

        foreach (var b in blocks)
        {
            if (b.Runs is { Count: > 0 })
            {
                foreach (var r in b.Runs.Where(r => !r.CitationAnchorId.HasValue))
                {
                    ScanText(r.Text);
                }
            }
            if (b.ListItems is { Count: > 0 })
            {
                foreach (var item in b.ListItems)
                {
                    foreach (var r in item.Where(r => !r.CitationAnchorId.HasValue))
                    {
                        ScanText(r.Text);
                    }
                }
            }
        }

        return findings;
    }

    /// <summary>
    /// Removes a leading block ONLY if it duplicates the authoritative template section heading
    /// (e.g. AI emitted "1.4 Main Objectives" or "## 1.4 Main Objectives" as its first line).
    /// </summary>
    public static IReadOnlyList<StructuredBlock> StripDuplicateLeadingHeading(
        IReadOnlyList<StructuredBlock> blocks,
        string? displayNumber,
        string? sectionTitle)
    {
        if (blocks.Count == 0 || string.IsNullOrWhiteSpace(sectionTitle)) return blocks;

        var first = blocks[0];
        if (first.BlockType is "image" or "table" or "numbered_list" or "bullet_list" || first.Runs is null || first.Runs.Count == 0)
        {
            return blocks;
        }

        var firstText = string.Concat(first.Runs.Select(r => r.Text)).Trim().TrimStart('#').Trim();
        var normFirst = NormalizeHeading(firstText);
        if (string.IsNullOrEmpty(normFirst)) return blocks;

        var normTitle = NormalizeHeading(sectionTitle);
        var fullHeading = string.IsNullOrWhiteSpace(displayNumber) ? sectionTitle : $"{displayNumber} {sectionTitle}";
        var normFull = NormalizeHeading(fullHeading);

        if (string.Equals(normFirst, normTitle, StringComparison.Ordinal)
            || string.Equals(normFirst, normFull, StringComparison.Ordinal))
        {
            return blocks.Skip(1).ToList();
        }

        return blocks;
    }

    /// <summary>
    /// Merges consecutive single-item or multi-item numbered_list (or bullet_list) blocks into a single
    /// contiguous list block so Word numbering continues sequentially (1, 2, 3...) instead of restarting at 1.
    /// </summary>
    public static IReadOnlyList<StructuredBlock> GroupConsecutiveListBlocks(IReadOnlyList<StructuredBlock> blocks)
    {
        if (blocks.Count <= 1) return blocks;

        var grouped = new List<StructuredBlock>(blocks.Count);
        foreach (var blk in blocks)
        {
            if (blk.BlockType is "numbered_list" or "bullet_list"
                && blk.ListItems is { Count: > 0 }
                && grouped.Count > 0
                && grouped[^1].BlockType == blk.BlockType
                && grouped[^1].ListItems is { Count: > 0 })
            {
                var prev = grouped[^1];
                var mergedItems = prev.ListItems!.Concat(blk.ListItems).ToList();
                grouped[^1] = prev with { ListItems = mergedItems };
            }
            else
            {
                grouped.Add(blk);
            }
        }

        return grouped;
    }

    private static string NormalizeHeading(string text) =>
        NonAlphaNumRegex().Replace(text.Trim().ToLowerInvariant(), " ").Trim();
}
