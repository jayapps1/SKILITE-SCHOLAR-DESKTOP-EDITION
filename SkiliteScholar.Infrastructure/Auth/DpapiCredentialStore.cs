using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using SkiliteScholar.Application.Abstractions.Storage;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Infrastructure.Caching;

namespace SkiliteScholar.Infrastructure.Auth;

/// <summary>
/// Windows DPAPI (<see cref="DataProtectionScope.CurrentUser"/>) protected credential store.
/// Stores encrypted blobs per researcher under <c>Profiles\{ResearcherId}\Credentials\</c>.
/// </summary>
/// <remarks>
/// Security note: CurrentUser DPAPI protects secrets at rest for the active Windows user account,
/// but does not provide complete cryptographic isolation between multiple local Skilite Scholar
/// profiles sharing the same Windows user account.
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class DpapiCredentialStore(IApplicationPaths paths) : ISecureCredentialStore
{
    private const string SessionFileName = "remembered-session.dpapi";

    public async Task SaveSecretAsync(Guid ownerId, string key, byte[] secretBytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(secretBytes);
        var (dir, path) = ResolveSecretPath(ownerId, key);
        Directory.CreateDirectory(dir);
        DiskCachePathValidator.ValidatePathWithinRoot(paths.ProfilesDirectory, path);

        var entropy = BuildEntropy(ownerId, key);
        var protectedBytes = ProtectedData.Protect(secretBytes, entropy, DataProtectionScope.CurrentUser);
        await WriteAtomicAsync(path, protectedBytes, cancellationToken).ConfigureAwait(false);
    }

    public async Task<byte[]?> TryReadSecretAsync(Guid ownerId, string key, CancellationToken cancellationToken = default)
    {
        var (_, path) = ResolveSecretPath(ownerId, key);
        DiskCachePathValidator.ValidatePathWithinRoot(paths.ProfilesDirectory, path);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var protectedBytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            var entropy = BuildEntropy(ownerId, key);
            return ProtectedData.Unprotect(protectedBytes, entropy, DataProtectionScope.CurrentUser);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public Task<bool> ExistsAsync(Guid ownerId, string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (_, path) = ResolveSecretPath(ownerId, key);
        DiskCachePathValidator.ValidatePathWithinRoot(paths.ProfilesDirectory, path);
        return Task.FromResult(File.Exists(path));
    }

    public Task DeleteSecretAsync(Guid ownerId, string key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (_, path) = ResolveSecretPath(ownerId, key);
        DiskCachePathValidator.ValidatePathWithinRoot(paths.ProfilesDirectory, path);
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        return Task.CompletedTask;
    }

    public Task DeleteAllForOwnerAsync(Guid ownerId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var dir = paths.GetResearcherCredentialsDirectory(ownerId);
        if (!Directory.Exists(dir))
        {
            return Task.CompletedTask;
        }

        DiskCachePathValidator.ValidatePathWithinRoot(paths.ProfilesDirectory, dir);
        Directory.Delete(dir, recursive: true);
        return Task.CompletedTask;
    }

    public async Task SaveRememberedSessionTokenAsync(string token, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new ArgumentException("Session token is required.", nameof(token));
        }

        Directory.CreateDirectory(paths.SettingsDirectory);
        var path = Path.Combine(paths.SettingsDirectory, SessionFileName);
        DiskCachePathValidator.ValidatePathWithinRoot(paths.SettingsDirectory, path);

        var bytes = Encoding.UTF8.GetBytes(token);
        var entropy = Encoding.UTF8.GetBytes("SkiliteScholar.RememberedSession.v1");
        var protectedBytes = ProtectedData.Protect(bytes, entropy, DataProtectionScope.CurrentUser);
        await WriteAtomicAsync(path, protectedBytes, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string?> TryReadRememberedSessionTokenAsync(CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(paths.SettingsDirectory, SessionFileName);
        if (!File.Exists(path))
        {
            return null;
        }

        DiskCachePathValidator.ValidatePathWithinRoot(paths.SettingsDirectory, path);
        try
        {
            var protectedBytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            var entropy = Encoding.UTF8.GetBytes("SkiliteScholar.RememberedSession.v1");
            var bytes = ProtectedData.Unprotect(protectedBytes, entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public Task ClearRememberedSessionTokenAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = Path.Combine(paths.SettingsDirectory, SessionFileName);
        if (File.Exists(path))
        {
            DiskCachePathValidator.ValidatePathWithinRoot(paths.SettingsDirectory, path);
            File.Delete(path);
        }

        return Task.CompletedTask;
    }

    private (string Directory, string FilePath) ResolveSecretPath(Guid ownerId, string key)
    {
        DiskCachePathValidator.ValidateKey(key);
        var dir = paths.GetResearcherCredentialsDirectory(ownerId);
        var stem = DiskCachePathValidator.ToSafeFileStem(key);
        return (dir, Path.Combine(dir, stem + ".dpapi"));
    }

    private static byte[] BuildEntropy(Guid ownerId, string key) =>
        Encoding.UTF8.GetBytes($"SkiliteScholar.Cred.v1:{ownerId:N}:{key.Trim()}");

    private static async Task WriteAtomicAsync(string targetPath, byte[] data, CancellationToken cancellationToken)
    {
        var dir = Path.GetDirectoryName(targetPath)!;
        var tempPath = Path.Combine(dir, $"{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(tempPath, data, cancellationToken).ConfigureAwait(false);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }

            throw;
        }
    }
}
