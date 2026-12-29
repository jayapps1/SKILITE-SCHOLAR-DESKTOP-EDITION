using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Citations;

public sealed partial class ReferenceReconciliationService
{
    internal static Dictionary<string, string?> CaptureMetadata(AcademicSource source) => new(StringComparer.OrdinalIgnoreCase)
    {
        ["title"] = source.Title, ["year"] = source.PublicationYear?.ToString(CultureInfo.InvariantCulture),
        ["journalOrConference"] = source.JournalOrConference, ["publisher"] = source.Publisher,
        ["volume"] = source.Volume, ["issue"] = source.Issue, ["pageRange"] = source.PageRange,
        ["articleNumber"] = source.ArticleNumber, ["doi"] = source.Doi, ["isbn"] = source.Isbn, ["issn"] = source.Issn, ["url"] = source.Url,
        ["abstract"] = source.Abstract, ["edition"] = source.Edition, ["sourceType"] = source.SourceType.ToString(),
        ["publicationDate"] = source.PublicationDate, ["keywords"] = source.Keywords, ["language"] = source.Language,
        ["institution"] = source.Institution, ["accessDate"] = source.AccessDate, ["citationKey"] = source.CitationKey,
        ["authors"] = JsonSerializer.Serialize(source.Authors.OrderBy(a => a.DisplayOrder)
            .Select(a => new ReferenceAuthorInput(a.DisplayName, a.FamilyName, a.GivenName, a.IsOrganization, a.IsEditor)).ToArray(), JsonOpts)
    };

