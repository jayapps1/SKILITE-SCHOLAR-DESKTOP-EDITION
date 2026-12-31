using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using SkiliteScholar.Application.Export;

namespace SkiliteScholar.Infrastructure.Export;

/// <summary>
/// Commercial-safe, zero-third-party-license-restriction native PDF 1.4 vector &amp; pagination exporter.
/// Renders directly from <see cref="CompiledDocumentSnapshot.Pages"/> so the Desktop Document Preview
/// and exported PDF share one identical pagination pipeline.
/// Supports selectable text, embedded PNG-to-RGB FlateDecode Image XObjects, vector academic tables
/// with shaded headers, clickable TOC GoTo link annotations, PDF Outlines bookmarks, Roman/Arabic
/// page numbering, headers/footers, and optional DRAFT watermarks.
/// </summary>
public sealed class AcademicPdfExporter : IPdfDocumentExporter
{
    public Task<long> ExportAsync(CompiledDocumentSnapshot snapshot, string outputPath, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (string.IsNullOrWhiteSpace(outputPath)) throw new ArgumentException("Output path is required.", nameof(outputPath));
        ct.ThrowIfCancellationRequested();

        return Task.Run(() => ExportCore(snapshot, outputPath, ct), ct);
    }

    private static long ExportCore(CompiledDocumentSnapshot snapshot, string outputPath, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var tempPath = Path.Combine(dir ?? Path.GetTempPath(), $".{Path.GetFileName(outputPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var pdfBytes = BuildPdfBytes(snapshot, ct);
            ct.ThrowIfCancellationRequested();
            File.WriteAllBytes(tempPath, pdfBytes);
            File.Move(tempPath, outputPath, overwrite: true);
            return new FileInfo(outputPath).Length;
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* best effort */ }
            }
        }
    }

    private static byte[] BuildPdfBytes(CompiledDocumentSnapshot snapshot, CancellationToken ct)
    {
        var objects = new List<byte[]>();
        int AddObj(byte[] content) { objects.Add(content); return objects.Count; }
        int ReserveObj() { objects.Add([]); return objects.Count; }
        void SetObj(int id, byte[] content) => objects[id - 1] = content;

        var catalogId = ReserveObj();
        var pagesId = ReserveObj();
        var outlinesId = ReserveObj();

        // Resolve and embed real TrueType Unicode CIDFontType2 fonts (/Identity-H + /ToUnicode CMap)
        // so accented authors, Ghanaian characters (ɛ, ɔ), curly quotes, en/em dashes, and math symbols
        // render accurately and remain searchable without Type1 Nimbus Roman substitution.
        // Normalize PDF subset/clone fonts (e.g., NimbusRomNo9L-Regu -> Times New Roman) before resolving TrueType fonts
        var normalizedFontFamily = AcademicFontNormalizer.Normalize(snapshot.Profile.FontFamily);
        var ttFonts = PdfSystemFontResolver.TryResolve(normalizedFontFamily);
        var useSans = normalizedFontFamily.Contains("Arial", StringComparison.OrdinalIgnoreCase)
            || normalizedFontFamily.Contains("Segoe", StringComparison.OrdinalIgnoreCase)
            || normalizedFontFamily.Contains("Helvetica", StringComparison.OrdinalIgnoreCase);

        int fRegId, fBoldId, fItalId;
        if (ttFonts is not null)
        {
            // Reserve Type0 font slots; finalized after all pages record their used glyphs
            fRegId = ReserveObj();
            fBoldId = ReserveObj();
            fItalId = ReserveObj();
        }
        else
        {
            fRegId = AddObj(Ascii($"<< /Type /Font /Subtype /Type1 /BaseFont /{(useSans ? "Helvetica" : "Times-Roman")} /Encoding /WinAnsiEncoding >>"));
            fBoldId = AddObj(Ascii($"<< /Type /Font /Subtype /Type1 /BaseFont /{(useSans ? "Helvetica-Bold" : "Times-Bold")} /Encoding /WinAnsiEncoding >>"));
            fItalId = AddObj(Ascii($"<< /Type /Font /Subtype /Type1 /BaseFont /{(useSans ? "Helvetica-Oblique" : "Times-Italic")} /Encoding /WinAnsiEncoding >>"));
        }

        string EncodeText(string text, string fontKey)
        {
            if (ttFonts is null)
            {
                if (text.Any(c => c is < ' ' or > '~'))
                    throw new InvalidOperationException("Unicode PDF text requires an available embeddable font. Choose a compatible installed font; existing output was preserved.");
                return $"({PdfEsc(text)})";
            }
            var f = fontKey == "/F2" ? ttFonts.Bold : fontKey == "/F3" ? ttFonts.Italic : ttFonts.Regular;
            return f.EncodeToPdfHex(text);
        }

        double MeasureText(string text, string fontKey, double fontSize)
        {
            if (ttFonts is null) return text.Length * fontSize * (fontKey == "/F2" ? 0.58 : 0.48);
            var f = fontKey == "/F2" ? ttFonts.Bold : fontKey == "/F3" ? ttFonts.Italic : ttFonts.Regular;
            return f.MeasureWidthPt(text, fontSize);
        }

        // Pre-reserve page object IDs so TOC GoTo links & Outlines bookmarks can reference exact page objects
        var pageObjIds = new int[snapshot.Pages.Count];
        for (var i = 0; i < snapshot.Pages.Count; i++)
        {
            pageObjIds[i] = ReserveObj();
        }

        // Embed unique PNG images as FlateDecode RGB XObjects
        var imageObjByAnchor = new Dictionary<Guid, (int ObjId, int Width, int Height)>();
        foreach (var fig in snapshot.Figures)
        {
            ct.ThrowIfCancellationRequested();
            if (fig.PngBytes is { Length: > 0 } && !imageObjByAnchor.ContainsKey(fig.FigureAnchorId))
            {
                if (TryDecodePngToRgb(fig.PngBytes, out var rgb, out var w, out var h))
                {
                    var compressed = ZlibCompress(rgb);
                    var header = $"<< /Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length {compressed.Length} >>\nstream\n";
                    var imgObjId = AddObj(Concat(Ascii(header), compressed, Ascii("\nendstream")));
                    imageObjByAnchor[fig.FigureAnchorId] = (imgObjId, w, h);
                }
                else if (SkiliteScholar.Infrastructure.Writer.VisualRasterMetadata.TryReadJpeg(fig.PngBytes, out w, out h, out var components))
                {
                    var color = components == 1 ? "/DeviceGray" : "/DeviceRGB";
                    var header = $"<< /Type /XObject /Subtype /Image /Width {w} /Height {h} /ColorSpace {color} /BitsPerComponent 8 /Filter /DCTDecode /Length {fig.PngBytes.Length} >>\nstream\n";
                    var imageId = AddObj(Concat(Ascii(header), fig.PngBytes, Ascii("\nendstream")));
                    imageObjByAnchor[fig.FigureAnchorId] = (imageId, w, h);
                }
            }
        }

        var p = snapshot.Profile;
        var marginL = p.MarginLeftInches * 72.0;
        var marginR = p.MarginRightInches * 72.0;
        var marginT = p.MarginTopInches * 72.0;
        var marginB = p.MarginBottomInches * 72.0;

        for (var pageIdx = 0; pageIdx < snapshot.Pages.Count; pageIdx++)
        {
            ct.ThrowIfCancellationRequested();
            var page = snapshot.Pages[pageIdx];
            var (pageW, pageH) = AcademicDocumentCompiler.GetPageDimensionsPt(p.PaperSize, page.IsLandscape);
            var usableW = pageW - marginL - marginR;

            var sb = new StringBuilder();
            var pageImages = new Dictionary<string, int>();
            var pageAnnots = new List<int>();

            // Optional page border
            if (p.ShowPageBorder)
            {
                sb.AppendLine(Invariant($"q 0.6 w 0.8 0.84 0.88 RG 28 28 {pageW - 56:F2} {pageH - 56:F2} re S Q"));
            }

            // Optional diagonal DRAFT watermark
            if (page.ShowDraftWatermark)
            {
                sb.AppendLine(Invariant($"q 0.90 0.92 0.95 rg BT /F2 64 Tf 0.707 0.707 -0.707 0.707 {pageW * 0.28:F1} {pageH * 0.35:F1} Tm {EncodeText("DRAFT", "/F2")} Tj ET Q"));
            }

            // Header & Footer (hidden on cover page)
            if (!page.IsCoverPage)
            {
                if (!string.IsNullOrWhiteSpace(page.HeaderText))
                {
                    sb.AppendLine(Invariant($"q 0.39 0.45 0.55 rg BT /F1 9 Tf {marginL:F2} {pageH - marginT * 0.55:F2} Td {EncodeText(page.HeaderText, "/F1")} Tj ET Q"));
                }

                var footerY = marginB * 0.5;
                if (!string.IsNullOrWhiteSpace(page.FooterText))
                {
                    sb.AppendLine(Invariant($"q 0.39 0.45 0.55 rg BT /F1 9 Tf {marginL:F2} {footerY:F2} Td {EncodeText(page.FooterText, "/F1")} Tj ET Q"));
                }

                if (!string.IsNullOrWhiteSpace(page.FormattedPageNumber))
                {
                    var numW = MeasureText(page.FormattedPageNumber, "/F1", 10.0);
                    var numX = pageW / 2.0 - numW / 2.0;
                    sb.AppendLine(Invariant($"q 0.12 0.16 0.23 rg BT /F1 10 Tf {numX:F2} {footerY:F2} Td {EncodeText(page.FormattedPageNumber, "/F1")} Tj ET Q"));
                }
            }

            var cursorY = pageH - marginT - (page.IsCoverPage ? 40.0 : 12.0);
            var bottomLimit = marginB + 14.0;

            foreach (var blk in page.Blocks)
            {
                if (cursorY < bottomLimit) break;

                if (blk.Kind == "figure" && blk.Figure is not null)
                {
                    if (imageObjByAnchor.TryGetValue(blk.Figure.FigureAnchorId, out var img))
                    {
                        var maxW = usableW * 0.92;
                        var drawW = Math.Min(maxW, img.Width * 0.75);
                        var drawH = drawW * img.Height / Math.Max(1, img.Width);
                        if (drawH > 320.0) { drawH = 320.0; drawW = drawH * img.Width / Math.Max(1, img.Height); }

                        var imgKey = $"Im{img.ObjId}";
                        pageImages[imgKey] = img.ObjId;
                        var imgX = marginL + (usableW - drawW) / 2.0;
                        var imgY = cursorY - drawH;
                        sb.AppendLine(Invariant($"q {drawW:F2} 0 0 {drawH:F2} {imgX:F2} {imgY:F2} cm /{imgKey} Do Q"));
                        cursorY = imgY - 12.0;
                    }

                    // Figure caption
                    DrawWrappedText(sb, blk.Text, marginL, ref cursorY, usableW, blk.FontSizePt, 1.2, "/F2", "Center", bottomLimit, 0.08, 0.13, 0.22, EncodeText, MeasureText);
                    if (!string.IsNullOrWhiteSpace(blk.Figure.SourceAttribution))
                    {
                        DrawWrappedText(sb, blk.Figure.SourceAttribution, marginL, ref cursorY, usableW, Math.Max(8.5, blk.FontSizePt - 1.5), 1.15, "/F3", "Center", bottomLimit, 0.35, 0.42, 0.50, EncodeText, MeasureText);
                    }
                    cursorY -= 8.0;
                }
                else if (blk.Kind == "table" && blk.Table is not null)
                {
                    if (!string.IsNullOrWhiteSpace(blk.Text))
                    {
                        DrawWrappedText(sb, blk.Text, marginL, ref cursorY, usableW, blk.FontSizePt, 1.2, "/F2", "Left", bottomLimit, 0.08, 0.13, 0.22, EncodeText, MeasureText);
                        cursorY -= 4.0;
                    }
                    DrawPdfTable(sb, blk.Table, blk.TableStartRowIndex, blk.TableRowCount, marginL, ref cursorY, usableW, bottomLimit, EncodeText, MeasureText, blk.TableLayout);
                    var finalTableFragment = blk.TableLayout is null
                        ? blk.TableStartRowIndex + blk.TableRowCount >= blk.Table.Rows.Count
                        : blk.TableLayout.IsFinalSlice;
                    if (finalTableFragment && !string.IsNullOrWhiteSpace(blk.Table.SourceAttribution))
                    {
                        cursorY -= 3.0;
                        DrawWrappedText(sb, blk.Table.SourceAttribution, marginL, ref cursorY, usableW, Math.Max(8.0, blk.FontSizePt - 1.5), 1.15, "/F3", "Left", bottomLimit, 0.35, 0.42, 0.50, EncodeText, MeasureText);
                    }
                    cursorY -= 8.0;
                }
                else if (blk.Kind is "toc_row" or "lof_row" or "lot_row")
                {
                    var indentX = marginL + blk.IndentLevel * 16.0;
                    var font = blk.Bold ? "/F2" : "/F1";
                    var rightText = blk.RightLabel ?? string.Empty;
                    var leftText = TruncateToWidth(blk.Text, usableW - blk.IndentLevel * 16.0 - 45.0, blk.FontSizePt, font, MeasureText);
                    var rowY = cursorY - blk.FontSizePt;

                    sb.AppendLine(Invariant($"q 0.06 0.09 0.16 rg BT {font} {blk.FontSizePt:F1} Tf {indentX:F2} {rowY:F2} Td {EncodeText(leftText, font)} Tj ET Q"));
                    var rightX = marginL + usableW - MeasureText(rightText, font, blk.FontSizePt);
                    sb.AppendLine(Invariant($"q 0.06 0.09 0.16 rg BT {font} {blk.FontSizePt:F1} Tf {rightX:F2} {rowY:F2} Td {EncodeText(rightText, font)} Tj ET Q"));

                    // Subtle dot leader line
                    var dotsStart = indentX + MeasureText(leftText, font, blk.FontSizePt) + 6.0;
                    if (dotsStart < rightX - 8.0)
                    {
                        sb.AppendLine(Invariant($"q 0.72 0.76 0.82 RG 0.5 w [1 3] 0 d {dotsStart:F2} {rowY + 2:F2} m {rightX - 6:F2} {rowY + 2:F2} l S Q"));
                    }

                    // Clickable GoTo link annotation for TOC entries
                    if (blk.TargetPhysicalPageIndex is int targetPg && targetPg >= 1 && targetPg <= pageObjIds.Length)
                    {
                        var targetObjId = pageObjIds[targetPg - 1];
                        var annotId = AddObj(Ascii(Invariant($"<< /Type /Annot /Subtype /Link /Rect [{marginL:F1} {rowY - 2:F1} {marginL + usableW:F1} {rowY + blk.FontSizePt + 2:F1}] /Border [0 0 0] /Dest [{targetObjId} 0 R /Fit] >>")));
                        pageAnnots.Add(annotId);
                    }

                    cursorY = rowY - blk.SpaceAfterPt - 2.0;
                }
                else if (blk.TextLines is not null)
                {
                    DrawRichTextLines(sb, blk, marginL, ref cursorY, usableW, bottomLimit, EncodeText, MeasureText);
                    cursorY -= blk.SpaceAfterPt;
                }
                else
                {
                    var font = blk.Bold ? "/F2" : blk.Italic ? "/F3" : "/F1";
                    var (r, g, b) = blk.Kind.StartsWith("heading", StringComparison.Ordinal) ? (0.08, 0.13, 0.22) : (0.06, 0.09, 0.16);
                    var spacing = blk.Kind == "paragraph" ? p.LineSpacing : 1.25;
                    var hangingIndent = blk.Kind == "reference" ? 18.0 : 0.0;
                    foreach (var line in blk.Text.Replace("\r\n", "\n").Split('\n'))
                    {
                        DrawWrappedText(sb, line, marginL, ref cursorY, usableW, blk.FontSizePt, spacing, font, blk.Alignment, bottomLimit, r, g, b, EncodeText, MeasureText, hangingIndent);
                    }
                    cursorY -= blk.SpaceAfterPt;
                }
            }

            var streamBytes = ZlibCompress(Encoding.Latin1.GetBytes(sb.ToString()));
            var contentObjId = AddObj(Concat(Ascii($"<< /Filter /FlateDecode /Length {streamBytes.Length} >>\nstream\n"), streamBytes, Ascii("\nendstream")));

            var xObjDict = pageImages.Count > 0
                ? $" /XObject << {string.Join(" ", pageImages.Select(kv => $"/{kv.Key} {kv.Value} 0 R"))} >>"
                : string.Empty;
            var annotArray = pageAnnots.Count > 0
                ? $" /Annots [{string.Join(" ", pageAnnots.Select(id => $"{id} 0 R"))}]"
                : string.Empty;

            var pageDict = Invariant($"<< /Type /Page /Parent {pagesId} 0 R /MediaBox [0 0 {pageW:F2} {pageH:F2}] /Resources << /Font << /F1 {fRegId} 0 R /F2 {fBoldId} 0 R /F3 {fItalId} 0 R >>{xObjDict} >> /Contents {contentObjId} 0 R{annotArray} >>");
            SetObj(pageObjIds[pageIdx], Ascii(pageDict));
        }

        // Build PDF Outlines (Bookmarks) from TOC entries
        var outlineItemIds = new List<int>();
        var validOutlineEntries = snapshot.TocEntries.Where(t => t.PhysicalPageIndex >= 1 && t.PhysicalPageIndex <= pageObjIds.Length).ToArray();
        foreach (var toc in validOutlineEntries)
        {
            outlineItemIds.Add(ReserveObj());
        }
        for (var i = 0; i < outlineItemIds.Count; i++)
        {
            var toc = validOutlineEntries[i];
            var targetPageObj = pageObjIds[Math.Clamp(toc.PhysicalPageIndex - 1, 0, pageObjIds.Length - 1)];
            var prev = i > 0 ? $" /Prev {outlineItemIds[i - 1]} 0 R" : string.Empty;
            var next = i + 1 < outlineItemIds.Count ? $" /Next {outlineItemIds[i + 1]} 0 R" : string.Empty;
            SetObj(outlineItemIds[i], Ascii($"<< /Title {EncodeUtf16BeHex(toc.Label)} /Parent {outlinesId} 0 R{prev}{next} /Dest [{targetPageObj} 0 R /Fit] >>"));
        }

        // Finalize embedded TrueType Type0 CIDFont objects now that all used glyphs & widths are known
        if (ttFonts is not null)
        {
            if (ttFonts.Regular.MissingGlyphCount + ttFonts.Bold.MissingGlyphCount + ttFonts.Italic.MissingGlyphCount > 0)
                throw new InvalidOperationException("The selected PDF font cannot represent every character. Choose a compatible font before exporting; no characters were silently replaced and existing output was preserved.");
            void EmitEmbeddedFont(int type0ObjId, TrueTypePdfFont font)
            {
                var compressedTtf = ZlibCompress(font.RawBytes);
                var fontFileHeader = $"<< /Length1 {font.RawBytes.Length} /Filter /FlateDecode /Length {compressedTtf.Length} >>\nstream\n";
                var fontFileObjId = AddObj(Concat(Ascii(fontFileHeader), compressedTtf, Ascii("\nendstream")));

                var descObjId = AddObj(Ascii(Invariant(
                    $"<< /Type /FontDescriptor /FontName /{font.PostScriptName} /Flags 32 /FontBBox {font.FontBBox} /ItalicAngle {font.ItalicAngle:F1} /Ascent {font.Ascent1000} /Descent {font.Descent1000} /CapHeight {font.CapHeight1000} /StemV 80 /FontFile2 {fontFileObjId} 0 R >>")));

                var cidObjId = AddObj(Ascii(
                    $"<< /Type /Font /Subtype /CIDFontType2 /BaseFont /{font.PostScriptName} /CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> /FontDescriptor {descObjId} 0 R /CIDToGIDMap /Identity /DW 500 /W {font.BuildCidWidthsArray()} >>"));

                var cmapBytes = ZlibCompress(Encoding.ASCII.GetBytes(font.BuildToUnicodeCMap()));
                var toUnicodeHeader = $"<< /Filter /FlateDecode /Length {cmapBytes.Length} >>\nstream\n";
                var toUnicodeObjId = AddObj(Concat(Ascii(toUnicodeHeader), cmapBytes, Ascii("\nendstream")));

                SetObj(type0ObjId, Ascii(
                    $"<< /Type /Font /Subtype /Type0 /BaseFont /{font.PostScriptName} /Encoding /Identity-H /DescendantFonts [{cidObjId} 0 R] /ToUnicode {toUnicodeObjId} 0 R >>"));
            }

            EmitEmbeddedFont(fRegId, ttFonts.Regular);
            EmitEmbeddedFont(fBoldId, ttFonts.Bold);
            EmitEmbeddedFont(fItalId, ttFonts.Italic);
        }

        SetObj(outlinesId, outlineItemIds.Count > 0
            ? Ascii($"<< /Type /Outlines /First {outlineItemIds[0]} 0 R /Last {outlineItemIds[^1]} 0 R /Count {outlineItemIds.Count} >>")
            : Ascii("<< /Type /Outlines /Count 0 >>"));

        SetObj(pagesId, Ascii($"<< /Type /Pages /Kids [{string.Join(" ", pageObjIds.Select(id => $"{id} 0 R"))}] /Count {pageObjIds.Length} >>"));
        SetObj(catalogId, Ascii($"<< /Type /Catalog /Pages {pagesId} 0 R /Outlines {outlinesId} 0 R /PageMode /UseOutlines >>"));

        // Serialize PDF 1.4 with accurate xref table
        using var ms = new MemoryStream();
        ms.Write(Ascii("%PDF-1.4\n%\xE2\xE3\xCF\xD3\n"));
        var offsets = new long[objects.Count + 1];
        for (var i = 0; i < objects.Count; i++)
        {
            offsets[i + 1] = ms.Position;
            ms.Write(Ascii($"{i + 1} 0 obj\n"));
            ms.Write(objects[i]);
            ms.Write(Ascii("\nendobj\n"));
        }

        var xrefPos = ms.Position;
        ms.Write(Ascii($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n"));
        for (var i = 1; i <= objects.Count; i++)
        {
            ms.Write(Ascii($"{offsets[i]:D10} 00000 n \n"));
        }

        ms.Write(Ascii($"trailer\n<< /Size {objects.Count + 1} /Root {catalogId} 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n"));
        return ms.ToArray();
    }

    private static void DrawWrappedText(
        StringBuilder sb, string text, double leftX, ref double cursorY, double maxWidth,
        double fontSize, double lineSpacing, string fontKey, string alignment, double bottomLimit,
        double r, double g, double b,
        Func<string, string, string> encodeText,
        Func<string, string, double, double> measureText,
        double hangingIndentPt = 0.0)
    {
        var lines = WrapLinesByWidth(text, maxWidth, fontSize, fontKey, measureText, hangingIndentPt);
        var step = fontSize * lineSpacing;

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (cursorY - fontSize < bottomLimit) break;
            cursorY -= fontSize;
            var lineLeft = i > 0 ? leftX + hangingIndentPt : leftX;
            var availW = i > 0 ? Math.Max(40, maxWidth - hangingIndentPt) : maxWidth;
            var estLineW = measureText(line, fontKey, fontSize);
            var x = alignment switch
            {
                "Center" => lineLeft + Math.Max(0, (availW - estLineW) / 2.0),
                "Right" => lineLeft + Math.Max(0, availW - estLineW),
                _ => lineLeft
            };
            sb.AppendLine(Invariant($"q {r:F2} {g:F2} {b:F2} rg BT {fontKey} {fontSize:F1} Tf {x:F2} {cursorY:F2} Td {encodeText(line, fontKey)} Tj ET Q"));
            cursorY -= (step - fontSize);
        }
    }

    private static void DrawRichTextLines(StringBuilder sb, CompiledPageBlock block, double leftX,
        ref double cursorY, double width, double bottomLimit, Func<string, string, string> encode,
        Func<string, string, double, double> measure)
    {
        foreach (var line in block.TextLines!)
        {
            if (cursorY - line.HeightPt < bottomLimit)
                throw new InvalidOperationException("A compiled text fragment exceeds the printable PDF page. Review layout and recompile; existing output was preserved.");
            var maxFont = line.Runs.Count == 0 ? block.FontSizePt : line.Runs.Max(r => r.FontSizePt ?? block.FontSizePt);
            var baseline = cursorY - maxFont;
            var lineWidth = line.Runs.Sum(r => measure(r.Text, AcademicRichTextLayout.FontKey(r), AcademicRichTextLayout.FontSize(r, block.FontSizePt)));
            var x = leftX + line.LeftIndentPt;
            if (block.Alignment == "Center") x += Math.Max(0, (width - line.LeftIndentPt - lineWidth) / 2);
            else if (block.Alignment == "Right") x += Math.Max(0, width - line.LeftIndentPt - lineWidth);
            foreach (var run in line.Runs)
            {
                var size = AcademicRichTextLayout.FontSize(run, block.FontSizePt);
                var font = AcademicRichTextLayout.FontKey(run);
                var runWidth = measure(run.Text, font, size);
                var y = baseline + (run.Superscript ? maxFont * 0.3 : run.Subscript ? -maxFont * 0.2 : 0);
                sb.AppendLine(Invariant($"q 0.06 0.09 0.16 rg BT {font} {size:F2} Tf {x:F2} {y:F2} Td {encode(run.Text, font)} Tj ET Q"));
                if (run.Underline || run.Strikethrough)
                {
                    var strokeY = run.Strikethrough ? y + size * 0.3 : y - 1.5;
                    sb.AppendLine(Invariant($"q 0.06 0.09 0.16 RG 0.5 w {x:F2} {strokeY:F2} m {x + runWidth:F2} {strokeY:F2} l S Q"));
                }
                x += runWidth;
            }
            cursorY -= line.HeightPt;
        }
    }

    private static void DrawPdfTable(
        StringBuilder sb, CompiledTableItem tbl, int startRow, int rowCount,
        double leftX, ref double cursorY, double usableW, double bottomLimit,
        Func<string, string, string> encodeText,
        Func<string, string, double, double> measureText,
        CompiledTablePageLayout? layout = null)
    {
        if (layout is not null)
        {
            DrawMeasuredTable(sb, layout, leftX, ref cursorY, bottomLimit, encodeText, measureText);
            return;
        }
        var colCount = Math.Max(1, tbl.Headers.Count);
        var colW = usableW / colCount;
        const double cellFontPt = 8.5;
        const double cellLineH = 11.5;
        const double cellPadX = 4.0;
        const double cellPadY = 4.0;
        var maxCellTextW = Math.Max(24.0, colW - cellPadX * 2);

        // Wrap header cells so multi-word or long academic headers never clip
        var wrappedHeaders = new List<List<string>>(colCount);
        var headerMaxLines = 1;
        for (var c = 0; c < colCount; c++)
        {
            var lines = WrapCellText(tbl.Headers[c], maxCellTextW, cellFontPt, "/F2", measureText);
            wrappedHeaders.Add(lines);
            if (lines.Count > headerMaxLines) headerMaxLines = lines.Count;
        }
        var headerH = Math.Max(22.0, headerMaxLines * cellLineH + cellPadY * 2);

        // Shaded header bar (#142238)
        var headerY = cursorY - headerH;
        if (headerY < bottomLimit) return;
        sb.AppendLine(Invariant($"q 0.08 0.13 0.22 rg {leftX:F2} {headerY:F2} {usableW:F2} {headerH:F2} re f Q"));
        for (var c = 0; c < colCount; c++)
        {
            var lines = wrappedHeaders[c];
            for (var li = 0; li < lines.Count; li++)
            {
                var textY = cursorY - cellPadY - (li + 1) * cellLineH + 2.5;
                sb.AppendLine(Invariant($"q 1 1 1 rg BT /F2 {cellFontPt:F1} Tf {leftX + c * colW + cellPadX:F2} {textY:F2} Td {encodeText(lines[li], "/F2")} Tj ET Q"));
            }
        }
        cursorY = headerY;

        var endRow = Math.Min(tbl.Rows.Count, startRow + rowCount);
        for (var r = startRow; r < endRow; r++)
        {
            var rowCells = tbl.Rows[r];
            var wrappedRow = new List<List<string>>(colCount);
            var maxLines = 1;
            for (var c = 0; c < colCount; c++)
            {
                var val = c < rowCells.Count ? rowCells[c] : string.Empty;
                var lines = WrapCellText(val, maxCellTextW, cellFontPt, "/F1", measureText);
                wrappedRow.Add(lines);
                if (lines.Count > maxLines) maxLines = lines.Count;
            }

            var rowH = Math.Max(20.0, maxLines * cellLineH + cellPadY * 2);
            var availableH = cursorY - bottomLimit;
            if (rowH > availableH)
            {
                throw new InvalidOperationException("Table exceeds its compiled page. Recompile the document before exporting; no cell text was discarded.");
            }

            var y = cursorY - rowH;
            if (r % 2 == 1)
            {
                sb.AppendLine(Invariant($"q 0.97 0.98 0.99 rg {leftX:F2} {y:F2} {usableW:F2} {rowH:F2} re f Q"));
            }
            sb.AppendLine(Invariant($"q 0.80 0.84 0.88 RG 0.5 w {leftX:F2} {y:F2} {usableW:F2} {rowH:F2} re S Q"));

            for (var c = 0; c < colCount; c++)
            {
                var lines = wrappedRow[c];
                for (var li = 0; li < lines.Count; li++)
                {
                    var textY = cursorY - cellPadY - (li + 1) * cellLineH + 2.5;
                    sb.AppendLine(Invariant($"q 0.06 0.09 0.16 rg BT /F1 {cellFontPt:F1} Tf {leftX + c * colW + cellPadX:F2} {textY:F2} Td {encodeText(lines[li], "/F1")} Tj ET Q"));
                }
                if (c > 0)
                {
                    sb.AppendLine(Invariant($"q 0.80 0.84 0.88 RG 0.5 w {leftX + c * colW:F2} {y:F2} m {leftX + c * colW:F2} {y + rowH:F2} l S Q"));
                }
            }
            cursorY = y;
        }
    }

    private static void DrawMeasuredTable(StringBuilder sb, CompiledTablePageLayout layout,
        double leftX, ref double cursorY, double bottomLimit, Func<string, string, string> encode,
        Func<string, string, double, double> measure)
    {
        var yCursor = cursorY;
        void DrawRow(IReadOnlyList<IReadOnlyList<string>> cells, int lines, bool header, int sourceRow)
        {
            var height = AcademicTableLayout.Height(lines, header);
            if (yCursor - height < bottomLimit)
                throw new InvalidOperationException("Measured table fragment exceeds the page. Adjust page layout and compile again; export has preserved the existing output.");
            var y = yCursor - height;
            var width = layout.ColumnWidthsPt.Sum();
            var fill = header ? "0.08 0.13 0.22" : sourceRow % 2 == 1 ? "0.97 0.98 0.99" : "1 1 1";
            sb.AppendLine(Invariant($"q {fill} rg {leftX:F2} {y:F2} {width:F2} {height:F2} re f Q"));
            var x = leftX;
            for (var c = 0; c < layout.ColumnWidthsPt.Count; c++)
            {
                var font = header ? "/F2" : "/F1";
                var color = header ? "1 1 1" : "0.06 0.09 0.16";
                var cell = c < cells.Count ? cells[c] : [];
                for (var li = 0; li < cell.Count; li++)
                {
                    var textX = x + AcademicTableLayout.PaddingPt;
                    if (!header && layout.NumericColumns[c])
                        textX = x + layout.ColumnWidthsPt[c] - AcademicTableLayout.PaddingPt - measure(cell[li], font, AcademicTableLayout.FontSizePt);
                    var textY = yCursor - AcademicTableLayout.PaddingPt - (li + 1) * AcademicTableLayout.LineHeightPt + 2.5;
                    sb.AppendLine(Invariant($"q {color} rg BT {font} {AcademicTableLayout.FontSizePt:F1} Tf {textX:F2} {textY:F2} Td {encode(cell[li], font)} Tj ET Q"));
                }
                sb.AppendLine(Invariant($"q 0.80 0.84 0.88 RG 0.5 w {x:F2} {y:F2} {layout.ColumnWidthsPt[c]:F2} {height:F2} re S Q"));
                x += layout.ColumnWidthsPt[c];
            }
            yCursor = y;
        }
        DrawRow(layout.HeaderLines, layout.HeaderLines.Max(c => c.Count), true, 0);
        foreach (var row in layout.Rows) DrawRow(row.CellLines, row.LineCount, false, row.SourceRowIndex);
        cursorY = yCursor;
    }

    /// <summary>
    /// Wraps cell text across multiple lines within <paramref name="maxW"/>, hard-breaking long
    /// unbroken tokens (such as DOIs, URLs, or technical identifiers) so cells never overflow columns.
    /// </summary>
    internal static List<string> WrapCellText(
        string? raw, double maxW, double fontPt, string fontKey,
        Func<string, string, double, double> measureText)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [string.Empty];
        var result = new List<string>();
        foreach (var para in raw.Replace("\r\n", "\n").Split('\n'))
        {
            var words = para.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0)
            {
                result.Add(string.Empty);
                continue;
            }

            var current = string.Empty;
            foreach (var word in words)
            {
                if (measureText(word, fontKey, fontPt) > maxW)
                {
                    if (!string.IsNullOrEmpty(current))
                    {
                        result.Add(current);
                        current = string.Empty;
                    }
                    // Hard-wrap long unbroken token (DOI/URL/identifier)
                    var chunk = string.Empty;
                    foreach (var ch in word)
                    {
                        var candidate = chunk + ch;
                        if (chunk.Length > 0 && measureText(candidate, fontKey, fontPt) > maxW)
                        {
                            result.Add(chunk);
                            chunk = ch.ToString();
                        }
                        else
                        {
                            chunk = candidate;
                        }
                    }
                    current = chunk;
                    continue;
                }

                var next = string.IsNullOrEmpty(current) ? word : $"{current} {word}";
                if (!string.IsNullOrEmpty(current) && measureText(next, fontKey, fontPt) > maxW)
                {
                    result.Add(current);
                    current = word;
                }
                else
                {
                    current = next;
                }
            }

            if (!string.IsNullOrEmpty(current))
            {
                result.Add(current);
            }
        }

        return result.Count == 0 ? [string.Empty] : result;
    }

    // ─── Minimal PNG -> Raw RGB Decoder (handles RGBA/RGB non-interlaced PNGs) ─

    private static bool TryDecodePngToRgb(byte[] png, out byte[] rgb, out int width, out int height)
    {
        rgb = [];
        width = 0;
        height = 0;
        if (png.Length < 33 || png[0] != 0x89 || png[1] != 0x50 || png[2] != 0x4E || png[3] != 0x47) return false;

        try
        {
            var pos = 8;
            byte bitDepth = 8, colorType = 6;
            using var idatStream = new MemoryStream();
            while (pos + 12 <= png.Length)
            {
                var len = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(pos, 4));
                var type = Encoding.ASCII.GetString(png, pos + 4, 4);
                var dataStart = pos + 8;
                if (len < 0 || dataStart + len + 4 > png.Length) break;

                if (type == "IHDR" && len >= 13)
                {
                    width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(dataStart, 4));
                    height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(dataStart + 4, 4));
                    bitDepth = png[dataStart + 8];
                    colorType = png[dataStart + 9];
                }
                else if (type == "IDAT")
                {
                    idatStream.Write(png, dataStart, len);
                }
                else if (type == "IEND")
                {
                    break;
                }
                pos = dataStart + len + 4;
            }

            if (width <= 0 || height <= 0 || (long)width * height > SkiliteScholar.Infrastructure.Writer.VisualRasterMetadata.MaximumPixels
                || bitDepth != 8 || (colorType != 2 && colorType != 6)) return false;

            var bpp = colorType == 6 ? 4 : 3;
            var stride = width * bpp;
            idatStream.Position = 0;
            using var zlib = new ZLibStream(idatStream, CompressionMode.Decompress);
            // Bound decompression by validated geometry rather than compressed input size.
            var raw = new byte[checked(height * (1 + stride))];
            zlib.ReadExactly(raw);
            if (zlib.ReadByte() != -1) return false;

            var prevRow = new byte[stride];
            var curRow = new byte[stride];
            rgb = new byte[width * height * 3];

            for (var y = 0; y < height; y++)
            {
                var src = y * (1 + stride);
                var filter = raw[src];
                for (var x = 0; x < stride; x++)
                {
                    var rawByte = raw[src + 1 + x];
                    var a = x >= bpp ? curRow[x - bpp] : (byte)0;
                    var b = prevRow[x];
                    var c = x >= bpp ? prevRow[x - bpp] : (byte)0;
                    curRow[x] = filter switch
                    {
                        1 => (byte)(rawByte + a),
                        2 => (byte)(rawByte + b),
                        3 => (byte)(rawByte + ((a + b) >> 1)),
                        4 => (byte)(rawByte + Paeth(a, b, c)),
                        _ => rawByte
                    };
                }

                var dstRow = y * width * 3;
                for (var px = 0; px < width; px++)
                {
                    var sIdx = px * bpp;
                    var dIdx = dstRow + px * 3;
                    rgb[dIdx] = curRow[sIdx];
                    rgb[dIdx + 1] = curRow[sIdx + 1];
                    rgb[dIdx + 2] = curRow[sIdx + 2];
                }
                Buffer.BlockCopy(curRow, 0, prevRow, 0, stride);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static byte Paeth(byte a, byte b, byte c)
    {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc) return a;
        return pb <= pc ? b : c;
    }

    private static List<string> WrapLinesByWidth(
        string text, double maxWidth, double fontSize, string fontKey,
        Func<string, string, double, double> measureText, double hangingIndentPt)
    {
        if (string.IsNullOrWhiteSpace(text)) return [string.Empty];
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var lines = new List<string>();
        var current = new StringBuilder();
        var spaceW = measureText(" ", fontKey, fontSize);
        var currentW = 0.0;
        foreach (var w in words)
        {
            var limit = lines.Count > 0 ? Math.Max(40, maxWidth - hangingIndentPt) : maxWidth;
            var wordW = measureText(w, fontKey, fontSize);
            if (current.Length > 0 && currentW + spaceW + wordW > limit)
            {
                lines.Add(current.ToString());
                current.Clear();
                currentW = 0.0;
            }
            if (current.Length > 0)
            {
                current.Append(' ');
                currentW += spaceW;
            }
            current.Append(w);
            currentW += wordW;
        }
        if (current.Length > 0) lines.Add(current.ToString());
        return lines;
    }

    private static string TruncateToWidth(
        string text, double maxW, double fontSize, string fontKey,
        Func<string, string, double, double> measureText)
    {
        if (string.IsNullOrEmpty(text) || measureText(text, fontKey, fontSize) <= maxW) return text;
        var ellipsisW = measureText("...", fontKey, fontSize);
        var targetW = Math.Max(0, maxW - ellipsisW);
        int lo = 1, hi = text.Length, best = 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (measureText(text[..mid], fontKey, fontSize) <= targetW)
            {
                best = mid;
                lo = mid + 1;
            }
            else
            {
                hi = mid - 1;
            }
        }
        return text[..best] + "...";
    }

    private static string EncodeUtf16BeHex(string s)
    {
        var bytes = Encoding.BigEndianUnicode.GetBytes(s ?? string.Empty);
        var sb = new StringBuilder(bytes.Length * 2 + 6);
        sb.Append("<FEFF");
        foreach (var b in bytes) sb.Append(b.ToString("X2"));
        sb.Append('>');
        return sb.ToString();
    }

    private static string PdfEsc(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            if (ch == '\\') sb.Append(@"\\");
            else if (ch == '(') sb.Append(@"\(");
            else if (ch == ')') sb.Append(@"\)");
            else if (ch >= 32 && ch <= 126) sb.Append(ch);
            else if (ch == '\u2014' || ch == '\u2013') sb.Append('-');
            else if (ch == '\u2018' || ch == '\u2019') sb.Append('\'');
            else if (ch == '\u201C' || ch == '\u201D') sb.Append('"');
            else if (ch == '\u2026') sb.Append("...");
            else sb.Append(' ');
        }
        return sb.ToString();
    }

    private static byte[] ZlibCompress(byte[] raw)
    {
        using var ms = new MemoryStream();
        using (var z = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            z.Write(raw, 0, raw.Length);
        }
        return ms.ToArray();
    }

    private static byte[] Ascii(string s) => Encoding.Latin1.GetBytes(s);
    private static string Invariant(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    private static byte[] Concat(byte[] a, byte[] b, byte[] c)
    {
        var res = new byte[a.Length + b.Length + c.Length];
        Buffer.BlockCopy(a, 0, res, 0, a.Length);
        Buffer.BlockCopy(b, 0, res, a.Length, b.Length);
        Buffer.BlockCopy(c, 0, res, a.Length + b.Length, c.Length);
        return res;
    }
}
