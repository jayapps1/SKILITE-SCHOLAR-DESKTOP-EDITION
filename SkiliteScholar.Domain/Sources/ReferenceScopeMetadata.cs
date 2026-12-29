using System.Text.RegularExpressions;

namespace SkiliteScholar.Domain.Sources;

public enum ReferenceRelevanceStatus
{
    Unreviewed = 0,
    Relevant = 1,
    PartiallyRelevant = 2,
    Irrelevant = 3
}

/// <summary>
/// Zero-migration persistence helper for Java-aligned reference scopes (Grounds Research Design,
/// Active in Report Citations), project relevance, and stable citation keys stored cleanly via
/// reserved system tags on <see cref="AcademicSource.Tags"/> (prefixed with <c>__ref:</c>).
/// User-visible tags automatically exclude these reserved system entries.
/// </summary>
public static partial class ReferenceScopeMetadata
{
    public const string SystemTagPrefix = "__ref:";
    private const string KeyPrefix = "__ref:key=";
    private const string DesignPrefix = "__ref:design=";
    private const string ReportPrefix = "__ref:report=";
    private const string RelevancePrefix = "__ref:rel=";

    [GeneratedRegex(@"[^a-z0-9]+", RegexOptions.Compiled)]
    private static partial Regex NonAlphaNumLowerRegex();

    public static bool IsSystemTag(string? tagName) =>
        !string.IsNullOrWhiteSpace(tagName)
        && tagName.StartsWith(SystemTagPrefix, StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<string> FilterUserTags(IEnumerable<string> tags) =>
        tags.Where(t => !IsSystemTag(t)).ToList();

    public static (string CitationKey, bool GroundsResearchDesign, bool ActiveInReportCitations, ReferenceRelevanceStatus Relevance)
        ReadFromSource(AcademicSource source)
    {
        string? storedKey = string.IsNullOrWhiteSpace(source.CitationKey) ? null : source.CitationKey.Trim();
        var groundsResearchDesign = source.GroundsResearchDesign;
        var activeInReportCitations = source.ActiveInReportCitations;
        var relevance = source.RelevanceStatus;

        // Backward-compatibility fallback for any legacy __ref: system tags not yet migrated
        foreach (var tag in source.Tags)
        {
            var raw = tag.Name?.Trim() ?? string.Empty;
            if (!IsSystemTag(raw)) continue;

            if (raw.StartsWith(KeyPrefix, StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(storedKey))
            {
                var val = raw[KeyPrefix.Length..].Trim();
                if (!string.IsNullOrWhiteSpace(val)) storedKey = val;
            }
            else if (raw.StartsWith(DesignPrefix, StringComparison.OrdinalIgnoreCase) && groundsResearchDesign)
            {
                groundsResearchDesign = raw[DesignPrefix.Length..].Trim() != "0";
            }
            else if (raw.StartsWith(ReportPrefix, StringComparison.OrdinalIgnoreCase) && activeInReportCitations)
            {
                activeInReportCitations = raw[ReportPrefix.Length..].Trim() != "0";
            }
            else if (raw.StartsWith(RelevancePrefix, StringComparison.OrdinalIgnoreCase) && relevance == ReferenceRelevanceStatus.Unreviewed)
            {
                if (Enum.TryParse<ReferenceRelevanceStatus>(raw[RelevancePrefix.Length..].Trim(), ignoreCase: true, out var parsed))
                {
                    relevance = parsed;
                }
            }
        }

        var effectiveKey = storedKey ?? GenerateDefaultCitationKey(source);
        return (effectiveKey, groundsResearchDesign, activeInReportCitations, relevance);
    }

    public static IReadOnlyList<SourceTag> BuildSystemTags(
        Guid sourceId,
        string? citationKey,
        bool groundsResearchDesign,
        bool activeInReportCitations,
        ReferenceRelevanceStatus relevance)
    {
        var list = new List<SourceTag>();

        void Add(string value)
        {
            var norm = SourceTag.NormalizeTag(value);
            if (value.Length > 80) value = value[..80];
            if (norm.Length > 80) norm = norm[..80];
            list.Add(new SourceTag
            {
                Id = Guid.NewGuid(),
                AcademicSourceId = sourceId,
                Name = value,
                NormalizedName = norm
            });
        }

        if (!string.IsNullOrWhiteSpace(citationKey))
        {
            var cleanKey = SanitizeCitationKey(citationKey);
            if (!string.IsNullOrWhiteSpace(cleanKey))
            {
                Add(KeyPrefix + cleanKey);
            }
        }

        if (!groundsResearchDesign) Add(DesignPrefix + "0");
        if (!activeInReportCitations) Add(ReportPrefix + "0");
        if (relevance != ReferenceRelevanceStatus.Unreviewed) Add(RelevancePrefix + relevance);

        return list;
    }

    public static string GenerateDefaultCitationKey(AcademicSource source)
    {
        var firstAuthor = source.Authors.OrderBy(a => a.DisplayOrder).FirstOrDefault();
        var surname = firstAuthor?.FamilyName;
        if (string.IsNullOrWhiteSpace(surname) && !string.IsNullOrWhiteSpace(firstAuthor?.DisplayName))
        {
            var words = firstAuthor.DisplayName.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries);
            surname = words.Length > 0 ? words[^1] : "ref";
        }
        surname = NonAlphaNumLowerRegex().Replace((surname ?? "ref").ToLowerInvariant(), string.Empty);
        if (string.IsNullOrWhiteSpace(surname)) surname = "ref";

        var year = source.PublicationYear?.ToString() ?? "nd";
        var titleWord = (source.Title ?? string.Empty)
            .Split([' ', '-', ':', '/', '_', '.'], StringSplitOptions.RemoveEmptyEntries)
            .Select(w => NonAlphaNumLowerRegex().Replace(w.ToLowerInvariant(), string.Empty))
            .FirstOrDefault(w => w.Length >= 4 && w is not ("with" or "from" or "that" or "this" or "using" or "based" or "study"))
            ?? "work";

        var key = $"{surname}{year}{titleWord}";
        return key.Length > 48 ? key[..48] : key;
    }

    public static string SanitizeCitationKey(string raw)
    {
        var clean = Regex.Replace(raw.Trim(), @"[^A-Za-z0-9_\-:.]+", string.Empty);
        return clean.Length > 60 ? clean[..60] : clean;
    }
}
