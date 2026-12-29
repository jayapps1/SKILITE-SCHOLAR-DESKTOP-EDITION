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
        MetadataFieldOrigin.ResearcherApprovedVerified => 99,
        MetadataFieldOrigin.PublisherMetadata => 97,
        MetadataFieldOrigin.ScholarlyProvider => 95,
        MetadataFieldOrigin.AiSuggested => 10,
        MetadataFieldOrigin.ImportedBibTex => 90,
        MetadataFieldOrigin.ImportedRis => 90,
        MetadataFieldOrigin.ImportedEndNote => 90,
        MetadataFieldOrigin.ExtractedFrontMatter => 55,
        MetadataFieldOrigin.EmbeddedDocumentMetadata => 35,
        _ => 20
    };

    public BibliographicIdentityComparisonDto Compare(BibliographicIdentitySnapshot left, BibliographicIdentitySnapshot right) =>
        Compare(
            left.Title, left.Authors.Select(a => a.DisplayName).ToList(), left.PublicationYear, left.Doi, left.JournalOrConference, left.Publisher, left.SourceType,
            right.Title, right.Authors.Select(a => a.DisplayName).ToList(), right.PublicationYear, right.Doi, right.JournalOrConference, right.Publisher, right.SourceType);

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
        else if (Regex.IsMatch(title, @"\b(?:19|20)\d{2},\s*\d+\(\d+\),\s*\d+\s*[-–]\s*\d+\b")
            || Regex.IsMatch(title, @"^(?:published\s+by|iop\s+conference\s+series|journal\s+homepage|available\s+online|paper\s*[•·\-|]\s*open\s+access|open\s+access\b|view\s+of\b|©|\(?\s*issn\s*[:\s])", RegexOptions.IgnoreCase))
        {
            issues.Add(new("title", "INVALID_METADATA", "Title appears to be a journal citation banner, open-access badge, or publication header rather than the article title.", "INVALID"));
        }
        else if (Regex.IsMatch(title, @"^(?:(?:indonesian|international|european|american|african|asian|global|british|journal\s+of|proceedings\s+of|transactions\s+on)\s+[A-Za-z\s&]{5,80}(?:vol\.|no\.|pp\.|\d{4}|\|))|(?:\s+[-–|]\s+(?:international|indonesian|european|american|african|asian)?\s*(?:journal\s+of|proceedings\s+of|transactions\s+on)\s+.+)$", RegexOptions.IgnoreCase)
            || (!string.IsNullOrWhiteSpace(journalOrConference)
                && journalOrConference.Trim().Length >= 12
                && title.Contains(journalOrConference.Trim(), StringComparison.OrdinalIgnoreCase)
                && title.Trim().Length > journalOrConference.Trim().Length + 8))
        {
            issues.Add(new("title", "JOURNAL_IN_TITLE", "Publication title appears to contain an embedded journal or conference name.", "INVALID"));
        }
        else if (Regex.IsMatch(title.TrimEnd(), @"(?:\.{3}|…)$")
            || Regex.IsMatch(title.TrimEnd(), @"\s+(?:of|for|and|in|on|with|to|by|from|at|into|the|a|an)$", RegexOptions.IgnoreCase))
        {
            issues.Add(new("title", "TRUNCATED_TITLE", "Publication title appears truncated or ends with a dangling preposition/conjunction.", "INVALID"));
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
            if (Regex.IsMatch(doi, @"doi\.org/.*doi\.org/|10\.\d{4,9}/10\.\d{4,9}/", RegexOptions.IgnoreCase))
            {
                issues.Add(new("doi", "DUPLICATE_DOI_PREFIX", "DOI contains a duplicated prefix.", "INVALID"));
            }
            var normDoi = AcademicSource.NormalizeDoi(doi);
            if (string.IsNullOrWhiteSpace(normDoi) || !Regex.IsMatch(normDoi, @"^10\.\d{4,9}/\S+$"))
            {
                issues.Add(new("doi", "INVALID_METADATA", "DOI format is invalid.", "INVALID"));
            }
            else if (year.HasValue)
            {
                var embeddedYear = TryExtractEmbeddedDoiYear(normDoi);
                if (embeddedYear.HasValue && Math.Abs(embeddedYear.Value - year.Value) >= 2)
                {
                    issues.Add(new("doi", "DOI_YEAR_MISMATCH",
                        $"DOI \"{normDoi}\" embeds year {embeddedYear.Value}, which conflicts with publication year {year.Value}. Verify that this DOI belongs to this publication.",
                        "INVALID"));
                }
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

    /// <summary>
    /// Deterministic publication-identity and DOI validator. Detects:
    /// 1. Valid DOI resolving to an unrelated publication (title/author/year mismatch) — even when unique in the workspace.
    /// 2. Exchanged / cross-assigned DOIs between two different publications in the same workspace.
    /// 3. Duplicate DOIs assigned to distinct publications.
    /// 4. DOI embedded year or venue contradictions against the publication's own metadata or PDF front matter.
    /// Distinguishes unverified offline records from confirmed identity mismatches; never auto-swaps DOIs.
    /// </summary>
    public PublicationDoiIdentityValidationDto ValidatePublicationDoiIdentity(
        BibliographicIdentitySnapshot record,
        BibliographicIdentitySnapshot? resolvedDoiRegistryMetadata = null,
        BibliographicIdentitySnapshot? pdfFrontMatterMetadata = null,
        IReadOnlyList<BibliographicIdentitySnapshot>? otherWorkspaceRecords = null)
    {
        var issues = new List<string>();
        var normDoi = AcademicSource.NormalizeDoi(record.Doi);
        if (string.IsNullOrWhiteSpace(normDoi))
        {
            return new PublicationDoiIdentityValidationDto(
                PublicationDoiValidationStatus.NoDoi,
                IsIdentityConflict: false,
                IsExchangedDoiSuspected: false,
                issues);
        }

        if (Regex.IsMatch(record.Doi ?? string.Empty, @"doi\.org/.*doi\.org/|10\.\d{4,9}/10\.\d{4,9}/", RegexOptions.IgnoreCase)
            || !Regex.IsMatch(normDoi, @"^10\.\d{4,9}/\S+$"))
        {
            issues.Add($"Stored DOI \"{record.Doi}\" has an invalid or duplicated format.");
            return new PublicationDoiIdentityValidationDto(
                PublicationDoiValidationStatus.ConfirmedMismatch,
                IsIdentityConflict: true,
                IsExchangedDoiSuspected: false,
                issues);
        }

        var confirmedMismatch = false;
        var suspectedMismatch = false;
        var exchangedSuspected = false;

        // 1. Check DOI against resolved registry metadata (catches unique incorrect DOIs & valid DOIs for unrelated papers!)
        if (resolvedDoiRegistryMetadata is not null)
        {
            var cmp = Compare(record, resolvedDoiRegistryMetadata);
            if (cmp.Relationship == PublicationIdentityRelationship.DifferentPublication)
            {
                confirmedMismatch = true;
                issues.Add($"DOI \"{normDoi}\" resolves to a different publication (\"{resolvedDoiRegistryMetadata.Title}\", {resolvedDoiRegistryMetadata.PublicationYear?.ToString() ?? "n.d."}): {cmp.Explanation}");
            }
            else if (cmp.TitleSimilarity < 0.45 && !string.IsNullOrWhiteSpace(record.Title) && !string.IsNullOrWhiteSpace(resolvedDoiRegistryMetadata.Title))
            {
                confirmedMismatch = true;
                issues.Add($"DOI \"{normDoi}\" resolves to an unrelated title (\"{resolvedDoiRegistryMetadata.Title}\"; title similarity {cmp.TitleSimilarity:P0}).");
            }
        }

        // 2. Check DOI against original PDF front-matter DOI if available
        if (pdfFrontMatterMetadata is not null && !string.IsNullOrWhiteSpace(pdfFrontMatterMetadata.Doi))
        {
            var pdfDoi = AcademicSource.NormalizeDoi(pdfFrontMatterMetadata.Doi);
            if (!string.IsNullOrWhiteSpace(pdfDoi) && !string.Equals(pdfDoi, normDoi, StringComparison.OrdinalIgnoreCase))
            {
                confirmedMismatch = true;
                issues.Add($"Stored DOI \"{normDoi}\" contradicts the DOI printed on the PDF front matter (\"{pdfDoi}\").");
            }
        }

        // 3. Deterministic offline check: DOI-embedded year vs record year (e.g., 10.14569/IJACSA.2014.050310 on a 2024 paper)
        var embeddedYear = TryExtractEmbeddedDoiYear(normDoi);
        if (embeddedYear.HasValue && record.PublicationYear.HasValue && Math.Abs(embeddedYear.Value - record.PublicationYear.Value) >= 2)
        {
            suspectedMismatch = true;
            issues.Add($"DOI \"{normDoi}\" embeds year {embeddedYear.Value}, which conflicts with publication year {record.PublicationYear.Value}.");
        }

        // 4. Cross-check against sibling records in the workspace for duplicate DOIs AND exchanged DOIs!
        if (otherWorkspaceRecords is { Count: > 0 })
        {
            foreach (var other in otherWorkspaceRecords)
            {
                var otherDoi = AcademicSource.NormalizeDoi(other.Doi);
                if (string.IsNullOrWhiteSpace(otherDoi)) continue;

                // 4a. Same DOI assigned to two distinct publications
                if (string.Equals(normDoi, otherDoi, StringComparison.OrdinalIgnoreCase))
                {
                    var cmp = Compare(record, other);
                    if (cmp.TitleSimilarity < 0.60 || (record.PublicationYear.HasValue && other.PublicationYear.HasValue && Math.Abs(record.PublicationYear.Value - other.PublicationYear.Value) >= 2))
                    {
                        confirmedMismatch = true;
                        issues.Add($"DOI \"{normDoi}\" is also assigned to a different publication in this workspace (\"{other.Title}\", {other.PublicationYear?.ToString() ?? "n.d."}).");
                    }
                }
                else
                {
                    // 4b. Exchanged DOI detection: this record's DOI fits `other`'s year/venue while `other`'s DOI fits `record`'s year/venue!
                    var thisDoiMatchesOther = DoesDoiFitPublicationHeuristically(normDoi, other) && !DoesDoiFitPublicationHeuristically(normDoi, record);
                    var otherDoiMatchesThis = DoesDoiFitPublicationHeuristically(otherDoi, record) && !DoesDoiFitPublicationHeuristically(otherDoi, other);
                    if (thisDoiMatchesOther && otherDoiMatchesThis)
                    {
                        confirmedMismatch = true;
                        exchangedSuspected = true;
                        issues.Add($"Possible exchanged DOI detected between \"{record.Title}\" (currently \"{normDoi}\") and \"{other.Title}\" (currently \"{otherDoi}\"). Review both records before applying corrections.");
                    }
                    else if (thisDoiMatchesOther && suspectedMismatch)
                    {
                        exchangedSuspected = true;
                        issues.Add($"Stored DOI \"{normDoi}\" appears to match sibling publication \"{other.Title}\" ({other.PublicationYear?.ToString() ?? "n.d."}) rather than \"{record.Title}\".");
                    }
                }
            }
        }

        if (confirmedMismatch)
        {
            return new PublicationDoiIdentityValidationDto(
                PublicationDoiValidationStatus.ConfirmedMismatch,
                IsIdentityConflict: true,
                IsExchangedDoiSuspected: exchangedSuspected,
                issues);
        }

        if (suspectedMismatch)
        {
            return new PublicationDoiIdentityValidationDto(
                PublicationDoiValidationStatus.SuspectedMismatch,
                IsIdentityConflict: true,
                IsExchangedDoiSuspected: exchangedSuspected,
                issues);
        }

        return new PublicationDoiIdentityValidationDto(
            resolvedDoiRegistryMetadata is not null ? PublicationDoiValidationStatus.VerifiedMatch : PublicationDoiValidationStatus.UnverifiedOffline,
            IsIdentityConflict: false,
            IsExchangedDoiSuspected: false,
            issues);
    }

    private static int? TryExtractEmbeddedDoiYear(string normalizedDoi)
    {
        var m = Regex.Match(normalizedDoi, @"(?:^|[./_\-])(?<yr>(?:19[89]\d|20[0-3]\d))(?:[./_\-]|$)");
        if (m.Success && int.TryParse(m.Groups["yr"].Value, out var yr) && yr >= 1980 && yr <= DateTime.UtcNow.Year + 1)
        {
            return yr;
        }
        return null;
    }

    private static bool DoesDoiFitPublicationHeuristically(string normalizedDoi, BibliographicIdentitySnapshot pub)
    {
        var score = 0;
        var embeddedYear = TryExtractEmbeddedDoiYear(normalizedDoi);
        if (embeddedYear.HasValue && pub.PublicationYear.HasValue)
        {
            if (Math.Abs(embeddedYear.Value - pub.PublicationYear.Value) <= 1) score += 2;
            else score -= 2;
        }

        if (!string.IsNullOrWhiteSpace(pub.JournalOrConference))
        {
            var doiLower = normalizedDoi.ToLowerInvariant();
            var venueTokens = Tokenize(pub.JournalOrConference).Where(t => !VenueStopWords.Contains(t) && t.Length >= 4).ToList();
            if (venueTokens.Any(t => doiLower.Contains(t, StringComparison.OrdinalIgnoreCase)))
            {
                score += 2;
            }
            // Check journal acronym (e.g., "International Journal of Advanced Computer Science and Applications" -> "ijacsa")
            var acronym = string.Concat(pub.JournalOrConference
                .Split([' ', '-', ':', ','], StringSplitOptions.RemoveEmptyEntries)
                .Where(w => !string.Equals(w, "and", StringComparison.OrdinalIgnoreCase) && !string.Equals(w, "the", StringComparison.OrdinalIgnoreCase))
                .Select(w => char.ToLowerInvariant(w[0])));
            if (acronym.Length >= 4 && doiLower.Contains(acronym, StringComparison.OrdinalIgnoreCase))
            {
                score += 2;
            }
        }

        return score > 0;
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
