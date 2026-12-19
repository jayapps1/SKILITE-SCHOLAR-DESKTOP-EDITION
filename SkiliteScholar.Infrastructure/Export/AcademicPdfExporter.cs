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

        // Standard PDF Type1 fonts (Times / Helvetica families)
        var useSans = snapshot.Profile.FontFamily.Contains("Arial", StringComparison.OrdinalIgnoreCase)
            || snapshot.Profile.FontFamily.Contains("Segoe", StringComparison.OrdinalIgnoreCase)
            || snapshot.Profile.FontFamily.Contains("Helvetica", StringComparison.OrdinalIgnoreCase);

        var fRegId = AddObj(Ascii($"<< /Type /Font /Subtype /Type1 /BaseFont /{(useSans ? "Helvetica" : "Times-Roman")} /Encoding /WinAnsiEncoding >>"));
        var fBoldId = AddObj(Ascii($"<< /Type /Font /Subtype /Type1 /BaseFont /{(useSans ? "Helvetica-Bold" : "Times-Bold")} /Encoding /WinAnsiEncoding >>"));
        var fItalId = AddObj(Ascii($"<< /Type /Font /Subtype /Type1 /BaseFont /{(useSans ? "Helvetica-Oblique" : "Times-Italic")} /Encoding /WinAnsiEncoding >>"));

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
                sb.AppendLine(Invariant($"q 0.90 0.92 0.95 rg BT /F2 64 Tf 0.707 0.707 -0.707 0.707 {pageW * 0.28:F1} {pageH * 0.35:F1} Tm (DRAFT) Tj ET Q"));
            }

            // Header & Footer (hidden on cover page)
            if (!page.IsCoverPage)
            {
                if (!string.IsNullOrWhiteSpace(page.HeaderText))
                {
                    sb.AppendLine(Invariant($"q 0.39 0.45 0.55 rg BT /F1 9 Tf {marginL:F2} {pageH - marginT * 0.55:F2} Td ({PdfEsc(page.HeaderText)}) Tj ET Q"));
                }

                var footerY = marginB * 0.5;
                if (!string.IsNullOrWhiteSpace(page.FooterText))
                {
                    sb.AppendLine(Invariant($"q 0.39 0.45 0.55 rg BT /F1 9 Tf {marginL:F2} {footerY:F2} Td ({PdfEsc(page.FooterText)}) Tj ET Q"));
                }

                if (!string.IsNullOrWhiteSpace(page.FormattedPageNumber))
                {
                    var numX = pageW / 2.0 - page.FormattedPageNumber.Length * 2.8;
                    sb.AppendLine(Invariant($"q 0.12 0.16 0.23 rg BT /F1 10 Tf {numX:F2} {footerY:F2} Td ({PdfEsc(page.FormattedPageNumber)}) Tj ET Q"));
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
                    DrawWrappedText(sb, blk.Text, marginL, ref cursorY, usableW, blk.FontSizePt, 1.2, "/F2", "Center", bottomLimit, 0.08, 0.13, 0.22);
                    if (!string.IsNullOrWhiteSpace(blk.Figure.SourceAttribution))
                    {
                        DrawWrappedText(sb, blk.Figure.SourceAttribution, marginL, ref cursorY, usableW, Math.Max(8.5, blk.FontSizePt - 1.5), 1.15, "/F3", "Center", bottomLimit, 0.35, 0.42, 0.50);
                    }
                    cursorY -= 8.0;
                }
                else if (blk.Kind == "table" && blk.Table is not null)
                {
                    DrawWrappedText(sb, blk.Text, marginL, ref cursorY, usableW, blk.FontSizePt, 1.2, "/F2", "Left", bottomLimit, 0.08, 0.13, 0.22);
                    cursorY -= 4.0;
                    DrawPdfTable(sb, blk.Table, blk.TableStartRowIndex, blk.TableRowCount, marginL, ref cursorY, usableW, bottomLimit);
                    cursorY -= 8.0;
                }
                else if (blk.Kind is "toc_row" or "lof_row" or "lot_row")
                {
                    var indentX = marginL + blk.IndentLevel * 16.0;
                    var font = blk.Bold ? "/F2" : "/F1";
                    var rightText = blk.RightLabel ?? string.Empty;
                    var leftText = TruncateToWidth(blk.Text, usableW - blk.IndentLevel * 16.0 - 45.0, blk.FontSizePt);
                    var rowY = cursorY - blk.FontSizePt;

                    sb.AppendLine(Invariant($"q 0.06 0.09 0.16 rg BT {font} {blk.FontSizePt:F1} Tf {indentX:F2} {rowY:F2} Td ({PdfEsc(leftText)}) Tj ET Q"));
                    var rightX = marginL + usableW - rightText.Length * (blk.FontSizePt * 0.52);
                    sb.AppendLine(Invariant($"q 0.06 0.09 0.16 rg BT {font} {blk.FontSizePt:F1} Tf {rightX:F2} {rowY:F2} Td ({PdfEsc(rightText)}) Tj ET Q"));

                    // Subtle dot leader line
                    var dotsStart = indentX + leftText.Length * (blk.FontSizePt * 0.50) + 6.0;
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
                else
                {
                    var font = blk.Bold ? "/F2" : blk.Italic ? "/F3" : "/F1";
                    var (r, g, b) = blk.Kind.StartsWith("heading", StringComparison.Ordinal) ? (0.08, 0.13, 0.22) : (0.06, 0.09, 0.16);
                    var spacing = blk.Kind == "paragraph" ? p.LineSpacing : 1.25;
                    foreach (var line in blk.Text.Replace("\r\n", "\n").Split('\n'))
                    {
                        DrawWrappedText(sb, line, marginL, ref cursorY, usableW, blk.FontSizePt, spacing, font, blk.Alignment, bottomLimit, r, g, b);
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
        foreach (var toc in snapshot.TocEntries.Where(t => t.PhysicalPageIndex >= 1 && t.PhysicalPageIndex <= pageObjIds.Length))
        {
            outlineItemIds.Add(ReserveObj());
        }
        for (var i = 0; i < outlineItemIds.Count; i++)
        {
            var toc = snapshot.TocEntries[i];
            var targetPageObj = pageObjIds[Math.Clamp(toc.PhysicalPageIndex - 1, 0, pageObjIds.Length - 1)];
            var prev = i > 0 ? $" /Prev {outlineItemIds[i - 1]} 0 R" : string.Empty;
            var next = i + 1 < outlineItemIds.Count ? $" /Next {outlineItemIds[i + 1]} 0 R" : string.Empty;
            SetObj(outlineItemIds[i], Ascii($"<< /Title ({PdfEsc(toc.Label)}) /Parent {outlinesId} 0 R{prev}{next} /Dest [{targetPageObj} 0 R /Fit] >>"));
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
        double r, double g, double b)
    {
        var isBold = fontKey == "/F2";
        var charFactor = isBold ? 0.62 : 0.50;
        var maxChars = Math.Max(18, (int)(maxWidth / (fontSize * charFactor)));
        var lines = WrapLines(text, maxChars);
        var step = fontSize * lineSpacing;

        foreach (var line in lines)
        {
            if (cursorY - fontSize < bottomLimit) break;
            cursorY -= fontSize;
            var estLineW = line.Length * fontSize * (isBold ? 0.58 : 0.48);
            var x = alignment switch
            {
                "Center" => leftX + Math.Max(0, (maxWidth - estLineW) / 2.0),
                "Right" => leftX + Math.Max(0, maxWidth - estLineW),
                _ => leftX
            };
            sb.AppendLine(Invariant($"q {r:F2} {g:F2} {b:F2} rg BT {fontKey} {fontSize:F1} Tf {x:F2} {cursorY:F2} Td ({PdfEsc(line)}) Tj ET Q"));
            cursorY -= (step - fontSize);
        }
    }

    private static void DrawPdfTable(
        StringBuilder sb, CompiledTableItem tbl, int startRow, int rowCount,
        double leftX, ref double cursorY, double usableW, double bottomLimit)
    {
        var colCount = Math.Max(1, tbl.Headers.Count);
        var colW = usableW / colCount;
        var headerH = 22.0;
        var rowH = 20.0;

        // Shaded header bar (#142238)
        var headerY = cursorY - headerH;
        if (headerY < bottomLimit) return;
        sb.AppendLine(Invariant($"q 0.08 0.13 0.22 rg {leftX:F2} {headerY:F2} {usableW:F2} {headerH:F2} re f Q"));
        for (var c = 0; c < colCount; c++)
        {
            var cellText = TruncateToWidth(tbl.Headers[c], colW - 8, 8.5);
            sb.AppendLine(Invariant($"q 1 1 1 rg BT /F2 8.5 Tf {leftX + c * colW + 4:F2} {headerY + 7:F2} Td ({PdfEsc(cellText)}) Tj ET Q"));
        }
        cursorY = headerY;

        var endRow = Math.Min(tbl.Rows.Count, startRow + rowCount);
        for (var r = startRow; r < endRow; r++)
        {
            var y = cursorY - rowH;
            if (y < bottomLimit) break;
            if (r % 2 == 1)
            {
                sb.AppendLine(Invariant($"q 0.97 0.98 0.99 rg {leftX:F2} {y:F2} {usableW:F2} {rowH:F2} re f Q"));
            }
            sb.AppendLine(Invariant($"q 0.80 0.84 0.88 RG 0.5 w {leftX:F2} {y:F2} {usableW:F2} {rowH:F2} re S Q"));

            var rowCells = tbl.Rows[r];
            for (var c = 0; c < colCount; c++)
            {
                var val = c < rowCells.Count ? rowCells[c] : string.Empty;
                var cellText = TruncateToWidth(val, colW - 8, 8.5);
                sb.AppendLine(Invariant($"q 0.06 0.09 0.16 rg BT /F1 8.5 Tf {leftX + c * colW + 4:F2} {y + 6:F2} Td ({PdfEsc(cellText)}) Tj ET Q"));
                if (c > 0)
                {
                    sb.AppendLine(Invariant($"q 0.80 0.84 0.88 RG 0.5 w {leftX + c * colW:F2} {y:F2} m {leftX + c * colW:F2} {y + rowH:F2} l S Q"));
                }
            }
            cursorY = y;
        }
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

            if (width <= 0 || height <= 0 || bitDepth != 8 || (colorType != 2 && colorType != 6)) return false;

            var bpp = colorType == 6 ? 4 : 3;
            var stride = width * bpp;
            idatStream.Position = 0;
            using var zlib = new ZLibStream(idatStream, CompressionMode.Decompress);
            using var rawMs = new MemoryStream();
            zlib.CopyTo(rawMs);
            var raw = rawMs.ToArray();
            if (raw.Length < height * (1 + stride)) return false;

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

    private static List<string> WrapLines(string text, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(text)) return [string.Empty];
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var lines = new List<string>();
        var current = new StringBuilder();
        foreach (var w in words)
        {
            if (current.Length > 0 && current.Length + 1 + w.Length > maxChars)
            {
                lines.Add(current.ToString());
                current.Clear();
            }
            if (current.Length > 0) current.Append(' ');
            current.Append(w);
        }
        if (current.Length > 0) lines.Add(current.ToString());
        return lines;
    }

    private static string TruncateToWidth(string text, double maxW, double fontSize)
    {
        var maxChars = Math.Max(4, (int)(maxW / (fontSize * 0.50)));
        return text.Length <= maxChars ? text : text[..Math.Max(1, maxChars - 3)] + "...";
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
