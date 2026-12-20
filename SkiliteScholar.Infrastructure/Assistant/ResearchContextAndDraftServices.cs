using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Assistant;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Assistant;

/// <summary>
/// Centralized <see cref="IResearchContextService"/> combining workspace, Research Starter,
/// privacy-filtered academic profile, active template section, deduplicated retrieved passages,
/// project evidence, and research notes into an immutable, revision-tracked snapshot.
/// </summary>
public sealed class ResearchContextService(
    IResearchContextEngine contextEngine,
    IResearchNoteService noteService) : IResearchContextService
{
    public async Task<ResearchContextSnapshot> BuildSnapshotAsync(
        BuildResearchContextRequest request,
        CancellationToken cancellationToken = default)
    {
        var assembled = await contextEngine.BuildContextAsync(request, cancellationToken).ConfigureAwait(false);

        // Deduplicate substantially identical passages while preserving order.
        var deduped = assembled.RetrievedAcademicEvidence
            .GroupBy(e => NormalizeForDedup(e.RetrievedPassage))
            .Select(g => g.First())
            .ToList();

        if (deduped.Count != assembled.RetrievedAcademicEvidence.Count)
        {
            assembled = assembled with { RetrievedAcademicEvidence = deduped };
        }

        IReadOnlyList<ResearchNoteDto> notes = [];
        if (request.IncludeResearchNotes)
        {
            var allNotes = await noteService.ListAsync(request.WorkspaceId, null, null, cancellationToken).ConfigureAwait(false);
            notes = allNotes.Take(6).ToList();
        }

        var revHash = ComputeRevisionHash(assembled, notes);
        return new ResearchContextSnapshot(revHash, assembled, notes);
    }

    public string FormatReadablePreview(ResearchContextSnapshot snapshot)
    {
        var c = snapshot.Context;
        var sb = new StringBuilder();
        sb.AppendLine($"SKILITE SCHOLAR — RESEARCH CONTEXT PREVIEW (Rev {snapshot.ContextRevisionHash})");
        sb.AppendLine($"Workspace: {c.WorkspaceTitle}");
        sb.AppendLine($"Document Type: {ResearchDocumentTypeMetadata.GetDisplayName(c.DocumentType)} ({(ResearchDocumentTypeMetadata.IsProposal(c.DocumentType) ? "Planned Research / Proposal" : "Evidence-Based Report")})");
        sb.AppendLine($"Document Purpose Guidance: {ResearchDocumentTypeMetadata.GetAiWritingDirective(c.DocumentType)}");
        sb.AppendLine($"Mode: {c.Mode} | Operation: {c.RequestType}");
        sb.AppendLine($"AI Provider: {c.ActiveProviderDisplayName ?? c.ConfiguredProvider.ToString()} ({c.ConfiguredModelId})");
        sb.AppendLine($"Estimated Input Size: ~{c.EstimatedInputTokens:N0} / {c.MaxInputTokenBudget:N0} tokens" + (c.WasTrimmedForBudget ? " [budget trimmed]" : string.Empty));
        sb.AppendLine("Privacy: Phone numbers, email addresses, student index numbers, API keys, and excluded evidence are never transmitted.");
        sb.AppendLine();

        if (c.StarterContext is { } st)
        {
            sb.AppendLine($"[Research Starter · Rev {st.ContextRevision}]");
            sb.AppendLine($"Topic: {st.ProjectTitle}");
            if (st.ExtendedProfile is { } ext)
            {
                sb.AppendLine($"Implementation Status: {Domain.ResearchStarter.ProjectImplementationStatusMetadata.GetDisplayName(ext.ImplementationStatus)}");
                if (!string.IsNullOrWhiteSpace(ext.TechnologyStack)) sb.AppendLine($"Technology Stack: {ext.TechnologyStack}");
            }
            if (!string.IsNullOrWhiteSpace(st.AcademicContext.Institution))
            {
                sb.AppendLine($"Academic Context: {st.AcademicContext.Institution} · {st.AcademicContext.ProgrammeOfStudy ?? "Software Development"} ({st.AcademicContext.AcademicLevel?.ToString() ?? "Unspecified"})");
            }
            sb.AppendLine($"Objectives: {st.Objectives.Count} | Custom Fields Included: {st.IncludedCustomFields.Count}");
            sb.AppendLine();
        }

        if (c.SectionContext is { } sec)
        {
            sb.AppendLine($"[Active Template Section · {sec.TemplateName} Rev {sec.TemplateRevision}]");
            sb.AppendLine($"Section: {sec.VisibleTitle} ({sec.Classification})");
            if (!string.IsNullOrWhiteSpace(sec.Guidance.Purpose)) sb.AppendLine($"Purpose: {sec.Guidance.Purpose}");
            sb.AppendLine();
        }

        sb.AppendLine($"[Academic Evidence · {c.RetrievedAcademicEvidence.Count} passage(s)]");
        foreach (var ev in c.RetrievedAcademicEvidence)
        {
            sb.AppendLine($"  • {ev.SourceTitle} ({ev.PublicationYear?.ToString() ?? "n.d."}, {ev.LocationLabel}) [{ev.RetrievalMethodLabel}]");
        }

        if (c.SelectedProjectEvidence.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"[Project Evidence · {c.SelectedProjectEvidence.Count} item(s)]");
            foreach (var pe in c.SelectedProjectEvidence)
            {
                sb.AppendLine($"  • {pe.Title} ({pe.Category})");
            }
        }

        if (snapshot.IncludedNotes.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"[Research Notes · {snapshot.IncludedNotes.Count} note(s)]");
            foreach (var n in snapshot.IncludedNotes)
            {
                sb.AppendLine($"  • {n.Title} ({n.NoteKind})");
            }
        }

        if (c.MissingInformationWarnings.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("[Missing Information Warnings]");
            foreach (var w in c.MissingInformationWarnings) sb.AppendLine($"  ! {w}");
        }

        return sb.ToString().TrimEnd();
    }

    private static string NormalizeForDedup(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim().ToLowerInvariant();

    private static string ComputeRevisionHash(AssembledResearchContext c, IReadOnlyList<ResearchNoteDto> notes)
    {
        var raw = $"{c.WorkspaceId:N}|st:{c.StarterContext?.ContextRevision ?? 0}|tpl:{c.SectionContext?.ActiveTemplateId:N}:{c.SectionContext?.TemplateRevision ?? 0}|sec:{c.SectionContext?.SelectedSectionId:N}|ev:{string.Join(',', c.RetrievedAcademicEvidence.Select(e => e.EvidenceRefId.ToString("N")))}|notes:{notes.Count}";
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(bytes.AsSpan(0, 6)).ToLowerInvariant();
    }
}

