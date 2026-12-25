using System.Text;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Infrastructure.Citations;

/// <summary>
/// Deterministic, offline citation and bibliography formatting engine supporting:
/// - IEEE (numeric, first-occurrence order)
/// - APA 7th Edition (author-date, same-year a/b disambiguation, narrative &amp; parenthetical)
/// - Harvard (Cite Them Right UK variant, author-date, narrative &amp; parenthetical)
/// - Vancouver (numeric, first-occurrence order)
/// Never fabricates missing bibliographic metadata.
/// </summary>
public sealed class CitationFormattingEngine : ICitationFormattingEngine
{
    public string SupportedHarvardVariantNote => "Harvard (Cite Them Right UK variant)";

    public IReadOnlyDictionary<Guid, string> ComputeAuthorYearDisambiguationSuffixes(
        IReadOnlyList<WorkspaceReferenceDto> citedReferences)
    {
        var suffixes = new Dictionary<Guid, string>();
        var groups = citedReferences
            .GroupBy(r => (Key: BuildAuthorGroupKey(r), Year: r.PublicationYear ?? -1))
            .Where(g => g.Count() > 1);

        foreach (var group in groups)
        {
            var ordered = group
                .OrderBy(r => r.Title, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.Id)
                .ToList();

            for (var i = 0; i < ordered.Count; i++)
            {
                var letter = ((char)('a' + (i % 26))).ToString();
                suffixes[ordered[i].Id] = letter;
            }
        }

        return suffixes;
    }

    public string FormatInTextCitationGroup(
        CitationStyleOption style,
        IReadOnlyList<(WorkspaceReferenceDto Reference, int? AssignedNumber, string? YearSuffix, string? Locator)> items,
        bool isNarrative = false)
    {
        if (items.Count == 0) return string.Empty;

        return style switch
        {
            CitationStyleOption.IEEE or CitationStyleOption.Numbered => FormatIeeeInText(items),
            CitationStyleOption.Vancouver => FormatVancouverInText(items),
            CitationStyleOption.APA => FormatAuthorDateInText(items, isNarrative, useAmpersand: true),
            CitationStyleOption.Harvard => FormatAuthorDateInText(items, isNarrative, useAmpersand: false),
            CitationStyleOption.Chicago => FormatChicagoInText(items, isNarrative),
            CitationStyleOption.MLA => FormatMlaInText(items, isNarrative),
            _ => FormatIeeeInText(items)
        };
    }

    public string FormatBibliographyEntry(
        CitationStyleOption style,
        WorkspaceReferenceDto r,
        int? assignedNumber = null,
        string? yearSuffix = null)
    {
        return style switch
        {
            CitationStyleOption.Numbered => $"[{(assignedNumber.HasValue ? assignedNumber.Value.ToString() : "?")}] {FormatApaBibliography(r, yearSuffix)}",
            CitationStyleOption.IEEE => FormatIeeeBibliography(r, assignedNumber),
            CitationStyleOption.Vancouver => FormatVancouverBibliography(r, assignedNumber),
            CitationStyleOption.APA => FormatApaBibliography(r, yearSuffix),
            CitationStyleOption.Harvard => FormatHarvardBibliography(r, yearSuffix),
            CitationStyleOption.Chicago => FormatChicagoBibliography(r, yearSuffix),
            CitationStyleOption.MLA => FormatMlaBibliography(r),
            _ => FormatIeeeBibliography(r, assignedNumber)
        };
    }

