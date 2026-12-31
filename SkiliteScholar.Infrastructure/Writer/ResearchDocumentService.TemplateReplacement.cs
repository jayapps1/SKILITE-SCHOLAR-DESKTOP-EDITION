using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Writer;

namespace SkiliteScholar.Infrastructure.Writer;

public sealed partial class ResearchDocumentService
{
    public async Task<TemplateReplacementPreview> PreviewTemplateReplacementAsync(Guid workspaceId,
        Guid targetTemplateId, bool resetResearcherOutline = false, CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, cancellationToken).ConfigureAwait(false);
        var template = await templateService.GetByIdAsync(workspaceId, targetTemplateId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Target template not found in this workspace.");
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var doc = await db.ResearchDocuments.AsNoTracking().Include(d => d.Sections)
            .FirstAsync(d => d.WorkspaceId == workspaceId, cancellationToken).ConfigureAwait(false);
        var matches = BuildTemplateSectionMatches(doc, template);
        var rows = new List<TemplateReplacementRow>();
        foreach (var target in template.Sections.OrderBy(s => s.DisplayOrder))
        {
            if (!matches.TryGetValue(target.Id, out var old))
            {
                rows.Add(new(null, target.Id, "New", string.Empty, target.DisplayTitle, 0));
                continue;
            }
            var moved = old.DisplayOrder != target.DisplayOrder || old.NestingLevel != target.NestingLevel ||
                (old.ParentSectionId.HasValue && matches.GetValueOrDefault(target.ParentSectionId ?? Guid.Empty)?.Id != old.ParentSectionId);
            var change = resetResearcherOutline && (old.OutlineRemovalId.HasValue || old.OutlineOverrides.HasValue) ? "Reset / restore to template" :
                old.OutlineRemovalId.HasValue ? "Retained as removed" :
                old.Title != target.Title ? "Renamed" : moved ? "Moved" : "Matched";
            rows.Add(new(old.Id, target.Id, change, old.Title, target.DisplayTitle, old.WordCount));
        }
        var matchedIds = matches.Values.Select(s => s.Id).ToHashSet();
        foreach (var old in doc.Sections.Where(s => !matchedIds.Contains(s.Id) && !s.IsArchivedByTemplateSync))
            rows.Add(new(old.Id, null, "Archive unmatched",
                old.Title, string.Empty, old.WordCount));
        return new(template.Id, template.Revision, doc.ConcurrencyVersion, rows, resetResearcherOutline);
    }
}
