using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Sources;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Sources;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Sources;

/// <summary>
/// Manages persistent workspace-scoped research notes distinguishing direct source quotations
/// (with preserved attribution and page/location) from the researcher's own commentary.
/// </summary>
public sealed class ResearchNoteService(
    IDbContextFactory<ScholarDbContext> contextFactory,
    ICurrentUserContext currentUser,
    IWorkspaceService workspaceService,
    TimeProvider timeProvider) : IResearchNoteService
{
    public async Task<IReadOnlyList<ResearchNoteDto>> ListAsync(
        Guid workspaceId,
        Guid? academicSourceId = null,
        string? query = null,
        CancellationToken cancellationToken = default)
    {
        await EnsureAuthorizedAsync(workspaceId, requireEditable: false, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var q = context.ResearchNotes
            .AsNoTracking()
            .Where(n => n.WorkspaceId == workspaceId);

        if (academicSourceId.HasValue)
        {
            q = q.Where(n => n.AcademicSourceId == academicSourceId.Value);
        }

        var notes = await q.OrderByDescending(n => n.UpdatedUtc).ToListAsync(cancellationToken).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim();
            notes = notes.Where(n =>
                n.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                n.Content.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (n.QuotedPassage?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (n.PageOrLocation?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();
        }

        var sourceIds = notes.Where(n => n.AcademicSourceId.HasValue).Select(n => n.AcademicSourceId!.Value).Distinct().ToList();
        var titles = sourceIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await context.AcademicSources
                .AsNoTracking()
                .Where(s => s.WorkspaceId == workspaceId && sourceIds.Contains(s.Id))
                .ToDictionaryAsync(s => s.Id, s => s.Title, cancellationToken)
                .ConfigureAwait(false);

        return notes.Select(n => Map(n, n.AcademicSourceId.HasValue ? titles.GetValueOrDefault(n.AcademicSourceId.Value) : null)).ToList();
    }

    public async Task<ResearchNoteDto> CreateAsync(
        Guid workspaceId,
        SaveResearchNoteRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(request);
        await EnsureAuthorizedAsync(workspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        string? sourceTitle = null;

        if (request.AcademicSourceId.HasValue)
        {
            sourceTitle = await context.AcademicSources
                .AsNoTracking()
                .Where(s => s.Id == request.AcademicSourceId.Value && s.WorkspaceId == workspaceId)
                .Select(s => s.Title)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("Referenced academic source does not belong to this workspace.");
        }

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var note = new ResearchNote
        {
            Id = Guid.NewGuid(),
            WorkspaceId = workspaceId,
            AcademicSourceId = request.AcademicSourceId,
            Title = Truncate(request.Title, ResearchNote.MaxTitleLength)!,
            Content = Truncate(request.Content, ResearchNote.MaxContentLength) ?? string.Empty,
            NoteKind = request.NoteKind,
            QuotedPassage = Truncate(request.QuotedPassage, ResearchNote.MaxContentLength),
            PageOrLocation = Truncate(request.PageOrLocation, 160),
            AttributionText = Truncate(request.AttributionText, 300),
            LinkedObjectiveId = request.LinkedObjectiveId,
            LinkedTemplateSectionId = request.LinkedTemplateSectionId,
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        };

        context.ResearchNotes.Add(note);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return Map(note, sourceTitle);
    }

    public async Task<ResearchNoteDto> UpdateAsync(
        Guid workspaceId,
        Guid noteId,
        SaveResearchNoteRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(request);
        await EnsureAuthorizedAsync(workspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);

        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var note = await context.ResearchNotes
            .FirstOrDefaultAsync(n => n.Id == noteId && n.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Research note not found or does not belong to this workspace.");

        string? sourceTitle = null;
        if (request.AcademicSourceId.HasValue)
        {
            sourceTitle = await context.AcademicSources
                .AsNoTracking()
                .Where(s => s.Id == request.AcademicSourceId.Value && s.WorkspaceId == workspaceId)
                .Select(s => s.Title)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false)
                ?? throw new UnauthorizedAccessException("Referenced academic source does not belong to this workspace.");
        }

        note.AcademicSourceId = request.AcademicSourceId;
        note.Title = Truncate(request.Title, ResearchNote.MaxTitleLength)!;
        note.Content = Truncate(request.Content, ResearchNote.MaxContentLength) ?? string.Empty;
        note.NoteKind = request.NoteKind;
        note.QuotedPassage = Truncate(request.QuotedPassage, ResearchNote.MaxContentLength);
        note.PageOrLocation = Truncate(request.PageOrLocation, 160);
        note.AttributionText = Truncate(request.AttributionText, 300);
        note.LinkedObjectiveId = request.LinkedObjectiveId;
        note.LinkedTemplateSectionId = request.LinkedTemplateSectionId;
        note.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Map(note, sourceTitle);
    }

    public async Task DeleteAsync(Guid workspaceId, Guid noteId, CancellationToken cancellationToken = default)
    {
        await EnsureAuthorizedAsync(workspaceId, requireEditable: true, cancellationToken).ConfigureAwait(false);
        await using var context = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var note = await context.ResearchNotes
            .FirstOrDefaultAsync(n => n.Id == noteId && n.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Research note not found or does not belong to this workspace.");

        context.ResearchNotes.Remove(note);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task EnsureAuthorizedAsync(Guid workspaceId, bool requireEditable, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || !currentUser.ResearcherId.HasValue)
        {
            throw new UnauthorizedAccessException("An authenticated, unlocked researcher session is required.");
        }

        await workspaceService.EnsureAuthorizedOwnerAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        if (requireEditable)
        {
            await using var ctx = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var status = await ctx.Workspaces
                .AsNoTracking()
                .Where(w => w.Id == workspaceId)
                .Select(w => w.Status)
                .FirstAsync(cancellationToken)
                .ConfigureAwait(false);
            if (status == WorkspaceStatus.Archived)
            {
                throw new InvalidOperationException("Archived workspaces are read-only. Restore the workspace before editing notes.");
            }
        }
    }

    private static void Validate(SaveResearchNoteRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Title))
        {
            throw new ArgumentException("Note title is required.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.Content) && string.IsNullOrWhiteSpace(request.QuotedPassage))
        {
            throw new ArgumentException("Enter note commentary or a quoted passage.", nameof(request));
        }
    }

    private static ResearchNoteDto Map(ResearchNote n, string? sourceTitle) => new(
        n.Id, n.WorkspaceId, n.AcademicSourceId, sourceTitle,
        n.Title, n.Content, n.NoteKind, n.QuotedPassage, n.PageOrLocation, n.AttributionText,
        n.LinkedObjectiveId, n.LinkedTemplateSectionId, n.CreatedUtc, n.UpdatedUtc);

    private static string? Truncate(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var t = value.Trim();
        return t.Length <= maxLen ? t : t[..maxLen];
    }
}
