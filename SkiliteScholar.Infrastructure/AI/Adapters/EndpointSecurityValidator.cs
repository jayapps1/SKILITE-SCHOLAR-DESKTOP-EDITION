using System.Net;

namespace SkiliteScholar.Infrastructure.AI.Adapters;

/// <summary>
/// Validates user-configured AI provider endpoints against SSRF, plaintext credential transmission,
/// and cross-origin redirect credential leakage.
/// </summary>
public static class EndpointSecurityValidator
{
    public static (bool IsValid, string NormalizedUrl, string? ErrorMessage) ValidateBaseUrl(
        string? rawUrl,
        bool allowExplicitLocalHttp)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return (false, string.Empty, "API base URL is required.");
        }

        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri))
        {
            return (false, string.Empty, "API base URL must be a valid absolute URI.");
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return (false, string.Empty, "Embedded username/password credentials in URLs are not permitted.");
        }

        var isHttps = uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase);
        var isHttp = uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase);
        var isLoopback = uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
                         uri.Host.Equals("127.0.0.1", StringComparison.Ordinal) ||
                         uri.Host.Equals("::1", StringComparison.Ordinal) ||
                         uri.Host.Equals("[::1]", StringComparison.Ordinal);

        if (isHttps)
        {
            return (true, uri.ToString().TrimEnd('/'), null);
        }

        if (isHttp && isLoopback && allowExplicitLocalHttp)
        {
            return (true, uri.ToString().TrimEnd('/'), null);
        }

        if (isHttp && isLoopback)
        {
            return (false, string.Empty, "Local HTTP endpoints require explicit authorization (enable 'Allow local HTTP endpoint' for trusted local servers like Ollama).");
        }

        return (false, string.Empty, "Remote AI provider endpoints must use HTTPS.");
    }

    /// <summary>
    /// Creates an HttpClient with automatic redirects DISABLED so Authorization/API-key headers
    /// can never be leaked to an untrusted redirect target.
    /// </summary>
    public static HttpClient CreateSafeHttpClient(TimeSpan timeout, HttpMessageHandler? customHandler = null)
    {
        if (customHandler is not null)
        {
            return new HttpClient(customHandler, disposeHandler: false) { Timeout = timeout };
        }

        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        };
        return new HttpClient(handler, disposeHandler: true) { Timeout = timeout };
    }
}
