using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Citations;

/// <summary>
/// Orchestrates unified publication identity reconciliation across Workflow A (Metadata-first -> Attach Paper)
/// and Workflow B (Paper-first -> Import/Review Citation Metadata), concurrency-guarded Metadata Review proposals,
/// DOI rejection persistence, and direct original-paper path resolution.
/// </summary>
public sealed partial class ReferenceReconciliationService(
    IDbContextFactory<ScholarDbContext> dbFactory,
    ICurrentUserContext currentUser,
    IAcademicSourceService sourceService,
    IUnifiedReferenceLibraryService referenceLibrary,
    IReferenceMetadataParser metadataParser,
    IBibliographicMetadataExtractor extractor,
    IBibliographicIdentityService identityService,
    IWorkspaceStorageService workspaceStorage,
    TimeProvider timeProvider,
    ILogger<ReferenceReconciliationService> logger,
    IScholarlyMetadataEnrichmentService? enrichmentService = null,
    SkiliteScholar.Application.Abstractions.Caching.IMemoryCacheService? memoryCache = null,
    ReferenceMetadataChanges? metadataChanges = null) : IReferenceReconciliationService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public async Task<CombinedPaperUploadResultDto> UploadPaperWithReconciliationAsync(
        CombinedPaperUploadRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: true, ct).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(request.PaperFilePath) || !File.Exists(request.PaperFilePath))
        {
            return new CombinedPaperUploadResultDto(false, false, null, null, [], "Paper file was not found.", "File does not exist.");
        }

        // 1. Extract intelligent bibliographic metadata from the paper (filtering "Windows" etc., never using CreationDate)
        var extracted = await extractor.ExtractFromFileAsync(request.PaperFilePath, null, ct).ConfigureAwait(false);

        // 2. Parse optional accompanying citation metadata file or inline BibTeX/RIS/EndNote text
        SaveAcademicSourceMetadataRequest? sidecarMeta = null;
        MetadataFieldOrigin sidecarOrigin = MetadataFieldOrigin.ImportedBibTex;
        if (!string.IsNullOrWhiteSpace(request.OptionalCitationMetadataFilePath) && File.Exists(request.OptionalCitationMetadataFilePath))
        {
            var ext = Path.GetExtension(request.OptionalCitationMetadataFilePath).ToLowerInvariant();
            sidecarOrigin = ext switch
            {
                ".ris" => MetadataFieldOrigin.ImportedRis,
                ".enw" or ".xml" => MetadataFieldOrigin.ImportedEndNote,
                _ => MetadataFieldOrigin.ImportedBibTex
            };
            var parsed = await metadataParser.ParseFileAsync(request.OptionalCitationMetadataFilePath, ct).ConfigureAwait(false);
            sidecarMeta = parsed.Candidates.FirstOrDefault()?.Metadata;
        }
        else if (!string.IsNullOrWhiteSpace(request.OptionalInlineCitationMetadataText))
        {
            sidecarMeta = await ParseInlineCitationMetadataAsync(request.OptionalInlineCitationMetadataText, ".bib", ct).ConfigureAwait(false);
        }

        var proposedTitle = sidecarMeta?.Title ?? extracted.Title ?? Path.GetFileNameWithoutExtension(request.PaperFilePath);
        var proposedAuthors = sidecarMeta is { Authors.Count: > 0 }
            ? sidecarMeta.Authors.Select(a => a.DisplayName).ToList()
            : extracted.Authors.Select(a => a.DisplayName).ToList();
        var proposedYear = sidecarMeta?.PublicationYear ?? extracted.PublicationYear;
        var proposedDoi = AcademicSource.NormalizeDoi(request.OptionalDoiOverride ?? sidecarMeta?.Doi ?? extracted.DoiCandidates.FirstOrDefault(d => d.IsEligibleForAutoProposal)?.NormalizedDoi);
        var proposedVenue = sidecarMeta?.JournalOrConference ?? extracted.JournalOrConference;
        var proposedPublisher = sidecarMeta?.Publisher ?? extracted.Publisher;
        var proposedType = sidecarMeta?.SourceType ?? AcademicSourceType.JournalArticle;

        // 3. Explicit target reference -> Attach directly (Workflow A confirmed)
        if (request.ExplicitTargetReferenceId.HasValue)
        {
            var attached = await AttachPaperToExistingReferenceAsync(
                request.WorkspaceId, request.ExplicitTargetReferenceId.Value, request.PaperFilePath, ct).ConfigureAwait(false);
            return new CombinedPaperUploadResultDto(true, false, attached.Id, extracted, [],
                $"Attached paper to existing reference \"{attached.Title}\" while preserving confirmed bibliographic metadata.");
        }

        // 4. Search existing active workspace references for publication identity candidates
        var existingRefs = await referenceLibrary.ListForWorkspaceAsync(request.WorkspaceId, cancellationToken: ct).ConfigureAwait(false);
        var candidates = new List<ReconciliationCandidateDto>();
        foreach (var existing in existingRefs)
        {
            var cmp = identityService.Compare(
                existing.Title, existing.Authors.Select(a => a.DisplayName).ToList(), existing.PublicationYear, existing.Doi, existing.JournalOrConference, existing.Publisher, existing.SourceType,
                proposedTitle, proposedAuthors, proposedYear, proposedDoi, proposedVenue, proposedPublisher, proposedType);

            if (cmp.Relationship != PublicationIdentityRelationship.DifferentPublication)
            {
                candidates.Add(new ReconciliationCandidateDto(
                    existing.Id, existing.Title, existing.AuthorsDisplay, existing.PublicationYear, existing.Doi,
                    existing.HasAttachedDocument, CitationReadinessStatus.NeedsReview, cmp));
            }
        }

        // If any candidate match exists (including metadata-only references!), require researcher confirmation
        // unless it's an unambiguous SamePublication match to a metadata-only reference with matching DOI/author+year
        var exactAutoAttach = candidates.FirstOrDefault(c =>
            c.Comparison.Relationship == PublicationIdentityRelationship.SamePublication &&
            !c.Comparison.RequiresResearcherConfirmation &&
            !c.ExistingHasAttachedPaper);

        if (exactAutoAttach is not null && candidates.Count == 1)
        {
            var attached = await AttachPaperToExistingReferenceAsync(
                request.WorkspaceId, exactAutoAttach.ExistingReferenceId, request.PaperFilePath, ct).ConfigureAwait(false);
            return new CombinedPaperUploadResultDto(true, false, attached.Id, extracted, candidates,
                $"Matched existing metadata-only reference \"{attached.Title}\" and attached paper without duplicating the record.");
        }

        if (candidates.Count > 0)
        {
            return new CombinedPaperUploadResultDto(
                Succeeded: false,
                RequiresReconciliationConfirmation: true,
                ReconciledReferenceId: null,
                ExtractedMetadata: extracted,
                CandidateMatches: candidates.OrderByDescending(c => c.Comparison.TitleSimilarity).ToList(),
                SummaryMessage: $"Found {candidates.Count} existing reference(s) that may match \"{proposedTitle}\". Confirm whether to attach to an existing reference or import as a new publication.");
        }

        // 5. No matching existing reference -> Import as new canonical source and enrich with clean extracted + sidecar metadata
        var importResults = await sourceService.ImportFilesAsync(request.WorkspaceId, [request.PaperFilePath], false, null, ct).ConfigureAwait(false);
        var first = importResults.FirstOrDefault();
        if (first is null || !first.Succeeded || !first.AcademicSourceId.HasValue)
        {
            return new CombinedPaperUploadResultDto(false, false, null, extracted, [], first?.ErrorMessage ?? "Import failed.", first?.ErrorMessage);
        }

        // Update newly created source with clean extracted + optional sidecar metadata (filtering contaminated authors!)
        await ApplyInitialCleanMetadataAsync(
            request.WorkspaceId, first.AcademicSourceId.Value, extracted, sidecarMeta, sidecarOrigin,
            request.OptionalDoiOverride, request.OptionalUrlOverride, ct).ConfigureAwait(false);

        return new CombinedPaperUploadResultDto(true, false, first.AcademicSourceId.Value, extracted, [],
            $"Imported \"{proposedTitle}\" with clean bibliographic metadata.");
    }

    public async Task<WorkspaceReferenceDto> AttachPaperToExistingReferenceAsync(
        Guid workspaceId,
        Guid targetReferenceId,
        string paperFilePath,
        CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, ct).ConfigureAwait(false);
        // Reuse AcademicSourceService.ReplaceSourceFileAsync which attaches/replaces the file, extracts text,
        // generates chunks, and preserves the canonical AcademicSource Id and its stronger metadata!
        await sourceService.AttachOrReplaceDocumentAsync(workspaceId, targetReferenceId, paperFilePath, "Attached via Reference Reconciliation", ct).ConfigureAwait(false);
        return await referenceLibrary.GetByIdAsync(workspaceId, targetReferenceId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Target reference could not be reloaded after attaching paper.");
    }

    public async Task<MetadataReviewProposalDto> BuildRescanReviewProposalAsync(
        Guid workspaceId,
        Guid referenceId,
        CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var src = await db.AcademicSources.AsNoTracking()
            .Include(s => s.Authors)
            .Include(s => s.Attachments)
            .FirstOrDefaultAsync(s => s.WorkspaceId == workspaceId && s.Id == referenceId, ct)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Reference was not found.");

        var fullPath = await ResolveOriginalPaperFullPathAsync(workspaceId, referenceId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("No original paper file is attached to this reference.");

        var rejectedDois = DeserializeRejectedDois(src.RejectedDoisJson);
        var extracted = await extractor.ExtractFromFileAsync(fullPath, rejectedDois, ct).ConfigureAwait(false);
        var eligibleDoi = extracted.DoiCandidates.FirstOrDefault(d => d.IsEligibleForAutoProposal)?.NormalizedDoi;

        return BuildProposalFromCandidate(
            src, "PDF / Document Front-Matter Re-Scan",
            extracted.Title, extracted.TitleOrigin,
            extracted.Authors, extracted.AuthorsOrigin,
            extracted.PublicationYear, extracted.YearOrigin,
            extracted.JournalOrConference, extracted.Publisher, extracted.Volume, extracted.Issue, extracted.PageRange,
            eligibleDoi, null, extracted.Abstract, extracted.DoiCandidates, rejectedDois,
            extracted.Isbn, extracted.Issn, MetadataFieldOrigin.ExtractedFrontMatter);
    }

    public async Task<MetadataReviewProposalDto> BuildPublisherUrlReviewProposalAsync(
        Guid workspaceId,
        Guid referenceId,
        string publisherUrl,
        CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, ct).ConfigureAwait(false);
        if (enrichmentService is null)
        {
            throw new InvalidOperationException("Scholarly metadata enrichment service is not configured.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var src = await db.AcademicSources.AsNoTracking()
            .Include(s => s.Authors)
            .FirstOrDefaultAsync(s => s.WorkspaceId == workspaceId && s.Id == referenceId, ct)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Reference was not found.");

        var candidate = await enrichmentService.FetchFromPublisherUrlAsync(publisherUrl, ct).ConfigureAwait(false);
        var rejectedDois = DeserializeRejectedDois(src.RejectedDoisJson);
        if (candidate is null)
        {
            // Fallback: propose only the URL itself without mutating other fields
            return BuildProposalFromCandidate(
                src, "Publisher / Repository URL",
                null, MetadataFieldOrigin.UnverifiedInference,
                [], MetadataFieldOrigin.UnverifiedInference,
                null, MetadataFieldOrigin.UnverifiedInference,
                null, null, null, null, null,
                null, publisherUrl.Trim(), null, [], rejectedDois,
                null, null, MetadataFieldOrigin.UnverifiedInference);
        }

        var doi = AcademicSource.NormalizeDoi(candidate.Doi);
        if (!string.IsNullOrWhiteSpace(doi) && rejectedDois.Contains(doi, StringComparer.OrdinalIgnoreCase))
        {
            doi = null;
        }

        return BuildProposalFromCandidate(
            src, $"Publisher Page ({candidate.ProviderName})",
            candidate.Title, MetadataFieldOrigin.ScholarlyProvider,
            candidate.Authors, MetadataFieldOrigin.ScholarlyProvider,
            candidate.PublicationYear, MetadataFieldOrigin.ScholarlyProvider,
            candidate.JournalOrConference, candidate.Publisher, candidate.Volume, candidate.Issue, candidate.PageRange,
            doi, candidate.Url ?? publisherUrl.Trim(), candidate.Abstract, [], rejectedDois,
            candidate.Isbn, candidate.Issn, MetadataFieldOrigin.ScholarlyProvider, candidate.ArticleNumber);
    }

    public async Task<MetadataReviewProposalDto> BuildScholarlyCandidateReviewProposalAsync(
        Guid workspaceId,
        Guid referenceId,
        ScholarlyMetadataCandidateDto candidate,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var src = await db.AcademicSources.AsNoTracking()
            .Include(s => s.Authors)
            .FirstOrDefaultAsync(s => s.WorkspaceId == workspaceId && s.Id == referenceId, ct)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Reference was not found.");

        var rejectedDois = DeserializeRejectedDois(src.RejectedDoisJson);
        var doi = AcademicSource.NormalizeDoi(candidate.Doi);
        if (!string.IsNullOrWhiteSpace(doi) && rejectedDois.Contains(doi, StringComparer.OrdinalIgnoreCase))
        {
            doi = null;
        }

        return BuildProposalFromCandidate(
            src, $"{candidate.ProviderName} Lookup",
            candidate.Title, MetadataFieldOrigin.ScholarlyProvider,
            candidate.Authors, MetadataFieldOrigin.ScholarlyProvider,
            candidate.PublicationYear, MetadataFieldOrigin.ScholarlyProvider,
            candidate.JournalOrConference, candidate.Publisher, candidate.Volume, candidate.Issue, candidate.PageRange,
            doi, candidate.Url, candidate.Abstract, [], rejectedDois,
            candidate.Isbn, candidate.Issn, MetadataFieldOrigin.ScholarlyProvider, candidate.ArticleNumber);
    }

    public async Task<MetadataReviewProposalDto> BuildCitationImportReviewProposalAsync(
        Guid workspaceId,
        Guid referenceId,
        string rawCitationText,
        string sourceLabel,
        MetadataFieldOrigin importOrigin,
        CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var src = await db.AcademicSources.AsNoTracking()
            .Include(s => s.Authors)
            .FirstOrDefaultAsync(s => s.WorkspaceId == workspaceId && s.Id == referenceId, ct)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Reference was not found.");

        var ext = Path.GetExtension(sourceLabel);
        if (string.IsNullOrWhiteSpace(ext)) ext = ".bib";
        var rec = await ParseInlineCitationMetadataAsync(rawCitationText, ext, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("No valid BibTeX, RIS, or EndNote citation record was found.");

        var authors = rec.Authors.Select(a =>
            new ReferenceAuthorInput(a.DisplayName, a.FamilyName, a.GivenName, a.IsOrganization, a.IsEditor)).ToList();

        var rejectedDois = DeserializeRejectedDois(src.RejectedDoisJson);
        var doi = AcademicSource.NormalizeDoi(rec.Doi);
        if (!string.IsNullOrWhiteSpace(doi) && rejectedDois.Contains(doi, StringComparer.OrdinalIgnoreCase))
        {
            doi = null; // Never silently restore a rejected DOI
        }

        return BuildProposalFromCandidate(
            src, sourceLabel,
            rec.Title, importOrigin,
            authors, importOrigin,
            rec.PublicationYear, importOrigin,
            rec.JournalOrConference, rec.Publisher, rec.Volume, rec.Issue, rec.PageRange,
            doi, rec.Url, rec.Abstract, [], rejectedDois,
            rec.Isbn, rec.Issn, importOrigin, rec.ArticleNumber);
    }

    public Task<ReferenceImportPreviewResult> ParseCitationFileForSelectedReferenceAsync(
        string filePath,
        CancellationToken ct = default) =>
        metadataParser.ParseFileAsync(filePath, ct);

    public async Task<MetadataReviewProposalDto> BuildCitationImportReviewProposalForCandidateAsync(
        Guid workspaceId,
        Guid referenceId,
        ParsedReferenceCandidate candidate,
        string sourceLabel,
        MetadataFieldOrigin importOrigin,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var src = await db.AcademicSources.AsNoTracking()
            .Include(s => s.Authors)
            .FirstOrDefaultAsync(s => s.WorkspaceId == workspaceId && s.Id == referenceId, ct)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Reference was not found.");

        var rec = candidate.Metadata;
        var authors = rec.Authors.Select(a =>
            new ReferenceAuthorInput(a.DisplayName, a.FamilyName, a.GivenName, a.IsOrganization, a.IsEditor)).ToList();

        var rejectedDois = DeserializeRejectedDois(src.RejectedDoisJson);
        var doi = AcademicSource.NormalizeDoi(rec.Doi);
        if (!string.IsNullOrWhiteSpace(doi) && rejectedDois.Contains(doi, StringComparer.OrdinalIgnoreCase))
        {
            doi = null; // Never silently restore a rejected DOI
        }

        return BuildProposalFromCandidate(
            src, sourceLabel,
            rec.Title, importOrigin,
            authors, importOrigin,
            rec.PublicationYear, importOrigin,
            rec.JournalOrConference, rec.Publisher, rec.Volume, rec.Issue, rec.PageRange,
            doi, rec.Url, rec.Abstract, [], rejectedDois,
            rec.Isbn, rec.Issn, importOrigin, rec.ArticleNumber);
    }

    public async Task<WorkspaceReferenceDto> ApplyMetadataReviewAsync(
        ApplyMetadataReviewRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: true, ct).ConfigureAwait(false);
        var researcherId = currentUser.ResearcherId!.Value;
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var src = await db.AcademicSources
            .Include(s => s.Authors)
            .FirstOrDefaultAsync(s => s.WorkspaceId == request.WorkspaceId && s.Id == request.ReferenceId, ct)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Reference was not found.");

        var selected = new Dictionary<string, string?>(request.SelectedFieldValues, StringComparer.OrdinalIgnoreCase);
        if (request.ProposedAuthors is not null) selected.Remove("authors");
        ValidateSelectedFields(selected);
        request = request with { SelectedFieldValues = selected };
        var replay = await FindAppliedOperationAsync(db, request, ct).ConfigureAwait(false);
        if (replay) return await ReloadReferenceAsync(request.WorkspaceId, request.ReferenceId, ct).ConfigureAwait(false);
        ValidateEvidenceTarget(src, request.EvidenceIdentity);
        var before = CaptureMetadata(src);

        // Concurrency version check — reject stale or replayed proposals!
        if (src.ConcurrencyVersion != request.ExpectedConcurrencyVersion)
        {
            throw new InvalidOperationException(
                $"Stale metadata proposal rejected (expected version {request.ExpectedConcurrencyVersion}, current version {src.ConcurrencyVersion}). Refresh and review again.");
        }

        var origins = DeserializeOrigins(src.FieldProvenanceJson);
        var effectiveOrigin = request.MarkAsResearcherConfirmed ? MetadataFieldOrigin.ResearcherConfirmed : request.AppliedOrigin;

        bool CanApply(string field, bool currentIsEmpty)
        {
            if (currentIsEmpty || request.AllowReplaceProtectedMetadata) return true;
            var curOrigin = origins.GetValueOrDefault(field, MetadataFieldOrigin.UnverifiedInference);
            return curOrigin != MetadataFieldOrigin.ResearcherConfirmed
                && identityService.GetOriginRank(request.AppliedOrigin) >= identityService.GetOriginRank(curOrigin);
        }

        void TrySet(string field, string? currentVal, Action<string?> setter)
        {
            if (!request.SelectedFieldValues.TryGetValue(field, out var val)) return;
            if (!string.Equals(currentVal?.Trim(), val?.Trim(), StringComparison.Ordinal)
                && !CanApply(field, string.IsNullOrWhiteSpace(currentVal)))
                throw new InvalidOperationException("Selected metadata is protected. Explicitly allow replacement before applying changes.");
            setter(string.IsNullOrWhiteSpace(val) ? null : val.Trim());
            origins[field] = effectiveOrigin;
        }

        TrySet("title", src.Title, v => { if (!string.IsNullOrWhiteSpace(v)) { src.Title = v; src.NormalizedTitle = AcademicSource.NormalizeTitle(v); } });
        TrySet("year", src.PublicationYear?.ToString(), v => { src.PublicationYear = int.TryParse(v, out var y) ? y : null; });
        TrySet("journalOrConference", src.JournalOrConference, v => src.JournalOrConference = v);
        TrySet("publisher", src.Publisher, v => src.Publisher = v);
        TrySet("volume", src.Volume, v => src.Volume = v);
        TrySet("issue", src.Issue, v => src.Issue = v);
        TrySet("pageRange", src.PageRange, v => src.PageRange = v);
        TrySet("articleNumber", src.ArticleNumber, v => src.ArticleNumber = v);
        TrySet("doi", src.Doi, v =>
        {
            var previousDoi = AcademicSource.NormalizeDoi(src.Doi);
            var nextDoi = AcademicSource.NormalizeDoi(v);
            var rejected = DeserializeRejectedDois(src.RejectedDoisJson);
            if (previousDoi is not null && previousDoi != nextDoi && !rejected.Contains(previousDoi, StringComparer.OrdinalIgnoreCase))
                rejected.Add(previousDoi);
            if (nextDoi is not null) rejected.RemoveAll(item => item.Equals(nextDoi, StringComparison.OrdinalIgnoreCase));
            src.RejectedDoisJson = JsonSerializer.Serialize(rejected, JsonOpts);
            src.Doi = v; src.NormalizedDoi = nextDoi;
        });
        TrySet("isbn", src.Isbn, v => { src.Isbn = v; src.NormalizedIsbn = AcademicSource.NormalizeIsbn(v); });
        TrySet("issn", src.Issn, v => src.Issn = v);
        TrySet("url", src.Url, v => src.Url = v);
        TrySet("abstract", src.Abstract, v => src.Abstract = v);
        TrySet("edition", src.Edition, v => src.Edition = v);
        TrySet("sourceType", src.SourceType.ToString(), v => src.SourceType = Enum.Parse<AcademicSourceType>(v!));
        TrySet("publicationDate", src.PublicationDate, v => src.PublicationDate = v);
        TrySet("keywords", src.Keywords, v => src.Keywords = v);
        TrySet("language", src.Language, v => src.Language = v);
        TrySet("institution", src.Institution, v => src.Institution = v);
        TrySet("accessDate", src.AccessDate, v => src.AccessDate = v);
        TrySet("citationKey", src.CitationKey, v => src.CitationKey = v);

        if (request.ProposedAuthors is { } suppliedAuthors
            && JsonSerializer.Serialize(suppliedAuthors, JsonOpts) != before["authors"]
            && !CanApply("authors", src.Authors.Count == 0))
            throw new InvalidOperationException("The author list is protected. Explicitly allow replacement before applying changes.");
        if (request.ProposedAuthors is { } proposedAuthors)
        {
            db.AcademicAuthors.RemoveRange(src.Authors);
            src.Authors.Clear();
            for (var i = 0; i < request.ProposedAuthors.Count; i++)
            {
                var a = request.ProposedAuthors[i];
                var newAuthor = new AcademicAuthor
                {
                    Id = Guid.NewGuid(),
                    AcademicSourceId = src.Id,
                    DisplayName = a.DisplayName,
                    FamilyName = a.FamilyName,
                    GivenName = a.GivenName,
                    IsOrganization = a.IsOrganization,
                    IsEditor = a.IsEditor,
                    DisplayOrder = i
                };
                // Add to the navigation first: EF relationship fixup must not duplicate the audit snapshot's author list.
                src.Authors.Add(newAuthor);
                db.AcademicAuthors.Add(newAuthor);
            }
            origins["authors"] = effectiveOrigin;
        }

        await ValidateAppliedIdentityAsync(db, src, request.EvidenceIdentity, ct).ConfigureAwait(false);
        var after = CaptureMetadata(src);
        var fields = after.Keys.Where(key => before[key] != after[key]).ToArray();
        if (fields.Length == 0 && src.FieldProvenanceJson == JsonSerializer.Serialize(origins, JsonOpts))
            return await ReloadReferenceAsync(request.WorkspaceId, request.ReferenceId, ct).ConfigureAwait(false);

        // Reassess citation readiness without touching document chunks or RAG embeddings!
        var authorInputs = src.Authors.OrderBy(a => a.DisplayOrder)
            .Select(a => new ReferenceAuthorInput(a.DisplayName, a.FamilyName, a.GivenName, a.IsOrganization, a.IsEditor)).ToList();
        var assessment = identityService.AssessQuality(
            src.Title, authorInputs, src.PublicationYear, src.JournalOrConference, src.Publisher, src.Doi, src.Url, src.PageRange, src.SourceType, origins);

        src.CitationReadinessStatus = assessment.Status;
        src.FieldProvenanceJson = JsonSerializer.Serialize(origins, JsonOpts);
        src.ConcurrencyVersion++;
        src.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;

        db.ReferenceMetadataRevisions.Add(new ReferenceMetadataRevision
        {
            Id = Guid.NewGuid(), ReferenceId = src.Id, WorkspaceId = request.WorkspaceId,
            ResearcherId = researcherId, Revision = src.ConcurrencyVersion,
            OperationId = request.OperationId, RequestJson = CanonicalRequest(request),
            BeforeJson = JsonSerializer.Serialize(before, JsonOpts), AfterJson = JsonSerializer.Serialize(after, JsonOpts),
            Origin = effectiveOrigin.ToString(), EvidenceProvider = request.EvidenceProvider,
            RollbackOfRevisionId = request.RollbackOfRevisionId, CreatedUtc = src.UpdatedUtc
        });
        try { await db.SaveChangesAsync(ct).ConfigureAwait(false); }
        catch (DbUpdateException)
        {
            await using var fresh = await dbFactory.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false);
            if (await FindAppliedOperationAsync(fresh, request, CancellationToken.None).ConfigureAwait(false))
                return await ReloadReferenceAsync(request.WorkspaceId, request.ReferenceId, CancellationToken.None).ConfigureAwait(false);
            throw new InvalidOperationException("The reference changed while saving. Reload it and review the correction again.");
        }
        // A committed save is durable even if a subsequent refresh fails or cancellation arrives.
        var pending = false;
        try { memoryCache?.InvalidateReferenceMetadata(request.WorkspaceId, request.ReferenceId); }
        catch (Exception ex) { pending = true; logger.LogWarning(ex, "Reference metadata cache refresh failed for {ReferenceId}", src.Id); }
        if (metadataChanges?.Publish(new(researcherId, request.WorkspaceId, src.Id,
                src.ConcurrencyVersion, fields)) == false) pending = true;
        try
        {
            return (await ReloadReferenceAsync(request.WorkspaceId, request.ReferenceId, CancellationToken.None).ConfigureAwait(false))
                with { MetadataRefreshPending = pending };
        }
        catch (Exception ex) { throw new ReferenceMetadataSavedRefreshException(src.Id, src.ConcurrencyVersion, ex); }
    }

    public Task<WorkspaceReferenceDto> RemoveOrReplaceDoiAsync(
        Guid workspaceId, Guid referenceId, int expectedConcurrencyVersion, string? replacementDoi,
        CancellationToken ct = default) =>
        ApplyMetadataReviewAsync(new(workspaceId, referenceId, expectedConcurrencyVersion,
            new Dictionary<string, string?> { ["doi"] = replacementDoi }, null,
            MetadataFieldOrigin.ResearcherConfirmed, true, true, EvidenceProvider: "Researcher DOI review"), ct);

    public async Task<string?> ResolveOriginalPaperFullPathAsync(Guid workspaceId, Guid referenceId, CancellationToken ct = default)
    {
        var researcherId = await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var att = await db.SourceAttachments
            .AsNoTracking()
            .Where(a => a.AcademicSourceId == referenceId)
            .OrderByDescending(a => a.IsCurrent)
            .ThenByDescending(a => a.UploadedUtc)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);

        if (att is null || string.IsNullOrWhiteSpace(att.StoredFileName)) return null;

        var path = Path.Combine(workspaceStorage.GetWorkspaceRootPath(researcherId, workspaceId), "Sources", referenceId.ToString("D"), att.StoredFileName);
        return File.Exists(path) ? path : null;
    }

    // ─── Helpers ──────────────────────────────────────────────────────────────

    private async Task ApplyInitialCleanMetadataAsync(
        Guid workspaceId,
        Guid sourceId,
        ExtractedBibliographicMetadataDto extracted,
        SaveAcademicSourceMetadataRequest? sidecar,
        MetadataFieldOrigin sidecarOrigin,
        string? doiOverride,
        string? urlOverride,
        CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var src = await db.AcademicSources.Include(s => s.Authors)
            .FirstOrDefaultAsync(s => s.WorkspaceId == workspaceId && s.Id == sourceId, ct)
            .ConfigureAwait(false);
        if (src is null) return;

        var origins = DeserializeOrigins(src.FieldProvenanceJson);

        if (!string.IsNullOrWhiteSpace(sidecar?.Title))
        {
            src.Title = sidecar.Title.Trim();
            src.NormalizedTitle = AcademicSource.NormalizeTitle(src.Title);
            origins["title"] = sidecarOrigin;
        }
        else if (!string.IsNullOrWhiteSpace(extracted.Title))
        {
            src.Title = extracted.Title.Trim();
            src.NormalizedTitle = AcademicSource.NormalizeTitle(src.Title);
            origins["title"] = extracted.TitleOrigin;
        }

        // Replace any contaminated authors (like "Windows") from initial file import
        var targetAuthors = sidecar is { Authors.Count: > 0 }
            ? sidecar.Authors.Select(a => new ReferenceAuthorInput(a.DisplayName, a.FamilyName, a.GivenName, a.IsOrganization, IsEditor: false)).ToList()
            : extracted.Authors.ToList();

        var hasContaminatedExisting = src.Authors.Any(a => extractor.IsSuspiciousAuthorValue(a.DisplayName));
        if (targetAuthors.Count > 0 || hasContaminatedExisting)
        {
            db.AcademicAuthors.RemoveRange(src.Authors);
            src.Authors.Clear();
            for (var i = 0; i < targetAuthors.Count; i++)
            {
                var newAuthor = new AcademicAuthor
                {
                    Id = Guid.NewGuid(), AcademicSourceId = src.Id,
                    DisplayName = targetAuthors[i].DisplayName, FamilyName = targetAuthors[i].FamilyName,
                    GivenName = targetAuthors[i].GivenName, IsOrganization = targetAuthors[i].IsOrganization,
                    IsEditor = targetAuthors[i].IsEditor, DisplayOrder = i
                };
                // Add to the navigation first: EF relationship fixup must not duplicate the audit snapshot's author list.
                src.Authors.Add(newAuthor);
                db.AcademicAuthors.Add(newAuthor);
            }
            if (targetAuthors.Count > 0)
            {
                origins["authors"] = sidecar is { Authors.Count: > 0 } ? sidecarOrigin : extracted.AuthorsOrigin;
            }
        }

        // Never leave PDF CreationDate as PublicationYear when neither sidecar nor front matter had a publication year
        src.PublicationYear = sidecar?.PublicationYear ?? extracted.PublicationYear;
        if (src.PublicationYear.HasValue)
        {
            origins["year"] = sidecar?.PublicationYear is not null ? sidecarOrigin : extracted.YearOrigin;
        }

        src.JournalOrConference = sidecar?.JournalOrConference ?? extracted.JournalOrConference ?? src.JournalOrConference;
        src.Publisher = sidecar?.Publisher ?? extracted.Publisher ?? src.Publisher;
        src.Volume = sidecar?.Volume ?? extracted.Volume ?? src.Volume;
        src.Issue = sidecar?.Issue ?? extracted.Issue ?? src.Issue;
        src.PageRange = sidecar?.PageRange ?? extracted.PageRange ?? src.PageRange;
        src.Isbn = sidecar?.Isbn ?? extracted.Isbn ?? src.Isbn;
        src.NormalizedIsbn = AcademicSource.NormalizeIsbn(src.Isbn);
        src.Issn = sidecar?.Issn ?? extracted.Issn ?? src.Issn;
        src.Abstract = sidecar?.Abstract ?? extracted.Abstract ?? src.Abstract;
        src.Url = urlOverride ?? sidecar?.Url ?? src.Url;

        var chosenDoi = doiOverride ?? sidecar?.Doi ?? extracted.DoiCandidates.FirstOrDefault(d => d.IsEligibleForAutoProposal)?.NormalizedDoi;
        if (!string.IsNullOrWhiteSpace(chosenDoi))
        {
            src.Doi = chosenDoi;
            src.NormalizedDoi = AcademicSource.NormalizeDoi(chosenDoi);
            origins["doi"] = doiOverride is not null ? MetadataFieldOrigin.ResearcherConfirmed : sidecar?.Doi is not null ? sidecarOrigin : MetadataFieldOrigin.ExtractedFrontMatter;
        }

        var assessment = identityService.AssessQuality(
            src.Title, targetAuthors, src.PublicationYear, src.JournalOrConference, src.Publisher, src.Doi, src.Url, src.PageRange, src.SourceType, origins);
        src.CitationReadinessStatus = assessment.Status;
        src.FieldProvenanceJson = JsonSerializer.Serialize(origins, JsonOpts);
        src.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private MetadataReviewProposalDto BuildProposalFromCandidate(
        AcademicSource src,
        string sourceLabel,
        string? propTitle, MetadataFieldOrigin propTitleOrigin,
        IReadOnlyList<ReferenceAuthorInput> propAuthors, MetadataFieldOrigin propAuthorsOrigin,
        int? propYear, MetadataFieldOrigin propYearOrigin,
        string? propVenue, string? propPublisher, string? propVol, string? propIssue, string? propPages,
        string? propDoi, string? propUrl, string? propAbstract,
        IReadOnlyList<DoiCandidateDto> doiCandidates,
        IReadOnlyList<string> rejectedDois,
        string? propIsbn = null,
        string? propIssn = null,
        MetadataFieldOrigin? otherFieldsOrigin = null,
        string? propArticleNumber = null)
    {
        var curOrigins = DeserializeOrigins(src.FieldProvenanceJson);
        var curAuthors = src.Authors.OrderBy(a => a.DisplayOrder)
            .Select(a => new ReferenceAuthorInput(a.DisplayName, a.FamilyName, a.GivenName, a.IsOrganization, a.IsEditor)).ToList();

        var cmp = identityService.Compare(
            src.Title, curAuthors.Select(a => a.DisplayName).ToList(), src.PublicationYear, src.Doi, src.JournalOrConference, src.Publisher, src.SourceType,
            propTitle, propAuthors.Select(a => a.DisplayName).ToList(), propYear, propDoi, propVenue, propPublisher, src.SourceType);

        var curAssessment = identityService.AssessQuality(src.Title, curAuthors, src.PublicationYear, src.JournalOrConference, src.Publisher, src.Doi, src.Url, src.PageRange, src.SourceType, curOrigins);
        var propOrigins = new Dictionary<string, MetadataFieldOrigin>(StringComparer.OrdinalIgnoreCase)
        {
            ["title"] = propTitleOrigin,
            ["authors"] = propAuthorsOrigin,
            ["year"] = propYearOrigin
        };
        var propAssessment = identityService.AssessQuality(propTitle, propAuthors, propYear, propVenue, propPublisher, propDoi, propUrl, propPages, src.SourceType, propOrigins);

        var fieldOrigin = otherFieldsOrigin ?? propTitleOrigin;
        var diffs = new List<MetadataFieldDiffDto>();
        void AddDiff(string key, string label, string? curVal, string? propVal, MetadataFieldOrigin propOrig)
        {
            if (string.IsNullOrWhiteSpace(propVal)) return;
            var curOrig = curOrigins.GetValueOrDefault(key, MetadataFieldOrigin.UnverifiedInference);
            var isProtected = !string.IsNullOrWhiteSpace(curVal) && identityService.GetOriginRank(curOrig) > identityService.GetOriginRank(propOrig);
            var isConflicting = !string.IsNullOrWhiteSpace(curVal) && !string.Equals(curVal.Trim(), propVal.Trim(), StringComparison.OrdinalIgnoreCase);
            var recommend = !isProtected && (string.IsNullOrWhiteSpace(curVal) || identityService.GetOriginRank(propOrig) > identityService.GetOriginRank(curOrig));
            diffs.Add(new MetadataFieldDiffDto(key, label, curVal, curOrig, propVal, propOrig, isProtected, isConflicting, recommend));
        }

        AddDiff("title", "Title", src.Title, propTitle, propTitleOrigin);
        AddDiff("authors", "Authors", string.Join(", ", curAuthors.Select(a => a.DisplayName)), string.Join(", ", propAuthors.Select(a => a.DisplayName)), propAuthorsOrigin);
        AddDiff("year", "Publication Year", src.PublicationYear?.ToString(), propYear?.ToString(), propYearOrigin);
        AddDiff("journalOrConference", "Journal / Venue", src.JournalOrConference, propVenue, fieldOrigin);
        AddDiff("publisher", "Publisher", src.Publisher, propPublisher, fieldOrigin);
        AddDiff("volume", "Volume", src.Volume, propVol, fieldOrigin);
        AddDiff("issue", "Issue", src.Issue, propIssue, fieldOrigin);
        AddDiff("pageRange", "Page Range", src.PageRange, propPages, fieldOrigin);
        AddDiff("articleNumber", "Article number", src.ArticleNumber, propArticleNumber, fieldOrigin);
        AddDiff("doi", "DOI", src.Doi, propDoi, fieldOrigin);
        AddDiff("isbn", "ISBN", src.Isbn, propIsbn, fieldOrigin);
        AddDiff("issn", "ISSN", src.Issn, propIssn, fieldOrigin);
        AddDiff("url", "URL", src.Url, propUrl, fieldOrigin);
        AddDiff("abstract", "Abstract", src.Abstract, propAbstract, fieldOrigin);

        return new MetadataReviewProposalDto(
            Guid.NewGuid(), src.WorkspaceId, src.Id, src.ConcurrencyVersion, sourceLabel,
            cmp, curAssessment, propAssessment, diffs, doiCandidates, rejectedDois, timeProvider.GetUtcNow(),
            ProposedAuthors: propAuthors.Count > 0 ? propAuthors : null);
    }

    private async Task<SaveAcademicSourceMetadataRequest?> ParseInlineCitationMetadataAsync(string rawText, string sourceLabel, CancellationToken ct)
    {
        var parsed = await metadataParser.ParseTextAsync(rawText, sourceLabel, ct).ConfigureAwait(false);
        return parsed.Candidates.FirstOrDefault()?.Metadata;
    }

    internal static Dictionary<string, MetadataFieldOrigin> DeserializeOrigins(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new(StringComparer.OrdinalIgnoreCase);
        try { return JsonSerializer.Deserialize<Dictionary<string, MetadataFieldOrigin>>(json, JsonOpts) ?? new(StringComparer.OrdinalIgnoreCase); }
        catch { return new(StringComparer.OrdinalIgnoreCase); }
    }

    internal static List<string> DeserializeRejectedDois(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<string>>(json, JsonOpts) ?? []; }
        catch { return []; }
    }

    private async Task<Guid> AuthorizeWorkspaceAsync(Guid workspaceId, bool requireWritable, CancellationToken ct)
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
        return currentUser.ResearcherId.Value;
    }
}
