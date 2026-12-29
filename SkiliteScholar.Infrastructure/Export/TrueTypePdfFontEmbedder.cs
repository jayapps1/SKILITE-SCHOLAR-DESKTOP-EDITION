using System.Buffers.Binary;
using System.Text;

namespace SkiliteScholar.Infrastructure.Export;

/// <summary>
/// Zero-dependency, offline TrueType (.ttf) parser and PDF 1.4 Type0 / CIDFontType2 Unicode embedder.
/// Resolves legally installed host system fonts (e.g., Times New Roman, Arial, Calibri, Georgia, Segoe UI),
/// embeds the real TrueType font stream (/FontFile2) with /Identity-H encoding and /ToUnicode CMap,
/// and reports explicit font substitution when a requested family is unavailable on the host machine.
/// </summary>
public sealed class TrueTypePdfFont
{
    private readonly byte[] _rawBytes;
    private readonly Dictionary<int, ushort> _unicodeToGid;
    private readonly ushort[] _advanceWidths;
    private readonly int _unitsPerEm;
    private readonly short _ascent;
    private readonly short _descent;
    private readonly short _xMin, _yMin, _xMax, _yMax;
    private readonly int _capHeight;
    private readonly double _italicAngle;

    public string PostScriptName { get; }
    public string SourceFilePath { get; }
    public ushort EmbeddingPermissionsFsType { get; }
    public int MissingGlyphCount { get; private set; }
    public byte[] RawBytes => _rawBytes;
    public short Ascent1000 => Scale(_ascent);
    public short Descent1000 => Scale(_descent);
    public int CapHeight1000 => Scale((short)_capHeight);
    public double ItalicAngle => _italicAngle;
    public string FontBBox => $"[{Scale(_xMin)} {Scale(_yMin)} {Scale(_xMax)} {Scale(_yMax)}]";

    // Tracks glyphs actually referenced during a single PDF build for /W widths and /ToUnicode CMap
    private readonly Dictionary<ushort, int> _usedGlyphToUnicode = new();

    private TrueTypePdfFont(
        byte[] rawBytes,
        string postScriptName,
        string sourceFilePath,
        Dictionary<int, ushort> unicodeToGid,
        ushort[] advanceWidths,
        int unitsPerEm,
        short ascent,
        short descent,
        short xMin, short yMin, short xMax, short yMax,
        int capHeight,
        double italicAngle,
        ushort fsType)
    {
        _rawBytes = rawBytes;
        PostScriptName = postScriptName;
        SourceFilePath = sourceFilePath;
        EmbeddingPermissionsFsType = fsType;
        _unicodeToGid = unicodeToGid;
        _advanceWidths = advanceWidths;
        _unitsPerEm = unitsPerEm > 0 ? unitsPerEm : 1000;
        _ascent = ascent;
        _descent = descent;
        _xMin = xMin;
        _yMin = yMin;
        _xMax = xMax;
        _yMax = yMax;
        _capHeight = capHeight;
        _italicAngle = italicAngle;
    }

    private short Scale(short value) => (short)Math.Round(value * 1000.0 / _unitsPerEm);

    public int GetWidth1000(ushort gid)
    {
        if (_advanceWidths.Length == 0) return 500;
        var raw = gid < _advanceWidths.Length ? _advanceWidths[gid] : _advanceWidths[^1];
        return (int)Math.Round(raw * 1000.0 / _unitsPerEm);
    }

    public ushort MapCodePoint(int codePoint)
    {
        if (_unicodeToGid.TryGetValue(codePoint, out var gid) && gid != 0)
        {
            _usedGlyphToUnicode.TryAdd(gid, codePoint);
            return gid;
        }
        // Track missing glyphs explicitly rather than silently dropping them without diagnostics
        MissingGlyphCount++;
        if (_unicodeToGid.TryGetValue(' ', out var spaceGid))
        {
            _usedGlyphToUnicode.TryAdd(spaceGid, ' ');
            return spaceGid;
        }
        return 0;
    }

