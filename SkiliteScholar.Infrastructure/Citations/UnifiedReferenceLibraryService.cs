using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Sources;

namespace SkiliteScholar.Infrastructure.Citations;

/// <summary>
/// Unified workspace-scoped Reference Library service backed directly by AcademicSource.
/// Ensures zero duplication between Sources, RAG Knowledge Base, References, and Research Writer.
/// Supports BibTeX, RIS, EndNote tagged text, and structured JSON import, BibTeX &amp; RIS export,
/// duplicate detection and lossless merging, metadata completeness tracking, and safe deletion.
/// </summary>
public sealed class UnifiedReferenceLibraryService(
    IDbContextFactory<ScholarDbContext> dbFactory,
    ICurrentUserContext currentUser,
    IReferenceMetadataParser metadataParser,
    TimeProvider timeProvider,
    ILogger<UnifiedReferenceLibraryService> logger,
    IWorkspaceStorageService? workspaceStorage = null,
    IBibliographicIdentityService? identityService = null) : IUnifiedReferenceLibraryService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };

    public async Task<IReadOnlyList<WorkspaceReferenceDto>> ListForWorkspaceAsync(
        Guid workspaceId,
        string? searchQuery = null,
        AcademicSourceType? typeFilter = null,
        CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var query = db.AcademicSources
            .AsNoTracking()
            .Include(s => s.Authors)
            .Include(s => s.Attachments)
            .Include(s => s.Tags)
            .Where(s => s.WorkspaceId == workspaceId && s.LifecycleStatus == SourceLifecycleStatus.Active);

        if (typeFilter.HasValue)
        {
            query = query.Where(s => s.SourceType == typeFilter.Value);
        }

        var items = await query.OrderByDescending(s => s.UpdatedUtc).ToListAsync(cancellationToken).ConfigureAwait(false);
        var citationCounts = await db.DocumentCitationAnchors
            .AsNoTracking()
            .Where(a => a.WorkspaceId == workspaceId && a.ReferenceId.HasValue)
            .GroupBy(a => a.ReferenceId!.Value)
            .Select(g => new { RefId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.RefId, x => x.Count, cancellationToken)
            .ConfigureAwait(false);

        var dtos = items.Select(s => MapToDto(s, citationCounts.GetValueOrDefault(s.Id, 0))).ToList();

        if (!string.IsNullOrWhiteSpace(searchQuery))
        {
            var term = searchQuery.Trim();
            dtos = dtos.Where(r =>
                r.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                r.AuthorsDisplay.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (r.JournalOrConference?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (r.Doi?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (r.Keywords?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (r.OriginalFileName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                r.CitationKey.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                r.YearDisplay.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        return dtos;
    }

    public async Task<WorkspaceReferenceDto?> GetByIdAsync(Guid workspaceId, Guid referenceId, CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var src = await db.AcademicSources
            .AsNoTracking()
            .Include(s => s.Authors)
            .Include(s => s.Attachments)
            .Include(s => s.Tags)
            .FirstOrDefaultAsync(s => s.WorkspaceId == workspaceId && s.Id == referenceId, cancellationToken)
            .ConfigureAwait(false);
        if (src is null) return null;

        var count = await db.DocumentCitationAnchors.AsNoTracking()
            .CountAsync(a => a.WorkspaceId == workspaceId && a.ReferenceId == referenceId, cancellationToken)
            .ConfigureAwait(false);

        return MapToDto(src, count);
    }

    public async Task<WorkspaceReferenceDto> SaveReferenceAsync(SaveReferenceRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Title))
        {
            throw new InvalidOperationException("Reference title is required.");
        }

        await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        AcademicSource entity;
        if (request.ReferenceId.HasValue)
        {
            entity = await db.AcademicSources
                .Include(s => s.Authors)
                .Include(s => s.Attachments)
                .Include(s => s.Tags)
                .FirstOrDefaultAsync(s => s.WorkspaceId == request.WorkspaceId && s.Id == request.ReferenceId.Value, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new InvalidOperationException("Reference record was not found.");

            // Replace author list cleanly
            db.AcademicAuthors.RemoveRange(entity.Authors);
            entity.Authors.Clear();
        }
        else
        {
            entity = new AcademicSource
            {
                Id = Guid.NewGuid(),
                WorkspaceId = request.WorkspaceId,
                MetadataProvenance = request.ProvenanceOverride ?? MetadataProvenance.Manual,
                ProcessingStatus = DocumentProcessingStatus.MetadataOnly,
                SemanticIndexingStatus = SemanticIndexingStatus.NotIndexed,
                LifecycleStatus = SourceLifecycleStatus.Active,
                CreatedUtc = utcNow
            };
            db.AcademicSources.Add(entity);
        }

        entity.Title = request.Title.Trim();
        entity.NormalizedTitle = AcademicSource.NormalizeTitle(entity.Title);
        entity.SourceType = request.SourceType;
        entity.PublicationYear = request.PublicationYear;
        entity.PublicationDate = CleanOpt(request.PublicationDate);
        entity.JournalOrConference = CleanOpt(request.JournalOrConference);
        entity.Publisher = CleanOpt(request.Publisher);
        entity.Edition = CleanOpt(request.Edition);
        entity.Volume = CleanOpt(request.Volume);
        entity.Issue = CleanOpt(request.Issue);
        entity.PageRange = CleanOpt(request.PageRange);
        entity.Doi = CleanOpt(request.Doi);
        entity.NormalizedDoi = AcademicSource.NormalizeDoi(entity.Doi);
        entity.Isbn = CleanOpt(request.Isbn);
        entity.NormalizedIsbn = AcademicSource.NormalizeIsbn(entity.Isbn);
        entity.Issn = CleanOpt(request.Issn);
        entity.Url = CleanOpt(request.Url);
        entity.AccessDate = CleanOpt(request.AccessDate);
        entity.Abstract = CleanOpt(request.Abstract);
        entity.Keywords = CleanOpt(request.Keywords);
        entity.Language = CleanOpt(request.Language);
        entity.Institution = CleanOpt(request.Institution);
        entity.VerificationStatus = request.VerificationStatus;
        if (request.ProvenanceOverride.HasValue) entity.MetadataProvenance = request.ProvenanceOverride.Value;
        entity.UpdatedUtc = utcNow;
        entity.ConcurrencyVersion++;

        var order = 0;
        foreach (var a in request.Authors.Where(x => !string.IsNullOrWhiteSpace(x.DisplayName)))
        {
            var (family, given) = ParseAuthorNameParts(a.DisplayName, a.FamilyName, a.GivenName, a.IsOrganization);
            var author = new AcademicAuthor
            {
                Id = Guid.NewGuid(),
                AcademicSourceId = entity.Id,
                DisplayName = a.DisplayName.Trim(),
                FamilyName = family,
                GivenName = given,
                IsOrganization = a.IsOrganization,
                IsEditor = a.IsEditor,
                DisplayOrder = order++
            };
            db.AcademicAuthors.Add(author);
            entity.Authors.Add(author);
        }

        if (request.CitationKey is not null || request.GroundsResearchDesign.HasValue || request.ActiveInReportCitations.HasValue || request.ProjectRelevance.HasValue)
        {
            var currentScope = ReferenceScopeMetadata.ReadFromSource(entity);
            var existingSystemTags = entity.Tags.Where(t => ReferenceScopeMetadata.IsSystemTag(t.Name)).ToList();
            if (existingSystemTags.Count > 0)
            {
                db.SourceTags.RemoveRange(existingSystemTags);
                foreach (var st in existingSystemTags) entity.Tags.Remove(st);
            }

            var newSysTags = ReferenceScopeMetadata.BuildSystemTags(
                entity.Id,
                request.CitationKey ?? currentScope.CitationKey,
                request.GroundsResearchDesign ?? currentScope.GroundsResearchDesign,
                request.ActiveInReportCitations ?? currentScope.ActiveInReportCitations,
                request.ProjectRelevance ?? currentScope.Relevance);
            foreach (var tag in newSysTags)
            {
                db.SourceTags.Add(tag);
                entity.Tags.Add(tag);
            }
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var count = await db.DocumentCitationAnchors.AsNoTracking()
            .CountAsync(a => a.WorkspaceId == request.WorkspaceId && a.ReferenceId == entity.Id, cancellationToken)
            .ConfigureAwait(false);
        return MapToDto(entity, count);
    }

    public async Task DeleteReferenceAsync(Guid workspaceId, Guid referenceId, bool forceDeleteCited = false, CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await db.AcademicSources
            .FirstOrDefaultAsync(s => s.WorkspaceId == workspaceId && s.Id == referenceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Reference record was not found.");

        var citeCount = await db.DocumentCitationAnchors
            .CountAsync(a => a.WorkspaceId == workspaceId && a.ReferenceId == referenceId, cancellationToken)
            .ConfigureAwait(false);

        if (citeCount > 0 && !forceDeleteCited)
        {
            throw new InvalidOperationException(
                $"Cannot delete \"{entity.Title}\" because it is cited {citeCount} time(s) in the research document. Remove its citations or confirm force deletion.");
        }

        if (citeCount > 0)
        {
            // Mark affected anchors broken (ReferenceId = null) so broken citation diagnostics surface them honestly
            var anchors = await db.DocumentCitationAnchors
                .Where(a => a.WorkspaceId == workspaceId && a.ReferenceId == referenceId)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            foreach (var a in anchors) a.ReferenceId = null;
        }

        db.AcademicSources.Remove(entity);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<WorkspaceReferenceImportPreviewDto> PreviewImportFileAsync(Guid workspaceId, string filePath, CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return new WorkspaceReferenceImportPreviewDto(false, "Unknown", string.Empty, 0, 0, 0, 0, 0, [], [], "Selected file was not found.");
        }

        var fileName = Path.GetFileName(filePath);
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        var rawCandidates = new List<RawImportedRecord>();
        var fileWarnings = new List<string>();
        string detectedFormat;

        if (ext is ".bib" or ".bibtex" or ".ris")
        {
            var parsed = await metadataParser.ParseFileAsync(filePath, cancellationToken).ConfigureAwait(false);
            if (!parsed.Succeeded)
            {
                return new WorkspaceReferenceImportPreviewDto(false, parsed.FormatName, fileName, 0, 0, 0, 0, 0, [], parsed.FileWarnings, parsed.ErrorMessage);
            }
            detectedFormat = parsed.FormatName;
            fileWarnings.AddRange(parsed.FileWarnings);
            foreach (var c in parsed.Candidates)
            {
                var m = c.Metadata;
                rawCandidates.Add(new RawImportedRecord(
                    m.Title, m.SourceType, m.Authors.Select(a => new ReferenceAuthorInput(a.DisplayName, a.FamilyName, a.GivenName, a.IsOrganization)).ToList(),
                    m.PublicationYear, m.JournalOrConference, m.Publisher, m.Volume, m.Issue, m.PageRange,
                    m.Doi, m.Isbn, m.Issn, m.Url, m.Abstract, m.Keywords, m.Institution, m.Edition, m.AccessDate, c.Warnings));
            }
        }
        else if (ext == ".json")
        {
            detectedFormat = "JSON";
            var content = await File.ReadAllTextAsync(filePath, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
            rawCandidates.AddRange(ParseStructuredJson(content, fileWarnings));
        }
        else
        {
            var content = await File.ReadAllTextAsync(filePath, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
            if (content.Contains("%0 ", StringComparison.Ordinal) || content.Contains("%T ", StringComparison.Ordinal))
            {
                detectedFormat = "EndNote Tagged";
                rawCandidates.AddRange(ParseEndNoteTagged(content));
            }
            else if (content.TrimStart().StartsWith('@') || content.Contains("TY  -", StringComparison.Ordinal))
            {
                var parsed = await metadataParser.ParseFileAsync(filePath, cancellationToken).ConfigureAwait(false);
                detectedFormat = parsed.FormatName;
                fileWarnings.AddRange(parsed.FileWarnings);
                foreach (var c in parsed.Candidates)
                {
                    var m = c.Metadata;
                    rawCandidates.Add(new RawImportedRecord(
                        m.Title, m.SourceType, m.Authors.Select(a => new ReferenceAuthorInput(a.DisplayName, a.FamilyName, a.GivenName, a.IsOrganization)).ToList(),
                        m.PublicationYear, m.JournalOrConference, m.Publisher, m.Volume, m.Issue, m.PageRange,
                        m.Doi, m.Isbn, m.Issn, m.Url, m.Abstract, m.Keywords, m.Institution, m.Edition, m.AccessDate, c.Warnings));
                }
            }
            else
            {
                return new WorkspaceReferenceImportPreviewDto(false, "Unknown", fileName, 0, 0, 0, 0, 0, [], [],
                    "Unsupported reference file format. Supported: BibTeX (.bib), RIS (.ris), EndNote tagged (.enw/.txt), and Structured Reference JSON (.json).");
            }
        }

        // Cross-check against existing workspace references for duplicates and already-in-workspace indicators
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var existing = await db.AcademicSources.AsNoTracking()
            .Where(s => s.WorkspaceId == workspaceId && s.LifecycleStatus == SourceLifecycleStatus.Active)
            .Select(s => new { s.Id, s.NormalizedTitle, s.NormalizedDoi, s.NormalizedIsbn, s.PublicationYear })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var previewCandidates = new List<ReferenceImportCandidatePreviewDto>();
        var seenDois = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenTitles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in rawCandidates)
        {
            var isValid = !string.IsNullOrWhiteSpace(raw.Title);
            var normDoi = AcademicSource.NormalizeDoi(raw.Doi);
            var normIsbn = AcademicSource.NormalizeIsbn(raw.Isbn);
            var normTitle = AcademicSource.NormalizeTitle(raw.Title);

            var existingMatch = existing.FirstOrDefault(e =>
                (!string.IsNullOrWhiteSpace(normDoi) && e.NormalizedDoi == normDoi) ||
                (!string.IsNullOrWhiteSpace(normIsbn) && e.NormalizedIsbn == normIsbn) ||
                (!string.IsNullOrWhiteSpace(normTitle) && e.NormalizedTitle == normTitle && (e.PublicationYear == raw.PublicationYear || raw.PublicationYear is null)));

            var alreadyInWorkspace = existingMatch is not null;
            var intraFileDup = (!string.IsNullOrWhiteSpace(normDoi) && !seenDois.Add(normDoi)) ||
                               (!string.IsNullOrWhiteSpace(normTitle) && !seenTitles.Add($"{normTitle}|{raw.PublicationYear}"));

            var incomplete = raw.Authors.Count == 0 || !raw.PublicationYear.HasValue || string.IsNullOrWhiteSpace(raw.Title);
            var warnings = new List<string>(raw.Warnings);
            if (alreadyInWorkspace) warnings.Add("Already exists in this workspace.");
            else if (intraFileDup) warnings.Add("Duplicate entry detected within the import file.");
            if (incomplete) warnings.Add("Incomplete bibliographic metadata (review authors/year).");

            previewCandidates.Add(new ReferenceImportCandidatePreviewDto(
                Guid.NewGuid(), raw.Title, raw.SourceType, raw.Authors, raw.PublicationYear,
                raw.JournalOrConference, raw.Publisher, raw.Volume, raw.Issue, raw.PageRange,
                raw.Doi, raw.Isbn, raw.Issn, raw.Url, raw.Abstract, raw.Keywords, raw.Institution,
                raw.Edition, raw.AccessDate, isValid, alreadyInWorkspace || intraFileDup, alreadyInWorkspace,
                existingMatch?.Id, incomplete, warnings));
        }

        return new WorkspaceReferenceImportPreviewDto(
            Succeeded: true,
            DetectedFormat: detectedFormat,
            FileName: fileName,
            TotalDetected: previewCandidates.Count,
            ValidCount: previewCandidates.Count(c => c.IsValid),
            PotentialDuplicateCount: previewCandidates.Count(c => c.IsPotentialDuplicate),
            IncompleteMetadataCount: previewCandidates.Count(c => c.HasIncompleteMetadata),
            AlreadyInWorkspaceCount: previewCandidates.Count(c => c.AlreadyInWorkspace),
            Candidates: previewCandidates,
            FileWarnings: fileWarnings);
    }

    public async Task<IReadOnlyList<WorkspaceReferenceDto>> CommitImportAsync(
        Guid workspaceId,
        IReadOnlyList<ReferenceImportCandidatePreviewDto> selectedCandidates,
        string detectedFormat,
        CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        var provenance = detectedFormat switch
        {
            "BibTeX" => MetadataProvenance.ImportedBibTeX,
            "RIS" => MetadataProvenance.ImportedRis,
            "EndNote Tagged" => MetadataProvenance.ImportedEndNote,
            "JSON" => MetadataProvenance.ImportedJson,
            _ => MetadataProvenance.Manual
        };

        var created = new List<WorkspaceReferenceDto>();
        foreach (var c in selectedCandidates.Where(x => x.IsValid))
        {
            var saved = await SaveReferenceAsync(new SaveReferenceRequest(
                WorkspaceId: workspaceId,
                ReferenceId: null,
                Title: c.Title,
                SourceType: c.SourceType,
                Authors: c.Authors,
                PublicationYear: c.PublicationYear,
                JournalOrConference: c.JournalOrConference,
                Publisher: c.Publisher,
                Edition: c.Edition,
                Volume: c.Volume,
                Issue: c.Issue,
                PageRange: c.PageRange,
                Doi: c.Doi,
                Isbn: c.Isbn,
                Issn: c.Issn,
                Url: c.Url,
                AccessDate: c.AccessDate,
                Abstract: c.Abstract,
                Keywords: c.Keywords,
                Institution: c.Institution,
                VerificationStatus: c.HasIncompleteMetadata ? EvidenceVerificationStatus.NeedsReview : EvidenceVerificationStatus.Unverified,
                ProvenanceOverride: provenance), cancellationToken).ConfigureAwait(false);
            created.Add(saved);
        }

        logger.LogInformation("Imported {Count} references ({Format}) into workspace {WorkspaceId}", created.Count, detectedFormat, workspaceId);
        return created;
    }

    public async Task<string> ExportBibTeXAsync(Guid workspaceId, IReadOnlyList<Guid>? referenceIds = null, CancellationToken cancellationToken = default)
    {
        var refs = await ListForWorkspaceAsync(workspaceId, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (referenceIds is { Count: > 0 })
        {
            var filter = referenceIds.ToHashSet();
            refs = refs.Where(r => filter.Contains(r.Id)).ToList();
        }

        var sb = new StringBuilder();
        var usedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var r in refs)
        {
            var bibType = r.SourceType switch
            {
                AcademicSourceType.Book => "book",
                AcademicSourceType.BookChapter => "incollection",
                AcademicSourceType.ConferencePaper => "inproceedings",
                AcademicSourceType.Thesis => "mastersthesis",
                AcademicSourceType.Dissertation => "phdthesis",
                AcademicSourceType.TechnicalReport or AcademicSourceType.GovernmentReport => "techreport",
                _ => "article"
            };

            var firstSurname = r.Authors.OrderBy(a => a.DisplayOrder).FirstOrDefault()?.FamilyName ?? "ref";
            var cleanKeyBase = Regex.Replace($"{firstSurname}{r.PublicationYear?.ToString() ?? "nd"}", @"[^a-zA-Z0-9]", "");
            if (string.IsNullOrWhiteSpace(cleanKeyBase)) cleanKeyBase = "ref";
            var citeKey = cleanKeyBase;
            var suffix = 2;
            while (!usedKeys.Add(citeKey)) citeKey = $"{cleanKeyBase}_{suffix++}";

            sb.AppendLine($"@{bibType}{{{citeKey},");
            sb.AppendLine($"  title = {{{EscapeBib(r.Title)}}},");
            if (r.Authors.Count > 0)
            {
                var authorsStr = string.Join(" and ", r.Authors.OrderBy(a => a.DisplayOrder).Select(a => a.DisplayName));
                sb.AppendLine($"  author = {{{EscapeBib(authorsStr)}}},");
            }
            if (r.PublicationYear.HasValue) sb.AppendLine($"  year = {{{r.PublicationYear.Value}}},");
            if (!string.IsNullOrWhiteSpace(r.JournalOrConference))
            {
                var field = r.SourceType == AcademicSourceType.ConferencePaper ? "booktitle" : "journal";
                sb.AppendLine($"  {field} = {{{EscapeBib(r.JournalOrConference)}}},");
            }
            if (!string.IsNullOrWhiteSpace(r.Publisher)) sb.AppendLine($"  publisher = {{{EscapeBib(r.Publisher)}}},");
            if (!string.IsNullOrWhiteSpace(r.Volume)) sb.AppendLine($"  volume = {{{EscapeBib(r.Volume)}}},");
            if (!string.IsNullOrWhiteSpace(r.Issue)) sb.AppendLine($"  number = {{{EscapeBib(r.Issue)}}},");
            if (!string.IsNullOrWhiteSpace(r.PageRange)) sb.AppendLine($"  pages = {{{EscapeBib(r.PageRange)}}},");
            if (!string.IsNullOrWhiteSpace(r.Doi)) sb.AppendLine($"  doi = {{{EscapeBib(r.Doi)}}},");
            if (!string.IsNullOrWhiteSpace(r.Isbn)) sb.AppendLine($"  isbn = {{{EscapeBib(r.Isbn)}}},");
            if (!string.IsNullOrWhiteSpace(r.Issn)) sb.AppendLine($"  issn = {{{EscapeBib(r.Issn)}}},");
            if (!string.IsNullOrWhiteSpace(r.Url)) sb.AppendLine($"  url = {{{EscapeBib(r.Url)}}},");
            sb.AppendLine("}");
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd();
    }

    public async Task<string> ExportRisAsync(Guid workspaceId, IReadOnlyList<Guid>? referenceIds = null, CancellationToken cancellationToken = default)
    {
        var refs = await ListForWorkspaceAsync(workspaceId, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (referenceIds is { Count: > 0 })
        {
            var filter = referenceIds.ToHashSet();
            refs = refs.Where(r => filter.Contains(r.Id)).ToList();
        }

        var sb = new StringBuilder();
        foreach (var r in refs)
        {
            var ty = r.SourceType switch
            {
                AcademicSourceType.Book => "BOOK",
                AcademicSourceType.BookChapter => "CHAP",
                AcademicSourceType.ConferencePaper => "CONF",
                AcademicSourceType.Thesis or AcademicSourceType.Dissertation => "THES",
                AcademicSourceType.TechnicalReport or AcademicSourceType.GovernmentReport => "RPRT",
                AcademicSourceType.Website => "ELEC",
                AcademicSourceType.Dataset => "DATA",
                AcademicSourceType.Standard => "STAND",
                _ => "JOUR"
            };

            sb.AppendLine($"TY  - {ty}");
            sb.AppendLine($"TI  - {r.Title}");
            foreach (var a in r.Authors.OrderBy(x => x.DisplayOrder))
            {
                var tag = a.IsEditor ? "ED" : "AU";
                sb.AppendLine($"{tag}  - {a.DisplayName}");
            }
            if (r.PublicationYear.HasValue) sb.AppendLine($"PY  - {r.PublicationYear.Value}");
            if (!string.IsNullOrWhiteSpace(r.JournalOrConference)) sb.AppendLine($"JO  - {r.JournalOrConference}");
            if (!string.IsNullOrWhiteSpace(r.Publisher)) sb.AppendLine($"PB  - {r.Publisher}");
            if (!string.IsNullOrWhiteSpace(r.Volume)) sb.AppendLine($"VL  - {r.Volume}");
            if (!string.IsNullOrWhiteSpace(r.Issue)) sb.AppendLine($"IS  - {r.Issue}");
            if (!string.IsNullOrWhiteSpace(r.PageRange)) sb.AppendLine($"SP  - {r.PageRange}");
            if (!string.IsNullOrWhiteSpace(r.Doi)) sb.AppendLine($"DO  - {r.Doi}");
            if (!string.IsNullOrWhiteSpace(r.Isbn)) sb.AppendLine($"SN  - {r.Isbn}");
            else if (!string.IsNullOrWhiteSpace(r.Issn)) sb.AppendLine($"SN  - {r.Issn}");
            if (!string.IsNullOrWhiteSpace(r.Url)) sb.AppendLine($"UR  - {r.Url}");
            if (!string.IsNullOrWhiteSpace(r.Abstract)) sb.AppendLine($"AB  - {r.Abstract}");
            sb.AppendLine("ER  - ");
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd();
    }

    public async Task<string> ExportEndNoteXmlAsync(Guid workspaceId, IReadOnlyList<Guid>? referenceIds = null, CancellationToken cancellationToken = default)
    {
        var refs = await ListForWorkspaceAsync(workspaceId, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (referenceIds is { Count: > 0 })
        {
            var filter = referenceIds.ToHashSet();
            refs = refs.Where(r => filter.Contains(r.Id)).ToList();
        }

        static string Esc(string? s) => SecurityElement.Escape(s ?? string.Empty) ?? string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.AppendLine("<xml>");
        sb.AppendLine("  <records>");
        foreach (var r in refs)
        {
            var (refTypeNum, refTypeName) = r.SourceType switch
            {
                AcademicSourceType.Book => ("6", "Book"),
                AcademicSourceType.BookChapter => ("5", "Book Section"),
                AcademicSourceType.ConferencePaper => ("10", "Conference Proceedings"),
                AcademicSourceType.Thesis or AcademicSourceType.Dissertation => ("32", "Thesis"),
                AcademicSourceType.TechnicalReport or AcademicSourceType.GovernmentReport => ("27", "Report"),
                AcademicSourceType.Website => ("12", "Web Page"),
                _ => ("17", "Journal Article")
            };

            sb.AppendLine("    <record>");
            sb.AppendLine($"      <ref-type name=\"{Esc(refTypeName)}\">{refTypeNum}</ref-type>");
            sb.AppendLine("      <contributors>");
            sb.AppendLine("        <authors>");
            foreach (var a in r.Authors.OrderBy(x => x.DisplayOrder))
            {
                sb.AppendLine($"          <author>{Esc(a.DisplayName)}</author>");
            }
            sb.AppendLine("        </authors>");
            sb.AppendLine("      </contributors>");
            sb.AppendLine("      <titles>");
            sb.AppendLine($"        <title>{Esc(r.Title)}</title>");
            if (!string.IsNullOrWhiteSpace(r.JournalOrConference))
                sb.AppendLine($"        <secondary-title>{Esc(r.JournalOrConference)}</secondary-title>");
            sb.AppendLine("      </titles>");
            if (r.PublicationYear.HasValue)
                sb.AppendLine($"      <dates><year>{r.PublicationYear.Value}</year></dates>");
            if (!string.IsNullOrWhiteSpace(r.Volume)) sb.AppendLine($"      <volume>{Esc(r.Volume)}</volume>");
            if (!string.IsNullOrWhiteSpace(r.Issue)) sb.AppendLine($"      <number>{Esc(r.Issue)}</number>");
            if (!string.IsNullOrWhiteSpace(r.PageRange)) sb.AppendLine($"      <pages>{Esc(r.PageRange)}</pages>");
            if (!string.IsNullOrWhiteSpace(r.Publisher)) sb.AppendLine($"      <publisher>{Esc(r.Publisher)}</publisher>");
            if (!string.IsNullOrWhiteSpace(r.Doi)) sb.AppendLine($"      <electronic-resource-num>{Esc(r.Doi)}</electronic-resource-num>");
            if (!string.IsNullOrWhiteSpace(r.Isbn)) sb.AppendLine($"      <isbn>{Esc(r.Isbn)}</isbn>");
            if (!string.IsNullOrWhiteSpace(r.CitationKey)) sb.AppendLine($"      <label>{Esc(r.CitationKey)}</label>");
            if (!string.IsNullOrWhiteSpace(r.Url))
                sb.AppendLine($"      <urls><related-urls><url>{Esc(r.Url)}</url></related-urls></urls>");
            sb.AppendLine("    </record>");
        }
        sb.AppendLine("  </records>");
        sb.AppendLine("</xml>");
        return sb.ToString().TrimEnd();
    }

    public async Task<WorkspaceReferenceDto> UpdateReferenceScopesAsync(
        Guid workspaceId,
        Guid referenceId,
        bool groundsResearchDesign,
        bool activeInReportCitations,
        ReferenceRelevanceStatus relevance,
        string? citationKey = null,
        CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await db.AcademicSources
            .Include(s => s.Authors)
            .Include(s => s.Attachments)
            .Include(s => s.Tags)
            .FirstOrDefaultAsync(s => s.WorkspaceId == workspaceId && s.Id == referenceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Reference record was not found.");

        var current = ReferenceScopeMetadata.ReadFromSource(entity);
        var existingSystemTags = entity.Tags.Where(t => ReferenceScopeMetadata.IsSystemTag(t.Name)).ToList();
        if (existingSystemTags.Count > 0)
        {
            db.SourceTags.RemoveRange(existingSystemTags);
            foreach (var st in existingSystemTags) entity.Tags.Remove(st);
        }

        var newSysTags = ReferenceScopeMetadata.BuildSystemTags(
            entity.Id,
            string.IsNullOrWhiteSpace(citationKey) ? current.CitationKey : citationKey,
            groundsResearchDesign,
            activeInReportCitations,
            relevance);

        foreach (var tag in newSysTags)
        {
            db.SourceTags.Add(tag);
            entity.Tags.Add(tag);
        }

        entity.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        entity.ConcurrencyVersion++;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var count = await db.DocumentCitationAnchors.AsNoTracking()
            .CountAsync(a => a.WorkspaceId == workspaceId && a.ReferenceId == referenceId, cancellationToken)
            .ConfigureAwait(false);
        return MapToDto(entity, count);
    }

    public async Task<IReadOnlyList<DuplicateReferenceGroupDto>> DetectDuplicatesAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var all = await ListForWorkspaceAsync(workspaceId, cancellationToken: cancellationToken).ConfigureAwait(false);
        var groups = new List<DuplicateReferenceGroupDto>();
        var groupedIds = new HashSet<Guid>();

        // 1. Exact Normalized DOI duplicates
        foreach (var g in all.Where(r => !string.IsNullOrWhiteSpace(r.Doi))
            .GroupBy(r => AcademicSource.NormalizeDoi(r.Doi)!)
            .Where(g => g.Count() > 1))
        {
            var list = g.ToList();
            groups.Add(new DuplicateReferenceGroupDto($"Matching DOI ({g.Key})", list));
            foreach (var r in list) groupedIds.Add(r.Id);
        }

        // 2. Exact Normalized ISBN + Edition duplicates
        foreach (var g in all.Where(r => !groupedIds.Contains(r.Id) && !string.IsNullOrWhiteSpace(r.Isbn))
            .GroupBy(r => $"{AcademicSource.NormalizeIsbn(r.Isbn)}|{(r.Edition ?? string.Empty).Trim().ToLowerInvariant()}")
            .Where(g => g.Count() > 1))
        {
            var list = g.ToList();
            groups.Add(new DuplicateReferenceGroupDto("Matching ISBN & Edition", list));
            foreach (var r in list) groupedIds.Add(r.Id);
        }

        // 3. Normalized Title + Publication Year / First Author
        foreach (var g in all.Where(r => !groupedIds.Contains(r.Id))
            .GroupBy(r => $"{AcademicSource.NormalizeTitle(r.Title)}|{r.PublicationYear?.ToString() ?? "nd"}")
            .Where(g => g.Count() > 1))
        {
            var list = g.ToList();
            groups.Add(new DuplicateReferenceGroupDto("Matching Normalized Title & Year", list));
            foreach (var r in list) groupedIds.Add(r.Id);
        }

        // 4. Fuzzy Publication Identity Matches (catches typos like "Framers" vs "Farmers" or metadata-only vs PDF with suspicious "Windows" author)
        var identity = identityService ?? new BibliographicIdentityAndQualityService(new BibliographicMetadataExtractor());
        var remaining = all.Where(r => !groupedIds.Contains(r.Id)).ToList();
        for (var i = 0; i < remaining.Count; i++)
        {
            var a = remaining[i];
            if (groupedIds.Contains(a.Id)) continue;
            var cluster = new List<WorkspaceReferenceDto> { a };
            string? bestReason = null;

            for (var j = i + 1; j < remaining.Count; j++)
            {
                var b = remaining[j];
                if (groupedIds.Contains(b.Id)) continue;

                var cmp = identity.Compare(
                    a.Title, a.Authors.Select(x => x.DisplayName).ToList(), a.PublicationYear, a.Doi, a.JournalOrConference, a.Publisher, a.SourceType,
                    b.Title, b.Authors.Select(x => x.DisplayName).ToList(), b.PublicationYear, b.Doi, b.JournalOrConference, b.Publisher, b.SourceType);

                if (cmp.Relationship is PublicationIdentityRelationship.SamePublication or PublicationIdentityRelationship.ProbableMatch)
                {
                    cluster.Add(b);
                    bestReason ??= $"{cmp.Relationship}: {cmp.Explanation}";
                }
            }

            if (cluster.Count > 1)
            {
                groups.Add(new DuplicateReferenceGroupDto(bestReason ?? "Probable Publication Match (Confirm Identity)", cluster));
                foreach (var r in cluster) groupedIds.Add(r.Id);
            }
        }

        return groups;
    }

    public async Task<MergeReferencesPreviewDto> PreviewMergeAsync(
        Guid workspaceId,
        Guid primaryReferenceId,
        IReadOnlyList<Guid> secondaryReferenceIds,
        CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, cancellationToken).ConfigureAwait(false);
        var primary = await GetByIdAsync(workspaceId, primaryReferenceId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Primary reference was not found.");

        var secondaryIds = secondaryReferenceIds.Where(id => id != primaryReferenceId).Distinct().ToList();
        var secondaries = new List<WorkspaceReferenceDto>();
        foreach (var sid in secondaryIds)
        {
            var s = await GetByIdAsync(workspaceId, sid, cancellationToken).ConfigureAwait(false);
            if (s is not null) secondaries.Add(s);
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var preservedCitations = await db.DocumentCitationAnchors.AsNoTracking()
            .CountAsync(a => a.WorkspaceId == workspaceId && a.ReferenceId.HasValue && secondaryIds.Contains(a.ReferenceId.Value), cancellationToken)
            .ConfigureAwait(false);
        var preservedAttachments = await db.SourceAttachments.AsNoTracking()
            .CountAsync(a => secondaryIds.Contains(a.AcademicSourceId), cancellationToken)
            .ConfigureAwait(false);
        var preservedNotes = await db.ResearchNotes.AsNoTracking()
            .CountAsync(n => n.AcademicSourceId.HasValue && secondaryIds.Contains(n.AcademicSourceId.Value), cancellationToken)
            .ConfigureAwait(false);
        var preservedChunks = await db.DocumentChunks.AsNoTracking()
            .CountAsync(c => secondaryIds.Contains(c.AcademicSourceId), cancellationToken)
            .ConfigureAwait(false);

        return new MergeReferencesPreviewDto(
            primary,
            secondaries,
            preservedCitations,
            preservedAttachments,
            preservedNotes,
            preservedChunks,
            [
                "All existing document citations and citation anchors will be reassigned to the primary reference.",
                "All source attachments, RAG chunks, embeddings, and research notes will be preserved on the primary reference.",
                "Missing metadata fields on the primary reference will be filled from secondary records without overwriting existing values."
            ]);
    }

    public async Task<MergeReferencesResult> MergeReferencesAsync(
        Guid workspaceId,
        Guid primaryReferenceId,
        IReadOnlyList<Guid> secondaryReferenceIds,
        CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        var secIds = secondaryReferenceIds.Where(id => id != primaryReferenceId).Distinct().ToList();
        if (secIds.Count == 0)
        {
            return new MergeReferencesResult(false, primaryReferenceId, 0, 0, "Select at least one duplicate reference to merge.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var relocatedFiles = new List<(string DestPath, string OriginalSourcePath)>();

        try
        {
            var primary = await db.AcademicSources
                .Include(s => s.Authors)
                .FirstOrDefaultAsync(s => s.WorkspaceId == workspaceId && s.Id == primaryReferenceId, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new InvalidOperationException("Primary reference was not found.");

            var secondaries = await db.AcademicSources
                .Include(s => s.Authors)
                .Where(s => s.WorkspaceId == workspaceId && secIds.Contains(s.Id))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var authorValidator = new BibliographicMetadataExtractor();

            // 1. Fill missing bibliographic fields on primary from secondaries (protecting confirmed metadata & rejecting contaminated authors like "Windows")
            foreach (var sec in secondaries)
            {
                primary.PublicationYear ??= sec.PublicationYear;
                primary.PublicationDate ??= sec.PublicationDate;
                primary.JournalOrConference ??= sec.JournalOrConference;
                primary.Publisher ??= sec.Publisher;
                primary.Edition ??= sec.Edition;
                primary.Volume ??= sec.Volume;
                primary.Issue ??= sec.Issue;
                primary.PageRange ??= sec.PageRange;
                primary.Doi ??= sec.Doi;
                primary.NormalizedDoi ??= sec.NormalizedDoi;
                primary.Isbn ??= sec.Isbn;
                primary.NormalizedIsbn ??= sec.NormalizedIsbn;
                primary.Issn ??= sec.Issn;
                primary.Url ??= sec.Url;
                primary.Abstract ??= sec.Abstract;
                primary.Keywords ??= sec.Keywords;
                primary.Institution ??= sec.Institution;

                var primaryHasOnlySuspicious = primary.Authors.Count > 0 && primary.Authors.All(a => authorValidator.IsSuspiciousAuthorValue(a.DisplayName));
                var validSecAuthors = sec.Authors.Where(a => !authorValidator.IsSuspiciousAuthorValue(a.DisplayName)).ToList();
                if ((primary.Authors.Count == 0 || primaryHasOnlySuspicious) && validSecAuthors.Count > 0)
                {
                    if (primaryHasOnlySuspicious)
                    {
                        db.AcademicAuthors.RemoveRange(primary.Authors);
                        primary.Authors.Clear();
                    }
                    foreach (var a in validSecAuthors)
                    {
                        a.AcademicSourceId = primary.Id;
                    }
                }
                if (sec.ProcessingStatus > primary.ProcessingStatus) primary.ProcessingStatus = sec.ProcessingStatus;
                if (sec.SemanticIndexingStatus > primary.SemanticIndexingStatus) primary.SemanticIndexingStatus = sec.SemanticIndexingStatus;
            }

            // 2. Relocate physical paper files on disk so Open Original Paper works after merge & restart
            var attachments = await db.SourceAttachments.Where(x => secIds.Contains(x.AcademicSourceId)).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (workspaceStorage is not null && currentUser.ResearcherId.HasValue && attachments.Count > 0)
            {
                var sourcesRoot = Path.Combine(workspaceStorage.GetWorkspaceRootPath(currentUser.ResearcherId.Value, workspaceId), "Sources");
                var primaryDir = Path.Combine(sourcesRoot, primary.Id.ToString("D"));
                Directory.CreateDirectory(primaryDir);

                foreach (var att in attachments)
                {
                    if (string.IsNullOrWhiteSpace(att.StoredFileName)) continue;
                    var oldPath = Path.Combine(sourcesRoot, att.AcademicSourceId.ToString("D"), att.StoredFileName);
                    if (!File.Exists(oldPath)) continue;

                    var targetName = att.StoredFileName;
                    var destPath = Path.Combine(primaryDir, targetName);
                    if (File.Exists(destPath))
                    {
                        var stem = Path.GetFileNameWithoutExtension(targetName);
                        var ext = Path.GetExtension(targetName);
                        targetName = $"{stem}_{Guid.NewGuid():N}"[..Math.Min(stem.Length + 9, 80)] + ext;
                        destPath = Path.Combine(primaryDir, targetName);
                    }

                    File.Copy(oldPath, destPath, overwrite: false);
                    relocatedFiles.Add((destPath, oldPath));
                    att.StoredFileName = targetName;
                }
            }

            var primaryAlreadyHasCurrentAttachment = await db.SourceAttachments
                .AnyAsync(a => a.AcademicSourceId == primary.Id && a.IsCurrent, cancellationToken)
                .ConfigureAwait(false);
            foreach (var x in attachments)
            {
                x.AcademicSourceId = primary.Id;
                if (primaryAlreadyHasCurrentAttachment) x.IsCurrent = false;
                else if (x.IsCurrent) primaryAlreadyHasCurrentAttachment = true;
            }

            // 3. Resolve SourceRevision.RevisionNumber collisions cleanly & preserve CurrentRevisionId
            var primaryMaxRev = ((await db.SourceRevisions
                .Where(r => r.AcademicSourceId == primary.Id)
                .Select(r => (int?)r.RevisionNumber)
                .MaxAsync(cancellationToken).ConfigureAwait(false)) ?? 0);
            var primaryHasCurrentRev = primary.CurrentRevisionId.HasValue;

            var revisions = await db.SourceRevisions
                .Where(x => secIds.Contains(x.AcademicSourceId))
                .OrderBy(x => x.RevisionNumber)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var rev in revisions)
            {
                rev.AcademicSourceId = primary.Id;
                rev.RevisionNumber = ++primaryMaxRev;
                if (!primaryHasCurrentRev)
                {
                    primary.CurrentRevisionId = rev.Id;
                    primaryHasCurrentRev = true;
                }
            }

            // 4. Reassign ALL connected relationships (Citations, AI Anchors, ExtractedDocs, Chunks, Embeddings, Notes, Literature Matrix, Figures, Tables)
            var docAnchors = await db.DocumentCitationAnchors
                .Where(a => a.WorkspaceId == workspaceId && a.ReferenceId.HasValue && secIds.Contains(a.ReferenceId.Value))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var a in docAnchors) a.ReferenceId = primary.Id;

            var aiAnchors = await db.CitationAnchors
                .Where(a => secIds.Contains(a.SourceId))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var a in aiAnchors) a.SourceId = primary.Id;

            var extracted = await db.ExtractedDocuments.Where(x => secIds.Contains(x.AcademicSourceId)).ToListAsync(cancellationToken).ConfigureAwait(false);
            var primaryHasCurrentExtracted = await db.ExtractedDocuments.AnyAsync(e => e.AcademicSourceId == primary.Id && e.IsCurrent, cancellationToken).ConfigureAwait(false);
            foreach (var x in extracted)
            {
                x.AcademicSourceId = primary.Id;
                if (primaryHasCurrentExtracted) x.IsCurrent = false;
                else if (x.IsCurrent) primaryHasCurrentExtracted = true;
            }

            var chunks = await db.DocumentChunks.Where(x => secIds.Contains(x.AcademicSourceId)).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var x in chunks) x.AcademicSourceId = primary.Id;

            var embeddings = await db.DocumentEmbeddings.Where(x => secIds.Contains(x.AcademicSourceId)).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var x in embeddings) x.AcademicSourceId = primary.Id;

            var notes = await db.ResearchNotes.Where(x => x.AcademicSourceId.HasValue && secIds.Contains(x.AcademicSourceId.Value)).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var x in notes) x.AcademicSourceId = primary.Id;

            var matrixRows = await db.LiteratureMatrixRows.Where(x => x.WorkspaceId == workspaceId && x.ReferenceId.HasValue && secIds.Contains(x.ReferenceId.Value)).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var r in matrixRows) r.ReferenceId = primary.Id;

            var figAnchors = await db.DocumentFigureAnchors.Where(x => x.WorkspaceId == workspaceId && x.SupportingReferenceId.HasValue && secIds.Contains(x.SupportingReferenceId.Value)).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var f in figAnchors) f.SupportingReferenceId = primary.Id;

            var tblAnchors = await db.DocumentTableAnchors.Where(x => x.WorkspaceId == workspaceId && x.SupportingReferenceId.HasValue && secIds.Contains(x.SupportingReferenceId.Value)).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var t in tblAnchors) t.SupportingReferenceId = primary.Id;

            primary.IsCitedInDocuments = primary.IsCitedInDocuments || docAnchors.Count > 0;
            primary.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
            primary.ConcurrencyVersion++;

            db.AcademicSources.RemoveRange(secondaries);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

            // Clean up old secondary source files ONLY after DB transaction commits safely
            foreach (var (_, oldPath) in relocatedFiles)
            {
                try { if (File.Exists(oldPath)) File.Delete(oldPath); } catch { /* best-effort cleanup */ }
            }

            return new MergeReferencesResult(true, primary.Id, secondaries.Count, docAnchors.Count);
        }
        catch
        {
            await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            foreach (var (destPath, _) in relocatedFiles)
            {
                try { if (File.Exists(destPath)) File.Delete(destPath); } catch { /* filesystem rollback compensation */ }
            }
            throw;
        }
    }

    public async Task<WorkspaceReferenceDto> ApplyEnrichmentCandidateAsync(
        Guid workspaceId,
        Guid referenceId,
        ScholarlyMetadataCandidateDto candidate,
        bool overwriteNonEmptyFields = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var existing = await GetByIdAsync(workspaceId, referenceId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Reference record was not found.");

        string? Pick(string? current, string? incoming) =>
            overwriteNonEmptyFields ? (string.IsNullOrWhiteSpace(incoming) ? current : incoming) : (string.IsNullOrWhiteSpace(current) ? incoming : current);

        var authors = (overwriteNonEmptyFields && candidate.Authors.Count > 0) || existing.Authors.Count == 0
            ? candidate.Authors
            : existing.Authors.Select(a => new ReferenceAuthorInput(a.DisplayName, a.FamilyName, a.GivenName, a.IsOrganization, a.IsEditor)).ToList();

        return await SaveReferenceAsync(new SaveReferenceRequest(
            WorkspaceId: workspaceId,
            ReferenceId: referenceId,
            Title: Pick(existing.Title, candidate.Title) ?? existing.Title,
            SourceType: overwriteNonEmptyFields ? candidate.SourceType : existing.SourceType,
            Authors: authors,
            PublicationYear: overwriteNonEmptyFields ? (candidate.PublicationYear ?? existing.PublicationYear) : (existing.PublicationYear ?? candidate.PublicationYear),
            PublicationDate: existing.PublicationDate,
            JournalOrConference: Pick(existing.JournalOrConference, candidate.JournalOrConference),
            Publisher: Pick(existing.Publisher, candidate.Publisher),
            Edition: existing.Edition,
            Volume: Pick(existing.Volume, candidate.Volume),
            Issue: Pick(existing.Issue, candidate.Issue),
            PageRange: Pick(existing.PageRange, candidate.PageRange),
            Doi: Pick(existing.Doi, candidate.Doi),
            Isbn: Pick(existing.Isbn, candidate.Isbn),
            Issn: Pick(existing.Issn, candidate.Issn),
            Url: Pick(existing.Url, candidate.Url),
            AccessDate: existing.AccessDate,
            Abstract: Pick(existing.Abstract, candidate.Abstract),
            Keywords: existing.Keywords,
            Language: existing.Language,
            Institution: existing.Institution,
            VerificationStatus: EvidenceVerificationStatus.Verified,
            ProvenanceOverride: MetadataProvenance.EnrichedScholarly), cancellationToken).ConfigureAwait(false);
    }

    public ReferenceMetadataCompletenessDto EvaluateCompleteness(AcademicSource s)
    {
        var missing = new List<string>();
        var totalChecks = 5;
        var passed = 0;

        if (!string.IsNullOrWhiteSpace(s.Title)) passed++; else missing.Add("Title");
        if (s.Authors.Count > 0) passed++; else missing.Add("Authors");
        if (s.PublicationYear.HasValue) passed++; else missing.Add("Publication Year");

        if (s.SourceType is AcademicSourceType.Book or AcademicSourceType.BookChapter)
        {
            if (!string.IsNullOrWhiteSpace(s.Publisher)) passed++; else missing.Add("Publisher");
            if (!string.IsNullOrWhiteSpace(s.Isbn) || !string.IsNullOrWhiteSpace(s.Doi)) passed++; else missing.Add("ISBN or DOI");
        }
        else if (s.SourceType == AcademicSourceType.Website)
        {
            if (!string.IsNullOrWhiteSpace(s.Url)) passed++; else missing.Add("URL");
            if (!string.IsNullOrWhiteSpace(s.AccessDate)) passed++; else missing.Add("Access Date");
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(s.JournalOrConference) || !string.IsNullOrWhiteSpace(s.Publisher) || !string.IsNullOrWhiteSpace(s.Institution))
                passed++;
            else
                missing.Add("Journal / Venue / Publisher");

            if (!string.IsNullOrWhiteSpace(s.Doi) || !string.IsNullOrWhiteSpace(s.Url) || !string.IsNullOrWhiteSpace(s.PageRange))
                passed++;
            else
                missing.Add("DOI / URL / Pages");
        }

        var score = (int)Math.Round(passed * 100.0 / totalChecks);
        return new ReferenceMetadataCompletenessDto(score, missing, missing.Count == 0);
    }

    private WorkspaceReferenceDto MapToDto(AcademicSource s, int citationUsageCount)
    {
        var currentAttachment = s.Attachments
            .OrderByDescending(a => a.IsCurrent)
            .ThenByDescending(a => a.UploadedUtc)
            .FirstOrDefault();
        var hasAttachment = currentAttachment is not null || s.ProcessingStatus is not DocumentProcessingStatus.MetadataOnly;
        var isEligibleRag = s.ProcessingStatus is DocumentProcessingStatus.TextExtracted or DocumentProcessingStatus.ReadyForEmbedding
                            || s.SemanticIndexingStatus == SemanticIndexingStatus.Indexed;
        var (citationKey, groundsResearchDesign, activeInReportCitations, relevance) = ReferenceScopeMetadata.ReadFromSource(s);
        var completeness = EvaluateCompleteness(s);
        var effectiveReadiness = completeness.IsComplete && s.CitationReadinessStatus != CitationReadinessStatus.Invalid
            ? (s.CitationReadinessStatus == CitationReadinessStatus.Verified ? CitationReadinessStatus.Verified : CitationReadinessStatus.Resolved)
            : s.CitationReadinessStatus == CitationReadinessStatus.Invalid
                ? CitationReadinessStatus.Invalid
                : CitationReadinessStatus.NeedsReview;

        return new WorkspaceReferenceDto(
            s.Id, s.WorkspaceId, s.Title, s.SourceType, s.PublicationYear, s.PublicationDate,
            s.JournalOrConference, s.Publisher, s.Edition, s.Volume, s.Issue, s.PageRange,
            s.Doi, s.Isbn, s.Issn, s.Url, s.AccessDate, s.Abstract, s.Keywords, s.Language, s.Institution,
            s.MetadataProvenance, s.VerificationStatus, s.ProcessingStatus, s.SemanticIndexingStatus,
            hasAttachment, isEligibleRag, citationUsageCount, completeness,
            s.Authors.OrderBy(a => a.DisplayOrder)
                .Select(a => new ReferenceAuthorDto(a.Id, a.DisplayName, a.FamilyName, a.GivenName, a.IsOrganization, a.IsEditor, a.DisplayOrder))
                .ToList(),
            s.CreatedUtc, s.UpdatedUtc,
            currentAttachment?.OriginalFileName,
            citationKey,
            groundsResearchDesign,
            activeInReportCitations,
            relevance,
            effectiveReadiness);
    }

    private async Task AuthorizeWorkspaceAsync(Guid workspaceId, bool requireWritable, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || currentUser.ResearcherId is null || currentUser.IsLocked)
        {
            throw new UnauthorizedAccessException("An active unlocked session is required.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ws = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == workspaceId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Workspace was not found.");

        if (ws.OwnerResearcherId != currentUser.ResearcherId.Value)
        {
            throw new UnauthorizedAccessException("You do not have permission to access this workspace.");
        }

        if (requireWritable && ws.Status == WorkspaceStatus.Archived)
        {
            throw new InvalidOperationException("Archived workspaces are read-only. Restore the workspace before modifying references.");
        }
    }

    private sealed record RawImportedRecord(
        string Title, AcademicSourceType SourceType, List<ReferenceAuthorInput> Authors, int? PublicationYear,
        string? JournalOrConference, string? Publisher, string? Volume, string? Issue, string? PageRange,
        string? Doi, string? Isbn, string? Issn, string? Url, string? Abstract, string? Keywords,
        string? Institution, string? Edition, string? AccessDate, IReadOnlyList<string> Warnings);

    private static List<RawImportedRecord> ParseEndNoteTagged(string content)
    {
        var results = new List<RawImportedRecord>();
        var blocks = Regex.Split(content.Replace("\r\n", "\n"), @"\n\s*\n");
        foreach (var block in blocks)
        {
            var lines = block.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            string title = string.Empty;
            var type = AcademicSourceType.JournalArticle;
            var authors = new List<ReferenceAuthorInput>();
            int? year = null;
            string? journal = null, publisher = null, volume = null, issue = null, pages = null, doi = null, isbn = null, url = null, abs = null;

            foreach (var rawLine in lines)
            {
                if (rawLine.Length < 4 || rawLine[0] != '%') continue;
                var tag = rawLine[..2];
                var val = rawLine[2..].Trim();
                switch (tag)
                {
                    case "%0":
                        type = val.ToLowerInvariant() switch
                        {
                            "book" => AcademicSourceType.Book,
                            "book section" => AcademicSourceType.BookChapter,
                            "conference proceedings" or "conference paper" => AcademicSourceType.ConferencePaper,
                            "thesis" => AcademicSourceType.Thesis,
                            "report" => AcademicSourceType.TechnicalReport,
                            "web page" => AcademicSourceType.Website,
                            _ => AcademicSourceType.JournalArticle
                        };
                        break;
                    case "%T": title = val; break;
                    case "%A": authors.Add(new ReferenceAuthorInput(val)); break;
                    case "%E": authors.Add(new ReferenceAuthorInput(val, IsEditor: true)); break;
                    case "%D": if (int.TryParse(Regex.Match(val, @"\d{4}").Value, out var y)) year = y; break;
                    case "%J" or "%B": journal = val; break;
                    case "%I": publisher = val; break;
                    case "%V": volume = val; break;
                    case "%N": issue = val; break;
                    case "%P": pages = val; break;
                    case "%R": doi = val; break;
                    case "%@": isbn = val; break;
                    case "%U": url = val; break;
                    case "%X": abs = val; break;
                }
            }

            if (!string.IsNullOrWhiteSpace(title))
            {
                results.Add(new RawImportedRecord(title, type, authors, year, journal, publisher, volume, issue, pages, doi, isbn, null, url, abs, null, null, null, null, []));
            }
        }
        return results;
    }

    private static List<RawImportedRecord> ParseStructuredJson(string content, List<string> warnings)
    {
        var results = new List<RawImportedRecord>();
        try
        {
            using var doc = JsonDocument.Parse(content);
            var arr = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement
                : doc.RootElement.TryGetProperty("references", out var rProp) && rProp.ValueKind == JsonValueKind.Array
                    ? rProp
                    : default;

            if (arr.ValueKind != JsonValueKind.Array)
            {
                warnings.Add("JSON file must contain an array of reference objects or a 'references' array.");
                return results;
            }

            foreach (var item in arr.EnumerateArray())
            {
                var title = item.TryGetProperty("title", out var t) ? t.GetString() ?? string.Empty : string.Empty;
                if (string.IsNullOrWhiteSpace(title)) continue;
                int? year = item.TryGetProperty("year", out var y) && y.ValueKind == JsonValueKind.Number ? y.GetInt32()
                    : item.TryGetProperty("publicationYear", out var py) && py.ValueKind == JsonValueKind.Number ? py.GetInt32() : null;
                var authors = new List<ReferenceAuthorInput>();
                if (item.TryGetProperty("authors", out var aArr) && aArr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in aArr.EnumerateArray())
                    {
                        var name = a.ValueKind == JsonValueKind.String ? a.GetString() : (a.TryGetProperty("displayName", out var dn) ? dn.GetString() : null);
                        if (!string.IsNullOrWhiteSpace(name)) authors.Add(new ReferenceAuthorInput(name));
                    }
                }
                string? Str(string prop) => item.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;
                results.Add(new RawImportedRecord(
                    title, AcademicSourceType.JournalArticle, authors, year,
                    Str("journal") ?? Str("journalOrConference"), Str("publisher"), Str("volume"), Str("issue"),
                    Str("pages") ?? Str("pageRange"), Str("doi"), Str("isbn"), Str("issn"), Str("url"),
                    Str("abstract"), Str("keywords"), Str("institution"), Str("edition"), Str("accessDate"), []));
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"Could not parse JSON references: {ex.Message}");
        }
        return results;
    }

    private static (string? Family, string? Given) ParseAuthorNameParts(string displayName, string? family, string? given, bool isOrg)
    {
        if (isOrg) return (displayName.Trim(), null);
        if (!string.IsNullOrWhiteSpace(family)) return (family.Trim(), CleanOpt(given));
        var trimmed = displayName.Trim();
        if (trimmed.Contains(','))
        {
            var parts = trimmed.Split(',', 2);
            return (parts[0].Trim(), parts.Length > 1 ? CleanOpt(parts[1]) : null);
        }
        var words = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 1
            ? (words[0], null)
            : (words[^1], string.Join(" ", words[..^1]));
    }

    private static string? CleanOpt(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static string EscapeBib(string s) => s.Replace("{", "\\{").Replace("}", "\\}");
}
