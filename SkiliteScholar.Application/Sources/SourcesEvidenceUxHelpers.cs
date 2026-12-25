using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using SkiliteScholar.Domain.Sources;

namespace SkiliteScholar.Application.Sources;

/// <summary>
/// Presentation-layer formatting, smart category inference, and clean document-reader helpers
/// for the Phase 7B Sources &amp; Evidence UI/UX refinement.
/// Pure and deterministic so every helper can be shared and covered by automated tests.
/// </summary>
public static partial class SourcesEvidenceUxHelpers
{
    public sealed record DisplayOption<T>(T Value, string Label)
    {
        public override string ToString() => Label;
    }

    public sealed record ReaderPage(int PageNumber, string Label, string Content);

    public static IReadOnlyList<DisplayOption<string>> CreateSourceSortOptions() =>
    [
        new("UpdatedDesc", "Recently Updated"),
        new("TitleAsc", "Title (A–Z)"),
        new("YearDesc", "Newest Publication Year"),
        new("YearAsc", "Oldest Publication Year"),
        new("CreatedDesc", "Recently Added")
    ];

    public static IReadOnlyList<DisplayOption<AcademicSourceType?>> CreateSourceTypeFilterOptions()
    {
        var list = new List<DisplayOption<AcademicSourceType?>>
        {
            new(null, "All Source Types")
        };
        foreach (var value in Enum.GetValues<AcademicSourceType>())
        {
            list.Add(new(value, FormatSourceType(value)));
        }
        return list;
    }

    public static IReadOnlyList<DisplayOption<ProjectEvidenceCategory?>> CreateEvidenceCategoryFilterOptions()
    {
        var list = new List<DisplayOption<ProjectEvidenceCategory?>>
        {
            new(null, "All Categories")
        };
        foreach (var value in Enum.GetValues<ProjectEvidenceCategory>())
        {
            list.Add(new(value, FormatEvidenceCategory(value)));
        }
        return list;
    }

    public static IReadOnlyList<DisplayOption<ProjectEvidenceCategory>> CreateEvidenceCategoryOptions() =>
        Enum.GetValues<ProjectEvidenceCategory>()
            .Select(v => new DisplayOption<ProjectEvidenceCategory>(v, FormatEvidenceCategory(v)))
            .ToList();

    public static string FormatSourceType(AcademicSourceType type) => type switch
    {
        AcademicSourceType.JournalArticle => "Journal Article",
        AcademicSourceType.Book => "Book",
        AcademicSourceType.BookChapter => "Book Chapter",
        AcademicSourceType.ConferencePaper => "Conference Paper",
        AcademicSourceType.Thesis => "Thesis",
        AcademicSourceType.Dissertation => "Dissertation",
        AcademicSourceType.TechnicalReport => "Technical Report",
        AcademicSourceType.GovernmentReport => "Government Report",
        AcademicSourceType.Website => "Website",
        AcademicSourceType.Other => "Other",
        AcademicSourceType.Standard => "Standard",
        AcademicSourceType.SoftwareDocumentation => "Software Documentation",
        AcademicSourceType.Dataset => "Dataset",
        _ => SplitPascalCase(type.ToString())
    };

    public static string FormatEvidenceCategory(ProjectEvidenceCategory category) => category switch
    {
        ProjectEvidenceCategory.SourceCode => "Source Code",
        ProjectEvidenceCategory.DatabaseSchema => "Database Schema",
        ProjectEvidenceCategory.RequirementsDocument => "Requirements Document",
        ProjectEvidenceCategory.ApplicationScreenshot => "Application Screenshot",
        ProjectEvidenceCategory.SystemDiagram => "System Diagram",
        ProjectEvidenceCategory.TestResult => "Test Result",
        ProjectEvidenceCategory.TechnicalDocumentation => "Technical Documentation",
        ProjectEvidenceCategory.ConfigurationSample => "Configuration Sample",
        ProjectEvidenceCategory.SupervisorFeedback => "Supervisor Feedback",
        ProjectEvidenceCategory.Other => "Other",
        _ => SplitPascalCase(category.ToString())
    };

    public static string FormatProcessingStatus(DocumentProcessingStatus status) => status switch
    {
        DocumentProcessingStatus.MetadataOnly => "Metadata Only",
        DocumentProcessingStatus.Uploaded => "Uploaded",
        DocumentProcessingStatus.Queued => "Queued",
        DocumentProcessingStatus.Processing => "Processing",
        DocumentProcessingStatus.TextExtracted => "Text Extracted",
        DocumentProcessingStatus.ProcessingFailed => "Extraction Failed",
        DocumentProcessingStatus.TextUnavailable => "Text Unavailable",
        DocumentProcessingStatus.ReadyForEmbedding => "Full Text Ready",
        _ => SplitPascalCase(status.ToString())
    };

