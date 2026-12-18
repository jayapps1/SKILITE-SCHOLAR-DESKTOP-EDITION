using System.Text.RegularExpressions;

namespace SkiliteScholar.Application.Auth;

public sealed record CountryDialCodeInfo(string IsoCode, string Name, string DialCode, int MinNationalDigits, int MaxNationalDigits)
{
    public string DisplayLabel => $"{Name} ({DialCode})";
}

public static class CountryDialCodeCatalog
{
    public static CountryDialCodeInfo Ghana { get; } = new("GH", "Ghana", "+233", 9, 9);

    public static IReadOnlyList<CountryDialCodeInfo> All { get; } =
    [
        Ghana,
        new("NG", "Nigeria", "+234", 10, 10),
        new("GB", "United Kingdom", "+44", 9, 10),
        new("US", "United States / Canada", "+1", 10, 10),
        new("ZA", "South Africa", "+27", 9, 9),
        new("KE", "Kenya", "+254", 9, 9),
        new("DE", "Germany", "+49", 7, 12),
        new("FR", "France", "+33", 9, 9),
        new("IN", "India", "+91", 10, 10),
        new("AU", "Australia", "+61", 9, 9),
        new("OTHER", "Other (E.164 with +)", "+", 7, 15)
    ];

    public static CountryDialCodeInfo Find(string? isoCode) =>
        All.FirstOrDefault(c => string.Equals(c.IsoCode, isoCode, StringComparison.OrdinalIgnoreCase)) ?? Ghana;
}

public sealed record PhoneNormalizationResult(
    bool IsValid,
    string? NormalizedE164,
    string CountryIsoCode,
    string CountryDialCode,
    string? ErrorMessage);

public interface IPhoneNumberNormalizer
{
    PhoneNormalizationResult Normalize(string? countryIsoCode, string? rawPhoneNumber);
}

/// <summary>
/// Normalizes local and international phone numbers to strict E.164 format.
/// Default country is Ghana (+233); local numbers beginning with 0 (e.g. 054xxxxxxx) are
/// normalized to +23354xxxxxxx.
/// </summary>
public sealed partial class PhoneNumberNormalizer : IPhoneNumberNormalizer
{
    [GeneratedRegex(@"^\+[1-9]\d{6,14}$", RegexOptions.Compiled)]
    private static partial Regex E164Regex();

    public PhoneNormalizationResult Normalize(string? countryIsoCode, string? rawPhoneNumber)
    {
        var country = CountryDialCodeCatalog.Find(countryIsoCode);
        if (string.IsNullOrWhiteSpace(rawPhoneNumber))
        {
            return Fail(country, "Please enter your phone number.");
        }

        // Strip formatting characters (spaces, hyphens, parentheses, dots).
        var cleaned = rawPhoneNumber.Trim();
        var hasLeadingPlus = cleaned.StartsWith('+');
        var hasLeading00 = !hasLeadingPlus && cleaned.StartsWith("00", StringComparison.Ordinal);

        var digitsOnly = new string(cleaned.Where(char.IsDigit).ToArray());
        if (digitsOnly.Length == 0)
        {
            return Fail(country, "Phone number must contain digits.");
        }

        // Reject letters or unexpected symbols.
        if (cleaned.Any(c => !char.IsDigit(c) && c is not ('+' or ' ' or '-' or '(' or ')' or '.')))
        {
            return Fail(country, "Phone number contains invalid characters.");
        }

        string candidate;
        string effectiveIso = country.IsoCode;
        string effectiveDial = country.DialCode;

        if (hasLeadingPlus || hasLeading00 || string.Equals(country.IsoCode, "OTHER", StringComparison.OrdinalIgnoreCase))
        {
            var internationalDigits = hasLeading00 ? digitsOnly[2..] : digitsOnly;
            // Handle common mistake where user types +233 054...
            var dialDigits = country.DialCode.TrimStart('+');
            if (!string.IsNullOrEmpty(dialDigits)
                && internationalDigits.StartsWith(dialDigits + "0", StringComparison.Ordinal)
                && internationalDigits.Length == dialDigits.Length + country.MaxNationalDigits + 1)
            {
                internationalDigits = dialDigits + internationalDigits[(dialDigits.Length + 1)..];
            }

            candidate = "+" + internationalDigits;
            var matchedCountry = CountryDialCodeCatalog.All
                .Where(c => c.DialCode.Length > 1)
                .OrderByDescending(c => c.DialCode.Length)
                .FirstOrDefault(c => candidate.StartsWith(c.DialCode, StringComparison.Ordinal));
            if (matchedCountry is not null)
            {
                effectiveIso = matchedCountry.IsoCode;
                effectiveDial = matchedCountry.DialCode;
            }
            else
            {
                effectiveIso = "OTHER";
                effectiveDial = "+";
            }
        }
        else
        {
            var dialDigits = country.DialCode.TrimStart('+');
            var national = digitsOnly;

            // If user entered country code without '+', strip it first.
            if (national.StartsWith(dialDigits, StringComparison.Ordinal)
                && national.Length >= dialDigits.Length + country.MinNationalDigits
                && national.Length <= dialDigits.Length + country.MaxNationalDigits + 1)
            {
                national = national[dialDigits.Length..];
            }

            // Strip national trunk leading zero (e.g. Ghana 0541234567 -> 541234567).
            if (national.StartsWith('0'))
            {
                national = national[1..];
            }

            if (national.Length < country.MinNationalDigits || national.Length > country.MaxNationalDigits)
            {
                return Fail(country, $"Enter a valid {country.Name} phone number ({country.MinNationalDigits} digits after {country.DialCode}).");
            }

            candidate = country.DialCode + national;
        }

        if (!E164Regex().IsMatch(candidate))
        {
            return Fail(country, "Enter a valid phone number in standard international format.");
        }

        return new PhoneNormalizationResult(true, candidate, effectiveIso, effectiveDial, null);
    }

    private static PhoneNormalizationResult Fail(CountryDialCodeInfo country, string message) =>
        new(false, null, country.IsoCode, country.DialCode, message);
}
