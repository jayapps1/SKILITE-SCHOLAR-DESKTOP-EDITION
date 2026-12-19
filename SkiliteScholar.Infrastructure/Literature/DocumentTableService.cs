using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Literature;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Literature;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Literature;

/// <summary>
/// Manages persistent academic table anchors inserted into Research Writer sections,
/// supporting Continuous (Table 1) and Chapter-Based (Table 2.1) numbering, dynamic List of Tables,
/// cross-references, and live synchronization when a linked Literature/Comparative Matrix changes.
/// </summary>
public sealed partial class DocumentTableService(
    IDbContextFactory<ScholarDbContext> dbFactory,
    ICurrentUserContext currentUser,
    TimeProvider timeProvider) : IDocumentTableService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    [GeneratedRegex(@"^(\d+)", RegexOptions.Compiled)]
    private static partial Regex LeadingChapterNumberRegex();

    public async Task<IReadOnlyList<DocumentTableAnchorDto>> GetDocumentTablesAsync(
        Guid workspaceId,
        Guid documentId,
        TableNumberingMode numberingMode = TableNumberingMode.ChapterBased,
        CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var sections = await db.ResearchDocumentSections
            .AsNoTracking()
            .Where(s => s.ResearchDocumentId == documentId && !s.IsArchivedByTemplateSync)
            .OrderBy(s => s.DisplayOrder)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var sectionOrder = sections.Select((s, idx) => (s.Id, idx)).ToDictionary(x => x.Id, x => x.idx);
        var sectionById = sections.ToDictionary(s => s.Id);

        var anchors = await db.DocumentTableAnchors
            .AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && t.ResearchDocumentId == documentId)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var orderedAnchors = anchors
            .OrderBy(a => sectionOrder.TryGetValue(a.ResearchDocumentSectionId, out var o) ? o : int.MaxValue)
            .ThenBy(a => a.PositionOrder)
            .ToList();

        var matrixIds = orderedAnchors.Where(a => a.LiteratureMatrixId.HasValue).Select(a => a.LiteratureMatrixId!.Value).Distinct().ToList();
        var latestRevs = await db.LiteratureMatrices
            .AsNoTracking()
            .Where(m => m.WorkspaceId == workspaceId && matrixIds.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, m => m.CurrentRevisionNumber, ct)
            .ConfigureAwait(false);

        var result = new List<DocumentTableAnchorDto>(orderedAnchors.Count);
        var continuousIndex = 0;
        var chapterCounters = new Dictionary<int, int>();

        foreach (var anchor in orderedAnchors)
        {
            continuousIndex++;
            sectionById.TryGetValue(anchor.ResearchDocumentSectionId, out var sec);
            var secTitle = sec is null ? "Unknown Section" : FormatSectionTitle(sec);

            string formattedLabel;
            if (numberingMode == TableNumberingMode.ChapterBased)
            {
                var chapterNum = ResolveChapterNumber(sec, sections);
                chapterCounters[chapterNum] = chapterCounters.GetValueOrDefault(chapterNum) + 1;
                formattedLabel = $"Table {chapterNum}.{chapterCounters[chapterNum]}";
            }
            else
            {
                formattedLabel = $"Table {continuousIndex}";
            }

            var latestRev = anchor.LiteratureMatrixId.HasValue && latestRevs.TryGetValue(anchor.LiteratureMatrixId.Value, out var rev)
                ? rev
                : anchor.SyncedMatrixRevision;

            result.Add(new DocumentTableAnchorDto(
                anchor.Id,
                anchor.WorkspaceId,
                anchor.ResearchDocumentId,
                anchor.ResearchDocumentSectionId,
                secTitle,
                anchor.LiteratureMatrixId,
                anchor.SyncedMatrixRevision,
                latestRev,
                IsOutdated: anchor.LiteratureMatrixId.HasValue && latestRev > anchor.SyncedMatrixRevision,
                anchor.PositionOrder,
                formattedLabel,
                anchor.CrossReferenceKey,
                anchor.Caption,
                anchor.SourceAttribution,
                anchor.SupportingReferenceId,
                DeserializeHeaders(anchor.HeadersJson),
                DeserializeRows(anchor.RowsJson),
                anchor.UpdatedUtc));
        }

        return result;
    }

    public async Task<InsertTableResult> InsertMatrixTableIntoSectionAsync(
        InsertTableIntoSectionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: true, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var doc = await db.ResearchDocuments
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == request.WorkspaceId && d.Id == request.DocumentId, ct)
            .ConfigureAwait(false);

        if (doc is null)
        {
            return new InsertTableResult(false, null, "Research document has not been initialized yet.");
        }

        var sec = doc.Sections.FirstOrDefault(s => s.Id == request.SectionId);
        if (sec is null)
        {
            return new InsertTableResult(false, null, "Target Research Writer section was not found.");
        }

        var matrix = await db.LiteratureMatrices
            .AsNoTracking()
            .Include(m => m.Rows)
            .FirstOrDefaultAsync(m => m.WorkspaceId == request.WorkspaceId && m.Id == request.LiteratureMatrixId, ct)
            .ConfigureAwait(false);

        if (matrix is null)
        {
            return new InsertTableResult(false, null, "Source literature matrix was not found.");
        }

        var (headers, rows) = BuildTableData(matrix, request.SelectedColumnKeys, request.SelectedRowIds);
        if (headers.Count == 0)
        {
            return new InsertTableResult(false, null, "Matrix has no columns to insert.");
        }

        var nextPos = ((await db.DocumentTableAnchors
            .Where(t => t.ResearchDocumentSectionId == sec.Id)
            .Select(t => (int?)t.PositionOrder)
            .MaxAsync(ct).ConfigureAwait(false)) ?? -1) + 1;

        var now = timeProvider.GetUtcNow();
        var caption = string.IsNullOrWhiteSpace(request.Caption) ? matrix.Title : request.Caption.Trim();
        var anchor = new DocumentTableAnchor
        {
            Id = Guid.NewGuid(),
            WorkspaceId = request.WorkspaceId,
            ResearchDocumentId = doc.Id,
            ResearchDocumentSectionId = sec.Id,
            LiteratureMatrixId = matrix.Id,
            SyncedMatrixRevision = matrix.CurrentRevisionNumber,
            PositionOrder = nextPos,
            CrossReferenceKey = $"tbl:{Guid.NewGuid():N}"[..12],
            Caption = caption,
            SourceAttribution = string.IsNullOrWhiteSpace(request.SourceAttribution)
                ? $"Source: {matrix.Title} (Workspace Literature Matrix)"
                : request.SourceAttribution.Trim(),
            HeadersJson = JsonSerializer.Serialize(headers, JsonOpts),
            RowsJson = JsonSerializer.Serialize(rows, JsonOpts),
            CreatedUtc = now,
            UpdatedUtc = now
        };

        db.DocumentTableAnchors.Add(anchor);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        // Compute dynamic formatted label after persisting anchor
        var allTables = await GetDocumentTablesAsync(request.WorkspaceId, doc.Id, request.NumberingMode, ct).ConfigureAwait(false);
        var createdDto = allTables.First(t => t.Id == anchor.Id);

        // Embed structured table block + caption directly into the Research Writer section
        await EmbedOrUpdateTableBlockInSectionAsync(
            db, doc, sec, createdDto.FormattedLabel, anchor.Caption, anchor.SourceAttribution, headers, rows,
            request.InsertCrossReferenceSentence, ct).ConfigureAwait(false);

        return new InsertTableResult(true, createdDto);
    }

    public async Task<DocumentTableAnchorDto?> SyncLinkedTableAsync(
        Guid workspaceId,
        Guid tableAnchorId,
        CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var anchor = await db.DocumentTableAnchors
            .FirstOrDefaultAsync(t => t.WorkspaceId == workspaceId && t.Id == tableAnchorId, ct)
            .ConfigureAwait(false);

        if (anchor is null || !anchor.LiteratureMatrixId.HasValue)
        {
            return null;
        }

        var matrix = await db.LiteratureMatrices
            .AsNoTracking()
            .Include(m => m.Rows)
            .FirstOrDefaultAsync(m => m.WorkspaceId == workspaceId && m.Id == anchor.LiteratureMatrixId.Value, ct)
            .ConfigureAwait(false);

        if (matrix is null)
        {
            return null;
        }

        var (headers, rows) = BuildTableData(matrix, null, null);
        anchor.HeadersJson = JsonSerializer.Serialize(headers, JsonOpts);
        anchor.RowsJson = JsonSerializer.Serialize(rows, JsonOpts);
        anchor.SyncedMatrixRevision = matrix.CurrentRevisionNumber;
        anchor.UpdatedUtc = timeProvider.GetUtcNow();

        var doc = await db.ResearchDocuments
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.Id == anchor.ResearchDocumentId, ct)
            .ConfigureAwait(false);
        var sec = doc?.Sections.FirstOrDefault(s => s.Id == anchor.ResearchDocumentSectionId);

        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        var allTables = await GetDocumentTablesAsync(workspaceId, anchor.ResearchDocumentId, TableNumberingMode.ChapterBased, ct).ConfigureAwait(false);
        var dto = allTables.FirstOrDefault(t => t.Id == anchor.Id);

        if (doc is not null && sec is not null && dto is not null)
        {
            await EmbedOrUpdateTableBlockInSectionAsync(
                db, doc, sec, dto.FormattedLabel, anchor.Caption, anchor.SourceAttribution, headers, rows,
                insertCrossReferenceSentence: false, ct).ConfigureAwait(false);
        }

        return dto;
    }

    public async Task<int> SyncAllOutdatedTablesForMatrixAsync(
        Guid workspaceId,
        Guid matrixId,
        CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var matrix = await db.LiteratureMatrices
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.WorkspaceId == workspaceId && m.Id == matrixId, ct)
            .ConfigureAwait(false);

        if (matrix is null) return 0;

        var outdatedIds = await db.DocumentTableAnchors
            .AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && t.LiteratureMatrixId == matrixId && t.SyncedMatrixRevision < matrix.CurrentRevisionNumber)
            .Select(t => t.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var synced = 0;
        foreach (var id in outdatedIds)
        {
            if (await SyncLinkedTableAsync(workspaceId, id, ct).ConfigureAwait(false) is not null)
            {
                synced++;
            }
        }
        return synced;
    }

    public async Task<DocumentTableAnchorDto?> UpdateTableCaptionAsync(
        Guid workspaceId,
        Guid tableAnchorId,
        string caption,
        string? sourceAttribution,
        CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var anchor = await db.DocumentTableAnchors
            .FirstOrDefaultAsync(t => t.WorkspaceId == workspaceId && t.Id == tableAnchorId, ct)
            .ConfigureAwait(false);
        if (anchor is null) return null;

        anchor.Caption = caption?.Trim() ?? string.Empty;
        if (sourceAttribution is not null)
        {
            anchor.SourceAttribution = sourceAttribution.Trim();
        }
        anchor.UpdatedUtc = timeProvider.GetUtcNow();
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        var tables = await GetDocumentTablesAsync(workspaceId, anchor.ResearchDocumentId, TableNumberingMode.ChapterBased, ct).ConfigureAwait(false);
        return tables.FirstOrDefault(t => t.Id == anchor.Id);
    }

    public async Task RemoveTableAnchorAsync(Guid workspaceId, Guid tableAnchorId, CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var anchor = await db.DocumentTableAnchors
            .FirstOrDefaultAsync(t => t.WorkspaceId == workspaceId && t.Id == tableAnchorId, ct)
            .ConfigureAwait(false);
        if (anchor is null) return;

        db.DocumentTableAnchors.Remove(anchor);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ListOfTablesEntryDto>> BuildListOfTablesAsync(
        Guid workspaceId,
        Guid documentId,
        TableNumberingMode numberingMode = TableNumberingMode.ChapterBased,
        CancellationToken ct = default)
    {
        var tables = await GetDocumentTablesAsync(workspaceId, documentId, numberingMode, ct).ConfigureAwait(false);
        return tables.Select(t => new ListOfTablesEntryDto(
            t.Id, t.FormattedLabel, t.Caption, t.SectionTitle, t.CrossReferenceKey, t.IsOutdated)).ToList();
    }

    // ─── Helpers ──────────────────────────────────────────────────────────────

    private async Task EmbedOrUpdateTableBlockInSectionAsync(
        ScholarDbContext db,
        Domain.Writer.ResearchDocument doc,
        Domain.Writer.ResearchDocumentSection sec,
        string formattedLabel,
        string caption,
        string sourceAttribution,
        List<string> headers,
        List<List<string>> rows,
        bool insertCrossReferenceSentence,
        CancellationToken ct)
    {
        StructuredSectionContent content;
        try
        {
            content = JsonSerializer.Deserialize<StructuredSectionContent>(sec.StructuredContentJson, JsonOpts) ?? StructuredSectionContent.Empty;
        }
        catch
        {
            content = StructuredSectionContent.Empty;
        }

        var blocks = content.Blocks.ToList();
        var captionLine = $"{formattedLabel}: {caption}";

        if (insertCrossReferenceSentence)
        {
            blocks.Add(new StructuredBlock(
                "paragraph", "Justify", 1.5, 6.0, 0.0,
                Runs: [new StructuredInlineRun($"As summarized in {formattedLabel}, the reviewed studies and technical criteria are organized below.")]));
        }

        var structuredRows = new List<StructuredTableRow> { new(headers) };
        foreach (var r in rows)
        {
            structuredRows.Add(new StructuredTableRow(r));
        }

        // Replace existing caption+table block pair if syncing an already-inserted table with the same label
        var existingCaptionIdx = blocks.FindIndex(b =>
            b.BlockType == "paragraph" &&
            b.Runs is { Count: > 0 } &&
            b.Runs[0].Text.StartsWith($"{formattedLabel}:", StringComparison.OrdinalIgnoreCase));

        var captionBlock = new StructuredBlock("paragraph", "Left", 1.15, 4.0, 0.0,
            Runs: [new StructuredInlineRun(captionLine, Bold: true)]);
        var tableBlock = new StructuredBlock("table", "Left", 1.15, 6.0, 0.0, TableRows: structuredRows);

        if (existingCaptionIdx >= 0)
        {
            blocks[existingCaptionIdx] = captionBlock;
            if (existingCaptionIdx + 1 < blocks.Count && blocks[existingCaptionIdx + 1].BlockType == "table")
            {
                blocks[existingCaptionIdx + 1] = tableBlock;
            }
            else
            {
                blocks.Insert(existingCaptionIdx + 1, tableBlock);
            }
        }
        else
        {
            blocks.Add(captionBlock);
            blocks.Add(tableBlock);
            if (!string.IsNullOrWhiteSpace(sourceAttribution))
            {
                blocks.Add(new StructuredBlock("paragraph", "Left", 1.15, 6.0, 0.0,
                    Runs: [new StructuredInlineRun(sourceAttribution, Italic: true, FontSizePt: 10.0)]));
            }
        }

        sec.StructuredContentJson = JsonSerializer.Serialize(new StructuredSectionContent(1, blocks), JsonOpts);
        sec.PlainTextSnapshot = string.Join("\n\n", blocks
            .Where(b => b.Runs is { Count: > 0 })
            .Select(b => string.Concat(b.Runs!.Select(r => r.Text))));
        sec.WordCount = string.IsNullOrWhiteSpace(sec.PlainTextSnapshot)
            ? 0
            : sec.PlainTextSnapshot.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Length;
        sec.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        sec.ConcurrencyVersion++;
        doc.UpdatedUtc = sec.UpdatedUtc;

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private static (List<string> Headers, List<List<string>> Rows) BuildTableData(
        LiteratureMatrix matrix,
        IReadOnlyList<string>? selectedColumnKeys,
        IReadOnlyList<Guid>? selectedRowIds)
    {
        var allCols = LiteratureMatrixService.DeserializeColumns(matrix.ColumnsJson, matrix.Kind);
        var chosenCols = selectedColumnKeys is { Count: > 0 }
            ? allCols.Where(c => selectedColumnKeys.Contains(c.Key, StringComparer.OrdinalIgnoreCase)).ToList()
            : allCols.Take(6).ToList(); // Sensible default width for academic Word/PDF tables

        var chosenRows = selectedRowIds is { Count: > 0 }
            ? matrix.Rows.Where(r => selectedRowIds.Contains(r.Id)).OrderBy(r => r.RowOrder).ToList()
            : matrix.Rows.OrderBy(r => r.RowOrder).ToList();

        var headers = chosenCols.Select(c => c.Header).ToList();
        var rows = new List<List<string>>(chosenRows.Count);
        foreach (var r in chosenRows)
        {
            var cells = LiteratureMatrixService.DeserializeCells(r.CellsJson);
            var rowCells = new List<string>(chosenCols.Count);
            foreach (var col in chosenCols)
            {
                if (cells.TryGetValue(col.Key, out var val) && !string.IsNullOrWhiteSpace(val.Value))
                {
                    rowCells.Add(val.Value);
                }
                else if (col.Key == "author_year")
                {
                    rowCells.Add(r.AuthorAndYear);
                }
                else if (col.Key is "title" or "system_name")
                {
                    rowCells.Add(r.TitleOrSystemName);
                }
                else if (col.Key == "review_status")
                {
                    rowCells.Add(r.ReviewStatus.ToString());
                }
                else
                {
                    rowCells.Add("—");
                }
            }
            rows.Add(rowCells);
        }

        return (headers, rows);
    }

    private static int ResolveChapterNumber(
        Domain.Writer.ResearchDocumentSection? sec,
        List<Domain.Writer.ResearchDocumentSection> allSections)
    {
        if (sec is null) return 1;
        var cur = sec;
        while (cur.ParentSectionId.HasValue)
        {
            var parent = allSections.FirstOrDefault(s => s.Id == cur.ParentSectionId.Value);
            if (parent is null) break;
            cur = parent;
        }

        if (!string.IsNullOrWhiteSpace(cur.DisplayNumber))
        {
            var match = LeadingChapterNumberRegex().Match(cur.DisplayNumber.Trim());
            if (match.Success && int.TryParse(match.Groups[1].Value, out var n) && n > 0)
            {
                return n;
            }
        }

        var topLevels = allSections.Where(s => !s.ParentSectionId.HasValue).OrderBy(s => s.DisplayOrder).ToList();
        var idx = topLevels.FindIndex(s => s.Id == cur.Id);
        return idx >= 0 ? idx + 1 : 1;
    }

    private static string FormatSectionTitle(Domain.Writer.ResearchDocumentSection sec) =>
        string.IsNullOrWhiteSpace(sec.DisplayNumber) ? sec.Title : $"{sec.DisplayNumber} {sec.Title}";

    private static List<string> DeserializeHeaders(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<string>>(json, JsonOpts) ?? []; }
        catch { return []; }
    }

    private static List<IReadOnlyList<string>> DeserializeRows(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            var raw = JsonSerializer.Deserialize<List<List<string>>>(json, JsonOpts) ?? [];
            return raw.Cast<IReadOnlyList<string>>().ToList();
        }
        catch { return []; }
    }

    private async Task AuthorizeWorkspaceAsync(Guid workspaceId, bool requireWritable, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || currentUser.ResearcherId is null || currentUser.IsLocked)
        {
            throw new UnauthorizedAccessException("An active unlocked session is required to access workspace data.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ws = await db.Workspaces.AsNoTracking()
            .FirstOrDefaultAsync(w => w.Id == workspaceId, ct)
            .ConfigureAwait(false)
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