    public static string FormatSemanticStatus(SemanticIndexingStatus status) => status switch
    {
        SemanticIndexingStatus.NotIndexed => "Not Indexed",
        SemanticIndexingStatus.Stale => "Reindex Needed",
        SemanticIndexingStatus.Indexed => "Indexed",
        _ => SplitPascalCase(status.ToString())
    };

    public static string FormatVerificationStatus(EvidenceVerificationStatus status) => status switch
    {
        EvidenceVerificationStatus.Unverified => "Unverified",
        EvidenceVerificationStatus.Verified => "Verified",
        EvidenceVerificationStatus.NeedsReview => "Needs Review",
        _ => SplitPascalCase(status.ToString())
    };

    /// <summary>
    /// Infers an appropriate Project Evidence category from the uploaded file's extension so that
    /// PDFs, screenshots, schemas, and test results are never silently misclassified as Source Code.
    /// </summary>
    public static ProjectEvidenceCategory InferEvidenceCategory(string? filePath)
    {
        var ext = Path.GetExtension(filePath ?? string.Empty).Trim().ToLowerInvariant();
        return ext switch
        {
            ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" => ProjectEvidenceCategory.ApplicationScreenshot,
            ".svg" or ".drawio" or ".puml" or ".mmd" => ProjectEvidenceCategory.SystemDiagram,
            ".sql" or ".ddl" => ProjectEvidenceCategory.DatabaseSchema,
            ".csv" or ".tsv" or ".trx" => ProjectEvidenceCategory.TestResult,
            ".json" or ".xml" or ".yaml" or ".yml" or ".config" or ".ini" or ".toml" => ProjectEvidenceCategory.ConfigurationSample,
            ".cs" or ".java" or ".py" or ".js" or ".ts" or ".tsx" or ".jsx" or ".cpp" or ".c" or ".h" or ".go" or ".rs" or ".rb" or ".php" or ".html" or ".css" or ".xaml" => ProjectEvidenceCategory.SourceCode,
            ".pdf" or ".docx" or ".doc" or ".md" or ".txt" => ProjectEvidenceCategory.TechnicalDocumentation,
            _ => ProjectEvidenceCategory.Other
        };
    }

    /// <summary>
    /// Returns true if a Project Evidence file has a document extension supported by the Academic Source Library
    /// and can therefore be safely promoted/imported as an Academic Source.
    /// </summary>
    public static bool IsPromotableToAcademicSource(string? fileExtension)
    {
        var ext = (fileExtension ?? string.Empty).Trim().ToLowerInvariant();
        if (!ext.StartsWith('.') && ext.Length > 0) ext = "." + ext;
        return ext is ".pdf" or ".docx" or ".txt" or ".md";
    }