    public double MeasureWidthPt(string text, double fontSizePt)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        long total1000 = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            var gid = MapCodePoint(rune.Value);
            total1000 += GetWidth1000(gid);
        }
        return total1000 * fontSizePt / 1000.0;
    }

    /// <summary>
    /// Encodes a Unicode string into a PDF hex string of 16-bit big-endian Glyph IDs (&lt;GGGG...&gt;)
    /// for use with /Identity-H Type0 fonts.
    /// </summary>
    public string EncodeToPdfHex(string text)
    {
        if (string.IsNullOrEmpty(text)) return "<>";
        var sb = new StringBuilder(text.Length * 4 + 2);
        sb.Append('<');
        foreach (var rune in text.EnumerateRunes())
        {
            var gid = MapCodePoint(rune.Value);
            sb.Append(gid.ToString("X4"));
        }
        sb.Append('>');
        return sb.ToString();
    }

    public string BuildCidWidthsArray()
    {
        if (_usedGlyphToUnicode.Count == 0) return "[]";
        var sb = new StringBuilder();
        sb.Append('[');
        foreach (var gid in _usedGlyphToUnicode.Keys.OrderBy(k => k))
        {
            sb.Append(gid).Append(" [").Append(GetWidth1000(gid)).Append("] ");
        }
        sb.Append(']');
        return sb.ToString();
    }

    /// <summary>
    /// Builds a valid PDF /ToUnicode CMap mapping every used 16-bit Glyph ID back to its exact UTF-16BE Unicode value
    /// so Adobe Acrobat, Chrome, Edge, and PdfPig extract lossless searchable Unicode text.
    /// </summary>
    public string BuildToUnicodeCMap()
    {
        var sb = new StringBuilder();
        sb.AppendLine("/CIDInit /ProcSet findresource begin");
        sb.AppendLine("12 dict begin");
        sb.AppendLine("begincmap");
        sb.AppendLine("/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def");
        sb.AppendLine("/CMapName /Adobe-Identity-UCS def");
        sb.AppendLine("/CMapType 2 def");
        sb.AppendLine("1 begincodespacerange");
        sb.AppendLine("<0000> <FFFF>");
        sb.AppendLine("endcodespacerange");

        var pairs = _usedGlyphToUnicode.OrderBy(kv => kv.Key).ToList();
        const int chunkSize = 100; // PDF spec limit per beginbfchar block
        for (var i = 0; i < pairs.Count; i += chunkSize)
        {
            var count = Math.Min(chunkSize, pairs.Count - i);
            sb.Append(count).AppendLine(" beginbfchar");
            for (var j = 0; j < count; j++)
            {
                var (gid, cp) = pairs[i + j];
                sb.Append('<').Append(gid.ToString("X4")).Append("> <");
                if (cp <= 0xFFFF)
                {
                    sb.Append(cp.ToString("X4"));
                }
                else
                {
                    var v = cp - 0x10000;
                    var hi = 0xD800 + (v >> 10);
                    var lo = 0xDC00 + (v & 0x3FF);
                    sb.Append(hi.ToString("X4")).Append(lo.ToString("X4"));
                }
                sb.AppendLine(">");
            }
            sb.AppendLine("endbfchar");
        }

        sb.AppendLine("endcmap");
        sb.AppendLine("CMapName currentdict /CMap defineresource pop");
        sb.AppendLine("end");
        sb.AppendLine("end");
        return sb.ToString();
    }

    public static TrueTypePdfFont? TryLoad(string ttfPath)
    {
        if (string.IsNullOrWhiteSpace(ttfPath) || !File.Exists(ttfPath)) return null;
        try
        {
            var bytes = File.ReadAllBytes(ttfPath);
            if (bytes.Length < 12) return null;

            var sfntVersion = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(0, 4));
            // Support standard TrueType (0x00010000) or 'true' (0x74727565); skip OpenType CFF ('OTTO') or TTC
            if (sfntVersion != 0x00010000 && sfntVersion != 0x74727565) return null;

            var numTables = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(4, 2));
            var tables = new Dictionary<string, (int Offset, int Length)>(numTables, StringComparer.Ordinal);
            for (var i = 0; i < numTables; i++)
            {
                var recPos = 12 + i * 16;
                if (recPos + 16 > bytes.Length) break;
                var tag = Encoding.ASCII.GetString(bytes, recPos, 4);
                var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(recPos + 8, 4));
                var length = (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(recPos + 12, 4));
                if (offset >= 0 && length >= 0 && offset + length <= bytes.Length)
                {
                    tables[tag] = (offset, length);
                }
            }

            if (!tables.TryGetValue("head", out var head) ||
                !tables.TryGetValue("hhea", out var hhea) ||
                !tables.TryGetValue("maxp", out var maxp) ||
                !tables.TryGetValue("hmtx", out var hmtx) ||
                !tables.TryGetValue("cmap", out var cmap))
            {
                return null;
            }

            int unitsPerEm = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(head.Offset + 18, 2));
            short xMin = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(head.Offset + 36, 2));
            short yMin = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(head.Offset + 38, 2));
            short xMax = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(head.Offset + 40, 2));
            short yMax = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(head.Offset + 42, 2));

            short ascent = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(hhea.Offset + 4, 2));
            short descent = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(hhea.Offset + 6, 2));
            int numberOfHMetrics = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(hhea.Offset + 34, 2));
            int numGlyphs = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(maxp.Offset + 4, 2));

            var advanceWidths = new ushort[Math.Max(numGlyphs, numberOfHMetrics)];
            ushort lastWidth = 500;
            for (var i = 0; i < numberOfHMetrics && hmtx.Offset + i * 4 + 2 <= bytes.Length; i++)
            {
                lastWidth = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(hmtx.Offset + i * 4, 2));
                advanceWidths[i] = lastWidth;
            }
            for (var i = numberOfHMetrics; i < advanceWidths.Length; i++)
            {
                advanceWidths[i] = lastWidth;
            }

            int capHeight = (int)(ascent * 0.72);
            ushort fsType = 0;
            if (tables.TryGetValue("OS/2", out var os2) && os2.Length >= 10)
            {
                var os2Ver = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(os2.Offset, 2));
                fsType = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(os2.Offset + 8, 2));

                // OpenType OS/2 fsType bits 0-3: 0x0002 = Restricted License Embedding (embedding strictly prohibited)
                if ((fsType & 0x000F) == 0x0002)
                {
                    return null;
                }

                if (os2Ver >= 2 && os2.Length >= 90)
                {
                    var ch = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(os2.Offset + 88, 2));
                    if (ch > 0) capHeight = ch;
                }
            }

            double italicAngle = 0;
            if (tables.TryGetValue("post", out var post) && post.Length >= 8)
            {
                var fixedVal = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(post.Offset + 4, 4));
                italicAngle = fixedVal / 65536.0;
            }

            var psName = ReadPostScriptName(bytes, tables) ?? Path.GetFileNameWithoutExtension(ttfPath);
            var unicodeMap = ReadCmap(bytes, cmap.Offset, cmap.Length);
            if (unicodeMap.Count == 0) return null;

            return new TrueTypePdfFont(
                bytes, psName, ttfPath, unicodeMap, advanceWidths,
                unitsPerEm, ascent, descent, xMin, yMin, xMax, yMax, capHeight, italicAngle, fsType);
        }
        catch
        {
            return null;
        }
    }

    private static string? ReadPostScriptName(byte[] bytes, Dictionary<string, (int Offset, int Length)> tables)
    {
        if (!tables.TryGetValue("name", out var nameTbl) || nameTbl.Length < 6) return null;
        var count = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(nameTbl.Offset + 2, 2));
        var strOffset = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(nameTbl.Offset + 4, 2));

        string? fallback = null;
        for (var i = 0; i < count; i++)
        {
            var rec = nameTbl.Offset + 6 + i * 12;
            if (rec + 12 > bytes.Length) break;
            var platformId = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(rec, 2));
            var nameId = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(rec + 6, 2));
            if (nameId != 6) continue; // PostScript Name

            var len = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(rec + 8, 2));
            var off = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(rec + 10, 2));
            var start = nameTbl.Offset + strOffset + off;
            if (start + len > bytes.Length) continue;

            var raw = platformId == 3
                ? Encoding.BigEndianUnicode.GetString(bytes, start, len)
                : Encoding.Latin1.GetString(bytes, start, len);

            var clean = SanitizePdfName(raw);
            if (!string.IsNullOrWhiteSpace(clean))
            {
                if (platformId == 3) return clean;
                fallback ??= clean;
            }
        }
        return fallback;
    }

    private static string SanitizePdfName(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '+') sb.Append(ch);
        }
        return sb.ToString();
    }

    private static Dictionary<int, ushort> ReadCmap(byte[] bytes, int cmapOffset, int cmapLength)
    {
        var map = new Dictionary<int, ushort>(2048);
        if (cmapLength < 4) return map;
        var numSubtables = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(cmapOffset + 2, 2));

        int format12Offset = -1;
        int format4Offset = -1;

        for (var i = 0; i < numSubtables; i++)
        {
            var rec = cmapOffset + 4 + i * 8;
            if (rec + 8 > bytes.Length) break;
            var platformId = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(rec, 2));
            var encodingId = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(rec + 2, 2));
            var subOff = (int)BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(rec + 4, 4));
            var absOff = cmapOffset + subOff;
            if (absOff + 2 > bytes.Length) continue;
            var format = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(absOff, 2));

            if (format == 12 && (platformId == 3 && encodingId == 10 || platformId == 0))
            {
                format12Offset = absOff;
            }
            else if (format == 4 && (platformId == 3 && encodingId == 1 || platformId == 0))
            {
                if (format4Offset < 0) format4Offset = absOff;
            }
        }

        if (format12Offset >= 0)
        {
            ParseCmapFormat12(bytes, format12Offset, map);
        }
        if (format4Offset >= 0)
        {
            ParseCmapFormat4(bytes, format4Offset, map);
        }
        return map;
    }

    private static void ParseCmapFormat12(byte[] bytes, int offset, Dictionary<int, ushort> map)
    {
        if (offset + 16 > bytes.Length) return;
        var numGroups = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset + 12, 4));
        for (uint i = 0; i < numGroups; i++)
        {
            var pos = offset + 16 + (int)i * 12;
            if (pos + 12 > bytes.Length) break;
            var startChar = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(pos, 4));
            var endChar = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(pos + 4, 4));
            var startGlyph = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(pos + 8, 4));
            if (endChar - startChar > 65536) continue; // safety guard
            for (var cp = startChar; cp <= endChar; cp++)
            {
                var gid = startGlyph + (cp - startChar);
                if (gid <= ushort.MaxValue)
                {
                    map[(int)cp] = (ushort)gid;
                }
            }
        }
    }

    private static void ParseCmapFormat4(byte[] bytes, int offset, Dictionary<int, ushort> map)
    {
        if (offset + 14 > bytes.Length) return;
        var segCount = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(offset + 6, 2)) / 2;
        var endCodesOff = offset + 14;
        var startCodesOff = endCodesOff + segCount * 2 + 2;
        var idDeltaOff = startCodesOff + segCount * 2;
        var idRangeOff = idDeltaOff + segCount * 2;

        if (idRangeOff + segCount * 2 > bytes.Length) return;

        for (var s = 0; s < segCount; s++)
        {
            var endCode = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(endCodesOff + s * 2, 2));
            var startCode = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(startCodesOff + s * 2, 2));
            var idDelta = BinaryPrimitives.ReadInt16BigEndian(bytes.AsSpan(idDeltaOff + s * 2, 2));
            var rangeOffPos = idRangeOff + s * 2;
            var rangeOff = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(rangeOffPos, 2));

            if (startCode == 0xFFFF && endCode == 0xFFFF) break;

            for (int cp = startCode; cp <= endCode; cp++)
            {
                ushort gid;
                if (rangeOff == 0)
                {
                    gid = unchecked((ushort)(cp + idDelta));
                }
                else
                {
                    var glyphIdxPos = rangeOffPos + rangeOff + (cp - startCode) * 2;
                    if (glyphIdxPos + 2 > bytes.Length) continue;
                    var rawGid = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(glyphIdxPos, 2));
                    gid = rawGid == 0 ? (ushort)0 : unchecked((ushort)(rawGid + idDelta));
                }
                if (gid != 0)
                {
                    map.TryAdd(cp, gid);
                }
            }
        }
    }
}

