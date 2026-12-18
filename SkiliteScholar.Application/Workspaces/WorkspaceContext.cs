namespace SkiliteScholar.Application.Workspaces;

/// <summary>
/// Lightweight reference to a research workspace, used by the shell's workspace selector.
/// </summary>
public sealed record WorkspaceReference(Guid Id, string Name, Guid OwnerResearcherId = default);

/// <summary>
/// Tracks which workspace the researcher is currently working in. Workspace-specific modules
/// read this context so their data stays isolated per workspace and per researcher.
/// </summary>
public interface IWorkspaceContext
{
    WorkspaceReference? Current { get; }

    Guid? CurrentResearcherId { get; }

    bool HasWorkspace { get; }

    IReadOnlyList<WorkspaceReference> Available { get; }

    event EventHandler? Changed;

    /// <summary>Replaces the list of selectable workspaces, clearing the selection if it no longer exists.</summary>
    void SetAvailable(IEnumerable<WorkspaceReference> workspaces);

    /// <summary>Replaces the list of selectable workspaces scoped to a specific researcher.</summary>
    void SetAvailableForResearcher(Guid researcherId, IEnumerable<WorkspaceReference> workspaces);

    /// <summary>Selects a workspace by id, or clears the selection when <paramref name="workspaceId"/> is null.</summary>
    /// <returns><c>false</c> when the id is not among the available workspaces or does not belong to the active researcher.</returns>
    bool Select(Guid? workspaceId);

    /// <summary>Clears the active workspace, available list and researcher scope (used on logout/account switch).</summary>
    void Clear();
}

/// <summary>
/// In-memory workspace context enforcing researcher ownership boundaries.
/// </summary>
public sealed class WorkspaceContext : IWorkspaceContext
{
    private readonly object _gate = new();
    private List<WorkspaceReference> _available = [];

    public WorkspaceReference? Current { get; private set; }

    public Guid? CurrentResearcherId { get; private set; }

    public bool HasWorkspace => Current is not null;

    public IReadOnlyList<WorkspaceReference> Available
    {
        get
        {
            lock (_gate)
            {
                return _available.ToArray();
            }
        }
    }

    public event EventHandler? Changed;

    public void SetAvailable(IEnumerable<WorkspaceReference> workspaces)
    {
        ArgumentNullException.ThrowIfNull(workspaces);
        lock (_gate)
        {
            _available = workspaces.DistinctBy(w => w.Id).ToList();
            if (Current is not null && _available.All(w => w.Id != Current.Id))
            {
                Current = null;
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void SetAvailableForResearcher(Guid researcherId, IEnumerable<WorkspaceReference> workspaces)
    {
        ArgumentNullException.ThrowIfNull(workspaces);
        lock (_gate)
        {
            if (CurrentResearcherId != researcherId)
            {
                Current = null;
            }

            CurrentResearcherId = researcherId == Guid.Empty ? null : researcherId;
            _available = workspaces
                .Where(w => w.OwnerResearcherId == Guid.Empty || w.OwnerResearcherId == researcherId)
                .DistinctBy(w => w.Id)
                .ToList();

            if (Current is not null)
            {
                var updated = _available.FirstOrDefault(w => w.Id == Current.Id);
                Current = updated;
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool Select(Guid? workspaceId)
    {
        lock (_gate)
        {
            if (workspaceId is null)
            {
                Current = null;
            }
            else
            {
                var match = _available.FirstOrDefault(w => w.Id == workspaceId.Value);
                if (match is null)
                {
                    return false;
                }

                if (CurrentResearcherId.HasValue
                    && match.OwnerResearcherId != Guid.Empty
                    && match.OwnerResearcherId != CurrentResearcherId.Value)
                {
                    return false;
                }

                Current = match;
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void Clear()
    {
        lock (_gate)
        {
            Current = null;
            CurrentResearcherId = null;
            _available = [];
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