    /// <summary>
    /// Formats a concise, readable APA-style citation preview for the read-only source overview panel.
    /// </summary>
    public static string FormatCitationPreview(AcademicSourceDetailDto detail)
    {
        var authors = detail.Authors.Count > 0
            ? string.Join(", ", detail.Authors.OrderBy(a => a.DisplayOrder).Select(a => a.DisplayName))
            : "Unknown Author";
        var year = detail.PublicationYear?.ToString() ?? "n.d.";
        var sb = new StringBuilder();
        sb.Append($"{authors} ({year}). {detail.Title.TrimEnd('.')}.");

        if (!string.IsNullOrWhiteSpace(detail.JournalOrConference))
        {
            sb.Append($" {detail.JournalOrConference.Trim().TrimEnd('.')}");
            if (!string.IsNullOrWhiteSpace(detail.Volume))
            {
                sb.Append($", {detail.Volume.Trim()}");
                if (!string.IsNullOrWhiteSpace(detail.Issue))
                {
                    sb.Append($"({detail.Issue.Trim()})");
                }
            }
            if (!string.IsNullOrWhiteSpace(detail.PageRange))
            {
                sb.Append($", {detail.PageRange.Trim()}");
            }
            sb.Append('.');
        }
        else if (!string.IsNullOrWhiteSpace(detail.Publisher))
        {
            sb.Append($" {detail.Publisher.Trim().TrimEnd('.')}.");
        }

        if (!string.IsNullOrWhiteSpace(detail.Doi))
        {
            var doi = detail.Doi.Trim();
            sb.Append(doi.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? $" {doi}"
                : $" https://doi.org/{doi}");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Cleans raw document extraction output for comfortable reading when raw diagnostics mode is off.
    /// Strips noisy [Page N] / [Line N] / --- Page N --- extraction markers and excessive blank lines.
    /// </summary>
    public static string FormatCleanReaderText(string? rawText, bool showRawDiagnostics)
    {
        if (string.IsNullOrWhiteSpace(rawText)) return string.Empty;
        if (showRawDiagnostics) return rawText;

        var normalized = rawText.Replace("\r\n", "\n").Replace('\r', '\n');
        normalized = RawExtractionMarkerRegex().Replace(normalized, string.Empty);
        normalized = LineNumberPrefixRegex().Replace(normalized, string.Empty);
        normalized = ExcessiveBlankLinesRegex().Replace(normalized, "\n\n");
        return normalized.Trim();
    }

    /// <summary>
    /// Splits extracted document text into clean navigable pages using location offsets when available,
    /// or paragraph-aware ~2,600-character reading pages as a fallback.
    /// </summary>
    public static IReadOnlyList<ReaderPage> BuildReaderPages(
        string? fullText,
        IReadOnlyList<DocumentLocationEntry>? locations,
        bool showRawDiagnostics)
    {
        if (string.IsNullOrWhiteSpace(fullText))
        {
            return [];
        }

        var pageMarkers = locations?
            .Where(l => l.PageNumber.HasValue && l.CharacterOffset >= 0 && l.CharacterOffset < fullText.Length)
            .OrderBy(l => l.CharacterOffset)
            .GroupBy(l => l.PageNumber!.Value)
            .Select(g => g.First())
            .ToList() ?? [];

        if (pageMarkers.Count >= 2)
        {
            var pages = new List<ReaderPage>(pageMarkers.Count);
            for (var i = 0; i < pageMarkers.Count; i++)
            {
                var start = pageMarkers[i].CharacterOffset;
                var end = i + 1 < pageMarkers.Count ? pageMarkers[i + 1].CharacterOffset : fullText.Length;
                if (end <= start) continue;
                var slice = fullText[start..end];
                var content = FormatCleanReaderText(slice, showRawDiagnostics);
                if (string.IsNullOrWhiteSpace(content)) content = "(No readable text on this page.)";
                var num = pageMarkers[i].PageNumber ?? (pages.Count + 1);
                pages.Add(new ReaderPage(num, $"Page {num}", content));
            }
            if (pages.Count > 0) return pages;
        }

        // Fallback: split clean text into paragraph-aware reading pages (~2,600 chars each).
        var cleaned = FormatCleanReaderText(fullText, showRawDiagnostics);
        if (string.IsNullOrWhiteSpace(cleaned)) return [];

        const int targetCharsPerPage = 2600;
        if (cleaned.Length <= targetCharsPerPage)
        {
            return [new ReaderPage(1, "Page 1", cleaned)];
        }

        var paragraphs = cleaned.Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        var fallbackPages = new List<ReaderPage>();
        var current = new StringBuilder();
        var pageIndex = 1;

        foreach (var para in paragraphs)
        {
            if (current.Length > 0 && current.Length + para.Length + 2 > targetCharsPerPage)
            {
                fallbackPages.Add(new ReaderPage(pageIndex, $"Page {pageIndex}", current.ToString().Trim()));
                pageIndex++;
                current.Clear();
            }

            if (current.Length > 0) current.Append("\n\n");
            current.Append(para);
        }

        if (current.Length > 0)
        {
            fallbackPages.Add(new ReaderPage(pageIndex, $"Page {pageIndex}", current.ToString().Trim()));
        }

        return fallbackPages;
    }

    private static string SplitPascalCase(string value) =>
        PascalCaseBoundaryRegex().Replace(value, " $1");

    [GeneratedRegex(@"(?m)^\s*(?:---\s*Page\s+\d+\s*---|\[Page\s+\d+\]|===\s*Page\s+\d+\s*===)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex RawExtractionMarkerRegex();

    [GeneratedRegex(@"(?m)^\s*\[\s*Line\s+\d+\s*\]\s*", RegexOptions.IgnoreCase)]
    private static partial Regex LineNumberPrefixRegex();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ExcessiveBlankLinesRegex();

    [GeneratedRegex(@"(?<!^)([A-Z])")]
    private static partial Regex PascalCaseBoundaryRegex();
}
