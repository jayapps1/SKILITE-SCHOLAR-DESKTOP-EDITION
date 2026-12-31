using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Domain.Templates;
using SkiliteScholar.Domain.Writer;
using SkiliteScholar.Infrastructure.Persistence;

namespace SkiliteScholar.Infrastructure.Writer;

/// <summary>Shared, backward-compatible checkpoint payloads used by version history and atomic outline operations.</summary>
internal static class DocumentVersionSnapshots
{
    internal sealed record SectionStructure(Guid? ParentSectionId, Guid? TemplateSectionId,
        int DisplayOrder, int NestingLevel, SectionClassification Classification,
        bool IsArchivedByTemplateSync, Guid? OutlineRemovalId, string CitationProvenanceJson, int? OutlineOverrides = null);
    internal sealed record SectionSnapshotRecord(Guid SectionId, string Title, string DisplayNumber,
        string StructuredContentJson, string PlainTextSnapshot, int WordCount, int CharacterCount,
        SectionCompletionStatus CompletionStatus, SectionStructure? Structure = null);
    internal sealed record CitationAnchorSnapshotRecord(Guid AnchorId, Guid SectionId, Guid? ReferenceId,
        string CitationGroupKey, string? Locator, bool IsNarrative, int PositionOrder,
        Guid? EvidenceRefId, string? ClaimExcerpt, bool IsAiGenerated);
    internal sealed record DocumentState(int Version, string Title, string? Subtitle, Guid? ActiveTemplateId,
        int ActiveTemplateRevision, string FormattingJson, CitationStyleOption CitationStyle,
        SkiliteScholar.Domain.Export.DocumentExportProfile? ExportProfile = null,
        IReadOnlyList<SkiliteScholar.Domain.Diagrams.DocumentFigureAnchor>? Figures = null,
        IReadOnlyList<SkiliteScholar.Domain.Literature.DocumentTableAnchor>? Tables = null);

    internal static SectionSnapshotRecord CaptureSection(ResearchDocumentSection s) => new(s.Id, s.Title,
        s.DisplayNumber, s.StructuredContentJson, s.PlainTextSnapshot, s.WordCount, s.CharacterCount,
        s.CompletionStatus, new(s.ParentSectionId, s.TemplateSectionId, s.DisplayOrder, s.NestingLevel,
            s.Classification, s.IsArchivedByTemplateSync, s.OutlineRemovalId, s.CitationProvenanceJson, s.OutlineOverrides));

    internal static async Task<string> CaptureDocumentAsync(ScholarDbContext db, ResearchDocument doc,
        JsonSerializerOptions options, CancellationToken ct)
    {
        var profile = await db.DocumentExportProfiles.AsNoTracking().FirstOrDefaultAsync(p => p.WorkspaceId == doc.WorkspaceId, ct).ConfigureAwait(false);
        var figures = await db.DocumentFigureAnchors.AsNoTracking().Where(a => a.WorkspaceId == doc.WorkspaceId && a.ResearchDocumentId == doc.Id).ToArrayAsync(ct).ConfigureAwait(false);
        var tables = await db.DocumentTableAnchors.AsNoTracking().Where(a => a.WorkspaceId == doc.WorkspaceId && a.ResearchDocumentId == doc.Id).ToArrayAsync(ct).ConfigureAwait(false);
        return JsonSerializer.Serialize(new DocumentState(3, doc.Title, doc.Subtitle, doc.ActiveTemplateId,
            doc.ActiveTemplateRevision, doc.FormattingJson, doc.CitationStyle, profile, figures, tables), options);
    }

    internal static async Task<ResearchDocumentVersion> AddProtectedCheckpointAsync(ScholarDbContext db,
        ResearchDocument doc, string label, DocumentVersionReason reason, DateTime now, CancellationToken ct)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var ordered = DocumentHierarchyHelper.OrderHierarchically(doc.Sections);
        var anchors = await db.DocumentCitationAnchors.AsNoTracking().Where(a => a.ResearchDocumentId == doc.Id)
            .Select(a => new CitationAnchorSnapshotRecord(a.Id, a.ResearchDocumentSectionId, a.ReferenceId,
                a.CitationGroupKey, a.Locator, a.IsNarrative, a.PositionOrder, a.EvidenceRefId,
                a.ClaimExcerpt, a.IsAiGenerated)).ToListAsync(ct).ConfigureAwait(false);
        var version = new ResearchDocumentVersion
        {
            Id = Guid.NewGuid(), WorkspaceId = doc.WorkspaceId, ResearchDocumentId = doc.Id,
            Scope = DocumentVersionScope.FullDocument, Reason = reason, Label = label, IsProtected = true,
            SectionHeading = "Full Manuscript", WordCount = doc.TotalWordCount, CreatedUtc = now,
            ContentSnapshotJson = JsonSerializer.Serialize(ordered.Select(CaptureSection), options),
            PlainTextSnapshot = string.Join("\n\n", ordered.Select(s => s.PlainTextSnapshot)),
            CitationAnchorsSnapshotJson = JsonSerializer.Serialize(anchors, options),
            DocumentStateSnapshotJson = await CaptureDocumentAsync(db, doc, options, ct).ConfigureAwait(false)
        };
        db.ResearchDocumentVersions.Add(version);
        return version;
    }
}
