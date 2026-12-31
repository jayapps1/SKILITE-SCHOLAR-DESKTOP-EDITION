using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SkiliteScholar.Application.Auth;
using SkiliteScholar.Application.Citations;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Persistence;
using static SkiliteScholar.Infrastructure.Writer.DocumentVersionSnapshots;

namespace SkiliteScholar.Infrastructure.Writer;

/// <summary>
/// Persistent document &amp; section version history service with diff comparison,
/// non-destructive pre-restore backups, historical citation validation, and protected-checkpoint retention.
/// </summary>
public sealed partial class DocumentVersionService(
    IDbContextFactory<ScholarDbContext> dbFactory,
    ICurrentUserContext currentUser,
    IResearchDocumentService documentService,
    IDocumentCitationService citationService,
    TimeProvider timeProvider,
    ILogger<DocumentVersionService> logger,
    SkiliteScholar.Application.Abstractions.Caching.IMemoryCacheService? memoryCache = null) : IDocumentVersionService
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public async Task<DocumentVersionSummaryDto> CreateCheckpointAsync(
        CreateDocumentVersionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await AuthorizeWorkspaceAsync(request.WorkspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);

        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var doc = await db.ResearchDocuments
            .AsNoTracking()
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == request.WorkspaceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Research document was not found.");

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var label = string.IsNullOrWhiteSpace(request.Label) ? $"{request.Reason} ({utcNow:yyyy-MM-dd HH:mm})" : request.Label.Trim();

        ResearchDocumentVersion version;
        if (request.Scope == DocumentVersionScope.Section)
        {
            if (!request.SectionId.HasValue)
            {
                throw new InvalidOperationException("SectionId is required for a section-level version checkpoint.");
            }

            var sec = doc.Sections.FirstOrDefault(s => s.Id == request.SectionId.Value)
                ?? throw new InvalidOperationException("Target section was not found.");

            var anchors = await db.DocumentCitationAnchors
                .AsNoTracking()
                .Where(a => a.ResearchDocumentSectionId == sec.Id)
                .OrderBy(a => a.PositionOrder)
                .Select(a => new CitationAnchorSnapshotRecord(
                    a.Id, a.ResearchDocumentSectionId, a.ReferenceId, a.CitationGroupKey,
                    a.Locator, a.IsNarrative, a.PositionOrder, a.EvidenceRefId, a.ClaimExcerpt, a.IsAiGenerated))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var heading = string.IsNullOrWhiteSpace(sec.DisplayNumber) ? sec.Title : $"{sec.DisplayNumber} {sec.Title}";
            version = new ResearchDocumentVersion
            {
                Id = Guid.NewGuid(),
                WorkspaceId = request.WorkspaceId,
                ResearchDocumentId = doc.Id,
                SectionId = sec.Id,
                SectionHeading = heading,
                Scope = DocumentVersionScope.Section,
                Reason = request.Reason,
                Label = label,
                ChangeDescription = request.ChangeDescription,
                IsProtected = request.IsProtected || request.Reason == DocumentVersionReason.ManualCheckpoint,
                WordCount = sec.WordCount,
                ContentSnapshotJson = sec.StructuredContentJson,
                PlainTextSnapshot = sec.PlainTextSnapshot,
                CitationAnchorsSnapshotJson = JsonSerializer.Serialize(anchors, JsonOpts),
                CreatedUtc = utcNow
            };
        }
        else
        {
            var orderedSections = DocumentHierarchyHelper.OrderHierarchically(doc.Sections);
            var secSnapshots = orderedSections.Select(CaptureSection).ToList();

            var anchors = await db.DocumentCitationAnchors
                .AsNoTracking()
                .Where(a => a.ResearchDocumentId == doc.Id)
                .OrderBy(a => a.PositionOrder)
                .Select(a => new CitationAnchorSnapshotRecord(
                    a.Id, a.ResearchDocumentSectionId, a.ReferenceId, a.CitationGroupKey,
                    a.Locator, a.IsNarrative, a.PositionOrder, a.EvidenceRefId, a.ClaimExcerpt, a.IsAiGenerated))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var combinedPlain = string.Join("\n\n", orderedSections
                .Where(s => !string.IsNullOrWhiteSpace(s.PlainTextSnapshot))
                .Select(s => $"## {s.DisplayNumber} {s.Title}\n{s.PlainTextSnapshot}"));

            version = new ResearchDocumentVersion
            {
                Id = Guid.NewGuid(),
                WorkspaceId = request.WorkspaceId,
                ResearchDocumentId = doc.Id,
                SectionId = null,
                SectionHeading = "Full Manuscript",
                Scope = DocumentVersionScope.FullDocument,
                Reason = request.Reason,
                Label = label,
                ChangeDescription = request.ChangeDescription,
                IsProtected = request.IsProtected || request.Reason == DocumentVersionReason.ManualCheckpoint,
                WordCount = doc.TotalWordCount,
                ContentSnapshotJson = JsonSerializer.Serialize(secSnapshots, JsonOpts),
                DocumentStateSnapshotJson = await CaptureDocumentAsync(db, doc, JsonOpts, cancellationToken).ConfigureAwait(false),
                PlainTextSnapshot = combinedPlain,
                CitationAnchorsSnapshotJson = JsonSerializer.Serialize(anchors, JsonOpts),
                CreatedUtc = utcNow
            };
        }

        db.ResearchDocumentVersions.Add(version);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return MapSummary(version);
    }

    public async Task<IReadOnlyList<DocumentVersionSummaryDto>> ListVersionsAsync(
        Guid workspaceId,
        Guid? sectionId = null,
        CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var query = db.ResearchDocumentVersions.AsNoTracking().Where(v => v.WorkspaceId == workspaceId);
        if (sectionId.HasValue)
        {
            query = query.Where(v => v.SectionId == sectionId.Value || v.Scope == DocumentVersionScope.FullDocument);
        }

        var items = await query.OrderByDescending(v => v.CreatedUtc).ToListAsync(cancellationToken).ConfigureAwait(false);
        return items.Select(MapSummary).ToList();
    }

    public async Task<VersionComparisonResultDto> CompareWithCurrentAsync(
        Guid workspaceId,
        Guid versionId,
        CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: false, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var version = await db.ResearchDocumentVersions.AsNoTracking()
            .FirstOrDefaultAsync(v => v.WorkspaceId == workspaceId && v.Id == versionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Version checkpoint was not found.");

        string currentText;
        int currentWordCount;
        if (version.Scope == DocumentVersionScope.Section && version.SectionId.HasValue)
        {
            var sec = await db.ResearchDocumentSections.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == version.SectionId.Value, cancellationToken)
                .ConfigureAwait(false);
            currentText = sec?.PlainTextSnapshot ?? string.Empty;
            currentWordCount = sec?.WordCount ?? 0;
        }
        else
        {
            var doc = await db.ResearchDocuments.AsNoTracking().Include(d => d.Sections)
                .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId, cancellationToken)
                .ConfigureAwait(false);
            currentWordCount = doc?.TotalWordCount ?? 0;
            currentText = doc is null
                ? string.Empty
                : string.Join("\n\n", DocumentHierarchyHelper.OrderHierarchically(doc.Sections)
                    .Where(s => !string.IsNullOrWhiteSpace(s.PlainTextSnapshot))
                    .Select(s => $"## {s.DisplayNumber} {s.Title}\n{s.PlainTextSnapshot}"));
        }

        var diff = ComputeLineDiff(version.PlainTextSnapshot, currentText);
        return new VersionComparisonResultDto(
            version.Id,
            version.Label,
            version.WordCount,
            currentWordCount,
            diff.Count(d => d.Kind == "Added"),
            diff.Count(d => d.Kind == "Removed"),
            diff);
    }

    public async Task<RestoreVersionResultDto> RestoreSectionVersionAsync(
        Guid workspaceId,
        Guid versionId,
        CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var version = await db.ResearchDocumentVersions.AsNoTracking()
            .FirstOrDefaultAsync(v => v.WorkspaceId == workspaceId && v.Id == versionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Version checkpoint was not found.");

        if (version.Scope != DocumentVersionScope.Section || !version.SectionId.HasValue)
        {
            throw new InvalidOperationException("Selected checkpoint is a full-document version. Use Restore Document instead.");
        }

        var doc = await db.ResearchDocuments
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Research document was not found.");

        var sec = doc.Sections.FirstOrDefault(s => s.Id == version.SectionId.Value)
            ?? throw new InvalidOperationException("Target section no longer exists in the document.");

        // 1. Capture automatic PreRestoreBackup version + recovery snapshot before overwriting!
        var preBackup = await CreateCheckpointAsync(new CreateDocumentVersionRequest(
            workspaceId, sec.Id, DocumentVersionScope.Section, DocumentVersionReason.PreRestoreBackup,
            $"Pre-restore backup ({sec.Title})", $"Automatic backup before restoring \"{version.Label}\""), cancellationToken).ConfigureAwait(false);

        try
        {
            var curStruct = JsonSerializer.Deserialize<StructuredSectionContent>(sec.StructuredContentJson, JsonOpts) ?? StructuredSectionContent.Empty;
            await documentService.SaveRecoverySnapshotAsync(workspaceId, sec.Id, curStruct, sec.PlainTextSnapshot, cancellationToken).ConfigureAwait(false);
        }
        catch { }

        // 2. Restore structured content without altering intervening version history
        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        sec.StructuredContentJson = version.ContentSnapshotJson;
        sec.PlainTextSnapshot = version.PlainTextSnapshot;
        sec.WordCount = version.WordCount;
        sec.CharacterCount = version.PlainTextSnapshot.Length;
        sec.UpdatedUtc = utcNow;
        sec.LastSavedUtc = utcNow;
        sec.ConcurrencyVersion++;

        // 3. Validate historical citation anchors against current workspace AcademicSources (NEVER silently discard unresolved citations!)
        var (restoredCount, unresolvedCount, warnings) = await RestoreSectionCitationsAsync(db, workspaceId, doc.Id, sec.Id, version.CitationAnchorsSnapshotJson, utcNow, cancellationToken).ConfigureAwait(false);

        doc.TotalWordCount = doc.Sections.Where(s => !s.IsArchivedByTemplateSync).Sum(s => s.WordCount);
        doc.TotalCharacterCount = doc.Sections.Where(s => !s.IsArchivedByTemplateSync).Sum(s => s.CharacterCount);
        doc.UpdatedUtc = utcNow;
        doc.LastSavedUtc = utcNow;
        doc.ConcurrencyVersion++;

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // Refresh live inline citation labels after restore
        await citationService.RefreshInlineCitationsAsync(workspaceId, cancellationToken).ConfigureAwait(false);

        // 4. Create new RestoredVersion checkpoint so restoration preserves complete audit history
        var restoredVer = await CreateCheckpointAsync(new CreateDocumentVersionRequest(
            workspaceId, sec.Id, DocumentVersionScope.Section, DocumentVersionReason.RestoredVersion,
            $"Restored from \"{version.Label}\"", $"Restored section from version {version.Id:N}"), cancellationToken).ConfigureAwait(false);

        logger.LogInformation("Restored section {SectionId} from version {VersionId} (unresolved historical citations: {Unresolved})", sec.Id, version.Id, unresolvedCount);
        return new RestoreVersionResultDto(true, restoredVer.Id, preBackup.Id, restoredCount, unresolvedCount, warnings);
    }

    /// <summary>
    /// Atomically restores a full-document checkpoint (hierarchy, prose, citations, active template,
    /// export profile, and figure/table metadata) while capturing a protected pre-restore backup
    /// inside the same database transaction. Any failure or session change before commit rolls back
    /// both the manuscript changes and the uncommitted pre-restore backup record.
    /// </summary>
    public async Task<RestoreVersionResultDto> RestoreDocumentVersionAsync(
        Guid workspaceId,
        Guid versionId,
        CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        var owner = currentUser.ResearcherId;
        var session = currentUser.ActiveSessionId;
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var version = await db.ResearchDocumentVersions.AsNoTracking()
            .FirstOrDefaultAsync(v => v.WorkspaceId == workspaceId && v.Id == versionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Version checkpoint was not found.");

        if (version.Scope != DocumentVersionScope.FullDocument)
        {
            return await RestoreSectionVersionAsync(workspaceId, versionId, cancellationToken).ConfigureAwait(false);
        }

        var snapshots = JsonSerializer.Deserialize<List<SectionSnapshotRecord>>(version.ContentSnapshotJson, JsonOpts) ?? [];
        if (snapshots.Select(s => s.SectionId).Distinct().Count() != snapshots.Count)
            throw new InvalidOperationException("The checkpoint contains duplicate section identities and cannot be restored safely.");
        await using var restoreTransaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var doc = await db.ResearchDocuments
            .Include(d => d.Sections)
            .FirstOrDefaultAsync(d => d.WorkspaceId == workspaceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Research document was not found.");

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        var preBackup = await AddProtectedCheckpointAsync(db, doc, "Pre-restore full manuscript backup",
            DocumentVersionReason.PreRestoreBackup, utcNow, cancellationToken).ConfigureAwait(false);
        var completeStructure = snapshots.Count > 0 && snapshots.All(s => s.Structure is not null);
        if (completeStructure)
        {
            var retainedIds = snapshots.Select(s => s.SectionId).ToHashSet();
            foreach (var extra in doc.Sections.Where(s => !retainedIds.Contains(s.Id)))
            {
                extra.IsArchivedByTemplateSync = true;
                extra.OutlineRemovalId ??= version.Id;
            }
        }
        foreach (var snap in snapshots)
        {
            var sec = doc.Sections.FirstOrDefault(s => s.Id == snap.SectionId);
            if (sec is null)
            {
                if (snap.Structure is null) continue; // Legacy checkpoints cannot reconstruct missing hierarchy.
                if (await db.ResearchDocumentSections.AnyAsync(s => s.Id == snap.SectionId, cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("A historical section identity belongs to another document.");
                sec = new ResearchDocumentSection { Id = snap.SectionId, ResearchDocumentId = doc.Id, CreatedUtc = utcNow };
                db.ResearchDocumentSections.Add(sec);
                // EF tracking fix-up may already attach the child to the loaded document collection.
                if (!doc.Sections.Any(s => s.Id == sec.Id)) doc.Sections.Add(sec);
            }
            if (snap.Structure is { } structure)
            {
                sec.Title = snap.Title;
                sec.DisplayNumber = snap.DisplayNumber;
                sec.ParentSectionId = structure.ParentSectionId;
                sec.TemplateSectionId = structure.TemplateSectionId;
                sec.DisplayOrder = structure.DisplayOrder;
                sec.NestingLevel = structure.NestingLevel;
                sec.Classification = structure.Classification;
                sec.IsArchivedByTemplateSync = structure.IsArchivedByTemplateSync;
                sec.OutlineRemovalId = structure.OutlineRemovalId;
                sec.OutlineOverrides = structure.OutlineOverrides;
                sec.CitationProvenanceJson = structure.CitationProvenanceJson;
            }
            sec.StructuredContentJson = snap.StructuredContentJson;
            sec.PlainTextSnapshot = snap.PlainTextSnapshot;
            sec.WordCount = snap.WordCount;
            sec.CharacterCount = snap.CharacterCount;
            sec.CompletionStatus = snap.CompletionStatus;
            sec.UpdatedUtc = utcNow;
            sec.LastSavedUtc = utcNow;
            sec.ConcurrencyVersion++;
        }

        // Restore all document citations with validation against current library
        var existingAnchors = await db.DocumentCitationAnchors.Where(a => a.ResearchDocumentId == doc.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        db.DocumentCitationAnchors.RemoveRange(existingAnchors);

        var snapAnchors = JsonSerializer.Deserialize<List<CitationAnchorSnapshotRecord>>(version.CitationAnchorsSnapshotJson, JsonOpts) ?? [];
        var existingRefIds = (await db.AcademicSources.AsNoTracking().Where(s => s.WorkspaceId == workspaceId).Select(s => s.Id).ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
        var existingSecIds = doc.Sections.Select(s => s.Id).ToHashSet();

        var restoredCount = 0;
        var unresolvedCount = 0;
        var warnings = new List<string>();
        if (version.DocumentStateSnapshotJson is { Length: > 0 } stateJson)
        {
            var state = JsonSerializer.Deserialize<DocumentState>(stateJson, JsonOpts)
                ?? throw new InvalidOperationException("The checkpoint document state is invalid.");
            if (state.Version is not (1 or 2 or 3)) throw new InvalidOperationException("This checkpoint uses an unsupported document-state version.");
            if (state.ActiveTemplateId.HasValue)
            {
                var templates = await db.ResearchTemplates.Where(t => t.WorkspaceId == workspaceId).ToListAsync(cancellationToken).ConfigureAwait(false);
                var target = templates.FirstOrDefault(t => t.Id == state.ActiveTemplateId);
                if (target is null) throw new InvalidOperationException("The historical template is unavailable. Restore its retained copy before restoring this checkpoint.");
                foreach (var template in templates.Where(t => t.Status == SkiliteScholar.Domain.Templates.TemplateStatus.Active))
                    template.Status = SkiliteScholar.Domain.Templates.TemplateStatus.Draft;
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                target.Status = SkiliteScholar.Domain.Templates.TemplateStatus.Active;
            }
            else
            {
                var activeTemplates = await db.ResearchTemplates.Where(t => t.WorkspaceId == workspaceId &&
                    t.Status == SkiliteScholar.Domain.Templates.TemplateStatus.Active).ToListAsync(cancellationToken).ConfigureAwait(false);
                foreach (var template in activeTemplates) template.Status = SkiliteScholar.Domain.Templates.TemplateStatus.Draft;
            }
            if (state.ExportProfile is { } profileSnapshot)
            {
                if (profileSnapshot.WorkspaceId != workspaceId)
                    throw new InvalidOperationException("The checkpoint export profile belongs to another workspace.");
                var profile = await db.DocumentExportProfiles.FirstOrDefaultAsync(p => p.WorkspaceId == workspaceId, cancellationToken).ConfigureAwait(false);
                if (profile is null) db.DocumentExportProfiles.Add(profileSnapshot);
                else { profileSnapshot.Id = profile.Id; db.Entry(profile).CurrentValues.SetValues(profileSnapshot); }
            }
            doc.Title = state.Title;
            doc.Subtitle = state.Subtitle;
            doc.ActiveTemplateId = state.ActiveTemplateId;
            doc.ActiveTemplateRevision = state.ActiveTemplateRevision;
            doc.FormattingJson = state.FormattingJson;
            doc.CitationStyle = state.CitationStyle;
            if (state.Version >= 3)
            {
                await ValidateHistoricalObjectOwnershipAsync(db, doc, state, cancellationToken).ConfigureAwait(false);
                await RestoreObjectAnchorsAsync(db, doc, state, existingRefIds, warnings, cancellationToken).ConfigureAwait(false);
            }
        }
        else warnings.Add("Legacy checkpoint: hierarchy, active template and formatting were not captured; existing values were retained.");
        foreach (var a in snapAnchors.Where(x => existingSecIds.Contains(x.SectionId)))
        {
            var validRef = a.ReferenceId.HasValue && existingRefIds.Contains(a.ReferenceId.Value);
            if (!validRef && a.ReferenceId.HasValue)
            {
                unresolvedCount++;
                warnings.Add($"Historical citation anchor {a.AnchorId:N} references a deleted source ({a.ReferenceId.Value:N}); preserved as unresolved for review.");
            }
            db.DocumentCitationAnchors.Add(new DocumentCitationAnchor
            {
                Id = a.AnchorId,
                WorkspaceId = workspaceId,
                ResearchDocumentId = doc.Id,
                ResearchDocumentSectionId = a.SectionId,
                ReferenceId = validRef ? a.ReferenceId : null,
                CitationGroupKey = a.CitationGroupKey,
                Locator = a.Locator,
                IsNarrative = a.IsNarrative,
                PositionOrder = a.PositionOrder,
                EvidenceRefId = a.EvidenceRefId,
                ClaimExcerpt = a.ClaimExcerpt,
                IsAiGenerated = a.IsAiGenerated,
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow
            });
            restoredCount++;
        }

        doc.TotalWordCount = doc.Sections.Where(s => !s.IsArchivedByTemplateSync).Sum(s => s.WordCount);
        doc.TotalCharacterCount = doc.Sections.Where(s => !s.IsArchivedByTemplateSync).Sum(s => s.CharacterCount);
        doc.UpdatedUtc = utcNow;
        doc.LastSavedUtc = utcNow;
        doc.ConcurrencyVersion++;

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (currentUser.ResearcherId != owner || currentUser.ActiveSessionId != session || currentUser.IsLocked)
            throw new UnauthorizedAccessException("The researcher session changed. Document restoration was rolled back.");
        await restoreTransaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        memoryCache?.InvalidateWorkspace(workspaceId);
        await citationService.RefreshInlineCitationsAsync(workspaceId, cancellationToken).ConfigureAwait(false);

        var restoredVer = await CreateCheckpointAsync(new CreateDocumentVersionRequest(
            workspaceId, null, DocumentVersionScope.FullDocument, DocumentVersionReason.RestoredVersion,
            $"Restored manuscript from \"{version.Label}\""), cancellationToken).ConfigureAwait(false);

        return new RestoreVersionResultDto(true, restoredVer.Id, preBackup.Id, restoredCount, unresolvedCount, warnings);
    }

    public async Task<DocumentVersionSummaryDto> UpdateVersionMetadataAsync(
        Guid workspaceId,
        Guid versionId,
        string label,
        bool isProtected,
        CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var version = await db.ResearchDocumentVersions
            .FirstOrDefaultAsync(v => v.WorkspaceId == workspaceId && v.Id == versionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("Version checkpoint was not found.");

        if (!string.IsNullOrWhiteSpace(label)) version.Label = label.Trim();
        version.IsProtected = isProtected;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return MapSummary(version);
    }

    public async Task<int> ApplyRetentionPolicyAsync(
        Guid workspaceId,
        int maxUnprotectedVersionsToKeep = 30,
        CancellationToken cancellationToken = default)
    {
        await AuthorizeWorkspaceAsync(workspaceId, requireWritable: true, cancellationToken).ConfigureAwait(false);
        await using var db = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

        var unprotected = await db.ResearchDocumentVersions
            .Where(v => v.WorkspaceId == workspaceId && !v.IsProtected)
            .OrderByDescending(v => v.CreatedUtc)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (unprotected.Count <= maxUnprotectedVersionsToKeep) return 0;

        var toDelete = unprotected.Skip(Math.Max(0, maxUnprotectedVersionsToKeep)).ToList();
        db.ResearchDocumentVersions.RemoveRange(toDelete);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return toDelete.Count;
    }

    private static async Task<(int Restored, int Unresolved, List<string> Warnings)> RestoreSectionCitationsAsync(
        ScholarDbContext db, Guid workspaceId, Guid docId, Guid sectionId, string snapshotJson, DateTime utcNow, CancellationToken ct)
    {
        var existing = await db.DocumentCitationAnchors
            .Where(a => a.ResearchDocumentSectionId == sectionId)
            .ToListAsync(ct).ConfigureAwait(false);
        db.DocumentCitationAnchors.RemoveRange(existing);

        var snapAnchors = JsonSerializer.Deserialize<List<CitationAnchorSnapshotRecord>>(snapshotJson, JsonOpts) ?? [];
        var validRefIds = (await db.AcademicSources.AsNoTracking().Where(s => s.WorkspaceId == workspaceId).Select(s => s.Id).ToListAsync(ct).ConfigureAwait(false)).ToHashSet();

        var restored = 0;
        var unresolved = 0;
        var warnings = new List<string>();
        foreach (var a in snapAnchors)
        {
            var isValid = a.ReferenceId.HasValue && validRefIds.Contains(a.ReferenceId.Value);
            if (!isValid && a.ReferenceId.HasValue)
            {
                unresolved++;
                warnings.Add($"Historical citation anchor {a.AnchorId:N} pointed to a source no longer in the Reference Library; preserved as broken/unresolved.");
            }
            db.DocumentCitationAnchors.Add(new DocumentCitationAnchor
            {
                Id = a.AnchorId,
                WorkspaceId = workspaceId,
                ResearchDocumentId = docId,
                ResearchDocumentSectionId = sectionId,
                ReferenceId = isValid ? a.ReferenceId : null,
                CitationGroupKey = a.CitationGroupKey,
                Locator = a.Locator,
                IsNarrative = a.IsNarrative,
                PositionOrder = a.PositionOrder,
                EvidenceRefId = a.EvidenceRefId,
                ClaimExcerpt = a.ClaimExcerpt,
                IsAiGenerated = a.IsAiGenerated,
                CreatedUtc = utcNow,
                UpdatedUtc = utcNow
            });
            restored++;
        }
        return (restored, unresolved, warnings);
    }

    private static List<VersionDiffLineDto> ComputeLineDiff(string oldText, string newText)
    {
        var oldLines = (oldText ?? string.Empty).Replace("\r\n", "\n").Split('\n');
        var newLines = (newText ?? string.Empty).Replace("\r\n", "\n").Split('\n');
        var oldSet = new HashSet<string>(oldLines.Where(l => !string.IsNullOrWhiteSpace(l)));
        var newSet = new HashSet<string>(newLines.Where(l => !string.IsNullOrWhiteSpace(l)));

        var diff = new List<VersionDiffLineDto>();
        foreach (var line in oldLines.Where(l => !string.IsNullOrWhiteSpace(l)))
        {
            if (!newSet.Contains(line)) diff.Add(new VersionDiffLineDto("Removed", line));
        }
        foreach (var line in newLines.Where(l => !string.IsNullOrWhiteSpace(l)))
        {
            diff.Add(new VersionDiffLineDto(oldSet.Contains(line) ? "Unchanged" : "Added", line));
        }
        return diff;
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

    private static DocumentVersionSummaryDto MapSummary(ResearchDocumentVersion v) =>
        new(v.Id, v.WorkspaceId, v.ResearchDocumentId, v.SectionId, v.SectionHeading,
            v.Scope, v.Reason, v.Label, v.ChangeDescription, v.IsProtected, v.WordCount, v.CreatedUtc);
}
