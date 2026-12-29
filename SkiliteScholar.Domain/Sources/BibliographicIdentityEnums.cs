namespace SkiliteScholar.Domain.Sources;

/// <summary>
/// Independent citation-readiness classification separated from research/RAG readiness.
/// Mirrors the Java reference system's ReferenceMetadataStatus without conflating completeness with verification.
/// </summary>
public enum CitationReadinessStatus
{
    Incomplete = 0,
    NeedsReview = 1,
    Invalid = 2,
    Resolved = 3,
    Verified = 4
}

/// <summary>
/// Publication identity comparison outcome between two bibliographic records or a paper and an existing reference.
/// </summary>
public enum PublicationIdentityRelationship
{
    SamePublication = 0,
    ProbableMatch = 1,
    AmbiguousMatch = 2,
    DifferentPublication = 3
}

/// <summary>
/// Tracks where a DOI candidate was discovered inside a document so DOIs from References/Bibliography
/// are never blindly assigned as the uploaded paper's own identifier.
/// </summary>
public enum DoiCandidateLocation
{
    EmbeddedMetadata = 0,
    LabelledFrontMatter = 1,
    MainBodyText = 2,
    ReferencesOrBibliography = 3
}

/// <summary>
/// Field-level metadata provenance hierarchy used to protect stronger or researcher-confirmed values
/// from being overwritten by weaker PDF/DOCX extraction signals.
/// </summary>
public enum MetadataFieldOrigin
{
    UnverifiedInference = 0,
    EmbeddedDocumentMetadata = 1,
    ExtractedFrontMatter = 2,
    ImportedBibTex = 3,
    ImportedRis = 4,
    ImportedEndNote = 5,
    ScholarlyProvider = 6,
    ResearcherConfirmed = 7,
    PublisherMetadata = 8,
    ResearcherApprovedVerified = 9,
    AiSuggested = 10
}
