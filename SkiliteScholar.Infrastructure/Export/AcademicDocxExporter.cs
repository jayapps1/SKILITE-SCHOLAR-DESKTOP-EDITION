using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.CustomProperties;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.VariantTypes;
using DocumentFormat.OpenXml.Wordprocessing;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Export;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;

namespace SkiliteScholar.Infrastructure.Export;

/// <summary>
/// Generates genuine, standards-compliant, fully editable Microsoft Word (.docx) documents using
/// DocumentFormat.OpenXml 3.5.1 (zero Microsoft Word dependency).
/// Supports two explicit modes:
/// 1. AcademicSubmission: clean institutional output with zero internal round-trip metadata.
/// 2. EditableResearchDocument: embeds minimal, non-sensitive round-trip metadata via Open XML
///    Custom XML Part, Custom Document Properties, and Open XML Bookmarks without exposing internal IDs in prose.
/// Uses atomic temp-file write + finalization so cancelled or failed exports never leave corrupt files.
/// </summary>
public sealed class AcademicDocxExporter : IDocxDocumentExporter
{
    public const string RoundTripXmlNamespace = "urn:skilite:scholar:roundtrip:v1";
    private const string CustomPropertyFormatId = "{D5CDD505-2E9C-101B-9397-08002B2CF9AE}";
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public Task<long> ExportAsync(CompiledDocumentSnapshot snapshot, string outputPath, CancellationToken ct = default) =>
        ExportAsync(snapshot, outputPath, DocxExportMode.AcademicSubmission, roundTripManifest: null, ct);

    public Task<long> ExportAsync(
        CompiledDocumentSnapshot snapshot,
        string outputPath,
        DocxExportMode exportMode,
        DocxRoundTripManifest? roundTripManifest,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (string.IsNullOrWhiteSpace(outputPath)) throw new ArgumentException("Output path is required.", nameof(outputPath));
        ct.ThrowIfCancellationRequested();

        return Task.Run(() => ExportCore(snapshot, outputPath, exportMode, roundTripManifest, ct), ct);
    }

