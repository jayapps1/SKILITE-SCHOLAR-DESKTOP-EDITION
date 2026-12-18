using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SkiliteScholar.Cloud.Application.Auth;

namespace SkiliteScholar.Cloud.Infrastructure.Auth;

/// <summary>
/// Thread-safe in-memory development inbox that retains the most recent generated OTP per phone number.
/// Used ONLY in local Development/Testing; never active in Production.
/// </summary>
public sealed class DevelopmentSmsInbox : IDevelopmentSmsInbox
{
    private readonly ConcurrentDictionary<string, DevSmsRecord> _latestByPhone = new(StringComparer.Ordinal);

    public void Record(DevSmsRecord record)
    {
        _latestByPhone[record.NormalizedPhoneNumber] = record;
    }

    public DevSmsRecord? TryGetLatestForPhone(string normalizedPhoneNumber)
    {
        return _latestByPhone.TryGetValue(normalizedPhoneNumber, out var rec) ? rec : null;
    }
}

/// <summary>
/// Routes SMS OTP delivery to either the isolated Development provider (never allowed in Production)
/// or an explicitly authorized, configured Production SMS gateway. Fails securely when misconfigured.
/// </summary>
public sealed class ConfigurableSmsDeliveryProvider(
    IOptions<PhoneVerificationOptions> options,
    IDevelopmentSmsInbox devInbox,
    TimeProvider timeProvider,
    ILogger<ConfigurableSmsDeliveryProvider> logger) : ISmsDeliveryProvider
{
    private static readonly HttpClient SharedHttpClient = new() { Timeout = TimeSpan.FromSeconds(15) };

    public string ProviderName => options.Value.SmsProvider;

    public async Task<SmsDeliveryResult> SendVerificationCodeAsync(
        SmsDeliveryRequest request,
        CancellationToken cancellationToken = default)
    {
        var opts = options.Value;
        var mode = opts.SmsProvider?.Trim() ?? string.Empty;

        if (string.Equals(mode, "Development", StringComparison.OrdinalIgnoreCase))
        {
            // Hard security guard: Development SMS delivery is strictly forbidden in Production.
            if (opts.IsProductionEnvironment)
            {
                logger.LogError("Rejected Development SMS delivery provider in Production environment.");
                return new SmsDeliveryResult(
                    false,
                    "Development",
                    ErrorMessage: "SMS verification service is not configured for production.");
            }

            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            var msgId = $"dev-sms-{Guid.NewGuid():N}";
            devInbox.Record(new DevSmsRecord(
                Guid.Empty,
                request.NormalizedPhoneNumber,
                request.VerificationCode,
                request.Purpose,
                utcNow,
                utcNow.Add(request.CodeLifetime)));

            // Never log the plaintext OTP code in standard logs; devs inspect via restricted dev endpoint only.
            logger.LogInformation(
                "Development SMS verification code queued for {MaskedPhone} (Purpose={Purpose}, MessageId={MessageId}).",
                MaskPhone(request.NormalizedPhoneNumber),
                request.Purpose,
                msgId);

            return new SmsDeliveryResult(true, "Development", msgId);
        }

        if (string.Equals(mode, "Configured", StringComparison.OrdinalIgnoreCase))
        {
            if (!opts.AuthorizeLiveSmsDelivery)
            {
                logger.LogWarning("Live SMS delivery blocked because AuthorizeLiveSmsDelivery is false.");
                return new SmsDeliveryResult(
                    false,
                    "Configured",
                    ErrorMessage: "SMS verification delivery is currently disabled.");
            }

            if (string.IsNullOrWhiteSpace(opts.SmsGatewayEndpoint) ||
                !Uri.TryCreate(opts.SmsGatewayEndpoint, UriKind.Absolute, out var endpointUri) ||
                !string.Equals(endpointUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrWhiteSpace(opts.SmsGatewayApiKey))
            {
                logger.LogError("Production SMS gateway endpoint (HTTPS) or API key is missing.");
                return new SmsDeliveryResult(
                    false,
                    "Configured",
                    ErrorMessage: "SMS verification service is currently unavailable. Please try again later.");
            }

            try
            {
                using var httpReq = new HttpRequestMessage(HttpMethod.Post, endpointUri);
                httpReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", opts.SmsGatewayApiKey);
                httpReq.Content = JsonContent.Create(new
                {
                    sender = opts.SmsSenderId,
                    to = request.NormalizedPhoneNumber,
                    message = $"Your Skilite Scholar verification code is {request.VerificationCode}. It expires in {(int)Math.Ceiling(request.CodeLifetime.TotalMinutes)} minutes."
                });

                using var resp = await SharedHttpClient.SendAsync(httpReq, cancellationToken).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    logger.LogWarning("Upstream SMS provider returned HTTP {StatusCode}.", (int)resp.StatusCode);
                    return new SmsDeliveryResult(
                        false,
                        "Configured",
                        ErrorMessage: "Could not deliver the verification code right now. Please try again shortly.");
                }

                return new SmsDeliveryResult(true, "Configured", $"sms-{Guid.NewGuid():N}");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                logger.LogWarning(ex, "Upstream SMS provider request failed.");
                return new SmsDeliveryResult(
                    false,
                    "Configured",
                    ErrorMessage: "Verification message delivery timed out. Please try again.");
            }
        }

        // Fail securely for any unknown or unconfigured provider mode.
        logger.LogError("Unknown or unconfigured SMS provider mode: {Mode}", mode);
        return new SmsDeliveryResult(
            false,
            mode,
            ErrorMessage: "Phone verification is currently unavailable. Please try again later.");
    }

    internal static string MaskPhone(string e164)
    {
        if (string.IsNullOrWhiteSpace(e164) || e164.Length < 6) return "***";
        return $"{e164[..4]}****{e164[^3..]}";
    }
}