    private static string FormatIeeeInText(
        IReadOnlyList<(WorkspaceReferenceDto Reference, int? AssignedNumber, string? YearSuffix, string? Locator)> items)
    {
        // Deduplicate by (Reference.Id, Locator) and sort ascending by AssignedNumber so [5, 4, 6] becomes [4, 5, 6]
        // and duplicate [5, 5, 2] becomes [2, 5].
        var ordered = items
            .GroupBy(i => (i.Reference.Id, Loc: (i.Locator ?? string.Empty).Trim()))
            .Select(g => g.First())
            .OrderBy(i => i.AssignedNumber ?? int.MaxValue)
            .ThenBy(i => i.Locator, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var parts = ordered.Select(i =>
        {
            var num = i.AssignedNumber?.ToString() ?? "?";
            return string.IsNullOrWhiteSpace(i.Locator) ? num : $"{num}, {i.Locator.Trim()}";
        });
        return $"[{string.Join(", ", parts)}]";
    }

    private static string FormatVancouverInText(
        IReadOnlyList<(WorkspaceReferenceDto Reference, int? AssignedNumber, string? YearSuffix, string? Locator)> items)
    {
        var ordered = items
            .GroupBy(i => (i.Reference.Id, Loc: (i.Locator ?? string.Empty).Trim()))
            .Select(g => g.First())
            .OrderBy(i => i.AssignedNumber ?? int.MaxValue)
            .ThenBy(i => i.Locator, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var parts = ordered.Select(i =>
        {
            var num = i.AssignedNumber?.ToString() ?? "?";
            return string.IsNullOrWhiteSpace(i.Locator) ? num : $"{num} {i.Locator.Trim()}";
        });
        return $"({string.Join(", ", parts)})";
    }

    private static string FormatAuthorDateInText(
        IReadOnlyList<(WorkspaceReferenceDto Reference, int? AssignedNumber, string? YearSuffix, string? Locator)> items,
        bool isNarrative,
        bool useAmpersand)
    {
        if (isNarrative && items.Count == 1)
        {
            var item = items[0];
            var author = FormatInTextAuthorLabel(item.Reference, useAmpersand: false);
            var year = FormatYearWithSuffix(item.Reference, item.YearSuffix);
            var loc = string.IsNullOrWhiteSpace(item.Locator) ? string.Empty : $", {item.Locator.Trim()}";
            return $"{author} ({year}{loc})";
        }

        var parts = items.Select(item =>
        {
            var author = FormatInTextAuthorLabel(item.Reference, useAmpersand);
            var year = FormatYearWithSuffix(item.Reference, item.YearSuffix);
            var loc = string.IsNullOrWhiteSpace(item.Locator) ? string.Empty : $", {item.Locator.Trim()}";
            return $"{author}, {year}{loc}";
        });
        return $"({string.Join("; ", parts)})";
    }

    private static string FormatChicagoInText(
        IReadOnlyList<(WorkspaceReferenceDto Reference, int? AssignedNumber, string? YearSuffix, string? Locator)> items,
        bool isNarrative)
    {
        if (isNarrative && items.Count == 1)
        {
            var item = items[0];
            var author = FormatInTextAuthorLabel(item.Reference, useAmpersand: false);
            var year = FormatYearWithSuffix(item.Reference, item.YearSuffix);
            var loc = string.IsNullOrWhiteSpace(item.Locator) ? string.Empty : $", {item.Locator.Trim()}";
            return $"{author} ({year}{loc})";
        }

        // Chicago Author-Date omits the comma between author and year: (Smith 2023)
        var parts = items.Select(item =>
        {
            var author = FormatInTextAuthorLabel(item.Reference, useAmpersand: false);
            var year = FormatYearWithSuffix(item.Reference, item.YearSuffix);
            var loc = string.IsNullOrWhiteSpace(item.Locator) ? string.Empty : $", {item.Locator.Trim()}";
            return $"{author} {year}{loc}";
        });
        return $"({string.Join("; ", parts)})";
    }

    private static string FormatMlaInText(
        IReadOnlyList<(WorkspaceReferenceDto Reference, int? AssignedNumber, string? YearSuffix, string? Locator)> items,
        bool isNarrative)
    {
        if (isNarrative && items.Count == 1)
        {
            var item = items[0];
            var author = FormatInTextAuthorLabel(item.Reference, useAmpersand: false);
            return string.IsNullOrWhiteSpace(item.Locator) ? author : $"{author} ({item.Locator.Trim()})";
        }

        // MLA 9 uses author + page locator without year: (Smith 45) or (Smith)
        var parts = items.Select(item =>
        {
            var author = FormatInTextAuthorLabel(item.Reference, useAmpersand: false);
            var loc = string.IsNullOrWhiteSpace(item.Locator) ? string.Empty : $" {item.Locator.Trim()}";
            return $"{author}{loc}";
        });
        return $"({string.Join("; ", parts)})";
    }

    private static string FormatChicagoBibliography(WorkspaceReferenceDto r, string? yearSuffix)
    {
        var sb = new StringBuilder();
        var authors = FormatFullNameAuthors(r.Authors);
        if (!string.IsNullOrWhiteSpace(authors)) sb.Append(authors).Append(". ");
        sb.Append(FormatYearWithSuffix(r, yearSuffix)).Append(". ");
        sb.Append('"').Append(r.Title.TrimEnd('.')).Append(".\" ");
        if (!string.IsNullOrWhiteSpace(r.JournalOrConference))
        {
            sb.Append(r.JournalOrConference.Trim().TrimEnd('.'));
            if (!string.IsNullOrWhiteSpace(r.Volume))
            {
                sb.Append($" {r.Volume.Trim()}");
                if (!string.IsNullOrWhiteSpace(r.Issue)) sb.Append($", no. {r.Issue.Trim()}");
            }
            if (!string.IsNullOrWhiteSpace(r.PageRange)) sb.Append($": {r.PageRange.Trim()}");
            sb.Append('.');
        }
        else if (!string.IsNullOrWhiteSpace(r.Publisher))
        {
            sb.Append(r.Publisher.Trim().TrimEnd('.')).Append('.');
        }
        if (!string.IsNullOrWhiteSpace(r.Doi))
        {
            sb.Append($" https://doi.org/{r.Doi.Trim()}.");
        }
        else if (!string.IsNullOrWhiteSpace(r.Url))
        {
            sb.Append($" {r.Url.Trim()}.");
        }
        return sb.ToString().Trim();
    }

    private static string FormatMlaBibliography(WorkspaceReferenceDto r)
    {
        var sb = new StringBuilder();
        var authors = FormatFullNameAuthors(r.Authors);
        if (!string.IsNullOrWhiteSpace(authors)) sb.Append(authors).Append(". ");
        sb.Append('"').Append(r.Title.TrimEnd('.')).Append(".\" ");
        if (!string.IsNullOrWhiteSpace(r.JournalOrConference))
        {
            sb.Append(r.JournalOrConference.Trim().TrimEnd(','));
            if (!string.IsNullOrWhiteSpace(r.Volume)) sb.Append($", vol. {r.Volume.Trim()}");
            if (!string.IsNullOrWhiteSpace(r.Issue)) sb.Append($", no. {r.Issue.Trim()}");
            if (r.PublicationYear.HasValue) sb.Append($", {r.PublicationYear.Value}");
            if (!string.IsNullOrWhiteSpace(r.PageRange)) sb.Append($", pp. {r.PageRange.Trim()}");
            sb.Append('.');
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(r.Publisher)) sb.Append(r.Publisher.Trim().TrimEnd(',')).Append(", ");
            sb.Append(r.PublicationYear.HasValue ? $"{r.PublicationYear.Value}." : "n.d.");
        }
        if (!string.IsNullOrWhiteSpace(r.Doi))
        {
            sb.Append($" https://doi.org/{r.Doi.Trim()}.");
        }
        else if (!string.IsNullOrWhiteSpace(r.Url))
        {
            sb.Append($" {r.Url.Trim()}.");
        }
        return sb.ToString().Trim();
    }

    private static string FormatFullNameAuthors(IReadOnlyList<ReferenceAuthorDto> authors)
    {
        var ordered = authors.OrderBy(a => a.DisplayOrder).ToList();
        if (ordered.Count == 0) return string.Empty;
        var first = ordered[0];
        var firstFormatted = first.IsOrganization
            ? first.DisplayName.Trim()
            : (!string.IsNullOrWhiteSpace(first.FamilyName) && !string.IsNullOrWhiteSpace(first.GivenName)
                ? $"{first.FamilyName.Trim()}, {first.GivenName.Trim()}"
                : first.DisplayName.Trim());
        if (ordered.Count == 1) return firstFormatted;
        if (ordered.Count == 2) return $"{firstFormatted}, and {ordered[1].DisplayName.Trim()}";
        return $"{firstFormatted}, et al.";
    }

    private static string FormatIeeeBibliography(WorkspaceReferenceDto r, int? num)
    {
        var sb = new StringBuilder();
        sb.Append($"[{(num.HasValue ? num.Value.ToString() : "?")}] ");

        var authors = FormatIeeeAuthors(r.Authors);
        if (!string.IsNullOrWhiteSpace(authors))
        {
            sb.Append(authors).Append(", ");
        }

        if (r.SourceType is AcademicSourceType.Book or AcademicSourceType.Thesis or AcademicSourceType.Dissertation or AcademicSourceType.Standard)
        {
            sb.Append(r.Title.TrimEnd('.')).Append('.');
        }
        else
        {
            sb.Append('"').Append(r.Title.TrimEnd('.')).Append(",\" ");
        }

        if (!string.IsNullOrWhiteSpace(r.JournalOrConference))
        {
            sb.Append(r.JournalOrConference.Trim().TrimEnd(','));
            if (!string.IsNullOrWhiteSpace(r.Volume)) sb.Append($", vol. {r.Volume.Trim()}");
            if (!string.IsNullOrWhiteSpace(r.Issue)) sb.Append($", no. {r.Issue.Trim()}");
            if (!string.IsNullOrWhiteSpace(r.PageRange)) sb.Append($", pp. {r.PageRange.Trim()}");
            sb.Append(", ");
        }
        else if (!string.IsNullOrWhiteSpace(r.Publisher))
        {
            sb.Append(' ').Append(r.Publisher.Trim().TrimEnd(',')).Append(", ");
        }
        else if (!string.IsNullOrWhiteSpace(r.Institution))
        {
            sb.Append(' ').Append(r.Institution.Trim().TrimEnd(',')).Append(", ");
        }

        sb.Append(r.PublicationYear.HasValue ? $"{r.PublicationYear.Value}." : "n.d.");

        if (!string.IsNullOrWhiteSpace(r.Doi))
        {
            sb.Append($" doi: {r.Doi.Trim()}.");
        }
        else if (!string.IsNullOrWhiteSpace(r.Url))
        {
            sb.Append($" [Online]. Available: {r.Url.Trim()}");
        }

        return sb.ToString().Trim();
    }

    private static string FormatApaBibliography(WorkspaceReferenceDto r, string? yearSuffix)
    {
        var sb = new StringBuilder();
        var authors = FormatApaAuthors(r.Authors);
        if (!string.IsNullOrWhiteSpace(authors))
        {
            sb.Append(authors).Append(' ');
        }

        sb.Append('(').Append(FormatYearWithSuffix(r, yearSuffix)).Append("). ");
        sb.Append(r.Title.TrimEnd('.')).Append('.');

        if (!string.IsNullOrWhiteSpace(r.Edition))
        {
            sb.Append($" ({r.Edition.Trim()} ed.).");
        }

        if (!string.IsNullOrWhiteSpace(r.JournalOrConference))
        {
            sb.Append(' ').Append(r.JournalOrConference.Trim().TrimEnd(','));
            if (!string.IsNullOrWhiteSpace(r.Volume))
            {
                sb.Append($", {r.Volume.Trim()}");
                if (!string.IsNullOrWhiteSpace(r.Issue)) sb.Append($"({r.Issue.Trim()})");
            }
            if (!string.IsNullOrWhiteSpace(r.PageRange)) sb.Append($", {r.PageRange.Trim()}");
            sb.Append('.');
        }
        else if (!string.IsNullOrWhiteSpace(r.Publisher))
        {
            sb.Append(' ').Append(r.Publisher.Trim().TrimEnd('.')).Append('.');
        }
        else if (!string.IsNullOrWhiteSpace(r.Institution))
        {
            sb.Append(' ').Append(r.Institution.Trim().TrimEnd('.')).Append('.');
        }

        if (!string.IsNullOrWhiteSpace(r.Doi))
        {
            var doiUrl = r.Doi.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? r.Doi.Trim() : $"https://doi.org/{r.Doi.Trim()}";
            sb.Append(' ').Append(doiUrl);
        }
        else if (!string.IsNullOrWhiteSpace(r.Url))
        {
            sb.Append(' ').Append(r.Url.Trim());
        }

        return sb.ToString().Trim();
    }

    private static string FormatHarvardBibliography(WorkspaceReferenceDto r, string? yearSuffix)
    {
        var sb = new StringBuilder();
        var authors = FormatHarvardAuthors(r.Authors);
        if (!string.IsNullOrWhiteSpace(authors))
        {
            sb.Append(authors).Append(' ');
        }

        sb.Append('(').Append(FormatYearWithSuffix(r, yearSuffix)).Append(") ");
        sb.Append('\'').Append(r.Title.TrimEnd('.')).Append('\'');

        if (!string.IsNullOrWhiteSpace(r.JournalOrConference))
        {
            sb.Append(", ").Append(r.JournalOrConference.Trim().TrimEnd(','));
            if (!string.IsNullOrWhiteSpace(r.Volume))
            {
                sb.Append($", {r.Volume.Trim()}");
                if (!string.IsNullOrWhiteSpace(r.Issue)) sb.Append($"({r.Issue.Trim()})");
            }
            if (!string.IsNullOrWhiteSpace(r.PageRange)) sb.Append($", pp. {r.PageRange.Trim()}");
            sb.Append('.');
        }
        else if (!string.IsNullOrWhiteSpace(r.Publisher))
        {
            sb.Append(". ").Append(r.Publisher.Trim().TrimEnd('.')).Append('.');
        }
        else
        {
            sb.Append('.');
        }

        if (!string.IsNullOrWhiteSpace(r.Doi))
        {
            sb.Append($" Available at: https://doi.org/{r.Doi.Trim()}.");
        }
        else if (!string.IsNullOrWhiteSpace(r.Url))
        {
            sb.Append($" Available at: {r.Url.Trim()}");
            if (!string.IsNullOrWhiteSpace(r.AccessDate))
            {
                sb.Append($" (Accessed: {r.AccessDate.Trim()})");
            }
            sb.Append('.');
        }

        return sb.ToString().Trim();
    }

    private static string FormatVancouverBibliography(WorkspaceReferenceDto r, int? num)
    {
        var sb = new StringBuilder();
        sb.Append($"{(num.HasValue ? num.Value.ToString() : "?")}. ");

        var authors = FormatVancouverAuthors(r.Authors);
        if (!string.IsNullOrWhiteSpace(authors))
        {
            sb.Append(authors).Append(". ");
        }

        sb.Append(r.Title.TrimEnd('.')).Append(". ");

        if (!string.IsNullOrWhiteSpace(r.JournalOrConference))
        {
            sb.Append(r.JournalOrConference.Trim().TrimEnd('.')).Append(". ");
            sb.Append(r.PublicationYear.HasValue ? r.PublicationYear.Value.ToString() : "n.d.");
            if (!string.IsNullOrWhiteSpace(r.Volume))
            {
                sb.Append($";{r.Volume.Trim()}");
                if (!string.IsNullOrWhiteSpace(r.Issue)) sb.Append($"({r.Issue.Trim()})");
            }
            if (!string.IsNullOrWhiteSpace(r.PageRange)) sb.Append($":{r.PageRange.Trim()}");
            sb.Append('.');
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(r.Publisher)) sb.Append(r.Publisher.Trim().TrimEnd('.')).Append("; ");
            sb.Append(r.PublicationYear.HasValue ? $"{r.PublicationYear.Value}." : "n.d.");
        }

        if (!string.IsNullOrWhiteSpace(r.Doi))
        {
            sb.Append($" doi:{r.Doi.Trim()}");
        }

        return sb.ToString().Trim();
    }

