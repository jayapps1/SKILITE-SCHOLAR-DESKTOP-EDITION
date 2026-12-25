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
}
