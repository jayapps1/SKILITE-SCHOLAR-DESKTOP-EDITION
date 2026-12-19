using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Abstractions.Storage;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Dashboard;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Dashboard;

/// <summary>
/// Builds the dashboard summary from local storage and real authenticated-researcher workspaces.
/// Future research modules (sources, documents, diagrams) remain honest zero counts until implemented.
/// </summary>
public sealed class DashboardService(
    IStorageStatusService storageStatusService,
    IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser,
    IWorkspaceStorageService workspaceStorageService) : IDashboardService
{
    public async Task<DashboardSummary> GetSummaryAsync(CancellationToken cancellationToken = default)
    {
        var storage = await storageStatusService.GetStatusAsync(cancellationToken).ConfigureAwait(false);

        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            return new DashboardSummary(
                WorkspaceCount: 0,
                SourceCount: 0,
                DocumentCount: 0,
                DiagramCount: 0,
                RecentWorkspaces: [],
                RecentActivity: [],
                Storage: storage);
        }

        var ownerId = currentUser.ResearcherId.Value;
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var owned = await context.Workspaces
            .AsNoTracking()
            .Where(w => w.OwnerResearcherId == ownerId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var activeCount = owned.Count(w => w.Status == WorkspaceStatus.Active);
        var archivedCount = owned.Count(w => w.Status == WorkspaceStatus.Archived);

        var recentWorkspaces = owned
            .Where(w => w.Status == WorkspaceStatus.Active)
            .OrderByDescending(w => w.LastOpenedUtc ?? w.CreatedUtc)
            .Take(5)
            .Select(w => new RecentWorkspaceInfo(w.Id, w.Title, w.LastOpenedUtc ?? w.CreatedUtc))
            .ToList();

        var activity = new List<ActivityEntry>();
        foreach (var w in owned)
        {
            activity.Add(new ActivityEntry(w.CreatedUtc, $"Created workspace \"{w.Title}\""));
            if (w.ArchivedUtc.HasValue)
            {
                activity.Add(new ActivityEntry(w.ArchivedUtc.Value, $"Archived workspace \"{w.Title}\""));
            }
            else if (w.UpdatedUtc > w.CreatedUtc.AddSeconds(1))
            {
                activity.Add(new ActivityEntry(w.UpdatedUtc, $"Updated workspace \"{w.Title}\""));
            }
        }

        var recentActivity = activity
            .OrderByDescending(a => a.TimestampUtc)
            .Take(8)
            .ToList();

        long workspaceBytes = 0;
        foreach (var w in owned)
        {
            workspaceBytes += await workspaceStorageService.CalculateStorageBytesAsync(ownerId, w.Id, cancellationToken).ConfigureAwait(false);
        }

        var ownedIds = owned.Select(w => w.Id).ToList();
        var sources = ownedIds.Count == 0
            ? []
            : await context.AcademicSources
                .AsNoTracking()
                .Where(s => ownedIds.Contains(s.WorkspaceId) && s.LifecycleStatus == SourceLifecycleStatus.Active)
                .Select(s => new { s.Id, s.ProcessingStatus, HasAtt = s.Attachments.Any(a => a.IsCurrent) })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

        var evidenceCount = ownedIds.Count == 0
            ? 0
            : await context.ProjectEvidenceItems
                .AsNoTracking()
                .CountAsync(e => ownedIds.Contains(e.WorkspaceId) && e.LifecycleStatus == SourceLifecycleStatus.Active, cancellationToken)
                .ConfigureAwait(false);

        var documentCount = ownedIds.Count == 0
            ? 0
            : await context.ResearchDocuments
                .AsNoTracking()
                .CountAsync(d => ownedIds.Contains(d.WorkspaceId), cancellationToken)
                .ConfigureAwait(false);

        var diagramCount = ownedIds.Count == 0
            ? 0
            : await context.DiagramArtifacts
                .AsNoTracking()
                .CountAsync(d => ownedIds.Contains(d.WorkspaceId), cancellationToken)
                .ConfigureAwait(false);

        if (ownedIds.Count > 0)
        {
            var recentExports = await context.DocumentExportHistoryRecords
                .AsNoTracking()
                .Where(e => ownedIds.Contains(e.WorkspaceId))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            foreach (var exp in recentExports.OrderByDescending(e => e.CreatedUtc).Take(4))
            {
                activity.Add(new ActivityEntry(exp.CreatedUtc.UtcDateTime, $"Exported {exp.Format} \"{exp.FileName}\" ({exp.ScopeDescription})"));
            }

            recentActivity = activity
                .OrderByDescending(a => a.TimestampUtc)
                .Take(8)
                .ToList();
        }

        return new DashboardSummary(
            WorkspaceCount: owned.Count,
            SourceCount: sources.Count,
            DocumentCount: documentCount,
            DiagramCount: diagramCount,
            RecentWorkspaces: recentWorkspaces,
            RecentActivity: recentActivity,
            Storage: storage,
            ActiveWorkspaceCount: activeCount,
            ArchivedWorkspaceCount: archivedCount,
            WorkspaceStorageBytes: workspaceBytes,
            FullTextSourceCount: sources.Count(s => s.HasAtt),
            MetadataOnlySourceCount: sources.Count(s => !s.HasAtt),
            ProcessedSourceCount: sources.Count(s => s.ProcessingStatus is DocumentProcessingStatus.ReadyForEmbedding or DocumentProcessingStatus.TextExtracted),
            FailedSourceCount: sources.Count(s => s.ProcessingStatus == DocumentProcessingStatus.ProcessingFailed),
            ProjectEvidenceCount: evidenceCount);
    }
}
