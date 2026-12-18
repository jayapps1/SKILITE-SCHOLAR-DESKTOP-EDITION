using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Cloud;
using SkiliteScholar.Domain.AI;

namespace SkiliteScholar.Infrastructure.Cloud;

/// <summary>
/// HTTP client communicating exclusively with the configured Skilite Cloud Gateway base URL.
/// Rejects arbitrary untrusted endpoint URLs and never logs tokens, prompts, or generated text.
/// </summary>
public sealed class CloudGatewayClient : ICloudAiGatewayClient, IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;
    private readonly CloudGatewayClientOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<CloudGatewayClient> _logger;

    public CloudGatewayClient(
        CloudGatewayClientOptions options,
        TimeProvider timeProvider,
        ILogger<CloudGatewayClient> logger,
        HttpClient? httpClient = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _timeProvider = timeProvider;
        _logger = logger;

        ValidateTrustedBaseUrl(options.BaseUrl);
        GatewayBaseUrl = options.BaseUrl.TrimEnd('/');

        if (httpClient is not null)
        {
            _http = httpClient;
            _ownsHttpClient = false;
        }
        else
        {
            _http = new HttpClient
            {
                BaseAddress = new Uri(GatewayBaseUrl + "/"),
                Timeout = TimeSpan.FromSeconds(Math.Clamp(options.RequestTimeoutSeconds, 10, 180))
            };
            _ownsHttpClient = true;
        }
    }

    public string GatewayBaseUrl { get; }

    public async Task<(bool Succeeded, Guid ConnectionId, string DeviceSessionToken, DateTime ExpiresUtc, CloudAccountInfoDto? Account, CloudEntitlementInfoDto? Entitlement, string? Error)>
        LinkDeviceAsync(string oidcAccessToken, string deviceName, string deviceFingerprint, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(oidcAccessToken))
        {
            return (false, Guid.Empty, string.Empty, default, null, null, "A verified online OIDC access token is required.");
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, BuildUri("api/v1/account/devices/link"))
        {
            Content = JsonContent.Create(new { deviceName, deviceFingerprint })
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", oidcAccessToken.Trim());

        try
        {
            using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                var err = await TryReadErrorMessageAsync(resp, cancellationToken).ConfigureAwait(false);
                return (false, Guid.Empty, string.Empty, default, null, null, err ?? $"Cloud linking rejected (HTTP {(int)resp.StatusCode}).");
            }

            var payload = await resp.Content.ReadFromJsonAsync<LinkResponseWire>(JsonOpts, cancellationToken).ConfigureAwait(false);
            if (payload is null || string.IsNullOrWhiteSpace(payload.DeviceSessionToken))
            {
                return (false, Guid.Empty, string.Empty, default, null, null, "Cloud gateway returned an empty device session.");
            }

            var acct = payload.Account is null ? null : new CloudAccountInfoDto(
                payload.Account.CloudAccountId, payload.Account.Email, payload.Account.DisplayName,
                payload.Account.PlanTier.ToString(), payload.Account.Status.ToString(), payload.Account.CreatedUtc);

            var ent = payload.Entitlement is null ? null : MapEntitlement(payload.Entitlement);

            return (true, payload.ConnectionId, payload.DeviceSessionToken, payload.ExpiresUtc, acct, ent, null);
        }
        catch (HttpRequestException)
        {
            return (false, Guid.Empty, string.Empty, default, null, null, "Skilite Cloud backend is currently unreachable.");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (false, Guid.Empty, string.Empty, default, null, null, "Cloud linking request timed out.");
        }
    }

    public async Task<DevicePopChallengeInfo?> RequestDevicePopChallengeAsync(
        string deviceFingerprint,
        string publicKeyThumbprint,
        CancellationToken cancellationToken = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, BuildUri("api/v1/account/devices/challenge"))
        {
            Content = JsonContent.Create(new { deviceFingerprint, publicKeyThumbprint })
        };

        try
        {
            using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadFromJsonAsync<DevicePopChallengeInfo>(JsonOpts, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Could not request device proof-of-possession challenge from Skilite Cloud.");
            return null;
        }
    }

    public async Task<(bool Succeeded, bool IsNewAccount, Guid ConnectionId, string DeviceSessionToken, DateTime ExpiresUtc, CloudAccountInfoDto? Account, CloudEntitlementInfoDto? Entitlement, string? Error)>
        AuthenticateDeviceWithProofOfPossessionAsync(
            Guid challengeId,
            string deviceName,
            string deviceFingerprint,
            string publicKeySpkiBase64,
            string signatureBase64,
            DevicePopProfileHints? profileHints = null,
            CancellationToken cancellationToken = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, BuildUri("api/v1/account/devices/authenticate-key"))
        {
            Content = JsonContent.Create(new
            {
                challengeId,
                deviceName,
                deviceFingerprint,
                publicKeySpkiBase64,
                signatureBase64,
                displayName = profileHints?.DisplayName,
                email = profileHints?.Email,
                unverifiedProfilePhone = profileHints?.UnverifiedProfilePhone
            })
        };

        try
        {
            using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                var err = await TryReadErrorMessageAsync(resp, cancellationToken).ConfigureAwait(false);
                return (false, false, Guid.Empty, string.Empty, default, null, null,
                    err ?? "Could not establish an authenticated cloud device session.");
            }

            var payload = await resp.Content.ReadFromJsonAsync<DevicePopWireResponse>(JsonOpts, cancellationToken).ConfigureAwait(false);
            if (payload is null || !payload.Succeeded || string.IsNullOrWhiteSpace(payload.DeviceSessionToken))
            {
                return (false, false, Guid.Empty, string.Empty, default, null, null,
                    payload?.ErrorMessage ?? "Cloud server returned an invalid device session.");
            }

            var acct = payload.Account is null ? null : new CloudAccountInfoDto(
                payload.Account.CloudAccountId, payload.Account.Email, payload.Account.DisplayName,
                payload.Account.PlanTier.ToString(), payload.Account.Status.ToString(), payload.Account.CreatedUtc);

            var ent = payload.Entitlement is null ? null : MapEntitlement(payload.Entitlement);

            return (true, payload.IsNewCloudAccount, payload.ConnectionId ?? Guid.Empty, payload.DeviceSessionToken,
                payload.ExpiresUtc ?? DateTime.UtcNow.AddDays(30), acct, ent, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Cryptographic device enrollment/authentication failed due to connectivity error.");
            return (false, false, Guid.Empty, string.Empty, default, null, null, "Skilite Cloud backend is currently unreachable.");
        }
    }

    private sealed record DevicePopWireResponse(
        bool Succeeded,
        bool IsNewCloudAccount,
        Guid? ConnectionId,
        string? DeviceSessionToken,
        DateTime? ExpiresUtc,
        AccountWire? Account,
        EntitlementWire? Entitlement,
        string? ErrorCode,
        string? ErrorMessage);

    public async Task<CloudAccountInfoDto?> GetAccountProfileAsync(string deviceSessionToken, CancellationToken cancellationToken = default)
    {
        using var req = CreateDeviceRequest(HttpMethod.Get, "api/v1/account/me", deviceSessionToken);
        using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) throw new UnauthorizedAccessException("Cloud session expired or revoked.");
        if (!resp.IsSuccessStatusCode) return null;

        var wire = await resp.Content.ReadFromJsonAsync<AccountWire>(JsonOpts, cancellationToken).ConfigureAwait(false);
        return wire is null ? null : new CloudAccountInfoDto(
            wire.CloudAccountId, wire.Email, wire.DisplayName, wire.PlanTier.ToString(), wire.Status.ToString(), wire.CreatedUtc);
    }

    public async Task<CloudEntitlementInfoDto?> GetEntitlementAsync(string deviceSessionToken, CancellationToken cancellationToken = default)
    {
        using var req = CreateDeviceRequest(HttpMethod.Get, "api/v1/account/entitlements", deviceSessionToken);
        using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) throw new UnauthorizedAccessException("Cloud session expired or revoked.");
        if (!resp.IsSuccessStatusCode) return null;

        var wire = await resp.Content.ReadFromJsonAsync<EntitlementWire>(JsonOpts, cancellationToken).ConfigureAwait(false);
        return wire is null ? null : MapEntitlement(wire);
    }

    public async Task<IReadOnlyList<CloudDeviceInfoDto>> ListDevicesAsync(string deviceSessionToken, CancellationToken cancellationToken = default)
    {
        using var req = CreateDeviceRequest(HttpMethod.Get, "api/v1/account/devices", deviceSessionToken);
        using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) throw new UnauthorizedAccessException("Cloud session expired or revoked.");
        if (!resp.IsSuccessStatusCode) return [];

        var list = await resp.Content.ReadFromJsonAsync<List<DeviceWire>>(JsonOpts, cancellationToken).ConfigureAwait(false) ?? [];
        return list.Select(d => new CloudDeviceInfoDto(d.ConnectionId, d.DeviceName, d.Status.ToString(), d.IssuedUtc, d.ExpiresUtc, d.LastUsedUtc, d.RevokedUtc)).ToList();
    }

    public async Task<bool> RevokeDeviceAsync(string deviceSessionToken, Guid connectionId, CancellationToken cancellationToken = default)
    {
        using var req = CreateDeviceRequest(HttpMethod.Post, $"api/v1/account/devices/{connectionId:D}/revoke", deviceSessionToken);
        using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
        return resp.IsSuccessStatusCode;
    }

    public async Task<bool> DisconnectCurrentDeviceAsync(string deviceSessionToken, CancellationToken cancellationToken = default)
    {
        using var req = CreateDeviceRequest(HttpMethod.Post, "api/v1/account/devices/disconnect", deviceSessionToken);
        try
        {
            using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Server-side disconnect call could not complete (offline or already revoked).");
            return false;
        }
    }

    public async Task<IReadOnlyList<AiModelDescriptor>> GetManagedModelsAsync(string deviceSessionToken, CancellationToken cancellationToken = default)
    {
        using var req = CreateDeviceRequest(HttpMethod.Get, "api/v1/ai/models", deviceSessionToken);
        using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) throw new UnauthorizedAccessException("Cloud session expired or revoked.");
        if (!resp.IsSuccessStatusCode) return [];

        var list = await resp.Content.ReadFromJsonAsync<List<ModelWire>>(JsonOpts, cancellationToken).ConfigureAwait(false) ?? [];
        return list.Select(m => new AiModelDescriptor(
            m.ModelId,
            string.Equals(m.Capability, "Embedding", StringComparison.OrdinalIgnoreCase) ? AiModelCapability.Embedding : AiModelCapability.TextGeneration,
            m.Provider,
            m.DefaultEmbeddingDimensions)).ToList();
    }

    public async Task<CloudConnectionTestOutcome> TestConnectionAsync(string deviceSessionToken, CancellationToken cancellationToken = default)
    {
        var testedUtc = _timeProvider.GetUtcNow().UtcDateTime;
        using var req = CreateDeviceRequest(HttpMethod.Post, "api/v1/ai/connection-test", deviceSessionToken);
        try
        {
            using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new CloudConnectionTestOutcome(false, "Session Expired / Revoked", "Your Skilite Cloud session is no longer valid. Reconnect your account.", "Unknown", false, 0, testedUtc);
            }

            if (!resp.IsSuccessStatusCode)
            {
                var err = await TryReadErrorMessageAsync(resp, cancellationToken).ConfigureAwait(false);
                return new CloudConnectionTestOutcome(false, "Gateway Error", err ?? $"HTTP {(int)resp.StatusCode}", "Unknown", false, 0, testedUtc);
            }

            var wire = await resp.Content.ReadFromJsonAsync<ConnectionTestWire>(JsonOpts, cancellationToken).ConfigureAwait(false);
            if (wire is null)
            {
                return new CloudConnectionTestOutcome(false, "Invalid Response", "Cloud gateway returned an empty test response.", "Unknown", false, 0, testedUtc);
            }

            return new CloudConnectionTestOutcome(wire.Succeeded, wire.Status, wire.Message, wire.PlanTier.ToString(), wire.ManagedAiEnabled, wire.AvailableModelsCount, wire.TestedUtc);
        }
        catch (HttpRequestException)
        {
            return new CloudConnectionTestOutcome(false, "Offline", "Skilite Cloud backend is unreachable. Offline research and Personal API remain available.", "Offline", false, 0, testedUtc);
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new CloudConnectionTestOutcome(false, "Timeout", "Connection test to Skilite Cloud timed out.", "Unknown", false, 0, testedUtc);
        }
    }

    public async Task<AiGenerationResponse> GenerateTextAsync(
        string deviceSessionToken,
        AiGenerationRequest request,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        using var req = CreateDeviceRequest(HttpMethod.Post, "api/v1/ai/generate", deviceSessionToken);
        req.Content = JsonContent.Create(new
        {
            idempotencyKey = request.RequestId.ToString("N"),
            modelId = request.ModelId ?? "gpt-4o-mini",
            operationType = 0,
            systemInstruction = request.SystemInstruction,
            userPrompt = request.UserPrompt,
            maxOutputTokens = request.MaxOutputTokens,
            temperature = request.Temperature,
            expectJsonObject = request.ExpectJsonObject
        });

        try
        {
            using var resp = await _http.SendAsync(req, timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();
            var now = _timeProvider.GetUtcNow().UtcDateTime;

            if (resp.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new AiGenerationResponse(false, request.RequestId, string.Empty, null, request.ModelId, 0, 0,
                    AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, AiErrorCategory.AuthenticationFailed,
                    "Skilite Cloud session expired or revoked. Reconnect in Settings.", now);
            }

            var wire = await TryReadJsonAsync<GenResponseWire>(resp, timeoutCts.Token).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode && wire is { Succeeded: true })
            {
                return new AiGenerationResponse(true, request.RequestId, wire.Content, wire.RequestId, wire.ExecutedModelId,
                    wire.InputTokens, wire.OutputTokens, AiUsageMeasurementKind.Measured, wire.EstimatedProviderCostUsd,
                    "Managed Skilite Cloud usage (server-recorded).", sw.ElapsedMilliseconds, AiErrorCategory.None, null, now);
            }

            var cat = MapStatusToErrorCategory(resp.StatusCode, wire?.ErrorCode);
            var msg = wire?.ErrorMessage ?? await TryReadErrorMessageAsync(resp, timeoutCts.Token).ConfigureAwait(false) ?? $"Cloud gateway returned HTTP {(int)resp.StatusCode}.";
            return new AiGenerationResponse(false, request.RequestId, string.Empty, wire?.RequestId, request.ModelId, 0, 0,
                AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, cat, msg, now);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            return new AiGenerationResponse(false, request.RequestId, string.Empty, null, request.ModelId, 0, 0,
                AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, AiErrorCategory.Cancelled, "Request cancelled.", _timeProvider.GetUtcNow().UtcDateTime);
        }
        catch (OperationCanceledException)
        {
            sw.Stop();
            return new AiGenerationResponse(false, request.RequestId, string.Empty, null, request.ModelId, 0, 0,
                AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, AiErrorCategory.Timeout, "Skilite Cloud request timed out.", _timeProvider.GetUtcNow().UtcDateTime);
        }
        catch (HttpRequestException)
        {
            sw.Stop();
            return new AiGenerationResponse(false, request.RequestId, string.Empty, null, request.ModelId, 0, 0,
                AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, AiErrorCategory.NetworkUnavailable,
                "Skilite Cloud backend is unreachable. Offline research remains available.", _timeProvider.GetUtcNow().UtcDateTime);
        }
    }

    public async Task<AiEmbeddingResponse> GenerateEmbeddingsAsync(
        string deviceSessionToken,
        AiEmbeddingRequest request,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        using var req = CreateDeviceRequest(HttpMethod.Post, "api/v1/ai/embeddings", deviceSessionToken);
        req.Content = JsonContent.Create(new
        {
            idempotencyKey = request.RequestId.ToString("N"),
            modelId = request.ModelId ?? "text-embedding-3-small",
            inputs = request.Inputs,
            dimensions = request.Dimensions
        });

        try
        {
            using var resp = await _http.SendAsync(req, timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();
            var now = _timeProvider.GetUtcNow().UtcDateTime;

            if (resp.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new AiEmbeddingResponse(false, request.RequestId, [], 0, null, request.ModelId, 0,
                    AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, AiErrorCategory.AuthenticationFailed,
                    "Skilite Cloud session expired or revoked. Reconnect in Settings.", now);
            }

            var wire = await TryReadJsonAsync<EmbResponseWire>(resp, timeoutCts.Token).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode && wire is { Succeeded: true })
            {
                var vectors = (wire.Embeddings ?? []).Select(arr => (ReadOnlyMemory<float>)arr).ToList();
                return new AiEmbeddingResponse(true, request.RequestId, vectors, wire.Dimensions, wire.RequestId, wire.ExecutedModelId,
                    wire.EmbeddingTokens, AiUsageMeasurementKind.Measured, wire.EstimatedProviderCostUsd,
                    "Managed Skilite Cloud usage (server-recorded).", sw.ElapsedMilliseconds, AiErrorCategory.None, null, now);
            }

            var cat = MapStatusToErrorCategory(resp.StatusCode, wire?.ErrorCode);
            var msg = wire?.ErrorMessage ?? await TryReadErrorMessageAsync(resp, timeoutCts.Token).ConfigureAwait(false) ?? $"Cloud gateway returned HTTP {(int)resp.StatusCode}.";
            return new AiEmbeddingResponse(false, request.RequestId, [], 0, wire?.RequestId, request.ModelId, 0,
                AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, cat, msg, now);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            return new AiEmbeddingResponse(false, request.RequestId, [], 0, null, request.ModelId, 0,
                AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, AiErrorCategory.Cancelled, "Request cancelled.", _timeProvider.GetUtcNow().UtcDateTime);
        }
        catch (HttpRequestException)
        {
            sw.Stop();
            return new AiEmbeddingResponse(false, request.RequestId, [], 0, null, request.ModelId, 0,
                AiUsageMeasurementKind.Unavailable, null, null, sw.ElapsedMilliseconds, AiErrorCategory.NetworkUnavailable,
                "Skilite Cloud backend is unreachable.", _timeProvider.GetUtcNow().UtcDateTime);
        }
    }

    public async Task<CloudUsageOverviewDto?> GetUsageSummaryAsync(string deviceSessionToken, CancellationToken cancellationToken = default)
    {
        using var req = CreateDeviceRequest(HttpMethod.Get, "api/v1/usage/summary", deviceSessionToken);
        using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.Unauthorized) throw new UnauthorizedAccessException("Cloud session expired or revoked.");
        if (!resp.IsSuccessStatusCode) return null;

        var wire = await resp.Content.ReadFromJsonAsync<UsageWire>(JsonOpts, cancellationToken).ConfigureAwait(false);
        return wire is null ? null : new CloudUsageOverviewDto(
            wire.CloudAccountId, wire.PlanTier.ToString(), wire.TotalRequests, wire.SuccessfulRequests,
            wire.DeniedOrFailedRequests, wire.TodayRequests, wire.TotalInputTokens, wire.TotalOutputTokens,
            wire.TotalEmbeddingTokens, wire.TotalEstimatedProviderCostUsd, wire.AccountingNotice);
    }

    public async Task<IReadOnlyList<CloudPlanInfoDto>> GetPlanCatalogAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var resp = await _http.GetAsync(BuildUri("api/v1/plans"), cancellationToken).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                var list = await resp.Content.ReadFromJsonAsync<List<PlanWire>>(JsonOpts, cancellationToken).ConfigureAwait(false);
                if (list is { Count: > 0 })
                {
                    return list.Select(p => new CloudPlanInfoDto(
                        p.Tier.ToString(), p.Name, p.Tagline, p.IncludesManagedAi, p.IncludesCloudStorage,
                        p.AllowsPersonalApiKey, p.CheckoutAvailable, p.AvailabilityNote, p.Highlights ?? [])).ToList();
                }
            }
        }
        catch
        {
            // Fallback to static offline plan descriptions when cloud backend is offline.
        }

        return OfflineFallbackPlans();
    }

    public void Dispose()
    {
        if (_ownsHttpClient) _http.Dispose();
    }

    private HttpRequestMessage CreateDeviceRequest(HttpMethod method, string relativePath, string deviceSessionToken)
    {
        var req = new HttpRequestMessage(method, BuildUri(relativePath));
        req.Headers.Add("X-Skilite-Device-Token", deviceSessionToken.Trim());
        req.Headers.Add("X-Correlation-Id", Guid.NewGuid().ToString("N"));
        return req;
    }

    private Uri BuildUri(string relativePath) => new(GatewayBaseUrl + "/" + relativePath.TrimStart('/'));

    private static void ValidateTrustedBaseUrl(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl) || !Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri))
        {
            throw new InvalidOperationException("SkiliteCloud:BaseUrl must be a valid absolute URI.");
        }

        var isHttps = uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase);
        var isLocalHttp = uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) &&
                          (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || uri.Host == "127.0.0.1");

        if (!isHttps && !isLocalHttp)
        {
            throw new InvalidOperationException("SkiliteCloud:BaseUrl must use HTTPS (or http://localhost for local development).");
        }
    }

    private static AiErrorCategory MapStatusToErrorCategory(HttpStatusCode status, string? errorCode) => (status, errorCode) switch
    {
        (HttpStatusCode.Unauthorized, _) => AiErrorCategory.AuthenticationFailed,
        (HttpStatusCode.Forbidden, "MODEL_NOT_ALLOWED") => AiErrorCategory.ModelUnavailable,
        (HttpStatusCode.Forbidden, _) => AiErrorCategory.InsufficientAccess,
        (HttpStatusCode.TooManyRequests, _) => AiErrorCategory.RateLimited,
        (HttpStatusCode.BadRequest, _) => AiErrorCategory.InvalidParameters,
        (HttpStatusCode.GatewayTimeout, _) => AiErrorCategory.Timeout,
        _ => AiErrorCategory.ProviderError
    };

    private static async Task<T?> TryReadJsonAsync<T>(HttpResponseMessage resp, CancellationToken ct)
    {
        try { return await resp.Content.ReadFromJsonAsync<T>(JsonOpts, ct).ConfigureAwait(false); }
        catch { return default; }
    }

    private static async Task<string?> TryReadErrorMessageAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        try
        {
            var err = await resp.Content.ReadFromJsonAsync<ErrorWire>(JsonOpts, ct).ConfigureAwait(false);
            return err?.Message;
        }
        catch
        {
            return null;
        }
    }

    private static CloudEntitlementInfoDto MapEntitlement(EntitlementWire w) => new(
        w.CloudAccountId, w.PlanTier.ToString(), w.AccountStatus.ToString(), w.ManagedAiEnabled,
        w.AllowedModels ?? [], w.DailyRequestLimit, w.TodayRequestCount, w.MaxTokensPerRequest,
        w.CloudStorageEligible, w.CreditsAvailable, w.EntitlementNotice ?? string.Empty);

    private static IReadOnlyList<CloudPlanInfoDto> OfflineFallbackPlans() =>
    [
        new("Starter", "Starter", "Offline-first desktop research with Personal API support.", false, false, true, false,
            "Included free. Online account linking is optional.",
            ["Full offline workspaces, Research Starter, PDF/DOCX templates & local SQLite RAG", "Personal OpenAI API key supported"]),
        new("Companion", "Companion", "Managed Skilite Cloud AI gateway.", true, true, true, true,
            "Upgrade anytime in Plans & Billing.",
            ["Managed AI generation, writing refinement, and embeddings", "10 GB cloud workspace sync & backups"]),
        new("Platinum", "Platinum", "Managed Cloud AI plus expanded cloud backup & sync.", true, true, true, true,
            "Upgrade anytime in Plans & Billing.",
            ["Expanded managed models & limits", "50 GB cloud workspace backup & synchronization"])
    ];

    private sealed record AccountWire(Guid CloudAccountId, string? Email, string? DisplayName, int PlanTier, int Status, DateTime CreatedUtc);
    private sealed record EntitlementWire(Guid CloudAccountId, int PlanTier, int AccountStatus, bool ManagedAiEnabled, List<string>? AllowedModels, int DailyRequestLimit, int TodayRequestCount, int MaxTokensPerRequest, bool CloudStorageEligible, int? CreditsAvailable, string? EntitlementNotice);
    private sealed record LinkResponseWire(Guid ConnectionId, string DeviceSessionToken, DateTime ExpiresUtc, AccountWire? Account, EntitlementWire? Entitlement);
    private sealed record DeviceWire(Guid ConnectionId, string DeviceName, int Status, DateTime IssuedUtc, DateTime ExpiresUtc, DateTime? LastUsedUtc, DateTime? RevokedUtc);
    private sealed record ModelWire(string ModelId, string Capability, string Provider, int? DefaultEmbeddingDimensions);
    private sealed record ConnectionTestWire(bool Succeeded, string Status, string Message, int PlanTier, bool ManagedAiEnabled, int AvailableModelsCount, DateTime TestedUtc);
    private sealed record GenResponseWire(bool Succeeded, string RequestId, string Content, string ExecutedModelId, int InputTokens, int OutputTokens, int TotalTokens, decimal? EstimatedProviderCostUsd, long DurationMs, bool WasIdempotentReplay, string? ErrorCode, string? ErrorMessage);
    private sealed record EmbResponseWire(bool Succeeded, string RequestId, List<float[]>? Embeddings, int Dimensions, string ExecutedModelId, int EmbeddingTokens, decimal? EstimatedProviderCostUsd, long DurationMs, bool WasIdempotentReplay, string? ErrorCode, string? ErrorMessage);
    private sealed record UsageWire(Guid CloudAccountId, int PlanTier, int TotalRequests, int SuccessfulRequests, int DeniedOrFailedRequests, int TodayRequests, int TotalInputTokens, int TotalOutputTokens, int TotalEmbeddingTokens, decimal? TotalEstimatedProviderCostUsd, string AccountingNotice);
    private sealed record PlanWire(int Tier, string Name, string Tagline, bool IncludesManagedAi, bool IncludesCloudStorage, bool AllowsPersonalApiKey, bool CheckoutAvailable, string AvailabilityNote, List<string>? Highlights);
    private sealed record ErrorWire(int StatusCode, string ErrorCode, string Message, string CorrelationId);
}
