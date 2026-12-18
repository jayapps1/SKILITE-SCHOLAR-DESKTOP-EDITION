using System.Security.Cryptography;
using System.Text;

namespace SkiliteScholar.Infrastructure.Caching;

/// <summary>
/// Validates cache keys and filesystem paths to prevent path traversal, symlink/junction escapes,
/// and accidental modification of permanent research data outside the cache root.
/// </summary>
public static class DiskCachePathValidator
{
    public static void ValidateKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new ArgumentException("Cache key must not be empty.", nameof(key));
        }

        if (key.Contains("..", StringComparison.Ordinal)
            || key.Contains('/')
            || key.Contains('\\')
            || key.Contains('\0')
            || key.Any(char.IsControl)
            || Path.IsPathRooted(key))
        {
            throw new ArgumentException("Cache key contains invalid path characters or traversal sequences.", nameof(key));
        }
    }

    /// <summary>
    /// Maps a validated cache key to a deterministic, filesystem-safe stem (SHA-256 hex).
    /// </summary>
    public static string ToSafeFileStem(string key)
    {
        ValidateKey(key);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key.Trim()));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>
    /// Ensures <paramref name="candidatePath"/> resolves strictly inside <paramref name="allowedRoot"/>
    /// and that neither the target nor any intermediate directory up to the root is a reparse point
    /// (symbolic link or directory junction).
    /// </summary>
    public static string ValidatePathWithinRoot(string allowedRoot, string candidatePath)
    {
        if (string.IsNullOrWhiteSpace(allowedRoot))
        {
            throw new ArgumentException("Allowed root directory is required.", nameof(allowedRoot));
        }

        if (string.IsNullOrWhiteSpace(candidatePath))
        {
            throw new ArgumentException("Candidate path is required.", nameof(candidatePath));
        }

        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(allowedRoot));
        var fullCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidatePath));

        var prefix = fullRoot + Path.DirectorySeparatorChar;
        if (!fullCandidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException($"Path '{candidatePath}' is outside the allowed cache root.");
        }

        // Check every existing path segment from candidate up to root for reparse points (symlinks/junctions).
        var current = fullCandidate;
        while (!string.IsNullOrEmpty(current) && current.Length >= fullRoot.Length)
        {
            if (IsReparsePoint(current))
            {
                throw new UnauthorizedAccessException($"Path '{candidatePath}' traverses a symbolic link or junction, which is not permitted.");
            }

            if (string.Equals(current, fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            current = Path.GetDirectoryName(current);
        }

        return fullCandidate;
    }

    public static bool IsReparsePoint(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                return false;
            }

            var attrs = File.GetAttributes(path);
            return (attrs & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Treat inaccessible entries conservatively as unsafe to traverse.
            return true;
        }
    }
}
