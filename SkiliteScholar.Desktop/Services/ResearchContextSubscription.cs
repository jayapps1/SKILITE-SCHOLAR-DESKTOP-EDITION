using System.Windows.Threading;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Workspaces;

namespace SkiliteScholar.Desktop.Services;

/// <summary>Coalesces commit notifications on the owning UI context without polling or exposing research payloads.</summary>
internal sealed class ResearchContextSubscription : IDisposable
{
    private readonly IResearchContextChanges? _changes;
    private readonly IWorkspaceContext _workspace;
    private readonly Func<Task> _refresh;
    private readonly Action<Exception> _error;
    private readonly Dispatcher? _dispatcher = Dispatcher.FromThread(Thread.CurrentThread);
    private readonly SynchronizationContext? _synchronization = SynchronizationContext.Current;
    private bool _disposed, _scheduled, _pending;

    internal ResearchContextSubscription(IResearchContextChanges? changes, IWorkspaceContext workspace, Func<Task> refresh, Action<Exception> error)
    {
        _changes = changes; _workspace = workspace; _refresh = refresh; _error = error;
        if (changes is not null) changes.Changed += OnChanged;
    }
    private void OnChanged(object? sender, ResearchContextChanged change)
    {
        var current = _workspace.Current;
        if (_disposed || current?.Id != change.WorkspaceId || current.OwnerResearcherId != change.ResearcherId) return;
        RequestRefresh();
    }
    internal void RequestRefresh()
    {
        void Schedule()
        {
            if (_disposed) return;
            _pending = true; if (_scheduled) return; _scheduled = true; _ = RunAsync();
        }
        if (_dispatcher is not null) _dispatcher.BeginInvoke((Action)Schedule);
        else if (_synchronization is not null) _synchronization.Post(_ => Schedule(), null);
        else Schedule(); // Headless callers without dispatcher-bound collections.
    }
    private async Task RunAsync()
    {
        try
        {
            while (_pending && !_disposed)
            {
                _pending = false;
                try { await _refresh(); } catch (Exception ex) { _error(ex); }
            }
        }
        finally { _scheduled = false; }
    }
    public void Dispose() { _disposed = true; if (_changes is not null) _changes.Changed -= OnChanged; }
}
