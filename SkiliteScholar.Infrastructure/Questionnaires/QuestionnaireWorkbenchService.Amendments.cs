using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Infrastructure.Questionnaires;

public sealed partial class QuestionnaireWorkbenchService
{
    /// <summary>Reads actual stored dependencies without applying staged wording or touching response values.</summary>
    public async Task<QuestionnaireAmendmentImpact> PreviewAmendmentAsync(AmendQuestionnaireStructureRequest request, CancellationToken cancellationToken = default)
    {
        var (actor, _) = await EnsureAuthorizedAsync(request.WorkspaceId, false, cancellationToken).ConfigureAwait(false);
        await using var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var q = await LoadGraphAsync(db, request.WorkspaceId, actor, request.QuestionnaireId, true, cancellationToken).ConfigureAwait(false) ?? throw new UnauthorizedAccessException();
        if (q.DatasetRevision != request.ExpectedRevision) throw new InvalidOperationException("Refresh the current instrument before reviewing its amendment impact.");
        var incoming = request.Questions.Where(i => i.Id != Guid.Empty).Select(i => i.Id).ToHashSet();
        var changed = q.Questions.Where(old => request.Questions.Any(i => i.Id == old.Id && (MeasurementChanged(old, i) || i.Design is not null
            && QuestionnaireResponseRules.Signature(ReadDesign(q).Items.SingleOrDefault(d => d.QuestionId == i.Id)) != QuestionnaireResponseRules.Signature(i.Design)))).Select(i => i.Id).ToHashSet();
        var removed = q.Questions.Where(old => !incoming.Contains(old.Id)).Select(i => i.Id).ToHashSet();
        var reordered = q.Questions.Count(old => request.Questions.Select((item, index) => (item, index)).Any(i => i.item.Id == old.Id && (i.index != old.DisplayOrder || i.item.SectionTitle != old.SectionTitle)));
        var runCount = await db.ResearchAnalysisRuns.CountAsync(r => r.WorkspaceId == request.WorkspaceId && r.ResearcherId == actor && r.QuestionnaireId == q.Id, cancellationToken).ConfigureAwait(false);
        CheckAuthoringActor(actor);
        return new(StructureReviewFingerprint(q, request.Questions, actor), q.DatasetRevision, q.Respondents.Count, changed.Count,
            request.Questions.Count(i => i.Id == Guid.Empty || !q.Questions.Any(old => old.Id == i.Id)), removed.Count, reordered,
            q.Questions.Where(i => changed.Contains(i.Id) || removed.Contains(i.Id)).Sum(i => i.Mappings.Count), runCount);
    }

    public async Task<QuestionnaireAmendmentImpact> PreviewBulkAmendmentAsync(AppendQuestionnaireBulkRequest request, CancellationToken cancellationToken = default)
    {
        var (_, list) = await BuildBulkQuestionsAsync(request.WorkspaceId, request.QuestionnaireId, request.Text, request.Section, request.DefaultType, cancellationToken).ConfigureAwait(false);
        return await PreviewAmendmentAsync(new(request.WorkspaceId, request.QuestionnaireId, request.ExpectedRevision, list, request.Reason), cancellationToken).ConfigureAwait(false);
    }

    private static bool MeasurementChanged(QuestionnaireQuestion old, SaveQuestionnaireQuestionRequest item)
    {
        IReadOnlyList<string> options = item.OptionLabels ?? [];
        if (options.Count == 0) options = QuestionnaireQuestionTypes.DefaultOptions(item.QuestionType);
        return old.QuestionText != item.QuestionText || old.QuestionType != item.QuestionType || old.IsRequired != item.IsRequired
            || old.ScaleMin != (item.ScaleMin ?? (QuestionnaireQuestionTypes.AnalysisType(item.QuestionType) == QuestionnaireQuestionType.LikertScale ? 1 : null))
            || old.ScaleMax != (item.ScaleMax ?? (QuestionnaireQuestionTypes.AnalysisType(item.QuestionType) == QuestionnaireQuestionType.LikertScale ? 5 : null))
            || old.ScaleMinLabel != item.ScaleMinLabel || old.ScaleMaxLabel != item.ScaleMaxLabel
            || !old.Options.OrderBy(o => o.DisplayOrder).Select(o => o.Label).SequenceEqual(options);
    }

    private static string StructureReviewFingerprint(ResearchQuestionnaire q, IReadOnlyList<SaveQuestionnaireQuestionRequest> items, Guid actor)
    {
        var existing = q.Questions.Select(i => i.Id).ToHashSet();
        // New draft GUIDs may be allocated again by bulk parsing. Their position/content matters;
        // existing persisted identities remain in the digest and cannot be substituted silently.
        var projection = items.Select(i => i with { Id = existing.Contains(i.Id) ? i.Id : Guid.Empty }).ToArray();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { actor, q.Id, q.WorkspaceId, q.DatasetRevision, Items = projection }))));
    }
}
