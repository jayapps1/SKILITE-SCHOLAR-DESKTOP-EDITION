using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Export;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Assistant;
using SkiliteScholar.Domain.Export;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Persistence;
using A = DocumentFormat.OpenXml.Drawing;

namespace SkiliteScholar.Infrastructure.Export;

/// <summary>
/// Phase 5 Round-Trip Integrity Engine:
/// - Strict Open XML / ZIP security validation (size, zip-bomb, path traversal, macros, external rels, corruption).
/// - Multi-layer structure recovery (Custom XML + Bookmarks + Export Snapshot + Word Heading styles + fuzzy match).
/// - Strict workspace &amp; researcher isolation (cross-workspace metadata is treated as untrusted external DOCX).
/// - Word comments, tracked changes (explicit Final vs Original mode), citation provenance, figure changes,
///   and statistical table discrepancy detection (never overwrites ResearchAnalysisRuns).
/// - Non-destructive versioned commits via IDocumentVersionService and SavedResearchDrafts.
/// Works 100% offline with zero AI credit consumption.
/// </summary>
public sealed partial class DocxRoundTripService(
    IDbContextFactory<ScholarDbContext> dbFactory,
    ICurrentUserContext currentUser,
    IDocumentVersionService versionService,
    TimeProvider timeProvider,
    ILogger<DocxRoundTripService> logger) : IDocxRoundTripService
{
    private const long MaxDocxFileSizeBytes = 50L * 1024 * 1024;          // 50 MB
    private const long MaxDecompressedBytes = 200L * 1024 * 1024;         // 200 MB
    private const int MaxZipEntries = 5000;
    private const double MaxCompressionRatio = 100.0;

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private static readonly HashSet<string> BoilerplateHeadings = new(StringComparer.OrdinalIgnoreCase)
    {
        "TABLE OF CONTENTS", "LIST OF FIGURES", "LIST OF TABLES", "LIST OF ABBREVIATIONS",
        "REFERENCES", "BIBLIOGRAPHY", "DECLARATION", "CERTIFICATION", "DEDICATION", "ACKNOWLEDGEMENTS", "ABSTRACT"
    };

    private static readonly HashSet<string> ForbiddenMacroExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bin", ".exe", ".dll", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".jse", ".wsf", ".scr", ".msi"
    };

    [GeneratedRegex(@"^(?:CHAPTER\s+)?(\d+(?:\.\d+)*)\s*[:.\-]?\s*(.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex NumberedHeadingRegex();

    [GeneratedRegex(@"\[(\d+(?:\s*[,–\-]\s*\d+)*)\]", RegexOptions.Compiled)]
    private static partial Regex NumericCitationRegex();

    [GeneratedRegex(@"\([A-Z][A-Za-z\-]+(?:\s+(?:&|and)\s+[A-Z][A-Za-z\-]+|\s+et\s+al\.)?,\s*\d{4}[a-z]?(?:,\s*pp?\.\s*\d+(?:[-–]\d+)?)?\)", RegexOptions.Compiled)]
    private static partial Regex AuthorYearCitationRegex();

    public Task<DocxPackageValidationResult> ValidateDocxPackageAsync(
        string filePath,
        CancellationToken ct = default) =>
        Task.Run(() => ValidatePackageCore(filePath, ct), ct);

    private static DocxPackageValidationResult ValidatePackageCore(string filePath, CancellationToken ct)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            errors.Add("The selected Word document file could not be found.");
            return new DocxPackageValidationResult(false, 0, 0, string.Empty, errors, warnings);
        }

        var ext = Path.GetExtension(filePath);
        if (!ext.Equals(".docx", StringComparison.OrdinalIgnoreCase))
        {
            errors.Add($"Unsupported file extension '{ext}'. Only standard .docx Word documents are accepted (macro-enabled .docm files are rejected).");
            return new DocxPackageValidationResult(false, 0, 0, string.Empty, errors, warnings);
        }

        var fi = new FileInfo(filePath);
        if (fi.Length == 0)
        {
            errors.Add("The selected .docx file is empty.");
            return new DocxPackageValidationResult(false, 0, 0, string.Empty, errors, warnings);
        }
        if (fi.Length > MaxDocxFileSizeBytes)
        {
            errors.Add($"The file exceeds the maximum supported size of {MaxDocxFileSizeBytes / (1024 * 1024)} MB.");
            return new DocxPackageValidationResult(false, fi.Length, 0, string.Empty, errors, warnings);
        }

        string sha256;
        using (var fs = File.OpenRead(filePath))
        {
            Span<byte> header = stackalloc byte[4];
            var read = fs.Read(header);
            // Encrypted Office files use OLE Compound File header (D0 CF 11 E0)
            if (read >= 4 && header[0] == 0xD0 && header[1] == 0xCF && header[2] == 0x11 && header[3] == 0xE0)
            {
                errors.Add("This Word document appears to be password-protected or encrypted. Remove password protection in Word before importing.");
                return new DocxPackageValidationResult(false, fi.Length, 0, string.Empty, errors, warnings);
            }
            if (read < 4 || header[0] != (byte)'P' || header[1] != (byte)'K')
            {
                errors.Add("This file is not a valid Open XML (.docx) archive or is corrupted.");
                return new DocxPackageValidationResult(false, fi.Length, 0, string.Empty, errors, warnings);
            }

            fs.Position = 0;
            sha256 = Convert.ToHexStringLower(SHA256.HashData(fs));
        }

        long totalUncompressed = 0;
        var hasMainDocument = false;

        try
        {
            using var zip = ZipFile.OpenRead(filePath);
            if (zip.Entries.Count > MaxZipEntries)
            {
                errors.Add($"Archive contains too many entries ({zip.Entries.Count} > {MaxZipEntries}).");
                return new DocxPackageValidationResult(false, fi.Length, 0, sha256, errors, warnings);
            }

            foreach (var entry in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                var fullName = entry.FullName.Replace('\\', '/');

                if (fullName.Contains("..", StringComparison.Ordinal) || fullName.StartsWith('/') || fullName.Contains(':'))
                {
                    errors.Add($"Unsafe archive path detected: '{entry.FullName}'.");
                    continue;
                }

                totalUncompressed += Math.Max(0, entry.Length);
                if (totalUncompressed > MaxDecompressedBytes)
                {
                    errors.Add("Archive exceeds the maximum safe decompressed size limit (possible zip bomb).");
                    break;
                }

                var entryExt = Path.GetExtension(fullName);
                if (ForbiddenMacroExtensions.Contains(entryExt)
                    || fullName.Contains("vbaProject", StringComparison.OrdinalIgnoreCase)
                    || fullName.Contains("vbaData", StringComparison.OrdinalIgnoreCase)
                    || fullName.Contains("activeX/", StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"Macro, ActiveX, or active binary payload detected ('{fullName}') and rejected for security.");
                    continue;
                }

                if (fullName.Equals("word/document.xml", StringComparison.OrdinalIgnoreCase))
                {
                    hasMainDocument = true;
                }

                // Inspect .rels for unsafe external relationships (allow standard hyperlinks only)
                if (fullName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        using var relStream = entry.Open();
                        var relDoc = XDocument.Load(relStream);
                        foreach (var rel in relDoc.Descendants().Where(e => e.Name.LocalName == "Relationship"))
                        {
                            var targetMode = rel.Attribute("TargetMode")?.Value;
                            var relType = rel.Attribute("Type")?.Value ?? string.Empty;
                            if (string.Equals(targetMode, "External", StringComparison.OrdinalIgnoreCase)
                                && !relType.EndsWith("/hyperlink", StringComparison.OrdinalIgnoreCase))
                            {
                                errors.Add($"Unsafe external relationship detected in '{fullName}' (type: {relType}).");
                            }
                        }
                    }
                    catch
                    {
                        warnings.Add($"Could not inspect relationship file '{fullName}'.");
                    }
                }
            }

            if (totalUncompressed > 10L * 1024 * 1024 && fi.Length > 0 && (double)totalUncompressed / fi.Length > MaxCompressionRatio)
            {
                errors.Add("Suspicious archive compression ratio detected (possible zip bomb).");
            }

            if (!hasMainDocument)
            {
                errors.Add("The .docx archive is missing 'word/document.xml' and cannot be parsed.");
            }
        }
        catch (InvalidDataException)
        {
            errors.Add("The .docx archive is corrupted or truncated and could not be opened.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            errors.Add($"Could not validate .docx package: {ex.Message}");
        }

        return new DocxPackageValidationResult(errors.Count == 0, fi.Length, totalUncompressed, sha256, errors, warnings);
    }

    public async Task<DocxImportPreviewDto> AnalyzeForImportAsync(
        Guid workspaceId,
        string filePath,
        TrackedChangeImportMode trackedChangeMode = TrackedChangeImportMode.AcceptFinalVisible,
        CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, ct).ConfigureAwait(false);
        var validation = await ValidateDocxPackageAsync(filePath, ct).ConfigureAwait(false);
        var fileName = string.IsNullOrWhiteSpace(filePath) ? string.Empty : Path.GetFileName(filePath);

        if (!validation.IsValid)
        {
            return new DocxImportPreviewDto(
                validation, filePath, fileName, validation.FileSha256,
                HasSkiliteMetadata: false, MatchedExportSnapshotId: null, MatchedExportRevision: null,
                IsExternalDocument: true, HasCrossWorkspaceMetadata: false, IsDuplicateImport: false, PreviousImportUtc: null,
                TrackedChangeMode: trackedChangeMode,
                RecoveredSections: [], MissingWorkspaceSections: [], Comments: [], TrackedChanges: [],
                DetectedCitations: [], StatisticalDiscrepancies: [], FigureChanges: [], UnsupportedElements: [],
                Warnings: validation.Errors);
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var doc = await db.ResearchDocuments
            .AsNoTracking()
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId, ct)
            .ConfigureAwait(false);

        var activeSections = doc is null
            ? []
            : DocumentHierarchyHelper.OrderHierarchically(doc.Sections.Where(s => !s.IsArchivedByTemplateSync));

        var prevImport = (await db.DocumentRoundTripImportRecords
            .AsNoTracking()
            .Where(r => r.WorkspaceId == workspaceId && r.SourceFileSha256 == validation.FileSha256)
            .ToListAsync(ct)
            .ConfigureAwait(false))
            .OrderByDescending(r => r.ImportedUtc)
            .FirstOrDefault();

        // Parse Open XML package safely
        var parsed = await Task.Run(() => ParseWordPackage(filePath, trackedChangeMode, ct), ct).ConfigureAwait(false);

        var warnings = new List<string>(validation.Warnings);
        var hasSkiliteMeta = parsed.EmbeddedManifest is not null || parsed.CustomPropsSnapshotId.HasValue;
        var hasCrossWorkspace = false;
        DocumentExportSnapshot? matchedSnapshot = null;
        DocxRoundTripManifest? trustedManifest = null;

        if (hasSkiliteMeta)
        {
            var embeddedWsId = parsed.EmbeddedManifest?.WorkspaceId ?? parsed.CustomPropsWorkspaceId;
            if (embeddedWsId.HasValue && embeddedWsId.Value != workspaceId)
            {
                // Strict workspace isolation: NEVER trust cross-workspace IDs!
                hasCrossWorkspace = true;
                warnings.Add("This Word document contains round-trip metadata from a different workspace. It is treated as an external document and requires explicit local section mapping.");
            }
            else
            {
                var candidateSnapId = parsed.EmbeddedManifest?.ExportSnapshotId ?? parsed.CustomPropsSnapshotId;
                if (candidateSnapId.HasValue)
                {
                    matchedSnapshot = await db.DocumentExportSnapshots
                        .AsNoTracking()
                        .FirstOrDefaultAsync(s => s.WorkspaceId == workspaceId && s.Id == candidateSnapId.Value, ct)
                        .ConfigureAwait(false);
                }
                trustedManifest = parsed.EmbeddedManifest;
            }
        }

        var isExternal = !hasSkiliteMeta || hasCrossWorkspace;
        if (isExternal && !hasCrossWorkspace)
        {
            warnings.Add("No Skilite Scholar round-trip metadata was found. Structure was recovered from Word heading styles and requires review before import.");
        }

        if (prevImport is not null)
        {
            warnings.Add($"This exact file (identical SHA-256 fingerprint) was previously imported on {prevImport.ImportedUtc:yyyy-MM-dd HH:mm} UTC.");
        }

        if (parsed.Comments.Count > 0)
        {
            warnings.Add($"{parsed.Comments.Count} Microsoft Word comment(s) detected. Comments are summarized for review and will not be silently discarded.");
        }

        if (parsed.TrackedChanges.Count > 0)
        {
            warnings.Add($"{parsed.TrackedChanges.Count} tracked change(s) detected. Currently previewing with mode: {trackedChangeMode}.");
        }

        // Load baseline snapshot items if available
        var snapSections = matchedSnapshot is not null
            ? (JsonSerializer.Deserialize<List<DocxManifestSectionEntry>>(matchedSnapshot.SectionsSnapshotJson, JsonOpts) ?? [])
            : (trustedManifest?.Sections.ToList() ?? []);
        var snapCitations = matchedSnapshot is not null
            ? (JsonSerializer.Deserialize<List<DocxManifestCitationEntry>>(matchedSnapshot.CitationsSnapshotJson, JsonOpts) ?? [])
            : (trustedManifest?.Citations.ToList() ?? []);
        var snapTables = matchedSnapshot is not null
            ? (JsonSerializer.Deserialize<List<DocxManifestTableEntry>>(matchedSnapshot.TablesSnapshotJson, JsonOpts) ?? [])
            : (trustedManifest?.Tables.ToList() ?? []);
        var snapFigures = matchedSnapshot is not null
            ? (JsonSerializer.Deserialize<List<DocxManifestFigureEntry>>(matchedSnapshot.FiguresSnapshotJson, JsonOpts) ?? [])
            : (trustedManifest?.Figures.ToList() ?? []);

        var authorizedCitations = await db.DocumentCitationAnchors.AsNoTracking()
            .Where(a => a.WorkspaceId == workspaceId && a.ResearchDocumentId == (doc != null ? doc.Id : Guid.Empty))
            .ToDictionaryAsync(a => a.Id, ct).ConfigureAwait(false);
        var citationBookmarkMap = snapCitations.Where(c => authorizedCitations.TryGetValue(c.AnchorId, out var anchor)
                && anchor.ReferenceId == c.ReferenceId)
            .GroupBy(c => AcademicDocxExporter.BuildBookmarkName("sk_cit", c.AnchorId), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single(), StringComparer.OrdinalIgnoreCase);
        var currentTableAnchors = await db.DocumentTableAnchors.AsNoTracking()
            .Where(t => t.WorkspaceId == workspaceId && t.ResearchDocumentId == (doc != null ? doc.Id : Guid.Empty))
            .ToListAsync(ct).ConfigureAwait(false);
        var validTables = currentTableAnchors.Select(t => (t.ResearchDocumentSectionId, t.Id)).ToHashSet();
        foreach (var section in activeSections)
        {
            try
            {
                var content = JsonSerializer.Deserialize<StructuredSectionContent>(section.StructuredContentJson, JsonOpts);
                foreach (var block in content?.Blocks ?? [])
                    if (block.BlockType == "table" && block.TableAnchorId is Guid id) validTables.Add((section.Id, id));
            }
            catch (JsonException) { }
        }
        var tableBookmarkMap = snapTables.Where(t => validTables.Contains((t.SectionId, t.TableAnchorId)))
            .GroupBy(t => AcademicDocxExporter.BuildBookmarkName("sk_tbl", t.TableAnchorId), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single(), StringComparer.OrdinalIgnoreCase);

        var sectionById = activeSections.ToDictionary(s => s.Id);
        var sectionByBookmark = activeSections.ToDictionary(
            s => AcademicDocxExporter.BuildBookmarkName("sk_sec", s.Id),
            s => s,
            StringComparer.OrdinalIgnoreCase);
        var snapSecById = snapSections.ToDictionary(s => s.SectionId);

        // Layered structure recovery
        var recovered = new List<DocxRecoveredSectionDto>();
        var claimedTargetIds = new HashSet<Guid>();

        for (var i = 0; i < parsed.Sections.Count; i++)
        {
            var pSec = parsed.Sections[i];
            ResearchDocumentSection? matchedTarget = null;
            var confidence = ImportConfidenceLevel.UnmappedContent;
            var reason = "New or unmapped heading in imported Word document.";
            var secWarnings = new List<string>();

            // Layer 1: Exact Bookmark / Manifest ID match (only when NOT cross-workspace)
            if (!hasCrossWorkspace && !string.IsNullOrWhiteSpace(pSec.BookmarkName)
                && sectionByBookmark.TryGetValue(pSec.BookmarkName, out var bmTarget)
                && !claimedTargetIds.Contains(bmTarget.Id))
            {
                matchedTarget = bmTarget;
                confidence = ImportConfidenceLevel.ExactIdentityMatch;
                reason = "Matched by embedded Skilite section bookmark and workspace identity.";
            }

            // Layer 2: Exact normalized full heading or title match
            if (matchedTarget is null)
            {
                var normImported = NormalizeHeading(pSec.Heading);
                var normTitle = NormalizeHeading(pSec.TitleWithoutNumber);
                var exactCandidates = activeSections
                    .Where(s => !claimedTargetIds.Contains(s.Id)
                        && (NormalizeHeading(BuildFullHeading(s)) == normImported
                            || (!string.IsNullOrEmpty(normTitle) && NormalizeHeading(s.Title) == normTitle)))
                    .ToList();

                if (exactCandidates.Count == 1)
                {
                    matchedTarget = exactCandidates[0];
                    confidence = hasSkiliteMeta && !hasCrossWorkspace
                        ? ImportConfidenceLevel.ReliableStructuralMatch
                        : ImportConfidenceLevel.ReliableStructuralMatch;
                    reason = "Matched reliably by normalized Word heading structure.";
                }
                else if (exactCandidates.Count > 1)
                {
                    matchedTarget = exactCandidates[0];
                    confidence = ImportConfidenceLevel.AmbiguousMatch;
                    reason = $"Multiple workspace sections match '{pSec.Heading}'. Confirm mapping manually.";
                    secWarnings.Add(reason);
                }
            }

            // Layer 3: Snapshot content hash / fuzzy token overlap
            if (matchedTarget is null && !string.IsNullOrWhiteSpace(pSec.PlainText))
            {
                var pHash = ComputeTextSha256(pSec.PlainText);
                var hashMatch = snapSections.FirstOrDefault(ss => ss.ContentSha256 == pHash && sectionById.ContainsKey(ss.SectionId) && !claimedTargetIds.Contains(ss.SectionId));
                if (hashMatch is not null)
                {
                    matchedTarget = sectionById[hashMatch.SectionId];
                    confidence = ImportConfidenceLevel.SuggestedContentMatch;
                    reason = "Heading was renamed in Word, but body text matches the original export snapshot.";
                    secWarnings.Add("Section heading appears renamed in Word.");
                }
                else
                {
                    var best = activeSections
                        .Where(s => !claimedTargetIds.Contains(s.Id))
                        .Select(s => (Sec: s, Score: ComputeTokenOverlap(pSec.TitleWithoutNumber, s.Title)))
                        .Where(x => x.Score >= 0.5)
                        .OrderByDescending(x => x.Score)
                        .ToList();

                    if (best.Count == 1 || (best.Count > 1 && best[0].Score - best[1].Score >= 0.2))
                    {
                        matchedTarget = best[0].Sec;
                        confidence = ImportConfidenceLevel.SuggestedContentMatch;
                        reason = $"Suggested match by heading similarity ({best[0].Score:P0}).";
                    }
                    else if (best.Count > 1)
                    {
                        matchedTarget = best[0].Sec;
                        confidence = ImportConfidenceLevel.AmbiguousMatch;
                        reason = "Ambiguous heading similarity across multiple workspace sections.";
                        secWarnings.Add(reason);
                    }
                }
            }

            if (matchedTarget is not null)
            {
                claimedTargetIds.Add(matchedTarget.Id);
            }

            var hasContentChanges = true;
            if (matchedTarget is not null)
            {
                StructuredSectionContent? currentContent = null;
                try { currentContent = JsonSerializer.Deserialize<StructuredSectionContent>(matchedTarget.StructuredContentJson, JsonOpts); }
                catch (JsonException) { }
                var baselineBlocks = AcademicTableCaptionNormalizer.Normalize(currentContent?.Blocks ?? []);
                var baselineProse = baselineBlocks.Count > 0
                    ? StructuredContentTraversal.ExtractPlainText(baselineBlocks.Where(b => b.BlockType != "table"))
                    : matchedTarget.PlainTextSnapshot;
                var importedProse = StructuredContentTraversal.ExtractPlainText(pSec.Blocks.Where(b => b.BlockType != "table"));
                var baselineTables = baselineBlocks.Where(b => b.BlockType == "table").ToList();
                foreach (var table in currentTableAnchors.Where(t => t.ResearchDocumentSectionId == matchedTarget.Id).OrderBy(t => t.PositionOrder))
                {
                    if (baselineTables.Any(b => b.TableAnchorId == table.Id)) continue;
                    var headers = JsonSerializer.Deserialize<List<string>>(table.HeadersJson, JsonOpts) ?? [];
                    var rows = JsonSerializer.Deserialize<List<List<string>>>(table.RowsJson, JsonOpts) ?? [];
                    baselineTables.Add(new StructuredBlock("table", TableAnchorId: table.Id, TableCaption: table.Caption,
                        TableRows: new[] { new StructuredTableRow(headers) }.Concat(rows.Select(row => new StructuredTableRow(row))).ToArray()));
                }
                string TableSignature(StructuredBlock table) => NormalizeWhitespace(AcademicTableCaptionNormalizer.NormalizeTitle(table.TableCaption))
                    + "|" + NormalizeWhitespace(StructuredContentTraversal.ExtractPlainText([table]));
                hasContentChanges = NormalizeWhitespace(baselineProse) != NormalizeWhitespace(importedProse)
                    || !baselineTables.Select(TableSignature).SequenceEqual(pSec.Blocks.Where(b => b.BlockType == "table").Select(TableSignature));
            }

            if (!hasSkiliteMeta && matchedTarget is not null && confidence == ImportConfidenceLevel.ReliableStructuralMatch)
            {
                // Still reliable structural match, note missing metadata at document level
            }

            IReadOnlyList<StructuredInlineRun> RestoreRuns(IReadOnlyList<StructuredInlineRun> runs) => runs.Select(run =>
            {
                Guid? id = null;
                if (!hasCrossWorkspace && matchedTarget is not null && run.ImportedCitationBookmark is { } key
                    && citationBookmarkMap.TryGetValue(key, out var citation)
                    && authorizedCitations[citation.AnchorId].ResearchDocumentSectionId == matchedTarget.Id) id = citation.AnchorId;
                return run with { CitationAnchorId = id, ImportedCitationBookmark = null };
            }).ToArray();
            var recoveredBlocks = pSec.Blocks.Select(block =>
            {
                Guid? tableId = null;
                if (!hasCrossWorkspace && matchedTarget is not null && block.ImportedTableBookmark is { } key
                    && tableBookmarkMap.TryGetValue(key, out var table) && table.SectionId == matchedTarget.Id) tableId = table.TableAnchorId;
                var rows = block.TableRows?.Select(row =>
                {
                    var rich = Enumerable.Range(0, row.Cells.Count).Select(i => RestoreRuns(row.GetCellRuns(i))).ToArray();
                    return new StructuredTableRow(rich.Select(cell => string.Concat(cell.Select(r => r.Text))).ToArray(), rich);
                }).ToArray();
                return block with { Runs = block.Runs is null ? null : RestoreRuns(block.Runs),
                    ListItems = block.ListItems?.Select(RestoreRuns).ToArray(), TableRows = rows,
                    TableAnchorId = tableId, ImportedTableBookmark = null };
            }).ToArray();
            recovered.Add(new DocxRecoveredSectionDto(
                RecoveredIndex: i,
                ImportedHeading: pSec.Heading,
                ImportedDisplayNumber: pSec.DisplayNumber,
                NestingLevel: pSec.NestingLevel,
                TargetSectionId: matchedTarget?.Id,
                TargetSectionHeading: matchedTarget is not null ? BuildFullHeading(matchedTarget) : null,
                Confidence: confidence,
                MatchReason: reason,
                IsSelectedForImport: matchedTarget is not null || confidence == ImportConfidenceLevel.UnmappedContent,
                IsNewSection: matchedTarget is null,
                HasContentChanges: hasContentChanges,
                WordCount: CountWords(pSec.PlainText),
                Blocks: recoveredBlocks,
                PlainText: pSec.PlainText,
                Warnings: secWarnings));
        }

        // Detect missing workspace sections (present in workspace, absent in imported Word file)
        var missingWorkspaceSections = activeSections
            .Where(s => !claimedTargetIds.Contains(s.Id))
            .Select(BuildFullHeading)
            .ToList();

        if (missingWorkspaceSections.Count > 0)
        {
            warnings.Add($"{missingWorkspaceSections.Count} workspace section(s) are not present in the imported Word file and will remain untouched unless explicitly archived.");
        }

        // Reconcile citations (never blindly map [N] to current reference #N!)
        var detectedCitations = ReconcileCitations(parsed, snapCitations, hasCrossWorkspace);

        // Detect statistical table discrepancies against immutable Export Snapshot
        var statDiscrepancies = DetectStatisticalDiscrepancies(parsed, snapTables, hasCrossWorkspace);
        if (statDiscrepancies.Count > 0)
        {
            warnings.Add($"{statDiscrepancies.Count} calculated statistical table value(s) were modified externally in Word. Saved Research Analysis runs will NOT be overwritten.");
        }

        // Detect figure changes
        var figureChanges = DetectFigureChanges(parsed, snapFigures, hasCrossWorkspace);

        return new DocxImportPreviewDto(
            Validation: validation,
            SourceFilePath: filePath,
            SourceFileName: fileName,
            SourceFileSha256: validation.FileSha256,
            HasSkiliteMetadata: hasSkiliteMeta && !hasCrossWorkspace,
            MatchedExportSnapshotId: matchedSnapshot?.Id,
            MatchedExportRevision: matchedSnapshot?.DocumentRevision,
            IsExternalDocument: isExternal,
            HasCrossWorkspaceMetadata: hasCrossWorkspace,
            IsDuplicateImport: prevImport is not null,
            PreviousImportUtc: prevImport?.ImportedUtc,
            TrackedChangeMode: trackedChangeMode,
            RecoveredSections: recovered,
            MissingWorkspaceSections: missingWorkspaceSections,
            Comments: parsed.Comments,
            TrackedChanges: parsed.TrackedChanges,
            DetectedCitations: detectedCitations,
            StatisticalDiscrepancies: statDiscrepancies,
            FigureChanges: figureChanges,
            UnsupportedElements: parsed.UnsupportedElements,
            Warnings: warnings);
    }

    public async Task<CommitDocxReimportResult> CommitReimportAsync(
        CommitDocxReimportRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: true, ct).ConfigureAwait(false);

        var preview = await AnalyzeForImportAsync(request.WorkspaceId, request.SourceFilePath, request.TrackedChangeMode, ct).ConfigureAwait(false);
        if (!preview.Validation.IsValid)
        {
            return new CommitDocxReimportResult(
                false, null, null, null, null, 0, 0, 0,
                preview.Validation.Errors,
                preview.Validation.Errors.FirstOrDefault() ?? "Invalid Word document package.");
        }

        var now = timeProvider.GetUtcNow();
        var utcNow = now.UtcDateTime;

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var doc = await db.ResearchDocuments
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == request.WorkspaceId, ct)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Research document has not been initialized yet.");

        // Mode 1: Import as New Draft (non-destructive; never modifies active manuscript)
        if (request.ActionMode == DocxImportActionMode.ImportAsNewDraft)
        {
            var combined = string.Join("\n\n", preview.RecoveredSections
                .Select(s => $"## {s.ImportedHeading}\n{s.PlainText}"));
            var draft = new SavedResearchDraft
            {
                Id = Guid.NewGuid(),
                WorkspaceId = request.WorkspaceId,
                ResearcherId = currentUser.ResearcherId!.Value,
                Title = string.IsNullOrWhiteSpace(request.RevisionLabel)
                    ? $"Word Import Draft — {preview.SourceFileName}"
                    : request.RevisionLabel.Trim(),
                Content = combined,
                ContextMode = ResearchContextMode.AiDraftPreparation,
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow
            };
            db.SavedResearchDrafts.Add(draft);

            var draftImportRec = new DocumentRoundTripImportRecord
            {
                Id = Guid.NewGuid(),
                WorkspaceId = request.WorkspaceId,
                ResearchDocumentId = doc.Id,
                MatchedExportSnapshotId = preview.MatchedExportSnapshotId,
                SourceFileName = preview.SourceFileName,
                SourceFileSha256 = preview.SourceFileSha256,
                IsExternalDocument = preview.IsExternalDocument,
                HadCrossWorkspaceMetadata = preview.HasCrossWorkspaceMetadata,
                ImportAction = "NewDraft",
                TrackedChangesMode = request.TrackedChangeMode.ToString(),
                UpdatedSectionCount = 0,
                AddedSectionCount = 0,
                CommentsDetectedCount = preview.Comments.Count,
                TrackedChangesDetectedCount = preview.TrackedChanges.Count,
                StatisticalDiscrepancyCount = preview.StatisticalDiscrepancies.Count,
                ImportedUtc = now
            };
            db.DocumentRoundTripImportRecords.Add(draftImportRec);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);

            return new CommitDocxReimportResult(
                true, draftImportRec.Id, null, null, draft.Id, 0, 0, 0, preview.Warnings);
        }

        // Mode 2 & 3: Import as New Revision / Import Selected Sections
        // Always capture an immutable pre-import checkpoint BEFORE touching any section!
        var preCheckpoint = await versionService.CreateCheckpointAsync(new CreateDocumentVersionRequest(
            request.WorkspaceId,
            null,
            DocumentVersionScope.FullDocument,
            DocumentVersionReason.PreRestoreBackup,
            $"Pre-Word import backup ({preview.SourceFileName})",
            $"Automatic non-destructive backup before importing {preview.SourceFileName}",
            IsProtected: true), ct).ConfigureAwait(false);

        var overrideMap = (request.SectionOverrides ?? [])
            .ToDictionary(o => o.RecoveredIndex);

        var importAnchorSections = await db.DocumentCitationAnchors.AsNoTracking()
            .Where(a => a.WorkspaceId == request.WorkspaceId && a.ResearchDocumentId == doc.Id)
            .ToDictionaryAsync(a => a.Id, a => a.ResearchDocumentSectionId, ct).ConfigureAwait(false);
        var importTableSections = (await db.DocumentTableAnchors.AsNoTracking()
            .Where(t => t.WorkspaceId == request.WorkspaceId && t.ResearchDocumentId == doc.Id)
            .Select(t => new { t.Id, t.ResearchDocumentSectionId }).ToListAsync(ct).ConfigureAwait(false))
            .Select(t => (t.ResearchDocumentSectionId, t.Id)).ToHashSet();
        foreach (var section in doc.Sections)
        {
            try
            {
                var content = JsonSerializer.Deserialize<StructuredSectionContent>(section.StructuredContentJson, JsonOpts);
                foreach (var block in content?.Blocks ?? [])
                    if (block.TableAnchorId is Guid id) importTableSections.Add((section.Id, id));
            }
            catch (JsonException) { }
        }
        var updatedSectionIds = new HashSet<Guid>();
        var updatedCount = 0;
        var addedCount = 0;
        var maxDisplayOrder = doc.Sections.Count > 0 ? doc.Sections.Max(s => s.DisplayOrder) : 0;

        foreach (var recSec in preview.RecoveredSections)
        {
            var include = recSec.IsSelectedForImport;
            var targetId = recSec.TargetSectionId;
            var createNew = recSec.IsNewSection;

            if (overrideMap.TryGetValue(recSec.RecoveredIndex, out var ov))
            {
                include = ov.Include;
                targetId = ov.TargetSectionId;
                createNew = ov.CreateAsNewSection || (!ov.TargetSectionId.HasValue && ov.Include);
            }

            if (!include) continue;

            var citedIds = StructuredContentTraversal.EnumerateRuns(recSec.Blocks)
                .Where(r => r.CitationAnchorId.HasValue).Select(r => r.CitationAnchorId!.Value).Distinct();
            var invalidCitation = citedIds.Any(id => createNew || !targetId.HasValue
                || !importAnchorSections.TryGetValue(id, out var ownerSection) || ownerSection != targetId.Value);
            var invalidTable = recSec.Blocks.Where(b => b.TableAnchorId.HasValue).Any(b => createNew || !targetId.HasValue
                || !importTableSections.Contains((targetId.Value, b.TableAnchorId!.Value)));
            if (invalidCitation || invalidTable)
                return new CommitDocxReimportResult(false, null, preCheckpoint.Id, null, null, 0, 0, 0,
                    preview.Warnings, "Linked citations or tables belong to a different section. Review the section mapping and reconnect moved objects before importing.");
            var structured = StructuredContentTraversal.EnsureTableIdentities(new StructuredSectionContent(1, recSec.Blocks));
            var structJson = JsonSerializer.Serialize(structured, JsonOpts);
            var plain = recSec.PlainText ?? string.Empty;
            var wc = CountWords(plain);

            if (!createNew && targetId.HasValue)
            {
                var target = doc.Sections.FirstOrDefault(s => s.Id == targetId.Value && !s.IsArchivedByTemplateSync);
                if (target is null) continue;

                target.StructuredContentJson = structJson;
                target.PlainTextSnapshot = plain;
                target.WordCount = wc;
                target.CharacterCount = plain.Length;
                target.CompletionStatus = wc > 0
                    ? (target.CompletionStatus == SectionCompletionStatus.NotStarted ? SectionCompletionStatus.InProgress : target.CompletionStatus)
                    : target.CompletionStatus;
                target.UpdatedUtc = utcNow;
                target.LastSavedUtc = utcNow;
                target.ConcurrencyVersion++;

                updatedSectionIds.Add(target.Id);
                updatedCount++;
            }
            else if (createNew)
            {
                var newSec = new ResearchDocumentSection
                {
                    Id = Guid.NewGuid(),
                    ResearchDocumentId = doc.Id,
                    Title = string.IsNullOrWhiteSpace(recSec.ImportedHeading) ? "Imported Section" : recSec.ImportedHeading.Trim(),
                    DisplayNumber = recSec.ImportedDisplayNumber ?? string.Empty,
                    Classification = SectionClassification.Custom,
                    DisplayOrder = ++maxDisplayOrder,
                    NestingLevel = Math.Clamp(recSec.NestingLevel, 0, 3),
                    ContentFormatVersion = 1,
                    StructuredContentJson = structJson,
                    PlainTextSnapshot = plain,
                    WordCount = wc,
                    CharacterCount = plain.Length,
                    CompletionStatus = wc > 0 ? SectionCompletionStatus.InProgress : SectionCompletionStatus.NotStarted,
                    CreatedUtc = utcNow,
                    UpdatedUtc = utcNow,
                    LastSavedUtc = utcNow,
                    ConcurrencyVersion = 1
                };
                db.ResearchDocumentSections.Add(newSec);
                doc.Sections.Add(newSec);
                addedCount++;
            }
        }

        // Flag affected traceability links for researcher review (never silently overwrite research claims)
        var flaggedTraceCount = 0;
        if (updatedSectionIds.Count > 0)
        {
            var traceLinks = await db.ResearchTraceabilityLinks
                .Where(t => t.WorkspaceId == request.WorkspaceId
                    && t.SectionId.HasValue
                    && updatedSectionIds.Contains(t.SectionId.Value))
                .ToListAsync(ct)
                .ConfigureAwait(false);

            foreach (var link in traceLinks)
            {
                const string flag = "[Needs review after Word reimport]";
                if (string.IsNullOrWhiteSpace(link.Notes) || !link.Notes.Contains(flag, StringComparison.OrdinalIgnoreCase))
                {
                    link.Notes = string.IsNullOrWhiteSpace(link.Notes) ? flag : $"{link.Notes}\n{flag}";
                    link.UpdatedUtc = utcNow;
                    flaggedTraceCount++;
                }
            }
        }

        doc.TotalWordCount = doc.Sections.Where(s => !s.IsArchivedByTemplateSync).Sum(s => s.WordCount);
        doc.TotalCharacterCount = doc.Sections.Where(s => !s.IsArchivedByTemplateSync).Sum(s => s.CharacterCount);
        doc.UpdatedUtc = utcNow;
        doc.LastSavedUtc = utcNow;
        doc.ConcurrencyVersion++;

        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        // Capture post-import version checkpoint so history is complete and restorable
        var revLabel = string.IsNullOrWhiteSpace(request.RevisionLabel)
            ? $"Imported from Word ({preview.SourceFileName})"
            : request.RevisionLabel.Trim();

        var postCheckpoint = await versionService.CreateCheckpointAsync(new CreateDocumentVersionRequest(
            request.WorkspaceId,
            null,
            DocumentVersionScope.FullDocument,
            DocumentVersionReason.WordReimport,
            revLabel,
            $"Updated {updatedCount} section(s), added {addedCount} section(s) from {preview.SourceFileName}",
            IsProtected: true), ct).ConfigureAwait(false);

        var importRecord = new DocumentRoundTripImportRecord
        {
            Id = Guid.NewGuid(),
            WorkspaceId = request.WorkspaceId,
            ResearchDocumentId = doc.Id,
            MatchedExportSnapshotId = preview.MatchedExportSnapshotId,
            SourceFileName = preview.SourceFileName,
            SourceFileSha256 = preview.SourceFileSha256,
            IsExternalDocument = preview.IsExternalDocument,
            HadCrossWorkspaceMetadata = preview.HasCrossWorkspaceMetadata,
            ImportAction = request.ActionMode == DocxImportActionMode.ImportSelectedSections ? "SelectedSections" : "NewRevision",
            TrackedChangesMode = request.TrackedChangeMode.ToString(),
            PreImportVersionId = preCheckpoint.Id,
            PostImportVersionId = postCheckpoint.Id,
            UpdatedSectionCount = updatedCount,
            AddedSectionCount = addedCount,
            CommentsDetectedCount = preview.Comments.Count,
            TrackedChangesDetectedCount = preview.TrackedChanges.Count,
            StatisticalDiscrepancyCount = preview.StatisticalDiscrepancies.Count,
            ImportedUtc = now
        };

        db.DocumentRoundTripImportRecords.Add(importRecord);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        logger.LogInformation(
            "Committed Word reimport {ImportId} for workspace {WorkspaceId}: updated {Updated}, added {Added}, flagged traceability {Flagged}.",
            importRecord.Id, request.WorkspaceId, updatedCount, addedCount, flaggedTraceCount);

        return new CommitDocxReimportResult(
            true,
            importRecord.Id,
            preCheckpoint.Id,
            postCheckpoint.Id,
            CreatedDraftId: null,
            UpdatedSectionCount: updatedCount,
            AddedSectionCount: addedCount,
            FlaggedTraceabilityCount: flaggedTraceCount,
            Warnings: preview.Warnings);
    }

    public async Task<IReadOnlyList<DocumentExportSnapshotSummaryDto>> ListExportSnapshotsAsync(
        Guid workspaceId,
        CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var items = await db.DocumentExportSnapshots
            .AsNoTracking()
            .Where(s => s.WorkspaceId == workspaceId)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return items
            .OrderByDescending(s => s.CreatedUtc)
            .Select(s => new DocumentExportSnapshotSummaryDto(
                s.Id, s.WorkspaceId, s.ResearchDocumentId, s.DocumentRevision,
                s.ExportMode, s.ExportScope, s.CitationStyle,
                s.ExportedFileName, s.ExportedFileSha256, s.CreatedUtc))
            .ToList();
    }

    public async Task<IReadOnlyList<DocumentRoundTripImportSummaryDto>> ListImportHistoryAsync(
        Guid workspaceId,
        CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var items = await db.DocumentRoundTripImportRecords
            .AsNoTracking()
            .Where(r => r.WorkspaceId == workspaceId)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return items
            .OrderByDescending(r => r.ImportedUtc)
            .Select(r => new DocumentRoundTripImportSummaryDto(
                r.Id, r.WorkspaceId, r.ResearchDocumentId, r.MatchedExportSnapshotId,
                r.SourceFileName, r.SourceFileSha256, r.IsExternalDocument, r.HadCrossWorkspaceMetadata,
                r.ImportAction, r.PreImportVersionId, r.PostImportVersionId,
                r.UpdatedSectionCount, r.AddedSectionCount, r.CommentsDetectedCount,
                r.TrackedChangesDetectedCount, r.StatisticalDiscrepancyCount, r.ImportedUtc))
            .ToList();
    }

    // =========================================================================
    // Open XML Package Parsing Helpers
    // =========================================================================

    private sealed record ParsedSection(
        string Heading,
        string DisplayNumber,
        string TitleWithoutNumber,
        int NestingLevel,
        string? BookmarkName,
        List<StructuredBlock> Blocks,
        string PlainText,
        List<string> CitationBookmarks,
        List<(string Text, DocxCitationKind Kind)> FieldCitations);

    private sealed record ParsedTable(
        string SectionHeading,
        string? Caption,
        string? BookmarkName,
        List<string> Headers,
        List<List<string>> Rows);

    private sealed record ParsedFigure(
        string SectionHeading,
        string? Caption,
        string? BookmarkName,
        string? ImageSha256,
        int WidthPx,
        int HeightPx);

    private sealed record ParsedWordPackage(
        DocxRoundTripManifest? EmbeddedManifest,
        Guid? CustomPropsSnapshotId,
        Guid? CustomPropsWorkspaceId,
        List<ParsedSection> Sections,
        List<ParsedTable> Tables,
        List<ParsedFigure> Figures,
        List<WordCommentSummaryDto> Comments,
        List<TrackedChangeSummaryDto> TrackedChanges,
        List<string> UnsupportedElements);

    private static ParsedWordPackage ParseWordPackage(
        string filePath,
        TrackedChangeImportMode trackedMode,
        CancellationToken ct)
    {
        using var wordDoc = WordprocessingDocument.Open(filePath, isEditable: false);
        var mainPart = wordDoc.MainDocumentPart
            ?? throw new InvalidOperationException("Word document is missing a MainDocumentPart.");

        // 1. Read Custom XML Part (Skilite round-trip manifest)
        DocxRoundTripManifest? manifest = null;
        foreach (var cxp in mainPart.CustomXmlParts)
        {
            try
            {
                using var stream = cxp.GetStream();
                var xDoc = XDocument.Load(stream);
                if (xDoc.Root is not null && xDoc.Root.Name.NamespaceName == AcademicDocxExporter.RoundTripXmlNamespace)
                {
                    var jsonEl = xDoc.Root.Elements().FirstOrDefault(e => e.Name.LocalName == "manifestJson");
                    if (jsonEl is not null && !string.IsNullOrWhiteSpace(jsonEl.Value))
                    {
                        manifest = JsonSerializer.Deserialize<DocxRoundTripManifest>(jsonEl.Value, JsonOpts);
                        break;
                    }
                }
            }
            catch { /* Ignore non-Skilite custom XML parts */ }
        }

        // 2. Read Custom Document Properties (secondary metadata mechanism)
        Guid? propSnapId = null;
        Guid? propWsId = null;
        var customProps = wordDoc.CustomFilePropertiesPart?.Properties;
        if (customProps is not null)
        {
            foreach (var prop in customProps.Elements<DocumentFormat.OpenXml.CustomProperties.CustomDocumentProperty>())
            {
                var name = prop.Name?.Value;
                var val = prop.VTLPWSTR?.Text;
                if (name == "SkiliteExportSnapshotId" && Guid.TryParse(val, out var sid)) propSnapId = sid;
                if (name == "SkiliteWorkspaceId" && Guid.TryParse(val, out var wid)) propWsId = wid;
            }
        }

        // 3. Load Word Comments dictionary (word/comments.xml)
        var commentsById = new Dictionary<string, (string Author, DateTimeOffset? DateUtc, string Text)>(StringComparer.Ordinal);
        if (mainPart.WordprocessingCommentsPart?.Comments is { } commentRoot)
        {
            foreach (var c in commentRoot.Elements<Comment>())
            {
                var id = c.Id?.Value;
                if (string.IsNullOrEmpty(id)) continue;
                var author = c.Author?.Value ?? "Reviewer";
                DateTimeOffset? dt = c.Date?.HasValue == true ? new DateTimeOffset(c.Date.Value.ToUniversalTime(), TimeSpan.Zero) : null;
                var text = c.InnerText?.Trim() ?? string.Empty;
                commentsById[id] = (author, dt, text);
            }
        }

        var body = mainPart.Document?.Body;
        var sections = new List<ParsedSection>();
        var tables = new List<ParsedTable>();
        var figures = new List<ParsedFigure>();
        var commentSummaries = new List<WordCommentSummaryDto>();
        var trackedChanges = new List<TrackedChangeSummaryDto>();
        var unsupported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (body is null)
        {
            return new ParsedWordPackage(manifest, propSnapId, propWsId, sections, tables, figures, commentSummaries, trackedChanges, []);
        }

        var styleOutlineMap = BuildStyleOutlineMap(mainPart);
        ParsedSection? currentSection = null;
        var inBoilerplate = false;
        string? pendingTableCaption = null;
        string? pendingTableBookmark = null;
        string? pendingFigureImageSha = null;
        int pendingFigW = 0, pendingFigH = 0;

        foreach (var child in body.ChildElements)
        {
            ct.ThrowIfCancellationRequested();

            if (child is Paragraph para)
            {
                // Detect unsupported elements inside paragraph
                if (para.Descendants().Any(d => d.LocalName is "oMath" or "oMathPara"))
                    unsupported.Add("Office Math (OMML) equation detected; preserved as plain text excerpt where available.");
                if (para.Descendants().Any(d => d.LocalName == "txbxContent"))
                    unsupported.Add("Word text box / floating shape detected.");

                var bookmarks = para.Descendants<BookmarkStart>()
                    .Select(b => b.Name?.Value ?? string.Empty)
                    .Where(n => !string.IsNullOrEmpty(n))
                    .ToList();

                var secBookmark = bookmarks.FirstOrDefault(b => b.StartsWith("sk_sec_", StringComparison.OrdinalIgnoreCase));
                var tblBookmark = bookmarks.FirstOrDefault(b => b.StartsWith("sk_tbl_", StringComparison.OrdinalIgnoreCase));
                var figBookmark = bookmarks.FirstOrDefault(b => b.StartsWith("sk_fig_", StringComparison.OrdinalIgnoreCase));
                var isSrcAttribution = bookmarks.Any(b => b.StartsWith("sk_src_", StringComparison.OrdinalIgnoreCase));
                var citBookmarks = bookmarks.Where(b => b.StartsWith("sk_cit_", StringComparison.OrdinalIgnoreCase)).ToList();

                if (isSrcAttribution) continue;

                // Extract tracked changes & text according to selected mode
                var (paraText, paraRuns, fieldCits) = ExtractParagraphContent(para, trackedMode, currentSection?.Heading ?? "Document Preamble", trackedChanges);

                // Extract comments referenced in this paragraph (via CommentReference or CommentRangeStart)
                var seenInPara = new HashSet<string>(StringComparer.Ordinal);
                foreach (var cid in para.Descendants<CommentReference>().Select(r => r.Id?.Value)
                    .Concat(para.Descendants<CommentRangeStart>().Select(r => r.Id?.Value))
                    .Where(id => !string.IsNullOrEmpty(id)))
                {
                    if (seenInPara.Add(cid!) && commentsById.TryGetValue(cid!, out var cInfo))
                    {
                        var excerpt = paraText.Length > 120 ? paraText[..120] + "…" : paraText;
                        commentSummaries.Add(new WordCommentSummaryDto(
                            cid!, cInfo.Author, cInfo.DateUtc, cInfo.Text,
                            currentSection?.Heading ?? "Document Preamble", excerpt));
                    }
                }

                // Check for embedded images (<w:drawing>)
                var blips = para.Descendants<A.Blip>().ToList();
                if (blips.Count > 0)
                {
                    foreach (var blip in blips)
                    {
                        var relId = blip.Embed?.Value;
                        if (string.IsNullOrEmpty(relId)) continue;
                        if (mainPart.TryGetPartById(relId, out var part) && part is ImagePart imgPart)
                        {
                            using var imgStream = imgPart.GetStream();
                            using var ms = new MemoryStream();
                            imgStream.CopyTo(ms);
                            var bytes = ms.ToArray();
                            pendingFigureImageSha = Convert.ToHexStringLower(SHA256.HashData(bytes));
                            (pendingFigW, pendingFigH) = TryReadPngDimensions(bytes);
                        }
                    }
                    // If paragraph only holds the image, wait for caption paragraph next
                    if (string.IsNullOrWhiteSpace(paraText)) continue;
                }

                // Check if this paragraph is a figure caption
                if (figBookmark is not null || (pendingFigureImageSha is not null && paraText.StartsWith("Figure ", StringComparison.OrdinalIgnoreCase)))
                {
                    figures.Add(new ParsedFigure(
                        currentSection?.Heading ?? "Document Preamble",
                        paraText,
                        figBookmark,
                        pendingFigureImageSha,
                        pendingFigW,
                        pendingFigH));
                    pendingFigureImageSha = null;
                    pendingFigW = 0;
                    pendingFigH = 0;
                    continue;
                }
                else if (pendingFigureImageSha is not null)
                {
                    // Image without caption
                    figures.Add(new ParsedFigure(
                        currentSection?.Heading ?? "Document Preamble",
                        "Embedded Image",
                        null,
                        pendingFigureImageSha,
                        pendingFigW,
                        pendingFigH));
                    pendingFigureImageSha = null;
                    pendingFigW = 0;
                    pendingFigH = 0;
                }

                // Check if this paragraph is a table caption
                if (tblBookmark is not null || paraText.StartsWith("Table ", StringComparison.OrdinalIgnoreCase))
                {
                    pendingTableCaption = paraText;
                    pendingTableBookmark = tblBookmark;
                    continue;
                }

                // Check if this paragraph is a heading
                var headingLevel = DetectHeadingLevel(para, paraText, secBookmark, styleOutlineMap);
                if (headingLevel.HasValue && !string.IsNullOrWhiteSpace(paraText))
                {
                    var trimmedHeading = paraText.Trim();
                    if (BoilerplateHeadings.Contains(trimmedHeading) && secBookmark is null)
                    {
                        inBoilerplate = true;
                        currentSection = null;
                        continue;
                    }

                    inBoilerplate = false;
                    var (dispNum, titleOnly) = SplitHeadingNumber(trimmedHeading);
                    currentSection = new ParsedSection(
                        Heading: trimmedHeading,
                        DisplayNumber: dispNum,
                        TitleWithoutNumber: titleOnly,
                        NestingLevel: headingLevel.Value,
                        BookmarkName: secBookmark,
                        Blocks: [],
                        PlainText: string.Empty,
                        CitationBookmarks: [],
                        FieldCitations: []);
                    sections.Add(currentSection);
                    continue;
                }

                if (inBoilerplate || string.IsNullOrWhiteSpace(paraText)) continue;

                // Ensure we have a section for body content (external docs without headings)
                if (currentSection is null)
                {
                    currentSection = new ParsedSection(
                        Heading: "Imported Content",
                        DisplayNumber: string.Empty,
                        TitleWithoutNumber: "Imported Content",
                        NestingLevel: 0,
                        BookmarkName: null,
                        Blocks: [],
                        PlainText: string.Empty,
                        CitationBookmarks: [],
                        FieldCitations: []);
                    sections.Add(currentSection);
                }

                currentSection.Blocks.Add(new StructuredBlock(
                    BlockType: "paragraph",
                    Alignment: ExtractAlignment(para),
                    Runs: paraRuns));
                currentSection.CitationBookmarks.AddRange(citBookmarks);
                currentSection.FieldCitations.AddRange(fieldCits);
            }
            else if (child is Table tbl)
            {
                var structuredRows = new List<StructuredTableRow>();
                foreach (var row in tbl.Elements<TableRow>())
                {
                    var richCells = new List<IReadOnlyList<StructuredInlineRun>>();
                    foreach (var cell in row.Elements<TableCell>())
                    {
                        var cellRuns = new List<StructuredInlineRun>();
                        foreach (var paragraph in cell.Elements<Paragraph>())
                        {
                            if (cellRuns.Count > 0) cellRuns.Add(new("\n"));
                            var (_, runs, fields) = ExtractParagraphContent(paragraph, trackedMode, currentSection?.Heading ?? "Document", trackedChanges);
                            cellRuns.AddRange(runs);
                            currentSection?.FieldCitations.AddRange(fields);
                            currentSection?.CitationBookmarks.AddRange(paragraph.Descendants<BookmarkStart>()
                                .Select(b => b.Name?.Value ?? string.Empty).Where(name => name.StartsWith("sk_cit_", StringComparison.OrdinalIgnoreCase)));
                        }
                        richCells.Add(cellRuns);
                    }
                    structuredRows.Add(new(richCells.Select(cell => string.Concat(cell.Select(run => run.Text))).ToArray(), richCells));
                }
                var headers = structuredRows.FirstOrDefault()?.VisibleCells.ToList() ?? [];
                var rows = structuredRows.Skip(1).Select(row => row.VisibleCells.ToList()).ToList();
                currentSection?.Blocks.Add(new StructuredBlock("table", TableRows: structuredRows,
                    TableCaption: pendingTableCaption, ImportedTableBookmark: pendingTableBookmark));
                tables.Add(new ParsedTable(
                    currentSection?.Heading ?? "Document Preamble",
                    pendingTableCaption,
                    pendingTableBookmark,
                    headers,
                    rows));
                pendingTableCaption = null;
                pendingTableBookmark = null;
            }
            else if (child is SdtBlock)
            {
                unsupported.Add("Word Content Control (SDT) block detected.");
            }
        }

        // Catch any trailing uncaptioned image
        if (pendingFigureImageSha is not null)
        {
            figures.Add(new ParsedFigure(
                currentSection?.Heading ?? "Document Preamble",
                "Embedded Image",
                null,
                pendingFigureImageSha,
                pendingFigW,
                pendingFigH));
        }

        // Catch any unreferenced Word comments (e.g., comments anchored in tables or headers) so none are silently discarded
        var capturedCommentIds = commentSummaries.Select(c => c.CommentId).ToHashSet(StringComparer.Ordinal);
        foreach (var (cid, cInfo) in commentsById)
        {
            if (!capturedCommentIds.Contains(cid))
            {
                commentSummaries.Add(new WordCommentSummaryDto(
                    cid, cInfo.Author, cInfo.DateUtc, cInfo.Text, "Document", string.Empty));
            }
        }

        // Finalize PlainText for each parsed section
        var finalized = sections.Select(s =>
        {
            return s with { PlainText = StructuredContentTraversal.ExtractPlainText(s.Blocks).Trim() };
        }).ToList();

        return new ParsedWordPackage(
            manifest, propSnapId, propWsId, finalized, tables, figures,
            commentSummaries, trackedChanges, unsupported.ToList());
    }

    private static (string PlainText, List<StructuredInlineRun> Runs, List<(string Text, DocxCitationKind Kind)> FieldCitations)
        ExtractParagraphContent(
            Paragraph para,
            TrackedChangeImportMode trackedMode,
            string currentSectionHeading,
            List<TrackedChangeSummaryDto> trackedChanges)
    {
        var runs = new List<StructuredInlineRun>();
        var fieldCits = new List<(string Text, DocxCitationKind Kind)>();
        var sb = new StringBuilder();
        string? activeCitationBookmark = null;
        string? activeCitationBookmarkId = null;
        Guid? activeFigureReference = null;
        var inFieldCode = false;
        var currentFieldInstr = new StringBuilder();
        var inFieldResult = false;
        var currentFieldResult = new StringBuilder();

        void ProcessRun(Run r)
        {
            foreach (var c in r.ChildElements)
            {
                if (c is FieldChar fc)
                {
                    if (fc.FieldCharType?.Value == FieldCharValues.Begin)
                    {
                        inFieldCode = true;
                        inFieldResult = false;
                        currentFieldInstr.Clear();
                        currentFieldResult.Clear();
                    }
                    else if (fc.FieldCharType?.Value == FieldCharValues.Separate)
                    {
                        inFieldCode = false;
                        inFieldResult = true;
                    }
                    else if (fc.FieldCharType?.Value == FieldCharValues.End)
                    {
                        var instr = currentFieldInstr.ToString().Trim();
                        var res = currentFieldResult.ToString().Trim();
                        if (instr.StartsWith("CITATION", StringComparison.OrdinalIgnoreCase))
                        {
                            fieldCits.Add((string.IsNullOrEmpty(res) ? instr : res, DocxCitationKind.WordBuiltInField));
                        }
                        else if (instr.Contains("EN.CITE", StringComparison.OrdinalIgnoreCase)
                            || instr.Contains("ZOTERO", StringComparison.OrdinalIgnoreCase)
                            || instr.Contains("CSL_CITATION", StringComparison.OrdinalIgnoreCase))
                        {
                            fieldCits.Add((string.IsNullOrEmpty(res) ? instr : res, DocxCitationKind.EndNoteOrExternalField));
                        }
                        inFieldCode = false;
                        inFieldResult = false;
                    }
                }
                else if (c is FieldCode fcode && inFieldCode)
                {
                    currentFieldInstr.Append(fcode.Text);
                }
                else if (c is Text t && !inFieldCode)
                {
                    var txt = t.Text ?? string.Empty;
                    if (inFieldResult) currentFieldResult.Append(txt);
                    sb.Append(txt);
                    var rPr = r.RunProperties;
                    runs.Add(new StructuredInlineRun(
                        txt,
                        Bold: rPr?.Bold is not null && (rPr.Bold.Val is null || rPr.Bold.Val.Value),
                        Italic: rPr?.Italic is not null && (rPr.Italic.Val is null || rPr.Italic.Val.Value),
                        Underline: rPr?.Underline is not null && rPr.Underline.Val?.Value != UnderlineValues.None,
                        ImportedCitationBookmark: activeCitationBookmark, FigureAnchorId: activeFigureReference));
                }
                else if (c is DeletedText dt && !inFieldCode)
                {
                    var txt = dt.Text ?? string.Empty;
                    sb.Append(txt);
                    runs.Add(new StructuredInlineRun(txt));
                }
                else if (c is Break)
                {
                    sb.Append('\n');
                    runs.Add(new StructuredInlineRun("\n", ImportedCitationBookmark: activeCitationBookmark));
                }
                else if (c is TabChar)
                {
                    sb.Append('\t');
                    runs.Add(new StructuredInlineRun("\t"));
                }
            }
        }

        foreach (var child in para.ChildElements)
        {
            if (child is BookmarkStart bookmark && bookmark.Name?.Value is { } name && name.StartsWith("sk_cit_", StringComparison.OrdinalIgnoreCase))
            {
                activeCitationBookmark = name;
                activeCitationBookmarkId = bookmark.Id?.Value;
            }
            else if (child is BookmarkEnd end && end.Id?.Value == activeCitationBookmarkId)
            {
                activeCitationBookmark = null;
                activeCitationBookmarkId = null;
            }
            else if (child is Run run)
            {
                ProcessRun(run);
            }
            else if (child is InsertedRun ins)
            {
                var insText = ins.InnerText ?? string.Empty;
                if (!string.IsNullOrEmpty(insText))
                {
                    DateTimeOffset? dt = ins.Date?.HasValue == true ? new DateTimeOffset(ins.Date.Value.ToUniversalTime(), TimeSpan.Zero) : null;
                    trackedChanges.Add(new TrackedChangeSummaryDto("Insertion", ins.Author?.Value ?? "Editor", dt, insText, currentSectionHeading));
                }
                if (trackedMode == TrackedChangeImportMode.AcceptFinalVisible)
                {
                    foreach (var ir in ins.Elements<Run>()) ProcessRun(ir);
                }
            }
            else if (child is DeletedRun del)
            {
                var delText = string.Concat(del.Descendants<DeletedText>().Select(d => d.Text));
                if (string.IsNullOrEmpty(delText)) delText = del.InnerText ?? string.Empty;
                if (!string.IsNullOrEmpty(delText))
                {
                    DateTimeOffset? dt = del.Date?.HasValue == true ? new DateTimeOffset(del.Date.Value.ToUniversalTime(), TimeSpan.Zero) : null;
                    trackedChanges.Add(new TrackedChangeSummaryDto("Deletion", del.Author?.Value ?? "Editor", dt, delText, currentSectionHeading));
                }
                if (trackedMode == TrackedChangeImportMode.KeepOriginalText)
                {
                    foreach (var dr in del.Elements<Run>()) ProcessRun(dr);
                }
            }
            else if (child is SimpleField sf)
            {
                var instr = sf.Instruction?.Value?.Trim() ?? string.Empty;
                var txt = sf.InnerText ?? string.Empty;
                if (instr.StartsWith("CITATION", StringComparison.OrdinalIgnoreCase))
                {
                    fieldCits.Add((string.IsNullOrEmpty(txt) ? instr : txt, DocxCitationKind.WordBuiltInField));
                }
                else if (instr.Contains("EN.CITE", StringComparison.OrdinalIgnoreCase)
                    || instr.Contains("ZOTERO", StringComparison.OrdinalIgnoreCase))
                {
                    fieldCits.Add((string.IsNullOrEmpty(txt) ? instr : txt, DocxCitationKind.EndNoteOrExternalField));
                }
                foreach (var sr in sf.Elements<Run>()) ProcessRun(sr);
            }
            else if (child is Hyperlink hl)
            {
                var anchor = hl.Anchor?.Value;
                activeFigureReference = anchor?.StartsWith("sk_fig_", StringComparison.Ordinal) == true
                    && Guid.TryParseExact(anchor[7..], "N", out var figureIdentity) ? figureIdentity : null;
                foreach (var hr in hl.Elements<Run>()) ProcessRun(hr);
                activeFigureReference = null;
            }
        }

        return (sb.ToString(), runs, fieldCits);
    }

    private static string ExtractTableCellText(TableCell cell, TrackedChangeImportMode mode)
    {
        var parts = new List<string>();
        foreach (var p in cell.Elements<Paragraph>())
        {
            var dummy = new List<TrackedChangeSummaryDto>();
            var (txt, _, _) = ExtractParagraphContent(p, mode, string.Empty, dummy);
            if (!string.IsNullOrWhiteSpace(txt)) parts.Add(txt.Trim());
        }
        return string.Join(" ", parts).Trim();
    }

    private static List<DetectedCitationDto> ReconcileCitations(
        ParsedWordPackage parsed,
        List<DocxManifestCitationEntry> snapCitations,
        bool hasCrossWorkspace)
    {
        var results = new List<DetectedCitationDto>();
        var snapByBookmark = snapCitations.ToDictionary(
            c => AcademicDocxExporter.BuildBookmarkName("sk_cit", c.AnchorId),
            c => c,
            StringComparer.OrdinalIgnoreCase);

        var seenAnchorIds = new HashSet<Guid>();

        foreach (var sec in parsed.Sections)
        {
            // 1. Skilite citation bookmarks
            if (!hasCrossWorkspace)
            {
                foreach (var bm in sec.CitationBookmarks)
                {
                    if (snapByBookmark.TryGetValue(bm, out var snapCit))
                    {
                        seenAnchorIds.Add(snapCit.AnchorId);
                        var expectedSecBm = AcademicDocxExporter.BuildBookmarkName("sk_sec", snapCit.SectionId);
                        var moved = !string.IsNullOrEmpty(sec.BookmarkName)
                            && !sec.BookmarkName.Equals(expectedSecBm, StringComparison.OrdinalIgnoreCase);

                        results.Add(new DetectedCitationDto(
                            snapCit.AnchorId,
                            snapCit.ReferenceId,
                            snapCit.FormattedLabel,
                            DocxCitationKind.SkiliteAnchor,
                            sec.Heading,
                            moved ? "Moved" : "Preserved",
                            moved ? "Citation anchor was moved to a different section in Word." : null));
                    }
                }
            }

            // 2. Word built-in & EndNote/Zotero fields
            foreach (var (text, kind) in sec.FieldCitations)
            {
                results.Add(new DetectedCitationDto(
                    null, null, text, kind, sec.Heading, "ExternalUnlinked",
                    "External citation field detected; link manually to a workspace reference if desired."));
            }

            // 3. Plain-text citations without Skilite bookmarks (never blindly map [N] to Reference #N)
            if (sec.CitationBookmarks.Count == 0 && sec.FieldCitations.Count == 0 && !string.IsNullOrWhiteSpace(sec.PlainText))
            {
                foreach (Match m in NumericCitationRegex().Matches(sec.PlainText))
                {
                    results.Add(new DetectedCitationDto(
                        null, null, m.Value, DocxCitationKind.PlainTextReference, sec.Heading, "ExternalUnlinked",
                        "Plain-text numeric citation detected without a Skilite anchor; not blindly mapped by number."));
                }
                foreach (Match m in AuthorYearCitationRegex().Matches(sec.PlainText))
                {
                    results.Add(new DetectedCitationDto(
                        null, null, m.Value, DocxCitationKind.PlainTextReference, sec.Heading, "ExternalUnlinked",
                        "Plain-text author-year citation detected without a Skilite anchor; requires manual verification."));
                }
            }
        }

        var retainedGroups = snapCitations.Where(c => seenAnchorIds.Contains(c.AnchorId) && !string.IsNullOrWhiteSpace(c.CitationGroupKey))
            .Select(c => (c.SectionId, c.CitationGroupKey)).ToHashSet();
        foreach (var sibling in snapCitations.Where(c => !seenAnchorIds.Contains(c.AnchorId) && retainedGroups.Contains((c.SectionId, c.CitationGroupKey))))
        {
            seenAnchorIds.Add(sibling.AnchorId);
            results.Add(new(sibling.AnchorId, sibling.ReferenceId, sibling.FormattedLabel, DocxCitationKind.SkiliteAnchor,
                "Citation group", "Preserved", "A linked work remains represented by its visible citation group."));
        }

        // 4. Citations present in original snapshot but removed in Word
        if (!hasCrossWorkspace)
        {
            foreach (var snapCit in snapCitations)
            {
                if (!seenAnchorIds.Contains(snapCit.AnchorId))
                {
                    results.Add(new DetectedCitationDto(
                        snapCit.AnchorId,
                        snapCit.ReferenceId,
                        snapCit.FormattedLabel,
                        DocxCitationKind.SkiliteAnchor,
                        "Original Snapshot",
                        "Removed",
                        "Citation anchor from the exported document was removed in Word."));
                }
            }
        }

        return results;
    }

    private static List<StatisticalDiscrepancyDto> DetectStatisticalDiscrepancies(
        ParsedWordPackage parsed,
        List<DocxManifestTableEntry> snapTables,
        bool hasCrossWorkspace)
    {
        var discrepancies = new List<StatisticalDiscrepancyDto>();
        if (hasCrossWorkspace || snapTables.Count == 0) return discrepancies;

        var snapByBookmark = snapTables.ToDictionary(
            t => AcademicDocxExporter.BuildBookmarkName("sk_tbl", t.TableAnchorId),
            t => t,
            StringComparer.OrdinalIgnoreCase);

        foreach (var pTbl in parsed.Tables)
        {
            DocxManifestTableEntry? matched = null;
            if (!string.IsNullOrEmpty(pTbl.BookmarkName) && snapByBookmark.TryGetValue(pTbl.BookmarkName, out var bmMatch))
            {
                matched = bmMatch;
            }
            else if (!string.IsNullOrWhiteSpace(pTbl.Caption))
            {
                matched = snapTables.FirstOrDefault(st =>
                    pTbl.Caption.Contains(st.Caption, StringComparison.OrdinalIgnoreCase));
            }

            if (matched is null || !matched.IsStatisticalOrAnalysisTable) continue;

            var rowCount = Math.Min(matched.Rows.Count, pTbl.Rows.Count);
            for (var r = 0; r < rowCount; r++)
            {
                var expRow = matched.Rows[r];
                var impRow = pTbl.Rows[r];
                var colCount = Math.Min(expRow.Count, impRow.Count);
                for (var c = 0; c < colCount; c++)
                {
                    var expVal = (expRow[c] ?? string.Empty).Trim();
                    var impVal = (impRow[c] ?? string.Empty).Trim();
                    if (!string.Equals(expVal, impVal, StringComparison.Ordinal))
                    {
                        var colHeader = c < matched.Headers.Count ? matched.Headers[c] : $"Column {c + 1}";
                        discrepancies.Add(new StatisticalDiscrepancyDto(
                            matched.TableAnchorId,
                            matched.SectionId,
                            pTbl.SectionHeading,
                            matched.Caption,
                            r + 1,
                            colHeader,
                            expVal,
                            impVal,
                            $"Statistical table '{matched.Caption}' row {r + 1} ({colHeader}) changed from '{expVal}' to '{impVal}' in Word. Saved Research Analysis runs remain authoritative and will not be overwritten."));
                    }
                }
            }
        }

        return discrepancies;
    }

    private static List<DetectedFigureChangeDto> DetectFigureChanges(
        ParsedWordPackage parsed,
        List<DocxManifestFigureEntry> snapFigures,
        bool hasCrossWorkspace)
    {
        var changes = new List<DetectedFigureChangeDto>();
        var snapByBookmark = snapFigures.ToDictionary(
            f => AcademicDocxExporter.BuildBookmarkName("sk_fig", f.FigureAnchorId),
            f => f,
            StringComparer.OrdinalIgnoreCase);

        var matchedSnapIds = new HashSet<Guid>();

        foreach (var pFig in parsed.Figures)
        {
            if (!hasCrossWorkspace && !string.IsNullOrEmpty(pFig.BookmarkName)
                && snapByBookmark.TryGetValue(pFig.BookmarkName, out var snapFig))
            {
                matchedSnapIds.Add(snapFig.FigureAnchorId);
                var status = string.Equals(snapFig.ImageSha256, pFig.ImageSha256, StringComparison.OrdinalIgnoreCase)
                    ? "Unchanged"
                    : "ReplacedImage";
                changes.Add(new DetectedFigureChangeDto(
                    snapFig.FigureAnchorId, pFig.SectionHeading, pFig.Caption ?? snapFig.Caption,
                    status, pFig.WidthPx, pFig.HeightPx));
            }
            else
            {
                changes.Add(new DetectedFigureChangeDto(
                    null, pFig.SectionHeading, pFig.Caption ?? "New Imported Image",
                    "AddedImage", pFig.WidthPx, pFig.HeightPx));
            }
        }

        if (!hasCrossWorkspace)
        {
            foreach (var sf in snapFigures.Where(f => !matchedSnapIds.Contains(f.FigureAnchorId)))
            {
                changes.Add(new DetectedFigureChangeDto(
                    sf.FigureAnchorId, "Original Snapshot", sf.Caption, "MissingImage", 0, 0));
            }
        }

        return changes;
    }

    private static Dictionary<string, int> BuildStyleOutlineMap(MainDocumentPart mainPart)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["Heading1"] = 0,
            ["Heading2"] = 1,
            ["Heading3"] = 2,
            ["Heading4"] = 3
        };

        var styles = mainPart.StyleDefinitionsPart?.Styles;
        if (styles is null) return map;

        foreach (var st in styles.Elements<Style>())
        {
            var id = st.StyleId?.Value;
            if (string.IsNullOrEmpty(id)) continue;
            var outline = st.StyleParagraphProperties?.OutlineLevel?.Val?.Value;
            if (outline.HasValue && outline.Value <= 3)
            {
                map[id] = outline.Value;
            }
            else if (st.StyleName?.Val?.Value is { } name)
            {
                if (name.Equals("heading 1", StringComparison.OrdinalIgnoreCase)) map[id] = 0;
                else if (name.Equals("heading 2", StringComparison.OrdinalIgnoreCase)) map[id] = 1;
                else if (name.Equals("heading 3", StringComparison.OrdinalIgnoreCase)) map[id] = 2;
            }
        }
        return map;
    }

    private static int? DetectHeadingLevel(
        Paragraph para,
        string text,
        string? secBookmark,
        Dictionary<string, int> styleOutlineMap)
    {
        var pPr = para.ParagraphProperties;
        var styleId = pPr?.ParagraphStyleId?.Val?.Value;
        if (!string.IsNullOrEmpty(styleId) && styleOutlineMap.TryGetValue(styleId, out var lvl))
        {
            return lvl;
        }
        if (pPr?.OutlineLevel?.Val?.Value is { } directLvl && directLvl <= 3)
        {
            return directLvl;
        }
        if (!string.IsNullOrEmpty(secBookmark))
        {
            return 0;
        }
        if (text.Length is > 2 and < 120 && NumberedHeadingRegex().IsMatch(text.Trim()))
        {
            var m = NumberedHeadingRegex().Match(text.Trim());
            var num = m.Groups[1].Value;
            var dots = num.Count(c => c == '.');
            if (dots <= 2 && text.Trim().StartsWith("CHAPTER ", StringComparison.OrdinalIgnoreCase))
                return 0;
        }
        return null;
    }

    private static (string DisplayNumber, string TitleWithoutNumber) SplitHeadingNumber(string heading)
    {
        var m = NumberedHeadingRegex().Match(heading.Trim());
        if (m.Success)
        {
            return (m.Groups[1].Value.Trim(), m.Groups[2].Value.Trim());
        }
        return (string.Empty, heading.Trim());
    }

    private static string ExtractAlignment(Paragraph para)
    {
        var jc = para.ParagraphProperties?.Justification?.Val?.Value;
        if (jc == JustificationValues.Center) return "Center";
        if (jc == JustificationValues.Right) return "Right";
        if (jc == JustificationValues.Both) return "Justify";
        return "Left";
    }

    private static (int W, int H) TryReadPngDimensions(byte[]? bytes)
    {
        if (bytes is null || bytes.Length < 24) return (0, 0);
        if (bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
        {
            var w = (bytes[16] << 24) | (bytes[17] << 16) | (bytes[18] << 8) | bytes[19];
            var h = (bytes[20] << 24) | (bytes[21] << 16) | (bytes[22] << 8) | bytes[23];
            return (w, h);
        }
        return (0, 0);
    }

    private static string BuildFullHeading(ResearchDocumentSection s) =>
        string.IsNullOrWhiteSpace(s.DisplayNumber) ? s.Title : $"{s.DisplayNumber} {s.Title}";

    private static string NormalizeHeading(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(ch);
            else if (char.IsWhiteSpace(ch) && sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        }
        return sb.ToString().Trim();
    }

    private static string NormalizeWhitespace(string text) =>
        string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static double ComputeTokenOverlap(string a, string b)
    {
        var ta = NormalizeHeading(a).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var tb = NormalizeHeading(b).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        if (ta.Count == 0 || tb.Count == 0) return 0;
        var inter = ta.Intersect(tb).Count();
        return (double)inter / Math.Max(ta.Count, tb.Count);
    }

    private static int CountWords(string? text) =>
        string.IsNullOrWhiteSpace(text)
            ? 0
            : text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    private static string ComputeTextSha256(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text ?? string.Empty)));

    private async Task AuthorizeWorkspaceAsync(Guid workspaceId, bool requireWritable, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || currentUser.ResearcherId is null || currentUser.IsLocked)
            throw new UnauthorizedAccessException("An active unlocked session is required.");

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ws = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == workspaceId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Workspace was not found.");

        if (ws.OwnerResearcherId != currentUser.ResearcherId.Value)
            throw new UnauthorizedAccessException("You do not have permission to access this workspace.");

        if (requireWritable && ws.Status == WorkspaceStatus.Archived)
            throw new InvalidOperationException("Archived workspaces are read-only.");
    }
}
