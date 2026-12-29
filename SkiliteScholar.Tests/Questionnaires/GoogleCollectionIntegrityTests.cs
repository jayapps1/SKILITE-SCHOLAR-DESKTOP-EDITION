using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Assistant;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Analysis;
using SkiliteScholar.Domain.Assistant;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Tests.Questionnaires;

public sealed partial class GoogleFormsSheetsAndTeamMergeTests
{
    [Fact]
    public async Task PartialBatchRetainsSuccessAndRetriesOnlyCorrectedFailureAfterServiceRecreation()
    {
        using var h = new Phase2Harness(); var (first, options) = await CreatePublishableAsync(h, "0549900061");
        var second = await AdditionalPublishableAsync(h, first.WorkspaceId, "Second population instrument");
        var google = new PublicationGoogle(); var service = PublishingService(h, google);
        var one = PublishRequest(await service.AssessPublicationAsync(first.WorkspaceId, first.Id, options), options);
        var two = PublishRequest(await service.AssessPublicationAsync(second.WorkspaceId, second.Id, options), options);
        var draft = await h.Questionnaires.SetInstrumentApprovalAsync(second.WorkspaceId, second.Id, second.DatasetRevision, InstrumentApprovalState.Draft);
        var batch = await service.PublishBatchAsync([one, two]);
        Assert.True(batch.Results[0].Succeeded); Assert.False(batch.Results[1].Succeeded); Assert.Equal(1, google.Creates);
        // The successful local instrument can evolve while an independent failed item is corrected.
        await h.Questionnaires.SetInstrumentApprovalAsync(first.WorkspaceId, first.Id, first.DatasetRevision, InstrumentApprovalState.Draft);
        var approved = await h.Questionnaires.SetInstrumentApprovalAsync(second.WorkspaceId, second.Id, draft.DatasetRevision, InstrumentApprovalState.Approved);
        service = PublishingService(h, google);
        two = PublishRequest(await service.AssessPublicationAsync(second.WorkspaceId, second.Id, options), options);
        var resumed = await service.PublishBatchAsync([one, two]);
        Assert.True(resumed.AllSucceeded);
        Assert.Equal(batch.Results[0].Publication!.Id, resumed.Results[0].Publication!.Id);
        Assert.NotEqual(resumed.Results[0].Publication!.FormId, resumed.Results[1].Publication!.FormId);
        Assert.Equal(2, google.Creates);
        await using var db = await h.Scope.ContextFactory.CreateDbContextAsync();
        Assert.Equal(2, await db.GoogleQuestionnairePublications.CountAsync());
        Assert.Equal(0, await db.QuestionnaireRespondents.CountAsync());
        Assert.Equal(0, await db.AiUsageRecords.CountAsync());
    }

