using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SkiliteScholar.Cloud.Application.Billing;

namespace SkiliteScholar.Cloud.Infrastructure.Billing;

/// <summary>
/// Real Paystack REST API payment gateway reading secret keys exclusively from protected backend configuration.
/// Uses Paystack-hosted checkout and constant-time HMAC-SHA512 webhook signature verification.
/// </summary>
public sealed class PaystackPaymentGateway(IOptions<PaystackOptions> options) : IPaymentGateway
{
    public string ProviderName => "Paystack";
    public bool IsTestMode => options.Value.IsTestMode;

    public async Task<GatewayInitializeResult> InitializeTransactionAsync(
        string reference,
        string email,
        long amountPesewas,
        string currency,
        string callbackUrl,
        IReadOnlyDictionary<string, string> metadata,
        CancellationToken cancellationToken = default)
    {
        var secret = options.Value.SecretKey;
        if (string.IsNullOrWhiteSpace(secret))
        {
            return new GatewayInitializeResult(false, null, null, "Paystack SecretKey is not configured on the server.");
        }

        using var http = new HttpClient { BaseAddress = new Uri(options.Value.BaseUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret.Trim());

        var payload = new
        {
            reference,
            email,
            amount = amountPesewas,
            currency,
            callback_url = callbackUrl,
            metadata
        };

        using var resp = await http.PostAsJsonAsync("transaction/initialize", payload, cancellationToken).ConfigureAwait(false);
        using var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cancellationToken).ConfigureAwait(false);
        var ok = resp.IsSuccessStatusCode && doc?.RootElement.TryGetProperty("status", out var st) == true && st.GetBoolean();
        if (!ok || doc is null)
        {
            var msg = doc?.RootElement.TryGetProperty("message", out var m) == true ? m.GetString() : $"Paystack HTTP {(int)resp.StatusCode}";
            return new GatewayInitializeResult(false, null, null, msg);
        }

        var data = doc.RootElement.GetProperty("data");
        var authUrl = data.GetProperty("authorization_url").GetString();
        var accessCode = data.TryGetProperty("access_code", out var ac) ? ac.GetString() : null;
        return new GatewayInitializeResult(true, authUrl, accessCode, null);
    }

    public async Task<GatewayVerifyResult> VerifyTransactionAsync(string reference, CancellationToken cancellationToken = default)
    {
        var secret = options.Value.SecretKey;
        if (string.IsNullOrWhiteSpace(secret))
        {
            return new GatewayVerifyResult(false, "error", reference, 0, options.Value.Currency, IsTestMode ? "test" : "live", null, "Paystack SecretKey is not configured.");
        }

        using var http = new HttpClient { BaseAddress = new Uri(options.Value.BaseUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret.Trim());

        using var resp = await http.GetAsync($"transaction/verify/{Uri.EscapeDataString(reference)}", cancellationToken).ConfigureAwait(false);
        using var doc = await resp.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken: cancellationToken).ConfigureAwait(false);
        var ok = resp.IsSuccessStatusCode && doc?.RootElement.TryGetProperty("status", out var st) == true && st.GetBoolean();
        if (!ok || doc is null)
        {
            var msg = doc?.RootElement.TryGetProperty("message", out var m) == true ? m.GetString() : $"Paystack verify HTTP {(int)resp.StatusCode}";
            return new GatewayVerifyResult(false, "failed", reference, 0, options.Value.Currency, IsTestMode ? "test" : "live", null, msg);
        }

        var data = doc.RootElement.GetProperty("data");
        var status = data.GetProperty("status").GetString() ?? "failed";
        var amount = data.GetProperty("amount").GetInt64();
        var currency = data.TryGetProperty("currency", out var cur) ? cur.GetString() ?? "GHS" : "GHS";
        var domain = data.TryGetProperty("domain", out var dom) ? dom.GetString() ?? "test" : "test";
        var txId = data.TryGetProperty("id", out var idEl) ? idEl.ToString() : null;

        return new GatewayVerifyResult(string.Equals(status, "success", StringComparison.OrdinalIgnoreCase), status, reference, amount, currency, domain, txId, null);
    }

    public bool VerifyWebhookSignature(ReadOnlySpan<byte> rawBody, string? signatureHeader) =>
        VerifyHmacSha512(rawBody, options.Value.SecretKey, signatureHeader);

    public static bool VerifyHmacSha512(ReadOnlySpan<byte> rawBody, string? secretKey, string? signatureHeader)
    {
        if (string.IsNullOrWhiteSpace(secretKey) || string.IsNullOrWhiteSpace(signatureHeader)) return false;

        var keyBytes = Encoding.UTF8.GetBytes(secretKey.Trim());
        Span<byte> computedHash = stackalloc byte[64];
        HMACSHA512.HashData(keyBytes, rawBody, computedHash);
        var expectedHex = Convert.ToHexString(computedHash).ToLowerInvariant();
        var providedHex = signatureHeader.Trim().ToLowerInvariant();

        var expectedBytes = Encoding.ASCII.GetBytes(expectedHex);
        var providedBytes = Encoding.ASCII.GetBytes(providedHex);
        return expectedBytes.Length == providedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
    }
}

/// <summary>
/// Deterministic in-memory mock Paystack gateway for isolated automated tests and offline development.
/// Never initiates live network requests or real payments.
/// </summary>
public sealed class MockPaystackPaymentGateway(IOptions<PaystackOptions> options) : IPaymentGateway
{
    public sealed record SimulatedOutcome(string Status, long AmountPesewas, string Currency, string EnvironmentMode);

    private readonly ConcurrentDictionary<string, SimulatedOutcome> _outcomes = new(StringComparer.Ordinal);

    public string ProviderName => "PaystackMock";
    public bool IsTestMode => true;

    public void SetSimulatedOutcome(string reference, string status, long amountPesewas, string currency = "GHS", string envMode = "test") =>
        _outcomes[reference] = new SimulatedOutcome(status, amountPesewas, currency, envMode);

    public Task<GatewayInitializeResult> InitializeTransactionAsync(
        string reference,
        string email,
        long amountPesewas,
        string currency,
        string callbackUrl,
        IReadOnlyDictionary<string, string> metadata,
        CancellationToken cancellationToken = default)
    {
        _outcomes.TryAdd(reference, new SimulatedOutcome("success", amountPesewas, currency, "test"));
        var url = $"https://checkout.paystack.test/mock/{Uri.EscapeDataString(reference)}";
        return Task.FromResult(new GatewayInitializeResult(true, url, $"mock_access_{reference}", null));
    }

    public Task<GatewayVerifyResult> VerifyTransactionAsync(string reference, CancellationToken cancellationToken = default)
    {
        if (!_outcomes.TryGetValue(reference, out var sim))
        {
            return Task.FromResult(new GatewayVerifyResult(false, "not_found", reference, 0, "GHS", "test", null, "Transaction reference not found."));
        }

        var ok = string.Equals(sim.Status, "success", StringComparison.OrdinalIgnoreCase);
        return Task.FromResult(new GatewayVerifyResult(ok, sim.Status, reference, sim.AmountPesewas, sim.Currency, sim.EnvironmentMode, $"mock_tx_{reference}", ok ? null : $"Payment {sim.Status}."));
    }

    public bool VerifyWebhookSignature(ReadOnlySpan<byte> rawBody, string? signatureHeader) =>
        PaystackPaymentGateway.VerifyHmacSha512(rawBody, options.Value.SecretKey, signatureHeader);
}