    private static long ExportCore(
        CompiledDocumentSnapshot snapshot,
        string outputPath,
        DocxExportMode exportMode,
        DocxRoundTripManifest? manifest,
        CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var tempPath = Path.Combine(dir ?? Path.GetTempPath(), $".{Path.GetFileName(outputPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var wordDoc = WordprocessingDocument.Create(tempPath, WordprocessingDocumentType.Document))
            {
                var mainPart = wordDoc.AddMainDocumentPart();
                mainPart.Document = new Document();
                var body = mainPart.Document.AppendChild(new Body());

                // Phase 7B.7 (GAP-07): Normalize PDF/URW/PostScript font names (e.g., NimbusRomNo9L-Regu -> Times New Roman)
                // so DOCX logical font properties always preserve the intended academic typeface.
                var p = snapshot.Profile with { FontFamily = AcademicFontNormalizer.Normalize(snapshot.Profile.FontFamily) };

                AddAcademicStyles(mainPart, p);
                var numbering = AddAcademicNumbering(mainPart);
                AddDocumentSettings(mainPart);
                int nextOrderedNumId = 2;

                var footerPart = mainPart.AddNewPart<FooterPart>();
                footerPart.Footer = BuildPageNumberFooter(p.FooterText, p.FontFamily);
                footerPart.Footer.Save();
                var footerRelId = mainPart.GetIdOfPart(footerPart);

                HeaderPart? headerPart = null;
                string? headerRelId = null;
                if (!string.IsNullOrWhiteSpace(p.HeaderText))
                {
                    headerPart = mainPart.AddNewPart<HeaderPart>();
                    headerPart.Header = BuildHeader(p.HeaderText, p.FontFamily);
                    headerPart.Header.Save();
                    headerRelId = mainPart.GetIdOfPart(headerPart);
                }
                var includeCover = snapshot.Request.IncludeCoverPage ?? (snapshot.Request.Scope == ExportScopeKind.CompleteProject && p.IncludeCoverPage);
                var includeToc = snapshot.Request.IncludeTableOfContents ?? (snapshot.Request.Scope == ExportScopeKind.CompleteProject && p.IncludeTableOfContents);
                var includeLof = snapshot.Request.IncludeListOfFigures ?? (snapshot.Request.Scope == ExportScopeKind.CompleteProject && p.IncludeListOfFigures);
                var includeLot = snapshot.Request.IncludeListOfTables ?? (snapshot.Request.Scope == ExportScopeKind.CompleteProject && p.IncludeListOfTables);
                var includeRefs = snapshot.Request.IncludeReferences ?? p.IncludeReferences;

                uint drawingId = 1;
                int bookmarkId = 1;
                var embedRoundTrip = exportMode == DocxExportMode.EditableResearchDocument && manifest is not null;
                var sectionBookmarkMap = manifest?.Sections.ToDictionary(s => s.SectionId, s => s.BookmarkName)
                    ?? new Dictionary<Guid, string>();

                // 1. Cover Page (Section 1 — hidden page number via TitlePage)
                if (includeCover)
                {
                    ct.ThrowIfCancellationRequested();
                    AppendCoverPage(body, p, snapshot.DocumentTitle);
                    // End Cover Section (no page number)
                    body.AppendChild(new Paragraph(new ParagraphProperties(
                        BuildSectionProperties(p, landscape: false, headerRelId: null, footerRelId: null, NumberFormatValues.LowerRoman, startPage: null, titlePage: true))));
                }

                // 2. Preliminary Pages (Section 2 — Roman numerals)
                var hasPrelim = false;
                if (snapshot.Request.Scope == ExportScopeKind.CompleteProject)
                {
                    if (p.IncludeTitlePage)
                    {
                        var titleLines = new List<string> { !string.IsNullOrWhiteSpace(p.ResearchTitle) ? p.ResearchTitle : snapshot.DocumentTitle };
                        if (!string.IsNullOrWhiteSpace(p.StudentName)) titleLines.Add($"By {p.StudentName}");
                        if (!string.IsNullOrWhiteSpace(p.InstitutionName)) titleLines.Add(p.InstitutionName);
                        if (!string.IsNullOrWhiteSpace(p.Department)) titleLines.Add(p.Department);
                        if (!string.IsNullOrWhiteSpace(p.SubmissionDate)) titleLines.Add(p.SubmissionDate);
                        AppendPrelimSection(body, "TITLE PAGE", string.Join("\n\n", titleLines), p);
                        hasPrelim = true;
                    }
                    if (p.IncludeDeclaration && !string.IsNullOrWhiteSpace(p.DeclarationText))
                    {
                        AppendPrelimSection(body, "DECLARATION", p.DeclarationText, p);
                        hasPrelim = true;
                    }
                    if (p.IncludeCertification && !string.IsNullOrWhiteSpace(p.CertificationText))
                    {
                        AppendPrelimSection(body, "CERTIFICATION", p.CertificationText, p);
                        hasPrelim = true;
                    }
                    if (p.IncludeDedication && !string.IsNullOrWhiteSpace(p.DedicationText))
                    {
                        AppendPrelimSection(body, "DEDICATION", p.DedicationText, p);
                        hasPrelim = true;
                    }
                    if (p.IncludeAcknowledgements && !string.IsNullOrWhiteSpace(p.AcknowledgementsText))
                    {
                        AppendPrelimSection(body, "ACKNOWLEDGEMENTS", p.AcknowledgementsText, p);
                        hasPrelim = true;
                    }
                    if (p.IncludeAbstract && !string.IsNullOrWhiteSpace(p.AbstractText))
                    {
                        AppendPrelimSection(body, "ABSTRACT", p.AbstractText, p);
                        hasPrelim = true;
                    }
                    if (p.IncludeListOfAbbreviations && p.Abbreviations is { Count: > 0 })
                    {
                        var abbrText = string.Join("\n", p.Abbreviations.Select(a => $"{a.Acronym} — {a.FullForm}"));
                        AppendPrelimSection(body, "LIST OF ABBREVIATIONS", abbrText, p);
                        hasPrelim = true;
                    }
                }

                if (includeToc)
                {
                    ct.ThrowIfCancellationRequested();
                    body.AppendChild(CreateStyledParagraph("TABLE OF CONTENTS", "Heading1", JustificationValues.Center, p));
                    // Updatable native Word TOC field (omits duplicate static fallback paragraphs so updating fields in Word never duplicates entries)
                    var tocPlaceholder = snapshot.TocEntries.Count > 0
                        ? $"Right-click and choose Update Field in Microsoft Word to refresh Table of Contents ({snapshot.TocEntries.Count} entries)."
                        : "Update Table of Contents in Microsoft Word (Right-click -> Update Field) for Word-specific pagination.";
                    body.AppendChild(CreateWordFieldParagraph($"TOC \\o \"1-{p.HeadingDepthForToc}\" \\h \\z \\u", tocPlaceholder));
                    body.AppendChild(CreatePageBreakParagraph());
                    hasPrelim = true;
                }

                if (includeLof && snapshot.Figures.Count > 0)
                {
                    body.AppendChild(CreateStyledParagraph("LIST OF FIGURES", "Heading1", JustificationValues.Center, p));
                    body.AppendChild(CreateWordFieldParagraph("TOC \\f F \\h \\z",
                        "Update this field in Word to calculate the List of Figures and Word page numbers."));
                    body.AppendChild(CreatePageBreakParagraph());
                    hasPrelim = true;
                }

                if (includeLot && snapshot.Tables.Count > 0)
                {
                    body.AppendChild(CreateStyledParagraph("LIST OF TABLES", "Heading1", JustificationValues.Center, p));
                    body.AppendChild(CreateWordFieldParagraph("TOC \\f T \\h \\z",
                        "Update this field in Word to calculate the List of Tables and Word page numbers."));
                    body.AppendChild(CreatePageBreakParagraph());
                    hasPrelim = true;
                }

                if (hasPrelim)
                {
                    // End Preliminary Section (Roman numerals) before Main Document (Arabic numerals)
                    body.AppendChild(new Paragraph(new ParagraphProperties(
                        BuildSectionProperties(p, landscape: false, headerRelId, footerRelId, NumberFormatValues.LowerRoman, p.PreliminaryStartPage, titlePage: false))));
                }

                // 3. Main Document Chapters & Sections (Arabic numerals)
                var figBySec = snapshot.Figures.GroupBy(f => f.SectionId).ToDictionary(g => g.Key, g => g.ToList());
                var figById = snapshot.Figures.ToDictionary(f => f.FigureAnchorId);
                var emittedFigures = new HashSet<Guid>();
                var tblBySec = snapshot.Tables.GroupBy(t => t.SectionId).ToDictionary(g => g.Key, g => g.ToList());
                var firstChapter = true;

                foreach (var sec in snapshot.Sections)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!sec.ParentSectionId.HasValue && p.ChapterPageBreaks && !firstChapter)
                    {
                        body.AppendChild(CreatePageBreakParagraph());
                    }
                    firstChapter = false;

                    var styleId = sec.NestingLevel switch
                    {
                        0 => "Heading1",
                        1 => "Heading2",
                        _ => "Heading3"
                    };
                    var headingPara = CreateStyledParagraph(sec.FullHeading, styleId, JustificationValues.Left, p, keepNext: true);
                    if (embedRoundTrip && sectionBookmarkMap.TryGetValue(sec.SectionId, out var secBmName))
                    {
                        WrapParagraphWithBookmark(headingPara, secBmName, ref bookmarkId);
                    }
                    body.AppendChild(headingPara);

                    var emittedAnchoredTableIds = new HashSet<Guid>();
                    var secAnchoredList = tblBySec.TryGetValue(sec.SectionId, out var aList) ? aList : [];

                    foreach (var blk in sec.Blocks)
                    {
                        if (blk.BlockType == "image")
                        {
                            if (blk.Image?.FigureAnchorId is { } figureId && figById.TryGetValue(figureId, out var inlineFigure)
                                && inlineFigure.SectionId == sec.SectionId && emittedFigures.Add(figureId))
                                AppendCompiledFigure(mainPart, body, inlineFigure, p, embedRoundTrip, ref drawingId, ref bookmarkId);
                            continue;
                        }

                        // Phase 7B.6C + 7B.7: Export inline structured tables as native editable Word <w:tbl> elements.
                        // Deduplicate by stable TableAnchorId first so two independently owned tables with identical
                        // visible text are never falsely dropped.
                        if (blk.BlockType == "table")
                        {
                            if (blk.TableRows is { Count: >= 1 })
                            {
                                if (blk.TableAnchorId.HasValue)
                                {
                                    var matchedAnchor = secAnchoredList.FirstOrDefault(a => a.TableAnchorId == blk.TableAnchorId.Value);
                                    if (matchedAnchor is not null && emittedAnchoredTableIds.Add(matchedAnchor.TableAnchorId))
                                    {
                                        var tblCaptionPara = CreateBodyParagraph($"{matchedAnchor.FormattedLabel}: {matchedAnchor.Caption}", p, JustificationValues.Left, bold: true, keepNext: true);
                                        WrapParagraphWithBookmark(tblCaptionPara, BuildBookmarkName("sk_tbl", matchedAnchor.TableAnchorId), ref bookmarkId);
                                        AppendIndexEntry(tblCaptionPara, $"{matchedAnchor.FormattedLabel}: {matchedAnchor.Caption}", "T");
                                        body.AppendChild(tblCaptionPara);
                                        body.AppendChild(BuildNativeWordTable(matchedAnchor, p, embedRoundTrip, ref bookmarkId));
                                        if (!string.IsNullOrWhiteSpace(matchedAnchor.SourceAttribution))
                                        {
                                            body.AppendChild(CreateBodyParagraph(matchedAnchor.SourceAttribution, p, JustificationValues.Left, italic: true, fontSizeOverridePt: p.BodyFontSizePt - 1.5));
                                        }
                                    }
                                    continue;
                                }

                                var inlineHeaders = blk.TableRows[0].VisibleCells;
                                var alreadyAnchored = secAnchoredList.Any(a =>
                                    !emittedAnchoredTableIds.Contains(a.TableAnchorId)
                                    && a.Headers.SequenceEqual(inlineHeaders, StringComparer.OrdinalIgnoreCase));
                                if (!alreadyAnchored)
                                {
                                    var inlineRows = blk.TableRows.Skip(1).Select(r => r.VisibleCells).ToList();
                                    var inlineTbl = new CompiledTableItem(
                                        TableAnchorId: Guid.Empty,
                                        SectionId: sec.SectionId,
                                        FormattedLabel: string.Empty,
                                        Caption: blk.TableCaption ?? string.Empty,
                                        SourceAttribution: blk.TableSourceAttribution ?? string.Empty,
                                        Headers: inlineHeaders,
                                        Rows: inlineRows,
                                        IsOutdated: false,
                                        IsLandscapeRecommended: inlineHeaders.Count >= 7,
                                        PageNumber: 0);
                                    if (!string.IsNullOrWhiteSpace(inlineTbl.Caption))
                                    {
                                        var captionParagraph = CreateBodyParagraph(inlineTbl.Caption, p, JustificationValues.Left, bold: true, keepNext: true);
                                        AppendIndexEntry(captionParagraph, inlineTbl.Caption, "T");
                                        body.AppendChild(captionParagraph);
                                    }
                                    body.AppendChild(BuildNativeWordTable(inlineTbl, p, embedRoundTrip, ref bookmarkId));
                                    if (!string.IsNullOrWhiteSpace(inlineTbl.SourceAttribution))
                                    {
                                        body.AppendChild(CreateBodyParagraph(inlineTbl.SourceAttribution, p, JustificationValues.Left, italic: true, fontSizeOverridePt: p.BodyFontSizePt - 1.5));
                                    }
                                }
                            }
                            continue;
                        }

                        // Phase 7B.7 (GAP-08): Emit internal academic subheadings (e.g. 3.2.1-3.2.4) using real Word
                        // Heading2/Heading3/Heading4 styles with OutlineLevel + KeepNext so Word Navigation Pane and TOC recognize them.
                        if (blk.BlockType is "heading1" or "heading2" or "heading3")
                        {
                            var subHeadingText = blk.Runs is { Count: > 0 } ? string.Concat(blk.Runs.Select(r => r.Text)).Trim() : string.Empty;
                            if (!string.IsNullOrWhiteSpace(subHeadingText))
                            {
                                var blockLevel = blk.BlockType switch { "heading1" => 1, "heading2" => 2, _ => 3 };
                                var effectiveLevel = Math.Clamp(Math.Max(sec.NestingLevel + 1, blockLevel), 1, 3);
                                var wordStyleId = effectiveLevel switch
                                {
                                    1 => "Heading2",
                                    2 => "Heading3",
                                    _ => "Heading4"
                                };
                                body.AppendChild(CreateStyledParagraph(subHeadingText, wordStyleId, JustificationValues.Left, p, keepNext: true));
                            }
                            continue;
                        }

                        if (blk.BlockType is "bullet_list" or "numbered_list" && blk.ListItems is { Count: > 0 })
                        {
                            int listNumId;
                            if (blk.BlockType == "numbered_list")
                            {
                                listNumId = AllocateOrderedListInstance(numbering, ref nextOrderedNumId);
                            }
                            else
                            {
                                listNumId = 1; // Bullet list instance
                            }

                            foreach (var itemRuns in blk.ListItems)
                            {
                                var itemPara = CreateRichBodyParagraph(itemRuns, p, JustificationValues.Left, prefix: null, embedRoundTrip, ref bookmarkId, leftIndentDxa: 0);
                                if (itemPara is not null)
                                {
                                    itemPara.ParagraphProperties ??= new ParagraphProperties();
                                    itemPara.ParagraphProperties.Append(new NumberingProperties(
                                        new NumberingLevelReference { Val = 0 },
                                        new NumberingId { Val = listNumId }));
                                    body.AppendChild(itemPara);
                                }
                            }
                            continue;
                        }

                        var align = blk.Alignment switch
                        {
                            "Center" => JustificationValues.Center,
                            "Right" => JustificationValues.Right,
                            "Left" => JustificationValues.Left,
                            _ => JustificationValues.Both
                        };

                        if (blk.Runs is { Count: > 0 })
                        {
                            var richPara = CreateRichBodyParagraph(blk.Runs, p, align, prefix: null, embedRoundTrip, ref bookmarkId);
                            if (richPara is not null) body.AppendChild(richPara);
                        }
                    }

                    // Embedded High-Resolution Figures
                    if (figBySec.TryGetValue(sec.SectionId, out var secFigs))
                    {
                        foreach (var fig in secFigs)
                        {
                            if (emittedFigures.Add(fig.FigureAnchorId))
                                AppendCompiledFigure(mainPart, body, fig, p, embedRoundTrip, ref drawingId, ref bookmarkId);
                        }
                    }

                    // Native Editable Word Tables with Repeated Header Rows (skip any already emitted inline by TableAnchorId)
                    foreach (var tbl in secAnchoredList)
                    {
                        if (!emittedAnchoredTableIds.Add(tbl.TableAnchorId)) continue;
                        var tblCaptionPara = CreateBodyParagraph($"{tbl.FormattedLabel}: {tbl.Caption}", p, JustificationValues.Left, bold: true, keepNext: true);
                        WrapParagraphWithBookmark(tblCaptionPara, BuildBookmarkName("sk_tbl", tbl.TableAnchorId), ref bookmarkId);
                        AppendIndexEntry(tblCaptionPara, $"{tbl.FormattedLabel}: {tbl.Caption}", "T");
                        body.AppendChild(tblCaptionPara);
                        body.AppendChild(BuildNativeWordTable(tbl, p, embedRoundTrip, ref bookmarkId));
                        if (!string.IsNullOrWhiteSpace(tbl.SourceAttribution))
                        {
                            var tblSrcPara = CreateBodyParagraph(tbl.SourceAttribution, p, JustificationValues.Left, italic: true, fontSizeOverridePt: p.BodyFontSizePt - 1.5);
                            if (embedRoundTrip) WrapParagraphWithBookmark(tblSrcPara, BuildBookmarkName("sk_src", tbl.TableAnchorId), ref bookmarkId);
                            body.AppendChild(tblSrcPara);
                        }
                    }
                }

                // 4. References / Bibliography (structured runs with italics, hanging indent, and clickable DOI/URL hyperlinks)
                if (includeRefs && snapshot.Bibliography.Count > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    if (snapshot.Sections.Count > 0 || includeCover || hasPrelim)
                    {
                        body.AppendChild(CreatePageBreakParagraph());
                    }
                    body.AppendChild(CreateStyledParagraph("REFERENCES", "Heading1", JustificationValues.Left, p, keepNext: true));
                    foreach (var entry in snapshot.Bibliography)
                    {
                        body.AppendChild(CreateBibliographyParagraph(mainPart, entry, p));
                    }
                }

                // Final Main Section Properties (Arabic numerals)
                body.AppendChild(BuildSectionProperties(
                    p, p.Orientation == PageOrientationKind.Landscape, headerRelId, footerRelId,
                    NumberFormatValues.Decimal, p.MainStartPage, titlePage: false));

                if (embedRoundTrip && manifest is not null)
                {
                    EmbedRoundTripCustomXmlPart(mainPart, manifest);
                    EmbedRoundTripCustomProperties(wordDoc, manifest);
                }

                NormalizePropertyOrder(wordDoc);
                var schemaError = new DocumentFormat.OpenXml.Validation.OpenXmlValidator { MaxNumberOfErrors = 1 }
                    .Validate(wordDoc).FirstOrDefault();
                if (schemaError is not null)
                    throw new InvalidOperationException($"The generated Word package failed validation: {schemaError.Description} Existing output was preserved.");
            }

