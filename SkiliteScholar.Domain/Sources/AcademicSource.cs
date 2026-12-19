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
