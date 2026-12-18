using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using SkiliteScholar.Cloud.Application.Storage;
using SkiliteScholar.Cloud.Domain.Storage;

namespace SkiliteScholar.Cloud.Infrastructure.Storage;

/// <summary>
/// Local filesystem object storage provider for development.
/// Enforces strict server-controlled key validation, atomic temp-file writes, and zero path traversal.
/// </summary>
public class LocalFilesystemObjectStorageService : ICloudObjectStorageService
{
    protected readonly string RootDirectory;

    public LocalFilesystemObjectStorageService(IOptions<CloudStorageOptions> options)
        : this(ResolveRoot(options.Value.LocalRootPath))
    {
    }

    protected LocalFilesystemObjectStorageService(string rootDirectory)
    {
        RootDirectory = Path.GetFullPath(rootDirectory);
        Directory.CreateDirectory(RootDirectory);
    }

    public virtual string ProviderName => "LocalFilesystem";
    public virtual bool IsConfigured => true;

    public async Task<(long WrittenBytes, string Sha256Hex)> PutObjectAsync(
        string objectKey,
        Stream content,
        CancellationToken cancellationToken = default)
    {
        var fullPath = ResolveSafePath(objectKey);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

        var tempPath = fullPath + $".tmp.{Guid.NewGuid():N}";
        long written = 0;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        try
        {
            await using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await fs.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    sha.AppendData(buffer, 0, read);
                    written += read;
                }
                await fs.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, fullPath, overwrite: true);
            return (written, Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant());
        }
        catch
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* ignore temp cleanup */ }
            throw;
        }
    }

    public Task<Stream?> OpenReadAsync(string objectKey, CancellationToken cancellationToken = default)
    {
        var fullPath = ResolveSafePath(objectKey);
        if (!File.Exists(fullPath)) return Task.FromResult<Stream?>(null);
        Stream fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        return Task.FromResult<Stream?>(fs);
    }

    public Task<bool> ExistsAsync(string objectKey, CancellationToken cancellationToken = default)
    {
        var fullPath = ResolveSafePath(objectKey);
        return Task.FromResult(File.Exists(fullPath));
    }

    public Task DeleteObjectAsync(string objectKey, CancellationToken cancellationToken = default)
    {
        var fullPath = ResolveSafePath(objectKey);
        if (File.Exists(fullPath)) File.Delete(fullPath);
        return Task.CompletedTask;
    }

    protected string ResolveSafePath(string objectKey)
    {
        if (string.IsNullOrWhiteSpace(objectKey))
        {
            throw new ArgumentException("Object key is required.", nameof(objectKey));
        }

        var normalized = objectKey.Replace('\\', '/').TrimStart('/');
        if (normalized.Contains("..", StringComparison.Ordinal) ||
            normalized.Contains(':', StringComparison.Ordinal) ||
            Path.IsPathRooted(normalized))
        {
            throw new InvalidOperationException("Rejected unsafe object storage key.");
        }

        var combined = Path.GetFullPath(Path.Combine(RootDirectory, normalized.Replace('/', Path.DirectorySeparatorChar)));
        var rootWithSep = RootDirectory.EndsWith(Path.DirectorySeparatorChar) ? RootDirectory : RootDirectory + Path.DirectorySeparatorChar;
        if (!combined.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Object storage path escaped root boundary.");
        }

        return combined;
    }

    private static string ResolveRoot(string? configuredPath)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            return Path.IsPathRooted(configuredPath)
                ? configuredPath
                : Path.Combine(AppContext.BaseDirectory, configuredPath);
        }

        return Path.Combine(Path.GetTempPath(), "SkiliteScholarCloudStorageDev");
    }
}

/// <summary>
/// Isolated temporary filesystem object storage provider for automated tests.
/// </summary>
public sealed class TemporaryObjectStorageService()
    : LocalFilesystemObjectStorageService(Path.Combine(Path.GetTempPath(), $"skilite_cloud_obj_{Guid.NewGuid():N}")), IDisposable
{
    public override string ProviderName => "TemporaryTestStorage";

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(RootDirectory))
            {
                Directory.Delete(RootDirectory, recursive: true);
            }
        }
        catch
        {
            // Ignore transient test cleanup lock
        }
    }
}

