using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Abstractions.Storage;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Templates;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Writer;

/// <summary>
/// Persistent, workspace-isolated Research Document service for Phase 7A (Native WPF Research Writer).
/// Enforces:
/// - Researcher &amp; Guest Mode ownership (Guest can write manually; AI draft features remain gated by IFeatureAccessPolicy).
/// - Session lock protection and archived-workspace read-only enforcement.
/// - Template-driven initialization (built-in, DOCX, PDF, or manual — never hardcoding Chapters 1–5).
/// - Non-destructive template sync (preserves written content on rename/reorder; requires confirmation and archives removed sections).
/// - Safe SavedResearchDraft insertion (append or explicitly confirmed replace, preserving citation provenance).
/// - Optimistic concurrency and crash recovery snapshots.
/// </summary>
public sealed partial class ResearchDocumentService(
    IDbContextFactory<ScholarDbContext> dbFactory,
    ICurrentUserContext currentUser,
    IFeatureAccessPolicy featureAccess,
    IResearchTemplateService templateService,
    IWorkspaceStorageService workspaceStorage,
    TimeProvider timeProvider,
    ILogger<ResearchDocumentService> logger,
    SkiliteScholar.Application.Abstractions.Caching.IMemoryCacheService? memoryCache = null) : IResearchDocumentService, IResearchWriterAiExtensionPoint
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);
    private const long MaxImageBytes = 10 * 1024 * 1024; // 10 MB

    public async Task<ResearchDocumentDto> GetOrInitializeForWorkspaceAsync(
        Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var (workspace, activeTemplate) = await AuthorizeWorkspaceAndLoadActiveTemplateAsync(workspaceId, requireWritable: false, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var doc = await db.ResearchDocuments
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false);

        if (doc is null)
        {
            var utcNow = timeProvider.GetUtcNow().UtcDateTime;
            var formatting = activeTemplate is not null
                ? new DocumentFormattingSettingsDto(
                    SkiliteScholar.Application.Export.AcademicFontNormalizer.Normalize(activeTemplate.Formatting.FontFamily),
                    activeTemplate.Formatting.BodyFontSizePt,
                    activeTemplate.Formatting.LineSpacing,
                    activeTemplate.Formatting.ParagraphSpacingAfterPt,
                    DocumentPaperAppearance.LightPaper)
                : DocumentFormattingSettingsDto.Default;

            doc = new ResearchDocument
            {
                Id = Guid.NewGuid(),
                WorkspaceId = workspaceId,
                Title = workspace.Title,
                CitationStyle = activeTemplate?.Formatting.CitationStyle ?? CitationStyleOption.IEEE,
                ActiveTemplateId = activeTemplate?.Id,
                ActiveTemplateRevision = activeTemplate?.Revision ?? 0,
                FormattingJson = JsonSerializer.Serialize(formatting, JsonOpts),
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow,
                ConcurrencyVersion = 1
            };

            if (activeTemplate is not null && activeTemplate.Sections.Count > 0)
            {
                var idMap = new Dictionary<Guid, Guid>();
                var ordered = activeTemplate.Sections.OrderBy(s => s.DisplayOrder).ToList();
                foreach (var ts in ordered)
                {
                    idMap[ts.Id] = Guid.NewGuid();
                }

                foreach (var ts in ordered)
                {
                    doc.Sections.Add(new ResearchDocumentSection
                    {
                        Id = idMap[ts.Id],
                        ResearchDocumentId = doc.Id,
                        TemplateSectionId = ts.Id,
                        ParentSectionId = ts.ParentSectionId.HasValue && idMap.TryGetValue(ts.ParentSectionId.Value, out var mappedParent)
                            ? mappedParent
                            : null,
                        Title = ts.Title,
                        DisplayNumber = ts.DisplayNumber,
                        Classification = ts.Classification,
                        DisplayOrder = ts.DisplayOrder,
                        NestingLevel = ts.NestingLevel,
                        ContentFormatVersion = 1,
                        StructuredContentJson = JsonSerializer.Serialize(StructuredSectionContent.Empty, JsonOpts),
                        PlainTextSnapshot = string.Empty,
                        CompletionStatus = SectionCompletionStatus.NotStarted,
                        CreatedUtc = utcNow,
                        UpdatedUtc = utcNow,
                        ConcurrencyVersion = 1
                    });
                }
            }
            else
            {
                // Fallback single section when no template has been activated yet
                doc.Sections.Add(new ResearchDocumentSection
                {
                    Id = Guid.NewGuid(),
                    ResearchDocumentId = doc.Id,
                    Title = "Research Manuscript",
                    DisplayNumber = "1",
                    Classification = SectionClassification.Custom,
                    DisplayOrder = 1,
                    NestingLevel = 0,
                    ContentFormatVersion = 1,
                    StructuredContentJson = JsonSerializer.Serialize(StructuredSectionContent.Empty, JsonOpts),
                    PlainTextSnapshot = string.Empty,
                    CompletionStatus = SectionCompletionStatus.NotStarted,
                    CreatedUtc = utcNow,
                    UpdatedUtc = utcNow,
                    ConcurrencyVersion = 1
                });
            }

            db.ResearchDocuments.Add(doc);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            logger.LogInformation("Initialized ResearchDocument {DocumentId} for workspace {WorkspaceId} with {SectionCount} sections.",
                doc.Id, workspaceId, doc.Sections.Count);
        }

        var hasTemplateUpdate = activeTemplate is not null &&
            (doc.ActiveTemplateId != activeTemplate.Id || doc.ActiveTemplateRevision != activeTemplate.Revision);

        return MapDocumentDto(doc, workspace.Status == WorkspaceStatus.Archived, hasTemplateUpdate);
    }

    public async Task<ResearchDocumentSectionDetailDto?> GetSectionAsync(
        Guid workspaceId, Guid sectionId, CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var doc = await db.ResearchDocuments
            .AsNoTracking()
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false);

        var sec = doc?.Sections.FirstOrDefault(s => s.Id == sectionId);
        return sec is null ? null : MapSectionDetail(sec, doc);
    }

    public async Task<SaveSectionResult> SaveSectionContentAsync(
        SaveSectionContentRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var doc = await db.ResearchDocuments
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == request.WorkspaceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Research document not found for this workspace.");

        var sec = doc.Sections.FirstOrDefault(s => s.Id == request.SectionId)
            ?? throw new InvalidOperationException("Selected research section was not found.");

        if (sec.ConcurrencyVersion != request.ExpectedConcurrencyVersion)
        {
            throw new DocumentConcurrencyException(
                "This section was modified elsewhere. Refresh the section before saving to avoid overwriting changes.");
        }

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var plain = request.PlainTextSnapshot ?? string.Empty;
        var wordCount = CountWords(plain);
        var charCount = plain.Length;
        var content = StructuredContentTraversal.EnsureTableIdentities(request.Content ?? StructuredSectionContent.Empty);

        sec.ContentFormatVersion = 1;
        sec.StructuredContentJson = JsonSerializer.Serialize(content, JsonOpts);
        sec.PlainTextSnapshot = plain;
        sec.WordCount = wordCount;
        sec.CharacterCount = charCount;
        sec.UpdatedUtc = utcNow;
        sec.LastSavedUtc = utcNow;
        sec.ConcurrencyVersion++;

        if (request.CompletionStatusOverride.HasValue)
        {
            sec.CompletionStatus = request.CompletionStatusOverride.Value;
        }
        else if (sec.CompletionStatus == SectionCompletionStatus.NotStarted && wordCount > 0)
        {
            sec.CompletionStatus = SectionCompletionStatus.InProgress;
        }

        RecalculateDocumentTotals(doc, utcNow);

        // Phase 7B.5D: Reconcile stored citation anchors against the authoritative structured content
        // inside the same atomic persistence transaction so deleted citations never become ghost bibliography entries.
        await ReconcileSectionCitationAnchorsAsync(
            db, request.WorkspaceId, doc.Id,
            new Dictionary<Guid, StructuredSectionContent> { [sec.Id] = content },
            utcNow, cancellationToken).ConfigureAwait(false);

        // Clear any pending crash-recovery snapshot for this section on clean save
        var staleRecovery = await db.ResearchDocumentRecoverySnapshots
            .Where(r => r.ResearchDocumentId == doc.Id && r.SectionId == sec.Id && r.CapturedUtc <= utcNow)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (staleRecovery.Count > 0)
        {
            db.ResearchDocumentRecoverySnapshots.RemoveRange(staleRecovery);
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return new SaveSectionResult(
            true, sec.ConcurrencyVersion, sec.WordCount, sec.CharacterCount,
            doc.TotalWordCount, doc.TotalCharacterCount, utcNow);
    }

    public async Task<SaveMultipleSectionsResult> SaveMultipleSectionsAtomicallyAsync(
        SaveMultipleSectionsRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);

        if (request.Sections is null || request.Sections.Count == 0)
        {
            return new SaveMultipleSectionsResult(
                true, 0, new Dictionary<Guid, int>(), 0, 0, 0, timeProvider.GetUtcNow().UtcDateTime);
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var doc = await db.ResearchDocuments
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == request.WorkspaceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Research document not found for this workspace.");

        var sectionsById = doc.Sections.ToDictionary(s => s.Id);

        // Pre-validate every section existence & optimistic concurrency version BEFORE mutating any row
        // so a mid-batch conflict rolls back cleanly with zero partial writes.
        foreach (var item in request.Sections)
        {
            if (!sectionsById.TryGetValue(item.SectionId, out var sec))
            {
                throw new InvalidOperationException($"Research section '{item.SectionId}' was not found in this workspace.");
            }
            if (sec.ConcurrencyVersion != item.ExpectedConcurrencyVersion)
            {
                throw new DocumentConcurrencyException(
                    $"Section '{sec.Title}' was modified elsewhere (expected rev {item.ExpectedConcurrencyVersion}, current rev {sec.ConcurrencyVersion}). Refresh before saving to avoid overwriting changes.");
            }
        }

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var newVersions = new Dictionary<Guid, int>(request.Sections.Count);
        var savedContentBySectionId = new Dictionary<Guid, StructuredSectionContent>(request.Sections.Count);
        var savedSectionIds = new List<Guid>(request.Sections.Count);

        foreach (var item in request.Sections)
        {
            var sec = sectionsById[item.SectionId];
            var plain = item.PlainTextSnapshot ?? string.Empty;
            var wordCount = CountWords(plain);
            var charCount = plain.Length;
            var content = StructuredContentTraversal.EnsureTableIdentities(item.Content ?? StructuredSectionContent.Empty);

            sec.ContentFormatVersion = 1;
            sec.StructuredContentJson = JsonSerializer.Serialize(content, JsonOpts);
            sec.PlainTextSnapshot = plain;
            sec.WordCount = wordCount;
            sec.CharacterCount = charCount;
            sec.UpdatedUtc = utcNow;
            sec.LastSavedUtc = utcNow;
            sec.ConcurrencyVersion++;

            if (item.CompletionStatusOverride.HasValue)
            {
                sec.CompletionStatus = item.CompletionStatusOverride.Value;
            }
            else if (sec.CompletionStatus == SectionCompletionStatus.NotStarted && wordCount > 0)
            {
                sec.CompletionStatus = SectionCompletionStatus.InProgress;
            }

            newVersions[sec.Id] = sec.ConcurrencyVersion;
            savedContentBySectionId[sec.Id] = content;
            savedSectionIds.Add(sec.Id);
        }

        RecalculateDocumentTotals(doc, utcNow);

        var prunedGhostCount = await ReconcileSectionCitationAnchorsAsync(
            db, request.WorkspaceId, doc.Id, savedContentBySectionId, utcNow, cancellationToken).ConfigureAwait(false);

        var staleRecovery = await db.ResearchDocumentRecoverySnapshots
            .Where(r => r.ResearchDocumentId == doc.Id && savedSectionIds.Contains(r.SectionId) && r.CapturedUtc <= utcNow)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (staleRecovery.Count > 0)
        {
            db.ResearchDocumentRecoverySnapshots.RemoveRange(staleRecovery);
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);

        return new SaveMultipleSectionsResult(
            true,
            savedSectionIds.Count,
            newVersions,
            doc.TotalWordCount,
            doc.TotalCharacterCount,
            prunedGhostCount,
            utcNow);
    }

    private static async Task<int> ReconcileSectionCitationAnchorsAsync(
        ScholarDbContext db,
        Guid workspaceId,
        Guid docId,
        IReadOnlyDictionary<Guid, StructuredSectionContent> savedContentBySectionId,
        DateTime utcNow,
        CancellationToken ct)
    {
        if (savedContentBySectionId.Count == 0) return 0;

        var sectionIds = savedContentBySectionId.Keys.ToList();
        var existingAnchors = await db.DocumentCitationAnchors
            .Where(a => a.WorkspaceId == workspaceId && a.ResearchDocumentId == docId && sectionIds.Contains(a.ResearchDocumentSectionId))
            .ToListAsync(ct)
            .ConfigureAwait(false);

        if (existingAnchors.Count == 0) return 0;

        var toRemove = new List<DocumentCitationAnchor>();
        var affectedRefIds = new HashSet<Guid>();

        foreach (var (secId, content) in savedContentBySectionId)
        {
            var secAnchors = existingAnchors.Where(a => a.ResearchDocumentSectionId == secId).ToList();
            if (secAnchors.Count == 0) continue;

            var visibleAnchorIds = StructuredContentTraversal.EnumerateRuns(content.Blocks)
                .Where(r => r.CitationAnchorId.HasValue).Select(r => r.CitationAnchorId!.Value).ToHashSet();

            // Preserve all co-members sharing a CitationGroupKey with any visibly referenced anchor in this section
            var visibleGroupKeys = secAnchors
                .Where(a => visibleAnchorIds.Contains(a.Id) && !string.IsNullOrWhiteSpace(a.CitationGroupKey))
                .Select(a => a.CitationGroupKey)
                .ToHashSet(StringComparer.Ordinal);

            foreach (var anchor in secAnchors)
            {
                var isActive = visibleAnchorIds.Contains(anchor.Id) ||
                    (!string.IsNullOrWhiteSpace(anchor.CitationGroupKey) && visibleGroupKeys.Contains(anchor.CitationGroupKey));
                if (!isActive)
                {
                    toRemove.Add(anchor);
                    if (anchor.ReferenceId.HasValue) affectedRefIds.Add(anchor.ReferenceId.Value);
                }
            }
        }

        if (toRemove.Count == 0) return 0;

        var removedIds = toRemove.Select(a => a.Id).ToHashSet();
        // Retain disconnected identities for historical restoration and explicit reconciliation.
        // Absence in serialized content can also result from legacy table/editor data loss.
        // Current bibliography visibility is computed independently from structured runs.

        // Update AcademicSource.IsCitedInDocuments for any reference whose last anchor was just removed
        // (NEVER delete the reference-library record itself).
        if (affectedRefIds.Count > 0)
        {
            var stillCitedRefIds = await db.DocumentCitationAnchors
                .AsNoTracking()
                .Where(a => a.WorkspaceId == workspaceId
                            && a.ReferenceId.HasValue
                            && affectedRefIds.Contains(a.ReferenceId.Value)
                            && !removedIds.Contains(a.Id))
                .Select(a => a.ReferenceId!.Value)
                .Distinct()
                .ToListAsync(ct)
                .ConfigureAwait(false);

            var stillCitedSet = stillCitedRefIds.ToHashSet();
            var uncitedRefIds = affectedRefIds.Where(id => !stillCitedSet.Contains(id)).ToList();
            if (uncitedRefIds.Count > 0)
            {
                var sources = await db.AcademicSources
                    .Where(s => s.WorkspaceId == workspaceId && uncitedRefIds.Contains(s.Id))
                    .ToListAsync(ct)
                    .ConfigureAwait(false);
                foreach (var src in sources)
                {
                    src.IsCitedInDocuments = false;
                    src.UpdatedUtc = utcNow;
                }
            }
        }

        return 0;
    }

    public async Task<ResearchDocumentSectionSummaryDto> UpdateSectionStatusAsync(
        Guid workspaceId, Guid sectionId, SectionCompletionStatus status, CancellationToken cancellationToken = default)
    {
        var ws = await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var sec = await db.ResearchDocumentSections
            .Include(s => s.ResearchDocument)
            .FirstOrDefaultAsync(s => s.Id == sectionId && s.ResearchDocument!.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Section not found.");

        sec.CompletionStatus = status;
        sec.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        sec.ConcurrencyVersion++;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return MapSectionSummary(sec);
    }

    public async Task<ResearchDocumentDto> UpdateDocumentMetadataAsync(
        Guid workspaceId, string title, DocumentFormattingSettingsDto formatting, CancellationToken cancellationToken = default)
    {
        var workspace = await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var doc = await db.ResearchDocuments
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Research document not found.");

        if (!string.IsNullOrWhiteSpace(title))
        {
            doc.Title = title.Trim();
        }
        var existingFormatting = DeserializeFormatting(doc.FormattingJson);
        var incoming = formatting ?? DocumentFormattingSettingsDto.Default;
        var mergedFormatting = incoming with
        {
            ChapterAiGenerationOverrides = incoming.ChapterAiGenerationOverrides ?? existingFormatting.ChapterAiGenerationOverrides,
            TemplateChapterAiGenerationOverrides = incoming.TemplateChapterAiGenerationOverrides ?? existingFormatting.TemplateChapterAiGenerationOverrides
        };
        doc.FormattingJson = JsonSerializer.Serialize(mergedFormatting, JsonOpts);
        doc.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        doc.ConcurrencyVersion++;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return MapDocumentDto(doc, workspace.Status == WorkspaceStatus.Archived, hasTemplateUpdate: false);
    }

    public async Task<TemplateSyncPreviewDto> PreviewTemplateSyncAsync(
        Guid workspaceId, CancellationToken cancellationToken = default)
    {
        var (_, activeTemplate) = await AuthorizeWorkspaceAndLoadActiveTemplateAsync(workspaceId, requireWritable: false, cancellationToken).ConfigureAwait(false);
        if (activeTemplate is null)
        {
            return new TemplateSyncPreviewDto(false, 0, 0, 0, []);
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var doc = await db.ResearchDocuments.AsNoTracking().Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId, cancellationToken).ConfigureAwait(false);
        if (doc is null)
        {
            return new TemplateSyncPreviewDto(true, activeTemplate.Sections.Count, 0, 0, []);
        }

        var existingByTpl = doc.Sections
            .Where(s => s.TemplateSectionId.HasValue)
            .ToDictionary(s => s.TemplateSectionId!.Value);

        var activeIds = activeTemplate.Sections.Select(s => s.Id).ToHashSet();
        var hasPlacementOverrides = doc.Sections.Any(s => ((s.OutlineOverrides ?? 0) & 2) != 0);
        var toAdd = activeTemplate.Sections.Count(ts => !existingByTpl.ContainsKey(ts.Id));
        var toRenameOrReorder = activeTemplate.Sections.Count(ts =>
            existingByTpl.TryGetValue(ts.Id, out var ex) &&
            !ex.OutlineRemovalId.HasValue &&
            ((((ex.OutlineOverrides ?? 0) & 1) == 0 && ex.Title != ts.Title) ||
             (((ex.OutlineOverrides ?? 0) & 2) == 0 && (ex.DisplayOrder != ts.DisplayOrder || (!hasPlacementOverrides && ex.DisplayNumber != ts.DisplayNumber))) || ex.IsArchivedByTemplateSync));

        var removedWithContent = doc.Sections
            .Where(s => s.TemplateSectionId.HasValue && !activeIds.Contains(s.TemplateSectionId.Value) && !s.IsArchivedByTemplateSync && HasPreservedSectionContent(s))
            .Select(s => s.Title)
            .ToList();

        var hasChanges = toAdd > 0 || toRenameOrReorder > 0 || removedWithContent.Count > 0 ||
            doc.ActiveTemplateId != activeTemplate.Id || doc.ActiveTemplateRevision != activeTemplate.Revision;

        return new TemplateSyncPreviewDto(hasChanges, toAdd, toRenameOrReorder, removedWithContent.Count, removedWithContent);
    }

    public Task<ResearchDocumentDto> SyncWithActiveTemplateAsync(
        Guid workspaceId, bool confirmArchiveRemovedSections = false, CancellationToken cancellationToken = default)
        => ApplyTemplateSyncAsync(workspaceId, confirmArchiveRemovedSections, null, cancellationToken);

    public Task<ResearchDocumentDto> ReplaceTemplateAsync(ReplaceDocumentTemplateRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.ConfirmReplacement) throw new InvalidOperationException("Review and approve the template replacement before applying it.");
        return ApplyTemplateSyncAsync(request.WorkspaceId, true, request, cancellationToken);
    }

    private async Task<ResearchDocumentDto> ApplyTemplateSyncAsync(Guid workspaceId, bool confirmArchiveRemovedSections,
        ReplaceDocumentTemplateRequest? replacement, CancellationToken cancellationToken)
    {
        var owner = currentUser.ResearcherId;
        var session = currentUser.ActiveSessionId;
        var (workspace, activeTemplate) = await AuthorizeWorkspaceAndLoadActiveTemplateAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        if (replacement is not null)
            activeTemplate = await templateService.GetByIdAsync(workspaceId, replacement.TargetTemplateId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The target template is unavailable in this workspace.");
        if (activeTemplate is null)
        {
            return await GetOrInitializeForWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var doc = await db.ResearchDocuments
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Research document not found.");

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var targetEntity = await db.ResearchTemplates.Include(t => t.Sections).FirstAsync(t => t.Id == activeTemplate.Id && t.WorkspaceId == workspaceId, cancellationToken).ConfigureAwait(false);
        if (replacement is not null && (targetEntity.Revision != replacement.ExpectedTemplateRevision || doc.ConcurrencyVersion != replacement.ExpectedDocumentRevision))
            throw new DocumentConcurrencyException("The document or target template changed after review. Preview the replacement again.");
        if (targetEntity.Status == TemplateStatus.Archived)
            throw new InvalidOperationException("Restore the target template to draft before applying it.");
        if (replacement?.ApplyTemplateFormatting == true && activeTemplate.Formatting.Requirements.Any(r =>
                r.Origin == FormattingRequirementOrigin.Ambiguous && !r.ResearcherApproved))
            throw new InvalidOperationException("Resolve and approve ambiguous formatting requirements in the template editor before applying its formatting. You can replace the outline while keeping current formatting.");
        var ordered = activeTemplate.Sections.OrderBy(s => s.DisplayOrder).ToList();
        var activeIds = ordered.Select(s => s.Id).ToHashSet();

        var matchedByNewTplId = BuildTemplateSectionMatches(doc, activeTemplate);
        var usedExistingIds = matchedByNewTplId.Values.Select(s => s.Id).ToHashSet();

        // 3. Require explicit confirmation before archiving any truly unmapped section that contains written prose.
        var removedWithContent = doc.Sections
            .Where(s => (replacement is not null || s.TemplateSectionId.HasValue) && !usedExistingIds.Contains(s.Id) && !s.IsArchivedByTemplateSync && HasPreservedSectionContent(s))
            .ToList();

        if (removedWithContent.Count > 0 && !confirmArchiveRemovedSections)
        {
            throw new InvalidOperationException(
                $"Explicit confirmation is required before archiving {removedWithContent.Count} unmapped section(s) that contain written content.");
        }

        var idMap = new Dictionary<Guid, Guid>();
        await DocumentVersionSnapshots.AddProtectedCheckpointAsync(db, doc, "Before template synchronization or replacement",
            DocumentVersionReason.TemplateSync, utcNow, cancellationToken).ConfigureAwait(false);
        foreach (var ts in ordered)
        {
            idMap[ts.Id] = matchedByNewTplId.TryGetValue(ts.Id, out var ex) ? ex.Id : Guid.NewGuid();
        }

        foreach (var ts in ordered)
        {
            Guid? mappedParent = ts.ParentSectionId.HasValue && idMap.TryGetValue(ts.ParentSectionId.Value, out var mp) ? mp : null;

            if (matchedByNewTplId.TryGetValue(ts.Id, out var existing))
            {
                // Preserve ALL written content, citations, figures, and version history while updating to the new template section!
                existing.TemplateSectionId = ts.Id;
                if (replacement?.ResetResearcherOutline == true) existing.OutlineRemovalId = null;
                var preserveOverrides = replacement is null && doc.ActiveTemplateId == activeTemplate.Id;
                if (!preserveOverrides || ((existing.OutlineOverrides ?? 0) & 1) == 0) existing.Title = ts.Title;
                existing.Classification = ts.Classification;
                if (!preserveOverrides || ((existing.OutlineOverrides ?? 0) & 2) == 0)
                {
                    existing.DisplayNumber = ts.DisplayNumber;
                    existing.DisplayOrder = ts.DisplayOrder;
                    existing.NestingLevel = ts.NestingLevel;
                    existing.ParentSectionId = mappedParent;
                }
                if (!preserveOverrides) existing.OutlineOverrides = null;
                existing.IsArchivedByTemplateSync = existing.OutlineRemovalId.HasValue;
                existing.UpdatedUtc = utcNow;
                existing.ConcurrencyVersion++;
            }
            else
            {
                var added = new ResearchDocumentSection
                {
                    Id = idMap[ts.Id],
                    ResearchDocumentId = doc.Id,
                    TemplateSectionId = ts.Id,
                    ParentSectionId = mappedParent,
                    Title = ts.Title,
                    DisplayNumber = ts.DisplayNumber,
                    Classification = ts.Classification,
                    DisplayOrder = ts.DisplayOrder,
                    NestingLevel = ts.NestingLevel,
                    ContentFormatVersion = 1,
                    StructuredContentJson = JsonSerializer.Serialize(StructuredSectionContent.Empty, JsonOpts),
                    PlainTextSnapshot = string.Empty,
                    CompletionStatus = SectionCompletionStatus.NotStarted,
                    CreatedUtc = utcNow,
                    UpdatedUtc = utcNow,
                    ConcurrencyVersion = 1
                };
                db.ResearchDocumentSections.Add(added);
                // Tracking fix-up may already attach the child to this loaded document.
                if (!doc.Sections.Any(s => s.Id == added.Id)) doc.Sections.Add(added);
            }
        }

        // Archive unmapped sections rather than deleting written content!
        var addedSectionIds = idMap.Values.Where(id => !usedExistingIds.Contains(id)).ToHashSet();
        foreach (var orphan in doc.Sections.Where(s => !usedExistingIds.Contains(s.Id) && !addedSectionIds.Contains(s.Id) &&
            (replacement is not null || (s.TemplateSectionId.HasValue && !activeIds.Contains(s.TemplateSectionId.Value)))))
        {
            orphan.IsArchivedByTemplateSync = true;
            orphan.UpdatedUtc = utcNow;
        }

        // Newly introduced template descendants must respect an explicitly removed ancestor too.
        foreach (var removedRoot in doc.Sections.Where(s => s.OutlineRemovalId.HasValue).ToArray())
            foreach (var descendant in GetOutlineSubtree(doc.Sections, removedRoot.Id).Where(s => !s.OutlineRemovalId.HasValue))
            {
                descendant.OutlineRemovalId = removedRoot.OutlineRemovalId;
                descendant.IsArchivedByTemplateSync = true;
            }

        doc.ActiveTemplateId = activeTemplate.Id;
        doc.ActiveTemplateRevision = activeTemplate.Revision;
        ApplyOutlineNumbering(doc, targetEntity);
        if (replacement?.ApplyTemplateFormatting == true)
        {
            var formatting = activeTemplate.Formatting;
            var oldFormatting = DeserializeFormatting(doc.FormattingJson);
            doc.FormattingJson = JsonSerializer.Serialize(oldFormatting with { FontFamily = formatting.FontFamily,
                BodyFontSizePt = formatting.BodyFontSizePt, LineSpacing = formatting.LineSpacing,
                ParagraphSpacingAfterPt = formatting.ParagraphSpacingAfterPt }, JsonOpts);
            doc.CitationStyle = formatting.CitationStyle;
            var profile = await db.DocumentExportProfiles.FirstOrDefaultAsync(p => p.WorkspaceId == workspaceId, cancellationToken).ConfigureAwait(false);
            if (profile is not null)
            {
                profile.FontFamily = formatting.FontFamily;
                profile.BodyFontSizePt = formatting.BodyFontSizePt;
                profile.LineSpacing = formatting.LineSpacing;
                profile.ParagraphSpacingAfterPt = formatting.ParagraphSpacingAfterPt;
                profile.MarginTopInches = formatting.MarginTopCm / 2.54;
                profile.MarginBottomInches = formatting.MarginBottomCm / 2.54;
                profile.MarginLeftInches = formatting.MarginLeftCm / 2.54;
                profile.MarginRightInches = formatting.MarginRightCm / 2.54;
                profile.PaperSize = formatting.PageSize == PageSizeOption.A4 ? SkiliteScholar.Domain.Export.PaperSizeKind.A4 : SkiliteScholar.Domain.Export.PaperSizeKind.Letter;
                profile.Orientation = formatting.PageOrientation == PageOrientationOption.Landscape ? SkiliteScholar.Domain.Export.PageOrientationKind.Landscape : SkiliteScholar.Domain.Export.PageOrientationKind.Portrait;
                profile.FormattingSource = SkiliteScholar.Domain.Export.FormattingSourceKind.TemplateExtracted;
                profile.UpdatedUtc = utcNow;
            }
        }
        RecalculateDocumentTotals(doc, utcNow);
        if (replacement is not null)
        {
            var priorActive = await db.ResearchTemplates.Where(t => t.WorkspaceId == workspaceId && t.Status == TemplateStatus.Active).ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var template in priorActive) template.Status = TemplateStatus.Draft;
            // Persist deactivation first inside this transaction so a unique active-template index remains valid.
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            targetEntity.Status = TemplateStatus.Active;
            targetEntity.ActivatedUtc = utcNow;
            targetEntity.UpdatedUtc = utcNow;
            targetEntity.ConcurrencyVersion++;
        }
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (currentUser.ResearcherId != owner || currentUser.ActiveSessionId != session || currentUser.IsLocked)
            throw new UnauthorizedAccessException("The researcher session changed. Template synchronization was rolled back.");
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        memoryCache?.InvalidateWorkspace(workspaceId);

        return MapDocumentDto(doc, workspace.Status == WorkspaceStatus.Archived, hasTemplateUpdate: false);
    }

    private static Dictionary<Guid, ResearchDocumentSection> BuildTemplateSectionMatches(ResearchDocument doc, ResearchTemplateDto template)
    {
        var ordered = template.Sections.OrderBy(s => s.DisplayOrder).ToList();
        // 1. Direct match by TemplateSectionId (same template edited in-place).
        var matchedByNewTplId = new Dictionary<Guid, ResearchDocumentSection>();
        var usedExistingIds = new HashSet<Guid>();
        foreach (var ts in ordered)
        {
            var direct = doc.Sections.FirstOrDefault(s => s.TemplateSectionId == ts.Id);
            if (direct is not null)
            {
                matchedByNewTplId[ts.Id] = direct;
                usedExistingIds.Add(direct.Id);
            }
        }

        // 2. Safe 1-to-1 semantic section mapping when switching between different institutional templates:
        //    preserves written manuscript prose, citations, and figures without data loss.
        var isTemplateSwitch = doc.ActiveTemplateId != template.Id;
        if (isTemplateSwitch)
        {
            var unmatchedOldWithContent = doc.Sections
                .Where(s => !usedExistingIds.Contains(s.Id) && !s.IsArchivedByTemplateSync)
                .ToList();

            foreach (var oldSec in unmatchedOldWithContent)
            {
                var oldNorm = NormalizeSectionTitleForMapping(oldSec.Title);
                var sameTitleTargets = ordered.Where(ts =>
                    !matchedByNewTplId.ContainsKey(ts.Id) &&
                    NormalizeSectionTitleForMapping(ts.Title) == oldNorm).ToArray();
                var sameTitleSources = unmatchedOldWithContent.Count(s => NormalizeSectionTitleForMapping(s.Title) == oldNorm);
                var candidate = sameTitleTargets.Length == 1 && sameTitleSources == 1 ? sameTitleTargets[0] : null;

                if (candidate is null && oldSec.Classification is not SectionClassification.Custom and not SectionClassification.Chapter and not SectionClassification.PreliminaryPage)
                {
                    var sameClassTargets = ordered
                        .Where(ts => !matchedByNewTplId.ContainsKey(ts.Id) && ts.Classification == oldSec.Classification)
                        .ToList();
                    if (sameClassTargets.Count == 1 && unmatchedOldWithContent.Count(s => s.Classification == oldSec.Classification) == 1)
                    {
                        candidate = sameClassTargets[0];
                    }
                }

                if (candidate is not null)
                {
                    matchedByNewTplId[candidate.Id] = oldSec;
                    usedExistingIds.Add(oldSec.Id);
                }
            }
        }

        return matchedByNewTplId;
    }

    private static bool HasPreservedSectionContent(ResearchDocumentSection section)
    {
        if (section.WordCount > 0 || !string.IsNullOrWhiteSpace(section.PlainTextSnapshot)) return true;
        // Non-prose blocks are research content too; malformed retained JSON must never bypass review.
        try { return DeserializeContent(section.StructuredContentJson).Blocks?.Any(b => b.Image is not null ||
            b.TableRows is { Count: > 0 } || b.ListItems is { Count: > 0 } || b.Runs?.Any(r => !string.IsNullOrWhiteSpace(r.Text)) == true) == true; }
        catch (JsonException) { return true; }
    }

    private static string NormalizeSectionTitleForMapping(string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return string.Empty;
        var stripped = System.Text.RegularExpressions.Regex.Replace(
            title.Trim(),
            @"^(?:(?:chapter|part|section)\s+(?:\d+|[ivxlcdm]+|one|two|three|four|five|six|seven|eight|nine|ten)\s*[:.\-]?\s*|\d+(?:\.\d+)*\.?\s+|\(?[a-z]\)|[a-z][\.\)]\s+)",
            string.Empty,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return string.Join(' ', stripped.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
    }

    public async Task<ResearchDocumentSectionDetailDto> InsertSavedDraftAsync(
        InsertSavedDraftRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        featureAccess.EnsureAllowed(AppFeature.AiResearchAssistant);
        await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var doc = await db.ResearchDocuments
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == request.WorkspaceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Research document not found.");

        var sec = doc.Sections.FirstOrDefault(s => s.Id == request.SectionId)
            ?? throw new InvalidOperationException("Selected section not found.");

        var draft = await db.SavedResearchDrafts
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == request.SavedDraftId && d.WorkspaceId == request.WorkspaceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Saved research draft not found in this workspace.");

        if (request.Mode == DraftInsertionMode.ReplaceSection && sec.WordCount > 0 && !request.ConfirmedReplaceOverwrite)
        {
            throw new InvalidOperationException("Explicit confirmation is required before replacing existing section content.");
        }

        var existingContent = DeserializeContent(sec.StructuredContentJson);
        if (request.Mode == DraftInsertionMode.ReplaceSection && !string.IsNullOrWhiteSpace(sec.PlainTextSnapshot))
            await SaveRecoverySnapshotAsync(request.WorkspaceId, sec.Id, existingContent, sec.PlainTextSnapshot, cancellationToken).ConfigureAwait(false);
        var (sanitizedDraft, _) = SkiliteScholar.Application.Export.ManuscriptSanitizationAndCitationResolver.SeparateAiCommentaryFromManuscript(draft.Content);
        var draftBlocks = SkiliteScholar.Application.Export.ManuscriptSanitizationAndCitationResolver.StripDuplicateLeadingHeading(
            ParsePlainTextToBlocks(sanitizedDraft),
            sec.DisplayNumber,
            sec.Title).ToList();

        var mergedBlocks = request.Mode == DraftInsertionMode.ReplaceSection
            ? draftBlocks
            : existingContent.Blocks.Concat(draftBlocks).ToList();

        var newContent = StructuredContentTraversal.EnsureTableIdentities(new StructuredSectionContent(1, mergedBlocks));
        var cleanPlain = sanitizedDraft.Trim();
        var newPlain = request.Mode == DraftInsertionMode.ReplaceSection
            ? cleanPlain
            : string.IsNullOrWhiteSpace(sec.PlainTextSnapshot)
                ? cleanPlain
                : $"{sec.PlainTextSnapshot.TrimEnd()}\n\n{cleanPlain}";

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var provenance = DeserializeProvenance(sec.CitationProvenanceJson).ToList();
        provenance.Add(new SectionCitationProvenanceDto(draft.Id, draft.Title, draft.ProvisionalCitationsSummary, utcNow));

        sec.StructuredContentJson = JsonSerializer.Serialize(newContent, JsonOpts);
        sec.PlainTextSnapshot = newPlain;
        sec.WordCount = CountWords(newPlain);
        sec.CharacterCount = newPlain.Length;
        sec.CitationProvenanceJson = JsonSerializer.Serialize(provenance, JsonOpts);
        if (sec.CompletionStatus == SectionCompletionStatus.NotStarted && sec.WordCount > 0)
        {
            sec.CompletionStatus = SectionCompletionStatus.InProgress;
        }
        sec.UpdatedUtc = utcNow;
        sec.LastSavedUtc = utcNow;
        sec.ConcurrencyVersion++;

        RecalculateDocumentTotals(doc, utcNow);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return MapSectionDetail(sec);
    }

    public async Task SaveRecoverySnapshotAsync(
        Guid workspaceId, Guid sectionId, StructuredSectionContent content, string plainTextSnapshot, CancellationToken cancellationToken = default)
    {
        var ws = await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var doc = await db.ResearchDocuments.AsNoTracking()
            .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId, cancellationToken).ConfigureAwait(false);
        if (doc is null) throw new InvalidOperationException("Research document was not found.");
        if (!await db.ResearchDocumentSections.AnyAsync(s => s.Id == sectionId && s.ResearchDocumentId == doc.Id, cancellationToken).ConfigureAwait(false))
            throw new UnauthorizedAccessException("Recovery section does not belong to this workspace.");

        var existing = await db.ResearchDocumentRecoverySnapshots
            .FirstOrDefaultAsync(r => r.ResearchDocumentId == doc.Id && r.SectionId == sectionId, cancellationToken)
            .ConfigureAwait(false);

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var json = JsonSerializer.Serialize(content ?? StructuredSectionContent.Empty, JsonOpts);
        var plain = plainTextSnapshot ?? string.Empty;

        if (existing is null)
        {
            db.ResearchDocumentRecoverySnapshots.Add(new ResearchDocumentRecoverySnapshot
            {
                Id = Guid.NewGuid(),
                ResearchDocumentId = doc.Id,
                SectionId = sectionId,
                StructuredContentJson = json,
                PlainTextSnapshot = plain,
                WordCount = CountWords(plain),
                CapturedUtc = utcNow
            });
        }
        else
        {
            existing.StructuredContentJson = json;
            existing.PlainTextSnapshot = plain;
            existing.WordCount = CountWords(plain);
            existing.CapturedUtc = utcNow;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DocumentRecoverySnapshotDto>> GetPendingRecoverySnapshotsAsync(
        Guid workspaceId, CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var doc = await db.ResearchDocuments.AsNoTracking()
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false);
        if (doc is null) return [];

        var sectionNames = doc.Sections.ToDictionary(s => s.Id, s => s.Title);
        var snaps = await db.ResearchDocumentRecoverySnapshots.AsNoTracking()
            .Where(r => r.ResearchDocumentId == doc.Id)
            .OrderByDescending(r => r.CapturedUtc)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return snaps.Select(s => new DocumentRecoverySnapshotDto(
            s.Id, s.SectionId, sectionNames.GetValueOrDefault(s.SectionId, "Section"),
            DeserializeContent(s.StructuredContentJson), s.PlainTextSnapshot, s.WordCount, s.CapturedUtc,
            doc.Sections.FirstOrDefault(section => section.Id == s.SectionId) is { } current
                ? string.Equals(current.StructuredContentJson, s.StructuredContentJson, StringComparison.Ordinal)
                    ? DocumentRecoveryState.AlreadyPersisted
                    : current.LastSavedUtc >= s.CapturedUtc
                        ? DocumentRecoveryState.HistoricalAcceptedRevision
                        : DocumentRecoveryState.UnsavedEdits
                : DocumentRecoveryState.HistoricalAcceptedRevision)).ToList();
    }

    public async Task DiscardRecoverySnapshotAsync(Guid workspaceId, Guid sectionId, CancellationToken cancellationToken = default)
    {
        var ws = await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var doc = await db.ResearchDocuments.AsNoTracking()
            .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId, cancellationToken).ConfigureAwait(false);
        if (doc is null) return;

        var rows = await db.ResearchDocumentRecoverySnapshots
            .Where(r => r.ResearchDocumentId == doc.Id && r.SectionId == sectionId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (rows.Count > 0)
        {
            db.ResearchDocumentRecoverySnapshots.RemoveRange(rows);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<ValidatedImageAssetResult> ImportValidatedImageAssetAsync(
        Guid workspaceId, string sourceFilePath, CancellationToken cancellationToken = default)
    {
        var ws = await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
        {
            return new ValidatedImageAssetResult(false, null, null, "Selected image file could not be found.");
        }

        var ext = Path.GetExtension(sourceFilePath).ToLowerInvariant();
        if (ext is not (".png" or ".jpg" or ".jpeg" or ".bmp"))
        {
            return new ValidatedImageAssetResult(false, null, null, "Only PNG, JPG, JPEG, and BMP images are supported.");
        }

        var info = new FileInfo(sourceFilePath);
        if (info.Length == 0 || info.Length > MaxImageBytes)
        {
            return new ValidatedImageAssetResult(false, null, null, "Image file must be non-empty and under 10 MB.");
        }

        // Validate magic bytes so disguised non-image files are rejected
        var header = new byte[8];
        await using (var fs = File.OpenRead(sourceFilePath))
        {
            _ = await fs.ReadAsync(header.AsMemory(0, header.Length), cancellationToken).ConfigureAwait(false);
        }

        var validMagic =
            (header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47) || // PNG
            (header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF) ||                     // JPEG
            (header[0] == 0x42 && header[1] == 0x4D);                                            // BMP

        if (!validMagic)
        {
            return new ValidatedImageAssetResult(false, null, null, "File header does not match a valid PNG, JPEG, or BMP image.");
        }

        var wsRoot = workspaceStorage.GetWorkspaceRootPath(ws.OwnerResearcherId, workspaceId);
        var imgDir = Path.Combine(wsRoot, "WriterImages");
        Directory.CreateDirectory(imgDir);

        var fileName = $"img_{Guid.NewGuid():N}{ext}";
        var destPath = Path.Combine(imgDir, fileName);
        File.Copy(sourceFilePath, destPath, overwrite: false);

        return new ValidatedImageAssetResult(true, Path.Combine("WriterImages", fileName), destPath);
    }

    public async Task<WriterSectionAiBridgeContext?> BuildSectionBridgeContextAsync(
        Guid workspaceId, Guid sectionId, CancellationToken cancellationToken = default)
    {
        var sec = await GetSectionAsync(workspaceId, sectionId, cancellationToken).ConfigureAwait(false);
        if (sec is null) return null;

        var heading = string.IsNullOrWhiteSpace(sec.DisplayNumber) ? sec.Title : $"{sec.DisplayNumber} {sec.Title}";
        return new WriterSectionAiBridgeContext(
            workspaceId, sec.ResearchDocumentId, sec.Id, sec.TemplateSectionId,
            heading, sec.PlainTextSnapshot, sec.WordCount, sec.CitationProvenance);
    }

    private async Task<Workspace> AuthorizeWorkspaceAsync(Guid workspaceId, bool requireWritable, CancellationToken ct)
    {
        featureAccess.EnsureAllowed(AppFeature.ManualWorkspaces);
        var ownerId = currentUser.ResearcherId!.Value;

        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var ws = await db.Workspaces.AsNoTracking()
            .FirstOrDefaultAsync(w => w.Id == workspaceId && w.OwnerResearcherId == ownerId, ct)
            .ConfigureAwait(false)
            ?? throw new UnauthorizedAccessException("Workspace not found or not owned by the active researcher.");

        if (requireWritable && ws.Status == WorkspaceStatus.Archived)
        {
            throw new InvalidOperationException("Archived workspaces are read-only. Restore the workspace before editing its research document.");
        }

        return ws;
    }

    private async Task<(Workspace Workspace, ResearchTemplateDto? ActiveTemplate)> AuthorizeWorkspaceAndLoadActiveTemplateAsync(
        Guid workspaceId, bool requireWritable, CancellationToken ct)
    {
        var ws = await AuthorizeWorkspaceAsync(workspaceId, requireWritable, ct).ConfigureAwait(false);
        var activeTemplate = await templateService.GetActiveForWorkspaceAsync(workspaceId, ct).ConfigureAwait(false);
        return (ws, activeTemplate);
    }

    private static void RecalculateDocumentTotals(ResearchDocument doc, DateTime utcNow)
    {
        doc.TotalWordCount = doc.Sections.Where(s => !s.IsArchivedByTemplateSync).Sum(s => s.WordCount);
        doc.TotalCharacterCount = doc.Sections.Where(s => !s.IsArchivedByTemplateSync).Sum(s => s.CharacterCount);
        doc.UpdatedUtc = utcNow;
        doc.LastSavedUtc = utcNow;
        doc.ConcurrencyVersion++;
    }

    private static int CountWords(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        var count = 0;
        var inWord = false;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                inWord = false;
            }
            else if (!inWord)
            {
                inWord = true;
                count++;
            }
        }
        return count;
    }

    private static List<StructuredBlock> ParsePlainTextToBlocks(string plainText)
    {
        var blocks = new List<StructuredBlock>();
        var paragraphs = (plainText ?? string.Empty).Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        foreach (var para in paragraphs)
        {
            var trimmed = para.Trim();
            if (string.IsNullOrEmpty(trimmed)) continue;
            blocks.Add(new StructuredBlock("paragraph", Runs: [new StructuredInlineRun(trimmed)]));
        }
        return blocks;
    }

    private static StructuredSectionContent DeserializeContent(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return StructuredSectionContent.Empty;
        try { return JsonSerializer.Deserialize<StructuredSectionContent>(json, JsonOpts) ?? StructuredSectionContent.Empty; }
        catch { return StructuredSectionContent.Empty; }
    }

    public async Task<ConvertInternalHeadingPreviewDto> PreviewConvertInternalHeadingAsync(
        Guid workspaceId,
        Guid parentSectionId,
        int headingBlockIndex,
        CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAndLoadActiveTemplateAsync(workspaceId, requireWritable: false, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var doc = await db.ResearchDocuments
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false);
        var parent = doc?.Sections.FirstOrDefault(s => s.Id == parentSectionId && !s.IsArchivedByTemplateSync);
        if (doc is null || parent is null)
        {
            return new ConvertInternalHeadingPreviewDto(false, parentSectionId, string.Empty, headingBlockIndex, string.Empty, string.Empty, 0, 0, 0, false, "Parent section was not found.");
        }

        var content = DeserializeContent(parent.StructuredContentJson);
        if (headingBlockIndex < 0 || headingBlockIndex >= content.Blocks.Count)
        {
            return new ConvertInternalHeadingPreviewDto(false, parent.Id, parent.Title, headingBlockIndex, string.Empty, string.Empty, parent.NestingLevel + 1, 0, 0, false, "Selected block index is out of range.");
        }

        var headingBlock = content.Blocks[headingBlockIndex];
        if (headingBlock.BlockType is not ("heading1" or "heading2" or "heading3"))
        {
            return new ConvertInternalHeadingPreviewDto(false, parent.Id, parent.Title, headingBlockIndex, string.Empty, string.Empty, parent.NestingLevel + 1, 0, 0, false, "Selected block is not an internal heading.");
        }

        var rawHeading = headingBlock.Runs is { Count: > 0 } ? string.Concat(headingBlock.Runs.Select(r => r.Text)).Trim() : string.Empty;
        if (string.IsNullOrWhiteSpace(rawHeading))
        {
            return new ConvertInternalHeadingPreviewDto(false, parent.Id, parent.Title, headingBlockIndex, string.Empty, string.Empty, parent.NestingLevel + 1, 0, 0, false, "Internal heading text is empty.");
        }

        var (parsedNumber, parsedTitle) = SplitLeadingNumberFromHeading(rawHeading);
        var existingChildren = doc.Sections.Where(s => s.ParentSectionId == parent.Id && !s.IsArchivedByTemplateSync).ToList();
        var proposedNumber = !string.IsNullOrWhiteSpace(parsedNumber)
            ? parsedNumber
            : (!string.IsNullOrWhiteSpace(parent.DisplayNumber)
                ? $"{parent.DisplayNumber.Trim()}.{existingChildren.Count + 1}"
                : string.Empty);
        var proposedTitle = string.IsNullOrWhiteSpace(parsedTitle) ? rawHeading : parsedTitle;
        var hasDuplicate = !string.IsNullOrWhiteSpace(proposedNumber)
            && doc.Sections.Any(s => !s.IsArchivedByTemplateSync && string.Equals(s.DisplayNumber.Trim(), proposedNumber.Trim(), StringComparison.OrdinalIgnoreCase));

        // Collect all blocks belonging to this internal heading up to the next internal heading of same/higher level
        var endIdx = FindOwnedInternalHeadingEndIndex(content.Blocks, headingBlockIndex);
        var ownedBlocks = content.Blocks.Skip(headingBlockIndex + 1).Take(Math.Max(0, endIdx - headingBlockIndex - 1)).ToList();
        var wordsToMove = ownedBlocks
            .Select(b => b.Runs is { Count: > 0 } ? string.Concat(b.Runs.Select(r => r.Text)) : string.Empty)
            .Sum(t => string.IsNullOrWhiteSpace(t) ? 0 : t.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Length);

        var parentHeading = string.IsNullOrWhiteSpace(parent.DisplayNumber) ? parent.Title : $"{parent.DisplayNumber} {parent.Title}";
        return new ConvertInternalHeadingPreviewDto(
            CanConvert: !hasDuplicate,
            ParentSectionId: parent.Id,
            ParentSectionHeading: parentHeading,
            HeadingBlockIndex: headingBlockIndex,
            ProposedDisplayNumber: proposedNumber,
            ProposedTitle: proposedTitle,
            ProposedNestingLevel: Math.Clamp(parent.NestingLevel + 1, 1, 4),
            BlocksToMoveCount: ownedBlocks.Count,
            WordsToMoveCount: wordsToMove,
            HasDuplicateNumberConflict: hasDuplicate,
            ValidationMessage: hasDuplicate
                ? $"A structural section numbered '{proposedNumber}' already exists. Override the number before converting."
                : $"Will create subsection '{proposedNumber} {proposedTitle}' under '{parentHeading}' and move {ownedBlocks.Count} block(s) ({wordsToMove:N0} words).");
    }

    public async Task<ConvertInternalHeadingResultDto> ConvertInternalHeadingToSubsectionAsync(
        ConvertInternalHeadingToSubsectionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.ResearcherConfirmed)
        {
            return new ConvertInternalHeadingResultDto(false, null, "Researcher confirmation is required before converting an internal heading into a structural subsection.");
        }

        await AuthorizeWorkspaceAndLoadActiveTemplateAsync(request.WorkspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        var preview = await PreviewConvertInternalHeadingAsync(request.WorkspaceId, request.ParentSectionId, request.HeadingBlockIndex, cancellationToken).ConfigureAwait(false);

        var finalNumber = string.IsNullOrWhiteSpace(request.OverrideDisplayNumber) ? preview.ProposedDisplayNumber : request.OverrideDisplayNumber.Trim();
        var finalTitle = string.IsNullOrWhiteSpace(request.OverrideTitle) ? preview.ProposedTitle : request.OverrideTitle.Trim();

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var doc = await db.ResearchDocuments
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == request.WorkspaceId, cancellationToken)
            .ConfigureAwait(false);
        var parent = doc?.Sections.FirstOrDefault(s => s.Id == request.ParentSectionId && !s.IsArchivedByTemplateSync);
        if (doc is null || parent is null)
        {
            return new ConvertInternalHeadingResultDto(false, null, "Parent section was not found.");
        }

        if (!string.IsNullOrWhiteSpace(finalNumber)
            && doc.Sections.Any(s => !s.IsArchivedByTemplateSync && string.Equals(s.DisplayNumber.Trim(), finalNumber.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            return new ConvertInternalHeadingResultDto(false, null, $"Duplicate heading number '{finalNumber}' already exists in this document.");
        }

        var parentContent = DeserializeContent(parent.StructuredContentJson);
        if (request.HeadingBlockIndex < 0 || request.HeadingBlockIndex >= parentContent.Blocks.Count
            || parentContent.Blocks[request.HeadingBlockIndex].BlockType is not ("heading1" or "heading2" or "heading3"))
        {
            return new ConvertInternalHeadingResultDto(false, null, "Target internal heading block could not be located.");
        }

        // Capture a recovery snapshot of the parent section BEFORE moving blocks
        await SaveRecoverySnapshotAsync(request.WorkspaceId, parent.Id, parentContent, parent.PlainTextSnapshot, cancellationToken).ConfigureAwait(false);

        var endIdx = FindOwnedInternalHeadingEndIndex(parentContent.Blocks, request.HeadingBlockIndex);
        var movedBlocks = parentContent.Blocks.Skip(request.HeadingBlockIndex + 1).Take(Math.Max(0, endIdx - request.HeadingBlockIndex - 1)).ToList();
        var remainingParentBlocks = parentContent.Blocks.Take(request.HeadingBlockIndex).Concat(parentContent.Blocks.Skip(endIdx)).ToList();

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var existingChildren = doc.Sections.Where(s => s.ParentSectionId == parent.Id && !s.IsArchivedByTemplateSync).ToList();
        var nextDisplayOrder = existingChildren.Count > 0 ? existingChildren.Max(c => c.DisplayOrder) + 1 : parent.DisplayOrder + 1;

        var movedPlain = BuildPlainTextFromBlocks(movedBlocks);
        var newSub = new ResearchDocumentSection
        {
            Id = Guid.NewGuid(),
            ResearchDocumentId = doc.Id,
            TemplateSectionId = null, // Researcher-created structural subsection
            ParentSectionId = parent.Id,
            Title = finalTitle,
            DisplayNumber = finalNumber,
            Classification = parent.Classification,
            DisplayOrder = nextDisplayOrder,
            NestingLevel = Math.Clamp(parent.NestingLevel + 1, 1, 4),
            StructuredContentJson = JsonSerializer.Serialize(new StructuredSectionContent(1, movedBlocks), JsonOpts),
            PlainTextSnapshot = movedPlain,
            WordCount = CountWords(movedPlain),
            CharacterCount = movedPlain.Length,
            CompletionStatus = movedPlain.Length > 0 ? SectionCompletionStatus.InProgress : SectionCompletionStatus.NotStarted,
            IsArchivedByTemplateSync = false,
            CreatedUtc = utcNow,
            UpdatedUtc = utcNow,
            LastSavedUtc = utcNow,
            ConcurrencyVersion = 1
        };

        var remainingPlain = BuildPlainTextFromBlocks(remainingParentBlocks);
        parent.StructuredContentJson = JsonSerializer.Serialize(new StructuredSectionContent(1, remainingParentBlocks), JsonOpts);
        parent.PlainTextSnapshot = remainingPlain;
        parent.WordCount = CountWords(remainingPlain);
        parent.CharacterCount = remainingPlain.Length;
        parent.UpdatedUtc = utcNow;
        parent.LastSavedUtc = utcNow;
        parent.ConcurrencyVersion++;

        db.ResearchDocumentSections.Add(newSub);
        doc.TotalWordCount = doc.Sections.Where(s => !s.IsArchivedByTemplateSync).Sum(s => s.WordCount) + newSub.WordCount;
        doc.TotalCharacterCount = doc.Sections.Where(s => !s.IsArchivedByTemplateSync).Sum(s => s.CharacterCount) + newSub.CharacterCount;
        doc.UpdatedUtc = utcNow;
        doc.LastSavedUtc = utcNow;
        doc.ConcurrencyVersion++;

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new ConvertInternalHeadingResultDto(true, MapSectionSummary(newSub, doc));
    }

    public async Task<ResearchDocumentSectionSummaryDto> SetChapterAiGenerationEnabledAsync(
        Guid workspaceId,
        Guid sectionId,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var doc = await db.ResearchDocuments
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Research document not found.");

        var sec = doc.Sections.FirstOrDefault(s => s.Id == sectionId)
            ?? throw new InvalidOperationException("Section not found.");

        var activeSections = doc.Sections.Where(s => !s.IsArchivedByTemplateSync).ToList();
        if (!DocumentHierarchyHelper.IsMainChapterHeading(sec, activeSections))
        {
            throw new InvalidOperationException("AI generation toggle is only configurable for main chapter headings.");
        }

        // Persist preference keyed by stable section Id AND optional TemplateSectionId so it survives
        // restarts, renames, reorders, navigation, logout/login, and template sync without modifying content.
        var formatting = DeserializeFormatting(doc.FormattingJson);
        var sectionOverrides = formatting.ChapterAiGenerationOverrides is not null
            ? new Dictionary<Guid, bool>(formatting.ChapterAiGenerationOverrides)
            : new Dictionary<Guid, bool>();
        sectionOverrides[sec.Id] = enabled;

        var templateOverrides = formatting.TemplateChapterAiGenerationOverrides is not null
            ? new Dictionary<Guid, bool>(formatting.TemplateChapterAiGenerationOverrides)
            : new Dictionary<Guid, bool>();
        if (sec.TemplateSectionId.HasValue)
        {
            templateOverrides[sec.TemplateSectionId.Value] = enabled;
        }

        var updatedFormatting = formatting with
        {
            ChapterAiGenerationOverrides = sectionOverrides,
            TemplateChapterAiGenerationOverrides = templateOverrides
        };

        doc.FormattingJson = JsonSerializer.Serialize(updatedFormatting, JsonOpts);
        doc.UpdatedUtc = timeProvider.GetUtcNow().UtcDateTime;
        doc.ConcurrencyVersion++;

        // Turning AI generation off NEVER deletes, hides, or modifies existing manuscript content.
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        logger.LogInformation(
            "Updated main chapter AI generation preference for workspace {WorkspaceId}, section {SectionId} ({Title}) to {Enabled}.",
            workspaceId, sectionId, sec.Title, enabled);

        return MapSectionSummary(sec, doc);
    }

    private static (string Number, string Title) SplitLeadingNumberFromHeading(string rawHeading)
    {
        var m = System.Text.RegularExpressions.Regex.Match(rawHeading.Trim(), @"^(?<num>\d+(?:\.\d+)+)\s*[:.\-\u2013\u2014]?\s*(?<title>.+)$");
        return m.Success
            ? (m.Groups["num"].Value.Trim(), m.Groups["title"].Value.Trim())
            : (string.Empty, rawHeading.Trim());
    }

    private static int FindOwnedInternalHeadingEndIndex(IReadOnlyList<StructuredBlock> blocks, int headingBlockIndex)
    {
        var startLevel = blocks[headingBlockIndex].BlockType switch { "heading1" => 1, "heading2" => 2, _ => 3 };
        for (var i = headingBlockIndex + 1; i < blocks.Count; i++)
        {
            if (blocks[i].BlockType is "heading1" or "heading2" or "heading3")
            {
                var lvl = blocks[i].BlockType switch { "heading1" => 1, "heading2" => 2, _ => 3 };
                if (lvl <= startLevel) return i;
            }
        }
        return blocks.Count;
    }

    private static string BuildPlainTextFromBlocks(IReadOnlyList<StructuredBlock> blocks)
        => string.Join("\n\n", blocks
            .Select(b => b.Runs is { Count: > 0 }
                ? string.Concat(b.Runs.Select(r => r.Text))
                : b.ListItems is { Count: > 0 }
                    ? string.Join("\n", b.ListItems.Select(li => string.Concat(li.Select(r => r.Text))))
                    : string.Empty)
            .Where(s => !string.IsNullOrWhiteSpace(s)));

    private static DocumentFormattingSettingsDto DeserializeFormatting(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return DocumentFormattingSettingsDto.Default;
        try
        {
            var dto = JsonSerializer.Deserialize<DocumentFormattingSettingsDto>(json, JsonOpts) ?? DocumentFormattingSettingsDto.Default;
            return dto with { FontFamily = SkiliteScholar.Application.Export.AcademicFontNormalizer.Normalize(dto.FontFamily) };
        }
        catch { return DocumentFormattingSettingsDto.Default; }
    }

    private static IReadOnlyList<SectionCitationProvenanceDto> DeserializeProvenance(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<SectionCitationProvenanceDto>>(json, JsonOpts) ?? []; }
        catch { return []; }
    }

    private static ResearchDocumentDto MapDocumentDto(ResearchDocument d, bool isArchived, bool hasTemplateUpdate)
    {
        var formatting = DeserializeFormatting(d.FormattingJson);
        var activeOrdered = DocumentHierarchyHelper.OrderHierarchically(d.Sections.Where(s => !s.IsArchivedByTemplateSync));
        var archivedOrdered = DocumentHierarchyHelper.OrderHierarchically(d.Sections.Where(s => s.IsArchivedByTemplateSync));
        var allOrdered = activeOrdered
            .Concat(archivedOrdered)
            .Select(s => MapSectionSummary(s, d, formatting))
            .ToList();

        return new(
            d.Id, d.WorkspaceId, d.Title, d.Subtitle, d.ActiveTemplateId, d.ActiveTemplateRevision,
            isArchived, hasTemplateUpdate, formatting,
            d.TotalWordCount, d.TotalCharacterCount, d.CreatedUtc, d.UpdatedUtc, d.LastSavedUtc, d.ConcurrencyVersion,
            allOrdered);
    }

    private static ResearchDocumentSectionSummaryDto MapSectionSummary(
        ResearchDocumentSection s,
        ResearchDocument? doc = null,
        DocumentFormattingSettingsDto? formatting = null)
    {
        var allSections = doc?.Sections ?? [];
        var fmt = formatting ?? (doc is not null ? DeserializeFormatting(doc.FormattingJson) : null);
        var isMainChapter = allSections.Count > 0 && DocumentHierarchyHelper.IsMainChapterHeading(s, allSections);
        var hasChildren = allSections.Count > 0 && DocumentHierarchyHelper.HasActiveChildren(s.Id, allSections);
        var isAiEnabled = allSections.Count == 0 || DocumentHierarchyHelper.ResolveChapterAiGenerationEnabled(
            s, allSections, fmt?.ChapterAiGenerationOverrides, fmt?.TemplateChapterAiGenerationOverrides);
        var descendantWords = isMainChapter
            ? DocumentHierarchyHelper.GetAggregatedDescendantWordCount(s.Id, allSections)
            : 0;

        return new(
            s.Id, s.TemplateSectionId, s.ParentSectionId, s.Title, s.DisplayNumber, s.Classification,
            s.DisplayOrder, s.NestingLevel, s.WordCount, s.CharacterCount, s.CompletionStatus,
            s.IsArchivedByTemplateSync, s.UpdatedUtc, s.LastSavedUtc, s.ConcurrencyVersion,
            isMainChapter, hasChildren, isAiEnabled, descendantWords);
    }

    private static ResearchDocumentSectionDetailDto MapSectionDetail(
        ResearchDocumentSection s,
        ResearchDocument? doc = null)
    {
        var ownerDoc = doc ?? s.ResearchDocument;
        var allSections = ownerDoc?.Sections ?? [];
        var fmt = ownerDoc is not null ? DeserializeFormatting(ownerDoc.FormattingJson) : null;
        var isMainChapter = allSections.Count > 0 && DocumentHierarchyHelper.IsMainChapterHeading(s, allSections);
        var hasChildren = allSections.Count > 0 && DocumentHierarchyHelper.HasActiveChildren(s.Id, allSections);
        var isAiEnabled = allSections.Count == 0 || DocumentHierarchyHelper.ResolveChapterAiGenerationEnabled(
            s, allSections, fmt?.ChapterAiGenerationOverrides, fmt?.TemplateChapterAiGenerationOverrides);

        return new(
            s.Id, s.ResearchDocumentId, s.TemplateSectionId, s.ParentSectionId, s.Title, s.DisplayNumber,
            s.Classification, s.DisplayOrder, s.NestingLevel, DeserializeContent(s.StructuredContentJson),
            s.PlainTextSnapshot, s.WordCount, s.CharacterCount, s.CompletionStatus, s.IsArchivedByTemplateSync,
            DeserializeProvenance(s.CitationProvenanceJson), s.CreatedUtc, s.UpdatedUtc, s.LastSavedUtc, s.ConcurrencyVersion,
            isMainChapter, hasChildren, isAiEnabled);
    }
}
