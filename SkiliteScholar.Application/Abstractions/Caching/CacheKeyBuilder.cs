using System.Security.Cryptography;
using System.Text;

namespace SkiliteScholar.Application.Abstractions.Caching;

/// <summary>
/// Builds deterministic, workspace-isolated cache keys for Phase 1A and upcoming research modules
/// (including RAG retrieval, Research Context Engine, templates and Mermaid diagrams).
/// </summary>
/// <remarks>
/// RAG and workspace-scoped keys always embed the workspace ID so cached results are never shared
/// across workspaces.
/// </remarks>
public static class CacheKeyBuilder
{
    public static string ForResearcher(Guid researcherId, Guid? workspaceId, CacheCategory category, string key)
    {
        EnsureNotEmpty(researcherId, nameof(researcherId));
        var wsSegment = workspaceId is { } id && id != Guid.Empty ? id.ToString("N") : "none";
        return $"researcher:{researcherId:N}:workspace:{wsSegment}:category:{category.ToString().ToLowerInvariant()}:key:{NormalizeSegment(key)}";
    }

    public static string ForWorkspace(Guid workspaceId, string area, string identifier)
    {
        EnsureWorkspaceId(workspaceId);
        return $"ws:{workspaceId:N}:{NormalizeSegment(area)}:{NormalizeSegment(identifier)}";
    }

    public static string ForDocumentPreview(Guid workspaceId, Guid sourceId, string documentContentHash, int sourceRevision)
    {
        EnsureWorkspaceId(workspaceId);
        EnsureNotEmpty(sourceId, nameof(sourceId));
        return $"ws:{workspaceId:N}:doc:{sourceId:N}:rev:{sourceRevision}:hash:{NormalizeSegment(documentContentHash)}";
    }

    public static string ForResearchContext(Guid workspaceId, int templateRevision, int researchContextRevision)
    {
        EnsureWorkspaceId(workspaceId);
        return $"ws:{workspaceId:N}:ctx:tpl:{templateRevision}:rev:{researchContextRevision}";
    }

    public static string ForRagRetrieval(
        Guid workspaceId,
        int sourceRevision,
        int researchContextRevision,
        string embeddingModelId,
        string retrievalConfigurationHash,
        string queryHash)
    {
        EnsureWorkspaceId(workspaceId);
        return string.Join(':',
            "ws", workspaceId.ToString("N"),
            "rag",
            "srev", sourceRevision.ToString(),
            "crev", researchContextRevision.ToString(),
            "model", NormalizeSegment(embeddingModelId),
            "cfg", NormalizeSegment(retrievalConfigurationHash),
            "q", NormalizeSegment(queryHash));
    }

    public static string ForDiagramRender(Guid workspaceId, string diagramContentHash, string format = "svg")
    {
        EnsureWorkspaceId(workspaceId);
        return $"ws:{workspaceId:N}:diagram:{NormalizeSegment(diagramContentHash)}:{NormalizeSegment(format)}";
    }

    /// <summary>
    /// Computes a stable SHA-256 hex digest suitable for content hashes and retrieval config fingerprints.
    /// </summary>
    public static string ComputeContentHash(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(content));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void EnsureWorkspaceId(Guid workspaceId)
    {
        if (workspaceId == Guid.Empty)
        {
            throw new ArgumentException("A non-empty workspace ID is required for workspace-isolated cache keys.", nameof(workspaceId));
        }
    }

    private static void EnsureNotEmpty(Guid id, string paramName)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Identifier must not be empty.", paramName);
        }
    }

    private static string NormalizeSegment(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Cache key segment must not be empty.", nameof(value));
        }

        return value.Trim().Replace(':', '_').Replace('/', '_').Replace('\\', '_');
    }
}