    [Fact]
    public async Task ConcurrentPublicationUsesOneDurableClaimAndOneExternalCreate()
    {
        using var h = new Phase2Harness(); var (q, options) = await CreatePublishableAsync(h, "0549900062");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var google = new PublicationGoogle { BeforeCreate = async ct => { entered.SetResult(); await release.Task.WaitAsync(ct); } };
        var service = PublishingService(h, google);
        var request = PublishRequest(await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options), options);
        var first = service.PublishAsync(request);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var duplicate = await PublishingService(h, google).PublishAsync(request);
        Assert.False(duplicate.Succeeded); Assert.True(duplicate.RequiresReconciliation);
        release.SetResult(); var completed = await first;
        Assert.True(completed.Succeeded, completed.Message); Assert.Equal(1, google.Creates);
        Assert.Equal(completed.Publication!.Id, duplicate.Publication!.Id);
    }

    [Fact]
    public async Task ConcurrentSyncIsRejectedAndCancellationCommitsNoPartialResponses()
    {
        using var h = new Phase2Harness(); var (q, options) = await CreatePublishableAsync(h, "0549900063");
        var google = new PublicationGoogle(); var service = PublishingService(h, google);
        var publication = await service.PublishAsync(PublishRequest(await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options), options));
        google.Responses.Add(google.Response("response-one", "Must remain atomic"));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        google.BeforeResponseRead = async ct => { entered.SetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, ct); };
        using var cancellation = new CancellationTokenSource();
        var pending = service.SynchronizeAsync(new(q.WorkspaceId, publication.Publication!.Id, Guid.NewGuid(), true), cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
        var duplicate = await PublishingService(h, google).SynchronizeAsync(new(q.WorkspaceId, publication.Publication.Id, Guid.NewGuid(), true));
        Assert.False(duplicate.Succeeded); Assert.False(duplicate.Reconciliation.CompleteRetrieval);
        cancellation.Cancel(); var cancelled = await pending;
        Assert.False(cancelled.Succeeded);
        await using (var db = await h.Scope.ContextFactory.CreateDbContextAsync())
        {
            Assert.Equal(0, await db.QuestionnaireRespondents.CountAsync());
            Assert.Equal(0, await db.GoogleResponseRevisions.CountAsync());
            Assert.Null((await db.GoogleQuestionnairePublications.SingleAsync()).ActiveSyncOperationId);
        }
        google.BeforeResponseRead = null;
        var retried = await PublishingService(h, google).SynchronizeAsync(new(q.WorkspaceId, publication.Publication.Id, Guid.NewGuid(), true));
        Assert.True(retried.Succeeded, retried.Message); Assert.Equal(1, retried.Added);
    }

    [Fact]
    public async Task OneHundredFiftyStoredResponsesIncludeSeventeenConsentRefusalsAndOneHundredThirtyThreeEligible()
    {
        using var h = new Phase2Harness(); var (seed, _) = await CreatePublishableAsync(h, "0549900064");
        var consentId = Guid.NewGuid(); var researchId = Guid.NewGuid(); var consentSection = Guid.NewGuid(); var researchSection = Guid.NewGuid();
        var design = QuestionnaireInstrumentDesign.Empty with { CollectionStage = "Pilot", Language = "English",
            Sections = [new(consentSection, "Participation decision", null, 0), new(researchSection, "Research questions", null, 1)],
            Items = [new(consentId, consentSection, QuestionnaireItemOrigin.ResearcherCreated, IsConsent: true), new(researchId, researchSection, QuestionnaireItemOrigin.ResearcherCreated)],
            Branches = [new(consentId, "Yes", researchSection), new(consentId, "No", null, true)] };
        var q = await h.Questionnaires.CreateAuthoredAsync(seed.WorkspaceId, new("Synthetic consent instrument", null, "Synthetic population", "Consent routing fixture", design,
            [new(consentId, "Participation decision", "Consent", "Do you consent to participate?", QuestionnaireQuestionType.YesNo, true, 0, ["Yes", "No"]),
                new(researchId, "Research questions", "Q1", "Describe your experience with the service.", QuestionnaireQuestionType.ShortText, true, 1, [])]));
        q = await h.Questionnaires.SetInstrumentApprovalAsync(q.WorkspaceId, q.Id, q.DatasetRevision, InstrumentApprovalState.Approved);
        var google = new PublicationGoogle(); var service = PublishingService(h, google); var options = new GooglePublicationOptions();
        var plan = await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options);
        Assert.True(plan.CanPublish, string.Join("; ", plan.Findings.Select(f => f.Message)));
        var published = await service.PublishAsync(PublishRequest(plan, options)); Assert.True(published.Succeeded, published.Message);
        google.Responses.AddRange(Enumerable.Range(0, 150).Select(i => google.ConsentResponse("response-" + i, i >= 17)));
        var sync = await service.SynchronizeAsync(new(q.WorkspaceId, published.Publication!.Id, Guid.NewGuid(), true));
        Assert.True(sync.Succeeded, sync.Message);
        Assert.Equal(150, sync.Reconciliation.LocalRecords); Assert.Equal(17, sync.Reconciliation.ConsentRefusals);
        Assert.Equal(133, sync.Reconciliation.AvailableForAnalysis); Assert.Equal(0, sync.Reconciliation.InvalidRecords);
        await using var db = await h.Scope.ContextFactory.CreateDbContextAsync();
        var refused = await db.QuestionnaireRespondents.Include(r => r.Values).Where(r => r.ParticipationState == QuestionnaireParticipationState.Refused).ToListAsync();
        Assert.Equal(17, refused.Count);
        Assert.All(refused, r => { var value = r.Values.Single(v => v.QuestionId == researchId); Assert.Null(value.RawValue); Assert.False(value.IsMissing); Assert.Equal(QuestionnaireResponseDisposition.SkippedByBranching, value.Disposition); });
        Assert.Equal(0, await db.AiUsageRecords.CountAsync());
    }

    [Fact]
    public async Task WriterReceivesFreshCollectionStagesAndStaleFindingCountsWithoutPrivateAnswers()
    {
        using var h = new Phase2Harness(); var (q, options) = await CreatePublishableAsync(h, "0549900065");
        var google = new PublicationGoogle(); var service = PublishingService(h, google);
        var before = Assert.Single(await h.Questionnaires.BuildContextSummariesAsync(q.WorkspaceId));
        Assert.Equal(0, before.VerifiedPublicationCount); Assert.Null(before.CurrentValidatedResponseCount);
        var publication = await service.PublishAsync(PublishRequest(await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options), options));
        var published = Assert.Single(await h.Questionnaires.BuildContextSummariesAsync(q.WorkspaceId));
        Assert.Equal(1, published.VerifiedPublicationCount); Assert.Equal(0, published.RespondentCount); Assert.Null(published.CurrentValidatedResponseCount);
        const string privateAnswer = "PRIVATE respondent wording must never reach Writer";
        google.Responses.Add(google.Response("private-response-identity", privateAnswer));
        Assert.True((await service.SynchronizeAsync(new(q.WorkspaceId, publication.Publication!.Id, Guid.NewGuid(), true))).Succeeded);
        var collected = Assert.Single(await h.Questionnaires.BuildContextSummariesAsync(q.WorkspaceId));
        Assert.Equal(1, collected.CurrentValidatedResponseCount); Assert.Equal(0, collected.CurrentAnalysisCount);
        await using (var db = await h.Scope.ContextFactory.CreateDbContextAsync())
        {
            db.ResearchAnalysisRuns.Add(new() { Id = Guid.NewGuid(), WorkspaceId = q.WorkspaceId, ResearcherId = h.CurrentUser.ResearcherId!.Value,
                QuestionnaireId = q.Id, DatasetRevisionAtRun = collected.DatasetRevision, Title = "Synthetic approved finding",
                Status = AnalysisFindingStatus.ApprovedFinding, Method = AnalysisMethodKind.DescriptiveSummary,
                CreatedUtc = h.Clock.GetUtcNow().UtcDateTime, UpdatedUtc = h.Clock.GetUtcNow().UtcDateTime });
            await db.SaveChangesAsync();
        }
        Assert.Equal(1, Assert.Single(await h.Questionnaires.BuildContextSummariesAsync(q.WorkspaceId)).CurrentApprovedFindingCount);
        google.Responses[0] = google.Response("private-response-identity", privateAnswer + " amended", "2026-12-29T14:00:00Z");
        Assert.True((await service.SynchronizeAsync(new(q.WorkspaceId, publication.Publication.Id, Guid.NewGuid(), true))).Succeeded);
        var changed = Assert.Single(await h.Questionnaires.BuildContextSummariesAsync(q.WorkspaceId));
        Assert.Equal(0, changed.CurrentApprovedFindingCount); Assert.Equal(1, changed.StaleAnalysisCount);
        var context = await h.ContextEngine.BuildContextAsync(new(q.WorkspaceId, "Explain collection status accurately", ResearchContextMode.GeneralResearch,
            ResearchRequestType.MethodologyAssistance, IncludeAcademicRetrieval: false, IncludeResearchStarter: false, IncludeActiveTemplate: false));
        var prompt = h.PromptBuilder.BuildPrompt(context).UserPrompt;
        Assert.Contains("verified app publication versions: 1", prompt);
        Assert.Contains("stale analyses/findings requiring review: 1", prompt);
        Assert.DoesNotContain(privateAnswer, prompt); Assert.DoesNotContain("private-response-identity", prompt);
        await using var verify = await h.Scope.ContextFactory.CreateDbContextAsync();
        Assert.Equal(0, await verify.AiUsageRecords.CountAsync());
        Assert.Equal(AnalysisFindingStatus.ApprovedFinding, (await verify.ResearchAnalysisRuns.SingleAsync()).Status);
    }

    private static async Task<QuestionnaireDetailDto> AdditionalPublishableAsync(Phase2Harness h, Guid workspace, string title)
    {
        var id = Guid.NewGuid(); var design = QuestionnaireInstrumentDesign.Empty with { CollectionStage = "Evaluation", Language = "English",
            Items = [new(id, null, QuestionnaireItemOrigin.ResearcherCreated)] };
        var q = await h.Questionnaires.CreateAuthoredAsync(workspace, new(title, null, "Independent evaluation population", "Independent evaluation purpose", design,
            [new(id, null, "Q1", "Describe the support available in your setting.", QuestionnaireQuestionType.ShortText, true, 0, [])]));
        return await h.Questionnaires.SetInstrumentApprovalAsync(workspace, q.Id, q.DatasetRevision, InstrumentApprovalState.Approved);
    }
}