public sealed record ResolvedPdfFontSet(
    string RequestedFamily,
    string ResolvedFamily,
    bool WasSubstituted,
    string? SubstitutionNote,
    TrueTypePdfFont Regular,
    TrueTypePdfFont Bold,
    TrueTypePdfFont Italic);

public static class PdfSystemFontResolver
{
    private sealed record FontCandidate(string Family, string RegularFile, string BoldFile, string ItalicFile);

    private static readonly FontCandidate[] KnownFamilies =
    [
        new("Times New Roman", "times.ttf", "timesbd.ttf", "timesi.ttf"),
        new("Arial", "arial.ttf", "arialbd.ttf", "ariali.ttf"),
        new("Calibri", "calibri.ttf", "calibrib.ttf", "calibrii.ttf"),
        new("Georgia", "georgia.ttf", "georgiab.ttf", "georgiai.ttf"),
        new("Segoe UI", "segoeui.ttf", "segoeuib.ttf", "segoeuii.ttf"),
        new("Verdana", "verdana.ttf", "verdanab.ttf", "verdanai.ttf"),
        new("Garamond", "gara.ttf", "garabd.ttf", "garait.ttf"),
        new("Tahoma", "tahoma.ttf", "tahomabd.ttf", "tahoma.ttf")
    ];

