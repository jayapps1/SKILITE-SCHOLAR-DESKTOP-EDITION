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
    TimeProvider timeProvider,
    SkiliteScholar.Application.Sources.IBibliographicIdentityService? identityService = null,
    SkiliteScholar.Application.Abstractions.Caching.IMemoryCacheService? memoryCache = null,
    ICompilationTimingObserver? timingObserver = null) : IAcademicDocumentCompiler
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
        var phaseStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        void RecordPhase(string phase)
        {
            if (timingObserver is null) return;
            timingObserver.Record(phase, System.Diagnostics.Stopwatch.GetElapsedTime(phaseStarted));
            phaseStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        }

        await AuthorizeWorkspaceAsync(request.WorkspaceId, ct).ConfigureAwait(false);
        RecordPhase("authorization");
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

        var starter = await db.ResearchStarters
            .AsNoTracking()
            .Include(s => s.CustomFields)
            .FirstOrDefaultAsync(s => s.WorkspaceId == request.WorkspaceId, ct)
            .ConfigureAwait(false);

        var effectiveStyle = request.CitationStyleOverride ?? doc.CitationStyle;

        var allActiveSections = DocumentHierarchyHelper.OrderHierarchically(
            doc.Sections.Where(s => !s.IsArchivedByTemplateSync));

        // Resolve requested export scope (preserving canonical complete-document DFS reading order even for non-consecutive subsets)
        var (scopedSections, scopeDescription) = ResolveScopeSections(allActiveSections, request);
        var canonicalIndex = allActiveSections.Select((s, idx) => (s.Id, idx)).ToDictionary(x => x.Id, x => x.idx);
        scopedSections = scopedSections
            .OrderBy(s => canonicalIndex.TryGetValue(s.Id, out var i) ? i : int.MaxValue)
            .ToList();
        var scopedSectionIds = scopedSections.Select(s => s.Id).ToHashSet();

        var includeCover = request.IncludeCoverPage ?? (request.Scope == ExportScopeKind.CompleteProject && profile.IncludeCoverPage);
        var includeToc = request.IncludeTableOfContents ?? (request.Scope == ExportScopeKind.CompleteProject && profile.IncludeTableOfContents);
        var includeLof = request.IncludeListOfFigures ?? (request.Scope == ExportScopeKind.CompleteProject && profile.IncludeListOfFigures);
        var includeLot = request.IncludeListOfTables ?? (request.Scope == ExportScopeKind.CompleteProject && profile.IncludeListOfTables);
        var includeRefs = request.BibliographyPolicy == BibliographyInclusionPolicy.ExcludeBibliography
            ? false
            : request.IncludeReferences ?? (request.Scope == ExportScopeKind.ReferencesOnly || profile.IncludeReferences);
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
                var hasMatchingTitle = !string.IsNullOrWhiteSpace(normChildTitle)
                    && normParent.Contains(normChildTitle, StringComparison.OrdinalIgnoreCase);
                var hasMatchingNumber = !string.IsNullOrWhiteSpace(normChildNum)
                    && parent.PlainTextSnapshot
                        .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                        .Any(line => line.TrimStart().StartsWith(s.DisplayNumber.Trim(), StringComparison.OrdinalIgnoreCase));
                if ((hasMatchingTitle && (string.IsNullOrWhiteSpace(normChildNum) || normParent.Contains(normChildNum, StringComparison.OrdinalIgnoreCase)))
                    || hasMatchingNumber)
                {
                    return false;
                }
            }
            return true;
        }).ToList();
        scopedSectionIds = scopedSections.Select(s => s.Id).ToHashSet();

        // Load figures & tables scoped to exported sections
        RecordPhase("load_document_profile_template_and_scope");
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
        RecordPhase("load_assets_and_references");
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
            var set = StructuredContentTraversal.EnumerateRuns(blockLists.SelectMany(b => b))
                .Where(r => r.CitationAnchorId.HasValue).Select(r => r.CitationAnchorId!.Value).ToHashSet();
            return set;
        }

        var allRawBlocksBySectionId = allActiveSections.ToDictionary(section => section.Id, section =>
            AcademicTableObjectNumbering.BindIdentities(DeserializeBlocks(section.StructuredContentJson),
                allTables.Where(t => t.ResearchDocumentSectionId == section.Id).Select(t =>
                    new AcademicTableIdentity(t.Id, t.Caption, t.Headers, t.Rows)).ToArray()));
        var completeTableLabels = AcademicTableObjectNumbering.Assign(allActiveSections.Select(section =>
        {
            var inlineIds = allRawBlocksBySectionId[section.Id].Where(b => b.BlockType == "table" && b.TableAnchorId.HasValue)
                .Select(b => b.TableAnchorId!.Value);
            var remaining = allTables.Where(t => t.ResearchDocumentSectionId == section.Id).OrderBy(t => t.PositionOrder).Select(t => t.Id);
            return new AcademicTableNumberingSection(section.Id, section.ParentSectionId, section.DisplayNumber, inlineIds.Concat(remaining).Distinct().ToArray());
        }).ToArray(), request.TableNumberingMode);
        scopedTables = scopedTables.Select(table => table with { FormattedLabel = completeTableLabels.GetValueOrDefault(table.TableAnchorId, table.FormattedLabel) }).ToList();
        var rawBlocksBySectionId = scopedSections.ToDictionary(s => s.Id, s => allRawBlocksBySectionId[s.Id]);
        var sectionsWithStructuredBlocks = allRawBlocksBySectionId
            .Where(kv => kv.Value.Count > 0 || allActiveSections.Any(s => s.Id == kv.Key && s.LastSavedUtc.HasValue))
            .Select(kv => kv.Key)
            .ToHashSet();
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

        // Compute complete-document numeric numbering map (first-appearance order in TRUE hierarchical order).
        // Phase 7B.5D: Any section that has authored structured blocks MUST visibly reference an anchor
        // (or its CitationGroupKey co-member) for that anchor to be counted — preventing ghost-anchor leaks
        // even when a section has 0 remaining citations. Empty legacy sections retain DB-anchor compatibility.
        var secOrderMap = allActiveSections.Select((s, i) => (s.Id, i)).ToDictionary(x => x.Id, x => x.i);
        var completeOrderedRefIds = allDocAnchors
            .Where(a => a.ReferenceId.HasValue &&
                        (!sectionsWithStructuredBlocks.Contains(a.ResearchDocumentSectionId) ||
                         allDocVisiblyCitedAnchorIds.Contains(a.Id) ||
                         allDocVisiblyCitedGroupKeys.Contains(a.CitationGroupKey)))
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
                        (!sectionsWithStructuredBlocks.Contains(a.ResearchDocumentSectionId) ||
                         visiblyCitedAnchorIds.Contains(a.Id) ||
                         visiblyCitedGroupKeys.Contains(a.CitationGroupKey)))
            .OrderBy(a => secOrderMap.TryGetValue(a.ResearchDocumentSectionId, out var o) ? o : int.MaxValue)
            .ThenBy(a => a.PositionOrder)
            .ThenBy(a => a.CreatedUtc)
            .ToList();

        var anchorsByGroupKey = scopedAnchors
            .Where(a => !string.IsNullOrWhiteSpace(a.CitationGroupKey))
            .GroupBy(a => a.CitationGroupKey)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        var scopedRefIds = scopedAnchors.Where(a => a.ReferenceId.HasValue).Select(a => a.ReferenceId!.Value).Distinct().ToList();
        var activeNumberMap = request.CitationPolicy == PartialExportCitationPolicy.RenumberWithinSelection && request.Scope != ExportScopeKind.ReferencesOnly
            ? scopedRefIds.Select((id, idx) => (id, idx + 1)).ToDictionary(x => x.id, x => x.Item2)
            : completeNumberMap;

        // Apply explicit BibliographyInclusionPolicy (never silently leaking uncited or ghost references)
        List<WorkspaceReferenceDto> citedRefs;
        if (request.BibliographyPolicy == BibliographyInclusionPolicy.ExcludeBibliography || !includeRefs)
        {
            citedRefs = [];
        }
        else if (request.Scope == ExportScopeKind.ReferencesOnly || request.BibliographyPolicy == BibliographyInclusionPolicy.CitedInCompleteDocument)
        {
            citedRefs = completeOrderedRefIds.Where(refById.ContainsKey).Select(id => refById[id]).ToList();
            if (request.BibliographyPolicy == BibliographyInclusionPolicy.IncludeUncitedLibraryReferences)
            {
                var existingSet = citedRefs.Select(r => r.Id).ToHashSet();
                foreach (var libRef in allWorkspaceRefs.Where(r => r.ActiveInReportCitations && !existingSet.Contains(r.Id)))
                {
                    citedRefs.Add(libRef);
                }
            }
        }
        else if (request.BibliographyPolicy == BibliographyInclusionPolicy.IncludeUncitedLibraryReferences)
        {
            citedRefs = scopedRefIds.Where(refById.ContainsKey).Select(id => refById[id]).ToList();
            var existingSet = citedRefs.Select(r => r.Id).ToHashSet();
            foreach (var libRef in allWorkspaceRefs.Where(r => r.ActiveInReportCitations && !existingSet.Contains(r.Id)))
            {
                citedRefs.Add(libRef);
            }
        }
        else
        {
            citedRefs = scopedRefIds.Where(refById.ContainsKey).Select(id => refById[id]).ToList();
        }

        var yearSuffixMap = CitationStyleCatalog.UsesAuthorYearDisambiguation(effectiveStyle)
            ? citationFormatter.ComputeAuthorYearDisambiguationSuffixes(citedRefs)
            : (IReadOnlyDictionary<Guid, string>)new Dictionary<Guid, string>();

        var isNumericStyle = CitationStyleCatalog.IsNumericStyle(effectiveStyle);
        var orderedRefsForBib = isNumericStyle
            ? citedRefs.OrderBy(r => activeNumberMap.TryGetValue(r.Id, out var n) ? n : int.MaxValue).ThenBy(r => r.Title, StringComparer.OrdinalIgnoreCase).ToList()
            : citedRefs.OrderBy(r => citationFormatter.BuildBibliographySortKey(effectiveStyle, r), StringComparer.Ordinal).ToList();

        var bibliography = new List<CompiledBibliographyEntry>(orderedRefsForBib.Count);
        foreach (var wRef in orderedRefsForBib)
        {
            var num = activeNumberMap.TryGetValue(wRef.Id, out var n) ? n : bibliography.Count + 1;
            yearSuffixMap.TryGetValue(wRef.Id, out var suffix);
            var formatted = citationFormatter.FormatBibliographyEntry(effectiveStyle, wRef, num, suffix);
            var runs = citationFormatter.FormatBibliographyEntryRuns(effectiveStyle, wRef, num, suffix);
            bibliography.Add(new CompiledBibliographyEntry(wRef.Id, num, formatted, $"[{num}]", runs));
        }

        // Build compiled section items with live citation policy, full citation group preservation,
        // adjacent duplicate citation merging, duplicate-heading stripping & list grouping applied
        var anchorById = scopedAnchors.ToDictionary(a => a.Id);
        var compiledSections = new List<CompiledSectionItem>();
        foreach (var sec in scopedSections)
        {
            var blocks = rawBlocksBySectionId[sec.Id];
            blocks = FigureCrossReferences.Resolve(blocks, lofReport.Entries.ToDictionary(f => f.Id, f => f.FigureNumberLabel), completeTableLabels).ToList();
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
            var fullHeading = TemplateHierarchyEngine.FormatSectionHeading(sec.Title, sec.DisplayNumber);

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

        // Pre-Export Validation (integrates ManuscriptReviewService + institutional template compliance + decision governance + hierarchy integrity)
        RecordPhase("format_citations_and_sections");
        var validation = await BuildValidationReportAsync(
            request, profile, doc.Title, activeTemplate, starter, includeCover, includeRefs, includeWatermark, allActiveSections, compiledSections, scopedFigures, scopedTables, scopedAnchors, bibliography, refById, ct)
            .ConfigureAwait(false);
        var explanationWarnings = lofReport.Entries.Where(f => scopedSectionIds.Contains(f.ResearchDocumentSectionId) && f.RequiresExplanationReview)
            .Select(f => new ExportValidationIssueDto("EXP_FIGURE_EXPLANATION_STALE", "Figure interpretation",
                $"{f.FigureNumberLabel}: the stored explanation has not been reviewed for its inserted visual revision.", f.SectionHeading,
                false, "Review the pinned image and explanation in Writer; updating a visual never rewrites its prose automatically.")).ToArray();
        if (explanationWarnings.Length > 0) validation = validation with
            { Issues = validation.Issues.Concat(explanationWarnings).ToArray(), WarningCount = validation.WarningCount + explanationWarnings.Length };

        // Deterministic Two-Pass Academic Pagination
        RecordPhase("readiness_validation");
        var (pages, tocEntries, finalFigures, finalTables, finalSections) = PaginateDocument(
            profile, request, includeCover, includeToc, includeLof, includeLot, includeRefs, includeWatermark,
            compiledSections, scopedFigures, scopedTables, bibliography, completeTableLabels);
        RecordPhase("pagination");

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
            var label = TemplateHierarchyEngine.FormatSectionHeading(root.Title, root.DisplayNumber);
            return (DocumentHierarchyHelper.OrderHierarchically(list), $"Section: {label}");
        }

        if (request.Scope == ExportScopeKind.IndividualChapter && request.TargetSectionId.HasValue)
        {
            var root = allSections.FirstOrDefault(s => s.Id == request.TargetSectionId.Value)
                ?? throw new InvalidOperationException("Selected export chapter was not found.");
            var list = new List<ResearchDocumentSection> { root };
            CollectDescendants(allSections, root.Id, list);
            var label = TemplateHierarchyEngine.FormatSectionHeading(root.Title, root.DisplayNumber);
            return (DocumentHierarchyHelper.OrderHierarchically(list), $"Chapter: {label}");
        }

        if (request.Scope == ExportScopeKind.ReferencesOnly)
        {
            return ([], "References Only");
        }

        if (request.Scope == ExportScopeKind.SelectedChapters)
        {
            if (request.SelectedChapterIds is not { Count: > 0 })
            {
                return ([], "Selected Chapters (None Selected)");
            }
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
            return (DocumentHierarchyHelper.OrderHierarchically(list), $"Selected Chapters ({request.SelectedChapterIds.Count})");
        }

        if (request.Scope == ExportScopeKind.SelectedSections)
        {
            if (request.SelectedSectionIds is not { Count: > 0 })
            {
                return ([], "Selected Content (None Selected)");
            }
            // Preserve canonical reading order from allSections while deduplicating overlapping parent+descendant selections.
            var selectedSet = new HashSet<Guid>();
            foreach (var secId in request.SelectedSectionIds)
            {
                var target = allSections.FirstOrDefault(s => s.Id == secId);
                if (target is null) continue;
                selectedSet.Add(target.Id);
                if (request.IncludeSubsections)
                {
                    var desc = new List<ResearchDocumentSection>();
                    CollectDescendants(allSections, target.Id, desc);
                    foreach (var d in desc) selectedSet.Add(d.Id);
                }
            }
            var orderedSelection = allSections.Where(s => selectedSet.Contains(s.Id)).ToList();
            return (orderedSelection, $"Selected Content ({orderedSelection.Count} section(s))");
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
        string documentTitle,
        Domain.Templates.ResearchTemplate? activeTemplate,
        Domain.ResearchStarter.ResearchStarter? starter,
        bool includeCover,
        bool includeRefs,
        bool includeWatermark,
        List<ResearchDocumentSection> allActiveSections,
        List<CompiledSectionItem> sections,
        List<CompiledFigureItem> figures,
        List<CompiledTableItem> tables,
        List<DocumentCitationAnchor> scopedAnchors,
        List<CompiledBibliographyEntry> bibliography,
        Dictionary<Guid, WorkspaceReferenceDto> refById,
        CancellationToken ct)
    {
        var issues = new List<ExportValidationIssueDto>();

        var hierarchyReport = DocumentHierarchyHelper.ValidateHierarchy(allActiveSections);
        foreach (var hIssue in hierarchyReport.Issues)
        {
            issues.Add(new(
                hIssue.Code,
                "Document Hierarchy",
                hIssue.Message,
                hIssue.SectionTitle,
                IsBlockingError: false,
                "Review section hierarchy in Structure & Section Editor or run Document Recovery."));
        }

        var isEmptySelection = sections.Count == 0 && !includeCover && !(includeRefs && (request.Scope == ExportScopeKind.ReferencesOnly || bibliography.Count > 0));
        if (request.Scope == ExportScopeKind.ReferencesOnly && bibliography.Count == 0)
        {
            issues.Add(new("EXP_NO_REFERENCES", "Bibliography", "No references matched the selected bibliography policy for References Only export.", null, IsBlockingError: true, "Cite at least one reference or select 'Include Uncited Library References'."));
        }
        else if (isEmptySelection)
        {
            var code = request.Scope is ExportScopeKind.SelectedChapters or ExportScopeKind.SelectedSections
                ? "EXP_EMPTY_SELECTION"
                : "EXP_NO_SECTIONS";
            issues.Add(new(code, "Document Structure", "No document sections or components matched the selected export scope.", null, IsBlockingError: true, "Select at least one chapter, section, front-matter component, or References Only."));
        }

        if (includeCover)
        {
            if (string.IsNullOrWhiteSpace(profile.ResearchTitle))
                issues.Add(new("EXP_COVER_TITLE", "Cover Page", "Cover page Research Title is empty.", "Cover Page", false, "Set the Research Title in the Cover Page Designer."));
            else if (!string.IsNullOrWhiteSpace(documentTitle)
                     && !string.Equals(profile.ResearchTitle.Trim(), documentTitle.Trim(), StringComparison.OrdinalIgnoreCase))
                issues.Add(new("EXP_COVER_TITLE_MISMATCH", "Cover Page", $"Cover page title (\"{profile.ResearchTitle.Trim()}\") differs from manuscript title (\"{documentTitle.Trim()}\").", "Cover Page", false, "Align Cover Page Research Title with the manuscript title before submission."));

            if (string.IsNullOrWhiteSpace(profile.InstitutionName))
                issues.Add(new("EXP_COVER_INST", "Cover Page", "Cover page Institution Name is empty.", "Cover Page", false, "Set your Institution Name in the Cover Page Designer."));
            if (string.IsNullOrWhiteSpace(profile.StudentName))
                issues.Add(new("EXP_COVER_STUDENT", "Cover Page", "Cover page Student Name is empty.", "Cover Page", false, "Set the Student Name in the Cover Page Designer."));

            if (!string.IsNullOrWhiteSpace(profile.InstitutionLogoRelativePath) && !File.Exists(profile.InstitutionLogoRelativePath))
            {
                issues.Add(new("EXP_COVER_LOGO_MISSING", "Cover Page", $"Configured institution logo file was not found: {profile.InstitutionLogoRelativePath}.", "Cover Page", false, "Re-select the institution logo image in Cover Page Designer or clear the logo path."));
            }
        }

        // Phase 7D: Warn on empty enabled preliminary pages and active Draft Watermark on complete-project submission exports
        if (request.Scope == ExportScopeKind.CompleteProject)
        {
            void CheckPrelim(bool enabled, string text, string pageName)
            {
                if (enabled && string.IsNullOrWhiteSpace(text))
                {
                    issues.Add(new("EXP_EMPTY_PRELIM_PAGE", "Preliminary Pages", $"{pageName} is enabled in Export Profile but has no content (it will be omitted from export).", pageName, false, $"Add {pageName} content in Export & Cover Designer or disable it if not required by your institution."));
                }
            }
            CheckPrelim(profile.IncludeAbstract, profile.AbstractText, "Abstract");
            CheckPrelim(profile.IncludeDeclaration, profile.DeclarationText, "Declaration");
            CheckPrelim(profile.IncludeCertification, profile.CertificationText, "Certification");
            CheckPrelim(profile.IncludeDedication, profile.DedicationText, "Dedication");
            CheckPrelim(profile.IncludeAcknowledgements, profile.AcknowledgementsText, "Acknowledgements");

            if (includeWatermark)
            {
                issues.Add(new("EXP_DRAFT_WATERMARK_ACTIVE", "Submission Readiness", "Draft watermark is enabled on a Complete Project export.", "Export Settings", false, "Disable 'Include Draft Watermark' before final institutional submission."));
            }
        }

        // Phase 7D: Institutional Template Formatting & Required-Section Compliance (non-blocking advisories preserving explicit researcher overrides)
        if (activeTemplate is not null)
        {
            var fmt = activeTemplate.Formatting;
            if (!string.IsNullOrWhiteSpace(fmt.FontFamily)
                && !string.Equals(AcademicFontNormalizer.Normalize(profile.FontFamily), AcademicFontNormalizer.Normalize(fmt.FontFamily), StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new("EXP_TEMPLATE_FONT_DEVIATION", "Institutional Template Compliance",
                    $"Export profile font \"{profile.FontFamily}\" differs from active institutional template font \"{fmt.FontFamily}\".",
                    "Formatting", false, $"Switch font to \"{fmt.FontFamily}\" or confirm this intentional override."));
            }
            if (Math.Abs(profile.BodyFontSizePt - fmt.BodyFontSizePt) > 0.25)
            {
                issues.Add(new("EXP_TEMPLATE_FONTSIZE_DEVIATION", "Institutional Template Compliance",
                    $"Body font size ({profile.BodyFontSizePt:0.#} pt) differs from active template requirement ({fmt.BodyFontSizePt:0.#} pt).",
                    "Formatting", false, $"Set body font size to {fmt.BodyFontSizePt:0.#} pt to match your institutional template."));
            }
            if (Math.Abs(profile.LineSpacing - fmt.LineSpacing) > 0.05)
            {
                issues.Add(new("EXP_TEMPLATE_LINESPACING_DEVIATION", "Institutional Template Compliance",
                    $"Line spacing ({profile.LineSpacing:0.##}) differs from active template requirement ({fmt.LineSpacing:0.##}).",
                    "Formatting", false, $"Set line spacing to {fmt.LineSpacing:0.##} to match your institutional template."));
            }

            var expectedTopIn = fmt.MarginTopCm / 2.54;
            var expectedBottomIn = fmt.MarginBottomCm / 2.54;
            var expectedLeftIn = fmt.MarginLeftCm / 2.54;
            var expectedRightIn = fmt.MarginRightCm / 2.54;
            if (Math.Abs(profile.MarginTopInches - expectedTopIn) > 0.08
                || Math.Abs(profile.MarginBottomInches - expectedBottomIn) > 0.08
                || Math.Abs(profile.MarginLeftInches - expectedLeftIn) > 0.08
                || Math.Abs(profile.MarginRightInches - expectedRightIn) > 0.08)
            {
                issues.Add(new("EXP_TEMPLATE_MARGIN_DEVIATION", "Institutional Template Compliance",
                    $"Export margins (T:{profile.MarginTopInches:0.##}\", B:{profile.MarginBottomInches:0.##}\", L:{profile.MarginLeftInches:0.##}\", R:{profile.MarginRightInches:0.##}\") differ from active template margins (T:{expectedTopIn:0.##}\", B:{expectedBottomIn:0.##}\", L:{expectedLeftIn:0.##}\", R:{expectedRightIn:0.##}\").",
                    "Formatting", false, "Apply the active institutional template margins or confirm your manual override."));
            }

            var expectedPaper = fmt.PageSize == PageSizeOption.Letter ? PaperSizeKind.Letter : PaperSizeKind.A4;
            if (profile.PaperSize != expectedPaper)
            {
                issues.Add(new("EXP_TEMPLATE_PAPER_DEVIATION", "Institutional Template Compliance",
                    $"Paper size ({profile.PaperSize}) differs from active template paper size ({expectedPaper}).",
                    "Formatting", false, $"Set paper size to {expectedPaper} to match your institutional template."));
            }

            var expectedOrientation = fmt.PageOrientation == PageOrientationOption.Landscape ? PageOrientationKind.Landscape : PageOrientationKind.Portrait;
            if (profile.Orientation != expectedOrientation)
            {
                issues.Add(new("EXP_TEMPLATE_ORIENTATION_DEVIATION", "Institutional Template Compliance",
                    $"Page orientation ({profile.Orientation}) differs from active template orientation ({expectedOrientation}).",
                    "Formatting", false, $"Set orientation to {expectedOrientation}."));
            }

            if (request.Scope == ExportScopeKind.CompleteProject && activeTemplate.Sections.Count > 0)
            {
                var presentTemplateIds = allActiveSections.Where(s => s.TemplateSectionId.HasValue).Select(s => s.TemplateSectionId!.Value).ToHashSet();
                var presentTitles = allActiveSections.Select(s => s.Title.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var reqSec in activeTemplate.Sections.Where(ts => !ts.IsOptional).OrderBy(ts => ts.DisplayOrder))
                {
                    if (!presentTemplateIds.Contains(reqSec.Id) && !presentTitles.Contains(reqSec.Title.Trim()))
                    {
                        issues.Add(new("EXP_TEMPLATE_MISSING_SECTION", "Institutional Template Compliance",
                            $"Required institutional template section \"{reqSec.Title}\" is missing from the manuscript.",
                            reqSec.Title, false, "Synchronize the manuscript with the active institutional template in Template Manager or Research Writer."));
                    }
                }
            }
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

        // Check for unresolved internal evidence markers ([E1], [E2], etc.) and incomplete/truncated content (Phase 7B.6B)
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

            var incompleteFindings = AcademicCompletenessAnalyzer.AssessStructuredBlocks(sec.Blocks, sec.FullHeading);
            foreach (var inc in incompleteFindings.Where(f => f.IsCritical))
            {
                issues.Add(new(
                    "EXP_INCOMPLETE_CONTENT",
                    "Incomplete Content",
                    $"Section \"{inc.SectionOrSubheading}\" appears to end abruptly: {inc.Reason}",
                    sec.FullHeading,
                    IsBlockingError: false,
                    "Open this section in Research Writer and use Continue Writing or finish the sentence before academic submission."));
            }

            var secTableCount = tables.Count(t => t.SectionId == sec.SectionId);
            var secFigCount = figures.Count(f => f.SectionId == sec.SectionId);
            var missingArts = AcademicQualityAnalyzer.DetectMissingArtefacts(sec.Blocks, sec.FullHeading, secTableCount, secFigCount);
            foreach (var ma in missingArts)
            {
                issues.Add(new(
                    "EXP_MISSING_ARTEFACT",
                    "Missing Structured Content",
                    $"Section \"{sec.FullHeading}\": {ma.Reason}",
                    sec.FullHeading,
                    IsBlockingError: false,
                    ma.SuggestedAction));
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

        foreach (var reference in bibliography.Select(entry => entry.ReferenceId).Distinct()
            .Where(refById.ContainsKey).Select(id => refById[id]))
        {
            var cached = CachedPublicationEvidence.Read(memoryCache, reference, currentUser.ResearcherId, timeProvider.GetUtcNow());
            if (cached is not null && identityService is not null)
            {
                var candidate = cached.Candidate;
                var validation = identityService.ValidatePublicationDoiIdentity(new(reference.Title,
                    reference.Authors.Select(a => new ReferenceAuthorInput(a.DisplayName, a.FamilyName, a.GivenName)).ToArray(),
                    reference.PublicationYear, reference.JournalOrConference, reference.Publisher, reference.Doi, reference.SourceType),
                    new(candidate.Title, candidate.Authors, candidate.PublicationYear, candidate.JournalOrConference,
                        candidate.Publisher, candidate.Doi, candidate.SourceType));
                if (validation.IsIdentityConflict)
                    issues.Add(new("EXP_PUBLICATION_IDENTITY_CONFLICT", "Publication Identity",
                        $"The DOI for \"{reference.Title}\" conflicts with recent {cached.Provider} evidence.", null, true,
                        "Open Citation Finder and compare this reference before exporting."));
            }
            if (identityService is not null)
            {
                var quality = identityService.AssessQuality(reference.Title,
                    reference.Authors.Select(a => new ReferenceAuthorInput(a.DisplayName, a.FamilyName, a.GivenName)).ToArray(),
                    reference.PublicationYear, reference.JournalOrConference, reference.Publisher, reference.Doi, reference.Url,
                    reference.PageRange, reference.SourceType, new Dictionary<string, SkiliteScholar.Domain.Sources.MetadataFieldOrigin>());
                if (quality.Issues.Any(issue => issue.Field == "title" && issue.Severity == "INVALID"))
                    issues.Add(new("EXP_PUBLICATION_TITLE_REVIEW", "Publication Metadata", $"Review the publication title: {reference.Title}",
                        null, false, "Open the reference and compare its title with publication evidence."));
            }
        }

        var citationReferenceIds = scopedAnchors.Where(anchor => anchor.ReferenceId.HasValue).Select(anchor => anchor.ReferenceId!.Value).Distinct().ToArray();
        if (citationReferenceIds.Length > 0)
        {
            await using var historyDb = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var history = await historyDb.ReferenceMetadataRevisions.AsNoTracking().Where(revision => revision.WorkspaceId == request.WorkspaceId
                && citationReferenceIds.Contains(revision.ReferenceId)).ToListAsync(ct).ConfigureAwait(false);
            foreach (var section in sections)
            {
                var sectionRefs = scopedAnchors.Where(anchor => anchor.ResearchDocumentSectionId == section.SectionId && anchor.ReferenceId.HasValue)
                    .Select(anchor => anchor.ReferenceId!.Value).ToHashSet();
                foreach (var review in SkiliteScholar.Infrastructure.Citations.ReferenceMetadataNarrativeReview.Detect(section.Blocks,
                    history.Where(revision => sectionRefs.Contains(revision.ReferenceId)), refById))
                    issues.Add(new("EXP_NARRATIVE_METADATA_REVIEW", "Publication Attribution", review.Message, section.FullHeading, false,
                        "Review this accepted passage against the corrected reference. Citation connections have been preserved."));
            }
        }

        // Phase 7D: Deterministic Research Decision Governance & Cross-Section Consistency Preflight (0 AI credits, non-blocking)
        if (starter is not null && sections.Count > 0)
        {
            IReadOnlyList<ResearchDecisionRecordDto>? persistedDecisions = null;
            var decisionField = starter.CustomFields.FirstOrDefault(f =>
                string.Equals(f.NormalizedName, ResearchDecisionGovernor.GovernedDecisionsStorageKey, StringComparison.OrdinalIgnoreCase));
            if (decisionField is not null && !string.IsNullOrWhiteSpace(decisionField.SerializedValue))
            {
                try
                {
                    persistedDecisions = JsonSerializer.Deserialize<List<ResearchDecisionRecordDto>>(decisionField.SerializedValue, JsonOpts);
                }
                catch
                {
                    persistedDecisions = null;
                }
            }

            var ext = new Application.ResearchStarter.ResearchStarterExtendedProfileDto(
                BackgroundOfStudy: starter.BackgroundOfStudy,
                StudyArea: starter.StudyArea,
                TargetPopulation: starter.TargetPopulation,
                ResearchMethodology: starter.ResearchMethodology,
                DataCollectionMethods: starter.DataCollectionMethods,
                SoftwareDevelopmentMethodology: starter.SoftwareDevelopmentMethodology,
                TechnologyStack: starter.TechnologyStack,
                SystemArchitecture: starter.SystemArchitecture,
                ImplementationStatus: starter.ImplementationStatus,
                ProjectInstitution: starter.ProjectInstitution,
                GovernedDecisions: persistedDecisions);

            var decisions = ResearchDecisionGovernor.ExtractEffectiveDecisions(request.WorkspaceId, ext);
            var isSoftwareProject = ResearchDecisionGovernor.IsSoftwareEngineeringProject(
                starter.ProjectType, starter.TechnologyStack, starter.SystemArchitecture,
                starter.SoftwareDevelopmentMethodology, starter.FunctionalRequirementsSummary);

            var sampleSizeInputs = new List<(string SectionHeading, AcademicSectionPurpose Purpose, string PlainText)>(sections.Count);
            foreach (var sec in sections)
            {
                var purpose = AcademicContentPlanner.ClassifyPurpose(sec.Classification, sec.FullHeading, isSoftwareProject: isSoftwareProject);
                var tableText = ResearchDecisionGovernor.ExtractTableCellsText(sec.Blocks);
                var combinedText = string.IsNullOrWhiteSpace(tableText) ? sec.PlainText : $"{sec.PlainText}\n{tableText}";
                sampleSizeInputs.Add((sec.FullHeading, purpose, combinedText));
                var conflicts = ResearchDecisionGovernor.DetectDecisionConflicts(
                    sec.FullHeading, purpose, combinedText, decisions, starter.ImplementationStatus, isDiagramSource: false, isSoftwareProject: isSoftwareProject);
                foreach (var c in conflicts)
                {
                    issues.Add(new(c.Code, "Research Decision Governance", c.Reason, sec.FullHeading, IsBlockingError: false, c.SuggestedAction));
                }
            }

            // Also scan saved DiagramArtifact Mermaid sources for decision conflicts (e.g., MySQL in ER diagram when PostgreSQL is approved)
            await using (var diagDb = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false))
            {
                var savedDiagrams = await diagDb.DiagramArtifacts.AsNoTracking()
                    .Where(d => d.WorkspaceId == request.WorkspaceId && d.SourceSyntax != null && d.SourceSyntax != "")
                    .Select(d => new { d.Title, d.SourceSyntax })
                    .ToListAsync(ct)
                    .ConfigureAwait(false);
                foreach (var diag in savedDiagrams)
                {
                    var diagConflicts = ResearchDecisionGovernor.DetectDecisionConflicts(
                        $"Diagram: {diag.Title}", AcademicSectionPurpose.SystemDesignArchitecture, diag.SourceSyntax!, decisions, starter.ImplementationStatus, isDiagramSource: true, isSoftwareProject: isSoftwareProject);
                    foreach (var c in diagConflicts)
                    {
                        issues.Add(new(c.Code, "Research Decision Governance", c.Reason, $"Diagram: {diag.Title}", IsBlockingError: false, c.SuggestedAction));
                    }
                }
            }

            foreach (var ssConflict in ResearchDecisionGovernor.DetectCrossSectionSampleSizeConflicts(sampleSizeInputs))
            {
                issues.Add(new(ssConflict.Code, "Cross-Chapter Consistency", ssConflict.Reason, ssConflict.SectionHeading, IsBlockingError: false, ssConflict.SuggestedAction));
            }
        }

        // Integrate existing deterministic ManuscriptReviewService findings without silent truncation
        try
        {
            var review = await manuscriptReview.RunOfflineReviewAsync(request.WorkspaceId, ManuscriptReviewScope.FullManuscript, null, ct).ConfigureAwait(false);
            var existingKeys = new HashSet<string>(issues.Select(i => $"{i.Category}|{i.Message}"), StringComparer.Ordinal);
            foreach (var f in review.Findings
                         .Where(x => x.Status == ReviewFindingStatus.Open)
                         .OrderBy(x => x.Severity))
            {
                var isBlocking = f.Severity == ReviewSeverity.Error && f.Category.Contains("Broken", StringComparison.OrdinalIgnoreCase);
                if (existingKeys.Add($"{f.Category}|{f.Explanation}"))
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

    /// <summary>Shares the canonical pagination engine with standalone approved questionnaire exports.</summary>
    internal static (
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
        List<CompiledBibliographyEntry> bibliography,
        IReadOnlyDictionary<Guid, string> tableLabels)
    {
        var (pageW, pageH) = GetPageDimensionsPt(profile.PaperSize, profile.Orientation == PageOrientationKind.Landscape);
        var usableH = pageH - (profile.MarginTopInches + profile.MarginBottomInches) * 72.0 - 48.0; // reserve header/footer
        var usableW = pageW - (profile.MarginLeftInches + profile.MarginRightInches) * 72.0;
        var tableFonts = PdfSystemFontResolver.TryResolve(AcademicFontNormalizer.Normalize(profile.FontFamily));
        double MeasureTableText(string text, string fontKey, double size)
        {
            if (tableFonts is null) return text.Length * size * (fontKey == "/F2" ? 0.58 : 0.48);
            return (fontKey == "/F2" ? tableFonts.Bold : fontKey == "/F3" ? tableFonts.Italic : tableFonts.Regular).MeasureWidthPt(text, size);
        }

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

        if (includeLot && (tables.Count > 0 || sections.Any(s => s.Blocks.Any(b => b.BlockType == "table" && b.TableRows is { Count: > 0 }))))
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
        void PaginateRichText(string kind, IReadOnlyList<StructuredInlineRun> runs, double size, double spacing,
            double after, string alignment, double firstIndent = 0, double continuationIndent = 0)
        {
            var lines = AcademicRichTextLayout.Wrap(runs, usableW, size, spacing, MeasureTableText, firstIndent, continuationIndent);
            var pageLines = new List<CompiledTextLine>();
            void AddFragment(bool last)
            {
                if (pageLines.Count == 0) return;
                curBlocks.Add(new(kind, string.Join("\n", pageLines.Select(l => string.Concat(l.Runs.Select(r => r.Text)))),
                    Alignment: alignment, FontSizePt: size, SpaceAfterPt: last ? after : 0, TextLines: pageLines.ToArray()));
                pageLines.Clear();
            }
            foreach (var line in lines)
            {
                if (line.HeightPt > usableH) throw new InvalidOperationException("A text line is taller than the printable page. Review the selected typography.");
                if (curY + line.HeightPt + after > usableH && (curBlocks.Count > 0 || pageLines.Count > 0))
                {
                    AddFragment(false);
                    FlushMainPage();
                }
                pageLines.Add(line);
                curY += line.HeightPt;
            }
            AddFragment(true);
            curY += after;
        }
        var updatedFigures = new List<CompiledFigureItem>();
        var updatedTables = new List<CompiledTableItem>();

        var tocEntries = new List<CompiledTocEntry>();

        var figBySec = figures.GroupBy(f => f.SectionId).ToDictionary(g => g.Key, g => g.ToList());
        var figById = figures.ToDictionary(f => f.FigureAnchorId);
        var renderedFigureIds = new HashSet<Guid>();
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
            var measuredHeadingFont = sec.NestingLevel switch { 0 => profile.BodyFontSizePt + 3, 1 => profile.BodyFontSizePt + 1.5, _ => profile.BodyFontSizePt + 0.5 };
            headingH = Math.Max(headingH, AcademicPdfExporter.WrapCellText(sec.FullHeading, usableW,
                measuredHeadingFont, "/F2", MeasureTableText).Count * measuredHeadingFont * 1.25 + 8);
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

            // Helper that paginates both inline StructuredBlock tables and anchored DocumentTableAnchor tables
            // using one authoritative dynamic multi-line row height layout calculation so multi-page tables
            // repeat headers cleanly, wrap long cell text, and never clip or drop final rows.
            void PaginateTableItem(CompiledTableItem tbl, bool trackInLot)
            {
                tbl = tbl with
                {
                    FormattedLabel = tableLabels.GetValueOrDefault(tbl.TableAnchorId, tbl.FormattedLabel),
                    Caption = AcademicTableCaptionNormalizer.NormalizeTitle(tbl.Caption)
                };
                if (tbl.IsLandscapeRecommended && !curIsLandscape && curBlocks.Count > 0)
                {
                    FlushMainPage(nextLandscape: true);
                }

                var placedTbl = tbl with { PageNumber = arabicNum };
                if (trackInLot)
                {
                    updatedTables.Add(placedTbl);
                }

                var effectiveW = tbl.IsLandscapeRecommended ? (pageH - (profile.MarginLeftInches + profile.MarginRightInches) * 72.0) : usableW;
                var effectiveH = tbl.IsLandscapeRecommended ? (pageW - (profile.MarginTopInches + profile.MarginBottomInches) * 72.0 - 48.0) : usableH;
                var widths = AcademicTableLayout.ColumnWidths(tbl, effectiveW);
                var numericColumns = AcademicTableLayout.NumericColumns(tbl);
                var headerLines = AcademicTableLayout.WrapCells(tbl.Headers, widths, true, MeasureTableText);
                var headerHeightPt = AcademicTableLayout.Height(headerLines.Max(h => h.Count), header: true);
                var hasCaption = !string.IsNullOrWhiteSpace(tbl.FormattedLabel) || !string.IsNullOrWhiteSpace(tbl.Caption);
                var captionText = $"{tbl.FormattedLabel} (continued): {tbl.Caption}";
                var captionAllowance = hasCaption
                    ? AcademicPdfExporter.WrapCellText(captionText, effectiveW, profile.BodyFontSizePt - 1,
                        "/F2", MeasureTableText).Count * (profile.BodyFontSizePt - 1) * 1.2 + 4 : 0;
                var sourceFontPt = Math.Max(8.0, profile.BodyFontSizePt - 2.5);
                var sourceAllowance = !string.IsNullOrWhiteSpace(tbl.SourceAttribution)
                    ? 3.0 + AcademicPdfExporter.WrapCellText(tbl.SourceAttribution, effectiveW, sourceFontPt,
                        "/F3", MeasureTableText).Count * sourceFontPt * 1.15 : 0;
                var wrappedRows = tbl.Rows.Select(r => AcademicTableLayout.WrapCells(r, widths, false, MeasureTableText)).ToArray();
                var totalRows = wrappedRows.Length;
                var rowCursor = 0;
                var lineCursor = 0;

                // Empty tables still display their headers. Oversized rows are split by measured
                // line ranges and their remaining lines stay in this same logical row on the next page.
                do
                {
                    var available = effectiveH - curY - headerHeightPt - captionAllowance - sourceAllowance - 12.0;
                    var nextRowHeight = rowCursor < totalRows
                        ? AcademicTableLayout.Height(wrappedRows[rowCursor].Max(c => c.Count) - lineCursor) : 0;
                    if (available < Math.Min(nextRowHeight, effectiveH - headerHeightPt - captionAllowance - sourceAllowance - 12) && curBlocks.Count > 0)
                    {
                        FlushMainPage(tbl.IsLandscapeRecommended);
                        available = effectiveH - headerHeightPt - captionAllowance - sourceAllowance - 12.0;
                    }
                    if (available < AcademicTableLayout.Height(1))
                        throw new InvalidOperationException("Table headers or caption leave no room for a readable table row. Shorten them or adjust the page layout.");

                    var firstRow = rowCursor;
                    var fragments = new List<CompiledTableRowFragment>();
                    var consumedRowsH = 0.0;
                    while (rowCursor < totalRows)
                    {
                        var row = wrappedRows[rowCursor];
                        var remaining = row.Max(c => c.Count) - lineCursor;
                        var fitLines = (int)Math.Floor((available - consumedRowsH - 8) / AcademicTableLayout.LineHeightPt);
                        var take = Math.Min(remaining, fitLines);
                        if (fitLines < 1 || AcademicTableLayout.Height(take) > available - consumedRowsH ||
                            (fragments.Count > 0 && AcademicTableLayout.Height(remaining) > available - consumedRowsH)) break;
                        fragments.Add(new CompiledTableRowFragment(rowCursor, lineCursor, take,
                            row.Select(c => (IReadOnlyList<string>)c.Skip(lineCursor).Take(take).ToArray()).ToArray()));
                        consumedRowsH += AcademicTableLayout.Height(take);
                        lineCursor += take;
                        if (lineCursor < row.Max(c => c.Count)) break;
                        rowCursor++;
                        lineCursor = 0;
                    }

                    string captionPrefix;
                    if (!string.IsNullOrWhiteSpace(tbl.FormattedLabel))
                    {
                        captionPrefix = firstRow == 0 && fragments.FirstOrDefault()?.StartLine is not > 0
                            ? $"{tbl.FormattedLabel}: {tbl.Caption}".TrimEnd(':', ' ')
                            : $"{tbl.FormattedLabel} (continued): {tbl.Caption}".TrimEnd(':', ' ');
                    }
                    else if (!string.IsNullOrWhiteSpace(tbl.Caption))
                    {
                        captionPrefix = firstRow == 0 && fragments.FirstOrDefault()?.StartLine is not > 0 ? tbl.Caption : $"{tbl.Caption} (continued)";
                    }
                    else
                    {
                        captionPrefix = string.Empty;
                    }

                    var isFinalSlice = rowCursor >= totalRows;
                    curBlocks.Add(new CompiledPageBlock(
                        "table", captionPrefix, Bold: true, FontSizePt: profile.BodyFontSizePt - 1.0, SpaceAfterPt: 10.0,
                        Table: placedTbl, TableStartRowIndex: firstRow, TableRowCount: fragments.Count,
                        TableLayout: new CompiledTablePageLayout(widths, headerLines, fragments, numericColumns, isFinalSlice)));
                    curY += captionAllowance + headerHeightPt + consumedRowsH + (isFinalSlice ? sourceAllowance : 0) + 10.0;

                    if (rowCursor < totalRows)
                    {
                        FlushMainPage(tbl.IsLandscapeRecommended);
                    }
                } while (rowCursor < totalRows);

                if (tbl.IsLandscapeRecommended)
                {
                    FlushMainPage(nextLandscape: false);
                }
            }

            // Track which anchored tables in this section are already emitted inline via TableAnchorId
            var renderedAnchoredTableIds = new HashSet<Guid>();
            var secAnchoredTables = tblBySec.TryGetValue(sec.SectionId, out var secAnchoredList) ? secAnchoredList : [];

            void PaginateFigure(CompiledFigureItem figure)
            {
                if (!renderedFigureIds.Add(figure.FigureAnchorId)) return;
                var captionFontPt = profile.BodyFontSizePt - 1.0;
                var captionText = $"{figure.FormattedLabel}: {figure.Caption}";
                var captionH = AcademicPdfExporter.WrapCellText(captionText, usableW, captionFontPt, "/F2", MeasureTableText).Count * captionFontPt * 1.2;
                var sourceFontPt = Math.Max(8.5, captionFontPt - 1.5);
                var sourceH = !string.IsNullOrWhiteSpace(figure.SourceAttribution)
                    ? AcademicPdfExporter.WrapCellText(figure.SourceAttribution, usableW, sourceFontPt, "/F3", MeasureTableText).Count * sourceFontPt * 1.15 : 0;
                var height = ComputeFigureRenderHeightPt(figure.WidthPx, figure.HeightPx, usableW) + 20.0 + captionH + sourceH;
                if (curY + height > usableH && curBlocks.Count > 0) FlushMainPage(figure.IsLandscapeRecommended);
                var placed = figure with { PageNumber = arabicNum };
                updatedFigures.Add(placed);
                curBlocks.Add(new CompiledPageBlock("figure", captionText, Bold: true,
                    Alignment: "Center", FontSizePt: captionFontPt, SpaceAfterPt: 10.0, Figure: placed));
                curY += height;
            }

            // Render structured prose, internal headings, lists, and inline tables
            foreach (var blk in sec.Blocks)
            {
                if (blk.BlockType == "image")
                {
                    if (blk.Image?.FigureAnchorId is { } id && figById.TryGetValue(id, out var figure) && figure.SectionId == sec.SectionId)
                        PaginateFigure(figure);
                    continue;
                }

                // Phase 7B.7 (GAP-04 & GAP-05): Paginate inline structured tables in-place for both PDF and A4 Preview.
                // Deduplicate against DocumentTableAnchor using stable TableAnchorId first so two separate
                // legitimate tables with identical visible text are never falsely dropped.
                if (blk.BlockType == "table")
                {
                    if (blk.TableRows is { Count: >= 1 })
                    {
                        if (blk.TableAnchorId.HasValue)
                        {
                            var matchedAnchor = secAnchoredTables.FirstOrDefault(a => a.TableAnchorId == blk.TableAnchorId.Value);
                            if (matchedAnchor is not null && renderedAnchoredTableIds.Add(matchedAnchor.TableAnchorId))
                            {
                                var visible = matchedAnchor with
                                {
                                    Headers = blk.TableRows[0].VisibleCells,
                                    Rows = blk.TableRows.Skip(1).Select(r => r.VisibleCells).ToArray(),
                                    StructuredRows = blk.TableRows
                                };
                                PaginateTableItem(visible, trackInLot: true);
                            }
                            if (matchedAnchor is not null) continue;
                        }

                        var inlineHeaders = blk.TableRows[0].VisibleCells;
                        var inlineRows = blk.TableRows.Skip(1).Select(r => r.VisibleCells).ToList();
                        var nextInlineNum = updatedTables.Count + 1;
                        var inlineLabel = $"Table {nextInlineNum}";
                        var inlineCaption = !string.IsNullOrWhiteSpace(blk.TableCaption)
                            ? blk.TableCaption
                            : (inlineHeaders.Count > 0 ? $"{sec.Title} Summary ({string.Join(", ", inlineHeaders.Take(3))})" : $"{sec.Title} Table");
                        var inlineTbl = new CompiledTableItem(
                            TableAnchorId: blk.TableAnchorId ?? Guid.NewGuid(),
                            SectionId: sec.SectionId,
                            FormattedLabel: inlineLabel,
                            Caption: inlineCaption,
                            SourceAttribution: blk.TableSourceAttribution ?? string.Empty,
                            Headers: inlineHeaders,
                            Rows: inlineRows,
                            IsOutdated: false,
                            IsLandscapeRecommended: inlineHeaders.Count >= 7,
                            PageNumber: arabicNum,
                            StructuredRows: blk.TableRows);
                        PaginateTableItem(inlineTbl, trackInLot: true);
                    }
                    continue;
                }

                // Phase 7B.7 (GAP-08) + 7E.3: Preserve internal academic subheadings (levels 1-4)
                // with heading typography, keep-with-next protection, and TOC visibility without promoting them
                // into separate template nodes.
                if (blk.BlockType is "heading1" or "heading2" or "heading3" or "heading4")
                {
                    var headingText = blk.Runs is { Count: > 0 } ? string.Concat(blk.Runs.Select(r => r.Text)).Trim() : string.Empty;
                    if (string.IsNullOrWhiteSpace(headingText)) continue;

                    var blockHeadingLevel = blk.BlockType switch
                    {
                        "heading1" => 1,
                        "heading2" => 2,
                        _ => 3
                    };
                    var effectiveLevel = Math.Clamp(Math.Max(sec.NestingLevel + 1, blockHeadingLevel), 1, 3);
                    var subHeadingKind = effectiveLevel <= 1 ? "heading2" : "heading3";
                    var subHeadingFont = effectiveLevel <= 1 ? profile.BodyFontSizePt + 1.5 : profile.BodyFontSizePt + 0.5;
                    var subHeadingH = subHeadingFont * 1.4 + 12.0;
                    subHeadingH = Math.Max(subHeadingH, AcademicPdfExporter.WrapCellText(headingText, usableW,
                        subHeadingFont, "/F2", MeasureTableText).Count * subHeadingFont * 1.25 + 6);

                    // Keep-with-next: avoid stranding an internal subheading at the very bottom of a page
                    if (curY + subHeadingH + 44.0 > usableH && curBlocks.Count > 0)
                    {
                        FlushMainPage();
                    }

                    curBlocks.Add(new CompiledPageBlock(
                        subHeadingKind, headingText, Bold: true, Alignment: "Left", FontSizePt: subHeadingFont, SpaceAfterPt: 6.0));
                    curY += subHeadingH;

                    if (effectiveLevel + 1 <= profile.HeadingDepthForToc
                        && !tocEntries.Any(t => string.Equals(t.Label, headingText, StringComparison.OrdinalIgnoreCase)))
                    {
                        tocEntries.Add(new CompiledTocEntry(sec.SectionId, headingText, effectiveLevel, arabicNum.ToString(), physicalIdx, false));
                    }
                    continue;
                }

                if (blk.ListItems is { Count: > 0 })
                {
                    var isNumbered = string.Equals(blk.BlockType, "numbered_list", StringComparison.OrdinalIgnoreCase);
                    for (var li = 0; li < blk.ListItems.Count; li++)
                    {
                        var itemText = string.Concat(blk.ListItems[li].Select(r => r.Text));
                        if (string.IsNullOrWhiteSpace(itemText)) continue;
                        PaginateRichText("paragraph", [new(isNumbered ? $"{li + 1}. " : "• "), .. blk.ListItems[li]],
                            profile.BodyFontSizePt, profile.LineSpacing, 4, "Left", 18, 18);
                    }
                    continue;
                }

                var text = blk.Runs is { Count: > 0 } ? string.Concat(blk.Runs.Select(r => r.Text)) : string.Empty;
                if (string.IsNullOrWhiteSpace(text)) continue;

                PaginateRichText("paragraph", blk.Runs!, profile.BodyFontSizePt, profile.LineSpacing,
                    profile.ParagraphSpacingAfterPt, blk.Alignment ?? "Justify", blk.LeftIndentPt, blk.LeftIndentPt);
            }

            // Render linked Figures for this section (keeping caption + image together)
            if (figBySec.TryGetValue(sec.SectionId, out var secFigs))
            {
                foreach (var fig in secFigs)
                {
                    PaginateFigure(fig);
                }
            }

            // Render remaining linked Academic Tables not already placed inline by TableAnchorId
            foreach (var tbl in secAnchoredTables)
            {
                if (renderedAnchoredTableIds.Add(tbl.TableAnchorId))
                {
                    PaginateTableItem(tbl, trackInLot: true);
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
                PaginateRichText("reference", entry.Runs ?? [new(entry.FormattedReference)], profile.BodyFontSizePt - 0.5,
                    1.25, 6, "Left", continuationIndent: 18);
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

        // Reflow filled preliminary indexes after main pagination. Their growth shifts physical
        // destinations only; Arabic main-page numbers and object occurrences remain unchanged.
        var originalPrelimCount = prelimPages.Count;
        var expandedPrelim = AcademicPreliminaryPagination.Reflow(prelimPages, profile, usableW, usableH, MeasureTableText);
        var pageShift = expandedPrelim.Count - originalPrelimCount;
        for (var i = 0; i < tocEntries.Count; i++)
            if (tocEntries[i].PhysicalPageIndex > originalPrelimCount)
                tocEntries[i] = tocEntries[i] with { PhysicalPageIndex = tocEntries[i].PhysicalPageIndex + pageShift };
        var roman = profile.PreliminaryStartPage;
        prelimPages.Clear();
        foreach (var page in expandedPrelim)
            prelimPages.Add(page with { PhysicalPageIndex = prelimPages.Count + 1,
                FormattedPageNumber = page.IsCoverPage ? string.Empty : ToRoman(roman++),
                Blocks = page.Blocks.Select(b => b.TargetPhysicalPageIndex > originalPrelimCount
                    ? b with { TargetPhysicalPageIndex = b.TargetPhysicalPageIndex + pageShift } : b).ToArray() });
        for (var i = 0; i < mainPages.Count; i++)
            mainPages[i] = mainPages[i] with { PhysicalPageIndex = mainPages[i].PhysicalPageIndex + pageShift };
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

            var updatedRows = blk.TableRows?.Select(row =>
            {
                var cells = Enumerable.Range(0, row.Cells.Count)
                    .Select(i => (IReadOnlyList<StructuredInlineRun>)RewriteRuns(row.GetCellRuns(i))).ToArray();
                return new StructuredTableRow(cells.Select(c => string.Concat(c.Select(r => r.Text))).ToArray(), cells);
            }).ToArray();
            result.Add(blk with { Runs = updatedRuns, ListItems = updatedListItems, TableRows = updatedRows });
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

    private static int EstimateTableCellLines(string? text, double usableCellWidthPt, double fontSizePt)
    {
        if (string.IsNullOrWhiteSpace(text)) return 1;
        var charsPerLine = Math.Max(8, (int)(usableCellWidthPt / (fontSizePt * 0.54)));
        var total = 0;
        foreach (var para in text.Replace("\r\n", "\n").Split('\n'))
        {
            total += Math.Max(1, (int)Math.Ceiling(para.Length / (double)charsPerLine));
        }
        return Math.Max(1, total);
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
        if (SkiliteScholar.Infrastructure.Writer.VisualRasterMetadata.TryReadJpeg(png, out var jpegWidth, out var jpegHeight, out _))
            return (jpegWidth, jpegHeight);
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
