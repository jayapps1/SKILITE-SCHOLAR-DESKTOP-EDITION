using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Storage;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Infrastructure.Caching;

namespace SkiliteScholar.Infrastructure.Workspaces;

/// <summary>
/// Manages GUID-based, researcher-scoped workspace directories under
/// <c>%LOCALAPPDATA%\SkiliteScholar\Workspaces\{ResearcherId}\{WorkspaceId}\</c>.
/// Rejects path traversal, symbolic links and directory junctions.
/// </summary>
public sealed class WorkspaceStorageService(
    IApplicationPaths paths,
    ILogger<WorkspaceStorageService> logger) : IWorkspaceStorageService
{
    private static readonly string[] RequiredSubdirectories =
    [
        "Sources",
        "Templates",
        "Evidence",
        "Diagrams",
        "Images",
        "Exports"
    ];

    public IReadOnlyList<string> SubdirectoryNames => RequiredSubdirectories;

    public string GetWorkspaceRootPath(Guid researcherId, Guid workspaceId)
    {
        var path = paths.GetWorkspaceDirectory(researcherId, workspaceId);
        return DiskCachePathValidator.ValidatePathWithinRoot(paths.WorkspacesDirectory, path);
    }

    public Task<string> EnsureWorkspaceDirectoriesAsync(Guid researcherId, Guid workspaceId, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var researcherDir = paths.GetResearcherWorkspacesDirectory(researcherId);
            Directory.CreateDirectory(researcherDir);
            DiskCachePathValidator.ValidatePathWithinRoot(paths.WorkspacesDirectory, researcherDir);

            var workspaceRoot = GetWorkspaceRootPath(researcherId, workspaceId);
            Directory.CreateDirectory(workspaceRoot);
            DiskCachePathValidator.ValidatePathWithinRoot(paths.WorkspacesDirectory, workspaceRoot);

            foreach (var sub in RequiredSubdirectories)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var subPath = Path.Combine(workspaceRoot, sub);
                DiskCachePathValidator.ValidatePathWithinRoot(workspaceRoot, subPath);
                Directory.CreateDirectory(subPath);
            }

            return workspaceRoot;
        }, cancellationToken);
    }

    public Task<long> CalculateStorageBytesAsync(Guid researcherId, Guid workspaceId, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var workspaceRoot = GetWorkspaceRootPath(researcherId, workspaceId);
            if (!Directory.Exists(workspaceRoot) || DiskCachePathValidator.IsReparsePoint(workspaceRoot))
            {
                return 0L;
            }

            long total = 0;
            var stack = new Stack<string>();
            stack.Push(workspaceRoot);

            while (stack.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var dir = stack.Pop();

                try
                {
                    foreach (var file in Directory.EnumerateFiles(dir))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!DiskCachePathValidator.IsReparsePoint(file))
                        {
                            total += new FileInfo(file).Length;
                        }
                    }

                    foreach (var sub in Directory.EnumerateDirectories(dir))
                    {
                        if (!DiskCachePathValidator.IsReparsePoint(sub))
                        {
                            stack.Push(sub);
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logger.LogDebug(ex, "Skipped inaccessible entry while measuring workspace storage");
                }
            }

            return total;
        }, cancellationToken);
    }

    public Task<WorkspaceDirectoryCleanupResult> DeleteWorkspaceDirectoryAsync(Guid researcherId, Guid workspaceId, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var workspaceRoot = GetWorkspaceRootPath(researcherId, workspaceId);
            if (!Directory.Exists(workspaceRoot))
            {
                return new WorkspaceDirectoryCleanupResult(true, 0, null);
            }

            DiskCachePathValidator.ValidatePathWithinRoot(paths.WorkspacesDirectory, workspaceRoot);
            var lockedCount = DeleteContentsSafely(workspaceRoot, cancellationToken);

            try
            {
                if (lockedCount == 0 && Directory.Exists(workspaceRoot) && !Directory.EnumerateFileSystemEntries(workspaceRoot).Any())
                {
                    Directory.Delete(workspaceRoot, recursive: false);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lockedCount++;
                logger.LogWarning(ex, "Could not remove workspace root folder for {WorkspaceId}", workspaceId);
            }

            if (lockedCount > 0)
            {
                return new WorkspaceDirectoryCleanupResult(
                    Succeeded: false,
                    RemainingLockedFiles: lockedCount,
                    ErrorMessage: $"{lockedCount} file(s) or folder(s) in the workspace directory were in use and could not be deleted. Close any open files and retry cleanup manually if needed.");
            }

            return new WorkspaceDirectoryCleanupResult(true, 0, null);
        }, cancellationToken);
    }

    private int DeleteContentsSafely(string directory, CancellationToken cancellationToken)
    {
        if (DiskCachePathValidator.IsReparsePoint(directory))
        {
            return 1;
        }

        var locked = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    DiskCachePathValidator.ValidatePathWithinRoot(paths.WorkspacesDirectory, file);
                    File.Delete(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    locked++;
                    logger.LogDebug(ex, "Locked file skipped during workspace deletion");
                }
            }

            foreach (var sub in Directory.EnumerateDirectories(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (DiskCachePathValidator.IsReparsePoint(sub))
                {
                    locked++;
                    continue;
                }

                locked += DeleteContentsSafely(sub, cancellationToken);
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(sub).Any())
                    {
                        Directory.Delete(sub, recursive: false);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    locked++;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            locked++;
        }

        return locked;
    }
}
