using System.Text;
using System.Text.RegularExpressions;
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

            if (ext == ".enw" || content.Contains("%0 ", StringComparison.Ordinal) || content.Contains("%T ", StringComparison.Ordinal))
            {
                return ParseEndNoteTagged(content, info.Name, cancellationToken);
            }

            return new ReferenceImportPreviewResult(false, "Unknown", info.Name, [], [],
                "Unrecognized reference format. Supported formats are BibTeX (.bib), RIS (.ris), and EndNote Tagged (.enw).");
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
            var authorsRaw = GetBib(fields, "author") ?? GetBib(fields, "editor");
            var authors = ParseBibTexAuthors(authorsRaw);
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
                "TY", "TI", "T1", "AU", "A1", "PY", "Y1", "DA", "JO", "JF", "T2", "PB", "ET",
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
            var authors = rawAuthors.Select((a, idx) => ParseSingleAuthor(a, idx)).ToList();
            var year = TryExtractYear(FirstRis(current, "PY") ?? FirstRis(current, "Y1") ?? FirstRis(current, "DA"));

            var sp = FirstRis(current, "SP");
            var ep = FirstRis(current, "EP");
            var pages = !string.IsNullOrWhiteSpace(sp) && !string.IsNullOrWhiteSpace(ep) ? $"{sp}-{ep}" : sp;

            var keywords = GetAllRis(current, "KW");
            var sn = FirstRis(current, "SN");
            var isIsbn = sn is not null && sn.Count(char.IsDigit) >= 10;

            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(title)) missing.Add("Title");
            if (authors.Count == 0) missing.Add("Authors");
            if (!year.HasValue) missing.Add("Publication Year");

            var metadata = new SaveAcademicSourceMetadataRequest(
                Title: title ?? "(Untitled RIS Entry)",
                PublicationYear: year,
                PublicationDate: FirstRis(current, "DA") ?? FirstRis(current, "Y1"),
                SourceType: MapRisType(ty),
                JournalOrConference: FirstRis(current, "JF") ?? FirstRis(current, "JO") ?? FirstRis(current, "T2"),
                Publisher: FirstRis(current, "PB"),
                Edition: FirstRis(current, "ET"),
                Volume: FirstRis(current, "VL"),
                Issue: FirstRis(current, "IS"),
                PageRange: pages,
                Doi: FirstRis(current, "DO"),
                Isbn: isIsbn ? sn : null,
                Issn: !isIsbn ? sn : null,
                Url: FirstRis(current, "UR"),
                Abstract: FirstRis(current, "AB") ?? FirstRis(current, "N2"),
                Keywords: keywords.Count > 0 ? string.Join(", ", keywords) : null,
                Language: FirstRis(current, "LA"),
                Institution: null,
                AccessDate: FirstRis(current, "Y2"),
                UserNotes: FirstRis(current, "N1"),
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
            }
        }

        FinalizeRecord();
        if (candidates.Count == 0)
        {
            fileWarnings.Add("No valid RIS records were found in the file.");
        }

        return new ReferenceImportPreviewResult(true, "RIS", fileName, candidates, fileWarnings, null);
    }

    private static List<AcademicAuthorDto> ParseBibTexAuthors(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];
        var parts = Regex.Split(raw, @"\s+and\s+", RegexOptions.IgnoreCase)
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .ToList();

        return parts.Select((p, idx) => ParseSingleAuthor(p, idx)).ToList();
    }

    private static AcademicAuthorDto ParseSingleAuthor(string raw, int order)
    {
        var clean = raw.Trim();
        var isOrg = raw.StartsWith('{') && raw.EndsWith('}');
        clean = clean.Trim('{', '}').Trim();

        if (isOrg)
        {
            return new AcademicAuthorDto(Guid.NewGuid(), clean, null, null, IsOrganization: true, order);
        }

        if (clean.Contains(','))
        {
            var segs = clean.Split(',', 2, StringSplitOptions.TrimEntries);
            var family = segs[0];
            var given = segs.Length > 1 ? segs[1] : null;
            var display = string.IsNullOrWhiteSpace(given) ? family : $"{given} {family}";
            return new AcademicAuthorDto(Guid.NewGuid(), display, family, given, IsOrganization: false, order);
        }

        var tokens = clean.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length >= 2)
        {
            var family = tokens[^1];
            var given = string.Join(' ', tokens[..^1]);
            return new AcademicAuthorDto(Guid.NewGuid(), clean, family, given, IsOrganization: false, order);
        }

        return new AcademicAuthorDto(Guid.NewGuid(), clean, clean, null, IsOrganization: false, order);
    }

    private static string UnescapeBibTex(string value, bool stripBraces = true)
    {
        var s = value
            .Replace(@"\&", "&", StringComparison.Ordinal)
            .Replace(@"\%", "%", StringComparison.Ordinal)
            .Replace(@"\_", "_", StringComparison.Ordinal)
            .Replace(@"\'e", "é", StringComparison.Ordinal)
            .Replace(@"\'a", "á", StringComparison.Ordinal)
            .Replace(@"\""u", "ü", StringComparison.Ordinal)
            .Replace(@"\""o", "ö", StringComparison.Ordinal)
            .Replace(@"\~n", "ñ", StringComparison.Ordinal);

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
            var authors = GetAllRis(current, "%A").Select(a =>
            {
                var trimmed = a.Trim();
                if (trimmed.Contains(','))
                {
                    var parts = trimmed.Split(',', 2, StringSplitOptions.TrimEntries);
                    return new AcademicAuthorDto(Guid.Empty, $"{parts[1]} {parts[0]}".Trim(), parts[0], parts[1], false, 0);
                }
                var words = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                return new AcademicAuthorDto(Guid.Empty, trimmed, words.LastOrDefault(), words.Length > 1 ? string.Join(" ", words[..^1]) : null, false, 0);
            }).ToList();

            var rawType = FirstRis(current, "%0") ?? "Journal Article";
            var sourceType = rawType.ToLowerInvariant() switch
            {
                var s when s.Contains("book section") || s.Contains("chapter") => AcademicSourceType.BookChapter,
                var s when s.Contains("book") => AcademicSourceType.Book,
                var s when s.Contains("conference") || s.Contains("proceedings") => AcademicSourceType.ConferencePaper,
                var s when s.Contains("thesis") => AcademicSourceType.Thesis,
                var s when s.Contains("report") => AcademicSourceType.TechnicalReport,
                var s when s.Contains("web") => AcademicSourceType.Website,
                _ => AcademicSourceType.JournalArticle
            };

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
                Isbn: FirstRis(current, "%@"),
                Issn: null,
                Url: FirstRis(current, "%U"),
                Abstract: FirstRis(current, "%X"),
                Keywords: FirstRis(current, "%K"),
                Language: null,
                Institution: null,
                AccessDate: null,
                UserNotes: null,
                MetadataProvenance: MetadataProvenance.Manual,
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
        _ => AcademicSourceType.Other
    };
}
