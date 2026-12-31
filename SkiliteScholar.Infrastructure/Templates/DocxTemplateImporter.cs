using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Domain.Templates;

namespace SkiliteScholar.Infrastructure.Templates;

/// <summary>
/// Offline Open XML DOCX institutional template importer with package/ZIP-bomb validation,
/// macro rejection, multi-strategy heading detection, TOC exclusion, and formatting extraction.
/// Never requires Microsoft Word, internet access, or external APIs.
/// </summary>
public sealed partial class DocxTemplateImporter(ILogger<DocxTemplateImporter> logger) : IDocxTemplateImporter
{
    public const long MaxDocxFileBytes = 25 * 1024 * 1024; // 25 MB
    public const long MaxExpandedZipBytes = 100 * 1024 * 1024; // 100 MB ZIP-bomb guard
    public const int MaxZipEntries = 500;

    [GeneratedRegex(@"^(?:CHAPTER|PART|SECTION)\s+(?:\d+|[IVXLCDM]+|ONE|TWO|THREE|FOUR|FIVE|SIX|SEVEN|EIGHT|NINE|TEN)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex ChapterHeadingRegex();

    [GeneratedRegex(@"^(\d+(?:\.\d+){0,3})\.?\s+\S", RegexOptions.Compiled)]
    private static partial Regex NumberedHeadingRegex();

    [GeneratedRegex(@"^(?:\(([a-zA-Z])\)|([a-zA-Z])[\.\)])\s+([A-Z].+)$", RegexOptions.Compiled)]
    private static partial Regex LetteredSubsectionRegex();

    [GeneratedRegex(@"\t\s*\d+\s*$", RegexOptions.Compiled)]
    private static partial Regex TocPageNumberSuffixRegex();

    public Task<DocxImportPreviewResult> InspectDocxAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => InspectCore(filePath, cancellationToken), cancellationToken);
    }

    private DocxImportPreviewResult InspectCore(string filePath, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return Fail("The selected Word file could not be found.");
        }

        var ext = Path.GetExtension(filePath);
        if (string.Equals(ext, ".doc", StringComparison.OrdinalIgnoreCase))
        {
            return Fail("Legacy binary .doc files are not supported. Save the document as a modern .docx file first.");
        }

        if (string.Equals(ext, ".docm", StringComparison.OrdinalIgnoreCase))
        {
            return Fail("Macro-enabled .docm documents are blocked for security. Save a macro-free .docx copy first.");
        }

        if (!string.Equals(ext, ".docx", StringComparison.OrdinalIgnoreCase))
        {
            return Fail($"Unsupported file type '{ext}'. Please select a standard .docx Word document.");
        }

        var fileInfo = new FileInfo(filePath);
        if (fileInfo.Length == 0 || fileInfo.Length > MaxDocxFileBytes)
        {
            return Fail("The DOCX file is empty or exceeds the 25 MB safety limit.");
        }

        byte[] rawBytes;
        try
        {
            rawBytes = File.ReadAllBytes(filePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Fail("Unable to read the selected file. Ensure it is not exclusively locked by another program.");
        }

        // Check for OLE2 compound file magic header (encrypted DOCX or renamed legacy .doc).
        if (rawBytes.Length >= 8 && rawBytes[0] == 0xD0 && rawBytes[1] == 0xCF && rawBytes[2] == 0x11 && rawBytes[3] == 0xE0)
        {
            return Fail("This document appears to be password-encrypted or a legacy binary .doc file. Remove encryption and save as standard .docx.");
        }

        // Check ZIP local file header magic bytes.
        if (rawBytes.Length < 4 || rawBytes[0] != 0x50 || rawBytes[1] != 0x4B || rawBytes[2] != 0x03 || rawBytes[3] != 0x04)
        {
            return Fail("The file is not a valid Open XML (.docx) archive.");
        }

        var contentHash = Convert.ToHexString(SHA256.HashData(rawBytes)).ToLowerInvariant();
        var warnings = new List<string>();

        // Validate ZIP archive structure before handing it to Open XML SDK.
        try
        {
            using var zipStream = new MemoryStream(rawBytes, writable: false);
            using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: false);

            if (archive.Entries.Count == 0 || archive.Entries.Count > MaxZipEntries)
            {
                return Fail("The DOCX package contains an unexpected number of archive entries and was rejected.");
            }

            long expandedTotal = 0;
            var hasDocumentXml = false;
            foreach (var entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.FullName.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(entry.FullName))
                {
                    return Fail("The DOCX archive contains unsafe path entries and was rejected.");
                }

                if (entry.FullName.EndsWith("vbaProject.bin", StringComparison.OrdinalIgnoreCase))
                {
                    return Fail("Macro-enabled content (vbaProject.bin) was detected inside this file and rejected for security.");
                }

                if (string.Equals(entry.FullName, "word/document.xml", StringComparison.OrdinalIgnoreCase))
                {
                    hasDocumentXml = true;
                }

                expandedTotal += entry.Length;
                if (expandedTotal > MaxExpandedZipBytes)
                {
                    return Fail("The DOCX package expands beyond the 100 MB safety limit and was rejected.");
                }
            }