    private static string BuildAuthorGroupKey(WorkspaceReferenceDto r) =>
        FormatInTextAuthorLabel(r, useAmpersand: false).ToLowerInvariant();

    private static string FormatInTextAuthorLabel(WorkspaceReferenceDto r, bool useAmpersand)
    {
        var ordered = r.Authors.OrderBy(a => a.DisplayOrder).ToList();
        if (ordered.Count == 0)
        {
            var shortTitle = r.Title.Length > 28 ? r.Title[..28].Trim() + "…" : r.Title;
            return string.IsNullOrWhiteSpace(shortTitle) ? "Unknown" : shortTitle;
        }

        if (ordered.Count == 1) return GetSurnameOrOrg(ordered[0]);
        if (ordered.Count == 2)
        {
            var conj = useAmpersand ? " & " : " and ";
            return $"{GetSurnameOrOrg(ordered[0])}{conj}{GetSurnameOrOrg(ordered[1])}";
        }
        return $"{GetSurnameOrOrg(ordered[0])} et al.";
    }

    private static string FormatYearWithSuffix(WorkspaceReferenceDto r, string? yearSuffix) =>
        r.PublicationYear.HasValue ? $"{r.PublicationYear.Value}{yearSuffix}" : $"n.d.{yearSuffix}";

