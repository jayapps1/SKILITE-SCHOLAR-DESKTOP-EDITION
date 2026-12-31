using System.Collections.Concurrent;

namespace SkiliteScholar.Infrastructure.Sources;

/// <summary>Serialize evidence identity creation across the existing Writer/Studio and generic
/// Project Evidence import paths. Existing databases may contain historical duplicate hashes,
/// so deduplication does not impose a destructive uniqueness migration.</summary>
internal static class EvidenceImportLease
{
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> Gates = new();
    public static async Task<IDisposable> AcquireAsync(Guid workspace, CancellationToken ct)
    {
        var gate = Gates.GetOrAdd(workspace, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        return new Lease(gate);
    }
    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        private SemaphoreSlim? _gate = gate;
        public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Release();
    }
}
