namespace SkiliteScholar.Domain.Auth;

/// <summary>
/// A local researcher account identified by an E.164-normalized phone number and authenticated via TOTP.
/// </summary>
public class ResearcherAccount
{
    public Guid Id { get; set; }

    /// <summary>Unique E.164 phone number (local account identifier; not SMS-verified).</summary>
    public string NormalizedPhoneNumber { get; set; } = string.Empty;

    public string CountryIsoCode { get; set; } = "GH";

    public string CountryDialCode { get; set; } = "+233";

    public AccountStatus Status { get; set; } = AccountStatus.Active;

    public int FailedAuthAttempts { get; set; }

    public DateTime? LockoutEndUtc { get; set; }

    public DateTime? LastFailedAuthUtc { get; set; }

    public int FailedRecoveryAttempts { get; set; }

    public DateTime? RecoveryLockoutEndUtc { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    public DateTime? LastAuthenticatedUtc { get; set; }

    public ResearcherProfile? Profile { get; set; }

    public ResearcherPreferences? Preferences { get; set; }

    public ICollection<TotpCredential> TotpCredentials { get; set; } = [];

    public ICollection<RecoveryCode> RecoveryCodes { get; set; } = [];

    public ICollection<ResearcherSession> Sessions { get; set; } = [];
}
