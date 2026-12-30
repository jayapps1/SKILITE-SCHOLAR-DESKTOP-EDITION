using System.Text.Json;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Application.Writer;

namespace SkiliteScholar.Infrastructure.Writer;

/// <summary>
/// Atomic JSON file-backed checkpoint store inside each researcher + workspace's isolated storage directory.
/// Enforces strict researcher-profile isolation: rejects unauthenticated/locked sessions, never falls back
/// to <see cref="Guid.Empty"/>, and validates originating <see cref="DraftGenerationCheckpointDto.ResearcherId"/>
/// on every read and write so mid-flight session switches cannot leak checkpoints across researchers.
/// </summary>
public sealed class FileDraftGenerationCheckpointStore(
    IWorkspaceStorageService workspaceStorage,
    ICurrentUserContext currentUser) : IDraftGenerationCheckpointStore
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false
    };

    public async Task SaveCheckpointAsync(DraftGenerationCheckpointDto checkpoint, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        if (string.IsNullOrWhiteSpace(checkpoint.AccumulatedContent))
        {
            return;
        }

        var activeResearcherId = EnsureAuthenticatedResearcherId();
        var activeSession = currentUser.ActiveSessionId;
        if (checkpoint.ResearcherId != Guid.Empty && checkpoint.ResearcherId != activeResearcherId)
        {
            throw new UnauthorizedAccessException("Cannot persist draft checkpoint belonging to a different researcher profile.");
        }

        var scopedCheckpoint = checkpoint.ResearcherId == Guid.Empty
            ? checkpoint with { ResearcherId = activeResearcherId }
            : checkpoint;

        var dir = GetCheckpointDir(activeResearcherId, scopedCheckpoint.WorkspaceId);
        Directory.CreateDirectory(dir);
        var targetPath = GetCheckpointPath(activeResearcherId, scopedCheckpoint.WorkspaceId, scopedCheckpoint.SectionId);
        var tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";

        var json = JsonSerializer.Serialize(scopedCheckpoint, JsonOpts);
        await File.WriteAllTextAsync(tempPath, json, cancellationToken).ConfigureAwait(false);
        try { EnsureSameSession(activeResearcherId, activeSession); }
        catch { File.Delete(tempPath); throw; }
        File.Move(tempPath, targetPath, overwrite: true);
    }

    public async Task<DraftGenerationCheckpointDto?> GetLatestCheckpointAsync(
        Guid workspaceId,
        Guid sectionId,
        CancellationToken cancellationToken = default)
    {
        var activeResearcherId = TryGetAuthenticatedResearcherId();
        if (!activeResearcherId.HasValue) return null;
        var activeSession = currentUser.ActiveSessionId;

        var path = GetCheckpointPath(activeResearcherId.Value, workspaceId, sectionId);
        if (!File.Exists(path)) return null;

        try
        {
            var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            EnsureSameSession(activeResearcherId.Value, activeSession);
            var dto = JsonSerializer.Deserialize<DraftGenerationCheckpointDto>(json, JsonOpts);
            if (dto is null || dto.WorkspaceId != workspaceId || dto.SectionId != sectionId)
            {
                return null;
            }
            if (dto.ResearcherId != Guid.Empty && dto.ResearcherId != activeResearcherId.Value)
            {
                return null;
            }
            return dto;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (UnauthorizedAccessException) { throw; }
        catch
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<DraftGenerationCheckpointDto>> ListWorkspaceCheckpointsAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default)
    {
        var activeResearcherId = TryGetAuthenticatedResearcherId();
        if (!activeResearcherId.HasValue) return [];
        var activeSession = currentUser.ActiveSessionId;

        var dir = GetCheckpointDir(activeResearcherId.Value, workspaceId);
        if (!Directory.Exists(dir)) return [];

        var results = new List<DraftGenerationCheckpointDto>();
        foreach (var file in Directory.EnumerateFiles(dir, "sec_*.json"))
        {
            try
            {
                var json = await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false);
                EnsureSameSession(activeResearcherId.Value, activeSession);
                var dto = JsonSerializer.Deserialize<DraftGenerationCheckpointDto>(json, JsonOpts);
                if (dto is not null
                    && dto.WorkspaceId == workspaceId
                    && (dto.ResearcherId == Guid.Empty || dto.ResearcherId == activeResearcherId.Value))
                {
                    results.Add(dto);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (UnauthorizedAccessException) { throw; }
            catch
            {
                // Ignore corrupted checkpoint files safely
            }
        }

        EnsureSameSession(activeResearcherId.Value, activeSession);
        return results.OrderByDescending(c => c.LastUpdatedUtc).ToList();
    }

    public Task ClearCheckpointAsync(Guid workspaceId, Guid sectionId, CancellationToken cancellationToken = default)
    {
        var activeResearcherId = TryGetAuthenticatedResearcherId();
        if (!activeResearcherId.HasValue) return Task.CompletedTask;

        var path = GetCheckpointPath(activeResearcherId.Value, workspaceId, sectionId);
        if (File.Exists(path))
        {
            try { File.Delete(path); }
            catch { /* best-effort cleanup */ }
        }
        return Task.CompletedTask;
    }

    private Guid EnsureAuthenticatedResearcherId()
    {
        var id = TryGetAuthenticatedResearcherId();
        if (!id.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required to persist draft checkpoints.");
        }
        return id.Value;
    }

    private void EnsureSameSession(Guid owner, Guid? session)
    {
        if (TryGetAuthenticatedResearcherId() != owner || currentUser.ActiveSessionId != session)
            throw new UnauthorizedAccessException("The researcher session changed while recovery data was loading or saving.");
    }

    private Guid? TryGetAuthenticatedResearcherId()
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue || currentUser.ResearcherId.Value == Guid.Empty)
        {
            return null;
        }
        return currentUser.ResearcherId.Value;
    }

    private string GetCheckpointDir(Guid researcherId, Guid workspaceId)
        => Path.Combine(workspaceStorage.GetWorkspaceRootPath(researcherId, workspaceId), "DraftCheckpoints");

    private string GetCheckpointPath(Guid researcherId, Guid workspaceId, Guid sectionId)
        => Path.Combine(GetCheckpointDir(researcherId, workspaceId), $"sec_{sectionId:N}.json");
}
