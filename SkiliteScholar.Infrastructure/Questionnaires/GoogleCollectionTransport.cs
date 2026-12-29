using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace SkiliteScholar.Infrastructure.Questionnaires;

/// <summary>A sanitised failure preserves uncertainty without exposing Google payloads or credentials.</summary>
public sealed class GoogleCollectionTransportException(string message, HttpStatusCode? status, bool outcomeUncertain)
    : Exception(message)
{
    public HttpStatusCode? Status { get; } = status;
    public bool OutcomeUncertain { get; } = outcomeUncertain;
}

/// <summary>
/// Authenticated Google-only REST transport. Reads have bounded retries; writes are never
/// automatically replayed because a lost response may follow a successful external mutation.
/// </summary>
public sealed class GoogleCollectionTransport(HttpClient client,
    Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    private const int MaximumResponseBytes = 20 * 1024 * 1024;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;

    public async Task<JsonDocument> SendAsync(HttpMethod method, Uri endpoint, string accessToken,
        string? body = null, CancellationToken cancellationToken = default)
    {
        if (endpoint.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(endpoint.UserInfo)
            || !endpoint.IsDefaultPort || endpoint.Fragment.Length != 0
            || !(endpoint.Host == "forms.googleapis.com" && endpoint.AbsolutePath.StartsWith("/v1/forms", StringComparison.Ordinal)
                || endpoint.Host == "sheets.googleapis.com" && endpoint.AbsolutePath.StartsWith("/v4/spreadsheets", StringComparison.Ordinal)
                || endpoint.Host == "www.googleapis.com" && endpoint.AbsolutePath.StartsWith("/drive/v3/files", StringComparison.Ordinal)))
            throw new ArgumentException("Only documented Google collection endpoints are permitted.", nameof(endpoint));
        if (string.IsNullOrWhiteSpace(accessToken)) throw new UnauthorizedAccessException("Reconnect Google before accessing this resource.");

        var read = method == HttpMethod.Get;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(method, endpoint);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                var transient = response.StatusCode == HttpStatusCode.TooManyRequests || (int)response.StatusCode >= 500;
                if (read && transient && attempt < 3)
                {
                    var retry = response.Headers.RetryAfter?.Delta
                        ?? (response.Headers.RetryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : TimeSpan.FromSeconds(Math.Pow(2, attempt)));
                    await _delay(TimeSpan.FromSeconds(Math.Clamp(retry.TotalSeconds, 0, 30)), cancellationToken).ConfigureAwait(false);
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                    throw new GoogleCollectionTransportException(response.StatusCode switch
                    {
                        HttpStatusCode.Unauthorized => "Google authorization expired or was revoked. Reconnect the destination account.",
                        HttpStatusCode.Forbidden => "Google denied access. Review account, file permissions and requested scopes.",
                        HttpStatusCode.NotFound => "The Google resource is unavailable to the connected account.",
                        HttpStatusCode.TooManyRequests => "Google rate limits prevented completion. Retry after the displayed operation has been reconciled.",
                        _ => "Google could not complete this operation. Review its saved status before retrying."
                    }, response.StatusCode, !read && (int)response.StatusCode >= 500);
                if (response.Content.Headers.ContentLength > MaximumResponseBytes)
                    throw new GoogleCollectionTransportException("The Google response exceeds the safe import size. No partial result was accepted.", response.StatusCode, !read);
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                using var buffer = new MemoryStream();
                var chunk = new byte[8192];
                int count;
                while ((count = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    if (buffer.Length + count > MaximumResponseBytes)
                        throw new GoogleCollectionTransportException("The Google response exceeds the safe import size. No partial result was accepted.", response.StatusCode, !read);
                    buffer.Write(chunk, 0, count);
                }
                return JsonDocument.Parse(buffer.Length == 0 ? "{}" : Encoding.UTF8.GetString(buffer.GetBuffer(), 0, checked((int)buffer.Length)));
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException
                || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                if (read && attempt < 3)
                {
                    await _delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), cancellationToken).ConfigureAwait(false);
                    continue;
                }
                throw new GoogleCollectionTransportException("Google could not be reached. Check the saved operation before retrying.", null, !read);
            }
            catch (OperationCanceledException) when (!read)
            {
                throw new GoogleCollectionTransportException("The operation stopped before its external outcome could be confirmed. Reconcile before retrying.", null, true);
            }
            catch (JsonException)
            {
                throw new GoogleCollectionTransportException("Google returned an unreadable result. No partial result was accepted.", null, !read);
            }
        }
    }
}