/// <summary>
/// Production-ready configurable S3-compatible object storage provider using AWS Signature Version 4.
/// Supports private buckets, HTTPS transport, and optional AES-256 server-side encryption at rest.
/// </summary>
public sealed class S3CompatibleObjectStorageService(IOptions<CloudStorageOptions> options) : ICloudObjectStorageService
{
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromMinutes(3) };

    public string ProviderName => "S3Compatible";

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(options.Value.S3EndpointUrl) &&
        !string.IsNullOrWhiteSpace(options.Value.S3BucketName) &&
        !string.IsNullOrWhiteSpace(options.Value.S3AccessKey) &&
        !string.IsNullOrWhiteSpace(options.Value.S3SecretKey);

    public async Task<(long WrittenBytes, string Sha256Hex)> PutObjectAsync(string objectKey, Stream content, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        using var ms = new MemoryStream();
        await content.CopyToAsync(ms, cancellationToken).ConfigureAwait(false);
        var bytes = ms.ToArray();
        var shaHex = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        using var req = BuildSignedRequest(HttpMethod.Put, objectKey, shaHex, bytes);
        if (options.Value.S3UseServerSideEncryption)
        {
            req.Headers.TryAddWithoutValidation("x-amz-server-side-encryption", "AES256");
        }

        using var resp = await SharedHttp.SendAsync(req, cancellationToken).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        return (bytes.LongLength, shaHex);
    }

    public async Task<Stream?> OpenReadAsync(string objectKey, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        var emptyHash = Convert.ToHexString(SHA256.HashData([])).ToLowerInvariant();
        using var req = BuildSignedRequest(HttpMethod.Get, objectKey, emptyHash, null);
        var resp = await SharedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            resp.Dispose();
            return null;
        }
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> ExistsAsync(string objectKey, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        var emptyHash = Convert.ToHexString(SHA256.HashData([])).ToLowerInvariant();
        using var req = BuildSignedRequest(HttpMethod.Head, objectKey, emptyHash, null);
        using var resp = await SharedHttp.SendAsync(req, cancellationToken).ConfigureAwait(false);
        return resp.IsSuccessStatusCode;
    }

    public async Task DeleteObjectAsync(string objectKey, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        var emptyHash = Convert.ToHexString(SHA256.HashData([])).ToLowerInvariant();
        using var req = BuildSignedRequest(HttpMethod.Delete, objectKey, emptyHash, null);
        using var resp = await SharedHttp.SendAsync(req, cancellationToken).ConfigureAwait(false);
        if (resp.StatusCode != HttpStatusCode.NotFound) resp.EnsureSuccessStatusCode();
    }

    private void EnsureConfigured()
    {
        if (!IsConfigured)
        {
            throw new InvalidOperationException("S3-compatible object storage is not configured (set CloudStorage:S3EndpointUrl, S3BucketName, S3AccessKey, S3SecretKey).");
        }
    }

    private HttpRequestMessage BuildSignedRequest(HttpMethod method, string objectKey, string payloadSha256Hex, byte[]? body)
    {
        var opts = options.Value;
        var endpoint = opts.S3EndpointUrl!.TrimEnd('/');
        var bucket = opts.S3BucketName!.Trim('/');
        var cleanKey = objectKey.TrimStart('/');
        var uri = new Uri($"{endpoint}/{bucket}/{cleanKey}");

        var now = DateTime.UtcNow;
        var amzDate = now.ToString("yyyyMMddTHHmmssZ");
        var dateStamp = now.ToString("yyyyMMdd");
        var host = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";

        var canonicalHeaders = $"host:{host}\nx-amz-content-sha256:{payloadSha256Hex}\nx-amz-date:{amzDate}\n";
        const string signedHeaders = "host;x-amz-content-sha256;x-amz-date";
        var canonicalRequest = $"{method.Method}\n{uri.AbsolutePath}\n\n{canonicalHeaders}\n{signedHeaders}\n{payloadSha256Hex}";
        var canonicalHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalRequest))).ToLowerInvariant();

        var scope = $"{dateStamp}/{opts.S3Region}/s3/aws4_request";
        var stringToSign = $"AWS4-HMAC-SHA256\n{amzDate}\n{scope}\n{canonicalHash}";

        var kDate = Hmac(Encoding.UTF8.GetBytes("AWS4" + opts.S3SecretKey!), dateStamp);
        var kRegion = Hmac(kDate, opts.S3Region);
        var kService = Hmac(kRegion, "s3");
        var kSigning = Hmac(kService, "aws4_request");
        var signature = Convert.ToHexString(Hmac(kSigning, stringToSign)).ToLowerInvariant();

        var req = new HttpRequestMessage(method, uri);
        req.Headers.Host = host;
        req.Headers.TryAddWithoutValidation("x-amz-date", amzDate);
        req.Headers.TryAddWithoutValidation("x-amz-content-sha256", payloadSha256Hex);
        req.Headers.TryAddWithoutValidation("Authorization", $"AWS4-HMAC-SHA256 Credential={opts.S3AccessKey}/{scope}, SignedHeaders={signedHeaders}, Signature={signature}");
        if (body is not null) req.Content = new ByteArrayContent(body);
        return req;
    }

    private static byte[] Hmac(byte[] key, string data) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data));
}

/// <summary>
/// Extensible malware scanning contract placeholder.
/// Explicitly discloses that production antivirus/malware scanning is not configured in local dev/test.
/// </summary>
public sealed class UnconfiguredMalwareScannerService : IMalwareScannerService
{
    public string DisclosureMessage =>
        "Production malware scanning is not configured in this environment. File extension, MIME, size, and SHA-256 integrity checks are active.";

    public Task<MalwareScanResult> ScanAsync(Stream content, string fileName, CancellationToken cancellationToken = default) =>
        Task.FromResult(new MalwareScanResult(MalwareScanStatus.NotConfigured, DisclosureMessage));
}
