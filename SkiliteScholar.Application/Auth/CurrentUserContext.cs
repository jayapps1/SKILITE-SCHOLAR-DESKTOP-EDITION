namespace SkiliteScholar.Application.Auth;

public static class GuestIdentity
{
    /// <summary>
    /// Isolated owner identifier for local Guest Mode workspaces.
    /// Completely separate from all registered researcher GUIDs; never exposes registered researcher data.
    /// </summary>
    public static readonly Guid GuestOwnerId = Guid.Parse("00000000-0000-0000-0000-000000000001");
}

/// <summary>
/// Holds the currently authenticated local researcher identity, Guest Mode state, and lock state.
/// Only one researcher (or Guest Mode session) may be active at a time.
/// </summary>
public interface ICurrentUserContext
{
    Guid? ResearcherId { get; }

    string? NormalizedPhoneNumber { get; }

    string DisplayName { get; }

    string Initials { get; }

    string? AvatarFilePath { get; }

    Guid? ActiveSessionId { get; }

    bool IsAuthenticated { get; }

    bool IsGuest { get; }

    bool IsRegisteredResearcher => IsAuthenticated && !IsGuest;

    bool IsLocked { get; }

    event EventHandler? Changed;

    void SetAuthenticated(
        Guid researcherId,
        string normalizedPhoneNumber,
        string displayName,
        string initials,
        string? avatarFilePath,
        Guid sessionId);

    void EnterGuestMode();

    void UpdateProfileSummary(string displayName, string initials, string? avatarFilePath, string? normalizedPhoneNumber = null);

    void SetLocked(bool isLocked);

    void Clear();
}

public sealed class CurrentUserContext : ICurrentUserContext
{
    private readonly object _gate = new();

    public Guid? ResearcherId { get; private set; }

    public string? NormalizedPhoneNumber { get; private set; }

    public string DisplayName { get; private set; } = "Researcher";

    public string Initials { get; private set; } = "RS";

    public string? AvatarFilePath { get; private set; }

    public Guid? ActiveSessionId { get; private set; }

    public bool IsAuthenticated => ResearcherId.HasValue;

    public bool IsGuest { get; private set; }

    public bool IsRegisteredResearcher => IsAuthenticated && !IsGuest;

    public bool IsLocked { get; private set; }

    public event EventHandler? Changed;

    public void SetAuthenticated(
        Guid researcherId,
        string normalizedPhoneNumber,
        string displayName,
        string initials,
        string? avatarFilePath,
        Guid sessionId)
    {
        lock (_gate)
        {
            ResearcherId = researcherId;
            NormalizedPhoneNumber = normalizedPhoneNumber;
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? normalizedPhoneNumber : displayName.Trim();
            Initials = string.IsNullOrWhiteSpace(initials) ? "RS" : initials;
            AvatarFilePath = avatarFilePath;
            ActiveSessionId = sessionId;
            IsGuest = false;
            IsLocked = false;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void EnterGuestMode()
    {
        lock (_gate)
        {
            ResearcherId = GuestIdentity.GuestOwnerId;
            NormalizedPhoneNumber = null;
            DisplayName = "Guest Researcher";
            Initials = "GU";
            AvatarFilePath = null;
            ActiveSessionId = null;
            IsGuest = true;
            IsLocked = false;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateProfileSummary(string displayName, string initials, string? avatarFilePath, string? normalizedPhoneNumber = null)
    {
        lock (_gate)
        {
            if (!ResearcherId.HasValue)
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(normalizedPhoneNumber))
            {
                NormalizedPhoneNumber = normalizedPhoneNumber;
            }

            DisplayName = string.IsNullOrWhiteSpace(displayName) ? (NormalizedPhoneNumber ?? "Researcher") : displayName.Trim();
            Initials = string.IsNullOrWhiteSpace(initials) ? "RS" : initials;
            AvatarFilePath = avatarFilePath;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void SetLocked(bool isLocked)
    {
        lock (_gate)
        {
            if (!ResearcherId.HasValue || IsLocked == isLocked)
            {
                return;
            }

            IsLocked = isLocked;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        lock (_gate)
        {
            ResearcherId = null;
            NormalizedPhoneNumber = null;
            DisplayName = "Researcher";
            Initials = "RS";
            AvatarFilePath = null;
            ActiveSessionId = null;
            IsGuest = false;
            IsLocked = false;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