    /// <summary>
    /// Resolves a TrueType font triplet (Regular, Bold, Italic) for the requested academic font family
    /// from the host OS Fonts directory. Never silently swaps unrelated families without recording substitution.
    /// </summary>
    public static ResolvedPdfFontSet? TryResolve(string? requestedFamily)
    {
        var req = string.IsNullOrWhiteSpace(requestedFamily) ? "Times New Roman" : requestedFamily.Trim();
        var fontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (string.IsNullOrWhiteSpace(fontsDir) || !Directory.Exists(fontsDir)) return null;

        // 1. Exact or alias match on requested family
        var exact = KnownFamilies.FirstOrDefault(f =>
            req.Contains(f.Family, StringComparison.OrdinalIgnoreCase) ||
            (f.Family == "Times New Roman" && req.Contains("Times", StringComparison.OrdinalIgnoreCase)) ||
            (f.Family == "Arial" && req.Contains("Helvetica", StringComparison.OrdinalIgnoreCase)));

        if (exact is not null)
        {
            var loaded = TryLoadCandidate(fontsDir, exact);
            if (loaded is not null)
            {
                return new ResolvedPdfFontSet(req, exact.Family, WasSubstituted: false, SubstitutionNote: null,
                    loaded.Value.Reg, loaded.Value.Bold, loaded.Value.Ital);
            }
        }

        // 2. Documented Unicode-capable TrueType fallback (prefer serif for serif requests, sans for sans)
        var preferSans = req.Contains("Sans", StringComparison.OrdinalIgnoreCase) ||
                         req.Contains("Arial", StringComparison.OrdinalIgnoreCase) ||
                         req.Contains("Calibri", StringComparison.OrdinalIgnoreCase) ||
                         req.Contains("Segoe", StringComparison.OrdinalIgnoreCase) ||
                         req.Contains("Helvetica", StringComparison.OrdinalIgnoreCase);

        var fallbackOrder = preferSans
            ? new[] { "Arial", "Segoe UI", "Calibri", "Times New Roman", "Georgia" }
            : new[] { "Times New Roman", "Georgia", "Arial", "Segoe UI", "Calibri" };

        foreach (var fbName in fallbackOrder)
        {
            var cand = KnownFamilies.FirstOrDefault(f => f.Family == fbName);
            if (cand is null) continue;
            var loaded = TryLoadCandidate(fontsDir, cand);
            if (loaded is not null)
            {
                var note = $"Requested font '{req}' was not found as an embeddable TrueType font; substituted with '{cand.Family}'.";
                return new ResolvedPdfFontSet(req, cand.Family, WasSubstituted: true, SubstitutionNote: note,
                    loaded.Value.Reg, loaded.Value.Bold, loaded.Value.Ital);
            }
        }

        return null;
    }

    private static (TrueTypePdfFont Reg, TrueTypePdfFont Bold, TrueTypePdfFont Ital)? TryLoadCandidate(string fontsDir, FontCandidate c)
    {
        var reg = TrueTypePdfFont.TryLoad(Path.Combine(fontsDir, c.RegularFile));
        if (reg is null) return null;
        var bold = TrueTypePdfFont.TryLoad(Path.Combine(fontsDir, c.BoldFile)) ?? reg;
        var ital = TrueTypePdfFont.TryLoad(Path.Combine(fontsDir, c.ItalicFile)) ?? reg;
        return (reg, bold, ital);
    }
}
