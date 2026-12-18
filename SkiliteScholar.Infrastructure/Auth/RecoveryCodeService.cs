using System.Security.Cryptography;
using System.Text;
using SkiliteScholar.Application.Auth;

namespace SkiliteScholar.Infrastructure.Auth;

/// <summary>
/// Generates high-entropy single-use recovery codes and hashes them with salted PBKDF2-SHA256.
/// Plaintext recovery codes are never persisted.
/// </summary>
public sealed class RecoveryCodeService : IRecoveryCodeService
{
    // Unambiguous Crockford-style alphabet (no 0/O, 1/I/L).
    private const string Alphabet = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";
    private const int CodeCharacters = 12; // ~60 bits of entropy per single-use code
    private const int SaltBytes = 16;
    private const int HashBytes = 32;
    private const int Iterations = 100_000;

    public IReadOnlyList<string> GenerateCodes(int count = 10)
    {
        if (count <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "At least one recovery code must be requested.");
        }

        var codes = new HashSet<string>(StringComparer.Ordinal);
        while (codes.Count < count)
        {
            codes.Add(GenerateSingleCode());
        }

        return codes.ToList();
    }

    public string HashCode(string plaintextCode)
    {
        var normalized = NormalizeCode(plaintextCode);
        if (normalized.Length == 0)
        {
            throw new ArgumentException("Recovery code must not be empty.", nameof(plaintextCode));
        }

        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(normalized),
            salt,
            Iterations,
            HashAlgorithmName.SHA256,
            HashBytes);

        return $"v1${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public bool VerifyCode(string? plaintextCode, string storedHash)
    {
        if (string.IsNullOrWhiteSpace(plaintextCode) || string.IsNullOrWhiteSpace(storedHash))
        {
            return false;
        }

        var parts = storedHash.Split('$');
        if (parts.Length != 4 || parts[0] != "v1" || !int.TryParse(parts[1], out var iterations) || iterations < 10_000)
        {
            return false;
        }

        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            var normalized = NormalizeCode(plaintextCode);
            var actual = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(normalized),
                salt,
                iterations,
                HashAlgorithmName.SHA256,
                expected.Length);

            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string GenerateSingleCode()
    {
        Span<char> chars = stackalloc char[CodeCharacters];
        for (var i = 0; i < CodeCharacters; i++)
        {
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }

        return $"{chars[..4]}-{chars[4..8]}-{chars[8..12]}";
    }

    private static string NormalizeCode(string code) =>
        new(code.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
}
