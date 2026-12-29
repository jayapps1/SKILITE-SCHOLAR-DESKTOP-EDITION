using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Domain.Sources;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace SkiliteScholar.Infrastructure.Sources;

/// <summary>
/// Intelligent academic bibliographic extractor that inspects PDF/DOCX embedded metadata,
/// multi-line titles, ordered international author blocks, venue/publisher/volume/issue/pages,
/// ISBN/ISSN, evidence-based publication type, and classified DOI candidates while rejecting
/// OS/application author contamination, internal storage filenames, and reference-list DOIs.
/// </summary>
public sealed partial class BibliographicMetadataExtractor : IBibliographicMetadataExtractor
{
    private static readonly HashSet<string> ContaminatedAuthorNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "windows", "windows user", "microsoft", "microsoft word", "microsoft office",
        "administrator", "admin", "user", "owner", "pc", "desktop", "laptop", "hp", "dell", "lenovo", "asus",
        "pdf creator", "pdfcreator", "microsoft print to pdf", "adobe", "adobe acrobat", "acrobat",
        "libreoffice", "openoffice", "wps", "wps office", "latex", "pdftex", "xelatex", "lualatex",
        "google docs", "pages", "preview", "scanner", "camscanner", "unknown", "unknown author", "anonymous",
        "elsevier", "springer", "springer nature", "ieee", "acm", "wiley", "taylor & francis", "sage", "mdpi",
        "iop publishing", "scitepress", "hindawi", "frontiers", "nature", "oxford university press",
        "cambridge university press", "emerald", "igi global", "world scientific", "plos", "bmc",
        "de gruyter", "acs", "aip", "rsc", "iaes", "institute of advanced engineering and science"
    };

    private static readonly HashSet<string> NameParticles = new(StringComparer.OrdinalIgnoreCase)
    {
        "de", "del", "della", "der", "den", "di", "da", "dos", "das", "du", "la", "le", "van", "von",
        "bin", "binti", "ibn", "al", "el", "ter", "ten", "st.", "mac", "mc"
    };

    private static readonly HashSet<string> GeographicLocationTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "united states", "united kingdom", "new york", "los angeles", "san francisco", "kuala lumpur",
        "hong kong", "south africa", "south korea", "saudi arabia", "new zealand", "costa rica",
        "sri lanka", "czech republic", "dominican republic", "el salvador", "puerto rico", "abu dhabi",
        "addis ababa", "buenos aires", "cape town", "dar es salaam", "mexico city", "rio de janeiro",
        "sao paulo", "tel aviv", "washington dc", "london", "paris", "berlin", "tokyo", "beijing",
        "shanghai", "singapore", "sydney", "melbourne", "toronto", "vancouver", "chicago", "boston",
        "seattle", "accra", "lagos", "nairobi", "cairo", "johannesburg", "kumasi", "kampala",
        "usa", "uk", "canada", "australia", "germany", "france", "italy", "spain", "china", "japan",
        "india", "brazil", "nigeria", "ghana", "kenya", "malaysia", "indonesia", "pakistan", "turkey",
        "netherlands", "switzerland", "sweden", "norway", "denmark", "finland", "poland", "ireland"
    };

    [GeneratedRegex(@"\b(10\.\d{4,9}/[^\s""'<>]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex DoiRegex();

    [GeneratedRegex(@"\b(?:doi\s*[:=]\s*|https?://(?:dx\.)?doi\.org/)(10\.\d{4,9}/[^\s""'<>]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex LabelledDoiRegex();

    [GeneratedRegex(@"\bISBN(?:-1[03])?\s*[:#]?\s*((?:97[89][-\s]?)?\d[-\d\s]{8,14}[\dXx])\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex IsbnRegex();

    [GeneratedRegex(@"\bISSN\s*[:#]?\s*(\d{4}-\d{3}[\dXx])\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex IssnRegex();

    [GeneratedRegex(@"(?:©|copyright|published(?:\s+online|\s+in\s+print\s+edition)?|accepted|available\s+online|vol(?:ume)?\.?\s*\d+|issue\s*\d+|issn|isbn|procedia|journal|proceedings|conference|ieee|acm|springer|elsevier|january|february|march|april|may|june|july|august|september|october|november|december)[^\r\n]{0,70}\b((?:18|19|20)\d{2})\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex PublicationYearContextRegex();

    [GeneratedRegex(@"(?:^|\n)\s*Published\s+(?:online|in\s+print\s+edition)[^\r\n]{0,80}\b((?:18|19|20)\d{2})\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex PublisherImprintYearRegex();

    [GeneratedRegex(@"\(\s*((?:18|19|20)\d{2})\s*\)", RegexOptions.Compiled)]
    private static partial Regex ParenthesizedYearRegex();

    [GeneratedRegex(@"\bvol(?:ume)?\.?\s*[:=]?\s*(\d+)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex VolumeRegex();

    [GeneratedRegex(@"\b(?:no\.|issue|iss\.?)\s*[:=]?\s*(\d+)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex IssueRegex();

    [GeneratedRegex(@"\bpp?\.?\s*(\d+\s*[-–]\s*\d+)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex PageRangeRegex();

    [GeneratedRegex(@"^\s*(?:\d+\.?\s+)?(?:references|bibliography|works\s+cited|literature\s+cited)\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled)]
    private static partial Regex ReferencesHeadingRegex();

    [GeneratedRegex(@"\b(?:university|college|department|faculty|school\s+of|institute|laboratory|campus|street|road|@|http|www\.|abstract|keywords|index\s+terms|introduction|received|accepted|revised|correspondence|corresponding\s+author|email|e-mail|tel\.|fax|orcid|copyright|©|license|creative\s+commons|open\s+access)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex AffiliationOrHeadingRegex();

    [GeneratedRegex(@"^(?:ev|rev-\d+|tmp|doc|src|file)[-_]?[0-9a-f]{16,32}$|^[0-9a-f]{32}$|^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex InternalStorageIdRegex();

    /// <summary>
    /// Detects internal storage identifiers (e.g. <c>ev-7a2da3bbb3214316863f18c02dd0529e</c>, <c>rev-1-...</c>, bare GUIDs)
    /// so they are never exposed as academic titles or author names.
    /// </summary>
    public static bool IsInternalStorageIdentifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var stem = Path.GetFileNameWithoutExtension(value.Trim());
        return InternalStorageIdRegex().IsMatch(stem);
    }

    public bool IsSuspiciousAuthorValue(string? authorName)
    {
        if (string.IsNullOrWhiteSpace(authorName)) return true;
        var clean = Regex.Replace(authorName.Trim(), @"\s+", " ");
        if (ContaminatedAuthorNames.Contains(clean)) return true;
        if (IsInternalStorageIdentifier(clean)) return true;
        if (clean.Contains('@') || clean.Contains("http", StringComparison.OrdinalIgnoreCase)
            || clean.Contains(".pdf", StringComparison.OrdinalIgnoreCase)
            || clean.Contains(".docx", StringComparison.OrdinalIgnoreCase))
            return true;
        if (clean.StartsWith("Windows", StringComparison.OrdinalIgnoreCase) && clean.Length <= 20) return true;
        if (clean.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) &&
            (clean.Contains("Word", StringComparison.OrdinalIgnoreCase) || clean.Contains("Print", StringComparison.OrdinalIgnoreCase)))
            return true;
        // Reject single-token alphanumeric handles / device / course usernames like "Lec2021", "user123", "pc-04".
        if (!clean.Contains(' ') && Regex.IsMatch(clean, @"^[A-Za-z]{1,12}[-_]?\d{2,6}$"))
            return true;
        if (Regex.IsMatch(clean, @"^(?:user|admin|pc|desktop|laptop|student|lecturer|lec|staff)[-_]?\d*$", RegexOptions.IgnoreCase))
            return true;
        return false;
    }

    public Task<ExtractedBibliographicMetadataDto> ExtractFromFileAsync(
        string filePath,
        IReadOnlyCollection<string>? rejectedNormalizedDois = null,
        CancellationToken ct = default)
    {
        return Task.Run(() => ExtractCore(filePath, rejectedNormalizedDois, ct), ct);
    }

    public Task<string> ExtractFrontMatterExcerptAsync(
        string filePath,
        int maxChars = 2500,
        CancellationToken ct = default)
    {
        return Task.Run(() => ExtractFrontMatterExcerptCore(filePath, maxChars, ct), ct);
    }

    private static string ExtractFrontMatterExcerptCore(string filePath, int maxChars, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return string.Empty;
        var limit = Math.Clamp(maxChars, 250, 6000);
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        string raw = string.Empty;

        try
        {
            if (ext == ".pdf")
            {
                using var doc = PdfDocument.Open(filePath);
                var sb = new System.Text.StringBuilder();
                var maxPages = Math.Min(doc.NumberOfPages, 2);
                for (var i = 1; i <= maxPages; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var page = doc.GetPage(i);
                    string txt;
                    try { txt = ContentOrderTextExtractor.GetText(page) ?? string.Empty; }
                    catch { txt = page.Text ?? string.Empty; }
                    sb.AppendLine(txt);
                    if (sb.Length >= limit) break;
                }
                raw = sb.ToString();
            }
            else if (ext == ".docx")
            {
                using var wdoc = WordprocessingDocument.Open(filePath, false);
                var body = wdoc.MainDocumentPart?.Document?.Body;
                if (body is not null)
                {
                    var paragraphs = body.Elements<DocumentFormat.OpenXml.Wordprocessing.Paragraph>()
                        .Select(p => CleanSingleLine(p.InnerText))
                        .Where(p => !string.IsNullOrWhiteSpace(p))
                        .Take(40);
                    raw = string.Join("\n", paragraphs);
                }
            }
            else
            {
                raw = File.ReadAllText(filePath);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return string.Empty;
        }

        // Stop before References / Bibliography so internal cited paper metadata is excluded from front-matter analysis.
        var refMatch = ReferencesHeadingRegex().Match(raw);
        if (refMatch.Success && refMatch.Index > 120)
        {
            raw = raw[..refMatch.Index];
        }

        raw = Regex.Replace(raw.Replace("\r\n", "\n"), @"\n{3,}", "\n\n").Trim();
        return raw.Length > limit ? raw[..limit] : raw;
    }

    private ExtractedBibliographicMetadataDto ExtractCore(
        string filePath,
        IReadOnlyCollection<string>? rejectedNormalizedDois,
        CancellationToken ct)
    {
        var rejectedSet = new HashSet<string>(rejectedNormalizedDois ?? [], StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        var rejectedAuthors = new List<string>();
        var doiCandidates = new List<DoiCandidateDto>();

        string? embeddedTitle = null;
        string? embeddedAuthor = null;
        string? embeddedSubject = null;
        string? page1LargestFontTitle = null;
        string page1Text = string.Empty;
        string lastPagesText = string.Empty;
        string fullText = string.Empty;

        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext == ".pdf" && File.Exists(filePath))
        {
            using var doc = PdfDocument.Open(filePath);
            embeddedTitle = CleanSingleLine(doc.Information?.Title);
            embeddedAuthor = CleanSingleLine(doc.Information?.Author);
            embeddedSubject = CleanSingleLine(doc.Information?.Subject);

            // Check embedded metadata for DOIs (never creation date as publication year!)
            CollectDoisFromText(embeddedSubject, DoiCandidateLocation.EmbeddedMetadata, rejectedSet, doiCandidates);
            CollectDoisFromText(doc.Information?.Keywords, DoiCandidateLocation.EmbeddedMetadata, rejectedSet, doiCandidates);

            var sb = new System.Text.StringBuilder();
            var lastSb = new System.Text.StringBuilder();
            var totalPages = doc.NumberOfPages;
            var lastPagesStart = Math.Max(1, totalPages - 2);
            for (var i = 1; i <= Math.Min(totalPages, 25); i++)
            {
                ct.ThrowIfCancellationRequested();
                var page = doc.GetPage(i);
                string txt;
                try { txt = ContentOrderTextExtractor.GetText(page) ?? string.Empty; }
                catch { txt = page.Text ?? string.Empty; }
                if (i == 1)
                {
                    page1Text = txt;
                    page1LargestFontTitle = TryExtractLargestFontPage1Title(page);
                }
                if (i >= lastPagesStart) lastSb.AppendLine(txt);
                sb.AppendLine(txt);
            }
            if (totalPages > 25)
            {
                for (var i = Math.Max(26, lastPagesStart); i <= totalPages; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    try { lastSb.AppendLine(ContentOrderTextExtractor.GetText(doc.GetPage(i)) ?? string.Empty); }
                    catch { lastSb.AppendLine(doc.GetPage(i).Text ?? string.Empty); }
                }
            }
            fullText = sb.ToString();
            lastPagesText = lastSb.ToString();
        }
        else if (ext == ".docx" && File.Exists(filePath))
        {
            using var wdoc = WordprocessingDocument.Open(filePath, false);
            embeddedTitle = CleanSingleLine(wdoc.PackageProperties.Title);
            embeddedAuthor = CleanSingleLine(wdoc.PackageProperties.Creator);
            embeddedSubject = CleanSingleLine(wdoc.PackageProperties.Subject);
            var body = wdoc.MainDocumentPart?.Document?.Body;
            if (body is not null)
            {
                var paragraphs = body.Elements<DocumentFormat.OpenXml.Wordprocessing.Paragraph>()
                    .Select(p => CleanSingleLine(p.InnerText))
                    .Where(p => !string.IsNullOrWhiteSpace(p));
                fullText = string.Join("\n", paragraphs);
            }
            page1Text = fullText.Length > 3000 ? fullText[..3000] : fullText;
        }
        else if (File.Exists(filePath))
        {
            fullText = File.ReadAllText(filePath);
            page1Text = fullText.Length > 3000 ? fullText[..3000] : fullText;
        }

        // Partition full text into front matter, main body, and references/bibliography so reference DOIs are NEVER auto-applied.
        var refMatch = ReferencesHeadingRegex().Match(fullText);
        var refsText = refMatch.Success ? fullText[refMatch.Index..] : string.Empty;
        var preRefsText = refMatch.Success ? fullText[..refMatch.Index] : fullText;
        var clampedPage1 = page1Text.Length > preRefsText.Length ? preRefsText : page1Text;
        var frontMatter = clampedPage1.Length > 0 ? clampedPage1 : (preRefsText.Length > 2500 ? preRefsText[..2500] : preRefsText);
        var bodyWithoutFront = preRefsText.Length > frontMatter.Length ? preRefsText[frontMatter.Length..] : string.Empty;

        CollectLabelledDois(frontMatter, DoiCandidateLocation.LabelledFrontMatter, rejectedSet, doiCandidates);
        // Also inspect unlabelled front-matter DOIs (e.g. Elsevier/Procedia/IEEE header lines) as front-matter candidates.
        CollectDoisFromText(frontMatter, DoiCandidateLocation.LabelledFrontMatter, rejectedSet, doiCandidates);
        CollectDoisFromText(bodyWithoutFront, DoiCandidateLocation.MainBodyText, rejectedSet, doiCandidates);
        CollectDoisFromText(refsText, DoiCandidateLocation.ReferencesOrBibliography, rejectedSet, doiCandidates);

        if (doiCandidates.Count(d => d.IsEligibleForAutoProposal) > 1)
        {
            for (var index = 0; index < doiCandidates.Count; index++)
                doiCandidates[index] = doiCandidates[index] with { IsEligibleForAutoProposal = false };
            warnings.Add("Multiple front-matter identifiers were found. Compare publication evidence before selecting a DOI.");
        }

        // Extract Title (prefer clean multi-line academic front-matter title over filename/app embedded title)
        var frontLines = frontMatter
            .Replace("\r\n", "\n")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => Regex.Replace(l.Trim(), @"\s+", " "))
            .Where(l => l.Length >= 3)
            .ToList();

        var (frontTitle, titleEndIdx) = ExtractMultiLineFrontMatterTitle(frontLines);
        if (!string.IsNullOrWhiteSpace(page1LargestFontTitle)
            && !IsHeaderBannerLine(page1LargestFontTitle)
            && !IsContaminatedTitle(page1LargestFontTitle)
            && !IsInternalStorageIdentifier(page1LargestFontTitle))
        {
            // Prefer Page-1 prominent font-size title when front-matter line heuristic is missing, shorter, or looks like prose/banner
            if (string.IsNullOrWhiteSpace(frontTitle)
                || frontTitle.EndsWith('.')
                || IsHeaderBannerLine(frontTitle))
            {
                frontTitle = page1LargestFontTitle;
            }
        }
        var hasCleanEmbeddedTitle = !string.IsNullOrWhiteSpace(embeddedTitle)
            && embeddedTitle.Length is >= 6 and <= 180
            && !IsContaminatedTitle(embeddedTitle)
            && !IsInternalStorageIdentifier(embeddedTitle);

        var frontTitleLooksLikeProseOrSection = !string.IsNullOrWhiteSpace(frontTitle)
            && (frontTitle.EndsWith('.')
                || Regex.IsMatch(frontTitle, @"^(?:\d+\.?\s+|page\s+(?:one|two|\d+)\b|chapter\s+\d+|section\s+\d+)", RegexOptions.IgnoreCase));

        string? chosenTitle;
        MetadataFieldOrigin titleOrigin;
        if (!string.IsNullOrWhiteSpace(frontTitle) && !IsInternalStorageIdentifier(frontTitle) && !(hasCleanEmbeddedTitle && frontTitleLooksLikeProseOrSection))
        {
            chosenTitle = frontTitle;
            titleOrigin = MetadataFieldOrigin.ExtractedFrontMatter;
        }
        else if (hasCleanEmbeddedTitle)
        {
            chosenTitle = embeddedTitle;
            titleOrigin = MetadataFieldOrigin.EmbeddedDocumentMetadata;
        }
        else if (!string.IsNullOrWhiteSpace(frontTitle) && !IsInternalStorageIdentifier(frontTitle))
        {
            chosenTitle = frontTitle;
            titleOrigin = MetadataFieldOrigin.ExtractedFrontMatter;
        }
        else
        {
            chosenTitle = null;
            titleOrigin = MetadataFieldOrigin.UnverifiedInference;
            warnings.Add("Could not reliably determine the publication title from the document front matter.");
        }

        // Extract Authors (prefer multi-line front-matter authors; reject contaminated embedded authors like "Windows" or "Lec2021")
        var frontAuthors = ExtractFrontMatterAuthors(frontLines, titleEndIdx);
        var authors = new List<ReferenceAuthorInput>();
        MetadataFieldOrigin authorsOrigin;

        if (frontAuthors.Count > 0)
        {
            authors.AddRange(frontAuthors);
            authorsOrigin = MetadataFieldOrigin.ExtractedFrontMatter;
        }
        else if (!string.IsNullOrWhiteSpace(embeddedAuthor))
        {
            if (IsSuspiciousAuthorValue(embeddedAuthor))
            {
                rejectedAuthors.Add(embeddedAuthor);
                warnings.Add($"Rejected suspicious embedded document author \"{embeddedAuthor}\" (looks like an OS, application, or system username).");
                authorsOrigin = MetadataFieldOrigin.UnverifiedInference;
            }
            else
            {
                foreach (var a in ParseAuthorList(embeddedAuthor))
                {
                    if (IsSuspiciousAuthorValue(a.DisplayName)) rejectedAuthors.Add(a.DisplayName);
                    else authors.Add(a);
                }
                authorsOrigin = authors.Count > 0 ? MetadataFieldOrigin.EmbeddedDocumentMetadata : MetadataFieldOrigin.UnverifiedInference;
            }
        }
        else
        {
            authorsOrigin = MetadataFieldOrigin.UnverifiedInference;
        }

        if (!string.IsNullOrWhiteSpace(embeddedAuthor) && IsSuspiciousAuthorValue(embeddedAuthor) && !rejectedAuthors.Contains(embeddedAuthor))
        {
            rejectedAuthors.Add(embeddedAuthor);
        }

        // Extract Publication Year ONLY from publication context in front matter or publisher imprint (NEVER from PDF/DOCX CreationDate!)
        var (pubYear, yearOrigin) = ExtractPublicationYear(frontMatter, frontLines, lastPagesText);

        var volume = VolumeRegex().Match(frontMatter) is { Success: true } vm ? vm.Groups[1].Value : null;
        var issue = IssueRegex().Match(frontMatter) is { Success: true } im ? im.Groups[1].Value : null;
        var pageRange = PageRangeRegex().Match(frontMatter) is { Success: true } pm ? pm.Groups[1].Value.Replace(" ", string.Empty) : null;
        var rawIsbn = IsbnRegex().Match(frontMatter) is { Success: true } isbnM ? isbnM.Groups[1].Value.Trim() : null;
        var isbn = AcademicSource.IsValidIsbn(rawIsbn) ? rawIsbn : null;
        var issn = IssnRegex().Match(frontMatter) is { Success: true } issnM ? issnM.Groups[1].Value.Trim() : null;
        var abstractText = ExtractAbstract(frontMatter);
        var venue = ExtractVenue(frontLines);
        var publisher = ExtractPublisher(frontMatter);
        var inferredType = ClassifySourceType(frontMatter, venue, isbn, issn, volume, issue);

        return new ExtractedBibliographicMetadataDto(
            chosenTitle, titleOrigin, authors, authorsOrigin, rejectedAuthors,
            pubYear, yearOrigin, venue, publisher, volume, issue, pageRange, abstractText,
            doiCandidates, warnings, inferredType, isbn, issn);
    }

    private static (int? Year, MetadataFieldOrigin Origin) ExtractPublicationYear(string frontMatter, List<string> frontLines, string lastPagesText = "")
    {
        var maxYear = DateTime.UtcNow.Year + 1;

        // 1. Publisher imprint year override on last pages (e.g., "Published online: 14 March 2023")
        if (!string.IsNullOrWhiteSpace(lastPagesText))
        {
            var imprintMatch = PublisherImprintYearRegex().Match(lastPagesText);
            if (imprintMatch.Success && int.TryParse(imprintMatch.Groups[1].Value, out var iy) && iy >= 1800 && iy <= maxYear)
            {
                return (iy, MetadataFieldOrigin.ExtractedFrontMatter);
            }
        }

        // 2. Front-matter publication context (iterate all matches so an ISSN like "2049-3630" doesn't shadow the real year)
        foreach (Match yearMatch in PublicationYearContextRegex().Matches(frontMatter))
        {
            var g = yearMatch.Groups[1];
            // Skip digits immediately followed by "-NNN" (ISSN pattern like 2049-3630)
            var afterIdx = g.Index + g.Length;
            if (afterIdx + 3 < frontMatter.Length && frontMatter[afterIdx] == '-' && char.IsDigit(frontMatter[afterIdx + 1]) && char.IsDigit(frontMatter[afterIdx + 2]) && char.IsDigit(frontMatter[afterIdx + 3]))
            {
                continue;
            }
            if (int.TryParse(g.Value, out var y) && y >= 1800 && y <= maxYear)
            {
                return (y, MetadataFieldOrigin.ExtractedFrontMatter);
            }
        }

        // 3. Fallback: check header/venue lines (first 12 lines) for a parenthesized publication year like "Procedia Computer Science 161 (2019)".
        foreach (var line in frontLines.Take(12))
        {
            if (Regex.IsMatch(line, @"\b(?:abstract|introduction)\b", RegexOptions.IgnoreCase)) break;
            var pm = ParenthesizedYearRegex().Match(line);
            if (pm.Success && int.TryParse(pm.Groups[1].Value, out var py) && py >= 1800 && py <= maxYear)
            {
                return (py, MetadataFieldOrigin.ExtractedFrontMatter);
            }
        }

        return (null, MetadataFieldOrigin.UnverifiedInference);
    }

    /// <summary>
    /// PdfPig Page-1 font-size heuristic: identifies prominent title text rendered significantly
    /// larger than the page's median body font size while rejecting publisher banners.
    /// </summary>
    private static string? TryExtractLargestFontPage1Title(UglyToad.PdfPig.Content.Page page)
    {
        try
        {
            var letters = page.Letters;
            if (letters is null || letters.Count < 15) return null;

            var sizes = letters
                .Where(l => !string.IsNullOrWhiteSpace(l.Value) && l.PointSize > 3)
                .Select(l => Math.Round(l.PointSize, 1))
                .OrderBy(s => s)
                .ToList();
            if (sizes.Count < 15) return null;

            var medianSize = sizes[sizes.Count / 2];
            var maxSize = sizes[^1];
            // Only trust font-size heuristic when there is a distinct title font (>= 1.2x median and >= 12pt)
            if (maxSize < Math.Max(12.0, medianSize * 1.2)) return null;

            var titleThreshold = maxSize - 0.8;
            // Group prominent letters into horizontal lines by Y coordinate (top-down)
            var prominent = letters
                .Where(l => l.PointSize >= titleThreshold && !char.IsControl(l.Value[0]))
                .OrderByDescending(l => Math.Round(l.BoundingBox.Bottom / 3.0))
                .ThenBy(l => l.BoundingBox.Left)
                .ToList();
            if (prominent.Count < 8) return null;

            var sb = new System.Text.StringBuilder();
            double? prevY = null;
            double? prevRight = null;
            foreach (var l in prominent)
            {
                var y = l.BoundingBox.Bottom;
                if (prevY.HasValue && Math.Abs(y - prevY.Value) > maxSize * 0.6)
                {
                    sb.Append(' ');
                }
                else if (prevRight.HasValue && l.BoundingBox.Left - prevRight.Value > maxSize * 0.22)
                {
                    sb.Append(' ');
                }
                sb.Append(l.Value);
                prevY = y;
                prevRight = l.BoundingBox.Right;
            }

            var candidate = CleanExtractedTitle(sb.ToString());
            return candidate.Length is >= 10 and <= 240 ? candidate : null;
        }
        catch
        {
            return null;
        }
    }

    private static (string? Title, int EndLineIndex) ExtractMultiLineFrontMatterTitle(List<string> lines)
    {
        var titleParts = new List<string>();
        var endIdx = -1;

        for (var i = 0; i < Math.Min(lines.Count, 16); i++)
        {
            var line = lines[i];
            if (IsHeaderBannerLine(line)) continue;
            if (Regex.IsMatch(line, @"^(?:abstract|introduction|keywords|index\s+terms)\b", RegexOptions.IgnoreCase)) break;
            if (AffiliationOrHeadingRegex().IsMatch(line) && titleParts.Count > 0) break;

            // Stop when we hit an author-like line after collecting at least one title line
            if (titleParts.Count > 0 && LooksLikeAuthorLine(line)) break;

            if (line.Length >= 10 && !IsContaminatedTitle(line) && !IsInternalStorageIdentifier(line))
            {
                if (titleParts.Count == 0 && line.StartsWith('#'))
                {
                    var heading = line.TrimStart('#').Trim();
                    if (heading.Length >= 3) return (heading, i);
                }

                // Do not append body prose sentences onto an already captured title line.
                if (titleParts.Count > 0 && line.EndsWith('.')) break;

                titleParts.Add(line);
                endIdx = i;
                if (titleParts.Count >= 3 || string.Join(" ", titleParts).Length > 190) break;
            }
        }

        if (titleParts.Count == 0) return (null, -1);
        var joined = CleanExtractedTitle(string.Join(" ", titleParts));
        return (string.IsNullOrWhiteSpace(joined) ? null : joined, endIdx);
    }

    public static string CleanExtractedTitle(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var s = Regex.Replace(raw.Trim(), @"\s+", " ");
        // Strip leading publisher / open-access badges ("PAPER • OPEN ACCESS ", "OPEN ACCESS ")
        s = Regex.Replace(s, @"^(?:PAPER\s*[•·\-|]\s*)?OPEN\s+ACCESS\s+", string.Empty, RegexOptions.IgnoreCase);
        // Strip leading OJS / web viewer prefix ("View of ...")
        s = Regex.Replace(s, @"^View\s+of\s+", string.Empty, RegexOptions.IgnoreCase);
        // Strip leading journal masthead + page number / DOI banners glued onto title
        s = Regex.Replace(s, @"^\([A-Z]{2,12}\)\s+[^,]{8,90},\s*\d+\s*\|\s*P\s*a\s*g\s*e\s+", string.Empty, RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"^I\.?J\.?\s+[A-Za-z\s&]+,\s*\d{4},\s*\d+,\s*\d+[-–]\d+\s+DOI:\s*10\.\d{4,9}/\S+\s+", string.Empty, RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"^Published\s+by\s+[^,]{5,80},?\s*\d{4}[^a-zA-Z]*", string.Empty, RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"^(?:Indonesian|International|European|American|African|Asian|Global|British)\s+Journal\s+of\s+[A-Za-z\s&]{6,75}?(?:\s+Vol\.?\s*\d+[^A-Za-z]*|\s+ISSN[^A-Za-z]*|\s+[-–|]\s+|\s+(?=(?:Implementation|Design|Development|An?\s+|The\s+|A\s+|Smart|Digital|Mobile|Automated|Integrating|Using|Towards?|Evaluation|Analysis|Study|Exploring|Investigating|Enhancing)\b))", string.Empty, RegexOptions.IgnoreCase);
        // Strip trailing " - International Journal of ..." or " | Proceedings of ..." venue suffixes
        s = Regex.Replace(s, @"\s+[-–|]\s+(?:International|Indonesian|European|American|African|Asian|Global|British)?\s*(?:Journal\s+of|Proceedings\s+of|Transactions\s+on|Conference\s+on)\s+.+$", string.Empty, RegexOptions.IgnoreCase);
        return Regex.Replace(s, @"\s+", " ").Trim(' ', '-', '–', '|', ',');
    }

    private List<ReferenceAuthorInput> ExtractFrontMatterAuthors(List<string> lines, int titleEndIdx)
    {
        var start = Math.Max(0, titleEndIdx + 1);
        var authors = new List<ReferenceAuthorInput>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Scan up to 10 lines after the title to capture multi-line author blocks (e.g. Elsevier/IEEE/Springer).
        for (var i = start; i < Math.Min(lines.Count, start + 10); i++)
        {
            var line = lines[i];
            if (Regex.IsMatch(line, @"^(?:abstract|keywords|index\s+terms|1\.?\s+introduction|article\s+info)\b", RegexOptions.IgnoreCase)) break;
            if (AffiliationOrHeadingRegex().IsMatch(line))
            {
                // If we already found authors and hit an affiliation block, keep scanning briefly in case
                // authors are listed individually above their affiliations, otherwise skip.
                continue;
            }

            if (LooksLikeAuthorLine(line))
            {
                foreach (var a in ParseAuthorList(line))
                {
                    if (!IsSuspiciousAuthorValue(a.DisplayName)
                        && !AffiliationOrHeadingRegex().IsMatch(a.DisplayName)
                        && seen.Add(a.DisplayName))
                    {
                        authors.Add(a);
                    }
                }
            }
            else if (authors.Count > 0)
            {
                // Non-author, non-affiliation prose line after authors have been captured -> stop.
                break;
            }
        }

        return authors;
    }

    private static bool LooksLikeAuthorLine(string line)
    {
        if (line.Length < 4 || line.Length > 200) return false;
        if (AffiliationOrHeadingRegex().IsMatch(line)) return false;
        if (Regex.IsMatch(line, @"\b(?:19|20)\d{2}\b")) return false; // likely venue/year line
        if (line.EndsWith('.') && !Regex.IsMatch(line, @"\b[A-Z]\.$")) return false; // likely a sentence

        var clean = StripAffiliationSuperscripts(line);
        var parts = Regex.Split(clean, @"\s*(?:,|;|&|\band\b)\s*", RegexOptions.IgnoreCase)
            .Select(p => p.Trim())
            .Where(p => p.Length >= 3)
            .ToList();

        if (parts.Count == 0 || parts.Count > 12) return false;

        // Allow mononymous authors (e.g., "Winanti" alongside "Adi Nugroho, Budi Haryanto...") when at least
        // one co-author on the same line is a multi-word person name.
        var hasMultiWordAuthor = parts.Any(IsLikelyPersonName);
        if (!hasMultiWordAuthor) return false;

        return parts.All(p => IsLikelyPersonName(p) || IsLikelyMononymousAuthor(p));
    }

    private static bool IsLikelyMononymousAuthor(string candidate)
    {
        var trimmed = candidate.Trim(' ', ',', '.', ';', '*');
        if (trimmed.Length is < 3 or > 24) return false;
        if (trimmed.Contains(' ')) return false;
        if (GeographicLocationTokens.Contains(trimmed)) return false;
        if (AffiliationOrHeadingRegex().IsMatch(trimmed)) return false;
        if (ContaminatedAuthorNames.Contains(trimmed)) return false;
        if (!char.IsLetter(trimmed[0]) || !char.IsUpper(trimmed[0])) return false;
        return trimmed.All(c => char.IsLetter(c) || c == '-' || c == '\'');
    }

    private static bool IsLikelyPersonName(string candidate)
    {
        var trimmedCandidate = candidate.Trim(' ', ',', '.', ';');
        if (GeographicLocationTokens.Contains(trimmedCandidate)) return false;

        var words = trimmedCandidate.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is < 2 or > 5) return false;
        if (words.Any(w => GeographicLocationTokens.Contains(w.Trim(',', '.', ';')))) return false;

        var capitalizedCount = 0;
        foreach (var rawWord in words)
        {
            var w = rawWord.Trim(',', '.', ';', '*');
            if (w.Length == 0) continue;
            if (NameParticles.Contains(w)) continue;

            // Allow hyphenated or apostrophe names (e.g. Al-Mansoor, O'Connor, Jean-Luc) and Unicode letters
            var first = w[0];
            if (!char.IsLetter(first) || !char.IsUpper(first)) return false;
            if (w.Any(char.IsDigit)) return false;
            capitalizedCount++;
        }

        return capitalizedCount >= 2;
    }

    public static string StripAffiliationSuperscripts(string raw)
    {
        // Remove trailing/inline affiliation markers such as "1", "a,b", "*", "†", "‡", "§" attached to names.
        var s = Regex.Replace(raw, @"(?<=\p{L})(?:[\d\*†‡§]+(?:[,;\s]*[\d\*†‡§a-e])*)(?=\s|,|;|$)", string.Empty);
        s = Regex.Replace(s, @"[\d\*†‡§]+", string.Empty);
        // Remove single lowercase affiliation superscript letters glued onto vowel-ending surnames (e.g., "Sunaryonoa", "Siswantorob", "Anggoroa")
        s = Regex.Replace(s, @"(?<=\p{L}{4}[aeiou])[a-d](?=\s*(?:,|;|\band\b|$))", string.Empty);
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    private static List<ReferenceAuthorInput> ParseAuthorList(string raw)
    {
        var clean = StripAffiliationSuperscripts(raw);
        var parts = Regex.Split(clean, @"\s*(?:,|;|&|\band\b)\s*", RegexOptions.IgnoreCase)
            .Select(p => p.Trim())
            .Where(p => p.Length >= 3)
            .ToList();

        var result = new List<ReferenceAuthorInput>();
        foreach (var p in parts)
        {
            var words = p.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 1)
            {
                if (IsLikelyMononymousAuthor(words[0]))
                {
                    result.Add(new ReferenceAuthorInput(words[0], FamilyName: words[0], GivenName: null, IsOrganization: false, IsEditor: false));
                }
                continue;
            }
            if (words.Length < 2) continue;

            // Preserve compound surnames with particles (e.g. "van der Berg", "de la Cruz").
            var familyStart = words.Length - 1;
            while (familyStart > 1 && NameParticles.Contains(words[familyStart - 1]))
            {
                familyStart--;
            }

            var family = string.Join(" ", words[familyStart..]);
            var given = string.Join(" ", words[..familyStart]);
            result.Add(new ReferenceAuthorInput(p, family, given, IsOrganization: false, IsEditor: false));
        }
        return result;
    }

    private static string? ExtractAbstract(string frontMatter)
    {
        var match = Regex.Match(frontMatter, @"(?:^|\n)\s*Abstract\s*[:.\-—]?\s*(.+?)(?=\n\s*(?:Keywords|Index\s+Terms|1\.?\s+Introduction)\b|\z)", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (!match.Success) return null;
        var text = Regex.Replace(match.Groups[1].Value.Trim(), @"\s+", " ");
        return text.Length is >= 30 and <= 2500 ? text : null;
    }

    private static string? ExtractVenue(List<string> lines)
    {
        foreach (var l in lines.Take(14))
        {
            if (l.Length is < 8 or > 200) continue;
            if (Regex.IsMatch(l, @"(?:available\s+online|contents\s+lists|journal\s+homepage|http://|https://)", RegexOptions.IgnoreCase)) continue;
            if (Regex.IsMatch(l, @"\b(?:Journal|Proceedings|Conference|Symposium|Transactions|Procedia|International\s+Journal|IEEE\s+(?:Access|Transactions|Software|Computer)|ACM\s+(?:Transactions|Computing)|Lecture\s+Notes)\b", RegexOptions.IgnoreCase))
            {
                var cleaned = CleanExtractedVenue(l);
                if (!string.IsNullOrWhiteSpace(cleaned)) return cleaned;
            }
        }
        return null;
    }

    public static string CleanExtractedVenue(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var s = Regex.Replace(raw.Trim(), @"\s+", " ");
        // Strip trailing Vol./No./ISSN/P-ISSN/E-ISSN/page-number masthead footers
        s = Regex.Replace(s, @"\s*(?:[–—\-|,]\s*)?(?:P-?ISSN|E-?ISSN|ISSN|Vol(?:ume)?\.?\s*\d+|No\.?\s*\d+|Issue\s*\d+|\d+\s*\|\s*P\s*a\s*g\s*e|DOI\s*:).*$", string.Empty, RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"[◼■▪●]+.*$", string.Empty);
        return Regex.Replace(s, @"\s+", " ").Trim(' ', ',', ';', '-', '–', '—', '|', '.');
    }

    private static string? ExtractPublisher(string frontMatter)
    {
        if (Regex.IsMatch(frontMatter, @"\bElsevier\b", RegexOptions.IgnoreCase)) return "Elsevier";
        if (Regex.IsMatch(frontMatter, @"\bSpringer(?:\s+Nature)?\b", RegexOptions.IgnoreCase)) return "Springer";
        if (Regex.IsMatch(frontMatter, @"\bIEEE\b", RegexOptions.IgnoreCase)) return "IEEE";
        if (Regex.IsMatch(frontMatter, @"\bAssociation\s+for\s+Computing\s+Machinery|\bACM\b", RegexOptions.IgnoreCase)) return "ACM";
        if (Regex.IsMatch(frontMatter, @"\bMDPI\b", RegexOptions.IgnoreCase)) return "MDPI";
        if (Regex.IsMatch(frontMatter, @"\bWiley\b", RegexOptions.IgnoreCase)) return "Wiley";
        if (Regex.IsMatch(frontMatter, @"\bTaylor\s*&\s*Francis\b", RegexOptions.IgnoreCase)) return "Taylor & Francis";
        return null;
    }

    /// <summary>
    /// Evidence-based publication type classifier. Never blindly defaults every PDF to JournalArticle;
    /// returns <see cref="AcademicSourceType.Other"/> when evidence is insufficient.
    /// </summary>
    public static AcademicSourceType ClassifySourceType(
        string frontMatter,
        string? venue,
        string? isbn,
        string? issn,
        string? volume,
        string? issue)
    {
        var combined = $"{venue}\n{frontMatter}";

        if (Regex.IsMatch(combined, @"\b(?:Ph\.?D\.?\s+Dissertation|Doctoral\s+Dissertation|Doctor\s+of\s+Philosophy)\b", RegexOptions.IgnoreCase))
            return AcademicSourceType.Dissertation;

        if (Regex.IsMatch(combined, @"\b(?:Master'?s\s+Thesis|M\.?Sc\.?\s+Thesis|Bachelor'?s\s+Thesis|Submitted\s+in\s+partial\s+fulfillment)\b", RegexOptions.IgnoreCase))
            return AcademicSourceType.Thesis;

        if (Regex.IsMatch(combined, @"\b(?:Proceedings\s+of|International\s+Conference|Annual\s+Conference|Symposium\s+on|Workshop\s+on|In\s+Proceedings)\b", RegexOptions.IgnoreCase))
            return AcademicSourceType.ConferencePaper;

        if (Regex.IsMatch(combined, @"\b(?:ISO/IEC|IEEE\s+Std\b|RFC\s+\d{3,5})\b", RegexOptions.IgnoreCase))
            return AcademicSourceType.Standard;

        if (Regex.IsMatch(combined, @"\b(?:Ministry\s+of|Government\s+of|National\s+Policy|Department\s+of\s+(?:Education|Health|Defense)|World\s+Bank|UNESCO|OECD)\b", RegexOptions.IgnoreCase))
            return AcademicSourceType.GovernmentReport;

        if (Regex.IsMatch(combined, @"\b(?:Technical\s+Report|Tech\.?\s+Rep\.?|Working\s+Paper|Research\s+Report)\b", RegexOptions.IgnoreCase))
            return AcademicSourceType.TechnicalReport;

        if (!string.IsNullOrWhiteSpace(issn)
            || Regex.IsMatch(combined, @"\b(?:Journal\s+of|International\s+Journal|Transactions\s+on|Procedia|ScienceDirect|IEEE\s+Access)\b", RegexOptions.IgnoreCase)
            || (!string.IsNullOrWhiteSpace(volume) && !string.IsNullOrWhiteSpace(issue)))
            return AcademicSourceType.JournalArticle;

        if (!string.IsNullOrWhiteSpace(isbn))
        {
            if (Regex.IsMatch(combined, @"\b(?:Chapter\s+\d+|Edited\s+by|\(Eds?\.\))\b", RegexOptions.IgnoreCase))
                return AcademicSourceType.BookChapter;
            return AcademicSourceType.Book;
        }

        return AcademicSourceType.Other;
    }

    private static void CollectLabelledDois(string text, DoiCandidateLocation loc, HashSet<string> rejected, List<DoiCandidateDto> list)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        foreach (Match m in LabelledDoiRegex().Matches(text))
        {
            AddDoiCandidate(m.Groups[1].Value, loc, text, m.Index, rejected, list, eligibleForAuto: true);
        }
    }

    private static void CollectDoisFromText(string? text, DoiCandidateLocation loc, HashSet<string> rejected, List<DoiCandidateDto> list)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var eligible = loc is DoiCandidateLocation.EmbeddedMetadata or DoiCandidateLocation.LabelledFrontMatter;
        foreach (Match m in DoiRegex().Matches(text))
        {
            AddDoiCandidate(m.Groups[1].Value, loc, text, m.Index, rejected, list, eligibleForAuto: eligible);
        }
    }

    private static void AddDoiCandidate(string raw, DoiCandidateLocation loc, string sourceText, int matchIndex, HashSet<string> rejected, List<DoiCandidateDto> list, bool eligibleForAuto)
    {
        var trimmed = raw.TrimEnd('.', ',', ';');
        foreach (var pair in new[] { (Open: '(', Close: ')'), (Open: '[', Close: ']'), (Open: '{', Close: '}') })
            while (trimmed.EndsWith(pair.Close) && trimmed.Count(c => c == pair.Close) > trimmed.Count(c => c == pair.Open))
                trimmed = trimmed[..^1];
        var lineStart = sourceText.LastIndexOf('\n', Math.Max(0, matchIndex - 1));
        var linePrefix = sourceText[(lineStart + 1)..matchIndex];
        if (Regex.IsMatch(linePrefix, @"^\s*\[\d+\]"))
        { loc = DoiCandidateLocation.ReferencesOrBibliography; eligibleForAuto = false; }
        var norm = AcademicSource.NormalizeDoi(trimmed);
        if (string.IsNullOrWhiteSpace(norm) || rejected.Contains(norm)) return;
        if (list.Any(d => string.Equals(d.NormalizedDoi, norm, StringComparison.OrdinalIgnoreCase))) return;

        var start = Math.Max(0, matchIndex - 30);
        var len = Math.Min(sourceText.Length - start, 100);
        var snippet = Regex.Replace(sourceText.Substring(start, len), @"\s+", " ").Trim();
        list.Add(new DoiCandidateDto(raw, norm, loc, snippet, eligibleForAuto));
    }

    private static bool IsHeaderBannerLine(string line) =>
        Regex.IsMatch(line, @"(?:^(?:paper\s*[•·\-|]\s*)?open\s+access\s*$|^(?:research|original|review|regular|full[- ]length)\s+(?:article|paper)\s*$|^conference\s+paper\s*$|available\s+online|contents\s+lists\s+available|journal\s+homepage|p-?issn|e-?issn|issn|vol(?:ume)?\.?\s*\d+|page\s+\d+|p\s+a\s+g\s+e|doi\s*:\s*10\.|www\.|http://|https://|^(?:\([A-Z]{2,12}\)\s+)?(?:international\s+journal|journal\s+of|i\.?j\.?\s+|published\s+by|iop\s+conference\s+series|proceedings\s+of|procedia|ieee\s+transactions|acm\s+transactions|springer|elsevier)\b|\bJ\.\s+[A-Z][a-z]+\.?,?\s+(?:19|20)\d{2}\b|\b(?:19|20)\d{2},\s*\d+\(\d+\),\s*\d+\s*[-–]\s*\d+\b)", RegexOptions.IgnoreCase);

    private static bool IsContaminatedTitle(string title) =>
        Regex.IsMatch(title, @"(?:\.(?:pdf|docx?|txt)$|microsoft\s+word|untitled|journal\s+homepage|available\s+online|creativecommons\.org|creative\s+commons|https?://|www\.|all\s+rights\s+reserved|open\s+access\s+article\s+distributed|licensed?\s+under|^view\s+of\s+|^published\s+by\s+|\b(?:19|20)\d{2},\s*\d+\(\d+\),\s*\d+\s*[-–]\s*\d+\b)", RegexOptions.IgnoreCase);

    private static string? CleanSingleLine(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var s = Regex.Replace(value.Trim(), @"\s+", " ");
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }
}
