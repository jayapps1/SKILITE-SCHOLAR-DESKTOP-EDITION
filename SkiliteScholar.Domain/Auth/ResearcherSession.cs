namespace SkiliteScholar.Domain.Auth;

/// <summary>
/// Local researcher session record. Only the SHA-256 hash of the session token is stored in SQLite.
/// </summary>
public class ResearcherSession
{
    public const int DefaultRememberedDays = 7;

    public Guid Id { get; set; }

    public Guid ResearcherId { get; set; }

    public string TokenHash { get; set; } = string.Empty;

    public bool IsRemembered { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime ExpiresUtc { get; set; }

    public DateTime LastActivityUtc { get; set; }

    public DateTime? RevokedUtc { get; set; }

    public ResearcherAccount? Account { get; set; }

    public bool IsActiveAt(DateTime utcNow) => RevokedUtc is null && ExpiresUtc > utcNow;
}
