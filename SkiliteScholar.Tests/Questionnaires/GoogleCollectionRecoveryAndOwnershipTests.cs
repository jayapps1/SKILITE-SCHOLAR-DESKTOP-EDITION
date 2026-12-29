using Microsoft.EntityFrameworkCore;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Application.Workspaces;
using SkiliteScholar.Domain.Questionnaires;
using SkiliteScholar.Domain.Workspaces;
using SkiliteScholar.Infrastructure.Questionnaires;

namespace SkiliteScholar.Tests.Questionnaires;

public sealed partial class GoogleFormsSheetsAndTeamMergeTests
{
    [Fact]
    public async Task SavedBatchReloadAndFailedOnlyResumeRetainCompletedInstrumentAfterRestart()
    {
        using var h = new Phase2Harness(); var (first, options) = await CreatePublishableAsync(h, "0549900071");
        var second = await AdditionalPublishableAsync(h, first.WorkspaceId, "Independent second instrument");
        var google = new PublicationGoogle(); var service = PublishingService(h, google);
        var one = PublishRequest(await service.AssessPublicationAsync(first.WorkspaceId, first.Id, options), options);
        var two = PublishRequest(await service.AssessPublicationAsync(second.WorkspaceId, second.Id, options), options);
        var draft = await h.Questionnaires.SetInstrumentApprovalAsync(second.WorkspaceId, second.Id, second.DatasetRevision, InstrumentApprovalState.Draft);
        var partial = await service.PublishBatchAsync([one, two]);
        Assert.NotNull(partial.BatchId); Assert.True(partial.Results[0].Succeeded); Assert.False(partial.Results[1].Succeeded);
        await h.Questionnaires.SetInstrumentApprovalAsync(first.WorkspaceId, first.Id, first.DatasetRevision, InstrumentApprovalState.Draft);
        await h.Questionnaires.SetInstrumentApprovalAsync(second.WorkspaceId, second.Id, draft.DatasetRevision, InstrumentApprovalState.Approved);
        service = PublishingService(h, google);
        var stored = Assert.Single(await service.ListPublicationBatchesAsync(first.WorkspaceId));
        Assert.Equal(partial.BatchId, stored.Id); Assert.Equal(1, stored.Results.Count(r => r.Succeeded));
        var corrected = PublishRequest(await service.AssessPublicationAsync(second.WorkspaceId, second.Id, options), options);
        var resumed = await service.ResumePublicationBatchAsync(first.WorkspaceId, stored.Id, [corrected], true);
        Assert.True(resumed.AllSucceeded, resumed.Message);
        Assert.Equal(partial.Results[0].Publication!.Id, resumed.Results[0].Publication!.Id);
        Assert.Equal(2, google.Creates);
        Assert.Equal(GoogleCollectionOperationState.Completed, Assert.Single(await service.ListPublicationBatchesAsync(first.WorkspaceId)).State);
    }

