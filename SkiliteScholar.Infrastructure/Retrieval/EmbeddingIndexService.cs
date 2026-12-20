using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Caching;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Retrieval;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.AI;
using SkiliteScholar.Domain.Retrieval;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Retrieval;

/// <summary>
/// Manages explicit-consent document embedding generation, incremental vector reuse,
/// persistent SQLite vector storage, model-compatibility checking, and crash-safe indexing jobs.
/// </summary>
public sealed class EmbeddingIndexService(
    IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser,
    IWorkspaceService workspaceService,
    IRagPreparationService ragPrepService,
    IAiProviderConfigurationService aiConfigService,
    IAiEmbeddingService embeddingService,
    IMemoryCacheService memoryCache,
    TimeProvider timeProvider,
    ILogger<EmbeddingIndexService> logger,
    IAiModelRoutingService? routingService = null,
    IAiProviderProfileService? profileService = null) : IEmbeddingIndexService, IEmbeddingCompatibilityService
{
    private const int MaxChunkCharsForEmbedding = 24_000;
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> WorkspaceIndexGates = new();

    public async Task<IndexingAuthorizationPreview> PreviewIndexingAsync(
        Guid workspaceId,
        IReadOnlyList<Guid>? sourceIds = null,
        CancellationToken cancellationToken = default)
    {
        var (_, wsTitle, _) = await EnsureAuthorizedWorkspaceAsync(workspaceId, requireEditable: false, cancellationToken).ConfigureAwait(false);
        var cfg = await ResolveEmbeddingConfigAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        var readyChunks = await ragPrepService.GetReadyAcademicChunksAsync(workspaceId, cancellationToken).ConfigureAwait(false);

        if (sourceIds is { Count: > 0 })
        {
            var filterSet = sourceIds.ToHashSet();
            readyChunks = readyChunks.Where(c => filterSet.Contains(c.SourceId)).ToList();
        }

        var existingCompatibleIds = await LoadCompatibleEmbeddedChunkIdsAsync(
            workspaceId, cfg.ProviderKind, cfg.EmbeddingModelId, cfg.EmbeddingModelRevision, cancellationToken).ConfigureAwait(false);

        var reusable = readyChunks.Count(c => existingCompatibleIds.TryGetValue(c.ChunkId, out var hash) && hash == c.ContentHash);
        var toEmbed = readyChunks.Where(c => !existingCompatibleIds.TryGetValue(c.ChunkId, out var hash) || hash != c.ContentHash).ToList();
        var estTokens = toEmbed.Sum(c => Math.Max(1, c.EstimatedTokenCount));
        var (estCost, pricingNote) = AiPricingCatalog.EstimateCost(cfg.EmbeddingModelId, 0, 0, estTokens);

        var disclosure =
            $"Authorizing indexing will transmit {toEmbed.Count} academic text passage(s) from \"{wsTitle}\" to {cfg.ProviderKind} " +
            $"using model \"{cfg.EmbeddingModelId}\" to generate local vectors. {reusable} unchanged chunk(s) will be reused locally at zero API cost. " +
            $"Metadata-only references and local-only/sensitive project evidence are excluded.";

        return new IndexingAuthorizationPreview(
            WorkspaceId: workspaceId,
            WorkspaceTitle: wsTitle,
            EligibleSourceCount: readyChunks.Select(c => c.SourceId).Distinct().Count(),
            TotalEligibleChunks: readyChunks.Count,
            ReusableChunkCount: reusable,
            ChunksToEmbedCount: toEmbed.Count,
            EstimatedNewTokens: estTokens,
            ProviderKind: cfg.ProviderKind,
            EmbeddingModelId: cfg.EmbeddingModelId,
            EmbeddingModelRevision: cfg.EmbeddingModelRevision,
            HasApiKeyConfigured: cfg.HasApiKeyConfigured,
            EstimatedCostUsd: estCost,
            PricingNote: pricingNote,
            PrivacyDisclosure: disclosure);
    }

    public async Task<EmbeddingIndexJobDto> IndexSourcesAsync(
        IndexSourcesRequest request,
        IProgress<IndexingProgressUpdate>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.UserAuthorizedExternalTransmission)
        {
            throw new InvalidOperationException(
                "Explicit researcher authorization is required before transmitting academic passages to an external AI provider for embedding.");
        }

        var (researcherId, _, _) = await EnsureAuthorizedWorkspaceAsync(request.WorkspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        var cfg = await ResolveEmbeddingConfigAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        if (!cfg.HasApiKeyConfigured || string.IsNullOrWhiteSpace(cfg.EmbeddingModelId))
        {
            throw new InvalidOperationException("No embedding-capable AI provider is configured. Configure an embedding provider (such as OpenAI, Google Gemini, local Ollama, or Skilite Cloud) in AI Providers before indexing.");
        }

        var gate = WorkspaceIndexGates.GetOrAdd(request.WorkspaceId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var readyChunks = await ragPrepService.GetReadyAcademicChunksAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
            if (request.SourceIds is { Count: > 0 })
            {
                var filterSet = request.SourceIds.ToHashSet();
                readyChunks = readyChunks.Where(c => filterSet.Contains(c.SourceId)).ToList();
            }

            var bySource = readyChunks.GroupBy(c => c.SourceId).ToList();
            var batchSize = Math.Clamp(request.BatchSize, 1, 64);
            var utcNow = timeProvider.GetUtcNow().UtcDateTime;

            var job = new EmbeddingIndexJob
            {
                Id = Guid.NewGuid(),
                WorkspaceId = request.WorkspaceId,
                ResearcherId = researcherId,
                ProviderKind = cfg.ProviderKind,
                EmbeddingModelId = cfg.EmbeddingModelId,
                EmbeddingModelRevision = cfg.EmbeddingModelRevision,
                Status = EmbeddingIndexJobStatus.Running,
                TotalDocuments = bySource.Count,
                TotalChunks = readyChunks.Count,
                StartedUtc = utcNow,
                UpdatedUtc = utcNow
            };

            await using (var initCtx = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false))
            {
                initCtx.EmbeddingIndexJobs.Add(job);
                await initCtx.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }

            var existingCompatible = await LoadCompatibleEmbeddedChunkIdsAsync(
                request.WorkspaceId, cfg.ProviderKind, cfg.EmbeddingModelId, cfg.EmbeddingModelRevision, cancellationToken).ConfigureAwait(false);

            var errors = new List<string>();
            var wasCancelled = false;

            foreach (var sourceGroup in bySource)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    wasCancelled = true;
                    break;
                }

                // Verify researcher session has not changed or locked mid-job.
                if (!currentUser.IsAuthenticated || currentUser.IsLocked || currentUser.ResearcherId != researcherId)
                {
                    wasCancelled = true;
                    errors.Add("Indexing stopped because the researcher session was locked or changed.");
                    break;
                }

                var sourceId = sourceGroup.Key;
                var sourceChunks = sourceGroup.OrderBy(c => c.ChunkOrder).ToList();
                var toEmbed = new List<RagSourceChunkRecord>();

                foreach (var ch in sourceChunks)
                {
                    if (existingCompatible.TryGetValue(ch.ChunkId, out var existingHash) && existingHash == ch.ContentHash)
                    {
                        job.ChunksReused++;
                    }
                    else
                    {
                        toEmbed.Add(ch);
                    }
                }

                var sourceFailedChunks = 0;
                for (var offset = 0; offset < toEmbed.Count; offset += batchSize)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        wasCancelled = true;
                        break;
                    }

                    var batch = toEmbed.Skip(offset).Take(batchSize).ToList();
                    var inputs = batch.Select(c =>
                        c.ExtractedPassage.Length > MaxChunkCharsForEmbedding
                            ? c.ExtractedPassage[..MaxChunkCharsForEmbedding]
                            : c.ExtractedPassage).ToList();

                    progress?.Report(new IndexingProgressUpdate(
                        job.ProcessedDocuments, job.TotalDocuments, job.ChunksEmbedded, job.ChunksReused, job.FailedChunks,
                        $"Embedding batch ({offset + 1}–{offset + batch.Count} of {toEmbed.Count})…"));

                    AiEmbeddingResponse embResp;
                    try
                    {
                        embResp = await embeddingService.GenerateEmbeddingsAsync(
                            inputs, request.WorkspaceId, cfg.EmbeddingModelId, cfg.EmbeddingDimensions, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        wasCancelled = true;
                        break;
                    }
                    catch (Exception ex)
                    {
                        sourceFailedChunks += batch.Count;
                        job.FailedChunks += batch.Count;
                        errors.Add(ex.Message);
                        continue;
                    }

                    if (!embResp.Succeeded || embResp.Embeddings.Count != batch.Count)
                    {
                        sourceFailedChunks += batch.Count;
                        job.FailedChunks += batch.Count;
                        errors.Add(embResp.ErrorMessage ?? "Provider returned an incomplete embedding batch.");
                        continue;
                    }

                    job.TotalTokensUsed += embResp.EmbeddingTokens;
                    var batchEntities = new List<DocumentEmbedding>(batch.Count);

                    for (var i = 0; i < batch.Count; i++)
                    {
                        var vec = embResp.Embeddings[i].Span;
                        if (!VectorMath.TryValidateVector(vec, embResp.Dimensions, out var vecErr))
                        {
                            sourceFailedChunks++;
                            job.FailedChunks++;
                            errors.Add(vecErr ?? "Invalid embedding vector returned.");
                            continue;
                        }

                        var ch = batch[i];
                        batchEntities.Add(new DocumentEmbedding
                        {
                            Id = Guid.NewGuid(),
                            WorkspaceId = request.WorkspaceId,
                            AcademicSourceId = ch.SourceId,
                            SourceRevisionId = ch.SourceRevisionId,
                            DocumentChunkId = ch.ChunkId,
                            ChunkContentHash = ch.ContentHash,
                            ChunkingConfigVersion = DocumentChunkingEngine.DefaultConfigVersion,
                            ProviderKind = cfg.ProviderKind,
                            EmbeddingModelId = cfg.EmbeddingModelId,
                            VectorDimensions = embResp.Dimensions,
                            EmbeddingModelRevision = cfg.EmbeddingModelRevision,
                            VectorBytes = VectorMath.SerializeFloat32(vec),
                            IsActive = true,
                            CreatedUtc = timeProvider.GetUtcNow().UtcDateTime
                        });
                    }

                    // Persist each completed batch immediately so interrupted jobs never lose paid vectors.
                    if (batchEntities.Count > 0)
                    {
                        await PersistEmbeddingBatchAsync(batchEntities, job, CancellationToken.None).ConfigureAwait(false);
                        job.ChunksEmbedded += batchEntities.Count;
                        foreach (var saved in batchEntities)
                        {
                            existingCompatible[saved.DocumentChunkId] = saved.ChunkContentHash;
                        }
                    }
                }

                if (wasCancelled) break;

                // Mark source Indexed ONLY when 100% of its current chunks succeeded!
                await UpdateSourceIndexingStatusAsync(
                    sourceId,
                    sourceFailedChunks == 0 ? SemanticIndexingStatus.Indexed : SemanticIndexingStatus.Stale,
                    CancellationToken.None).ConfigureAwait(false);

                job.ProcessedDocuments++;
                progress?.Report(new IndexingProgressUpdate(
                    job.ProcessedDocuments, job.TotalDocuments, job.ChunksEmbedded, job.ChunksReused, job.FailedChunks,
                    $"Processed {job.ProcessedDocuments} of {job.TotalDocuments} source(s)"));
            }

            job.Status = wasCancelled
                ? EmbeddingIndexJobStatus.Cancelled
                : job.FailedChunks == 0
                    ? EmbeddingIndexJobStatus.Completed
                    : (job.ChunksEmbedded > 0 || job.ChunksReused > 0)
                        ? EmbeddingIndexJobStatus.PartiallyCompleted
                        : EmbeddingIndexJobStatus.Failed;

            job.ErrorSummary = errors.Count > 0 ? string.Join(" | ", errors.Distinct().Take(4)) : null;
            job.CompletedUtc = timeProvider.GetUtcNow().UtcDateTime;
            job.UpdatedUtc = job.CompletedUtc.Value;

            await using (var finalCtx = await contextFactory.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false))
            {
                finalCtx.EmbeddingIndexJobs.Update(job);
                await finalCtx.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            }

            memoryCache.InvalidateWorkspace(request.WorkspaceId);
            logger.LogInformation(
                "Indexing job {JobId} finished ({Status}) for workspace {WorkspaceId}: embedded={Embedded}, reused={Reused}, failed={Failed}",
                job.Id, job.Status, request.WorkspaceId, job.ChunksEmbedded, job.ChunksReused, job.FailedChunks);

            return MapJobDto(job);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<WorkspaceKnowledgeBaseStatusDto> GetKnowledgeBaseStatusAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default)
    {
        await EnsureAuthorizedWorkspaceAsync(workspaceId, requireEditable: false, cancellationToken).ConfigureAwait(false);
        var cfg = await ResolveEmbeddingConfigAsync(workspaceId, cancellationToken).ConfigureAwait(false);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var sources = await context.AcademicSources
            .AsNoTracking()
            .Where(s => s.WorkspaceId == workspaceId && s.LifecycleStatus == SourceLifecycleStatus.Active)
            .Select(s => new { s.Id, s.ProcessingStatus, s.SemanticIndexingStatus })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var eligibleIds = sources
            .Where(s => s.ProcessingStatus == DocumentProcessingStatus.ReadyForEmbedding)
            .Select(s => s.Id)
            .ToHashSet();

        var activeEmbeddings = await context.DocumentEmbeddings
            .AsNoTracking()
            .Where(e => e.WorkspaceId == workspaceId && e.IsActive)
            .Select(e => new
            {
                e.AcademicSourceId,
                e.ProviderKind,
                e.EmbeddingModelId,
                e.EmbeddingModelRevision,
                ByteLen = e.VectorBytes.Length,
                e.CreatedUtc
            })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var compatibleSourceIds = activeEmbeddings
            .Where(e => e.ProviderKind == cfg.ProviderKind &&
                        e.EmbeddingModelId == cfg.EmbeddingModelId &&
                        e.EmbeddingModelRevision == cfg.EmbeddingModelRevision)
            .Select(e => e.AcademicSourceId)
            .ToHashSet();

        var incompatibleSourceIds = activeEmbeddings
            .Where(e => e.ProviderKind != cfg.ProviderKind ||
                        e.EmbeddingModelId != cfg.EmbeddingModelId ||
                        e.EmbeddingModelRevision != cfg.EmbeddingModelRevision)
            .Select(e => e.AcademicSourceId)
            .ToHashSet();

        var indexedCount = sources.Count(s =>
            eligibleIds.Contains(s.Id) &&
            s.SemanticIndexingStatus == SemanticIndexingStatus.Indexed &&
            compatibleSourceIds.Contains(s.Id));

        var reindexCount = sources.Count(s =>
            eligibleIds.Contains(s.Id) &&
            (s.SemanticIndexingStatus == SemanticIndexingStatus.Stale ||
             (incompatibleSourceIds.Contains(s.Id) && !compatibleSourceIds.Contains(s.Id))));

        var unindexedCount = Math.Max(0, eligibleIds.Count - indexedCount);
        var metadataOnlyCount = sources.Count(s => s.ProcessingStatus == DocumentProcessingStatus.MetadataOnly);

        var failedJobs = await context.EmbeddingIndexJobs
            .AsNoTracking()
            .CountAsync(j => j.WorkspaceId == workspaceId &&
                             (j.Status == EmbeddingIndexJobStatus.Failed || j.Status == EmbeddingIndexJobStatus.PartiallyCompleted),
                cancellationToken)
            .ConfigureAwait(false);

        var lastIndexed = activeEmbeddings.Count > 0 ? activeEmbeddings.Max(e => (DateTime?)e.CreatedUtc) : null;
        var vectorBytes = activeEmbeddings.Sum(e => (long)e.ByteLen);

        return new WorkspaceKnowledgeBaseStatusDto(
            WorkspaceId: workspaceId,
            EligibleSources: eligibleIds.Count,
            IndexedSources: indexedCount,
            UnindexedSources: unindexedCount,
            MetadataOnlySources: metadataOnlyCount,
            SourcesRequiringReindex: reindexCount,
            TotalActiveEmbeddings: activeEmbeddings.Count,
            FailedJobsCount: failedJobs,
            VectorStorageBytes: vectorBytes,
            ConfiguredProvider: cfg.ProviderKind,
            ConfiguredEmbeddingModel: cfg.EmbeddingModelId,
            ConfiguredEmbeddingRevision: cfg.EmbeddingModelRevision,
            RequiresReindexDueToModelChange: incompatibleSourceIds.Count > 0,
            LastIndexedUtc: lastIndexed);
    }

    public async Task<EmbeddingCompatibilityReport> CheckWorkspaceCompatibilityAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default)
    {
        await EnsureAuthorizedWorkspaceAsync(workspaceId, requireEditable: false, cancellationToken).ConfigureAwait(false);
        var cfg = await ResolveEmbeddingConfigAsync(workspaceId, cancellationToken).ConfigureAwait(false);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var active = await context.DocumentEmbeddings
            .AsNoTracking()
            .Where(e => e.WorkspaceId == workspaceId && e.IsActive)
            .Select(e => new { e.ProviderKind, e.EmbeddingModelId, e.EmbeddingModelRevision })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var compat = active.Count(e =>
            e.ProviderKind == cfg.ProviderKind &&
            e.EmbeddingModelId == cfg.EmbeddingModelId &&
            e.EmbeddingModelRevision == cfg.EmbeddingModelRevision);
        var incompat = active.Count - compat;

        var identity = $"{cfg.ProviderKind}:{cfg.EmbeddingModelId} (rev {cfg.EmbeddingModelRevision})";
        var explanation = incompat > 0
            ? $"{incompat} stored vector(s) were generated with a different embedding model or revision than {identity} and will not be mixed into semantic retrieval. Reindex affected sources to update them."
            : null;

        return new EmbeddingCompatibilityReport(incompat == 0, compat, incompat, identity, explanation);
    }

    public async Task<IReadOnlyList<EmbeddingIndexJobDto>> GetRecentJobsAsync(
        Guid workspaceId,
        int take = 10,
        CancellationToken cancellationToken = default)
    {
        await EnsureAuthorizedWorkspaceAsync(workspaceId, requireEditable: false, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var jobs = await context.EmbeddingIndexJobs
            .AsNoTracking()
            .Where(j => j.WorkspaceId == workspaceId)
            .OrderByDescending(j => j.StartedUtc)
            .Take(Math.Clamp(take, 1, 50))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return jobs.Select(MapJobDto).ToList();
    }

    public async Task<int> RecoverInterruptedJobsAsync(CancellationToken cancellationToken = default)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var stuck = await context.EmbeddingIndexJobs
            .Where(j => j.Status == EmbeddingIndexJobStatus.Running || j.Status == EmbeddingIndexJobStatus.Pending)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (stuck.Count == 0) return 0;

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        foreach (var job in stuck)
        {
            job.Status = (job.ChunksEmbedded > 0 || job.ChunksReused > 0)
                ? EmbeddingIndexJobStatus.PartiallyCompleted
                : EmbeddingIndexJobStatus.Failed;
            job.ErrorSummary = "Indexing was interrupted before completion. Already persisted chunks will be reused when you retry.";
            job.CompletedUtc = utcNow;
            job.UpdatedUtc = utcNow;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return stuck.Count;
    }

    private async Task<Dictionary<Guid, string>> LoadCompatibleEmbeddedChunkIdsAsync(
        Guid workspaceId,
        AiProviderKind providerKind,
        string embeddingModelId,
        int embeddingModelRevision,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        return await context.DocumentEmbeddings
            .AsNoTracking()
            .Where(e => e.WorkspaceId == workspaceId &&
                        e.IsActive &&
                        e.ProviderKind == providerKind &&
                        e.EmbeddingModelId == embeddingModelId &&
                        e.EmbeddingModelRevision == embeddingModelRevision)
            .Select(e => new { e.DocumentChunkId, e.ChunkContentHash })
            .ToDictionaryAsync(x => x.DocumentChunkId, x => x.ChunkContentHash, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task PersistEmbeddingBatchAsync(
        List<DocumentEmbedding> batchEntities,
        EmbeddingIndexJob job,
        CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        foreach (var entity in batchEntities)
        {
            var exists = await context.DocumentEmbeddings
                .AnyAsync(e => e.DocumentChunkId == entity.DocumentChunkId &&
                               e.ProviderKind == entity.ProviderKind &&
                               e.EmbeddingModelId == entity.EmbeddingModelId &&
                               e.EmbeddingModelRevision == entity.EmbeddingModelRevision,
                    cancellationToken)
                .ConfigureAwait(false);

            if (!exists)
            {
                context.DocumentEmbeddings.Add(entity);
            }
        }

        job.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        context.EmbeddingIndexJobs.Update(job);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task UpdateSourceIndexingStatusAsync(Guid sourceId, SemanticIndexingStatus status, CancellationToken cancellationToken)
    {
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var src = await context.AcademicSources.FirstOrDefaultAsync(s => s.Id == sourceId, cancellationToken).ConfigureAwait(false);
        if (src is not null)
        {
            src.SemanticIndexingStatus = status;
            src.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<(Guid ResearcherId, string Title, bool IsArchived)> EnsureAuthorizedWorkspaceAsync(
        Guid workspaceId,
        bool requireEditable,
        CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        }

        await workspaceService.EnsureAuthorizedOwnerAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        await using var ctx = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var ws = await ctx.Workspaces
            .AsNoTracking()
            .Where(w => w.Id == workspaceId)
            .Select(w => new { w.Title, w.Status })
            .FirstAsync(cancellationToken)
            .ConfigureAwait(false);

        var isArchived = ws.Status == WorkspaceStatus.Archived;
        if (requireEditable && isArchived)
        {
            throw new InvalidOperationException("Archived workspaces are read-only. Restore the workspace before indexing.");
        }

        return (currentUser.ResearcherId.Value, ws.Title, isArchived);
    }

    private async Task<AiProviderConfigurationDto> ResolveEmbeddingConfigAsync(Guid workspaceId, CancellationToken cancellationToken)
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
                return new AiProviderConfigurationDto(
                    Id: profile.Id,
                    ResearcherId: profile.ResearcherId,
                    ProviderKind: kind,
                    HasApiKeyConfigured: isReady,
                    MaskedKeyHint: profile.MaskedCredentialHint,
                    GenerationModelId: string.Empty,
                    EmbeddingModelId: modelId,
                    EmbeddingDimensions: modelMeta?.EmbeddingDimensions,
                    EmbeddingModelRevision: profile.ConfigurationRevision,
                    LastConnectionStatus: profile.LastConnectionStatus,
                    LastConnectionMessage: profile.LastConnectionMessage,
                    LastTestedUtc: profile.LastTestedUtc,
                    RequestTimeoutSeconds: profile.TimeoutSeconds,
                    MaxRequestTokens: profile.MaxRequestTokens,
                    MaxConcurrentRequests: profile.MaxConcurrentRequests,
                    DailyRequestLimit: profile.DailyRequestLimit,
                    MonthlyEstimatedSpendLimitUsd: profile.MonthlyEstimatedSpendLimitUsd,
                    EnforceLocalLimits: profile.EnforceLocalLimits,
                    ConcurrencyVersion: profile.ConfigurationRevision,
                    UpdatedUtc: profile.LastTestedUtc ?? timeProvider.GetUtcNow().UtcDateTime);
            }

            var profiles = await profileService.ListForCurrentResearcherAsync(cancellationToken).ConfigureAwait(false);
            if (profiles.Count > 0)
            {
                return new AiProviderConfigurationDto(
                    Id: Guid.Empty,
                    ResearcherId: currentUser.ResearcherId ?? Guid.Empty,
                    ProviderKind: AiProviderKind.OpenAi,
                    HasApiKeyConfigured: false,
                    MaskedKeyHint: null,
                    GenerationModelId: string.Empty,
                    EmbeddingModelId: string.Empty,
                    EmbeddingDimensions: null,
                    EmbeddingModelRevision: 1,
                    LastConnectionStatus: AiConnectionStatus.NotConfigured,
                    LastConnectionMessage: "No embedding provider configured.",
                    LastTestedUtc: null,
                    RequestTimeoutSeconds: 60,
                    MaxRequestTokens: 4096,
                    MaxConcurrentRequests: 2,
                    DailyRequestLimit: null,
                    MonthlyEstimatedSpendLimitUsd: null,
                    EnforceLocalLimits: true,
                    ConcurrencyVersion: 1,
                    UpdatedUtc: timeProvider.GetUtcNow().UtcDateTime);
            }
        }

        var activeKind = await aiConfigService.GetActiveProviderKindAsync(cancellationToken).ConfigureAwait(false);
        return await aiConfigService.GetForCurrentResearcherAsync(activeKind, cancellationToken).ConfigureAwait(false);
    }

    private static EmbeddingIndexJobDto MapJobDto(EmbeddingIndexJob j) => new(
        j.Id, j.WorkspaceId, j.ProviderKind, j.EmbeddingModelId, j.EmbeddingModelRevision,
        j.Status, j.TotalDocuments, j.ProcessedDocuments, j.TotalChunks,
        j.ChunksEmbedded, j.ChunksReused, j.FailedChunks, j.TotalTokensUsed,
        j.ErrorSummary, j.StartedUtc, j.CompletedUtc);
}
