using SkiliteScholar.Application.AI;
using SkiliteScholar.Application.Writer;
using SkiliteScholar.Domain.AI;

namespace SkiliteScholar.Infrastructure.Writer;

public sealed partial class SectionAiDraftService
{
    private void EnsureGenerationActor(Guid researcher, Guid? session)
    {
        if (!currentUser.IsAuthenticated || currentUser.IsLocked || currentUser.ResearcherId != researcher || currentUser.ActiveSessionId != session)
            throw new UnauthorizedAccessException("The researcher session changed. Reopen this writing operation in the intended profile.");
    }

    private static AiGenerationResponse InterruptedResponse(string partial, Exception error, DateTime now) => new(false,
        Guid.NewGuid(), partial, null, null, 0, 0, AiUsageMeasurementKind.Unavailable, null, "Usage unavailable after interruption",
        0, error is OperationCanceledException ? AiErrorCategory.Cancelled : AiErrorCategory.NetworkUnavailable,
        "Writing was interrupted. Available draft text is preserved for review.", now,
        error is OperationCanceledException ? AiCompletionStatus.Cancelled : AiCompletionStatus.Interrupted);

    private static decimal? AddKnownCost(decimal? first, decimal? second) => first.HasValue || second.HasValue ? (first ?? 0) + (second ?? 0) : null;

    private static AiUsageMeasurementKind CombineMeasurement(AiUsageMeasurementKind first, AiUsageMeasurementKind second) =>
        first == AiUsageMeasurementKind.Unavailable || second == AiUsageMeasurementKind.Unavailable ? AiUsageMeasurementKind.Unavailable
        : first == AiUsageMeasurementKind.Measured && second == AiUsageMeasurementKind.Measured ? AiUsageMeasurementKind.Measured : AiUsageMeasurementKind.Estimated;

    /// <summary>Reuse only the exact selected citation runs/identities. A matching printed label is
    /// insufficient if it maps to different anchors, so ambiguous or missing citations require review.</summary>
    public static IReadOnlyList<StructuredInlineRun> RestoreSelectionCitationIdentities(IReadOnlyList<StructuredInlineRun> original,
        int start, int length, IReadOnlyList<StructuredInlineRun> replacement)
    {
        var selected = new List<StructuredInlineRun>(); var offset = 0;
        foreach (var run in original)
        {
            if ((run.CitationAnchorId.HasValue || run.FigureAnchorId.HasValue || run.TableAnchorId.HasValue) && offset < start + length && offset + run.Text.Length > start)
            {
                if (offset < start || offset + run.Text.Length > start + length)
                    throw new InvalidOperationException("The selection cuts through a citation or figure reference. Select the complete reference and passage.");
                selected.Add(run);
            }
            offset += run.Text.Length;
        }
        IReadOnlyList<StructuredInlineRun> result = replacement;
        foreach (var group in selected.GroupBy(r => r.Text, StringComparer.Ordinal))
        {
            if (group.Key.Length == 0 || group.Select(r => (r.CitationAnchorId, r.FigureAnchorId, r.TableAnchorId)).Distinct().Count() != 1)
                throw new InvalidOperationException("Citation identity is ambiguous in this selection. Review the citations before applying.");
            var plain = string.Concat(result.Select(r => r.Text));
            var positions = new List<int>(); var next = 0;
            while ((next = plain.IndexOf(group.Key, next, StringComparison.Ordinal)) >= 0) { positions.Add(next); next += group.Key.Length; }
            if (positions.Count != group.Count()) throw new InvalidOperationException("A selected citation was removed or duplicated. Restore its original label and supporting claim before applying.");
            foreach (var position in positions.OrderDescending()) result = ReplaceTextSpanPreservingRuns(result, position, group.Key.Length, [group.First()]);
        }
        return result;
    }

    /// <summary>Recovery must survive cancellation, but may never be written into a newly selected profile.
    /// A failed disk write remains visible; retaining an in-memory preview is not a successful save.</summary>
    private async Task<SectionAiDraftPreviewDto> RetainRecoveryAsync(SectionAiDraftPreviewDto preview)
    {
        if (checkpointStore is null || string.IsNullOrWhiteSpace(preview.GeneratedContent)) return preview;
        var saved = await PersistDraftCheckpointSafeAsync(preview, false, preview.ContinuationAttemptsUsed + 1, CancellationToken.None).ConfigureAwait(false);
        return preview with
        {
            RecoveryDraftSaved = saved,
            MissingInformationWarnings = saved ? preview.MissingInformationWarnings : preview.MissingInformationWarnings
                .Append("The recovery draft could not be saved to disk. Keep this preview open and save or copy it before closing the application.").Distinct().ToArray()
        };
    }
}
