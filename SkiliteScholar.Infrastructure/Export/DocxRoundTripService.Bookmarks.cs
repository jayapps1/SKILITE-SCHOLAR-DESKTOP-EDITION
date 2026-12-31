namespace SkiliteScholar.Infrastructure.Export;

public sealed partial class DocxRoundTripService
{
    // Older exports retained only the first half of a GUID. Accept a legacy alias only when
    // the authorized snapshot maps it unambiguously; all new bookmarks retain the full identity.
    private static Dictionary<string, T> BookmarkLookup<T>(IEnumerable<T> entries, string prefix, Func<T, Guid> identity) =>
        entries.SelectMany(entry => AcademicDocxExporter.BookmarkAliases(prefix, identity(entry))
                .Distinct(StringComparer.OrdinalIgnoreCase).Select(key => (key, entry)))
            .GroupBy(x => x.key, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single().entry, StringComparer.OrdinalIgnoreCase);
}