    private static void ValidateSelectedFields(IReadOnlyDictionary<string, string?> fields)
    {
        var limits = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["title"] = 500, ["year"] = 4, ["journalOrConference"] = 250, ["publisher"] = 250,
            ["volume"] = 60, ["issue"] = 60, ["pageRange"] = 80, ["doi"] = 200,
            ["isbn"] = 60, ["issn"] = 60, ["url"] = 1000, ["abstract"] = 12000,
            ["articleNumber"] = 80, ["edition"] = 80, ["sourceType"] = 40, ["publicationDate"] = 60, ["keywords"] = 1000,
            ["language"] = 80, ["institution"] = 250, ["accessDate"] = 60, ["citationKey"] = 80
        };
        foreach (var (field, value) in fields)
        {
            if (!limits.TryGetValue(field, out var limit)) throw new ArgumentException("An unsupported metadata field was selected.");
            if (field.Equals("sourceType", StringComparison.OrdinalIgnoreCase)
                && (!Enum.TryParse<AcademicSourceType>(value, out var type) || !Enum.IsDefined(type)))
                throw new ArgumentException("Select a supported publication type.");
            if (value?.Length > limit) throw new ArgumentException("A selected metadata value exceeds the supported length.");
            if (field.Equals("title", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(value))
                throw new ArgumentException("The publication title cannot be empty.");
            if (field.Equals("year", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(value)
                && (!int.TryParse(value, out var year) || year < 1000 || year > 9999))
                throw new ArgumentException("Enter a valid four-digit publication year.");
        }
    }

    private static string CanonicalRequest(ApplyMetadataReviewRequest request) => JsonSerializer.Serialize(new
    {
        request.WorkspaceId, request.ReferenceId, request.ExpectedConcurrencyVersion,
        Fields = request.SelectedFieldValues.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .Select(p => new { Key = p.Key.ToLowerInvariant(), Value = p.Value?.Trim() }).ToArray(),
        request.ProposedAuthors, request.AppliedOrigin, request.MarkAsResearcherConfirmed,
        request.AllowReplaceProtectedMetadata, request.EvidenceProvider, request.EvidenceIdentity, request.RollbackOfRevisionId
    }, JsonOpts);

    private static async Task<bool> FindAppliedOperationAsync(ScholarDbContext db, ApplyMetadataReviewRequest request, CancellationToken ct)
    {
        if (!request.OperationId.HasValue) return false;
        var applied = await db.ReferenceMetadataRevisions.AsNoTracking().FirstOrDefaultAsync(r =>
            r.WorkspaceId == request.WorkspaceId && r.ReferenceId == request.ReferenceId && r.OperationId == request.OperationId, ct).ConfigureAwait(false);
        if (applied is null) return false;
        if (applied.RequestJson != CanonicalRequest(request))
            throw new InvalidOperationException("This correction identifier was already used for different changes. Refresh the proposal.");
        return true;
    }

    private async Task<WorkspaceReferenceDto> ReloadReferenceAsync(Guid workspaceId, Guid referenceId, CancellationToken ct) =>
        await referenceLibrary.GetByIdAsync(workspaceId, referenceId, ct).ConfigureAwait(false)
        ?? throw new InvalidOperationException("The reference could not be reloaded. Reopen it to check its saved state.");

    private void ValidateEvidenceTarget(AcademicSource source, BibliographicIdentitySnapshot? evidence)
    {
        if (evidence is null) return;
        var authors = source.Authors.Select(a => new ReferenceAuthorInput(a.DisplayName, a.FamilyName, a.GivenName)).ToArray();
        var comparison = identityService.Compare(source.Title, authors.Select(a => a.DisplayName).ToArray(), source.PublicationYear,
            null, source.JournalOrConference, source.Publisher, source.SourceType, evidence.Title,
            evidence.Authors.Select(a => a.DisplayName).ToArray(), evidence.PublicationYear, null,
            evidence.JournalOrConference, evidence.Publisher, evidence.SourceType);
        var currentQuality = identityService.AssessQuality(source.Title, authors, source.PublicationYear, source.JournalOrConference,
            source.Publisher, source.Doi, source.Url, source.PageRange, source.SourceType, DeserializeOrigins(source.FieldProvenanceJson));
        var invalidTitle = currentQuality.Issues.Any(issue => issue.Field == "title" && issue.Severity == "INVALID");
        if ((!invalidTitle && comparison.Relationship == PublicationIdentityRelationship.DifferentPublication)
            || (!comparison.AuthorsCompatible && !comparison.YearCompatible))
            throw new InvalidOperationException("The investigated publication does not match this reference. Open the correct reference before applying it.");
    }

    private async Task ValidateAppliedIdentityAsync(ScholarDbContext db, AcademicSource source,
        BibliographicIdentitySnapshot? evidence, CancellationToken ct)
    {
        var authors = source.Authors.OrderBy(a => a.DisplayOrder).Select(a => a.DisplayName).ToArray();
        if (evidence is not null)
        {
            var comparison = identityService.Compare(source.Title, authors, source.PublicationYear, source.Doi,
                source.JournalOrConference, source.Publisher, source.SourceType,
                evidence.Title, evidence.Authors.Select(a => a.DisplayName).ToArray(), evidence.PublicationYear,
                evidence.Doi, evidence.JournalOrConference, evidence.Publisher, evidence.SourceType);
            if (comparison.Relationship == PublicationIdentityRelationship.DifferentPublication || comparison.HasConflictingDoi
                || (!comparison.AuthorsCompatible && !comparison.YearCompatible))
                throw new InvalidOperationException("The selected metadata conflicts with the investigated publication. Compare the evidence before applying it.");
        }
        var doi = AcademicSource.NormalizeDoi(source.Doi);
        if (doi is null) return;
        var siblings = await db.AcademicSources.AsNoTracking().Include(s => s.Authors)
            .Where(s => s.WorkspaceId == source.WorkspaceId && s.Id != source.Id && s.NormalizedDoi == doi
                && s.LifecycleStatus == SourceLifecycleStatus.Active).ToListAsync(ct).ConfigureAwait(false);
        foreach (var sibling in siblings)
        {
            var comparison = identityService.Compare(source.Title, authors, source.PublicationYear, source.Doi,
                source.JournalOrConference, source.Publisher, source.SourceType,
                sibling.Title, sibling.Authors.Select(a => a.DisplayName).ToArray(), sibling.PublicationYear,
                sibling.Doi, sibling.JournalOrConference, sibling.Publisher, sibling.SourceType);
            if (comparison.TitleSimilarity < .5 || (!comparison.AuthorsCompatible && !comparison.YearCompatible))
                throw new InvalidOperationException("This DOI is assigned to another publication. Review both references before replacing it.");
        }
    }

    public async Task<IReadOnlyList<ReferenceMetadataRevisionDto>> GetMetadataHistoryAsync(Guid workspaceId, Guid referenceId,
        CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, false, ct).ConfigureAwait(false);
        await ReloadReferenceAsync(workspaceId, referenceId, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var revisions = await db.ReferenceMetadataRevisions.AsNoTracking()
            .Where(r => r.WorkspaceId == workspaceId && r.ReferenceId == referenceId)
            .OrderByDescending(r => r.Revision).ToListAsync(ct).ConfigureAwait(false);
        return revisions.Select(r => new ReferenceMetadataRevisionDto(r.Id, r.ReferenceId, r.Revision,
            JsonSerializer.Deserialize<Dictionary<string, string?>>(r.BeforeJson, JsonOpts)!,
            JsonSerializer.Deserialize<Dictionary<string, string?>>(r.AfterJson, JsonOpts)!,
            r.Origin, r.EvidenceProvider, r.CreatedUtc, r.RollbackOfRevisionId)).ToArray();
    }

    public async Task<WorkspaceReferenceDto> RollbackMetadataRevisionAsync(Guid workspaceId, Guid referenceId, Guid revisionId,
        int expectedConcurrencyVersion, CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, true, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var revision = await db.ReferenceMetadataRevisions.AsNoTracking().FirstOrDefaultAsync(r =>
            r.WorkspaceId == workspaceId && r.ReferenceId == referenceId && r.Id == revisionId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The metadata revision was not found.");
        var current = await db.AcademicSources.AsNoTracking().Include(s => s.Authors)
            .FirstAsync(s => s.WorkspaceId == workspaceId && s.Id == referenceId, ct).ConfigureAwait(false);
        var before = JsonSerializer.Deserialize<Dictionary<string, string?>>(revision.BeforeJson, JsonOpts)!;
        var after = JsonSerializer.Deserialize<Dictionary<string, string?>>(revision.AfterJson, JsonOpts)!;
        var now = CaptureMetadata(current);
        var changed = after.Keys.Where(k => before[k] != after[k]).ToArray();
        // Do not undo later edits under the guise of rolling back an earlier correction.
        if (changed.Any(key => now[key] != after[key]))
            throw new InvalidOperationException("These fields changed after this revision. Compare current values before restoring them.");
        var fields = changed.Where(k => k != "authors").ToDictionary(k => k, k => before[k]);
        var authors = changed.Contains("authors")
            ? JsonSerializer.Deserialize<ReferenceAuthorInput[]>(before["authors"]!, JsonOpts) : null;
        return await ApplyMetadataReviewAsync(new(workspaceId, referenceId, expectedConcurrencyVersion, fields, authors,
            MetadataFieldOrigin.ResearcherConfirmed, true, true, EvidenceProvider: "Researcher-approved rollback",
            RollbackOfRevisionId: revisionId), ct).ConfigureAwait(false);
    }
}
