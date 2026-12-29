using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Domain.Sources;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using UglyToad.PdfPig.Exceptions;

namespace SkiliteScholar.Infrastructure.Sources;

/// <summary>
/// Extracts readable text, document locations (PDF page numbers, DOCX/Markdown headings),
/// and basic inferred metadata from PDF, DOCX, TXT, and Markdown files completely offline.
/// Treats all imported files as untrusted data and never executes macros or embedded scripts.
/// </summary>
public sealed partial class DocumentTextExtractor(ILogger<DocumentTextExtractor> logger) : IDocumentTextExtractor
{
    public const long MaxSupportedFileBytes = 100L * 1024 * 1024; // 100 MB
    private const long MaxDocxUncompressedBytes = 120L * 1024 * 1024;
    private const int MaxDocxZipEntries = 1000;

    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".docx", ".txt", ".md"
    };

    [GeneratedRegex(@"^(#{1,6})\s+(.+)$", RegexOptions.Compiled)]
    private static partial Regex MarkdownHeadingRegex();

    public bool CanHandleExtension(string extension) => SupportedExtensions.Contains(extension);

    public Task<DocumentExtractionResult> ExtractAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return Fail("The document file could not be found on disk.");
            }

            var info = new FileInfo(filePath);
            if (info.Length == 0)
            {
                return Fail("The selected document file is empty.");
            }

            if (info.Length > MaxSupportedFileBytes)
            {
                return Fail($"The document exceeds the {MaxSupportedFileBytes / (1024 * 1024)} MB safety limit.");
            }

            var ext = info.Extension.ToLowerInvariant();
            return ext switch
            {
                ".pdf" => ExtractPdf(filePath, cancellationToken),
                ".docx" => ExtractDocx(filePath, cancellationToken),
                ".txt" or ".md" => ExtractPlainText(filePath, ext == ".md", cancellationToken),
                _ => Fail($"Unsupported academic document format \"{ext}\". Supported formats: PDF, DOCX, TXT, Markdown.")
            };
        }, cancellationToken);
    }

    private DocumentExtractionResult ExtractPdf(string filePath, CancellationToken cancellationToken)
    {
        var warnings = new List<string>();
        try
        {
            // Verify PDF header signature before invoking PdfPig.
            Span<byte> header = stackalloc byte[5];
            using (var fs = File.OpenRead(filePath))
            {
                var read = fs.Read(header);
                if (read < 4 || header[0] != '%' || header[1] != 'P' || header[2] != 'D' || header[3] != 'F')
                {
                    return Fail("The selected file is not a valid PDF document.");
                }
            }

            using var document = PdfDocument.Open(filePath);
            var pageCount = document.NumberOfPages;
            var segments = new List<ExtractedTextSegment>();
            var locations = new List<DocumentLocationEntry>();
            var fullBuilder = new StringBuilder();
            var emptyPages = 0;

            for (var pageNumber = 1; pageNumber <= pageCount; pageNumber++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = document.GetPage(pageNumber);

                // ContentOrderTextExtractor handles multi-column layouts more reliably than raw letter order.
                string pageText;
                try
                {
                    pageText = ContentOrderTextExtractor.GetText(page) ?? string.Empty;
                }
                catch
                {
                    pageText = page.Text ?? string.Empty;
                }

                pageText = NormalizeExtractedText(pageText);
                if (string.IsNullOrWhiteSpace(pageText))
                {
                    emptyPages++;
                    continue;
                }

                var label = $"Page {pageNumber}";
                locations.Add(new DocumentLocationEntry(label, pageNumber, null, fullBuilder.Length));

                if (fullBuilder.Length > 0)
                {
                    fullBuilder.Append("\n\n");
                }

                fullBuilder.Append($"--- {label} ---\n");
                fullBuilder.Append(pageText);

                segments.Add(new ExtractedTextSegment(pageText, pageNumber, label, null));
            }

            var metaHelper = new BibliographicMetadataExtractor();
            var inferredTitle = CleanMeta(document.Information?.Title);
            var rawEmbeddedAuthor = CleanMeta(document.Information?.Author);
            var inferredAuthor = metaHelper.IsSuspiciousAuthorValue(rawEmbeddedAuthor) ? null : rawEmbeddedAuthor;
            // Never convert a PDF CreationDate directly into the publication year.
            int? inferredYear = null;

            if (segments.Count == 0)
            {
                warnings.Add(
                    "No machine-readable text was found in this PDF. It appears to be a scanned or image-only PDF. " +
                    "OCR is not available for scanned PDFs; you can still keep this PDF in your library and attach notes manually.");
                return new DocumentExtractionResult(
                    Succeeded: true,
                    HasReadableText: false,
                    ExtractorName: "PdfPig",
                    FullText: string.Empty,
                    PageCount: pageCount,
                    Segments: [],
                    Locations: [],
                    InferredTitle: inferredTitle,
                    InferredAuthor: inferredAuthor,
                    InferredYear: inferredYear,
                    Warnings: warnings,
                    ErrorMessage: null);
            }

            if (emptyPages > 0)
            {
                warnings.Add($"{emptyPages} of {pageCount} page(s) contained no extractable text (blank or image-only pages).");
            }

            return new DocumentExtractionResult(
                Succeeded: true,
                HasReadableText: true,
                ExtractorName: "PdfPig",
                FullText: fullBuilder.ToString(),
                PageCount: pageCount,
                Segments: segments,
                Locations: locations,
                InferredTitle: inferredTitle,
                InferredAuthor: inferredAuthor,
                InferredYear: inferredYear,
                Warnings: warnings,
                ErrorMessage: null);
        }
        catch (PdfDocumentEncryptedException)
        {
            return Fail("This PDF is password-protected or encrypted and cannot be read. Unlock the PDF before importing.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "PDF text extraction failed for {FileName}", Path.GetFileName(filePath));
            return Fail($"Could not read PDF document: {ex.Message}");
        }
    }

    private DocumentExtractionResult ExtractDocx(string filePath, CancellationToken cancellationToken)
    {
        var warnings = new List<string>();
        try
        {
            // Validate ZIP structure and reject macros/ZIP bombs before opening with OpenXml.
            using (var zip = ZipFile.OpenRead(filePath))
            {
                if (zip.Entries.Count > MaxDocxZipEntries)
                {
                    return Fail("The DOCX archive contains too many entries and was rejected for safety.");
                }

                long totalUncompressed = 0;
                foreach (var entry in zip.Entries)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (entry.FullName.Contains("..", StringComparison.Ordinal))
                    {
                        return Fail("The DOCX archive contains unsafe path entries.");
                    }

                    if (entry.FullName.Contains("vbaProject", StringComparison.OrdinalIgnoreCase))
                    {
                        return Fail("Macro-enabled Word documents are not supported for security reasons.");
                    }

                    totalUncompressed += entry.Length;
                    if (totalUncompressed > MaxDocxUncompressedBytes)
                    {
                        return Fail("The DOCX document expands beyond safe memory limits.");
                    }
                }
            }

            using var doc = WordprocessingDocument.Open(filePath, isEditable: false);
            var body = doc.MainDocumentPart?.Document?.Body;
            if (body is null)
            {
                return Fail("The DOCX file does not contain a readable document body.");
            }

            var styleHeadingNames = BuildDocxHeadingStyleSet(doc.MainDocumentPart);
            var segments = new List<ExtractedTextSegment>();
            var locations = new List<DocumentLocationEntry>();
            var fullBuilder = new StringBuilder();
            var currentBuffer = new StringBuilder();
            string? currentHeading = null;
            var sectionIndex = 0;

            void FlushSegment()
            {
                var txt = currentBuffer.ToString().Trim();
                if (txt.Length == 0) return;

                var location = string.IsNullOrWhiteSpace(currentHeading) ? $"Section {Math.Max(1, sectionIndex)}" : currentHeading;
                segments.Add(new ExtractedTextSegment(txt, PageNumber: null, LocationLabel: location, RelevantHeading: currentHeading));
                currentBuffer.Clear();
            }

            foreach (var child in body.ChildElements)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (child is Paragraph para)
                {
                    var text = NormalizeExtractedText(para.InnerText);
                    if (string.IsNullOrWhiteSpace(text)) continue;

                    var styleId = para.ParagraphProperties?.ParagraphStyleId?.Val?.Value;
                    var hasOutline = para.ParagraphProperties?.OutlineLevel?.Val?.Value is >= 0 and <= 5;
                    var isHeading = hasOutline || (!string.IsNullOrEmpty(styleId) && styleHeadingNames.Contains(styleId));

                    if (isHeading)
                    {
                        FlushSegment();
                        sectionIndex++;
                        currentHeading = text.Length > 140 ? text[..140] : text;
                        locations.Add(new DocumentLocationEntry(currentHeading, PageNumber: null, Heading: currentHeading, CharacterOffset: fullBuilder.Length));
                    }

                    if (fullBuilder.Length > 0) fullBuilder.Append("\n\n");
                    fullBuilder.Append(text);

                    if (currentBuffer.Length > 0) currentBuffer.Append("\n\n");
                    currentBuffer.Append(text);
                }
                else if (child is Table table)
                {
                    var tableText = FormatDocxTable(table);
                    if (!string.IsNullOrWhiteSpace(tableText))
                    {
                        if (fullBuilder.Length > 0) fullBuilder.Append("\n\n");
                        fullBuilder.Append(tableText);

                        if (currentBuffer.Length > 0) currentBuffer.Append("\n\n");
                        currentBuffer.Append(tableText);
                    }
                }
            }

            FlushSegment();

            var props = doc.PackageProperties;
            var inferredTitle = CleanMeta(props.Title);
            var inferredAuthor = CleanMeta(props.Creator);
            // Never use DOCX file CreationDate as publication year (it reflects file save time, not scholarly publication year).
            int? inferredYear = null;

            warnings.Add("DOCX page numbers are intentionally omitted because pagination depends on document rendering.");

            return new DocumentExtractionResult(
                Succeeded: true,
                HasReadableText: segments.Count > 0,
                ExtractorName: "OpenXml",
                FullText: fullBuilder.ToString(),
                PageCount: 0,
                Segments: segments,
                Locations: locations,
                InferredTitle: inferredTitle,
                InferredAuthor: inferredAuthor,
                InferredYear: inferredYear,
                Warnings: warnings,
                ErrorMessage: null);
        }
        catch (InvalidDataException)
        {
            return Fail("The selected DOCX file is corrupted or not a valid Open XML archive.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "DOCX text extraction failed for {FileName}", Path.GetFileName(filePath));
            return Fail($"Could not read DOCX document: {ex.Message}");
        }
    }

    private DocumentExtractionResult ExtractPlainText(string filePath, bool isMarkdown, CancellationToken cancellationToken)
    {
        var warnings = new List<string>();
        try
        {
            var rawBytes = File.ReadAllBytes(filePath);
            cancellationToken.ThrowIfCancellationRequested();

            var content = DecodeTextSafely(rawBytes, warnings);
            content = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

            if (string.IsNullOrWhiteSpace(content))
            {
                return new DocumentExtractionResult(
                    Succeeded: true, HasReadableText: false,
                    ExtractorName: isMarkdown ? "MarkdownText" : "PlainText",
                    FullText: string.Empty, PageCount: 0, Segments: [], Locations: [],
                    InferredTitle: null, InferredAuthor: null, InferredYear: null,
                    Warnings: ["The text file contained no readable characters."], ErrorMessage: null);
            }

            var lines = content.Split('\n');
            var segments = new List<ExtractedTextSegment>();
            var locations = new List<DocumentLocationEntry>();
            var fullBuilder = new StringBuilder();
            var currentBuffer = new StringBuilder();
            string? currentHeading = null;
            string? firstHeading = null;
            var startLine = 1;

            void Flush(int endLine)
            {
                var txt = currentBuffer.ToString().Trim();
                if (txt.Length == 0) return;
                var loc = string.IsNullOrWhiteSpace(currentHeading)
                    ? $"Lines {startLine}-{Math.Max(startLine, endLine)}"
                    : $"{currentHeading} (Lines {startLine}-{Math.Max(startLine, endLine)})";
                segments.Add(new ExtractedTextSegment(txt, PageNumber: null, LocationLabel: loc, RelevantHeading: currentHeading));
                currentBuffer.Clear();
            }

            for (var i = 0; i < lines.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var line = lines[i];
                var lineNum = i + 1;

                if (isMarkdown)
                {
                    var match = MarkdownHeadingRegex().Match(line.Trim());
                    if (match.Success)
                    {
                        Flush(lineNum - 1);
                        currentHeading = match.Groups[2].Value.Trim();
                        firstHeading ??= currentHeading;
                        startLine = lineNum;
                        locations.Add(new DocumentLocationEntry(currentHeading, null, currentHeading, fullBuilder.Length));
                    }
                }

                if (fullBuilder.Length > 0) fullBuilder.Append('\n');
                fullBuilder.Append(line);
                if (currentBuffer.Length > 0) currentBuffer.Append('\n');
                currentBuffer.Append(line);
            }

            Flush(lines.Length);

            return new DocumentExtractionResult(
                Succeeded: true,
                HasReadableText: segments.Count > 0,
                ExtractorName: isMarkdown ? "MarkdownText" : "PlainText",
                FullText: fullBuilder.ToString(),
                PageCount: 0,
                Segments: segments,
                Locations: locations,
                InferredTitle: firstHeading,
                InferredAuthor: null,
                InferredYear: null,
                Warnings: warnings,
                ErrorMessage: null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Text extraction failed for {FileName}", Path.GetFileName(filePath));
            return Fail($"Could not read text document: {ex.Message}");
        }
    }

    private static HashSet<string> BuildDocxHeadingStyleSet(MainDocumentPart? mainPart)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Heading1", "Heading2", "Heading3", "Heading4", "Heading5", "Heading6", "Title"
        };

        var styles = mainPart?.StyleDefinitionsPart?.Styles;
        if (styles is null) return set;

        foreach (var style in styles.Elements<Style>())
        {
            var id = style.StyleId?.Value;
            if (string.IsNullOrWhiteSpace(id)) continue;
            var name = style.StyleName?.Val?.Value ?? string.Empty;
            var outline = style.StyleParagraphProperties?.OutlineLevel?.Val?.Value;
            if (outline is >= 0 and <= 5 || name.StartsWith("heading", StringComparison.OrdinalIgnoreCase))
            {
                set.Add(id);
            }
        }

        return set;
    }

    private static string FormatDocxTable(Table table)
    {
        var sb = new StringBuilder();
        foreach (var row in table.Elements<TableRow>())
        {
            var cells = row.Elements<TableCell>()
                .Select(c => NormalizeExtractedText(c.InnerText))
                .ToList();
            if (cells.Any(c => !string.IsNullOrWhiteSpace(c)))
            {
                sb.AppendLine("| " + string.Join(" | ", cells) + " |");
            }
        }
        return sb.ToString().Trim();
    }

    private static string DecodeTextSafely(byte[] bytes, List<string> warnings)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        try
        {
            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            return strictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            warnings.Add("File was not valid UTF-8; decoded using ISO-8859-1 fallback.");
            return Encoding.Latin1.GetString(bytes);
        }
    }

    private static string NormalizeExtractedText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        // Collapse excessive horizontal spaces while preserving paragraph line breaks.
        var lines = normalized.Split('\n').Select(l => string.Join(' ', l.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)));
        return string.Join('\n', lines).Trim();
    }

    private static string? CleanMeta(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim();
        return v.Length > AcademicSource.MaxTitleLength ? v[..AcademicSource.MaxTitleLength] : v;
    }

    private static int? TryParsePdfYear(string? creationDate)
    {
        if (string.IsNullOrWhiteSpace(creationDate)) return null;
        var match = Regex.Match(creationDate, @"(19|20)\d{2}");
        return match.Success && int.TryParse(match.Value, out var year) ? year : null;
    }

    private static DocumentExtractionResult Fail(string message) =>
        new(false, false, "None", string.Empty, 0, [], [], null, null, null, [], message);
}
