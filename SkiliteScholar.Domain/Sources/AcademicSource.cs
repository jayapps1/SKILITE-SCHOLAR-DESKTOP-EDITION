using System.Text.RegularExpressions;

namespace SkiliteScholar.Domain.Sources;

public sealed partial class AcademicSource
{
    public const int MaxTitleLength = 500;
    public const int MaxShortFieldLength = 250;
    public const int MaxAbstractLength = 12000;
    public const int MaxNotesLength = 12000;

    [GeneratedRegex(@"[^\p{L}\p{N}]+", RegexOptions.Compiled)]
    private static partial Regex NonAlphanumericRegex();

    public Guid Id { get; set; }
    public Guid WorkspaceId { get; set; }

    public string Title { get; set; } = string.Empty;
    public string NormalizedTitle { get; set; } = string.Empty;
    public int? PublicationYear { get; set; }
    public string? PublicationDate { get; set; }
    public AcademicSourceType SourceType { get; set; } = AcademicSourceType.JournalArticle;

    public string? JournalOrConference { get; set; }
    public string? Publisher { get; set; }
    public string? Edition { get; set; }
    public string? Volume { get; set; }
    public string? Issue { get; set; }
    public string? PageRange { get; set; }
    public string? ArticleNumber { get; set; }
    public string? Doi { get; set; }
    public string? NormalizedDoi { get; set; }
    public string? Isbn { get; set; }
    public string? NormalizedIsbn { get; set; }
    public string? Issn { get; set; }
    public string? Url { get; set; }
    public string? Abstract { get; set; }
    public string? Keywords { get; set; }
    public string? Language { get; set; }
    public string? Institution { get; set; }
    public string? AccessDate { get; set; }
    public string? UserNotes { get; set; }

    public MetadataProvenance MetadataProvenance { get; set; } = MetadataProvenance.Manual;
    public EvidenceVerificationStatus VerificationStatus { get; set; } = EvidenceVerificationStatus.Unverified;
    public CitationReadinessStatus CitationReadinessStatus { get; set; } = CitationReadinessStatus.Incomplete;
    public DocumentProcessingStatus ProcessingStatus { get; set; } = DocumentProcessingStatus.MetadataOnly;
    public string? ProcessingError { get; set; }
    public SemanticIndexingStatus SemanticIndexingStatus { get; set; } = SemanticIndexingStatus.NotIndexed;
    public SourceLifecycleStatus LifecycleStatus { get; set; } = SourceLifecycleStatus.Active;

    /// <summary>JSON dictionary mapping field name -> MetadataFieldOrigin to protect confirmed/stronger metadata.</summary>
    public string FieldProvenanceJson { get; set; } = "{}";

    /// <summary>JSON array of normalized DOIs explicitly rejected/removed by the researcher so rescanning never restores them.</summary>
    public string RejectedDoisJson { get; set; } = "[]";

    /// <summary>Stable workspace-scoped citation key (e.g. mensah2024attendance).</summary>
    public string? CitationKey { get; set; }

    /// <summary>Whether this source is eligible for Research Design / RAG AI retrieval.</summary>
    public bool GroundsResearchDesign { get; set; } = true;

    /// <summary>Whether this reference is active for Report Citations and bibliography generation.</summary>
    public bool ActiveInReportCitations { get; set; } = true;

    /// <summary>Researcher-assigned relevance triage status for this workspace.</summary>
    public ReferenceRelevanceStatus RelevanceStatus { get; set; } = ReferenceRelevanceStatus.Unreviewed;

    public Guid? CurrentRevisionId { get; set; }
    public bool IsCitedInDocuments { get; set; }

    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public int ConcurrencyVersion { get; set; } = 1;

    public List<AcademicAuthor> Authors { get; set; } = [];
    public List<SourceAttachment> Attachments { get; set; } = [];
    public List<SourceRevision> Revisions { get; set; } = [];
    public List<ExtractedDocument> ExtractedDocuments { get; set; } = [];
    public List<DocumentChunk> Chunks { get; set; } = [];
    public List<ResearchNote> Notes { get; set; } = [];
    public List<SourceTag> Tags { get; set; } = [];

    public static string NormalizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return string.Empty;
        return NonAlphanumericRegex().Replace(title.Trim().ToLowerInvariant(), " ").Trim();
    }

    public static string? NormalizeDoi(string? doi)
    {
        if (string.IsNullOrWhiteSpace(doi)) return null;
        var clean = doi.Trim();
        foreach (var prefix in new[] { "https://doi.org/", "http://doi.org/", "https://dx.doi.org/", "http://dx.doi.org/", "doi:" })
        {
            if (clean.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                clean = clean[prefix.Length..].Trim();
            }
        }

        return string.IsNullOrWhiteSpace(clean) ? null : clean.ToLowerInvariant();
    }

    public static string? NormalizeIsbn(string? isbn)
    {
        if (string.IsNullOrWhiteSpace(isbn)) return null;
        var digits = new string(isbn.Where(c => char.IsDigit(c) || c is 'X' or 'x').ToArray()).ToUpperInvariant();
        return string.IsNullOrWhiteSpace(digits) ? null : digits;
    }

    /// <summary>
    /// Validates ISBN-10 (mod-11 checksum) or ISBN-13 (978/979 prefix + mod-10 checksum)
    /// to reject arbitrary 10–13 digit grant/phone/ORCID numbers extracted from PDFs.
    /// </summary>
    public static bool IsValidIsbn(string? isbn)
    {
        var digits = NormalizeIsbn(isbn);
        if (string.IsNullOrWhiteSpace(digits)) return false;

        if (digits.Length == 10)
        {
            var sum = 0;
            for (var i = 0; i < 10; i++)
            {
                var c = digits[i];
                int val;
                if (c == 'X')
                {
                    if (i != 9) return false;
                    val = 10;
                }
                else if (char.IsDigit(c))
                {
                    val = c - '0';
                }
                else
                {
                    return false;
                }
                sum += val * (10 - i);
            }
            return sum % 11 == 0;
        }

        if (digits.Length == 13 && (digits.StartsWith("978", StringComparison.Ordinal) || digits.StartsWith("979", StringComparison.Ordinal)))
        {
            var sum = 0;
            for (var i = 0; i < 13; i++)
            {
                if (!char.IsDigit(digits[i])) return false;
                var val = digits[i] - '0';
                sum += (i % 2 == 0) ? val : val * 3;
            }
            return sum % 10 == 0;
        }

        return false;
    }
}

public sealed class AcademicAuthor
{
    public Guid Id { get; set; }
    public Guid AcademicSourceId { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string? FamilyName { get; set; }
    public string? GivenName { get; set; }
    public bool IsOrganization { get; set; }
    public bool IsEditor { get; set; }
    public int DisplayOrder { get; set; }
}

public sealed class SourceTag
{
    public Guid Id { get; set; }
    public Guid AcademicSourceId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string NormalizedName { get; set; } = string.Empty;

    public static string NormalizeTag(string tag) => tag.Trim().ToLowerInvariant();
}
