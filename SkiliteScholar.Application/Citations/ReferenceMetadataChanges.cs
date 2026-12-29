namespace SkiliteScholar.Application.Citations;

public sealed record ReferenceMetadataChanged(Guid ResearcherId, Guid WorkspaceId, Guid ReferenceId,
    int Revision, IReadOnlyList<string> Fields);

/// <summary>Local notifications carry identities only; accepted prose and document embeddings are never regenerated.</summary>
public sealed class ReferenceMetadataChanges
{
    public event EventHandler<ReferenceMetadataChanged>? Changed;

    public bool Publish(ReferenceMetadataChanged change)
    {
        var succeeded = true;
        foreach (var handler in Changed?.GetInvocationList() ?? [])
        {
            try { ((EventHandler<ReferenceMetadataChanged>)handler)(this, change); }
            catch { succeeded = false; } // Committed metadata must not be reported as an unsuccessful database save.
        }
        return succeeded;
    }
}

/// <summary>Provider evidence is revision-bound; a cache hit is not itself a publication identity verdict.</summary>
public sealed record CachedPublicationEvidence(string Provider, string NormalizedDoi, int MetadataRevision,
    DateTimeOffset FetchedUtc, ScholarlyMetadataCandidateDto Candidate)
{
    public static string Key(Guid referenceId, int revision, string normalizedDoi) =>
        $"reference-evidence:{referenceId:N}:{revision}:{normalizedDoi}";

    public static CachedPublicationEvidence? Read(SkiliteScholar.Application.Abstractions.Caching.IMemoryCacheService? cache,
        WorkspaceReferenceDto reference, Guid? researcherId, DateTimeOffset now)
    {
        var doi = SkiliteScholar.Domain.Sources.AcademicSource.NormalizeDoi(reference.Doi);
        if (doi is null || cache is null) return null;
        return cache.TryGetValue<CachedPublicationEvidence>(Key(reference.Id, reference.MetadataRevision, doi),
            out var evidence, reference.WorkspaceId, researcherId) && evidence is not null
            && evidence.MetadataRevision == reference.MetadataRevision && evidence.NormalizedDoi == doi
            && evidence.FetchedUtc <= now && evidence.FetchedUtc >= now.AddHours(-24) ? evidence : null;
    }
}
