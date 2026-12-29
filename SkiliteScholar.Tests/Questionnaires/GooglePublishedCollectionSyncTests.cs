using Microsoft.EntityFrameworkCore;
using System.Diagnostics;
using Xunit.Abstractions;
using SkiliteScholar.Application.Questionnaires;
using SkiliteScholar.Domain.Questionnaires;

namespace SkiliteScholar.Tests.Questionnaires;

public sealed partial class GoogleFormsSheetsAndTeamMergeTests
{
    private readonly ITestOutputHelper _collectionOutput;
    public GoogleFormsSheetsAndTeamMergeTests(ITestOutputHelper output) => _collectionOutput = output;

    [Fact]
    public async Task PublishedCollectionStoresAllOneHundredFiftyIndependentIdenticalResponsesAndIsIdempotent()
    {
        using var h = new Phase2Harness();
        var (q, options) = await CreatePublishableAsync(h, "0549900041");
        var google = new PublicationGoogle();
        var service = PublishingService(h, google);
        var plan = await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options);
        var publication = await service.PublishAsync(PublishRequest(plan, options));
        Assert.True(publication.Succeeded, publication.Message);
        google.Responses.AddRange(Enumerable.Range(0, 150).Select(i => google.Response("response-" + i, "Same legitimate answer")));
        var request = new SynchronizeGooglePublicationRequest(q.WorkspaceId, publication.Publication!.Id, Guid.NewGuid(), true);
        var timer = Stopwatch.StartNew();
        var result = await service.SynchronizeAsync(request);
        timer.Stop();
        _collectionOutput.WriteLine("PHASE_C_PERFORMANCE " + System.Text.Json.JsonSerializer.Serialize(new
        { scenario = "150 distinct synthetic response identities with identical answers", elapsedMilliseconds = timer.Elapsed.TotalMilliseconds,
            result.Added, result.Updated, localRecords = result.Reconciliation.LocalRecords, availableForAnalysis = result.Reconciliation.AvailableForAnalysis,
            fixtureSetupExcluded = true, mockedGoogle = true, sqlitePersistence = true }));
        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(150, result.Added);
        Assert.Equal(150, result.Reconciliation.RetrievedRecords);
        Assert.Equal(150, result.Reconciliation.DistinctExternalIds);
        Assert.Equal(150, result.Reconciliation.LocalRecords);
        Assert.Equal(150, result.Reconciliation.AvailableForAnalysis);
        Assert.Null(result.Reconciliation.GoogleReportedCount);
        Assert.Equal(0, result.Reconciliation.DuplicateExternalRecords);
        await using (var db = await h.Scope.ContextFactory.CreateDbContextAsync())
        {
            Assert.Equal(150, await db.QuestionnaireRespondents.CountAsync());
            Assert.Equal(150, await db.GoogleResponseRevisions.CountAsync());
            Assert.Equal(0, await db.QuestionnaireRespondents.CountAsync(r => r.IsPotentialDuplicate));
            Assert.Equal(150, await db.QuestionnaireRespondents.CountAsync(r => r.InstrumentRevisionId != null && r.ExternalSourceResourceId == "synthetic_form_123"));
        }
        var cached = await PublishingService(h, google).SynchronizeAsync(request);
        Assert.True(cached.Succeeded);
        Assert.Equal(1, google.ResponseReads);
        var refreshed = await service.SynchronizeAsync(request with { OperationId = Guid.NewGuid() });
        Assert.True(refreshed.Succeeded);
        Assert.Equal(0, refreshed.Added);
        Assert.Equal(0, refreshed.Updated);
        Assert.Equal(150, refreshed.Reconciliation.LocalRecords);
        // Dataset revisions alone must not cause another form to be published.
        var freshPlan = await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options);
        var repeatedPublication = await service.PublishAsync(PublishRequest(freshPlan, options));
        Assert.True(repeatedPublication.Succeeded);
        Assert.Equal(publication.Publication.Id, repeatedPublication.Publication!.Id);
        Assert.Equal(1, google.Creates);
    }

    [Fact]
    public async Task ExternalEditsPreserveCleanedOverridesAndOnlyCompleteFullRetrievalFlagsUnavailableRows()
    {
        using var h = new Phase2Harness();
        var (q, options) = await CreatePublishableAsync(h, "0549900042");
        var google = new PublicationGoogle();
        var service = PublishingService(h, google);
        var publication = await service.PublishAsync(PublishRequest(await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options), options));
        Assert.True(publication.Succeeded);
        google.Responses.Add(google.Response("response-one", "Original raw answer"));
        google.Responses.Add(google.Response("response-two", "Second raw answer"));
        var sync = new SynchronizeGooglePublicationRequest(q.WorkspaceId, publication.Publication!.Id, Guid.NewGuid(), true);
        Assert.True((await service.SynchronizeAsync(sync)).Succeeded);
        await using (var db = await h.Scope.ContextFactory.CreateDbContextAsync())
        {
            var value = await db.QuestionnaireResponseValues.Include(v => v.Respondent).SingleAsync(v => v.Respondent!.ExternalResponseId == "response-one");
            value.CleanedValue = "Researcher reviewed wording"; value.HasUserCleanedOverride = true;
            await db.SaveChangesAsync();
        }
        google.Responses.Clear(); google.Responses.Add(google.Response("response-one", "Changed external answer", "2026-12-29T14:00:00Z"));
        var incremental = await service.SynchronizeAsync(sync with { OperationId = Guid.NewGuid(), FullReconciliation = false });
        Assert.True(incremental.Succeeded, incremental.Message);
        Assert.Equal(1, incremental.PreservedOverrides);
        Assert.Equal(0, incremental.Reconciliation.UnavailableRemotely);
        await using (var db = await h.Scope.ContextFactory.CreateDbContextAsync())
        {
            var values = await db.QuestionnaireResponseValues.Include(v => v.Respondent).ToListAsync();
            var changed = values.Single(v => v.Respondent!.ExternalResponseId == "response-one");
            Assert.Equal("Changed external answer", changed.RawValue);
            Assert.Equal("Researcher reviewed wording", changed.CleanedValue);
            Assert.NotNull(changed.SyncConflictNote);
            Assert.False(values.Single(v => v.Respondent!.ExternalResponseId == "response-two").Respondent!.IsRemoteDeletedPendingReview);
            Assert.Contains(await db.GoogleResponseRevisions.Select(r => r.SnapshotJson).ToListAsync(), json => json.Contains("Original raw answer", StringComparison.Ordinal));
        }
        var full = await service.SynchronizeAsync(sync with { OperationId = Guid.NewGuid() });
        Assert.True(full.Succeeded);
        Assert.Equal(1, full.Reconciliation.UnavailableRemotely);
        Assert.Equal(2, full.Reconciliation.LocalRecords);
    }

    [Fact]
    public async Task OversizedIncomingAnswerIsPrivatelyQuarantinedWithoutTruncatingOrCreatingCanonicalRow()
    {
        using var h = new Phase2Harness();
        var (q, options) = await CreatePublishableAsync(h, "0549900043");
        var google = new PublicationGoogle();
        var service = PublishingService(h, google);
        var publication = await service.PublishAsync(PublishRequest(await service.AssessPublicationAsync(q.WorkspaceId, q.Id, options), options));
        Assert.True(publication.Succeeded);
        var raw = new string('x', QuestionnaireResponseValue.MaxValueLength + 50);
        google.Responses.Add(google.Response("oversized-response", raw));
        var result = await service.SynchronizeAsync(new(q.WorkspaceId, publication.Publication!.Id, Guid.NewGuid(), true));
        Assert.True(result.Succeeded, result.Message);
        Assert.Equal(1, result.Reconciliation.InvalidRecords);
        Assert.Equal(1, result.Reconciliation.AwaitingReview);
        Assert.Equal(0, result.Added);
        await using var db = await h.Scope.ContextFactory.CreateDbContextAsync();
        Assert.Equal(0, await db.QuestionnaireRespondents.CountAsync());
        var quarantine = await db.GoogleResponseRevisions.SingleAsync();
        Assert.Null(quarantine.RespondentId);
        Assert.Contains(raw, quarantine.SnapshotJson);
    }
}
