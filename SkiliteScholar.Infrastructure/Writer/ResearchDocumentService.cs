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
public sealed class ResearchDocumentService(
    IDbContextFactory<ScholarDbContext> dbFactory,
    ICurrentUserContext currentUser,
    IFeatureAccessPolicy featureAccess,
    IResearchTemplateService templateService,
    IWorkspaceStorageService workspaceStorage,
    TimeProvider timeProvider,
    ILogger<ResearchDocumentService> logger) : IResearchDocumentService, IResearchWriterAiExtensionPoint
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
                    activeTemplate.Formatting.FontFamily,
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

        var sec = await db.ResearchDocumentSections
            .AsNoTracking()
            .Include(s => s.ResearchDocument)
            .FirstOrDefaultAsync(s => s.Id == sectionId && s.ResearchDocument!.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false);

        return sec is null ? null : MapSectionDetail(sec);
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

        sec.ContentFormatVersion = 1;
        sec.StructuredContentJson = JsonSerializer.Serialize(request.Content ?? StructuredSectionContent.Empty, JsonOpts);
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

        // Clear any pending crash-recovery snapshot for this section on clean save
        var staleRecovery = await db.ResearchDocumentRecoverySnapshots
            .Where(r => r.ResearchDocumentId == doc.Id && r.SectionId == sec.Id)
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
        doc.FormattingJson = JsonSerializer.Serialize(formatting ?? DocumentFormattingSettingsDto.Default, JsonOpts);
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
        var toAdd = activeTemplate.Sections.Count(ts => !existingByTpl.ContainsKey(ts.Id));
        var toRenameOrReorder = activeTemplate.Sections.Count(ts =>
            existingByTpl.TryGetValue(ts.Id, out var ex) &&
            (ex.Title != ts.Title || ex.DisplayOrder != ts.DisplayOrder || ex.DisplayNumber != ts.DisplayNumber || ex.IsArchivedByTemplateSync));

        var removedWithContent = doc.Sections
            .Where(s => s.TemplateSectionId.HasValue && !activeIds.Contains(s.TemplateSectionId.Value) && !s.IsArchivedByTemplateSync && s.WordCount > 0)
            .Select(s => s.Title)
            .ToList();

        var hasChanges = toAdd > 0 || toRenameOrReorder > 0 || removedWithContent.Count > 0 ||
            doc.ActiveTemplateId != activeTemplate.Id || doc.ActiveTemplateRevision != activeTemplate.Revision;

        return new TemplateSyncPreviewDto(hasChanges, toAdd, toRenameOrReorder, removedWithContent.Count, removedWithContent);
    }

    public async Task<ResearchDocumentDto> SyncWithActiveTemplateAsync(
        Guid workspaceId, bool confirmArchiveRemovedSections = false, CancellationToken cancellationToken = default)
    {
        var (workspace, activeTemplate) = await AuthorizeWorkspaceAndLoadActiveTemplateAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        if (activeTemplate is null)
        {
            return await GetOrInitializeForWorkspaceAsync(workspaceId, cancellationToken).ConfigureAwait(false);
        }

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var doc = await db.ResearchDocuments
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Research document not found.");

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var ordered = activeTemplate.Sections.OrderBy(s => s.DisplayOrder).ToList();
        var activeIds = ordered.Select(s => s.Id).ToHashSet();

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
        var isTemplateSwitch = doc.ActiveTemplateId != activeTemplate.Id;
        if (isTemplateSwitch)
        {
            var unmatchedOldWithContent = doc.Sections
                .Where(s => !usedExistingIds.Contains(s.Id) && !s.IsArchivedByTemplateSync && s.WordCount > 0)
                .ToList();

            foreach (var oldSec in unmatchedOldWithContent)
            {
                var oldNorm = NormalizeSectionTitleForMapping(oldSec.Title);
                var candidate = ordered.FirstOrDefault(ts =>
                    !matchedByNewTplId.ContainsKey(ts.Id) &&
                    NormalizeSectionTitleForMapping(ts.Title) == oldNorm);

                if (candidate is null && oldSec.Classification is not SectionClassification.Custom and not SectionClassification.Chapter and not SectionClassification.PreliminaryPage)
                {
                    var sameClassTargets = ordered
                        .Where(ts => !matchedByNewTplId.ContainsKey(ts.Id) && ts.Classification == oldSec.Classification)
                        .ToList();
                    if (sameClassTargets.Count == 1)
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

        // 3. Require explicit confirmation before archiving any truly unmapped section that contains written prose.
        var removedWithContent = doc.Sections
            .Where(s => !usedExistingIds.Contains(s.Id) && !s.IsArchivedByTemplateSync && s.WordCount > 0)
            .ToList();

        if (removedWithContent.Count > 0 && !confirmArchiveRemovedSections)
        {
            throw new InvalidOperationException(
                $"Explicit confirmation is required before archiving {removedWithContent.Count} unmapped section(s) that contain written content.");
        }

        var idMap = new Dictionary<Guid, Guid>();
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
                existing.Title = ts.Title;
                existing.DisplayNumber = ts.DisplayNumber;
                existing.Classification = ts.Classification;
                existing.DisplayOrder = ts.DisplayOrder;
                existing.NestingLevel = ts.NestingLevel;
                existing.ParentSectionId = mappedParent;
                existing.IsArchivedByTemplateSync = false;
                existing.UpdatedUtc = utcNow;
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
                doc.Sections.Add(added);
            }
        }

        // Archive unmapped sections rather than deleting written content!
        foreach (var orphan in doc.Sections.Where(s => !usedExistingIds.Contains(s.Id) && (!s.TemplateSectionId.HasValue || !activeIds.Contains(s.TemplateSectionId.Value))))
        {
            orphan.IsArchivedByTemplateSync = true;
            orphan.UpdatedUtc = utcNow;
        }

        doc.ActiveTemplateId = activeTemplate.Id;
        doc.ActiveTemplateRevision = activeTemplate.Revision;
        RecalculateDocumentTotals(doc, utcNow);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        return MapDocumentDto(doc, workspace.Status == WorkspaceStatus.Archived, hasTemplateUpdate: false);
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
        var draftBlocks = ParsePlainTextToBlocks(draft.Content);

        var mergedBlocks = request.Mode == DraftInsertionMode.ReplaceSection
            ? draftBlocks
            : existingContent.Blocks.Concat(draftBlocks).ToList();

        var newContent = new StructuredSectionContent(1, mergedBlocks);
        var newPlain = request.Mode == DraftInsertionMode.ReplaceSection
            ? draft.Content.Trim()
            : string.IsNullOrWhiteSpace(sec.PlainTextSnapshot)
                ? draft.Content.Trim()
                : $"{sec.PlainTextSnapshot.TrimEnd()}\n\n{draft.Content.Trim()}";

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
        if (doc is null) return;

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
            DeserializeContent(s.StructuredContentJson), s.PlainTextSnapshot, s.WordCount, s.CapturedUtc)).ToList();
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

    private static DocumentFormattingSettingsDto DeserializeFormatting(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return DocumentFormattingSettingsDto.Default;
        try { return JsonSerializer.Deserialize<DocumentFormattingSettingsDto>(json, JsonOpts) ?? DocumentFormattingSettingsDto.Default; }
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
        var activeOrdered = DocumentHierarchyHelper.OrderHierarchically(d.Sections.Where(s => !s.IsArchivedByTemplateSync));
        var archivedOrdered = DocumentHierarchyHelper.OrderHierarchically(d.Sections.Where(s => s.IsArchivedByTemplateSync));
        var allOrdered = activeOrdered.Concat(archivedOrdered).Select(MapSectionSummary).ToList();

        return new(
            d.Id, d.WorkspaceId, d.Title, d.Subtitle, d.ActiveTemplateId, d.ActiveTemplateRevision,
            isArchived, hasTemplateUpdate, DeserializeFormatting(d.FormattingJson),
            d.TotalWordCount, d.TotalCharacterCount, d.CreatedUtc, d.UpdatedUtc, d.LastSavedUtc, d.ConcurrencyVersion,
            allOrdered);
    }

    private static ResearchDocumentSectionSummaryDto MapSectionSummary(ResearchDocumentSection s) => new(
        s.Id, s.TemplateSectionId, s.ParentSectionId, s.Title, s.DisplayNumber, s.Classification,
        s.DisplayOrder, s.NestingLevel, s.WordCount, s.CharacterCount, s.CompletionStatus,
        s.IsArchivedByTemplateSync, s.UpdatedUtc, s.LastSavedUtc, s.ConcurrencyVersion);

    private static ResearchDocumentSectionDetailDto MapSectionDetail(ResearchDocumentSection s) => new(
        s.Id, s.ResearchDocumentId, s.TemplateSectionId, s.ParentSectionId, s.Title, s.DisplayNumber,
        s.Classification, s.DisplayOrder, s.NestingLevel, DeserializeContent(s.StructuredContentJson),
        s.PlainTextSnapshot, s.WordCount, s.CharacterCount, s.CompletionStatus, s.IsArchivedByTemplateSync,
        DeserializeProvenance(s.CitationProvenanceJson), s.CreatedUtc, s.UpdatedUtc, s.LastSavedUtc, s.ConcurrencyVersion);
}
