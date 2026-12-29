using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Retrieval;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Retrieval;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Infrastructure.Caching;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Retrieval;

/// <summary>
/// Workspace-scoped semantic (cosine similarity), local keyword, and hybrid (Reciprocal Rank Fusion)
/// retrieval engine over persistent SQLite vectors and chunks. Enforces researcher/workspace isolation,
/// model compatibility, current-revision provenance, source diversity, and deterministic ordering.
/// </summary>
public sealed class SemanticRetrievalService(
    IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser,
    IWorkspaceService workspaceService,
    IWorkspaceStorageService workspaceStorage,
    IAiProviderConfigurationService aiConfigService,
    IAiEmbeddingService embeddingService,
    IMemoryCacheService memoryCache,
    IAiModelRoutingService? routingService = null,
    IAiProviderProfileService? profileService = null) : ISemanticRetrievalService
{
    private const int VectorPageSize = 500;

    private sealed record CandidateChunkMeta(
        Guid ChunkId,
        Guid SourceId,
        Guid SourceRevisionId,
        int ChunkOrder,
        string Text,
        int? PageNumber,
        string LocationLabel,
        string? RelevantHeading,
        string SourceTitle,
        IReadOnlyList<string> OrderedAuthors,
        int? PublicationYear,
        string? Doi,
        string? StoredFileName);

    public async Task<RetrievalResponseDto> RetrieveAsync(
        RetrievalRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Query))
        {
            throw new ArgumentException("Enter a research question or search query.", nameof(request));
        }

        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        }

        var researcherId = currentUser.ResearcherId.Value;
        await workspaceService.EnsureAuthorizedOwnerAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);

        var sw = Stopwatch.StartNew();
        var topK = Math.Clamp(request.TopK, 1, 50);
        var maxPerSource = Math.Clamp(request.MaxPassagesPerSource, 1, topK);

        var (embProviderKind, embModelId, embRevision, embDimensions, hasEmbeddingProviderReady, embeddingProviderDisplay) =
            await ResolveActiveEmbeddingConfigAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        var modelIdentity = string.IsNullOrWhiteSpace(embModelId)
            ? "NoEmbeddingProvider"
            : $"{embeddingProviderDisplay}:{embModelId} (rev {embRevision})";

        // Load eligible active, current-revision chunks for this workspace matching optional metadata filters.
        var eligibleMap = await LoadEligibleChunkMetadataAsync(request, cancellationToken).ConfigureAwait(false);
        if (eligibleMap.Count == 0)
        {
            sw.Stop();
            return new RetrievalResponseDto(
                request.WorkspaceId, request.Query.Trim(), request.Mode, request.Mode,
                UsedKeywordFallback: false,
                Notice: "No processed academic sources match the current workspace or filter criteria.",
                ModelIdentity: modelIdentity,
                DurationMs: sw.ElapsedMilliseconds,
                Results: []);
        }

        // Pure Local Keyword mode (100% offline, zero external API calls).
        if (request.Mode == RetrievalMode.LocalKeyword)
        {
            var kwRanked = RankByLocalKeyword(request.Query, eligibleMap.Values);
            var selected = ApplyDiversityAndLimit(kwRanked.Select(x => (x.Meta, (double?)null, x.Score, "Local Keyword Match")), topK, maxPerSource);
            sw.Stop();
            return new RetrievalResponseDto(
                request.WorkspaceId, request.Query.Trim(), RetrievalMode.LocalKeyword, RetrievalMode.LocalKeyword,
                UsedKeywordFallback: false,
                Notice: "Local keyword search only (no semantic embeddings used).",
                ModelIdentity: "LocalKeyword",
                DurationMs: sw.ElapsedMilliseconds,
                Results: BuildEvidenceDtos(selected, researcherId, request.WorkspaceId, "LocalKeyword"));
        }

        // Semantic or Hybrid mode: check whether compatible embeddings exist in SQLite first.
        var compatibleEmbeddings = hasEmbeddingProviderReady && !string.IsNullOrWhiteSpace(embModelId)
            ? await LoadCompatibleVectorsBoundedAsync(
                request.WorkspaceId, embProviderKind, embModelId, embRevision,
                eligibleMap.Keys, cancellationToken).ConfigureAwait(false)
            : [];

        if (!hasEmbeddingProviderReady || compatibleEmbeddings.Count == 0)
        {
            var reason = !hasEmbeddingProviderReady
                ? "No embedding-capable AI provider is configured (generation providers like DeepSeek work normally with Local Keyword Fallback)."
                : $"No compatible embeddings exist for {modelIdentity}. Index your sources in the Knowledge Base tab.";

            if (request.Mode == RetrievalMode.Semantic)
            {
                // Never pretend keyword search succeeded when the user explicitly asked for Semantic search!
                sw.Stop();
                return new RetrievalResponseDto(
                    request.WorkspaceId, request.Query.Trim(), RetrievalMode.Semantic, RetrievalMode.Semantic,
                    UsedKeywordFallback: false,
                    Notice: $"Semantic search unavailable: {reason}",
                    ModelIdentity: modelIdentity,
                    DurationMs: sw.ElapsedMilliseconds,
                    Results: []);
            }

            // Hybrid mode falls back transparently to clearly labelled LocalKeyword results.
            var fallbackRanked = RankByLocalKeyword(request.Query, eligibleMap.Values);
            var fallbackSelected = ApplyDiversityAndLimit(
                fallbackRanked.Select(x => (x.Meta, (double?)null, x.Score, "Local Keyword Fallback")), topK, maxPerSource);
            sw.Stop();
            return new RetrievalResponseDto(
                request.WorkspaceId, request.Query.Trim(), RetrievalMode.Hybrid, RetrievalMode.LocalKeyword,
                UsedKeywordFallback: true,
                Notice: $"Displayed Local Keyword Fallback because semantic retrieval is unavailable ({reason})",
                ModelIdentity: "LocalKeyword",
                DurationMs: sw.ElapsedMilliseconds,
                Results: BuildEvidenceDtos(fallbackSelected, researcherId, request.WorkspaceId, "LocalKeyword"));
        }

        // Obtain query embedding (short-lived bounded memory cache per researcher+workspace+model+query hash; never disk cache).
        var queryHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.Query.Trim()))).ToLowerInvariant();
        var queryCacheKey = $"rag:qvec:{researcherId:N}:{request.WorkspaceId:N}:{embProviderKind}:{embModelId}:{embRevision}:{queryHash}";

        var queryVector = await memoryCache.GetOrCreateAsync(
            queryCacheKey,
            async ct =>
            {
                var embResp = await embeddingService.GenerateEmbeddingsAsync(
                    [request.Query.Trim()], request.WorkspaceId, embModelId, embDimensions, ct).ConfigureAwait(false);
                if (!embResp.Succeeded || embResp.Embeddings.Count == 0)
                {
                    throw new InvalidOperationException(embResp.ErrorMessage ?? "Could not generate query embedding.");
                }
                return embResp.Embeddings[0].ToArray();
            },
            new MemoryCacheEntryOptions
            {
                ResearcherId = researcherId,
                WorkspaceId = request.WorkspaceId,
                AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10),
                Size = 1
            },
            cancellationToken).ConfigureAwait(false);

        // Compute validated cosine similarity over all compatible workspace vectors.
        var semanticScored = new List<(CandidateChunkMeta Meta, double Similarity)>(compatibleEmbeddings.Count);
        foreach (var emb in compatibleEmbeddings)
        {
            if (!eligibleMap.TryGetValue(emb.DocumentChunkId, out var meta)) continue;
            if (emb.VectorDimensions != queryVector.Length) continue;

            float[] docVec;
            try
            {
                docVec = VectorMath.DeserializeFloat32(emb.VectorBytes, emb.VectorDimensions);
            }
            catch
            {
                continue;
            }

            if (!VectorMath.TryCosineSimilarity(queryVector, docVec, out var sim)) continue;
            var effectiveMinSim = request.MinSimilarity ?? 0.12;
            if (sim < effectiveMinSim) continue;

            semanticScored.Add((meta, sim));
        }

        var semanticOrdered = semanticScored
            .OrderByDescending(x => x.Similarity)
            .ThenBy(x => x.Meta.ChunkOrder)
            .ThenBy(x => x.Meta.ChunkId)
            .ToList();

        if (request.Mode == RetrievalMode.Semantic)
        {
            var selected = ApplyDiversityAndLimit(
                semanticOrdered.Select(x => (x.Meta, (double?)x.Similarity, x.Similarity, "Semantic Cosine")), topK, maxPerSource);
            sw.Stop();
            return new RetrievalResponseDto(
                request.WorkspaceId, request.Query.Trim(), RetrievalMode.Semantic, RetrievalMode.Semantic,
                UsedKeywordFallback: false,
                Notice: null,
                ModelIdentity: modelIdentity,
                DurationMs: sw.ElapsedMilliseconds,
                Results: BuildEvidenceDtos(selected, researcherId, request.WorkspaceId, modelIdentity));
        }

        // Hybrid Mode: Reciprocal Rank Fusion (RRF) combining Semantic rank + Local Keyword rank.
        var kwOrdered = RankByLocalKeyword(request.Query, eligibleMap.Values);
        var semanticRankMap = new Dictionary<Guid, (int Rank, double Sim)>(semanticOrdered.Count);
        for (var i = 0; i < semanticOrdered.Count; i++)
        {
            semanticRankMap[semanticOrdered[i].Meta.ChunkId] = (i + 1, semanticOrdered[i].Similarity);
        }

        var kwRankMap = new Dictionary<Guid, int>(kwOrdered.Count);
        for (var i = 0; i < kwOrdered.Count; i++)
        {
            kwRankMap[kwOrdered[i].Meta.ChunkId] = i + 1;
        }

        var candidateIds = semanticRankMap.Keys.Union(kwRankMap.Keys).ToList();
        var hybridOrdered = candidateIds
            .Select(id =>
            {
                var hasSem = semanticRankMap.TryGetValue(id, out var sem);
                var hasKw = kwRankMap.TryGetValue(id, out var kwRank);
                var rrf = VectorMath.ReciprocalRankFusion(hasSem ? sem.Rank : null, hasKw ? kwRank : null);
                return (Meta: eligibleMap[id], Sim: hasSem ? (double?)sem.Sim : null, Score: rrf);
            })
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Sim ?? -1.0)
            .ThenBy(x => x.Meta.ChunkOrder)
            .ThenBy(x => x.Meta.ChunkId)
            .ToList();

        var hybridSelected = ApplyDiversityAndLimit(
            hybridOrdered.Select(x => (x.Meta, x.Sim, x.Score, "Hybrid (RRF)")), topK, maxPerSource);
        sw.Stop();

        return new RetrievalResponseDto(
            request.WorkspaceId, request.Query.Trim(), RetrievalMode.Hybrid, RetrievalMode.Hybrid,
            UsedKeywordFallback: false,
            Notice: null,
            ModelIdentity: modelIdentity,
            DurationMs: sw.ElapsedMilliseconds,
            Results: BuildEvidenceDtos(hybridSelected, researcherId, request.WorkspaceId, modelIdentity));
    }

    private async Task<Dictionary<Guid, CandidateChunkMeta>> LoadEligibleChunkMetadataAsync(
        RetrievalRequest request,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var sourcesQuery = context.AcademicSources
            .AsNoTracking()
            .Include(s => s.Authors)
            .Include(s => s.Attachments.Where(a => a.IsCurrent))
            .Where(s => s.WorkspaceId == request.WorkspaceId &&
                        s.LifecycleStatus == SourceLifecycleStatus.Active &&
                        s.ProcessingStatus == DocumentProcessingStatus.ReadyForEmbedding &&
                        s.GroundsResearchDesign &&
                        s.RelevanceStatus != ReferenceRelevanceStatus.Irrelevant &&
                        !s.Tags.Any(t => t.NormalizedName == "__ref:design=0" || t.NormalizedName == "__ref:rel=irrelevant"));

        if (request.SelectedSourceIds is { Count: > 0 })
        {
            var set = request.SelectedSourceIds.ToHashSet();
            sourcesQuery = sourcesQuery.Where(s => set.Contains(s.Id));
        }
        if (request.SourceTypeFilter.HasValue)
        {
            sourcesQuery = sourcesQuery.Where(s => s.SourceType == request.SourceTypeFilter.Value);
        }
        if (request.MinPublicationYear.HasValue)
        {
            sourcesQuery = sourcesQuery.Where(s => s.PublicationYear >= request.MinPublicationYear.Value);
        }
        if (request.MaxPublicationYear.HasValue)
        {
            sourcesQuery = sourcesQuery.Where(s => s.PublicationYear <= request.MaxPublicationYear.Value);
        }

        var sources = await sourcesQuery.ToListAsync(cancellationToken).ConfigureAwait(false);
        if (sources.Count == 0) return [];

        var sourceMap = sources.ToDictionary(s => s.Id);
        var sourceIds = sourceMap.Keys.ToList();

        var chunks = await context.DocumentChunks
            .AsNoTracking()
            .Where(c => c.IsCurrent && sourceIds.Contains(c.AcademicSourceId))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var result = new Dictionary<Guid, CandidateChunkMeta>(chunks.Count);
        foreach (var ch in chunks)
        {
            if (!sourceMap.TryGetValue(ch.AcademicSourceId, out var src)) continue;
            // Ensure chunk belongs to the current revision of the source (never stale revisions).
            if (src.CurrentRevisionId.HasValue && ch.SourceRevisionId != src.CurrentRevisionId.Value) continue;
            // Filter out bibliography/references lists and copyright/header-only boilerplate chunks
            if (IsNonSubstantiveEvidenceChunk(ch.Text, ch.RelevantHeading)) continue;

            var authors = src.Authors.OrderBy(a => a.DisplayOrder).Select(a => a.DisplayName).ToList();
            var storedFile = src.Attachments.FirstOrDefault(a => a.IsCurrent)?.StoredFileName;

            result[ch.Id] = new CandidateChunkMeta(
                ch.Id, src.Id, ch.SourceRevisionId, ch.ChunkOrder, ch.Text,
                ch.PageNumber, ch.LocationLabel, ch.RelevantHeading,
                src.Title, authors, src.PublicationYear, src.Doi, storedFile);
        }

        return result;
    }

    private async Task<List<DocumentEmbedding>> LoadCompatibleVectorsBoundedAsync(
        Guid workspaceId,
        AiProviderKind providerKind,
        string embeddingModelId,
        int embeddingModelRevision,
        ICollection<Guid> eligibleChunkIds,
        CancellationToken cancellationToken)
    {
        var results = new List<DocumentEmbedding>();
        var chunkList = eligibleChunkIds.ToList();

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        for (var offset = 0; offset < chunkList.Count; offset += VectorPageSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var slice = chunkList.Skip(offset).Take(VectorPageSize).ToList();

            var page = await context.DocumentEmbeddings
                .AsNoTracking()
                .Where(e => e.WorkspaceId == workspaceId &&
                            e.IsActive &&
                            e.ProviderKind == providerKind &&
                            e.EmbeddingModelId == embeddingModelId &&
                            e.EmbeddingModelRevision == embeddingModelRevision &&
                            slice.Contains(e.DocumentChunkId))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            results.AddRange(page);
        }

        return results;
    }

    /// <summary>
    /// Rejects non-substantive chunks such as bibliography/references sections and pure copyright/header notices
    /// so reference lists are never cited back as primary academic evidence.
    /// </summary>
    public static bool IsNonSubstantiveEvidenceChunk(string? text, string? heading)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Length < 30) return true;

        if (!string.IsNullOrWhiteSpace(heading)
            && System.Text.RegularExpressions.Regex.IsMatch(
                heading.Trim(),
                @"^(?:\d+\.?\s+)?(?:references|bibliography|works\s+cited|literature\s+cited)$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            return true;
        }

        var trimmed = text.Trim();
        // Detect dense reference-list chunks (e.g. multiple "[1] ... [2] ... [3] ..." or DOI-dense bibliography lines)
        var doiCount = System.Text.RegularExpressions.Regex.Matches(trimmed, @"10\.\d{4,9}/\S+").Count;
        if (doiCount >= 4 && trimmed.Length < 2500) return true;

        var bracketedRefLines = System.Text.RegularExpressions.Regex.Matches(trimmed, @"(?:^|\n)\s*\[\d{1,3}\]\s+[A-Z]").Count;
        if (bracketedRefLines >= 4) return true;

        // Pure copyright/open-access boilerplate with very little substantive prose
        if (trimmed.Length < 260
            && System.Text.RegularExpressions.Regex.IsMatch(trimmed, @"all\s+rights\s+reserved|creative\s+commons\s+attribution|open\s+access\s+article\s+distributed", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            return true;
        }

        return false;
    }

    private static List<(CandidateChunkMeta Meta, double Score)> RankByLocalKeyword(
        string query,
        IEnumerable<CandidateChunkMeta> candidates)
    {
        var terms = query
            .Split([' ', '\t', '\r', '\n', ',', '.', ';', ':', '?', '!', '(', ')', '"'], StringSplitOptions.RemoveEmptyEntries)
            .Where(t => t.Length >= 2)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (terms.Count == 0) return [];

        var phrase = query.Trim();
        var scored = new List<(CandidateChunkMeta Meta, double Score)>();

        foreach (var c in candidates)
        {
            double score = 0;
            if (c.Text.Contains(phrase, StringComparison.OrdinalIgnoreCase)) score += 3.0;
            if (c.SourceTitle.Contains(phrase, StringComparison.OrdinalIgnoreCase)) score += 2.0;

            var matchedTerms = 0;
            foreach (var term in terms)
            {
                if (c.Text.Contains(term, StringComparison.OrdinalIgnoreCase))
                {
                    matchedTerms++;
                    score += 1.0;
                }
                if (c.SourceTitle.Contains(term, StringComparison.OrdinalIgnoreCase))
                {
                    score += 0.5;
                }
            }

            if (matchedTerms > 0)
            {
                score += (double)matchedTerms / terms.Count;
                scored.Add((c, score));
            }
        }

        return scored
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Meta.ChunkOrder)
            .ThenBy(x => x.Meta.ChunkId)
            .ToList();
    }

    private static List<(CandidateChunkMeta Meta, double? Sim, double Score, string Label)> ApplyDiversityAndLimit(
        IEnumerable<(CandidateChunkMeta Meta, double? Sim, double Score, string Label)> ranked,
        int topK,
        int maxPerSource)
    {
        var selected = new List<(CandidateChunkMeta Meta, double? Sim, double Score, string Label)>(topK);
        var perSourceCount = new Dictionary<Guid, int>();

        foreach (var item in ranked)
        {
            if (selected.Count >= topK) break;
            var currentCount = perSourceCount.GetValueOrDefault(item.Meta.SourceId);
            if (currentCount >= maxPerSource) continue;

            // Avoid selecting immediately adjacent overlapping chunk from the same source when already represented.
            if (selected.Any(s => s.Meta.SourceId == item.Meta.SourceId && Math.Abs(s.Meta.ChunkOrder - item.Meta.ChunkOrder) <= 1 && s.Meta.Text == item.Meta.Text))
            {
                continue;
            }

            selected.Add(item);
            perSourceCount[item.Meta.SourceId] = currentCount + 1;
        }

        return selected;
    }

    private List<EvidenceReferenceDto> BuildEvidenceDtos(
        List<(CandidateChunkMeta Meta, double? Sim, double Score, string Label)> items,
        Guid researcherId,
        Guid workspaceId,
        string modelIdentity)
    {
        var wsRoot = workspaceStorage.GetWorkspaceRootPath(researcherId, workspaceId);
        return items.Select(x =>
        {
            string? managedPath = null;
            if (!string.IsNullOrWhiteSpace(x.Meta.StoredFileName))
            {
                try
                {
                    managedPath = DiskCachePathValidator.ValidatePathWithinRoot(
                        wsRoot, Path.Combine(wsRoot, "Sources", x.Meta.SourceId.ToString("D"), x.Meta.StoredFileName));
                }
                catch
                {
                    managedPath = null;
                }
            }

            return new EvidenceReferenceDto(
                EvidenceRefId: ComputeStableEvidenceRefId(x.Meta.SourceRevisionId, x.Meta.ChunkId),
                SourceId: x.Meta.SourceId,
                SourceRevisionId: x.Meta.SourceRevisionId,
                ChunkId: x.Meta.ChunkId,
                SourceTitle: x.Meta.SourceTitle,
                OrderedAuthors: x.Meta.OrderedAuthors,
                PublicationYear: x.Meta.PublicationYear,
                Doi: x.Meta.Doi,
                PageNumber: x.Meta.PageNumber,
                LocationLabel: x.Meta.LocationLabel,
                RelevantHeading: x.Meta.RelevantHeading,
                RetrievedPassage: x.Meta.Text,
                CosineSimilarity: x.Sim.HasValue ? Math.Round(x.Sim.Value, 4) : null,
                RankingScore: Math.Round(x.Score, 6),
                RetrievalMethodLabel: x.Label,
                ModelIdentity: modelIdentity,
                ManagedFileFullPath: managedPath);
        }).ToList();
    }

    private async Task<(AiProviderKind ProviderKind, string EmbeddingModelId, int EmbeddingRevision, int? Dimensions, bool IsReady, string ProviderDisplay)>
        ResolveActiveEmbeddingConfigAsync(Guid workspaceId, CancellationToken cancellationToken)
    {
        if (routingService is not null && profileService is not null)
        {
            var route = await routingService.ResolveRouteAsync(AiTaskRole.RagEmbeddings, workspaceId, cancellationToken).ConfigureAwait(false);
            if (route is not null)
            {
                var (profile, modelId) = route.Value;
                var kind = profile.AdapterKind switch
                {
                    AiAdapterKind.GeminiNative => AiProviderKind.GoogleGemini,
                    AiAdapterKind.AnthropicNative => AiProviderKind.AnthropicClaude,
                    AiAdapterKind.OllamaLocal => AiProviderKind.Ollama,
                    AiAdapterKind.SkiliteCloudManaged => AiProviderKind.SkiliteCloud,
                    _ => AiProviderKind.OpenAi
                };
                var modelMeta = profile.Models.FirstOrDefault(m => string.Equals(m.ModelId, modelId, StringComparison.OrdinalIgnoreCase));
                var isReady = profile.IsEnabled && (profile.AdapterKind == AiAdapterKind.OllamaLocal || profile.HasCredentialConfigured);
                return (kind, modelId, profile.ConfigurationRevision, modelMeta?.EmbeddingDimensions, isReady, profile.ConnectionName);
            }

            var profiles = await profileService.ListForCurrentResearcherAsync(cancellationToken).ConfigureAwait(false);
            if (profiles.Count > 0)
            {
                return (AiProviderKind.OpenAi, string.Empty, 1, null, false, "None");
            }
        }

        var activeKind = await aiConfigService.GetActiveProviderKindAsync(cancellationToken).ConfigureAwait(false);
        var cfg = await aiConfigService.GetForCurrentResearcherAsync(activeKind, cancellationToken).ConfigureAwait(false);
        return (cfg.ProviderKind, cfg.EmbeddingModelId, cfg.EmbeddingModelRevision, cfg.EmbeddingDimensions, cfg.HasApiKeyConfigured, cfg.ProviderKind.ToString());
    }

    private static Guid ComputeStableEvidenceRefId(Guid revisionId, Guid chunkId)
    {
        Span<byte> input = stackalloc byte[32];
        revisionId.TryWriteBytes(input[..16]);
        chunkId.TryWriteBytes(input[16..]);
        var hash = SHA256.HashData(input);
        return new Guid(hash.AsSpan(0, 16));
    }
}
