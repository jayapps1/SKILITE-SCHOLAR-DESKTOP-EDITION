using SkiliteScholar.Application.Abstractions.Storage;

namespace SkiliteScholar.Application.Dashboard;

/// <summary>
/// Supplies the read-only figures displayed on the dashboard.
/// </summary>
public interface IDashboardService
{
    Task<DashboardSummary> GetSummaryAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Dashboard figures. Counts reflect records that actually exist in local storage; they are never
/// estimated or simulated.
/// </summary>
public sealed record DashboardSummary(
    int WorkspaceCount,
    int SourceCount,
    int DocumentCount,
    int DiagramCount,
    IReadOnlyList<RecentWorkspaceInfo> RecentWorkspaces,
    IReadOnlyList<ActivityEntry> RecentActivity,
    StorageStatus Storage,
    int ActiveWorkspaceCount = 0,
    int ArchivedWorkspaceCount = 0,
    long WorkspaceStorageBytes = 0,
    int FullTextSourceCount = 0,
    int MetadataOnlySourceCount = 0,
    int ProcessedSourceCount = 0,
    int FailedSourceCount = 0,
    int ProjectEvidenceCount = 0);

public sealed record RecentWorkspaceInfo(Guid Id, string Name, DateTime LastOpenedUtc);

public sealed record ActivityEntry(DateTime TimestampUtc, string Description);
