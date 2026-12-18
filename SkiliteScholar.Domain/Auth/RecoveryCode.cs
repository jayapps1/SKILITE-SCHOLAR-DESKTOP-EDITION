namespace SkiliteScholar.Domain.Auth;

/// <summary>
/// Single-use recovery code verification hash. Plaintext recovery codes are never stored.
/// </summary>
public class RecoveryCode
{
    public Guid Id { get; set; }

    public Guid ResearcherId { get; set; }

    public int GenerationVersion { get; set; } = 1;

    /// <summary>Salted PBKDF2-SHA256 verification hash.</summary>
    public string CodeHash { get; set; } = string.Empty;

    public bool IsUsed { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime? UsedUtc { get; set; }

    public DateTime? RevokedUtc { get; set; }

    public ResearcherAccount? Account { get; set; }
}
