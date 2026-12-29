using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Citations;

/// <summary>
/// Manages structured in-document citation anchors, dynamic first-occurrence numbering (IEEE/Vancouver),
/// author-date formatting with same-author-same-year disambiguation (APA 7th / Harvard),
/// citation style switching without rewriting prose, and automatic bibliography &amp; diagnostics generation.
/// Works completely offline with zero AI credit consumption.
/// </summary>
public sealed class DocumentCitationService(
    IDbContextFactory<ScholarDbContext> dbFactory,
    ICurrentUserContext currentUser,
    IUnifiedReferenceLibraryService referenceLibrary,
    ICitationFormattingEngine formattingEngine,
    TimeProvider timeProvider) : IDocumentCitationService
{
    public async Task<CitationStyleOption> GetDocumentCitationStyleAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var doc = await db.ResearchDocuments.AsNoTracking().FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId, cancellationToken).ConfigureAwait(false);
        return doc?.CitationStyle ?? CitationStyleOption.IEEE;
    }

    public async Task<DocumentBibliographyReportDto> SetDocumentCitationStyleAsync(
        Guid workspaceId,
        CitationStyleOption style,
        CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var doc = await db.ResearchDocuments.FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Research document has not been initialized for this workspace yet.");

        doc.CitationStyle = style;
        doc.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        doc.ConcurrencyVersion++;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        await RefreshInlineCitationsAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        return await BuildBibliographyReportAsync(workspaceId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DocumentCitationAnchorDto>> ListSectionCitationsAsync(
        Guid workspaceId,
        Guid sectionId,
        CancellationToken cancellationToken = default)
    {
        var report = await BuildFullCitationStateAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        return report.ResolvedAnchors.Where(a => a.ResearchDocumentSectionId == sectionId).ToList();
    }

    public async Task<IReadOnlyList<DocumentCitationAnchorDto>> ListDisconnectedSectionCitationsAsync(
        Guid workspaceId, Guid sectionId, CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var section = await db.ResearchDocumentSections.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == sectionId && db.ResearchDocuments.Any(d => d.Id == s.ResearchDocumentId && d.WorkspaceId == workspaceId), cancellationToken)
            .ConfigureAwait(false) ?? throw new InvalidOperationException("Section was not found in this workspace.");
        StructuredSectionContent? content;
        try { content = JsonSerializer.Deserialize<StructuredSectionContent>(section.StructuredContentJson, JsonOpts); }
        catch (JsonException) { return []; }
        if (content?.Blocks is null || (content.Blocks.Count == 0 && !section.LastSavedUtc.HasValue)) return [];
        var anchors = await db.DocumentCitationAnchors.AsNoTracking().Where(a => a.WorkspaceId == workspaceId && a.ResearchDocumentSectionId == sectionId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var visible = StructuredContentTraversal.EnumerateRuns(content.Blocks).Where(r => r.CitationAnchorId.HasValue)
            .Select(r => r.CitationAnchorId!.Value).ToHashSet();
        var representedGroups = anchors.Where(a => visible.Contains(a.Id) && !string.IsNullOrWhiteSpace(a.CitationGroupKey))
            .Select(a => a.CitationGroupKey).ToHashSet();
        var missing = anchors.Where(a => !visible.Contains(a.Id) && !representedGroups.Contains(a.CitationGroupKey))
            .Select(a => a.Id).ToHashSet();
        if (missing.Count == 0) return [];
        var state = await BuildFullCitationStateAsync(workspaceId, cancellationToken, missing).ConfigureAwait(false);
        return state.ResolvedAnchors.Where(a => missing.Contains(a.Id)).ToArray();
    }

    public async Task<IReadOnlyList<DocumentCitationAnchorDto>> InsertCitationGroupAsync(
        InsertDocumentCitationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ReferenceIds.Count == 0)
        {
            throw new InvalidOperationException("Select at least one reference to cite.");
        }

        await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var doc = await db.ResearchDocuments
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == request.WorkspaceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Research document was not found.");

        if (!doc.Sections.Any(s => s.Id == request.SectionId))
        {
            throw new InvalidOperationException("Target document section was not found.");
        }

        // Verify all referenced IDs belong to this workspace (prevents cross-workspace citation leakage!)
        var distinctRefIds = request.ReferenceIds.Distinct().ToList();
        var validRefs = await db.AcademicSources
            .Where(s => s.WorkspaceId == request.WorkspaceId && distinctRefIds.Contains(s.Id))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (validRefs.Count != distinctRefIds.Count)
        {
            throw new InvalidOperationException("One or more selected references do not belong to the active workspace.");
        }

        var inactiveRef = validRefs.FirstOrDefault(r => !r.ActiveInReportCitations || r.LifecycleStatus != SourceLifecycleStatus.Active);
        if (inactiveRef is not null)
        {
            throw new InvalidOperationException(
                $"Reference \"{inactiveRef.Title}\" is archived or excluded from report citations. Enable 'Active in Report Citations' before citing it.");
        }

        var nextOrder = request.PositionOrder ?? ((await db.DocumentCitationAnchors
            .Where(a => a.ResearchDocumentSectionId == request.SectionId)
            .Select(a => (int?)a.PositionOrder)
            .MaxAsync(cancellationToken)
            .ConfigureAwait(false)) ?? -1) + 1;

        var groupKey = $"grp_{Guid.NewGuid():N}";
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var addedIds = new List<Guid>();

        foreach (var refId in distinctRefIds)
        {
            var anchor = new DocumentCitationAnchor
            {
                Id = Guid.NewGuid(),
                WorkspaceId = request.WorkspaceId,
                ResearchDocumentId = doc.Id,
                ResearchDocumentSectionId = request.SectionId,
                ReferenceId = refId,
                CitationGroupKey = groupKey,
                Locator = string.IsNullOrWhiteSpace(request.Locator) ? null : request.Locator.Trim(),
                IsNarrative = request.IsNarrative,
                PositionOrder = nextOrder++,
                EvidenceRefId = request.EvidenceRefId,
                ClaimExcerpt = string.IsNullOrWhiteSpace(request.ClaimExcerpt) ? null : request.ClaimExcerpt.Trim(),
                IsAiGenerated = request.IsAiGenerated,
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow
            };
            db.DocumentCitationAnchors.Add(anchor);
            addedIds.Add(anchor.Id);

            var src = validRefs.First(r => r.Id == refId);
            src.IsCitedInDocuments = true;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var state = await BuildFullCitationStateAsync(
            request.WorkspaceId, cancellationToken, alwaysIncludeAnchorIds: addedIds.ToHashSet()).ConfigureAwait(false);
        return state.ResolvedAnchors.Where(a => addedIds.Contains(a.Id)).ToList();
    }

    public async Task<DocumentCitationAnchorDto> UpdateCitationAsync(
        UpdateDocumentCitationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var anchor = await db.DocumentCitationAnchors
            .FirstOrDefaultAsync(a => a.WorkspaceId == request.WorkspaceId && a.Id == request.AnchorId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Citation anchor was not found.");

        anchor.Locator = string.IsNullOrWhiteSpace(request.Locator) ? null : request.Locator.Trim();
        anchor.IsNarrative = request.IsNarrative;
        anchor.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var state = await BuildFullCitationStateAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        return state.ResolvedAnchors.Single(a => a.Id == anchor.Id);
    }

    public async Task RemoveCitationAsync(Guid workspaceId, Guid anchorId, CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var anchor = await db.DocumentCitationAnchors
            .FirstOrDefaultAsync(a => a.WorkspaceId == workspaceId && a.Id == anchorId, cancellationToken)
            .ConfigureAwait(false);
        if (anchor is null) return;

        var refId = anchor.ReferenceId;
        db.DocumentCitationAnchors.Remove(anchor);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        if (refId.HasValue)
        {
            var stillCited = await db.DocumentCitationAnchors
                .AnyAsync(a => a.WorkspaceId == workspaceId && a.ReferenceId == refId.Value, cancellationToken)
                .ConfigureAwait(false);
            if (!stillCited)
            {
                var src = await db.AcademicSources.FirstOrDefaultAsync(s => s.Id == refId.Value, cancellationToken).ConfigureAwait(false);
                if (src is not null)
                {
                    src.IsCitedInDocuments = false;
                    await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }

    public async Task<CitationInventorySummaryDto> GetInventorySummaryAsync(Guid workspaceId, bool includeHistoricalSnapshots = false,
        CancellationToken cancellationToken = default)
    {
        var state = await BuildFullCitationStateAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var inventory = state.Report.Inventory!;
        if (!includeHistoricalSnapshots) return inventory;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        long historicalRecords = 0;
        var unreadableSnapshots = 0;
        await foreach (var json in db.ResearchDocumentVersions.AsNoTracking().Where(v => v.WorkspaceId == workspaceId
            && v.ResearchDocumentId == state.Report.DocumentId).Select(v => v.CitationAnchorsSnapshotJson)
            .AsAsyncEnumerable().WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            try
            {
                using var snapshot = JsonDocument.Parse(json);
                if (snapshot.RootElement.ValueKind == JsonValueKind.Array) historicalRecords += snapshot.RootElement.GetArrayLength();
            }
            catch (JsonException) { unreadableSnapshots++; }
        }
        // This counts records in retained version snapshots, not unique current publications or intentionally retired anchors.
        return inventory with { HistoricalSnapshotAnchorRecords = historicalRecords, UnreadableHistoricalSnapshots = unreadableSnapshots };
    }

    public async Task<CitationRefreshSnapshotDto> BuildRefreshSnapshotAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var state = await BuildFullCitationStateAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        return new(state.Report, state.ResolvedAnchors);
    }

    public async Task<DocumentBibliographyReportDto> BuildBibliographyReportAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default)
    {
        var state = await BuildFullCitationStateAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        return state.Report;
    }

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public async Task<int> RefreshInlineCitationsAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        var state = await BuildFullCitationStateAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var labelByAnchorId = state.ResolvedAnchors.ToDictionary(a => a.Id, a => a.FormattedInTextLabel);

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var doc = await db.ResearchDocuments
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false);
        if (doc is null) return 0;

        var totalUpdatedRuns = 0;
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        foreach (var sec in doc.Sections)
        {
            StructuredSectionContent? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize<StructuredSectionContent>(sec.StructuredContentJson, JsonOpts);
            }
            catch
            {
                continue;
            }
            if (parsed?.Blocks is not { Count: > 0 }) continue;

            var sectionChanged = false;
            var newBlocks = new List<StructuredBlock>(parsed.Blocks.Count);

            foreach (var block in parsed.Blocks)
            {
                var updatedBlock = block;
                if (block.Runs is { Count: > 0 })
                {
                    var newRuns = new List<StructuredInlineRun>(block.Runs.Count);
                    foreach (var run in block.Runs)
                    {
                        if (run.CitationAnchorId.HasValue)
                        {
                            var newLabel = labelByAnchorId.TryGetValue(run.CitationAnchorId.Value, out var resolved)
                                ? resolved
                                : "[Broken Citation]";
                            if (!string.Equals(run.Text, newLabel, StringComparison.Ordinal))
                            {
                                newRuns.Add(run with { Text = newLabel });
                                sectionChanged = true;
                                totalUpdatedRuns++;
                                continue;
                            }
                        }
                        newRuns.Add(run);
                    }
                    updatedBlock = updatedBlock with { Runs = newRuns };
                }

                if (block.ListItems is { Count: > 0 })
                {
                    var newItems = new List<IReadOnlyList<StructuredInlineRun>>(block.ListItems.Count);
                    foreach (var item in block.ListItems)
                    {
                        var newRuns = new List<StructuredInlineRun>(item.Count);
                        foreach (var run in item)
                        {
                            if (run.CitationAnchorId.HasValue)
                            {
                                var newLabel = labelByAnchorId.TryGetValue(run.CitationAnchorId.Value, out var resolved)
                                    ? resolved
                                    : "[Broken Citation]";
                                if (!string.Equals(run.Text, newLabel, StringComparison.Ordinal))
                                {
                                    newRuns.Add(run with { Text = newLabel });
                                    sectionChanged = true;
                                    totalUpdatedRuns++;
                                    continue;
                                }
                            }
                            newRuns.Add(run);
                        }
                        newItems.Add(newRuns);
                    }
                    updatedBlock = updatedBlock with { ListItems = newItems };
                }

                if (block.TableRows is { Count: > 0 })
                {
                    var rows = block.TableRows.Select(row =>
                    {
                        var cells = Enumerable.Range(0, row.Cells.Count).Select(i =>
                            (IReadOnlyList<StructuredInlineRun>)row.GetCellRuns(i).Select(run =>
                            {
                                if (!run.CitationAnchorId.HasValue) return run;
                                var label = labelByAnchorId.GetValueOrDefault(run.CitationAnchorId.Value, "[Broken Citation]");
                                if (label == run.Text) return run;
                                sectionChanged = true;
                                totalUpdatedRuns++;
                                return run with { Text = label };
                            }).ToArray()).ToArray();
                        return new StructuredTableRow(cells.Select(c => string.Concat(c.Select(r => r.Text))).ToArray(), cells);
                    }).ToArray();
                    updatedBlock = updatedBlock with { TableRows = rows };
                }
                newBlocks.Add(updatedBlock);
            }

            if (sectionChanged)
            {
                var updatedContent = new StructuredSectionContent(parsed.Version, newBlocks);
                sec.StructuredContentJson = JsonSerializer.Serialize(updatedContent, JsonOpts);
                var plain = ExtractPlainTextFromStructured(updatedContent);
                sec.PlainTextSnapshot = plain;
                sec.WordCount = plain.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Length;
                sec.CharacterCount = plain.Length;
                sec.UpdatedUtc = utcNow;
                sec.ConcurrencyVersion++;
            }
        }

        if (totalUpdatedRuns > 0)
        {
            doc.TotalWordCount = doc.Sections.Where(s => !s.IsArchivedByTemplateSync).Sum(s => s.WordCount);
            doc.TotalCharacterCount = doc.Sections.Where(s => !s.IsArchivedByTemplateSync).Sum(s => s.CharacterCount);
            doc.UpdatedUtc = utcNow;
            doc.ConcurrencyVersion++;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return totalUpdatedRuns;
    }

    private static string ExtractPlainTextFromStructured(StructuredSectionContent content)
    {
        var sb = new StringBuilder();
        foreach (var b in content.Blocks)
        {
            if (b.Runs is { Count: > 0 })
            {
                var line = string.Concat(b.Runs.Select(r => r.Text));
                if (!string.IsNullOrWhiteSpace(line))
                {
                    if (sb.Length > 0) sb.AppendLine().AppendLine();
                    sb.Append(line);
                }
            }
            else if (b.TableRows is { Count: > 0 })
            {
                foreach (var row in b.TableRows) sb.AppendLine(string.Join(" | ", row.VisibleCells));
            }
            else if (b.ListItems is { Count: > 0 })
            {
                foreach (var item in b.ListItems)
                {
                    var line = string.Concat(item.Select(r => r.Text));
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        if (sb.Length > 0) sb.AppendLine();
                        sb.Append(line);
                    }
                }
            }
        }
        return sb.ToString();
    }

    private sealed record FullCitationState(
        DocumentBibliographyReportDto Report,
        IReadOnlyList<DocumentCitationAnchorDto> ResolvedAnchors);

    private async Task<FullCitationState> BuildFullCitationStateAsync(
        Guid workspaceId,
        CancellationToken ct,
        IReadOnlySet<Guid>? alwaysIncludeAnchorIds = null)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, ct).ConfigureAwait(false);

        var allRefs = await referenceLibrary.ListForWorkspaceAsync(workspaceId, cancellationToken: ct).ConfigureAwait(false);
        var refById = allRefs.ToDictionary(r => r.Id);
        var duplicates = await referenceLibrary.DetectDuplicatesAsync(workspaceId, ct).ConfigureAwait(false);

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var doc = await db.ResearchDocuments
            .AsNoTracking()
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId, ct)
            .ConfigureAwait(false);

        var style = doc?.CitationStyle ?? CitationStyleOption.IEEE;
        var docId = doc?.Id ?? Guid.Empty;

        var orderedActiveSections = doc is null
            ? []
            : DocumentHierarchyHelper.OrderHierarchically(doc.Sections.Where(s => !s.IsArchivedByTemplateSync));

        var sectionOrderMap = orderedActiveSections
            .Select((s, idx) => new { s.Id, Order = idx, Heading = string.IsNullOrWhiteSpace(s.DisplayNumber) ? s.Title : $"{s.DisplayNumber} {s.Title}" })
            .ToDictionary(x => x.Id);

        var rawAnchors = doc is null
            ? []
            : await db.DocumentCitationAnchors
                .AsNoTracking()
                .Where(a => a.ResearchDocumentId == doc.Id)
                .ToListAsync(ct)
                .ConfigureAwait(false);

        // Phase 7B.5D: Filter out ghost citation anchors on sections that have authored structured blocks
        // (matching AcademicDocumentCompiler so Research Writer, References, and Exports share one authoritative set).
        var sectionsWithStructuredBlocks = new HashSet<Guid>();
        var visibleAnchorIds = new HashSet<Guid>();
        foreach (var sec in orderedActiveSections)
        {
            if (string.IsNullOrWhiteSpace(sec.StructuredContentJson)) continue;
            try
            {
                var parsed = JsonSerializer.Deserialize<StructuredSectionContent>(sec.StructuredContentJson, JsonOpts);
                if (parsed is not null && (parsed.Blocks.Count > 0 || sec.LastSavedUtc.HasValue))
                {
                    sectionsWithStructuredBlocks.Add(sec.Id);
                    foreach (var run in StructuredContentTraversal.EnumerateRuns(parsed.Blocks))
                        if (run.CitationAnchorId.HasValue) visibleAnchorIds.Add(run.CitationAnchorId.Value);
                }
            }
            catch
            {
                // Malformed JSON falls back to DB anchors rather than discarding citations
            }
        }

        var visibleGroupKeys = rawAnchors
            .Where(a => visibleAnchorIds.Contains(a.Id) && !string.IsNullOrWhiteSpace(a.CitationGroupKey))
            .Select(a => a.CitationGroupKey)
            .ToHashSet(StringComparer.Ordinal);

        // Sort anchors strictly in canonical hierarchical reading order (DFS section order -> anchor PositionOrder)
        // so numeric styles always reflect first appearance in the manuscript!
        var orderedAnchors = rawAnchors
            .Where(a => sectionOrderMap.ContainsKey(a.ResearchDocumentSectionId) &&
                        ((alwaysIncludeAnchorIds is not null && alwaysIncludeAnchorIds.Contains(a.Id)) ||
                         !sectionsWithStructuredBlocks.Contains(a.ResearchDocumentSectionId) ||
                         visibleAnchorIds.Contains(a.Id) ||
                         (!string.IsNullOrWhiteSpace(a.CitationGroupKey) && visibleGroupKeys.Contains(a.CitationGroupKey))))
            .OrderBy(a => sectionOrderMap[a.ResearchDocumentSectionId].Order)
            .ThenBy(a => a.PositionOrder)
            .ThenBy(a => a.CreatedUtc)
            .ToList();

        var firstOccurrenceOrder = new List<Guid>();
        var numberByRefId = new Dictionary<Guid, int>();
        var currentInventory = CurrentCitationInventory.Analyze(orderedActiveSections, rawAnchors);
        var citationCountByRefId = currentInventory.ReferenceWorkOccurrences
            .ToDictionary(p => p.Key, p => p.Value);

        foreach (var a in orderedAnchors)
        {
            if (a.ReferenceId.HasValue && refById.ContainsKey(a.ReferenceId.Value))
            {
                var rid = a.ReferenceId.Value;

                if (!numberByRefId.ContainsKey(rid))
                {
                    firstOccurrenceOrder.Add(rid);
                    numberByRefId[rid] = firstOccurrenceOrder.Count;
                }
            }
        }

        var citedRefsInFirstOrder = firstOccurrenceOrder.Select(id => refById[id]).ToList();
        var yearSuffixes = formattingEngine.ComputeAuthorYearDisambiguationSuffixes(citedRefsInFirstOrder);

        // Build formatted in-text labels grouped by CitationGroupKey
        var resolvedAnchors = new List<DocumentCitationAnchorDto>();
        var brokenAnchors = new List<DocumentCitationAnchorDto>();

        var anchorsByGroup = orderedAnchors.GroupBy(a => a.CitationGroupKey).ToDictionary(g => g.Key, g => g.ToList());
        foreach (var a in orderedAnchors)
        {
            var isBroken = !a.ReferenceId.HasValue || !refById.ContainsKey(a.ReferenceId.Value);
            string formattedLabel;
            if (isBroken)
            {
                formattedLabel = "[Broken Citation]";
            }
            else
            {
                var groupItems = anchorsByGroup[a.CitationGroupKey]
                    .Where(x => x.ReferenceId.HasValue && refById.ContainsKey(x.ReferenceId.Value))
                    .Select(x =>
                    {
                        var r = refById[x.ReferenceId!.Value];
                        numberByRefId.TryGetValue(r.Id, out var num);
                        yearSuffixes.TryGetValue(r.Id, out var suf);
                        return (r, (int?)num, suf, x.Locator);
                    })
                    .ToList();
                formattedLabel = formattingEngine.FormatInTextCitationGroup(style, groupItems, a.IsNarrative);
            }

            var dto = new DocumentCitationAnchorDto(
                a.Id, a.WorkspaceId, a.ResearchDocumentId, a.ResearchDocumentSectionId,
                sectionOrderMap[a.ResearchDocumentSectionId].Heading,
                a.ReferenceId,
                a.ReferenceId.HasValue && refById.TryGetValue(a.ReferenceId.Value, out var rf) ? rf.Title : null,
                a.CitationGroupKey, a.Locator, a.IsNarrative, a.PositionOrder,
                a.EvidenceRefId, a.ClaimExcerpt, a.IsAiGenerated, formattedLabel, isBroken);

            resolvedAnchors.Add(dto);
            if (isBroken) brokenAnchors.Add(dto);
        }

        // Order bibliography: numeric styles by first-occurrence; author-date/MLA styles via shared deterministic sort key
        var isNumeric = CitationStyleCatalog.IsNumericStyle(style);
        var orderedCitedForBib = isNumeric
            ? citedRefsInFirstOrder
            : citedRefsInFirstOrder
                .OrderBy(r => formattingEngine.BuildBibliographySortKey(style, r), StringComparer.Ordinal)
                .ToList();

        var citedEntries = orderedCitedForBib.Select(r =>
        {
            int? num = isNumeric ? numberByRefId[r.Id] : null;
            yearSuffixes.TryGetValue(r.Id, out var suf);
            var formatted = formattingEngine.FormatBibliographyEntry(style, r, num, suf);
            var sample = formattingEngine.FormatInTextCitationGroup(style, [(r, num, suf, null)]);
            return new FormattedBibliographyEntryDto(
                r.Id, num, suf, formatted, sample,
                citationCountByRefId.GetValueOrDefault(r.Id, 0),
                r.HasAttachedDocument, !r.Completeness.IsComplete, r.VerificationStatus);
        }).ToList();

        var citedIdSet = firstOccurrenceOrder.ToHashSet();
        var uncitedRefs = allRefs.Where(r => !citedIdSet.Contains(r.Id)).ToList();

        // Works Consulted: uncited references formatted separately without polluting the primary References bibliography
        var worksConsulted = uncitedRefs
            .OrderBy(r => formattingEngine.BuildBibliographySortKey(style, r), StringComparer.Ordinal)
            .Select(r => new FormattedBibliographyEntryDto(
                r.Id, null, null,
                formattingEngine.FormatBibliographyEntry(style, r, null, null),
                formattingEngine.FormatInTextCitationGroup(style, [(r, null, null, null)]),
                0, r.HasAttachedDocument, !r.Completeness.IsComplete, r.VerificationStatus))
            .ToList();

        var bibSb = new StringBuilder();
        foreach (var entry in citedEntries)
        {
            bibSb.AppendLine(entry.FormattedEntry);
            bibSb.AppendLine();
        }

        var report = new DocumentBibliographyReportDto(
            workspaceId,
            docId,
            style,
            citedEntries,
            uncitedRefs,
            worksConsulted,
            MissingMetadataReferences: allRefs.Where(r => !r.Completeness.IsComplete).ToList(),
            MissingSourceEvidenceReferences: allRefs.Where(r => !r.IsEligibleForRagEvidence).ToList(),
            BrokenCitationAnchors: brokenAnchors,
            DuplicateGroups: duplicates,
            ReferencesRequiringReview: allRefs.Where(r => r.VerificationStatus != EvidenceVerificationStatus.Verified || !r.Completeness.IsComplete).ToList(),
            FormattedBibliographyText: bibSb.ToString().TrimEnd())
        { Inventory = currentInventory with { BibliographyEntries = citedEntries.Count } };

        return new FullCitationState(report, resolvedAnchors);
    }

    private async Task AuthorizeWorkspaceAsync(Guid workspaceId, bool requireWritable, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || currentUser.ResearcherId is null || currentUser.IsLocked)
        {
            throw new UnauthorizedAccessException("An active unlocked session is required.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ws = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == workspaceId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Workspace was not found.");

        if (ws.OwnerResearcherId != currentUser.ResearcherId.Value)
        {
            throw new UnauthorizedAccessException("You do not have permission to access this workspace.");
        }

        if (requireWritable && ws.Status == WorkspaceStatus.Archived)
        {
            throw new InvalidOperationException("Archived workspaces are read-only.");
        }
    }
}