    [Fact]
    public async Task ExplicitlyRejectedCreateIsRetryableAfterReviewWithoutAmbiguousResourceSearch()
    {
        using var h = new Phase2Harness(); var (q, options) = await CreatePublishableAsync(h, "0549900072");
        var google = new PublicationGoogle { DenyFormCreate = true }; var service = PublishingService(h, google);
        var plan = await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options);
        var rejected = await service.PublishAsync(PublishRequest(plan, options));
        Assert.False(rejected.Succeeded); Assert.False(rejected.RequiresReconciliation);
        Assert.Equal(GooglePublicationState.Failed, rejected.Publication!.Publication);
        Assert.Equal(0, google.Creates); Assert.Equal(1, google.FormCreateRequests);
        google.DenyFormCreate = false;
        var retried = await PublishingService(h, google).ReconcilePublicationAsync(q.WorkspaceId, rejected.Publication.Id, true);
        Assert.True(retried.Succeeded, retried.Message); Assert.Equal(1, google.Creates); Assert.Equal(2, google.FormCreateRequests);
    }

    [Fact]
    public async Task ExternalConflictIsComparedAndRestoredExplicitlyWithoutOverwritingRawAnswers()
    {
        using var h = new Phase2Harness(); var (q, options) = await CreatePublishableAsync(h, "0549900073");
        var google = new PublicationGoogle(); var service = PublishingService(h, google);
        var published = await service.PublishAsync(PublishRequest(await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options), options));
        google.Responses.Add(google.Response("response-one", "PRIVATE preserved original raw"));
        Assert.True((await service.SynchronizeAsync(new(q.WorkspaceId, published.Publication!.Id, Guid.NewGuid(), true))).Succeeded);
        google.ChangeExternalQuestion("Externally altered question meaning");
        var conflict = await service.SynchronizeAsync(new(q.WorkspaceId, published.Publication.Id, Guid.NewGuid(), true));
        Assert.False(conflict.Succeeded);
        var review = Assert.Single(await service.ListCollectionConflictsAsync(q.WorkspaceId, published.Publication.Id));
        Assert.Contains("Externally altered", review.ExternalPreview);
        Assert.DoesNotContain("PRIVATE preserved", review.LocalPreview + review.PublishedPreview + review.ExternalPreview);
        Assert.Contains(review.Changes, c => c.Source == "External vs published" && c.Change.Contains("Modified", StringComparison.Ordinal));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ResolveCollectionConflictAsync(new(q.WorkspaceId, review.Id,
            review.PublicationVersion, review.LocalRevision, GoogleConflictResolution.VerifyRestoredPublishedStructure, false, "Not confirmed")));
        google.RestoreExternalStructure();
        var resolved = await service.ResolveCollectionConflictAsync(new(q.WorkspaceId, review.Id, review.PublicationVersion, review.LocalRevision,
            GoogleConflictResolution.VerifyRestoredPublishedStructure, true, "Reviewed original wording, rules and stable identities restored in the synthetic provider."));
        Assert.True(resolved.Succeeded, resolved.Message);
        await using var db = await h.Scope.ContextFactory.CreateDbContextAsync();
        Assert.True((await db.GoogleCollectionConflicts.SingleAsync()).Resolved);
        Assert.Equal("PRIVATE preserved original raw", (await db.QuestionnaireResponseValues.SingleAsync()).RawValue);
        Assert.Equal(q.Questions[0].QuestionText, (await db.QuestionnaireQuestions.SingleAsync()).QuestionText);
    }

    [Fact]
    public async Task StructureChangeDuringPaginationPreventsAnyCanonicalCommit()
    {
        using var h = new Phase2Harness(); var (q, options) = await CreatePublishableAsync(h, "0549900074");
        var google = new PublicationGoogle(); var service = PublishingService(h, google);
        var published = await service.PublishAsync(PublishRequest(await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options), options));
        google.Responses.Add(google.Response("response-one", "Must not be reinterpreted"));
        google.BeforeResponseRead = _ => { google.ChangeExternalQuestion("Meaning changed during read"); return Task.CompletedTask; };
        var result = await service.SynchronizeAsync(new(q.WorkspaceId, published.Publication!.Id, Guid.NewGuid(), true));
        Assert.False(result.Succeeded); Assert.False(result.Reconciliation.CompleteRetrieval);
        await using var db = await h.Scope.ContextFactory.CreateDbContextAsync();
        Assert.Equal(0, await db.QuestionnaireRespondents.CountAsync()); Assert.Equal(0, await db.GoogleResponseRevisions.CountAsync());
        Assert.Equal(1, await db.GoogleCollectionConflicts.CountAsync());
    }

    [Fact]
    public async Task EligibilityReviewRetainsSourceRawAndRevalidatesRatherThanOverridingConsentOrValidation()
    {
        using var h = new Phase2Harness(); var (q, options) = await CreatePublishableAsync(h, "0549900075");
        var google = new PublicationGoogle(); var service = PublishingService(h, google);
        var published = await service.PublishAsync(PublishRequest(await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options), options));
        google.Responses.Add(google.Response("response-one", "Retained source answer"));
        Assert.True((await service.SynchronizeAsync(new(q.WorkspaceId, published.Publication!.Id, Guid.NewGuid(), true))).Succeeded);
        var detail = (await h.Questionnaires.GetByIdAsync(q.WorkspaceId, q.Id))!; var row = Assert.Single(detail.Respondents);
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Questionnaires.DeleteRespondentAsync(q.WorkspaceId, q.Id, row.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Questionnaires.SaveRespondentAsync(q.WorkspaceId, q.Id,
            new(row.Id, row.RespondentCode, null, [new(q.Questions[0].Id, "Unauthorized raw replacement")])));
        var excluded = await service.ReviewResponseEligibilityAsync(new(q.WorkspaceId, q.Id, row.Id, detail.DatasetRevision, true, "Synthetic documented exclusion review."));
        Assert.Equal(QuestionnaireParticipationState.ExcludedByResearcher, excluded.Respondents.Single().ParticipationState);
        var sync = await service.SynchronizeAsync(new(q.WorkspaceId, published.Publication.Id, Guid.NewGuid(), true));
        Assert.True(sync.Succeeded); Assert.Equal(1, sync.Reconciliation.ExcludedRecords); Assert.Equal(0, sync.Reconciliation.AvailableForAnalysis);
        detail = (await h.Questionnaires.GetByIdAsync(q.WorkspaceId, q.Id))!;
        var pending = await service.ReviewResponseEligibilityAsync(new(q.WorkspaceId, q.Id, row.Id, detail.DatasetRevision, false, "Recheck the source under the existing consent and validation rules."));
        Assert.Equal(QuestionnaireParticipationState.AwaitingDataReview, pending.Respondents.Single().ParticipationState);
        Assert.True((await service.SynchronizeAsync(new(q.WorkspaceId, published.Publication.Id, Guid.NewGuid(), true))).Succeeded);
        await using var db = await h.Scope.ContextFactory.CreateDbContextAsync();
        Assert.Equal(1, await db.QuestionnaireRespondents.CountAsync());
        Assert.Equal("Retained source answer", (await db.QuestionnaireResponseValues.SingleAsync()).RawValue);
    }

    [Fact]
    public async Task CrossWorkspaceProfileAndPrivateReviewPayloadAccessAreRejected()
    {
        using var h = new Phase2Harness(); var (q, options) = await CreatePublishableAsync(h, "0549900076");
        var google = new PublicationGoogle(); var service = PublishingService(h, google);
        var published = await service.PublishAsync(PublishRequest(await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options), options));
        google.Responses.Add(google.Response("oversized-private", new string('x', 4100)));
        Assert.True((await service.SynchronizeAsync(new(q.WorkspaceId, published.Publication!.Id, Guid.NewGuid(), true))).Succeeded);
        var page = await service.ListResponseReviewRecordsAsync(q.WorkspaceId, published.Publication.Id);
        var record = Assert.Single(page.Records); var payload = await service.GetPrivateResponseReviewAsync(q.WorkspaceId, published.Publication.Id, record.Id);
        Assert.Contains(new string('x', 4100), payload.OriginalPayloadJson);
        var other = await h.Workspaces.CreateAsync(new CreateWorkspaceRequest("Independent ownership fixture", null, ResearchMode.Hybrid));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetPrivateResponseReviewAsync(other.Id, published.Publication.Id, record.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SynchronizeAsync(new(other.Id, published.Publication.Id, Guid.NewGuid(), true)));
        var owner = h.CurrentUser.ResearcherId;
        await h.RegisterAndSignInAsync("0549900077"); Assert.NotEqual(owner, h.CurrentUser.ResearcherId);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ListPublicationsAsync(q.WorkspaceId, q.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetPrivateResponseReviewAsync(q.WorkspaceId, published.Publication.Id, record.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.ListPublicationBatchesAsync(q.WorkspaceId));
    }

    [Fact]
    public async Task SimulatedPublicationRequiresExplicitConfirmationAndRetainsItsLabelAndContextFlag()
    {
        using var h = new Phase2Harness(); var (q, options) = await CreatePublishableAsync(h, "0549900078");
        await using (var db = await h.Scope.ContextFactory.CreateDbContextAsync())
        { (await db.ResearchQuestionnaires.SingleAsync()).IsSimulated = true; await db.SaveChangesAsync(); }
        var google = new PublicationGoogle(); var service = PublishingService(h, google);
        var plan = await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options);
        var request = PublishRequest(plan, options);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.PublishAsync(request));
        Assert.Equal(0, google.FormCreateRequests);
        var result = await service.PublishAsync(request with { SimulatedPublicationConfirmed = true });
        Assert.True(result.Succeeded); Assert.True(result.Publication!.IsSimulated);
        Assert.True(Assert.Single(await h.Questionnaires.BuildContextSummariesAsync(q.WorkspaceId)).IsSimulated);
        Assert.StartsWith(GooglePublicationCompiler.SimulationLabel, GooglePublicationDocument.Title(plan));
    }
}
