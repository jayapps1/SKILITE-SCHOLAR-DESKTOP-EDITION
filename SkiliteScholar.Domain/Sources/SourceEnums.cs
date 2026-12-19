namespace SkiliteScholar.Domain.Sources;

public enum AcademicSourceType
{
    JournalArticle = 0,
    Book = 1,
    BookChapter = 2,
    ConferencePaper = 3,
    Thesis = 4,
    Dissertation = 5,
    TechnicalReport = 6,
    GovernmentReport = 7,
    Website = 8,
    Other = 9,
    Standard = 10,
    SoftwareDocumentation = 11,
    Dataset = 12
}

public enum MetadataProvenance
{
    Manual = 0,
    InferredFromDocument = 1,
    ImportedBibTeX = 2,
    ImportedRis = 3,
    Verified = 4,
    ImportedEndNote = 5,
    ImportedJson = 6,
    EnrichedScholarly = 7
}

public enum DocumentProcessingStatus
{
    MetadataOnly = 0,
    Uploaded = 1,
    Queued = 2,
    Processing = 3,
    TextExtracted = 4,
    ProcessingFailed = 5,
    TextUnavailable = 6,
    ReadyForEmbedding = 7
}

/// <summary>
/// Kept strictly separate from text extraction status. Embeddings are not generated in Phase 5.
/// </summary>
public enum SemanticIndexingStatus
{
    NotIndexed = 0,
    Stale = 1,
    Indexed = 2
}

public enum SourceLifecycleStatus
{
    Active = 0,
    Archived = 1
}

public enum ResearchNoteKind
{
    Commentary = 0,
    DirectQuotation = 1
}

public enum ProjectEvidenceCategory
{
    SourceCode = 0,
    DatabaseSchema = 1,
    RequirementsDocument = 2,
    ApplicationScreenshot = 3,
    SystemDiagram = 4,
    TestResult = 5,
    TechnicalDocumentation = 6,
    ConfigurationSample = 7,
    SupervisorFeedback = 8,
    Other = 9
}

public enum EvidenceVerificationStatus
{
    Unverified = 0,
    Verified = 1,
    NeedsReview = 2
}