            ct.ThrowIfCancellationRequested();
            File.Move(tempPath, outputPath, overwrite: true);
            return new FileInfo(outputPath).Length;
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* best-effort cleanup */ }
            }
        }
    }

    private static void AddAcademicStyles(MainDocumentPart mainPart, DocumentExportProfileDto p)
    {
        var stylesPart = mainPart.AddNewPart<StyleDefinitionsPart>();
        var styles = new Styles();
        var bodyHalfPt = ((int)Math.Round(p.BodyFontSizePt * 2)).ToString();

        styles.Append(new DocDefaults(
            new RunPropertiesDefault(
                new RunPropertiesBaseStyle(
                    new RunFonts { Ascii = p.FontFamily, HighAnsi = p.FontFamily, ComplexScript = p.FontFamily, EastAsia = p.FontFamily },
                    new FontSize { Val = bodyHalfPt },
                    new FontSizeComplexScript { Val = bodyHalfPt }))));

        styles.Append(
            CreateStyle("Normal", "Normal", p.FontFamily, bodyHalfPt, bold: false, "0F172A", outlineLevel: null),
            CreateStyle("Heading1", "heading 1", p.FontFamily, ((int)Math.Round((p.BodyFontSizePt + 3) * 2)).ToString(), bold: true, "142238", outlineLevel: 0),
            CreateStyle("Heading2", "heading 2", p.FontFamily, ((int)Math.Round((p.BodyFontSizePt + 1.5) * 2)).ToString(), bold: true, "1E3A5F", outlineLevel: 1),
            CreateStyle("Heading3", "heading 3", p.FontFamily, ((int)Math.Round((p.BodyFontSizePt + 0.5) * 2)).ToString(), bold: true, "334155", outlineLevel: 2),
            CreateStyle("Heading4", "heading 4", p.FontFamily, bodyHalfPt, bold: true, "475569", outlineLevel: 3));

        stylesPart.Styles = styles;
        stylesPart.Styles.Save();
    }

    private static void NormalizePropertyOrder(WordprocessingDocument document)
    {
        var seen = new HashSet<Uri>();
        void Visit(OpenXmlPartContainer container)
        {
            foreach (var relationship in container.Parts)
            {
                var part = relationship.OpenXmlPart;
                if (!seen.Add(part.Uri)) continue;
                if (part.RootElement is { } root)
                {
                    // SDK AddChild follows each property's schema particle. Formatting options
                    // may be collected in UI order, but emitted OOXML must use schema order.
                    foreach (var properties in root.Descendants<OpenXmlCompositeElement>().Where(e =>
                                 e.NamespaceUri == "http://schemas.openxmlformats.org/wordprocessingml/2006/main" &&
                                 e.LocalName is "pPr" or "rPr" or "sectPr" or "tcPr" or "trPr" or "tblPr" or "tblBorders" or "tcMar").ToArray())
                    {
                        var children = properties.ChildElements.ToArray();
                        properties.RemoveAllChildren();
                        foreach (var child in children) properties.AddChild(child, true);
                    }
                    root.Save();
                }
                Visit(part);
            }
        }
        Visit(document);
    }

    private static Style CreateStyle(string id, string name, string fontFamily, string halfPt, bool bold, string colorHex, int? outlineLevel)
    {
        var rPr = new StyleRunProperties(
            new RunFonts { Ascii = fontFamily, HighAnsi = fontFamily, ComplexScript = fontFamily, EastAsia = fontFamily },
            new FontSize { Val = halfPt },
            new Color { Val = colorHex });
        if (bold) rPr.Append(new Bold());

        var pPr = new StyleParagraphProperties();
        if (outlineLevel.HasValue)
        {
            pPr.Append(new KeepNext(), new OutlineLevel { Val = outlineLevel.Value });
        }

        return new Style(
            new StyleName { Val = name },
            new PrimaryStyle(),
            pPr,
            rPr)
        {
            Type = StyleValues.Paragraph,
            StyleId = id,
            Default = id == "Normal"
        };
    }

    private static Numbering AddAcademicNumbering(MainDocumentPart mainPart)
    {
        var numPart = mainPart.AddNewPart<NumberingDefinitionsPart>();
        var numbering = new Numbering(
            // AbstractNum 1: Bulleted list
            new AbstractNum(
                new Level(
                    new NumberingFormat { Val = NumberFormatValues.Bullet },
                    new LevelText { Val = "•" },
                    new LevelJustification { Val = LevelJustificationValues.Left },
                    new PreviousParagraphProperties(new Indentation { Left = "720", Hanging = "360" })
                ) { LevelIndex = 0 }
            ) { AbstractNumberId = 1 },
            // AbstractNum 2: Decimal ordered list (1., 2., 3., ...)
            new AbstractNum(
                new Level(
                    new StartNumberingValue { Val = 1 },
                    new NumberingFormat { Val = NumberFormatValues.Decimal },
                    new LevelText { Val = "%1." },
                    new LevelJustification { Val = LevelJustificationValues.Left },
                    new PreviousParagraphProperties(new Indentation { Left = "720", Hanging = "360" })
                ) { LevelIndex = 0 }
            ) { AbstractNumberId = 2 },
            // NumId 1 -> Bullet list
            new NumberingInstance(new AbstractNumId { Val = 1 }) { NumberID = 1 }
        );
        numPart.Numbering = numbering;
        return numbering;
    }

    private static int AllocateOrderedListInstance(Numbering numbering, ref int nextOrderedNumId)
    {
        var numId = nextOrderedNumId++;
        numbering.Append(new NumberingInstance(
            new AbstractNumId { Val = 2 },
            new LevelOverride(new StartOverrideNumberingValue { Val = 1 }) { LevelIndex = 0 }
        ) { NumberID = numId });
        return numId;
    }

    private static void AddDocumentSettings(MainDocumentPart mainPart)
    {
        var settingsPart = mainPart.AddNewPart<DocumentSettingsPart>();
        settingsPart.Settings = new DocumentFormat.OpenXml.Wordprocessing.Settings(new UpdateFieldsOnOpen { Val = true });
        settingsPart.Settings.Save();
    }

    private static void AppendCoverPage(Body body, DocumentExportProfileDto p, string? fallbackDocumentTitle)
    {
        if (!string.IsNullOrWhiteSpace(p.InstitutionName))
            body.AppendChild(CreateBodyParagraph(p.InstitutionName.ToUpperInvariant(), p, JustificationValues.Center, bold: true, fontSizeOverridePt: 16));
        if (!string.IsNullOrWhiteSpace(p.Faculty))
            body.AppendChild(CreateBodyParagraph(p.Faculty.ToUpperInvariant(), p, JustificationValues.Center, bold: true, fontSizeOverridePt: 13));
        if (!string.IsNullOrWhiteSpace(p.Department))
            body.AppendChild(CreateBodyParagraph(p.Department.ToUpperInvariant(), p, JustificationValues.Center, fontSizeOverridePt: 12));

        body.AppendChild(CreateBodyParagraph(" ", p, JustificationValues.Center));
        var effectiveTitle = !string.IsNullOrWhiteSpace(p.ResearchTitle)
            ? p.ResearchTitle
            : (!string.IsNullOrWhiteSpace(fallbackDocumentTitle) ? fallbackDocumentTitle : "ACADEMIC RESEARCH PROJECT");
        body.AppendChild(CreateBodyParagraph(effectiveTitle.ToUpperInvariant(), p, JustificationValues.Center, bold: true, fontSizeOverridePt: 17));
        body.AppendChild(CreateBodyParagraph(" ", p, JustificationValues.Center));

        if (!string.IsNullOrWhiteSpace(p.StudentName))
            body.AppendChild(CreateBodyParagraph($"BY {p.StudentName}", p, JustificationValues.Center, bold: true, fontSizeOverridePt: 13));
        if (!string.IsNullOrWhiteSpace(p.IndexNumber))
            body.AppendChild(CreateBodyParagraph($"({p.IndexNumber})", p, JustificationValues.Center, fontSizeOverridePt: 12));

        if (!string.IsNullOrWhiteSpace(p.Qualification) || !string.IsNullOrWhiteSpace(p.Programme))
            body.AppendChild(CreateBodyParagraph($"Submitted in partial fulfilment of the requirements for {p.Qualification} in {p.Programme}".Trim(), p, JustificationValues.Center, italic: true));

        if (!string.IsNullOrWhiteSpace(p.SupervisorName))
            body.AppendChild(CreateBodyParagraph($"SUPERVISOR: {p.SupervisorName}", p, JustificationValues.Center, bold: true));
        if (!string.IsNullOrWhiteSpace(p.AcademicYear))
            body.AppendChild(CreateBodyParagraph($"ACADEMIC YEAR: {p.AcademicYear}", p, JustificationValues.Center));
        if (!string.IsNullOrWhiteSpace(p.SubmissionDate))
            body.AppendChild(CreateBodyParagraph(p.SubmissionDate.ToUpperInvariant(), p, JustificationValues.Center, bold: true));
    }

    private static void AppendPrelimSection(Body body, string title, string text, DocumentExportProfileDto p)
    {
        body.AppendChild(CreateStyledParagraph(title, "Heading1", JustificationValues.Center, p, keepNext: true));
        foreach (var para in text.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            body.AppendChild(CreateBodyParagraph(para, p, JustificationValues.Both));
        }
        body.AppendChild(CreatePageBreakParagraph());
    }

    private static Paragraph CreateStyledParagraph(string text, string styleId, JustificationValues align, DocumentExportProfileDto p, bool keepNext = false)
    {
        var pPr = new ParagraphProperties(
            new ParagraphStyleId { Val = styleId },
            new Justification { Val = align },
            new SpacingBetweenLines { Before = "200", After = "120" },
            new KeepNext());
        var rPr = new RunProperties(
            new RunFonts { Ascii = p.FontFamily, HighAnsi = p.FontFamily, ComplexScript = p.FontFamily, EastAsia = p.FontFamily });
        return new Paragraph(pPr, new Run(rPr, new Text(text) { Space = SpaceProcessingModeValues.Preserve }));
    }

    private static Paragraph CreateBodyParagraph(
        string text, DocumentExportProfileDto p, JustificationValues align,
        bool bold = false, bool italic = false, bool keepNext = false, bool hangingIndent = false, double? fontSizeOverridePt = null)
    {
        var lineVal = ((int)Math.Round(p.LineSpacing * 240)).ToString();
        var afterVal = ((int)Math.Round(p.ParagraphSpacingAfterPt * 20)).ToString();
        var pPr = new ParagraphProperties(
            new Justification { Val = align },
            new SpacingBetweenLines { Line = lineVal, LineRule = LineSpacingRuleValues.Auto, After = afterVal },
            new WidowControl());

        if (keepNext) pPr.Append(new KeepNext());
        if (hangingIndent)
        {
            pPr.Append(new Indentation { Left = "720", Hanging = "720" });
        }
        else if (p.FirstLineIndentInches > 0 && align == JustificationValues.Both)
        {
            pPr.Append(new Indentation { FirstLine = ((int)Math.Round(p.FirstLineIndentInches * 1440)).ToString() });
        }

        var fontPt = fontSizeOverridePt ?? p.BodyFontSizePt;
        var rPr = new RunProperties(
            new RunFonts { Ascii = p.FontFamily, HighAnsi = p.FontFamily, ComplexScript = p.FontFamily, EastAsia = p.FontFamily },
            new FontSize { Val = ((int)Math.Round(fontPt * 2)).ToString() });
        if (bold) rPr.Append(new Bold());
        if (italic) rPr.Append(new Italic());

        return new Paragraph(pPr, new Run(rPr, new Text(text) { Space = SpaceProcessingModeValues.Preserve }));
    }

    /// <summary>
    /// Renders a structured bibliography entry with hanging indentation (720 dxa = 0.5 in),
    /// preserved style-specific italics (journal/book titles, volumes), and clickable OpenXML hyperlinks
    /// for DOI and URL tokens.
    /// </summary>
    private static Paragraph CreateBibliographyParagraph(MainDocumentPart mainPart, CompiledBibliographyEntry entry, DocumentExportProfileDto p)
    {
        var lineVal = ((int)Math.Round(p.LineSpacing * 240)).ToString();
        var afterVal = ((int)Math.Round(Math.Max(4.0, p.ParagraphSpacingAfterPt) * 20)).ToString();
        var pPr = new ParagraphProperties(
            new Justification { Val = JustificationValues.Left },
            new SpacingBetweenLines { After = afterVal, Line = lineVal, LineRule = LineSpacingRuleValues.Auto },
            new Indentation { Left = "720", Hanging = "720" },
            new WidowControl());

        var para = new Paragraph(pPr);
        var fontHalfPt = ((int)Math.Round(p.BodyFontSizePt * 2)).ToString();

        var sourceRuns = entry.Runs is { Count: > 0 }
            ? entry.Runs
            : [new StructuredInlineRun(entry.FormattedReference)];

        foreach (var r in sourceRuns)
        {
            if (string.IsNullOrEmpty(r.Text)) continue;
            AppendTextWithHyperlinks(mainPart, para, r.Text, p.FontFamily, fontHalfPt, r.Bold, r.Italic);
        }

        return para;
    }

    private static void AppendTextWithHyperlinks(
        MainDocumentPart mainPart, Paragraph para, string text,
        string fontFamily, string fontHalfPt, bool bold, bool italic)
    {
        var matches = System.Text.RegularExpressions.Regex.Matches(text, @"https?://[^\s<>""]+|\b10\.\d{4,9}/[^\s<>""]+");
        if (matches.Count == 0)
        {
            para.Append(BuildFormattedRun(text, fontFamily, fontHalfPt, bold, italic, isHyperlink: false));
            return;
        }

        var cursor = 0;
        foreach (System.Text.RegularExpressions.Match m in matches)
        {
            if (m.Index > cursor)
            {
                para.Append(BuildFormattedRun(text[cursor..m.Index], fontFamily, fontHalfPt, bold, italic, isHyperlink: false));
            }

            var rawUrl = m.Value.TrimEnd('.', ',', ';');
            foreach (var pair in new[] { (Open: '(', Close: ')'), (Open: '[', Close: ']') })
                while (rawUrl.EndsWith(pair.Close) && rawUrl.Count(c => c == pair.Close) > rawUrl.Count(c => c == pair.Open))
                    rawUrl = rawUrl[..^1];
            var trailing = m.Value[rawUrl.Length..];

            // Numeric styles display bare DOI text. Its target is still the same authoritative identifier.
            var targetUrl = rawUrl.StartsWith("10.", StringComparison.Ordinal) ? "https://doi.org/" + rawUrl : rawUrl;
            if (Uri.TryCreate(targetUrl, UriKind.Absolute, out var uri))
            {
                var rel = mainPart.AddHyperlinkRelationship(uri, isExternal: true);
                para.Append(new Hyperlink(BuildFormattedRun(rawUrl, fontFamily, fontHalfPt, bold, italic, isHyperlink: true))
                {
                    Id = rel.Id
                });
            }
            else
            {
                para.Append(BuildFormattedRun(rawUrl, fontFamily, fontHalfPt, bold, italic, isHyperlink: false));
            }

            if (!string.IsNullOrEmpty(trailing))
            {
                para.Append(BuildFormattedRun(trailing, fontFamily, fontHalfPt, bold, italic, isHyperlink: false));
            }

            cursor = m.Index + m.Length;
        }

        if (cursor < text.Length)
        {
            para.Append(BuildFormattedRun(text[cursor..], fontFamily, fontHalfPt, bold, italic, isHyperlink: false));
        }
    }

    private static Run BuildFormattedRun(string text, string fontFamily, string fontHalfPt, bool bold, bool italic, bool isHyperlink)
    {
        var rPr = new RunProperties(
            new RunFonts { Ascii = fontFamily, HighAnsi = fontFamily, ComplexScript = fontFamily, EastAsia = fontFamily },
            new FontSize { Val = fontHalfPt });
        if (bold) rPr.Append(new Bold());
        if (italic) rPr.Append(new Italic());
        if (isHyperlink)
        {
            rPr.Append(new Color { Val = "1D4ED8" });
            rPr.Append(new Underline { Val = UnderlineValues.Single });
        }
        return new Run(rPr, new Text(text) { Space = SpaceProcessingModeValues.Preserve });
    }

    private static Paragraph CreatePageBreakParagraph() =>
        new(new Run(new Break { Type = BreakValues.Page }));

    private static Paragraph CreateWordFieldParagraph(string fieldInstruction, string cachedText) =>
        new(
            new Run(new FieldChar { FieldCharType = FieldCharValues.Begin }),
            new Run(new FieldCode($" {fieldInstruction} ") { Space = SpaceProcessingModeValues.Preserve }),
            new Run(new FieldChar { FieldCharType = FieldCharValues.Separate }),
            new Run(new Text(cachedText) { Space = SpaceProcessingModeValues.Preserve }),
            new Run(new FieldChar { FieldCharType = FieldCharValues.End }));

    private static Table BuildNativeWordTable(CompiledTableItem tbl, DocumentExportProfileDto p, bool embedCitations, ref int bookmarkId)
    {
        var table = new Table();
        var borders = new TableBorders(
            new TopBorder { Val = BorderValues.Single, Size = 6, Color = "142238" },
            new BottomBorder { Val = BorderValues.Single, Size = 6, Color = "142238" },
            new LeftBorder { Val = BorderValues.Single, Size = 4, Color = "CBD5E1" },
            new RightBorder { Val = BorderValues.Single, Size = 4, Color = "CBD5E1" },
            new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4, Color = "CBD5E1" },
            new InsideVerticalBorder { Val = BorderValues.Single, Size = 4, Color = "CBD5E1" });

        table.AppendChild(new TableProperties(
            new TableWidth { Width = "5000", Type = TableWidthUnitValues.Pct },
            borders));
        // Use the same content proportions as PDF, expressed in native editable Word grid widths.
        var columnWidths = AcademicTableLayout.ColumnWidths(tbl, 9000);
        var numericColumns = AcademicTableLayout.NumericColumns(tbl);
        table.AppendChild(new TableGrid(columnWidths.Select(w => new GridColumn
        {
            Width = Math.Round(w).ToString(System.Globalization.CultureInfo.InvariantCulture)
        })));

        // Repeated Header Row
        var headerRow = new TableRow(new TableRowProperties(new CantSplit(), new TableHeader()));
        for (var c = 0; c < tbl.Headers.Count; c++)
        {
            var sourceRuns = tbl.StructuredRows is { Count: > 0 } && c < tbl.StructuredRows[0].Cells.Count
                ? tbl.StructuredRows[0].GetCellRuns(c) : [new StructuredInlineRun(tbl.Headers[c])];
            var runs = sourceRuns.Select(run => run with { Bold = true, FontSizePt = run.FontSizePt ?? 10.0 }).ToArray();
            var paragraph = CreateRichBodyParagraph(runs, p, JustificationValues.Left, null, embedCitations, ref bookmarkId) ?? new Paragraph();
            foreach (var run in paragraph.Elements<Run>()) run.RunProperties?.Append(new Color { Val = "FFFFFF" });
            var cell = new TableCell(new TableCellProperties(
                new TableCellWidth { Width = Math.Round(columnWidths[c]).ToString(System.Globalization.CultureInfo.InvariantCulture), Type = TableWidthUnitValues.Dxa },
                new Shading { Val = ShadingPatternValues.Clear, Fill = "142238" },
                new TableCellMargin(new TopMargin { Width = "80", Type = TableWidthUnitValues.Dxa }, new BottomMargin { Width = "80", Type = TableWidthUnitValues.Dxa }, new LeftMargin { Width = "100", Type = TableWidthUnitValues.Dxa }, new RightMargin { Width = "100", Type = TableWidthUnitValues.Dxa })), paragraph);
            headerRow.Append(cell);
        }
        table.Append(headerRow);

        // Data Rows
        for (var r = 0; r < tbl.Rows.Count; r++)
        {
            // Word may split exceptionally long rows across pages. Forcing CantSplit loses
            // readable layout when a single logical row exceeds a whole printable page.
            var dataRow = new TableRow();
            var fill = r % 2 == 1 ? "F8FAFC" : "FFFFFF";
            var rowCells = tbl.Rows[r];
            for (var c = 0; c < tbl.Headers.Count; c++)
            {
                var val = c < rowCells.Count ? rowCells[c] : string.Empty;
                var sourceRuns = tbl.StructuredRows is { } rich && r + 1 < rich.Count && c < rich[r + 1].Cells.Count
                    ? rich[r + 1].GetCellRuns(c) : [new StructuredInlineRun(val ?? string.Empty)];
                var runs = sourceRuns.Select(run => run with { FontSizePt = run.FontSizePt ?? 9.5 }).ToArray();
                var paragraph = CreateRichBodyParagraph(runs, p, numericColumns[c] ? JustificationValues.Right : JustificationValues.Left, null, embedCitations, ref bookmarkId) ?? new Paragraph();
                var cell = new TableCell(new TableCellProperties(
                    new TableCellWidth { Width = Math.Round(columnWidths[c]).ToString(System.Globalization.CultureInfo.InvariantCulture), Type = TableWidthUnitValues.Dxa },
                    new Shading { Val = ShadingPatternValues.Clear, Fill = fill },
                    new TableCellMargin(new TopMargin { Width = "70", Type = TableWidthUnitValues.Dxa }, new BottomMargin { Width = "70", Type = TableWidthUnitValues.Dxa }, new LeftMargin { Width = "100", Type = TableWidthUnitValues.Dxa }, new RightMargin { Width = "100", Type = TableWidthUnitValues.Dxa })), paragraph);
                dataRow.Append(cell);
            }
            table.Append(dataRow);
        }

        return table;
    }

    private static void AppendCompiledFigure(MainDocumentPart mainPart, Body body, CompiledFigureItem figure,
        DocumentExportProfileDto profile, bool editable, ref uint drawingId, ref int bookmarkId)
    {
        if (figure.PngBytes is { Length: > 0 })
            AppendEmbeddedPng(mainPart, body, figure.PngBytes, figure.WidthPx, figure.HeightPx, figure.Caption, ref drawingId);
        var caption = CreateBodyParagraph($"{figure.FormattedLabel}: {figure.Caption}", profile, JustificationValues.Center, bold: true, keepNext: false);
        WrapParagraphWithBookmark(caption, BuildBookmarkName("sk_fig", figure.FigureAnchorId), ref bookmarkId);
        AppendIndexEntry(caption, $"{figure.FormattedLabel}: {figure.Caption}", "F");
        body.AppendChild(caption);
        if (!string.IsNullOrWhiteSpace(figure.SourceAttribution))
        {
            var attribution = CreateBodyParagraph(figure.SourceAttribution, profile, JustificationValues.Center, italic: true,
                fontSizeOverridePt: profile.BodyFontSizePt - 1.5);
            if (editable) WrapParagraphWithBookmark(attribution, BuildBookmarkName("sk_src", figure.FigureAnchorId), ref bookmarkId);
            body.AppendChild(attribution);
        }
    }

    private static void AppendIndexEntry(Paragraph paragraph, string label, string identifier)
    {
        // TC entries let Word compute its own list pages. User text remains a quoted field
        // argument and cannot introduce field switches or an external document reference.
        var safeLabel = label.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace('\r', ' ').Replace('\n', ' ');
        paragraph.AppendChild(new SimpleField { Instruction = $"TC \"{safeLabel}\" \\f {identifier} \\l 1" });
    }

    private static void AppendEmbeddedPng(MainDocumentPart mainPart, Body body, byte[] pngBytes, int wPx, int hPx, string altText, ref uint drawingId)
    {
        var isJpeg = SkiliteScholar.Infrastructure.Writer.VisualRasterMetadata.TryReadJpeg(pngBytes, out _, out _, out _);
        var imagePart = mainPart.AddImagePart(isJpeg ? ImagePartType.Jpeg : ImagePartType.Png);
        using (var ms = new MemoryStream(pngBytes))
        {
            imagePart.FeedData(ms);
        }
        var relId = mainPart.GetIdOfPart(imagePart);

        // Scale to fit ~5.8 inches max width while preserving exact aspect ratio (914400 EMU = 1 inch)
        const long maxWidthEmu = 5303520L; // 5.8 in
        const long maxHeightEmu = 4114800L; // 4.5 in
        var aspect = (wPx > 0 && hPx > 0) ? (double)wPx / hPx : 1.5;
        var cx = maxWidthEmu;
        var cy = (long)(cx / aspect);
        if (cy > maxHeightEmu)
        {
            cy = maxHeightEmu;
            cx = (long)(cy * aspect);
        }

        var id = drawingId++;
        var drawing = new Drawing(
            new DW.Inline(
                new DW.Extent { Cx = cx, Cy = cy },
                new DW.EffectExtent { LeftEdge = 0L, TopEdge = 0L, RightEdge = 0L, BottomEdge = 0L },
                new DW.DocProperties { Id = id, Name = $"Figure_{id}", Description = altText },
                new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
                new A.Graphic(
                    new A.GraphicData(
                        new PIC.Picture(
                            new PIC.NonVisualPictureProperties(
                                new PIC.NonVisualDrawingProperties { Id = id, Name = $"Figure_{id}.png" },
                                new PIC.NonVisualPictureDrawingProperties()),
                            new PIC.BlipFill(
                                new A.Blip { Embed = relId },
                                new A.Stretch(new A.FillRectangle())),
                            new PIC.ShapeProperties(
                                new A.Transform2D(new A.Offset { X = 0L, Y = 0L }, new A.Extents { Cx = cx, Cy = cy }),
                                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })))
                    { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }))
            { DistanceFromTop = 0U, DistanceFromBottom = 0U, DistanceFromLeft = 0U, DistanceFromRight = 0U });

        body.AppendChild(new Paragraph(
            new ParagraphProperties(new Justification { Val = JustificationValues.Center }, new KeepNext()),
            new Run(drawing)));
    }

    private static Header BuildHeader(string headerText, string fontFamily) =>
        new(new Paragraph(
            new ParagraphProperties(new Justification { Val = JustificationValues.Right }),
            new Run(new RunProperties(new FontSize { Val = "18" }, new Color { Val = "64748B" }, new RunFonts { Ascii = fontFamily, HighAnsi = fontFamily, ComplexScript = fontFamily, EastAsia = fontFamily }),
                new Text(headerText) { Space = SpaceProcessingModeValues.Preserve })));

    private static Footer BuildPageNumberFooter(string footerText, string fontFamily)
    {
        var p = new Paragraph(new ParagraphProperties(new Justification { Val = JustificationValues.Center }));
        if (!string.IsNullOrWhiteSpace(footerText))
        {
            p.Append(new Run(new RunProperties(new FontSize { Val = "18" }, new Color { Val = "64748B" }, new RunFonts { Ascii = fontFamily, HighAnsi = fontFamily, ComplexScript = fontFamily, EastAsia = fontFamily }),
                new Text($"{footerText}   |   ") { Space = SpaceProcessingModeValues.Preserve }));
        }
        p.Append(
            new Run(new RunProperties(new RunFonts { Ascii = fontFamily, HighAnsi = fontFamily, ComplexScript = fontFamily, EastAsia = fontFamily }), new FieldChar { FieldCharType = FieldCharValues.Begin }),
            new Run(new RunProperties(new RunFonts { Ascii = fontFamily, HighAnsi = fontFamily, ComplexScript = fontFamily, EastAsia = fontFamily }), new FieldCode(" PAGE ") { Space = SpaceProcessingModeValues.Preserve }),
            new Run(new RunProperties(new RunFonts { Ascii = fontFamily, HighAnsi = fontFamily, ComplexScript = fontFamily, EastAsia = fontFamily }), new FieldChar { FieldCharType = FieldCharValues.Separate }),
            new Run(new RunProperties(new RunFonts { Ascii = fontFamily, HighAnsi = fontFamily, ComplexScript = fontFamily, EastAsia = fontFamily }), new Text("1")),
            new Run(new RunProperties(new RunFonts { Ascii = fontFamily, HighAnsi = fontFamily, ComplexScript = fontFamily, EastAsia = fontFamily }), new FieldChar { FieldCharType = FieldCharValues.End }));
        return new Footer(p);
    }

    private static SectionProperties BuildSectionProperties(
        DocumentExportProfileDto p,
        bool landscape,
        string? headerRelId,
        string? footerRelId,
        NumberFormatValues numFmt,
        int? startPage,
        bool titlePage)
    {
        var (wPt, hPt) = AcademicDocumentCompiler.GetPageDimensionsPt(p.PaperSize, landscape);
        var secPr = new SectionProperties();

        if (!string.IsNullOrEmpty(headerRelId))
        {
            secPr.Append(new HeaderReference { Type = HeaderFooterValues.Default, Id = headerRelId });
        }
        if (!string.IsNullOrEmpty(footerRelId))
        {
            secPr.Append(new FooterReference { Type = HeaderFooterValues.Default, Id = footerRelId });
        }

        secPr.Append(new PageSize
        {
            Width = (uint)Math.Round(wPt * 20),
            Height = (uint)Math.Round(hPt * 20),
            Orient = landscape ? PageOrientationValues.Landscape : PageOrientationValues.Portrait
        });

        secPr.Append(new PageMargin
        {
            Top = (int)Math.Round(p.MarginTopInches * 1440),
            Bottom = (int)Math.Round(p.MarginBottomInches * 1440),
            Left = (uint)Math.Round(p.MarginLeftInches * 1440),
            Right = (uint)Math.Round(p.MarginRightInches * 1440),
            Header = 720U,
            Footer = 720U
        });

        var pageNumType = new PageNumberType { Format = numFmt };
        if (startPage.HasValue) pageNumType.Start = startPage.Value;
        secPr.Append(pageNumType);

        if (titlePage)
        {
            secPr.Append(new TitlePage());
        }

        return secPr;
    }

    public static string BuildBookmarkName(string prefix, Guid id) =>
        $"{prefix}_{id:N}"[..Math.Min(39, prefix.Length + 1 + 32)];

    internal static IEnumerable<string> BookmarkAliases(string prefix, Guid id)
    {
        yield return BuildBookmarkName(prefix, id);
        yield return $"{prefix}_{id:N}"[..Math.Min(39, prefix.Length + 1 + 16)];
    }

    private static void WrapParagraphWithBookmark(Paragraph paragraph, string bookmarkName, ref int bookmarkId)
    {
        var idStr = (bookmarkId++).ToString();
        var bmStart = new BookmarkStart { Id = idStr, Name = bookmarkName };
        var bmEnd = new BookmarkEnd { Id = idStr };
        var pPr = paragraph.GetFirstChild<ParagraphProperties>();
        if (pPr is not null)
        {
            paragraph.InsertAfter(bmStart, pPr);
        }
        else
        {
            paragraph.PrependChild(bmStart);
        }
        paragraph.AppendChild(bmEnd);
    }

    private static Paragraph? CreateRichBodyParagraph(
        IReadOnlyList<StructuredInlineRun> runs,
        DocumentExportProfileDto p,
        JustificationValues align,
        string? prefix,
        bool embedCitationBookmarks,
        ref int bookmarkId,
        int leftIndentDxa = 0)
    {
        var combined = string.Concat(runs.Select(r => r.Text));
        if (string.IsNullOrWhiteSpace(combined)) return null;

        var lineVal = ((int)Math.Round(p.LineSpacing * 240)).ToString();
        var afterVal = ((int)Math.Round(p.ParagraphSpacingAfterPt * 20)).ToString();
        var pPr = new ParagraphProperties(
            new Justification { Val = align },
            new SpacingBetweenLines { Line = lineVal, LineRule = LineSpacingRuleValues.Auto, After = afterVal },
            new WidowControl());

        if (leftIndentDxa > 0)
        {
            pPr.Append(new Indentation { Left = leftIndentDxa.ToString() });
        }
        else if (p.FirstLineIndentInches > 0 && align == JustificationValues.Both)
        {
            pPr.Append(new Indentation { FirstLine = ((int)Math.Round(p.FirstLineIndentInches * 1440)).ToString() });
        }

        var para = new Paragraph(pPr);
        if (!string.IsNullOrEmpty(prefix))
        {
            var prPr = new RunProperties(
                new RunFonts { Ascii = p.FontFamily, HighAnsi = p.FontFamily },
                new FontSize { Val = ((int)Math.Round(p.BodyFontSizePt * 2)).ToString() });
            para.AppendChild(new Run(prPr, new Text(prefix) { Space = SpaceProcessingModeValues.Preserve }));
        }

        foreach (var r in runs)
        {
            if (string.IsNullOrEmpty(r.Text)) continue;
            var fontFamily = string.IsNullOrWhiteSpace(r.FontFamily) ? p.FontFamily : AcademicFontNormalizer.Normalize(r.FontFamily, p.FontFamily);
            var fontPt = r.FontSizePt ?? p.BodyFontSizePt;
            var rPr = new RunProperties(
                new RunFonts { Ascii = fontFamily, HighAnsi = fontFamily, ComplexScript = fontFamily, EastAsia = fontFamily },
                new FontSize { Val = ((int)Math.Round(fontPt * 2)).ToString() });
            if (r.Bold) rPr.Append(new Bold());
            if (r.Italic) rPr.Append(new Italic());
            if (r.Underline) rPr.Append(new Underline { Val = UnderlineValues.Single });
            if (r.Strikethrough) rPr.Append(new Strike());
            if (r.Superscript) rPr.Append(new VerticalTextAlignment { Val = VerticalPositionValues.Superscript });
            else if (r.Subscript) rPr.Append(new VerticalTextAlignment { Val = VerticalPositionValues.Subscript });

            var run = new Run(rPr);
            var lines = r.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            for (var line = 0; line < lines.Length; line++)
            {
                if (line > 0) run.Append(new Break());
                run.Append(new Text(lines[line]) { Space = SpaceProcessingModeValues.Preserve });
            }
            if (embedCitationBookmarks && r.CitationAnchorId.HasValue)
            {
                var bmIdStr = (bookmarkId++).ToString();
                var bmName = BuildBookmarkName("sk_cit", r.CitationAnchorId.Value);
                para.AppendChild(new BookmarkStart { Id = bmIdStr, Name = bmName });
                para.AppendChild(run);
                para.AppendChild(new BookmarkEnd { Id = bmIdStr });
            }
            else if (r.FigureAnchorId.HasValue)
            {
                para.AppendChild(new Hyperlink(run) { Anchor = BuildBookmarkName("sk_fig", r.FigureAnchorId.Value) });
            }
            else if (r.TableAnchorId.HasValue)
            {
                para.AppendChild(new Hyperlink(run) { Anchor = BuildBookmarkName("sk_tbl", r.TableAnchorId.Value) });
            }
            else
            {
                para.AppendChild(run);
            }
        }

        return para;
    }

    private static void EmbedRoundTripCustomXmlPart(MainDocumentPart mainPart, DocxRoundTripManifest manifest)
    {
        var customXmlPart = mainPart.AddCustomXmlPart(CustomXmlPartType.CustomXml);
        XNamespace ns = RoundTripXmlNamespace;
        var manifestJson = JsonSerializer.Serialize(manifest, JsonOpts);
        var xDoc = new XDocument(
            new XDeclaration("1.0", "utf-8", "yes"),
            new XElement(ns + "skiliteRoundTrip",
                new XAttribute("schemaVersion", manifest.SchemaVersion),
                new XAttribute("exportSnapshotId", manifest.ExportSnapshotId.ToString("D")),
                new XAttribute("workspaceId", manifest.WorkspaceId.ToString("D")),
                new XAttribute("researchDocumentId", manifest.ResearchDocumentId.ToString("D")),
                new XAttribute("documentRevision", manifest.DocumentRevision),
                new XElement(ns + "manifestJson", manifestJson)));

        using var ms = new MemoryStream();
        using (var writer = new StreamWriter(ms, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), leaveOpen: true))
        {
            xDoc.Save(writer);
        }
        ms.Position = 0;
        customXmlPart.FeedData(ms);
    }

    private static void EmbedRoundTripCustomProperties(WordprocessingDocument wordDoc, DocxRoundTripManifest manifest)
    {
        var customPropsPart = wordDoc.AddCustomFilePropertiesPart();
        var props = new Properties();
        var pid = 2;

        void AddProp(string name, string val)
        {
            props.AppendChild(new CustomDocumentProperty
            {
                FormatId = CustomPropertyFormatId,
                PropertyId = pid++,
                Name = name,
                VTLPWSTR = new VTLPWSTR(val)
            });
        }

        AddProp("SkiliteSchemaVersion", manifest.SchemaVersion);
        AddProp("SkiliteDocumentId", manifest.ResearchDocumentId.ToString("D"));
        AddProp("SkiliteExportSnapshotId", manifest.ExportSnapshotId.ToString("D"));
        AddProp("SkiliteExportRevision", manifest.DocumentRevision.ToString());
        AddProp("SkiliteWorkspaceId", manifest.WorkspaceId.ToString("D"));

        customPropsPart.Properties = props;
        customPropsPart.Properties.Save();
    }
}
