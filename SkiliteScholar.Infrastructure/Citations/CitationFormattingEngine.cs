using System.Text;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Writer;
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
                var letter = TemplateHierarchyEngine.GetAlphabeticLabel(i + 1).ToLowerInvariant();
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
            CitationStyleOption.Numbered => FormatNumberedLegacyInText(items),
            CitationStyleOption.IEEE => FormatIeeeInText(items),
            CitationStyleOption.NumericApa => FormatNumericApaInText(items),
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
            CitationStyleOption.Numbered or CitationStyleOption.NumericApa =>
                $"[{(assignedNumber.HasValue ? assignedNumber.Value.ToString() : "?")}] {FormatApaBibliography(r, yearSuffix)}",
            CitationStyleOption.IEEE => FormatIeeeBibliography(r, assignedNumber),
            CitationStyleOption.Vancouver => FormatVancouverBibliography(r, assignedNumber),
            CitationStyleOption.APA => FormatApaBibliography(r, yearSuffix),
            CitationStyleOption.Harvard => FormatHarvardBibliography(r, yearSuffix),
            CitationStyleOption.Chicago => FormatChicagoBibliography(r, yearSuffix),
            CitationStyleOption.MLA => FormatMlaBibliography(r),
            _ => FormatIeeeBibliography(r, assignedNumber)
        };
    }

    public IReadOnlyList<StructuredInlineRun> FormatBibliographyEntryRuns(
        CitationStyleOption style,
        WorkspaceReferenceDto r,
        int? assignedNumber = null,
        string? yearSuffix = null)
    {
        var fullText = FormatBibliographyEntry(style, r, assignedNumber, yearSuffix);
        if (string.IsNullOrWhiteSpace(fullText)) return [];

        // Vancouver (ICMJE) does not italicize journal or standalone titles
        if (style == CitationStyleOption.Vancouver)
        {
            return [new StructuredInlineRun(fullText)];
        }

        // Preserve italics on journal/conference container titles (or book/thesis titles when standalone)
        var italicStandalone = r.SourceType is AcademicSourceType.Book or AcademicSourceType.Thesis or AcademicSourceType.Dissertation ||
            (style == CitationStyleOption.APA && r.SourceType is AcademicSourceType.TechnicalReport or AcademicSourceType.GovernmentReport or
                AcademicSourceType.Dataset or AcademicSourceType.SoftwareDocumentation or AcademicSourceType.Standard or AcademicSourceType.Website);
        var italicTarget = !string.IsNullOrWhiteSpace(r.JournalOrConference)
            ? r.JournalOrConference.Trim().TrimEnd(',', '.')
            : (italicStandalone
                ? r.Title.Trim().TrimEnd('.')
                : null);

        if (string.IsNullOrWhiteSpace(italicTarget))
        {
            return [new StructuredInlineRun(fullText)];
        }

        var idx = fullText.IndexOf(italicTarget, StringComparison.Ordinal);
        if (idx < 0)
        {
            return [new StructuredInlineRun(fullText)];
        }

        var runs = new List<StructuredInlineRun>(3);
        if (idx > 0) runs.Add(new StructuredInlineRun(fullText[..idx]));
        runs.Add(new StructuredInlineRun(fullText.Substring(idx, italicTarget.Length), Italic: true));
        if (idx + italicTarget.Length < fullText.Length)
        {
            runs.Add(new StructuredInlineRun(fullText[(idx + italicTarget.Length)..]));
        }
        return runs;
    }

    /// <summary>
    /// Deterministic bibliography sort key used identically by DocumentCitationService and AcademicDocumentCompiler:
    /// orders by primary author surname/organization (or title when authorless, stripping leading articles),
    /// then full ordered surnames, then publication year (missing dates sorted last), then title, then stable ID.
    /// </summary>
    public string BuildBibliographySortKey(CitationStyleOption style, WorkspaceReferenceDto r)
    {
        var orderedAuthors = r.Authors.OrderBy(a => a.DisplayOrder).ToList();
        string primaryKey;
        string allAuthorsKey;

        if (orderedAuthors.Count == 0)
        {
            primaryKey = StripLeadingArticle(r.Title);
            allAuthorsKey = string.Empty;
        }
        else
        {
            primaryKey = orderedAuthors[0].IsOrganization
                ? StripLeadingArticle(orderedAuthors[0].DisplayName)
                : GetSurnameOrOrg(orderedAuthors[0]);
            allAuthorsKey = string.Join("|", orderedAuthors.Select(a =>
                a.IsOrganization ? a.DisplayName.Trim() : $"{GetSurnameOrOrg(a)},{GetInitials(a, withDots: false)}"));
        }

        var yearKey = r.PublicationYear.HasValue ? r.PublicationYear.Value.ToString("D4") : "9999";
        var titleKey = StripLeadingArticle(r.Title);
        return $"{primaryKey.ToLowerInvariant()}\u001F{allAuthorsKey.ToLowerInvariant()}\u001F{yearKey}\u001F{titleKey.ToLowerInvariant()}\u001F{r.Id:N}";
    }

    private static string StripLeadingArticle(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var s = text.Trim();
        foreach (var art in new[] { "the ", "a ", "an " })
        {
            if (s.StartsWith(art, StringComparison.OrdinalIgnoreCase) && s.Length > art.Length)
            {
                return s[art.Length..].TrimStart();
            }
        }
        return s;
    }

    private static string FormatNumberedLegacyInText(
        IReadOnlyList<(WorkspaceReferenceDto Reference, int? AssignedNumber, string? YearSuffix, string? Locator)> items)
    {
        var ordered = DeduplicateAndSortNumeric(items);
        var parts = ordered.Select(i =>
        {
            var num = i.AssignedNumber?.ToString() ?? "?";
            return string.IsNullOrWhiteSpace(i.Locator) ? num : $"{num}, {i.Locator.Trim()}";
        });
        return $"[{string.Join(", ", parts)}]";
    }

    private static string FormatIeeeInText(
        IReadOnlyList<(WorkspaceReferenceDto Reference, int? AssignedNumber, string? YearSuffix, string? Locator)> items)
    {
        // IEEE Reference Guide (2023): separate brackets per reference ([1], [3], [5]),
        // en-dash range compression for 3+ consecutive locator-free references ([1]–[3]),
        // and explicit locators preserved inside brackets ([1, p. 15]).
        var ordered = DeduplicateAndSortNumeric(items);
        return FormatBracketedCompressedRuns(ordered);
    }

    /// <summary>
    /// Custom Hybrid Numeric + APA in-text format: [1], [2], [1], [3], and [1]–[3] for 3+ consecutive locator-free runs.
    /// </summary>
    private static string FormatNumericApaInText(
        IReadOnlyList<(WorkspaceReferenceDto Reference, int? AssignedNumber, string? YearSuffix, string? Locator)> items)
    {
        var ordered = DeduplicateAndSortNumeric(items);
        return FormatBracketedCompressedRuns(ordered);
    }

    private static string FormatVancouverInText(
        IReadOnlyList<(WorkspaceReferenceDto Reference, int? AssignedNumber, string? YearSuffix, string? Locator)> items)
    {
        var ordered = DeduplicateAndSortNumeric(items);
        var tokens = new List<string>();
        var idx = 0;
        while (idx < ordered.Count)
        {
            var cur = ordered[idx];
            if (!cur.AssignedNumber.HasValue || !string.IsNullOrWhiteSpace(cur.Locator))
            {
                var num = cur.AssignedNumber?.ToString() ?? "?";
                tokens.Add(string.IsNullOrWhiteSpace(cur.Locator) ? num : $"{num} {cur.Locator.Trim()}");
                idx++;
                continue;
            }

            var runStart = cur.AssignedNumber.Value;
            var runEnd = runStart;
            var next = idx + 1;
            while (next < ordered.Count
                   && ordered[next].AssignedNumber.HasValue
                   && string.IsNullOrWhiteSpace(ordered[next].Locator)
                   && ordered[next].AssignedNumber!.Value == runEnd + 1)
            {
                runEnd = ordered[next].AssignedNumber!.Value;
                next++;
            }

            var runLen = next - idx;
            if (runLen >= 3)
            {
                tokens.Add($"{runStart}–{runEnd}");
            }
            else
            {
                for (var k = idx; k < next; k++)
                {
                    tokens.Add(ordered[k].AssignedNumber!.Value.ToString());
                }
            }
            idx = next;
        }
        return $"({string.Join(", ", tokens)})";
    }

    private static List<(WorkspaceReferenceDto Reference, int? AssignedNumber, string? YearSuffix, string? Locator)> DeduplicateAndSortNumeric(
        IReadOnlyList<(WorkspaceReferenceDto Reference, int? AssignedNumber, string? YearSuffix, string? Locator)> items) =>
        items
            .GroupBy(i => (i.Reference.Id, Loc: (i.Locator ?? string.Empty).Trim()))
            .Select(g => g.First())
            .OrderBy(i => i.AssignedNumber ?? int.MaxValue)
            .ThenBy(i => i.Locator, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static bool HasConsecutiveRunOfAtLeast3(
        List<(WorkspaceReferenceDto Reference, int? AssignedNumber, string? YearSuffix, string? Locator)> ordered)
    {
        var run = 0;
        int? prev = null;
        foreach (var item in ordered)
        {
            if (item.AssignedNumber.HasValue && string.IsNullOrWhiteSpace(item.Locator))
            {
                if (prev.HasValue && item.AssignedNumber.Value == prev.Value + 1) run++;
                else run = 1;
                prev = item.AssignedNumber.Value;
                if (run >= 3) return true;
            }
            else
            {
                run = 0;
                prev = null;
            }
        }
        return false;
    }

    private static string FormatBracketedCompressedRuns(
        List<(WorkspaceReferenceDto Reference, int? AssignedNumber, string? YearSuffix, string? Locator)> ordered)
    {
        var tokens = new List<string>();
        var idx = 0;
        while (idx < ordered.Count)
        {
            var cur = ordered[idx];
            if (!cur.AssignedNumber.HasValue || !string.IsNullOrWhiteSpace(cur.Locator))
            {
                var num = cur.AssignedNumber?.ToString() ?? "?";
                tokens.Add(string.IsNullOrWhiteSpace(cur.Locator) ? $"[{num}]" : $"[{num}, {cur.Locator.Trim()}]");
                idx++;
                continue;
            }

            var runStart = cur.AssignedNumber.Value;
            var runEnd = runStart;
            var next = idx + 1;
            while (next < ordered.Count
                   && ordered[next].AssignedNumber.HasValue
                   && string.IsNullOrWhiteSpace(ordered[next].Locator)
                   && ordered[next].AssignedNumber!.Value == runEnd + 1)
            {
                runEnd = ordered[next].AssignedNumber!.Value;
                next++;
            }

            var runLen = next - idx;
            if (runLen >= 3)
            {
                tokens.Add($"[{runStart}]–[{runEnd}]");
            }
            else
            {
                for (var k = idx; k < next; k++)
                {
                    tokens.Add($"[{ordered[k].AssignedNumber!.Value}]");
                }
            }
            idx = next;
        }

        return string.Join(", ", tokens);
    }

    private static string FormatAuthorDateInText(
        IReadOnlyList<(WorkspaceReferenceDto Reference, int? AssignedNumber, string? YearSuffix, string? Locator)> items,
        bool isNarrative,
        bool useAmpersand)
    {
        // Deduplicate accidental duplicate (Reference.Id, Locator) within the same occurrence
        var deduped = items
            .GroupBy(i => (i.Reference.Id, Loc: (i.Locator ?? string.Empty).Trim()))
            .Select(g => g.First())
            .ToList();

        if (isNarrative)
        {
            var narrativeParts = deduped.Select(item =>
            {
                var author = FormatInTextAuthorLabel(item.Reference, useAmpersand: false);
                var year = FormatYearWithSuffix(item.Reference, item.YearSuffix);
                var loc = string.IsNullOrWhiteSpace(item.Locator) ? string.Empty : $", {item.Locator.Trim()}";
                return $"{author} ({year}{loc})";
            }).ToList();

            if (narrativeParts.Count == 1) return narrativeParts[0];
            if (narrativeParts.Count == 2) return $"{narrativeParts[0]} and {narrativeParts[1]}";
            return $"{string.Join(", ", narrativeParts[..^1])}, and {narrativeParts[^1]}";
        }

        // APA 7 §8.12: parenthetical multi-source groups are ordered alphabetically by first author, then chronologically
        if (useAmpersand && deduped.Count > 1)
        {
            deduped = deduped
                .OrderBy(i => FormatInTextAuthorLabel(i.Reference, useAmpersand: false), StringComparer.OrdinalIgnoreCase)
                .ThenBy(i => i.Reference.PublicationYear ?? int.MaxValue)
                .ThenBy(i => i.YearSuffix ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        // Collapse consecutive/grouped same-author works without locators: (Mensah, 2024a, 2024b)
        var groups = new List<string>();
        var idx = 0;
        while (idx < deduped.Count)
        {
            var item = deduped[idx];
            var author = FormatInTextAuthorLabel(item.Reference, useAmpersand);
            var year = FormatYearWithSuffix(item.Reference, item.YearSuffix);

            if (string.IsNullOrWhiteSpace(item.Locator))
            {
                var years = new List<string> { year };
                var next = idx + 1;
                while (next < deduped.Count
                       && string.IsNullOrWhiteSpace(deduped[next].Locator)
                       && string.Equals(FormatInTextAuthorLabel(deduped[next].Reference, useAmpersand), author, StringComparison.OrdinalIgnoreCase))
                {
                    years.Add(FormatYearWithSuffix(deduped[next].Reference, deduped[next].YearSuffix));
                    next++;
                }
                groups.Add($"{author}, {string.Join(", ", years)}");
                idx = next;
            }
            else
            {
                groups.Add($"{author}, {year}, {item.Locator.Trim()}");
                idx++;
            }
        }

        return $"({string.Join("; ", groups)})";
    }

    private static string FormatChicagoInText(
        IReadOnlyList<(WorkspaceReferenceDto Reference, int? AssignedNumber, string? YearSuffix, string? Locator)> items,
        bool isNarrative)
    {
        var deduped = items
            .GroupBy(i => (i.Reference.Id, Loc: (i.Locator ?? string.Empty).Trim()))
            .Select(g => g.First())
            .ToList();

        if (isNarrative)
        {
            var narrativeParts = deduped.Select(item =>
            {
                var author = FormatInTextAuthorLabel(item.Reference, useAmpersand: false);
                var year = FormatYearWithSuffix(item.Reference, item.YearSuffix);
                var loc = FormatChicagoLocatorSuffix(item.Locator);
                return $"{author} ({year}{loc})";
            }).ToList();

            if (narrativeParts.Count == 1) return narrativeParts[0];
            if (narrativeParts.Count == 2) return $"{narrativeParts[0]} and {narrativeParts[1]}";
            return $"{string.Join(", ", narrativeParts[..^1])}, and {narrativeParts[^1]}";
        }

        // Chicago Author-Date (17th/18th ed.) omits comma between author and year and omits "p."/"pp." for plain page numbers: (Smith 2023, 15)
        var parts = deduped.Select(item =>
        {
            var author = FormatInTextAuthorLabel(item.Reference, useAmpersand: false);
            var year = FormatYearWithSuffix(item.Reference, item.YearSuffix);
            var loc = FormatChicagoLocatorSuffix(item.Locator);
            return $"{author} {year}{loc}";
        });
        return $"({string.Join("; ", parts)})";
    }

    private static string FormatChicagoLocatorSuffix(string? locator)
    {
        if (string.IsNullOrWhiteSpace(locator)) return string.Empty;
        var trimmed = locator.Trim();
        // Strip leading "p." / "pp." when followed by a page number/range per Chicago Author-Date
        var match = System.Text.RegularExpressions.Regex.Match(trimmed, @"^pp?\.\s*(\d.*)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success ? $", {match.Groups[1].Value.Trim()}" : $", {trimmed}";
    }

    private static string FormatMlaInText(
        IReadOnlyList<(WorkspaceReferenceDto Reference, int? AssignedNumber, string? YearSuffix, string? Locator)> items,
        bool isNarrative)
    {
        var deduped = items
            .GroupBy(i => (i.Reference.Id, Loc: (i.Locator ?? string.Empty).Trim()))
            .Select(g => g.First())
            .ToList();

        if (isNarrative)
        {
            var narrativeParts = deduped.Select(item =>
            {
                var author = FormatInTextAuthorLabel(item.Reference, useAmpersand: false);
                return string.IsNullOrWhiteSpace(item.Locator) ? author : $"{author} ({item.Locator.Trim()})";
            }).ToList();

            if (narrativeParts.Count == 1) return narrativeParts[0];
            if (narrativeParts.Count == 2) return $"{narrativeParts[0]} and {narrativeParts[1]}";
            return $"{string.Join(", ", narrativeParts[..^1])}, and {narrativeParts[^1]}";
        }

        // MLA 9 uses author + locator without year: (Smith p. 45) or (Smith 45) or (Smith)
        var parts = deduped.Select(item =>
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
        var authors = FormatFullNameAuthors(r.Authors, maxAuthorsBeforeEtAl: 10);
        if (!string.IsNullOrWhiteSpace(authors))
        {
            sb.Append(authors).Append(authors.EndsWith('.') ? " " : ". ");
        }
        sb.Append(FormatYearWithSuffix(r, yearSuffix)).Append(". ");
        var isStandalone = IsStandaloneWork(r);
        if (isStandalone)
        {
            sb.Append(r.Title.TrimEnd('.')).Append(". ");
        }
        else
        {
            sb.Append('"').Append(r.Title.TrimEnd('.')).Append(".\" ");
        }
        if (!string.IsNullOrWhiteSpace(r.JournalOrConference))
        {
            sb.Append(r.JournalOrConference.Trim().TrimEnd('.'));
            if (!string.IsNullOrWhiteSpace(r.Volume))
            {
                sb.Append($" {r.Volume.Trim()}");
                if (!string.IsNullOrWhiteSpace(r.Issue)) sb.Append($", no. {r.Issue.Trim()}");
            }
            if (!string.IsNullOrWhiteSpace(r.PageRange)) sb.Append($": {r.PageRange.Trim()}");
            else if (!string.IsNullOrWhiteSpace(r.ArticleNumber)) sb.Append($", Article {r.ArticleNumber.Trim()}");
            sb.Append('.');
        }
        else if (!string.IsNullOrWhiteSpace(r.Publisher))
        {
            sb.Append(r.Publisher.Trim().TrimEnd('.')).Append('.');
        }
        else if (!string.IsNullOrWhiteSpace(r.Institution))
        {
            sb.Append(r.Institution.Trim().TrimEnd('.')).Append('.');
        }
        if (!string.IsNullOrWhiteSpace(r.ArticleNumber) && string.IsNullOrWhiteSpace(r.JournalOrConference))
            sb.Append($" Article {r.ArticleNumber.Trim()}.");

        if (!string.IsNullOrWhiteSpace(r.Doi))
        {
            sb.Append($" {NormalizeDoiUrl(r.Doi)}.");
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
        var authors = FormatFullNameAuthors(r.Authors, maxAuthorsBeforeEtAl: 2);
        if (!string.IsNullOrWhiteSpace(authors))
        {
            sb.Append(authors).Append(authors.EndsWith('.') ? " " : ". ");
        }
        var isStandalone = IsStandaloneWork(r);
        if (isStandalone)
        {
            sb.Append(r.Title.TrimEnd('.')).Append(". ");
        }
        else
        {
            sb.Append('"').Append(r.Title.TrimEnd('.')).Append(".\" ");
        }
        if (!string.IsNullOrWhiteSpace(r.JournalOrConference))
        {
            sb.Append(r.JournalOrConference.Trim().TrimEnd(','));
            if (!string.IsNullOrWhiteSpace(r.Volume)) sb.Append($", vol. {r.Volume.Trim()}");
            if (!string.IsNullOrWhiteSpace(r.Issue)) sb.Append($", no. {r.Issue.Trim()}");
            if (r.PublicationYear.HasValue) sb.Append($", {r.PublicationYear.Value}");
            if (!string.IsNullOrWhiteSpace(r.PageRange)) sb.Append($", pp. {r.PageRange.Trim()}");
            else if (!string.IsNullOrWhiteSpace(r.ArticleNumber)) sb.Append($", Article {r.ArticleNumber.Trim()}");
            sb.Append('.');
        }
        else
        {
            var pub = !string.IsNullOrWhiteSpace(r.Publisher) ? r.Publisher.Trim().TrimEnd(',', '.') : r.Institution?.Trim().TrimEnd(',', '.');
            if (!string.IsNullOrWhiteSpace(pub) && r.PublicationYear.HasValue)
            {
                sb.Append($"{pub}, {r.PublicationYear.Value}.");
            }
            else if (!string.IsNullOrWhiteSpace(pub))
            {
                sb.Append($"{pub}.");
            }
            else if (r.PublicationYear.HasValue)
            {
                sb.Append($"{r.PublicationYear.Value}.");
            }
        }
        if (!string.IsNullOrWhiteSpace(r.ArticleNumber) && string.IsNullOrWhiteSpace(r.JournalOrConference))
            sb.Append($" Article {r.ArticleNumber.Trim()}.");

        if (!string.IsNullOrWhiteSpace(r.Doi))
        {
            sb.Append($" {NormalizeDoiUrl(r.Doi)}.");
        }
        else if (!string.IsNullOrWhiteSpace(r.Url))
        {
            sb.Append($" {r.Url.Trim()}.");
        }
        return sb.ToString().Trim();
    }

    private static string FormatFullNameAuthors(IReadOnlyList<ReferenceAuthorDto> authors, int maxAuthorsBeforeEtAl = 2)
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

        string FormatDirectOrder(ReferenceAuthorDto a) => a.IsOrganization
            ? a.DisplayName.Trim()
            : (!string.IsNullOrWhiteSpace(a.GivenName) && !string.IsNullOrWhiteSpace(a.FamilyName)
                ? $"{a.GivenName.Trim()} {a.FamilyName.Trim()}"
                : a.DisplayName.Trim());

        if (ordered.Count == 2) return $"{firstFormatted}, and {FormatDirectOrder(ordered[1])}";
        if (ordered.Count <= maxAuthorsBeforeEtAl)
        {
            var middle = ordered.Skip(1).Take(ordered.Count - 2).Select(FormatDirectOrder);
            var last = FormatDirectOrder(ordered[^1]);
            return $"{firstFormatted}, {string.Join(", ", middle)}, and {last}";
        }
        return $"{firstFormatted}, et al.";
    }

    private static bool IsStandaloneWork(WorkspaceReferenceDto r) =>
        string.IsNullOrWhiteSpace(r.JournalOrConference)
        && r.SourceType is AcademicSourceType.Book or AcademicSourceType.Thesis or AcademicSourceType.Dissertation;

    private static string NormalizeBareDoi(string doi)
    {
        var s = doi.Trim();
        foreach (var prefix in new[] { "https://doi.org/", "http://doi.org/", "https://dx.doi.org/", "http://dx.doi.org/", "doi:", "DOI:" })
        {
            if (s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                s = s[prefix.Length..].Trim();
            }
        }
        return s.TrimEnd('.');
    }

    private static string NormalizeDoiUrl(string doi) => $"https://doi.org/{NormalizeBareDoi(doi)}";

    private static string FormatIeeeBibliography(WorkspaceReferenceDto r, int? num)
    {
        var sb = new StringBuilder();
        sb.Append($"[{(num.HasValue ? num.Value.ToString() : "?")}] ");

        var authors = FormatIeeeAuthors(r.Authors);
        if (!string.IsNullOrWhiteSpace(authors))
        {
            sb.Append(authors).Append(", ");
        }

        var descriptor = r.SourceType switch
        {
            AcademicSourceType.Dataset => " [Dataset]",
            AcademicSourceType.SoftwareDocumentation => " [Software]",
            _ => string.Empty
        };

        if (r.SourceType is AcademicSourceType.Book or AcademicSourceType.Thesis or AcademicSourceType.Dissertation or AcademicSourceType.Standard)
        {
            sb.Append(r.Title.TrimEnd('.')).Append(descriptor).Append(". ");
        }
        else
        {
            sb.Append('"').Append(r.Title.TrimEnd('.')).Append(",\"").Append(descriptor).Append(' ');
        }

        if (!string.IsNullOrWhiteSpace(r.JournalOrConference))
        {
            var container = r.JournalOrConference.Trim().TrimEnd(',');
            if (r.SourceType == AcademicSourceType.ConferencePaper
                && !container.StartsWith("in ", StringComparison.OrdinalIgnoreCase)
                && !container.StartsWith("Proc.", StringComparison.OrdinalIgnoreCase))
            {
                sb.Append("in Proc. ").Append(container);
            }
            else if (r.SourceType == AcademicSourceType.BookChapter
                     && !container.StartsWith("in ", StringComparison.OrdinalIgnoreCase))
            {
                sb.Append("in ").Append(container);
            }
            else
            {
                sb.Append(container);
            }
            if (!string.IsNullOrWhiteSpace(r.Volume)) sb.Append($", vol. {r.Volume.Trim()}");
            if (!string.IsNullOrWhiteSpace(r.Issue)) sb.Append($", no. {r.Issue.Trim()}");
            if (!string.IsNullOrWhiteSpace(r.PageRange)) sb.Append($", pp. {r.PageRange.Trim()}");
            else if (!string.IsNullOrWhiteSpace(r.ArticleNumber)) sb.Append($", Article {r.ArticleNumber.Trim()}");
            sb.Append(", ");
        }
        else if (!string.IsNullOrWhiteSpace(r.Publisher))
        {
            sb.Append(r.Publisher.Trim().TrimEnd(',')).Append(", ");
        }
        else if (!string.IsNullOrWhiteSpace(r.Institution))
        {
            sb.Append(r.Institution.Trim().TrimEnd(',')).Append(", ");
        }

        sb.Append(r.PublicationYear.HasValue ? $"{r.PublicationYear.Value}." : "n.d.");

        if (!string.IsNullOrWhiteSpace(r.ArticleNumber) && string.IsNullOrWhiteSpace(r.JournalOrConference))
            sb.Append($" Article {r.ArticleNumber.Trim()}.");

        if (!string.IsNullOrWhiteSpace(r.Doi))
        {
            sb.Append($" doi: {NormalizeBareDoi(r.Doi)}.");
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
        sb.Append(r.Title.TrimEnd('.'));

        if (!string.IsNullOrWhiteSpace(r.Edition))
        {
            sb.Append($" ({r.Edition.Trim()} ed.)");
        }

        if (r.SourceType == AcademicSourceType.Dataset)
        {
            sb.Append(" [Data set]");
        }
        else if (r.SourceType == AcademicSourceType.SoftwareDocumentation)
        {
            sb.Append(" [Computer software]");
        }
        if (r.SourceType is not (AcademicSourceType.Thesis or AcademicSourceType.Dissertation) &&
            sb[^1] is not ('.' or '?' or '!')) sb.Append('.');

        if (r.SourceType is AcademicSourceType.Thesis or AcademicSourceType.Dissertation)
        {
            var label = r.SourceType == AcademicSourceType.Dissertation ? "Doctoral dissertation" : "Master's thesis";
            var inst = !string.IsNullOrWhiteSpace(r.Institution) ? $", {r.Institution.Trim()}" : string.Empty;
            sb.Append($" [{label}{inst}].");
        }
        else if (r.SourceType == AcademicSourceType.BookChapter && !string.IsNullOrWhiteSpace(r.JournalOrConference))
        {
            sb.Append($" In {r.JournalOrConference.Trim().TrimEnd(',')}");
            if (!string.IsNullOrWhiteSpace(r.PageRange)) sb.Append($" (pp. {r.PageRange.Trim()})");
            else if (!string.IsNullOrWhiteSpace(r.ArticleNumber)) sb.Append($", Article {r.ArticleNumber.Trim()}");
            sb.Append('.');
            if (!string.IsNullOrWhiteSpace(r.Publisher)) sb.Append(' ').Append(r.Publisher.Trim().TrimEnd('.')).Append('.');
        }
        else if (!string.IsNullOrWhiteSpace(r.JournalOrConference))
        {
            sb.Append(' ').Append(r.JournalOrConference.Trim().TrimEnd(','));
            if (!string.IsNullOrWhiteSpace(r.Volume))
            {
                sb.Append($", {r.Volume.Trim()}");
                if (!string.IsNullOrWhiteSpace(r.Issue)) sb.Append($"({r.Issue.Trim()})");
            }
            if (!string.IsNullOrWhiteSpace(r.PageRange)) sb.Append($", {r.PageRange.Trim()}");
            else if (!string.IsNullOrWhiteSpace(r.ArticleNumber)) sb.Append($", Article {r.ArticleNumber.Trim()}");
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

        if (!string.IsNullOrWhiteSpace(r.ArticleNumber) && string.IsNullOrWhiteSpace(r.JournalOrConference))
            sb.Append($" Article {r.ArticleNumber.Trim()}.");

        if (!string.IsNullOrWhiteSpace(r.Doi))
        {
            sb.Append(' ').Append(NormalizeDoiUrl(r.Doi));
        }
        else if (!string.IsNullOrWhiteSpace(r.Url))
        {
            if (r.SourceType == AcademicSourceType.Website && !string.IsNullOrWhiteSpace(r.AccessDate))
            {
                sb.Append($" Retrieved {r.AccessDate.Trim()}, from {r.Url.Trim()}");
            }
            else
            {
                sb.Append(' ').Append(r.Url.Trim());
            }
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
        if (IsStandaloneWork(r))
        {
            sb.Append(r.Title.TrimEnd('.'));
        }
        else
        {
            sb.Append('\'').Append(r.Title.TrimEnd('.')).Append('\'');
        }

        if (!string.IsNullOrWhiteSpace(r.JournalOrConference))
        {
            sb.Append(", ").Append(r.JournalOrConference.Trim().TrimEnd(','));
            if (!string.IsNullOrWhiteSpace(r.Volume))
            {
                sb.Append($", {r.Volume.Trim()}");
                if (!string.IsNullOrWhiteSpace(r.Issue)) sb.Append($"({r.Issue.Trim()})");
            }
            if (!string.IsNullOrWhiteSpace(r.PageRange)) sb.Append($", pp. {r.PageRange.Trim()}");
            else if (!string.IsNullOrWhiteSpace(r.ArticleNumber)) sb.Append($", Article {r.ArticleNumber.Trim()}");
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

        if (!string.IsNullOrWhiteSpace(r.ArticleNumber) && string.IsNullOrWhiteSpace(r.JournalOrConference))
            sb.Append($" Article {r.ArticleNumber.Trim()}.");

        if (!string.IsNullOrWhiteSpace(r.Doi))
        {
            sb.Append($" Available at: {NormalizeDoiUrl(r.Doi)}.");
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
            else if (!string.IsNullOrWhiteSpace(r.ArticleNumber)) sb.Append($", Article {r.ArticleNumber.Trim()}");
            sb.Append('.');
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(r.Publisher)) sb.Append(r.Publisher.Trim().TrimEnd('.')).Append("; ");
            sb.Append(r.PublicationYear.HasValue ? $"{r.PublicationYear.Value}." : "n.d.");
        }

        if (!string.IsNullOrWhiteSpace(r.ArticleNumber) && string.IsNullOrWhiteSpace(r.JournalOrConference))
            sb.Append($" Article {r.ArticleNumber.Trim()}.");

        if (!string.IsNullOrWhiteSpace(r.Doi))
        {
            sb.Append($" doi:{NormalizeBareDoi(r.Doi)}");
        }
        else if (!string.IsNullOrWhiteSpace(r.Url))
        {
            if (!string.IsNullOrWhiteSpace(r.AccessDate))
            {
                sb.Append($" [cited {r.AccessDate.Trim()}].");
            }
            sb.Append($" Available from: {r.Url.Trim()}");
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

    private static string FormatYearWithSuffix(WorkspaceReferenceDto r, string? yearSuffix)
    {
        if (r.PublicationYear.HasValue) return $"{r.PublicationYear.Value}{yearSuffix}";
        return string.IsNullOrWhiteSpace(yearSuffix) ? "n.d." : $"n.d.-{yearSuffix}";
    }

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
        // APA 7 §9.8: list up to 20 authors; for 21+ authors, list first 19, ellipsis (...), and final author
        if (formatted.Count >= 21)
        {
            return $"{string.Join(", ", formatted.Take(19))}, ... {formatted[^1]}";
        }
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
