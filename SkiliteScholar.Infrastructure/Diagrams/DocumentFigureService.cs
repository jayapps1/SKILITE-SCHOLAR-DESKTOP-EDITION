using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Diagrams;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Diagrams;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Persistence;
using SkiliteScholar.Infrastructure.Caching;

namespace SkiliteScholar.Infrastructure.Diagrams;

/// <summary>
/// Manages dynamic editable links between ResearchDocumentSections and DiagramArtifacts,
/// automatic Continuous/Chapter-Based Figure numbering, cross-reference keys, List of Figures generation,
/// and live in-report figure updates when the underlying diagram artifact is edited.
/// </summary>
public sealed class DocumentFigureService(
    IDbContextFactory<ScholarDbContext> dbFactory,
    ICurrentUserContext currentUser,
    IWorkspaceStorageService workspaceStorage,
    TimeProvider timeProvider) : IDocumentFigureService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public async Task<DocumentFigureAnchorDto> InsertDiagramIntoSectionAsync(
        InsertFigureIntoReportRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: true, ct).ConfigureAwait(false);
        var session = currentUser.ActiveSessionId;
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var doc = await db.ResearchDocuments
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == request.WorkspaceId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Research document has not been initialized yet.");

        var sec = doc.Sections.FirstOrDefault(s => s.Id == request.SectionId && !s.IsArchivedByTemplateSync)
            ?? throw new InvalidOperationException("Target document section was not found.");

        var diagram = await db.DiagramArtifacts.AsNoTracking()
            .FirstOrDefaultAsync(d => d.WorkspaceId == request.WorkspaceId && d.Id == request.DiagramArtifactId, ct)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Diagram artifact was not found in this workspace.");

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        DocumentFigureAnchor anchor;

        if (request.ReplaceExistingFigureAnchorId.HasValue)
        {
            if (!request.ConfirmedReplaceExisting)
            {
                throw new InvalidOperationException("Explicit confirmation is required before replacing an existing figure.");
            }
            anchor = await db.DocumentFigureAnchors
                .FirstOrDefaultAsync(f => f.WorkspaceId == request.WorkspaceId && f.ResearchDocumentSectionId == sec.Id
                    && f.Id == request.ReplaceExistingFigureAnchorId.Value, ct)
                .ConfigureAwait(false)
                ?? throw new InvalidOperationException("Existing figure anchor was not found.");

            anchor.DiagramArtifactId = diagram.Id;
            anchor.SyncedDiagramRevision = diagram.CurrentRevisionNumber;
            anchor.Caption = string.IsNullOrWhiteSpace(request.CaptionOverride) ? diagram.Caption : request.CaptionOverride.Trim();
            anchor.AcademicExplanation = request.AcademicExplanation ?? anchor.AcademicExplanation;
            anchor.ExplanationDiagramRevision = request.AcademicExplanation is not null ? diagram.CurrentRevisionNumber : 0;
            anchor.SourceAttribution = request.SourceAttribution ?? diagram.SourceAttribution;
            anchor.SupportingReferenceId = request.SupportingReferenceId ?? diagram.LinkedReferenceId;
            anchor.UpdatedUtc = utcNow;
        }
        else
        {
            // Prevent accidental duplicate insertion of the exact same diagram in the same section
            var alreadyInserted = await db.DocumentFigureAnchors
                .AnyAsync(f => f.ResearchDocumentSectionId == sec.Id && f.DiagramArtifactId == diagram.Id, ct).ConfigureAwait(false);
            if (alreadyInserted)
            {
                throw new InvalidOperationException(
                    $"\"{diagram.Title}\" is already inserted in this section. Use Update Diagram or confirm Replace Existing Figure instead.");
            }

            var nextPos = ((await db.DocumentFigureAnchors
                .Where(f => f.ResearchDocumentSectionId == sec.Id)
                .Select(f => (int?)f.PositionOrder)
                .MaxAsync(ct).ConfigureAwait(false)) ?? -1) + 1;

            anchor = new DocumentFigureAnchor
            {
                Id = Guid.NewGuid(),
                WorkspaceId = request.WorkspaceId,
                ResearchDocumentId = doc.Id,
                ResearchDocumentSectionId = sec.Id,
                DiagramArtifactId = diagram.Id,
                SyncedDiagramRevision = diagram.CurrentRevisionNumber,
                PositionOrder = nextPos,
                CrossReferenceKey = $"fig:{Guid.NewGuid():N}"[..12],
                Caption = string.IsNullOrWhiteSpace(request.CaptionOverride) ? diagram.Caption : request.CaptionOverride.Trim(),
                AcademicExplanation = string.IsNullOrWhiteSpace(request.AcademicExplanation) ? null : request.AcademicExplanation.Trim(),
                ExplanationDiagramRevision = string.IsNullOrWhiteSpace(request.AcademicExplanation) ? null : diagram.CurrentRevisionNumber,
                SourceAttribution = request.SourceAttribution ?? diagram.SourceAttribution,
                SupportingReferenceId = request.SupportingReferenceId ?? diagram.LinkedReferenceId,
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow
            };
            db.DocumentFigureAnchors.Add(anchor);
        }

        // Embed a structured linked image block directly into the section's StructuredSectionContent JSON
        var content = DeserializeContent(sec.StructuredContentJson);
        var blocks = (content.Blocks ?? []).ToList();
        var relPath = diagram.RenderedPngRelativePath ?? diagram.RenderedSvgRelativePath ?? string.Empty;
        if (string.IsNullOrWhiteSpace(relPath) || Path.IsPathRooted(relPath)) throw new UnauthorizedAccessException("A managed figure representation is required.");
        DiskCachePathValidator.ValidatePathWithinRoot(workspaceStorage.GetWorkspaceRootPath(actor.OwnerResearcherId, actor.Id),
            Path.Combine(workspaceStorage.GetWorkspaceRootPath(actor.OwnerResearcherId, actor.Id), relPath));

        var existingBlockIdx = blocks.FindIndex(b => b.Image?.FigureAnchorId == anchor.Id);
        var figureBlock = new StructuredBlock("image", "Center",
            Image: new StructuredImageRef(relPath, anchor.Caption, request.DisplayWidthPx ?? 540,
                request.DisplayHeightPx ?? 340, diagram.Id, anchor.Id));

        if (existingBlockIdx >= 0) blocks[existingBlockIdx] = figureBlock;
        else if (request.InsertAtBlockIndex is { } index)
        {
            if (index < 0 || index > blocks.Count) throw new InvalidOperationException("The selected figure location is no longer available. Review the current section before inserting.");
            blocks.Insert(index, figureBlock);
        }
        else blocks.Add(figureBlock);

        if (!string.IsNullOrWhiteSpace(request.AcademicExplanation))
        {
            blocks.Add(new StructuredBlock("paragraph", "Justify",
                Runs: [new StructuredInlineRun(request.AcademicExplanation.Trim())]));
            sec.PlainTextSnapshot = string.IsNullOrWhiteSpace(sec.PlainTextSnapshot)
                ? request.AcademicExplanation.Trim()
                : $"{sec.PlainTextSnapshot.TrimEnd()}\n\n{request.AcademicExplanation.Trim()}";
            sec.WordCount = sec.PlainTextSnapshot.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Length;
            sec.CharacterCount = sec.PlainTextSnapshot.Length;
        }

        sec.StructuredContentJson = JsonSerializer.Serialize(new StructuredSectionContent(1, blocks), JsonOpts);
        sec.UpdatedUtc = utcNow;
        sec.LastSavedUtc = utcNow;
        sec.ConcurrencyVersion++;

        EnsureFigureActor(actor, session);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        var report = await BuildListOfFiguresAsync(request.WorkspaceId, null, ct).ConfigureAwait(false);
        var insertedDto = report.Entries.Single(e => e.Id == anchor.Id);

        if (request.InsertCrossReferenceSentence && !request.ReplaceExistingFigureAnchorId.HasValue)
        {
            var refreshed = DeserializeContent(sec.StructuredContentJson).Blocks.ToList();
            var figIdx = refreshed.FindIndex(b => b.Image?.FigureAnchorId == anchor.Id);
            var crossRef = new StructuredBlock("paragraph", "Justify",
                Runs: [new("As illustrated in "), new(insertedDto.FigureNumberLabel, FigureAnchorId: anchor.Id),
                    new($", {anchor.Caption.TrimEnd('.')}.")]);
            if (figIdx >= 0) refreshed.Insert(figIdx, crossRef);
            else refreshed.Add(crossRef);

            sec.StructuredContentJson = JsonSerializer.Serialize(new StructuredSectionContent(1, refreshed), JsonOpts);
            sec.PlainTextSnapshot = string.IsNullOrWhiteSpace(sec.PlainTextSnapshot)
                ? string.Concat(crossRef.Runs!.Select(r => r.Text))
                : $"{sec.PlainTextSnapshot.TrimEnd()}\n\n{string.Concat(crossRef.Runs!.Select(r => r.Text))}";
            sec.WordCount = sec.PlainTextSnapshot.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Length;
            sec.CharacterCount = sec.PlainTextSnapshot.Length;
            sec.ConcurrencyVersion++;
            EnsureFigureActor(actor, session);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return insertedDto;
    }

    public async Task<DocumentFigureAnchorDto> InsertRenderedImageFigureIntoSectionAsync(
        InsertRenderedImageFigureRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: true, ct).ConfigureAwait(false);
        var session = currentUser.ActiveSessionId;
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var doc = await db.ResearchDocuments
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == request.WorkspaceId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Research document has not been initialized yet.");

        var sec = doc.Sections.FirstOrDefault(s => s.Id == request.SectionId && !s.IsArchivedByTemplateSync)
            ?? throw new InvalidOperationException("Target document section was not found.");

        if (Path.IsPathRooted(request.RelativeWorkspaceImagePath)) throw new UnauthorizedAccessException("Figure paths must be workspace relative.");
        var root = workspaceStorage.GetWorkspaceRootPath(actor.OwnerResearcherId, actor.Id);
        DiskCachePathValidator.ValidatePathWithinRoot(root, Path.Combine(root, request.RelativeWorkspaceImagePath));

        var nextPos = ((await db.DocumentFigureAnchors
            .Where(f => f.ResearchDocumentSectionId == sec.Id)
            .Select(f => (int?)f.PositionOrder)
            .MaxAsync(ct).ConfigureAwait(false)) ?? -1) + 1;

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var caption = string.IsNullOrWhiteSpace(request.Caption) ? "Statistical Figure" : request.Caption.Trim();
        var anchor = new DocumentFigureAnchor
        {
            Id = Guid.NewGuid(),
            WorkspaceId = request.WorkspaceId,
            ResearchDocumentId = doc.Id,
            ResearchDocumentSectionId = sec.Id,
            DiagramArtifactId = null,
            SyncedDiagramRevision = 0,
            PositionOrder = nextPos,
            CrossReferenceKey = $"fig:{Guid.NewGuid():N}"[..12],
            Caption = caption,
            AcademicExplanation = string.IsNullOrWhiteSpace(request.AcademicExplanation) ? null : request.AcademicExplanation.Trim(),
            SourceAttribution = string.IsNullOrWhiteSpace(request.SourceAttribution) ? null : request.SourceAttribution.Trim(),
            SupportingReferenceId = request.SupportingReferenceId,
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow
        };
        db.DocumentFigureAnchors.Add(anchor);

        var content = DeserializeContent(sec.StructuredContentJson);
        var blocks = (content.Blocks ?? []).ToList();

        blocks.Add(new StructuredBlock("image", "Center",
            Image: new StructuredImageRef(
                request.RelativeWorkspaceImagePath,
                caption,
                request.WidthPx,
                request.HeightPx,
                DiagramArtifactId: null,
                FigureAnchorId: anchor.Id,
                AnalysisRunId: request.AnalysisRunId,
                DatasetRevisionAtRun: request.DatasetRevisionAtRun)));

        if (!string.IsNullOrWhiteSpace(request.AcademicExplanation))
        {
            blocks.Add(new StructuredBlock("paragraph", "Justify",
                Runs: [new StructuredInlineRun(request.AcademicExplanation.Trim())]));
        }

        sec.StructuredContentJson = JsonSerializer.Serialize(new StructuredSectionContent(1, blocks), JsonOpts);
        sec.PlainTextSnapshot = string.Join("\n\n", blocks
            .Where(b => b.Runs is { Count: > 0 })
            .Select(b => string.Concat(b.Runs!.Select(r => r.Text))));
        sec.WordCount = string.IsNullOrWhiteSpace(sec.PlainTextSnapshot)
            ? 0
            : sec.PlainTextSnapshot.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Length;
        sec.CharacterCount = sec.PlainTextSnapshot.Length;
        sec.UpdatedUtc = utcNow;
        sec.LastSavedUtc = utcNow;
        sec.ConcurrencyVersion++;

        EnsureFigureActor(actor, session);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        var report = await BuildListOfFiguresAsync(request.WorkspaceId, null, ct).ConfigureAwait(false);
        var dto = report.Entries.Single(e => e.Id == anchor.Id);

        if (request.InsertCrossReferenceSentence)
        {
            var refreshed = DeserializeContent(sec.StructuredContentJson).Blocks.ToList();
            var figIdx = refreshed.FindIndex(b => b.Image?.FigureAnchorId == anchor.Id);
            var crossRef = new StructuredBlock("paragraph", "Justify",
                Runs: [new StructuredInlineRun($"As presented in {dto.FigureNumberLabel}, {caption.TrimEnd('.')}.")]);
            if (figIdx >= 0) refreshed.Insert(figIdx, crossRef);
            else refreshed.Add(crossRef);
            sec.StructuredContentJson = JsonSerializer.Serialize(new StructuredSectionContent(1, refreshed), JsonOpts);
            sec.PlainTextSnapshot = string.Join("\n\n", refreshed.Where(b => b.Runs is { Count: > 0 }).Select(b => string.Concat(b.Runs!.Select(r => r.Text))));
            sec.WordCount = string.IsNullOrWhiteSpace(sec.PlainTextSnapshot) ? 0 : sec.PlainTextSnapshot.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Length;
            sec.CharacterCount = sec.PlainTextSnapshot.Length;
            sec.ConcurrencyVersion++;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return dto;
    }

    public async Task<DocumentFigureAnchorDto> UpdateFigureCaptionOrSyncAsync(
        Guid workspaceId, Guid figureAnchorId, string? newCaption = null, string? newExplanation = null, bool syncToLatestRevision = true, CancellationToken ct = default,
        int? expectedSyncedRevision = null, int? expectedLatestDiagramRevision = null)
    {
        var actor = await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, ct).ConfigureAwait(false);
        var session = currentUser.ActiveSessionId;
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var anchor = await db.DocumentFigureAnchors
            .FirstOrDefaultAsync(f => f.WorkspaceId == workspaceId && f.Id == figureAnchorId, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Figure anchor was not found.");

        if (expectedSyncedRevision.HasValue && anchor.SyncedDiagramRevision != expectedSyncedRevision)
            throw new DocumentConcurrencyException("The inserted figure changed. Review its current revision before continuing.");

        if (!string.IsNullOrWhiteSpace(newCaption)) anchor.Caption = newCaption.Trim();
        if (newExplanation is not null) anchor.AcademicExplanation = string.IsNullOrWhiteSpace(newExplanation) ? null : newExplanation.Trim();

        if (syncToLatestRevision && anchor.DiagramArtifactId.HasValue)
        {
            var diagram = await db.DiagramArtifacts.AsNoTracking()
                .FirstOrDefaultAsync(d => d.Id == anchor.DiagramArtifactId.Value, ct).ConfigureAwait(false);
            if (diagram is not null)
            {
                if (expectedLatestDiagramRevision.HasValue && diagram.CurrentRevisionNumber != expectedLatestDiagramRevision)
                    throw new DocumentConcurrencyException("A newer diagram revision appeared. Review it before replacing the figure.");
                anchor.SyncedDiagramRevision = diagram.CurrentRevisionNumber;
                var sec = await db.ResearchDocumentSections.FirstOrDefaultAsync(s => s.Id == anchor.ResearchDocumentSectionId, ct).ConfigureAwait(false);
                if (sec is not null)
                {
                    UpdateImageBlockInSection(sec, anchor.Id, diagram.RenderedPngRelativePath ?? diagram.RenderedSvgRelativePath ?? string.Empty, anchor.Caption, timeProvider.GetUtcNow().UtcDateTime);
                }
            }
        }

        anchor.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        if (newExplanation is not null) anchor.ExplanationDiagramRevision = anchor.SyncedDiagramRevision;
        EnsureFigureActor(actor, session);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        var report = await BuildListOfFiguresAsync(workspaceId, null, ct).ConfigureAwait(false);
        return report.Entries.Single(e => e.Id == anchor.Id);
    }

    public async Task<int> SyncLinkedFiguresForDiagramAsync(Guid workspaceId, Guid diagramArtifactId, CancellationToken ct = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var diagram = await db.DiagramArtifacts.AsNoTracking()
            .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId && d.Id == diagramArtifactId, ct).ConfigureAwait(false);
        if (diagram is null) return 0;

        var anchors = await db.DocumentFigureAnchors
            .Where(f => f.WorkspaceId == workspaceId && f.DiagramArtifactId == diagramArtifactId)
            .ToListAsync(ct).ConfigureAwait(false);
        if (anchors.Count == 0) return 0;

        var secIds = anchors.Select(a => a.ResearchDocumentSectionId).Distinct().ToList();
        var sections = await db.ResearchDocumentSections.Where(s => secIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, ct).ConfigureAwait(false);
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var relPath = diagram.RenderedPngRelativePath ?? diagram.RenderedSvgRelativePath ?? string.Empty;

        foreach (var anchor in anchors)
        {
            anchor.SyncedDiagramRevision = diagram.CurrentRevisionNumber;
            anchor.UpdatedUtc = utcNow;
            if (sections.TryGetValue(anchor.ResearchDocumentSectionId, out var sec))
            {
                UpdateImageBlockInSection(sec, anchor.Id, relPath, anchor.Caption, utcNow);
            }
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return anchors.Count;
    }

    public async Task RemoveFigureAsync(Guid workspaceId, Guid figureAnchorId, CancellationToken ct = default)
    {
        var actor = await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, ct).ConfigureAwait(false);
        var session = currentUser.ActiveSessionId;
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var anchor = await db.DocumentFigureAnchors
            .FirstOrDefaultAsync(f => f.WorkspaceId == workspaceId && f.Id == figureAnchorId, ct).ConfigureAwait(false);
        if (anchor is null) return;

        var sec = await db.ResearchDocumentSections.FirstOrDefaultAsync(s => s.Id == anchor.ResearchDocumentSectionId, ct).ConfigureAwait(false);
        if (sec is not null)
        {
            var content = DeserializeContent(sec.StructuredContentJson);
            var filtered = content.Blocks.Where(b => b.Image?.FigureAnchorId != figureAnchorId).ToList();
            sec.StructuredContentJson = JsonSerializer.Serialize(new StructuredSectionContent(1, filtered), JsonOpts);
            sec.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
            sec.ConcurrencyVersion++;
        }

        db.DocumentFigureAnchors.Remove(anchor);
        EnsureFigureActor(actor, session);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DocumentFigureAnchorDto>> ListSectionFiguresAsync(Guid workspaceId, Guid sectionId, CancellationToken ct = default)
    {
        var report = await BuildListOfFiguresAsync(workspaceId, null, ct).ConfigureAwait(false);
        return report.Entries.Where(e => e.ResearchDocumentSectionId == sectionId).ToList();
    }

    public async Task<ListOfFiguresReportDto> BuildListOfFiguresAsync(
        Guid workspaceId, FigureNumberingMode? modeOverride = null, CancellationToken ct = default)
    {
        var ws = await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, ct).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var doc = await db.ResearchDocuments.AsNoTracking()
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId, ct).ConfigureAwait(false);

        var tpl = await db.ResearchTemplates.AsNoTracking()
            .FirstOrDefaultAsync(t => t.WorkspaceId == workspaceId && t.Status == TemplateStatus.Active, ct).ConfigureAwait(false);

        var mode = modeOverride ?? ((tpl?.Formatting.NumberFiguresByChapter ?? true)
            ? FigureNumberingMode.ChapterBased
            : FigureNumberingMode.Continuous);

        if (doc is null)
        {
            return new ListOfFiguresReportDto(workspaceId, mode, [], "No figures inserted in this manuscript yet.");
        }

        var activeSections = DocumentHierarchyHelper.OrderHierarchically(doc.Sections.Where(s => !s.IsArchivedByTemplateSync));
        var sectionOrder = activeSections.Select((s, idx) => new { Section = s, Order = idx }).ToDictionary(x => x.Section.Id);

        var anchors = await db.DocumentFigureAnchors.AsNoTracking()
            .Where(f => f.ResearchDocumentId == doc.Id)
            .ToListAsync(ct).ConfigureAwait(false);

        var diagrams = await db.DiagramArtifacts.AsNoTracking()
            .Where(d => d.WorkspaceId == workspaceId)
            .ToDictionaryAsync(d => d.Id, ct).ConfigureAwait(false);

        var wsRoot = workspaceStorage.GetWorkspaceRootPath(ws.OwnerResearcherId, ws.Id);
        var occurrenceOrder = activeSections.SelectMany(s => DeserializeContent(s.StructuredContentJson).Blocks
            .Select((b, index) => (FigureAnchorId: b.Image?.FigureAnchorId, Index: index)).Where(x => x.FigureAnchorId.HasValue))
            .GroupBy(x => x.FigureAnchorId!.Value).ToDictionary(g => g.Key, g => g.First().Index);
        var ordered = anchors
            .Where(a => sectionOrder.ContainsKey(a.ResearchDocumentSectionId))
            .OrderBy(a => sectionOrder[a.ResearchDocumentSectionId].Order)
            .ThenBy(a => occurrenceOrder.GetValueOrDefault(a.Id, 100_000 + a.PositionOrder))
            .ThenBy(a => a.CreatedUtc)
            .ToList();

        var entries = new List<DocumentFigureAnchorDto>();
        var chapterCounts = new Dictionary<int, int>();
        var continuousIdx = 0;
        var sb = new StringBuilder();

        foreach (var a in ordered)
        {
            var sec = sectionOrder[a.ResearchDocumentSectionId].Section;
            var heading = string.IsNullOrWhiteSpace(sec.DisplayNumber) ? sec.Title : $"{sec.DisplayNumber} {sec.Title}";
            continuousIdx++;

            string figLabel;
            if (mode == FigureNumberingMode.ChapterBased)
            {
                var chNum = ExtractLeadingChapterNumber(sec.DisplayNumber);
                if (chNum.HasValue)
                {
                    var nextInCh = chapterCounts.GetValueOrDefault(chNum.Value, 0) + 1;
                    chapterCounts[chNum.Value] = nextInCh;
                    figLabel = $"Figure {chNum.Value}.{nextInCh}";
                }
                else
                {
                    figLabel = $"Figure {continuousIdx}";
                }
            }
            else
            {
                figLabel = $"Figure {continuousIdx}";
            }

            DiagramArtifact? diag = a.DiagramArtifactId.HasValue && diagrams.TryGetValue(a.DiagramArtifactId.Value, out var d) ? d : null;
            // The occurrence's embedded path pins the approved revision. Never substitute the latest
            // artifact merely because a newer rendering exists; export uses these same resolved paths.
            var occurrencePath = DeserializeContent(sec.StructuredContentJson).Blocks
                .FirstOrDefault(b => b.Image?.FigureAnchorId == a.Id)?.Image?.RelativeWorkspacePath;
            // Legacy anchors predate structured image occurrences. The artifact path is safe
            // only while its revision is exactly the one that anchor approved. Never use
            // a later rendering to conceal a missing historical occurrence path.
            if (string.IsNullOrWhiteSpace(occurrencePath) && diag is not null && a.SyncedDiagramRevision == diag.CurrentRevisionNumber)
                occurrencePath = diag.RenderedPngRelativePath ?? diag.RenderedSvgRelativePath;
            string? svgFullPath = null;
            string? pngFullPath = null;
            var approvedPath = TryResolveFigurePath(wsRoot, occurrencePath);
            if (approvedPath is not null)
            {
                if (Path.GetExtension(approvedPath).Equals(".svg", StringComparison.OrdinalIgnoreCase)) svgFullPath = approvedPath;
                else pngFullPath = approvedPath;
            }
            bool isBroken;
            if (a.DiagramArtifactId.HasValue)
            {
                isBroken = diag is null || (!File.Exists(pngFullPath) && !File.Exists(svgFullPath));
            }
            else
            {
                // Standalone rendered figure (e.g., verified statistical chart): resolve path from embedded image block
                var embeddedRel = DeserializeContent(sec.StructuredContentJson).Blocks
                    .FirstOrDefault(b => b.Image?.FigureAnchorId == a.Id)?.Image?.RelativeWorkspacePath;
                if (!string.IsNullOrWhiteSpace(embeddedRel))
                {
                    pngFullPath = TryResolveFigurePath(wsRoot, embeddedRel.Replace('/', Path.DirectorySeparatorChar));
                    isBroken = !File.Exists(pngFullPath);
                }
                else
                {
                    isBroken = true;
                }
            }

            var latestRev = diag?.CurrentRevisionNumber ?? 0;
            var isOutdated = !isBroken && a.DiagramArtifactId.HasValue && a.SyncedDiagramRevision < latestRev;

            entries.Add(new DocumentFigureAnchorDto(
                a.Id, a.WorkspaceId, a.ResearchDocumentId, a.ResearchDocumentSectionId, heading,
                a.DiagramArtifactId, diag?.Title ?? (a.DiagramArtifactId.HasValue ? null : "Statistical Chart"), a.SyncedDiagramRevision, latestRev, isOutdated, isBroken,
                figLabel, a.CrossReferenceKey, a.Caption, a.AcademicExplanation, a.SourceAttribution, a.SupportingReferenceId,
                svgFullPath,
                pngFullPath,
                a.DiagramArtifactId.HasValue && !string.IsNullOrWhiteSpace(a.AcademicExplanation)
                    && a.ExplanationDiagramRevision != a.SyncedDiagramRevision));

            sb.AppendLine($"{figLabel}: {a.Caption} ({heading})");
        }

        return new ListOfFiguresReportDto(
            workspaceId, mode, entries,
            entries.Count == 0 ? "No figures inserted in this manuscript yet." : sb.ToString().TrimEnd());
    }

    /// <summary>Health/recovery listing must report an invalid legacy occurrence as broken,
    /// without opening its foreign path or preventing assessment of the remaining manuscript.</summary>
    private static string? TryResolveFigurePath(string workspaceRoot, string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return null;
        try { return DiskCachePathValidator.ValidatePathWithinRoot(workspaceRoot, Path.Combine(workspaceRoot, relativePath)); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or ArgumentException or IOException or NotSupportedException)
        { return null; }
    }

    private static void UpdateImageBlockInSection(ResearchDocumentSection sec, Guid figureAnchorId, string newRelPath, string newCaption, DateTime utcNow)
    {
        var content = DeserializeContent(sec.StructuredContentJson);
        var updated = content.Blocks.Select(b =>
            b.Image?.FigureAnchorId == figureAnchorId
                ? b with { Image = b.Image with { RelativeWorkspacePath = newRelPath, AltText = newCaption } }
                : b).ToList();
        sec.StructuredContentJson = JsonSerializer.Serialize(new StructuredSectionContent(1, updated), JsonOpts);
        sec.UpdatedUtc = utcNow;
        sec.ConcurrencyVersion++;
    }

    private static int? ExtractLeadingChapterNumber(string? displayNumber)
    {
        if (string.IsNullOrWhiteSpace(displayNumber)) return null;
        var m = Regex.Match(displayNumber.Trim(), @"^(\d+)");
        return m.Success && int.TryParse(m.Groups[1].Value, out var num) ? num : null;
    }

    private static StructuredSectionContent DeserializeContent(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return StructuredSectionContent.Empty;
        try
        {
            var parsed = JsonSerializer.Deserialize<StructuredSectionContent>(json, JsonOpts);
            return parsed?.Blocks is null ? StructuredSectionContent.Empty : parsed;
        }
        catch { return StructuredSectionContent.Empty; }
    }

    private async Task<Workspace> AuthorizeWorkspaceAsync(Guid workspaceId, bool requireWritable, CancellationToken ct)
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
        return ws;
    }
    private void EnsureFigureActor(Workspace workspace, Guid? session)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || currentUser.ResearcherId != workspace.OwnerResearcherId
            || currentUser.ActiveSessionId != session) throw new UnauthorizedAccessException("Researcher session changed during figure editing.");
    }
}
