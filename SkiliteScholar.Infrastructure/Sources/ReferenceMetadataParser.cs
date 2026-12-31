using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Domain.Sources;

namespace SkiliteScholar.Infrastructure.Sources;

/// <summary>
/// Parses BibTeX (.bib) and RIS (.ris) bibliographic reference files locally and offline,
/// preserving Unicode characters, nested BibTeX braces, escaped characters, and author ordering.
/// Always produces metadata-only candidates (never treated as full-text sources).
/// </summary>
public sealed partial class ReferenceMetadataParser : IReferenceMetadataParser
{
    private const long MaxReferenceFileBytes = 10L * 1024 * 1024;

    [GeneratedRegex(@"(19|20)\d{2}", RegexOptions.Compiled)]
    private static partial Regex YearRegex();

    [GeneratedRegex(@"\b(?:doi\s*[:=]\s*|https?://(?:dx\.)?doi\.org/)?(10\.\d{4,9}/[^\s""'<>\]\)]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex CitationDoiRegex();

    [GeneratedRegex(@"https?://[^\s<>\]\)]+", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex CitationUrlRegex();

    [GeneratedRegex(@"^\s*(?:\[\d+\]|\d+[.)])\s*", RegexOptions.Compiled)]
    private static partial Regex LeadingNumberRegex();

    public Task<ReferenceImportPreviewResult> ParseTextAsync(
        string rawContent,
        string? formatHint = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(rawContent))
            {
                return new ReferenceImportPreviewResult(false, "Unknown", "Pasted Text", [], [], "Paste BibTeX, RIS, EndNote, or formatted citation text first.");
            }

            if (rawContent.Length > 2 * 1024 * 1024)
            {
                return new ReferenceImportPreviewResult(false, "Unknown", "Pasted Text", [], [], "Pasted text exceeds the 2 MB safety limit.");
            }

            var hint = (formatHint ?? string.Empty).Trim().ToLowerInvariant();
            var trimmed = rawContent.TrimStart();

            if (hint is "bibtex" or ".bib" or ".bibtex" || hint.EndsWith(".bib", StringComparison.Ordinal) || hint.EndsWith(".bibtex", StringComparison.Ordinal) || trimmed.StartsWith('@'))
            {
                return ParseBibTex(rawContent, "Pasted BibTeX", cancellationToken);
            }

            if (hint is "ris" or ".ris" || hint.EndsWith(".ris", StringComparison.Ordinal) || rawContent.Contains("TY  -", StringComparison.Ordinal))
            {
                return ParseRis(rawContent, "Pasted RIS", cancellationToken);
            }

            if (hint is "endnote_xml" or ".xml" || hint.EndsWith(".xml", StringComparison.Ordinal) || (trimmed.StartsWith('<') && rawContent.Contains("<record", StringComparison.OrdinalIgnoreCase)))
            {
                return ParseEndNoteXml(rawContent, "Pasted EndNote XML", cancellationToken);
            }

            if (hint is "endnote" or ".enw" || hint.EndsWith(".enw", StringComparison.Ordinal) || rawContent.Contains("%0 ", StringComparison.Ordinal) || rawContent.Contains("%T ", StringComparison.Ordinal))
            {
                return ParseEndNoteTagged(rawContent, "Pasted EndNote", cancellationToken);
            }

            return ParseFormattedCitations(rawContent, "Pasted Formatted Citation", cancellationToken);
        }, cancellationToken);
    }

    public Task<ReferenceImportPreviewResult> ParseFileAsync(string filePath, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return new ReferenceImportPreviewResult(false, "Unknown", string.Empty, [], [], "Reference file not found.");
            }

            var info = new FileInfo(filePath);
            if (info.Length == 0)
            {
                return new ReferenceImportPreviewResult(false, "Unknown", info.Name, [], [], "Reference file is empty.");
            }

            if (info.Length > MaxReferenceFileBytes)
            {
                return new ReferenceImportPreviewResult(false, "Unknown", info.Name, [], [], "Reference file exceeds the 10 MB safety limit.");
            }

            var content = File.ReadAllText(filePath, Encoding.UTF8);
            var ext = info.Extension.ToLowerInvariant();

            if (ext is ".bib" or ".bibtex" || content.TrimStart().StartsWith('@'))
            {
                return ParseBibTex(content, info.Name, cancellationToken);
            }

            if (ext == ".ris" || content.Contains("TY  -", StringComparison.Ordinal))
            {
                return ParseRis(content, info.Name, cancellationToken);
            }

            if (ext == ".xml" || (content.TrimStart().StartsWith('<') && content.Contains("<record", StringComparison.OrdinalIgnoreCase)))
            {
                return ParseEndNoteXml(content, info.Name, cancellationToken);
            }

            if (ext == ".enw" || content.Contains("%0 ", StringComparison.Ordinal) || content.Contains("%T ", StringComparison.Ordinal))
            {
                return ParseEndNoteTagged(content, info.Name, cancellationToken);
            }

            return new ReferenceImportPreviewResult(false, "Unknown", info.Name, [], [],
                "Unrecognized reference format. Supported formats are BibTeX (.bib), RIS (.ris), EndNote XML (.xml), and EndNote Tagged (.enw).");
        }, cancellationToken);
    }

    private static ReferenceImportPreviewResult ParseBibTex(string content, string fileName, CancellationToken cancellationToken)
    {
        var candidates = new List<ParsedReferenceCandidate>();
        var fileWarnings = new List<string>();
        var pos = 0;

        while (pos < content.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var at = content.IndexOf('@', pos);
            if (at < 0) break;

            pos = at + 1;
            var typeStart = pos;
            while (pos < content.Length && char.IsLetter(content[pos])) pos++;
            var entryType = content[typeStart..pos].Trim().ToLowerInvariant();

            while (pos < content.Length && char.IsWhiteSpace(content[pos])) pos++;
            if (pos >= content.Length || (content[pos] != '{' && content[pos] != '('))
            {
                continue;
            }

            var openChar = content[pos];
            var closeChar = openChar == '{' ? '}' : ')';
            pos++;

            // Skip @comment, @preamble, @string blocks cleanly.
            var bodyStart = pos;
            var depth = 1;
            while (pos < content.Length && depth > 0)
            {
                if (content[pos] == openChar) depth++;
                else if (content[pos] == closeChar) depth--;
                pos++;
            }

            if (depth != 0)
            {
                fileWarnings.Add($"Unclosed BibTeX @{entryType} entry near character {at}.");
                break;
            }

            if (entryType is "comment" or "preamble" or "string")
            {
                continue;
            }

            var body = content[bodyStart..(pos - 1)].Trim();
            var commaIdx = body.IndexOf(',');
            if (commaIdx < 0)
            {
                fileWarnings.Add($"Malformed BibTeX @{entryType} entry missing citation key separator.");
                continue;
            }

            var citeKey = body[..commaIdx].Trim();
            var fieldsPart = body[(commaIdx + 1)..];
            var fields = ParseBibTexFields(fieldsPart);

            var warnings = new List<string>();
            var knownKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "title", "author", "editor", "year", "date", "journal", "booktitle", "publisher",
                "edition", "volume", "number", "pages", "doi", "isbn", "issn", "url", "abstract",
                "keywords", "language", "school", "institution", "note", "urldate"
            };
            var unknownKeys = fields.Keys.Where(k => !knownKeys.Contains(k)).ToList();
            if (unknownKeys.Count > 0)
            {
                warnings.Add($"Unmapped BibTeX field(s) preserved only as notice: {string.Join(", ", unknownKeys)}");
            }

            var title = GetBib(fields, "title");
            var authors = ParseBibTexAuthors(GetBib(fields, "author"), isEditor: false);
            var editors = ParseBibTexAuthors(GetBib(fields, "editor"), isEditor: true, startOrder: authors.Count);
            authors.AddRange(editors);
            var yearStr = GetBib(fields, "year") ?? GetBib(fields, "date");
            var year = TryExtractYear(yearStr);

            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(title)) missing.Add("Title");
            if (authors.Count == 0) missing.Add("Authors");
            if (!year.HasValue) missing.Add("Publication Year");

            var metadata = new SaveAcademicSourceMetadataRequest(
                Title: title ?? $"(Untitled {citeKey})",
                PublicationYear: year,
                PublicationDate: GetBib(fields, "date"),
                SourceType: MapBibTexType(entryType),
                JournalOrConference: GetBib(fields, "journal") ?? GetBib(fields, "booktitle"),
                Publisher: GetBib(fields, "publisher"),
                Edition: GetBib(fields, "edition"),
                Volume: GetBib(fields, "volume"),
                Issue: GetBib(fields, "number"),
                PageRange: GetBib(fields, "pages")?.Replace("--", "-", StringComparison.Ordinal),
                Doi: GetBib(fields, "doi"),
                Isbn: GetBib(fields, "isbn"),
                Issn: GetBib(fields, "issn"),
                Url: GetBib(fields, "url"),
                Abstract: GetBib(fields, "abstract"),
                Keywords: GetBib(fields, "keywords"),
                Language: GetBib(fields, "language"),
                Institution: GetBib(fields, "school") ?? GetBib(fields, "institution"),
                AccessDate: GetBib(fields, "urldate"),
                UserNotes: GetBib(fields, "note"),
                ArticleNumber: GetBib(fields, "eid"),
                MetadataProvenance: MetadataProvenance.ImportedBibTeX,
                Authors: authors,
                Tags: []);

            candidates.Add(new ParsedReferenceCandidate(
                TempId: Guid.NewGuid(),
                RawFormat: "BibTeX",
                CitationKey: citeKey,
                Metadata: metadata,
                IsValid: !string.IsNullOrWhiteSpace(title),
                Warnings: warnings,
                MissingFields: missing,
                DuplicateMatch: null,
                IsSelected: !string.IsNullOrWhiteSpace(title)));
        }

        if (candidates.Count == 0 && fileWarnings.Count == 0)
        {
            fileWarnings.Add("No BibTeX entries were found in the file.");
        }

        return new ReferenceImportPreviewResult(true, "BibTeX", fileName, candidates, fileWarnings, null);
    }

    private static Dictionary<string, string> ParseBibTexFields(string fieldsPart)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var i = 0;

        while (i < fieldsPart.Length)
        {
            while (i < fieldsPart.Length && (char.IsWhiteSpace(fieldsPart[i]) || fieldsPart[i] == ',')) i++;
            if (i >= fieldsPart.Length) break;

            var nameStart = i;
            while (i < fieldsPart.Length && (char.IsLetterOrDigit(fieldsPart[i]) || fieldsPart[i] is '_' or '-')) i++;
            var key = fieldsPart[nameStart..i].Trim();
            while (i < fieldsPart.Length && char.IsWhiteSpace(fieldsPart[i])) i++;
            if (i >= fieldsPart.Length || fieldsPart[i] != '=')
            {
                while (i < fieldsPart.Length && fieldsPart[i] != ',') i++;
                continue;
            }

            i++; // skip '='
            while (i < fieldsPart.Length && char.IsWhiteSpace(fieldsPart[i])) i++;
            if (i >= fieldsPart.Length) break;

            string val;
            if (fieldsPart[i] == '{')
            {
                i++;
                var start = i;
                var depth = 1;
                while (i < fieldsPart.Length && depth > 0)
                {
                    if (fieldsPart[i] == '{' && (i == 0 || fieldsPart[i - 1] != '\\')) depth++;
                    else if (fieldsPart[i] == '}' && (i == 0 || fieldsPart[i - 1] != '\\')) depth--;
                    i++;
                }
                val = fieldsPart[start..Math.Max(start, i - 1)];
            }
            else if (fieldsPart[i] == '"')
            {
                i++;
                var start = i;
                var braceDepth = 0;
                while (i < fieldsPart.Length)
                {
                    if (fieldsPart[i] == '{') braceDepth++;
                    else if (fieldsPart[i] == '}' && braceDepth > 0) braceDepth--;
                    else if (fieldsPart[i] == '"' && braceDepth == 0 && (i == 0 || fieldsPart[i - 1] != '\\')) break;
                    i++;
                }
                val = fieldsPart[start..i];
                if (i < fieldsPart.Length && fieldsPart[i] == '"') i++;
            }
            else
            {
                var start = i;
                while (i < fieldsPart.Length && fieldsPart[i] != ',' && fieldsPart[i] != '\n' && fieldsPart[i] != '\r') i++;
                val = fieldsPart[start..i];
            }

            if (!string.IsNullOrWhiteSpace(key))
            {
                // Keep inner braces for author/editor fields so ParseBibTexAuthors can detect {Organization Name}.
                result[key] = key.Equals("author", StringComparison.OrdinalIgnoreCase) || key.Equals("editor", StringComparison.OrdinalIgnoreCase)
                    ? UnescapeBibTex(val, stripBraces: false)
                    : UnescapeBibTex(val, stripBraces: true);
            }
        }

        return result;
    }

    private static ReferenceImportPreviewResult ParseRis(string content, string fileName, CancellationToken cancellationToken)
    {
        var candidates = new List<ParsedReferenceCandidate>();
        var fileWarnings = new List<string>();
        var lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');

        Dictionary<string, List<string>>? current = null;

        void FinalizeRecord()
        {
            if (current is null || current.Count == 0) return;

            var warnings = new List<string>();
            var knownTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "TY", "TI", "T1", "AU", "A1", "A2", "A3", "ED", "PY", "Y1", "DA", "JO", "JF", "T2", "BT", "PB", "ET",
                "VL", "IS", "SP", "EP", "DO", "SN", "UR", "AB", "N2", "KW", "LA", "N1", "Y2", "ER"
            };
            var unknown = current.Keys.Where(k => !knownTags.Contains(k)).ToList();
            if (unknown.Count > 0)
            {
                warnings.Add($"Unmapped RIS tag(s): {string.Join(", ", unknown)}");
            }

            var ty = FirstRis(current, "TY") ?? "GEN";
            var title = FirstRis(current, "TI") ?? FirstRis(current, "T1");
            var rawAuthors = GetAllRis(current, "AU").Concat(GetAllRis(current, "A1")).ToList();
            var rawEditors = GetAllRis(current, "ED").Concat(GetAllRis(current, "A2")).Concat(GetAllRis(current, "A3")).ToList();
            // A trailing comma explicitly denotes a corporate author in RIS/EndNote interchange.
            // Convert that declaration to the existing corporate-author parser marker; do not guess from names.
            static string RisAuthor(string value) => value.TrimEnd().EndsWith(',')
                ? "{" + value.Trim().TrimEnd(',') + "}" : value;
            var authors = rawAuthors.Select((a, idx) => ParseSingleAuthor(RisAuthor(a), idx, isEditor: false)).ToList();
            authors.AddRange(rawEditors.Select((e, idx) => ParseSingleAuthor(RisAuthor(e), authors.Count + idx, isEditor: true)));
            var year = TryExtractYear(FirstRis(current, "PY") ?? FirstRis(current, "Y1") ?? FirstRis(current, "DA"));

            var sp = FirstRis(current, "SP");
            var ep = FirstRis(current, "EP");
            var pages = !string.IsNullOrWhiteSpace(sp) && !string.IsNullOrWhiteSpace(ep) ? $"{sp}-{ep}" : sp;

            var keywords = GetAllRis(current, "KW");
            string? isbn = null;
            string? issn = null;
            foreach (var snVal in GetAllRis(current, "SN"))
            {
                if (Regex.IsMatch(snVal.Trim(), @"^\d{4}-\d{3}[\dXx]$"))
                    issn ??= snVal.Trim();
                else if (AcademicSource.IsValidIsbn(snVal) || snVal.Count(char.IsDigit) >= 10)
                    isbn ??= snVal.Trim();
                else
                    issn ??= snVal.Trim();
            }

            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(title)) missing.Add("Title");
            if (authors.Count == 0) missing.Add("Authors");
            if (!year.HasValue) missing.Add("Publication Year");

            var metadata = new SaveAcademicSourceMetadataRequest(
                Title: title ?? "(Untitled RIS Entry)",
                PublicationYear: year,
                PublicationDate: FirstRis(current, "DA") ?? FirstRis(current, "Y1"),
                SourceType: MapRisType(ty),
                JournalOrConference: FirstRis(current, "JF") ?? FirstRis(current, "JO") ?? FirstRis(current, "T2") ?? FirstRis(current, "BT"),
                Publisher: FirstRis(current, "PB"),
                Edition: FirstRis(current, "ET"),
                Volume: FirstRis(current, "VL"),
                Issue: FirstRis(current, "IS"),
                PageRange: pages,
                Doi: FirstRis(current, "DO"),
                Isbn: isbn,
                Issn: issn,
                Url: FirstRis(current, "UR"),
                Abstract: FirstRis(current, "AB") ?? FirstRis(current, "N2"),
                Keywords: keywords.Count > 0 ? string.Join(", ", keywords) : null,
                Language: FirstRis(current, "LA"),
                Institution: null,
                AccessDate: FirstRis(current, "Y2"),
                UserNotes: FirstRis(current, "N1"),
                ArticleNumber: FirstRis(current, "C7"),
                MetadataProvenance: MetadataProvenance.ImportedRis,
                Authors: authors,
                Tags: []);

            candidates.Add(new ParsedReferenceCandidate(
                TempId: Guid.NewGuid(),
                RawFormat: "RIS",
                CitationKey: null,
                Metadata: metadata,
                IsValid: !string.IsNullOrWhiteSpace(title),
                Warnings: warnings,
                MissingFields: missing,
                DuplicateMatch: null,
                IsSelected: !string.IsNullOrWhiteSpace(title)));

            current = null;
        }

        string? lastTag = null;
        foreach (var rawLine in lines)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(rawLine)) continue;

            if (rawLine.Length >= 5 && rawLine[2] == ' ' && rawLine[3] == ' ' && rawLine[4] == '-')
            {
                var tag = rawLine[..2].Trim().ToUpperInvariant();
                var value = rawLine.Length > 6 ? rawLine[6..].Trim() : string.Empty;

                if (tag == "TY")
                {
                    FinalizeRecord();
                    current = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                }

                if (tag == "ER")
                {
                    FinalizeRecord();
                    lastTag = null;
                    continue;
                }

                current ??= new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                if (!current.TryGetValue(tag, out var list))
                {
                    list = [];
                    current[tag] = list;
                }
                if (!string.IsNullOrWhiteSpace(value))
                {
                    list.Add(value);
                }
                lastTag = tag;
            }
            else if (current is not null && lastTag is not null && current.TryGetValue(lastTag, out var prevList) && prevList.Count > 0)
            {
                // Multi-line RIS continuation line (common in AB/TI/N2)
                prevList[^1] = $"{prevList[^1]} {rawLine.Trim()}".Trim();
            }
        }

        FinalizeRecord();
        if (candidates.Count == 0)
        {
            fileWarnings.Add("No valid RIS records were found in the file.");
        }

        return new ReferenceImportPreviewResult(true, "RIS", fileName, candidates, fileWarnings, null);
    }

    private static List<AcademicAuthorDto> ParseBibTexAuthors(string? raw, bool isEditor = false, int startOrder = 0)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];
        var parts = Regex.Split(raw, @"\s+and\s+", RegexOptions.IgnoreCase)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToList();

        return parts.Select((p, idx) => ParseSingleAuthor(p, startOrder + idx, isEditor)).ToList();
    }

    private static AcademicAuthorDto ParseSingleAuthor(string raw, int order, bool isEditor = false)
    {
        var clean = raw.Trim();
        var isOrg = raw.StartsWith('{') && raw.EndsWith('}');
        clean = clean.Trim('{', '}').Trim();

        if (isOrg)
        {
            return new AcademicAuthorDto(Guid.NewGuid(), clean, null, null, IsOrganization: true, order, isEditor);
        }

        if (clean.Contains(','))
        {
            var segs = clean.Split(',', 2, StringSplitOptions.TrimEntries);
            var family = segs[0];
            var given = segs.Length > 1 ? segs[1] : null;
            var display = string.IsNullOrWhiteSpace(given) ? family : $"{given} {family}";
            return new AcademicAuthorDto(Guid.NewGuid(), display, family, given, IsOrganization: false, order, isEditor);
        }

        var tokens = clean.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length >= 2)
        {
            var family = tokens[^1];
            var given = string.Join(' ', tokens[..^1]);
            return new AcademicAuthorDto(Guid.NewGuid(), clean, family, given, IsOrganization: false, order, isEditor);
        }

        return new AcademicAuthorDto(Guid.NewGuid(), clean, clean, null, IsOrganization: false, order, isEditor);
    }

    private static string UnescapeBibTex(string value, bool stripBraces = true)
    {
        var s = value
            .Replace(@"\&", "&", StringComparison.Ordinal)
            .Replace(@"\%", "%", StringComparison.Ordinal)
            .Replace(@"\_", "_", StringComparison.Ordinal)
            .Replace(@"\$", "$", StringComparison.Ordinal)
            .Replace(@"\#", "#", StringComparison.Ordinal)
            .Replace(@"---", "—", StringComparison.Ordinal)
            .Replace(@"--", "–", StringComparison.Ordinal)
            .Replace(@"\'{a}", "á", StringComparison.Ordinal).Replace(@"\'a", "á", StringComparison.Ordinal)
            .Replace(@"\'{e}", "é", StringComparison.Ordinal).Replace(@"\'e", "é", StringComparison.Ordinal)
            .Replace(@"\'{i}", "í", StringComparison.Ordinal).Replace(@"\'i", "í", StringComparison.Ordinal)
            .Replace(@"\'{o}", "ó", StringComparison.Ordinal).Replace(@"\'o", "ó", StringComparison.Ordinal)
            .Replace(@"\'{u}", "ú", StringComparison.Ordinal).Replace(@"\'u", "ú", StringComparison.Ordinal)
            .Replace(@"\'{A}", "Á", StringComparison.Ordinal).Replace(@"\'A", "Á", StringComparison.Ordinal)
            .Replace(@"\'{E}", "É", StringComparison.Ordinal).Replace(@"\'E", "É", StringComparison.Ordinal)
            .Replace(@"\`{a}", "à", StringComparison.Ordinal).Replace(@"\`a", "à", StringComparison.Ordinal)
            .Replace(@"\`{e}", "è", StringComparison.Ordinal).Replace(@"\`e", "è", StringComparison.Ordinal)
            .Replace(@"\""{a}", "ä", StringComparison.Ordinal).Replace(@"\""a", "ä", StringComparison.Ordinal)
            .Replace(@"\""{o}", "ö", StringComparison.Ordinal).Replace(@"\""o", "ö", StringComparison.Ordinal)
            .Replace(@"\""{u}", "ü", StringComparison.Ordinal).Replace(@"\""u", "ü", StringComparison.Ordinal)
            .Replace(@"\""{O}", "Ö", StringComparison.Ordinal).Replace(@"\""O", "Ö", StringComparison.Ordinal)
            .Replace(@"\""{U}", "Ü", StringComparison.Ordinal).Replace(@"\""U", "Ü", StringComparison.Ordinal)
            .Replace(@"\^{a}", "â", StringComparison.Ordinal).Replace(@"\^a", "â", StringComparison.Ordinal)
            .Replace(@"\^{e}", "ê", StringComparison.Ordinal).Replace(@"\^e", "ê", StringComparison.Ordinal)
            .Replace(@"\^{o}", "ô", StringComparison.Ordinal).Replace(@"\^o", "ô", StringComparison.Ordinal)
            .Replace(@"\~{n}", "ñ", StringComparison.Ordinal).Replace(@"\~n", "ñ", StringComparison.Ordinal)
            .Replace(@"\~{a}", "ã", StringComparison.Ordinal).Replace(@"\~a", "ã", StringComparison.Ordinal)
            .Replace(@"\c{c}", "ç", StringComparison.Ordinal)
            .Replace(@"\o{}", "ø", StringComparison.Ordinal)
            .Replace(@"\ss{}", "ß", StringComparison.Ordinal);

        if (stripBraces)
        {
            // Remove protective BibTeX braces while preserving text.
            s = s.Replace("{", string.Empty, StringComparison.Ordinal).Replace("}", string.Empty, StringComparison.Ordinal);
        }
        return string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim();
    }

    private static string? GetBib(Dictionary<string, string> fields, string key) =>
        fields.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val) ? val : null;

    private static string? FirstRis(Dictionary<string, List<string>> map, string key) =>
        map.TryGetValue(key, out var list) && list.Count > 0 ? list[0] : null;

    private static IReadOnlyList<string> GetAllRis(Dictionary<string, List<string>> map, string key) =>
        map.TryGetValue(key, out var list) ? list : [];

    private static int? TryExtractYear(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var m = YearRegex().Match(raw);
        return m.Success && int.TryParse(m.Value, out var y) ? y : null;
    }

    private static AcademicSourceType MapBibTexType(string entryType) => entryType switch
    {
        "article" => AcademicSourceType.JournalArticle,
        "book" => AcademicSourceType.Book,
        "inbook" or "incollection" => AcademicSourceType.BookChapter,
        "inproceedings" or "conference" or "proceedings" => AcademicSourceType.ConferencePaper,
        "mastersthesis" => AcademicSourceType.Thesis,
        "phdthesis" => AcademicSourceType.Dissertation,
        "techreport" => AcademicSourceType.TechnicalReport,
        "online" or "electronic" => AcademicSourceType.Website,
        _ => AcademicSourceType.Other
    };

    private static ReferenceImportPreviewResult ParseEndNoteTagged(string content, string fileName, CancellationToken cancellationToken)
    {
        var candidates = new List<ParsedReferenceCandidate>();
        var current = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

        void Flush()
        {
            if (current.Count == 0) return;
            var title = FirstRis(current, "%T") ?? string.Empty;
            var authors = new List<AcademicAuthorDto>();
            var authorOrder = 0;
            foreach (var a in GetAllRis(current, "%A"))
            {
                authors.Add(ParseSingleAuthor(a, authorOrder++, isEditor: false));
            }
            foreach (var e in GetAllRis(current, "%E"))
            {
                authors.Add(ParseSingleAuthor(e, authorOrder++, isEditor: true));
            }

            var rawType = FirstRis(current, "%0") ?? "Journal Article";
            var sourceType = rawType.ToLowerInvariant() switch
            {
                var s when s.Contains("book section") || s.Contains("chapter") => AcademicSourceType.BookChapter,
                var s when s.Contains("book") => AcademicSourceType.Book,
                var s when s.Contains("conference") || s.Contains("proceedings") => AcademicSourceType.ConferencePaper,
                var s when s.Contains("dissertation") => AcademicSourceType.Dissertation,
                var s when s.Contains("thesis") => AcademicSourceType.Thesis,
                var s when s.Contains("report") => AcademicSourceType.TechnicalReport,
                var s when s.Contains("web") => AcademicSourceType.Website,
                var s when s.Contains("dataset") => AcademicSourceType.Dataset,
                _ => AcademicSourceType.JournalArticle
            };

            string? enwIsbn = null;
            string? enwIssn = null;
            foreach (var snVal in GetAllRis(current, "%@"))
            {
                if (Regex.IsMatch(snVal.Trim(), @"^\d{4}-\d{3}[\dXx]$"))
                    enwIssn ??= snVal.Trim();
                else
                    enwIsbn ??= snVal.Trim();
            }
            var enwKeywords = GetAllRis(current, "%K");

            var meta = new SaveAcademicSourceMetadataRequest(
                Title: title,
                PublicationYear: TryExtractYear(FirstRis(current, "%D")),
                PublicationDate: FirstRis(current, "%D"),
                SourceType: sourceType,
                JournalOrConference: FirstRis(current, "%J") ?? FirstRis(current, "%B"),
                Publisher: FirstRis(current, "%I"),
                Edition: FirstRis(current, "%7"),
                Volume: FirstRis(current, "%V"),
                Issue: FirstRis(current, "%N"),
                PageRange: FirstRis(current, "%P"),
                Doi: FirstRis(current, "%R"),
                Isbn: enwIsbn,
                Issn: enwIssn,
                Url: FirstRis(current, "%U"),
                Abstract: FirstRis(current, "%X"),
                Keywords: enwKeywords.Count > 0 ? string.Join(", ", enwKeywords) : null,
                Language: FirstRis(current, "%G"),
                Institution: FirstRis(current, "%C"),
                AccessDate: null,
                UserNotes: FirstRis(current, "%Z"),
                MetadataProvenance: MetadataProvenance.ImportedEndNote,
                Authors: authors,
                Tags: []);

            candidates.Add(new ParsedReferenceCandidate(
                Guid.NewGuid(), "EndNote Tagged", FirstRis(current, "%F"), meta,
                !string.IsNullOrWhiteSpace(title), [], string.IsNullOrWhiteSpace(title) ? ["Title"] : [], null));
            current.Clear();
        }

        foreach (var rawLine in content.Replace("\r\n", "\n").Split('\n'))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line))
            {
                Flush();
                continue;
            }
            if (line.Length >= 3 && line[0] == '%' && line[2] == ' ')
            {
                var tag = line[..2];
                if (tag == "%0" && current.Count > 0) Flush();
                if (!current.TryGetValue(tag, out var list))
                {
                    list = [];
                    current[tag] = list;
                }
                list.Add(line[3..].Trim());
            }
        }
        Flush();

        return new ReferenceImportPreviewResult(candidates.Count > 0, "EndNote Tagged", fileName, candidates, [],
            candidates.Count == 0 ? "No valid EndNote tagged entries found." : null);
    }

    private static ReferenceImportPreviewResult ParseFormattedCitations(
        string content,
        string sourceLabel,
        CancellationToken cancellationToken)
    {
        var candidates = new List<ParsedReferenceCandidate>();
        var fileWarnings = new List<string>
        {
            "Formatted citation parsing extracts identifiable fields heuristically. Review and confirm ambiguous or missing metadata before saving."
        };

        var entries = content
            .Replace("\r\n", "\n")
            .Replace('\r', '\n')
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => l.Length >= 15)
            .ToList();

        foreach (var rawEntry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = LeadingNumberRegex().Replace(rawEntry, string.Empty).Trim();
            if (line.Length < 12) continue;

            var doiMatch = CitationDoiRegex().Match(line);
            var doi = doiMatch.Success ? doiMatch.Groups[1].Value.TrimEnd('.', ',', ';', ')') : null;
            var urlMatch = CitationUrlRegex().Match(line);
            var url = urlMatch.Success ? urlMatch.Value.TrimEnd('.', ',', ';', ')') : null;

            // Strip trailing DOI/URL before parsing authors/year/title/venue
            var working = line;
            if (doiMatch.Success) working = working.Replace(doiMatch.Value, string.Empty, StringComparison.Ordinal).Trim();
            if (urlMatch.Success) working = working.Replace(urlMatch.Value, string.Empty, StringComparison.Ordinal).Trim();
            working = working.TrimEnd(' ', '.', ',');

            string? title = null;
            string? venue = null;
            string? volume = null;
            string? issue = null;
            string? pages = null;
            int? year = null;
            var authors = new List<AcademicAuthorDto>();
            var warnings = new List<string>();

            // Pattern 1: IEEE quoted title: Author(s), "Title," Venue, vol. X, no. Y, pp. A-B, YEAR.
            var ieeeQuoted = Regex.Match(working, @"^(.+?),\s*[""“](.+?)[""”],?\s*(.*)$");
            // Pattern 2: APA / Harvard author-date: Author(s) (YEAR). Title. Venue...
            var apaDate = Regex.Match(working, @"^(.+?)\s*\(\s*((?:19|20)\d{2})[a-z]?\s*\)\.?\s*(.+)$");

            if (ieeeQuoted.Success)
            {
                authors.AddRange(ParseFormattedAuthors(ieeeQuoted.Groups[1].Value));
                title = ieeeQuoted.Groups[2].Value.Trim().TrimEnd(',', '.');
                var tail = ieeeQuoted.Groups[3].Value.Trim();
                year = TryExtractYear(tail);
                ExtractVenueVolIssuePages(tail, out venue, out volume, out issue, out pages);
            }
            else if (apaDate.Success)
            {
                authors.AddRange(ParseFormattedAuthors(apaDate.Groups[1].Value));
                year = int.TryParse(apaDate.Groups[2].Value, out var y) ? y : null;
                var rest = apaDate.Groups[3].Value.Trim();
                var dotIdx = rest.IndexOf(". ", StringComparison.Ordinal);
                if (dotIdx > 8)
                {
                    title = rest[..dotIdx].Trim().TrimEnd('.');
                    var tail = rest[(dotIdx + 2)..].Trim();
                    ExtractVenueVolIssuePages(tail, out venue, out volume, out issue, out pages);
                }
                else
                {
                    title = rest.TrimEnd('.');
                }
            }
            else
            {
                year = TryExtractYear(working);
                title = working;
                warnings.Add("Citation format was not recognized as standard APA or IEEE; please review title, authors, and venue.");
            }

            var sourceType = BibliographicMetadataExtractor.ClassifySourceType(working, venue, null, null, volume, issue);
            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(title)) missing.Add("Title");
            if (authors.Count == 0) missing.Add("Authors");
            if (!year.HasValue) missing.Add("Publication Year");

            var meta = new SaveAcademicSourceMetadataRequest(
                Title: string.IsNullOrWhiteSpace(title) ? rawEntry : title,
                PublicationYear: year,
                PublicationDate: null,
                SourceType: sourceType,
                JournalOrConference: venue,
                Publisher: null,
                Edition: null,
                Volume: volume,
                Issue: issue,
                PageRange: pages,
                Doi: doi,
                Isbn: null,
                Issn: null,
                Url: url,
                Abstract: null,
                Keywords: null,
                Language: null,
                Institution: null,
                AccessDate: null,
                UserNotes: null,
                MetadataProvenance: MetadataProvenance.Manual,
                Authors: authors,
                Tags: []);

            candidates.Add(new ParsedReferenceCandidate(
                TempId: Guid.NewGuid(),
                RawFormat: "Formatted Citation",
                CitationKey: null,
                Metadata: meta,
                IsValid: !string.IsNullOrWhiteSpace(title),
                Warnings: warnings,
                MissingFields: missing,
                DuplicateMatch: null,
                IsSelected: !string.IsNullOrWhiteSpace(title)));
        }

        return new ReferenceImportPreviewResult(
            Succeeded: candidates.Count > 0,
            FormatName: "Formatted Citation",
            FileName: sourceLabel,
            Candidates: candidates,
            FileWarnings: fileWarnings,
            ErrorMessage: candidates.Count == 0 ? "No formatted citations could be parsed from the pasted text." : null);
    }

    private static List<AcademicAuthorDto> ParseFormattedAuthors(string raw)
    {
        var result = new List<AcademicAuthorDto>();
        if (string.IsNullOrWhiteSpace(raw)) return result;

        // Split APA "Surname, A. B., & Surname2, C." or IEEE "A. Smith and B. Jones"
        var normalized = Regex.Replace(raw.Trim(), @"\s+&\s+|\s+and\s+", " ; ", RegexOptions.IgnoreCase);
        // Also split between "Initials.," and next surname
        normalized = Regex.Replace(normalized, @"(?<=[A-Z]\.),\s*(?=[A-Z][a-z])", " ; ");

        var parts = normalized.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var order = 0;
        foreach (var part in parts)
        {
            var clean = part.Trim().TrimEnd(',');
            if (clean.Length < 3) continue;

            string? family = null;
            string? given = null;
            if (clean.Contains(','))
            {
                var split = clean.Split(',', 2, StringSplitOptions.TrimEntries);
                family = split[0];
                given = split.Length > 1 ? split[1] : null;
            }
            else
            {
                var words = clean.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (words.Length >= 2)
                {
                    family = words[^1];
                    given = string.Join(" ", words[..^1]);
                }
            }

            result.Add(new AcademicAuthorDto(Guid.NewGuid(), clean, family, given, false, order++));
        }

        return result;
    }

    private static void ExtractVenueVolIssuePages(
        string tail,
        out string? venue,
        out string? volume,
        out string? issue,
        out string? pages)
    {
        venue = null;
        volume = null;
        issue = null;
        pages = null;
        if (string.IsNullOrWhiteSpace(tail)) return;

        var volMatch = Regex.Match(tail, @"\bvol\.?\s*(\d+)\b", RegexOptions.IgnoreCase);
        if (volMatch.Success) volume = volMatch.Groups[1].Value;

        var issMatch = Regex.Match(tail, @"\bno\.?\s*(\d+)\b", RegexOptions.IgnoreCase);
        if (issMatch.Success) issue = issMatch.Groups[1].Value;

        // APA "14(2), 45-62"
        var apaVolIss = Regex.Match(tail, @",\s*(\d+)\s*\(\s*(\d+)\s*\)(?:,\s*(\d+\s*[-–]\s*\d+))?");
        if (apaVolIss.Success)
        {
            volume ??= apaVolIss.Groups[1].Value;
            issue ??= apaVolIss.Groups[2].Value;
            if (apaVolIss.Groups[3].Success) pages = apaVolIss.Groups[3].Value.Replace(" ", string.Empty);
        }

        var pageMatch = Regex.Match(tail, @"\bpp?\.?\s*(\d+\s*[-–]\s*\d+)\b", RegexOptions.IgnoreCase);
        if (pageMatch.Success) pages ??= pageMatch.Groups[1].Value.Replace(" ", string.Empty);

        // Extract venue before volume/year markers
        var venuePart = Regex.Split(tail, @",\s*(?:vol\.?\s*\d+|\d+\s*\(\d+\)|pp?\.?\s*\d+|\b(?:19|20)\d{2}\b)", RegexOptions.IgnoreCase)[0].Trim().TrimEnd(',', '.');
        if (venuePart.Length >= 3) venue = venuePart;
    }

    /// <summary>
    /// XXE-safe EndNote XML parser matching Java ReferenceInteroperabilityService.parseEndnoteXml.
    /// Prohibits DTDs and external entity resolution.
    /// </summary>
    private static ReferenceImportPreviewResult ParseEndNoteXml(string content, string sourceLabel, CancellationToken cancellationToken)
    {
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersFromEntities = 1024
            };

            using var sr = new StringReader(content);
            using var reader = XmlReader.Create(sr, settings);
            var doc = XDocument.Load(reader);
            var records = doc.Descendants().Where(e => string.Equals(e.Name.LocalName, "record", StringComparison.OrdinalIgnoreCase)).ToList();

            var candidates = new List<ParsedReferenceCandidate>();
            foreach (var rec in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string? GetEl(string localName) =>
                    rec.Descendants()
                        .FirstOrDefault(e => string.Equals(e.Name.LocalName, localName, StringComparison.OrdinalIgnoreCase))
                        ?.Value?.Trim();

                var title = GetEl("title");
                var refTypeEl = rec.Descendants().FirstOrDefault(e => string.Equals(e.Name.LocalName, "ref-type", StringComparison.OrdinalIgnoreCase));
                var typeAttr = refTypeEl?.Attribute("name")?.Value ?? refTypeEl?.Value ?? string.Empty;

                var authors = new List<AcademicAuthorDto>();
                var xmlAuthorOrder = 0;
                var primaryAuthorNodes = rec.Descendants()
                    .Where(e => string.Equals(e.Name.LocalName, "authors", StringComparison.OrdinalIgnoreCase))
                    .SelectMany(a => a.Elements().Where(c => string.Equals(c.Name.LocalName, "author", StringComparison.OrdinalIgnoreCase)))
                    .ToList();
                var secondaryAuthorNodes = rec.Descendants()
                    .Where(e => string.Equals(e.Name.LocalName, "secondary-authors", StringComparison.OrdinalIgnoreCase))
                    .SelectMany(a => a.Elements().Where(c => string.Equals(c.Name.LocalName, "author", StringComparison.OrdinalIgnoreCase)))
                    .ToList();

                if (primaryAuthorNodes.Count == 0 && secondaryAuthorNodes.Count == 0)
                {
                    primaryAuthorNodes = rec.Descendants()
                        .Where(e => string.Equals(e.Name.LocalName, "author", StringComparison.OrdinalIgnoreCase))
                        .ToList();
                }

                foreach (var node in primaryAuthorNodes)
                {
                    var name = node.Value?.Trim();
                    if (!string.IsNullOrWhiteSpace(name)) authors.Add(ParseSingleAuthor(name, xmlAuthorOrder++, isEditor: false));
                }
                foreach (var node in secondaryAuthorNodes)
                {
                    var name = node.Value?.Trim();
                    if (!string.IsNullOrWhiteSpace(name)) authors.Add(ParseSingleAuthor(name, xmlAuthorOrder++, isEditor: true));
                }

                var xmlKeywords = rec.Descendants()
                    .Where(e => string.Equals(e.Name.LocalName, "keyword", StringComparison.OrdinalIgnoreCase))
                    .Select(e => e.Value?.Trim())
                    .Where(v => !string.IsNullOrWhiteSpace(v))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var rawXmlIsbn = GetEl("isbn");
                string? xmlIsbn = null;
                string? xmlIssn = null;
                if (!string.IsNullOrWhiteSpace(rawXmlIsbn))
                {
                    if (Regex.IsMatch(rawXmlIsbn.Trim(), @"^\d{4}-\d{3}[\dXx]$")) xmlIssn = rawXmlIsbn.Trim();
                    else xmlIsbn = rawXmlIsbn.Trim();
                }

                var year = TryExtractYear(GetEl("year"));
                var venue = GetEl("secondary-title") ?? GetEl("full-title") ?? GetEl("periodical");
                var doi = GetEl("electronic-resource-num");
                var url = GetEl("url");
                var missing = new List<string>();
                if (string.IsNullOrWhiteSpace(title)) missing.Add("Title");
                if (authors.Count == 0) missing.Add("Authors");
                if (!year.HasValue) missing.Add("Publication Year");

                var meta = new SaveAcademicSourceMetadataRequest(
                    Title: string.IsNullOrWhiteSpace(title) ? "(Untitled EndNote Record)" : title,
                    PublicationYear: year,
                    PublicationDate: null,
                    SourceType: MapEndNoteType(typeAttr),
                    JournalOrConference: venue,
                    Publisher: GetEl("publisher"),
                    Edition: GetEl("edition"),
                    Volume: GetEl("volume"),
                    Issue: GetEl("number"),
                    PageRange: GetEl("pages"),
                    Doi: doi,
                    Isbn: xmlIsbn,
                    Issn: xmlIssn,
                    Url: url,
                    Abstract: GetEl("abstract"),
                    Keywords: xmlKeywords.Count > 0 ? string.Join(", ", xmlKeywords) : null,
                    Language: GetEl("language"),
                    Institution: null,
                    AccessDate: null,
                    UserNotes: GetEl("notes"),
                    MetadataProvenance: MetadataProvenance.ImportedEndNote,
                    Authors: authors,
                    Tags: []);

                candidates.Add(new ParsedReferenceCandidate(
                    Guid.NewGuid(), "EndNote XML", GetEl("label"), meta,
                    !string.IsNullOrWhiteSpace(title), [], missing, null, !string.IsNullOrWhiteSpace(title)));
            }

            return new ReferenceImportPreviewResult(candidates.Count > 0, "EndNote XML", sourceLabel, candidates, [],
                candidates.Count == 0 ? "No <record> entries were found in the EndNote XML." : null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ReferenceImportPreviewResult(false, "EndNote XML", sourceLabel, [], [],
                $"Invalid or unsafe EndNote XML: {ex.Message}");
        }
    }

    private static AcademicSourceType MapEndNoteType(string value)
    {
        var t = (value ?? string.Empty).Trim().ToLowerInvariant();
        if (t.Contains("journal") || t == "17") return AcademicSourceType.JournalArticle;
        if (t.Contains("chapter") || t == "5") return AcademicSourceType.BookChapter;
        if (t.Contains("book") || t == "6") return AcademicSourceType.Book;
        if (t.Contains("conference") || t == "10" || t == "47") return AcademicSourceType.ConferencePaper;
        if (t.Contains("thesis") || t == "32" || t == "9") return AcademicSourceType.Thesis;
        if (t.Contains("report") || t == "27" || t == "13") return AcademicSourceType.TechnicalReport;
        if (t.Contains("web") || t == "12") return AcademicSourceType.Website;
        return AcademicSourceType.Other;
    }

    private static AcademicSourceType MapRisType(string ty) => ty.ToUpperInvariant() switch
    {
        "JOUR" or "EJOUR" => AcademicSourceType.JournalArticle,
        "BOOK" or "EBOOK" => AcademicSourceType.Book,
        "CHAP" or "ECHAP" => AcademicSourceType.BookChapter,
        "CONF" or "CPAPER" => AcademicSourceType.ConferencePaper,
        "THES" => AcademicSourceType.Thesis,
        "RPRT" => AcademicSourceType.TechnicalReport,
        "GOVDOC" => AcademicSourceType.GovernmentReport,
        "ELEC" or "WEB" => AcademicSourceType.Website,
        "DATA" => AcademicSourceType.Dataset,
        "STAND" => AcademicSourceType.Standard,
        "COMP" => AcademicSourceType.SoftwareDocumentation,
        _ => AcademicSourceType.Other
    };
}
