namespace SkiliteScholar.Domain.Writer;

/// <summary>
/// Authoritative, deterministic, cycle-safe hierarchical tree traversal for academic document sections.
/// Ensures every parent heading always precedes its descendants, preserves sibling <see cref="ResearchDocumentSection.DisplayOrder"/>,
/// handles orphaned nodes safely, and guarantees every node appears exactly once.
/// </summary>
public static class DocumentHierarchyHelper
{
    public static List<ResearchDocumentSection> OrderHierarchically(IEnumerable<ResearchDocumentSection> sections)
    {
        var all = sections.ToList();
        if (all.Count <= 1) return all;

        var byId = new Dictionary<Guid, ResearchDocumentSection>(all.Count);
        foreach (var s in all)
        {
            byId.TryAdd(s.Id, s);
        }

        var childrenByParent = new Dictionary<Guid, List<ResearchDocumentSection>>();
        var roots = new List<ResearchDocumentSection>();

        foreach (var s in all)
        {
            if (s.ParentSectionId.HasValue && s.ParentSectionId.Value != s.Id && byId.ContainsKey(s.ParentSectionId.Value))
            {
                if (!childrenByParent.TryGetValue(s.ParentSectionId.Value, out var list))
                {
                    list = [];
                    childrenByParent[s.ParentSectionId.Value] = list;
                }
                list.Add(s);
            }
            else
            {
                roots.Add(s);
            }
        }

        static int CompareSiblings(ResearchDocumentSection a, ResearchDocumentSection b)
        {
            var cmp = a.DisplayOrder.CompareTo(b.DisplayOrder);
            if (cmp != 0) return cmp;
            cmp = string.Compare(a.DisplayNumber, b.DisplayNumber, StringComparison.OrdinalIgnoreCase);
            if (cmp != 0) return cmp;
            return a.Id.CompareTo(b.Id);
        }

        roots.Sort(CompareSiblings);
        foreach (var list in childrenByParent.Values)
        {
            list.Sort(CompareSiblings);
        }

        var ordered = new List<ResearchDocumentSection>(all.Count);
        var visited = new HashSet<Guid>(all.Count);

        void Traverse(ResearchDocumentSection node)
        {
            if (!visited.Add(node.Id)) return; // Cycle guard & duplicate-ID guard
            ordered.Add(node);
            if (childrenByParent.TryGetValue(node.Id, out var kids))
            {
                foreach (var child in kids)
                {
                    Traverse(child);
                }
            }
        }

        foreach (var root in roots)
        {
            Traverse(root);
        }

        // Fallback for any disconnected cycle components so no section is ever silently lost
        if (ordered.Count < all.Count)
        {
            foreach (var remaining in all.Where(s => !visited.Contains(s.Id)).OrderBy(s => s.DisplayOrder).ThenBy(s => s.Id))
            {
                Traverse(remaining);
            }
        }

        return ordered;
    }

