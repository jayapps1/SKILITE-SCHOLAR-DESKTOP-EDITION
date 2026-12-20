using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Domain.Templates;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace SkiliteScholar.Infrastructure.Templates;

/// <summary>
/// Extracts institutional research template structure (chapters, numbered sections, subsections,
/// preliminary pages, references, appendices, candidate instructions, and available page/font formatting)
/// from readable PDF documents offline. Reuses Phase 5's <see cref="IDocumentTextExtractor"/> for
/// validation, encrypted PDF rejection, and scanned/text-unavailable detection.
/// </summary>
public sealed partial class PdfTemplateImporter(
    IDocumentTextExtractor textExtractor,
    ILogger<PdfTemplateImporter> logger) : IPdfTemplateImporter
{
    private const int MaxPagesToInspect = 250;

    [GeneratedRegex(@"^(?:CHAPTER|PART|SECTION)\s+(?:\d+|[IVXLCDM]+|ONE|TWO|THREE|FOUR|FIVE|SIX|SEVEN|EIGHT|NINE|TEN)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex ChapterHeadingRegex();

    [GeneratedRegex(@"^(\d+(?:\.\d+){1,4})\.?\s+\S+", RegexOptions.Compiled)]
    private static partial Regex NumberedSectionRegex();

    [GeneratedRegex(@"^(\d+)\.?\s+([A-Z][A-Za-z0-9\s,&:\-/]{2,80})$", RegexOptions.Compiled)]
    private static partial Regex TopLevelNumberedRegex();

    [GeneratedRegex(@"^APPENDIX\s+[A-Z0-9]+\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex AppendixRegex();

    [GeneratedRegex(@"(\.{3,}\s*\d+\s*$|\s{3,}\d+\s*$|\s{2,}[ivxlcdm]+\s*$)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex TocLineRegex();

    [GeneratedRegex(@"^(?:page\s+\d+(?:\s+of\s+\d+)?|\d{1,4}|[ivxlcdm]{1,6}|-\s*\d+\s*-)$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex StandalonePageNumberRegex();

    [GeneratedRegex(@"^(?:\[.+\]|<.+>|note\s*:|instructions?\s*:|guidance\s*:|students?\s+should\b|briefly\s+(?:explain|describe|state)\b|provide\s+a\b|describe\s+the\b|explain\s+why\b|discuss\s+related\b|list\s+the\b|present\s+a\b|include\s+a\b)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex CandidateInstructionRegex();

    // Lettered subsections (e.g. "a. Background of the Study", "(a) Functional Requirements", "b) System Architecture").
    [GeneratedRegex(@"^(?:\(?([a-z])\)|([a-z]|[A-Z])[\.\)])\s+([A-Z][A-Za-z0-9\s,&:\-/()]{2,95})$", RegexOptions.Compiled)]
    private static partial Regex LetteredSubsectionRegex();

    // Bullet-point requirements / nested writing instructions (e.g. "• ...", "ò ...", "- ...", "o ...").
    [GeneratedRegex(@"^(?:[•●▪◦‣–—\-\*òo]\s+)(.+)$", RegexOptions.Compiled)]
    private static partial Regex BulletRequirementRegex();

    // General-purpose institutional header, cover-page metadata, and template title filter (never hardcoded to one university).
    [GeneratedRegex(@"(?:\b(?:university|polytechnic|institute\s+of|college\s+of|faculty\s+of|school\s+of|department\s+of)\b|\bdepartment\s*$|\b(?:final\s+project|project\s+report|research\s+report|project\s+proposal|thesis|dissertation)\s+template\b|\bsubmitted\s+in\s+partial\s+fulfil|\b(?:by|index\s+no\.?|supervisor|date|candidate|student\s+\d+)\s*:|\bgroup\s+members\b|\b(?:bachelor|master|doctor)\s+of\b)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex InstitutionalHeaderOrCoverMetaRegex();

    private static readonly HashSet<string> PreliminaryAndTrailingLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        "COVER PAGE", "TITLE PAGE", "DECLARATION", "DEDICATION", "ACKNOWLEDGEMENTS", "ACKNOWLEDGMENTS",
        "ABSTRACT", "TABLE OF CONTENTS", "LIST OF FIGURES", "LIST OF TABLES", "LIST OF ABBREVIATIONS",
        "LIST OF ACRONYMS", "REFERENCES", "BIBLIOGRAPHY", "APPENDICES", "APPENDIX"
    };

    private sealed record PdfTextLine(
        int PageNumber,
        string Text,
        double AvgFontSize,
        string? FontName,
        bool IsBold,
        double RelativeYFromBottom);

    public async Task<DocxImportPreviewResult> InspectPdfAsync(string filePath, CancellationToken cancellationToken = default)
    {
        // Step 1: Reuse Phase 5's PDF validator & extractor for header/encryption/scanned detection.
        var extraction = await textExtractor.ExtractAsync(filePath, cancellationToken).ConfigureAwait(false);
        if (!extraction.Succeeded)
        {
            return Fail(extraction.ErrorMessage ?? "The selected PDF could not be read.");
        }

        var fileInfo = new FileInfo(filePath);
        string fileHash;
        await using (var fs = File.OpenRead(filePath))
        {
            var hashBytes = await SHA256.HashDataAsync(fs, cancellationToken).ConfigureAwait(false);
            fileHash = Convert.ToHexString(hashBytes).ToLowerInvariant();
        }

        // Step 2: Scanned / image-only PDFs must NEVER fabricate an extracted template structure!
        if (!extraction.HasReadableText)
        {
            return new DocxImportPreviewResult(
                Succeeded: false,
                SourceFilePath: filePath,
                OriginalFileName: fileInfo.Name,
                FileContentHash: fileHash,
                DetectedHeadings: [],
                ExtractedFormatting: TemplateFormattingDto.Default,
                Warnings: extraction.Warnings,
                HasSubstantialBodyText: false,
                ErrorMessage: "This PDF appears to be scanned or contains no machine-readable text. OCR is not enabled; please use 'New Manual Template' to construct your institutional structure manually.",
                SourceOrigin: TemplateOrigin.ImportedPdf,
                IsScannedOrUnreadablePdf: true);
        }

        return await Task.Run(() => AnalyzePdfStructure(filePath, fileInfo.Name, fileHash, extraction.Warnings, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
    }

    private DocxImportPreviewResult AnalyzePdfStructure(
        string filePath,
        string originalFileName,
        string fileHash,
        IReadOnlyList<string> extractorWarnings,
        CancellationToken cancellationToken)
    {
        var warnings = new List<string>(extractorWarnings);
        try
        {
            using var doc = PdfDocument.Open(filePath);
            var totalPages = doc.NumberOfPages;
            var inspectPages = Math.Min(totalPages, MaxPagesToInspect);
            if (totalPages > MaxPagesToInspect)
            {
                warnings.Add($"PDF has {totalPages} pages; template inspection was bounded to the first {MaxPagesToInspect} pages.");
            }

            var allLines = new List<PdfTextLine>();
            var fontSizes = new List<double>();
            var fontNameCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            var pageSize = PageSizeOption.A4;
            var orientation = PageOrientationOption.Portrait;

            for (var pageNum = 1; pageNum <= inspectPages; pageNum++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = doc.GetPage(pageNum);

                if (pageNum == 1)
                {
                    orientation = page.Width > page.Height ? PageOrientationOption.Landscape : PageOrientationOption.Portrait;
                    // A4 width is ~595 pt; Letter width is ~612 pt.
                    var shortSide = Math.Min(page.Width, page.Height);
                    pageSize = Math.Abs(shortSide - 612) < Math.Abs(shortSide - 595) ? PageSizeOption.Letter : PageSizeOption.A4;
                }

                var pageLines = ExtractLinesFromPage(page, pageNum);
                foreach (var line in pageLines)
                {
                    allLines.Add(line);
                    if (line.AvgFontSize > 4 && line.AvgFontSize < 48)
                    {
                        fontSizes.Add(line.AvgFontSize);
                    }

                    if (!string.IsNullOrWhiteSpace(line.FontName))
                    {
                        var cleanFont = CleanPdfFontName(line.FontName);
                        fontNameCounts[cleanFont] = fontNameCounts.GetValueOrDefault(cleanFont) + 1;
                    }
                }
            }

            // Compute median body font size and dominant font family.
            var medianBodySize = 12.0;
            if (fontSizes.Count > 0)
            {
                fontSizes.Sort();
                medianBodySize = fontSizes[fontSizes.Count / 2];
            }

            var dominantFont = fontNameCounts.Count > 0
                ? fontNameCounts.OrderByDescending(kv => kv.Value).First().Key
                : TemplateFormattingDto.Default.FontFamily;

            // Identify repeated page headers & footers (appearing near top/bottom 10% on >= 2 pages and >= 30% of pages).
            var repeatedEdgeTexts = IdentifyRepeatedHeadersAndFooters(allLines, inspectPages);

            var rawDetected = new List<(string Title, int Level, HeadingDetectionConfidence Confidence, string Source, string? Instruction)>();
            var bodyParagraphCount = 0;
            var insideTocBlock = false;
            var tocStartPage = 0;
            var hasSeenFirstChapter = false;
            var currentChapterOrSectionLevel = -1;

            for (var i = 0; i < allLines.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var line = allLines[i];
                var text = line.Text;

                if (string.IsNullOrWhiteSpace(text)) continue;

                // Skip standalone page numbers and repeated running headers/footers.
                if (StandalonePageNumberRegex().IsMatch(text)) continue;
                if (repeatedEdgeTexts.Contains(text.ToLowerInvariant())) continue;

                // Never turn institutional headers, university/department names, template titles, or cover-page metadata into chapters.
                if (IsInstitutionalHeaderOrCoverMetadata(text, line.PageNumber, hasSeenFirstChapter))
                {
                    continue;
                }

                // Detect Table of Contents / List of Figures / List of Tables block so TOC entries aren't mistaken for chapters.
                var normalizedUpper = text.Trim().TrimEnd(':').ToUpperInvariant();
                if (normalizedUpper is "TABLE OF CONTENTS" or "CONTENTS")
                {
                    rawDetected.Add((text, 0, HeadingDetectionConfidence.High, "Preliminary section label", null));
                    insideTocBlock = true;
                    tocStartPage = line.PageNumber;
                    continue;
                }

                if (TocLineRegex().IsMatch(text))
                {
                    continue;
                }

                if (insideTocBlock)
                {
                    // Leave TOC block once we move to a subsequent page (without TOC leader lines) or hit body prose.
                    if (text.Length > 120 || line.PageNumber > tocStartPage)
                    {
                        insideTocBlock = false;
                    }
                    else if (NumberedSectionRegex().IsMatch(text) || ChapterHeadingRegex().IsMatch(text))
                    {
                        continue;
                    }
                }

                // Collect bullet-point requirements as writing instructions on the active section (never discard them).
                var bulletMatch = BulletRequirementRegex().Match(text);
                if (bulletMatch.Success && rawDetected.Count > 0 && hasSeenFirstChapter)
                {
                    var bulletBody = bulletMatch.Groups[1].Value.Trim();
                    if (bulletBody.Length >= 4)
                    {
                        var last = rawDetected[^1];
                        var combined = string.IsNullOrWhiteSpace(last.Instruction)
                            ? $"• {bulletBody}"
                            : $"{last.Instruction}\n• {bulletBody}";
                        rawDetected[^1] = last with { Instruction = combined };
                    }
                    continue;
                }

                var match = ClassifyCandidateHeading(line, medianBodySize, hasSeenFirstChapter, currentChapterOrSectionLevel);
                if (match is not null)
                {
                    // Merge split 2-line chapter titles (e.g. "CHAPTER ONE" followed immediately by "INTRODUCTION").
                    var title = match.Value.Title;
                    if (ChapterHeadingRegex().IsMatch(title)
                        && title.Length <= 20
                        && i + 1 < allLines.Count
                        && allLines[i + 1].PageNumber == line.PageNumber
                        && allLines[i + 1].Text.Length <= 80
                        && !NumberedSectionRegex().IsMatch(allLines[i + 1].Text)
                        && !LetteredSubsectionRegex().IsMatch(allLines[i + 1].Text)
                        && !CandidateInstructionRegex().IsMatch(allLines[i + 1].Text)
                        && !IsInstitutionalHeaderOrCoverMetadata(allLines[i + 1].Text, allLines[i + 1].PageNumber, hasSeenFirstChapter)
                        && !allLines[i + 1].Text.EndsWith('.'))
                    {
                        title = $"{title}: {allLines[i + 1].Text}";
                        i++;
                    }

                    if (ChapterHeadingRegex().IsMatch(title) || match.Value.Level == 0 && TemplateHierarchyEngine.InferClassification(title) != SectionClassification.PreliminaryPage)
                    {
                        hasSeenFirstChapter = true;
                    }
                    currentChapterOrSectionLevel = match.Value.Level;

                    // Peek next line for an optional candidate institutional instruction.
                    string? candidateInstruction = null;
                    if (i + 1 < allLines.Count
                        && allLines[i + 1].PageNumber == line.PageNumber
                        && CandidateInstructionRegex().IsMatch(allLines[i + 1].Text))
                    {
                        candidateInstruction = allLines[i + 1].Text;
                    }

                    rawDetected.Add((title, match.Value.Level, match.Value.Confidence, match.Value.Source, candidateInstruction));
                }
                else if (text.Length >= 80)
                {
                    bodyParagraphCount++;
                }
            }

            if (rawDetected.Count == 0)
            {
                warnings.Add("No standard headings could be reliably detected in this PDF. You can add headings manually in the review panel or create a manual template.");
            }
            else if (rawDetected.Any(h => h.Confidence == HeadingDetectionConfidence.Low))
            {
                warnings.Add("Some headings were detected using font/layout heuristics (marked Uncertain). Please review and adjust before activating.");
            }

            var hasSubstantialBody = bodyParagraphCount >= 12;
            if (hasSubstantialBody)
            {
                warnings.Add("Substantial body text was detected in this PDF. Only the heading structure (and any instructions you explicitly opt into) will be imported.");
            }

            var detectedCitationStyle = DetectCitationStyle(allLines);
            var candidates = BuildHierarchyCandidates(rawDetected);
            var formatting = TemplateFormattingDto.Default with
            {
                FontFamily = dominantFont,
                BodyFontSizePt = Math.Round(Math.Clamp(medianBodySize, 8, 24), 1),
                PageSize = pageSize,
                PageOrientation = orientation,
                CitationStyle = detectedCitationStyle
            };

            return new DocxImportPreviewResult(
                Succeeded: true,
                SourceFilePath: filePath,
                OriginalFileName: originalFileName,
                FileContentHash: fileHash,
                DetectedHeadings: candidates,
                ExtractedFormatting: formatting,
                Warnings: warnings,
                HasSubstantialBodyText: hasSubstantialBody,
                ErrorMessage: null,
                SourceOrigin: TemplateOrigin.ImportedPdf,
                IsScannedOrUnreadablePdf: false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "PDF template structure analysis failed for {FileName}", originalFileName);
            return Fail($"Could not inspect PDF template structure: {ex.Message}");
        }
    }

    private static List<PdfTextLine> ExtractLinesFromPage(Page page, int pageNumber)
    {
        var words = page.GetWords().ToList();
        if (words.Count == 0) return [];

        var pageHeight = Math.Max(1.0, page.Height);

        // Group words into horizontal visual lines by vertical baseline proximity (~3.5 pt tolerance).
        var orderedWords = words
            .OrderByDescending(w => Math.Round(w.BoundingBox.Bottom / 3.5) * 3.5)
            .ThenBy(w => w.BoundingBox.Left)
            .ToList();

        var lines = new List<PdfTextLine>();
        var currentLineWords = new List<Word>();
        double currentBaseline = orderedWords[0].BoundingBox.Bottom;

        void FlushLine()
        {
            if (currentLineWords.Count == 0) return;

            var sorted = currentLineWords.OrderBy(w => w.BoundingBox.Left).ToList();
            var text = string.Join(' ', sorted.Select(w => w.Text)).Trim();
            if (!string.IsNullOrWhiteSpace(text))
            {
                var letters = sorted.SelectMany(w => w.Letters).ToList();
                var avgSize = letters.Count > 0 ? letters.Average(l => l.PointSize) : 12.0;
                var firstFont = letters.FirstOrDefault()?.FontName;
                var boldRatio = letters.Count > 0
                    ? letters.Count(l => l.FontName is not null && l.FontName.Contains("Bold", StringComparison.OrdinalIgnoreCase)) / (double)letters.Count
                    : 0.0;
                var relY = sorted.Average(w => w.BoundingBox.Bottom) / pageHeight;

                lines.Add(new PdfTextLine(pageNumber, text, avgSize, firstFont, boldRatio >= 0.6, relY));
            }

            currentLineWords.Clear();
        }

        foreach (var word in orderedWords)
        {
            if (Math.Abs(word.BoundingBox.Bottom - currentBaseline) > 4.0)
            {
                FlushLine();
                currentBaseline = word.BoundingBox.Bottom;
            }
            currentLineWords.Add(word);
        }

        FlushLine();
        return lines;
    }

    private static HashSet<string> IdentifyRepeatedHeadersAndFooters(List<PdfTextLine> allLines, int pageCount)
    {
        var repeated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (pageCount < 2) return repeated;

        var threshold = Math.Max(2, (int)Math.Ceiling(pageCount * 0.30));
        var edgeGroups = allLines
            .Where(l => l.RelativeYFromBottom >= 0.88 || l.RelativeYFromBottom <= 0.12)
            .GroupBy(l => l.Text.Trim().ToLowerInvariant());

        foreach (var group in edgeGroups)
        {
            var distinctPages = group.Select(l => l.PageNumber).Distinct().Count();
            if (distinctPages >= threshold)
            {
                repeated.Add(group.Key);
            }
        }

        return repeated;
    }

    private static bool IsInstitutionalHeaderOrCoverMetadata(string text, int pageNumber, bool hasSeenFirstChapter)
    {
        if (InstitutionalHeaderOrCoverMetaRegex().IsMatch(text))
        {
            return true;
        }

        // Before the first chapter on page 1, suppress all-caps document/cover titles that are not standard preliminary labels.
        if (pageNumber == 1 && !hasSeenFirstChapter)
        {
            var upper = text.Trim().TrimEnd(':').ToUpperInvariant();
            if (!PreliminaryAndTrailingLabels.Contains(upper)
                && !ChapterHeadingRegex().IsMatch(text)
                && !NumberedSectionRegex().IsMatch(text)
                && text.Length <= 100
                && text.Any(char.IsLetter)
                && text.Where(char.IsLetter).All(char.IsUpper))
            {
                return true;
            }
        }

        return false;
    }

    private static CitationStyleOption DetectCitationStyle(List<PdfTextLine> allLines)
    {
        var fullText = string.Join(' ', allLines.Select(l => l.Text));
        if (Regex.IsMatch(fullText, @"\bAPA\b|American\s+Psychological\s+Association", RegexOptions.IgnoreCase))
            return CitationStyleOption.APA;
        if (Regex.IsMatch(fullText, @"\bIEEE\b", RegexOptions.IgnoreCase))
            return CitationStyleOption.IEEE;
        if (Regex.IsMatch(fullText, @"\bHarvard\b", RegexOptions.IgnoreCase))
            return CitationStyleOption.Harvard;
        if (Regex.IsMatch(fullText, @"\bVancouver\b", RegexOptions.IgnoreCase))
            return CitationStyleOption.Vancouver;
        return TemplateFormattingDto.Default.CitationStyle;
    }

    private static (string Title, int Level, HeadingDetectionConfidence Confidence, string Source)? ClassifyCandidateHeading(
        PdfTextLine line,
        double medianBodySize,
        bool hasSeenFirstChapter,
        int currentLevel)
    {
        var text = line.Text;
        if (text.Length < 3 || text.Length > 140) return null;

        // 1. Explicit Chapter label ("CHAPTER ONE", "CHAPTER 1", "CHAPTER II").
        if (ChapterHeadingRegex().IsMatch(text))
        {
            return (text, 0, HeadingDetectionConfidence.High, "PDF chapter pattern");
        }

        // 2. Appendix label ("APPENDIX A").
        if (AppendixRegex().IsMatch(text))
        {
            return (text, 0, HeadingDetectionConfidence.High, "PDF appendix pattern");
        }

        // 3. Preliminary & trailing standard academic labels.
        var upperTrimmed = text.Trim().TrimEnd(':').ToUpperInvariant();
        if (PreliminaryAndTrailingLabels.Contains(upperTrimmed))
        {
            return (text, 0, HeadingDetectionConfidence.High, "Preliminary/standard section label");
        }

        // 4. Hierarchical numbered section ("1.1 Background", "3.3.1 Functional Requirements").
        var numMatch = NumberedSectionRegex().Match(text);
        if (numMatch.Success && !text.EndsWith('.'))
        {
            var dots = numMatch.Groups[1].Value.Count(c => c == '.');
            var level = Math.Clamp(dots, 1, ResearchTemplateSection.MaxNestingDepth);
            var conf = line.IsBold || line.AvgFontSize >= medianBodySize * 1.05
                ? HeadingDetectionConfidence.High
                : HeadingDetectionConfidence.Medium;
            return (text, level, conf, "PDF numbered heading");
        }

        // 4b. Lettered subsections ("a. Background", "(a) Functional Requirements", "b) System Architecture").
        if (hasSeenFirstChapter && LetteredSubsectionRegex().IsMatch(text) && !text.EndsWith('.'))
        {
            var targetLevel = currentLevel >= 1
                ? Math.Clamp(currentLevel + 1, 1, ResearchTemplateSection.MaxNestingDepth)
                : 1;
            return (text, targetLevel, HeadingDetectionConfidence.Medium, "PDF lettered subsection");
        }

        // 5. Top-level numbered heading ("1. Introduction", "2 Literature Review").
        if (TopLevelNumberedRegex().IsMatch(text) && !text.EndsWith('.') && (line.IsBold || line.AvgFontSize >= medianBodySize * 1.08))
        {
            return (text, 0, HeadingDetectionConfidence.Medium, "PDF top-level numbered heading");
        }

        // 6. Font-size / bold visual heading heuristic (only after chapter structure starts or for known academic sections).
        if (!text.EndsWith('.') && !CandidateInstructionRegex().IsMatch(text))
        {
            if (hasSeenFirstChapter && line.AvgFontSize >= medianBodySize * 1.25 && text.Length <= 100)
            {
                return (text, 0, HeadingDetectionConfidence.Medium, $"PDF larger heading font ({line.AvgFontSize:F1}pt)");
            }

            if (hasSeenFirstChapter && line.IsBold && line.AvgFontSize >= medianBodySize * 1.12 && text.Length <= 90)
            {
                return (text, 1, HeadingDetectionConfidence.Low, $"PDF bold emphasized heading ({line.AvgFontSize:F1}pt)");
            }

            var isAllCaps = text.Any(char.IsLetter) && text.Where(char.IsLetter).All(char.IsUpper);
            if (line.IsBold && isAllCaps && text.Length <= 70 && TemplateHierarchyEngine.InferClassification(text) != SectionClassification.Custom)
            {
                return (text, 0, HeadingDetectionConfidence.Low, "PDF bold uppercase academic label");
            }
        }

        return null;
    }

    private static List<DocxImportCandidateHeading> BuildHierarchyCandidates(
        List<(string Title, int Level, HeadingDetectionConfidence Confidence, string Source, string? Instruction)> raw)
    {
        var result = new List<DocxImportCandidateHeading>(raw.Count);
        var stack = new Stack<(Guid Id, int Level)>();

        foreach (var item in raw)
        {
            while (stack.Count > 0 && stack.Peek().Level >= item.Level)
            {
                stack.Pop();
            }

            var parentId = stack.Count > 0 ? stack.Peek().Id : (Guid?)null;
            var id = Guid.NewGuid();
            var cls = TemplateHierarchyEngine.InferClassification(item.Title);

            result.Add(new DocxImportCandidateHeading(
                TempId: id,
                ParentTempId: parentId,
                Title: item.Title,
                Level: Math.Clamp(item.Level, 0, ResearchTemplateSection.MaxNestingDepth),
                Confidence: item.Confidence,
                DetectionSource: item.Source,
                Classification: cls,
                CandidateInstruction: item.Instruction,
                IncludeInstruction: false,
                IsSelected: true));

            stack.Push((id, item.Level));
        }

        return result;
    }

    private static string CleanPdfFontName(string raw)
    {
        // Strip PDF subset prefix like "ABCDEE+TimesNewRomanPSMT" -> "TimesNewRomanPSMT".
        var plus = raw.IndexOf('+');
        var name = plus >= 0 && plus < raw.Length - 1 ? raw[(plus + 1)..] : raw;
        if (name.Contains("Times", StringComparison.OrdinalIgnoreCase)) return "Times New Roman";
        if (name.Contains("Calibri", StringComparison.OrdinalIgnoreCase)) return "Calibri";
        if (name.Contains("Arial", StringComparison.OrdinalIgnoreCase)) return "Arial";
        if (name.Contains("Helvetica", StringComparison.OrdinalIgnoreCase)) return "Helvetica";
        if (name.Contains("Georgia", StringComparison.OrdinalIgnoreCase)) return "Georgia";
        if (name.Contains("Garamond", StringComparison.OrdinalIgnoreCase)) return "Garamond";
        return name.Length > 60 ? name[..60] : name;
    }

    private static DocxImportPreviewResult Fail(string message) =>
        new(false, null, null, null, [], TemplateFormattingDto.Default, [], false, message, TemplateOrigin.ImportedPdf, false);
}
