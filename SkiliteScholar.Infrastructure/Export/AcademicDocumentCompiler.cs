using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Literature;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Export;

/// <summary>
/// Centralized, deterministic, offline (0 AI calls) Academic Document Compilation &amp; Pagination Engine.
/// Produces an immutable <see cref="CompiledDocumentSnapshot"/> whose paginated pages drive BOTH
/// the Desktop Document Preview and PDF Export, and whose structured hierarchy drives DOCX Export.
/// </summary>
public sealed partial class AcademicDocumentCompiler(
    IDbContextFactory<ScholarDbContext> dbFactory,
    ICurrentUserContext currentUser,
    IDocumentExportProfileService profileService,
    IDocumentFigureService figureService,
    IDocumentTableService tableService,
    ICitationFormattingEngine citationFormatter,
    IUnifiedReferenceLibraryService referenceLibrary,
    IManuscriptReviewService manuscriptReview,
    TimeProvider timeProvider) : IAcademicDocumentCompiler
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    [GeneratedRegex(@"\[(\d+)\]", RegexOptions.Compiled)]
    private static partial Regex NumericCitationRegex();

    public async Task<CompiledDocumentSnapshot> CompileAsync(
        ExportCompilationRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        await AuthorizeWorkspaceAsync(request.WorkspaceId, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var ws = await db.Workspaces.AsNoTracking()
            .FirstAsync(w => w.Id == request.WorkspaceId, ct)
            .ConfigureAwait(false);

        var doc = await db.ResearchDocuments
            .AsNoTracking()
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == request.WorkspaceId, ct)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Research document has not been initialized yet. Open Research Writer first.");

        var profile = await profileService.GetOrInitializeProfileAsync(request.WorkspaceId, ct).ConfigureAwait(false);
        var activeTemplate = await db.ResearchTemplates
            .AsNoTracking()
            .Include(t => t.Sections)
            .FirstOrDefaultAsync(t => t.WorkspaceId == request.WorkspaceId && t.Status == TemplateStatus.Active, ct)
            .ConfigureAwait(false);

        var effectiveStyle = request.CitationStyleOverride ?? doc.CitationStyle;

        var allActiveSections = DocumentHierarchyHelper.OrderHierarchically(
            doc.Sections.Where(s => !s.IsArchivedByTemplateSync));

        // Resolve requested export scope (preserving hierarchical parent-before-child order, no duplicates)
        var (scopedSections, scopeDescription) = ResolveScopeSections(allActiveSections, request);
        scopedSections = DocumentHierarchyHelper.OrderHierarchically(scopedSections);
        var scopedSectionIds = scopedSections.Select(s => s.Id).ToHashSet();

        var includeCover = request.IncludeCoverPage ?? (request.Scope == ExportScopeKind.CompleteProject && profile.IncludeCoverPage);
        var includeToc = request.IncludeTableOfContents ?? (request.Scope == ExportScopeKind.CompleteProject && profile.IncludeTableOfContents);
        var includeLof = request.IncludeListOfFigures ?? (request.Scope == ExportScopeKind.CompleteProject && profile.IncludeListOfFigures);
        var includeLot = request.IncludeListOfTables ?? (request.Scope == ExportScopeKind.CompleteProject && profile.IncludeListOfTables);
        var includeRefs = request.IncludeReferences ?? profile.IncludeReferences;
        var includeAppendices = request.IncludeAppendices ?? (request.Scope == ExportScopeKind.CompleteProject && profile.IncludeAppendices);
        var includeWatermark = request.IncludeDraftWatermark ?? profile.IncludeDraftWatermark;

        if (!includeAppendices)
        {
            scopedSections = scopedSections.Where(s => s.Classification != SectionClassification.Appendix).ToList();
        }

        // Phase 7B.3 & 7B.4: Prevent duplicate empty canonical headings AND empty child subsection headings
        // whose heading/content is already authored inside the parent section's body (e.g. 1.4.1 / 1.4.2 inside 1.4).
        var sectionByIdMap = scopedSections.ToDictionary(s => s.Id);
        scopedSections = scopedSections.Where(s =>
        {
            var isEmpty = s.WordCount == 0 && string.IsNullOrWhiteSpace(s.PlainTextSnapshot);
            if (!isEmpty) return true;
            if (includeToc && IsNamedStructuralHeading(s.Title, "contents", "table of contents"))
                return false;
            if (includeLof && IsNamedStructuralHeading(s.Title, "list of figures"))
                return false;
            if (includeLot && IsNamedStructuralHeading(s.Title, "list of tables"))
                return false;
            if (includeRefs && (s.Classification == SectionClassification.References || IsNamedStructuralHeading(s.Title, "references", "bibliography")))
                return false;

            // Suppress redundant empty child subsection heading when its parent already embeds that subsection heading
            if (s.ParentSectionId.HasValue &&
                sectionByIdMap.TryGetValue(s.ParentSectionId.Value, out var parent) &&
                !string.IsNullOrWhiteSpace(parent.PlainTextSnapshot))
            {
                var normParent = NormalizeForHeadingMatch(parent.PlainTextSnapshot);
                var normChildTitle = NormalizeForHeadingMatch(s.Title);
                var normChildNum = NormalizeForHeadingMatch(s.DisplayNumber);
                if (!string.IsNullOrWhiteSpace(normChildTitle) &&
                    normParent.Contains(normChildTitle, StringComparison.OrdinalIgnoreCase) &&
                    (string.IsNullOrWhiteSpace(normChildNum) || normParent.Contains(normChildNum, StringComparison.OrdinalIgnoreCase)))
                {
                    return false;
                }
            }
            return true;
        }).ToList();
        scopedSectionIds = scopedSections.Select(s => s.Id).ToHashSet();

        // Load figures & tables scoped to exported sections
        var lofReport = await figureService.BuildListOfFiguresAsync(request.WorkspaceId, request.FigureNumberingMode, ct).ConfigureAwait(false);
        var allTables = await tableService.GetDocumentTablesAsync(request.WorkspaceId, doc.Id, request.TableNumberingMode, ct).ConfigureAwait(false);

        var scopedFigures = new List<CompiledFigureItem>();
        foreach (var f in lofReport.Entries.Where(e => scopedSectionIds.Contains(e.ResearchDocumentSectionId)))
        {
            byte[]? pngBytes = null;
            if (!string.IsNullOrWhiteSpace(f.RenderedPngFullPath) && File.Exists(f.RenderedPngFullPath))
            {
                pngBytes = await File.ReadAllBytesAsync(f.RenderedPngFullPath, ct).ConfigureAwait(false);
            }
            var (wPx, hPx) = TryReadPngDimensions(pngBytes);
            scopedFigures.Add(new CompiledFigureItem(
                f.Id,
                f.ResearchDocumentSectionId,
                f.FigureNumberLabel,
                f.Caption,
                f.SourceAttribution ?? string.Empty,
                f.AcademicExplanation,
                f.RenderedPngFullPath,
                pngBytes,
                wPx,
                hPx,
                IsLandscapeRecommended: wPx > 0 && hPx > 0 && (double)wPx / hPx > 1.75,
                PageNumber: 0));
        }

        var scopedTables = allTables
            .Where(t => scopedSectionIds.Contains(t.ResearchDocumentSectionId))
            .Select(t => new CompiledTableItem(
                t.Id,
                t.ResearchDocumentSectionId,
                t.FormattedLabel,
                t.Caption,
                t.SourceAttribution,
                t.Headers,
                t.Rows,
                IsLandscapeRecommended: t.Headers.Count >= 7,
                t.IsOutdated,
                PageNumber: 0))
            .ToList();

        // Compile citations & bibliography strictly for the exported scope
        var allDocAnchors = await db.DocumentCitationAnchors
            .AsNoTracking()
            .Where(a => a.WorkspaceId == request.WorkspaceId && a.ResearchDocumentId == doc.Id)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var allWorkspaceRefs = await referenceLibrary.ListForWorkspaceAsync(request.WorkspaceId, cancellationToken: ct).ConfigureAwait(false);
        var refById = allWorkspaceRefs.ToDictionary(r => r.Id);

        // Phase 7B.4: Identify which citation anchors (and their CitationGroupKey co-members) are ACTUALLY
        // referenced inside runs/list items:
        // - allDocVisiblyCitedAnchorIds (across allActiveSections) drives PreserveCompleteDocumentNumbering!
        // - scopedVisiblyCitedAnchorIds (across scopedSections) drives the exported bibliography so ghost anchors never leak!
        static HashSet<Guid> CollectCitedAnchors(IEnumerable<List<StructuredBlock>> blockLists)
        {
            var set = new HashSet<Guid>();
            foreach (var secBlocks in blockLists)
            {
                foreach (var blk in secBlocks)
                {
                    if (blk.Runs is { Count: > 0 })
                    {
                        foreach (var r in blk.Runs)
                            if (r.CitationAnchorId.HasValue) set.Add(r.CitationAnchorId.Value);
                    }
                    if (blk.ListItems is { Count: > 0 })
                    {
                        foreach (var item in blk.ListItems)
                            foreach (var r in item)
                                if (r.CitationAnchorId.HasValue) set.Add(r.CitationAnchorId.Value);
                    }
                }
            }
            return set;
        }

        var allRawBlocksBySectionId = allActiveSections.ToDictionary(s => s.Id, s => DeserializeBlocks(s.StructuredContentJson));
        var rawBlocksBySectionId = scopedSections.ToDictionary(s => s.Id, s => allRawBlocksBySectionId[s.Id]);
        var allDocVisiblyCitedAnchorIds = CollectCitedAnchors(allRawBlocksBySectionId.Values);
        var visiblyCitedAnchorIds = CollectCitedAnchors(rawBlocksBySectionId.Values);

        var allAnchorsById = allDocAnchors.ToDictionary(a => a.Id);
        var allDocVisiblyCitedGroupKeys = allDocVisiblyCitedAnchorIds
            .Where(allAnchorsById.ContainsKey)
            .Select(id => allAnchorsById[id].CitationGroupKey)
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .ToHashSet(StringComparer.Ordinal);
        var visiblyCitedGroupKeys = visiblyCitedAnchorIds
            .Where(allAnchorsById.ContainsKey)
            .Select(id => allAnchorsById[id].CitationGroupKey)
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .ToHashSet(StringComparer.Ordinal);

        // Compute complete-document numeric numbering map (first-appearance order in TRUE hierarchical order)
        var secOrderMap = allActiveSections.Select((s, i) => (s.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var completeOrderedRefIds = allDocAnchors
            .Where(a => a.ReferenceId.HasValue && (allDocVisiblyCitedAnchorIds.Count == 0 || allDocVisiblyCitedAnchorIds.Contains(a.Id) || allDocVisiblyCitedGroupKeys.Contains(a.CitationGroupKey)))
            .OrderBy(a => secOrderMap.TryGetValue(a.ResearchDocumentSectionId, out var o) ? o : int.MaxValue)
            .ThenBy(a => a.PositionOrder)
            .ThenBy(a => a.CreatedUtc)
            .Select(a => a.ReferenceId!.Value)
            .Distinct()
            .ToList();
        var completeNumberMap = completeOrderedRefIds
            .Select((id, idx) => (id, idx + 1))
            .ToDictionary(x => x.id, x => x.Item2);

        var scopedAnchors = allDocAnchors
            .Where(a => scopedSectionIds.Contains(a.ResearchDocumentSectionId) &&
                        (visiblyCitedAnchorIds.Count == 0 || visiblyCitedAnchorIds.Contains(a.Id) || visiblyCitedGroupKeys.Contains(a.CitationGroupKey)))
            .OrderBy(a => secOrderMap.TryGetValue(a.ResearchDocumentSectionId, out var o) ? o : int.MaxValue)
            .ThenBy(a => a.PositionOrder)
            .ThenBy(a => a.CreatedUtc)
            .ToList();

        var anchorsByGroupKey = scopedAnchors
            .Where(a => !string.IsNullOrWhiteSpace(a.CitationGroupKey))
            .GroupBy(a => a.CitationGroupKey)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        var scopedRefIds = scopedAnchors.Where(a => a.ReferenceId.HasValue).Select(a => a.ReferenceId!.Value).Distinct().ToList();
        var activeNumberMap = request.CitationPolicy == PartialExportCitationPolicy.RenumberWithinSelection
            ? scopedRefIds.Select((id, idx) => (id, idx + 1)).ToDictionary(x => x.id, x => x.Item2)
            : completeNumberMap;

        var citedRefs = scopedRefIds
            .Where(refById.ContainsKey)
            .Select(id => refById[id])
            .ToList();
        var yearSuffixMap = effectiveStyle is CitationStyleOption.APA or CitationStyleOption.Harvard or CitationStyleOption.Chicago
            ? citationFormatter.ComputeAuthorYearDisambiguationSuffixes(citedRefs)
            : (IReadOnlyDictionary<Guid, string>)new Dictionary<Guid, string>();

        var bibliography = new List<CompiledBibliographyEntry>();
        foreach (var refId in scopedRefIds)
        {
            if (!refById.TryGetValue(refId, out var wRef)) continue;
            var num = activeNumberMap.TryGetValue(refId, out var n) ? n : bibliography.Count + 1;
            yearSuffixMap.TryGetValue(refId, out var suffix);
            var formatted = citationFormatter.FormatBibliographyEntry(effectiveStyle, wRef, num, suffix);
            bibliography.Add(new CompiledBibliographyEntry(refId, num, formatted, $"[{num}]"));
        }

        if (effectiveStyle is CitationStyleOption.APA or CitationStyleOption.Harvard or CitationStyleOption.Chicago or CitationStyleOption.MLA)
        {
            bibliography = bibliography.OrderBy(b => b.FormattedReference, StringComparer.OrdinalIgnoreCase).ToList();
        }
        else
        {
            bibliography = bibliography.OrderBy(b => b.DisplayOrder).ToList();
        }

        // Build compiled section items with live citation policy, full citation group preservation,
        // adjacent duplicate citation merging, duplicate-heading stripping & list grouping applied
        var anchorById = scopedAnchors.ToDictionary(a => a.Id);
        var compiledSections = new List<CompiledSectionItem>();
        foreach (var sec in scopedSections)
        {
            var blocks = rawBlocksBySectionId[sec.Id];
            blocks = ManuscriptSanitizationAndCitationResolver.StripDuplicateLeadingHeading(blocks, sec.DisplayNumber, sec.Title).ToList();
            blocks = ManuscriptSanitizationAndCitationResolver.GroupConsecutiveListBlocks(blocks).ToList();
            var rewrittenBlocks = RewriteBlocksForCitationStyle(blocks, anchorById, anchorsByGroupKey, refById, activeNumberMap, yearSuffixMap, effectiveStyle);
            var plainParts = new List<string>();
            foreach (var b in rewrittenBlocks)
            {
                if (b.Runs is { Count: > 0 })
                {
                    plainParts.Add(string.Concat(b.Runs.Select(r => r.Text)));
                }
                else if (b.ListItems is { Count: > 0 })
                {
                    var isNumbered = string.Equals(b.BlockType, "numbered_list", StringComparison.OrdinalIgnoreCase);
                    for (var li = 0; li < b.ListItems.Count; li++)
                    {
                        var prefix = isNumbered ? $"{li + 1}. " : "• ";
                        plainParts.Add(prefix + string.Concat(b.ListItems[li].Select(r => r.Text)));
                    }
                }
            }
            var plain = string.Join("\n\n", plainParts);
            var fullHeading = string.IsNullOrWhiteSpace(sec.DisplayNumber) ? sec.Title : $"{sec.DisplayNumber} {sec.Title}";

            compiledSections.Add(new CompiledSectionItem(
                sec.Id,
                sec.ParentSectionId,
                sec.DisplayNumber ?? string.Empty,
                sec.Title,
                fullHeading,
                sec.NestingLevel,
                sec.Classification,
                rewrittenBlocks,
                plain,
                sec.WordCount,
                StartPageNumber: 0));
        }

        // Pre-Export Validation (integrates ManuscriptReviewService + export-specific checks)
        var validation = await BuildValidationReportAsync(
            request, profile, includeCover, compiledSections, scopedFigures, scopedTables, scopedAnchors, refById, ct)
            .ConfigureAwait(false);

        // Deterministic Two-Pass Academic Pagination
        var (pages, tocEntries, finalFigures, finalTables, finalSections) = PaginateDocument(
            profile, request, includeCover, includeToc, includeLof, includeLot, includeRefs, includeWatermark,
            compiledSections, scopedFigures, scopedTables, bibliography);

        var docRevision = Math.Max(1, doc.Sections.Sum(s => s.ConcurrencyVersion));

        return new CompiledDocumentSnapshot(
            Guid.NewGuid(),
            request.WorkspaceId,
            doc.Id,
            docRevision,
            ws.Title,
            !string.IsNullOrWhiteSpace(profile.ResearchTitle) ? profile.ResearchTitle : doc.Title,
            scopeDescription,
            effectiveStyle,
            request.CitationPolicy,
            timeProvider.GetUtcNow(),
            profile,
            request,
            validation,
            finalSections,
            tocEntries,
            finalFigures,
            finalTables,
            bibliography,
            pages);
    }

    // ─── Scope Resolution ─────────────────────────────────────────────────────

    private static (List<ResearchDocumentSection> Sections, string Description) ResolveScopeSections(
        List<ResearchDocumentSection> allSections,
        ExportCompilationRequest request)
    {
        if (request.Scope == ExportScopeKind.CompleteProject)
        {
            return (allSections, "Complete Academic Project");
        }

        if (request.Scope == ExportScopeKind.IndividualSection && request.TargetSectionId.HasValue)
        {
            var root = allSections.FirstOrDefault(s => s.Id == request.TargetSectionId.Value)
                ?? throw new InvalidOperationException("Selected export section was not found.");
            var list = new List<ResearchDocumentSection> { root };
            if (request.IncludeSubsections)
            {
                CollectDescendants(allSections, root.Id, list);
            }
            var label = string.IsNullOrWhiteSpace(root.DisplayNumber) ? root.Title : $"{root.DisplayNumber} {root.Title}";
            return (list.OrderBy(s => s.DisplayOrder).ToList(), $"Section: {label}");
        }

        if (request.Scope == ExportScopeKind.IndividualChapter && request.TargetSectionId.HasValue)
        {
            var root = allSections.FirstOrDefault(s => s.Id == request.TargetSectionId.Value)
                ?? throw new InvalidOperationException("Selected export chapter was not found.");
            var list = new List<ResearchDocumentSection> { root };
            CollectDescendants(allSections, root.Id, list);
            var label = string.IsNullOrWhiteSpace(root.DisplayNumber) ? root.Title : $"{root.DisplayNumber} {root.Title}";
            return (list.OrderBy(s => s.DisplayOrder).ToList(), $"Chapter: {label}");
        }

        if (request.Scope == ExportScopeKind.SelectedChapters && request.SelectedChapterIds is { Count: > 0 })
        {
            var set = new HashSet<Guid>();
            var list = new List<ResearchDocumentSection>();
            foreach (var chId in request.SelectedChapterIds)
            {
                var root = allSections.FirstOrDefault(s => s.Id == chId);
                if (root is null || !set.Add(root.Id)) continue;
                list.Add(root);
                var desc = new List<ResearchDocumentSection>();
                CollectDescendants(allSections, root.Id, desc);
                foreach (var d in desc)
                {
                    if (set.Add(d.Id)) list.Add(d);
                }
            }
            return (list.OrderBy(s => s.DisplayOrder).ToList(), $"Selected Chapters ({request.SelectedChapterIds.Count})");
        }

        return (allSections, "Complete Academic Project");
    }

    private static bool IsNamedStructuralHeading(string? title, params string[] names)
    {
        if (string.IsNullOrWhiteSpace(title)) return false;
        var trimmed = title.Trim();
        return names.Any(n => string.Equals(trimmed, n, StringComparison.OrdinalIgnoreCase));
    }

    private static void CollectDescendants(List<ResearchDocumentSection> all, Guid parentId, List<ResearchDocumentSection> acc)
    {
        foreach (var child in all.Where(s => s.ParentSectionId == parentId).OrderBy(s => s.DisplayOrder))
        {
            acc.Add(child);
            CollectDescendants(all, child.Id, acc);
        }
    }

    // ─── Pre-Export Validation ────────────────────────────────────────────────

    private async Task<ExportValidationReportDto> BuildValidationReportAsync(
        ExportCompilationRequest request,
        DocumentExportProfileDto profile,
        bool includeCover,
        List<CompiledSectionItem> sections,
        List<CompiledFigureItem> figures,
        List<CompiledTableItem> tables,
        List<DocumentCitationAnchor> scopedAnchors,
        Dictionary<Guid, WorkspaceReferenceDto> refById,
        CancellationToken ct)
    {
        var issues = new List<ExportValidationIssueDto>();

        if (sections.Count == 0)
        {
            issues.Add(new("EXP_NO_SECTIONS", "Document Structure", "No document sections matched the selected export scope.", null, IsBlockingError: true, "Select a valid chapter, section, or complete project scope."));
        }

        if (includeCover)
        {
            if (string.IsNullOrWhiteSpace(profile.ResearchTitle))
                issues.Add(new("EXP_COVER_TITLE", "Cover Page", "Cover page Research Title is empty.", "Cover Page", false, "Set the Research Title in the Cover Page Designer."));
            if (string.IsNullOrWhiteSpace(profile.InstitutionName))
                issues.Add(new("EXP_COVER_INST", "Cover Page", "Cover page Institution Name is empty.", "Cover Page", false, "Set your Institution Name in the Cover Page Designer."));
            if (string.IsNullOrWhiteSpace(profile.StudentName))
                issues.Add(new("EXP_COVER_STUDENT", "Cover Page", "Cover page Student Name is empty.", "Cover Page", false, "Set the Student Name in the Cover Page Designer."));
        }

        // Check figures for missing PNG files or empty captions
        foreach (var fig in figures)
        {
            if (fig.PngBytes is null || fig.PngBytes.Length == 0)
            {
                issues.Add(new("EXP_MISSING_FIGURE_IMG", "Missing Image", $"{fig.FormattedLabel} (\"{fig.Caption}\") is missing its rendered PNG image file on disk.", null, IsBlockingError: true, "Open Diagram Studio and re-save or re-render this diagram before exporting."));
            }
            if (string.IsNullOrWhiteSpace(fig.Caption))
            {
                issues.Add(new("EXP_MISSING_FIG_CAPTION", "Missing Caption", $"{fig.FormattedLabel} has no academic caption.", null, false, "Add a descriptive figure caption."));
            }
        }

        // Check tables for outdated matrix links or missing captions
        foreach (var tbl in tables)
        {
            if (tbl.IsOutdated)
            {
                issues.Add(new("EXP_OUTDATED_TABLE", "Outdated Linked Table", $"{tbl.FormattedLabel} (\"{tbl.Caption}\") is out of date with its source Literature Matrix.", null, false, "Sync linked tables in Research Writer or Literature Review Matrix."));
            }
            if (string.IsNullOrWhiteSpace(tbl.Caption))
            {
                issues.Add(new("EXP_MISSING_TBL_CAPTION", "Missing Caption", $"{tbl.FormattedLabel} has no academic caption.", null, false, "Add a table caption."));
            }
        }

        // Check for unresolved internal evidence markers ([E1], [E2], etc.) in manuscript sections
        foreach (var sec in sections)
        {
            var unresolved = ManuscriptSanitizationAndCitationResolver.FindUnresolvedEvidenceMarkers(sec.Blocks);
            if (unresolved.Count > 0)
            {
                var distinctMarkers = string.Join(", ", unresolved.Select(u => u.Marker).Distinct().Take(6));
                issues.Add(new(
                    "EXP_UNRESOLVED_EVIDENCE_MARKER",
                    "Citation Problems",
                    $"Section \"{sec.FullHeading}\" contains {unresolved.Count} unresolved internal evidence marker(s): {distinctMarkers}.",
                    sec.FullHeading,
                    IsBlockingError: false,
                    "Open Research Writer and replace or re-link these evidence markers with verified citations before final submission."));
            }
        }

        // Check broken citations or incomplete reference metadata in exported scope
        foreach (var a in scopedAnchors)
        {
            if (!a.ReferenceId.HasValue || !refById.TryGetValue(a.ReferenceId.Value, out var r))
            {
                issues.Add(new("EXP_BROKEN_CITATION", "Broken Citation", $"A citation anchor references missing source ID {a.ReferenceId}.", null, false, "Remove or re-link the broken citation in Research Writer."));
            }
            else if (string.IsNullOrWhiteSpace(r.Title) || !r.PublicationYear.HasValue)
            {
                issues.Add(new("EXP_INCOMPLETE_REF", "Incomplete Reference Metadata", $"Cited reference \"{r.Title}\" is missing publication year or core metadata.", null, false, "Complete reference metadata in References & Citations."));
            }
        }

        // Integrate existing deterministic ManuscriptReviewService findings
        try
        {
            var review = await manuscriptReview.RunOfflineReviewAsync(request.WorkspaceId, ManuscriptReviewScope.FullManuscript, null, ct).ConfigureAwait(false);
            foreach (var f in review.Findings.Where(x => x.Status == ReviewFindingStatus.Open).Take(25))
            {
                var isBlocking = f.Severity == ReviewSeverity.Error && f.Category.Contains("Broken", StringComparison.OrdinalIgnoreCase);
                if (!issues.Any(i => i.Category == f.Category && i.Message == f.Explanation))
                {
                    issues.Add(new($"REV_{f.Category.Replace(" ", "_").ToUpperInvariant()}", f.Category, f.Explanation, f.SectionHeading, isBlocking, f.RecommendedCorrection));
                }
            }
        }
        catch
        {
            // Never block compilation if review telemetry fails on an uninitialized sub-artifact
        }

        var blocking = issues.Count(i => i.IsBlockingError);
        var warnings = issues.Count(i => !i.IsBlockingError);
        return new ExportValidationReportDto(blocking > 0, blocking, warnings, issues);
    }

    // ─── Two-Pass Deterministic Pagination Engine ─────────────────────────────

    private static (
        List<CompiledDocumentPage> Pages,
        List<CompiledTocEntry> TocEntries,
        List<CompiledFigureItem> Figures,
        List<CompiledTableItem> Tables,
        List<CompiledSectionItem> Sections) PaginateDocument(
        DocumentExportProfileDto profile,
        ExportCompilationRequest request,
        bool includeCover,
        bool includeToc,
        bool includeLof,
        bool includeLot,
        bool includeRefs,
        bool includeWatermark,
        List<CompiledSectionItem> sections,
        List<CompiledFigureItem> figures,
        List<CompiledTableItem> tables,
        List<CompiledBibliographyEntry> bibliography)
    {
        var (pageW, pageH) = GetPageDimensionsPt(profile.PaperSize, profile.Orientation == PageOrientationKind.Landscape);
        var usableH = pageH - (profile.MarginTopInches + profile.MarginBottomInches) * 72.0 - 48.0; // reserve header/footer
        var usableW = pageW - (profile.MarginLeftInches + profile.MarginRightInches) * 72.0;

        // Pass 1: Build preliminary pages (with placeholder TOC/LOF/LOT) + main pages to discover exact page numbers
        var prelimPages = new List<CompiledDocumentPage>();
        var prelimNumber = profile.PreliminaryStartPage;
        var physicalIdx = 1;

        if (includeCover)
        {
            var coverBlocks = BuildCoverPageBlocks(profile);
            prelimPages.Add(new CompiledDocumentPage(
                physicalIdx++, string.Empty, IsCoverPage: true, IsPreliminary: true, IsLandscape: false,
                "Cover Page", string.Empty, string.Empty, includeWatermark, coverBlocks));
        }

        void AddPrelimTextPage(string heading, string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return;
            var blocks = new List<CompiledPageBlock>
            {
                new("heading1", heading.ToUpperInvariant(), Bold: true, Alignment: "Center", FontSizePt: profile.BodyFontSizePt + 2, SpaceAfterPt: 14)
            };
            foreach (var para in body.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                blocks.Add(new("paragraph", para, Alignment: "Justify", FontSizePt: profile.BodyFontSizePt, SpaceAfterPt: profile.ParagraphSpacingAfterPt));
            }
            prelimPages.Add(new CompiledDocumentPage(
                physicalIdx++, ToRoman(prelimNumber++), false, true, false,
                heading, profile.HeaderText, profile.FooterText, includeWatermark, blocks));
        }

        if (request.Scope == ExportScopeKind.CompleteProject)
        {
            if (profile.IncludeDeclaration) AddPrelimTextPage("Declaration", profile.DeclarationText);
            if (profile.IncludeCertification) AddPrelimTextPage("Certification", profile.CertificationText);
            if (profile.IncludeDedication) AddPrelimTextPage("Dedication", profile.DedicationText);
            if (profile.IncludeAcknowledgements) AddPrelimTextPage("Acknowledgements", profile.AcknowledgementsText);
            if (profile.IncludeAbstract) AddPrelimTextPage("Abstract", profile.AbstractText);
            if (profile.IncludeListOfAbbreviations && profile.Abbreviations.Count > 0)
            {
                var abbrBody = string.Join("\n\n", profile.Abbreviations.Select(a => $"{a.Acronym} — {a.FullForm}"));
                AddPrelimTextPage("List of Abbreviations", abbrBody);
            }
        }

        // Reserve TOC, LOF, LOT preliminary page slots (will be filled in Pass 2 with exact computed page numbers!)
        var tocPageIndexInPrelim = -1;
        var lofPageIndexInPrelim = -1;
        var lotPageIndexInPrelim = -1;

        if (includeToc)
        {
            tocPageIndexInPrelim = prelimPages.Count;
            prelimPages.Add(new CompiledDocumentPage(
                physicalIdx++, ToRoman(prelimNumber++), false, true, false,
                "Table of Contents", profile.HeaderText, profile.FooterText, includeWatermark, []));
        }

        if (includeLof && figures.Count > 0)
        {
            lofPageIndexInPrelim = prelimPages.Count;
            prelimPages.Add(new CompiledDocumentPage(
                physicalIdx++, ToRoman(prelimNumber++), false, true, false,
                "List of Figures", profile.HeaderText, profile.FooterText, includeWatermark, []));
        }

        if (includeLot && tables.Count > 0)
        {
            lotPageIndexInPrelim = prelimPages.Count;
            prelimPages.Add(new CompiledDocumentPage(
                physicalIdx++, ToRoman(prelimNumber++), false, true, false,
                "List of Tables", profile.HeaderText, profile.FooterText, includeWatermark, []));
        }

        // Main document pages (Arabic numerals starting at profile.MainStartPage)
        var mainPages = new List<CompiledDocumentPage>();
        var arabicNum = profile.MainStartPage;
        var curBlocks = new List<CompiledPageBlock>();
        var curY = 0.0;
        var curBanner = sections.FirstOrDefault()?.FullHeading ?? profile.ResearchTitle;
        var curIsLandscape = profile.Orientation == PageOrientationKind.Landscape;

        void FlushMainPage(bool nextLandscape = false)
        {
            if (curBlocks.Count == 0)
            {
                curIsLandscape = nextLandscape;
                return;
            }
            mainPages.Add(new CompiledDocumentPage(
                physicalIdx++, arabicNum.ToString(), false, false, curIsLandscape,
                curBanner, profile.HeaderText, profile.FooterText, includeWatermark, curBlocks.ToList()));
            arabicNum++;
            curBlocks.Clear();
            curY = 0.0;
            curIsLandscape = nextLandscape;
        }

        var updatedSections = new List<CompiledSectionItem>();
        var updatedFigures = new List<CompiledFigureItem>();
        var updatedTables = new List<CompiledTableItem>();
        var tocEntries = new List<CompiledTocEntry>();

        var figBySec = figures.GroupBy(f => f.SectionId).ToDictionary(g => g.Key, g => g.ToList());
        var tblBySec = tables.GroupBy(t => t.SectionId).ToDictionary(g => g.Key, g => g.ToList());

        foreach (var sec in sections)
        {
            var isTopChapter = !sec.ParentSectionId.HasValue;
            if (isTopChapter && profile.ChapterPageBreaks && curBlocks.Count > 0)
            {
                FlushMainPage();
            }

            // Keep heading with at least 48pt of following content
            var headingH = sec.NestingLevel == 0 ? 34.0 : 24.0;
            if (curY + headingH + 48.0 > usableH && curBlocks.Count > 0)
            {
                FlushMainPage();
            }

            if (isTopChapter) curBanner = sec.FullHeading;
            var secStartArabic = arabicNum;
            var secPhysicalPage = physicalIdx;

            var headingKind = sec.NestingLevel switch
            {
                0 => "heading1",
                1 => "heading2",
                _ => "heading3"
            };
            var headingFont = sec.NestingLevel switch
            {
                0 => profile.BodyFontSizePt + 3.0,
                1 => profile.BodyFontSizePt + 1.5,
                _ => profile.BodyFontSizePt + 0.5
            };

            curBlocks.Add(new CompiledPageBlock(headingKind, sec.FullHeading, Bold: true, FontSizePt: headingFont, SpaceAfterPt: 8.0));
            curY += headingH;

            if (sec.NestingLevel + 1 <= profile.HeadingDepthForToc)
            {
                tocEntries.Add(new CompiledTocEntry(sec.SectionId, sec.FullHeading, sec.NestingLevel, secStartArabic.ToString(), secPhysicalPage, false));
            }

            updatedSections.Add(sec with { StartPageNumber = secStartArabic });

            // Render structured prose and list blocks
            foreach (var blk in sec.Blocks)
            {
                if (blk.BlockType is "image" or "table") continue; // figures & tables rendered from canonical anchors below

                if (blk.ListItems is { Count: > 0 })
                {
                    var isNumbered = string.Equals(blk.BlockType, "numbered_list", StringComparison.OrdinalIgnoreCase);
                    for (var li = 0; li < blk.ListItems.Count; li++)
                    {
                        var itemText = string.Concat(blk.ListItems[li].Select(r => r.Text));
                        if (string.IsNullOrWhiteSpace(itemText)) continue;
                        var line = (isNumbered ? $"{li + 1}. " : "• ") + itemText;
                        var estHeight = EstimateParagraphHeightPt(line, profile.BodyFontSizePt, profile.LineSpacing, usableW - 18.0) + 4.0;
                        if (curY + estHeight > usableH && curBlocks.Count > 0)
                        {
                            FlushMainPage();
                        }
                        curBlocks.Add(new CompiledPageBlock(
                            "paragraph", line,
                            Alignment: "Left",
                            FontSizePt: profile.BodyFontSizePt,
                            SpaceAfterPt: 4.0,
                            IndentLevel: 1));
                        curY += estHeight;
                    }
                    continue;
                }

                var text = blk.Runs is { Count: > 0 } ? string.Concat(blk.Runs.Select(r => r.Text)) : string.Empty;
                if (string.IsNullOrWhiteSpace(text)) continue;

                var estHeightP = EstimateParagraphHeightPt(text, profile.BodyFontSizePt, profile.LineSpacing, usableW) + profile.ParagraphSpacingAfterPt;
                if (curY + estHeightP > usableH && curBlocks.Count > 0)
                {
                    FlushMainPage();
                }

                curBlocks.Add(new CompiledPageBlock(
                    "paragraph", text,
                    Alignment: blk.Alignment ?? "Justify",
                    FontSizePt: profile.BodyFontSizePt,
                    SpaceAfterPt: profile.ParagraphSpacingAfterPt));
                curY += estHeightP;
            }

            // Render linked Figures for this section (keeping caption + image together)
            if (figBySec.TryGetValue(sec.SectionId, out var secFigs))
            {
                foreach (var fig in secFigs)
                {
                    var figHeightPt = ComputeFigureRenderHeightPt(fig.WidthPx, fig.HeightPx, usableW) + 38.0;
                    if (curY + figHeightPt > usableH && curBlocks.Count > 0)
                    {
                        FlushMainPage(fig.IsLandscapeRecommended);
                    }

                    var placedFig = fig with { PageNumber = arabicNum };
                    updatedFigures.Add(placedFig);
                    curBlocks.Add(new CompiledPageBlock("figure", $"{fig.FormattedLabel}: {fig.Caption}", Bold: true, Alignment: "Center", FontSizePt: profile.BodyFontSizePt - 1.0, SpaceAfterPt: 10.0, Figure: placedFig));
                    curY += figHeightPt;
                }
            }

            // Render linked Academic Tables for this section (splitting multi-page tables with repeated headers)
            if (tblBySec.TryGetValue(sec.SectionId, out var secTbls))
            {
                foreach (var tbl in secTbls)
                {
                    if (tbl.IsLandscapeRecommended && !curIsLandscape && curBlocks.Count > 0)
                    {
                        FlushMainPage(nextLandscape: true);
                    }

                    var placedTbl = tbl with { PageNumber = arabicNum };
                    updatedTables.Add(placedTbl);

                    var totalRows = Math.Max(1, tbl.Rows.Count);
                    var rowCursor = 0;
                    var rowHeightPt = 24.0;
                    var headerHeightPt = 28.0;

                    while (rowCursor < totalRows)
                    {
                        var available = usableH - curY - headerHeightPt - 28.0;
                        if (available < rowHeightPt && curBlocks.Count > 0)
                        {
                            FlushMainPage(tbl.IsLandscapeRecommended);
                            available = usableH - headerHeightPt - 28.0;
                        }

                        var rowsThatFit = Math.Max(1, Math.Min(totalRows - rowCursor, (int)(available / rowHeightPt)));
                        var captionPrefix = rowCursor == 0 ? $"{tbl.FormattedLabel}: {tbl.Caption}" : $"{tbl.FormattedLabel} (continued): {tbl.Caption}";
                        curBlocks.Add(new CompiledPageBlock(
                            "table", captionPrefix, Bold: true, FontSizePt: profile.BodyFontSizePt - 1.0, SpaceAfterPt: 10.0,
                            Table: placedTbl, TableStartRowIndex: rowCursor, TableRowCount: rowsThatFit));
                        curY += headerHeightPt + rowsThatFit * rowHeightPt + 24.0;
                        rowCursor += rowsThatFit;

                        if (rowCursor < totalRows)
                        {
                            FlushMainPage(tbl.IsLandscapeRecommended);
                        }
                    }

                    if (tbl.IsLandscapeRecommended)
                    {
                        FlushMainPage(nextLandscape: false);
                    }
                }
            }
        }

        // References / Bibliography section
        if (includeRefs && bibliography.Count > 0)
        {
            if (curBlocks.Count > 0) FlushMainPage();
            curBanner = "References";
            var refStartArabic = arabicNum;
            tocEntries.Add(new CompiledTocEntry(null, "References", 0, refStartArabic.ToString(), physicalIdx, false));
            curBlocks.Add(new CompiledPageBlock("heading1", "REFERENCES", Bold: true, Alignment: "Left", FontSizePt: profile.BodyFontSizePt + 3.0, SpaceAfterPt: 12.0));
            curY += 34.0;

            foreach (var entry in bibliography)
            {
                var h = EstimateParagraphHeightPt(entry.FormattedReference, profile.BodyFontSizePt - 0.5, 1.25, usableW) + 6.0;
                if (curY + h > usableH && curBlocks.Count > 0)
                {
                    FlushMainPage();
                }
                curBlocks.Add(new CompiledPageBlock("reference", entry.FormattedReference, FontSizePt: profile.BodyFontSizePt - 0.5, SpaceAfterPt: 6.0));
                curY += h;
            }
        }

        FlushMainPage();

        // Pass 2: Populate TOC, LOF, and LOT preliminary pages with exact computed page numbers!
        if (tocPageIndexInPrelim >= 0)
        {
            var tocBlocks = new List<CompiledPageBlock>
            {
                new("heading1", "TABLE OF CONTENTS", Bold: true, Alignment: "Center", FontSizePt: profile.BodyFontSizePt + 2, SpaceAfterPt: 14)
            };
            foreach (var e in tocEntries)
            {
                tocBlocks.Add(new("toc_row", e.Label, Bold: e.Level == 0, FontSizePt: profile.BodyFontSizePt - 0.5, SpaceAfterPt: 4.0, IndentLevel: e.Level, RightLabel: e.FormattedPageNumber, TargetPhysicalPageIndex: e.PhysicalPageIndex));
            }
            prelimPages[tocPageIndexInPrelim] = prelimPages[tocPageIndexInPrelim] with { Blocks = tocBlocks };
        }

        if (lofPageIndexInPrelim >= 0)
        {
            var lofBlocks = new List<CompiledPageBlock>
            {
                new("heading1", "LIST OF FIGURES", Bold: true, Alignment: "Center", FontSizePt: profile.BodyFontSizePt + 2, SpaceAfterPt: 14)
            };
            foreach (var f in updatedFigures)
            {
                lofBlocks.Add(new("lof_row", $"{f.FormattedLabel}: {f.Caption}", FontSizePt: profile.BodyFontSizePt - 0.5, SpaceAfterPt: 5.0, RightLabel: f.PageNumber.ToString()));
            }
            prelimPages[lofPageIndexInPrelim] = prelimPages[lofPageIndexInPrelim] with { Blocks = lofBlocks };
        }

        if (lotPageIndexInPrelim >= 0)
        {
            var lotBlocks = new List<CompiledPageBlock>
            {
                new("heading1", "LIST OF TABLES", Bold: true, Alignment: "Center", FontSizePt: profile.BodyFontSizePt + 2, SpaceAfterPt: 14)
            };
            foreach (var t in updatedTables)
            {
                lotBlocks.Add(new("lot_row", $"{t.FormattedLabel}: {t.Caption}", FontSizePt: profile.BodyFontSizePt - 0.5, SpaceAfterPt: 5.0, RightLabel: t.PageNumber.ToString()));
            }
            prelimPages[lotPageIndexInPrelim] = prelimPages[lotPageIndexInPrelim] with { Blocks = lotBlocks };
        }

        var allPages = new List<CompiledDocumentPage>(prelimPages.Count + mainPages.Count);
        allPages.AddRange(prelimPages);
        allPages.AddRange(mainPages);

        return (allPages, tocEntries, updatedFigures, updatedTables, updatedSections);
    }

    private static List<CompiledPageBlock> BuildCoverPageBlocks(DocumentExportProfileDto p)
    {
        var list = new List<CompiledPageBlock>();
        if (!string.IsNullOrWhiteSpace(p.InstitutionName))
            list.Add(new("cover", p.InstitutionName.ToUpperInvariant(), Bold: true, Alignment: "Center", FontSizePt: 16, SpaceAfterPt: 8));
        if (!string.IsNullOrWhiteSpace(p.Faculty))
            list.Add(new("cover", p.Faculty.ToUpperInvariant(), Bold: true, Alignment: "Center", FontSizePt: 13, SpaceAfterPt: 4));
        if (!string.IsNullOrWhiteSpace(p.Department))
            list.Add(new("cover", p.Department.ToUpperInvariant(), Alignment: "Center", FontSizePt: 12, SpaceAfterPt: 24));

        list.Add(new("cover", (p.ResearchTitle ?? "ACADEMIC RESEARCH PROJECT").ToUpperInvariant(), Bold: true, Alignment: "Center", FontSizePt: 17, SpaceAfterPt: 28));

        if (!string.IsNullOrWhiteSpace(p.StudentName))
            list.Add(new("cover", $"BY\n{p.StudentName}", Bold: true, Alignment: "Center", FontSizePt: 13, SpaceAfterPt: 6));
        if (!string.IsNullOrWhiteSpace(p.IndexNumber))
            list.Add(new("cover", $"({p.IndexNumber})", Alignment: "Center", FontSizePt: 12, SpaceAfterPt: 24));

        if (!string.IsNullOrWhiteSpace(p.Qualification) || !string.IsNullOrWhiteSpace(p.Programme))
            list.Add(new("cover", $"A Project Report Submitted in Partial Fulfilment of the Requirements for the Award of {p.Qualification} in {p.Programme}".Trim(), Italic: true, Alignment: "Center", FontSizePt: 11.5, SpaceAfterPt: 22));

        if (!string.IsNullOrWhiteSpace(p.SupervisorName))
            list.Add(new("cover", $"SUPERVISOR: {p.SupervisorName}", Bold: true, Alignment: "Center", FontSizePt: 12, SpaceAfterPt: 18));

        if (!string.IsNullOrWhiteSpace(p.AcademicYear))
            list.Add(new("cover", $"ACADEMIC YEAR: {p.AcademicYear}", Alignment: "Center", FontSizePt: 11.5, SpaceAfterPt: 6));
        if (!string.IsNullOrWhiteSpace(p.SubmissionDate))
            list.Add(new("cover", p.SubmissionDate.ToUpperInvariant(), Bold: true, Alignment: "Center", FontSizePt: 12, SpaceAfterPt: 6));

        return list;
    }

    // ─── Citation Rewriting & Helpers ─────────────────────────────────────────

    private static string NormalizeForHeadingMatch(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        // Normalize ligatures (e.g. ﬁ -> fi) and whitespace
        var s = text.Replace("ﬁ", "fi", StringComparison.Ordinal).Replace("ﬂ", "fl", StringComparison.Ordinal);
        return Regex.Replace(s.Trim(), @"\s+", " ");
    }

    private List<StructuredBlock> RewriteBlocksForCitationStyle(
        List<StructuredBlock> blocks,
        Dictionary<Guid, DocumentCitationAnchor> anchorById,
        Dictionary<string, List<DocumentCitationAnchor>> anchorsByGroupKey,
        Dictionary<Guid, WorkspaceReferenceDto> refById,
        Dictionary<Guid, int> numberMap,
        IReadOnlyDictionary<Guid, string> yearSuffixMap,
        CitationStyleOption style)
    {
        List<StructuredInlineRun> RewriteRuns(IReadOnlyList<StructuredInlineRun> runs)
        {
            var updated = new List<StructuredInlineRun>(runs.Count);
            var i = 0;
            while (i < runs.Count)
            {
                var run = runs[i];
                if (run.CitationAnchorId.HasValue && anchorById.TryGetValue(run.CitationAnchorId.Value, out var firstAnchor))
                {
                    // Collect full citation group for this anchor PLUS any immediately adjacent citation runs
                    // separated only by ",", ";", or whitespace (prevents [2], [2] and [5], [5], [2] duplicates
                    // AND preserves all secondary references in multi-source groups like [5, 4, 6] -> [4, 5, 6]!).
                    var groupAnchors = new List<DocumentCitationAnchor>();
                    void AddAnchorAndGroup(DocumentCitationAnchor a)
                    {
                        if (!string.IsNullOrWhiteSpace(a.CitationGroupKey) &&
                            anchorsByGroupKey.TryGetValue(a.CitationGroupKey, out var members))
                        {
                            groupAnchors.AddRange(members);
                        }
                        else
                        {
                            groupAnchors.Add(a);
                        }
                    }

                    AddAnchorAndGroup(firstAnchor);
                    var j = i + 1;
                    while (j < runs.Count)
                    {
                        var next = runs[j];
                        if (next.CitationAnchorId.HasValue && anchorById.TryGetValue(next.CitationAnchorId.Value, out var nextAnchor))
                        {
                            AddAnchorAndGroup(nextAnchor);
                            j++;
                            continue;
                        }
                        // Check if separator between two adjacent citation runs (e.g., ", ", "; ", " ")
                        if (!next.CitationAnchorId.HasValue &&
                            string.IsNullOrWhiteSpace(next.Text.Trim(',', ';')) &&
                            j + 1 < runs.Count &&
                            runs[j + 1].CitationAnchorId.HasValue &&
                            anchorById.ContainsKey(runs[j + 1].CitationAnchorId!.Value))
                        {
                            j++;
                            continue;
                        }
                        break;
                    }

                    var seenKeys = new HashSet<(Guid RefId, string Locator)>();
                    var groupItems = new List<(WorkspaceReferenceDto Reference, int? AssignedNumber, string? YearSuffix, string? Locator)>();
                    foreach (var a in groupAnchors)
                    {
                        if (!a.ReferenceId.HasValue || !refById.TryGetValue(a.ReferenceId.Value, out var wRef)) continue;
                        var locKey = (a.Locator ?? string.Empty).Trim();
                        if (!seenKeys.Add((a.ReferenceId.Value, locKey))) continue;
                        var num = numberMap.TryGetValue(a.ReferenceId.Value, out var n) ? n : 1;
                        yearSuffixMap.TryGetValue(a.ReferenceId.Value, out var suffix);
                        groupItems.Add((wRef, num, suffix, a.Locator));
                    }

                    if (groupItems.Count > 0)
                    {
                        var formattedInline = citationFormatter.FormatInTextCitationGroup(
                            style, groupItems, firstAnchor.IsNarrative);
                        updated.Add(run with { Text = formattedInline });
                    }
                    else
                    {
                        updated.Add(run);
                    }

                    i = j;
                    continue;
                }

                updated.Add(run);
                i++;
            }
            return updated;
        }

        var result = new List<StructuredBlock>(blocks.Count);
        foreach (var blk in blocks)
        {
            var updatedRuns = blk.Runs is { Count: > 0 } ? ExpandInlineMarkdownRuns(RewriteRuns(blk.Runs)) : blk.Runs;
            IReadOnlyList<IReadOnlyList<StructuredInlineRun>>? updatedListItems = blk.ListItems;
            if (blk.ListItems is { Count: > 0 })
            {
                updatedListItems = blk.ListItems
                    .Select(item => (IReadOnlyList<StructuredInlineRun>)ExpandInlineMarkdownRuns(RewriteRuns(item)))
                    .ToList();
            }

            result.Add(blk with { Runs = updatedRuns, ListItems = updatedListItems });
        }
        return result;
    }

    /// <summary>
    /// Converts leaked raw Markdown **bold** and *italic* delimiters in prose runs into native structured
    /// formatting runs while never altering CitationAnchorId runs.
    /// </summary>
    public static List<StructuredInlineRun> ExpandInlineMarkdownRuns(IReadOnlyList<StructuredInlineRun> runs)
    {
        var output = new List<StructuredInlineRun>(runs.Count);
        foreach (var run in runs)
        {
            if (run.CitationAnchorId.HasValue || string.IsNullOrEmpty(run.Text) || (!run.Text.Contains("**", StringComparison.Ordinal) && !run.Text.Contains('*', StringComparison.Ordinal)))
            {
                output.Add(run);
                continue;
            }

            var matches = Regex.Matches(run.Text, @"\*\*(.+?)\*\*|\*(?!\s)(.+?)(?<!\s)\*");
            if (matches.Count == 0)
            {
                output.Add(run);
                continue;
            }

            var cursor = 0;
            foreach (Match m in matches)
            {
                if (m.Index > cursor)
                {
                    output.Add(run with { Text = run.Text[cursor..m.Index] });
                }

                if (m.Groups[1].Success)
                {
                    output.Add(run with { Text = m.Groups[1].Value, Bold = true });
                }
                else if (m.Groups[2].Success)
                {
                    output.Add(run with { Text = m.Groups[2].Value, Italic = true });
                }

                cursor = m.Index + m.Length;
            }

            if (cursor < run.Text.Length)
            {
                output.Add(run with { Text = run.Text[cursor..] });
            }
        }
        return output;
    }

    private static List<StructuredBlock> DeserializeBlocks(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<StructuredSectionContent>(json, JsonOpts)?.Blocks?.ToList() ?? [];
        }
        catch { return []; }
    }

    internal static (double WidthPt, double HeightPt) GetPageDimensionsPt(PaperSizeKind size, bool landscape)
    {
        var (w, h) = size switch
        {
            PaperSizeKind.Letter => (612.0, 792.0),
            PaperSizeKind.Legal => (612.0, 1008.0),
            _ => (595.28, 841.89) // A4
        };
        return landscape ? (h, w) : (w, h);
    }

    private static double EstimateParagraphHeightPt(string text, double fontSizePt, double lineSpacing, double usableWidthPt)
    {
        var charsPerLine = Math.Max(30, (int)(usableWidthPt / (fontSizePt * 0.52)));
        var lines = Math.Max(1, (int)Math.Ceiling(text.Length / (double)charsPerLine));
        return lines * fontSizePt * lineSpacing;
    }

    private static double ComputeFigureRenderHeightPt(int wPx, int hPx, double usableWidthPt)
    {
        if (wPx <= 0 || hPx <= 0) return 220.0;
        var targetW = Math.Min(usableWidthPt * 0.92, wPx * 0.75);
        var scaledH = targetW * hPx / wPx;
        return Math.Clamp(scaledH, 120.0, 340.0);
    }

    private static (int Width, int Height) TryReadPngDimensions(byte[]? png)
    {
        if (png is null || png.Length < 24) return (0, 0);
        if (png[0] != 0x89 || png[1] != 0x50 || png[2] != 0x4E || png[3] != 0x47) return (0, 0);
        var w = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
        var h = (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];
        return (w, h);
    }

    internal static string ToRoman(int number)
    {
        if (number <= 0) return string.Empty;
        var map = new (int Val, string Sym)[]
        {
            (1000, "m"), (900, "cm"), (500, "d"), (400, "cd"), (100, "c"), (90, "xc"),
            (50, "l"), (40, "xl"), (10, "x"), (9, "ix"), (5, "v"), (4, "iv"), (1, "i")
        };
        var sb = new StringBuilder();
        var n = number;
        foreach (var (val, sym) in map)
        {
            while (n >= val) { sb.Append(sym); n -= val; }
        }
        return sb.ToString();
    }

    private async Task AuthorizeWorkspaceAsync(Guid workspaceId, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || currentUser.ResearcherId is null || currentUser.IsLocked)
            throw new UnauthorizedAccessException("An active unlocked session is required.");
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ws = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == workspaceId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Workspace was not found.");
        if (ws.OwnerResearcherId != currentUser.ResearcherId.Value)
            throw new UnauthorizedAccessException("You do not have permission to access this workspace.");
    }
}
