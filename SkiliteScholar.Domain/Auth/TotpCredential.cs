namespace SkiliteScholar.Domain.Auth;

/// <summary>
/// Metadata for a researcher's TOTP authenticator credential.
/// The secret itself is stored encrypted via Windows DPAPI and never in SQLite.
/// </summary>
public class TotpCredential
{
    public Guid Id { get; set; }

    public Guid ResearcherId { get; set; }

    /// <summary>Opaque storage key inside the researcher's protected credential store.</summary>
    public string CredentialStorageKey { get; set; } = string.Empty;

    public int Version { get; set; } = 1;

    public bool IsActive { get; set; } = true;

    /// <summary>Last accepted 30-second UTC time step, persisted atomically for replay prevention.</summary>
    public long LastAcceptedTimeStep { get; set; } = -1;

    public DateTime CreatedUtc { get; set; }

    public DateTime? RevokedUtc { get; set; }

    public ResearcherAccount? Account { get; set; }
}
