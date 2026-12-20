using System.Security.Cryptography;
using OtpNet;
using QRCoder;
using SkiliteScholar.Application.Auth;

namespace SkiliteScholar.Infrastructure.Auth;

/// <summary>
/// RFC 6238 TOTP service (6 digits, 30-second step, HMAC-SHA1 for broad authenticator compatibility,
/// 160-bit cryptographically secure secret, narrow ±1 step clock tolerance, strict replay rejection).
/// QR codes are generated locally via QRCoder and never transmitted to any external service.
/// </summary>
public sealed class TotpService : ITotpService
{
    public const int StepSeconds = 30;
    public const int CodeDigits = 6;
    public const int DefaultSecretBytes = 20; // 160 bits

    public byte[] GenerateSecret(int byteLength = DefaultSecretBytes)
    {
        if (byteLength < 20)
        {
            throw new ArgumentOutOfRangeException(nameof(byteLength), "TOTP secret must be at least 160 bits (20 bytes).");
        }

        return RandomNumberGenerator.GetBytes(byteLength);
    }

    public string ToBase32(byte[] secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        return Base32Encoding.ToString(secret);
    }

    public byte[] FromBase32(string base32Secret)
    {
        if (string.IsNullOrWhiteSpace(base32Secret))
        {
            throw new ArgumentException("Base32 secret is required.", nameof(base32Secret));
        }

        var normalized = base32Secret.Replace(" ", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal).Trim().ToUpperInvariant();
        return Base32Encoding.ToBytes(normalized);
    }

    public string BuildOtpAuthUri(string issuer, string accountLabel, byte[] secret)
    {
        if (string.IsNullOrWhiteSpace(issuer))
        {
            throw new ArgumentException("Issuer is required.", nameof(issuer));
        }

        if (string.IsNullOrWhiteSpace(accountLabel))
        {
            throw new ArgumentException("Account label is required.", nameof(accountLabel));
        }

        ArgumentNullException.ThrowIfNull(secret);

        var base32 = ToBase32(secret).TrimEnd('=');
        var encodedIssuer = Uri.EscapeDataString(issuer.Trim());
        var encodedLabel = Uri.EscapeDataString($"{issuer.Trim()}:{accountLabel.Trim()}");
        return $"otpauth://totp/{encodedLabel}?secret={base32}&issuer={encodedIssuer}&algorithm=SHA1&digits={CodeDigits}&period={StepSeconds}";
    }

    public byte[] GenerateQrCodePng(string otpAuthUri)
    {
        if (string.IsNullOrWhiteSpace(otpAuthUri))
        {
            throw new ArgumentException("An otpauth URI is required.", nameof(otpAuthUri));
        }

        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(otpAuthUri, QRCodeGenerator.ECCLevel.M);
        using var qrCode = new PngByteQRCode(data);
        return qrCode.GetGraphic(8);
    }

    public string ComputeCode(byte[] secret, DateTime utcNow)
    {
        ArgumentNullException.ThrowIfNull(secret);
        var totp = new Totp(secret, step: StepSeconds, mode: OtpHashMode.Sha1, totpSize: CodeDigits);
        return totp.ComputeTotp(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc));
    }

    public TotpVerificationResult VerifyCode(
        byte[] secret,
        string? code,
        DateTime utcNow,
        long lastAcceptedTimeStep,
        int allowedDriftSteps = 1)
    {
        ArgumentNullException.ThrowIfNull(secret);

        if (string.IsNullOrWhiteSpace(code))
        {
            return new TotpVerificationResult(false, -1, false, "Enter the 6-digit code from your authenticator app.");
        }

        var cleaned = code.Replace(" ", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal).Trim();
        if (cleaned.Length != CodeDigits || !cleaned.All(char.IsAsciiDigit))
        {
            return new TotpVerificationResult(false, -1, false, "Authenticator code must be exactly 6 digits.");
        }

        var drift = Math.Clamp(allowedDriftSteps, 0, 2);
        var totp = new Totp(secret, step: StepSeconds, mode: OtpHashMode.Sha1, totpSize: CodeDigits);
        var window = new VerificationWindow(previous: drift, future: drift);

        var utc = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
        if (!totp.VerifyTotp(utc, cleaned, out var matchedStep, window))
        {
            // Diagnostic-only check for recently expired codes (2-4 steps ago, never accepted).
            var recentPastWindow = new VerificationWindow(previous: 4, future: 0);
            if (totp.VerifyTotp(utc, cleaned, out _, recentPastWindow))
            {
                return new TotpVerificationResult(
                    false,
                    -1,
                    false,
                    "This authenticator code has expired. Wait for the newest 6-digit code in your authenticator app and try again.");
            }

            return new TotpVerificationResult(
                false,
                -1,
                false,
                "The authenticator code is invalid. Verify you are reading the Skilite Scholar entry and that your device clock is set to automatic time.");
        }

        if (matchedStep <= lastAcceptedTimeStep)
        {
            return new TotpVerificationResult(
                false,
                matchedStep,
                WasReplayed: true,
                "This authenticator code has already been used. Wait for the next 6-digit code in your authenticator app.");
        }

        return new TotpVerificationResult(true, matchedStep, WasReplayed: false, ErrorMessage: null);
    }
}