/// <summary>
/// Persists researcher-owned, workspace-scoped reusable AI research drafts for Phase 7A/7B Research Writer.
/// </summary>
public sealed class SavedResearchDraftService(
    IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser,
    IWorkspaceService workspaceService,
    TimeProvider timeProvider) : ISavedResearchDraftService
{
    public async Task<IReadOnlyList<SavedResearchDraftDto>> ListAsync(Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedAsync(workspaceId, requireEditable: false, cancellationToken).ConfigureAwait(false);
        await using var ctx = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var items = await ctx.SavedResearchDrafts
            .AsNoTracking()
            .Where(d => d.WorkspaceId == workspaceId && d.ResearcherId == researcherId)
            .OrderByDescending(d => d.UpdatedUtc)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return items.Select(Map).ToList();
    }

    public async Task<SavedResearchDraftDto> SaveAsync(SaveResearchDraftRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Title)) throw new ArgumentException("Draft title is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(request.Content)) throw new ArgumentException("Draft content is required.", nameof(request));

        var researcherId = await EnsureAuthorizedAsync(request.WorkspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;

        var entity = new SavedResearchDraft
        {
            Id = Guid.NewGuid(),
            WorkspaceId = request.WorkspaceId,
            ResearcherId = researcherId,
            SourceConversationId = request.SourceConversationId,
            SourceMessageId = request.SourceMessageId,
            TargetTemplateSectionId = request.TargetTemplateSectionId,
            Title = request.Title.Trim().Length > SavedResearchDraft.MaxTitleLength
                ? request.Title.Trim()[..SavedResearchDraft.MaxTitleLength]
                : request.Title.Trim(),
            Content = request.Content.Trim(),
            ContextMode = request.ContextMode,
            ModelUsed = request.ModelUsed,
            StarterContextRevision = request.StarterContextRevision,
            ActiveTemplateRevision = request.ActiveTemplateRevision,
            ProvisionalCitationsSummary = request.ProvisionalCitationsSummary,
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        };

        await using var ctx = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        ctx.SavedResearchDrafts.Add(entity);
        await ctx.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return Map(entity);
    }

    public async Task DeleteAsync(Guid workspaceId, Guid draftId, CancellationToken cancellationToken = default)
    {
        var researcherId = await EnsureAuthorizedAsync(workspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        await using var ctx = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var entity = await ctx.SavedResearchDrafts
            .FirstOrDefaultAsync(d => d.Id == draftId && d.WorkspaceId == workspaceId && d.ResearcherId == researcherId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Saved research draft not found or unauthorized.");

        ctx.SavedResearchDrafts.Remove(entity);
        await ctx.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<Guid> EnsureAuthorizedAsync(Guid workspaceId, bool requireEditable, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        }

        await workspaceService.EnsureAuthorizedOwnerAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        if (requireEditable)
        {
            await using var ctx = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var status = await ctx.Workspaces.AsNoTracking().Where(w => w.Id == workspaceId).Select(w => w.Status).FirstAsync(cancellationToken).ConfigureAwait(false);
            if (status == WorkspaceStatus.Archived)
            {
                throw new InvalidOperationException("Archived workspaces are read-only.");
            }
        }

        return currentUser.ResearcherId.Value;
    }

    private static SavedResearchDraftDto Map(SavedResearchDraft d) => new(
        d.Id, d.WorkspaceId, d.SourceConversationId, d.SourceMessageId, d.TargetTemplateSectionId,
        d.Title, d.Content, d.ContextMode, d.ModelUsed, d.StarterContextRevision, d.ActiveTemplateRevision,
        d.ProvisionalCitationsSummary, d.CreatedUtc, d.UpdatedUtc);
}
