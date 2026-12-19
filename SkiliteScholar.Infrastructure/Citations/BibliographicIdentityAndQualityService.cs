using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Domain.Sources;

namespace SkiliteScholar.Infrastructure.Citations;

/// <summary>
/// Centralized publication identity comparison &amp; conservative metadata quality assessment service,
/// faithfully reproducing the Java BibliographicIdentity &amp; ReferenceMetadataQuality rules natively in C#.
/// Title similarity alone never auto-merges publications; conflicting DOIs or ambiguous matches require researcher confirmation.
/// </summary>
public sealed class BibliographicIdentityAndQualityService(
    IBibliographicMetadataExtractor extractor) : IBibliographicIdentityService
{
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "of", "for", "in", "on", "to", "an", "a", "unknown", "author", "reference", "metadata", "incomplete", "pdf"
    };

    private static readonly HashSet<string> VenueStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "journal", "international", "proceedings", "press", "publishing", "publisher", "conference", "of", "on", "the"
    };

    public int GetOriginRank(MetadataFieldOrigin origin) => origin switch
    {
        MetadataFieldOrigin.ResearcherConfirmed => 100,
        MetadataFieldOrigin.ScholarlyProvider => 95,
        MetadataFieldOrigin.ImportedBibTex => 90,
        MetadataFieldOrigin.ImportedRis => 90,
        MetadataFieldOrigin.ImportedEndNote => 90,
        MetadataFieldOrigin.ExtractedFrontMatter => 55,
        MetadataFieldOrigin.EmbeddedDocumentMetadata => 35,
        _ => 20
    };

    public BibliographicIdentityComparisonDto Compare(
        string? leftTitle, IReadOnlyList<string> leftAuthors, int? leftYear, string? leftDoi, string? leftVenue, string? leftPublisher, AcademicSourceType leftType,
        string? rightTitle, IReadOnlyList<string> rightAuthors, int? rightYear, string? rightDoi, string? rightVenue, string? rightPublisher, AcademicSourceType rightType)
    {
        var normLeftDoi = AcademicSource.NormalizeDoi(leftDoi);
        var normRightDoi = AcademicSource.NormalizeDoi(rightDoi);
        var hasConflictingDoi = !string.IsNullOrWhiteSpace(normLeftDoi) && !string.IsNullOrWhiteSpace(normRightDoi)
            && !string.Equals(normLeftDoi, normRightDoi, StringComparison.OrdinalIgnoreCase);

        var leftTokens = Tokenize(leftTitle);
        var rightTokens = Tokenize(rightTitle);
        var titleSim = ComputeFuzzyTokenSimilarity(leftTokens, rightTokens);

        // Filter out contaminated authors (like "Windows") before evaluating author compatibility
        var cleanLeftAuthors = leftAuthors.Where(a => !extractor.IsSuspiciousAuthorValue(a)).ToList();
        var cleanRightAuthors = rightAuthors.Where(a => !extractor.IsSuspiciousAuthorValue(a)).ToList();

        var leftAuthTokens = cleanLeftAuthors.SelectMany(Tokenize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rightAuthTokens = cleanRightAuthors.SelectMany(Tokenize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var authorsKnown = leftAuthTokens.Count > 0 && rightAuthTokens.Count > 0;
        var authorsCompatible = !authorsKnown || ComputeFuzzyTokenSimilarity(leftAuthTokens, rightAuthTokens) > 0;

        var yearKnown = leftYear.HasValue && rightYear.HasValue;
        var yearCompatible = !yearKnown || Math.Abs(leftYear!.Value - rightYear!.Value) <= 1;

        if (hasConflictingDoi)
        {
            return new BibliographicIdentityComparisonDto(
                titleSim >= 0.70 ? PublicationIdentityRelationship.AmbiguousMatch : PublicationIdentityRelationship.DifferentPublication,
                titleSim, authorsCompatible, yearCompatible, HasConflictingDoi: true,
                RequiresResearcherConfirmation: true,
                $"Conflicting DOIs ({normLeftDoi} vs {normRightDoi}). Researcher confirmation required.");
        }

        // Exact matching DOI + compatible title -> Same Publication
        if (!string.IsNullOrWhiteSpace(normLeftDoi) && string.Equals(normLeftDoi, normRightDoi, StringComparison.OrdinalIgnoreCase) && titleSim >= 0.50)
        {
            return new BibliographicIdentityComparisonDto(
                PublicationIdentityRelationship.SamePublication, titleSim, authorsCompatible, yearCompatible, false, false,
                "Matching normalized DOI and compatible publication title.");
        }

        if (leftTokens.Count >= 3 && rightTokens.Count >= 3 && titleSim < 0.40)
        {
            return new BibliographicIdentityComparisonDto(
                PublicationIdentityRelationship.DifferentPublication, titleSim, authorsCompatible, yearCompatible, false, false,
                "Publication titles differ significantly.");
        }

        if (authorsKnown && !authorsCompatible && yearKnown && !yearCompatible)
        {
            return new BibliographicIdentityComparisonDto(
                PublicationIdentityRelationship.DifferentPublication, titleSim, false, false, false, false,
                "Both authors and publication year conflict.");
        }

        if ((authorsKnown && !authorsCompatible) || (yearKnown && !yearCompatible))
        {
            return new BibliographicIdentityComparisonDto(
                PublicationIdentityRelationship.AmbiguousMatch, titleSim, authorsCompatible, yearCompatible, false, true,
                "Similar title, but author or publication year evidence conflicts — researcher confirmation required.");
        }

        if (HasConflictingVenueOrPublisher(leftVenue, rightVenue) || HasConflictingVenueOrPublisher(leftPublisher, rightPublisher))
        {
            return new BibliographicIdentityComparisonDto(
                PublicationIdentityRelationship.AmbiguousMatch, titleSim, authorsCompatible, yearCompatible, false, true,
                "Similar title, but journal/conference or publisher names conflict — researcher confirmation required.");
        }

        if (titleSim >= 0.72 && ((authorsKnown && authorsCompatible) || (yearKnown && yearCompatible)))
        {
            return new BibliographicIdentityComparisonDto(
                PublicationIdentityRelationship.SamePublication, titleSim, authorsCompatible, yearCompatible, false, false,
                "High title similarity supported by compatible author or publication year evidence.");
        }

        // Title similarity alone (e.g., when one record has suspicious author "Windows" and no year) -> ProbableMatch requiring researcher confirmation!
        if (titleSim >= 0.65)
        {
            return new BibliographicIdentityComparisonDto(
                PublicationIdentityRelationship.ProbableMatch, titleSim, authorsCompatible, yearCompatible, false, true,
                "Strong title similarity (including minor spelling/punctuation variations), but independent author/year confirmation is missing — confirm publication identity.");
        }

        if (titleSim >= 0.45)
        {
            return new BibliographicIdentityComparisonDto(
                PublicationIdentityRelationship.AmbiguousMatch, titleSim, authorsCompatible, yearCompatible, false, true,
                "Partial title overlap — verify whether these represent the same publication.");
        }

        return new BibliographicIdentityComparisonDto(
            PublicationIdentityRelationship.DifferentPublication, titleSim, authorsCompatible, yearCompatible, false, false,
            "Insufficient bibliographic identity overlap.");
    }

    public MetadataQualityAssessmentDto AssessQuality(
        string? title,
        IReadOnlyList<ReferenceAuthorInput> authors,
        int? year,
        string? journalOrConference,
        string? publisher,
        string? doi,
        string? url,
        string? pageRange,
        AcademicSourceType sourceType,
        IReadOnlyDictionary<string, MetadataFieldOrigin> fieldOrigins)
    {
        var issues = new List<MetadataQualityIssueDto>();
        var suspiciousFlags = new List<string>();

        if (string.IsNullOrWhiteSpace(title) || Regex.IsMatch(title.Trim(), @"^(?:untitled|reference_metadata_incomplete|source details pending)$", RegexOptions.IgnoreCase))
        {
            issues.Add(new("title", "MISSING_METADATA", "Publication title is missing.", "MISSING"));
        }
        else if (Regex.IsMatch(title, @"\.(?:pdf|docx?|txt)$", RegexOptions.IgnoreCase) || title.Contains("Microsoft Word", StringComparison.OrdinalIgnoreCase))
        {
            issues.Add(new("title", "INVALID_METADATA", "Title appears to be a filename or application header.", "INVALID"));
        }

        if (!year.HasValue)
        {
            issues.Add(new("year", "MISSING_METADATA", "Publication year is missing.", "MISSING"));
        }
        else if (year.Value < 1000 || year.Value > DateTime.UtcNow.Year + 1)
        {
            issues.Add(new("year", "INVALID_METADATA", "Publication year is outside a plausible academic range.", "INVALID"));
        }

        if (authors.Count == 0)
        {
            issues.Add(new("authors", "MISSING_METADATA", "Author information is missing.", "MISSING"));
        }
        else
        {
            foreach (var a in authors)
            {
                if (extractor.IsSuspiciousAuthorValue(a.DisplayName))
                {
                    suspiciousFlags.Add(a.DisplayName);
                    issues.Add(new("authors", "SUSPICIOUS_AUTHOR", $"Author \"{a.DisplayName}\" looks like an operating system, application, or system username rather than an academic author.", "INVALID"));
                }
            }
        }

        if (sourceType == AcademicSourceType.JournalArticle && string.IsNullOrWhiteSpace(journalOrConference))
        {
            issues.Add(new("journalOrConference", "MISSING_METADATA", "Journal or venue name is missing.", "MISSING"));
        }

        if (!string.IsNullOrWhiteSpace(doi))
        {
            var normDoi = AcademicSource.NormalizeDoi(doi);
            if (string.IsNullOrWhiteSpace(normDoi) || !Regex.IsMatch(normDoi, @"^10\.\d{4,9}/\S+$"))
            {
                issues.Add(new("doi", "INVALID_METADATA", "DOI format is invalid.", "INVALID"));
            }
        }

        if (!string.IsNullOrWhiteSpace(url))
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                issues.Add(new("url", "INVALID_METADATA", "Source URL must be a valid HTTP/HTTPS URL.", "INVALID"));
            }
        }

        if (!string.IsNullOrWhiteSpace(pageRange))
        {
            var m = Regex.Match(pageRange.Trim(), @"^(\d+)\s*[-–]\s*(\d+)$");
            if (m.Success && long.TryParse(m.Groups[1].Value, out var p1) && long.TryParse(m.Groups[2].Value, out var p2) && p1 > p2)
            {
                issues.Add(new("pageRange", "INVALID_METADATA", "Page range is reversed.", "INVALID"));
            }
        }

        CitationReadinessStatus status;
        if (issues.Any(i => i.Severity == "INVALID"))
        {
            status = CitationReadinessStatus.Invalid;
        }
        else if (issues.Any(i => i.Severity == "MISSING"))
        {
            status = CitationReadinessStatus.Incomplete;
        }
        else if (issues.Count > 0)
        {
            status = CitationReadinessStatus.NeedsReview;
        }
        else
        {
            // Separate completeness from verification (mirrors Java ReferenceMetadataQuality)
            var coreFields = new[] { "title", "authors", "year" };
            var allAuthoritative = coreFields.All(f => fieldOrigins.TryGetValue(f, out var o) && o == MetadataFieldOrigin.ScholarlyProvider);
            var allResolved = coreFields.All(f => fieldOrigins.TryGetValue(f, out var o) && GetOriginRank(o) >= 90);
            status = allAuthoritative ? CitationReadinessStatus.Verified
                : allResolved ? CitationReadinessStatus.Resolved
                : CitationReadinessStatus.NeedsReview;
        }

        return new MetadataQualityAssessmentDto(
            status,
            IsCitationReady: status is CitationReadinessStatus.Resolved or CitationReadinessStatus.Verified,
            issues,
            suspiciousFlags);
    }

    private static bool HasConflictingVenueOrPublisher(string? left, string? right)
    {
        var a = Tokenize(left).Where(t => !VenueStopWords.Contains(t)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var b = Tokenize(right).Where(t => !VenueStopWords.Contains(t)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return a.Count >= 2 && b.Count >= 2 && !a.Overlaps(b);
    }

    internal static HashSet<string> Tokenize(string? raw)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw)) return set;
        var norm = raw.Normalize(NormalizationForm.FormKD);
        var sb = new StringBuilder(norm.Length);
        foreach (var ch in norm)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(ch));
        }

        foreach (var word in Regex.Split(sb.ToString(), @"[^\p{L}\p{N}]+"))
        {
            if (word.Length > 1 && !StopWords.Contains(word))
            {
                set.Add(word);
            }
        }
        return set;
    }

    private static double ComputeFuzzyTokenSimilarity(HashSet<string> a, HashSet<string> b)
    {
        if (a.Count == 0 || b.Count == 0) return 0.0;
        var matched = 0.0;
        foreach (var tokenA in a)
        {
            if (b.Contains(tokenA))
            {
                matched += 1.0;
            }
            else if (tokenA.Length >= 5 && b.Any(tokenB => tokenB.Length >= 5 && LevenshteinDistance(tokenA, tokenB) <= 2))
            {
                // Handles minor spelling/transposition typos like "framers" vs "farmers"
                matched += 0.9;
            }
        }
        return Math.Min(1.0, matched / Math.Sqrt((double)a.Count * b.Count));
    }

    private static int LevenshteinDistance(string s, string t)
    {
        var n = s.Length;
        var m = t.Length;
        var d = new int[n + 1, m + 1];
        for (var i = 0; i <= n; i++) d[i, 0] = i;
        for (var j = 0; j <= m; j++) d[0, j] = j;
        for (var i = 1; i <= n; i++)
        {
            for (var j = 1; j <= m; j++)
            {
                var cost = s[i - 1] == t[j - 1] ? 0 : 1;
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
            }
        }
        return d[n, m];
    }
}
