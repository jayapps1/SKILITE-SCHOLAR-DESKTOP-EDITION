using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Domain.Sources;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace SkiliteScholar.Infrastructure.Sources;

/// <summary>
/// Intelligent academic bibliographic extractor that inspects PDF/DOCX front matter,
/// multi-line titles, multiple authors, venue/volume/issue/pages, and classified DOI candidates
/// while rejecting OS/application author contamination (e.g. "Windows", "Microsoft Word")
/// and never mistaking document creation dates for publication years.
/// </summary>
public sealed partial class BibliographicMetadataExtractor : IBibliographicMetadataExtractor
{
    private static readonly HashSet<string> ContaminatedAuthorNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "windows", "windows user", "microsoft", "microsoft word", "microsoft office",
        "administrator", "admin", "user", "owner", "pc", "desktop", "laptop", "hp", "dell", "lenovo", "asus",
        "pdf creator", "pdfcreator", "microsoft print to pdf", "adobe", "adobe acrobat", "acrobat",
        "libreoffice", "openoffice", "wps", "wps office", "latex", "pdftex", "xelatex", "lualatex",
        "google docs", "pages", "preview", "scanner", "camscanner", "unknown", "unknown author", "anonymous"
    };

    [GeneratedRegex(@"\b(10\.\d{4,9}/[^\s""'<>\]\)]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex DoiRegex();

    [GeneratedRegex(@"\b(?:doi\s*[:=]\s*|https?://(?:dx\.)?doi\.org/)(10\.\d{4,9}/[^\s""'<>\]\)]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex LabelledDoiRegex();

    [GeneratedRegex(@"(?:©|copyright|published(?:\s+online)?|accepted|vol(?:ume)?\.?\s*\d+|issue\s*\d+|issn|isbn)[^\r\n]{0,60}\b((?:19|20)\d{2})\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex PublicationYearContextRegex();

    [GeneratedRegex(@"\bvol(?:ume)?\.?\s*(\d+)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex VolumeRegex();

    [GeneratedRegex(@"\b(?:no\.|issue|iss\.?)\s*(\d+)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex IssueRegex();

    [GeneratedRegex(@"\bpp?\.?\s*(\d+\s*[-–]\s*\d+)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex PageRangeRegex();

    [GeneratedRegex(@"^\s*(?:references|bibliography|works\s+cited|literature\s+cited)\s*$", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled)]
    private static partial Regex ReferencesHeadingRegex();

    [GeneratedRegex(@"\b(?:university|college|department|faculty|school\s+of|institute|laboratory|campus|street|road|@|http|www\.|abstract|keywords|index\s+terms|introduction|received|accepted|correspondence|email)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex AffiliationOrHeadingRegex();

    public bool IsSuspiciousAuthorValue(string? authorName)
    {
        if (string.IsNullOrWhiteSpace(authorName)) return true;
        var clean = Regex.Replace(authorName.Trim(), @"\s+", " ");
        if (ContaminatedAuthorNames.Contains(clean)) return true;
        if (clean.Contains('@') || clean.Contains("http", StringComparison.OrdinalIgnoreCase) || clean.Contains(".pdf", StringComparison.OrdinalIgnoreCase) || clean.Contains(".docx", StringComparison.OrdinalIgnoreCase))
            return true;
        if (clean.StartsWith("Windows", StringComparison.OrdinalIgnoreCase) && clean.Length <= 20) return true;
        if (clean.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) && (clean.Contains("Word", StringComparison.OrdinalIgnoreCase) || clean.Contains("Print", StringComparison.OrdinalIgnoreCase)))
            return true;
        if (Regex.IsMatch(clean, @"^(?:user|admin|pc|desktop|laptop)[-_]?\d*$", RegexOptions.IgnoreCase))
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
        string page1Text = string.Empty;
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
            for (var i = 1; i <= Math.Min(doc.NumberOfPages, 25); i++)
            {
                ct.ThrowIfCancellationRequested();
                string txt;
                try { txt = ContentOrderTextExtractor.GetText(doc.GetPage(i)) ?? string.Empty; }
                catch { txt = doc.GetPage(i).Text ?? string.Empty; }
                if (i == 1) page1Text = txt;
                sb.AppendLine(txt);
            }
            fullText = sb.ToString();
        }
        else if (ext == ".docx" && File.Exists(filePath))
        {
            using var wdoc = WordprocessingDocument.Open(filePath, false);
            embeddedTitle = CleanSingleLine(wdoc.PackageProperties.Title);
            embeddedAuthor = CleanSingleLine(wdoc.PackageProperties.Creator);
            embeddedSubject = CleanSingleLine(wdoc.PackageProperties.Subject);
            fullText = wdoc.MainDocumentPart?.Document?.Body?.InnerText ?? string.Empty;
            page1Text = fullText.Length > 2500 ? fullText[..2500] : fullText;
        }
        else if (File.Exists(filePath))
        {
            fullText = File.ReadAllText(filePath);
            page1Text = fullText.Length > 2500 ? fullText[..2500] : fullText;
        }

        // Partition full text into front matter, main body, and references/bibliography so reference DOIs are NEVER auto-applied
        var refMatch = ReferencesHeadingRegex().Match(fullText);
        var refsText = refMatch.Success ? fullText[refMatch.Index..] : string.Empty;
        var preRefsText = refMatch.Success ? fullText[..refMatch.Index] : fullText;
        var clampedPage1 = page1Text.Length > preRefsText.Length ? preRefsText : page1Text;
        var frontMatter = clampedPage1.Length > 0 ? clampedPage1 : (preRefsText.Length > 2000 ? preRefsText[..2000] : preRefsText);
        var bodyWithoutFront = preRefsText.Length > frontMatter.Length ? preRefsText[frontMatter.Length..] : string.Empty;

        CollectLabelledDois(frontMatter, DoiCandidateLocation.LabelledFrontMatter, rejectedSet, doiCandidates);
        CollectDoisFromText(bodyWithoutFront, DoiCandidateLocation.MainBodyText, rejectedSet, doiCandidates);
        CollectDoisFromText(refsText, DoiCandidateLocation.ReferencesOrBibliography, rejectedSet, doiCandidates);

        // Extract Title (prefer clean multi-line academic front-matter title over filename/app embedded title)
        var frontLines = frontMatter
            .Replace("\r\n", "\n")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => Regex.Replace(l.Trim(), @"\s+", " "))
            .Where(l => l.Length >= 3)
            .ToList();

        var (frontTitle, titleEndIdx) = ExtractMultiLineFrontMatterTitle(frontLines);
        string? chosenTitle;
        MetadataFieldOrigin titleOrigin;
        if (!string.IsNullOrWhiteSpace(frontTitle))
        {
            chosenTitle = frontTitle;
            titleOrigin = MetadataFieldOrigin.ExtractedFrontMatter;
        }
        else if (!string.IsNullOrWhiteSpace(embeddedTitle) && !IsContaminatedTitle(embeddedTitle))
        {
            chosenTitle = embeddedTitle;
            titleOrigin = MetadataFieldOrigin.EmbeddedDocumentMetadata;
        }
        else
        {
            chosenTitle = null;
            titleOrigin = MetadataFieldOrigin.UnverifiedInference;
            warnings.Add("Could not reliably determine the publication title from the document front matter.");
        }

        // Extract Authors (prefer front-matter personal/org authors; reject contaminated embedded authors like "Windows")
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

        // Also record if embeddedAuthor was suspicious even when front-matter authors succeeded
        if (!string.IsNullOrWhiteSpace(embeddedAuthor) && IsSuspiciousAuthorValue(embeddedAuthor) && !rejectedAuthors.Contains(embeddedAuthor))
        {
            rejectedAuthors.Add(embeddedAuthor);
        }

        // Extract Publication Year ONLY from publication context in front matter (NEVER from PDF/DOCX CreationDate!)
        int? pubYear = null;
        var yearOrigin = MetadataFieldOrigin.UnverifiedInference;
        var yearMatch = PublicationYearContextRegex().Match(frontMatter);
        if (yearMatch.Success && int.TryParse(yearMatch.Groups[1].Value, out var y) && y >= 1950 && y <= DateTime.UtcNow.Year + 1)
        {
            pubYear = y;
            yearOrigin = MetadataFieldOrigin.ExtractedFrontMatter;
        }

        var volume = VolumeRegex().Match(frontMatter) is { Success: true } vm ? vm.Groups[1].Value : null;
        var issue = IssueRegex().Match(frontMatter) is { Success: true } im ? im.Groups[1].Value : null;
        var pageRange = PageRangeRegex().Match(frontMatter) is { Success: true } pm ? pm.Groups[1].Value.Replace(" ", string.Empty) : null;
        var abstractText = ExtractAbstract(frontMatter);
        var venue = ExtractVenue(frontLines);

        return new ExtractedBibliographicMetadataDto(
            chosenTitle, titleOrigin, authors, authorsOrigin, rejectedAuthors,
            pubYear, yearOrigin, venue, null, volume, issue, pageRange, abstractText,
            doiCandidates, warnings);
    }

    private static (string? Title, int EndLineIndex) ExtractMultiLineFrontMatterTitle(List<string> lines)
    {
        var titleParts = new List<string>();
        var startIdx = -1;
        var endIdx = -1;

        for (var i = 0; i < Math.Min(lines.Count, 12); i++)
        {
            var line = lines[i];
            if (IsHeaderBannerLine(line)) continue;
            if (Regex.IsMatch(line, @"^(?:abstract|introduction|keywords|index\s+terms)\b", RegexOptions.IgnoreCase)) break;
            if (AffiliationOrHeadingRegex().IsMatch(line) && titleParts.Count > 0) break;

            // Stop when we hit an author-like line after collecting at least one title line
            if (titleParts.Count > 0 && LooksLikeAuthorLine(line)) break;

            if (line.Length >= 10 && !IsContaminatedTitle(line))
            {
                if (startIdx < 0) startIdx = i;
                titleParts.Add(line);
                endIdx = i;
                if (titleParts.Count >= 3 || string.Join(" ", titleParts).Length > 180) break;
            }
        }

        if (titleParts.Count == 0) return (null, -1);
        return (string.Join(" ", titleParts), endIdx);
    }

    private List<ReferenceAuthorInput> ExtractFrontMatterAuthors(List<string> lines, int titleEndIdx)
    {
        var start = Math.Max(0, titleEndIdx + 1);
        var authors = new List<ReferenceAuthorInput>();

        for (var i = start; i < Math.Min(lines.Count, start + 6); i++)
        {
            var line = lines[i];
            if (Regex.IsMatch(line, @"^(?:abstract|keywords|index\s+terms|1\.?\s+introduction)\b", RegexOptions.IgnoreCase)) break;
            if (AffiliationOrHeadingRegex().IsMatch(line)) continue;

            if (LooksLikeAuthorLine(line))
            {
                foreach (var a in ParseAuthorList(line))
                {
                    if (!IsSuspiciousAuthorValue(a.DisplayName) && !AffiliationOrHeadingRegex().IsMatch(a.DisplayName))
                    {
                        authors.Add(a);
                    }
                }
                if (authors.Count > 0) break;
            }
        }
        return authors;
    }

    private static bool LooksLikeAuthorLine(string line)
    {
        if (line.Length < 4 || line.Length > 160) return false;
        if (AffiliationOrHeadingRegex().IsMatch(line)) return false;
        if (Regex.IsMatch(line, @"\d{4}")) return false; // likely venue/year line
        var clean = Regex.Replace(line, @"[\d\*†‡§]+", string.Empty).Trim();
        var parts = Regex.Split(clean, @"\s*(?:,|&|\band\b)\s*", RegexOptions.IgnoreCase)
            .Select(p => p.Trim())
            .Where(p => p.Length >= 3)
            .ToList();
        if (parts.Count == 0 || parts.Count > 10) return false;
        return parts.All(p =>
        {
            var words = p.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return words.Length is >= 2 and <= 4 && words.All(w => char.IsUpper(w[0]));
        });
    }

    private static List<ReferenceAuthorInput> ParseAuthorList(string raw)
    {
        var clean = Regex.Replace(raw, @"[\d\*†‡§]+", string.Empty).Trim();
        var parts = Regex.Split(clean, @"\s*(?:,|;|&|\band\b)\s*", RegexOptions.IgnoreCase)
            .Select(p => p.Trim())
            .Where(p => p.Length >= 3)
            .ToList();

        var result = new List<ReferenceAuthorInput>();
        foreach (var p in parts)
        {
            var words = p.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length < 2) continue;
            var family = words[^1];
            var given = string.Join(" ", words[..^1]);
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
        foreach (var l in lines.Take(6))
        {
            if (Regex.IsMatch(l, @"\b(?:Journal|Proceedings|Conference|Transactions|International\s+Journal|IEEE|ACM|Springer|Elsevier)\b", RegexOptions.IgnoreCase) && l.Length <= 180)
            {
                return l;
            }
        }
        return null;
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
        var trimmed = raw.TrimEnd('.', ',', ';', ')', ']');
        var norm = AcademicSource.NormalizeDoi(trimmed);
        if (string.IsNullOrWhiteSpace(norm) || rejected.Contains(norm)) return;
        if (list.Any(d => string.Equals(d.NormalizedDoi, norm, StringComparison.OrdinalIgnoreCase))) return;

        var start = Math.Max(0, matchIndex - 30);
        var len = Math.Min(sourceText.Length - start, 100);
        var snippet = Regex.Replace(sourceText.Substring(start, len), @"\s+", " ").Trim();
        list.Add(new DoiCandidateDto(trimmed, norm, loc, snippet, eligibleForAuto));
    }

    private static bool IsHeaderBannerLine(string line) =>
        Regex.IsMatch(line, @"(?:available\s+online|contents\s+lists\s+available|journal\s+homepage|issn|vol(?:ume)?\.?\s*\d+|page\s+\d+|www\.|http://|https://|^(?:international\s+journal|journal\s+of|proceedings\s+of|ieee\s+transactions|acm\s+transactions|springer|elsevier)\b)", RegexOptions.IgnoreCase);

    private static bool IsContaminatedTitle(string title) =>
        Regex.IsMatch(title, @"(?:\.(?:pdf|docx?|txt)$|microsoft\s+word|untitled|journal\s+homepage|available\s+online)", RegexOptions.IgnoreCase);

    private static string? CleanSingleLine(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var s = Regex.Replace(value.Trim(), @"\s+", " ");
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }
}