    private static string GetSurnameOrOrg(ReferenceAuthorDto a)
    {
        if (a.IsOrganization) return a.DisplayName.Trim();
        if (!string.IsNullOrWhiteSpace(a.FamilyName)) return a.FamilyName.Trim();
        var parts = a.DisplayName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 ? parts[^1].TrimEnd(',') : a.DisplayName.Trim();
    }

    private static string GetInitials(ReferenceAuthorDto a, bool withDots)
    {
        if (a.IsOrganization) return string.Empty;
        var given = a.GivenName;
        if (string.IsNullOrWhiteSpace(given))
        {
            var parts = a.DisplayName.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length <= 1) return string.Empty;
            given = string.Join(" ", parts[..^1]);
        }

        var initials = given.Split([' ', '-', '.'], StringSplitOptions.RemoveEmptyEntries)
            .Select(p => char.ToUpperInvariant(p[0]).ToString());
        return withDots ? string.Join(" ", initials.Select(ch => ch + ".")) : string.Concat(initials);
    }

    private static string FormatIeeeAuthors(IReadOnlyList<ReferenceAuthorDto> authors)
    {
        var ordered = authors.OrderBy(a => a.DisplayOrder).ToList();
        if (ordered.Count == 0) return string.Empty;
        var formatted = ordered.Select(a =>
        {
            if (a.IsOrganization) return a.DisplayName.Trim();
            var init = GetInitials(a, withDots: true);
            var sur = GetSurnameOrOrg(a);
            return string.IsNullOrWhiteSpace(init) ? sur : $"{init} {sur}";
        }).ToList();

        if (formatted.Count == 1) return formatted[0];
        if (formatted.Count == 2) return $"{formatted[0]} and {formatted[1]}";
        if (formatted.Count > 6) return $"{formatted[0]} et al.";
        return $"{string.Join(", ", formatted[..^1])}, and {formatted[^1]}";
    }

    private static string FormatApaAuthors(IReadOnlyList<ReferenceAuthorDto> authors)
    {
        var ordered = authors.OrderBy(a => a.DisplayOrder).ToList();
        if (ordered.Count == 0) return string.Empty;
        var formatted = ordered.Select(a =>
        {
            if (a.IsOrganization) return a.DisplayName.Trim();
            var init = GetInitials(a, withDots: true);
            var sur = GetSurnameOrOrg(a);
            return string.IsNullOrWhiteSpace(init) ? sur : $"{sur}, {init}";
        }).ToList();

        if (formatted.Count == 1) return formatted[0];
        if (formatted.Count == 2) return $"{formatted[0]}, & {formatted[1]}";
        return $"{string.Join(", ", formatted[..^1])}, & {formatted[^1]}";
    }

    private static string FormatHarvardAuthors(IReadOnlyList<ReferenceAuthorDto> authors)
    {
        var ordered = authors.OrderBy(a => a.DisplayOrder).ToList();
        if (ordered.Count == 0) return string.Empty;
        var formatted = ordered.Select(a =>
        {
            if (a.IsOrganization) return a.DisplayName.Trim();
            var init = GetInitials(a, withDots: true).Replace(" ", string.Empty);
            var sur = GetSurnameOrOrg(a);
            return string.IsNullOrWhiteSpace(init) ? sur : $"{sur}, {init}";
        }).ToList();

        if (formatted.Count == 1) return formatted[0];
        if (formatted.Count == 2) return $"{formatted[0]} and {formatted[1]}";
        return $"{string.Join(", ", formatted[..^1])} and {formatted[^1]}";
    }

    private static string FormatVancouverAuthors(IReadOnlyList<ReferenceAuthorDto> authors)
    {
        var ordered = authors.OrderBy(a => a.DisplayOrder).ToList();
        if (ordered.Count == 0) return string.Empty;
        var formatted = ordered.Take(6).Select(a =>
        {
            if (a.IsOrganization) return a.DisplayName.Trim();
            var init = GetInitials(a, withDots: false);
            var sur = GetSurnameOrOrg(a);
            return string.IsNullOrWhiteSpace(init) ? sur : $"{sur} {init}";
        }).ToList();

        var joined = string.Join(", ", formatted);
        return ordered.Count > 6 ? $"{joined}, et al" : joined;
    }
}