    /// <summary>
    /// Validates structural integrity of a document's section hierarchy without discarding orphaned or malformed nodes.
    /// Detects duplicate IDs, self-parents, missing/orphaned parents, circular parent chains, duplicate sibling orders,
    /// and nesting-level mismatches so callers can surface actionable diagnostics or guard destructive mutations.
    /// </summary>
    public static DocumentHierarchyValidationReport ValidateHierarchy(IEnumerable<ResearchDocumentSection> sections)
    {
        var all = sections.ToList();
        var issues = new List<DocumentHierarchyIssue>();
        if (all.Count == 0)
        {
            return new DocumentHierarchyValidationReport(true, issues);
        }

        var byId = new Dictionary<Guid, ResearchDocumentSection>(all.Count);
        foreach (var s in all)
        {
            if (!byId.TryAdd(s.Id, s))
            {
                issues.Add(new DocumentHierarchyIssue(
                    "HIER_DUPLICATE_ID",
                    s.Id,
                    s.Title,
                    $"Duplicate section ID '{s.Id}' detected for '{s.Title}'.",
                    IsCritical: true));
            }
        }

        foreach (var s in all)
        {
            if (s.ParentSectionId.HasValue)
            {
                if (s.ParentSectionId.Value == s.Id)
                {
                    issues.Add(new DocumentHierarchyIssue(
                        "HIER_SELF_PARENT",
                        s.Id,
                        s.Title,
                        $"Section '{s.Title}' references itself as its own parent.",
                        IsCritical: true));
                }
                else if (!byId.TryGetValue(s.ParentSectionId.Value, out var parent))
                {
                    issues.Add(new DocumentHierarchyIssue(
                        "HIER_MISSING_PARENT",
                        s.Id,
                        s.Title,
                        $"Section '{s.Title}' references missing parent '{s.ParentSectionId.Value}'. Content is preserved as a top-level fallback.",
                        IsCritical: true));
                }
                else
                {
                    if (s.NestingLevel <= parent.NestingLevel)
                    {
                        issues.Add(new DocumentHierarchyIssue(
                            "HIER_NESTING_LEVEL_MISMATCH",
                            s.Id,
                            s.Title,
                            $"Section '{s.Title}' has nesting level {s.NestingLevel}, which is not deeper than parent '{parent.Title}' (level {parent.NestingLevel}).",
                            IsCritical: false));
                    }

                    // Cycle detection via tortoise/visited chain walk
                    var chain = new HashSet<Guid> { s.Id };
                    var cursor = parent;
                    while (cursor is not null)
                    {
                        if (!chain.Add(cursor.Id))
                        {
                            issues.Add(new DocumentHierarchyIssue(
                                "HIER_CIRCULAR_PARENT",
                                s.Id,
                                s.Title,
                                $"Circular parent relationship detected involving section '{s.Title}'.",
                                IsCritical: true));
                            break;
                        }
                        cursor = cursor.ParentSectionId.HasValue && byId.TryGetValue(cursor.ParentSectionId.Value, out var next)
                            ? next
                            : null;
                    }
                }
            }
        }

        // Duplicate sibling DisplayOrder under the same parent
        foreach (var siblingGroup in all.GroupBy(s => s.ParentSectionId))
        {
            foreach (var dupOrder in siblingGroup.GroupBy(s => s.DisplayOrder).Where(g => g.Count() > 1))
            {
                var titles = string.Join(", ", dupOrder.Select(x => $"'{x.Title}'"));
                var first = dupOrder.First();
                issues.Add(new DocumentHierarchyIssue(
                    "HIER_DUPLICATE_SIBLING_ORDER",
                    first.Id,
                    first.Title,
                    $"Multiple sibling sections share DisplayOrder {dupOrder.Key}: {titles}. Deterministic tie-breaking will be applied.",
                    IsCritical: false));
            }
        }

        var isValid = !issues.Any(i => i.IsCritical);
        return new DocumentHierarchyValidationReport(isValid, issues);
    }

