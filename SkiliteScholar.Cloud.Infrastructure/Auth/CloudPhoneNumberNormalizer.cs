using System.Text;
using SkiliteScholar.Cloud.Application.Auth;

namespace SkiliteScholar.Cloud.Infrastructure.Auth;

/// <summary>
/// Normalizes Ghana (+233 default) and international phone numbers into strict E.164 format (+[country][subscriber]).
/// </summary>
public sealed class CloudPhoneNumberNormalizer : ICloudPhoneNumberNormalizer
{
    public PhoneNormalizationResult Normalize(string? rawPhoneNumber, string defaultCountryDialCode = "+233")
    {
        if (string.IsNullOrWhiteSpace(rawPhoneNumber))
        {
            return new PhoneNormalizationResult(false, null, null, "Enter a valid phone number.");
        }

        var trimmed = rawPhoneNumber.Trim();
        var cleaned = new StringBuilder(trimmed.Length);
        var hasLeadingPlus = trimmed.StartsWith('+');
        foreach (var ch in trimmed)
        {
            if (char.IsDigit(ch))
            {
                cleaned.Append(ch);
            }
        }

        var digits = cleaned.ToString();
        if (digits.Length == 0)
        {
            return new PhoneNormalizationResult(false, null, null, "Enter digits for your phone number.");
        }

        string e164Digits;
        if (hasLeadingPlus)
        {
            e164Digits = digits;
        }
        else if (digits.StartsWith("00", StringComparison.Ordinal) && digits.Length > 4)
        {
            e164Digits = digits[2..];
        }
        else
        {
            var dialDigits = ExtractDigits(string.IsNullOrWhiteSpace(defaultCountryDialCode) ? "+233" : defaultCountryDialCode);
            if (string.IsNullOrEmpty(dialDigits))
            {
                dialDigits = "233";
            }

            if (digits.StartsWith('0'))
            {
                e164Digits = dialDigits + digits.TrimStart('0');
            }
            else if (digits.StartsWith(dialDigits, StringComparison.Ordinal) && digits.Length >= dialDigits.Length + 7)
            {
                e164Digits = digits;
            }
            else
            {
                e164Digits = dialDigits + digits;
            }
        }

        // E.164 permits 8 to 15 digits total (never starting with 0).
        if (e164Digits.Length < 8 || e164Digits.Length > 15 || e164Digits.StartsWith('0'))
        {
            return new PhoneNormalizationResult(false, null, null, "Enter a valid international phone number (8 to 15 digits).");
        }

        // Strict Ghana (+233) national length check: 233 + 9 subscriber digits = 12 digits.
        if (e164Digits.StartsWith("233", StringComparison.Ordinal) && e164Digits.Length != 12)
        {
            return new PhoneNormalizationResult(false, null, "+233", "Ghana phone numbers must have 9 digits after +233 (for example, 054 123 4567).");
        }

        var normalized = "+" + e164Digits;
        var country = ExtractCountryPrefix(normalized);
        return new PhoneNormalizationResult(true, normalized, country, null);
    }

    private static string ExtractDigits(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (char.IsDigit(ch)) sb.Append(ch);
        }
        return sb.ToString();
    }

    private static string ExtractCountryPrefix(string e164)
    {
        if (e164.StartsWith("+233", StringComparison.Ordinal)) return "+233";
        if (e164.StartsWith("+234", StringComparison.Ordinal)) return "+234";
        if (e164.StartsWith("+254", StringComparison.Ordinal)) return "+254";
        if (e164.StartsWith("+27", StringComparison.Ordinal)) return "+27";
        if (e164.StartsWith("+44", StringComparison.Ordinal)) return "+44";
        if (e164.StartsWith("+1", StringComparison.Ordinal)) return "+1";
        return e164[..Math.Min(4, e164.Length)];
    }
}
