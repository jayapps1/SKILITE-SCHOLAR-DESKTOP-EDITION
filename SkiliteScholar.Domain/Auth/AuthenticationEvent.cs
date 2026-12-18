namespace SkiliteScholar.Domain.Auth;

/// <summary>
/// Audit record for local authentication and security events.
/// Never stores secrets, TOTP codes, recovery codes, tokens or API keys.
/// </summary>
public class AuthenticationEvent
{
    public Guid Id { get; set; }

    public Guid? ResearcherId { get; set; }

    public AuthenticationEventType EventType { get; set; }

    public bool Succeeded { get; set; }

    public string Summary { get; set; } = string.Empty;

    public DateTime OccurredUtc { get; set; }
}