    private static readonly HashSet<string> NonChapterRootTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "cover page", "title page", "declaration", "certification", "dedication",
        "acknowledgements", "acknowledgments", "abstract", "table of contents",
        "contents", "list of figures", "list of tables", "list of abbreviations",
        "list of acronyms", "references", "bibliography", "works cited",
        "appendix", "appendices", "plagiarism declaration", "supervisor approval"
    };

    /// <summary>
    /// Dynamically determines whether a section is a main academic chapter heading from the active
    /// document hierarchy, independent of university, discipline, chapter title, or numbering convention.
    /// Excludes preliminary pages, references, appendices, ordinary subsections, and archived sections.
    /// </summary>
    public static bool IsMainChapterHeading(
        ResearchDocumentSection section,
        IReadOnlyCollection<ResearchDocumentSection> allSections)
    {
        if (section is null || section.IsArchivedByTemplateSync)
        {
            return false;
        }

        // Ordinary subsections and nested subsections are never main chapter headings.
        if (section.ParentSectionId.HasValue || section.NestingLevel > 0)
        {
            return false;
        }

        // Preliminary pages, references, and appendices are structural non-chapter sections.
        if (section.Classification is Templates.SectionClassification.PreliminaryPage
            or Templates.SectionClassification.References
            or Templates.SectionClassification.Appendix)
        {
            return false;
        }

        var normalizedTitle = NormalizeHeadingLabel(section.Title);
        if (NonChapterRootTitles.Contains(normalizedTitle)
            || normalizedTitle.StartsWith("appendix ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Explicitly classified as Chapter, or has child subsections, or is a root-level chapter in a multi-section document.
        if (section.Classification == Templates.SectionClassification.Chapter)
        {
            return true;
        }

        if (HasActiveChildren(section.Id, allSections))
        {
            return true;
        }

        // Root-level numbered chapter headings (e.g., "1", "Chapter 1", "Part I") in a structured document
        var activeRoots = allSections.Where(s => !s.IsArchivedByTemplateSync && !s.ParentSectionId.HasValue && s.NestingLevel == 0).ToList();
        if (activeRoots.Count <= 1)
        {
            return false;
        }

        if (normalizedTitle.StartsWith("chapter ", StringComparison.OrdinalIgnoreCase)
            || normalizedTitle.StartsWith("part ", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrWhiteSpace(section.DisplayNumber))
        {
            return true;
        }

        // If other roots in this document are chapters, treat sibling academic content roots as main chapters too.
        return activeRoots.Any(r => r.Id != section.Id
            && (r.Classification == Templates.SectionClassification.Chapter || HasActiveChildren(r.Id, allSections)));
    }

    public static bool HasActiveChildren(Guid sectionId, IReadOnlyCollection<ResearchDocumentSection> allSections)
        => allSections.Any(s => !s.IsArchivedByTemplateSync && s.ParentSectionId == sectionId);

    public static IReadOnlyList<ResearchDocumentSection> GetDirectChildren(
        Guid sectionId,
        IReadOnlyCollection<ResearchDocumentSection> allSections)
        => allSections
            .Where(s => !s.IsArchivedByTemplateSync && s.ParentSectionId == sectionId)
            .OrderBy(s => s.DisplayOrder)
            .ThenBy(s => s.DisplayNumber, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.Id)
            .ToList();

    public static HashSet<Guid> GetDescendantIds(
        Guid sectionId,
        IReadOnlyCollection<ResearchDocumentSection> allSections)
    {
        var result = new HashSet<Guid>();
        var queue = new Queue<Guid>();
        queue.Enqueue(sectionId);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var child in allSections)
            {
                if (!child.IsArchivedByTemplateSync && child.ParentSectionId == current && result.Add(child.Id))
                {
                    queue.Enqueue(child.Id);
                }
            }
        }
        return result;
    }

    public static int GetAggregatedDescendantWordCount(
        Guid sectionId,
        IReadOnlyCollection<ResearchDocumentSection> allSections)
    {
        var descendantIds = GetDescendantIds(sectionId, allSections);
        if (descendantIds.Count == 0)
        {
            return 0;
        }
        return allSections.Where(s => descendantIds.Contains(s.Id)).Sum(s => s.WordCount);
    }

    public static bool HasDedicatedIntroductoryChild(
        Guid sectionId,
        IReadOnlyCollection<ResearchDocumentSection> allSections)
    {
        foreach (var child in GetDirectChildren(sectionId, allSections))
        {
            var norm = NormalizeHeadingLabel(child.Title);
            if (norm is "introduction" or "overview" or "chapter introduction" or "chapter overview"
                || norm.StartsWith("introduction ", StringComparison.OrdinalIgnoreCase)
                || norm.EndsWith(" introduction", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Resolves whether AI generation is enabled for a section.
    /// - Ordinary subsections are ALWAYS enabled (never disabled because their parent main chapter is disabled).
    /// - Main chapter headings check persisted per-section ID overrides first, then template-section ID overrides.
    /// - When no explicit override exists, main chapters WITH child subsections default to disabled (false)
    ///   to prevent parent/child duplication; childless main chapters default to enabled (true).
    /// </summary>
    public static bool ResolveChapterAiGenerationEnabled(
        ResearchDocumentSection section,
        IReadOnlyCollection<ResearchDocumentSection> allSections,
        IReadOnlyDictionary<Guid, bool>? overridesBySectionId,
        IReadOnlyDictionary<Guid, bool>? overridesByTemplateSectionId = null)
    {
        if (!IsMainChapterHeading(section, allSections))
        {
            return true;
        }

        if (overridesBySectionId is not null && overridesBySectionId.TryGetValue(section.Id, out var explicitValue))
        {
            return explicitValue;
        }

        if (section.TemplateSectionId.HasValue
            && overridesByTemplateSectionId is not null
            && overridesByTemplateSectionId.TryGetValue(section.TemplateSectionId.Value, out var templateValue))
        {
            return templateValue;
        }

        // Default: main chapters with child subsections default to disabled; standalone childless chapters default to enabled.
        return !HasActiveChildren(section.Id, allSections);
    }

    private static string NormalizeHeadingLabel(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }
        var trimmed = title.Trim();
        var cleaned = System.Text.RegularExpressions.Regex.Replace(trimmed, @"\s+", " ");
        return cleaned;
    }
}

public sealed record DocumentHierarchyIssue(
    string Code,
    Guid SectionId,
    string SectionTitle,
    string Message,
    bool IsCritical);

public sealed record DocumentHierarchyValidationReport(
    bool IsValid,
    IReadOnlyList<DocumentHierarchyIssue> Issues);
