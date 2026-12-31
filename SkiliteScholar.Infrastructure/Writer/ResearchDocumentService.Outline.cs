using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Writer;

namespace SkiliteScholar.Infrastructure.Writer;

public sealed partial class ResearchDocumentService
{
    public async Task<OutlineChangeImpactDto> PreviewOutlineRemovalAsync(Guid workspaceId, Guid sectionId,
        CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var doc = await db.ResearchDocuments.AsNoTracking().Include(d => d.Sections)
            .FirstAsync(d => d.WorkspaceId == workspaceId, cancellationToken).ConfigureAwait(false);
        var root = doc.Sections.FirstOrDefault(s => s.Id == sectionId)
            ?? throw new InvalidOperationException("Section not found in this workspace.");
        var subtree = GetOutlineSubtree(doc.Sections, root.Id);
        var ids = subtree.Select(s => s.Id).ToArray();
        return new OutlineChangeImpactDto(doc.ConcurrencyVersion, subtree.Select(s => s.Title).ToArray(), subtree.Sum(s => s.WordCount),
            await db.DocumentCitationAnchors.CountAsync(a => a.ResearchDocumentId == doc.Id && ids.Contains(a.ResearchDocumentSectionId), cancellationToken).ConfigureAwait(false),
            await db.DocumentFigureAnchors.CountAsync(a => a.ResearchDocumentId == doc.Id && ids.Contains(a.ResearchDocumentSectionId), cancellationToken).ConfigureAwait(false),
            await db.DocumentTableAnchors.CountAsync(a => a.ResearchDocumentId == doc.Id && ids.Contains(a.ResearchDocumentSectionId), cancellationToken).ConfigureAwait(false));
    }

