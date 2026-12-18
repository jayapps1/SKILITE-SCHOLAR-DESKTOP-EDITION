using System.Text.RegularExpressions;

namespace SkiliteScholar.Domain.Sources;

public sealed record SensitiveScanResult(bool ContainsLikelySecrets, IReadOnlyList<string> DetectedCategories)
{
    public string? Summary => ContainsLikelySecrets
        ? $"Potential sensitive content detected ({string.Join(", ", DetectedCategories)}). Review before enabling future AI context inclusion. Detection is best-effort only."
        : null;
}

/// <summary>
/// Best-effort local scanner that warns researchers when uploaded project evidence (code, configs, SQL)
/// appears to contain API keys, tokens, private keys, or credentials. Never logs or returns secret values.
/// </summary>
public static partial class SensitiveContentScanner
{
    [GeneratedRegex(@"sk-[A-Za-z0-9_\-]{20,}", RegexOptions.Compiled)]
    private static partial Regex OpenAiKeyRegex();

    [GeneratedRegex(@"\b(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{20,}\b", RegexOptions.Compiled)]
    private static partial Regex GitHubTokenRegex();

    [GeneratedRegex(@"\bAKIA[0-9A-Z]{16}\b", RegexOptions.Compiled)]
    private static partial Regex AwsKeyRegex();

    [GeneratedRegex(@"-----BEGIN\s+(?:RSA\s+|EC\s+|OPENSSH\s+)?PRIVATE\s+KEY-----", RegexOptions.Compiled)]
    private static partial Regex PrivateKeyRegex();

    [GeneratedRegex(@"(?:Password|Pwd|ApiKey|Api_Key|SecretKey|ClientSecret|AccessToken)\s*[=:]\s*[""']?[^\s""';,]{6,}", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex CredentialAssignmentRegex();

    [GeneratedRegex(@"\bBearer\s+[A-Za-z0-9\-._~+/]{20,}=*\b", RegexOptions.Compiled)]
    private static partial Regex BearerTokenRegex();

    public static SensitiveScanResult Scan(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new SensitiveScanResult(false, []);
        }

        // Bound scan window to avoid regex latency on huge files.
        var sample = text.Length > 250_000 ? text[..250_000] : text;
        var categories = new List<string>();

        if (OpenAiKeyRegex().IsMatch(sample)) categories.Add("API key pattern");
        if (GitHubTokenRegex().IsMatch(sample)) categories.Add("GitHub token");
        if (AwsKeyRegex().IsMatch(sample)) categories.Add("AWS access key");
        if (PrivateKeyRegex().IsMatch(sample)) categories.Add("Private key block");
        if (CredentialAssignmentRegex().IsMatch(sample)) categories.Add("Password/credential assignment");
        if (BearerTokenRegex().IsMatch(sample)) categories.Add("Bearer token");

        return new SensitiveScanResult(categories.Count > 0, categories);
    }
}
