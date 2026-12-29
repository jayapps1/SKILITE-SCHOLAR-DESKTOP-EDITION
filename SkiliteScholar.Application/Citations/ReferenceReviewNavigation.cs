namespace SkiliteScholar.Application.Citations;

public sealed record ReferenceReviewTarget(Guid WorkspaceId, Guid ReferenceId, bool OpenCitationFinder);

/// <summary>One-shot local navigation intent. The destination must authorize and reload the reference before displaying it.</summary>
public sealed class ReferenceReviewNavigation
{
    private readonly object _gate = new();
    private ReferenceReviewTarget? _pending;
    public void Request(ReferenceReviewTarget target) { lock (_gate) _pending = target; }
    public ReferenceReviewTarget? Take(Guid workspaceId)
    {
        lock (_gate)
        {
            var target = _pending;
            _pending = null;
            return target?.WorkspaceId == workspaceId ? target : null;
        }
    }
}
