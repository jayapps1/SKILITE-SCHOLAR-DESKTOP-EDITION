using System.Net.Http;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Domain.Sources;

namespace SkiliteScholar.Infrastructure.Citations;

/// <summary>
/// Optional scholarly metadata enrichment provider querying public Crossref and OpenAlex APIs
/// using only the researcher's explicit DOI, ISBN, or publication title query.
/// Never transmits unrelated workspace data and never overwrites reference records automatically.
/// </summary>
public sealed class ScholarlyMetadataEnrichmentService(
    ILogger<ScholarlyMetadataEnrichmentService> logger,
    HttpClient? httpClient = null) : IScholarlyMetadataEnrichmentService
{
    private readonly HttpClient _http = httpClient ?? CreateDefaultHttpClient();

    private static HttpClient CreateDefaultHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("SkiliteScholarDesktop/1.0 (mailto:support@skilitescholar.local)");
        return client;
    }

    public async Task<IReadOnlyList<ScholarlyMetadataCandidateDto>> SearchAsync(
        string query,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        var trimmed = query.Trim();
        var results = new List<ScholarlyMetadataCandidateDto>();

        var normalizedDoi = AcademicSource.NormalizeDoi(trimmed);
        if (!string.IsNullOrWhiteSpace(normalizedDoi) && normalizedDoi.StartsWith("10.", StringComparison.Ordinal))
        {
            var crossrefByDoi = await TryQueryCrossrefDoiAsync(normalizedDoi, cancellationToken).ConfigureAwait(false);
            if (crossrefByDoi is not null) results.Add(crossrefByDoi);

            if (results.Count == 0)
            {
                var dataCiteByDoi = await TryQueryDataCiteDoiAsync(normalizedDoi, cancellationToken).ConfigureAwait(false);
                if (dataCiteByDoi is not null) results.Add(dataCiteByDoi);
            }
        }
        else
        {
            var crossrefList = await TryQueryCrossrefSearchAsync(trimmed, cancellationToken).ConfigureAwait(false);
            results.AddRange(crossrefList);
        }

        if (results.Count < 3)
        {
            var openAlexList = await TryQueryOpenAlexSearchAsync(trimmed, cancellationToken).ConfigureAwait(false);
            foreach (var item in openAlexList)
            {
                if (!results.Any(r => !string.IsNullOrWhiteSpace(r.Doi) && string.Equals(r.Doi, item.Doi, StringComparison.OrdinalIgnoreCase)))
                {
                    results.Add(item);
                }
            }
        }

        return results.Take(8).ToList();
    }

    private async Task<ScholarlyMetadataCandidateDto?> TryQueryCrossrefDoiAsync(string doi, CancellationToken ct)
    {
        try
        {
            var url = $"https://api.crossref.org/works/{Uri.EscapeDataString(doi)}";
            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            if (doc.RootElement.TryGetProperty("message", out var msg))
            {
                return ParseCrossrefItem(msg, 0.98);
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Crossref DOI lookup unavailable for {Doi}", doi);
        }
        return null;
    }

    private async Task<ScholarlyMetadataCandidateDto?> TryQueryDataCiteDoiAsync(string doi, CancellationToken ct)
    {
        try
        {
            var url = $"https://api.datacite.org/dois/{Uri.EscapeDataString(doi)}";
            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("data", out var data)
                || !data.TryGetProperty("attributes", out var attrs)
                || attrs.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string? title = null;
            if (attrs.TryGetProperty("titles", out var titles) && titles.ValueKind == JsonValueKind.Array && titles.GetArrayLength() > 0)
            {
                var first = titles[0];
                title = first.ValueKind == JsonValueKind.Object && first.TryGetProperty("title", out var tEl)
                    ? tEl.GetString()
                    : first.GetString();
            }
            if (string.IsNullOrWhiteSpace(title)) return null;

            var authors = new List<ReferenceAuthorInput>();
            if (attrs.TryGetProperty("creators", out var creators) && creators.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in creators.EnumerateArray())
                {
                    var given = c.TryGetProperty("givenName", out var g) ? g.GetString() : null;
                    var family = c.TryGetProperty("familyName", out var f) ? f.GetString() : null;
                    var name = c.TryGetProperty("name", out var n) ? n.GetString() : null;
                    var display = !string.IsNullOrWhiteSpace(given) && !string.IsNullOrWhiteSpace(family)
                        ? $"{given} {family}"
                        : name ?? family ?? given;
                    if (!string.IsNullOrWhiteSpace(display))
                    {
                        authors.Add(new ReferenceAuthorInput(display.Trim(), family, given));
                    }
                }
            }

            int? year = attrs.TryGetProperty("publicationYear", out var py) && py.ValueKind == JsonValueKind.Number
                ? py.GetInt32()
                : null;
            var publisher = attrs.TryGetProperty("publisher", out var pub) ? pub.GetString() : null;
            var urlVal = attrs.TryGetProperty("url", out var u) ? u.GetString() : null;

            var resourceType = attrs.TryGetProperty("types", out var types)
                && types.ValueKind == JsonValueKind.Object
                && types.TryGetProperty("resourceTypeGeneral", out var rtg)
                ? rtg.GetString()?.ToLowerInvariant()
                : null;

            var sourceType = resourceType switch
            {
                "dataset" => AcademicSourceType.Dataset,
                "book" => AcademicSourceType.Book,
                "bookchapter" => AcademicSourceType.BookChapter,
                "conferencepaper" => AcademicSourceType.ConferencePaper,
                "dissertation" => AcademicSourceType.Dissertation,
                "report" => AcademicSourceType.TechnicalReport,
                "journalarticle" => AcademicSourceType.JournalArticle,
                _ => AcademicSourceType.Other
            };

            return new ScholarlyMetadataCandidateDto(
                "DataCite", title.Trim(), sourceType, authors, year, null, publisher,
                null, null, null, doi, null, null, urlVal, null, 0.95);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "DataCite DOI lookup unavailable for {Doi}", doi);
        }
        return null;
    }

    private async Task<IReadOnlyList<ScholarlyMetadataCandidateDto>> TryQueryCrossrefSearchAsync(string query, CancellationToken ct)
    {
        var list = new List<ScholarlyMetadataCandidateDto>();
        try
        {
            var url = $"https://api.crossref.org/works?query.bibliographic={Uri.EscapeDataString(query)}&rows=4";
            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return list;
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            if (doc.RootElement.TryGetProperty("message", out var msg) &&
                msg.TryGetProperty("items", out var items) &&
                items.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in items.EnumerateArray())
                {
                    var parsed = ParseCrossrefItem(item, 0.85);
                    if (parsed is not null) list.Add(parsed);
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Crossref search unavailable.");
        }
        return list;
    }

    private async Task<IReadOnlyList<ScholarlyMetadataCandidateDto>> TryQueryOpenAlexSearchAsync(string query, CancellationToken ct)
    {
        var list = new List<ScholarlyMetadataCandidateDto>();
        try
        {
            var url = $"https://api.openalex.org/works?search={Uri.EscapeDataString(query)}&per-page=4";
            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return list;
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            if (doc.RootElement.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in results.EnumerateArray())
                {
                    var title = item.TryGetProperty("title", out var t) ? t.GetString() : null;
                    if (string.IsNullOrWhiteSpace(title)) continue;

                    int? year = item.TryGetProperty("publication_year", out var y) && y.ValueKind == JsonValueKind.Number ? y.GetInt32() : null;
                    var doi = item.TryGetProperty("doi", out var d) ? AcademicSource.NormalizeDoi(d.GetString()) : null;
                    var authors = new List<ReferenceAuthorInput>();
                    if (item.TryGetProperty("authorships", out var auths) && auths.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var a in auths.EnumerateArray())
                        {
                            if (a.TryGetProperty("author", out var ao) && ao.TryGetProperty("display_name", out var dn))
                            {
                                var name = dn.GetString();
                                if (!string.IsNullOrWhiteSpace(name)) authors.Add(new ReferenceAuthorInput(name));
                            }
                        }
                    }

                    string? journal = null;
                    if (item.TryGetProperty("primary_location", out var pl) && pl.ValueKind == JsonValueKind.Object &&
                        pl.TryGetProperty("source", out var src) && src.ValueKind == JsonValueKind.Object &&
                        src.TryGetProperty("display_name", out var sdn))
                    {
                        journal = sdn.GetString();
                    }

                    list.Add(new ScholarlyMetadataCandidateDto(
                        "OpenAlex", title, AcademicSourceType.JournalArticle, authors, year,
                        journal, null, null, null, null, doi, null, null,
                        item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null, null, 0.80));
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "OpenAlex search unavailable.");
        }
        return list;
    }

    private static ScholarlyMetadataCandidateDto? ParseCrossrefItem(JsonElement item, double confidence)
    {
        var title = item.TryGetProperty("title", out var tArr) && tArr.ValueKind == JsonValueKind.Array && tArr.GetArrayLength() > 0
            ? tArr[0].GetString()
            : null;
        if (string.IsNullOrWhiteSpace(title)) return null;

        var authors = new List<ReferenceAuthorInput>();
        if (item.TryGetProperty("author", out var aArr) && aArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in aArr.EnumerateArray())
            {
                var given = a.TryGetProperty("given", out var g) ? g.GetString() : null;
                var family = a.TryGetProperty("family", out var f) ? f.GetString() : null;
                var display = string.Join(" ", new[] { given, family }.Where(x => !string.IsNullOrWhiteSpace(x)));
                if (!string.IsNullOrWhiteSpace(display))
                {
                    authors.Add(new ReferenceAuthorInput(display, family, given));
                }
            }
        }

        int? year = null;
        if (item.TryGetProperty("issued", out var issued) &&
            issued.TryGetProperty("date-parts", out var dp) &&
            dp.ValueKind == JsonValueKind.Array && dp.GetArrayLength() > 0 &&
            dp[0].ValueKind == JsonValueKind.Array && dp[0].GetArrayLength() > 0 &&
            dp[0][0].ValueKind == JsonValueKind.Number)
        {
            year = dp[0][0].GetInt32();
        }

        var journal = item.TryGetProperty("container-title", out var ctArr) && ctArr.ValueKind == JsonValueKind.Array && ctArr.GetArrayLength() > 0
            ? ctArr[0].GetString()
            : null;
        var publisher = item.TryGetProperty("publisher", out var pub) ? pub.GetString() : null;
        var volume = item.TryGetProperty("volume", out var vol) ? vol.GetString() : null;
        var issue = item.TryGetProperty("issue", out var iss) ? iss.GetString() : null;
        var page = item.TryGetProperty("page", out var pg) ? pg.GetString() : null;
        var doi = item.TryGetProperty("DOI", out var d) ? AcademicSource.NormalizeDoi(d.GetString()) : null;
        var url = item.TryGetProperty("URL", out var u) ? u.GetString() : null;
        var isbn = item.TryGetProperty("ISBN", out var isbnArr) && isbnArr.ValueKind == JsonValueKind.Array && isbnArr.GetArrayLength() > 0
            ? isbnArr[0].GetString()
            : null;
        var issn = item.TryGetProperty("ISSN", out var issnArr) && issnArr.ValueKind == JsonValueKind.Array && issnArr.GetArrayLength() > 0
            ? issnArr[0].GetString()
            : null;

        var typeStr = item.TryGetProperty("type", out var tp) ? tp.GetString() : null;
        var sourceType = typeStr switch
        {
            "journal-article" => AcademicSourceType.JournalArticle,
            "book" or "monograph" => AcademicSourceType.Book,
            "book-chapter" => AcademicSourceType.BookChapter,
            "proceedings-article" => AcademicSourceType.ConferencePaper,
            "dissertation" => AcademicSourceType.Dissertation,
            "report" => AcademicSourceType.TechnicalReport,
            "dataset" => AcademicSourceType.Dataset,
            "standard" => AcademicSourceType.Standard,
            _ => AcademicSourceType.Other
        };

        return new ScholarlyMetadataCandidateDto(
            "Crossref", title, sourceType, authors, year, journal, publisher,
            volume, issue, page, doi, isbn, issn, url, null, confidence);
    }
}
