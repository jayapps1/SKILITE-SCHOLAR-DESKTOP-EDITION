namespace SkiliteScholar.Application.Abstractions.Caching;

public enum CacheCleanupReason
{
    Startup = 0,
    Scheduled = 1,
    SizeLimitExceeded = 2,
    ManualExpired = 3,
    ManualTemporary = 4,
    ManualAll = 5
}

/// <summary>
/// Coordinates non-overlapping cache cleanup operations (startup, periodic, size-limit and manual).
/// </summary>
public interface ICacheCleanupService
{
    bool IsRunning { get; }

    DateTime? LastCleanupUtc { get; }

    event EventHandler<CacheCleanupResult>? CleanupCompleted;

    Task<CacheCleanupResult> RunCleanupAsync(CacheCleanupReason reason, CancellationToken cancellationToken = default);
}