    public async Task<ResearchDocumentDto> EditOutlineAsync(EditDocumentOutlineRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var owner = currentUser.ResearcherId;
        var session = currentUser.ActiveSessionId;
        var workspace = await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var doc = await db.ResearchDocuments.Include(d => d.Sections)
            .FirstAsync(d => d.WorkspaceId == request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        if (doc.ConcurrencyVersion != request.ExpectedDocumentRevision)
            throw new DocumentConcurrencyException("The outline changed after review. Reload it and review the operation again.");
        var section = doc.Sections.FirstOrDefault(s => s.Id == request.SectionId);
        if (request.Action != DocumentOutlineAction.Add && section is null)
            throw new InvalidOperationException("Section not found in this workspace.");
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await DocumentVersionSnapshots.AddProtectedCheckpointAsync(db, doc, "Before outline change",
            DocumentVersionReason.SignificantEdit, now, cancellationToken).ConfigureAwait(false);
        if (request.Action is DocumentOutlineAction.Add or DocumentOutlineAction.Rename)
        {
            var title = request.Title?.Trim();
            if (string.IsNullOrWhiteSpace(title) || title.Length > ResearchTemplateSection.MaxTitleLength)
                throw new InvalidOperationException("Enter a section title of at most 200 characters.");
            if (request.Action == DocumentOutlineAction.Add)
            {
                section = new ResearchDocumentSection { Id = Guid.NewGuid(), ResearchDocumentId = doc.Id,
                    Title = title, Classification = TemplateHierarchyEngine.InferClassification(title), CreatedUtc = now, UpdatedUtc = now };
                doc.Sections.Add(section);
                db.ResearchDocumentSections.Add(section);
            }
            else section!.Title = title;
            section!.OutlineOverrides = (section.OutlineOverrides ?? 0) | 1;
        }
        if (request.Action is DocumentOutlineAction.Add or DocumentOutlineAction.Move)
        {
            var parent = doc.Sections.FirstOrDefault(s => s.Id == request.ParentSectionId);
            if (request.ParentSectionId.HasValue && (parent is null || parent.IsArchivedByTemplateSync))
                throw new InvalidOperationException("Choose an active parent section from this document.");
            var subtree = GetOutlineSubtree(doc.Sections, section!.Id);
            if (parent is not null && subtree.Any(s => s.Id == parent.Id))
                throw new InvalidOperationException("A section cannot be moved below itself or one of its descendants.");
            var siblings = doc.Sections.Where(s => s.Id != section.Id && s.ParentSectionId == request.ParentSectionId)
                .OrderBy(s => s.DisplayOrder).ThenBy(s => s.Id).ToList();
            siblings.Insert(Math.Clamp(request.DisplayOrder, 0, siblings.Count), section);
            for (var i = 0; i < siblings.Count; i++)
            {
                if (siblings[i].DisplayOrder != i) siblings[i].OutlineOverrides = (siblings[i].OutlineOverrides ?? 0) | 2;
                siblings[i].DisplayOrder = i;
            }
            section.ParentSectionId = request.ParentSectionId;
            section.OutlineOverrides = (section.OutlineOverrides ?? 0) | 2;
        }
        else if (request.Action == DocumentOutlineAction.Remove)
        {
            if (!request.ConfirmRemoval) throw new InvalidOperationException("Review and confirm removal of this section and its descendants first.");
            var removalId = Guid.NewGuid();
            foreach (var removed in GetOutlineSubtree(doc.Sections, section!.Id).Where(s => !s.IsArchivedByTemplateSync))
            {
                removed.OutlineRemovalId = removalId;
                removed.IsArchivedByTemplateSync = true;
            }
        }
        else if (request.Action == DocumentOutlineAction.Restore)
        {
            var removalId = section!.OutlineRemovalId
                ?? throw new InvalidOperationException("This section was not removed through the outline. Use template replacement review for template archives.");
            var restored = doc.Sections.Where(s => s.OutlineRemovalId == removalId).ToArray();
            var restoredIds = restored.Select(s => s.Id).ToHashSet();
            if (restored.Any(s => s.ParentSectionId.HasValue && !restoredIds.Contains(s.ParentSectionId.Value) &&
                doc.Sections.Any(p => p.Id == s.ParentSectionId && p.IsArchivedByTemplateSync)))
                throw new InvalidOperationException("Restore the removed parent section before restoring this subtree.");
            foreach (var item in restored) { item.OutlineRemovalId = null; item.IsArchivedByTemplateSync = false; }
        }
        else if (request.Action != DocumentOutlineAction.Rename)
            throw new InvalidOperationException("Unknown outline operation.");

        var template = doc.ActiveTemplateId.HasValue
            ? await db.ResearchTemplates.Include(t => t.Sections).FirstOrDefaultAsync(t => t.Id == doc.ActiveTemplateId && t.WorkspaceId == request.WorkspaceId, cancellationToken).ConfigureAwait(false) : null;
        ApplyOutlineNumbering(doc, template);
        foreach (var item in doc.Sections)
        {
            item.UpdatedUtc = now;
            item.ConcurrencyVersion++;
        }
        RecalculateDocumentTotals(doc, now);
        if (currentUser.ResearcherId != owner || currentUser.ActiveSessionId != session || currentUser.IsLocked)
            throw new UnauthorizedAccessException("The researcher session changed. The outline operation was canceled.");
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        memoryCache?.InvalidateWorkspace(request.WorkspaceId);
        return MapDocumentDto(doc, workspace.Status == SkiliteScholar.Domain.Workspaces.WorkspaceStatus.Archived, false);
    }

    private static void ApplyOutlineNumbering(ResearchDocument doc, ResearchTemplate? template)
    {
        var templateSections = template?.Sections.ToDictionary(s => s.Id) ?? [];
        var hierarchy = doc.Sections.Select(s =>
        {
            var source = s.TemplateSectionId.HasValue ? templateSections.GetValueOrDefault(s.TemplateSectionId.Value) : null;
            return new ResearchTemplateSection { Id = s.Id, ParentSectionId = s.ParentSectionId, Title = s.Title,
                DisplayOrder = s.DisplayOrder, Classification = s.Classification, IsNumbered = source?.IsNumbered ?? true,
                CustomNumberingPrefix = source?.CustomNumberingPrefix };
        }).ToList();
        TemplateHierarchyEngine.ValidateHierarchy(hierarchy);
        var levels = hierarchy.ToDictionary(s => s.Id, s => s.NestingLevel);
        var activeIds = doc.Sections.Where(s => !s.IsArchivedByTemplateSync).Select(s => s.Id).ToHashSet();
        var displays = TemplateHierarchyEngine.ComputeDisplayNumbering(hierarchy.Where(s => activeIds.Contains(s.Id)).ToList(), template?.Formatting ?? new());
        foreach (var section in doc.Sections)
        {
            var number = displays.TryGetValue(section.Id, out var display) ? display.DisplayNumber : section.DisplayNumber;
            if (section.NestingLevel != levels[section.Id] || section.DisplayNumber != number) section.ConcurrencyVersion++;
            section.NestingLevel = levels[section.Id];
            section.DisplayNumber = number;
        }
    }

    private static List<ResearchDocumentSection> GetOutlineSubtree(IEnumerable<ResearchDocumentSection> sections, Guid rootId)
    {
        var all = sections.ToArray();
        var ids = new HashSet<Guid> { rootId };
        while (true)
        {
            var added = false;
            foreach (var item in all)
                if (item.ParentSectionId.HasValue && ids.Contains(item.ParentSectionId.Value)) added |= ids.Add(item.Id);
            if (!added) break;
        }
        return all.Where(s => ids.Contains(s.Id)).ToList();
    }
}
