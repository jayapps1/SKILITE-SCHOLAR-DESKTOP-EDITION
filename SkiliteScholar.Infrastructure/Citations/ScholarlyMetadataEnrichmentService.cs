using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Domain.Sources;

namespace SkiliteScholar.Infrastructure.Citations;

/// <summary>
/// Optional scholarly metadata enrichment provider querying public Crossref, DataCite, and OpenAlex APIs
/// (with polite-pool mailto headers and transient retry/429 backoff), plus an SSRF-guarded HTTPS publisher
/// <c>&lt;meta name="citation_*"&gt;</c> scraper. Never transmits unrelated workspace data and never overwrites
/// reference records automatically.
/// </summary>
public sealed partial class ScholarlyMetadataEnrichmentService(
    ILogger<ScholarlyMetadataEnrichmentService> logger,
    HttpClient? httpClient = null) : IScholarlyMetadataEnrichmentService
{
    private const int MaxHtmlBytes = 1_048_576; // 1 MB cap for publisher HTML
    private static readonly string PoliteMailto =
        Environment.GetEnvironmentVariable("SKILITE_SCHOLAR_MAILTO")?.Trim() is { Length: > 3 } envMail
            ? envMail
            : "support@skilitescholar.com";

    private readonly HttpClient _http = httpClient ?? CreateDefaultHttpClient();
    private readonly bool _usesInjectedClient = httpClient is not null;

    [GeneratedRegex(@"<meta\s+[^>]*?(?:name|property)\s*=\s*[""'](?<name>[^""']+)[""'][^>]*?content\s*=\s*[""'](?<content>[^""']*)[""'][^>]*?>|<meta\s+[^>]*?content\s*=\s*[""'](?<content>[^""']*)[""'][^>]*?(?:name|property)\s*=\s*[""'](?<name>[^""']+)[""'][^>]*?>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled)]
    private static partial Regex HtmlMetaTagRegex();

    [GeneratedRegex(@"<title[^>]*>(?<title>[^<]+)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled)]
    private static partial Regex HtmlTitleRegex();

    private static HttpClient CreateDefaultHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"SkiliteScholarDesktop/1.0 (mailto:{PoliteMailto})");
        return client;
    }

    public async Task<ScholarlyMetadataCandidateDto?> LookupExactDoiAsync(
        string doi,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(doi)) return null;
        var normalizedDoi = AcademicSource.NormalizeDoi(doi.Trim());
        if (string.IsNullOrWhiteSpace(normalizedDoi) || !normalizedDoi.StartsWith("10.", StringComparison.Ordinal))
        {
            return null;
        }

        // Exact DOI lookup ONLY queries authoritative DOI endpoints and ONLY accepts an exact normalized DOI match.
        // Never silently falls back to broad thematic/title search or substitutes a different DOI.
        var crossref = await TryQueryCrossrefDoiAsync(normalizedDoi, cancellationToken).ConfigureAwait(false);
        if (IsExactDoiMatch(crossref, normalizedDoi)) return crossref;

        var dataCite = await TryQueryDataCiteDoiAsync(normalizedDoi, cancellationToken).ConfigureAwait(false);
        if (IsExactDoiMatch(dataCite, normalizedDoi)) return dataCite;

        var openAlex = await TryQueryOpenAlexDoiAsync(normalizedDoi, cancellationToken).ConfigureAwait(false);
        if (IsExactDoiMatch(openAlex, normalizedDoi)) return openAlex;

        return null;
    }

    private static bool IsExactDoiMatch(ScholarlyMetadataCandidateDto? candidate, string expectedNormalizedDoi)
    {
        if (candidate is null || string.IsNullOrWhiteSpace(candidate.Doi)) return false;
        var candDoi = AcademicSource.NormalizeDoi(candidate.Doi);
        return string.Equals(candDoi, expectedNormalizedDoi, StringComparison.OrdinalIgnoreCase);
    }

    public async Task<IReadOnlyList<ScholarlyMetadataCandidateDto>> SearchAsync(
        string query,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        var trimmed = query.Trim();

        // Phase 7B.6A.1 (UAT-REF-05): When the query is an exact DOI, strictly perform exact DOI resolution
        // and NEVER fall back to broad OpenAlex/Crossref title search (which returned unrelated papers).
        var normalizedDoi = AcademicSource.NormalizeDoi(trimmed);
        if (!string.IsNullOrWhiteSpace(normalizedDoi) && normalizedDoi.StartsWith("10.", StringComparison.Ordinal))
        {
            var exact = await LookupExactDoiAsync(normalizedDoi, cancellationToken).ConfigureAwait(false);
            return exact is not null ? [exact] : [];
        }

        var results = new List<ScholarlyMetadataCandidateDto>();
        var crossrefList = await TryQueryCrossrefSearchAsync(trimmed, cancellationToken).ConfigureAwait(false);
        results.AddRange(crossrefList);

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

    public async Task<ScholarlyMetadataCandidateDto?> FetchFromPublisherUrlAsync(
        string url,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            throw new InvalidOperationException("Enter a valid absolute HTTPS publisher or repository URL.");
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Only HTTPS publisher URLs are permitted for metadata lookup.");
        }

        await ValidateNotPrivateNetworkHostAsync(uri.Host, cancellationToken).ConfigureAwait(false);

        HttpResponseMessage resp;
        HttpClient? transientClient = null;
        try
        {
            if (_usesInjectedClient)
            {
                resp = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var handler = new HttpClientHandler { AllowAutoRedirect = false };
                transientClient = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
                transientClient.DefaultRequestHeaders.UserAgent.ParseAdd($"SkiliteScholarDesktop/1.0 (mailto:{PoliteMailto})");
                resp = await transientClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            }

            using (resp)
            {
                if ((int)resp.StatusCode is >= 300 and < 400)
                {
                    logger.LogWarning("Blocked redirect on publisher URL metadata lookup for {Host}", uri.Host);
                    return null;
                }

                if (!resp.IsSuccessStatusCode) return null;

                var mediaType = resp.Content.Headers.ContentType?.MediaType;
                if (!string.IsNullOrWhiteSpace(mediaType)
                    && !mediaType.Contains("html", StringComparison.OrdinalIgnoreCase)
                    && !mediaType.Contains("xhtml", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                if (resp.Content.Headers.ContentLength is > MaxHtmlBytes)
                {
                    logger.LogWarning("Publisher page exceeded 1 MB cap for {Host}", uri.Host);
                    return null;
                }

                await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                var buffer = new byte[MaxHtmlBytes + 1];
                var totalRead = 0;
                while (totalRead < buffer.Length)
                {
                    var read = await stream.ReadAsync(buffer.AsMemory(totalRead, buffer.Length - totalRead), cancellationToken).ConfigureAwait(false);
                    if (read == 0) break;
                    totalRead += read;
                }
                if (totalRead > MaxHtmlBytes) totalRead = MaxHtmlBytes;
                var html = Encoding.UTF8.GetString(buffer, 0, totalRead);
                return ParsePublisherHtmlMetadata(html, uri.ToString());
            }
        }
        finally
        {
            transientClient?.Dispose();
        }
    }

    internal static async Task ValidateNotPrivateNetworkHostAsync(string host, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            throw new InvalidOperationException("Publisher URL host is empty.");
        }

        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Local or private network hosts are blocked for security.");
        }

        if (IPAddress.TryParse(host, out var directIp))
        {
            if (IsPrivateOrReservedIp(directIp))
            {
                throw new InvalidOperationException("Private, loopback, or link-local IP addresses are blocked for security.");
            }
            return;
        }

        IPAddress[] addresses;
        try
        {
            addresses = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // If offline / DNS unavailable, fail cleanly without leaking
            throw new InvalidOperationException($"Could not resolve publisher host \"{host}\".", ex);
        }

        if (addresses.Length == 0 || addresses.Any(IsPrivateOrReservedIp))
        {
            throw new InvalidOperationException("Publisher host resolved to a private or reserved network address and was blocked.");
        }
    }

    internal static bool IsPrivateOrReservedIp(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)) return true;

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            if (b[0] == 10) return true;                                        // 10.0.0.0/8
            if (b[0] == 127) return true;                                       // 127.0.0.0/8
            if (b[0] == 169 && b[1] == 254) return true;                        // 169.254.0.0/16 link-local
            if (b[0] == 172 && b[1] is >= 16 and <= 31) return true;            // 172.16.0.0/12
            if (b[0] == 192 && b[1] == 168) return true;                        // 192.168.0.0/16
            if (b[0] == 100 && b[1] is >= 64 and <= 127) return true;           // 100.64.0.0/10 CGNAT
            if (b[0] == 0 || b[0] >= 224) return true;                          // 0.0.0.0/8, multicast, reserved
            return false;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast) return true;
            var b = ip.GetAddressBytes();
            if ((b[0] & 0xFE) == 0xFC) return true; // fc00::/7 unique local
            return false;
        }

        return true;
    }

    public static ScholarlyMetadataCandidateDto? ParsePublisherHtmlMetadata(string html, string pageUrl)
    {
        if (string.IsNullOrWhiteSpace(html)) return null;
        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (Match m in HtmlMetaTagRegex().Matches(html))
        {
            var name = WebUtility.HtmlDecode(m.Groups["name"].Value.Trim());
            var content = WebUtility.HtmlDecode(m.Groups["content"].Value.Trim());
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(content)) continue;
            if (!map.TryGetValue(name, out var list))
            {
                list = [];
                map[name] = list;
            }
            list.Add(content);
        }

        string? First(params string[] keys)
        {
            foreach (var k in keys)
            {
                if (map.TryGetValue(k, out var l) && l.Count > 0 && !string.IsNullOrWhiteSpace(l[0]))
                    return l[0].Trim();
            }
            return null;
        }

        var title = First("citation_title", "DC.title", "dc.title", "og:title");
        if (string.IsNullOrWhiteSpace(title))
        {
            var tm = HtmlTitleRegex().Match(html);
            if (tm.Success) title = WebUtility.HtmlDecode(tm.Groups["title"].Value.Trim());
        }
        if (string.IsNullOrWhiteSpace(title)) return null;

        var rawAuthors = new List<string>();
        if (map.TryGetValue("citation_author", out var ca)) rawAuthors.AddRange(ca);
        else if (map.TryGetValue("DC.creator", out var dc)) rawAuthors.AddRange(dc);
        else if (map.TryGetValue("dc.creator", out var dcl)) rawAuthors.AddRange(dcl);

        var authors = new List<ReferenceAuthorInput>();
        foreach (var a in rawAuthors.Where(x => !string.IsNullOrWhiteSpace(x)))
        {
            var trimmed = a.Trim();
            if (trimmed.Contains(','))
            {
                var parts = trimmed.Split(',', 2, StringSplitOptions.TrimEntries);
                authors.Add(new ReferenceAuthorInput($"{parts[1]} {parts[0]}".Trim(), parts[0], parts[1]));
            }
            else
            {
                var words = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                authors.Add(new ReferenceAuthorInput(
                    trimmed,
                    words.Length >= 2 ? words[^1] : null,
                    words.Length >= 2 ? string.Join(" ", words[..^1]) : null));
            }
        }

        var dateRaw = First("citation_publication_date", "citation_date", "citation_online_date", "DC.date", "dc.date");
        int? year = null;
        if (!string.IsNullOrWhiteSpace(dateRaw))
        {
            var ym = Regex.Match(dateRaw, @"\b((?:18|19|20)\d{2})\b");
            if (ym.Success && int.TryParse(ym.Groups[1].Value, out var y)) year = y;
        }

        var journal = First("citation_journal_title", "citation_conference_title", "citation_book_title", "DC.source");
        var publisher = First("citation_publisher", "DC.publisher", "dc.publisher");
        var volume = First("citation_volume");
        var issue = First("citation_issue");
        var firstPage = First("citation_firstpage");
        var lastPage = First("citation_lastpage");
        var pages = !string.IsNullOrWhiteSpace(firstPage) && !string.IsNullOrWhiteSpace(lastPage)
            ? $"{firstPage}-{lastPage}"
            : firstPage;
        var doi = AcademicSource.NormalizeDoi(First("citation_doi", "DC.identifier", "dc.identifier"));
        if (doi is not null && !doi.StartsWith("10.", StringComparison.Ordinal)) doi = null;
        var isbn = First("citation_isbn");
        if (!AcademicSource.IsValidIsbn(isbn)) isbn = null;
        var issn = First("citation_issn");
        var abs = First("citation_abstract", "DC.description", "description");

        var sourceType = map.ContainsKey("citation_conference_title")
            ? AcademicSourceType.ConferencePaper
            : map.ContainsKey("citation_journal_title")
                ? AcademicSourceType.JournalArticle
                : map.ContainsKey("citation_book_title")
                    ? AcademicSourceType.BookChapter
                    : !string.IsNullOrWhiteSpace(isbn)
                        ? AcademicSourceType.Book
                        : AcademicSourceType.Other;

        return new ScholarlyMetadataCandidateDto(
            "Publisher Page", title.Trim(), sourceType, authors, year, journal, publisher,
            volume, issue, pages, doi, isbn, issn, pageUrl, abs, 0.82);
    }

    private async Task<HttpResponseMessage?> SendWithRetryAsync(string url, CancellationToken ct)
    {
        const int maxAttempts = 3;
        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            HttpResponseMessage resp;
            try
            {
                resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            }
            catch (HttpRequestException) when (attempt < maxAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt * attempt), ct).ConfigureAwait(false);
                continue;
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested && attempt < maxAttempts)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt * attempt), ct).ConfigureAwait(false);
                continue;
            }

            if (resp.StatusCode == HttpStatusCode.TooManyRequests || (int)resp.StatusCode >= 500)
            {
                if (attempt < maxAttempts)
                {
                    var delay = resp.Headers.RetryAfter?.Delta is { } d && d <= TimeSpan.FromSeconds(3)
                        ? d
                        : TimeSpan.FromMilliseconds(300 * attempt * attempt);
                    resp.Dispose();
                    await Task.Delay(delay, ct).ConfigureAwait(false);
                    continue;
                }
            }

            return resp;
        }

        return null;
    }

    private async Task<ScholarlyMetadataCandidateDto?> TryQueryCrossrefDoiAsync(string doi, CancellationToken ct)
    {
        try
        {
            var url = $"https://api.crossref.org/works/{Uri.EscapeDataString(doi)}?mailto={Uri.EscapeDataString(PoliteMailto)}";
            using var resp = await SendWithRetryAsync(url, ct).ConfigureAwait(false);
            if (resp is null || !resp.IsSuccessStatusCode) return null;
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            if (doc.RootElement.TryGetProperty("message", out var msg))
            {
                return ParseCrossrefItem(msg, 0.98);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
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
            using var resp = await SendWithRetryAsync(url, ct).ConfigureAwait(false);
            if (resp is null || !resp.IsSuccessStatusCode) return null;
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

            string? venue = null, volume = null, issue = null, pages = null;
            if (attrs.TryGetProperty("container", out var cont) && cont.ValueKind == JsonValueKind.Object)
            {
                venue = cont.TryGetProperty("title", out var ctEl) ? ctEl.GetString() : null;
                volume = cont.TryGetProperty("volume", out var vEl) ? vEl.GetString() : null;
                issue = cont.TryGetProperty("issue", out var iEl) ? iEl.GetString() : null;
                var fp = cont.TryGetProperty("firstPage", out var fpEl) ? fpEl.GetString() : null;
                var lp = cont.TryGetProperty("lastPage", out var lpEl) ? lpEl.GetString() : null;
                pages = !string.IsNullOrWhiteSpace(fp) && !string.IsNullOrWhiteSpace(lp) ? $"{fp}-{lp}" : fp;
            }

            string? abstractText = null;
            if (attrs.TryGetProperty("descriptions", out var descs) && descs.ValueKind == JsonValueKind.Array)
            {
                foreach (var d in descs.EnumerateArray())
                {
                    if (d.ValueKind == JsonValueKind.Object && d.TryGetProperty("description", out var descEl))
                    {
                        var val = descEl.GetString();
                        if (!string.IsNullOrWhiteSpace(val))
                        {
                            abstractText = val.Trim();
                            break;
                        }
                    }
                }
            }

            string? isbn = null, issn = null;
            if (attrs.TryGetProperty("identifiers", out var idents) && idents.ValueKind == JsonValueKind.Array)
            {
                foreach (var id in idents.EnumerateArray())
                {
                    if (id.ValueKind != JsonValueKind.Object) continue;
                    var idType = id.TryGetProperty("identifierType", out var itEl) ? itEl.GetString() : null;
                    var idVal = id.TryGetProperty("identifier", out var ivEl) ? ivEl.GetString() : null;
                    if (string.Equals(idType, "ISBN", StringComparison.OrdinalIgnoreCase) && AcademicSource.IsValidIsbn(idVal))
                        isbn ??= idVal;
                    else if (string.Equals(idType, "ISSN", StringComparison.OrdinalIgnoreCase))
                        issn ??= idVal;
                }
            }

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
                "DataCite", title.Trim(), sourceType, authors, year, venue, publisher,
                volume, issue, pages, doi, isbn, issn, urlVal, abstractText, 0.95);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "DataCite DOI lookup unavailable for {Doi}", doi);
        }
        return null;
    }

    private async Task<ScholarlyMetadataCandidateDto?> TryQueryOpenAlexDoiAsync(string doi, CancellationToken ct)
    {
        try
        {
            var url = $"https://api.openalex.org/works/https://doi.org/{Uri.EscapeDataString(doi)}?mailto={Uri.EscapeDataString(PoliteMailto)}";
            using var resp = await SendWithRetryAsync(url, ct).ConfigureAwait(false);
            if (resp is null || !resp.IsSuccessStatusCode) return null;
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            return ParseOpenAlexItem(doc.RootElement, 0.92);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "OpenAlex DOI lookup unavailable for {Doi}", doi);
        }
        return null;
    }

    private async Task<IReadOnlyList<ScholarlyMetadataCandidateDto>> TryQueryCrossrefSearchAsync(string query, CancellationToken ct)
    {
        var list = new List<ScholarlyMetadataCandidateDto>();
        try
        {
            var url = $"https://api.crossref.org/works?query.bibliographic={Uri.EscapeDataString(query)}&rows=4&mailto={Uri.EscapeDataString(PoliteMailto)}";
            using var resp = await SendWithRetryAsync(url, ct).ConfigureAwait(false);
            if (resp is null || !resp.IsSuccessStatusCode) return list;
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
        catch (Exception ex) when (ex is not OperationCanceledException)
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
            var url = $"https://api.openalex.org/works?search={Uri.EscapeDataString(query)}&per-page=4&mailto={Uri.EscapeDataString(PoliteMailto)}";
            using var resp = await SendWithRetryAsync(url, ct).ConfigureAwait(false);
            if (resp is null || !resp.IsSuccessStatusCode) return list;
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            if (doc.RootElement.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in results.EnumerateArray())
                {
                    var parsed = ParseOpenAlexItem(item, 0.80);
                    if (parsed is not null) list.Add(parsed);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "OpenAlex search unavailable.");
        }
        return list;
    }

    private static ScholarlyMetadataCandidateDto? ParseOpenAlexItem(JsonElement item, double confidence)
    {
        var title = item.TryGetProperty("title", out var t) ? t.GetString() : null;
        if (string.IsNullOrWhiteSpace(title)) return null;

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
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        var words = name.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        authors.Add(new ReferenceAuthorInput(
                            name.Trim(),
                            words.Length >= 2 ? words[^1] : null,
                            words.Length >= 2 ? string.Join(" ", words[..^1]) : null));
                    }
                }
            }
        }

        string? journal = null, publisher = null, issn = null;
        if (item.TryGetProperty("primary_location", out var pl) && pl.ValueKind == JsonValueKind.Object &&
            pl.TryGetProperty("source", out var src) && src.ValueKind == JsonValueKind.Object)
        {
            journal = src.TryGetProperty("display_name", out var sdn) ? sdn.GetString() : null;
            publisher = src.TryGetProperty("host_organization_name", out var hon) ? hon.GetString() : null;
            issn = src.TryGetProperty("issn_l", out var il) ? il.GetString() : null;
        }

        string? volume = null, issue = null, pages = null;
        if (item.TryGetProperty("biblio", out var bib) && bib.ValueKind == JsonValueKind.Object)
        {
            volume = bib.TryGetProperty("volume", out var vEl) ? vEl.GetString() : null;
            issue = bib.TryGetProperty("issue", out var iEl) ? iEl.GetString() : null;
            var fp = bib.TryGetProperty("first_page", out var fpEl) ? fpEl.GetString() : null;
            var lp = bib.TryGetProperty("last_page", out var lpEl) ? lpEl.GetString() : null;
            pages = !string.IsNullOrWhiteSpace(fp) && !string.IsNullOrWhiteSpace(lp) ? $"{fp}-{lp}" : fp;
        }

        string? abstractText = ReconstructOpenAlexAbstract(item);

        var oaType = item.TryGetProperty("type", out var tpEl) ? tpEl.GetString()?.ToLowerInvariant() : null;
        var sourceType = oaType switch
        {
            "article" or "review" => AcademicSourceType.JournalArticle,
            "book" => AcademicSourceType.Book,
            "book-chapter" => AcademicSourceType.BookChapter,
            "proceedings-article" => AcademicSourceType.ConferencePaper,
            "dissertation" => AcademicSourceType.Dissertation,
            "report" => AcademicSourceType.TechnicalReport,
            "dataset" => AcademicSourceType.Dataset,
            "standard" => AcademicSourceType.Standard,
            _ => AcademicSourceType.Other
        };

        var url = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
        return new ScholarlyMetadataCandidateDto(
            "OpenAlex", title.Trim(), sourceType, authors, year, journal, publisher,
            volume, issue, pages, doi, null, issn, url, abstractText, confidence);
    }

    private static string? ReconstructOpenAlexAbstract(JsonElement item)
    {
        if (!item.TryGetProperty("abstract_inverted_index", out var inv) || inv.ValueKind != JsonValueKind.Object)
            return null;

        var positioned = new SortedDictionary<int, string>();
        foreach (var prop in inv.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.Array) continue;
            foreach (var posEl in prop.Value.EnumerateArray())
            {
                if (posEl.ValueKind == JsonValueKind.Number && posEl.TryGetInt32(out var idx) && idx >= 0 && idx < 4000)
                {
                    positioned[idx] = prop.Name;
                }
            }
        }

        if (positioned.Count == 0) return null;
        var text = string.Join(" ", positioned.Values).Trim();
        return text.Length > 0 ? text : null;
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
        // E-location/article identifiers are not printed pages and must remain separate.
        var articleNumber = item.TryGetProperty("article-number", out var artNum) ? artNum.GetString() : null;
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
            volume, issue, page, doi, isbn, issn, url, null, confidence, articleNumber);
    }
}
