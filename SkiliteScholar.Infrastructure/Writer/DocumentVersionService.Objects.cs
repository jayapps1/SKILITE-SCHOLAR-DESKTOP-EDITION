using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Persistence;
using static SkiliteScholar.Infrastructure.Writer.DocumentVersionSnapshots;

namespace SkiliteScholar.Infrastructure.Writer;

public sealed partial class DocumentVersionService
{
    private static async Task RestoreObjectAnchorsAsync(ScholarDbContext db, ResearchDocument doc, DocumentState state,
        IReadOnlySet<Guid> referenceIds, ICollection<string> warnings, CancellationToken ct)
    {
        if (state.Figures is null || state.Tables is null)
            throw new InvalidOperationException("The checkpoint is missing its figure or table metadata.");
        var sections = doc.Sections.Select(s => s.Id).ToHashSet();
        if (state.Figures.Select(a => a.Id).Distinct().Count() != state.Figures.Count ||
            state.Tables.Select(a => a.Id).Distinct().Count() != state.Tables.Count ||
            state.Figures.Any(a => a.WorkspaceId != doc.WorkspaceId || a.ResearchDocumentId != doc.Id || !sections.Contains(a.ResearchDocumentSectionId)) ||
            state.Tables.Any(a => a.WorkspaceId != doc.WorkspaceId || a.ResearchDocumentId != doc.Id || !sections.Contains(a.ResearchDocumentSectionId)))
            throw new InvalidOperationException("Historical figure or table identities are duplicated or outside this document.");
        var diagrams = (await db.DiagramArtifacts.AsNoTracking().Where(d => d.WorkspaceId == doc.WorkspaceId)
            .Select(d => d.Id).ToArrayAsync(ct).ConfigureAwait(false)).ToHashSet();
        var matrices = (await db.LiteratureMatrices.AsNoTracking().Where(m => m.WorkspaceId == doc.WorkspaceId)
            .Select(m => m.Id).ToArrayAsync(ct).ConfigureAwait(false)).ToHashSet();
        var figures = await db.DocumentFigureAnchors.Where(a => a.WorkspaceId == doc.WorkspaceId && a.ResearchDocumentId == doc.Id).ToListAsync(ct).ConfigureAwait(false);
        var tables = await db.DocumentTableAnchors.Where(a => a.WorkspaceId == doc.WorkspaceId && a.ResearchDocumentId == doc.Id).ToListAsync(ct).ConfigureAwait(false);
        var figureIds = state.Figures.Select(a => a.Id).ToHashSet();
        var tableIds = state.Tables.Select(a => a.Id).ToHashSet();
        db.DocumentFigureAnchors.RemoveRange(figures.Where(a => !figureIds.Contains(a.Id)));
        db.DocumentTableAnchors.RemoveRange(tables.Where(a => !tableIds.Contains(a.Id)));
        foreach (var snapshot in state.Figures)
        {
            if (snapshot.DiagramArtifactId.HasValue && !diagrams.Contains(snapshot.DiagramArtifactId.Value))
            {
                snapshot.DiagramArtifactId = null;
                warnings.Add("A historical figure's native diagram is unavailable. Its retained manuscript occurrence needs review.");
            }
            if (snapshot.SupportingReferenceId.HasValue && !referenceIds.Contains(snapshot.SupportingReferenceId.Value))
            {
                snapshot.SupportingReferenceId = null;
                warnings.Add("A historical figure's supporting source is unavailable and remains unresolved for review.");
            }
            var existing = figures.FirstOrDefault(a => a.Id == snapshot.Id);
            if (existing is null) db.DocumentFigureAnchors.Add(snapshot);
            else db.Entry(existing).CurrentValues.SetValues(snapshot);
        }
        foreach (var snapshot in state.Tables)
        {
            if (snapshot.LiteratureMatrixId.HasValue && !matrices.Contains(snapshot.LiteratureMatrixId.Value))
            {
                snapshot.LiteratureMatrixId = null;
                warnings.Add("A historical table's source matrix is unavailable. Its retained rows need review.");
            }
            if (snapshot.SupportingReferenceId.HasValue && !referenceIds.Contains(snapshot.SupportingReferenceId.Value))
            {
                snapshot.SupportingReferenceId = null;
                warnings.Add("A historical table's supporting source is unavailable and remains unresolved for review.");
            }
            var existing = tables.FirstOrDefault(a => a.Id == snapshot.Id);
            if (existing is null) db.DocumentTableAnchors.Add(snapshot);
            else db.Entry(existing).CurrentValues.SetValues(snapshot);
        }
    }
}
