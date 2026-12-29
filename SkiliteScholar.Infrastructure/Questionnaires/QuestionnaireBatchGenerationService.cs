using System.Collections.Concurrent;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.ResearchStarter;

namespace SkiliteScholar.Infrastructure.Questionnaires;

/// <summary>Orchestrates independent canonical drafts; it never pools questionnaire populations or response datasets.</summary>
public sealed class QuestionnaireBatchGenerationService(IQuestionnaireDraftGenerationService generation,
    IQuestionnaireWorkbenchService questionnaires, IResearchAlignmentService alignment) : IQuestionnaireBatchGenerationService
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _workspaceGates = new();

    /// <summary>
    /// Successful instruments are saved before proceeding. A durable operation/plan key permits retry
    /// after service recreation without creating another successful instrument or calling its provider again.
    /// </summary>
    public async Task<QuestionnaireBatchGenerationResult> GenerateAsync(Guid operationId, IReadOnlyList<QuestionnaireGenerationRequest> requests,
        CancellationToken cancellationToken = default)
    {
        if (operationId == Guid.Empty || requests.Count == 0 || requests.Select(r => r.WorkspaceId).Distinct().Count() != 1
            || requests.Any(r => !r.InstrumentPlanId.HasValue) || requests.Select(r => r.InstrumentPlanId).Distinct().Count() != requests.Count)
            throw new ArgumentException("Select distinct approved plans in one workspace and a stable batch operation identity.");
        var workspace = requests[0].WorkspaceId;
        var gate = _workspaceGates.GetOrAdd(workspace, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var completed = new List<QuestionnaireSummaryDto>(); var errors = new List<string>();
            var retryAttempt = Guid.NewGuid();
            var current = await alignment.ReviewAsync(workspace, cancellationToken).ConfigureAwait(false);
            var expected = current.Input.Fingerprint;
            if (requests.Any(r => r.ExpectedPlanFingerprint != expected)) throw new ResearchStarterConcurrencyException("Refresh all selected plans before starting this batch.");
            foreach (var original in requests)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var key = $"{operationId:N}/{original.InstrumentPlanId:N}";
                    QuestionnaireSummaryDto? previous = null;
                    foreach (var candidate in await questionnaires.ListAsync(workspace, cancellationToken).ConfigureAwait(false))
                    {
                        var design = await questionnaires.GetInstrumentDesignAsync(workspace, candidate.Id, cancellationToken).ConfigureAwait(false);
                        if (design.GenerationOperationKey == key) { previous = candidate; break; }
                    }
                    if (previous is not null) { completed.Add(previous); continue; }
                    var draft = await generation.GenerateAsync(original with { ExpectedPlanFingerprint = expected, RetryAttemptId = retryAttempt }, cancellationToken).ConfigureAwait(false);
                    var questions = draft.Items.Select((item, index) => new SaveQuestionnaireQuestionRequest(Guid.NewGuid(), item.Section, item.Code,
                        item.Wording, item.Type, item.Required, index, item.Options)).ToArray();
                    var instrumentDesign = QuestionnaireInstrumentDesign.Empty with
                    {
                        Introduction = draft.Introduction, Instructions = draft.Instructions, ConsentWording = draft.Consent,
                        ClosingStatement = draft.Closing, Language = original.Language, CollectionStage = original.CollectionStage,
                        InstrumentPlanId = original.InstrumentPlanId, GenerationOperationKey = key,
                        Items = questions.Select((q, index) => new QuestionnaireItemDesign(q.Id, null, QuestionnaireItemOrigin.AiGenerated,
                            draft.Items[index].Construct, draft.Items[index].AnalysisMethod)
                        {
                            SuggestedObjectiveIds = draft.Items[index].ObjectiveIds,
                            SuggestedResearchQuestionIds = draft.Items[index].ResearchQuestionIds,
                            MappingExplanation = draft.Items[index].Explanation, GridRows = draft.Items[index].GridRows, GridColumns = draft.Items[index].GridColumns
                        }).ToArray()
                    };
                    var created = await questionnaires.CreateAuthoredAsync(workspace, new(original.Title, null, original.Population, original.Purpose,
                        instrumentDesign, questions), cancellationToken).ConfigureAwait(false);
                    completed.Add((await questionnaires.ListAsync(workspace, cancellationToken).ConfigureAwait(false)).Single(q => q.Id == created.Id));
                    // Only this known creation advances the next request's preview. Generation itself
                    // still rechecks the full canonical fingerprint before and after its provider call.
                    expected = (await alignment.ReviewAsync(workspace, cancellationToken).ConfigureAwait(false)).Input.Fingerprint;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception error) when (error is not UnauthorizedAccessException)
                {
                    errors.Add($"{original.Title}: {error.Message}");
                }
            }
            return new(completed, errors);
        }
        finally { gate.Release(); }
    }
}
