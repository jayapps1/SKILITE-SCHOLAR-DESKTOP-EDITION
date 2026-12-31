using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Persistence;
using static SkiliteScholar.Infrastructure.Writer.DocumentVersionSnapshots;

namespace SkiliteScholar.Infrastructure.Writer;

public sealed partial class DocumentVersionService
{
    /// <summary>
    /// Verifies before restoring figure and table anchors that no historical object identity collides
    /// with an anchor belonging to a different workspace or document. Runs inside the active restore
    /// transaction so any rejection rolls back both manuscript mutations and the pre-restore backup.
    /// </summary>
    private static async Task ValidateHistoricalObjectOwnershipAsync(
        ScholarDbContext db,
        ResearchDocument doc,
        DocumentState state,
        CancellationToken ct)
    {
        if (state.Figures is { Count: > 0 })
        {
            var figureIds = state.Figures.Select(f => f.Id).Distinct().ToArray();
            var foreignFigureExists = await db.DocumentFigureAnchors.AsNoTracking()
                .AnyAsync(a => figureIds.Contains(a.Id) && (a.WorkspaceId != doc.WorkspaceId || a.ResearchDocumentId != doc.Id), ct)
                .ConfigureAwait(false);
            if (foreignFigureExists)
                throw new InvalidOperationException("A historical figure identity belongs to another document.");
        }

        if (state.Tables is { Count: > 0 })
        {
            var tableIds = state.Tables.Select(t => t.Id).Distinct().ToArray();
            var foreignTableExists = await db.DocumentTableAnchors.AsNoTracking()
                .AnyAsync(a => tableIds.Contains(a.Id) && (a.WorkspaceId != doc.WorkspaceId || a.ResearchDocumentId != doc.Id), ct)
                .ConfigureAwait(false);
            if (foreignTableExists)
                throw new InvalidOperationException("A historical table identity belongs to another document.");
        }
    }
}
