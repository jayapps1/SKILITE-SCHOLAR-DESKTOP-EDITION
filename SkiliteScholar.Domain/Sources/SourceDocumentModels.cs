namespace SkiliteScholar.Domain.Sources;

public sealed class SourceAttachment
{
    public Guid Id { get; set; }
    public Guid AcademicSourceId { get; set; }
    public Guid SourceRevisionId { get; set; }
    public string OriginalFileName { get; set; } = string.Empty;
    public string StoredFileName { get; set; } = string.Empty;
    public string FileExtension { get; set; } = string.Empty;
    public string MimeType { get; set; } = "application/octet-stream";
    public long SizeBytes { get; set; }
    public string ContentHash { get; set; } = string.Empty;
    public bool IsCurrent { get; set; } = true;
    public DateTime UploadedUtc { get; set; }
}

public sealed class SourceRevision
{
    public Guid Id { get; set; }
    public Guid AcademicSourceId { get; set; }
    public int RevisionNumber { get; set; }
    public string ContentHash { get; set; } = string.Empty;
    public string OriginalFileName { get; set; } = string.Empty;
    public string StoredFileName { get; set; } = string.Empty;
    public string? ChangeSummary { get; set; }
    public DateTime CreatedUtc { get; set; }
}

public sealed class ExtractedDocument
{
    public Guid Id { get; set; }
    public Guid AcademicSourceId { get; set; }
    public Guid SourceRevisionId { get; set; }
    public string ExtractorName { get; set; } = string.Empty;
    public string FullText { get; set; } = string.Empty;
    public int PageCount { get; set; }
    public int CharacterCount { get; set; }
    public int EstimatedTokenCount { get; set; }
    public bool HasReadableText { get; set; }
    public string? StructureSummaryJson { get; set; }
    public string? WarningsSummary { get; set; }
    public bool IsCurrent { get; set; } = true;
    public DateTime ExtractedUtc { get; set; }
}

public sealed class DocumentChunk
{
    public Guid Id { get; set; }
    public Guid AcademicSourceId { get; set; }
    public Guid SourceRevisionId { get; set; }
    public int ChunkOrder { get; set; }
    public string Text { get; set; } = string.Empty;
    public int? PageNumber { get; set; }
    public string LocationLabel { get; set; } = string.Empty;
    public string? RelevantHeading { get; set; }
    public string ContentHash { get; set; } = string.Empty;
    public int EstimatedTokenCount { get; set; }
    public string ChunkingConfigVersion { get; set; } = DocumentChunkingEngine.DefaultConfigVersion;
    public bool IsCurrent { get; set; } = true;
}
