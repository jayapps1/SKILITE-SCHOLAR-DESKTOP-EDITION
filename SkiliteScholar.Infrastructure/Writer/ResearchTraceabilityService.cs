using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Writer;

/// <summary>
/// Manages the project-scoped Research Traceability Matrix (linking Research Objectives, Questions,
/// Document Sections, Academic References, Project Evidence, Requirements, Findings, and Phase 8 Diagram extension points)
/// and calculates real persisted manuscript progress metrics without fabricated percentages.
/// </summary>
public sealed class ResearchTraceabilityService(
    IDbContextFactory<ScholarDbContext> dbFactory,
    ICurrentUserContext currentUser,
    TimeProvider timeProvider) : IResearchTraceabilityService
{
    public async Task<IReadOnlyList<TraceabilityLinkDto>> ListMatrixAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var links = await db.ResearchTraceabilityLinks.AsNoTracking()
            .Where(l => l.WorkspaceId == workspaceId)
            .OrderByDescending(l => l.UpdatedUtc)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var starter = await db.ResearchStarters.AsNoTracking()
            .Include(s => s.Objectives)
            .Include(s => s.Questions)
            .FirstOrDefaultAsync(s => s.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false);

        var objMap = starter?.Objectives.ToDictionary(o => o.Id, o => o.Statement) ?? [];
        var qMap = starter?.Questions.ToDictionary(q => q.Id, q => q.QuestionText) ?? [];

        var archived = await SkiliteScholar.Infrastructure.ResearchStarter.CanonicalResearchLifecycle.ArchivedAsync(db, workspaceId, cancellationToken).ConfigureAwait(false);
        foreach (var item in archived)
        {
            if (item.Kind == SkiliteScholar.Domain.ResearchStarter.AlignmentComponentKind.Objective && objMap.TryGetValue(item.Id, out var objective)) objMap[item.Id] = "[Archived] " + objective;
            if (item.Kind == SkiliteScholar.Domain.ResearchStarter.AlignmentComponentKind.Question && qMap.TryGetValue(item.Id, out var question)) qMap[item.Id] = "[Archived] " + question;
        }
        var secMap = await db.ResearchDocumentSections.AsNoTracking()
            .Where(s => s.ResearchDocument != null && s.ResearchDocument.WorkspaceId == workspaceId)
            .ToDictionaryAsync(s => s.Id, s => string.IsNullOrWhiteSpace(s.DisplayNumber) ? s.Title : $"{s.DisplayNumber} {s.Title}", cancellationToken)
            .ConfigureAwait(false);

        var refMap = await db.AcademicSources.AsNoTracking()
            .Where(s => s.WorkspaceId == workspaceId)
            .ToDictionaryAsync(s => s.Id, s => s.Title, cancellationToken)
            .ConfigureAwait(false);

        var evMap = await db.ProjectEvidenceItems.AsNoTracking()
            .Where(e => e.WorkspaceId == workspaceId)
            .ToDictionaryAsync(e => e.Id, e => e.Title, cancellationToken)
            .ConfigureAwait(false);

        return links.Select(l => new TraceabilityLinkDto(
            l.Id, l.WorkspaceId, l.ObjectiveId,
            objMap.GetValueOrDefault(l.ObjectiveId, "Research Objective"),
            l.ResearchQuestionId,
            l.ResearchQuestionId.HasValue ? qMap.GetValueOrDefault(l.ResearchQuestionId.Value) : null,
            l.SectionId,
            l.SectionId.HasValue ? secMap.GetValueOrDefault(l.SectionId.Value) : null,
            l.ReferenceId,
            l.ReferenceId.HasValue ? refMap.GetValueOrDefault(l.ReferenceId.Value) : null,
            l.ProjectEvidenceId,
            l.ProjectEvidenceId.HasValue ? evMap.GetValueOrDefault(l.ProjectEvidenceId.Value) : null,
            l.RequirementLabel,
            l.FindingOrConclusionSummary,
            l.DiagramArtifactId,
            l.TestEvidenceArtifactId,
            l.IsConfirmedByResearcher,
            l.Notes,
            l.UpdatedUtc)).ToList();
    }

    public async Task<TraceabilityLinkDto> SaveLinkAsync(SaveTraceabilityLinkRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        ResearchTraceabilityLink entity;
        if (request.LinkId.HasValue)
        {
            entity = await db.ResearchTraceabilityLinks
                .FirstOrDefaultAsync(l => l.WorkspaceId == request.WorkspaceId && l.Id == request.LinkId.Value, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new InvalidOperationException("Traceability link was not found.");
        }
        else
        {
            entity = new ResearchTraceabilityLink
            {
                Id = Guid.NewGuid(),
                WorkspaceId = request.WorkspaceId,
                CreatedUtc = utcNow
            };
            db.ResearchTraceabilityLinks.Add(entity);
        }

        entity.ObjectiveId = request.ObjectiveId;
        entity.ResearchQuestionId = request.ResearchQuestionId;
        entity.SectionId = request.SectionId;
        entity.ReferenceId = request.ReferenceId;
        entity.ProjectEvidenceId = request.ProjectEvidenceId;
        entity.RequirementLabel = string.IsNullOrWhiteSpace(request.RequirementLabel) ? null : request.RequirementLabel.Trim();
        entity.FindingOrConclusionSummary = string.IsNullOrWhiteSpace(request.FindingOrConclusionSummary) ? null : request.FindingOrConclusionSummary.Trim();
        entity.IsConfirmedByResearcher = request.IsConfirmedByResearcher;
        entity.Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
        entity.UpdatedUtc = utcNow;

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var matrix = await ListMatrixAsync(request.WorkspaceId, cancellationToken).ConfigureAwait(false);
        return matrix.Single(x => x.Id == entity.Id);
    }

    public async Task DeleteLinkAsync(Guid workspaceId, Guid linkId, CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var entity = await db.ResearchTraceabilityLinks
            .FirstOrDefaultAsync(l => l.WorkspaceId == workspaceId && l.Id == linkId, cancellationToken)
            .ConfigureAwait(false);
        if (entity is null) return;
        db.ResearchTraceabilityLinks.Remove(entity);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<WorkspaceDocumentProgressDto> GetDocumentProgressAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var doc = await db.ResearchDocuments.AsNoTracking()
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false);

        var activeTemplate = await db.ResearchTemplates.AsNoTracking()
            .Include(t => t.Sections)
            .FirstOrDefaultAsync(t => t.WorkspaceId == workspaceId && t.Status == TemplateStatus.Active, cancellationToken)
            .ConfigureAwait(false);
        var optionalTplIds = activeTemplate?.Sections.Where(s => s.IsOptional).Select(s => s.Id).ToHashSet() ?? [];

        var activeSections = doc?.Sections.Where(s => !s.IsArchivedByTemplateSync).ToList() ?? [];
        var requiredSections = activeSections.Where(s => !s.TemplateSectionId.HasValue || !optionalTplIds.Contains(s.TemplateSectionId.Value)).ToList();
        var optionalSectionsCount = activeSections.Count - requiredSections.Count;

        var completedRequired = requiredSections.Count(s => s.CompletionStatus is SectionCompletionStatus.DraftComplete or SectionCompletionStatus.Reviewed);
        var needingReview = requiredSections.Count(s => s.CompletionStatus == SectionCompletionStatus.InProgress);
        var emptyRequired = requiredSections.Count(s => s.WordCount == 0 && !activeSections.Any(c => c.ParentSectionId == s.Id));

        var citedRefIds = await db.DocumentCitationAnchors.AsNoTracking()
            .Where(a => a.WorkspaceId == workspaceId && a.ReferenceId.HasValue)
            .Select(a => a.ReferenceId!.Value)
            .Distinct()
            .CountAsync(cancellationToken)
            .ConfigureAwait(false);

        var unresolvedCitations = await db.DocumentCitationAnchors.AsNoTracking()
            .CountAsync(a => a.WorkspaceId == workspaceId && !a.ReferenceId.HasValue, cancellationToken)
            .ConfigureAwait(false);

        var openReviewIssues = await db.ManuscriptReviewFindings.AsNoTracking()
            .CountAsync(f => f.WorkspaceId == workspaceId && (f.Status == ReviewFindingStatus.Open || f.Status == ReviewFindingStatus.Outdated), cancellationToken)
            .ConfigureAwait(false);

        var starter = await db.ResearchStarters.AsNoTracking()
            .Include(s => s.Objectives)
            .FirstOrDefaultAsync(s => s.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false);
        await SkiliteScholar.Infrastructure.ResearchStarter.CanonicalResearchLifecycle.FilterDetachedGraphAsync(db, starter, workspaceId, cancellationToken).ConfigureAwait(false);
        var activeObjectiveIds = starter?.Objectives.Select(o => o.Id).ToArray() ?? [];
        var totalObjectives = activeObjectiveIds.Length;
        var coveredObjectives = totalObjectives == 0
            ? 0
            : await db.ResearchTraceabilityLinks.AsNoTracking()
                .Where(l => l.WorkspaceId == workspaceId && l.SectionId.HasValue && activeObjectiveIds.Contains(l.ObjectiveId))
                .Select(l => l.ObjectiveId)
                .Distinct()
                .CountAsync(cancellationToken)
                .ConfigureAwait(false);

        return new WorkspaceDocumentProgressDto(
            workspaceId,
            RequiredSectionsCount: requiredSections.Count,
            CompletedRequiredSectionsCount: completedRequired,
            SectionsRequiringReviewCount: needingReview,
            EmptyRequiredSectionsCount: emptyRequired,
            OptionalSectionsCount: optionalSectionsCount,
            TotalWordCount: doc?.TotalWordCount ?? 0,
            CitedReferencesCount: citedRefIds,
            UnresolvedCitationsCount: unresolvedCitations,
            OpenReviewIssuesCount: openReviewIssues,
            TotalObjectivesCount: totalObjectives,
            CoveredObjectivesCount: Math.Min(totalObjectives, coveredObjectives),
            LastDocumentModifiedUtc: doc?.LastSavedUtc ?? doc?.UpdatedUtc);
    }

    private async Task AuthorizeWorkspaceAsync(Guid workspaceId, bool requireWritable, CancellationToken ct)
    {
        if (!currentUser.IsAuthenticated || currentUser.ResearcherId is null || currentUser.IsLocked)
            throw new UnauthorizedAccessException("An active unlocked session is required.");
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ws = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == workspaceId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Workspace was not found.");
        if (ws.OwnerResearcherId != currentUser.ResearcherId.Value)
            throw new UnauthorizedAccessException("You do not have permission to access this workspace.");
        if (requireWritable && ws.Status == WorkspaceStatus.Archived)
            throw new InvalidOperationException("Archived workspaces are read-only.");
    }
}
