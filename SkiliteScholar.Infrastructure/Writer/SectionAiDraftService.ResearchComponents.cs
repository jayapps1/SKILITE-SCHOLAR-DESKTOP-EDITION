using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.ResearchStarter;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.ResearchStarter;

namespace SkiliteScholar.Infrastructure.Writer;

public sealed partial class SectionAiDraftService
{
    /// <summary>Retrieval is deterministic and works before provider resolution/consent; it never spends generation credits.</summary>
    private async Task<SectionAiDraftPreviewDto?> TryCreateApprovedResearchPreviewAsync(SectionAiDraftRequest request, CancellationToken ct)
    {
        if (researchAlignment is null || request.ResearchComponentIntent != ResearchComponentGenerationIntent.UseApproved) return null;
        await using var db = await dbFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var section = await db.ResearchDocumentSections.AsNoTracking().SingleOrDefaultAsync(s => s.Id == request.SectionId
            && db.ResearchDocuments.Any(d => d.Id == s.ResearchDocumentId && d.WorkspaceId == request.WorkspaceId), ct).ConfigureAwait(false);
        if (section is null || section.IsArchivedByTemplateSync) return null;
        if (section.Classification is SkiliteScholar.Domain.Templates.SectionClassification.LiteratureReview or SkiliteScholar.Domain.Templates.SectionClassification.References or SkiliteScholar.Domain.Templates.SectionClassification.Results) return null;
        var scope = request.ResearchComponentPurpose ?? ResearchComponentRecognition.Identify(section.Classification, section.Title);
        if (scope == ResearchComponentScope.Unconfirmed) return null;
        var research = await researchAlignment.GetCanonicalStructureAsync(request.WorkspaceId, ct).ConfigureAwait(false);
        var components = research.Context.Components.Where(c => ResearchComponentRecognition.Allows(scope, c.Kind)).ToArray();
        if (components.Length == 0) return null;
        // Missing questions must still be generated from approved objectives, rather than returning only an aim from a combined scope.
        if (scope.HasFlag(ResearchComponentScope.Questions) && components.All(c => c.Kind != AlignmentComponentKind.Question)) return null;
        var paragraphs = new List<string>();
        foreach (var kind in new[] { AlignmentComponentKind.Aim, AlignmentComponentKind.Objective, AlignmentComponentKind.Question })
        {
            var selected = components.Where(c => c.Kind == kind).ToArray(); if (selected.Length == 0) continue;
            paragraphs.Add(kind switch { AlignmentComponentKind.Aim => "Research Aim", AlignmentComponentKind.Objective => "Research Objectives", _ => "Research Questions" });
            paragraphs.AddRange(selected.Select((c, i) => kind == AlignmentComponentKind.Aim ? c.Text : $"{i + 1}. {c.Text}"));
        }
        var text = string.Join("\n\n", paragraphs);
        return FailedPreview(request, section.Title, "", timeProvider.GetUtcNow().UtcDateTime) with
        {
            Succeeded = true, ErrorMessage = null, GeneratedContent = text, StructuredContent = ParseMarkdownToStructuredContent(text),
            WordCount = CountWords(text), ContextRevisionHash = research.Context.Fingerprint,
            SectionConcurrencyVersionAtGeneration = section.ConcurrencyVersion,
            ResearchStructureFingerprint = research.Context.Fingerprint, CostLabel = "Approved research retrieved — no AI credits used",
            ResearchComponents = components.Select(c => new ResearchComponentProposal(c.Kind, c.Text, c.Id,
                c.Kind == AlignmentComponentKind.Question ? c.RelatedIds : null, Rationale: "Existing researcher-approved component; wording and identity preserved.")).ToArray()
        };
    }
}