            SkiliteScholar.Infrastructure.Export.OpenXmlPackageSafety.Validate(archive, cancellationToken);
            if (!hasDocumentXml)
            {
                return Fail("The archive does not contain a valid Word document body (word/document.xml).");
            }
        }
        catch (InvalidDataException)
        {
            return Fail("The DOCX file is corrupted or malformed.");
        }

        // Parse document structure and formatting with Open XML SDK.
        try
        {
            using var docStream = new MemoryStream(rawBytes, writable: false);
            using var wordDoc = WordprocessingDocument.Open(docStream, isEditable: false);

            var mainPart = wordDoc.MainDocumentPart;
            var body = mainPart?.Document?.Body;
            if (mainPart is null || body is null)
            {
                return Fail("The Word document has no readable body content.");
            }

            var styleMap = BuildStyleHeadingLevelMap(mainPart.StyleDefinitionsPart?.Styles);
            var formatting = ExtractFormatting(mainPart, body, warnings);

            var rawCandidates = new List<(string Title, string OriginalText, int Level, HeadingDetectionConfidence Confidence, string Source, string? Instruction, SectionClassification Classification)>();
            var bodyParagraphCount = 0;
            var totalBodyWords = 0;
            var hasSeenFirstChapter = false;
            var currentLetteredLevel = 1;

            foreach (var paragraph in body.Elements<Paragraph>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fullText = NormalizeText(paragraph.InnerText);
                if (string.IsNullOrWhiteSpace(fullText))
                {
                    continue;
                }

                var styleId = paragraph.ParagraphProperties?.ParagraphStyleId?.Val?.Value;

                // Skip Table of Contents entries (TOC styles or tab+page-number lines).
                if ((!string.IsNullOrEmpty(styleId) && styleId.StartsWith("TOC", StringComparison.OrdinalIgnoreCase))
                    || TocPageNumberSuffixRegex().IsMatch(paragraph.InnerText))
                {
                    continue;
                }

                foreach (var text in TemplateHeadingNormalizer.SplitMultiMarkerLine(fullText))
                {
                    var detected = TryDetectHeading(paragraph, text, styleId, styleMap, hasSeenFirstChapter, currentLetteredLevel);
                    if (detected is { } h)
                    {
                        var level = Math.Clamp(h.Level, 0, ResearchTemplateSection.MaxNestingDepth);
                        var normalized = TemplateHeadingNormalizer.Normalize(h.Title, isChapterOrTopLevel: level == 0);

                        if (level == 0 && normalized.Classification != SectionClassification.PreliminaryPage)
                        {
                            hasSeenFirstChapter = true;
                            currentLetteredLevel = 1;
                        }
                        else if (h.IsExplicitNumbered)
                        {
                            currentLetteredLevel = Math.Clamp(level + 1, 1, ResearchTemplateSection.MaxNestingDepth);
                        }

                        rawCandidates.Add((
                            normalized.DisplayTitle,
                            normalized.OriginalExtractedText,
                            level,
                            normalized.RequiresReview ? HeadingDetectionConfidence.Low : h.Confidence,
                            h.Source,
                            normalized.ExtractedGuidance,
                            normalized.Classification));
                    }
                    else
                    {
                        bodyParagraphCount++;
                        var wordCount = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                        totalBodyWords += wordCount;

                        // Capture short bracketed or italicized institutional instructions right after a heading.
                        if (rawCandidates.Count > 0 && IsLikelyInstructionParagraph(paragraph, text))
                        {
                            var prev = rawCandidates[^1];
                            var clipped = text.Length > 600 ? text[..600] : text;
                            var combined = string.IsNullOrWhiteSpace(prev.Instruction)
                                ? clipped
                                : $"{prev.Instruction}\n{clipped}";
                            rawCandidates[^1] = prev with { Instruction = combined };
                        }
                    }
                }
            }

            // Build parent-child TempId links from detected heading levels.
            var candidates = BuildHierarchyCandidates(rawCandidates);
            var hasSubstantialBody = totalBodyWords >= 250 && bodyParagraphCount >= 5;

            if (hasSubstantialBody)
            {
                warnings.Add("Substantial body text was detected in this document. Only the heading structure and optional guidance notes are extracted; sample paragraphs are never imported as confirmed project facts.");
            }

            if (candidates.Count == 0)
            {
                warnings.Add("No recognizable headings were detected automatically. You can manually add chapters and sections before saving.");
            }
            else if (candidates.Any(c => c.Confidence == HeadingDetectionConfidence.Low))
            {
                warnings.Add("Some headings were detected using conservative formatting heuristics (marked Low confidence). Review and adjust them before activating.");
            }

            logger.LogInformation("Inspected DOCX template '{File}': {Count} candidate headings, {Warnings} warnings",
                fileInfo.Name, candidates.Count, warnings.Count);

            return new DocxImportPreviewResult(
                Succeeded: true,
                SourceFilePath: filePath,
                OriginalFileName: fileInfo.Name,
                FileContentHash: contentHash,
                DetectedHeadings: candidates,
                ExtractedFormatting: formatting,
                Warnings: warnings,
                HasSubstantialBodyText: hasSubstantialBody,
                ErrorMessage: null);
        }
        catch (Exception ex) when (ex is OpenXmlPackageException or InvalidOperationException or System.Xml.XmlException)
        {
            logger.LogWarning(ex, "Rejected malformed DOCX file");
            return Fail("The Word document could not be parsed because its Open XML structure is invalid.");
        }
    }

    private static Dictionary<string, (int Level, string Name)> BuildStyleHeadingLevelMap(Styles? styles)
    {
        var map = new Dictionary<string, (int Level, string Name)>(StringComparer.OrdinalIgnoreCase);
        if (styles is null) return map;

        foreach (var style in styles.Elements<Style>())
        {
            var id = style.StyleId?.Value;
            if (string.IsNullOrWhiteSpace(id)) continue;

            var name = style.StyleName?.Val?.Value ?? id;
            var outlineVal = style.StyleParagraphProperties?.OutlineLevel?.Val?.Value;

            if (outlineVal.HasValue && outlineVal.Value >= 0 && outlineVal.Value <= 5)
            {
                map[id] = (outlineVal.Value, name);
            }
            else if (TryParseHeadingStyleNumber(id, out var idLevel))
            {
                map[id] = (idLevel - 1, name);
            }
            else if (TryParseHeadingStyleNumber(name, out var nameLevel))
            {
                map[id] = (nameLevel - 1, name);
            }
            else if (name.Contains("chapter", StringComparison.OrdinalIgnoreCase))
            {
                map[id] = (0, name);
            }
        }

        return map;
    }

    private static (string Title, int Level, HeadingDetectionConfidence Confidence, string Source, bool IsExplicitNumbered)? TryDetectHeading(
        Paragraph paragraph,
        string text,
        string? styleId,
        Dictionary<string, (int Level, string Name)> styleMap,
        bool hasSeenFirstChapter,
        int currentLetteredLevel)
    {
        if (text.Length > 350)
        {
            return null;
        }

        // 1. Style map (Word Heading1..6 or custom style with OutlineLevel / heading name).
        if (text.Length <= 220 && !string.IsNullOrEmpty(styleId) && styleMap.TryGetValue(styleId, out var styleInfo))
        {
            return (text, styleInfo.Level, HeadingDetectionConfidence.High, $"Word style ({styleInfo.Name})", styleInfo.Level > 0);
        }

        // 2. Explicit paragraph OutlineLevel.
        var paraOutline = paragraph.ParagraphProperties?.OutlineLevel?.Val?.Value;
        if (text.Length <= 220 && paraOutline.HasValue && paraOutline.Value >= 0 && paraOutline.Value <= 5)
        {
            return (text, paraOutline.Value, HeadingDetectionConfidence.High, $"Outline level {paraOutline.Value + 1}", paraOutline.Value > 0);
        }

        // 3. Explicit Chapter / Part / Section heading pattern.
        if (text.Length <= 180 && ChapterHeadingRegex().IsMatch(text))
        {
            return (text, 0, HeadingDetectionConfidence.High, "Chapter pattern", false);
        }

        // 4. Numbered section heading ("1.1 Background", "3.3.1 Functional Requirements").
        var numMatch = NumberedHeadingRegex().Match(text);
        if (numMatch.Success && text.Length <= 260 && (!text.EndsWith('.') || text.Contains('(') || text.Contains(':')))
        {
            var dots = numMatch.Groups[1].Value.Count(c => c == '.');
            var level = Math.Clamp(dots, 0, 3);
            return (text, level, HeadingDetectionConfidence.Medium, "Numbered section pattern", dots > 0);
        }

        // 4b. Lettered subsections ("(a) Background (overview...)", "b. Statement of the Problem") as siblings.
        if (hasSeenFirstChapter && LetteredSubsectionRegex().IsMatch(text))
        {
            return (text, Math.Clamp(currentLetteredLevel, 1, ResearchTemplateSection.MaxNestingDepth), HeadingDetectionConfidence.Medium, "Lettered subsection pattern", false);
        }

        if (text.Length > 180) return null;

        // 5. Conservative fallback: short standalone ALL-CAPS + bold recognized academic heading (never arbitrary bold sentences!).
        var runs = paragraph.Elements<Run>().Where(r => !string.IsNullOrWhiteSpace(r.InnerText)).ToList();
        var allBold = runs.Count > 0 && runs.All(r => r.RunProperties?.Bold is not null && (r.RunProperties.Bold.Val is null || r.RunProperties.Bold.Val.Value));
        var isAllCaps = text.Any(char.IsLetter) && text.Where(char.IsLetter).All(char.IsUpper);

        if (allBold && isAllCaps && text.Length <= 70 && !text.EndsWith('.')
            && TemplateHierarchyEngine.InferClassification(text) != SectionClassification.Custom)
        {
            return (text, 0, HeadingDetectionConfidence.Low, "Bold uppercase academic label", false);
        }

        return null;
    }

    private static bool IsLikelyInstructionParagraph(Paragraph paragraph, string text)
    {
        if (text.Length > 600) return false;
        if ((text.StartsWith('[') && text.EndsWith(']')) || (text.StartsWith('(') && text.EndsWith(')')))
        {
            return true;
        }

        var runs = paragraph.Elements<Run>().Where(r => !string.IsNullOrWhiteSpace(r.InnerText)).ToList();
        return runs.Count > 0 && runs.All(r => r.RunProperties?.Italic is not null);
    }

    private static List<DocxImportCandidateHeading> BuildHierarchyCandidates(
        List<(string Title, string OriginalText, int Level, HeadingDetectionConfidence Confidence, string Source, string? Instruction, SectionClassification Classification)> raw)
    {
        var result = new List<DocxImportCandidateHeading>(raw.Count);
        var stack = new Stack<(Guid Id, int Level, string NumberPrefix)>();
        var chapterCounter = 0;
        var childCounters = new Dictionary<Guid, int>();

        foreach (var item in raw)
        {
            while (stack.Count > 0 && stack.Peek().Level >= item.Level)
            {
                stack.Pop();
            }

            var parentId = stack.Count > 0 ? (Guid?)stack.Peek().Id : null;
            var id = Guid.NewGuid();
            string previewNumber;

            if (parentId is null)
            {
                if (item.Classification is SectionClassification.PreliminaryPage or SectionClassification.References or SectionClassification.Appendix)
                {
                    previewNumber = string.Empty;
                }
                else
                {
                    chapterCounter++;
                    previewNumber = chapterCounter.ToString();
                }
            }
            else
            {
                var parentPrefix = stack.Peek().NumberPrefix;
                var nextChild = childCounters.GetValueOrDefault(parentId.Value) + 1;
                childCounters[parentId.Value] = nextChild;
                previewNumber = string.IsNullOrEmpty(parentPrefix) ? nextChild.ToString() : $"{parentPrefix}.{nextChild}";
            }

            result.Add(new DocxImportCandidateHeading(
                TempId: id,
                ParentTempId: parentId,
                Title: item.Title,
                Level: parentId.HasValue ? stack.Count : 0,
                Confidence: item.Confidence,
                DetectionSource: item.Source,
                Classification: item.Classification,
                CandidateInstruction: item.Instruction,
                IncludeInstruction: !string.IsNullOrWhiteSpace(item.Instruction),
                IsSelected: item.Title != "Section requires review",
                OriginalExtractedText: item.OriginalText,
                PreviewNumber: previewNumber));

            stack.Push((id, item.Level, previewNumber));
        }

        return result;
    }

    private static TemplateFormattingDto ExtractFormatting(MainDocumentPart mainPart, Body body, List<string> warnings)
    {
        var fmt = TemplateFormattingDto.Default;

        // Extract default font & size from DocDefaults, falling back to the Normal style if absent.
        var styles = mainPart.StyleDefinitionsPart?.Styles;
        var rPrDefault = styles?.DocDefaults?.RunPropertiesDefault?.RunPropertiesBaseStyle;
        var normalStyleRPr = styles?.Elements<Style>()
            .FirstOrDefault(s => s.Type?.Value == StyleValues.Paragraph &&
                                 (s.Default?.Value == true || string.Equals(s.StyleId?.Value, "Normal", StringComparison.OrdinalIgnoreCase)))
            ?.StyleRunProperties;

        var font = rPrDefault?.RunFonts?.Ascii?.Value
            ?? rPrDefault?.RunFonts?.HighAnsi?.Value
            ?? normalStyleRPr?.RunFonts?.Ascii?.Value
            ?? normalStyleRPr?.RunFonts?.HighAnsi?.Value;
        var szVal = rPrDefault?.FontSize?.Val?.Value ?? normalStyleRPr?.FontSize?.Val?.Value;
        var bodyPt = double.TryParse(szVal, out var halfPts) && halfPts > 0 ? halfPts / 2.0 : fmt.BodyFontSizePt;

        // Extract page size, orientation and margins from the document's SectionProperties.
        var sectPropsList = body.Descendants<SectionProperties>().ToList();
        if (sectPropsList.Count > 1)
        {
            warnings.Add($"This document defines {sectPropsList.Count} distinct page layouts; primary page formatting was extracted.");
        }

        var sectProps = sectPropsList.LastOrDefault();
        var pageSize = fmt.PageSize;
        var orientation = fmt.PageOrientation;
        double topCm = fmt.MarginTopCm, bottomCm = fmt.MarginBottomCm, leftCm = fmt.MarginLeftCm, rightCm = fmt.MarginRightCm;

        if (sectProps is not null)
        {
            var pgSz = sectProps.GetFirstChild<PageSize>();
            if (pgSz?.Orient?.Value == PageOrientationValues.Landscape)
            {
                orientation = PageOrientationOption.Landscape;
            }

            if (pgSz?.Width?.Value is uint w && w > 0)
            {
                // A4 width is ~11906 twips; Letter width is ~12240 twips.
                pageSize = Math.Abs((int)w - 12240) < Math.Abs((int)w - 11906) ? PageSizeOption.Letter : PageSizeOption.A4;
            }

            var pgMar = sectProps.GetFirstChild<PageMargin>();
            if (pgMar is not null)
            {
                if (pgMar.Top?.Value is int t && t > 0) topCm = Math.Round(t / 567.0, 2);
                if (pgMar.Bottom?.Value is int b && b > 0) bottomCm = Math.Round(b / 567.0, 2);
                if (pgMar.Left?.Value is uint l && l > 0) leftCm = Math.Round(l / 567.0, 2);
                if (pgMar.Right?.Value is uint r && r > 0) rightCm = Math.Round(r / 567.0, 2);
            }
        }

        var observed = fmt with
        {
            FontFamily = string.IsNullOrWhiteSpace(font) ? fmt.FontFamily : font.Trim(),
            BodyFontSizePt = Math.Clamp(bodyPt, 8, 24),
            PageSize = pageSize,
            PageOrientation = orientation,
            MarginTopCm = topCm,
            MarginBottomCm = bottomCm,
            MarginLeftCm = leftCm,
            MarginRightCm = rightCm
        };
        var inferred = new HashSet<string>();
        if (!string.IsNullOrWhiteSpace(font)) inferred.Add(nameof(fmt.FontFamily));
        if (!string.IsNullOrWhiteSpace(szVal)) inferred.Add(nameof(fmt.BodyFontSizePt));
        if (sectProps is not null) inferred.UnionWith([nameof(fmt.PageSize), nameof(fmt.PageOrientation),
            nameof(fmt.MarginTopCm), nameof(fmt.MarginBottomCm), nameof(fmt.MarginLeftCm), nameof(fmt.MarginRightCm)]);
        return InstitutionalFormattingExtractor.Extract(observed,
            body.Descendants<Paragraph>().Select((p, i) => (p.InnerText, $"DOCX paragraph {i + 1}")), warnings, inferred);
    }

    private static bool TryParseHeadingStyleNumber(string value, out int level)
    {
        level = 0;
        var compact = value.Replace(" ", "", StringComparison.Ordinal);
        if (compact.StartsWith("Heading", StringComparison.OrdinalIgnoreCase) && compact.Length == 8 && char.IsDigit(compact[7]))
        {
            level = compact[7] - '0';
            return level is >= 1 and <= 6;
        }

        return false;
    }

    private static string NormalizeText(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static DocxImportPreviewResult Fail(string error) =>
        new(false, null, null, null, [], TemplateFormattingDto.Default, [], false, error);
}
