namespace SkiliteScholar.Application.Workspaces;

public sealed record GuestWorkspaceTransferResult(
    bool Succeeded,
    int TransferredCount,
    string Message);

/// <summary>
/// Safely and transactionally transfers local workspaces created in Guest Mode
/// into a newly registered Starter researcher profile.
/// </summary>
public interface IGuestWorkspaceTransferService
{
    Task EnsureGuestOwnerAccountAsync(CancellationToken cancellationToken = default);

    Task<int> GetGuestWorkspaceCountAsync(CancellationToken cancellationToken = default);

    Task<GuestWorkspaceTransferResult> TransferGuestWorkspacesToResearcherAsync(
        Guid targetResearcherId,
        CancellationToken cancellationToken = default);
}
